using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Text;
using System.IO;
using System.Linq;
using System.Collections.Generic;


namespace WinNotch.Windowing;

internal sealed class Desktop : IDisposable
{
    readonly Capsule window;
    readonly WinEvent callback;
    readonly SessionPrivacySubscription sessionPrivacy;
#if FLIGHT_RECORDER_CANDIDATE
    readonly Integration.FlightRecorderCandidatePrivacy? flightRecorderPrivacy;
#endif
    readonly nint foregroundHook, boundsHook;
    readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(95) };
    static readonly HashSet<string> VideoHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "vlc", "mpv", "mpc-hc64", "PotPlayerMini64", "Video.UI"
    };
    readonly GameShortcut shortcut = new();
    ShortcutKeys gameKeys;
    string monitor = "";
    bool autoHide, hidden, disposed, gameOverlay;
    HashSet<string> gameNames = new(StringComparer.OrdinalIgnoreCase);
    nint previousForeground;
    bool detectedGame, videoHost, gameDismissed, shortcutSet, fullscreenSuppressed;
    uint previousPid;
    nint gameWindow;
    internal bool GameActive => gameWindow != 0;
    internal event Action? Resumed;

    internal Desktop(Capsule window
#if FLIGHT_RECORDER_CANDIDATE
        ,Integration.FlightRecorderCandidatePrivacy? flightRecorderPrivacy=null
#endif
        )
    {
        this.window = window;
#if FLIGHT_RECORDER_CANDIDATE
        this.flightRecorderPrivacy=flightRecorderPrivacy;
#endif
        shortcut.Pressed += ToggleGame;

        callback = OnEvent;
        foregroundHook = Hook(3); // EVENT_SYSTEM_FOREGROUND
        boundsHook = Hook(0x800B); // EVENT_OBJECT_LOCATIONCHANGE
        SystemEvents.DisplaySettingsChanged += ScreensChanged;
        SystemEvents.PowerModeChanged += Power;
        sessionPrivacy=new(handler=>SystemEvents.SessionSwitch+=handler,handler=>SystemEvents.SessionSwitch-=handler,
            action=>window.Dispatcher.InvokeAsync(action,DispatcherPriority.Send),window.SetClipboardSessionLocked,
            reason=>
            {
                window.ClipboardTemplateSessionChanged(reason);
#if FLIGHT_RECORDER_CANDIDATE
                this.flightRecorderPrivacy?.SessionChanged(reason);
#endif
            });
        window.DpiChanged += Dpi;
        debounce.Tick += (_,_) => { debounce.Stop(); Refresh(); };
    }

    internal void Apply(string name, bool fullscreen, bool hide)
    {
        monitor = name;
        autoHide = fullscreen;
        hidden = hide;
        Refresh();
    }

    internal void ConfigureGame(bool enabled, string games, string binding = "Alt+=")
    {
        gameOverlay = enabled;
        gameNames = new(games.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(Path.GetFileNameWithoutExtension).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        previousForeground = 0;
        detectedGame = false;
        videoHost = false;
        ShortcutKeys.TryParse(binding, out gameKeys);
        shortcutSet = false;
    }

    internal static bool LooksLikeGame(string path, string windowClass)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        if (VideoHosts.Contains(name) || name.StartsWith("UnrealEditor", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Unity", StringComparison.OrdinalIgnoreCase)
            || name.Contains("launcher", StringComparison.OrdinalIgnoreCase)
            || name.Contains("crashreport", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("server", StringComparison.OrdinalIgnoreCase)
            || name.Equals("steamwebhelper", StringComparison.OrdinalIgnoreCase)) return false;

        if (path.Contains(@"\steamapps\common\wallpaper_engine\", StringComparison.OrdinalIgnoreCase)
            || path.Contains(@"\steamapps\common\SteamVR\", StringComparison.OrdinalIgnoreCase)) return false;
        if (windowClass is "UnityWndClass" or "UnrealWindow" or "Valve001" or "Godot_Engine") return true;
        if (windowClass.StartsWith("Chrome_WidgetWin", StringComparison.Ordinal) || windowClass == "#32770") return false;
        bool In(string folder) => path.Contains(folder, StringComparison.OrdinalIgnoreCase);
        return In(@"\steamapps\common\") || In(@"\GOG Games\") || In(@"\XboxGames\")
            || In(@"\Epic Games\") && !In(@"\Engine\") && !In(@"\UE_")
            || name.EndsWith("-Win64-Shipping", StringComparison.OrdinalIgnoreCase);
    }

    internal static string ImagePath(uint pid)
    {
        const uint queryLimitedInformation = 0x1000;
        using var handle = OpenProcess(queryLimitedInformation, false, pid);
        if (handle.IsInvalid) return "";
        var buffer = new StringBuilder(1024);
        int size = buffer.Capacity;
        return QueryFullProcessImageNameW(handle, 0, buffer, ref size) ? buffer.ToString() : "";
    }

    bool IsGame(nint foreground, bool fullscreen)
    {
        if (!gameOverlay || foreground == 0) return false;
        GetWindowThreadProcessId(foreground, out uint pid);
        if (foreground != previousForeground || pid != previousPid)
        {
            previousForeground = foreground;
            previousPid = pid;
            var buffer = new StringBuilder(128);
            GetClassNameW(foreground, buffer, buffer.Capacity);
            string className = buffer.ToString();
            var path = ImagePath(pid);
            var name = Path.GetFileNameWithoutExtension(path);
            videoHost = VideoHosts.Contains(name) || className.StartsWith("Chrome_WidgetWin", StringComparison.Ordinal);
            detectedGame = gameNames.Contains(name) || LooksLikeGame(path, className);
        }
        const int runningD3DFullScreen = 3;
        return detectedGame || (!videoHost && fullscreen && SHQueryUserNotificationState(out int state) == 0 && state == runningD3DFullScreen);
    }

    void Refresh()
    {
        if (disposed || window.DockDragging) return;
        var displays = Display.All();
        var screen = displays.Find(s => s.DeviceName == monitor) ?? displays.Find(s => s.Primary);
        nint foreground = Host.GetForegroundWindow();
        bool fullscreen = screen != null && (autoHide || gameOverlay) && CoversScreen(foreground, screen);
        bool game = !hidden && IsGame(foreground, fullscreen);
        nint nextGame = game ? foreground : 0;
        if (nextGame != gameWindow)
        {
            gameWindow = nextGame;
            gameDismissed = false;
            shortcutSet = false;
        }
        if (!shortcutSet)
        {
            if (!shortcut.Set(game ? gameKeys : default))
                window.Inbox.Add(Ui.Pick("Горячая клавиша игры занята. Измените сочетание в настройках WinNotch.", "Shortcut in use. Choose another in WinNotch settings."));
            shortcutSet = true;
        }

        window.SetGameActive(game);
        if (screen == null || hidden)
        {
            window.SetDesktopVisibility(false, false);
            return;
        }

        bool show = game ? !gameDismissed : !(autoHide && fullscreen);
        window.SetDesktopVisibility(show, game || fullscreen || fullscreenSuppressed || window.Sliding);
        fullscreenSuppressed = !game && !show;
        if (window.IsVisible) window.PlaceDock(screen);
    }

    void ToggleGame()
    {
        if (!gameOverlay||gameWindow == 0 || Host.GetForegroundWindow() != gameWindow) return;
        gameDismissed = !gameDismissed;
        Refresh();
    }

    void OnEvent(nint hook, uint type, nint hwnd, int obj, int child, uint thread, uint ms)
    {
        if (disposed || hidden || (!autoHide && !gameOverlay) || (type != 3 && (obj != 0 || child != 0 || hwnd != Host.GetForegroundWindow()))) return;
        debounce.Start();
    }

    void ScreensChanged(object? sender, EventArgs e)
    {
        Widgets.MonitorBrightness.InvalidateTopology();
        window.Dispatcher.InvokeAsync(() => debounce.Start());
    }
    void Dpi(object sender, DpiChangedEventArgs e) => debounce.Start();
    void Power(object sender, PowerModeChangedEventArgs e)
    {
#if FLIGHT_RECORDER_CANDIDATE
        if(e.Mode==PowerModes.Suspend)flightRecorderPrivacy?.Suspend();
        else if(e.Mode==PowerModes.Resume)flightRecorderPrivacy?.Resume();
#endif
        if(e.Mode is PowerModes.Suspend or PowerModes.Resume)window.MicrophoneCandidate?.InvalidateRoute();
        if (e.Mode != PowerModes.Resume) return;
        Widgets.MonitorBrightness.InvalidateTopology();
        window.Dispatcher.InvokeAsync(() =>
        {
            if (disposed) return;
            Resumed?.Invoke();
            debounce.Start();
        });
    }

    static bool CoversScreen(nint h, Display screen)
    {
        if (h == 0 || IsIconic(h) || !GetWindowRect(h, out var r)) return false;
        var b = screen.Bounds;
        if (r.left > b.Left || r.top > b.Top || r.right < b.Right || r.bottom < b.Bottom) return false;
        var name = new StringBuilder(128);
        GetClassNameW(h, name, name.Capacity);
        if (name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        // A maximized window may extend a resize frame beyond the monitor.
        const int caption = 0x00C00000;
        return !IsZoomed(h) || (GetWindowLongW(h, -16) & caption) == 0;
    }

    public void Dispose()
    {
        disposed = true;
#if FLIGHT_RECORDER_CANDIDATE
        flightRecorderPrivacy?.Dispose();
#endif
        shortcut.Pressed -= ToggleGame;

        shortcut.Dispose();
        debounce.Stop();
        window.DpiChanged -= Dpi;
        SystemEvents.DisplaySettingsChanged -= ScreensChanged;
        SystemEvents.PowerModeChanged -= Power;
        sessionPrivacy.Dispose();
        if (boundsHook != 0) UnhookWinEvent(boundsHook);
        if (foregroundHook != 0) UnhookWinEvent(foregroundHook);
    }

    nint Hook(uint id) => SetWinEventHook(id,id,0,callback,0,0,2); // OUTOFCONTEXT | SKIPOWNPROCESS
    delegate void WinEvent(nint hook, uint type, nint h, int obj, int child, uint thread, uint ms);
    [StructLayout(LayoutKind.Sequential)] struct Bounds { public int left,top,right,bottom; }
    [DllImport("user32.dll")] static extern nint SetWinEventHook(uint min,uint max,nint module,WinEvent callback,uint pid,uint tid,uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(nint h);
    [DllImport("kernel32.dll")]
    static extern Microsoft.Win32.SafeHandles.SafeProcessHandle OpenProcess(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern bool QueryFullProcessImageNameW(Microsoft.Win32.SafeHandles.SafeProcessHandle process, uint flags, StringBuilder path, ref int length);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] static extern bool IsZoomed(nint h);
    [DllImport("user32.dll")] static extern int GetWindowLongW(nint h, int index);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint h, out Bounds r);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassNameW(nint h, StringBuilder name, int size);
}
