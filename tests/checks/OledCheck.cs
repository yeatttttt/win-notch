using Point = System.Windows.Point;
using Size = System.Windows.Size;
using Color = System.Windows.Media.Color;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinNotch;
using WinNotch.Settings;
using WinNotch.Headphones;
using WinNotch.Audio;
using WinNotch.Widgets;

internal static class OledCheck
{
    static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException(description);
        Console.WriteLine("OK " + description);
    }

    // Render the actual WPF view tree without opening a native window,
    // hooking input, starting feeds, changing brightness, or adjusting volume.
    internal static void Run()
    {
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var local = Directory.CreateTempSubdirectory("WinNotch-Oled-");
        var shell = new Capsule(local.FullName, dismissOnOutsideClick: false);
        try
        {
            TransferCheck.Scrollbars();
            TransferCheck.FileMetadata(local.FullName);
            TransferCheck.ClipboardAndPreview();
            var state = typeof(SonyHeadphoneProvider).GetField("current",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var connected = new SonyState(Seen: true, Connected: true, Ready: true, Noise: new(NoiseMode.Anc, 10, false, 0x17));
            state.SetValue(shell.Sony, connected);
            shell.Configure(new(SectionFirst:false,Compact: true, Accent: 1, English: true, AutoClipboard: false));
            shell.CapsuleMode = CapsuleStyle.Notch;
            shell.Feeds.SetCodexInstalled(true);
            shell.EnsureWorkspace();
            CheckMorph(shell);
            InputRouteCheck.Run(shell);
            var song = new WinNotch.Media.Track(Source: "Test", Title: "Afterglow", Artist: "Mira", Art: Cover(),
                Previous: true, Toggle: true, Next: true, Seek: true, Position: 84, End: 236, SessionId: 7);
            shell.Player.Display(song);
            var home = (Home)shell.CurrentWidget!;
            home.Render();
            home.UpdateVolume(new(.73f, false, true));
            home.Brightness.IsEnabled = true;
            home.Brightness.Value = .50;
            home.LightLabel.Text = "50%";
            home.Quota.Visibility = Visibility.Visible;
            home.Remaining.Text = "56%";
            home.Reset.Text = "· 02:14";
            home.Temperature.Text = "4°";
            home.Time.Text="25:00"; home.WeatherCaption.Text="Berlin";
            Draw(shell, "home");
            CheckFont(home);
            CheckFactHover(shell,home,"en");
            CheckOpticalPlay(home,shell,1);
            var initialTransport=TransportCenters(home,shell);
            Check(home.Seek.IsEnabled && Math.Abs(home.Seek.Value - 84d / 236) < .001 && home.Elapsed.Text == "1:24",
                "Home displays live Player position from the same media state");
            Check(home.Seek.Cursor == System.Windows.Input.Cursors.Hand && home.Seek.ForceCursor, "Home seek uses the shared live-slider control");
            Check(home.Volume.ActualWidth > 100 && home.Brightness.ActualWidth > 100 &&
                home.HomeGrid.RowDefinitions[5].ActualHeight >= 23, "system controls fit below the media strip");

            Check(home.Artwork.ActualWidth == 64 && home.Artwork.ActualHeight == 64 && home.SonyBlock.ActualWidth is > 300 and < 320 &&
                home.Volume.ActualWidth is > 100 and < 250, "compact cover and Sony controls fit without oversized margins");
            Check(new[] { home.Quota,home.Timer,home.Forecast }.All(b => b.ActualHeight == 28 && b.ActualWidth > 100), "fact controls have equal heights and sufficient width");
            double originalVolume = home.Volume.ActualWidth;
            var quick = (SonyQuick)home.SonyControl.Content;
            var meter = new Meter();
            meter.SetHomeLayout(true);
            home.Signal.Content = meter;
            var levels = new float[5];
            var spectrum = new Spectrum(48000);
            for (int i = 0; i < 4800; i++)
            {
                spectrum.Feed((float)(.36 * Math.Sin(2 * Math.PI * 85 * i / 48000)), levels);
                if (i % 960 == 959) meter.UpdateBands(levels);
            }
            shell.Player.Display(song with { Playing = true, Stamp = System.Diagnostics.Stopwatch.GetTimestamp() });
            home.RenderMedia();
            Draw(shell, "playing");
            Check(TransportCenters(home,shell).Zip(initialTransport).All(p=>(p.First-p.Second).Length<=.5), "transport fixed when signal appears");
            Check(levels[0] > levels[4] && meter.ActualWidth == 64 && home.Track.ActualWidth > 100,
                "measured bass spectrum leaves space for track title");
            foreach (int scale in new[] { 100, 125, 150 })
            {
                foreach (int screen in new[] { 1920, 2560 })
                {
                    Draw(shell, $"playing-{screen}-{scale}", screen, screen * 9 / 16, scale / 100d);
                    var withSignal=TransportCenters(home,shell);
                    meter.Visibility=Visibility.Collapsed; shell.Player.Display(song with {Playing=false}); home.RenderMedia();
                    Draw(shell, $"paused-{screen}-{scale}", screen, screen * 9 / 16, scale / 100d);
                    CheckOpticalPlay(home,shell,scale/100d);
                    Check(TransportCenters(home,shell).Zip(withSignal).All(p=>(p.First-p.Second).Length*scale/100d<=1), "transport stable within one physical pixel across signal availability");
                    meter.Visibility=Visibility.Visible; shell.Player.Display(song with {Playing=true,Stamp=System.Diagnostics.Stopwatch.GetTimestamp()});home.RenderMedia();
                }
            }
            state.SetValue(shell.Sony, new SonyState(Seen:true));
            quick.Render();
            Draw(shell, "no-sony");
            Check(home.SonyBlock.Visibility == Visibility.Collapsed && home.Pinned.HasFlag(HomeWidgets.Sony) &&
                !home.HeadphoneControlsAvailable && !quick.TransparencyButton.IsEnabled &&
                home.SoundRow.TranslatePoint(new Point(),shell.Body).Y==home.LightRow.TranslatePoint(new Point(),shell.Body).Y,
                "ever-seen alone does not reserve headphone controls; paired pin retained and sliders compact");
            var paired=(System.Collections.IDictionary)typeof(SonyHeadphoneProvider).GetField("devices",
                System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(shell.Sony)!;
            // Inventory-only fixture: no Windows device watcher, transport or Reconcile is invoked.
            paired.Add("synthetic-paired",null);
            quick.Render();
            Draw(shell,"paired-disconnected");
            Check(home.HeadphoneControlsAvailable && home.SonyBlock.Visibility==Visibility.Visible &&
                !quick.TransparencyButton.IsEnabled && Math.Abs(originalVolume-home.Volume.ActualWidth)<.1,
                "recognized paired disconnected headset has neutral disabled control, not a fictional active device");
            paired.Clear();
            home.Signal.Content = null;
            shell.Player.Display(new());
            home.RenderMedia();
            Draw(shell, "idle");
            Check(home.Timeline.Visibility == Visibility.Visible && !home.Play.IsEnabled && !home.Seek.IsEnabled && home.Art.ImageSource == null, "no stale media after closing session");
            state.SetValue(shell.Sony, connected);
            quick.Render();
            Draw(shell, "no-music");
            Check(home.SonyBlock.Visibility == Visibility.Visible, "reconnection restores Sony without reopening Home");

            shell.Configure(new(SectionFirst:false,Compact: true, Accent: 1, English: false, AutoClipboard: false));
            shell.EnsureWorkspace();
            home = (Home)shell.CurrentWidget!;
            shell.Player.Display(song with { Title="Северный ветер", Artist="Мира" });
            home.Render();
            home.UpdateVolume(new(.73f, false, true));
            home.Brightness.IsEnabled = true;
            home.Brightness.Value = .5; home.LightLabel.Text="50%";
            home.Quota.Visibility = Visibility.Visible;
            home.Remaining.Text = "100%";
            home.Reset.Text = "· 02:14";
            home.Temperature.Text = "−14°"; home.Time.Text="25:00"; home.WeatherCaption.Text="Казань"; home.Remaining.Text="56%";home.Reset.Text="до 13:35";
            Draw(shell, "ru");
            CheckFactHover(shell,home,"ru");
            Check(home.Reset.Visibility==Visibility.Visible && home.Reset.ActualWidth+home.Reset.Margin.Left+home.Reset.Margin.Right>=home.Reset.DesiredSize.Width-.5,"actual reset date fits; optional left word gives up room first");
            CheckFont(home);
            state.SetValue(shell.Sony, connected with { Noise = new(NoiseMode.Ambient, 10, false, 0x17) });
            ((SonyQuick)home.SonyControl.Content).Render();
            Draw(shell, "ambient-ru");
            var sonyQuick=(SonyQuick)home.SonyControl.Content;
            Check(sonyQuick.TransparencyButton.IsEnabled && (bool)sonyQuick.TransparencyButton.Tag, "ambient whole segment selected and enabled");
            Check(home.SonyControl.ActualHeight <= home.SonyBlock.ActualHeight + 1, "ambient slider fits the Russian layout");
            foreach(int level in new[]{1,20}){state.SetValue(shell.Sony,connected with{Noise=new(NoiseMode.Ambient,level,false,0x17)});sonyQuick.Render();Draw(shell,"ambient-"+level);}
            state.SetValue(shell.Sony,connected with {Busy=true});sonyQuick.Render();Draw(shell,"sony-busy");Check(!sonyQuick.TransparencyButton.IsEnabled,"busy headset cannot actuate");
            state.SetValue(shell.Sony,connected with{Noise=new(null,10,false,0x17)});sonyQuick.Render();Draw(shell,"sony-unknown");Check(!(bool)sonyQuick.TransparencyButton.Tag,"unknown Sony has no selected segment");
            state.SetValue(shell.Sony,connected);sonyQuick.Render();
            Check(!Buttons(shell.Panel).Any(b => b.ToolTip as string == Capsule.TabName(Capsule.CompactTab.Player) && b.Visibility == Visibility.Visible),
                "duplicate Player tab hidden by default");
            Check(!Buttons(shell.Panel).Any(b => b.ToolTip as string == "Codex" && b.Visibility == Visibility.Visible && b != home.PetButton),
                "duplicate Codex tab hidden by default");
            var menu = home.Customize.ContextMenu;
            var savedPins = home.Pinned;
            var prefs = new Preferences(PinnedHome: HomeWidgets.Music | HomeWidgets.Devices | HomeWidgets.System);
            var roundTrip = System.Text.Json.JsonSerializer.Deserialize<Preferences>(System.Text.Json.JsonSerializer.Serialize(prefs))!;
            home.SetPinned(roundTrip.PinnedHome);
            Check(home.Pinned==(HomeWidgets.Music|HomeWidgets.Devices) && !roundTrip.ShowPlayerTab && !roundTrip.ShowCodexTab && !menu.Items.OfType<System.Windows.Controls.MenuItem>().Any(item=>item.IsCheckable && item.Header as string==Capsule.TabName(Capsule.CompactTab.System)), "legacy System pin discarded, other pins and tab settings preserved");
            home.SetPinned(HomeWidgets.None);
            Draw(shell, "home-empty-pins");
            Check(home.HomePlayer.Visibility == Visibility.Collapsed && home.EmptyHome.Visibility == Visibility.Visible &&
                shell.FitCompact().Height < 120, "empty Home shrinks and offers pin affordance");
            home.SetPinned(HomeWidgets.System | HomeWidgets.Devices);
            home.Render();
            Draw(shell, "home-custom-pins");
            Check(home.Pinned==HomeWidgets.Devices && home.DeviceSummary.Visibility == Visibility.Visible && home.SonyBlock.Visibility == Visibility.Collapsed,
                "device summary remains while retired metrics do not appear");
            home.SetPinned(savedPins);
            ((System.Windows.Controls.MenuItem)menu.Items[menu.Items.Count-2]).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            Check(shell.SelectedTab == Capsule.CompactTab.Player, "hidden dedicated Player remains accessible from Home menu");
            Draw(shell, "player");
            Check(shell.Player.ActualWidth >= 550, "dedicated Player uses the available content lane");
            var portrait = Capsule.CompactDimensions(Capsule.CompactTab.Files,485,12,1200);
            Check(portrait.Width == 485 && portrait.SplitHeader && portrait.Height > 300, "narrow portrait reflows without hidden tabs");
            for (int i = 0; i < 60; i++) shell.Feeds.RecordMetrics(new(10 + i * .5, 20 + i * .6, 48, null));
            shell.ShowCompactTab(Capsule.CompactTab.System, false);
            var system = (PerformancePage)shell.CurrentWidget!;
            Draw(shell, "system");
            MonitorFeedbackCheck.Run(shell,system);
            Check(system.GraphCount == 3 && system.MetricValue(1) == "55%" && system.MetricValue(2) == "48%" &&
                Enumerable.Range(0,3).All(i=>system.PointCount(i)==60),"all metrics render simultaneously from retained samples");
            for(int i=0;i<16;i++)shell.Feeds.RecordMonitor(new(8UL<<30,16UL<<30,10000+i*1000,2000,210L<<30,480L<<30,[12,35,60,8],[],2UL<<30));
            shell.ShowCompactTab(Capsule.CompactTab.Clipboard,false);
            shell.Feeds.RecordMonitor(shell.Feeds.MonitorSnapshot! with { Cores=[15,25,35,45], Download=20000 });
            shell.ShowCompactTab(Capsule.CompactTab.System,false);
            var returned=(PerformancePage)shell.CurrentWidget!;
            Draw(shell,"system-return");
            Check(returned.NetworkPointCount==16 && returned.CoreCount==4 && Enumerable.Range(0,3).All(i=>returned.PointCount(i)==60),
                "system tab immediately restores core and network history after transfer");
            var clips = (List<ClipBoardPage.Snippet>)typeof(Capsule).GetField("clips",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(shell)!;
            clips.AddRange([new("https://example.org/project/releases",0,true),
                new("var filtered = items.Where(x => x.Visible);",3,false),new("#86C9FF",0,false),new("Review release notes",0,false)]);
            shell.ShowCompactTab(Capsule.CompactTab.Clipboard,false);
            var transfer = (TransferPage)shell.CurrentWidget!;
            var list = (System.Windows.Controls.ListBox)typeof(FileShelf).GetField("list",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(transfer.Files)!;
            list.ItemsSource = new[]
            {
                new FileShelf.Tile("C:/Sample/Overview.pdf","Overview.pdf","\uEA90","#FF7979","PDF") { Size = "84 KB", CreatedAt = new DateTime(2026,12,26,12,0,0,DateTimeKind.Utc) },
                new FileShelf.Tile("C:/Sample/Cover.png","Cover.png","\uEB9F","#BF98FF","PNG") { Size = "1.6 MB", CreatedAt = new DateTime(2026,12,28,12,0,0,DateTimeKind.Utc) }
            };
            Draw(shell, "transfer");
            Check(transfer.SplitColumns && transfer.Clipboard.ActualWidth > transfer.Files.ActualWidth * 1.7,
                "wide transfer page keeps both stores visible in two columns");
            shell.ShowCompactTab(Capsule.CompactTab.Files,false);
            Check(shell.FilesSelected && ReferenceEquals(shell.CurrentWidget,transfer),"file shortcut preserves the shared workspace");
            var link = (TextBlock)ClipBoardPage.Preview(new("https://example.org/project",0,false));
            Check(link.Inlines.OfType<System.Windows.Documents.Run>().First().Text == "example.org",
                "link preview makes the domain prominent without changing the saved URL");
            Check(ClipBoardPage.Preview(new("#86C9FF",0,false)) is StackPanel,
                "valid clipboard color gets a swatch");
            CheckShelfConfirmation(shell,transfer,local.FullName);
            CheckUtilityFit(shell,local.FullName);
            shell.ShowCompactTab(Capsule.CompactTab.Devices,false);
            var devices = (Batteries)((ScrollViewer)shell.CurrentWidget!).Content;
            var cards = (DeviceRows)devices.Children[1];
            cards.Children.Add(new DeviceCard("sony","WH-1000XM6",73,[],()=>{},Ui.Pick("Подключены","Connected"),connected:true));
            cards.Children.Add(new DeviceCard("demo-keyboard","Desk keyboard",61,[]));
            cards.Children.Add(new DeviceCard("demo-mouse","Wireless mouse",12,[]));
            Draw(shell, "devices");
            var connectedAction=Buttons((DeviceCard)cards.Children[0]).Single(b=>Equals(b.Tag,"device-detail-action"));
            Check(connectedAction.Width==24&&connectedAction.Height==24&&connectedAction.Content?.ToString()=="\uE76C"&&
                !cards.Children.Cast<DeviceCard>().Skip(1).SelectMany(Buttons).Any(b=>Equals(b.Tag,"device-detail-action")),
                "only compatible device has the compact contextual chevron");
            Check(cards.Columns == 3 && cards.Children.Cast<DeviceCard>().All(c => c.Background == System.Windows.Media.Brushes.Transparent),
                "device grid fits the exact number of entries without gray tiles");
            var deviceScroll = (ScrollViewer)shell.CurrentWidget!;
            cards.Children.Add(new DeviceCard("demo-pc","Laptop",75,[],charging:true));
            cards.Children.Add(new DeviceCard("demo-phone","Phone",null,[]));
            cards.Children.RemoveAt(0);
            cards.Children.Insert(0,new DeviceCard("demo-pad","Gamepad",82,[]));
            int sonyOpens=0;
            var sonyCard=new DeviceCard("sony-offline","WH-1000XM6",null,[],()=>sonyOpens++,Ui.Pick("Не подключены","Disconnected"),connected:false);
            cards.Children.RemoveAt(cards.Children.Count-1);
            cards.Children.Add(sonyCard);
            foreach (double zoom in new[]{1d,1.25,1.5})
            {
                Draw(shell,$"devices-fit-{zoom:0.00}",zoom:zoom);
                Check(cards.Columns==5 && deviceScroll.ScrollableHeight<=.01 &&
                    deviceScroll.ComputedVerticalScrollBarVisibility==Visibility.Collapsed,
                    "five battery cards fit actual expanded device page at DPI "+zoom);
                var action=Buttons(sonyCard).Single(b=>Equals(b.Tag,"device-detail-action"));
                var actionLocal=action.TranslatePoint(new Point(),sonyCard);
                Check(actionLocal.X>=0&&actionLocal.Y>60&&actionLocal.X+action.ActualWidth<=sonyCard.ActualWidth+1&&
                    actionLocal.Y+action.ActualHeight<=sonyCard.ActualHeight+1&&Math.Abs(actionLocal.X+action.ActualWidth/2-sonyCard.ActualWidth/2)<=1,
                    "rightmost disconnected Sony action is centered inside its card below the battery/name");
                Check(action.Width==24&&action.Height==24&&action.Content?.ToString()==connectedAction.Content?.ToString()&&action.Focusable && action.ToolTip?.ToString()?.Contains(Ui.Pick("подключите наушники","Connect headphones")) == true && action.IsEnabled,
                    "disconnected Sony details action honestly describes local vs live controls");
                action.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            }
            Check(sonyOpens==3,"disconnected Sony card details route through actual button");
            for(int i=0;i<7;i++) cards.Children.Add(new DeviceCard("overflow-"+i,"Device "+i,40,[]));
            var display = typeof(Capsule).GetField("dockScreen",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var regularDisplay=display.GetValue(shell);
            // Insufficient physical work area: a scroll is necessary here.
            display.SetValue(shell, new WinNotch.Windowing.Display("Short Test",new System.Drawing.Rectangle(0,0,1240,260),true));
            Draw(shell,"devices-overflow");
            Check(deviceScroll.ScrollableHeight>1 && deviceScroll.ComputedVerticalScrollBarVisibility==Visibility.Visible,
                "real overflow still scrolls in the expanded device page");
            deviceScroll.ScrollToEnd(); shell.Body.UpdateLayout();
            Check(deviceScroll.VerticalOffset>1,"battery scroll reaches remaining devices");
            while(cards.Children.Count>3) cards.Children.RemoveAt(cards.Children.Count-1);
            deviceScroll.ScrollToTop();
            display.SetValue(shell,regularDisplay);
            Draw(shell,"devices-restored");
            Check(deviceScroll.ScrollableHeight<=.01 && deviceScroll.ComputedVerticalScrollBarVisibility==Visibility.Collapsed,
                "device scrollbar disappears when entries fit again");
            shell.ShowCompactTab(Capsule.CompactTab.Weather,false);
            var weatherPage=(WeatherPage)shell.CurrentWidget!;
            weatherPage.Render(new WinNotch.Integration.Forecast("Kazan",-7,3,12,72,Enumerable.Range(0,5)
                .Select(i=>new WinNotch.Integration.Forecast.Day(DateTime.Today.AddDays(i),new[]{3,0,45,71,3}[i],-11+i,-6+i)).ToArray()));
            foreach(double zoom in new[]{1d,1.25,1.5})
            {
                Draw(shell,$"weather-fit-{zoom:0.00}",zoom:zoom);
                var weatherScroll=(ScrollViewer)weatherPage.Children[1];
                var footer=(DockPanel)weatherPage.Children[0];
                var days=(FrameworkElement)((StackPanel)weatherScroll.Content).Children[2];
                double afterForecast=footer.TranslatePoint(new Point(),weatherPage).Y-days.TranslatePoint(new Point(0,days.ActualHeight),weatherPage).Y;
                Check(weatherScroll.ScrollableHeight<=.01 && afterForecast>=6 && afterForecast<=28,
                    $"weather fits with a compact forecast-to-footer gap at DPI {zoom}: {afterForecast:F1} DIP");
            }
            // No WinRT access request: emulate an unavailable listener and show a real local alert.
            typeof(WinNotch.Integration.NotificationInbox).GetProperty("Supported",
                System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.SetValue(shell.Inbox,false);
            shell.Inbox.Add("Synthetic local alert");
            shell.ShowCompactTab(Capsule.CompactTab.Notifications,false);
            var feed=(InboxPage)shell.CurrentWidget!;
            feed.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            foreach(double zoom in new[]{1d,1.25,1.5})
            {
                Draw(shell,$"notifications-fit-{zoom:0.00}",zoom:zoom);
                var feedScroll=(ScrollViewer)feed.Children[1];
                Check(feedScroll.ViewportHeight>80 && feedScroll.ScrollableHeight<=.01,
                    "actual expanded notification tab prioritizes the first local alert at DPI "+zoom);
            }
            feed.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            // Use the real size calculator before and after the same-display dock change.
            // No pointer capture or physical window movement is necessary.
            foreach(var tab in new[]{Capsule.CompactTab.Home,Capsule.CompactTab.System,Capsule.CompactTab.Devices})
            {
                shell.ShowCompactTab(tab,false);
                shell.SetDock(new DockPosition("",DockEdge.Top));
                var topSize=shell.FitCompact();
                foreach(var edge in new[]{DockEdge.Bottom,DockEdge.Left,DockEdge.Right})
                {
                    shell.SetDock(new DockPosition("",edge));
                    Check(shell.FitCompact()==topSize,$"{tab} preserves expanded dimensions at {edge}");
                }
                shell.SetDock(new DockPosition("",DockEdge.Top));
            }
            display.SetValue(shell, new WinNotch.Windowing.Display("Portrait Test",new System.Drawing.Rectangle(0,0,510,1180),true));
            shell.ShowCompactTab(Capsule.CompactTab.Home,false);
            home=(Home)shell.CurrentWidget!;
            CheckNarrowFacts(shell,home,"facts-narrow-long");
            Draw(shell, "home-portrait", portrait: true);
            home.SetPinned(HomeWidgets.Sony|HomeWidgets.Volume);Draw(shell,"home-portrait-sony-volume",portrait:true);home.SetPinned(savedPins);
            shell.ShowCompactTab(Capsule.CompactTab.Clipboard,false);
            Draw(shell, "transfer-portrait", portrait: true);
            Check(!transfer.SplitColumns && transfer.Clipboard.ActualWidth > 320,
                "portrait transfer exposes Clipboard with comfortable width");
            shell.ShowCompactTab(Capsule.CompactTab.Files,false);
            Draw(shell, "files-portrait", portrait: true);
            Check(transfer.Files.ActualWidth > 320, "portrait file shelf reachable directly");
            // On a tall portrait display the capsule should show both rows without scrolling.
            shell.ShowCompactTab(Capsule.CompactTab.Devices,false);
            while(cards.Children.Count>3) cards.Children.RemoveAt(cards.Children.Count-1);
            cards.Children.Add(new DeviceCard("demo-pc","Laptop",75,[],charging:true));
            cards.Children.Add(sonyCard);
            foreach(double zoom in new[]{1d,1.25,1.5})
            {
                Draw(shell,$"devices-portrait-five-{zoom:0.00}",zoom:zoom,portrait:true);
                Check(cards.Columns==3 && deviceScroll.ScrollableHeight<=.01 && deviceScroll.ComputedVerticalScrollBarVisibility==Visibility.Collapsed,
                    $"narrow five-device page naturally fits at DPI {zoom}: {cards.Columns} cols, grid {cards.ActualWidth:F1}x{cards.ActualHeight:F1}, extent {deviceScroll.ExtentHeight:F1}, viewport {deviceScroll.ViewportHeight:F1}, shell {shell.FitCompact().Height:F1}, natural {devices.DesiredSize.Height:F1}");
                var fourth=(DeviceCard)cards.Children[3]; var bottom=sonyCard.TranslatePoint(new Point(),cards);
                var start=fourth.TranslatePoint(new Point(),cards);
                Check(Math.Abs(start.Y-bottom.Y)<=1 && bottom.Y>50 && Math.Abs(start.X-(cards.ActualWidth-bottom.X-sonyCard.ActualWidth))<=2,
                    "partial final row stays centered with two real cards");
                var action=Buttons(sonyCard).Single(b=>Equals(b.Tag,"device-detail-action"));
                var actionPosition=action.TranslatePoint(new Point(),deviceScroll);
                Check(actionPosition.Y>=-1 && actionPosition.Y+action.ActualHeight<=deviceScroll.ViewportHeight+1,
                    "all of the Sony details action is visible without scrolling");
            }
            shell.ShowCompactTab(Capsule.CompactTab.Weather,false);
            weatherPage.Render(new WinNotch.Integration.Forecast(Ui.Pick("Казань · Россия","Kazan · Russia"),-7,3,12,72,Enumerable.Range(0,5)
                .Select(i=>new WinNotch.Integration.Forecast.Day(DateTime.Today.AddDays(i),new[]{3,0,45,71,3}[i],-11+i,-6+i)).ToArray()));
            foreach(double zoom in new[]{1d,1.25,1.5})
            {
                Draw(shell,$"weather-portrait-fit-{zoom:0.00}",zoom:zoom,portrait:true);
                Check(((ScrollViewer)weatherPage.Children[1]).ScrollableHeight<=.01,"weather fits actual narrow portrait at DPI "+zoom);
            }
            SettingsInputCheck.Run(shell);
            // Change language through the shell (recreates localized pages); keep the
            // device source synthetic, without probing Mark's actual Bluetooth devices.
            shell.Configure(new(SectionFirst:false,Compact:true,Accent:1,English:true,AutoClipboard:false));
            shell.EnsureWorkspace();
            shell.ShowCompactTab(Capsule.CompactTab.Home,false);
            CheckNarrowFacts(shell,(Home)shell.CurrentWidget!,"facts-en-narrow-long");
            shell.ShowCompactTab(Capsule.CompactTab.Files,false);
            CheckShelfConfirmation(shell,(TransferPage)shell.CurrentWidget!,local.FullName);
            CheckUtilityFit(shell,local.FullName);
            shell.ShowCompactTab(Capsule.CompactTab.Devices,false);
            var englishScroll=(ScrollViewer)shell.CurrentWidget!;
            var englishRows=(DeviceRows)((Batteries)englishScroll.Content).Children[1];
            foreach(string name in new[]{"Speaker","Mouse","Keyboard","Gamepad"})
                englishRows.Children.Add(new DeviceCard(name,name,61,[]));
            var englishSony=new DeviceCard("sony","WH-1000XM6",null,[],()=>{},"Disconnected",connected:false);
            englishRows.Children.Add(englishSony);
            foreach(bool narrow in new[]{false,true})
            {
                display.SetValue(shell,narrow?new WinNotch.Windowing.Display("EN Portrait",new System.Drawing.Rectangle(0,0,510,1180),true):regularDisplay);
                foreach(double zoom in new[]{1d,1.25,1.5})
                {
                    Draw(shell,$"devices-en-{(narrow?"portrait":"wide")}-{zoom:0.00}",zoom:zoom,portrait:narrow);
                    var action=Buttons(englishSony).Single(b=>Equals(b.Tag,"device-detail-action"));
                    var y=action.TranslatePoint(new Point(),englishScroll).Y;
                    Check(englishRows.Columns==(narrow?3:5) && englishScroll.ScrollableHeight<=.01 &&
                        y>=0 && y+action.ActualHeight<=englishScroll.ViewportHeight+1,"full English Sony details action fits");
                }
            }
        }
        finally
        {
            shell.Tools.Dispose();
            shell.StopFeeds();
            shell.Close();
            app.Shutdown();
            local.Delete(true);
        }
    }

    static void CheckMorph(Capsule shell)
    {
        const double left = 120, w = 240, h = 104, radius = 18;
        var attached = Capsule.AttachedNotch(left,w,h,radius,1);
        var detached = Capsule.AttachedNotch(left,w,h,radius,1,0);
        Check(attached.Bounds.Left == left - 12 && attached.FillContains(new Point(left - 8,.1)),
            "attached notch has small concave shoulders");
        Check(detached.Bounds.Left == left && detached.Bounds.Right == left+w &&
            !detached.FillContains(new Point(left+.5,.5)) && detached.FillContains(new Point(left+radius,.5)),
            "detached capsule is a regular convex rounded rectangle");
        double last = attached.Bounds.Width;
        for(int i=1;i<=20;i++)
        {
            var next = Capsule.AttachedNotch(left,w,h,radius,1,1-i/20d);
            Check(next.Bounds.Width <= last + .001 && Math.Abs(next.Bounds.Width-last) <= 4,
                "shoulder retracts continuously at morph step "+i);
            last = next.Bounds.Width;
        }
        foreach(double zoom in new[]{1d,1.25,1.5})
        {
            foreach(var (suffix,amount) in new[]{("attached",1d),("middle",.5),("detached",0d)})
            {
                var shape = Capsule.AttachedNotch(left,w,h,radius,1,amount);
                var visual = new DrawingVisual();
                using(var dc = visual.RenderOpen())
                {
                    dc.DrawRectangle(Oled.BrushFrom("#292C32"),null,new Rect(0,0,480,132));
                    dc.DrawGeometry(System.Windows.Media.Brushes.Black,null,shape);
                }
                var bitmap = new RenderTargetBitmap((int)(480*zoom),(int)(132*zoom),96*zoom,96*zoom,PixelFormats.Pbgra32);
                bitmap.Render(visual);
                var pixels = new byte[bitmap.PixelWidth*bitmap.PixelHeight*4]; bitmap.CopyPixels(pixels,bitmap.PixelWidth*4,0);
                Check(Enumerable.Range(0,pixels.Length/4).Any(i=>pixels[i*4]>0&&pixels[i*4]<50),
                    $"antialiased shape edge {suffix} at {zoom:P0}");
                var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
                using var output = File.Create($"artifacts/notch-{suffix}-{zoom*100:0}.png"); png.Save(output);
            }
        }
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var spring = (WinNotch.Animation.Spring)typeof(Capsule).GetField("attachment",flags)!.GetValue(shell)!;
        var drag = typeof(Capsule).GetProperty("DockDragging",flags)!;
        var draw = typeof(Capsule).GetMethod("DrawMask",flags)!;
        shell.UpdateShape(); spring.Advance(2); draw.Invoke(shell,null);
        Check(spring.Target == 1, "attached state chooses shoulder geometry");
        drag.SetValue(shell,true); shell.UpdateShape(); spring.Advance(2); draw.Invoke(shell,null);
        Check(spring.Target == 0 && shell.Body.Clip is RectangleGeometry,
            "actual drag state chooses detached rectangle, without mouse capture");
        drag.SetValue(shell,false); shell.UpdateShape(); spring.Advance(2); draw.Invoke(shell,null);
        Check(spring.Target == 1, "restoring dock restores its attached shape");
    }

    static readonly Dictionary<double,Point[]> NavPositions = new();

    static IEnumerable<System.Windows.Controls.Button> Buttons(DependencyObject root)
    {
        if (root is System.Windows.Controls.Button button) yield return button;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Buttons(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    static ImageSource Cover()
    {
        var scene = new DrawingGroup();
        using (var dc = scene.Open())
        {
            dc.DrawRectangle(new LinearGradientBrush(System.Windows.Media.Color.FromRgb(43,43,45), System.Windows.Media.Color.FromRgb(173,117,115), 90),
                null, new Rect(0,0,100,100));
            dc.DrawEllipse(Oled.BrushFrom("#B9404E"), null, new Point(73,29), 7,7);
            void Layer(string color, string path) => dc.DrawGeometry(Oled.BrushFrom(color), null, Geometry.Parse(path));
            Layer("#453638", "M0,60 L14,56 28,63 48,58 70,65 88,57 100,60 V100 H0 Z");
            Layer("#1F1519", "M0,71 L25,64 46,56 61,48 76,56 100,69 V100 H0 Z");
            Layer("#872F35", "M0,72 L40,60 61,48 47,60 36,62 Z M61,48 L70,57 95,73 73,63 Z");
            Layer("#110E10", "M0,80 L28,72 50,62 61,50 56,66 68,60 84,73 100,76 V100 H0 Z");
            Layer("#501D24", "M60,51 L59,64 49,72 61,66 78,76 Z");
        }
        scene.Freeze();
        return new DrawingImage(scene);
    }

    static void CompleteUiTask(Task task)
    {
        var dispatcher=System.Windows.Threading.Dispatcher.CurrentDispatcher;
        var until=DateTime.UtcNow.AddSeconds(10);
        while(!task.IsCompleted && DateTime.UtcNow<until)
        {
            var frame=new System.Windows.Threading.DispatcherFrame();
            dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(()=>frame.Continue=false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            System.Threading.Thread.Sleep(5);
        }
        Check(task.IsCompleted,"synthetic asynchronous action completed");
        task.GetAwaiter().GetResult();
    }

    static void CheckShelfConfirmation(Capsule shell, TransferPage transfer, string folder)
    {
        var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        var files=transfer.Files;
        var list=(System.Windows.Controls.ListBox)typeof(FileShelf).GetField("list",flags)!.GetValue(files)!;
        string prefix=Ui.English?"same-en":"same-ru";
        var originals=Enumerable.Range(0,5).Select(i=>
        {
            var sub=Directory.CreateDirectory(Path.Combine(folder,prefix+"-original-"+i)).FullName;
            string path=Path.Combine(sub,prefix+".txt");
            File.WriteAllText(path,$"source {i}");
            return path;
        }).ToArray();
        Check(FileShelf.CopyFiles(folder,originals)==(5,0),"same-name originals have five separate shelf copies");
        var copies=Directory.GetFiles(folder,prefix+"*.txt").Select(p=>FileShelf.Tile.From(new FileInfo(p))!).ToArray();
        list.ItemsSource=copies;
        var display=typeof(Capsule).GetField("dockScreen",flags)!;
        var originalDisplay=display.GetValue(shell);
        display.SetValue(shell,new WinNotch.Windowing.Display("Wide shelf",new System.Drawing.Rectangle(0,0,1240,900),true));
        Draw(shell,prefix+"-shelf-confirm-before");
        var remove=Buttons(files).Single(b=>b.ToolTip?.ToString() is "Удалить с полки" or "Remove from shelf");
        void Click(System.Windows.Controls.Button b)=>b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        var all=Buttons(files).Single(b=>Equals(b.Tag,"select-all-files"));
        Click(all);
        Check(list.SelectedItems.Count==copies.Length,"actual Select all selects the five synthetic files");
        shell.ShowCompactTab(Capsule.CompactTab.System,false);
        Check(list.SelectedItems.Count==0&&!files.DialogOpen&&copies.All(t=>File.Exists(t.FullName)),"leaving the actual Files section clears selection without deleting");
        shell.ShowCompactTab(Capsule.CompactTab.Files,false);Draw(shell,prefix+"-shelf-return-clear");
        Check(list.SelectedItems.Count==0&&!remove.IsEnabled&&list.Items.Count==copies.Length,"returning to Files does not restore Select all");
        display.SetValue(shell,new WinNotch.Windowing.Display("Narrow shelf",new System.Drawing.Rectangle(0,0,510,1180),true));
        Draw(shell,prefix+"-shelf-narrow-select",portrait:true);
        Click(all);transfer.SelectFiles(false);
        Check(list.SelectedItems.Count==0&&copies.All(t=>File.Exists(t.FullName)),"switching narrow shelf to Clipboard clears selection only");
        transfer.SelectFiles(true);display.SetValue(shell,new WinNotch.Windowing.Display("Wide shelf",new System.Drawing.Rectangle(0,0,1240,900),true));
        Draw(shell,prefix+"-shelf-narrow-return",portrait:false);
        Click(remove);
        Check(!files.DialogOpen,"no selected files does not show confirmation");
        foreach(var tile in copies.Take(4))list.SelectedItems.Add(tile);
        Click(remove);
        foreach(bool portrait in new[]{false,true})
        {
            display.SetValue(shell,new WinNotch.Windowing.Display("Shelf fixture",new System.Drawing.Rectangle(0,0,portrait?510:1240,1180),true));
            foreach(double zoom in new[]{1d,1.25,1.5})
            {
            Draw(shell,$"shelf-confirm-{prefix}-{(portrait?"portrait":"wide")}-{zoom*100:0}",1920,1080,zoom,portrait:portrait);
            var cancel=Buttons(files).Single(b=>b.Content?.ToString()==Ui.Pick("Отмена","Cancel"));
            var yes=Buttons(files).Single(b=>b.Content?.ToString()==Ui.Pick("Удалить","Remove"));
            Check(files.DialogOpen && !list.IsEnabled && cancel.Focusable&&yes.Focusable&&
                files.IsConfirmationSource(cancel)&&!files.IsConfirmationSource(list),"custom confirmation owns keyboard and blocks the file list");
            foreach(var b in new[]{cancel,yes})
            {
                var point=b.TranslatePoint(new Point(b.ActualWidth/2,b.ActualHeight/2),shell.Body);
                Check(b.ActualHeight>14 && b.ActualWidth>40 && shell.Body.Clip.FillContains(point),"confirmation button inside actual mask");
            }
        }
        }
        display.SetValue(shell,originalDisplay);
        Draw(shell,prefix+"-shelf-confirm-end",1920,1080);
        var cancelButton=Buttons(files).Single(b=>b.Content?.ToString()==Ui.Pick("Отмена","Cancel"));
        Click(cancelButton);
        Check(!files.DialogOpen && copies.All(t=>File.Exists(t.FullName)),"Cancel preserves every copy");
        Click(remove); shell.CloseFromOutside();
        Check(!files.DialogOpen && copies.All(t=>File.Exists(t.FullName)),"outside click cancels without deleting");
        Click(remove);
        var confirmButton=Buttons(files).Single(b=>b.Content?.ToString()==Ui.Pick("Удалить","Remove"));
        var prior=System.Threading.SynchronizationContext.Current;
        System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        try { Click(confirmButton); Click(confirmButton); CompleteUiTask(files.DeleteCompletion); }
        finally { System.Threading.SynchronizationContext.SetSynchronizationContext(prior); }
        Check(!files.DialogOpen && copies.Take(4).All(t=>!File.Exists(t.FullName))&&File.Exists(copies[4].FullName)&&
            originals.Select((p,i)=>File.ReadAllText(p)==$"source {i}").All(x=>x),"confirmed four copies removed exactly once; every original intact");
        try { FileShelf.RemoveCopies(folder,new[]{copies[4].FullName,originals[0]}); throw new InvalidOperationException("unsafe path accepted"); }
        catch(IOException) { Check(File.Exists(copies[4].FullName)&&File.Exists(originals[0]),"entire path snapshot validated before any deletion"); }
    }

    static void CheckUtilityFit(Capsule shell,string folder)
    {
        var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        var display=typeof(Capsule).GetField("dockScreen",flags)!;
        var before=display.GetValue(shell);
        bool originalExpanded=shell.Expanded;
        string lang=Ui.English?"en":"ru";
        shell.ShowCompactTab(Capsule.CompactTab.Tools,false);
        var tools=(ToolsPanel)shell.CurrentWidget!;
        var context=System.Threading.SynchronizationContext.Current;
        System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        try
        {
            foreach(bool portrait in new[]{false,true})
            {
                display.SetValue(shell,new WinNotch.Windowing.Display("Utility fixture",new System.Drawing.Rectangle(0,0,portrait?510:1240,1180),true));
                string name=$"{lang}-{(portrait?"portrait":"wide")}";
                void Settle()
                {
                    shell.Page.BeginAnimation(UIElement.OpacityProperty,null);
                    shell.Page.Opacity=1;
                    shell.Page.RenderTransform=Transform.Identity;
                }
                void DrainLayout()
                {
                    for(int i=0;i<3;i++)
                    {
                        shell.Body.UpdateLayout();
                        var frame=new System.Windows.Threading.DispatcherFrame();
                        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(()=>frame.Continue=false));
                        System.Windows.Threading.Dispatcher.PushFrame(frame);
                    }
                }
                double TargetHeight()=>((WinNotch.Animation.Spring)typeof(Capsule).GetField("height",flags)!.GetValue(shell)!).Target;
                void Fit(string phase,double dpi)
                {
                    Settle();
                    Draw(shell,$"utility-{name}-{phase}-{dpi*100:0}",1920,1080,dpi,portrait:portrait);
                    // The natural size may change on a loaded result/status event;
                    // include the same queued extent-driven pass the visible app uses.
                    if(shell.PageScroll.ScrollableHeight>.01)
                    {
                        double initial=TargetHeight();DrainLayout();
                        Check(TargetHeight()>initial,"larger tool content schedules a shell refit after layout");
                        Draw(shell,$"utility-{name}-{phase}-{dpi*100:0}",1920,1080,dpi,portrait:portrait);
                    }
                    Check(shell.PageOpen&&shell.PageScroll.Content!=null&&shell.PageScroll.ScrollableHeight<=.01,
                        $"actual {phase} page fits without outer scrollbar, {name}, {dpi:P0}, extent {shell.PageScroll.ExtentHeight:F1}, viewport {shell.PageScroll.ViewportHeight:F1}");
                }
                void Visible(FrameworkElement element)
                {
                    var point=element.TranslatePoint(new Point(element.ActualWidth/2,element.ActualHeight-1),shell.Body);
                    Check(element.ActualHeight>10 && shell.Body.Clip.FillContains(point),"actual capsule mask contains tool control "+element.Name);
                    var top=element.TranslatePoint(new Point(),shell.PageScroll);
                    Check(top.Y>=-1 && top.Y+element.ActualHeight<=shell.PageScroll.ViewportHeight+1.5,"actual scroll viewport contains tool control "+element.Name);
                }
                void TextInput(System.Windows.Controls.TextBox input,double minimum)
                {
                    Visible(input);
                    var host=(ScrollViewer)input.Template.FindName("PART_ContentHost",input)!;
                    // A centered single-line TextBox reports its line-height viewport,
                    // unlike a multiline editor. Verify the actual formatted caret too.
                    var caret=input.GetRectFromCharacterIndex(0);
                    double viewportMinimum=input.AcceptsReturn?minimum-1:input.FontSize;
                    Check(host.ActualHeight>=minimum && host.ViewportHeight>=viewportMinimum &&
                        !caret.IsEmpty && caret.Top>=0 && caret.Bottom<=input.ActualHeight+1,
                        $"text area has an unclipped line and real content viewport: {host.ActualHeight:F1}/{host.ViewportHeight:F1}, caret {caret}");
                }

                var notes=new NoteBook(Path.Combine(folder,$"layout-note-{name}.json"));
                shell.OpenTool(Ui.Pick("Заметки","Notes"),notes);
                var editor=(System.Windows.Controls.TextBox)typeof(NoteBook).GetField("editor",flags)!.GetValue(notes)!;
                // Synthetic text without selecting a persisted note or triggering a write.
                editor.IsEnabled=true; editor.Text=Ui.Pick("Проверка редактора\nВторая строка","Editor fixture\nSecond line");
                foreach(double dpi in new[]{1d,1.25,1.5})
                {
                    Fit("notes",dpi);TextInput(editor,100);
                }
                shell.ClosePage();

                var copied=new TaskCompletionSource<BitmapSource>();
                tools.Toolbox.ShowQr(image=>{copied.TrySetResult(image);return Task.CompletedTask;});
                var qr=(Toolbox.QrContent)shell.PageScroll.Content;
                var input=qr.Children.OfType<System.Windows.Controls.TextBox>().Single();
                var create=qr.Children.OfType<System.Windows.Controls.Button>().Single();
                var preview=qr.Children.OfType<System.Windows.Controls.Image>().Single();
                input.Text="https://example.org/fixture?q=42";
                foreach(double dpi in new[]{1d,1.25,1.5}) { Fit("qr-empty",dpi);TextInput(input,18);Visible(create); }
                double emptyDepth=TargetHeight();
                create.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                CompleteUiTask(copied.Task);
                DrainLayout();
                Check(TargetHeight()>emptyDepth+100,"generated QR automatically requests more real shell space");
                foreach(double dpi in new[]{1d,1.25,1.5})
                {
                    Fit("qr-generated",dpi);TextInput(input,18);Visible(create);Visible(preview);
                    Check(create.TranslatePoint(new Point(),shell.PageScroll).Y<preview.TranslatePoint(new Point(),shell.PageScroll).Y &&
                        Toolbox.DecodeQr(copied.Task.Result)==input.Text,"actual QR action remains above generated, decodable preview");
                }
                display.SetValue(shell,new WinNotch.Windowing.Display("Short utility fixture",new System.Drawing.Rectangle(0,0,510,330),true));
                Settle();Draw(shell,$"utility-{name}-qr-short",1920,1080,1,portrait:true);
                Check(shell.PageScroll.ScrollableHeight>1,"real work-area shortage retains intentional QR scroll");
                shell.PageScroll.ScrollToEnd();shell.Body.UpdateLayout();
                Check(shell.PageScroll.VerticalOffset>1,"short QR viewport reaches remaining content");
                shell.ClosePage();
                display.SetValue(shell,new WinNotch.Windowing.Display("Utility fixture",new System.Drawing.Rectangle(0,0,portrait?510:1240,1180),true));

                var voice=new WinNotch.Voice.VoiceNote();
                shell.OpenTool(Ui.Pick("Диктовка","Dictate"),voice);
                voice.Result.Text=Ui.Pick("Распознанный текст.\nВторая строка.","Synthetic transcript.\nSecond line.");
                voice.Status.Text=Ui.Pick("Распознанный текст готов, локальное сохранение.","Synthetic transcript ready, local save.");
                voice.VaultCaption.Text=Ui.Pick("Необязательная папка Obsidian: длинная подпись для проверки переноса строки.","Optional Obsidian folder: a longer label to exercise wrapping.");
                voice.VaultPath.Text="C:\\Synthetic\\Vault";
                voice.Retry.Visibility=Visibility.Visible;
                foreach(double dpi in new[]{1d,1.25,1.5})
                {
                    Fit("dictation",dpi);TextInput(voice.Result,90);TextInput(voice.VaultPath,18);Visible(voice.Record);Visible(voice.Retry);
                }
                shell.ClosePage();
                Check(shell.CurrentWidget==tools,"closing fitted utility restores existing tools");
            }
        }
        finally
        {
            if(shell.PageOpen)shell.ClosePage();
            display.SetValue(shell,before);
            if(shell.Expanded!=originalExpanded)shell.Toggle();
            System.Threading.SynchronizationContext.SetSynchronizationContext(context);
        }
    }

    static void CheckNarrowFacts(Capsule shell, Home home, string name)
    {
        Check(ReferenceEquals(shell.CurrentWidget,home),"narrow test uses the visible Home instance");
        var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Public;
        var forecast=new WinNotch.Integration.Forecast(Ui.Pick("Нижний Новгород, Нижегородская область","Newcastle upon Tyne, Tyne and Wear"),-14,3,12,72,[]);
        var reset=new DateTimeOffset(DateTime.Today.AddDays(6).AddHours(13).AddMinutes(35));
        typeof(WinNotch.Integration.LiveData).GetProperty("Limits",flags)!.SetValue(shell.Feeds,
            new WinNotch.Integration.CodexLimits.Window[]{new(100,300,reset)});
        typeof(WinNotch.Integration.LiveData).GetProperty("Weather",flags)!.SetValue(shell.Feeds,forecast);
        shell.Tools.TimeLabel.Text="25:00";
        home.Render();
        string expected=Ui.Pick("до ","at ")+reset.ToString("dd.MM HH:mm");
        foreach(double zoom in new[]{1d,1.25,1.5})
        {
            Draw(shell,$"{name}-{zoom*100:0}",1920,1080,zoom,portrait:true);
            Check(home.WeatherCaption.Text==forecast.Place && home.Reset.Text==expected && home.Remaining.Text=="100%" &&
                home.Time.Text=="25:00" && home.Temperature.Text=="-14°","narrow fixture renders populated feed values");
            foreach(var (value,host) in new[]{(home.Remaining,home.Quota),(home.Reset,home.Quota),(home.Time,home.Timer),(home.Temperature,home.Forecast)})
            {
                double natural=new FormattedText(value.Text,System.Globalization.CultureInfo.CurrentUICulture,
                    System.Windows.FlowDirection.LeftToRight,new Typeface(value.FontFamily,value.FontStyle,value.FontWeight,value.FontStretch),value.FontSize,
                    System.Windows.Media.Brushes.White,VisualTreeHelper.GetDpi(value).PixelsPerDip).WidthIncludingTrailingWhitespace;
                var point=value.TranslatePoint(new Point(),host);
                Check(value.Visibility==Visibility.Visible && point.X>=-1 && point.Y>=-1 &&
                    point.X+value.ActualWidth<=host.ActualWidth+1 && point.Y+value.ActualHeight<=host.ActualHeight+1 &&
                    value.ActualWidth>=natural-1,$"complete narrow fact {value.Text}: actual {value.ActualWidth:F1}, natural {natural:F1}, {value.Visibility}");
            }
            double gap=home.Temperature.TranslatePoint(new Point(),home.Forecast).X -
                home.WeatherIcon.TranslatePoint(new Point(home.WeatherIcon.ActualWidth,0),home.Forecast).X;
            Check(gap>=5.5,$"narrow weather icon and reading have breathing room: {gap:F1} DIP");
        }
    }

    static Color ColorOf(TextBlock text)=>(text.Foreground as SolidColorBrush)!.Color;
    static double Distance(Color a,Color b)=>Math.Sqrt(Math.Pow(a.R-b.R,2)+Math.Pow(a.G-b.G,2)+Math.Pow(a.B-b.B,2));

    static void CheckFactHover(Capsule shell,Home home,string locale)
    {
        var facts=new (System.Windows.Controls.Button Button,TextBlock Label,TextBlock Icon,TextBlock Value,Color Tint,string Name)[]
        {
            (home.Quota,home.QuotaCaption,home.CodexIcon,home.Remaining,Color.FromRgb(185,162,240),"codex"),
            (home.Timer,home.TimerCaption,home.TimerIcon,home.Time,Color.FromRgb(233,168,107),"timer"),
            (home.Forecast,home.WeatherCaption,home.WeatherIcon,home.Temperature,Color.FromRgb(138,191,232),"weather")
        };
        // Exercise both real template/brush paths independent of the host
        // motion setting. Keep the approved animated evidence names.
        foreach(bool animated in new[]{true,false})
        {
            home.SetFactAnimationPolicy(animated);
            string mode=animated?"":"reduced-";
        foreach(double zoom in new[]{1d,1.25,1.5})
        {
            Draw(shell,$"facts-{mode}{locale}-{zoom*100:0}",1920,1080,zoom);
            foreach(var fact in facts)
            {
                fact.Button.ApplyTemplate();
                var face=(Border)fact.Button.Template.FindName("StatusFace",fact.Button);
                var value=ColorOf(fact.Value); var detail=ColorOf(home.QuotaDetail); var reset=ColorOf(home.Reset);
                var resting=ColorOf(fact.Label);
                var iconResting=ColorOf(fact.Icon);
                var point=fact.Value.TranslatePoint(new Point(),shell.Body);
                fact.Button.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0)
                    { RoutedEvent=UIElement.MouseEnterEvent, Source=fact.Button });
                if(home.FactAnimationEnabled)
                {
                    foreach(var text in new[]{fact.Label,fact.Icon})
                    {
                        var clock=home.FactColorClocks[text];
                        Check(clock.Timeline.Duration.HasTimeSpan && clock.Timeline.Duration.TimeSpan==TimeSpan.FromMilliseconds(150),"semantic hover animates for 150ms");
                        clock.Controller!.Pause();
                        clock.Controller.SeekAlignedToLastTick(TimeSpan.Zero,System.Windows.Media.Animation.TimeSeekOrigin.BeginTime);
                    }
                    Check(Distance(ColorOf(fact.Label),resting)<1 && Distance(ColorOf(fact.Icon),iconResting)<1,"hover starts without a color jump");
                    foreach(var text in new[]{fact.Label,fact.Icon})home.FactColorClocks[text].Controller!.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(50),System.Windows.Media.Animation.TimeSeekOrigin.BeginTime);
                    var middle=ColorOf(fact.Label);
                    Check(Distance(middle,resting)>2 && Distance(middle,fact.Tint)>2,"hover has a real intermediate hue");
                    foreach(var text in new[]{fact.Label,fact.Icon})home.FactColorClocks[text].Controller!.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(150),System.Windows.Media.Animation.TimeSeekOrigin.BeginTime);
                }
                if(!animated)Check(!home.FactColorClocks.ContainsKey(fact.Label)&&!home.FactColorClocks.ContainsKey(fact.Icon)&&
                    !((SolidColorBrush)fact.Label.Foreground).HasAnimatedProperties&&!((SolidColorBrush)fact.Icon.Foreground).HasAnimatedProperties&&
                    Distance(ColorOf(fact.Label),fact.Tint)<1&&Distance(ColorOf(fact.Icon),fact.Tint)<1,
                    "reduced motion semantic hover uses immediate tint without animation clock");
                Check(Distance(ColorOf(fact.Label),fact.Tint)<1 && Distance(ColorOf(fact.Icon),fact.Tint)<1,"only semantic "+fact.Name+" targets settle to expected color");
                Check(ColorOf(fact.Value)==value && ColorOf(home.QuotaDetail)==detail && ColorOf(home.Reset)==reset &&
                    (fact.Value.TranslatePoint(new Point(),shell.Body)-point).Length<.1 && face.Background is SolidColorBrush bg && bg.Color==Colors.Transparent,
                    "numeric readings, reset metadata and layout stay neutral without fill");
                Draw(shell,$"hover-{mode}{locale}-{fact.Name}-{zoom*100:0}",1920,1080,zoom);
                CheckFactPaint(shell,fact.Label,fact.Icon,fact.Value,fact.Tint,value,zoom);
                fact.Button.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0)
                    { RoutedEvent=UIElement.MouseLeaveEvent, Source=fact.Button });
                if(home.FactAnimationEnabled)
                {
                    foreach(var text in new[]{fact.Label,fact.Icon}) { var clock=home.FactColorClocks[text];clock.Controller!.Pause();clock.Controller.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(75),System.Windows.Media.Animation.TimeSeekOrigin.BeginTime); }
                    Check(Distance(ColorOf(fact.Label),resting)>1 && Distance(ColorOf(fact.Label),fact.Tint)>1,"leave also animates smoothly");
                    foreach(var text in new[]{fact.Label,fact.Icon})home.FactColorClocks[text].Controller!.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(150),System.Windows.Media.Animation.TimeSeekOrigin.BeginTime);
                }
                Check(Distance(ColorOf(fact.Label),resting)<1 && Distance(ColorOf(fact.Icon),iconResting)<1,"leave restores neutral semantic colors");
                if(!animated)Check(!home.FactColorClocks.ContainsKey(fact.Label)&&!home.FactColorClocks.ContainsKey(fact.Icon),
                    "reduced motion leave restores neutral immediately without animation clock");
                bool enabled=fact.Button.IsEnabled;fact.Button.IsEnabled=false;
                fact.Button.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0){RoutedEvent=UIElement.MouseEnterEvent, Source=fact.Button});
                Check(Distance(ColorOf(fact.Label),resting)<1 && Distance(ColorOf(fact.Icon),iconResting)<1,"disabled fact stays neutral");fact.Button.IsEnabled=enabled;
            }
        }
        }
        home.SetFactAnimationPolicy(null);
        Check(home.FactAnimationEnabled==SystemParameters.ClientAreaAnimation,"detached fact motion policy restores actual OS choice");
        Draw(shell,$"facts-{locale}-rest",1120,480,1);
    }
    static void CheckFactPaint(Capsule shell,TextBlock label,TextBlock icon,TextBlock number,Color tint,Color neutral,double zoom)
    {
        int w=(int)Math.Ceiling(shell.Body.ActualWidth*zoom),h=(int)Math.Ceiling(shell.Body.ActualHeight*zoom);
        var bitmap=new RenderTargetBitmap(w,h,96*zoom,96*zoom,PixelFormats.Pbgra32);
        bitmap.Render(shell.Body);var pixels=new byte[w*h*4];bitmap.CopyPixels(pixels,w*4,0);
        int Count(TextBlock part,Color expected)
        {
            if(part.Visibility==Visibility.Collapsed)return 1;
            var p=part.TranslatePoint(new Point(),shell.Body);
            int result=0;
            for(int y=Math.Max(0,(int)Math.Floor(p.Y*zoom));y<Math.Min(h,(int)Math.Ceiling((p.Y+part.ActualHeight)*zoom));y++)
            for(int x=Math.Max(0,(int)Math.Floor(p.X*zoom));x<Math.Min(w,(int)Math.Ceiling((p.X+part.ActualWidth)*zoom));x++)
            {
                int i=(y*w+x)*4;
                if(pixels[i+3]<230)continue;
                if(Distance(Color.FromRgb(pixels[i+2],pixels[i+1],pixels[i]),expected)<40)result++;
            }
            return result;
        }
        Check(Count(label,tint)>0 && Count(icon,tint)>0 && Count(number,neutral)>0 && Count(number,tint)==0,
            "actual rendered semantic hover pixels are tinted and reading pixels are neutral");
    }

    static void CheckOpticalPlay(Home home,Capsule shell,double zoom)
    {
        home.Play.ApplyTemplate();
        // Render the actual settled capsule, then sample the button's physical
        // position. Rendering its transformed descendant as a new root produces
        // a blank bitmap (the arranged offset is outside a 36px bitmap).
        int width=(int)Math.Ceiling(shell.Body.ActualWidth*zoom),height=(int)Math.Ceiling(shell.Body.ActualHeight*zoom);
        var bitmap=new RenderTargetBitmap(width,height,96*zoom,96*zoom,PixelFormats.Pbgra32);
        bitmap.Render(shell.Body);
        var pixels=new byte[width*height*4];bitmap.CopyPixels(pixels,width*4,0);
        var origin=home.Play.TranslatePoint(new Point(),shell.Body);
        double cx=(origin.X+home.Play.ActualWidth/2)*zoom,cy=(origin.Y+home.Play.ActualHeight/2)*zoom;
        double radius=home.Play.ActualWidth*zoom*.35,total=0,xsum=0,ysum=0;
        for(int y=Math.Max(0,(int)Math.Floor(cy-radius));y<Math.Min(height,Math.Ceiling(cy+radius));y++)
        for(int x=Math.Max(0,(int)Math.Floor(cx-radius));x<Math.Min(width,Math.Ceiling(cx+radius));x++)
        {
            if(Math.Sqrt(Math.Pow(x+.5-cx,2)+Math.Pow(y+.5-cy,2))>radius)continue;
            int i=(y*width+x)*4;
            if(pixels[i+3]<240 || pixels[i]>80 || pixels[i+1]>80 || pixels[i+2]>80)continue;
            total++;xsum+=x+.5;ysum+=y+.5;
        }
        Check(total>8 && Math.Abs(xsum/total-cx)<=1.1 && Math.Abs(ysum/total-cy)<=1.1,
            $"rendered playback glyph optical centroid within one physical pixel {zoom:P0}: samples={total}, dx={xsum/total-cx:F2}, dy={ysum/total-cy:F2}");
    }
    static Point[] TransportCenters(Home home,Capsule shell) => new[]{home.Prev,home.Play,home.Next}.Select(b=>b.TranslatePoint(new Point(b.ActualWidth/2,b.ActualHeight/2),shell.Body)).ToArray();

    static void CheckFont(Home home)
    {
        foreach(var weight in new[]{FontWeights.Normal,FontWeights.SemiBold,FontWeights.Bold})
        {
            var face=new Typeface(home.FontFamily,FontStyles.Normal,weight,FontStretches.Normal);
            Check(face.TryGetGlyphTypeface(out var glyph) && glyph.FamilyNames.Values.Any(n=>n.Contains("Montserrat")) && glyph.Weight==weight && glyph.CharacterToGlyphMap.ContainsKey(0x042F) && glyph.CharacterToGlyphMap.ContainsKey(65), "embedded Montserrat true face and Cyrillic "+weight);
        }
    }

    static void Draw(Capsule shell, string page, int screen = 1120, int rows = 480, double zoom = 1, bool portrait = false)
    {
        const int width = 952;
        int height = 376;
        VisualTreeHelper.SetRootDpi((Visual)shell.Content, new DpiScale(zoom, zoom));
        shell.Panel.Visibility = Visibility.Visible;
        shell.Panel.Opacity = 1;
        ((TranslateTransform)shell.Panel.RenderTransform).Y = 0;
        var (panelWidth,panelHeight) = shell.FitCompact();
        var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        var expanded=typeof(Capsule).GetProperty("Expanded",flags)!;
        bool old=(bool)expanded.GetValue(shell)!;
        expanded.SetValue(shell,true);
        shell.UpdateShape();
        var targetHeight=(WinNotch.Animation.Spring)typeof(Capsule).GetField("height",flags)!.GetValue(shell)!;
        var targetWidth=(WinNotch.Animation.Spring)typeof(Capsule).GetField("width",flags)!.GetValue(shell)!;
        double edge=(width-targetWidth.Target)/2,depth=targetHeight.Target;
        expanded.SetValue(shell,old);
        shell.Panel.Visibility=Visibility.Visible; shell.Panel.Opacity=1;
        ((TranslateTransform)shell.Panel.RenderTransform).Y=0;
        if(shell.PageOpen && shell.Page.Parent!=shell.Body) height=Math.Max(height,(int)Math.Ceiling(depth+4));
        Check(Math.Abs(targetWidth.Target-panelWidth)<.1 && Math.Abs(depth-panelHeight-8)<.1,"actual expanded spring targets match measured capsule plan");
        shell.Body.Clip = Capsule.AttachedNotch(edge,panelWidth,depth,Capsule.NotchRadius,1);
        Check(shell.Body.Clip.FillContains(new Point(476,.1)) && shell.Body.Clip.FillContains(new Point(edge - 9,.1)) &&
            !shell.Body.Clip.FillContains(new Point(edge - 9,120)) &&
            !shell.Body.Clip.FillContains(new Point(edge + .5,depth - .5)),
            "notch touches the top edge, with shaped shoulders and rounded lower corners");
        shell.Body.Measure(new Size(width, height));
        shell.Body.Arrange(new Rect(0, 0, width, height));
        shell.Body.UpdateLayout();
        var headerButtons = ((StackPanel)typeof(Capsule).GetField("compactTabs",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(shell)!)
            .Children.Cast<System.Windows.Controls.Button>().Where(b=>b.Visibility==Visibility.Visible).ToArray();
        Check(headerButtons.Length >= 8 && headerButtons.All(b=>Math.Abs(b.ActualWidth-b.ActualHeight)<.1), "nav controls are square on "+page);
        var points = headerButtons.Select(b=>b.TranslatePoint(new Point(),shell.Body)).ToArray();
        Check(points.Zip(points.Skip(1)).All(p=>p.Second.X-p.First.X>=27), "navigation targets have breathing room");
        if (NavPositions.TryGetValue(panelWidth,out var initial))
            Check(initial.Length==points.Length && initial.Zip(points).All(pair=>(pair.First-pair.Second).Length<.1),
                "nav x/y are stable across page changes: "+page);
        else NavPositions[panelWidth] = points;
        int px = (int)(width * zoom), py = (int)(height * zoom);
        double dpi = 96 * zoom;
        var bitmap = new RenderTargetBitmap(px, py, dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(shell.Body);
        var clock = (TextBlock)typeof(Capsule).GetField("compactClock", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(shell)!;
        var pt = clock.TranslatePoint(new Point(), shell.Body);
        var pixels = new byte[bitmap.PixelWidth * 4 * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels,bitmap.PixelWidth*4,0);
        int visible = 0;
        for(int y=Math.Max(0,(int)(pt.Y*zoom));y<Math.Min(bitmap.PixelHeight,(int)((pt.Y+clock.ActualHeight)*zoom));y++)
            for(int x=Math.Max(0,(int)(pt.X*zoom));x<Math.Min(bitmap.PixelWidth,(int)((pt.X+clock.ActualWidth)*zoom));x++)
                if(pixels[(y*bitmap.PixelWidth+x)*4]>80)visible++;
        Check(System.Text.RegularExpressions.Regex.IsMatch(clock.Text, @"^\d{2}:\d{2}$") &&
            clock.Visibility == Visibility.Visible && clock.ActualWidth >= 20 &&
            clock.ActualHeight >= 10 && Math.Abs(pt.X + clock.ActualWidth / 2 - width / 2) < 1 &&
            visible > 15, $"clock text and painted pixels remain centered on {page}");
        byte[] pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect(px / 2, 0, 1, 1), pixel, 4, 0);
        Check(pixel is [0, 0, 0, 255], "top center is pure black OLED, not a floating layer");
        bitmap.CopyPixels(new Int32Rect(20, 120, 1, 1), pixel, 4, 0);
        Check(pixel[3] == 0, "backdrop outside the notch stays transparent");
        var png = new PngBitmapEncoder();
        if (shell.CurrentWidget is Home h)
        {
            if(h.Pinned==HomeWidgets.Default && !portrait && page.StartsWith("playing"))
            {
                var cover=h.Artwork.TranslatePoint(new Point(),shell.Body);
                Check(Math.Abs(cover.X-edge-24)<1.1 && Math.Abs(cover.Y-92)<1.1 && Math.Abs(depth-244)<2, "actual cover and shell match instrument reference coordinates");
                var centers=TransportCenters(h,shell);
                Check(centers.Zip(new[]{550d,592d,634d}).All(p=>Math.Abs(p.First.X-edge-p.Second)<1.1 && Math.Abs(p.First.Y-110)<1.1),"transport reference centers");
            }
            if(h.Pinned.HasFlag(HomeWidgets.Codex|HomeWidgets.Timer|HomeWidgets.Weather))
            {
                var columns=h.StatusGrid.ColumnDefinitions.Select(c=>c.ActualWidth).ToArray();
                var timerCenter=h.TimerFace.TranslatePoint(new Point(h.TimerFace.ActualWidth/2,0),shell.Body).X;
                var contentCenter=h.StatusGrid.TranslatePoint(new Point(h.StatusGrid.ActualWidth/2,0),shell.Body).X;
                Check(columns.Max()-columns.Min()<1 && Math.Abs(timerCenter-contentCenter)*zoom<=1.1,
                    "equal fact slots and actual semantic timer center within one physical pixel "+zoom.ToString("P0"));
            }
            foreach(var element in new FrameworkElement[]{h.SonyBlock,h.PinRow,h.Inline,h.LightRow,h.SoundRow})
            { if(element.Visibility!=Visibility.Visible)continue;var bottom=element.TranslatePoint(new Point(element.ActualWidth/2,element.ActualHeight),shell.Body);Check(bottom.Y<=depth-1,"actual target mask contains visible Home row: "+element.Name); }
            Check(px <= screen && py <= rows &&
                (!h.Pinned.HasFlag(HomeWidgets.Brightness) || h.Brightness.TranslatePoint(new Point(0,h.Brightness.ActualHeight), shell.Body).Y < depth) &&
                (h.HomePlayer.Visibility == Visibility.Collapsed || (portrait ? h.Artwork.ActualWidth == 64 && h.HomeGrid.ActualWidth > 400 : h.Artwork.ActualWidth == 64 && h.HomeGrid.ActualWidth > 550)) &&
                (h.HomePlayer.Visibility == Visibility.Collapsed || h.Track.ActualWidth >= h.Track.DesiredSize.Width - 1) &&
                Math.Abs(VisualTreeHelper.GetDpi(h).DpiScaleX - zoom) < .001,
                $"Home fits {screen} × {rows} at {zoom:P0}");
        }
        var desktop = new DrawingVisual();
        using (var dc = desktop.RenderOpen())
        {
            dc.DrawRectangle(Oled.BrushFrom("#292C32"), null, new Rect(0,0,screen/zoom,rows/zoom));
            dc.DrawImage(bitmap, new Rect((screen-px)/(2*zoom),0,width,height));
        }
        var preview = new RenderTargetBitmap(screen,rows,dpi,dpi,PixelFormats.Pbgra32);
        preview.Render(desktop);
        png.Frames.Add(BitmapFrame.Create(preview));
        using var output = File.Create($"artifacts/oled-{page}.png");
        png.Save(output);
    }
}
