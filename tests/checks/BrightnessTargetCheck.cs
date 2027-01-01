using System.Reflection;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Widgets;
using WinNotch.Windowing;
using Slider=System.Windows.Controls.Slider;
using StackPanel=System.Windows.Controls.StackPanel;
using TextBlock=System.Windows.Controls.TextBlock;

internal static class BrightnessTargetCheck
{
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    const string Screen=@"\\.\DISPLAY1",Other=@"\\.\DISPLAY2",Name="Synthetic identical display";
    const string PathA=@"\\?\DISPLAY#SYNTH#INSTANCE-A#{fake}",PathB=@"\\?\DISPLAY#SYNTH#INSTANCE-B#{fake}";
    static readonly BrightnessPath A=new(Screen,new(11,1,11,101,PathA),true);
    static readonly BrightnessPath B=new(Other,new(11,2,11,102,PathB),true);
    static int checks;
    static void Check(bool state,string name)
    {if(!state)throw new InvalidOperationException("brightness target "+name);checks++;Console.WriteLine("OK brightness target "+name);}

    // Two same-model synthetic monitors, each new acquire returns its own
    // opaque handle. Never call WMI, CCD, DXVA2 or real devices in this gate.
    sealed record Handle(string Identity,int Lease);
    sealed class Fake
    {
        internal long Generation=5;
        internal BrightnessPath[] Routes=[A,B];
        internal Dictionary<string,string[]> Physical=new(){{Screen,["A"]},{Other,["B"]}};
        internal Dictionary<string,int> Levels=new(){{"A",64},{"B",39}};
        internal int Acquires,Ranges,Queries,Released;
        internal List<(Handle Handle,uint Value)> Writes=[];
        internal Handle? Ranged;
        internal Action? OnQuery,OnAcquire,OnRange;
        internal BrightnessRange? Range=new(0,100);
        internal bool SetterSucceeds=true;
        internal BrightnessTarget Target=>new(A,5);
        internal void Swap()
        {
            Routes=[A with{Screen=Other,Id=A.Id with{Source=2}},B with{Screen=Screen,Id=B.Id with{Source=1}}];
            Physical[Screen]=["B"];Physical[Other]=["A"];
        }
        IReadOnlyList<BrightnessPath> Query(){Queries++;OnQuery?.Invoke();return Routes;}
        bool Acquire(string screen,Func<Handle[],bool> callback)
        {
            Acquires++;
            if(!Physical.TryGetValue(screen,out var identities))return false;
            var handles=identities.Select(id=>new Handle(id,Acquires)).ToArray();
            OnAcquire?.Invoke();
            try{return callback(handles);}finally{Released++;}
        }
        BrightnessRange? GetRange(Handle handle){Ranges++;Ranged=handle;OnRange?.Invoke();return Range;}
        bool Set(Handle handle,uint value)
        {
            Check(ReferenceEquals(handle,Ranged),"setter uses exact same acquired handle as range");
            Writes.Add((handle,value));if(SetterSucceeds)Levels[handle.Identity]=(int)value;
            return SetterSucceeds;
        }
        internal bool Write(BrightnessTarget target,int value)=>BrightnessTargetGuard.WriteDdc<Handle>(
            target,value,()=>Generation,Query,Acquire,GetRange,Set);
        internal List<MonitorBrightness.Entry> Read()
        {
            var list=new List<MonitorBrightness.Entry>();
            foreach(var (screen,ids) in Physical)
            {
                var path=BrightnessTargetGuard.Resolve(Routes,screen);
                if(path==null||ids.Length!=1){list.Add(new(Name+" "+screen,0,null));continue;}
                var target=new BrightnessTarget(path,Generation);
                list.Add(new(Name+" "+screen,Levels[ids[0]],v=>Write(target,v)));
            }
            return list;
        }
    }

    static void PureResolution()
    {
        Check(BrightnessTargetGuard.Resolve([A,B],Screen)==A&&BrightnessTargetGuard.Resolve([A,B],Other)==B,
            "unique source/target paths identify independent identical-model extended screens");
        var clone=B with{Screen=Screen,Id=B.Id with{Source=A.Id.Source}};
        Check(BrightnessTargetGuard.Resolve([A,clone],Screen)==null,"clone/multiple paths per view rejected");
        Check(BrightnessTargetGuard.Resolve([A,B with{Id=B.Id with{Source=A.Id.Source}}],Screen)==null,"duplicate source even with distinct view label rejected");
        Check(BrightnessTargetGuard.Resolve([A,B with{Id=B.Id with{Target=A.Id.Target}}],Screen)==null,"duplicate target rejected");
        Check(BrightnessTargetGuard.Resolve([A,B with{Id=B.Id with{DevicePath=PathA.ToUpperInvariant()}}],Screen)==null,"duplicate interface identity aliases rejected");
        Check(BrightnessTargetGuard.Resolve([A with{Available=false},B],Screen)==null,"unavailable active target rejected");
        Check(BrightnessTargetGuard.Resolve([A with{Id=A.Id with{DevicePath=""}},B],Screen)==null,"missing interface rejected");
        Check(BrightnessTargetGuard.Resolve([A,B with{Available=false,Screen=""}],Screen)==A,"unrelated unavailable path does not disable known screen");
        Check(BrightnessTargetGuard.Resolve([A,B],@"\\.\DISPLAY9")==null,"unknown view rejected");

        var native=new WindowsMonitorLayoutAdapter.PathInfo
        {
            Source=new(){Adapter=new(){Low=11},Id=1},
            Target=new(){Adapter=new(){Low=11},Id=101,Available=1},Flags=1
        };
        Check(WindowsMonitorLayoutAdapter.ProjectBrightnessIdentity(native,Screen,PathA)==A,"native CCD source/target projection exact identity");
        native.Flags=0;
        Check(!WindowsMonitorLayoutAdapter.ProjectBrightnessIdentity(native,Screen,PathA).Available,"inactive native path remains unavailable evidence");
        native.Flags=1;native.Target.Available=0;
        Check(!WindowsMonitorLayoutAdapter.ProjectBrightnessIdentity(native,Screen,PathA).Available,"forced unavailable native target rejected");
        native.Target.Available=1;
        Check(!WindowsMonitorLayoutAdapter.ProjectBrightnessIdentity(native,Screen,null).Available,"missing native target device name unavailable");
        Check(!WindowsMonitorLayoutAdapter.ProjectBrightnessIdentity(native,null,PathA).Available,"missing native source name unavailable");
    }

    static void PureWrites()
    {
        var stable=new Fake{Range=new BrightnessRange(20,80)};
        Check(stable.Write(stable.Target,72)&&stable.Acquires==1&&stable.Released==1&&stable.Ranges==1&&
            stable.Queries==3&&stable.Writes is [{Value:63,Handle.Identity:"A"}],"unique DDC route supports normal bounded write and one acquired handle");
        Check(stable.Write(stable.Target,-10)&&stable.Writes[^1].Value==20,"range floor clamp");
        Check(stable.Write(stable.Target,130)&&stable.Writes[^1].Value==80,"range ceiling clamp");
        var huge=new Fake{Range=new BrightnessRange(0,uint.MaxValue)};
        Check(huge.Write(huge.Target,100)&&huge.Writes[0].Value==uint.MaxValue,"large native range arithmetic does not wrap");
        var remap=new Fake();remap.Swap();
        Check(!remap.Write(remap.Target,72)&&remap.Acquires==0&&remap.Writes.Count==0,"same-model GDI reassignment rejected before acquire (old production selected B)");
        var replug=new Fake{Routes=[A with{Id=A.Id with{DevicePath=PathB}},B with{Id=B.Id with{DevicePath=PathA}}]};
        Check(!replug.Write(replug.Target,72)&&replug.Acquires==0,"replug new device on same source/target IDs rejected on path");
        var adapterRemap=new Fake{Routes=[A with{Id=A.Id with{TargetAdapter=50}},B]};
        Check(!adapterRemap.Write(adapterRemap.Target,72)&&adapterRemap.Acquires==0,"different adapter target with same path rejected");
        var epoch=new Fake{Generation=6};
        Check(!epoch.Write(epoch.Target,72)&&epoch.Queries==0&&epoch.Acquires==0,"observed topology change invalidates intent even with same OS path");
        var duringQuery=new Fake();duringQuery.OnQuery=()=>duringQuery.Generation++;
        Check(!duringQuery.Write(duringQuery.Target,72)&&duringQuery.Acquires==0,"notification during preflight query invalidates intent");
        var disconnected=new Fake{Routes=[B]};
        Check(!disconnected.Write(disconnected.Target,72)&&disconnected.Acquires==0,"disconnected original route rejected");
        var unavailable=new Fake{Routes=[]};
        Check(!unavailable.Write(unavailable.Target,72)&&unavailable.Acquires==0,"failed query cannot authorize write");
        var multi=new Fake();multi.Physical[Screen]=["B","A"];
        Check(!multi.Write(multi.Target,72)&&multi.Ranges==0&&multi.Writes.Count==0&&multi.Released==1,"same-name ordinal reorder/multiple physical handles rejected");
        var noPhysical=new Fake();noPhysical.Physical[Screen]=[];
        Check(!noPhysical.Write(noPhysical.Target,72)&&noPhysical.Ranges==0&&noPhysical.Writes.Count==0,"zero physical handles rejected");
        var duringAcquire=new Fake();duringAcquire.OnAcquire=duringAcquire.Swap;
        Check(!duringAcquire.Write(duringAcquire.Target,72)&&duringAcquire.Ranges==0&&duringAcquire.Released==1,"route changed during acquire rejected before range");
        var duringRange=new Fake();duringRange.OnRange=duringRange.Swap;
        Check(!duringRange.Write(duringRange.Target,72)&&duringRange.Ranges==1&&duringRange.Writes.Count==0&&duringRange.Released==1,"route changed during native range read rejected before setter");
        var epochRange=new Fake();epochRange.OnRange=()=>epochRange.Generation++;
        Check(!epochRange.Write(epochRange.Target,72)&&epochRange.Writes.Count==0,"generation changed during range read rejected");
        var invalidRange=new Fake{Range=new(20,20)};
        Check(!invalidRange.Write(invalidRange.Target,72)&&invalidRange.Writes.Count==0&&invalidRange.Released==1,"invalid capability range rejected and lease released");
        var absentRange=new Fake{Range=null};
        Check(!absentRange.Write(absentRange.Target,72)&&absentRange.Writes.Count==0,"missing DDC support remains read-only");
        var nativeFailure=new Fake{SetterSucceeds=false};
        Check(!nativeFailure.Write(nativeFailure.Target,72)&&nativeFailure.Writes.Count==1&&nativeFailure.Released==1,"native rejection not reported successful");

        const string keyA=@"DISPLAY\SYNTH\INSTANCE-A_0",keyA1=@"DISPLAY\SYNTH\INSTANCE-A_1",keyB=@"DISPLAY\SYNTH\INSTANCE-B_0";
        Check(BrightnessTargetGuard.UniqueWmiLabel(PathA,[keyB,keyA])==1,"preserve unique WMI label hint with full instance fragment");
        Check(BrightnessTargetGuard.UniqueWmiLabel(PathA,[keyA,keyA1])==-1,"ambiguous WMI suffix match never assigns arbitrary screen label");
        Check(BrightnessTargetGuard.UniqueWmiLabel(PathA,[keyB])==-1,"same-model distinct WMI instance not confused");
        Check(BrightnessTargetGuard.UniqueWmiLabel("invalid",[keyA])==-1,"invalid interface path not used as label hint");
        Check(BrightnessTargetGuard.UniqueWmiAssociation(A,[keyA,keyB],[A,B])==0,"one-to-one WMI label association retained");
        var alias=B with{Id=B.Id with{DevicePath=PathA.Replace("{fake}","{other}")}};
        Check(BrightnessTargetGuard.UniqueWmiAssociation(A,[keyA],[A,alias])==-1,"reverse-shared WMI provider hint not attached to either route");
        int wmiCalls=0;string? written=null;int value=-1;
        bool Wmi(string key,int level){written=key;value=level;wmiCalls++;return true;}
        Check(BrightnessTargetGuard.WriteWmi(keyA,5,72,()=>5,Wmi)&&wmiCalls==1&&written==keyA&&value==72,
            "WMI keeps exact provider instance key, not GDI name or model");
        Check(!BrightnessTargetGuard.WriteWmi(keyA,5,72,()=>6,Wmi)&&wmiCalls==1,"stale WMI generation rejected");
        Check(!BrightnessTargetGuard.WriteWmi("",5,72,()=>5,Wmi)&&wmiCalls==1,"missing WMI key rejected");
        Check(BrightnessTargetGuard.WriteWmi(keyB,5,124,()=>5,Wmi)&&wmiCalls==2&&written==keyB&&value==100,"valid independent WMI provider route remains supported and bounded");
    }

    static T Field<T>(BrightnessPanel page,string name)=>(T)typeof(BrightnessPanel).GetField(name,Hidden)!.GetValue(page)!;
    static Slider[] Sliders(BrightnessPanel page)=>Field<StackPanel>(page,"rows").Children.OfType<StackPanel>()
        .SelectMany(card=>card.Children.OfType<Slider>().Concat(card.Children.OfType<System.Windows.Controls.Grid>().SelectMany(row=>row.Children.OfType<Slider>()))).ToArray();
    static void Call(BrightnessPanel page,string method,params object[] args)
    {
        var dispatcher=Dispatcher.CurrentDispatcher;
        var prior=System.Threading.SynchronizationContext.Current;
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        try
        {
            var task=((Task)typeof(BrightnessPanel).GetMethod(method,Hidden)!.Invoke(page,args)!).WaitAsync(TimeSpan.FromSeconds(5));
            var frame=new DispatcherFrame();
            _=task.ContinueWith(_=>dispatcher.BeginInvoke(new Action(()=>frame.Continue=false)),TaskScheduler.Default);
            if(!task.IsCompleted)Dispatcher.PushFrame(frame);
            task.GetAwaiter().GetResult();
        }
        finally{System.Threading.SynchronizationContext.SetSynchronizationContext(prior);}
    }
    static void Drain(BrightnessPanel page){Field<DispatcherTimer>(page,"debounce").Stop();Call(page,"ApplyPending");}
    static void Page()
    {
        var fake=new Fake();int reloads=0;
        var page=new BrightnessPanel(_=>{reloads++;return Task.FromResult(fake.Read());});
        Call(page,"Reload",true);
        var original=Sliders(page)[0];var pending=Field<Dictionary<MonitorBrightness.Entry,int>>(page,"pending");
        Check(original.Value==64&&pending.Count==0&&fake.Writes.Count==0,"actual detached page displays A without implicit write");
        original.Value=21;original.Value=72;
        Check(pending.Count==1&&pending.Values.Single()==72,"actual queued brightness gesture coalesces latest");
        fake.Swap();Drain(page);
        var refreshed=Sliders(page)[0];
        Check(fake.Writes.Count==0&&reloads==2&&refreshed.Value==39&&!ReferenceEquals(refreshed,original)&&
            Field<TextBlock>(page,"status").Text.Length>0,"old A closure rejected on GDI remap; page re-reads B and reports failure");
        original.Value=90;
        Check(pending.Count==0,"late event from replaced old slider ignored");
        refreshed.Value=57;Drain(page);
        Check(fake.Writes is [{Handle.Identity:"B",Value:57}]&&fake.Levels["A"]==64&&fake.Levels["B"]==57,
            "new B read permits B only");
        fake.Physical[Screen]=["B","A"];
        refreshed.Value=32;Drain(page);
        Check(fake.Writes.Count==1&&Sliders(page).Length==1&&Field<TextBlock>(page,"status").Text.Length>0,
            "ambiguous physical route loses write control after rejection while unrelated display still available");
        Field<DispatcherTimer>(page,"debounce").Stop();
    }

    static void PendingAcrossBatches()
    {
        var fake=new Fake();int reloads=0;
        var page=new BrightnessPanel(_=>{reloads++;return Task.FromResult(fake.Read());});
        Call(page,"Reload",true);
        var sliders=Sliders(page);
        var timer=Field<DispatcherTimer>(page,"debounce");
        timer.Interval=TimeSpan.FromHours(1);
        sliders[0].Value=71;
        // A's first worker preflight rejects a different path at the same
        // source. While that worker is in flight, a real detached B slider
        // enqueues its independent write in the next debounce batch.
        fake.Routes=[A with{Id=A.Id with{DevicePath=@"\\?\DISPLAY#SYNTH#INSTANCE-C#{fake}"}},B];
        fake.Physical[Screen]=["C"];fake.Levels["C"]=43;
        var dispatcher=Dispatcher.CurrentDispatcher;
        fake.OnQuery=()=>
        {
            fake.OnQuery=null;
            dispatcher.Invoke(()=>sliders[1].Value=51);
        };
        Drain(page);
        Check(fake.Writes.Count==0&&reloads==1&&Field<Dictionary<MonitorBrightness.Entry,int>>(page,"pending").Count==1&&
            Field<TextBlock>(page,"status").Text.Length>0,"rejected A held for readback across an independently queued next batch");
        Drain(page);
        Check(fake.Writes is [{Handle.Identity:"B",Value:51}]&&reloads==2&&Sliders(page)[0].Value==43&&
            Field<TextBlock>(page,"status").Text.Length>0,"successful later B batch cannot erase stale A failure or readback");
        timer.Stop();
    }
    static void ReadFailureAndRetry()
    {
        foreach(bool parallel in new[]{false,true})
        {
            var fake=new Fake();bool failRead=false;int reloads=0;
            var page=new BrightnessPanel(_=>
            {
                reloads++;
                return failRead?Task.FromException<List<MonitorBrightness.Entry>>(new InvalidOperationException("Synthetic display read failed")):
                    Task.FromResult(fake.Read());
            },parallel);
            Call(page,"Reload",true);
            var prior=Sliders(page)[0];
            var pending=Field<Dictionary<MonitorBrightness.Entry,int>>(page,"pending");
            var refresh=Field<System.Windows.Controls.Button>(page,"refresh");
            var status=Field<TextBlock>(page,"status");
            long revision=Field<long>(page,"rowsRevision");
            Check(prior.Value==64&&fake.Writes.Count==0,"known actual brightness from initial synthetic read");
            failRead=true;Call(page,"Reload",true);
            Check(reloads==2&&Sliders(page).Length==0&&Field<StackPanel>(page,"rows").Children.Count==0&&
                Field<long>(page,"rowsRevision")>revision&&refresh.IsEnabled&&status.Visibility==System.Windows.Visibility.Visible&&
                status.Text.Contains(Ui.Pick("Не удалось получить список экранов.","Could not list displays.")),
                "failed refresh clears stale writable rows and exposes honest retry");
            prior.Value=82;
            Check(pending.Count==0&&!Field<DispatcherTimer>(page,"debounce").IsEnabled&&fake.Writes.Count==0,
                "late detached old slider event cannot enqueue after failed read");
            failRead=false;Call(page,"Reload",true);
            var restored=Sliders(page)[0];
            Check(reloads==3&&!ReferenceEquals(prior,restored)&&restored.Value==64&&status.Text.Length==0&&refresh.IsEnabled,
                "explicit Refresh restores only newly read actual levels and clears read failure");

            restored.Value=73;fake.Swap();failRead=true;Drain(page);
            Check(reloads==4&&fake.Writes.Count==0&&Sliders(page).Length==0&&pending.Count==0&&refresh.IsEnabled&&
                status.Text.Contains(Ui.Pick("не принял настройку","rejected the change"))&&
                status.Text.Contains(Ui.Pick("Не удалось получить список экранов.","Could not list displays.")),
                "rejected write plus failed readback retains both honest failures, no optimistic stale percentage or slider");
            restored.Value=88;
            Check(pending.Count==0&&fake.Writes.Count==0,"rejected write's detached control cannot enqueue after failed readback");
            failRead=false;Call(page,"Reload",true);
            var actual=Sliders(page)[0];
            Check(actual.Value==39&&!ReferenceEquals(actual,restored)&&status.Text.Length==0&&refresh.IsEnabled,
                "explicit retry reads changed actual monitor B level, not old A or requested value");
            actual.Value=52;Drain(page);
            Check(fake.Writes is [{Handle.Identity:"B",Value:52}]&&fake.Levels["A"]==64&&fake.Levels["B"]==52,
                "recovered controls still write uniquely matched live target only");
            Field<DispatcherTimer>(page,"debounce").Stop();
        }
    }

    internal static void Run()
    {
        checks=0;PureResolution();PureWrites();Page();PendingAcrossBatches();ReadFailureAndRetry();
        Console.WriteLine($"Brightness target safety: {checks} checks passed");
    }
}