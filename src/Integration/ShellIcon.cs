using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace WinNotch.Integration;

// A hidden tool window owns the menu, so it remains usable while the capsule is hidden.
internal sealed class Tray : IDisposable
{
    const int Callback = 0x8001;
    readonly uint recreated = RegisterWindowMessageW("TaskbarCreated");
    readonly HwndSource source;
    readonly Action settings, apply;
    readonly Func<Task>? checkUpdates;
    readonly Action record;
    readonly Func<Task<ShutdownPermit?>> prepareShutdown;
    internal bool Recording { get; set; }
    IconData data;
    internal bool Hidden { get; private set; }

    internal Tray(Action settings, Action apply, Func<Task>? checkUpdates, Action record, Func<Task<ShutdownPermit?>> prepareShutdown)
    {
        this.record = record;
        this.prepareShutdown = prepareShutdown;
        this.settings = settings;
        this.apply = apply;
        this.checkUpdates = checkUpdates;
        source = new HwndSource(new HwndSourceParameters("WinNotch.Tray")
        {
            Width = 0, Height = 0, WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x80
        });
        source.AddHook(Receive);
        ExtractIconExW(Environment.ProcessPath!,0,0,out var icon,1);
        data = new() { size = Marshal.SizeOf<IconData>(), window = source.Handle, id = 1,
            flags = 7, message = Callback, icon = icon, tip = "WinNotch" };
        Shell_NotifyIconW(0,ref data);
    }

    nint Receive(nint h, int message, nint w, nint l, ref bool handled)
    {
        if (message == recreated) Shell_NotifyIconW(0,ref data);
        if (message != Callback) return 0;
        handled = true;
        if (l == 0x202) Toggle();
        if (l == 0x205) Menu();
        return 0;
    }

    internal bool Registered()
    {
        var key = new IconKey { size = Marshal.SizeOf<IconKey>(), window = data.window, id = data.id };
        return Shell_NotifyIconGetRect(ref key, out _) == 0;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct IconKey { public int size; public nint window; public uint id; public Guid guid; }
    [DllImport("shell32.dll")] static extern int Shell_NotifyIconGetRect(ref IconKey key, out System.Drawing.Rectangle rect);

    internal void Toggle()
    {
        Hidden = !Hidden;
        apply();
    }

    void Menu()
    {
        var menu = CreatePopupMenu();
        if (menu == 0) return;
        try
        {
            AppendMenuW(menu,0,1,Hidden ? Ui.Pick("Показать капсулу", "Show WinNotch") : Ui.Pick("Скрыть капсулу", "Hide WinNotch"));
            AppendMenuW(menu,0,2,Ui.Pick("Настройки…", "Settings…"));
            AppendMenuW(menu,0,5,Recording ? Ui.Pick("Остановить запись", "Stop recording") : Ui.Pick("Запись экрана…", "Record screen…"));
            AppendMenuW(menu,0,6,Ui.Pick("Открыть папку записей", "Open recordings folder"));
            if (checkUpdates != null) AppendMenuW(menu,0,4,Ui.Pick("Проверить обновления…", "Check for updates…"));
            AppendMenuW(menu,0x800,0,null);
            AppendMenuW(menu,0,3,Ui.Pick("Выход", "Quit"));
            GetCursorPos(out var p);
            SetForegroundWindow(source.Handle);
            int command = TrackPopupMenu(menu,0x102,p.X,p.Y,0,source.Handle,0);
            PostMessageW(source.Handle,0,0,0);
            switch (command)
            {
                case 1: Toggle(); break;
                case 2: settings(); break;
                case 3: _ = Quit(); break;
                case 5: source.Dispatcher.BeginInvoke(record); break;
                case 6: _ = Core.OpenRecordings(); break;
                case 4: _ = checkUpdates?.Invoke(); break;
            }
        }
        finally { DestroyMenu(menu); }
    }

    async Task Quit()
    {
        try
        {
            using var permit=await prepareShutdown();
            if(permit==null||!permit.ReadyToHandoff())return;
            Application.Current.Shutdown();
            permit.Commit();
        }
        catch(Exception ex)
        {
            Trace.TraceWarning(ex.GetType().Name);
            MessageBox.Show(Ui.Pick("Не удалось подготовить безопасный выход. Повторите попытку.","Could not prepare a safe exit. Try again."),
                "WinNotch",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }

    public void Dispose()
    {
        Shell_NotifyIconW(2,ref data);
        DestroyIcon(data.icon);
        source.Dispose();
    }

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct IconData
    {
        public int size;
        public nint window;
        public uint id, flags, message;
        public nint icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=128)] public string tip;
        public uint state, mask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=256)] public string info;
        public uint version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=64)] public string title;
        public uint infoFlags;
        public Guid guid;
        public nint balloonIcon;
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)] static extern bool Shell_NotifyIconW(uint action,ref IconData data);
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)] static extern uint ExtractIconExW(string file,int index,nint large,out nint small,uint count);
    [DllImport("user32.dll")] static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern uint RegisterWindowMessageW(string message);
    [DllImport("user32.dll")] static extern nint CreatePopupMenu();
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool AppendMenuW(nint menu,uint flags,nuint id,string? text);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out System.Drawing.Point p);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint h);
    [DllImport("user32.dll")] static extern int TrackPopupMenu(nint menu,uint flags,int x,int y,int reserved,nint owner,nint rect);
    [DllImport("user32.dll")] static extern bool PostMessageW(nint h,uint message,nint w,nint l);
    [DllImport("user32.dll")] static extern bool DestroyMenu(nint menu);
}
