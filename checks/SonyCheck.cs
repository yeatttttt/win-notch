using WinNotch.Headphones;
using WinNotch.Widgets;
using System.IO;
using System.Threading.Channels;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

internal static class SonyCheck
{
    static void Check(bool success, string label)
    {
        if (!success) throw new Exception("Sony: " + label);
        Console.WriteLine("OK Sony " + label);
    }

    sealed class Fake : IHeadphoneTransport
    {
        readonly Channel<byte[]> incoming = Channel.CreateUnbounded<byte[]>();
        internal bool Reject, NoAck;
        byte remoteSeq;
        internal readonly List<byte[]> Commands = [];
        public Task<byte[]> Read(CancellationToken token) => incoming.Reader.ReadAsync(token).AsTask();
        void Report(byte type, byte[] payload)
        {
            incoming.Writer.TryWrite(new SonyFrame(type, remoteSeq, payload).Encode());
            remoteSeq ^= 1;
        }
        public Task Write(byte[] data,CancellationToken token)
        {
            var f = new SonyFrameParser().Feed(data).Single();
            if (f.Type == SonyFrame.Ack) return Task.CompletedTask;
            Commands.Add(f.Payload);
            if (NoAck) return Task.CompletedTask;
            incoming.Writer.TryWrite(new SonyFrame(SonyFrame.Ack,(byte)(f.Sequence ^ 1),[]).Encode());
            switch (f.Payload)
            {
                case [0,0]: Report(f.Type,[1,0,2,0,0,0,0,0]); break;
                case [4,1]: Report(f.Type,new byte[]{5,1,10}.Concat(Encoding.ASCII.GetBytes("WH-1000XM6")).ToArray()); break;
                case [4,2]: Report(f.Type,[5,2,5,51,46,49,46,53]); break;
                case [0x66,0x19]: Report(f.Type,[0x67,0x19,1,1,1,0,10,0,0]); break;
                case [0x56,4]: Report(f.Type,[0x57,4,0xa0,10,6,6,6,6,6,6,6,6,6,6]); break;
                case [0xe6,1]: Report(f.Type,[0xe7,1,0]); break;
                case [0xf6,0x0c]: Report(f.Type,[0xf7,0x0c,1,1]); break;
                case [0xfa,0x0c]: Report(f.Type,[0xfb,0x0c,0,1]); break;
                case [0x28,5,..] when !Reject: Report(f.Type,[0x29,5,f.Payload[2],0]); break;
                // Unrelated codec update is not an authoritative ANC confirmation.
                case [0x68,..] when Reject: Report(f.Type,[0x15,2,1]); break;
                case [0x68,..]: Report(f.Type,[0x69,0x19,1,f.Payload[3],f.Payload[4],f.Payload[^2],f.Payload[^1],0,0]); break;
            }
            return Task.CompletedTask;
        }
        public void Dispose() => incoming.Writer.TryComplete();
    }
    static byte[] SourceFixture()
    {
        var p = new List<byte> { 0x37,2,3 };
        void Add(string mac, string name,byte connection)
        {
            p.AddRange(Encoding.ASCII.GetBytes(mac)); p.Add(connection); p.AddRange(new byte[3]);
            var n=Encoding.UTF8.GetBytes(name); p.Add((byte)n.Length); p.AddRange(n);
        }
        Add("01:02:03:04:05:06","Synthetic PC",1);
        Add("11:22:33:44:55:66","Synthetic phone",2);
        Add("21:22:23:24:25:26","Synthetic laptop",0);
        p.Add(1);return p.ToArray();
    }
    internal static async Task Run()
    {
        Check(Math.Abs(SliderRail.FillLength(100,10,0,1,.55)-54.5)<.001 &&
            SliderRail.FillLength(100,10,0,1,0)==0&&SliderRail.FillLength(100,10,0,1,1)==100 &&
            SliderRail.FillLength(100,12,-6,6,0)==50,"visible fill follows real slider value");
        Check(Math.Abs(TrackDrag.ValueAt(25,110,10,0,1,false)-.2)<.001&&Math.Abs(TrackDrag.ValueAt(85,110,10,0,1,false)-.8)<.001,"rail press and subsequent drag map continuously");
        Check(TrackDrag.ValueAt(5,110,10,-6,6,true)==6&&TrackDrag.ValueAt(105,110,10,-6,6,true)==-6,"vertical EQ drag direction");
        Check(TrackDrag.Snap(10.7,1,20,1)==11&&TrackDrag.Snap(20,1,20,1)==20,"pointer drag snaps to hardware steps");
        var seen=new List<int>();
        var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var writer=new LatestWriter<int>(async v=>{seen.Add(v);if(v==10)await release.Task;},20);
        writer.Submit(10);
        Check(seen.SequenceEqual(new[]{10}),"slider first write is immediate");
        writer.Submit(20);writer.Submit(30);writer.Submit(40);
        var idle=writer.WhenIdle;release.TrySetResult(true);await idle;
        Check(seen.SequenceEqual(new[]{10,40}),"slider coalesces intermediate values and keeps final value");
        var seen2=new List<int>();
        var release2=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var writer2=new LatestWriter<int>(async v=>{seen2.Add(v);await release2.Task;},20);
        writer2.Submit(1);writer2.Submit(2);writer2.CancelPending();var idle2=writer2.WhenIdle;release2.TrySetResult(true);await idle2;
        Check(seen2.SequenceEqual(new[]{1}),"cancel stale slider write on source change");
        Check(SonyHeadphoneProvider.IsXm6Output("Headphones (WH-1000XM6 Stereo)")&&!SonyHeadphoneProvider.IsXm6Output("Speakers"),"route recovery targets only XM6");
        int attempts=0;
        await SonyHeadphoneProvider.RecoverRoute(()=>Task.FromResult(++attempts==2),CancellationToken.None,1,1,1);
        Check(attempts==2,"route recovery retries once and stops on success");
        attempts=0;
        await SonyHeadphoneProvider.RecoverRoute(()=>{attempts++;return Task.FromResult(false);},CancellationToken.None,1,1,1);
        Check(attempts==3,"route recovery is bounded");
        attempts=0;
        await SonyHeadphoneProvider.RecoverRoute(()=>{if(++attempts==1)throw new IOException("Synthetic discovery race");return Task.FromResult(true);},CancellationToken.None,1,1,1);
        Check(attempts==2,"transient discovery failure does not stop route recovery");
        using(var cancel=new CancellationTokenSource())
        {
            attempts=0;cancel.Cancel();
            try{await SonyHeadphoneProvider.RecoverRoute(()=>{attempts++;return Task.FromResult(false);},cancel.Token,1,1);}
            catch(OperationCanceledException){}
            Check(attempts==0,"route recovery cancelled on route switch");
        }
        var frame = new SonyFrame(0x0c,0,[0x3c,0x3d,0x3e,0x64]);
        var wire = frame.Encode();
        Check(wire.SequenceEqual(new byte[]{0x3e,0x0c,0,0,0,0,4,0x3d,0x2c,0x3d,0x2d,0x3d,0x2e,0x64,0x2b,0x3c}),"framing known vector");
        var parser = new SonyFrameParser();
        Check(!parser.Feed(wire[..4]).Any() && parser.Feed(wire[4..]).Single().Payload.SequenceEqual(frame.Payload),"fragmented escapes");
        var bad = (byte[])wire.Clone(); bad[^2] ^= 1;
        Check(parser.Feed(bad.Concat(wire).ToArray()).Count()==1,"bad checksum and stream recovery");
        Check(!parser.Feed(new byte[]{0x3e,0x0c,0,0,0,0,0,0x0c,0x3d,0x3c}).Any(),"invalid escape rejected");
        Check(!parser.Feed(new byte[]{0x3e}.Concat(new byte[9000]).ToArray()).Any() && parser.Feed(wire).Count()==1,"bounded corruption recovery");
        var initial = new SonyState(Seen:true, Connected:true, Ready:true);
        SonyState Apply(SonyState s,byte[] p,byte type=0x0c)=>SonyProtocol.Apply(s,new(type,0,p));
        var n = Apply(initial,[0x67,0x19,1,0,0,0,10,0,0]);
        Check(n.Noise is { Mode:null, Level:10 },"ambiguous ANC query not guessed");
        n = Apply(n,[0x69,0x19,1,1,0,0,10,0,0]);
        Check(n.Noise?.Mode==NoiseMode.Anc,"physical button notification updates ANC");
        Check(SonyProtocol.NoiseSet(n.Noise!,NoiseMode.Ambient,20,true).SequenceEqual(new byte[]{0x68,0x17,1,1,1,1,20}),"XM6 ambient command");
        var eq=Apply(initial,[0x59,4,0xa0,10,9,8,7,6,5,4,3,6,6,6]);
        Check(eq.Eq!.Bands.SequenceEqual(new[]{3,2,1,0,-1,-2,-3,0,0,0}),"10-band EQ readback");
        Check(SonyProtocol.EqSet(eq.Eq,eq.Eq.Bands).SequenceEqual(new byte[]{0x58,4,0xa0,10,9,8,7,6,5,4,3,6,6,6}),"XM6 recorded EQ vector");
        Check(Apply(initial,[0x57,4,0xa0,10,7]).Eq==null,"truncated EQ rejected");
        Check(Apply(initial,[0xe7,1,1]).Dsee==true && Apply(initial,[0xf7,0x0c,0,1]).Speak==true,"DSEE / Speak state");
        Check(Apply(initial,[0xfb,0x0c,2,3]) is { Sensitivity:2,Timeout:3 },"Speak configuration");
        Check(Apply(initial,[0x27,5,0x10,0]).Power==0x10 && Apply(initial,[0x27,5,3,0]).Power==null,"power valid modes only");
        Check(Apply(initial,[0xf7,1,0]).Wearing==true,"wearing detection");
        var sources=Apply(initial,SourceFixture(),0x0e);
        Check(sources.Sources is { Length:3 } && sources.Sources.Count(d=>d.Connected)==2 && sources.Sources[0].Playing,"multipoint paired vs connected vs active");
        Check(Apply(initial,SourceFixture(),0x0c).Sources==null && SonyProtocol.SourceList(SourceFixture()[..^2])==null,"multipoint type and boundaries");
        Check(SonyProtocol.SwitchSource(sources.Sources![0].Address)[..2].SequenceEqual(new byte[]{0x3c,1}),"source-switch table 2");
        Check(Apply(sources,[0x31,2,8,2,0],0x0e).MaxConnections==2 && Apply(sources,[0x37,1,1],0x0e).SourceSwitchEnabled==true,"multipoint reported capabilities");
        Check(SonyProtocol.LinkAction(sources.Sources[2].Address,true)[..3].SequenceEqual(new byte[]{0x3c,2,1}),"connect known paired slot");
        Check(SonyProtocol.LinkAction(sources.Sources[1].Address,false)[..3].SequenceEqual(new byte[]{0x3c,2,0}),"disconnect explicit remote slot");
        Check(Apply(sources,[0x15,2,0x10]).Codec=="LDAC" && Apply(sources,[0x15,2,0]).Codec==null,"codec from status, unknown remains unknown");
        var fake=new Fake();
        using var session=new SonySession(fake);
        await session.Start();
        Check(session.State.Ready && session.State.Noise?.Mode==NoiseMode.Ambient,"handshake and state queries");
        Check(await session.Change(0x0c,[0x68,0x17,1,1,0,0,10],s=>s.Noise?.Mode==NoiseMode.Anc,[0x66,0x19]),"ACK plus verified noise state");
        fake.Reject=true;
        Check(!await session.Change(0x0c,[0x68,0x17,1,0,0,0,10],s=>s.Noise?.Mode==NoiseMode.Off,[0x66,0x19]),"ACK without expected state times out");
        fake.NoAck=true;
        try { await session.Send(0x0c,[0x12,2]); throw new Exception("ACK timeout was not enforced"); }
        catch(OperationCanceledException) { Console.WriteLine("OK Sony ACK timeout and transport shutdown"); }
        string path=Path.Combine("artifacts","sony-tests-"+Guid.NewGuid().ToString("N"),"presets.json");
        try
        {
            SonyPresets.Save(new("Flat",new int[10]),path);
            SonyPresets.Save(new("Flat",Enumerable.Repeat(2,10).ToArray()),path);
            Check(SonyPresets.Load(path) is [{Name:"Flat",Bands.Length:10}] && SonyPresets.Load(path)[0].Bands[4]==2,"local preset persistence and replacement");
        }
        finally { if(File.Exists(path)) File.Delete(path); if(Directory.Exists(Path.GetDirectoryName(path))) Directory.Delete(Path.GetDirectoryName(path)!); }
    }

    // Read-only physical probe, no pairing, playback switch or setting writes.
    internal static async Task<int> Probe()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var paired=await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true),
            new[]{"System.Devices.Aep.IsConnected"},DeviceInformationKind.AssociationEndpoint).AsTask(timeout.Token);
        var xm6=paired.FirstOrDefault(d=>SonyProtocol.IsXm6(d.Name));
        if(xm6==null){Console.WriteLine("XM6 not found");return 2;}
        bool connected=xm6.Properties.TryGetValue("System.Devices.Aep.IsConnected",out object? value)&&value is true;
        Console.WriteLine("XM6 paired; Windows connected="+connected);
        if(!connected)return 3;
        try
        {
            using var transport=await SonyTransport.Connect(xm6.Id,timeout.Token);
            using var session=new SonySession(transport);
            await session.Start().WaitAsync(timeout.Token);
            await Task.Delay(1500,timeout.Token);
            var s=session.State;
            var adapter = await BluetoothAdapter.GetDefaultAsync();
            bool pcAudio=s.Sources?.Any(d=>d.Playing&&SonyProtocol.Normalize(d.Address)==adapter?.BluetoothAddress.ToString("X12"))==true;
            using var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
            using var endpoint = enumerator.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render,NAudio.CoreAudioApi.Role.Multimedia);
            bool outputSony=endpoint.FriendlyName.Contains("WH-1000XM6",StringComparison.OrdinalIgnoreCase);
            Console.WriteLine($"Model={s.Model}; firmware={s.Firmware}");
            Console.WriteLine($"Source-switch enabled={s.SourceSwitchEnabled}; Max connected={s.MaxConnections}; current source=local PC: {pcAudio}; Windows default XM6: {outputSony}");
            Console.WriteLine($"MDR v2={s.Ready}; ANC report={s.Noise!=null}; mode={s.Noise?.Mode}; EQ bands={s.Eq?.Bands.Length}; DSEE reported={s.Dsee!=null}; Speak reported={s.Speak!=null}; Speak config={s.Sensitivity!=null}; Power={s.Power!=null}; Wearing={s.Wearing!=null}; BGM={s.BackgroundMusic!=null}; Cinema={s.Cinema!=null}; source count={s.Sources?.Length}; active links={s.Sources?.Count(d=>d.Connected)}; codec={s.Codec??"unknown"}");
            return s.Ready?0:4;
        }
        catch(Exception ex){Console.WriteLine("XM6 control probe: "+ex.GetType().Name+" "+ex.Message);return 5;}
    }

    internal static int Watch()
    {
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        string marker=Path.Combine("artifacts","sony-test-"+Guid.NewGuid().ToString("N")+".marker");
        using var provider=new SonyHeadphoneProvider(Dispatcher.CurrentDispatcher,seenMarker:Path.GetFullPath(marker));
        app.Startup += async (_,_) =>
        {
            try
            {
                using var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                using var endpoint=enumerator.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render,NAudio.CoreAudioApi.Role.Multimedia);
                provider.SetOutput(endpoint.FriendlyName);
                provider.Start();
                var watch=System.Diagnostics.Stopwatch.StartNew();
                while(watch.ElapsedMilliseconds<25000 && (!provider.State.Ready||provider.State.Busy)) await Task.Delay(200);
                var state=provider.State;
                if(!state.Ready){Console.WriteLine($"Watcher: seen={state.Seen}, connected={state.Connected}, error={state.Error}");app.Shutdown(3);return;}
                Console.WriteLine($"Watcher: ready, model={state.Model}, firmware={state.Firmware}, source switch={state.SourceSwitchEnabled}, max connections={state.MaxConnections}, indicator={provider.OutputCodec??"hidden"}");
                using var process=System.Diagnostics.Process.GetCurrentProcess();
                process.Refresh(); var cpu=process.TotalProcessorTime;
                await Task.Delay(5000); process.Refresh();
                Console.WriteLine($"Watcher idle 5 seconds: CPU {(process.TotalProcessorTime-cpu).TotalMilliseconds:F1} ms; whole test process WS {process.WorkingSet64/1048576d:F1} MiB");
                provider.Dispose();
                app.Shutdown(0);
            }
            catch(Exception ex){Console.WriteLine(ex.GetType().Name+": "+ex.Message);app.Shutdown(4);}
            finally { if(File.Exists(marker))File.Delete(marker); }
        };
        return app.Run();
    }

    // Detached rendering uses purely synthetic state, not the user's saved data.
    internal static void UiCheck()
    {
        using var provider=new SonyHeadphoneProvider(Dispatcher.CurrentDispatcher);
        var field=typeof(SonyHeadphoneProvider).GetField("current",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
        var app=new System.Windows.Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative) });
        WinNotch.Ui.Apply(app.Resources,false);
        var quick=new SonyQuick(provider,()=>{});
        Check(quick.Visibility==Visibility.Collapsed,"quick controls hidden without Sony");
        var state=new SonyState(Seen:true,Connected:true,Ready:true,Noise:new(NoiseMode.Ambient,10,false,0x17),Eq:new(0xa0,4,new int[10]),
            Dsee:true,Speak:false,Sensitivity:0,Timeout:1,Power:0x10,Wearing:true,BackgroundMusic:false,Room:0,Cinema:false,
            Sources:SonyProtocol.SourceList(SourceFixture()),Codec:"AAC",SourceSwitchEnabled:true,MaxConnections:2,Model:"WH-1000XM6",Firmware:"3.1.5");
        field.SetValue(provider,state);
        Check(SonyPage.CodecLabel(state,null).Contains("AAC"),"settings show reported codec even when PC is not active");
        Check(SonyPage.CodecLabel(state with{Ready=false},null)==WinNotch.Ui.Pick("Кодек: неизвестен","Codec: unknown"),"settings do not guess codec when disconnected");
        quick.Render();
        Check(quick.Visibility==Visibility.Visible,"quick controls on confirmed connection");
        quick.Measure(new System.Windows.Size(352,100));quick.Arrange(new Rect(0,0,352,quick.DesiredSize.Height));
        var center=quick.TransparencyButton.TranslatePoint(new System.Windows.Point(quick.TransparencyButton.ActualWidth/2,0),quick).X;
        Check(Math.Abs(center-quick.ActualWidth/2)<1,"transparency is centered independently of gear");
        // Render the actual unselected circular stroke, including fractional edge coverage.
        var ringMode=SonyUi.Round("ANC","anc",()=>{},36);
        SonyUi.Selected(ringMode,false);
        ringMode.Measure(new System.Windows.Size(36,36));ringMode.Arrange(new Rect(0,0,36,36));ringMode.UpdateLayout();
        var ring=(System.Windows.Shapes.Ellipse)ringMode.Template.FindName("Ring",ringMode);
        Check(ring!=null && System.Windows.Media.RenderOptions.GetEdgeMode(ring)==System.Windows.Media.EdgeMode.Unspecified,"Sony mode ring uses antialiased ellipse");
        Check(ring!.StrokeThickness==1.25 && ringMode.Content is System.Windows.Shapes.Path { StrokeThickness:1.2,Width:20 },"inactive Sony mode uses thin vector strokes");
        SonyUi.Selected(ringMode,true);
        Check(ringMode.Content is System.Windows.Shapes.Path { StrokeThickness:1.4 } && ringMode.BorderBrush==System.Windows.Media.Brushes.Transparent,"selected Sony mode remains accented without outline");
        SonyUi.Selected(ringMode,false);
        foreach(double dpi in new[]{96d,120d,144d})
        {
            int side=(int)Math.Ceiling(36*dpi/96);
            var circleBitmap=new RenderTargetBitmap(side,side,dpi,dpi,System.Windows.Media.PixelFormats.Pbgra32);
            circleBitmap.Render(ring);
            byte[] pixels=new byte[side*side*4];circleBitmap.CopyPixels(pixels,side*4,0);
            Check(Enumerable.Range(0,side*side).Count(i=>pixels[i*4+3]>0&&pixels[i*4+3]<255)>12,$"Sony mode ring has antialiased edge coverage at {dpi/96:P0}");
        }
        var fullMode=SonyUi.Round("ANC","anc",()=>{},40);
        Check(fullMode.Content is System.Windows.Shapes.Path { Width:22 } && Math.Abs(((System.Windows.Shapes.Path)ringMode.Content).Width/ringMode.Width-22d/40)<.01,"compact mode uses the same icon-to-circle ratio as settings");
        var endRail=new SliderRail{Width=100,Height=24,ThumbSize=12,Minimum=1,Maximum=20,Value=20,ThumbCenteredEnds=true};
        endRail.Measure(new System.Windows.Size(100,24));endRail.Arrange(new Rect(0,0,100,24));endRail.UpdateLayout();
        var endBitmap=new RenderTargetBitmap(100,24,96,96,System.Windows.Media.PixelFormats.Pbgra32);
        endBitmap.Render(endRail);
        byte[] endPixel=new byte[4];endBitmap.CopyPixels(new Int32Rect(99,12,1,1),endPixel,4,0);
        Check(endPixel[3]==0,"slider at maximum cannot protrude past thumb centre");
        var player=new WinNotch.Widgets.Player();
        player.BindSony(provider,()=>{});
        player.ShowSonyCodec("AAC");
        var cursorSlider=SonyUi.Slider(1,20,"Cursor check");
        foreach(var slider in new[]{cursorSlider,player.Seek,player.Volume})
            Check(slider.Cursor==System.Windows.Input.Cursors.Hand&&slider.ForceCursor,"slider uses hand cursor over its entire interactive area");
        player.Measure(new System.Windows.Size(392,400));
        player.Arrange(new Rect(0,0,392,player.DesiredSize.Height));
        Check(player.Height>218 && player.SonyControl.Content is SonyQuick { Visibility:Visibility.Visible },"expanded player fits Sony controls");
        using var data=new WinNotch.Integration.LiveData();
        var batteryDevices=new System.Collections.Generic.Dictionary<string,(string Name,int? Level)> {
            ["sony"]=("WH-1000XM6",100),["keyboard"]=("Wireless Keyboard",12),["mouse"]=("Wireless Mouse",20),
            ["unknown"]=("Other device",null),["generic"]=("Accessory",8),["headphones"]=("Headset",3),["phone"]=("Phone",6)};
        var known=PeripheralCharge.Known(batteryDevices,new System.Collections.Generic.Dictionary<string,int>{{"phone",6}});
        Check(known.Length==6&&known.Single(x=>x.Id=="keyboard").Kind==3&&known.Single(x=>x.Id=="sony").Kind==1,"battery records include generic and classified devices but omit unknown levels");
        data.RecordDeviceCharges(known);
        Check(data.LowBattery.Length==4&&data.LowBattery.All(x=>x.Level<20)&&data.LowBattery.All(x=>x.Id!="mouse"),"default low threshold is strict and includes keyboard");
        var readings=new Readings(data);
        readings.Configure(WinNotch.Settings.StripWidgets.Devices);
        Check(readings.VisibleBatteryAlerts==4,"low battery strip shows three devices and overflow count");
        readings.Measure(new System.Windows.Size(450,30));readings.Arrange(new Rect(0,0,450,30));readings.UpdateLayout();
        var batteryPanel=(StackPanel)((StackPanel)readings.Children[1]).Children[0];
        var batteryBadge=(StackPanel)batteryPanel.Children[0];
        var batteryGlyph=(TextBlock)batteryBadge.Children[0];var batteryNumber=(TextBlock)batteryBadge.Children[1];
        var glyphY=batteryGlyph.TranslatePoint(new System.Windows.Point(0,batteryGlyph.ActualHeight/2),readings).Y;
        var numberY=batteryNumber.TranslatePoint(new System.Windows.Point(0,batteryNumber.ActualHeight/2),readings).Y;
        Check(Math.Abs(glyphY-numberY)<.1&&Math.Abs(numberY-15)<.1,"low battery icon and percentage share strip vertical centre");
        data.SetBatteryThreshold(10);readings.UpdateBatteries();
        Check(data.LowBattery.Length==3&&readings.VisibleBatteryAlerts==3,"global threshold updates the strip immediately");
        data.SetBatteryThreshold(0);readings.UpdateBatteries();
        Check(readings.VisibleBatteryAlerts==0,"zero threshold hides all battery warnings");
        data.SetBatteryThreshold(20);readings.Configure(WinNotch.Settings.StripWidgets.None);
        Check(readings.VisibleBatteryAlerts==0,"disabled devices widget remains hidden");
        for(int i=0;i<65;i++)data.RecordMetrics(new(i,10,40,null));
        Check(data.PerformanceHistory.Count==60 && data.Load.Cpu==64 && data.PerformanceHistory[0].Cpu==5,"shared system history retains latest 60 samples");
        var firstSystem=new PerformancePage(data);firstSystem.Measure(new System.Windows.Size(400,248));firstSystem.Arrange(new Rect(0,0,400,248));firstSystem.Render();
        Check(firstSystem.CpuLabel=="64%"&&firstSystem.CpuPointCount==60,"system page immediately renders cached readings");
        data.RecordMetrics(new(37,12,41,null));
        var reopenedSystem=new PerformancePage(data);reopenedSystem.Measure(new System.Windows.Size(400,248));reopenedSystem.Arrange(new Rect(0,0,400,248));reopenedSystem.Render();
        Check(reopenedSystem.CpuLabel=="37%"&&reopenedSystem.CpuPointCount==60,"reopened system page renders retained history plus background reading");
        using var tools=new WinNotch.Widgets.ToolsPanel();
        WinNotch.Capsule.CompactTab? route=null;
        var home=new WinNotch.Widgets.Home(data,tools,player,tab=>route=tab,_=>{},provider,()=>{});
        home.ShowSonyCodec("AAC");
        foreach(var slider in new[]{home.Volume,home.Brightness})
        {
            Check(!slider.IsEnabled && slider.Cursor==System.Windows.Input.Cursors.Arrow,"unavailable Home slider does not suggest interaction");
            slider.IsEnabled=true;
            Check(slider.Cursor==System.Windows.Input.Cursors.Hand&&slider.ForceCursor,"enabled Home slider uses hand cursor");
            slider.IsEnabled=false;
        }
        foreach(var card in new[]{home.Quota,home.Timer,home.Forecast})
        {
            card.ApplyTemplate();
            if (!SystemParameters.ClientAreaAnimation) continue;
            var pressed=card.Template.Triggers.OfType<Trigger>().Single(t=>t.Property==System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty);
            Check(card.ClickMode==ClickMode.Release && pressed.EnterActions.Count==1 && pressed.ExitActions.Count==1,"home card press and release animate, action on release");
        }
        var quotaFace=home.Quota.Content;
        var petFace=home.PetButton.Content;
        home.PetButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Check(home.PetButton.Content!=petFace && home.Quota.Content==quotaFace && route==null,"pet toggles separately from the facts");
        home.PetButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Check(home.PetButton.Content==petFace,"pet toggles back immediately");
        home.Quota.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Check(route==WinNotch.Capsule.CompactTab.Codex && home.Quota.Content==quotaFace,"quota opens existing usage without shifting facts");
        home.Measure(new System.Windows.Size(450,304));
        home.Arrange(new Rect(0,0,450,304));
        Check(home.SonyControl.Content is SonyQuick { Visibility:Visibility.Visible } && home.HomeGrid.RowDefinitions[5].ActualHeight>=23,"home retains volume and brightness with Ambient controls");
        home.UpdateLayout();
        var sonyBounds = new Rect(home.SonyBlock.TranslatePoint(new System.Windows.Point(),home),new System.Windows.Size(home.SonyBlock.ActualWidth,home.SonyBlock.ActualHeight));
        var volumeBounds = new Rect(home.SoundRow.TranslatePoint(new System.Windows.Point(),home),new System.Windows.Size(home.SoundRow.ActualWidth,home.SoundRow.ActualHeight));
        var lightBounds = new Rect(home.LightRow.TranslatePoint(new System.Windows.Point(),home),new System.Windows.Size(home.LightRow.ActualWidth,home.LightRow.ActualHeight));
        Check(home.Mixer.ActualWidth>=24&&home.Light.ActualWidth>=24&&home.Mixer.ToolTip!=null&&home.Light.ToolTip!=null&&home.Volume.ActualWidth>50&&home.Brightness.ActualWidth>50&&volumeBounds.Top>=sonyBounds.Bottom-.5&&lightBounds.Top>=volumeBounds.Bottom-.5,"compact Home separates labeled system slider icons from the Sony control");
        // Screenshot the actual compact/player entry points with synthetic data,
        // along with the detached settings sections.
        void Capture(FrameworkElement element,string filename,int width,int height)
        {
            element.Measure(new System.Windows.Size(width,height));
            element.Arrange(new Rect(0,0,width,height));
            element.UpdateLayout();
            var bitmap=new RenderTargetBitmap(width,height,96,96,System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(element);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream=File.Create("artifacts/"+filename);png.Save(stream);
        }
        player.ShowVolume(new WinNotch.Audio.VolumeState(.55f,false,true));
        home.UpdateVolume(new WinNotch.Audio.VolumeState(.55f,false,true));
                home.Play.ApplyTemplate();
        var playFace=(System.Windows.Shapes.Ellipse)home.Play.Template.FindName("PlayFace",home.Play);
        Check(player.Toggle.Foreground is System.Windows.Media.SolidColorBrush playAccent &&
            home.PlayGlyph.Fill is System.Windows.Media.SolidColorBrush ink && ink.Color.R<32 &&
            playFace.Fill is System.Windows.Media.SolidColorBrush face && face.Color.R>230 &&
            playAccent.Color==((System.Windows.Media.SolidColorBrush)app.FindResource("Accent")).Color,
            "Home has a dark play glyph on white circular control and Player retains selected accent");
        foreach(var slider in new[]{player.Volume,home.Volume})
        {
            slider.ApplyTemplate();slider.UpdateLayout();
            var rail=(SliderRail)slider.Template.FindName("ValueRail",slider);
            Check(Math.Abs(rail.Value-.55)<.001,"actual slider template tracks 55 percent");
            var bitmap=new RenderTargetBitmap((int)Math.Ceiling(rail.ActualWidth),(int)Math.Ceiling(rail.ActualHeight),96,96,System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(rail);
            byte[] left=new byte[4],right=new byte[4];int y=bitmap.PixelHeight/2;
            bitmap.CopyPixels(new Int32Rect(bitmap.PixelWidth*4/10,y,1,1),left,4,0);
            bitmap.CopyPixels(new Int32Rect(bitmap.PixelWidth*7/10,y,1,1),right,4,0);
            Check(left[0]+left[1]+left[2]>right[0]+right[1]+right[2]+80,"rendered slider fill matches value");
        }
        Capture(player,"sony-player-polish.png",392,(int)player.Height);
        Capture(home,"sony-home-polish.png",450,304);
        using var page=new SonyPage(provider);
        for(int i=0;i<3;i++)
        {
            page.SelectSection(i);
            page.InvalidateMeasure();
            page.Measure(new System.Windows.Size(380,double.PositiveInfinity));
            page.Arrange(new Rect(new System.Windows.Point(),page.DesiredSize));page.UpdateLayout();
            var bitmap=new RenderTargetBitmap(380,(int)Math.Ceiling(page.ActualHeight),96,96,System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(page);
            var png=new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
            using(var stream=File.Create($"artifacts/sony-page-test-{i}.png"))png.Save(stream);
        }
        Console.WriteLine($"Sony multipoint height {page.ActualHeight:F0} extent {page.DetailScroller.ExtentHeight:F0}");
        Check(page.ActualHeight<600,"multipoint screen bounded");
        page.SelectSection(0);
        page.Measure(new System.Windows.Size(820,double.PositiveInfinity));
        page.Arrange(new Rect(0,0,820,page.DesiredSize.Height));
        Console.WriteLine($"Sony wide page desired height {page.DesiredSize.Height:F0}");
        Capture(page,"sony-page-wide.png",820,(int)Math.Ceiling(page.DesiredSize.Height));
        Check(page.DesiredSize.Height<=639,"wide settings fit two columns without scrolling at desktop size");
        field.SetValue(provider,state with{BackgroundMusic=true});
        typeof(SonyPage).GetMethod("Render",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.DeclaredOnly)!.Invoke(page,null);
        page.Measure(new System.Windows.Size(820,double.PositiveInfinity));page.Arrange(new Rect(0,0,820,page.DesiredSize.Height));
        Check(page.DesiredSize.Height<=639,"wide settings also fit when Background Music adds room options");
        field.SetValue(provider,state);
        page.SelectSection(1);
        page.Measure(new System.Windows.Size(820,639));page.Arrange(new Rect(0,0,820,639));page.UpdateLayout();
        Check(page.DetailScroller.ScrollableHeight<1 && page.DetailScroller.ComputedVerticalScrollBarVisibility==Visibility.Collapsed,"desktop equalizer does not scroll when content fits");
        page.Measure(new System.Windows.Size(380,300));page.Arrange(new Rect(0,0,380,300));page.UpdateLayout();
        var headerPosition=page.Header.TranslatePoint(new System.Windows.Point(),page);
        Check(page.DetailScroller.ScrollableHeight>0 && page.DetailScroller.ComputedVerticalScrollBarVisibility==Visibility.Visible,"small viewport scrolls only Sony details");
        page.DetailScroller.ScrollToEnd();page.UpdateLayout();
        Check(page.Header.TranslatePoint(new System.Windows.Point(),page)==headerPosition,"Sony header remains fixed during detail scrolling");
        Check(WinNotch.Capsule.SonyPageSize(1920,1080)==new System.Windows.Size(850,710)&&WinNotch.Capsule.SonyPageSize(800,600)==new System.Windows.Size(736,536),"Sony page fits work area and scales down");
        Check(quick.TransparencyButton.Background is System.Windows.Media.SolidColorBrush accent && accent.Color==((System.Windows.Media.SolidColorBrush)app.FindResource("Accent")).Color,"selected Sony mode uses app accent");
        var shell=new WinNotch.Capsule(Path.Combine("artifacts","sony-shell-test"),dismissOnOutsideClick:false);
        field.SetValue(shell.Sony,state);
        typeof(SonyHeadphoneProvider).GetField("adapter",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.SetValue(shell.Sony,"010203040506");
        typeof(SonyHeadphoneProvider).GetField("output",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.SetValue(shell.Sony,"WH-1000XM6");
        shell.Configure(new WinNotch.Settings.Preferences(ShowCollapsedCodec:false));
        Check(shell.CollapsedCodec==null&&shell.MiniCodec.Visibility==Visibility.Collapsed&&shell.Sony.OutputCodec=="AAC","collapsed codec can be hidden without disabling headset codec");
        shell.Configure(new WinNotch.Settings.Preferences(ShowCollapsedCodec:true));
        Check(shell.CollapsedCodec=="AAC"&&shell.MiniCodec.Visibility==Visibility.Visible,"collapsed codec can be enabled again");
        var settings=new WinNotch.Settings.Options(new WinNotch.Settings.Preferences(ShowCollapsedCodec:false));
        Check(settings.CollapsedCodec.IsChecked==false,"codec switch reflects saved preference");
        Check(settings.BatteryThreshold.Value==20,"battery threshold defaults to 20 percent");
        var configuredThreshold=new WinNotch.Settings.Options(new WinNotch.Settings.Preferences(LowBatteryThreshold:35));
        Check(configuredThreshold.BatteryThreshold.Value==35,"battery threshold setting reflects saved preference");
        shell.OpenPage("Sony",new SonyPage(provider));
        Check(shell.PageOpen&&shell.Page.Width==850&&shell.Body.Height==762&&shell.Height==shell.Body.Height&&!shell.OutsideHookActive,"actual Sony host expands without displaying or capturing input");
        shell.ClosePage();
        Check(!shell.PageOpen&&shell.Page.Width==408&&shell.Body.Height==376&&shell.Height==376,"closing Sony restores normal capsule host size");
        shell.Close();
        field.SetValue(provider,state with{Ready=false,Connected=false});
        quick.Render();
        Check(quick.Visibility==Visibility.Collapsed,"quick controls after disconnect");
        app.Shutdown();
    }
}
