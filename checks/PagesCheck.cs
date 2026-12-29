using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinNotch;
using WinNotch.Integration;
using WinNotch.Widgets;
using Application=System.Windows.Application;
using Button=System.Windows.Controls.Button;
using TextBox=System.Windows.Controls.TextBox;
using Brushes=System.Windows.Media.Brushes;
using Size=System.Windows.Size;
using Point=System.Windows.Point;
using Color=System.Windows.Media.Color;
using ButtonBase=System.Windows.Controls.Primitives.ButtonBase;
using Image=System.Windows.Controls.Image;

internal static class PagesCheck
{
    static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException(label);
        Console.WriteLine("OK "+label);
    }
    static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T match)yield return match;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }

    static void Pump()
    {
        System.Threading.Thread.Sleep(15);
        var frame=new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
            new Action(()=>frame.Continue=false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    internal static void Run()
    {
        System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative) });
        Ui.Apply(app.Resources,true); Oled.Apply(app.Resources,1);
        var folder=Path.Combine("artifacts","pages-review"); Directory.CreateDirectory(folder);
        var temporary=Directory.CreateTempSubdirectory("WinNotch-Pages-");
        try
        {
            foreach(var zoom in new[]{1d,1.25,1.5})
            foreach(var portrait in new[]{false,true})
            {
                int width=portrait?420:660, height=portrait?280:290;
                var devices=new Batteries();
                var cards=(DeviceRows)devices.Children[1];
                cards.Children.Add(new DeviceCard("sony","Headphones",100,[],()=>{},"Connected"));
                cards.Children.Add(new DeviceCard("m","Mouse",19,[]));
                cards.Children.Add(new DeviceCard("k","Keyboard",49,[]));
                cards.Children.Add(new DeviceCard("pc","Laptop",75,[],charging:true));
                cards.Children.Add(new DeviceCard("p","Phone",null,[]));
                Capture("devices",devices,root=>
                {
                    Check(cards.Children.Cast<DeviceCard>().All(c=>c.ActualHeight<120 && c.ActualWidth>50),"compact battery card bounds");
                    Check(cards.Columns==(portrait?3:5),"responsive number of device columns");
                    Check(devices.Margin.Top==8&&((TextBlock)devices.Children[0]).Margin.Bottom==4,"consistent device header inset and caption separation");
                    Check(((SolidColorBrush)DeviceCard.ChargeColor(19,false)).Color==Color.FromRgb(255,103,117) &&
                        ((SolidColorBrush)DeviceCard.ChargeColor(20,false)).Color==Color.FromRgb(242,196,93) &&
                        ((SolidColorBrush)DeviceCard.ChargeColor(50,false)).Color==Color.FromRgb(242,242,243) &&
                        ((SolidColorBrush)DeviceCard.ChargeColor(19,true)).Color==Color.FromRgb(69,216,140),"red/yellow/white/verified charging threshold semantics");
                });
                devices.Dispose();
                var storage=new Agenda(Path.Combine(temporary.FullName,$"events-{zoom}-{portrait}.json"));
                FrameworkElement? form=null;
                var agenda=new AgendaPage(storage,(_,content)=>form=content,()=>{});
                agenda.Edit();
                Capture("event-editor",form!,root=>
                {
                    var boxes=Find<TextBox>(root).ToArray();
                    Check(boxes.Length==2&&boxes.All(b=>b.ActualHeight>=36),"event title and time have comfortable height");
                    string[] values=["Design review","14:35"];
                    for(int i=0;i<boxes.Length;i++)
                    {
                        var peer=new TextBoxAutomationPeer(boxes[i]);
                        var provider=(IValueProvider)peer.GetPattern(PatternInterface.Value)!;
                        provider.SetValue(values[i]);
                        Check(boxes[i].Text==values[i],"editable calendar input accepted actual automation value");
                        var host=(ScrollViewer)boxes[i].Template.FindName("PART_ContentHost",boxes[i])!;
                        Check(host.ViewportHeight>=15 && host.ActualWidth>80,"text viewport is not clipped");
                    }
                    var save=Find<Button>(root).Single();
                    save.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    var stop=DateTime.UtcNow.AddSeconds(3);
                    while(!save.IsEnabled && DateTime.UtcNow<stop && !storage.Read().GetAwaiter().GetResult().Any()) Pump();
                    var saved=storage.Read().GetAwaiter().GetResult().Single();
                    Check(saved.Start.Hour==14&&saved.Start.Minute==35&&saved.Title=="Design review","typed calendar fields persisted to isolated data file");
                    for(int i=0;i<5;i++) Pump();
                });
                foreach (bool english in new[]{true,false})
                {
                Ui.Apply(app.Resources,english);
                FrameworkElement? detailPage=null;int closedMonth=0;
                var sectionAgenda=new AgendaPage(storage,(_,content)=>detailPage=content,()=>closedMonth++,true);
                var fixtures=new[]{new Agenda.Entry(Guid.NewGuid(),DateTime.Today.AddHours(9),"Synthetic design review"),new Agenda.Entry(Guid.NewGuid(),DateTime.Today.AddHours(14).AddMinutes(35),"Another event")};
                sectionAgenda.RenderEntries(fixtures);sectionAgenda.Height=sectionAgenda.HeightAt(width-8);
                Capture(english?"section-calendar":"section-calendar-ru",sectionAgenda,root=>
                {
                    root.UpdateLayout();Pump();root.UpdateLayout();
                    var month=Find<MonthWidget>(root).Single();
                    var label=Find<TextBlock>(root).First(t=>t.Text=="Synthetic design review");
                    var clock=Find<TextBlock>(root).First(t=>t.Text=="09:00");
                    var nameBounds=label.TranslatePoint(new Point(),root);var timeBounds=clock.TranslatePoint(new Point(),root);
                    Check(label.ActualWidth>80&&clock.ActualWidth>=40&&timeBounds.X+clock.ActualWidth<=nameBounds.X+.5&&Math.Abs(nameBounds.Y+label.ActualHeight/2-timeBounds.Y-clock.ActualHeight/2)<=12,
                        $"calendar agenda keeps actual start time within its own lane beside two-line title/status ({label.ActualWidth}, {clock.ActualWidth}, {nameBounds}, {timeBounds})");
                    if(portrait)
                    {
                        var full=Find<Button>(root).Single(b=>b.Name=="OpenFullMonth");
                        Check(month.Visibility==Visibility.Collapsed&&full.Visibility==Visibility.Visible&&full.ActualWidth>20,
                            "narrow calendar shows week and accessible full-month action");
                        full.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        root.UpdateLayout();Pump();root.UpdateLayout();
                        Check(sectionAgenda.IsDialogOpen&&detailPage==null,"full month opens actual inline native date selection");
                        var detailMonth=Find<MonthWidget>(root).Single(m=>m.Visibility==Visibility.Visible);
                        Find<Button>(detailMonth).Single(b=>b.Tag is DateTime day&&day.Date==DateTime.Today).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        Check(!sectionAgenda.IsDialogOpen&&closedMonth==0&&sectionAgenda.SelectedDate==DateTime.Today,"choosing day returns inline to agenda, never external page");
                        // The selected day replaces week and agenda children. Render the
                        // reconstructed actual view, not its invalidated old layout.
                        root.UpdateLayout();Pump();root.UpdateLayout();
                    }
                    else Check(month.Visibility==Visibility.Visible&&Find<UniformGrid>(month).Any(g=>g.Children.Count==42),"wide calendar keeps all six month weeks");
                    Check(Find<Button>(root).Any(b=>Equals(b.Content,Ui.Pick("+ Событие","+ Event"))&&b.ActualHeight>=24),"add event remains beside selected date and reachable");
                });
                using var source=new LiveData();
                int cityRequests=0;
                var weather=new WeatherPage(source,()=>cityRequests++);
                weather.Render(new Forecast(Ui.Pick("Казань · Россия", "Kazan · Russia"), -7, 3, 12, 72,Enumerable.Range(0,5)
                    .Select(i=>new Forecast.Day(DateTime.Today.AddDays(i),new[]{3,0,45,71,3}[i],-11+i,-6+i)).ToArray()));
                Capture(english?"weather":"weather-ru",weather,root=>
                {
                    Check(Find<Image>(root).Count()==5,"current and four daily condition illustrations");
                    var hero=Find<Border>(root).Single(b=>b.Name=="WeatherToday");
                    var cityAction=Find<Button>(hero).Single(b=>b.Name=="WeatherChangeCity");
                    Check(cityAction.ActualHeight<=24&&cityAction.ActualWidth<110&&cityAction.Focusable,"compact accessible city action belongs to current weather heading");
                    cityAction.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Check(cityRequests==1,"city heading action opens the city chooser once");
                    var heroText=Find<TextBlock>(hero).Select(t=>t.Text).ToArray();
                    Check(heroText.Contains(Ui.Pick("Влажность","Humidity")) && heroText.Contains("72%") && heroText.Contains(Ui.Pick("Ветер","Wind")) && heroText.Contains(Ui.Pick("12 км/ч","12 km/h")) &&
                        heroText.Any(t=>t.Contains(Ui.Pick("Мин. -11","Low -11"))) && heroText.Any(t=>t.Contains("-7")),
                        "today temperature, range, humidity and wind share a single card");
                    var humidity=Find<Grid>(root).Single(g=>g.Name=="WeatherHumidity");
                    var wind=Find<Grid>(root).Single(g=>g.Name=="WeatherWind");
                    var a=humidity.TranslatePoint(new Point(),hero); var b=wind.TranslatePoint(new Point(),hero);
                    var metrics=(Grid)humidity.Parent;
                    Check(Math.Abs(metrics.ColumnDefinitions[0].ActualWidth-metrics.ColumnDefinitions[2].ActualWidth)<=1/zoom &&
                        Math.Abs(a.Y-b.Y)<=1/zoom && b.X-a.X-humidity.ActualWidth>=12,
                        "humidity and wind occupy equal halves and one baseline");
                    foreach(var cell in new[]{humidity,wind})
                    {
                        var label=(TextBlock)cell.Children[0]; var value=(TextBlock)cell.Children[1];
                        double gap=value.TranslatePoint(new Point(),cell).X-label.TranslatePoint(new Point(),cell).X-label.ActualWidth;
                        double center=cell.TranslatePoint(new Point(cell.ActualWidth/2,0),metrics).X;
                        var col=metrics.ColumnDefinitions[Grid.GetColumn(cell)];
                        Check(gap>=8 && gap<=12 && Math.Abs(center-(col.Offset+col.ActualWidth/2))<=1/zoom,
                            "each weather reading sits next to its own label, centered in its half");
                    }
                    var dayLabels=Find<TextBlock>(root).Select(t=>t.Text).ToArray();
                    string LabelFor(DateTime date)=>date.ToString("ddd d",System.Globalization.CultureInfo.GetCultureInfo(english?"en-US":"ru-RU"));
                    Check(!dayLabels.Contains(LabelFor(DateTime.Today)) && Enumerable.Range(1,4).All(i=>dayLabels.Contains(LabelFor(DateTime.Today.AddDays(i)))),
                        "forecast shows the next four days, without duplicating today");
                    var ranges=Find<TextBlock>(root).Where(t=>t.Text.Contains("°  /  ")).ToArray();
                    var viewport=Find<ScrollViewer>(root).Single();
                    Check(ranges.Length==4&&ranges.All(t=>t.TranslatePoint(new Point(),viewport).Y+t.ActualHeight<=viewport.ViewportHeight+1),"four daily ranges visible within weather viewport");
                });
                }
                Ui.Apply(app.Resources,true);
                using var inbox=new NotificationInbox();
                // Simulate the unsupported WinRT listener state without asking the OS for permission.
                typeof(NotificationInbox).GetProperty(nameof(NotificationInbox.Supported),System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.SetValue(inbox,false);
                inbox.Add("Synthetic battery alert");
                var feed=new InboxPage(inbox);
                feed.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                Capture("notifications",feed,root=>
                {
                    Check(Find<TextBlock>(root).Any(t=>t.Text=="Synthetic battery alert"&&t.ActualHeight>10),"notification actual feed is readable");
                    Check(Find<ScrollViewer>(root).Any(),"notification feed owns a scroll viewport");
                    var viewport=Find<ScrollViewer>(root).Single();
                    var first=Find<TextBlock>(viewport).Single(t=>t.Text=="Synthetic battery alert");
                    Check(viewport.ViewportHeight>height*.55 && first.TranslatePoint(new Point(),viewport).Y+first.ActualHeight<=viewport.ViewportHeight,
                        "unsupported Windows listener still leaves the feed dominant and the first alert fully visible");
                    Check(Find<Button>(root).Count(b=>b.Visibility==Visibility.Visible)==1 &&
                        Find<TextBlock>(root).Single(t=>t.Text.Contains("unavailable in this build")).Text.Contains("WinNotch alerts still work"),
                        "unavailable listener shows explanation and only actionable local test");
                    Find<Button>(root).Single(b=>b.Visibility==Visibility.Visible).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Check(inbox.Entries.Any(e=>e.Title=="WinNotch feed is working"),"local test creates a notification via its actual button");
                });
                feed.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                var sectionFeed=new InboxPage(inbox,true);
                sectionFeed.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                Capture("section-notifications",sectionFeed,root=>
                {
                    var list=Find<System.Windows.Controls.ListBox>(root).Single();
                    var viewport=Find<ScrollViewer>(list).Single();
                    var alert=Find<TextBlock>(viewport).Single(t=>t.Text=="Synthetic battery alert");
                    Check(viewport.ActualHeight>height*.66&&list.ActualWidth>width-50&&alert.TranslatePoint(new Point(),viewport).Y+alert.ActualHeight<=viewport.ActualHeight,
                        $"optional section notification feed owns dominant full-width viewport and real alert fully visible ({viewport.ActualHeight}/{height}, {list.ActualWidth}/{width}, {alert.TranslatePoint(new Point(),viewport).Y+alert.ActualHeight})");
                    Check(Find<TextBlock>(root).Any(t=>t.Text=="Windows notifications unavailable · local events remain")&&!Find<Button>(root).Any(b=>b.Visibility==Visibility.Visible),
                        "unsupported section listener uses concise honest availability without fake alerts or permission prompts");
                });
                sectionFeed.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                using var tools=new ToolsPanel();
                tools.ConfigureSectionFirst(true);
                Capture("utilities",tools,root=>
                {
                    var shortcut=Find<Button>(root).Where(b=>b.Tag is PinnedUtility&&b.Visibility==Visibility.Visible).ToArray();
                    Check(shortcut.Length==8&&shortcut.Select(b=>(PinnedUtility)b.Tag).Distinct().Count()==8&&shortcut.All(b=>b.IsEnabled&&b.Focusable),"all eight genuine keyboard-reachable native utility routes remain");
                    Check(tools.DevicesButton.Visibility==Visibility.Collapsed&&tools.DisplayButton.Visibility==Visibility.Collapsed&&
                        tools.SettingsButton.Visibility==Visibility.Collapsed&&tools.SwitchMode.Visibility==Visibility.Visible&&tools.ResetButton.Visibility==Visibility.Visible,
                        "section-first timer has focused controls and no duplicate global shortcuts");
                    foreach(var b in shortcut)
                    {
                        // Hover and idle use coincident vector layers to avoid changing measure.
                        var glyphs=Find<System.Windows.Shapes.Path>(b).Where(g=>g.Data!=null).ToArray();
                        Check(glyphs.Length==2&&glyphs.Count(g=>g.Opacity==1)==1&&glyphs.Count(g=>g.Opacity==0)==1,
                            "exactly one idle glyph is visible; hover layer reserves identical geometry: "+b.Tag);
                        var origin=glyphs[0].TranslatePoint(new Point(),b);
                        Check(glyphs.All(g=>{var p=g.TranslatePoint(new Point(),b);return g.ActualHeight>=12&&p.X>=0&&p.Y>=0&&p.X+g.ActualWidth<=b.ActualWidth+1&&p.Y+g.ActualHeight<=b.ActualHeight+1&&Math.Abs(p.X-origin.X)<.05&&Math.Abs(p.Y-origin.Y)<.05&&Math.Abs(g.ActualWidth-glyphs[0].ActualWidth)<.05&&Math.Abs(g.ActualHeight-glyphs[0].ActualHeight)<.05;})&&
                            System.Windows.Automation.AutomationProperties.GetName(b).Length>0,"native vector utility glyph bounds and accessible action: "+b.Tag);
                        var idle=glyphs.Single(g=>g.Opacity==1);var hover=glyphs.Single(g=>g.Opacity==0);
                        var tile=(ToolsPanel.ToolShortcutButton)b;tile.PresentFeedback(true,false,false);
                        Check(idle.Opacity==0&&hover.Opacity==1,"native hover replaces only the visible coincident glyph: "+b.Tag);
                        tile.PresentFeedback(false,false,false);
                        Check(idle.Opacity==1&&hover.Opacity==0,"native hover release restores idle glyph: "+b.Tag);
                    }
                });
                tools.ConfigureSectionFirst(false);
                Check(tools.DevicesButton.Visibility==Visibility.Visible&&tools.DisplayButton.Visibility==Visibility.Visible&&tools.SettingsButton.Visibility==Visibility.Visible,
                    "legacy utility shortcuts can be restored without data changes");

                void Capture(string name,FrameworkElement page,Action<Border> validate)
                {
                    var root=new Border { Background=Brushes.Black,Child=page,Padding=new Thickness(4),UseLayoutRounding=true };
                    System.Windows.Documents.TextElement.SetForeground(root,Brushes.White);
                    VisualTreeHelper.SetRootDpi(root,new DpiScale(zoom,zoom));
                    root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();
                    validate(root);
                    var bmp=new RenderTargetBitmap((int)Math.Ceiling(width*zoom),(int)Math.Ceiling(height*zoom),96*zoom,96*zoom,PixelFormats.Pbgra32);
                    bmp.Render(root);
                    var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
                    using var file=File.Create(Path.Combine(folder,$"{name}-{(portrait?"portrait":"wide")}-{zoom*100:0}.png"));
                    png.Save(file);root.Child=null;
                }
            }
        }
        finally{temporary.Delete(true);app.Shutdown();}
    }
}
