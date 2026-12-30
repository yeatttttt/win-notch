using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WinNotch;
using WinNotch.Settings;
using WinNotch.Integration;
using WinNotch.Widgets;
using WinNotch.Windowing;
using static WinNotch.Capsule;
using Application=System.Windows.Application;
using Button=System.Windows.Controls.Button;

internal static class SectionCoreCheck
{
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    static void Check(bool ok,string label)
    {
        if(!ok)throw new Exception("Section-first: "+label);
        Console.WriteLine("OK section-first "+label);
    }
    static T Field<T>(object source,string name)=>
        (T)source.GetType().GetField(name,Hidden)!.GetValue(source)!;
    static void SetProperty(object source,string name,object? value)=>
        source.GetType().GetProperty(name,Hidden|BindingFlags.Public)!.SetValue(source,value);
    static double Width(Capsule shell)=>Field<WinNotch.Animation.Spring>(shell,"width").Target;
    static void Fold(Capsule shell){if(shell.Expanded)shell.Toggle();}

     static void CheckPreferenceRace()
    {
        var temp=Directory.CreateTempSubdirectory("WinNotch-settings-race-");
        string file=Path.Combine(temp.FullName,"settings.json");
        using var entered=new System.Threading.ManualResetEventSlim();
        using var release=new System.Threading.ManualResetEventSlim();
        try
        {
            var baseline=new Preferences(City:"old city",Position:new("old display",DockEdge.Top,false),
                PinnedHome:HomeWidgets.Music,LastSection:CompactTab.System,Density:CollapsedDensity.Standard);
            // A pre-palette file keeps its explicit background/accent; no migration writes on read.
            File.WriteAllText(file,"{\"Accent\":4,\"Theme\":1}");
            var legacy=Preferences.LoadFile(file);
            Check(legacy.Palette==VisualPalette.Classic&&legacy.Accent==4&&legacy.Theme==1&&File.ReadAllText(file)=="{\"Accent\":4,\"Theme\":1}","old JSON loads original appearance without palette migration or rewrite");
            // Seed only the synthetic file. No production settings/registry calls.
            Preferences.QueueFileUpdate(file,_=>baseline).GetAwaiter().GetResult();
            var first=Preferences.QueueFileUpdate(file,p=>
            {
                entered.Set();
                if(!release.Wait(TimeSpan.FromSeconds(5)))throw new TimeoutException("Fixture write timeout");
                return p with{City="first city"};
            });
            Check(entered.Wait(TimeSpan.FromSeconds(5)),"concurrent settings fixture holds first write before later requests");
            var recording=Preferences.QueueFileUpdate(file,p=>Preferences.PatchRecording(p,false,true,1440,30,18));
            var last=Preferences.QueueFileUpdate(file,p=>p with{LastSection=CompactTab.Calendar});
            var move=Preferences.QueueFileUpdate(file,p=>Preferences.PatchPosition(p,new("new display",DockEdge.Right,false),true,false));
            var pins=Preferences.QueueFileUpdate(file,p=>p with{PinnedHome=HomeWidgets.Sony|HomeWidgets.Volume});
            // Deliberately stale dialog snapshot: unrelated runtime fields retain
            // their old values. Only explicit density/tabs/lock should be applied.
            var edited=baseline with
            {
                Density=CollapsedDensity.Compact,SectionHiddenTabs=1<<(int)CompactTab.Weather,StartupSection=CompactTab.Player,
                CollapsedMediaTitle=false,Position=baseline.Position! with{Locked=true},Palette=VisualPalette.Impulse,
                City="stale city",RecordMic=false,LastSection=CompactTab.Codex,PinnedHome=HomeWidgets.Timer
            };
            var options=Preferences.QueueFileUpdate(file,p=>Preferences.MergeOptions(p,baseline,edited));
            var laterCity=Preferences.QueueFileUpdate(file,p=>p with{City="latest city"});
            var laterMove=Preferences.QueueFileUpdate(file,p=>Preferences.PatchPosition(p,new("later display",DockEdge.Bottom,false),true,false));
            release.Set();
            Task.WhenAll(first,recording,last,move,pins,options,laterCity,laterMove).GetAwaiter().GetResult();
            var actual=Preferences.LoadFile(file);
            Check(actual.City=="latest city"&&actual.RecordSystem==false&&actual.RecordMic&&actual.VideoHeight==1440&&
                actual.VideoFps==30&&actual.VideoMbps==18&&actual.LastSection==CompactTab.Calendar&&
                actual.PinnedHome==(HomeWidgets.Sony|HomeWidgets.Volume),
                "ordered city/recording/last/pins updates survive a stale dialog snapshot");
            Check(actual.Position==new DockPosition("later display",DockEdge.Bottom,true)&&actual.Density==CollapsedDensity.Compact&&
                actual.SectionHiddenTabs==(1<<(int)CompactTab.Weather)&&actual.StartupSection==CompactTab.Player&&!actual.CollapsedMediaTitle&&actual.Palette==VisualPalette.Impulse,
                "explicit options survive later placement/city writes; move does not undo lock");
            // Another stale dialog changes only accent; do not overwrite a newer
            // density/hidden configuration simply because it was in the old draft.
            var accent=baseline with{Accent=4};
            var untouched=Preferences.QueueFileUpdate(file,p=>Preferences.MergeOptions(p,baseline,accent)).GetAwaiter().GetResult();
            Check(untouched.Accent==4&&untouched.Density==CollapsedDensity.Compact&&untouched.SectionHiddenTabs==actual.SectionHiddenTabs&&
                untouched.Position==actual.Position&&untouched.Palette==VisualPalette.Impulse,"unchanged dialog fields preserve newer settings including palette");
            var newerLock=actual with{Position=actual.Position! with{Locked=false}};
            var memory=Preferences.MergeOptions(newerLock,baseline,edited,applyLock:false);
            Check(memory.Position==newerLock.Position&&memory.LastSection==actual.LastSection&&memory.City==actual.City,
                "late in-memory completion cannot restore stale runtime lock/position/last/city");
            var broken=Preferences.QueueFileUpdate(file,_=>throw new IOException("Synthetic failure"));
            var after=Preferences.QueueFileUpdate(file,p=>p with{LastSection=CompactTab.Devices});
            bool sawFailure=false;try{broken.GetAwaiter().GetResult();}catch(IOException){sawFailure=true;}
            Check(sawFailure&&after.GetAwaiter().GetResult().LastSection==CompactTab.Devices&&
                Preferences.LoadFile(file).Density==CollapsedDensity.Compact&&!File.Exists(file+".tmp"),
                "failed write reports error without poisoning ordered queue or undoing prior settings");
            var good=Preferences.LoadFile(file);
            foreach(string malformed in new[]{"{\"City\":","null"})
            {
                var bytes=System.Text.Encoding.UTF8.GetBytes(malformed);
                File.WriteAllBytes(file,bytes);
                bool called=false,failed=false;
                try
                {
                    Preferences.QueueFileUpdate(file,p=>{called=true;return p with{LastSection=CompactTab.Codex};}).GetAwaiter().GetResult();
                }
                catch(Exception ex) when(ex is JsonException or InvalidDataException){failed=true;}
                Check(failed&&!called&&File.ReadAllBytes(file).SequenceEqual(bytes)&&!File.Exists(file+".tmp"),
                    "strict merge rejects malformed or null settings without modifying original bytes");
            }
            var directory=temp.CreateSubdirectory("not a file");
            bool unreadableFailed=false;
            try { Preferences.QueueFileUpdate(directory.FullName,p=>p with{City="must not write"}).GetAwaiter().GetResult(); }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){unreadableFailed=true;}
            Check(unreadableFailed&&Directory.Exists(directory.FullName)&&!File.Exists(directory.FullName+".tmp"),
                "unreadable settings source is not treated as missing");
            File.WriteAllText(file,JsonSerializer.Serialize(good));
            var recovered=Preferences.QueueFileUpdate(file,p=>p with{LastSection=CompactTab.Weather}).GetAwaiter().GetResult();
            Check(recovered.LastSection==CompactTab.Weather&&recovered.City==good.City&&recovered.Density==good.Density&&
                recovered.Position==good.Position,"strict merge queue resumes after valid settings restored");
            var fresh=Path.Combine(temp.FullName,"fresh","settings.json");
            var created=Preferences.QueueFileUpdate(fresh,p=>p with{City="new fixture"}).GetAwaiter().GetResult();
            Check(created.City=="new fixture"&&created.Compact&&created.Style==CapsuleStyle.Notch&&File.Exists(fresh),
                "only genuinely missing file starts with first-run defaults");

        }
        finally
        {
            release.Set();
            try{Preferences.FlushWrites().GetAwaiter().GetResult();}catch{}
            temp.Delete(true);
        }
    }

    internal static void Run(params Action[] viewChecks)
    {
        CheckPreferenceRace();
        ClipboardGroupMetadataCheck.RunModel();
        Check(SectionNavigation.Order.SequenceEqual(new[]{CompactTab.Codex,CompactTab.Player,CompactTab.System,CompactTab.Files,
            CompactTab.Devices,CompactTab.Weather,CompactTab.Notifications,CompactTab.Calendar,CompactTab.Tools,CompactTab.Mixer,CompactTab.Brightness}),
            "Parallel header uses approved section order without changing persisted enum IDs");
        AiUsageProviderCheck.Run();
        var old=JsonSerializer.Deserialize<Preferences>("""{"Compact":false,"ShowPlayerTab":false,"ShowCodexTab":false,"PinnedHome":17}""")!;
        Check(old.SectionFirst&&old.PinnedHome==(HomeWidgets.Music|HomeWidgets.Codex)&&
            !old.ShowPlayerTab&&!old.ShowCodexTab,"old preferences default experiment without erasing legacy pins/flags");
        var p=new Preferences(Compact:false,AutoClipboard:false,SectionFirst:true,PinnedHome:HomeWidgets.Music);
        Check(SectionStartupTabs(p,false).Contains(CompactTab.Player)&&SectionStartupTabs(p,false).Contains(CompactTab.Codex)&&
            !SectionStartupTabs(p,true).Contains(CompactTab.Home)&&!SectionTabVisible(p with{SectionHiddenTabs=1<<(int)CompactTab.Codex},CompactTab.Codex,false),
            "AI Usage stays reachable without installed Codex, honors explicit hide and excludes legacy Home");
        Check(SectionNavigation.Resolve(p,true,false,false)==CompactTab.System&&SectionNavigation.Resolve(p,true,true,false)==CompactTab.Codex&&
            SectionNavigation.Resolve(p,false,true,false)==CompactTab.Codex,
            "fresh implicit route uses only a ready provider, else System");
        Check(SectionNavigation.Resolve(p with{LastSection=CompactTab.Codex},true,false,false)==CompactTab.System&&
            SectionNavigation.Resolve(p with{StartupSection=CompactTab.Player},false,false,false)==CompactTab.System&&
            SectionNavigation.Resolve(p with{StartupSection=CompactTab.Player},false,false,true)==CompactTab.Player,"empty media and unready provider never become implicit empty startup");
        Check(!SectionTabVisible(p,CompactTab.Notifications,false)&&
            SectionTabVisible(p with{SectionHiddenTabs=0},CompactTab.Notifications,false)&&p.HiddenTabs==0&&p.SectionHiddenTabs==null,
            "Notifications default opt-in respects explicit mask without migrating legacy preferences");
        var hidden=p with{SectionHiddenTabs=1<<(int)CompactTab.Weather,LastSection=CompactTab.Calendar,Density=CollapsedDensity.Compact,
            CollapsedMediaTitle=false,CollapsedQuotaReset=false,CollapsedWeatherTemperature=false,CollapsedBatteryPercent=false,ShowCollapsedCodec=false};
        Check(JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(hidden))==hidden,"preferences roundtrip preserves startup, density, switches, codec and old pins");
        Check((p with{StartupSection=CompactTab.Home,LastSection=(CompactTab)999,Density=(CollapsedDensity)999}).Normalized()
            is {StartupSection:null,LastSection:null,Density:CollapsedDensity.Standard},"invalid persisted routes and density normalize without touching Home pins");

        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var temp=Directory.CreateTempSubdirectory("WinNotch-section-fixtures-");
        var shell=new Capsule(temp.FullName,dismissOnOutsideClick:false);
        try
        {
            // Inject only detached synthetic content; do not StartFeeds or show HWND.
            SetProperty(shell.Feeds,"CodexInstalled",false);
            shell.Configure(p);
            var visits=new System.Collections.Generic.List<CompactTab>();
            shell.SectionChanged+=visits.Add;
            shell.Toggle();
            Check(shell.Expanded&&shell.SectionFirstMode&&shell.SelectedTab==CompactTab.System&&
                shell.CurrentWidget is PerformancePage,"actual general expansion directly opens System");
            Check(Field<Button[]>(shell,"compactButtons")[(int)CompactTab.Codex].Visibility==Visibility.Visible&&
                Field<Button[]>(shell,"compactButtons")[(int)CompactTab.Codex].ToolTip?.ToString()==SectionTabName(CompactTab.Codex),
                "real AI Usage navigation label is available even with no installed provider");
            int priorVisits=visits.Count;
            Check(Field<Button[]>(shell,"compactButtons")[(int)CompactTab.Notifications].Visibility==Visibility.Collapsed,
                "fresh actual header hides Notifications");
            shell.Inbox.Add("Fixture warning");
            Fold(shell);shell.OpenCollapsedSection(CompactTab.Notifications);
            Check(shell.SelectedTab==CompactTab.Notifications&&shell.CurrentWidget is InboxPage&&
                shell.Inbox.Entries.Any(e=>e.Title=="Fixture warning")&&visits.Count==priorVisits&&
                Field<Button[]>(shell,"compactButtons")[(int)CompactTab.Notifications].Visibility==Visibility.Collapsed,
                "hidden Notifications direct warning route preserves actual inbox and does not change Last");
            shell.Configure(p with{SectionHiddenTabs=0});
            Check(Field<Button[]>(shell,"compactButtons")[(int)CompactTab.Notifications].Visibility==Visibility.Visible&&
                shell.Inbox.Entries.Any(e=>e.Title=="Fixture warning"),"explicit opt-in restores nav without deleting event history");
            shell.Configure(p);
            shell.ShowCompactTab(CompactTab.Codex,false);
            Check(shell.SelectedTab==CompactTab.Codex&&shell.CurrentWidget is UsagePage,"actual explicit AI Usage opens without CLI");
            Check(Field<Button[]>(shell,"compactButtons")[(int)CompactTab.Home]==null&&
                Field<Button>(shell,"compactCustomize").Visibility==Visibility.Collapsed,"no mandatory Home or pin action in real header");
            shell.ShowCompactTab(CompactTab.Calendar,false);
            Check(visits.Last()==CompactTab.Calendar,"explicit ordinary section updates Last");
            Fold(shell);shell.Toggle();
            Check(shell.SelectedTab==CompactTab.Calendar,"general reopen remembers last ordinary section");
            shell.Configure(hidden);
            Fold(shell);shell.OpenCollapsedSection(CompactTab.Weather);
            Check(shell.SelectedTab==CompactTab.Weather&&shell.CurrentWidget is WeatherPage&&
                Field<Button[]>(shell,"compactButtons")[(int)CompactTab.Weather].Visibility==Visibility.Collapsed&&
                Field<TextBlock>(shell,"compactContextLabel").Visibility==Visibility.Visible&&visits.Last()==CompactTab.Calendar,
                "explicit hidden collapsed widget opens honest page without changing nav or Last");
            Fold(shell);shell.Toggle();
            Check(shell.SelectedTab==CompactTab.Calendar,"hidden explicit route never becomes implicit startup");
            Fold(shell);
            SetProperty(shell.Feeds,"CodexInstalled",true);
            shell.Configure(p with{LastSection=null});
            shell.Toggle();
            Check(shell.SelectedTab==CompactTab.System,"provider installed but data unavailable does not open empty Codex");
            Fold(shell);
            SetProperty(shell.Feeds,"Limits",new CodexLimits.Window[]{new(73,300,DateTimeOffset.Now.AddMinutes(40))});
            shell.Toggle();
            Check(shell.SelectedTab==CompactTab.Codex&&shell.CurrentWidget is UsagePage,"actual ready Codex direct startup");
            Fold(shell);SetProperty(shell.Feeds,"CodexInstalled",false);SetProperty(shell.Feeds,"Limits",Array.Empty<CodexLimits.Window>());
            shell.Configure(p with{StartupSection=CompactTab.Player});
            shell.Toggle();
            Check(shell.SelectedTab==CompactTab.System,"actual no media skips selected implicit Player");
            Fold(shell);shell.OpenCollapsedSection(CompactTab.Player);
            Check(shell.SelectedTab==CompactTab.Player&&shell.CurrentWidget is Viewbox,"explicit Player opens even with no track");
            Fold(shell);

            // Actual collapsed reading graph with synthetic values and no hardware source.
            var readings=new Readings(shell.Feeds){Height=30,VerticalAlignment=VerticalAlignment.Top};
            typeof(Capsule).GetField("readings",Hidden)!.SetValue(shell,readings);
            shell.Body.Children.Insert(0,readings);
            SetProperty(shell.Feeds,"CodexInstalled",true);
            SetProperty(shell.Feeds,"Limits",new CodexLimits.Window[]{new(61,300,DateTimeOffset.Now.AddMinutes(35))});
            SetProperty(shell.Feeds,"Weather",new Forecast("Fixture city",-9,3,7,60,[]));
            shell.Feeds.RecordDeviceCharges([new("critical","Fixture 1",4,1),new("ordinary","Fixture 2",12,2),new("third","Fixture 3",17,3)]);
            shell.CapsuleMode=CapsuleStyle.Notch;
            shell.Playing=true;shell.Caption.Text=new string('W',80);
            var all=p with{Strip=StripWidgets.All,Density=CollapsedDensity.Detailed};
            shell.Configure(all);shell.UpdateShape();
            double detailed=Width(shell),resetLead=readings.LeadingWidth;
            Check(detailed>0&&readings.VisibleBatteryAlerts==3,"detailed preset preserves three live alerts");
            shell.Configure(all with{Density=CollapsedDensity.Compact});shell.UpdateShape();
            double compact=Width(shell);
            Check(compact<detailed&&readings.VisibleBatteryAlerts==3,"compact reduces actual width without losing enabled alerts");
            shell.Configure(all with{Density=CollapsedDensity.Standard});shell.UpdateShape();
            double standard=Width(shell);
            Check(standard>compact&&standard<detailed,"S/M/L use information detail, not larger spacing");
            var presets=Enum.GetValues<CollapsedDensity>().Select(d=>CollapsedLayout.For(d,true)).ToArray();
            Check(presets.All(d=>d.Outer==44&&d.Group==8&&d.Inner==4),"all Parallel presets share fixed outer/group/inner spacing");
            shell.Configure(all with{Density=CollapsedDensity.Standard,CollapsedMediaTitle=false,CollapsedQuotaReset=false,
                CollapsedBatteryPercent=false,CollapsedWeatherTemperature=false});
            shell.UpdateShape();double labelsOff=Width(shell);
            Check(labelsOff<standard&&readings.LeadingWidth<resetLead&&shell.Caption.Visibility==Visibility.Collapsed,
                "disabled details release measured space instead of leaving blank slots");
            var badges=Field<StackPanel>(readings,"batteries");
            Check(Find<TextBlock>(badges).Any(t=>t.Text=="4%")&&!Find<TextBlock>(badges).Any(t=>t.Text=="12%")&&
                badges.Children.Count==3,"critical level remains readable while optional percentages disappear");
            var forecast=Field<TextBlock>(readings,"weather");
            Check(!forecast.Text.Contains("-9")&&forecast.ToolTip?.ToString()?.Contains("-9")==true,"hidden temperature remains available via tooltip");
            Check(Field<TextBlock>(readings,"time").Tag is CompactTab.Calendar,"clock explicit route opens Calendar");
            shell.Playing=false;shell.UpdateShape();
            Check(Width(shell)<labelsOff,"no media frees its slot");
            var beforeAlerts=Width(shell);
            shell.Feeds.RecordDeviceCharges([]);readings.Update();shell.UpdateShape();
            Check(readings.VisibleBatteryAlerts==0&&Width(shell)<beforeAlerts,"no alerts frees its slot");

            SetProperty(shell.Tools,"Active",true);shell.LiveTime.Text="25:00";shell.UpdateShape();
            Check(shell.Live.Visibility==Visibility.Visible,"active enabled timer remains visible in compact preset");
            double running=Width(shell);shell.ShowRecording(true,false);
            int stopRequests=0;shell.RecordRequested+=()=>stopRequests++;
            Check(shell.RecordingStop.Visibility==Visibility.Visible&&Width(shell)>=running+31,"REC stop remains explicit and gets own width");
            foreach(var scale in new[]{1.0,1.25,1.5})
            {
                VisualTreeHelper.SetRootDpi((Visual)shell.Content,new DpiScale(scale,scale));
                shell.PlaceDock(new Display("Fixture",new System.Drawing.Rectangle(0,0,1080,1920),true));
                foreach(var edge in Enum.GetValues<DockEdge>())
                {
                    shell.SetDock(new DockPosition("Fixture",edge,true));shell.UpdateShape();
                    bool side=edge is DockEdge.Left or DockEdge.Right;
                    Check(double.IsFinite(Width(shell))&&Width(shell)>0&&shell.RecordingStop.Visibility==Visibility.Visible&&
                        (side?Field<TextBlock>(readings,"sideTimer").Visibility==Visibility.Visible:shell.Live.Visibility==Visibility.Visible),
                        $"enabled timer and REC remain on {edge} {scale:P0}");
                    CheckRecordingMask(shell,scale,edge);
                }
            }
            shell.SetDock(new DockPosition("Fixture",DockEdge.Top,true));
            shell.SetGameActive(true);
            Check(shell.RecordingStop.Visibility==Visibility.Collapsed&&!shell.RecordingStop.IsHitTestVisible&&
                shell.RecordingIndicator.Visibility==Visibility.Visible&&!shell.RecordingIndicator.IsHitTestVisible&&
                shell.RecordingIndicatorLabel.Text.Contains(Ui.Pick("трей","tray"))&&
                !shell.RecordingIndicatorLabel.Text.Contains("Ctrl+Shift+F9"),
                "click-through game recording shows passive truthful tray stop route");
            shell.RecordingStop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(stopRequests==0,"game click-through cannot invoke impossible stop action");
            shell.ShowRecording(true,true); // synthetic registration state only
            Check(shell.RecordingIndicatorLabel.Text.Contains("Ctrl+Shift+F9")&&
                System.Windows.Automation.AutomationProperties.GetName(shell.RecordingIndicatorLabel).Contains("Ctrl+Shift+F9"),
                "registered shortcut appears visually and in passive REC accessibility");
            shell.SetGameActive(false);shell.UpdateShape();
            Check(shell.RecordingIndicator.Visibility==Visibility.Collapsed&&shell.RecordingStop.Visibility==Visibility.Visible&&
                shell.RecordingStop.IsHitTestVisible,"leaving game restores actual clickable stop");
            shell.RecordingStop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(stopRequests==1,"ordinary stop uses the existing record action exactly once");
            shell.ShowRecording(false,false);SetProperty(shell.Tools,"Active",false);
            shell.SetDock(new DockPosition("Fixture",DockEdge.Top,true));
            shell.Configure(all with{Strip=StripWidgets.None,Density=CollapsedDensity.Compact,LowBatteryThreshold=0});
            shell.UpdateShape();
            Check(Width(shell)<=144&&readings.VisibleBatteryAlerts==0&&shell.Live.Visibility==Visibility.Collapsed,
                "empty compact strip has no reserved media, timer or alert slot");
            shell.Configure(p with{SectionFirst=false,Compact=true,PinnedHome=HomeWidgets.Music});
            shell.ShowCompactTab(CompactTab.Home,false);
            Check(!shell.SectionFirstMode&&shell.CurrentWidget is Home h&&h.Pinned==HomeWidgets.Music,"rollback restores legacy Home and its unchanged pins");
            foreach(var check in viewChecks)check();
        }
        finally
        {
            shell.Tools.Dispose();shell.StopFeeds();shell.Close();app.Shutdown();temp.Delete(true);
        }
    }

    static void CheckRecordingMask(Capsule shell,double scale,DockEdge edge)
    {
        foreach(string name in new[]{"width","height","radius","attachment","compact","reveal"})
            Field<WinNotch.Animation.Spring>(shell,name).Advance(2);
        typeof(Capsule).GetMethod("DrawMask",Hidden)!.Invoke(shell,null);
        shell.Body.Measure(new System.Windows.Size(shell.Body.Width,shell.Body.Height));
        shell.Body.Arrange(new Rect(0,0,shell.Body.Width,shell.Body.Height));
        shell.Body.UpdateLayout();
        var button=shell.RecordingStop;
        var center=button.TranslatePoint(new System.Windows.Point(button.ActualWidth/2,button.ActualHeight/2),shell.Body);
        Check(button.ActualWidth>=26&&button.ActualHeight>=26&&button.IsHitTestVisible&&shell.Body.Clip.FillContains(center),
            $"actual recording stop hit target inside mask on {edge} {scale:P0}");
    }

    static System.Collections.Generic.IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T match)yield return match;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
}
