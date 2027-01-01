using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Audio;
using WinNotch.Widgets;
using StackPanel=System.Windows.Controls.StackPanel;
using Slider=System.Windows.Controls.Slider;
using Grid=System.Windows.Controls.Grid;
using TextBlock=System.Windows.Controls.TextBlock;

internal static class MixerTargetCheck
{
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    const string A="synthetic-endpoint-A",B="synthetic-endpoint-B";
    static int checks;
    static void Check(bool state,string name)
    {
        if(!state)throw new InvalidOperationException("mixer target: "+name);
        checks++;Console.WriteLine("OK mixer target "+name);
    }
    static T Field<T>(SoundAndDisplay view,string name)=>
        (T)typeof(SoundAndDisplay).GetField(name,Hidden)!.GetValue(view)!;
    static Slider[] Sliders(SoundAndDisplay view,bool parallel)
    {
        var rows=Field<StackPanel>(view,"audioRows");
        return parallel?rows.Children.OfType<Grid>().SelectMany(g=>g.Children.OfType<Slider>()).ToArray():
            rows.Children.OfType<Slider>().ToArray();
    }
    static void Drain(SoundAndDisplay view)
    {
        Field<DispatcherTimer>(view,"debounce").Stop();
        var prior=System.Threading.SynchronizationContext.Current;
        var dispatcher=Dispatcher.CurrentDispatcher;
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        try
        {
            var task=((Task)typeof(SoundAndDisplay).GetMethod("Apply",Hidden)!.Invoke(view,null)!).WaitAsync(TimeSpan.FromSeconds(5));
            var frame=new DispatcherFrame();
            _=task.ContinueWith(_=>dispatcher.BeginInvoke(new Action(()=>frame.Continue=false)),TaskScheduler.Default);
            if(!task.IsCompleted)Dispatcher.PushFrame(frame);
            task.GetAwaiter().GetResult();
        }
        finally{System.Threading.SynchronizationContext.SetSynchronizationContext(prior);}
    }

    sealed class FakeMixer
    {
        internal string? Current=A;
        internal readonly Dictionary<string,int> MasterLevels=new(){{A,64},{B,39}};
        // Two sessions of same app (case-insensitive grouping) and another app.
        internal readonly Dictionary<string,int> SessionLevels=new(){{"app:Web",45},{"app:WEB",55},{"system",25}};
        internal readonly List<(AppMixer.WriteTarget Target,int Value)> Attempts=[];
        internal readonly List<(string Endpoint,int Value)> Writes=[];
        internal int Reads;
        internal List<AppMixer.Row> Read()
        {
            Reads++;
            List<AppMixer.Row> rows=[];
            if(Current is {} id)rows.Add(new("master","Master",MasterLevels[id],MasterEndpointId:id));
            rows.Add(new("app:Web","Web",SessionLevels["app:Web"]));
            rows.Add(new("system","System",SessionLevels["system"]));
            return rows;
        }
        internal bool Write(AppMixer.WriteTarget target,int value)
        {
            Attempts.Add((target,value));
            if(target.IsMaster)
            {
                string? current=Current;
                return AppMixer.TryWriteMaster(target,current,level=>
                {
                    int percent=(int)Math.Round(level*100);
                    MasterLevels[current!]=percent;
                    Writes.Add((current!,percent));
                },value);
            }
            bool matched=false;
            foreach(string session in SessionLevels.Keys.ToArray())
            {
                if(!AppMixer.MatchesSession(target,session))continue;
                SessionLevels[session]=value;matched=true;
            }
            return matched;
        }
    }

    static void CheckPure()
    {
        var row=new AppMixer.Row("master","Same display name",64,MasterEndpointId:A);
        var target=row.Target;
        int sets=0;float level=-1;
        void Set(float value){sets++;level=value;}
        Check(row.Key=="master"&&target.IsMaster&&target.MasterEndpointId==A,"display key unchanged and identity is captured separately");
        Check(!AppMixer.TryWriteMaster(target,B,Set,80)&&sets==0,"different endpoint rejected before setter");
        Check(!AppMixer.TryWriteMaster(target,null,Set,80)&&sets==0,"disconnected endpoint rejected before setter");
        Check(!AppMixer.TryWriteMaster(new("master",null),A,Set,80)&&sets==0,"unbound master rejected");
        Check(!AppMixer.TryWriteMaster(new("master"," "), " ",Set,80)&&sets==0,"blank identity rejected even when equal");
        Check(!AppMixer.TryWriteMaster(target,A.ToLowerInvariant(),Set,80)&&sets==0,"identity is exact, no fuzzy matching");
        Check(!AppMixer.TryWriteMaster(new("app:Web",A),A,Set,80)&&sets==0,"session cannot use master setter");
        Check(AppMixer.TryWriteMaster(target,A,Set,73)&&sets==1&&Math.Abs(level-.73f)<.001f,"same endpoint writes intended scalar exactly once");
        Check(AppMixer.TryWriteMaster(target,A,Set,-10)&&sets==2&&level==0,"negative input clamps");
        Check(AppMixer.TryWriteMaster(target,A,Set,130)&&sets==3&&level==1,"over-range input clamps");
        var app=new AppMixer.Row("app:Web","Web",45).Target;
        Check(!app.IsMaster&&app.MasterEndpointId==null&&AppMixer.MatchesSession(app,"app:WEB")&&
            AppMixer.MatchesSession(app,"app:Web")&&!AppMixer.MatchesSession(app,"system")&&!AppMixer.MatchesSession(target,"master"),
            "existing case-insensitive app grouping unchanged; master excluded");
        var system=new AppMixer.Row("system","System",30).Target;
        Check(AppMixer.MatchesSession(system,"system")&&!AppMixer.MatchesSession(system,"app:Web"),"system session matching unchanged");
    }

    static void CheckView(bool parallel)
    {
        string mode=parallel?"Parallel":"legacy";
        var backend=new FakeMixer();
        var view=new SoundAndDisplay(parallel:parallel,readMixer:backend.Read,writeMixer:backend.Write);
        var pending=Field<Dictionary<string,AppMixer.WriteIntent>>(view,"pending");
        view.RenderLevels(backend.Read());
        var sliders=Sliders(view,parallel);
        Check(sliders.Length==3&&pending.Count==0&&backend.Attempts.Count==0,mode+" reading is not itself a write");
        var oldMaster=sliders[0];
        if(parallel)Check(Equals(oldMaster.Tag,"master"),"Parallel stable master tag");
        oldMaster.Value=21;oldMaster.Value=72;
        Check(pending.Count==1&&pending["master"]==new AppMixer.WriteIntent(new("master",A),72),mode+" coalesces latest with original row identity");
        backend.Current=B;
        // Exact pre-fix reproduction: string-only callback resolved B on
        // deferred drain (verified before change, both actual WPF variants).
        Drain(view);
        Check(backend.Attempts.SequenceEqual([(new AppMixer.WriteTarget("master",A),72)])&&backend.Writes.Count==0&&
            backend.MasterLevels[A]==64&&backend.MasterLevels[B]==39,mode+" route switch rejects old deferred master intent without writing either device");
        var fresh=Sliders(view,parallel)[0];
        Check(!ReferenceEquals(fresh,oldMaster)&&fresh.Value==39&&backend.Reads==2&&
            Field<TextBlock>(view,"status").Text.Length>0,mode+" stale refusal refreshes real B value with explicit feedback");
        oldMaster.Value=10;
        Check(pending.Count==0,mode+" replaced control cannot queue stale callback");
        fresh.Value=23;fresh.Value=77;
        oldMaster.Value=90;
        Check(pending.Count==1&&pending["master"]==new AppMixer.WriteIntent(new("master",B),77),mode+" stale callback cannot supersede fresh B gesture");
        Drain(view);
        Check(backend.Writes.SequenceEqual([(B,77)])&&backend.MasterLevels[A]==64&&backend.MasterLevels[B]==77,mode+" new B gesture writes B once");
        Check(Field<TextBlock>(view,"status").Text.Length==0,mode+" successful current write clears old warning");

        sliders=Sliders(view,parallel);
        sliders[0].Value=31;sliders[1].Value=18;sliders[1].Value=58;
        Check(pending.Count==2&&pending["app:Web"]==new AppMixer.WriteIntent(new("app:Web",null),58),mode+" app row coalesces independently from master");
        backend.Current=null;
        Drain(view);
        Check(backend.Writes.SequenceEqual([(B,77)])&&backend.SessionLevels["app:Web"]==58&&backend.SessionLevels["app:WEB"]==58&&
            backend.SessionLevels["system"]==25,mode+" disconnect rejects master but same-app groups still write");
        Check(Sliders(view,parallel).Length==2&&Field<TextBlock>(view,"status").Text.Length>0,mode+" unavailable default omitted, master failure not hidden by later app success");

        backend.Current=A;
        view.RenderLevels(backend.Read());
        Sliders(view,parallel)[0].Value=32;
        Drain(view);
        Check(backend.Writes.SequenceEqual([(B,77),(A,32)])&&backend.MasterLevels[B]==77&&backend.MasterLevels[A]==32,
            mode+" explicit new A reading permits A, never follows stale old target");
        Field<DispatcherTimer>(view,"debounce").Stop();
    }

    internal static void Run()
    {
        checks=0;
        CheckPure();
        foreach(bool parallel in new[]{false,true})CheckView(parallel);
        Console.WriteLine($"Mixer target safety: {checks} checks passed");
    }
}