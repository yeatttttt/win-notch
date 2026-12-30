namespace WinNotch;

internal static class Program
{
    internal const string InstanceName = @"Local\WinNotch.Desktop";

    [STAThread] static int Main(string[] args)
    {
        if (args.Length != 0 && args[0] == "--apply-update") return Integration.Updates.Apply(args);
        using var instance = new System.Threading.Mutex(true, InstanceName, out var first);
        if (!first) return 0;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        using var core = new Core();
        app.Startup += async (_,_) =>
        {
            var preferences = await Task.Run(Settings.Preferences.Load);
            core.Window.LoadClipGroups(await Task.Run(Widgets.ClipBoardPage.LoadGroups));
            var updates = new Integration.Updates { BeforeShutdown = core.PrepareForShutdownAsync };
            core.Start(preferences, () => updates.Check(true));
        };
        int result=app.Run();
        // Metadata saves are queued off the UI thread after explicit edits.
        try{if(!core.Window.FlushClipGroups().Wait(TimeSpan.FromMilliseconds(500)))Trace.TraceWarning("Clipboard group save still pending during shutdown");}
        catch(Exception ex){Trace.TraceWarning(ex.Message);}
        return result;
    }
}
