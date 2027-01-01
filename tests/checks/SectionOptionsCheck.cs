using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinNotch;
using WinNotch.Settings;
using WinNotch.Widgets;
using Border=System.Windows.Controls.Border;
using CheckBox=System.Windows.Controls.CheckBox;
using RadioButton=System.Windows.Controls.RadioButton;
using ComboBoxItem=System.Windows.Controls.ComboBoxItem;
using Size=System.Windows.Size;
using Point=System.Windows.Point;

internal static class SectionOptionsCheck
{
    static void Check(bool value,string label){if(!value)throw new InvalidOperationException(label);Console.WriteLine("OK section settings "+label);}
    internal static void Run()
    {
        Directory.CreateDirectory("artifacts");
        RunBehaviorHint();
        CheckSaveDraft();
        int Bit(Capsule.CompactTab page)=>1<<(int)page;
        foreach(bool english in new[]{false,true})
        {
            var legacyMask=Bit(Capsule.CompactTab.Player)|Bit(Capsule.CompactTab.Codex)|Bit(Capsule.CompactTab.Calendar);
            var original=new Preferences(English:english,Compact:false,SectionFirst:true,HiddenTabs:legacyMask,
                ShowPlayerTab:false,ShowCodexTab:false,PinnedHome:HomeWidgets.Devices|HomeWidgets.Music,
                StartupSection:Capsule.CompactTab.Codex,LastSection:Capsule.CompactTab.Weather);
            var root=new Border { Background=System.Windows.Media.Brushes.Black,UseLayoutRounding=true };
            root.Resources.MergedDictionaries.Add(new ResourceDictionary { Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative) });
            Ui.Apply(root.Resources,english);Oled.Apply(root.Resources,1);
            var view=new Options(original);
            root.Child=view;view.ShowCodexOptions(true);
            CheckBox Tab(Capsule.CompactTab page)=>view.TabChoices.Children.OfType<CheckBox>().Single(b=>(int)b.Tag==Bit(page));
            CheckBox Strip(StripWidgets flag)=>view.StripChoices.Children.OfType<CheckBox>().Single(b=>(StripWidgets)b.Tag==flag);
            Check(view.SectionFirstMode.IsChecked==true&&!view.Compact.IsEnabled&&view.Compact.IsChecked==false,
                "section mode keeps old compact flag without exposing contradictory toggle");
            Check(Tab(Capsule.CompactTab.Player).IsChecked==true&&Tab(Capsule.CompactTab.Codex).IsChecked==true &&
                Tab(Capsule.CompactTab.Calendar).IsChecked==false&&Tab(Capsule.CompactTab.Notifications).IsChecked==false&&!view.TabChoices.Children.OfType<CheckBox>().Any(b=>(int)b.Tag==Bit(Capsule.CompactTab.Home)),
                "new independent mask seeds Player/Codex visible and preserves other legacy choices");
            Check(Tab(Capsule.CompactTab.Tools).IsChecked==true&&!Tab(Capsule.CompactTab.Tools).IsEnabled&&
                Tab(Capsule.CompactTab.Files).IsChecked==true&&!Tab(Capsule.CompactTab.Files).IsEnabled,"mandatory routes honest");
            Check(view.CapturePreferences().SectionHiddenTabs==null,"viewing settings does not migrate stored mask");
            Check(view.CapturePreferences().Palette==VisualPalette.Classic,"old options default to Classic without rewriting preferences");
            var impulse=view.VisualPaletteChoices.Children.OfType<System.Windows.Controls.Button>().Single(b=>Equals(b.Tag,VisualPalette.Impulse));
            impulse.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Check(view.CapturePreferences().Palette==VisualPalette.Impulse&&view.CapturePreferences().Accent==original.Accent,"Impulse is explicit and independent of saved accent");
            var classic=view.VisualPaletteChoices.Children.OfType<System.Windows.Controls.Button>().Single(b=>Equals(b.Tag,VisualPalette.Classic));
            classic.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Check(view.CapturePreferences().Palette==VisualPalette.Classic,"palette selection can be reverted without saving");
            Tab(Capsule.CompactTab.Notifications).IsChecked=true;
            Check((view.CapturePreferences().SectionHiddenTabs!.Value&Bit(Capsule.CompactTab.Notifications))==0,"optional notification section can be explicitly enabled");
            Tab(Capsule.CompactTab.Notifications).IsChecked=false;
            Tab(Capsule.CompactTab.Player).IsChecked=false;
            Check(Strip(StripWidgets.Player).IsChecked==true,"hiding expanded Player leaves collapsed media enabled");
            Strip(StripWidgets.Player).IsChecked=false;
            Tab(Capsule.CompactTab.Weather).IsChecked=false;
            var size=view.DensityChoices.Children.OfType<RadioButton>().Single(b=>(CollapsedDensity)b.Tag==CollapsedDensity.Detailed);
            size.IsChecked=true;
            view.DetailChoices.Children.OfType<CheckBox>().First().IsChecked=false;
            view.ShowCodexOptions(false);
            var draft=view.CapturePreferences();
            Check(draft.Density==CollapsedDensity.Detailed && !draft.CollapsedMediaTitle&&draft.CollapsedQuotaReset&&
                !draft.Strip.HasFlag(StripWidgets.Player) && (draft.SectionHiddenTabs!.Value&Bit(Capsule.CompactTab.Player))!=0,
                "density, details, collapsed widget and tab choices independent");
            Check(draft.StartupSection==Capsule.CompactTab.Codex&&draft.LastSection==original.LastSection&&
                Tab(Capsule.CompactTab.Codex).IsEnabled && view.StartupSectionChoice.SelectedItem is ComboBoxItem { IsEnabled:true },
                "generic Usage remains selectable without Codex; automatic opening still uses runtime fallback");
            view.ShowCodexOptions(true);
            Check(view.StartupSectionChoice.SelectedItem is ComboBoxItem { IsEnabled:true,Tag:Capsule.CompactTab.Codex },
                "returning provider restores chosen startup without migration");
            var snapshot=view.CapturePreferences();
            view.SectionFirstMode.IsChecked=false;
            Check(view.Compact.IsEnabled&&Tab(Capsule.CompactTab.Player).IsChecked==false&&Tab(Capsule.CompactTab.Codex).IsChecked==false,
                "explicit opt-out restores previous sidebar choices");
            var old=view.CapturePreferences();
            Check(old.SectionFirst==false && old.HiddenTabs==legacyMask && old.PinnedHome==original.PinnedHome&&
                old.SectionHiddenTabs==snapshot.SectionHiddenTabs&&old.StartupSection==snapshot.StartupSection&&old.LastSection==original.LastSection,
                "rollback state and experimental draft both survive");
            view.SectionFirstMode.IsChecked=true;view.ShowCodexOptions(true);
            foreach(bool portrait in new[]{false,true}) foreach(double dpi in new[]{1d,1.25,1.5})
            {
                double width=portrait?372:620,height=286;
                VisualTreeHelper.SetRootDpi(root,new DpiScale(dpi,dpi));
                root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();
                view.PrepareLayout(width);
                void Layout(){root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();}
                void Paint(string section,Options.Category category,FrameworkElement start)
                {
                    view.SelectCategory(category);Layout();
                    var scroll=Descendants<ScrollViewer>(view).First(v=>v.Content is Border border&&border.Child is StackPanel);
                    var y=start.TranslatePoint(new Point(),scroll).Y+scroll.VerticalOffset;
                    scroll.ScrollToVerticalOffset(Math.Max(0,y-4));Layout();
                    var bounds=start.TranslatePoint(new Point(),scroll);
                    Check(start.ActualWidth>0&&bounds.Y>=-1&&bounds.Y<scroll.ViewportHeight,"settings subsection is reachable by actual category viewport");
                    var image=new RenderTargetBitmap((int)Math.Ceiling(width*dpi),(int)Math.Ceiling(height*dpi),96*dpi,96*dpi,PixelFormats.Pbgra32);
                    image.Render(root);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
                    using var output=File.Create($"artifacts/section-settings-{(english?"en":"ru")}-{(portrait?"portrait":"wide")}-{section}-{dpi*100:0}.png");png.Save(output);
                }
                Paint("size",Options.Category.Collapsed,view.DensityChoices);
                Check(view.DensityChoices.Children.OfType<RadioButton>().All(b=>b.ActualWidth>32&&b.ActualHeight>=28),"S/M/L remains one reachable real control row");
                Paint("details",Options.Category.Collapsed,view.CollapsedDetailControls);
                Paint("expanded",Options.Category.Sections,view.StartupSectionControls);
                Check(view.StartupSectionChoice.ActualWidth>=160&&view.Footer.ActualHeight<48,
                    "real compact controls and pinned footer fit "+dpi);

            }
            root.Child=null;
        }
    }
    internal static void RunBehaviorHint()
    {
        bool originalEnglish=Ui.English;
        try
        {
            foreach(bool en in new[]{false,true}) foreach(double width in new[]{372d,620d}) foreach(double dpi in new[]{1d,1.25,1.5})
            {
                var preferences=new Preferences(SectionFirst:true,AutoClipboard:false,English:en,Accent:6);
                var root=new Border{Background=System.Windows.Media.Brushes.Black,UseLayoutRounding=true};
                root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
                Ui.Apply(root.Resources,en);Oled.Apply(root.Resources,6);
                var view=new Options(preferences,startupReader:()=>Task.FromResult(false),
                    persist:(_,_,_)=>throw new InvalidOperationException("Detached fixture must not save"),canonicalUserMode:true);
                root.Child=view;
                VisualTreeHelper.SetRootDpi(root,new DpiScale(dpi,dpi));
                void Layout(){root.Measure(new Size(width,286));root.Arrange(new Rect(0,0,width,286));root.UpdateLayout();}
                view.PrepareLayout(width);Layout();view.SelectCategory(Options.Category.Behavior);Layout();
                var expected=en?"Unlock the position, finish any edits and close Settings. Then drag an empty area of the capsule.":
                    "Разблокируйте положение, завершите изменения и закройте настройки. Затем перетащите капсулу за свободную область.";
                var hint=Descendants<TextBlock>(view).Single(t=>t.Text==expected);
                var scroll=Descendants<ScrollViewer>(view).Single(s=>s.Content is Border b&&b.Child is StackPanel&&Descendants<TextBlock>(b).Contains(hint));
                var footerHeight=view.Footer.ActualHeight;
                var id=$"{(en?"en":"ru")}/{width:0}/{dpi*100:0}%";
                Check(hint.TextWrapping==TextWrapping.Wrap&&hint.TextTrimming==TextTrimming.None,
                    "full drag instruction wraps without ellipsis "+id);
                var measure=new FormattedText(expected,System.Globalization.CultureInfo.CurrentUICulture,System.Windows.FlowDirection.LeftToRight,
                    new Typeface(hint.FontFamily,hint.FontStyle,hint.FontWeight,hint.FontStretch),hint.FontSize,hint.Foreground,VisualTreeHelper.GetDpi(hint).PixelsPerDip)
                    {MaxTextWidth=hint.ActualWidth};
                Check(hint.ActualWidth>0&&hint.ActualHeight>=measure.Height-1,"wrapped drag instruction height fits all lines "+id);
                if(scroll.ScrollableHeight>0)scroll.ScrollToEnd();Layout();
                var top=hint.TranslatePoint(new Point(),scroll).Y;
                Check(top>=-1&&top+hint.ActualHeight<=scroll.ViewportHeight+2,"complete instruction reachable through actual settings scroller "+id);
                Check(view.Footer.ActualHeight==footerHeight&&view.Footer.ActualHeight>0&&PresentationSource.FromVisual(root)==null&&!view.HasChanges,
                    "pinned footer unchanged; detached settings draft untouched "+id);
                root.Child=null;
            }
        }
        finally{Ui.Apply(new ResourceDictionary(),originalEnglish);}
    }
    static void CheckSaveDraft()
    {
        int writes=0;bool? lastStartup=true;bool fail=true;
        var source=new Preferences(English:false,SectionFirst:true,Position:null);
        var view=new Options(source,startupReader:()=>Task.FromException<bool>(new IOException("fixture startup unavailable")),persist:(next,baseline,startup)=>
        {
            writes++;lastStartup=startup;
            Check(baseline==source&&next.Alerts!=source.Alerts,"save captures intended ordinary edit against real baseline");
            return fail?Task.FromException(new IOException("fixture write blocked")):Task.CompletedTask;
        });
        Check(!view.HasChanges&&!view.Save.IsEnabled&&!view.SaveDraftAsync().GetAwaiter().GetResult()&&writes==0,"no-op editor cannot write settings");
        view.SelectCategory(Options.Category.Behavior);view.ReadStartupAsync().GetAwaiter().GetResult();
        Check(!view.Startup.IsEnabled&&!view.Save.IsEnabled,"restricted registry disables only launch option");
        view.Alerts.IsChecked=!source.Alerts;
        Check(view.HasChanges&&view.Save.IsEnabled,"ordinary setting still editable and saveable after registry read fails");
        Check(!view.SaveDraftAsync().GetAwaiter().GetResult()&&lastStartup==null&&writes==1&&view.HasChanges&&view.Save.IsEnabled&&view.Error.Text.Length>0,
            "failed save retains dirty controls and does not write unavailable startup");
        fail=false;Check(view.SaveDraftAsync().GetAwaiter().GetResult()&&writes==2&&lastStartup==null&&!view.HasChanges&&!view.Save.IsEnabled,"retry writes only intended ordinary edit and clears dirty");
        var available=new Options(source,startupReader:()=>Task.FromResult(true),persist:(_,_,startup)=>{lastStartup=startup;return Task.CompletedTask;});
        available.SelectCategory(Options.Category.Behavior);available.ReadStartupAsync().GetAwaiter().GetResult();
        Check(available.Startup.IsEnabled&&available.Startup.IsChecked==true&&!available.HasChanges,"actual startup read initializes without a write");
        available.Alerts.IsChecked=false;
        Check(available.SaveDraftAsync().GetAwaiter().GetResult()&&lastStartup==null,"unchanged startup is never unnecessarily rewritten");
        available.Startup.IsChecked=false;
        Check(available.SaveDraftAsync().GetAwaiter().GetResult()&&lastStartup==false,"explicit startup change passes the exact requested value");
        var blocked=new TaskCompletionSource();var pending=new Options(source,startupReader:()=>Task.FromResult(false),persist:(_,_,_)=>blocked.Task);
        pending.SelectCategory(Options.Category.Behavior);pending.Alerts.IsChecked=false;var saving=pending.SaveDraftAsync();
        Check(pending.IsSaving&&!pending.Save.IsEnabled&&!pending.IsEnabled&&!pending.SaveDraftAsync().GetAwaiter().GetResult(),"pending save disables duplicate edits and submit");
        blocked.SetResult();while(!saving.IsCompleted)Thread.Sleep(1);
        Check(saving.GetAwaiter().GetResult()&&!pending.IsSaving,"confirmed save releases editor");
    }
    static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T match)yield return match;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Descendants<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
}
