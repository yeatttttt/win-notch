#if FLIGHT_RECORDER_SMOKE && FLIGHT_RECORDER_CANDIDATE
using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WinNotch.Widgets;
using Parallel=WinNotch.Widgets.Parallel;

namespace WinNotch.Integration;

// Standalone diagnostic entry point for the explicit candidate smoke build.
// This does not construct Core, Capsule, LiveData, preferences, clipboard,
// updates, device discovery, OS privacy hooks, or actual performance readers.
// Synthetic aggregate values enter the same candidate feed/owner/view only.
internal static class FlightRecorderSmokeShell
{
    [STAThread] static int Main()
    {
        using var mutex=new Mutex(true,@"Local\WinNotch.FlightRecorder.SyntheticSmoke",out bool first);
        if(!first)return 1;
        var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
        using var feed=new FlightRecorderFeed(()=>Environment.TickCount64);
        if(!feed.Attach())return 2;
        bool simulatedLocked=false;using var privacy=new FlightRecorderCandidatePrivacy(feed,()=>!simulatedLocked);
        var owner=new FlightRecorderCandidateViewOwner(feed,privacy);var page=new ParallelFlightRecorderPage(owner);
        var panel=new StackPanel();
        var title=Parallel.Text("WinNotch · синтетическая проверка",16,Parallel.Ink,true);title.TextWrapping=TextWrapping.Wrap;panel.Children.Add(title);
        var disclosure=Parallel.Text("Только искусственные CPU/GPU/RAM. Данные ПК, настройки WinNotch и сеть не используются. Файлы не сохраняются.",12,Parallel.Warning);disclosure.TextWrapping=TextWrapping.Wrap;disclosure.Margin=new(0,5,0,9);panel.Children.Add(disclosure);
        var lockButton=new Button{Content="Имитировать блокировку",MinHeight=34,Margin=new(0,0,0,12)};
        lockButton.Click+=(_,_)=>
        {
            simulatedLocked=!simulatedLocked;privacy.SessionChanged(simulatedLocked?SessionSwitchReason.SessionLock:SessionSwitchReason.SessionUnlock);
            lockButton.Content=simulatedLocked?"Имитировать разблокировку":"Имитировать блокировку";
        };
        panel.Children.Add(lockButton);panel.Children.Add(page);
        var content=new Border{Background=Brushes.Black,Padding=new Thickness(14),UseLayoutRounding=true};
        content.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
        Ui.Apply(content.Resources,false);Oled.Apply(content.Resources,3);
        content.Child=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,CanContentScroll=false};
        var window=new Window{Title="WinNotch Flight Recorder — синтетическая проверка",Width=420,Height=760,MinWidth=320,MinHeight=300,WindowStartupLocation=WindowStartupLocation.CenterScreen,Background=Brushes.Black,Content=content};
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};int sample=0;bool closed=false;
        void RefreshTimer()
        {
            if(closed)return;
            if(feed.ReadState().History.State==FlightRecorderTimeline.Mode.Armed)
            {if(!timer.IsEnabled){sample=0;timer.Start();}}
            else timer.Stop();
        }
        void Changed(){if(window.Dispatcher.CheckAccess())RefreshTimer();else window.Dispatcher.BeginInvoke(new Action(RefreshTimer),DispatcherPriority.Background);}
        feed.Changed+=Changed;
        timer.Tick+=(_,_)=>
        {
            var admission=feed.CaptureAdmission();if(admission==null){timer.Stop();return;}
            int n=sample++;if(n%29 is 12 or 13)return; // visible omitted buckets, not zero
            double cpu=n%37 is >=15 and <=20?96:20+(n*17)%24;
            double? gpu=n%19 is >=8 and <=10?null:31+(n*7)%26;
            double ram=48+Math.Sin(n/4d)*5;
            feed.Publish(admission,new(cpu,gpu,ram,null));
        };
        window.Closed+=(_,_)=>{closed=true;timer.Stop();feed.Changed-=Changed;page.Dispose();privacy.Dispose();feed.Clear();};
        // Simulated evidence only. No user system query, no automatic Arm.
        privacy.InitializeAfterHooks();return app.Run(window);
    }
}
#endif
