using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using System.Threading;
using System.Threading.Channels;
using System.Runtime.InteropServices;

namespace WinNotch.Audio;

internal readonly record struct VolumeState(float Level, bool Muted, bool Available, AudioRouteStamp? Route=null);

internal sealed class AudioService : IMMNotificationClient, IDisposable
{
    readonly Dispatcher dispatcher;
    readonly Channel<Action> queue = Channel.CreateUnbounded<Action>(new() { SingleReader = true });
    MMDeviceEnumerator? devices;
    MMDevice? output;
    AudioEndpointVolume? outputVolume;
    AudioEndpointVolumeNotificationDelegate? outputNotification;
    AudioRouteStamp? outputStamp;
    readonly AudioRouteGate routes=new();
#if MICROPHONE_CANDIDATE
    internal MicrophoneController Microphone {get;}
    IMicrophoneEndpoint? OpenMicrophone(Action invalidate)
    {
        if(devices==null||!devices.HasDefaultAudioEndpoint(DataFlow.Capture,Role.Communications))return null;
        var device=devices.GetDefaultAudioEndpoint(DataFlow.Capture,Role.Communications);
        try{return new CommunicationsMicrophoneEndpoint(devices,device,invalidate);}
        catch{device.Dispose();throw;}
    }
#endif
    WasapiLoopbackCapture? capture;
    bool wanted;
    readonly float[] levels = new float[5];
    long timestamp;
    internal event Action<VolumeState>? Changed;
    internal event Action<string>? OutputChanged;
    internal event Action<string>? OutputRouteChanged;
    internal bool Receiving => Stopwatch.GetElapsedTime(Interlocked.Read(ref timestamp)).TotalMilliseconds < 250;
    internal float Band(int i) => Volatile.Read(ref levels[i]);

    internal AudioService(Dispatcher dispatcher)
    {
        this.dispatcher = dispatcher;
#if MICROPHONE_CANDIDATE
        Microphone=new(Post,action=>dispatcher.InvokeAsync(action),OpenMicrophone);
#endif
        _ = Task.Run(async () =>
        {
            await foreach (var action in queue.Reader.ReadAllAsync())
                try { action(); } catch(Exception e) { Trace.TraceWarning(e.Message); }
        });
    }

    internal void Start()
    {
#if MICROPHONE_CANDIDATE
        Microphone.InvalidateRoute();
#endif
        RequestConnect(false);
    }
    internal void Listen(bool enabled) => Post(() =>
    {
        wanted = enabled;
        if (enabled) BeginCapture(); else StopCapture();
    });
    internal void SetLevel(AudioVolumeIntent intent)
    {
        if(!float.IsFinite(intent.Level)||!routes.IsBound(intent.Route))return;
        Post(()=>
        {
            if(outputVolume is { } target&&routes.TryLevel(intent,outputStamp,out float level))
                target.MasterVolumeLevelScalar=level;
        });
    }
    internal void ToggleMute(AudioRouteStamp? intent)
    {
        if(!routes.IsBound(intent))return;
        Post(()=>
        {
            if(outputVolume is { } target&&routes.CanWrite(intent,outputStamp))
                target.Mute=!target.Mute;
        });
    }

    void Post(Action action) => queue.Writer.TryWrite(action);
    void RequestConnect(bool announce)
    {
        long request=routes.RequestRebind();
        if(request!=0)Post(()=>Connect(request,announce));
    }
    void Connect(long request,bool announce)
    {
        if(!routes.IsRequested(request))return;
        try
        {
            Disconnect();
            if(!routes.IsRequested(request))return;
            if(devices==null)
            {
                var watcher=new MMDeviceEnumerator();
                try{watcher.RegisterEndpointNotificationCallback(this);devices=watcher;}
                catch{watcher.Dispose();throw;}
            }
            output=devices.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia);
            var stamp=routes.Bind(request,output.ID);
            if(stamp is not { } route)
            {
                Disconnect();routes.Unavailable(request);
                if(routes.IsUnavailable(request))PublishUnavailable(request);
                return;
            }
            outputStamp=route;
            outputVolume=output.AudioEndpointVolume;
            // Every callback closes over this exact binding. A queued
            // notification from a disposed/replaced endpoint is not B's level.
            outputNotification=data=>PublishVolume(new(data.MasterVolume,data.Muted,true,route));
            outputVolume.OnVolumeNotification+=outputNotification;
            var state=new VolumeState(outputVolume.MasterVolumeLevelScalar,outputVolume.Mute,true,route);
            string name=output.FriendlyName;
            dispatcher.InvokeAsync(()=>
            {
                if(!routes.IsBound(route))return;
                Changed?.Invoke(state);
                if(!routes.IsBound(route))return;
                OutputRouteChanged?.Invoke(name);
                if(announce&&routes.IsBound(route))OutputChanged?.Invoke(name);
            });
        }
        catch(Exception ex)
        {
            Trace.TraceWarning(ex.GetType().Name);
            routes.Unavailable(request);
            try{Disconnect();}catch(Exception cleanup){Trace.TraceWarning(cleanup.GetType().Name);}
            PublishUnavailable(request);
            return;
        }
        if(wanted)BeginCapture();
    }
    void PublishUnavailable(long request)=>dispatcher.InvokeAsync(()=>
    {
        if(!routes.IsUnavailable(request))return;
        Changed?.Invoke(default);
        if(routes.IsUnavailable(request))OutputRouteChanged?.Invoke("");
    });
    void PublishVolume(VolumeState state)
    {
        if(!routes.IsBound(state.Route))return;
        dispatcher.InvokeAsync(()=>{if(routes.IsBound(state.Route))Changed?.Invoke(state);});
    }

    void BeginCapture()
    {
        var route=outputStamp;
        if (capture != null || output == null || !routes.IsBound(route)) return;
        var source = new WasapiLoopbackCapture(output);
        capture = source;
        try
        {
            var format = source.WaveFormat;
            var spectrum = new Spectrum(format.SampleRate);
            source.DataAvailable += (_,e) =>
            {
                if(!routes.IsBound(route))return;
                if (format.BitsPerSample == 32 && format.Encoding == WaveFormatEncoding.IeeeFloat)
                {
                    var samples = MemoryMarshal.Cast<byte,float>(e.Buffer.AsSpan(0,e.BytesRecorded));
                    for (int i=0; i<samples.Length; i+=format.Channels)
                    {
                        float sum = 0;
                        for (int j=0; j<format.Channels; j++) sum += samples[i+j];
                        spectrum.Feed(sum/format.Channels,levels);
                    }
                }
                else if (format.BitsPerSample == 16)
                {
                    var samples = MemoryMarshal.Cast<byte,short>(e.Buffer.AsSpan(0,e.BytesRecorded));
                    for (int i=0; i<samples.Length; i+=format.Channels)
                    {
                        float sum = 0;
                        for (int j=0; j<format.Channels; j++) sum += samples[i+j];
                        spectrum.Feed(sum/(32768f*format.Channels),levels);
                    }
                }
                else return;
                if(routes.IsBound(route))Interlocked.Exchange(ref timestamp, Stopwatch.GetTimestamp());
            };
            source.RecordingStopped += (_,_) => Post(() => { if (capture == source) StopCapture(); });
            source.StartRecording();
        }
        catch { StopCapture(); throw; }
    }

    void StopCapture()
    {
        var old=capture;capture=null;
        try{old?.Dispose();}
        finally {Interlocked.Exchange(ref timestamp,0);Array.Clear(levels);}
    }
    void Disconnect()
    {
        var old=output;var volume=outputVolume;var notification=outputNotification;
        output=null;outputVolume=null;outputNotification=null;outputStamp=null;
        try{StopCapture();}
        finally
        {
            try{if(volume!=null&&notification!=null)volume.OnVolumeNotification-=notification;}
            finally{old?.Dispose();}
        }
    }
    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string id)
    {
        if(flow==DataFlow.Render&&role==Role.Multimedia)RequestConnect(true);
#if MICROPHONE_CANDIDATE
        if(flow==DataFlow.Capture&&role==Role.Communications)Microphone.InvalidateRoute();
#endif
    }
    public void OnDeviceStateChanged(string id, DeviceState state)
    {
#if MICROPHONE_CANDIDATE
        Microphone.InvalidateRoute();
#endif
    }
    public void OnDeviceAdded(string id)
    {
#if MICROPHONE_CANDIDATE
        Microphone.InvalidateRoute();
#endif
    }
    public void OnDeviceRemoved(string id)
    {
#if MICROPHONE_CANDIDATE
        Microphone.InvalidateRoute();
#endif
    }
    public void OnPropertyValueChanged(string id, PropertyKey key)
    {
#if MICROPHONE_CANDIDATE
        Microphone.InvalidateRoute();
#endif
    }

    public void Dispose()
    {
        if(!routes.Close())return;
#if MICROPHONE_CANDIDATE
        Microphone.Dispose();
#endif
        Post(()=>
        {
            try{Disconnect();}
            finally
            {
                try{devices?.UnregisterEndpointNotificationCallback(this);}
                finally{devices?.Dispose();devices=null;}
            }
        });
        queue.Writer.TryComplete();
    }
}