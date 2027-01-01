using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinNotch;
using WinNotch.Widgets;
using Border=System.Windows.Controls.Border;
using Button=System.Windows.Controls.Button;
using TextBox=System.Windows.Controls.TextBox;
using StackPanel=System.Windows.Controls.StackPanel;
using Size=System.Windows.Size;
using Brushes=System.Windows.Media.Brushes;

internal static class PreciseTimerCheck
{
    static int checks;
    static void Check(bool success,string label)
    {if(!success)throw new InvalidOperationException("Precise timer: "+label);checks++;Console.WriteLine("OK Precise timer "+label);}
    static T Field<T>(ToolsPanel panel,string name)=>(T)typeof(ToolsPanel).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(panel)!;
    static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    internal static void Run()
    {
        checks=0;
        foreach(bool english in new[]{false,true})foreach(bool narrow in new[]{false,true})foreach(double dpi in new[]{1d,1.25,1.5})
        {
            var root=new Border{Background=Brushes.Black,Padding=new Thickness(10),UseLayoutRounding=true};
            root.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
            Ui.Apply(root.Resources,english);Oled.Apply(root.Resources,6);
            int sounds=0,finished=0;using var page=new ToolsPanel(()=>sounds++);
            page.Finished+=()=>finished++;root.Child=page;page.ConfigureSectionFirst(true);
            var input=Field<TextBox>(page,"durationInput");var start=Field<Button>(page,"parallelToggle");
            var reset=Field<Button>(page,"parallelReset");var more=Field<Button>(page,"parallelMore");var less=Field<Button>(page,"parallelLess");
            var preset=Field<Button>(page,"thirtyPreset");var timer=Field<Button>(page,"parallelTimerMode");var stopwatch=Field<Button>(page,"parallelStopwatchMode");
            var state=Field<TextBlock>(page,"parallelTimerState");
            double width=narrow?302:572;
            void Layout(string phase)
            {
                double height=page.HeightAt(width);VisualTreeHelper.SetRootDpi(root,new DpiScale(dpi,dpi));
                root.Measure(new Size(width+20,height+20));root.Arrange(new Rect(0,0,width+20,height+20));root.UpdateLayout();
                if(Directory.Exists("artifacts"))
                {
                    var screen=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth*dpi),(int)Math.Ceiling(root.ActualHeight*dpi),dpi*96,dpi*96,PixelFormats.Pbgra32);
                    screen.Render(root);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(screen));
                    using var output=File.Create($"artifacts/parallel-precise-timer-{(english?"en":"ru")}-{(narrow?"portrait":"wide")}-{phase}-{dpi*100:0}.png");png.Save(output);
                }
            }
            Layout("ready");
            Check(input.Text=="25:00"&&AutomationProperties.GetName(input).Contains(english?"minutes:seconds":"минуты:секунды")&&sounds==0,
                "real editable mm:ss field and no sound before expiry");
            bool PasteRejected(string value)
            {
                input.SelectAll();
                var data=new System.Windows.DataObject(System.Windows.DataFormats.UnicodeText,value);
                var args=new System.Windows.DataObjectPastingEventArgs(data,false,System.Windows.DataFormats.UnicodeText);
                input.RaiseEvent(args);return args.CommandCancelled;
            }
            Check(PasteRejected("00:300")&&PasteRejected("01:60")&&!PasteRejected("02:59"),
                "native duration paste rejects seconds outside 0-59 and accepts valid minute/second text");
            input.Text="01:59";
            input.Select(input.Text.Length-2,2);
            var composition=new System.Windows.Input.TextComposition(System.Windows.Input.InputManager.Current,input,"60");
            var typed=new System.Windows.Input.TextCompositionEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,composition){RoutedEvent=System.Windows.Input.TextCompositionManager.PreviewTextInputEvent};
            input.RaiseEvent(typed);Check(typed.Handled,"native typed replacement cannot produce seconds 60");
            input.Text="00:30";Check(page.CommitDurationInput()&&!page.Active&&input.Text=="00:30","exact seconds set without auto start");
            Layout("30sec");
            var before=page.HeightAt(width);Click(start);Layout("running");
            Check(page.Active&&page.Running&&input.Text=="00:30"&&input.IsReadOnly&&!input.Focusable&&Math.Abs(page.HeightAt(width)-before)<1.1,
                "actual start uses exact 30 seconds; layout stable");
            Click(start);Check(page.Active&&!page.Running,"pause retains clock");
            Click(start);Check(page.Running,"resume actual same timer");
            typeof(ToolsPanel).GetField("deadline",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(page,System.Diagnostics.Stopwatch.GetTimestamp()-System.Diagnostics.Stopwatch.Frequency);
            page.TimerTick();Layout("expired");
            Check(!page.Active&&!page.Running&&input.Text=="00:00"&&sounds==1&&finished==1,"actual expiry uses one injected sound and finished notification");
            page.TimerTick();Check(sounds==1&&finished==1,"duplicate ticks never repeat the cue");
            Click(reset);input.Text="00:99";Click(start);Layout("invalid");
            Check(!page.Active&&!page.Running&&state.Text.Contains(english?"mm:ss":"мин:сек"),"invalid exact time does not start");
            input.Text="01:07";Check(page.CommitDurationInput()&&input.Text=="01:07","precise minute and seconds accepted");
            Click(more);Check(!page.Active&&input.Text=="02:07","minute increment preserves seconds");
            Click(less);Check(!page.Active&&input.Text=="01:07","minute decrement preserves seconds");
            Click(preset);Check(page.Active&&page.Running&&input.Text=="00:30","explicit quick 30 sec preset starts actual timer");
            Click(reset);Click(stopwatch);Layout("stopwatch");
            Check(more.Visibility==Visibility.Collapsed&&less.Visibility==Visibility.Collapsed&&input.Visibility==Visibility.Visible&&input.IsReadOnly&&
                Field<Border>(page,"timerPresets").Visibility==Visibility.Collapsed&&input.Text=="00:00","stopwatch hides countdown-only controls and keeps one read-only time lane");
            Click(start);Layout("stopwatch-running");Check(page.Active&&page.Running,"same stopwatch starts");
            page.PinnedViewFactory=_=>new Border{Height=90,Child=new TextBlock{Text="Synthetic pinned view"}};
            page.ConfigurePinnedUtility(PinnedUtility.Notes);Layout("stopwatch-active-tile");
            var tile=Field<Dictionary<PinnedUtility,TextBlock>>(page,"routeLabels")[PinnedUtility.Timer];
            var tileButton=Field<Dictionary<PinnedUtility,Button>>(page,"routeButtons")[PinnedUtility.Timer];
            var ink=new FormattedText(tile.Text,System.Globalization.CultureInfo.CurrentUICulture,tile.FlowDirection,
                new Typeface(tile.FontFamily,tile.FontStyle,tile.FontWeight,tile.FontStretch),tile.FontSize,tile.Foreground,dpi);
            Check(ink.WidthIncludingTrailingWhitespace<=tile.ActualWidth+.75&&tile.ActualWidth>0&&tileButton.ActualWidth>0&&
                AutomationProperties.GetName(tileButton)==tile.Text&&VisualTreeHelper.GetParent(tileButton)!=null,
                "rendered actual stopwatch shortcut has one unbroken accessible label");
            page.ConfigurePinnedUtility(PinnedUtility.Timer);Layout("stopwatch-restored");
            Check(tile.Text==Ui.Pick("Секундомер","Stopwatch")&&ReferenceEquals(tile.Foreground,WinNotch.Widgets.Parallel.Warning),
                "active stopwatch shortcut shows only its localized label and activity tint, not duplicate time");
            Click(start);Layout("stopwatch-paused");Check(tile.Text==Ui.Pick("Секундомер","Stopwatch")&&page.Active&&!page.Running,
                "paused stopwatch shortcut retains same label without extra wrapping");
            Click(reset);Click(timer);Check(!page.Active&&input.Text=="00:30"&&input.Text=="00:30","return to countdown preserves exact last duration");
            Check(sounds==1&&finished==1,"no fixture sound ever played through OS, injected cue only");
        }
        Console.WriteLine($"OK {checks} precise timer checks");
        ParallelTimerRouteCheck.Run();
    }
}
