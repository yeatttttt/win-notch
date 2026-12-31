using Microsoft.Win32;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace WinNotch.Settings;

internal enum DockEdge { Top, Right, Bottom, Left }
internal sealed record DockPosition(string Monitor = "", DockEdge Edge = DockEdge.Top, bool Locked = false);

internal enum CapsuleStyle { Island, Notch }
internal enum CollapsedDensity { Compact, Standard, Detailed }
internal enum VisualPalette { Classic, Impulse }

[Flags]
internal enum GameMetrics { None=0, Cpu=1, Gpu=2, Ram=4, Clock=8, Battery=16, Vram=32, Performance=Cpu|Gpu|Ram|Vram, All=Performance|Clock|Battery }
internal enum GameOverlayAnchor { TopLeft=0, TopCenter=1, TopRight=2 }

[Flags]
internal enum HomeWidgets { None=0, Music=1, Volume=2, Brightness=4, Sony=8, Codex=16, Timer=32, Weather=64, System=128, Devices=256, Default=Music|Volume|Brightness|Sony|Codex|Timer|Weather, All=Default|Devices }
[Flags]
internal enum StripWidgets
{
    None = 0, Codex = 1, Cpu = 2, Gpu = 4, Ram = 8, Player = 16, Timer = 32, Devices = 64, Weather = 128, Clock = 256,
    Performance = Cpu | Gpu | Ram,
    All = Codex | Performance | Player | Timer | Devices | Weather | Clock
}

internal sealed record Preferences(bool Fullscreen = true, bool Visualizer = true, bool Alerts = true,
    bool HoverToOpen = true, CapsuleStyle Style = CapsuleStyle.Island, bool Compact = false, int Accent = 6,
    bool GameOverlay = false, GameMetrics Metrics = GameMetrics.Performance, string Games = "", string GameShortcut = "Alt+=",
    bool English = false, int Theme = 0, string City = "", int HiddenTabs = 0, bool AutoClipboard = true, DockPosition? Position = null,
    StripWidgets Strip = StripWidgets.All, bool RecordSystem = true, bool RecordMic = false,
    int VideoHeight = 1080, int VideoFps = 60, int VideoMbps = 14, bool ShowCollapsedCodec = true, int LowBatteryThreshold = 20, bool ShowPlayerTab = false, bool ShowCodexTab = false, HomeWidgets PinnedHome = HomeWidgets.Default,
    bool SectionFirst = true, int? SectionHiddenTabs = null, Capsule.CompactTab? StartupSection = null,
    Capsule.CompactTab? LastSection = null, CollapsedDensity Density = CollapsedDensity.Standard,
    bool CollapsedMediaTitle = true, bool CollapsedQuotaReset = true, bool CollapsedWeatherTemperature = true, bool CollapsedBatteryPercent = true,
    VisualPalette Palette = VisualPalette.Classic, Widgets.PinnedUtility PinnedUtility = Widgets.PinnedUtility.Timer,
    GameOverlayAnchor GameAnchor = GameOverlayAnchor.TopCenter, bool CodexRecoveryNotifications = true)
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static string FileName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinNotch", "settings.json");
    internal static string ProfileSettingsFile=>FileName;
    static string Launch => $"\"{Environment.ProcessPath}\"";

    // Normal startup chooses the supported user workspace without rewriting
    // legacy settings bytes or weakening strict read/merge failure checks.
    internal static Preferences Load()=>LoadRuntimeFile(FileName);
    internal static Preferences LoadRuntimeFile(string file)=>LoadFile(file).RuntimeProjection();
    internal Preferences RuntimeProjection()=>this with{SectionFirst=true,Compact=true,Palette=VisualPalette.Classic};
    internal static Task<Preferences> ReadCurrentStrictAsync()=>Task.Run(()=>{lock(SaveLock)return ReadForMerge(FileName);});

    static Preferences Defaults()=>new(Style:CapsuleStyle.Notch,Compact:true,Accent:6);

    internal static Preferences LoadFile(string file)
    {
        try { return ReadForMerge(file); }
        catch (Exception ex) { Trace.TraceWarning(ex.Message); return Defaults(); }
    }

    // A read failure is not a missing file. The startup UI may use fallback
    // defaults, but an automatic preference patch must never overwrite
    // existing malformed, temporarily unreadable, or null JSON.
    static Preferences ReadForMerge(string file)
    {
        string json;
        try { json=File.ReadAllText(file); }
        catch(FileNotFoundException){return Defaults();}
        catch(DirectoryNotFoundException){return Defaults();}
        return (JsonSerializer.Deserialize<Preferences>(json) ??
            throw new InvalidDataException("Settings JSON must contain a preferences object.")).Normalized();
    }

    internal Preferences Normalized() => this with
    {
        PinnedHome=PinnedHome & HomeWidgets.All,
        Metrics=Metrics & GameMetrics.All,
        GameAnchor=Enum.IsDefined(GameAnchor)?GameAnchor:GameOverlayAnchor.TopCenter,
        StartupSection=StartupSection is Capsule.CompactTab startup && SectionNavigation.IsRoute(startup)? startup : null,
        LastSection=LastSection is Capsule.CompactTab last && SectionNavigation.IsRoute(last)? last : null,
        Density=Enum.IsDefined(Density)?Density:CollapsedDensity.Standard,
        Palette=Enum.IsDefined(Palette)?Palette:VisualPalette.Classic,
        PinnedUtility=Widgets.ToolsPanel.IsPinnable(PinnedUtility)?PinnedUtility:Widgets.PinnedUtility.Timer
    };

    internal static bool Startup()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return string.Equals(key?.GetValue("WinNotch") as string, Launch, StringComparison.OrdinalIgnoreCase);
    }

    static readonly object SaveLock = new(), QueueLock = new();
    static Task saveTail=Task.CompletedTask;

    // All settings writes are ordered field patches, not stale snapshots.
    // Failed writes do not poison the queue; their own Tasks report failure.
    internal static Task<Preferences> QueueFileUpdate(string file,Func<Preferences,Preferences> patch,bool? startup=null)
    {
        lock(QueueLock)
        {
            var next=saveTail.ContinueWith(_=>
            {
                lock(SaveLock)
                {
                    var merged=patch(ReadForMerge(file)).Normalized();
                    merged.SaveCore(file,startup);
                    return merged;
                }
            },System.Threading.CancellationToken.None,TaskContinuationOptions.None,TaskScheduler.Default);
            saveTail=next;
            return next;
        }
    }

    static Task<Preferences> QueueUpdate(Func<Preferences,Preferences> patch,bool? startup=null)=>QueueFileUpdate(FileName,patch,startup);
    internal static Task FlushWrites(){lock(QueueLock)return saveTail;}

    internal static Task<Preferences> SavePositionAsync(DockPosition position,bool placement,bool locked)=>
        QueueUpdate(p=>PatchPosition(p,position,placement,locked));

    internal static Preferences PatchPosition(Preferences current,DockPosition position,bool placement,bool locked)
    {
        var old=current.Position??new();
        return current with
        {
            Position=old with
            {
                Monitor=placement?position.Monitor:old.Monitor,
                Edge=placement?position.Edge:old.Edge,
                Locked=locked?position.Locked:old.Locked
            }
        };
    }

    internal static Task<Preferences> SaveLastSectionAsync(Capsule.CompactTab tab)=>
        QueueUpdate(p=>SectionNavigation.IsRoute(tab)?p with{LastSection=tab}:p);
    internal static Task<Preferences> SavePinnedUtilityAsync(Widgets.PinnedUtility pin)=>
        QueueUpdate(p=>PatchPinnedUtility(p,pin));
    internal static Preferences PatchPinnedUtility(Preferences p,Widgets.PinnedUtility pin)=>
        Widgets.ToolsPanel.IsPinnable(pin)?p with{PinnedUtility=pin}:p;
    internal static Task<Preferences> SaveHomePinsAsync(HomeWidgets pins)=>
        QueueUpdate(p=>p with{PinnedHome=pins & HomeWidgets.All});
    internal static Task<Preferences> SaveCityAsync(string city)=>QueueUpdate(p=>p with{City=city});
    internal static Preferences PatchCityIfUnchanged(Preferences current,string expected,string desired)
    {
        desired=desired.Trim();if(desired.Length>100||desired.Any(char.IsControl))throw new ArgumentException("Invalid forecast city query.");
        if(!string.Equals(current.City,expected,StringComparison.Ordinal)&&!string.Equals(current.City,desired,StringComparison.Ordinal))throw new SettingsConflictException("Forecast city changed elsewhere.");
        return current with{City=desired};
    }
    internal static Task<Preferences> SaveCityIfUnchangedAsync(string expected,string desired)=>QueueUpdate(p=>PatchCityIfUnchanged(p,expected,desired));
    internal static Task<Preferences> SaveRecordingAsync(bool system,bool microphone,int height,int fps,int mbps)=>
        QueueUpdate(p=>PatchRecording(p,system,microphone,height,fps,mbps));
    internal static Preferences PatchRecording(Preferences p,bool system,bool microphone,int height,int fps,int mbps)=>
        p with{RecordSystem=system,RecordMic=microphone,VideoHeight=height,VideoFps=fps,VideoMbps=mbps};

    internal Task<Preferences> SaveOptionsAsync(Preferences baseline,bool? startup)=>
        QueueUpdate(current=>MergeOptions(current,baseline,this),startup);
    internal Task<Preferences> SaveCheckedOptionsAsync(Preferences baseline,bool? startup=null)=>
        QueueUpdate(current=>MergeOptions(current,baseline,this,rejectConflicts:true),startup);

    internal sealed class SettingsConflictException(string message):IOException(message);
    internal static void VerifyCommittedOptionsStillCurrent(Preferences latest,Preferences before,Preferences desired)
    {
        // Retry applies a previously durable delta only if every edited field
        // still equals that durable desired value. Runtime-only/new unrelated
        // fields are preserved and do not manufacture a conflict.
        if(MergeOptions(latest,before,desired)!=latest)throw new SettingsConflictException("Saved settings changed before application retry.");
    }
    // Ordinary settings may be saved immediately after a deliberate edit.
    // Registry startup, history capture and global game hooks remain explicit;
    // the old layout rollback and dock lock also retain the explicit commit.
    internal static Preferences OrdinaryOptionsDraft(Preferences baseline,Preferences draft)=>MergeOptions(baseline,baseline,
        draft with{AutoClipboard=baseline.AutoClipboard,GameOverlay=baseline.GameOverlay,GameShortcut=baseline.GameShortcut,
            Games=baseline.Games,Metrics=baseline.Metrics,GameAnchor=baseline.GameAnchor,SectionFirst=baseline.SectionFirst,Compact=baseline.Compact,
            ShowPlayerTab=baseline.ShowPlayerTab,ShowCodexTab=baseline.ShowCodexTab,HiddenTabs=baseline.HiddenTabs,Position=baseline.Position},applyLock:false);

    // Used by the explicit independent Run-key action, never an ordinary patch.
    internal static Task<bool> SaveStartupIfUnchangedAsync(bool expected,bool desired)=>Task.Run(()=>
    {
        lock(SaveLock)
        {
            var actual=Startup();if(actual!=expected&&actual!=desired)throw new SettingsConflictException("Startup setting changed elsewhere.");
            if(actual==desired)return actual;
            using var key=Registry.CurrentUser.CreateSubKey(RunKey);
            if(desired)key.SetValue("WinNotch",Launch);else key.DeleteValue("WinNotch",false);
            if(Startup()!=desired)throw new IOException("Startup registration could not be verified.");
            return desired;
        }
    });

    // Compatibility for the separately compiled legacy Options source.
    // Integrated Options passes its real baseline to SaveOptionsAsync.
    internal void Save(bool startup)=>SaveOptionsAsync(Load(),startup).GetAwaiter().GetResult();

    // Only fields actually edited by the Options dialog are eligible.
    // City, recording, LastSection, Home/utility pins and placement are runtime
    // owned. The Options lock checkbox edits just the Locked member.
    internal static Preferences MergeOptions(Preferences current,Preferences baseline,Preferences edited,bool applyLock=true,bool rejectConflicts=false)
    {
        T Pick<T>(T latest,T before,T after)
        {
            var equal=System.Collections.Generic.EqualityComparer<T>.Default;
            if(equal.Equals(before,after))return latest;
            if(rejectConflicts&&!equal.Equals(latest,before)&&!equal.Equals(latest,after))throw new SettingsConflictException("The edited setting changed elsewhere.");
            return after;
        }
        var next=current with
        {
            Fullscreen=Pick(current.Fullscreen,baseline.Fullscreen,edited.Fullscreen),
            Visualizer=Pick(current.Visualizer,baseline.Visualizer,edited.Visualizer),
            Alerts=Pick(current.Alerts,baseline.Alerts,edited.Alerts),
            CodexRecoveryNotifications=Pick(current.CodexRecoveryNotifications,baseline.CodexRecoveryNotifications,edited.CodexRecoveryNotifications),
            HoverToOpen=Pick(current.HoverToOpen,baseline.HoverToOpen,edited.HoverToOpen),
            Style=Pick(current.Style,baseline.Style,edited.Style),
            Compact=Pick(current.Compact,baseline.Compact,edited.Compact),
            Accent=Pick(current.Accent,baseline.Accent,edited.Accent),
            GameOverlay=Pick(current.GameOverlay,baseline.GameOverlay,edited.GameOverlay),
            Metrics=Pick(current.Metrics,baseline.Metrics,edited.Metrics),
            GameAnchor=Pick(current.GameAnchor,baseline.GameAnchor,edited.GameAnchor),
            Games=Pick(current.Games,baseline.Games,edited.Games),
            GameShortcut=Pick(current.GameShortcut,baseline.GameShortcut,edited.GameShortcut),
            English=Pick(current.English,baseline.English,edited.English),
            Theme=Pick(current.Theme,baseline.Theme,edited.Theme),
            Palette=Pick(current.Palette,baseline.Palette,edited.Palette),
            HiddenTabs=Pick(current.HiddenTabs,baseline.HiddenTabs,edited.HiddenTabs),
            AutoClipboard=Pick(current.AutoClipboard,baseline.AutoClipboard,edited.AutoClipboard),
            Strip=Pick(current.Strip,baseline.Strip,edited.Strip),
            ShowCollapsedCodec=Pick(current.ShowCollapsedCodec,baseline.ShowCollapsedCodec,edited.ShowCollapsedCodec),
            LowBatteryThreshold=Pick(current.LowBatteryThreshold,baseline.LowBatteryThreshold,edited.LowBatteryThreshold),
            ShowPlayerTab=Pick(current.ShowPlayerTab,baseline.ShowPlayerTab,edited.ShowPlayerTab),
            ShowCodexTab=Pick(current.ShowCodexTab,baseline.ShowCodexTab,edited.ShowCodexTab),
            SectionFirst=Pick(current.SectionFirst,baseline.SectionFirst,edited.SectionFirst),
            SectionHiddenTabs=Pick(current.SectionHiddenTabs,baseline.SectionHiddenTabs,edited.SectionHiddenTabs),
            StartupSection=Pick(current.StartupSection,baseline.StartupSection,edited.StartupSection),
            Density=Pick(current.Density,baseline.Density,edited.Density),
            CollapsedMediaTitle=Pick(current.CollapsedMediaTitle,baseline.CollapsedMediaTitle,edited.CollapsedMediaTitle),
            CollapsedQuotaReset=Pick(current.CollapsedQuotaReset,baseline.CollapsedQuotaReset,edited.CollapsedQuotaReset),
            CollapsedWeatherTemperature=Pick(current.CollapsedWeatherTemperature,baseline.CollapsedWeatherTemperature,edited.CollapsedWeatherTemperature),
            CollapsedBatteryPercent=Pick(current.CollapsedBatteryPercent,baseline.CollapsedBatteryPercent,edited.CollapsedBatteryPercent)
        };
        bool oldLock=baseline.Position?.Locked??false,newLock=edited.Position?.Locked??false;
        return applyLock&&oldLock!=newLock
            ? PatchPosition(next,(next.Position??new()) with{Locked=Pick(current.Position?.Locked??false,oldLock,newLock)},false,true)
            : next;
    }

    void SaveCore(string file,bool? startup)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(Normalized()));
        if (startup.HasValue && startup != Startup())
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (startup == true) key.SetValue("WinNotch", Launch);
            else key.DeleteValue("WinNotch", false);
        }
        File.Move(file + ".tmp", file, true);
    }
}
