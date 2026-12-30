using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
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
        foreach(bool en in new[]{false,true})foreach(bool narrow in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
        {
            var root=Host(en,dpi);using var data=new LiveData();int fallback=0,saves=0;
            var page=new WeatherPage(data,()=>fallback++,parallel:true);
            string oldQuery="Kazan, Russia",oldPlace=en?"Kazan · Russia":"Казань · Россия",newQuery="Berlin, Germany";
            string newPlace=en?"Berlin · Germany":"Берлин · Германия";double width=narrow?310:744;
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
    static void Detail()
    {
        var now=new DateTimeOffset(2026,12,29,20,30,0,TimeSpan.Zero);
        foreach(bool en in new[]{false,true})foreach(bool narrow in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
        {
            var root=Host(en,dpi);using var data=new LiveData();int writes=0,cityFallback=0;
            var page=new WeatherPage(data,()=>cityFallback++,parallel:true){DetailClock=()=>now,SaveCityRequested=(_,_)=>{writes++;return Task.CompletedTask;}};
            string place=en?"Fixture City · Country":"Тестовый город · Страна";
            double width=narrow?310:744;string label=$"{(en?"en":"ru")}-{(narrow?"portrait":"wide")}-{dpi*100:0}";
            var samples=Enumerable.Range(-3,28).Select(i=>
            {
                var utc=new DateTimeOffset(2026,12,29,21,0,0,TimeSpan.Zero).AddHours(i);
                return new ForecastHour(utc,utc.ToOffset(TimeSpan.FromHours(3)),i%5==1?null:-9+i%4,i%6==2?null:i%4,
                    i%4==1?null:7+i%3,i%4==1?null:62+i%4,i%5==0?null:i%4*10);
            }).ToArray();
            var detail=new ForecastDetail("Europe/Moscow",TimeSpan.FromHours(3),true,new DateOnly(2026,12,29),now,now.ToOffset(TimeSpan.FromHours(3)),samples);
            var forecast=new Forecast(place,-9,2,7,68,
                Enumerable.Range(0,5).Select(i=>new Forecast.Day(new DateTime(2026,12,29).AddDays(i),i%4,-10-i,-7+i)).ToArray()){Detail=detail};
            root.Child=page;page.RenderParallelState(forecast,false,"Fixture City",DateTime.Now);Layout(root,page,width,dpi,"overview-"+label);
            var hero=Tagged<Button>(page,"weather-current-details");var city=Find<Button>(page).Single(b=>b.Name=="WeatherChangeCity");
            var heroBounds=hero.TransformToAncestor(page).TransformBounds(new Rect(new Point(),hero.RenderSize));
            var cityBounds=city.TransformToAncestor(page).TransformBounds(new Rect(new Point(),city.RenderSize));
            Check(hero.Focusable&&city.Focusable&&heroBounds.Height==76&&heroBounds.Top>=cityBounds.Bottom-.5&&!page.DetailOpen&&!page.CityEditing,label+" actual hero and inline city are distinct accessible targets");
            var art=Tagged<System.Windows.Controls.Image>(page,"weather-hero-art");var idleTransform=art.RenderTransform;
            var heroSize=hero.RenderSize;var height=page.HeightAt(width-20);
            page.PresentWeatherHover(true,false);Layout(root,page,width,dpi,"hover-"+label);
            Check(hero.Cursor==System.Windows.Input.Cursors.Hand&&hero.ForceCursor&&page.WeatherGlowHovered&&!page.WeatherGlowAnimate&&
                art.Opacity==.72&&ReferenceEquals(art.RenderTransform,idleTransform)&&!art.HasAnimatedProperties&&hero.RenderSize==heroSize&&
                Math.Abs(page.HeightAt(width-20)-height)<.01,label+" reduced-motion hover requests outer glow only, static art and exact hitbox");
            page.PresentWeatherHover(false,false);Layout(root,page,width,dpi,"hover-released-"+label);
            Check(!page.WeatherGlowHovered&&!page.WeatherGlowAnimate&&art.Opacity==.72&&!art.HasAnimatedProperties,label+" leave restores idle glow without moving art");
            page.PresentWeatherHover(true,true);
            Check(page.WeatherGlowHovered&&page.WeatherGlowAnimate&&!art.HasAnimatedProperties,label+" motion enabled only requests outer brush transition");
            Click(hero);Layout(root,page,width,dpi,"hours-"+label);
            Check(!page.WeatherGlowHovered&&!page.WeatherGlowAnimate&&!art.HasAnimatedProperties&&art.Opacity==.72,
                label+" detail navigation clears glow admission, clouds always static");
            var chart=Tagged<WeatherHourlyChart>(page,"weather-hour-chart");
            var cells=Find<StackPanel>(chart).Where(x=>Equals(x.Tag,"weather-hour")).ToArray();
            var times=detail.Next24Hours(now);
            Check(page.DetailOpen&&!page.HasFreshAmbient&&chart.Entries.Select(e=>e.Sample).SequenceEqual(times)&&times.Count==24&&writes==0&&cityFallback==0&&!data.WeatherFetching,
                label+" detail chart uses only cached real 24h UTC forecast, no network/commit or old ambient glow");
            Check(cells.Length==(narrow?12:24)&&chart.VisibleIndices.Count==cells.Length&&
                cells.All(x=>AutomationProperties.GetName(x).Length>0&&x.ActualWidth>0)&&chart.Entries.Any(e=>e.Degrees=="—")&&
                chart.Entries.Any(e=>e.Day.Contains("30")),label+" all real values retained, adaptive actual 12/24 text lanes, unknown and midnight evidence");
            Check(!Find<ScrollViewer>(page).Any(scroller=>scroller.HorizontalScrollBarVisibility!=ScrollBarVisibility.Disabled)&&
                !Find<Button>(page).Any(b=>Equals(b.Tag,"weather-hour-next")||Equals(b.Tag,"weather-hour-previous")),label+" no hourly horizontal scroll or its controls");
            Check(chart.SegmentCount==Enumerable.Range(1,times.Count-1).Count(i=>times[i-1].Temperature.HasValue&&times[i].Temperature.HasValue)&&
                Enumerable.Range(1,times.Count-1).All(i=>chart.PlotX(i)>chart.PlotX(i-1))&&cells.All(cell=>{
                    var bounds=cell.TransformToAncestor(chart).TransformBounds(new Rect(new Point(),cell.RenderSize));
                    return bounds.Left>=-.5&&bounds.Right<=chart.ActualWidth+.5&&bounds.Top>=-.5&&bounds.Bottom<=chart.ActualHeight+.5;
                }),label+" actual chart chronology and known-only segments fit without clipped text lanes");
            Check(Find<TextBlock>(chart).Where(t=>t.Text.Length>0).All(t=>{
                var probe=Parallel.Text(t.Text,t.FontSize,t.Foreground,t.FontWeight==FontWeights.SemiBold);
                probe.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
                return probe.DesiredSize.Width<=t.ActualWidth+.5;
            }),label+" every visible time, date and temperature glyph lane fits its actual text without ellipsis");
            page.RenderParallelState(forecast,true,"Fixture City",DateTime.Now.AddHours(-2));Layout(root,page,width,dpi,"stale-"+label);
            Check(Tagged<WeatherHourlyChart>(page,"weather-hour-chart").Entries.Select(e=>e.Sample).SequenceEqual(times)&&
                Find<TextBlock>(page).Any(x=>x.Text.Contains(en?"Stale":"Устарело"))&&!page.HasFreshAmbient,label+" stale refresh preserves actual samples and never claims fresh");
            var shortSamples=samples.Where(h=>h.ValidAtUtc>=now).Take(5).Select(h=>h with{LocalTime=null}).ToArray();
            var shortDetail=new ForecastDetail(null,null,false,new DateOnly(2026,12,29),now,null,shortSamples);
            page.RenderParallelState(forecast with{Detail=shortDetail},false,"Fixture City",DateTime.Now);Layout(root,page,width,dpi,"utc-partial-"+label);
            Check(Tagged<WeatherHourlyChart>(page,"weather-hour-chart").Entries.Count==5&&Find<StackPanel>(page).Count(x=>Equals(x.Tag,"weather-hour"))==5&&
                Find<TextBlock>(page).Any(x=>x.Text.Contains(en?"UTC, city timezone unavailable":"UTC, часовой пояс не подтверждён")),label+" partial actual UTC samples only, no padded 24 or fake local time");
            page.RenderParallelState(forecast with{Detail=null},false,"Fixture City",DateTime.Now);Layout(root,page,width,dpi,"hourly-unavailable-"+label);
            Check(page.DetailOpen&&!Find<WeatherHourlyChart>(page).Any()&&
                Find<TextBlock>(page).Any(x=>x.Text==Ui.Pick("Почасовой прогноз недоступен","Hourly forecast unavailable"))&&
                Find<TextBlock>(page).Any(x=>x.Text.Contains(en?"Low / high":"Мин / макс"))&&writes==0,
                label+" unavailable hours preserve actual current and daily range");
            Check(page.TryCloseParallelDetailOrEdit()&&!page.DetailOpen,label+" Escape returns to real approved overview");
            Layout(root,page,width,dpi,"back-"+label);
            Check(Find<Grid>(page).Count(x=>Equals(x.Tag,"weather-forecast-day"))==4&&page.HasFreshAmbient&&writes==0&&!data.WeatherFetching,label+" overview same four actual days and fresh ambient after back, no request");
            root.Child=null;
        }
    }

    static void DstAndGaps()
    {
        foreach(bool en in new[]{false,true})
        {
            var root=Host(en,1.5);using var data=new LiveData();var now=new DateTimeOffset(2026,10,25,0,0,0,TimeSpan.Zero);
            var page=new WeatherPage(data,()=>throw new InvalidOperationException("No live route"),parallel:true){DetailClock=()=>now};
            var hours=new[]{
                new ForecastHour(now,now.ToOffset(TimeSpan.FromHours(2)),8,3,7,60,10),
                new ForecastHour(now.AddHours(1),now.AddHours(1).ToOffset(TimeSpan.FromHours(1)),7,3,8,62,null),
                new ForecastHour(now.AddHours(4),now.AddHours(4).ToOffset(TimeSpan.FromHours(1)),9,0,9,65,0)};
            var detail=new ForecastDetail("Europe/Berlin",TimeSpan.FromHours(2),true,new DateOnly(2026,10,25),now,now.ToOffset(TimeSpan.FromHours(2)),hours);
            var forecast=new Forecast("Fixture",8,3,7,60,[new(new DateTime(2026,10,25),3,6,12)]){Detail=detail};
            root.Child=page;page.RenderParallelState(forecast,false,"Fixture",DateTime.Now);Layout(root,page,346,1.5);
            Check(page.OpenWeatherDetail(),"DST fixture opens actual cache");Layout(root,page,346,1.5,"dst-"+(en?"en":"ru")+"-portrait-150");
            var rows=Find<StackPanel>(page).Where(x=>Equals(x.Tag,"weather-hour")).ToArray();
            Check(rows.Length==3&&Find<TextBlock>(rows[0]).Any(x=>x.Text=="02:00")&&Find<TextBlock>(rows[0]).Any(x=>x.Text=="+02:00")&&
                Find<TextBlock>(rows[1]).Any(x=>x.Text=="02:00")&&Find<TextBlock>(rows[1]).Any(x=>x.Text=="+01:00")&&Find<TextBlock>(rows[2]).Any(x=>x.Text=="05:00")&&
                Tagged<WeatherHourlyChart>(page,"weather-hour-chart").SegmentCount==1,
                "distinct UTC samples show repeated DST hour with actual offsets and no fictitious gap-fill");
            root.Child=null;
        }
    }

    internal static void Run()
    {
        checks=0;var prior=SynchronizationContext.Current;SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try{CityEdit();Detail();DstAndGaps();Console.WriteLine("Parallel Weather checks passed: "+checks+" (synthetic only)");}
        finally{SynchronizationContext.SetSynchronizationContext(prior);}
    }
}