using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinNotch;
using WinNotch.Voice;
using WinNotch.Widgets;
using Border=System.Windows.Controls.Border;
using Button=System.Windows.Controls.Button;
using TextBox=System.Windows.Controls.TextBox;
using Size=System.Windows.Size;
using Point=System.Windows.Point;
using Brushes=System.Windows.Media.Brushes;
using Parallel=WinNotch.Widgets.Parallel;

internal static class ParallelDictationCheck
{
    static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException("Parallel dictation: "+label);
        Console.WriteLine("OK Parallel dictation "+label);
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

    internal static void Run()
    {
        foreach(bool english in new[]{false,true})
        foreach(bool narrow in new[]{false,true})
        foreach(double dpi in new[]{1d,1.25,1.5})
        {
            var root=new Border{Background=Brushes.Black,Padding=new Thickness(10),UseLayoutRounding=true};
            var frame=new ScrollViewer{Content=root,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
            frame.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/WinNotch;component/Widgets/Oled.xaml",UriKind.Relative)});
            Ui.Apply(frame.Resources,english);Oled.Apply(frame.Resources,6);
            var session=new DictationSession();using var page=new VoiceNote(session,true);
            root.Child=page;
            int openNotes=0;page.OpenNotesRequested+=()=>openNotes++;
            var readyField=typeof(VoiceNote).GetField("ready",BindingFlags.NonPublic|BindingFlags.Instance)!;
            var stateField=typeof(DictationSession).GetField("state",BindingFlags.NonPublic|BindingFlags.Instance)!;
            double width=narrow?306:440,height=narrow?310:245;
            string sample=english?"Tomorrow review the display arrangement and make a note about the new layout.":"Завтра проверить расположение мониторов и записать заметку о новой компоновке.";
            string revised=english?"Tomorrow review the new display layout and prepare a note.":"Завтра проверить новую раскладку мониторов и подготовить заметку.";
            string final=english?"Final transcript: review display arrangement tomorrow.":"Итоговый текст: завтра проверить расположение мониторов.";
            void Layout(string phase)
            {
                VisualTreeHelper.SetRootDpi(frame,new DpiScale(dpi,dpi));
                frame.Measure(new Size(width,height));frame.Arrange(new Rect(0,0,width,height));frame.UpdateLayout();
                frame.Measure(new Size(width,height));frame.Arrange(new Rect(0,0,width,height));frame.UpdateLayout();
                if(Directory.Exists("artifacts"))
                {
                    var bitmap=new RenderTargetBitmap((int)Math.Ceiling(width*dpi),(int)Math.Ceiling(height*dpi),96*dpi,96*dpi,PixelFormats.Pbgra32);
                    bitmap.Render(frame);
                    var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
                    using var output=File.Create($"artifacts/parallel-dictation-{(english?"en":"ru")}-{(narrow?"portrait":"wide")}-{phase}-{dpi*100:0}.png");png.Save(output);
                }
            }
            Button Named(string value)=>Find<Button>(page).Single(b=>Shown(b)&&AutomationProperties.GetName(b)==value);
            void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            bool VisibleText(string text)=>Find<TextBlock>(page).Any(x=>Shown(x)&&x.Text.Contains(text,StringComparison.Ordinal));

            Layout("loading");
            Check(page.ParallelPresentation&&page.PresentationStage==VoiceNote.DictationVisualStage.Loading&&session.Current.State==DictationSession.Phase.Idle&&page.ProgressTrack?.Visibility==Visibility.Visible&&!Shown(page.Record)&&page.Result.Text=="","detached loading presents no live recording and starts no session");
            readyField.SetValue(page,true);
            page.Status.Text=english?"First use may download the local model. Recognition then runs offline.":"При первом запуске может понадобиться загрузка локальной модели. Дальше распознавание работает офлайн.";
            page.VaultCaption.Text=VoiceNote.Describe(default);
            page.PresentStage(VoiceNote.DictationVisualStage.Ready);page.RefreshSession();Layout("ready");
            Check(page.Record.IsEnabled&&Shown(page.Record)&&page.ProgressTrack?.Visibility==Visibility.Collapsed&&page.Glow.Opacity==0,"ready state exposes native Start without fake capture");
            Check(ReferenceEquals(page.Record.FocusVisualStyle,root.FindResource("SectionNavFocus"))&&!page.Record.Template.Triggers.OfType<Trigger>().Any(t=>t.Property==UIElement.IsKeyboardFocusedProperty),"actual Dictation Start has keyboard-only shared focus, no blue pointer border");
            Check(page.Record.Foreground==Brushes.Black&&page.Record.Template.Triggers.OfType<Trigger>().Any(t=>t.Property==UIElement.IsMouseOverProperty&&
                t.Setters.OfType<Setter>().Any(v=>v.Property==Border.BackgroundProperty&&v.Value is SolidColorBrush brush&&brush.Color.R>190)),
                "white Start retains high contrast on native hover");
            Check(VisibleText(english?"Obsidian path":"Путь Obsidian")||Find<Button>(page).Any(b=>Shown(b)&&b.Content as string==(english?"Obsidian path":"Путь Obsidian")),
                "vault disclosure names the Obsidian path rather than ambiguous Change");
            Check(page.VaultPath.Visibility==Visibility.Collapsed&&VisibleText(english?"Obsidian optional":"Obsidian необязателен"),"local Notes default, optional vault collapsed");
            Click(Named(english?"Change Obsidian path":"Изменить путь Obsidian"));Layout("vault");
            Check(page.VaultPath.Visibility==Visibility.Visible&&page.VaultPath.IsEnabled,"explicit disclosure reveals editable vault path");
            page.VaultPath.Text=@"C:\Synthetic\Vault";
            page.VaultCaption.Text=VoiceNote.Describe(new ObsidianNotes.Destination(@"C:\Synthetic\Vault",true,false));
            Layout("vault-unavailable");Check(VisibleText(english?"Obsidian unavailable":"Obsidian недоступен"),"real fallback projection reports local Notes when vault is unavailable");
            Click(Named(english?"Hide Obsidian path":"Скрыть путь Obsidian"));

            page.Status.Text=english?"Preparing TinyASR…":"Подготовка TinyASR…";
            page.PresentStage(VoiceNote.DictationVisualStage.Preparing);Layout("preparing");
            Check(page.ProgressTrack?.Visibility==Visibility.Visible&&!Shown(page.Record)&&page.TranscriptFrame?.Visibility==Visibility.Collapsed&&page.Glow.Opacity==0,"genuine preparation stage uses indeterminate status and no Stop or fake words");

            page.Record.IsEnabled=true;page.PresentStage(VoiceNote.DictationVisualStage.Recording);page.PresentElapsed(TimeSpan.FromSeconds(17));
            page.PresentTranscript("");Layout("listening");
            Check(page.ElapsedText?.Text=="00:17"&&Shown(page.Record)&&page.Record.IsEnabled&&page.Glow.Opacity>0&&page.Result.Text==""&&page.ProgressTrack?.Visibility==Visibility.Collapsed,"actual listening state has elapsed Stop and restrained active border");
            Check(VisibleText(english?"Waiting for the first words":"Ожидаем первые слова"),"no-partial state is a placeholder not fabricated transcript");
            Check(AutomationProperties.GetName(page.Record)==(english?"Stop dictation":"Остановить диктовку"),"Stop action has specific accessible name");
            var stopContent=(StackPanel)page.Record.Content;
            Check(stopContent.Children.Count==2&&((FrameworkElement)stopContent.Children[0]).Margin.Right>=5&&page.Record.ActualWidth>=60&&page.Record.Padding.Left<=5&&page.Record.ActualHeight>=25,"Stop icon/label spacing and compact usable hit area");
            Check(page.Glow.Opacity>=.9&&page.Result.Margin.Left>=2&&page.Glow.Background is LinearGradientBrush,
                "active recording has a stronger real gradient edge, not artificial text");
            var glow=(LinearGradientBrush)page.Glow.Background;
            var colors=glow.GradientStops.Select(x=>x.Color).ToArray();
            Check(colors.SequenceEqual(new[]{System.Windows.Media.Color.FromRgb(41,98,216),System.Windows.Media.Color.FromRgb(72,228,224),System.Windows.Media.Color.FromRgb(10,125,171)}),
                "blue and teal recording glow uses exact purpose-specific stops");
            Oled.Apply(frame.Resources,3);Layout("listening-green-accent");
            Check(glow.GradientStops.Select(x=>x.Color).SequenceEqual(colors)&&page.Glow.Opacity>=.9&&page.Result.Foreground==Parallel.Ink,
                "changing application accent cannot recolor recording signal or reduce transcript contrast");
            Oled.Apply(frame.Resources,6);
            var stopPosition=page.Record.TranslatePoint(new Point(),root);
            var transcriptPosition=page.TranscriptFrame!.TranslatePoint(new Point(),root);
            var elapsedPosition=page.ElapsedText!.TranslatePoint(new Point(),root);
            Check(stopPosition.Y>=transcriptPosition.Y+page.TranscriptFrame.ActualHeight+8&&elapsedPosition.X+page.ElapsedText.ActualWidth<stopPosition.X&&stopPosition.X+page.Record.ActualWidth<=width,"Stop row gap, elapsed lane and width correct at real DPI");

            page.PresentTranscript(sample);
            page.PresentTranscript(revised);
            Layout("partial");
            Check(page.Result.Text==revised&&!page.Result.Text.Contains(sample,StringComparison.Ordinal)&&!VisibleText(english?"Waiting for the first words":"Ожидаем первые слова"),"whole genuine ASR revision replaces old partial, never appends simulated typing");
            page.PresentElapsed(TimeSpan.FromSeconds(21));Check(page.ElapsedText.Text=="00:21","elapsed label uses exact supplied time");
            page.Status.Text=english?"Finishing recognition…":"Завершение распознавания…";page.PresentStage(VoiceNote.DictationVisualStage.Finishing);Layout("finishing");
            Check(page.Glow.Opacity==0&&!Shown(page.Record)&&page.ProgressTrack?.Visibility==Visibility.Visible&&page.Result.Text==revised,"finishing retains last genuine partial without pretending saved or recording");

            page.ShowResult(new VoiceNote.FinishedNote(final,new ObsidianNotes.SavedNote(false,null,false),null));Layout("saved");
            Check(page.PresentationStage==VoiceNote.DictationVisualStage.Saved&&page.Result.Text==final&&page.OpenNotesButton is {Visibility:Visibility.Visible}&&page.Glow.Opacity==0&&page.ProgressTrack?.Visibility==Visibility.Collapsed,"confirmed local save and final text retained, only real Notes route offered");
            Click(page.OpenNotesButton!);Check(openNotes==1,"explicit local Open Notes uses injected handler only");
            Click(page.ShowTranscriptButton!);Layout("saved-text");
            Check(page.TranscriptFrame?.Visibility==Visibility.Visible&&page.Result.Text==final,"saved transcript remains inspectable");
            page.ShowResult(new VoiceNote.FinishedNote(final,new ObsidianNotes.SavedNote(true,@"C:\Synthetic\Vault\Voice note.md",false),null));Layout("saved-vault");
            Check(page.OpenNotesButton?.Visibility==Visibility.Collapsed&&VisibleText(english?"Saved to Obsidian":"Сохранено в Obsidian"),"confirmed vault-only save does not claim local Notes action");
            page.ShowResult(new VoiceNote.FinishedNote(final,new ObsidianNotes.SavedNote(false,null,true),null));Layout("saved-fallback");
            Check(page.OpenNotesButton?.Visibility==Visibility.Visible&&page.Status.Foreground==Parallel.Warning,"confirmed fallback to Notes flags unavailable vault");

            page.ShowResult(new VoiceNote.FinishedNote("",null,null));Layout("no-speech");
            Check(page.PresentationStage==VoiceNote.DictationVisualStage.NoSpeech&&page.Result.Text==""&&page.OpenNotesButton?.Visibility==Visibility.Collapsed&&!Shown(page.Retry),"no speech is not a saved note");
            page.PresentTranscript(sample);page.Status.Text=english?"Recognition interrupted. Preview not saved.":"Распознавание прервано. Предварительный текст не сохранён.";
            page.PresentStage(VoiceNote.DictationVisualStage.Error);Layout("error");
            Check(page.Result.Text==sample&&Shown(page.Result)&&page.Status.Foreground==Parallel.Danger&&page.Glow.Opacity==0&&!Shown(page.Retry)&&Shown(page.Record),"recognition error preserves genuine preview without claiming saved or offering save retry");

            Guid draftId=Guid.NewGuid();
            var failed=new VoiceNote.FinishedNote(final,null,new IOException("Synthetic storage failure"));
            stateField.SetValue(session,new DictationSession.Snapshot(DictationSession.Phase.Failed,draftId,failed));
            page.RefreshSession();Layout("failed-save");
            Check(page.PresentationStage==VoiceNote.DictationVisualStage.FailedSave&&page.Result.Text==final&&Shown(page.Retry)&&page.Retry.IsEnabled&&Shown(page.Discard)&&!Shown(page.Record)&&page.Glow.Opacity==0,"failed save retains exact final transcript with real Retry/Discard only");
            page.BeginParallelDiscard(Guid.NewGuid());Check(!page.DiscardConfirmationOpen,"stale discard identity ignored");
            Click(page.Discard);Layout("discard-confirm");
            Check(page.DiscardConfirmationOpen&&session.Current.State==DictationSession.Phase.Failed&&session.Current.Draft?.Text==final,"initial Discard opens inline confirmation without mutating draft");
            Click(page.CancelDiscardButton!);
            Check(!page.DiscardConfirmationOpen&&session.Current.Draft?.Text==final,"cancel preserves exact draft");
            Click(page.Discard);Click(page.ConfirmDiscardButton!);Layout("discarded");
            Check(session.Current.State==DictationSession.Phase.Idle&&page.Result.Text==""&&page.PresentationStage==VoiceNote.DictationVisualStage.Ready,"explicit confirmation discards only synthetic in-memory draft");

            Guid previous=session.Begin()!.Value;page.RefreshSession();Layout("waiting-other");
            Check(page.PresentationStage==VoiceNote.DictationVisualStage.WaitingOther&&page.ProgressTrack?.Visibility==Visibility.Visible&&!Shown(page.Record)&&page.Glow.Opacity==0,"other active session never shows a false own Stop or recording glow");
            session.Cancel(previous);page.RefreshSession();
            Check(page.PresentationStage==VoiceNote.DictationVisualStage.Ready&&session.Current.State==DictationSession.Phase.Idle,"after previous session cleanup view becomes ready without starting capture");
            Check(page.Record.ActualWidth<=width&&frame.HorizontalOffset==0,"final native controls fit width");
        }
    }
}
