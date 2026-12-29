using System.IO;
using WinNotch.Integration;

internal static class UpdateRestartSafetyCheck
{
    static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException("update restart: "+label);
        Console.WriteLine("OK update restart "+label);
    }

    internal static void Run()
    {
        const string installed=@"C:\Synthetic\Programs\WinNotch\WinNotch.exe";
        const string portable=@"C:\Synthetic\Portable\WinNotch.exe";
        const string other=@"C:\Synthetic\Portable\other.exe";
        const string installDir=@"C:\Synthetic\Programs\WinNotch";
        string? registeredDir=installDir;
        int reads=0,existsCalls=0,launches=0;
        string? launched=null;
        bool present=true;
        bool Registered(string path){reads++;return Updates.MatchesInstallDirectory(path,registeredDir);}
        bool Exists(string path){existsCalls++;return present;}
        void Launch(string path){launches++;launched=path;}
        Updates.RestartAdmission New()=>new();
        void Finish(Updates.RestartAdmission admission)=>admission.LaunchIfAuthorized(Registered,Exists,Launch);

        var denied=New();
        bool refused=false;
        try{denied.Authorize(portable,Registered);}
        catch(InvalidOperationException){refused=true;}
        finally{Finish(denied);}
        Console.WriteLine($"INFO update restart synthetic denied portable: refused={refused}, exists checks={existsCalls}, launches={launches}");
        Check(refused&&launches==0&&existsCalls==0,"portable guard rejection cannot launch in finally");
        denied=New();refused=false;
        try{denied.Authorize(other,Registered);}
        catch(InvalidOperationException){refused=true;}
        finally{Finish(denied);}
        Check(refused&&launches==0&&existsCalls==0,"arbitrary unregistered executable cannot launch");
        var absent=New();
        int priorReads=reads;
        Finish(absent);
        Check(reads==priorReads&&existsCalls==0&&launches==0,"before parent/mutex/admission failure cannot query or launch");

        var admitted=New();
        admitted.Authorize(installed,Registered);
        Finish(admitted);Finish(admitted);
        Check(launches==1&&launched==installed,"registered absolute MSI target restarts once");
        admitted=New();
        admitted.Authorize(installed,Registered);
        // Package/installer failure after genuine admission retains the previous
        // installed target's recovery restart, if still registered and present.
        try{throw new InvalidOperationException("synthetic install failure");}
        catch(InvalidOperationException){}
        finally{Finish(admitted);}
        Check(launches==2&&launched==installed,"admitted still-registered target restarts after install failure");

        admitted=New();admitted.Authorize(installed,Registered);admitted.Suppress();Finish(admitted);
        Check(launches==2,"MSI 3010 reboot suppression cannot launch");
        admitted=New();admitted.Authorize(installed,Registered);registeredDir=null;Finish(admitted);
        Check(launches==2,"registry removal after admission refuses restart");
        registeredDir=installDir;
        admitted=New();admitted.Authorize(installed,Registered);registeredDir=@"C:\Synthetic\Replacement";Finish(admitted);
        Check(launches==2,"changed registered install directory refuses restart");
        registeredDir=installDir;
        admitted=New();admitted.Authorize(installed,Registered);present=false;Finish(admitted);
        Check(launches==2,"missing target after admission refuses restart");
        present=true;
        admitted=New();refused=false;
        try{admitted.Authorize(installed,_=>throw new UnauthorizedAccessException("fixture"));}
        catch(UnauthorizedAccessException){refused=true;}
        finally{Finish(admitted);}
        Check(refused&&launches==2,"registration verification failure cannot authorize restart");
        admitted=New();admitted.Authorize(installed,Registered);
        refused=false;
        try{admitted.LaunchIfAuthorized(_=>throw new IOException("fixture"),Exists,Launch);}
        catch(IOException){refused=true;}
        Check(refused&&launches==2,"failed revalidation cannot launch");
        Finish(admitted);Check(launches==2,"failed revalidation consumes authorization");
        admitted=New();refused=false;priorReads=reads;
        try{admitted.Authorize(@"WinNotch.exe",_=>{reads++;return true;});}
        catch(InvalidOperationException){refused=true;}finally{Finish(admitted);}
        Check(refused&&reads==priorReads&&launches==2,"relative target denied before registry callback");

        Check(Updates.MatchesInstallDirectory(installed.ToUpperInvariant(),installDir+@"\"),"absolute exact registered path is case-insensitive");
        foreach(var folder in new string?[]{null,""," ","WinNotch",@"C:WinNotch",@"\WinNotch","\0"})
            Check(!Updates.MatchesInstallDirectory(installed,folder),"invalid/relative installed directory rejected (fixture)");
        foreach(string target in new[]{@"WinNotch.exe",@"C:WinNotch.exe",@"\WinNotch.exe",portable,
            installDir+@"\WinNotch.Update.exe",installDir+@"\WinNotch.exe:stream"})
            Check(!Updates.MatchesInstallDirectory(target,installDir),"relative, wrong directory/name or stream target rejected");
    }
}
