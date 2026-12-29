using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Integration;
using WinNotch.Widgets;
using Border=System.Windows.Controls.Border;
using Button=System.Windows.Controls.Button;
using TextBox=System.Windows.Controls.TextBox;
using Size=System.Windows.Size;
using Point=System.Windows.Point;
using Brushes=System.Windows.Media.Brushes;
using Parallel=WinNotch.Widgets.Parallel;

internal static class ParallelWeatherDetailCheck
{
    static int checks;
    static void Check(bool success,string label)
    {if(!success)throw new InvalidOperationException("Parallel Weather detail: "+label);checks++;Console.WriteLine("OK Parallel Weather "+label);}
    static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T item)yield return item;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    static void Pump()
    {
        var frame=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));Dispatcher.PushFrame(frame);
    }
    static void Wait(Task task)
    {
        var watch=System.Diagnostics.Stopwatch.StartNew();
        while(!task.IsCompleted&&watch.Elapsed<TimeSpan.FromSeconds(10)){Pump();Thread.Sleep(1);}
        if(!task.IsCompleted)throw new TimeoutException("Weather detached callback did not settle");
        task.GetAwaiter().GetResult();
    }
    static Forecast Weather(string place)=>new(place,-9,2,7,68,
        Enumerable.Range(0,5).Select(i=>new Forecast.Day(DateTime.Today.AddDays(i),i%4,-10-i,-7+i)).ToArray());
    static Border Host(bool en,double dpi)
    {
        var root=new Border{Background=Brushes.Black,Padding=new(10),UseLayoutRounding=true};
        root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
        Ui.Apply(root.Resources,en);Oled.Apply(root.Resources,6);VisualTreeHelper.SetRootDpi(root,new DpiScale(dpi,dpi));return root;
    }
    static void Layout(Border root,WeatherPage page,double width,double dpi,string? snap=null)
    {
        double height=page.HeightAt(width-20)+20;
        root.InvalidateMeasure();root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();Pump();root.UpdateLayout();
        Check(Find<ScrollViewer>(page).First().ScrollableHeight<=1,"measured full Weather state has no phantom vertical scroll "+(snap??"layout"));
        if(snap!=null)
        {
            var bmp=new RenderTargetBitmap((int)Math.Ceiling(width*dpi),(int)Math.Ceiling(height*dpi),dpi*96,dpi*96,PixelFormats.Pbgra32);
            bmp.Render(root);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
            using var output=File.Create("artifacts/parallel-weather-detail-"+snap+".png");png.Save(output);
        }
    }
    static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static T Tagged<T>(WeatherPage page,string tag) where T:FrameworkElement=>Find<T>(page).Single(x=>Equals(x.Tag,tag));
    static void CityEdit()
    {
        foreach(bool en in new[]{false,true})foreach(bool narrow in new[]{false,true})foreach(double dpi in new[]{1d,1.5})
        {
            var root=Host(en,dpi);using var data=new LiveData();int fallback=0,saves=0;
            var page=new WeatherPage(data,()=>fallback++,parallel:true);
            string oldQuery="Kazan, Russia",oldPlace=en?"Kazan · Russia":"Казань · Россия",newQuery="Berlin, Germany";
            string newPlace=en?"Berlin · Germany":"Берлин · Германия";double width=narrow?346:744;
            string label=$"{(en?"en":"ru")}-{(narrow?"portrait":"wide")}-{dpi*100:0}";
            string? capturedExpected=null,capturedDesired=null;
            TaskCompletionSource? pending=null;
            page.SaveCityRequested=(expected,desired)=>
            {
                saves++;capturedExpected=expected;capturedDesired=desired;
                return pending?.Task??Task.CompletedTask;
            };
            root.Child=page;page.RenderParallelState(Weather(oldPlace),false,oldQuery,DateTime.Now);Layout(root,page,width,dpi,"city-overview-"+label);
            var city=Find<Button>(page).Single(b=>b.Name=="WeatherChangeCity");
            Check(city.Content is TextBlock title&&title.Text==oldPlace&&city.Focusable&&city.ToolTip!=null,label+" city title itself is an accessible action, no caret or duplicate label");
            Click(city);Layout(root,page,width,dpi,"city-edit-"+label);
            var draft=Tagged<TextBox>(page,"weather-city-draft");
            var save=Tagged<Button>(page,"weather-city-save");var cancel=Tagged<Button>(page,"weather-city-cancel");
            Check(page.CityEditing&&!page.CitySaving&&draft.Text==oldQuery&&draft.MaxLength==100&&save.IsEnabled&&cancel.IsEnabled&&saves==0&&fallback==0,label+" inline draft is actual persisted query, no network/commit on open");
            draft.Text=newQuery;draft.SelectionStart=5;
            page.RenderParallelState(Weather(oldPlace),false,oldQuery,DateTime.Now.AddMinutes(1));Layout(root,page,width,dpi);
            Check(ReferenceEquals(draft,Tagged<TextBox>(page,"weather-city-draft"))&&draft.Text==newQuery&&draft.SelectionStart==5&&saves==0,label+" snapshot update preserves same draft and caret");
            pending=new(TaskCreationOptions.RunContinuationsAsynchronously);var failed=page.CommitInlineCityAsync();Layout(root,page,width,dpi,"city-saving-"+label);
            Check(page.CitySaving&&saves==1&&capturedExpected==oldQuery&&capturedDesired==newQuery&&!draft.IsEnabled&&!save.IsEnabled&&!cancel.IsEnabled&&page.TryCloseParallelDetailOrEdit()&&page.CityEditing,label+" one explicit CAS save, Escape cannot pretend cancel admission");
            pending.SetException(new IOException("Synthetic store failure"));Wait(failed);Layout(root,page,width,dpi,"city-error-"+label);
            Check(!page.CitySaving&&page.CityEditing&&draft.Text==newQuery&&save.IsEnabled&&cancel.IsEnabled&&
                Find<TextBlock>(page).Any(t=>t.Text.Contains(en?"Could not save city":"Не удалось сохранить город")&&t.Foreground==Parallel.Danger),
                label+" failed persistence retains old forecast and complete draft, honest actionable error");
            Click(cancel);Layout(root,page,width,dpi);
            Check(!page.CityEditing&&saves==1&&Find<Button>(page).Single(b=>b.Name=="WeatherChangeCity").Content is TextBlock old&&old.Text==oldPlace,label+" Cancel retains old actual place without mutation");
            Click(Find<Button>(page).Single(b=>b.Name=="WeatherChangeCity"));Layout(root,page,width,dpi);
            Tagged<TextBox>(page,"weather-city-draft").Text=newQuery;
            pending=null;page.SaveCityRequested=(expected,desired)=>{
                saves++;capturedExpected=expected;capturedDesired=desired;
                page.RenderParallelState(Weather(newPlace),false,desired,DateTime.Now);return Task.CompletedTask;
            };
            Wait(page.CommitInlineCityAsync());Layout(root,page,width,dpi,"city-saved-"+label);
            Check(!page.CityEditing&&saves==2&&capturedExpected==oldQuery&&capturedDesired==newQuery&&
                Find<Button>(page).Single(b=>b.Name=="WeatherChangeCity").Content is TextBlock accepted&&accepted.Text==newPlace,label+" success displays only new actual observed place");
            Click(Find<Button>(page).Single(b=>b.Name=="WeatherChangeCity"));Layout(root,page,width,dpi);
            Tagged<TextBox>(page,"weather-city-draft").Text="";
            Check((string)Tagged<Button>(page,"weather-city-save").Content==Ui.Pick("Отключить прогноз","Disable forecast")&&saves==2,label+" clearing is explicit separately named disable action, not implicit on text change");
            Check(page.TryCloseParallelDetailOrEdit()&&!page.CityEditing&&saves==2,label+" Escape cancels only uncommitted draft");
            root.Child=null;
        }
    }
    internal static void Run()
    {
        checks=0;var prior=SynchronizationContext.Current;SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try{CityEdit();Console.WriteLine("Parallel Weather checks passed: "+checks+" (synthetic only)");}
        finally{SynchronizationContext.SetSynchronizationContext(prior);}
    }
}