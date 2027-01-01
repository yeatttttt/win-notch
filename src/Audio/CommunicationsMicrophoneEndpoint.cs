#if MICROPHONE_CANDIDATE
using NAudio.CoreAudioApi;

namespace WinNotch.Audio;

// Metadata + endpoint software mute only. Never opens a capture stream.
internal sealed class CommunicationsMicrophoneEndpoint:IMicrophoneEndpoint
{
    readonly MMDeviceEnumerator enumerator;
    readonly MMDevice device;
    readonly AudioEndpointVolume volume;
    readonly AudioEndpointVolumeNotificationDelegate changed;
    internal CommunicationsMicrophoneEndpoint(MMDeviceEnumerator enumerator,MMDevice device,Action invalidate)
    {
        this.enumerator=enumerator;this.device=device;
        volume=device.AudioEndpointVolume;
        changed=_=>invalidate();
        volume.OnVolumeNotification+=changed;
    }
    public MicrophoneReading Read()=>new(device.ID,device.FriendlyName,volume.Mute);
    public bool IsCurrentCommunicationsDefault()
    {
        if(!enumerator.HasDefaultAudioEndpoint(DataFlow.Capture,Role.Communications))return false;
        using var current=enumerator.GetDefaultAudioEndpoint(DataFlow.Capture,Role.Communications);
        return current.State==DeviceState.Active&&string.Equals(current.ID,device.ID,StringComparison.Ordinal);
    }
    public void SetMute(bool muted)=>volume.Mute=muted;
    public void Dispose()
    {
        try{volume.OnVolumeNotification-=changed;}
        finally{device.Dispose();}
    }
}
#endif
