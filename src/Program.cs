namespace WinNotch;

internal static class Program
{
    [STAThread] static void Main()
    {
        using var instance = new System.Threading.Mutex(true, @"Local\WinNotch.Desktop", out var first);
        if (!first) return;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        using var core = new Core();
        app.Startup += async (_,_) => core.Start(await Task.Run(Settings.Preferences.Load));
        app.Run();
    }
}
