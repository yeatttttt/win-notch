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
#if CONNECT_LOCAL_CANDIDATE
        var connectCandidate=Integration.Connect.ConnectReceiveController.FromExplicitEnvironment();
        if(connectCandidate!=null)
        {
            core.Window.ConnectReceiveControllerFactory=()=>connectCandidate;
            app.Exit+=(_,_)=>{
                // Backend operations never require the Dispatcher to complete; release the
                // exact child before Dispatcher teardown, and bound shutdown even on IO failure.
                try{connectCandidate.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(25));}
                catch(Exception){ }
            };
        }
#endif
        Settings.OnboardingStartupAdmission? admission=null;
        try
        {
            var store=new Settings.OnboardingStateStore(Settings.Preferences.ProfileSettingsFile);
            admission=new(store);core.AttachOnboarding(store,admission);
        }
        catch(Exception ex){admission=null;Trace.TraceWarning("Tutorial state unavailable: "+ex.GetType().Name);}
        async Task<bool> Initialize()
        {
            var preferences = await Task.Run(Settings.Preferences.Load);
            core.Window.LoadClipGroups(await Task.Run(Widgets.ClipBoardPage.LoadGroups));
            var updates = new Integration.Updates { BeforeShutdown = core.PrepareForShutdownAsync };
            core.Start(preferences, () => updates.Check(true));
            return true;
        }
        app.Startup += async (_,_) =>
        {
            // Durable genuinely-fresh Pending reservation precedes ordinary
            // preference loading/writing. Prepare cannot present anything;
            // a failed marker never prevents the normal workspace startup.
            if(admission!=null)await admission.PrepareAsync(Initialize);
            else await Initialize();
        };
        int result=app.Run();
        // Metadata saves are queued off the UI thread after explicit edits.
        try{if(!core.Window.FlushClipGroups().Wait(TimeSpan.FromMilliseconds(500)))Trace.TraceWarning("Clipboard group save still pending during shutdown");}
        catch(Exception ex){Trace.TraceWarning(ex.Message);}
        return result;
    }
}
