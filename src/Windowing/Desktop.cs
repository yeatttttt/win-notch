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
    bool namedGame, videoHost, gameDismissed, shortcutSet, fullscreenSuppressed;
    nint gameWindow;
    internal bool GameActive => gameWindow != 0;
    internal event Action? Resumed;

    internal Desktop(Capsule window)
    {
        this.window = window;
        shortcut.Pressed += ToggleGame;
        window.GameDismissed += DismissGame;
        callback = OnEvent;
        foregroundHook = Hook(3); // EVENT_SYSTEM_FOREGROUND
        boundsHook = Hook(0x800B); // EVENT_OBJECT_LOCATIONCHANGE
        SystemEvents.DisplaySettingsChanged += ScreensChanged;
        SystemEvents.PowerModeChanged += Power;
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
        namedGame = false;
        videoHost = false;
        ShortcutKeys.TryParse(binding, out gameKeys);
        shortcutSet = false;
    }

    bool IsGame(nint foreground, bool fullscreen)
    {
        if (!gameOverlay || foreground == 0) return false;
        if (foreground != previousForeground)
        {
            previousForeground = foreground;
            namedGame = videoHost = false;
            try
            {
                GetWindowThreadProcessId(foreground, out uint pid);
                using var process = Process.GetProcessById((int)pid);
                string name = process.ProcessName;
                namedGame = gameNames.Contains(name);
                videoHost = VideoHosts.Contains(name);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        return namedGame || (!videoHost && fullscreen && SHQueryUserNotificationState(out int state) == 0 && state == 3);
    }

    void Refresh()
    {
        if (disposed) return;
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
        if (window.IsVisible) Host.Place(window, screen);
    }

    void ToggleGame()
    {
        if (gameWindow == 0 || Host.GetForegroundWindow() != gameWindow) return;
        gameDismissed = !gameDismissed;
        Refresh();
    }

    void DismissGame()
    {
        if (gameWindow == 0 || gameDismissed || Host.GetForegroundWindow() != gameWindow) return;
        gameDismissed = true;
        Refresh();
    }

    void OnEvent(nint hook, uint type, nint hwnd, int obj, int child, uint thread, uint ms)
    {
        if (disposed || hidden || (!autoHide && !gameOverlay) || (type != 3 && (obj != 0 || child != 0 || hwnd != Host.GetForegroundWindow()))) return;
        debounce.Start();
    }

    void ScreensChanged(object? sender, EventArgs e) => window.Dispatcher.InvokeAsync(() => debounce.Start());
    void Dpi(object sender, DpiChangedEventArgs e) => debounce.Start();
    void Power(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume) return;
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
        shortcut.Pressed -= ToggleGame;
        window.GameDismissed -= DismissGame;
        shortcut.Dispose();
        debounce.Stop();
        window.DpiChanged -= Dpi;
        SystemEvents.DisplaySettingsChanged -= ScreensChanged;
        SystemEvents.PowerModeChanged -= Power;
        if (boundsHook != 0) UnhookWinEvent(boundsHook);
        if (foregroundHook != 0) UnhookWinEvent(foregroundHook);
    }

    nint Hook(uint id) => SetWinEventHook(id,id,0,callback,0,0,2); // OUTOFCONTEXT | SKIPOWNPROCESS
    delegate void WinEvent(nint hook, uint type, nint h, int obj, int child, uint thread, uint ms);
    [StructLayout(LayoutKind.Sequential)] struct Bounds { public int left,top,right,bottom; }
    [DllImport("user32.dll")] static extern nint SetWinEventHook(uint min,uint max,nint module,WinEvent callback,uint pid,uint tid,uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(nint h);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] static extern bool IsZoomed(nint h);
    [DllImport("user32.dll")] static extern int GetWindowLongW(nint h, int index);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint h, out Bounds r);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassNameW(nint h, StringBuilder name, int size);
}
