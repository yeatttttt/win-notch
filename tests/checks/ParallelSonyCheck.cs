using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Headphones;
using WinNotch.Widgets;
using Border=System.Windows.Controls.Border;
using Button=System.Windows.Controls.Button;
using Size=System.Windows.Size;
using Point=System.Windows.Point;
using Brushes=System.Windows.Media.Brushes;
using Parallel=WinNotch.Widgets.Parallel;

internal static class ParallelSonyCheck
{
    static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException("Parallel Sony: "+label);
        Console.WriteLine("OK Parallel Sony "+label);
    }
    static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T value)yield return value;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    static bool Shown(DependencyObject node)
    {
        for(DependencyObject? n=node;n!=null;n=VisualTreeHelper.GetParent(n))
            if(n is UIElement element&&element.Visibility!=Visibility.Visible)return false;
        return true;
    }
    static void Wait(Task task)
    {
        var watch=System.Diagnostics.Stopwatch.StartNew();
        while(!task.IsCompleted&&watch.Elapsed<TimeSpan.FromSeconds(10))
        {
            var frame=new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));
            Dispatcher.PushFrame(frame);Thread.Sleep(1);
        }
        if(!task.IsCompleted)throw new TimeoutException("Parallel Sony fixture timed out.");
        task.GetAwaiter().GetResult();
    }

    internal static void Run()
    {
        var saved=System.Threading.SynchronizationContext.Current;
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            foreach(bool english in new[]{false,true})
            foreach(bool narrow in new[]{false,true})
            foreach(double dpi in new[]{1d,1.25,1.5})
            {
                var root=new Border{Background=Brushes.Black,Padding=new Thickness(10),UseLayoutRounding=true};
                root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
                Ui.Apply(root.Resources,english);Oled.Apply(root.Resources,6);
                int physicalCalls=0;
                using var provider=new SonyHeadphoneProvider(Dispatcher.CurrentDispatcher,(_,_)=>{physicalCalls++;return Task.FromException<IHeadphoneTransport>(new InvalidOperationException("No hardware in fixture"));},Path.Combine("artifacts","parallel-sony-fixture-seen"));
                var field=typeof(SonyHeadphoneProvider).GetField("current",BindingFlags.NonPublic|BindingFlags.Instance)!;
                var baseline=new SonyState(Seen:true,Connected:true,Ready:true,Noise:new(NoiseMode.Ambient,12,false,0x17),
                    Eq:new(0xa0,4,new int[]{3,2,1,0,-1,-2,-3,1,0,-1}),Dsee:true,Speak:true,Sensitivity:0,Timeout:1,Power:0x10,
                    Wearing:true,BackgroundMusic:true,Room:1,Cinema:false,Sources:[new("111111111111","Synthetic PC",true,true),new("222222222222","Synthetic phone",true,false),
                        new("333333333333","Synthetic laptop",false,false)],SourceSwitchEnabled:true,MaxConnections:2,Model:"WH-1000XM6",Firmware:"3.1.5",Codec:"AAC");
                field.SetValue(provider,baseline);
                var commands=new List<(int Level,bool Focus)>();TaskCompletionSource<bool>? nextGate=null;bool fail=false;
                SonyPage? page=null;
                void State(SonyState state){field.SetValue(provider,state);page?.RenderState();}
                async Task<bool> Send(int level,bool focus)
                {
                    commands.Add((level,focus));
                    State(provider.State with{Busy=true,Error=null});
                    if(nextGate is {} pending){nextGate=null;await pending.Task;}
                    if(provider.State is not {Connected:true,Ready:true,Noise:{Mode:NoiseMode.Ambient} noise})return false;
                    if(fail){fail=false;State(provider.State with{Busy=false,Error="confirm"});return false;}
                    State(provider.State with{Busy=false,Noise=noise with{Level=level,Focus=focus}});
                    return true;
                }
                page=new SonyPage(provider,true,Send,Path.Combine("artifacts","parallel-sony-fixture-presets.json"));
                using var cleanup=page;root.Child=page;
                double width=narrow?306:736,height=narrow?470:440;
                void Layout(string phase,bool end=false)
                {
                    VisualTreeHelper.SetRootDpi(root,new DpiScale(dpi,dpi));
                    root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();
                    if(end){page.DetailScroller.ScrollToEnd();root.UpdateLayout();}
                    root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();
                    if(Directory.Exists("artifacts"))
                    {
                        var bitmap=new RenderTargetBitmap((int)Math.Ceiling(width*dpi),(int)Math.Ceiling(height*dpi),96*dpi,96*dpi,PixelFormats.Pbgra32);
                        bitmap.Render(root);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
                        using var output=File.Create($"artifacts/parallel-sony-{(english?"en":"ru")}-{(narrow?"portrait":"wide")}-{phase}-{dpi*100:0}.png");png.Save(output);
                    }
                }
                bool TextVisible(string value)=>Find<TextBlock>(page).Any(t=>Shown(t)&&t.Text.Contains(value,StringComparison.Ordinal));
                Button Named(string value)=>Find<Button>(page).Single(b=>Shown(b)&&AutomationProperties.GetName(b)==value);
                Layout("ambient");
                Check(page.ParallelPresentation&&page.Header.Background==Brushes.Transparent&&Find<Border>(page).Count(b=>Equals(b.Tag,"sony-detail-tab-marker")&&Shown(b))==1,"native flat header and one selected secondary tab");
                Check(page.AmbientLevel.Minimum==1&&page.AmbientLevel.Maximum==20&&page.AmbientLevel.Value==12&&page.AmbientValue.Text=="12 / 20"&&page.AmbientLevel.IsEnabled,"actual confirmed Ambient level 1–20 reachable");
                Check(TextVisible(english?"Noise Canceling":"Шумоподавление")&&TextVisible("DSEE Extreme")&&TextVisible("Speak-to-Chat")&&TextVisible(english?"Room Size":"Размер комнаты"),"reported ANC, listening/room, DSEE and Speak features preserved");
                var focus=Named(english?"Focus on Voice":"Фокус на голосе");
                Check(TextVisible(english?"Reduces some noise, lets voices through.":"Снижает часть шума, пропускает речь.")&&
                    AutomationProperties.GetHelpText(focus).Contains(english?"voices":"речь")&&focus.ToolTip!.ToString()!.Contains(english?"voices":"речь"),"Focus on Voice has real visible and accessible Ambient explanation, separate from Speak-to-Chat");
                var listenIcons=Find<System.Windows.Shapes.Path>(page).Where(p=>Equals(p.Tag,"sony-listening-mode-icon")).ToArray();
                Check(listenIcons.Length==3&&listenIcons.All(p=>p.Width==16&&p.Height==16&&p.ActualWidth<=16.5&&p.ActualHeight<=16.5)&&
                    Named(english?"Background Music":"Фоновая музыка").ActualWidth==30&&Named(english?"Cinema":"Кино").ActualWidth==30,"listening glyphs fit circles without shrinking full click targets");
                Check(page.AmbientLevel.ActualWidth>40&&page.AmbientLevel.ActualWidth<width&&page.AmbientValue.ActualWidth<=width,"ambient track and value bounded");
                if(narrow)
                {
                    var anchored=page.Header.TranslatePoint(new Point(),root);
                    Check(page.DetailScroller.ScrollableHeight>0,"narrow native detail has deliberate content scroll");
                    Layout("ambient-bottom",true);
                    Check(page.Header.TranslatePoint(new Point(),root)==anchored,"header anchored while accessing lower settings");
                    page.DetailScroller.ScrollToTop();root.UpdateLayout();
                }
                else Check(page.DetailScroller.ScrollableHeight<=3,$"wide reported full Sound settings fit the native viewport: extent {page.DetailScroller.ExtentHeight:F1}, viewport {page.DetailScroller.ViewportHeight:F1}, scroll {page.DetailScroller.ScrollableHeight:F1}");

                // One in-flight write plus newest pending value, always preserving
                // the same real slider through Busy/readback transitions.
                var gate=new TaskCompletionSource<bool>();nextGate=gate;
                var rowParent=page.AmbientLevel.Parent;
                page.AmbientLevel.Value=13;
                Check(commands.Count==1&&commands[0]==(13,false)&&provider.State.Noise!.Level==12&&page.AmbientLevel.IsEnabled,"first requested level uses injected writer and keeps confirmed state unchanged");
                page.AmbientLevel.Value=16;page.AmbientLevel.Value=19;Layout("pending");
                Check(commands.Count==1&&page.AmbientValue.Text=="19 / 20"&&page.AmbientValue.Foreground==Parallel.Warning&&AutomationProperties.GetName(page.AmbientValue).Contains(english?"Awaiting":"Ожидает")&&ReferenceEquals(rowParent,page.AmbientLevel.Parent),"busy drag keeps one stable slider and labels requested level unconfirmed");
                gate.SetResult(true);Wait(page.AmbientIdle);Layout("settled");
                Check(commands.Select(x=>x.Level).SequenceEqual(new[]{13,19})&&provider.State.Noise!.Level==19&&page.AmbientLevel.Value==19&&page.AmbientValue.Foreground==Parallel.Ink,"latest value wins with confirmed readback after settling");

                fail=true;page.AmbientLevel.Value=20;Wait(page.AmbientIdle);Layout("unconfirmed");
                Check(provider.State.Noise!.Level==19&&page.AmbientLevel.Value==19&&page.AmbientValue.Text=="19 / 20"&&TextVisible(english?"Change not confirmed":"Изменение не подтверждено"),"failed write restores confirmed level and does not claim applied change");

                State(baseline with{Noise=baseline.Noise! with{Mode=NoiseMode.Anc},BackgroundMusic=false});
                Layout("anc");
                Check(!Shown(page.AmbientLevel)||page.AmbientLevel.Parent==null||!Find<Slider>(page).Contains(page.AmbientLevel),"non-Ambient mode has no visible level slider");
                State(baseline with{Noise=baseline.Noise! with{Mode=NoiseMode.Ambient,Level=0}});
                Layout("level-unknown");Check(!page.AmbientLevel.IsEnabled&&page.AmbientValue.Text=="—","unreported ambient level stays unknown and is not writable");
                State(baseline);Layout("waiting-before");
                if(narrow){page.DetailScroller.ScrollToVerticalOffset(Math.Min(30,page.DetailScroller.ScrollableHeight));root.UpdateLayout();Layout("waiting-before");}
                var yBefore=page.AmbientLevel.TranslatePoint(new Point(),root).Y;
                var scrollerBefore=page.DetailScroller.TranslatePoint(new Point(),root).Y;
                double viewport=page.DetailScroller.ViewportHeight,extent=page.DetailScroller.ExtentHeight,offset=page.DetailScroller.VerticalOffset;
                bool Stable()=>Math.Abs(page.AmbientLevel.TranslatePoint(new Point(),root).Y-yBefore)<.6&&Math.Abs(page.DetailScroller.TranslatePoint(new Point(),root).Y-scrollerBefore)<.6&&
                    Math.Abs(page.DetailScroller.ViewportHeight-viewport)<.6&&Math.Abs(page.DetailScroller.ExtentHeight-extent)<.6&&Math.Abs(page.DetailScroller.VerticalOffset-offset)<.6;
                State(baseline with{Busy=true});Layout("waiting");
                var notice=Find<TextBlock>(page).Single(x=>Equals(x.Tag,"sony-detail-status"));
                Check(!page.AmbientLevel.IsEnabled&&notice.Text==(english?"Awaiting response":"Ожидаем ответ")&&AutomationProperties.GetName(notice).Contains(english?"not yet confirmed":"ещё не подтверждено")&&Stable(),"pending hardware state remains in fixed header and never shifts control, viewport, extent or scroll offset");
                State(baseline with{Error="confirm"});Layout("waiting-failed");
                Check(Stable()&&TextVisible(english?"Change not confirmed":"Изменение не подтверждено")&&AutomationProperties.GetName(notice).Contains(english?"Refresh state":"Обновите состояние"),"failed confirmation retained in same accessible header with no layout jump");
                State(baseline);Layout("waiting-settled");Check(Stable()&&page.AmbientLevel.IsEnabled,"verified settled readback maintains all content geometry");
                State(baseline with{Busy=true});
                page.SelectSection(1);Layout("eq-waiting");Check(Find<Slider>(page).Where(x=>x.Orientation==System.Windows.Controls.Orientation.Vertical).All(x=>!x.IsEnabled),"busy hardware does not offer competing EQ live writes");
                page.SelectSection(2);Layout("multipoint-waiting");Check(!Named(english?"Play here":"Выбрать звук").IsEnabled,"busy hardware disables concurrent source switching");
                page.SelectSection(0);
                State(baseline);

                page.SelectSection(1);Layout("eq");
                var faders=Find<Slider>(page).Where(x=>x.Orientation==System.Windows.Controls.Orientation.Vertical).ToArray();
                Check(faders.Length==10&&faders.Select(x=>x.Value).SequenceEqual(baseline.Eq!.Bands.Select(x=>(double)x))&&faders.All(x=>x.ActualWidth>0&&x.ActualWidth<=width)&&Find<Border>(page).Any(x=>Equals(x.Tag,"sony-eq-zero")&&Shown(x)),"ten real equalizer bands, confirmed signed values and zero line preserved");
                Check(Named(english?"Apply 10 bands":"Применить 10 полос").IsEnabled&&Named(english?"Save locally":"Сохранить локально").IsEnabled,"verified EQ apply and local preset action reachable");
                if(narrow)Layout("eq-bottom",true);
                page.SelectSection(2);Layout("multipoint");
                Check(TextVisible("Synthetic PC")&&TextVisible("Synthetic phone")&&TextVisible("Synthetic laptop")&&TextVisible("2 / 2"),"reported multipoint rows and capacity preserved");
                State(provider.State with{MaxConnections=null});Layout("multipoint-unknown-capacity");
                Check(TextVisible(english?"Connected: 2":"Подключено: 2")&&!TextVisible("2 / 2"),"unknown maximum connection count not invented");

                page.SelectSection(0);State(baseline);
                var cancelGate=new TaskCompletionSource<bool>();nextGate=cancelGate;
                page.AmbientLevel.Value=17;page.AmbientLevel.Value=18;
                int before=commands.Count;
                State(new SonyState(Seen:true,Connected:false,Ready:false,Model:"WH-1000XM6"));
                cancelGate.SetResult(true);Wait(page.AmbientIdle);Layout("disconnected");
                Check(commands.Count==before&&page.AmbientValue.Text=="—"&&!page.AmbientLevel.IsEnabled&&TextVisible(english?"Headphones disconnected":"Наушники не подключены"),"disconnect cancels pending ambient requests and hides stale command groups");
                page.SelectSection(1);Layout("eq-local");
                Check(TextVisible(english?"Local editor":"Локальный редактор")&&!Named(english?"Apply 10 bands":"Применить 10 полос").IsEnabled&&Named(english?"Save locally":"Сохранить локально").IsEnabled,"offline local editor remains useful without pretending hardware apply");
                Check(physicalCalls==0,"no physical provider transport started or called in fixture");
            }
        }
        finally{System.Threading.SynchronizationContext.SetSynchronizationContext(saved);}
    }
}
