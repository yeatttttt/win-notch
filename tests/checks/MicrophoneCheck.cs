using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using WinNotch;
using WinNotch.Audio;
using WinNotch.Settings;
using WinNotch.Widgets;
using WinNotch.Windowing;
using Button=System.Windows.Controls.Button;
using TextBlock=System.Windows.Controls.TextBlock;

internal static class MicrophoneCheck
{
    static int checks;
    static void Check(bool ok,string name)
    {if(!ok)throw new InvalidOperationException("microphone: "+name);checks++;Console.WriteLine("OK microphone "+name);}
    sealed class Backend
    {
        internal readonly Queue<Action> Worker=[],Ui=[];
        internal int Opens,Writes,Disposals;
        internal string? Current="A";
        internal bool Muted,FailRead,NoWrite;
        internal Action? BeforeSet,DuringSet,VolumeChanged;
        internal readonly List<(string,bool)> Applied=[];
        internal MicrophoneController Controller;
        internal Backend()=>Controller=new(Worker.Enqueue,Ui.Enqueue,Open);
        IMicrophoneEndpoint? Open(Action invalidate)
        {
            Opens++;
            if(Current is not {} id)return null;
            VolumeChanged=invalidate;return new Endpoint(this,id,invalidate);
        }
        internal void Drain(){while(Worker.TryDequeue(out var a))a();while(Ui.TryDequeue(out var a))a();}
        sealed class Endpoint(Backend model,string id,Action callback):IMicrophoneEndpoint
        {
            public MicrophoneReading Read()=>model.FailRead?throw new InvalidOperationException("fixture failure"):new(id,"Synthetic communications mic",model.Muted);
            public bool IsCurrentCommunicationsDefault()=>model.Current==id;
            public void SetMute(bool desired)
            {
                model.BeforeSet?.Invoke();model.Writes++;model.Applied.Add((id,desired));
                if(!model.NoWrite)model.Muted=desired;
                callback();model.DuringSet?.Invoke();
            }
            public void Dispose()=>model.Disposals++;
        }
    }
    static MicrophoneIntent Intent(MicrophoneSnapshot state)=>new(state.Revision,state.Reading!.Value,!state.Reading.Value.Muted);
    static void Pure()
    {
        var b=new Backend();var c=b.Controller;var owner=new object();var other=new object();
        c.Refresh(owner);Check(c.Snapshot(owner).Busy&&!c.Snapshot(owner).Reading.HasValue,"read pending has no fabricated state");b.Drain();
        var initial=c.Snapshot(owner);Check(initial.Reading is {EndpointId:"A",Muted:false}&&b.Writes==0,"read actual synthetic communications device without write");
        Check(!c.Submit(other,Intent(initial))&&c.Submit(owner,Intent(initial))&&!c.Submit(owner,Intent(initial)),"only current owner and one reservation");
        c.InvalidateRoute();b.Drain();Check(b.Writes==0&&c.Snapshot(owner).Reading==null,"default change before worker revokes pending");
        c.Refresh(owner);b.Drain();var fresh=c.Snapshot(owner);
        Check(!c.Submit(owner,Intent(initial))&&c.Submit(owner,Intent(fresh)),"same-ID reconnect needs fresh revision");
        b.Drain();Check(b.Applied.SequenceEqual([("A",true)])&&c.Snapshot(owner).Reading is {Muted:true},"explicit mute and same-endpoint readback");
        var mute=c.Snapshot(owner);Check(c.Submit(owner,Intent(mute)),"explicit unmute requested only from verified muted state");
        b.Current="B";b.Drain();Check(b.Writes==1&&c.Snapshot(owner).Reading==null,"changed native default without notification refuses old target");
        c.Refresh(owner);b.Drain();var bState=c.Snapshot(owner);Check(bState.Reading is {EndpointId:"B"},"fresh B reading independent of friendly name");
        Check(c.Submit(owner,Intent(bState)),"reserve B");c.SessionEvent(true);c.SessionEvent(false);b.Drain();
        Check(b.Writes==1&&c.Snapshot(owner).Reading==null,"lock before changed UI revokes; physical unlock cannot publish the old intent");
        c.Refresh(owner);b.Drain();Check(c.Snapshot(owner).Reading==null,"blocked until UI unlock");
        c.ApplySessionUnlock();c.Refresh(owner);b.Drain();
        var r=c.Snapshot(owner);Check(r.Reading.HasValue&&c.Submit(owner,Intent(r)),"new explicit read enables only fresh action");
        c.Close(owner);b.Drain();Check(b.Writes==1&&!c.Snapshot(owner).Reading.HasValue,"route retirement before admission suppresses setter");
        c.Refresh(other);b.Drain();var next=c.Snapshot(other);
        b.NoWrite=true;Check(c.Submit(other,Intent(next)),"explicit attempt fixture");b.Drain();
        Check(b.Writes==2&&c.Snapshot(other).Reading==null,"failed readback disables; no retry or false success");
        b.NoWrite=false;c.Refresh(other);b.Drain();var held=c.Snapshot(other);
        b.BeforeSet=()=>{c.SessionEvent(true);Check(!c.Submit(other,Intent(held)),"admitted native setter holds slot under physical lock");};
        Check(c.Submit(other,Intent(held)),"held setter reserved");b.Drain();b.BeforeSet=null;
        Check(b.Writes==3&&c.Snapshot(other).Reading==null,"already admitted setter finishes only same endpoint, no lock-time publication");
        c.SessionEvent(false);c.ApplySessionUnlock();c.Refresh(other);b.Drain();var route=c.Snapshot(other);
        b.DuringSet=()=>{b.Current="A";c.InvalidateRoute();b.Current="B";c.InvalidateRoute();};
        Check(c.Submit(other,Intent(route)),"reserve before route ABA");b.Drain();b.DuringSet=null;
        Check(b.Writes==4&&c.Snapshot(other).Reading==null,"route ABA during setter cannot restore stale reading");
        c.Refresh(other);b.Drain();var prior=c.Snapshot(other);var retired=b.VolumeChanged;
        c.Refresh(other);b.Drain();var current=c.Snapshot(other);retired!();b.Drain();
        Check(c.Snapshot(other)==current&&prior.Revision!=current.Revision,"late notification from retired binding cannot invalidate new state");
        b.VolumeChanged!();b.Drain();Check(c.Snapshot(other).Reading==null&&!c.Submit(other,Intent(current)),"external mute/volume invalidates revision immediately");
        b.FailRead=true;c.Refresh(other);b.Drain();Check(c.Snapshot(other).Reading==null,"read exception fails closed");
        b.FailRead=false;b.Current=null;c.Refresh(other);b.Drain();Check(c.Snapshot(other).Reading==null,"missing communications default not replaced by playback");
        c.Dispose();b.Drain();Check(b.Writes==4&&!c.Submit(other,Intent(current)),"dispose permanently retires candidate");
        var explicitUnmute=new Backend{Muted=true};var unmuteController=explicitUnmute.Controller;
        unmuteController.Refresh(owner);explicitUnmute.Drain();
        Check(unmuteController.Submit(owner,Intent(unmuteController.Snapshot(owner))),"fresh verified muted reading permits explicit unmute");
        explicitUnmute.Drain();
        Check(explicitUnmute.Applied.SequenceEqual([("A",false)])&&unmuteController.Snapshot(owner).Reading is {EndpointId:"A",Muted:false},
            "explicit unmute and same-endpoint readback");
        unmuteController.Dispose();explicitUnmute.Drain();
    }
    static IEnumerable<T> Find<T>(DependencyObject source)where T:DependencyObject
    {
        if(source is T item)yield return item;
        foreach(var child in LogicalTreeHelper.GetChildren(source).OfType<DependencyObject>())
            foreach(var value in Find<T>(child))yield return value;
    }
    static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
    static void Surface(bool en,bool portrait,double dpi)
    {
        var folder=Directory.CreateTempSubdirectory("WinNotch-microphone-");
        var b=new Backend();var shell=new Capsule(folder.FullName,dismissOnOutsideClick:false);
        try
        {
            shell.Configure(new Preferences(SectionFirst:true,SectionHiddenTabs:0,AutoClipboard:false,English:en,Accent:6));
            shell.SetDock(new DockPosition("Synthetic",portrait?DockEdge.Right:DockEdge.Top,true));
            shell.MicrophoneCandidate=b.Controller;shell.MicrophoneRouteProof=()=>shell.Expanded&&!shell.PageOpen&&!shell.FileDropActive;
            shell.Toggle();shell.ShowCompactTab(Capsule.CompactTab.Mixer,false,explicitRoute:true);
            var view=(SoundAndDisplay)shell.CurrentWidget!;
            view.RenderLevels([new AppMixer.Row("master","Synthetic playback",52,MasterEndpointId:"playback")]);
            var pane=Find<ParallelMicrophonePane>(view).Single();var refresh=Find<Button>(pane).Single(x=>Equals(x.Tag,"microphone-refresh"));var mute=Find<Button>(pane).Single(x=>Equals(x.Tag,"microphone-mute"));
            var capture=typeof(SectionShellCheck).GetMethod("Capture",BindingFlags.Static|BindingFlags.NonPublic)!;
            var key=$"{(en?"en":"ru")}-{(portrait?"portrait":"wide")}-{dpi*100:0}";
            void Layout(string phase)=>capture.Invoke(null,[shell,"microphone-"+key+"-"+phase,portrait,dpi,null]);
            Check(!mute.IsEnabled&&b.Writes==0,"actual scoped Mixer unknown state disables mute");
            Click(refresh);b.Drain();Layout("unmuted");
            Check(mute.IsEnabled&&Find<TextBlock>(pane).Any(t=>t.Text=="Synthetic communications mic")&&b.Writes==0,"actual route uses synthetic capture name separate from playback");
                        var disclosure=Find<TextBlock>(pane).Single(t=>Equals(t.Tag,"microphone-privacy-disclosure"));
            var disclosureBounds=disclosure.TransformToAncestor(view).TransformBounds(new Rect(disclosure.RenderSize));
            var actionBounds=mute.TransformToAncestor(view).TransformBounds(new Rect(mute.RenderSize));
            Check(mute.ActualHeight>=20&&mute.ActualWidth>=60&&actionBounds.Right<=view.ActualWidth+.5&&
                disclosureBounds.Bottom<=view.ActualHeight+.5&&disclosure.ActualHeight>=10,"action and privacy disclosure fit visible compact geometry");
            Click(mute);Click(mute);b.Drain();Layout("muted");
            Check(b.Writes==1&&b.Muted&&mute.IsEnabled&&Equals(mute.Content,en?"Unmute":"Включить"),"explicit action updates only verified readback");
            Click(mute);
            _=shell.PreviewFileDrop(false,true,new System.Windows.Point(0,0));
            Check(!shell.FileDropActive,"rejected non-file gesture never hides Mixer");
            _=shell.PreviewFileDrop(true,true,new System.Windows.Point(0,0));
            Check(shell.FileDropActive&&ReferenceEquals(shell.CurrentWidget,view),"accepted format negotiation hides retained Mixer without payload access");
            b.Drain();
            Check(b.Writes==1&&b.Muted,"accepted file drag revokes queued unmute before hiding Mixer");
            shell.EndFileDrag(false);b.Drain();
            Check(!shell.FileDropActive&&!mute.IsEnabled&&b.Writes==1&&b.Opens==1,"drag end never rearms or writes automatically");
            Click(refresh);b.Drain();
            Check(mute.IsEnabled&&b.Opens==2&&b.Muted,"fresh explicit refresh after drag recovers verified endpoint");
            Click(mute);shell.ShowCompactTab(Capsule.CompactTab.System,false,remember:false);b.Drain();
            Check(b.Writes==1,"actual route leave revokes queued unmute");
            shell.ShowCompactTab(Capsule.CompactTab.Mixer,false,explicitRoute:true);var next=(SoundAndDisplay)shell.CurrentWidget!;
            var nextPane=Find<ParallelMicrophonePane>(next).Single();var nextRefresh=Find<Button>(nextPane).Single(x=>Equals(x.Tag,"microphone-refresh"));
            Click(refresh);b.Drain();Check(b.Opens==2,"retired surface cannot reopen microphone binding");
            Click(nextRefresh);b.Drain();var nextMute=Find<Button>(nextPane).Single(x=>Equals(x.Tag,"microphone-mute"));
            Click(nextMute);shell.ClipboardTemplateSessionChanged(Microsoft.Win32.SessionSwitchReason.SessionLock);b.Drain();
            Check(b.Writes==1&&!nextMute.IsEnabled,"actual session event pre-dispatch revokes queued unmute");
            shell.SetClipboardSessionLocked(true);shell.ClipboardTemplateSessionChanged(Microsoft.Win32.SessionSwitchReason.SessionUnlock);shell.SetClipboardSessionLocked(false);
            b.Drain();Check(b.Writes==1,"unlock never un-mutes");
            shell.Toggle();b.Drain();
        }
        finally{shell.MicrophoneCandidate=null;shell.Close();b.Controller.Dispose();b.Drain();folder.Delete(true);}
    }
    internal static void Run()
    {
        checks=0;Pure();Surface(false,false,1);Surface(true,true,1.5);Surface(false,true,1.25);
        Console.WriteLine($"Microphone candidate: {checks} checks passed; synthetic endpoint only");
    }
}
