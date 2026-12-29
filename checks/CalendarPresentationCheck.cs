using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinNotch;
using WinNotch.Integration;
using WinNotch.Widgets;
using Application=System.Windows.Application;
using Button=System.Windows.Controls.Button;
using TextBox=System.Windows.Controls.TextBox;
using Brushes=System.Windows.Media.Brushes;
using Size=System.Windows.Size;

internal static class CalendarPresentationCheck
{
    static int checks;
    static readonly DateTime Now=new(2026,11,22,15,5,0);
    static DateTime At(int day,int hour=0,int minute=0)=>new(2026,11,day,hour,minute,0);
    static DateOnly Day(int day)=>new(2026,11,day);
    static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException("calendar presentation: "+label);
        Console.WriteLine("OK calendar presentation "+label);checks++;
    }
    static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T match)yield return match;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }

    static void Pump()
    {
        var frame=new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));
        Dispatcher.PushFrame(frame);
    }
    static void WaitFor(Func<bool> done,string name)
    {
        var deadline=DateTime.UtcNow.AddSeconds(5);
        while(!done()&&DateTime.UtcNow<deadline){System.Threading.Thread.Sleep(15);Pump();}
        Check(done(),name);
    }
    static Button ByName(DependencyObject root,string name)=>Find<Button>(root).First(b=>AutomationProperties.GetName(b)==name);
    static Button ByContent(DependencyObject root,string value)=>Find<Button>(root).Last(b=>b.Content is string s&&s==value);
    static TextBox Box(DependencyObject root,string name)=>Find<TextBox>(root).Last(x=>AutomationProperties.GetName(x)==name);
    static void Click(Button b)
    {
        Check(b.IsEnabled,"enabled action "+AutomationProperties.GetName(b));
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
    }
    static Border Host(AgendaPage page,bool english)
    {
        var host=new Border{Background=Brushes.Black,Child=page,UseLayoutRounding=true};
        host.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
        Oled.Apply(host.Resources,6);Ui.Apply(host.Resources,english);WinNotch.Widgets.Parallel.ApplyHeader(host.Resources);
        return host;
    }
    static void Layout(Border root,AgendaPage page,double width,double dpi)
    {
        double height=page.HeightAt(width);page.Height=height;
        VisualTreeHelper.SetRootDpi(root,new DpiScale(dpi,dpi));
        root.Width=width;root.Height=height;root.Measure(new Size(width,height));
        root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();Pump();root.UpdateLayout();
    }
    static void Capture(Border root,string name,double dpi)
    {
        Directory.CreateDirectory("artifacts");
        var bmp=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth*dpi),(int)Math.Ceiling(root.ActualHeight*dpi),dpi*96,dpi*96,PixelFormats.Pbgra32);
        bmp.Render(root);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
        using var output=File.Create("artifacts/calendar-presentation-"+name+".png");png.Save(output);
    }

    internal static void Run()
    {
        var prior=System.Threading.SynchronizationContext.Current;
        bool locale=Ui.English;var existing=Application.Current;
        var app=existing??new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var temp=Directory.CreateTempSubdirectory("WinNotch-CalendarPresentation-");
        try
        {
            checks=0;
            var file=Path.Combine(temp.FullName,"calendar.json");
            var storage=new Agenda(file);
            FrameworkElement? legacyForm=null;
            var legacyPage=new AgendaPage(storage,(_,content)=>legacyForm=content,()=>{},false,()=>Now);
            legacyPage.Edit();Check(legacyForm!=null,"legacy direct editor remains accessible before Loaded");
            storage.Add(At(22,9),"Legacy point").GetAwaiter().GetResult();
            storage.AddTimed(At(22,10),At(22,11),"Previous meeting").GetAwaiter().GetResult();
            storage.AddTimed(At(22,14,30),At(22,16),"Design review").GetAwaiter().GetResult();
            storage.AddTimed(At(22,15),At(22,16,30),"Overlapping event").GetAwaiter().GetResult();
            storage.AddTimed(At(22,17),At(22,18),"Future item").GetAwaiter().GetResult();
            storage.AddAllDay(Day(20),Day(24),"Team offsite").GetAwaiter().GetResult();
            storage.AddAllDay(Day(24),Day(26),"Overlap span").GetAwaiter().GetResult();
            storage.AddAllDay(Day(27),Day(28),"Adjacent range").GetAwaiter().GetResult();
            storage.AddTimed(At(22,23),At(23,1),"Overnight").GetAwaiter().GetResult();
            storage.AddTimed(At(22,23),At(23),"Stops at midnight").GetAwaiter().GetResult();
            storage.AddTimed(At(30,22),new DateTime(2026,12,2,1,0,0),"Cross-month").GetAwaiter().GetResult();
            storage.Add(At(24,18),"Очень длинный русский заголовок календарного события для проверки обрезания и полного доступного имени").GetAwaiter().GetResult();
            var items=storage.Read().GetAwaiter().GetResult();
            var ranges=MonthWidget.RangeMarks(items,Day(16),21);
            Check(ranges[Day(20)].LeftInset&&!ranges[Day(20)].RightInset,"true range start inset");
            Check(!ranges[Day(22)].RightInset&&!ranges[Day(23)].LeftInset,"continuous range at week split");
            Check(ranges[Day(26)].RightInset&&ranges[Day(27)].LeftInset,"overlap joins but adjacent events stay distinct");
            Check(ranges[Day(28)].RightInset,"true range end inset");
            var overnight=items.Single(x=>x.Title=="Overnight");
            var times=AgendaPage.SegmentTimes(overnight.SegmentOn(Day(22))!);
            Check(times.Start=="23:00"&&times.End.StartsWith("01:00 +1"),"overnight first-day range with next-day suffix");
            times=AgendaPage.SegmentTimes(overnight.SegmentOn(Day(23))!);
            Check(times.Start=="00:00"&&times.End=="01:00","overnight continuation explicit midnight start");
            Check(!items.Single(x=>x.Title=="Stops at midnight").Covers(Day(23)),"midnight end exclusive");
            Check(AgendaPage.TryEditorDate("2026-11-22 14:30",false,out var parsed)&&parsed==At(22,14,30)&&
                !AgendaPage.TryEditorDate("2026-11-22 14:75",false,out _)&&
                AgendaPage.TryEditorDate("22.11.2026",true,out _),"strict editable civil date/time formats");
            foreach(bool en in new[]{true,false})
            {
                Ui.Apply(app.Resources,en);
                var page=new AgendaPage(storage,(_,_)=>throw new InvalidOperationException("Section-first must use inline overlay"),
                    ()=>throw new InvalidOperationException("No external page close"),true,()=>Now);
                page.RenderEntries(items);page.SelectDate(Now.Date);
                var root=Host(page,en);
                string lang=en?"en":"ru";
                foreach(double dpi in new[]{1d,1.25,1.5})
                {
                    Layout(root,page,712,dpi);
                    Check(Math.Abs(page.HeightAt(712)-282)<.2,"roomy agenda stable 282 DIP content "+lang+" "+dpi);
                    var month=Find<MonthWidget>(page).Single();
                    var cells=Find<Button>(month).Where(x=>x.Tag is DateTime).ToArray();
                    Check(cells.Length==42&&cells.All(x=>x.ActualHeight>=29.9),"month keeps 42 uniform cells "+lang+" "+dpi);
                    Check(cells.Any(x=>((DateTime)x.Tag).Date==Day(22).ToDateTime(TimeOnly.MinValue)&&
                        AutomationProperties.GetName(x).Contains(en?"Events:":"Событий:")),"date cell accessible event count");
                    Check(page.VisibleSegments.First().Event.AllDay&&page.VisibleSegments.Count(x=>x.Event.Title is "Design review" or "Overlapping event")==2,"all-day first and overlap independent");
                    var text=Find<TextBlock>(page).Where(x=>x.Visibility==Visibility.Visible).Select(x=>x.Text).ToArray();
                    Check(text.Count(s=>s==(en?"Happening now":"Идёт сейчас"))==2,"two current events visible "+lang+" "+dpi);
                    Check(text.Contains(en?"Ended":"Завершено"),"ended status with no invented legacy duration");
                    Capture(root,lang+"-wide-"+(dpi*100/1).ToString("0"),dpi);
                    Layout(root,page,300,dpi);
                    Check(page.HeightAt(300)>100&&page.HeightAt(300)<420,"narrow week plus agenda reflow");
                    Check(Find<MonthWidget>(page).First().Visibility==Visibility.Collapsed,"narrow month hidden");
                    Capture(root,lang+"-narrow-"+(dpi*100/1).ToString("0"),dpi);
                }

                page.RenderEntries(items.Where(x=>x.Title is not ("Legacy point" or "Overnight" or "Stops at midnight")).ToArray());page.SelectDate(Now.Date);Layout(root,page,712,1);
                Check(Find<ScrollViewer>(page).All(x=>x.ScrollableHeight<=1),"five-event normal agenda fits without scroll");Capture(root,lang+"-wide-normal-100",1);
                page.RenderEntries(items);
                page.SelectDate(At(29));Layout(root,page,712,1);Capture(root,lang+"-empty-100",1);
                page.SelectDate(At(23));Layout(root,page,712,1);Capture(root,lang+"-overnight-100",1);
                var continuation=Find<TextBlock>(page).Where(x=>x.Visibility==Visibility.Visible).Select(x=>x.Text).ToArray();
                Check(continuation.Contains("00:00")&&continuation.Contains("01:00")&&continuation.Contains(en?"Continued":"Продолжение")&&
                    !continuation.Contains(en?"Happening now":"Идёт сейчас"),"next day continuation without false ongoing");
                page.SelectDate(At(24));Layout(root,page,300,1.5);
                Check(Find<Button>(page).Any(x=>AutomationProperties.GetName(x).Contains("Очень длинный русский")),"long heading fully accessible");
                Capture(root,lang+"-narrow-long-150",1.5);
                var full=Find<Button>(page).Single(x=>x.Name=="OpenFullMonth");Click(full);Layout(root,page,300,1.5);

                Check(page.IsDialogOpen&&Find<MonthWidget>(page).Count()==2,"true full month route inside narrow shell");
                var fmonth=Find<MonthWidget>(page).Last();
                Click(ByName(fmonth,en?"Next month":"Следующий месяц"));
                Check(page.IsDialogOpen,"full month navigation does not prematurely dismiss");
                Layout(root,page,300,1.5);
                var fcell=Find<Button>(fmonth).First(x=>x.Tag is DateTime date&&date.Month==12);
                Click(fcell);
                Check(!page.IsDialogOpen&&page.SelectedDate.Month==12,"full month selection updates agenda and closes");
                page.SelectDate(Now.Date);Layout(root,page,712,1);
                var details=Find<Button>(page).First(x=>x.Tag is Guid&&AutomationProperties.GetName(x).StartsWith("Team offsite."));
                Click(details);Layout(root,page,712,1);Capture(root,lang+"-details-100",1);
                Click(ByName(page,en?"Edit event":"Редактировать событие"));Layout(root,page,300,1.5);
                Check(Box(page,en?"Start date":"Дата начала").Text=="2026-11-20"&&Box(page,en?"End date":"Дата окончания").Text=="2026-11-24","localised all-day Edit prefilled");
                Capture(root,lang+"-edit-allday-narrow-150",1.5);
                Click(ByContent(page,en?"Cancel":"Отмена"));
                Layout(root,page,712,1);
                page.Edit();Layout(root,page,712,1);
                var title=Box(page,en?"Event title":"Название события");
                var start=Box(page,en?"Start date and time":"Дата и время начала");
                var end=Box(page,en?"End date and time":"Дата и время окончания");
                var save=ByContent(page,en?"Add event":"Добавить");
                Check(!save.IsEnabled,"empty title disables commit");
                title.Text="Draft test "+lang;start.Text="2026-11-22 14:30";end.Text="2026-11-22 14:00";
                Pump();Check(!save.IsEnabled,"reversed end disables commit");Layout(root,page,712,1);Capture(root,lang+"-invalid-100",1);
                Click(ByName(page,en?"30 minute duration":"Длительность 30 минут"));
                Check(save.IsEnabled&&end.Text=="2026-11-22 15:00","preset synchronizes end");Layout(root,page,712,1);Capture(root,lang+"-preset-100",1);
                Click(ByName(page,en?"Custom duration":"Произвольная длительность"));
                Layout(root,page,712,1);
                var custom=Box(page,en?"Duration in minutes":"Длительность в минутах");custom.Text="95";Pump();
                Check(save.IsEnabled&&end.Text=="2026-11-22 16:05","arbitrary duration adjusts end");
                Capture(root,lang+"-custom-100",1);
                Layout(root,page,300,1.5);Capture(root,lang+"-custom-narrow-150",1.5);
                var all=ByName(page,en?"All-day event":"Событие на весь день");
                Click(all);start.Text="2026-11-20";end.Text="2026-11-24";Pump();
                Check(save.IsEnabled&&!Find<TextBox>(page).Any(x=>x.Visibility==Visibility.Visible&&x==custom&&x.IsVisible),"all-day date fields valid");
                Capture(root,lang+"-all-day-narrow-150",1.5);
                Check(page.TryCloseDialog(),"cancel closes without write");
                Check(File.ReadAllText(file).Contains("Team offsite")&&!File.ReadAllText(file).Contains("Draft test "+lang),"cancel retains storage");
                root.Child=null;
            }

            // Actual form save and confirmed delete against this isolated synthetic file.
            Ui.Apply(app.Resources,true);
            var active=new AgendaPage(storage,(_,_)=>throw new InvalidOperationException("unexpected external page"),()=>{},true,()=>Now);
            active.RenderEntries(items);active.SelectDate(Now.Date);
            var host=Host(active,true);Layout(host,active,712,1);
            active.Edit();Layout(host,active,712,1);
            Box(active,"Event title").Text="Synthetic editor save";
            Box(active,"Start date and time").Text="2026-11-22 12:00";
            Box(active,"End date and time").Text="2026-11-22 13:15";
            Pump();Click(ByContent(active,"Add event"));WaitFor(()=>!active.IsDialogOpen,"async save closes exactly once");
            var created=storage.Read().GetAwaiter().GetResult().Single(x=>x.Title=="Synthetic editor save");
            Check(created.Start==At(22,12)&&created.End==At(22,13,15)&&!created.AllDay,"actual saved duration matches typed range");
            Layout(host,active,712,1);
            var remove=ByName(active,"Delete event: Synthetic editor save");Click(remove);Layout(host,active,712,1);
            Check(active.IsDialogOpen,"delete opens confirmation");Capture(host,"en-delete-confirm-100",1);
            Click(ByContent(active,"Cancel"));
            Check(storage.Read().GetAwaiter().GetResult().Any(x=>x.Id==created.Id),"cancel delete never changes disk");
            Layout(host,active,712,1);Click(ByName(active,"Delete event: Synthetic editor save"));Layout(host,active,712,1);
            Click(ByContent(active,"Delete"));WaitFor(()=>!active.IsDialogOpen,"confirmed delete finishes");
            Check(!storage.Read().GetAwaiter().GetResult().Any(x=>x.Id==created.Id),"confirmed delete removes captured stable Id");
            active.Edit();Layout(host,active,712,1);
            Box(active,"Event title").Text="Synthetic all-day save";
            Click(ByName(active,"All-day event"));
            Box(active,"Start date").Text="2026-11-22";
            Box(active,"End date").Text="2026-11-24";
            Pump();Click(ByContent(active,"Add event"));WaitFor(()=>!active.IsDialogOpen,"all-day form save closes");
            var allSaved=storage.Read().GetAwaiter().GetResult().Single(x=>x.Title=="Synthetic all-day save");
            Check(allSaved.AllDay&&allSaved.FirstDay==Day(22)&&allSaved.LastDay==Day(24)&&allSaved.DayCount==3,"actual inclusive all-day save");
            Layout(host,active,712,1);
            var info=Find<Button>(active).First(x=>x.Tag is Guid id&&id==allSaved.Id&&AutomationProperties.GetName(x).StartsWith("Synthetic all-day save."));
            Click(info);Layout(host,active,712,1);Capture(host,"en-details-100",1);
            Check(active.IsDialogOpen,"real details open with atomic Edit action");
            var sidecar=Path.ChangeExtension(file,".spans.json");
            var beforeCancel=File.ReadAllBytes(file);var beforeCancelMeta=File.ReadAllBytes(sidecar);
            Click(ByName(active,"Edit event"));Layout(host,active,712,1);
            Check(Box(active,"Event title").Text=="Synthetic all-day save"&&Box(active,"Start date").Text=="2026-11-22"&&
                Box(active,"End date").Text=="2026-11-24","all-day Edit prefilled inclusive dates and title");
            Box(active,"Event title").Text="Cancelled edit";Box(active,"Start date").Text="2026-11-21";Pump();
            Capture(host,"en-edit-allday-100",1);Click(ByContent(active,"Cancel"));
            Check(File.ReadAllBytes(file).SequenceEqual(beforeCancel)&&File.ReadAllBytes(sidecar).SequenceEqual(beforeCancelMeta),
                "Cancel edit leaves calendar and sidecar byte-identical");

            void EditExisting(Agenda.Entry entry,double width=712,double dpi=1)
            {
                active.SelectDate(entry.FirstDay.ToDateTime(TimeOnly.MinValue));Layout(host,active,width,dpi);
                var row=Find<Button>(active).First(x=>x.Tag is Guid id&&id==entry.Id&&AutomationProperties.GetName(x).StartsWith(entry.Title+"."));
                Click(row);Layout(host,active,width,dpi);Click(ByName(active,"Edit event"));Layout(host,active,width,dpi);
            }

            EditExisting(allSaved,300,1.5);
            Box(active,"Event title").Text="Edited all-day range";Box(active,"Start date").Text="2026-11-21";Box(active,"End date").Text="2026-11-25";
            Pump();Capture(host,"en-edit-allday-narrow-150",1.5);Click(ByContent(active,"Save"));WaitFor(()=>!active.IsDialogOpen,"all-day edit commits");
            var changedAll=storage.Read().GetAwaiter().GetResult().Single(x=>x.Id==allSaved.Id);
            Check(changedAll.AllDay&&changedAll.Title=="Edited all-day range"&&changedAll.DayCount==5&&changedAll.FirstDay==Day(21)&&changedAll.LastDay==Day(25),
                "all-day Edit preserves stable Id and inclusive range");

            var oldTimed=storage.Read().GetAwaiter().GetResult().Single(x=>x.Title=="Overnight");
            active.RenderEntries(storage.Read().GetAwaiter().GetResult());EditExisting(oldTimed);
            Check(Box(active,"Start date and time").Text=="2026-11-22 23:00"&&Box(active,"End date and time").Text=="2026-11-23 01:00",
                "timed Edit prefills original cross-midnight boundaries");
            Box(active,"End date and time").Text="2026-11-24 02:15";Box(active,"Event title").Text="Edited timed span";
            Pump();Click(ByContent(active,"Save"));WaitFor(()=>!active.IsDialogOpen,"timed Edit commits");
            var edited=storage.Read().GetAwaiter().GetResult().Single(x=>x.Id==oldTimed.Id);
            Check(edited.Title=="Edited timed span"&&edited.Start==oldTimed.Start&&edited.End==At(24,2,15)&&edited.DayCount==3,
                "timed multi-day edit stable Id and new exclusive End");

            var point=storage.Add(At(22,6).AddSeconds(37),"Original legacy seconds").GetAwaiter().GetResult().Single(x=>x.Title=="Original legacy seconds");
            active.RenderEntries(storage.Read().GetAwaiter().GetResult());EditExisting(point);
            Check(Box(active,"Start date and time").Text=="2026-11-22 06:00"&&ByName(active,"Add duration").IsEnabled,
                "legacy point Edit does not present an invented duration");
            Capture(host,"en-edit-point-100",1);
            Box(active,"Event title").Text="Renamed legacy seconds";Pump();Click(ByContent(active,"Save"));WaitFor(()=>!active.IsDialogOpen,"legacy title edit commits");
            var renamed=storage.Read().GetAwaiter().GetResult().Single(x=>x.Id==point.Id);
            Check(renamed.Title=="Renamed legacy seconds"&&renamed.Start==point.Start&&renamed.End==null,
                "title-only legacy edit preserves exact seconds and null End");
            EditExisting(renamed);
            Click(ByName(active,"Add duration"));Layout(host,active,712,1);
            Check(Box(active,"End date and time").Text=="2026-11-22 07:00","legacy point converts only via explicit Add duration");
            Click(ByContent(active,"Save"));WaitFor(()=>!active.IsDialogOpen,"explicit point-to-timed conversion commits");
            var converted=storage.Read().GetAwaiter().GetResult().Single(x=>x.Id==point.Id);
            Check(converted.End!=null&&converted.Duration==TimeSpan.FromHours(1),"point conversion retains Id and actual duration");

            active.RenderEntries(storage.Read().GetAwaiter().GetResult());EditExisting(edited);
            Box(active,"Event title").Text="Stale draft kept";Pump();
            var conflicting=storage.UpdateTimed(edited,edited.Start,edited.End!.Value,"Concurrent fixture change").GetAwaiter().GetResult().Single(x=>x.Id==edited.Id);
            Click(ByContent(active,"Save"));
            WaitFor(()=>Find<TextBlock>(active).Any(x=>x.Text.Contains("Calendar refreshed. Close and reopen")),"CAS conflict surfaced and underlying calendar refreshed");
            Check(active.IsDialogOpen&&!ByContent(active,"Save").IsEnabled&&Box(active,"Event title").Text=="Stale draft kept",
                "stale edit preserves input but blocks overwrite/retry");
            Check(storage.Read().GetAwaiter().GetResult().Single(x=>x.Id==edited.Id).Title==conflicting.Title,
                "CAS conflict never overwrites newer entry");
            Capture(host,"en-edit-conflict-100",1);Click(ByContent(active,"Cancel"));

            active.RenderEntries(storage.Read().GetAwaiter().GetResult());EditExisting(conflicting);
            Box(active,"Event title").Text="Draft after I/O error";Pump();
            var originalSidecar=File.ReadAllBytes(sidecar);File.WriteAllText(sidecar,"{");
            Click(ByContent(active,"Save"));
            WaitFor(()=>Find<TextBlock>(active).Any(x=>x.Text=="Could not save. Your input is retained."),"storage failure surfaced, draft preserved");
            Check(active.IsDialogOpen&&ByContent(active,"Save").IsEnabled&&Box(active,"Event title").Text=="Draft after I/O error"&&
                File.ReadAllText(sidecar)=="{","failed update never replaces corrupt source");
            Capture(host,"en-edit-error-100",1);
            File.WriteAllBytes(sidecar,originalSidecar);
            Click(ByContent(active,"Save"));WaitFor(()=>!active.IsDialogOpen,"retry after recovery commits once");
            Check(storage.Read().GetAwaiter().GetResult().Single(x=>x.Id==edited.Id).Title=="Draft after I/O error","failed edit recovered safely with stable Id");
            host.Child=null;

            var corrupt=Path.Combine(temp.FullName,"corrupt.json");File.WriteAllText(corrupt,"{");
            var bad=new AgendaPage(new Agenda(corrupt),(_,_)=>{},()=>{},true,()=>Now);
            var broken=Host(bad,true);Layout(broken,bad,712,1);bad.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            WaitFor(()=>bad.CalendarUnavailable,"read failure distinct from empty");Layout(broken,bad,712,1);
            Check(!ByName(bad,"Add event on selected day").IsEnabled&&File.ReadAllText(corrupt)=="{","read failure disables writes and preserves corrupt source");
            Capture(broken,"en-error-100",1);broken.Child=null;
            Console.WriteLine($"PASS calendar presentation {checks} checks (detached WPF + synthetic storage only)");
        }
        finally
        {
            Ui.Apply(app.Resources,locale);System.Threading.SynchronizationContext.SetSynchronizationContext(prior);
            temp.Delete(true);
        }
    }

#if CALENDAR_PRESENTATION_CHECK
    [STAThread] static int Main(string[] args)
    {try{Run();return 0;}catch(Exception error){Console.Error.WriteLine(error);return 1;}}
#endif
}
