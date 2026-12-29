using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using ParallelStyle=WinNotch.Widgets.Parallel;

namespace WinNotch.Voice;

public partial class VoiceNote
{
    internal enum DictationVisualStage { Loading, Ready, Preparing, Recording, WaitingOther, Finishing, Saved, NoSpeech, FailedSave, Error, Cancelling, Cancelled }
    readonly bool parallel;
    TextBlock? parallelTitle, elapsed, listenPlaceholder, activityGlyph;
    Grid? transcriptFrame,progressTrack;
    Border? progressSegment;GradientStop? glowBand;
    TranslateTransform? progressMotion;
    StackPanel? activity,visitVault,confirmation;
    DockPanel? footer,elapsedRow;
    Button? vaultToggle,openNotes,showTranscript,cancelDiscard,confirmDiscard;
    WrapPanel? footerActions;
    bool vaultExpanded,showSavedText,glowing,working;
    Guid? discardId;
    ObsidianNotes.SavedNote? presentedSave;
    string? recordCaption;
    internal DictationVisualStage PresentationStage{get;private set;}=DictationVisualStage.Loading;
    internal event Action? SectionHeightChanged;
    internal event Action? OpenNotesRequested;
    internal bool ParallelPresentation=>parallel;
    internal bool DiscardConfirmationOpen=>discardId.HasValue;
    internal Button? ConfirmDiscardButton=>confirmDiscard;
    internal Button? CancelDiscardButton=>cancelDiscard;
    internal Button? OpenNotesButton=>openNotes;
    internal Button? ShowTranscriptButton=>showTranscript;
    internal TextBlock? ElapsedText=>elapsed;
    internal Grid? TranscriptFrame=>transcriptFrame;
    internal Grid? ProgressTrack=>progressTrack;

    static void Detach(FrameworkElement child)
    {
        if(child.Parent is Panel panel)panel.Children.Remove(child);
        else if(child.Parent is Border border)border.Child=null;
        else if(child.Parent is ContentControl host)host.Content=null;
    }

    static TextBlock VoiceLabel(string text,double size=11,Brush? color=null,bool semibold=false)
    {
        var label=ParallelStyle.Text(text,size,color??ParallelStyle.Ink,semibold);
        label.TextWrapping=TextWrapping.Wrap;label.TextTrimming=TextTrimming.None;
        return label;
    }

    static readonly ControlTemplate PrimaryVoiceAction=(ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
      <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
          xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
        <Border x:Name="Face" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="6" Padding="{TemplateBinding Padding}">
          <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Face" Property="Background" Value="#E2E2E5"/></Trigger>
          <Trigger Property="IsPressed" Value="True"><Setter TargetName="Face" Property="Background" Value="#D2D2D6"/></Trigger>
          <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Face" Property="BorderBrush" Value="#0A84FF"/></Trigger>
          <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Face" Property="Opacity" Value=".48"/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
      """);
    static void VoiceAction(Button button,string text, bool primary=false, bool danger=false)
    {
        button.Content=text;button.FontFamily=ParallelStyle.Font;button.FontSize=11.5;
        if(primary)button.Template=PrimaryVoiceAction;else button.ClearValue(Control.TemplateProperty);
        button.Width=double.NaN;button.Height=double.NaN;button.MinHeight=26;
        button.Padding=new(8,3,8,3);button.Margin=new(0,0,0,0);
        button.Background=primary?ParallelStyle.Ink:danger?WinNotch.Widgets.Oled.BrushFrom("#25171A"):ParallelStyle.Fill;
        button.Foreground=primary?Brushes.Black:danger?ParallelStyle.Danger:ParallelStyle.Ink;
        button.BorderBrush=primary?ParallelStyle.Ink:danger?WinNotch.Widgets.Oled.BrushFrom("#402328"):ParallelStyle.Hairline;
        button.BorderThickness=new(1);button.HorizontalContentAlignment=HorizontalAlignment.Center;button.VerticalContentAlignment=VerticalAlignment.Center;
        AutomationProperties.SetName(button,text);
    }

    void BuildParallel()
    {
        // Preserve the established named WPF controls and their actual event
        // handlers. Only their visual host/content changes in the Parallel path.
        foreach(var element in new FrameworkElement[]{Record,Mode,Status,Result,Glow,VaultCaption,VaultPath,Retry,Discard})Detach(element);
        ParallelStyle.ApplyHeader(Resources);
        var body=new StackPanel{Margin=new(0,0,0,4)};
        Content=body;

        var header=new DockPanel{Margin=new(0,0,0,8)};
        Mode.FontFamily=ParallelStyle.Font;Mode.FontSize=10.5;Mode.FontWeight=FontWeights.Normal;
        Mode.Foreground=ParallelStyle.Muted;Mode.TextWrapping=TextWrapping.NoWrap;Mode.VerticalAlignment=VerticalAlignment.Center;
        Mode.TextTrimming=TextTrimming.CharacterEllipsis;Mode.MaxWidth=124;Mode.Margin=new(8,0,0,0);
        DockPanel.SetDock(Mode,Dock.Right);header.Children.Add(Mode);
        parallelTitle=VoiceLabel("",15,ParallelStyle.Ink,true);header.Children.Add(parallelTitle);
        body.Children.Add(header);

        activity=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,Margin=new(0,13,0,5)};
        activityGlyph=new TextBlock{FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets"),FontSize=29,
            HorizontalAlignment=HorizontalAlignment.Center,Foreground=ParallelStyle.Ink};
        activity.Children.Add(activityGlyph);body.Children.Add(activity);

        transcriptFrame=new Grid{Height=108,ClipToBounds=true,Margin=new(0,0,0,1)};
        Glow.CornerRadius=new(8);Glow.Opacity=0;Glow.IsHitTestVisible=false;
        glowBand=new GradientStop(Color.FromRgb(231,130,148),.42);
        Glow.Background=new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromRgb(120,51,75),0),glowBand,new(Color.FromRgb(142,52,78),1)
        },new Point(0,0),new Point(1,1));
        Result.Background=ParallelStyle.Fill;Result.Foreground=ParallelStyle.Ink;Result.FontFamily=ParallelStyle.Font;
        Result.FontSize=12.5;Result.Padding=new(4,4,4,4);Result.Margin=new(2);
        Result.BorderThickness=new(1);Result.IsReadOnly=true;Result.AcceptsReturn=true;Result.TextWrapping=TextWrapping.Wrap;
        Result.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;Result.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
        transcriptFrame.Children.Add(Glow);transcriptFrame.Children.Add(Result);
        listenPlaceholder=VoiceLabel(Ui.Pick("Ожидаем первые слова…","Waiting for the first words…"),12.5,ParallelStyle.Muted);
        listenPlaceholder.Margin=new(12,11,10,0);listenPlaceholder.VerticalAlignment=VerticalAlignment.Top;
        listenPlaceholder.IsHitTestVisible=false;listenPlaceholder.Visibility=Visibility.Collapsed;
        transcriptFrame.Children.Add(listenPlaceholder);body.Children.Add(transcriptFrame);
        Result.TextChanged+=(_,_)=>UpdatePlaceholder();

        Status.FontFamily=ParallelStyle.Font;Status.FontSize=11;Status.FontWeight=FontWeights.Normal;
        Status.TextWrapping=TextWrapping.Wrap;Status.Margin=new(0,6,0,0);
        AutomationProperties.SetLiveSetting(Status,AutomationLiveSetting.Polite);
        body.Children.Add(Status);

        progressTrack=new Grid{Height=3,Margin=new(0,9,0,2),ClipToBounds=true};
        progressTrack.Children.Add(new Border{Background=ParallelStyle.Track,CornerRadius=new(1.5)});
        progressMotion=new TranslateTransform();
        progressSegment=new Border{Background=WinNotch.Widgets.Oled.BrushFrom("#0A84FF"),CornerRadius=new(1.5),Width=42,HorizontalAlignment=HorizontalAlignment.Left,RenderTransform=progressMotion};
        progressTrack.Children.Add(progressSegment);AutomationProperties.SetName(progressTrack,Ui.Pick("Выполняется","Working"));
        progressTrack.SizeChanged+=(_,e)=>{if(e.WidthChanged&&working)ApplyProgress(true,true);};body.Children.Add(progressTrack);

        visitVault=new StackPanel{Margin=new(0,8,0,0)};
        var vaultLine=new DockPanel();
        vaultToggle=new Button();VoiceAction(vaultToggle,Ui.Pick("Путь Obsidian","Obsidian path"));vaultToggle.Margin=new(6,0,0,0);
        DockPanel.SetDock(vaultToggle,Dock.Right);vaultLine.Children.Add(vaultToggle);
        VaultCaption.FontFamily=ParallelStyle.Font;VaultCaption.FontSize=11;VaultCaption.Foreground=ParallelStyle.Muted;
        VaultCaption.TextWrapping=TextWrapping.Wrap;VaultCaption.VerticalAlignment=VerticalAlignment.Center;VaultCaption.Margin=new(0,0,0,0);
        vaultLine.Children.Add(VaultCaption);visitVault.Children.Add(vaultLine);
        VaultPath.FontFamily=ParallelStyle.Font;VaultPath.FontSize=12;VaultPath.MinHeight=29;VaultPath.Margin=new(0,5,0,0);
        visitVault.Children.Add(VaultPath);body.Children.Add(visitVault);
        vaultToggle.Click+=(_,_)=>{vaultExpanded=!vaultExpanded;ApplyParallelPresentation();SectionHeightChanged?.Invoke();};

        footer=new DockPanel{Margin=new(0,10,0,0)};
        elapsedRow=new DockPanel{VerticalAlignment=VerticalAlignment.Center,LastChildFill=true};
        var dot=new System.Windows.Shapes.Ellipse{Width=6,Height=6,Fill=ParallelStyle.Danger,Margin=new(0,0,6,0),VerticalAlignment=VerticalAlignment.Center};
        DockPanel.SetDock(dot,Dock.Left);elapsedRow.Children.Add(dot);
        elapsed=VoiceLabel("00:00",11,ParallelStyle.Danger,true);elapsed.VerticalAlignment=VerticalAlignment.Center;elapsedRow.Children.Add(elapsed);
        DockPanel.SetDock(elapsedRow,Dock.Left);footer.Children.Add(elapsedRow);
        footerActions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center};
        VoiceAction(Discard,Ui.Pick("Удалить черновик","Discard draft"));VoiceAction(Retry,Ui.Pick("Повторить","Retry"),true);
        AutomationProperties.SetName(Retry,Ui.Pick("Повторить сохранение","Retry save"));
        Discard.Margin=new(0,0,6,3);Retry.Margin=new(0,0,0,3);
        openNotes=new Button();VoiceAction(openNotes,Ui.Pick("Открыть заметки","Open Notes"));openNotes.Margin=new(0,0,6,3);
        openNotes.Click+=(_,_)=>{if(PresentationStage==DictationVisualStage.Saved&&presentedSave is {InVault:false})OpenNotesRequested?.Invoke();};
        showTranscript=new Button();VoiceAction(showTranscript,Ui.Pick("Показать текст","Show text"));showTranscript.Margin=new(0,0,6,3);
        showTranscript.Click+=(_,_)=>{if(PresentationStage==DictationVisualStage.Saved){showSavedText=!showSavedText;ApplyParallelPresentation();SectionHeightChanged?.Invoke();}};
        footerActions.Children.Add(Discard);footerActions.Children.Add(Retry);footerActions.Children.Add(openNotes);footerActions.Children.Add(showTranscript);
        footerActions.Children.Add(Record);footer.Children.Add(footerActions);body.Children.Add(footer);

        confirmation=new StackPanel{Margin=new(0,8,0,0)};
        var prompt=VoiceLabel(Ui.Pick("Удалить несохранённый текст? Отменить это действие нельзя.","Discard the unsaved transcript? This cannot be undone."),11.5,ParallelStyle.Ink,true);
        confirmation.Children.Add(prompt);
        var confirmActions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,6,0,0)};
        cancelDiscard=new Button();VoiceAction(cancelDiscard,Ui.Pick("Отмена","Cancel"));cancelDiscard.Margin=new(0,0,6,0);
        confirmDiscard=new Button();VoiceAction(confirmDiscard,Ui.Pick("Удалить","Discard"),danger:true);
        confirmActions.Children.Add(cancelDiscard);confirmActions.Children.Add(confirmDiscard);confirmation.Children.Add(confirmActions);body.Children.Add(confirmation);
        cancelDiscard.Click+=(_,_)=>CancelParallelDiscard();
        confirmDiscard.Click+=(_,_)=>ConfirmParallelDiscard();
        confirmation.Visibility=Visibility.Collapsed;
        BuildCloseConfirmation(body);
        PreviewKeyDown+=(_,e)=>
        {
            if(e.Key!=Key.Escape)return;
            if(CloseConfirmationOpen){e.Handled=true;CancelCloseConfirmation();}
            else if(discardId.HasValue){e.Handled=true;CancelParallelDiscard();}
        };
        IsVisibleChanged+=(_,e)=>
        {
            if(e.NewValue is false){ApplyParallelGlow(false);ApplyProgress(false);}
            else ApplyParallelPresentation();
        };
    }

    internal void PresentStage(DictationVisualStage stage,ObsidianNotes.SavedNote? saved=null)
    {
        if(!parallel)return;
        bool changed=PresentationStage!=stage||presentedSave!=saved;
        if(changed)
        {
            PresentationStage=stage;presentedSave=saved;showSavedText=false;
            if(stage!=DictationVisualStage.FailedSave)discardId=null;
            if(stage is not (DictationVisualStage.Preparing or DictationVisualStage.Recording))AbandonCloseConfirmation();
        }
        ApplyParallelPresentation();
        if(changed)SectionHeightChanged?.Invoke();
    }

    internal void PresentElapsed(TimeSpan elapsedTime)
    {
        if(parallel&&elapsed!=null)elapsed.Text=elapsedTime.ToString(@"mm\:ss");
    }

    void UpdatePlaceholder()
    {
        if(listenPlaceholder!=null)listenPlaceholder.Visibility=PresentationStage==DictationVisualStage.Recording&&string.IsNullOrWhiteSpace(Result.Text)
            ?Visibility.Visible:Visibility.Collapsed;
    }

    // Same projection for each real recognizer revision and detached synthetic
    // fixtures; never append characters or simulate a typing animation.
    internal void PresentTranscript(string actualText)
    {
        double offset=Result.VerticalOffset;
        bool atEnd=offset>=Result.ExtentHeight-Result.ViewportHeight-2;
        Result.Text=actualText;
        if(atEnd)Result.ScrollToEnd();else Result.ScrollToVerticalOffset(offset);
    }

    void RecordFace(string label,bool stop)
    {
        if(recordCaption==label)return;
        recordCaption=label;VoiceAction(Record,label,primary:!stop,danger:stop);
        var face=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        face.Children.Add(new TextBlock{Text=stop?"\uE71A":"\uE720",FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize=12,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,6,0)});
        face.Children.Add(new TextBlock{Text=label,FontFamily=ParallelStyle.Font,FontSize=11.5,VerticalAlignment=VerticalAlignment.Center});
        Record.Content=face;Record.MinWidth=stop?60:104;Record.Padding=stop?new(5,2,5,2):new(8,3,8,3);Record.ToolTip=label;
        AutomationProperties.SetName(Record,stop?Ui.Pick("Остановить диктовку","Stop dictation"):label);
    }

    void ApplyParallelPresentation()
    {
        if(!parallel||parallelTitle==null||transcriptFrame==null||activity==null||activityGlyph==null||
            visitVault==null||footer==null||elapsedRow==null||vaultToggle==null||openNotes==null||showTranscript==null||confirmation==null)return;
        bool recording=PresentationStage==DictationVisualStage.Recording;
        bool preparing=PresentationStage is DictationVisualStage.Preparing or DictationVisualStage.Loading or DictationVisualStage.WaitingOther or DictationVisualStage.Cancelling;
        bool finalizing=PresentationStage==DictationVisualStage.Finishing;
        bool saved=PresentationStage==DictationVisualStage.Saved;
        bool failedSave=PresentationStage==DictationVisualStage.FailedSave;
        bool error=PresentationStage==DictationVisualStage.Error;
        bool readyToStart=PresentationStage is DictationVisualStage.Ready or DictationVisualStage.NoSpeech or DictationVisualStage.Error or DictationVisualStage.Saved;
        parallelTitle.Text=PresentationStage switch
        {
            DictationVisualStage.Loading=>Ui.Pick("Подготовка диктовки","Preparing dictation"),
            DictationVisualStage.Ready=>Ui.Pick("Голосовая заметка","Voice note"),
            DictationVisualStage.Preparing=>Ui.Pick("Подготовка локальной модели","Preparing local speech model"),
            DictationVisualStage.Recording=>Ui.Pick("Слушаю","Listening"),
            DictationVisualStage.WaitingOther=>Ui.Pick("Ожидаем предыдущую запись","Waiting for previous recording"),
            DictationVisualStage.Finishing=>Ui.Pick("Завершение и сохранение…","Finishing and saving…"),
            DictationVisualStage.Cancelling=>Ui.Pick("Отмена диктовки…","Cancelling dictation…"),
            DictationVisualStage.Cancelled=>Ui.Pick("Диктовка отменена","Dictation cancelled"),
            DictationVisualStage.Saved=>Ui.Pick("Готово","Saved"),
            DictationVisualStage.NoSpeech=>Ui.Pick("Речь не обнаружена","No speech detected"),
            DictationVisualStage.FailedSave=>Ui.Pick("Не удалось сохранить","Could not save"),
            _=>Ui.Pick("Ошибка диктовки","Dictation error")
        };
        Mode.Text=recording||readyToStart&&!saved?Ui.Pick("Авто · RU / EN / UK","Auto · RU / EN / UK"):Ui.Pick("Локальная модель","Local model");
        activity.Visibility=preparing||saved?Visibility.Visible:Visibility.Collapsed;
        activityGlyph.Text=saved?"\uE73E":"\uE720";
        activityGlyph.Foreground=saved?ParallelStyle.Positive:ParallelStyle.Ink;
        transcriptFrame.Visibility=recording||finalizing||failedSave||error&&Result.Text.Length>0||saved&&showSavedText?Visibility.Visible:Visibility.Collapsed;
        Status.Visibility=recording||PresentationStage==DictationVisualStage.NoSpeech||string.IsNullOrWhiteSpace(Status.Text)?Visibility.Collapsed:Visibility.Visible;
        Status.TextAlignment=preparing||saved?TextAlignment.Center:TextAlignment.Left;
        Status.Foreground=failedSave||error?ParallelStyle.Danger:saved&&presentedSave?.FellBack==true?ParallelStyle.Warning:saved?ParallelStyle.Positive:ParallelStyle.Muted;
        UpdatePlaceholder();
        ApplyParallelGlow(recording);
        ApplyProgress(preparing||finalizing);
        visitVault.Visibility=(readyToStart&&!saved||failedSave)&&!discardId.HasValue?Visibility.Visible:Visibility.Collapsed;
        VaultPath.Visibility=visitVault.Visibility==Visibility.Visible&&vaultExpanded?Visibility.Visible:Visibility.Collapsed;
        vaultToggle.Content=vaultExpanded?Ui.Pick("Скрыть путь","Hide path"):Ui.Pick("Путь Obsidian","Obsidian path");
        AutomationProperties.SetName(vaultToggle,vaultExpanded?Ui.Pick("Скрыть путь Obsidian","Hide Obsidian path"):Ui.Pick("Изменить путь Obsidian","Change Obsidian path"));
        vaultToggle.IsEnabled=VaultPath.IsEnabled&&!discardId.HasValue;
        elapsedRow.Visibility=recording?Visibility.Visible:Visibility.Collapsed;
        Record.Visibility=(recording||readyToStart)&&!discardId.HasValue?Visibility.Visible:Visibility.Collapsed;
        if(recording)RecordFace(Ui.Pick("Стоп","Stop"),true);
        else RecordFace(error?Ui.Pick("Новая попытка","Try again"):Ui.Pick("Начать запись","Start recording"),false);
        Retry.Visibility=Discard.Visibility=failedSave&&!discardId.HasValue?Visibility.Visible:Visibility.Collapsed;
        openNotes.Visibility=saved&&presentedSave is {InVault:false}&&OpenNotesRequested!=null?Visibility.Visible:Visibility.Collapsed;
        showTranscript.Visibility=saved&&!string.IsNullOrEmpty(Result.Text)?Visibility.Visible:Visibility.Collapsed;
        showTranscript.Content=showSavedText?Ui.Pick("Скрыть текст","Hide text"):Ui.Pick("Показать текст","Show text");
        AutomationProperties.SetName(showTranscript,showTranscript.Content.ToString());
        confirmation.Visibility=failedSave&&discardId.HasValue?Visibility.Visible:Visibility.Collapsed;
        footer.Visibility=recording||readyToStart||failedSave&&!discardId.HasValue?Visibility.Visible:Visibility.Collapsed;
        footerActions!.HorizontalAlignment=saved?HorizontalAlignment.Center:HorizontalAlignment.Right;
        RefreshCloseConfirmation();
    }

    void ApplyParallelGlow(bool activeGlow)
    {
        if(!parallel)return;
        if(glowing==activeGlow)return;
        glowing=activeGlow;Glow.BeginAnimation(OpacityProperty,null);
        Glow.Opacity=activeGlow ? .95 : 0;
        if(glowBand!=null){glowBand.BeginAnimation(GradientStop.OffsetProperty,null);glowBand.Offset=.42;}
        if(activeGlow&&IsLoaded&&IsVisible&&SystemParameters.ClientAreaAnimation)
        {
            Glow.BeginAnimation(OpacityProperty,new DoubleAnimation(.72,1,TimeSpan.FromMilliseconds(2100)){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever});
            glowBand?.BeginAnimation(GradientStop.OffsetProperty,new DoubleAnimation(.12,.88,TimeSpan.FromMilliseconds(1900)){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever});
        }
    }

    void ApplyProgress(bool visible,bool reflow=false)
    {
        if(progressTrack==null||progressSegment==null||progressMotion==null)return;
        progressTrack.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
        if(working==visible&&!reflow)return;
        working=visible;progressMotion.BeginAnimation(TranslateTransform.XProperty,null);progressMotion.X=visible?Math.Max(0,(progressTrack.ActualWidth-progressSegment.Width)/2):0;
        if(visible&&IsLoaded&&IsVisible&&SystemParameters.ClientAreaAnimation&&progressTrack.ActualWidth>50)
            progressMotion.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(0,Math.Max(0,progressTrack.ActualWidth-progressSegment.Width),TimeSpan.FromMilliseconds(1000)){AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever});
    }

    internal void BeginParallelDiscard(Guid id)
    {
        if(!parallel||busy||session.Current is not {State:DictationSession.Phase.Failed} snapshot||snapshot.Id!=id)return;
        discardId=id;ApplyParallelPresentation();SectionHeightChanged?.Invoke();cancelDiscard?.Focus();
    }
    void CancelParallelDiscard()
    {
        discardId=null;ApplyParallelPresentation();SectionHeightChanged?.Invoke();Discard.Focus();
    }
    internal void ConfirmParallelDiscard()
    {
        if(discardId is not Guid id)return;
        discardId=null;
        if(!session.Discard(id,true)){RefreshSession();return;}
        Result.Clear();Status.Text=Ui.Pick("Черновик удалён","Draft discarded");
        PresentStage(DictationVisualStage.Ready);RefreshSession();
    }

    void StopParallelVisualMotion()
    {
        if(!parallel)return;
        ApplyParallelGlow(false);ApplyProgress(false);
    }
}
