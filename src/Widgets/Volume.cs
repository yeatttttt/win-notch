using WinNotch.Audio;

namespace WinNotch.Widgets;

public partial class Player
{
    bool adjusting;
    readonly AudioVolumeGesture volumeGesture=new();
    LatestWriter<AudioVolumeIntent>? volumeWriter;

    internal void BindAudio(AudioService audio)
    {
        volumeWriter=DragBound(Volume,v=>Percent.Text=$"{v:P0}",volumeGesture.Bind,
            intent=>{audio.SetLevel(intent);return Task.CompletedTask;},active=>{adjusting=active;volumeGesture.Capture(active);});
        Mute.Click += (_,_) => audio.ToggleMute(volumeGesture.Displayed);
    }

    internal void ShowVolume(VolumeState state)
    {
        // Route changes invalidate pending samples and end the old press. The
        // typed gate also rejects any already queued old stamp on the worker.
        if(volumeGesture.Update(state))
        {
            volumeWriter?.CancelPending();
            if(Volume.IsMouseCaptured)Volume.ReleaseMouseCapture();
            adjusting=false;
        }
        Volume.IsEnabled = Mute.IsEnabled = state.Available;
        Mute.Content = state.Muted || state.Level == 0 ? "\uE74F" : "\uE767";
        if (adjusting) return;
        Volume.Value = state.Level;
        Percent.Text = state.Available ? $"{state.Level:P0}" : "—";
    }
}
