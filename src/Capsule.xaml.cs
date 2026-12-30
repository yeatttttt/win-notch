using System.Windows.Input;
using System.Windows.Controls;
using System.Linq;
using System.Windows.Media.Animation;
using System.Windows.Controls.Primitives;
using WinNotch.Animation;
using WinNotch.Windowing;
using WinNotch.Settings;

namespace WinNotch;

public partial class Capsule : Window
{
    readonly Spring width = new(104), height = new(30), radius = new(15), reveal = new(0), compact = new(0), attachment = new(0);
    readonly Stopwatch time = new();
    readonly DispatcherTimer toast = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer dwell = new() { Interval = TimeSpan.FromMilliseconds(240) };
    readonly DispatcherTimer leave = new() { Interval = TimeSpan.FromMilliseconds(250) };
    bool hovering, animating;
    bool preview;
    Rect previewOrigin = Rect.Empty;
    readonly OutsideClicks outside;
    CapsuleStyle style;
    internal CapsuleStyle CapsuleMode
    {
        get => style;
        set=>SetCapsuleMode(value,IsVisible&&SystemParameters.ClientAreaAnimation);
    }
    Widgets.ToolsPanel? tools;
    Grid? workspace;
    ContentControl? workspaceContent;
    Button? utilitiesTab, filesTab;
    Widgets.FileShelf? shelf;
    bool filesSelected, dragging, openedForDrop;
    readonly DispatcherTimer dragLeave = new() { Interval = TimeSpan.FromMilliseconds(140) };
    internal bool PlayerVisible => !PageOpen && !dragging && (!compactMode || compactTab == CompactTab.Player);
    internal bool FilesSelected => filesSelected;
    internal Widgets.ToolsPanel Tools => tools!;
    internal Widgets.FileShelf Shelf => shelf!;
    bool LiveVisible => strip.HasFlag(StripWidgets.Timer) && tools?.Active == true && (!toast.IsEnabled || CollapsedLayout.Adaptive(sectionPreferences));
    internal bool PageOpen => Page.Visibility == Visibility.Visible;
    internal bool HoverToOpen { get; set; }
    internal bool ShowingTools => PageOpen;
    internal event Action? SettingsRequested;
    internal event Action? ExplicitOnboardingEntry;
    internal bool OnboardingRouteSafe(FrameworkElement? expected)=>SectionFirstMode&&Expanded&&!preview&&!gameActive&&!sliding&&!dragging&&!DockDragging&&!recording&&
        !ProtectedPageBlocksImplicitClose&&CurrentWidget is not Widgets.AgendaPage{IsDialogOpen:true}&&
        (expected==null?!PageOpen:PageOpen&&ReferenceEquals(PageScroll.Content,expected));
    internal event Action? RecordRequested;
    static readonly TimeSpan SavedDuration=TimeSpan.FromSeconds(5);
    readonly DispatcherTimer savedTimeout = new() { Interval = SavedDuration };
    readonly DispatcherTimer recordingTick = new() { Interval=TimeSpan.FromMilliseconds(250) };
    readonly TimeProvider recordingClock;
    readonly Func<bool> recordingVisible;
    WinNotch.Integration.RecordingProgress? recordingProgress;
    long savedAt;
    string elapsedRecording="—:—";double recordingElapsedHeight;
    Action? revealClip;
    static readonly Brush LegacyRecordingStopFill=Widgets.Oled.BrushFrom("#59202C"), LegacySavedClipFill=Widgets.Oled.BrushFrom("#20242B");

    internal void RecordingSaved(Action reveal)
    {
        if (!recordingVisible() || recording) return;
        dwell.Stop();
        savedTimeout.Stop();
        revealClip = reveal;
        savedAt=recordingClock.GetTimestamp();
        SavedClipLabel.Text = Ui.Pick("Запись завершена","Recording complete");
        SavedClip.ToolTip = Ui.Pick("Показать видео в Проводнике","Show video in File Explorer");
        System.Windows.Automation.AutomationProperties.SetName(SavedClip,SavedClipLabel.Text + " · " + SavedClip.ToolTip);
        savedTimeout.Interval=SavedDuration;savedTimeout.Start();
        UpdateShape();
    }

    // Monotonic lifetime; hover never silently restarts the five seconds.
    internal bool ExpireSavedClip()
    {
        if(revealClip==null)return false;
        var remaining=SavedDuration-recordingClock.GetElapsedTime(savedAt);
        if(remaining>TimeSpan.Zero){savedTimeout.Interval=remaining;return false;}
        ClearSavedClip();UpdateShape();return true;
    }

    void ClearSavedClip()
    {
        savedTimeout.Stop();
        revealClip = null;
        SavedClip.Visibility = Visibility.Collapsed;
    }

    bool recording,recordingShortcut;
    internal void ShowRecording(bool active, bool shortcut,WinNotch.Integration.RecordingProgress? progress=null)
    {
        if (active) ClearSavedClip();
        recording = active;
        recordingProgress=active?progress:null;
        recordingShortcut=active&&shortcut;
        elapsedRecording=recordingProgress?.Text??"—:—";
        RecordingStop.ToolTip = Ui.Pick("Остановить запись", "Stop recording") + (shortcut ? " · Ctrl+Shift+F9" : "");
        if (tools != null)
        {
            if (active)
            {
                tools.ScreenRecord.Content = Ui.Pick("Стоп", "Stop")+" "+elapsedRecording;
                tools.ScreenRecord.ToolTip = RecordingStop.ToolTip;
                tools.ScreenRecord.Background = new SolidColorBrush(Color.FromRgb(103, 27, 44));
            }
            else
            {
                tools.ScreenRecord.SetResourceReference(ContentControl.ContentProperty, "Ui.VideoCapture");
                tools.ScreenRecord.SetResourceReference(ToolTipProperty, "Ui.CaptureHint");
                tools.ScreenRecord.ClearValue(Control.BackgroundProperty);
            }
            tools.ScreenRecord.Tag = active ? "\uE71A" : "\uE714";
            tools.RefreshPinnedRecording();
        }
        SyncRecordingClock();
        UpdateShape();
    }
    void SyncRecordingClock()
    {
        if(recording&&recordingVisible()){RefreshRecordingElapsed();recordingTick.Start();}
        else recordingTick.Stop();
    }
    internal void RefreshRecordingElapsed()
    {
        if(!recording)return;
        string elapsed=recordingProgress?.Text??"—:—";
        bool changed=elapsed!=elapsedRecording;
        elapsedRecording=elapsed;
        if(tools!=null)
        {
            string label=Ui.Pick("Стоп","Stop")+" "+elapsed;
            if(!Equals(tools.ScreenRecord.Content,label))tools.ScreenRecord.Content=label;
            if(!Equals(tools.ScreenRecord.Tag,"\uE71A"))tools.ScreenRecord.Tag="\uE71A";
            tools.ScreenRecord.ToolTip=RecordingStop.ToolTip;
            if(tools.ActivePinnedView is Core.PinnedRecordingView pinned)pinned.Refresh(elapsed);
        }
        if(changed)UpdateShape();
    }
    internal bool Playing { get; set; }
    internal bool SystemNotice => toast.IsEnabled && MiniIcon.Text != "\uE8D6";
    internal bool Expanded { get; private set; }
    internal bool OutsideHookActive => outside.Active;
    internal event Action? ModeChanged;
    internal Widgets.Player Player { get; } = new();

    readonly string? shelfStorage;

    public Capsule() : this(null) { }

    internal Capsule(string? shelfStorage, bool dismissOnOutsideClick = true, TimeProvider? recordingTimeProvider=null,Func<bool>? recordingVisibility=null)
    {
        recordingClock=recordingTimeProvider??TimeProvider.System;
        recordingVisible=recordingVisibility??(()=>IsVisible);
        this.shelfStorage = shelfStorage;
        agenda = new(shelfStorage == null ? null : System.IO.Path.Combine(shelfStorage, "calendar.json"));
        InitializeComponent();
        Player.SectionHeightChanged+=()=>{if(SectionFirstMode&&Expanded&&SelectedTab==CompactTab.Player)UpdateShape();};
        Player.SectionMetadataChanged+=()=>{if(SectionFirstMode&&SelectedTab==CompactTab.Player)UpdateCompactContext();};
        Caption.SizeChanged+=(_,e)=>{if(e.WidthChanged)QueueCollapsedResize();};
        MiniMeter.SizeChanged+=(_,e)=>{if(e.WidthChanged)QueueCollapsedResize();};
        Ui.Apply(Resources, false);
        GameHost.Content = gameStrip;gameStrip.LayoutChanged+=QueueCollapsedResize;
        Body.RenderTransform = new TransformGroup { Children = { edgeShift, placement } };
        outside = new(this, p => Body.Clip.FillContains(TranslatePoint(p, Body)),()=>HasPopup(Panel)||HasPopup(Page));
        if (dismissOnOutsideClick) outside.Outside += CloseFromOutside;

        AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(AnimateClick), true);
        PageScroll.ScrollChanged += (_,e) =>
        {
            if(ReferenceEquals(e.OriginalSource,PageScroll) && Math.Abs(e.ExtentHeightChange)>.5)
                RefitInlineTool();
        };
        PreviewMouseDown += (_,e) =>
        {
            if(CurrentWidget is Widgets.AgendaPage{IsDialogOpen:true} calendar&&!calendar.IsDialogSource(e.OriginalSource as DependencyObject)){e.Handled=true;return;}
            if(shelf?.DialogOpen==true && !shelf.IsConfirmationSource(e.OriginalSource as DependencyObject))
            { e.Handled=true;shelf.CancelDeletion(); }
            else if(transfer?.Clipboard.ClearDialogOpen==true&&!transfer.Clipboard.IsClearConfirmationSource(e.OriginalSource as DependencyObject))
            { e.Handled=true;transfer.Clipboard.CancelClear(); }
            // Do not swallow successful native input: WPF must still receive
            // the original mouse event for list selection/caret placement.
            if(!e.Handled&&e.ChangedButton==MouseButton.Left)ActivatePointerEditor(e.OriginalSource as DependencyObject);
        };
        PreviewKeyDown += (_, e) =>
        {
            if(CurrentWidget is Widgets.AgendaPage{IsDialogOpen:true} calendar)
            {if(e.Key==Key.Escape){e.Handled=true;calendar.TryCloseDialog();}else if(!calendar.IsDialogSource(e.OriginalSource as DependencyObject))e.Handled=true;return;}
            if(shelf?.DialogOpen==true)
            {
                if(e.Key==Key.Escape) { e.Handled=true;shelf.CancelDeletion(); }
                else if(!shelf.IsConfirmationSource(e.OriginalSource as DependencyObject))
                { e.Handled=true;if(e.Key==Key.Enter)shelf.CancelDeletion(); }
                return;
            }
            if(transfer?.Clipboard.ClearDialogOpen==true)
            {
                if(e.Key==Key.Escape){e.Handled=true;transfer.Clipboard.CancelClear();}
                else if(!transfer.Clipboard.IsClearConfirmationSource(e.OriginalSource as DependencyObject)){e.Handled=true;if(e.Key==Key.Enter)transfer.Clipboard.CancelClear();}
                return;
            }
            if(e.Key==Key.Escape&&ActiveUtilityView is Widgets.NoteBook{DeleteConfirmationOpen:true} noteBook)
            {e.Handled=true;noteBook.CancelDeleteConfirmation();return;}
            if(e.Key==Key.Escape&&ActiveDictationView is Voice.VoiceNote{CloseConfirmationOpen:true} activeDictation)
            {e.Handled=true;activeDictation.CancelCloseConfirmation();return;}
            if(e.Key==Key.Escape&&ActiveDictationView is Voice.VoiceNote{DiscardConfirmationOpen:true} dictation)
            {e.Handled=true;dictation.CancelDiscardButton?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));return;}
            if(e.Key==Key.Escape&&!PageOpen&&CurrentWidget is Widgets.TransferPage clipboardPage&&clipboardPage.Clipboard.TryCloseSearch()){e.Handled=true;return;}
            if(e.Key==Key.Escape&&!PageOpen&&CurrentWidget is Widgets.WeatherPage weatherPage&&weatherPage.TryCloseParallelDetailOrEdit()){e.Handled=true;return;}
            if (e.Key != Key.Escape || !PageOpen || HasPopup(Page)) return;
            e.Handled = true;
            BackTool();
        };
        RecordingStop.Click += (_,_) => { if (recording && !gameActive && !sliding) RecordRequested?.Invoke(); };
        SavedClip.Click += (_,_) =>
        {
            if(ExpireSavedClip())return;
            var reveal = revealClip;
            ClearSavedClip();
            UpdateShape();
            reveal?.Invoke();
        };
        savedTimeout.Tick += (_,_) => ExpireSavedClip();
        recordingTick.Tick += (_,_) => RefreshRecordingElapsed();
        IsVisibleChanged += (_,_)=>SyncRecordingClock();
        Closed+=(_,_)=>{recordingTick.Stop();ClearSavedClip();};
        RecordingStop.MouseEnter += (_,_) => dwell.Stop();
        dragLeave.Tick += (_,_) => { dragLeave.Stop(); EndFileDrag(false); };
        SourceInitialized += (_,_) => { Host.Configure(this); ConfigureClipboard(); SyncInput(); };
        Deactivated+=(_,_)=>{ReleaseAllKeyboardInput();transfer?.Clipboard.ResetSearchOnDeactivation();};
        toast.Tick += (_,_) => { toast.Stop(); UpdateShape(); };
        dwell.Tick += (_,_) =>
        {
            dwell.Stop();
            if (DockAnimating || dockStart != null || gameActive || sliding || !HoverToOpen || !hovering || Expanded || revealClip != null || RecordingStop.IsMouseOver || HoverAfterDrop()) return;
            if (!IsVisible || PresentationSource.FromVisual(Body) == null) return;
            previewOrigin = Rect.Empty;
            if (Side)
            {
                var bounds = Body.Clip.Bounds;
                previewOrigin = new Rect(Body.PointToScreen(bounds.TopLeft), Body.PointToScreen(bounds.BottomRight));
                previewOrigin.Inflate(3, 3);
            }
            EnsureWorkspace();
            if (!IsVisible || dockStart != null || Expanded) return;
            preview = Expanded = true;
            OpenStartupSection();
            UpdateShape();
        };
        leave.Tick += (_,_) =>
        {
            leave.Stop();
            if (hovering || !preview || dockStart != null) return;
            if (shelf?.DialogOpen==true || transfer?.Clipboard.ClearDialogOpen==true || CurrentWidget is Widgets.AgendaPage{IsDialogOpen:true} || HasPopup(Panel) || !previewOrigin.IsEmpty && Host.PointerInside(previewOrigin)) leave.Start();
            else Toggle();
        };
        IsVisibleChanged += (_,_) =>
        {
            if (IsVisible)
            {
                BeginFirstAppearance(SectionFirstMode&&SystemParameters.ClientAreaAnimation);
                SyncInput();UpdateShape();return;
            }
            ReleaseAllKeyboardInput();transfer?.Clipboard.RetireSearchSurface();
            EndFirstAppearance();
            if (Body.IsMouseCaptured) Body.ReleaseMouseCapture();
            dragLeave.Stop();
            EndFileDrag(false);
            dwell.Stop();
            leave.Stop();
            toast.Stop();
            ClearSavedClip();
            hovering = false;
            outside.Stop();
            if (preview) preview = Expanded = false;
            data.SetGameOverlayDemand(0);
            gameStrip.Run(0);
            StopDockMotion();
            RestorePageHost();
            EndFrames();
        };
        Closed += (_,_) => { EndFirstAppearance();ReleaseAllKeyboardInput();EndDock(); StopDockMotion(); EndFrames(); StopFeeds(); dragLeave.Stop(); gameStrip.Dispose(); devices?.Dispose(); inbox.Dispose(); outside.Dispose(); (PageScroll.Content as IDisposable)?.Dispose(); tools?.Dispose(); };
    }

    private void Enter(object sender, MouseEventArgs e)
    {
        if (gameActive || sliding) return;
        hovering = true;
        leave.Stop();
        if (HoverToOpen && !DockAnimating && !Expanded && dockStart == null) dwell.Start();
        UpdateShape();
    }

    private void Leave(object sender, MouseEventArgs e)
    {
        hovering = false;
        dwell.Stop();
        if (preview && dockStart == null) leave.Start();
        UpdateShape();
    }

    private void Pressed(object sender, MouseButtonEventArgs e)
    {
        if (gameActive || sliding || PageOpen || dragging || shelf?.DialogOpen==true || transfer?.Clipboard.ClearDialogOpen==true || CurrentWidget is Widgets.AgendaPage{IsDialogOpen:true}) return;
        if(PlanKeyboardPointer(e.OriginalSource as DependencyObject)?.Focus is Widgets.ParallelImageReader)return;
        for (var node = e.OriginalSource as DependencyObject; node != null && node != Body; node = InputTree.Parent(node))
            if (node is ButtonBase or RangeBase or ListBoxItem or TextBox or ScrollBar) return;
        BeginDock(e);
    }

    void ClickBody()
    {
        if (timerPressed)
        {
            Toggle();
            ShowWorkspaceTab(false);
            return;
        }
        if (preview) { preview = false; leave.Stop(); SyncInput(); }
        else Toggle();
        if(Expanded){FocusPinnedKeyboardSurface();if(!PageOpen)ExplicitOnboardingEntry?.Invoke();}
    }

    internal void Toggle()=>ToggleCore(null);
    internal void OpenCollapsedSection(CompactTab tab)=>ToggleCore(tab);
    void ToggleCore(CompactTab? explicitTab)
    {
        if(Expanded&&(ConnectChoosingPath||CurrentWidget is Widgets.AgendaPage{IsDialogOpen:true}||PageScroll.Content is Options{BlocksNavigation:true}))return;
        if(Expanded&&!AllowDictationNavigation(()=>ToggleCore(explicitTab)))return;
        if(Expanded)ReleaseAllKeyboardInput(restorePrevious:true);
        if (Expanded && PageOpen) ClosePage();
        if (Expanded){shelf?.CancelDeletion();transfer?.Clipboard.CancelClear();transfer?.Clipboard.RetireSearchSurface();tools?.SuspendPinnedView();if(CurrentWidget is Widgets.WeatherPage weatherPage)weatherPage.TryCloseParallelDetailOrEdit();}
        toast.Stop();
        dwell.Stop();
        leave.Stop();
        preview = false;
        Expanded = !Expanded;
        if (Expanded)
        {
            EnsureWorkspace();
            if(SectionFirstMode)
            {
                if(explicitTab is CompactTab tab)Navigate(tab); else OpenStartupSection();
            }
        }
        SyncInput();
        UpdateShape();
    }

    bool inlineTool, closingTool, inlineFitQueued;
    FrameworkElement? inlineOwner;
    bool InlineSony=>inlineTool&&PageScroll.Content is Widgets.SonyPage{ParallelPresentation:true};
    bool InlineSettings=>inlineTool&&PageScroll.Content is Options{ParallelPresentation:true};
    bool InlineNotes=>inlineTool&&PageScroll.Content is Widgets.NoteBook{ParallelPresentation:true};
    bool InlineMonitor=>inlineTool&&PageScroll.Content is Widgets.ParallelMonitorLayout;
    bool InlineGuide=>inlineTool&&PageScroll.Content is Widgets.ParallelOnboardingPage;
    bool InlineSectionDetail=>InlineSony||InlineSettings||InlineNotes||InlineMonitor||InlineGuide;
    bool ParallelUtility(object? content)=>sectionFirst&&content is Widgets.ParallelQrPage or Widgets.ParallelImageReader or Widgets.PickerPreview or Widgets.SonyPage{ParallelPresentation:true} or Options{ParallelPresentation:true} or Voice.VoiceNote{ParallelPresentation:true} or Widgets.NoteBook{ParallelPresentation:true} or Widgets.ParallelCleanLinkPage or Widgets.ParallelMonitorLayout or Widgets.RecordingSetup{ParallelPresentation:true} or Widgets.ToolsPanel.TimerDetail or Widgets.ParallelOnboardingPage or Widgets.ParallelConnectReceivePage;
    bool SizeInlineUtility(object? content) =>
        content is Widgets.NoteBook or Widgets.Toolbox.QrContent or Voice.VoiceNote || ParallelUtility(content);
    Style? oldPageButtonStyle;

    void RefitInlineTool()
    {
        if(!inlineTool || !SizeInlineUtility(PageScroll.Content) || inlineFitQueued) return;
        inlineFitQueued=true;
        Dispatcher.BeginInvoke(() =>
        {
            inlineFitQueued=false;
            if(Expanded && PageOpen && inlineTool && SizeInlineUtility(PageScroll.Content)) UpdateShape();
        },DispatcherPriority.Loaded);
    }
    Point toolOrigin;
    internal void OpenPage(string title, FrameworkElement content) => OpenContent(title, content, false);
    internal void OpenPage(string title, FrameworkElement content,Func<bool>? keyboardAdmission) => OpenContent(title, content, false,keyboardAdmission);
    internal void OpenTool(string title, FrameworkElement content) => OpenContent(title, content, true);

    internal void OpenRecordingSetup(Widgets.RecordingSetup setup)
    {
        if(gameActive||sliding||CurrentWidget is Widgets.AgendaPage{IsDialogOpen:true}||PageScroll.Content is Options{BlocksNavigation:true}){setup.Dispose();return;}
        if(!AllowDictationNavigation(()=>OpenRecordingSetup(setup),setup.Dispose))return;
        if(setup.ParallelPresentation&&SectionFirstMode)
        {
            if(!Expanded)OpenCollapsedSection(CompactTab.Tools);else ShowCompactTab(CompactTab.Tools,false,explicitRoute:true);
            if(!Expanded||compactTab!=CompactTab.Tools){setup.Dispose();return;}
        }
        OpenTool(Ui.Pick("Запись экрана","Screen recording"),setup);
    }

    void OpenContent(string title, FrameworkElement content, bool utility,Func<bool>? keyboardAdmission=null)
    {
        if(ReferenceEquals(PageScroll.Content,content)&&PageOpen)return;
        void Abandon(){if(content is IDisposable disposable)disposable.Dispose();}
        if (gameActive || sliding || CurrentWidget is Widgets.AgendaPage{IsDialogOpen:true} || PageScroll.Content is Options{BlocksNavigation:true}) {Abandon();return;}
        if(!AllowDictationNavigation(()=>OpenContent(title,content,utility,keyboardAdmission),Abandon))return;
        using var keyboardTransfer=BeginKeyboardRouteTransfer();
        if (PageOpen) ClosePage();
        if (!Expanded) Toggle();
        tools?.SuspendPinnedView();
        if(CurrentWidget is Widgets.TransferPage clipboardPage)clipboardPage.Clipboard.ResetSearchOnDeactivation();
        if(CurrentWidget is Widgets.WeatherPage weatherPage)weatherPage.TryCloseParallelDetailOrEdit();
        preview = false;
        leave.Stop();
        SyncInput();
#pragma warning disable WPF0001
        if (ThemeMode != ThemeMode.Dark) ThemeMode = ThemeMode.Dark;
#pragma warning restore WPF0001
        bool sonyDetail=sectionFirst&&content is Widgets.SonyPage{ParallelPresentation:true}&&compactTab is CompactTab.Mixer or CompactTab.Devices;
        bool parallelSettings=sectionFirst&&content is Options{ParallelPresentation:true};
        bool parallelNotes=sectionFirst&&content is Widgets.NoteBook{ParallelPresentation:true};
        bool parallelMonitor=sectionFirst&&content is Widgets.ParallelMonitorLayout&&compactTab==CompactTab.Brightness;
        bool parallelRecording=sectionFirst&&content is Widgets.RecordingSetup{ParallelPresentation:true}&&compactTab==CompactTab.Tools;
        bool parallelGuide=sectionFirst&&content is Widgets.ParallelOnboardingPage;
        bool parallelConnect=sectionFirst&&content is Widgets.ParallelConnectReceivePage&&compactTab==CompactTab.Files;
        if(parallelNotes&&content is Widgets.NoteBook note){note.AttachBack(ClosePage);note.SectionHeightChanged+=RefitInlineTool;}
        inlineTool = compactMode && compactContent!=null && (utility && compactTab==CompactTab.Tools||sonyDetail||parallelSettings||parallelMonitor||parallelGuide||parallelConnect);
        if(parallelGuide&&content is Widgets.ParallelOnboardingPage guide)guide.SectionHeightChanged+=RefitInlineTool;
        if(parallelConnect&&content is Widgets.ParallelConnectReceivePage connect)connect.SectionHeightChanged+=()=>{if(ReferenceEquals(PageScroll.Content,connect)){RefitInlineTool();QueueDeferredDictationTransitions();}};
        if(parallelSettings&&content is Options draft){draft.SectionHeightChanged+=RefitInlineTool;draft.DraftChanged+=QueueDeferredDictationTransitions;}
        if(parallelMonitor&&content is Widgets.ParallelMonitorLayout monitor)
        {
            monitor.AttachBack(ClosePage);
            monitor.SectionHeightChanged+=()=>{if(ReferenceEquals(PageScroll.Content,monitor)){RefitInlineTool();QueueDeferredDictationTransitions();}};
        }
        if(parallelRecording&&content is Widgets.RecordingSetup recordingSetup){recordingSetup.AttachBack(ClosePage);recordingSetup.SectionHeightChanged+=RefitInlineTool;}
        if(sectionFirst&&content is Voice.VoiceNote{ParallelPresentation:true} voice)voice.SectionHeightChanged+=()=>{RefitInlineTool();QueueDeferredDictationTransitions();};
        if (inlineTool)
        {
            var host = compactContent!;
            var p = Mouse.GetPosition(host);
            if (host.ActualWidth <= 0 || !host.IsMouseOver) p = new(host.ActualWidth / 2,host.ActualHeight / 2);
            toolOrigin = new(Math.Clamp(p.X / Math.Max(1,host.ActualWidth), .12,.88), Math.Clamp(p.Y / Math.Max(1,host.ActualHeight), .12,.88));
            Body.Children.Remove(Page);
            Page.Margin = new(0);
            Page.Width = double.NaN;
            Page.Height = double.NaN;
            Page.VerticalAlignment = VerticalAlignment.Stretch;
            Page.HorizontalAlignment = HorizontalAlignment.Stretch;
            inlineOwner=(FrameworkElement)host.Child;host.Child = null;
            var layer = new Grid { ClipToBounds = true };
            if(ParallelUtility(content))inlineOwner.Visibility=Visibility.Hidden;
            layer.Children.Add(inlineOwner);
            layer.Children.Add(Page);
            host.Child = layer;
        }
        if(content is Widgets.SonyPage&&!inlineTool)SizeSonyPage();
        PageTitle.Text = title;
        bool settingsPage=content is Options;
        bool parallelTool=inlineTool&&ParallelUtility(content);
        SetNativeUtilityPageStyle(parallelTool);
        Page.Children.OfType<DockPanel>().Single().Visibility=sonyDetail||parallelSettings||parallelNotes||parallelMonitor||parallelRecording||parallelGuide?Visibility.Collapsed:Visibility.Visible;
        Page.Children.OfType<Border>().Single().Visibility=sonyDetail||parallelSettings||parallelNotes||parallelMonitor||parallelRecording||parallelGuide?Visibility.Collapsed:Visibility.Visible;
        Page.RowDefinitions[0].Height=new(sonyDetail||parallelSettings||parallelNotes||parallelMonitor||parallelRecording||parallelGuide?0:parallelTool?36:settingsPage?44:54);
        PageScroll.Margin=parallelTool?new Thickness(0,0,0,8):settingsPage?new Thickness(8,0,8,7):new Thickness(14,0,14,17);
        PageScroll.VerticalScrollBarVisibility = content is Options or Widgets.SonyPage or Widgets.ParallelMonitorLayout or Widgets.ParallelOnboardingPage ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        PageScroll.Content = content;
        PageScroll.ScrollToTop();
        if(parallelTool){Page.BeginAnimation(UIElement.OpacityProperty,null);Page.Opacity=1;Page.RenderTransform=Transform.Identity;}
        else if (inlineTool) ZoomTool(false); else Transition(Page, 28);
        Page.Visibility = Visibility.Visible;
        if(parallelSettings)RefreshCompactNavigation();
        Panel.Visibility = inlineTool ? Visibility.Visible : Visibility.Hidden;
        bool keyboard=(keyboardAdmission?.Invoke()??true)&&RequestKeyboardInput(content);
        UpdateShape();
        long ticket=KeyboardInputRevision;
        if(keyboard)Dispatcher.BeginInvoke(() =>
        {
            if(PageScroll.Content!=content||HasPopup(Page)||!OwnsKeyboardInput(content,ticket))return;
            var editor=content is Options?null:FindEditor(content);
            if(content is Widgets.ParallelOnboardingPage guide)FocusKeyboardTarget(content,guide.SkipButton);
            else if(editor!=null)FocusKeyboardTarget(content,editor);
            else{content.Focusable=true;FocusKeyboardTarget(content,content);}
        },DispatcherPriority.Input);
    }


    void SetNativeUtilityPageStyle(bool enabled)
    {
        if(oldPageButtonStyle==null&&Page.Resources.Contains(typeof(Button)))oldPageButtonStyle=Page.Resources[typeof(Button)] as Style;
        if(enabled)Page.Resources.Remove(typeof(Button));else if(oldPageButtonStyle!=null)Page.Resources[typeof(Button)]=oldPageButtonStyle;
        var header=Page.Children.OfType<DockPanel>().Single();
        var rule=Page.Children.OfType<Border>().Single();
        var back=header.Children.OfType<Button>().Single();
        header.Margin=enabled?new(0,0,0,6):new(16,8,16,8);rule.Margin=enabled?new(0,0,0,4):new(14,0,14,4);
        back.IsEnabled=true;back.Width=enabled?24:36;back.Height=enabled?24:double.NaN;back.Focusable=enabled;
        if(enabled)back.SetResourceReference(FrameworkElement.StyleProperty,"LinearNav");else back.ClearValue(FrameworkElement.StyleProperty);
        PageTitle.FontSize=enabled?15:17;PageTitle.Margin=enabled?new(7,0,0,0):new(10,0,10,0);
        if(enabled)PageTitle.FontFamily=Widgets.Parallel.Font;else PageTitle.ClearValue(TextBlock.FontFamilyProperty);
    }

    internal static Size SonyPageSize(double availableWidth,double availableHeight) =>
        new(Math.Min(850,Math.Max(280,availableWidth-64)),Math.Min(710,Math.Max(220,availableHeight-64)));

    void SizeSonyPage()
    {
        var dpi=VisualTreeHelper.GetDpi(this);
        var size=dockScreen is { } display
            ? SonyPageSize(display.WorkArea.Width/dpi.DpiScaleX,display.WorkArea.Height/dpi.DpiScaleY)
            : SonyPageSize(1920,1080);
        Page.Width=size.Width;Page.Height=size.Height;
        Body.Height=Math.Max(376,size.Height+52);
        ResizePageHost();
    }
    void ResizePageHost()
    {
        double newHeight=Side||DockAnimating&&initialAngle!=0?Math.Max(952,Body.Height):Body.Height;
        if(Height==newHeight)return;
        Height=newHeight;
        if(dockScreen is { } screen&&IsSourceInitialized())Host.Place(this,screen,Position.Edge);
        AlignDock();
    }
    void RestorePageHost()
    {
        if(PageScroll.Content is Widgets.SonyPage||Body.Height<=376)return;
        double wanted = Math.Max(376,Expanded && compactMode && (!PageOpen||inlineTool) ? height.Target + 4 : 376);
        if (Body.Height != wanted) { Body.Height = wanted; ResizePageHost(); }
    }

    static System.Windows.Controls.TextBox? FindEditor(DependencyObject root)
    {
        if (root is System.Windows.Controls.TextBox box && !box.IsReadOnly) return box;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindEditor(VisualTreeHelper.GetChild(root, i)) is { } child) return child;
        return null;
    }

    void PageBack(object sender, RoutedEventArgs e) => BackTool();
    void BackTool()
    {
        if (inlineTool && !ParallelUtility(PageScroll.Content) && SystemParameters.ClientAreaAnimation) { if (!closingTool) ZoomTool(true); }
        else ClosePage();
    }

    void ZoomTool(bool reverse)
    {
        closingTool = reverse;
        Page.RenderTransformOrigin = toolOrigin;
        var scale = new ScaleTransform();
        Page.RenderTransform = scale;
        if (!SystemParameters.ClientAreaAnimation) return;
        var duration = TimeSpan.FromMilliseconds(reverse ? 165 : 225);
        DoubleAnimation Zoom(double min) => new(reverse ? 1 : min, reverse ? min : 1, duration)
            { EasingFunction = new CubicEase { EasingMode = reverse ? EasingMode.EaseIn : EasingMode.EaseOut } };
        var x = Zoom(.21);
        if (reverse) x.Completed += (_,_) => { if (Page.RenderTransform == scale) ClosePage(); };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, x);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Zoom(.18));
        Page.BeginAnimation(OpacityProperty, Zoom(.06));
    }

    internal void ClosePage()
    {
        if (!PageOpen || ConnectChoosingPath || PageScroll.Content is Options{BlocksNavigation:true}) return;
        if(!AllowDictationNavigation(ClosePage))return;
        if (PageScroll.Content is IDisposable disposable) disposable.Dispose();
        if(PageScroll.Content is Widgets.ParallelConnectReceivePage connect)RetainConnectClose(connect.CloseCompletion);
        bool wide=PageScroll.Content is Widgets.SonyPage;
        bool settings=InlineSettings;
        PageScroll.Content = null;
        if(wide){Page.Width=408;Page.Height=324;if(!IsVisible)RestorePageHost();}
        bool inline = inlineTool;
        if (inline)
        {
            inlineTool = closingTool = false;
            ((Grid)Page.Parent).Children.Clear();
            if(inlineOwner!=null)inlineOwner.Visibility=Visibility.Visible;
            compactContent!.Child = inlineOwner??tools;inlineOwner=null;
            Page.Width = 408;
            Page.Height = 324;
            Page.Margin = new(0,8,0,0);
            Page.HorizontalAlignment = HorizontalAlignment.Center;
            Page.VerticalAlignment = VerticalAlignment.Top;
            Page.RenderTransformOrigin = new(0,0);
            Page.RenderTransform = Transform.Identity;
            Page.BeginAnimation(OpacityProperty,null);
            Body.Children.Add(Page);
        }
        Page.Visibility = Visibility.Collapsed;
        if(settings)RefreshCompactNavigation();
        QueueDeferredDictationTransitions();
        Panel.Visibility = Visibility.Visible;
        if(CurrentWidget is Widgets.TransferPage clipboardPage)clipboardPage.RestoreSearchAfterPage();
        if (!inline) Transition(workspace!, -18);
        ReleaseAllKeyboardInput(restorePrevious:true);
        UpdateShape();
    }

    static void AnimateClick(object sender, RoutedEventArgs e)
    {
        if (!SystemParameters.ClientAreaAnimation || e.OriginalSource is not Button { IsVisible: true } button) return;
        // Parallel navigation has a fixed visible hit target, not a scale pulse.
        if(sender is Capsule { SectionFirstMode:true })return;
        var scale = new ScaleTransform();
        button.RenderTransformOrigin = new Point(.5, .5);
        button.RenderTransform = scale;
        var pulse = new DoubleAnimation(.91, 1, TimeSpan.FromMilliseconds(190))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
    }

    internal static void Transition(FrameworkElement view, double offset)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var slide = new TranslateTransform();
        view.RenderTransform = slide;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(offset, 0, TimeSpan.FromMilliseconds(245))
            { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        view.BeginAnimation(OpacityProperty, new DoubleAnimation(.12, 1, TimeSpan.FromMilliseconds(185))
            { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }

    void Countdown()
    {
        var t = tools!;
        LiveTime.Text = t.TimeLabel.Text;
        LiveIcon.Text = t.Running ? "\uE916" : "\uE769";
        Ring.StrokeDashArray = new DoubleCollection { Math.PI * 7 * t.Fraction, 24 };
        if (Side && readings != null)
        {
            double previous = readings.SideLength;
            readings.ArrangeColumn(Playing, LiveVisible, LiveTime.Text, MiniCover, CollapsedCodec,Caption.Text,LiveIcon.Text);
            if (previous != readings.SideLength) UpdateShape();
        }
        else if (LiveVisible != (Live.Visibility == Visibility.Visible)) UpdateShape();
    }

    internal void CloseFromOutside()
    {
        if(CurrentWidget is Widgets.AgendaPage{IsDialogOpen:true} calendar){calendar.TryCloseDialog();return;}
        if(!PageOpen&&CurrentWidget is Widgets.WeatherPage weatherPage&&weatherPage.TryCloseParallelDetailOrEdit())return;
        if(shelf?.DialogOpen==true){shelf.CancelDeletion();return;}
        if(transfer?.Clipboard.ClearDialogOpen==true){transfer.Clipboard.CancelClear();return;}
        if(ActiveUtilityView is Widgets.NoteBook{DeleteConfirmationOpen:true} noteBook){noteBook.CancelDeleteConfirmation();return;}
        if(ActiveDictationView is Voice.VoiceNote{CloseConfirmationOpen:true} activeDictation){activeDictation.CancelCloseConfirmation();return;}
        if(ActiveDictationView is Voice.VoiceNote{DiscardConfirmationOpen:true} dictation){dictation.CancelDiscardButton?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));return;}
        if (PageOpen&&PageScroll.Content is Widgets.ImageReader or Widgets.ParallelImageReader or Widgets.PickerPreview ||
            ActiveUtilityView is Widgets.ParallelImageReader{IsBusy:true} or Widgets.PickerPreview{State:Widgets.PickerPreview.Stage.Picking} or Widgets.ParallelQrPage{IsBusy:true} || HasPopup(Panel)) return;
        if (Expanded && dockStart == null && !dragging && !preview && !HasPopup(Page)) Toggle();
    }

    static bool HasPopup(DependencyObject root)
    {
        if (root is FrameworkElement { ContextMenu.IsOpen: true } or System.Windows.Controls.ComboBox { IsDropDownOpen: true } or System.Windows.Controls.Primitives.Popup { IsOpen: true }) return true;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (HasPopup(VisualTreeHelper.GetChild(root, i))) return true;
        return false;
    }

    internal void EnsureWorkspace()
    {
        if (workspace != null) return;
        if (tools == null)
        {
            tools = new() { Sony = Sony, OpenSony = OpenSony, PinnedRecordingFactory = pinnedRecordingFactory };
            tools.CountdownChanged += Countdown;
            tools.SectionHeightChanged+=QueueToolsRefit;
            tools.PinnedViewChanged+=()=>{PruneKeyboardInput();QueueToolsRefit();QueueDeferredDictationTransitions();};
            tools.KeyboardPinSelecting=BeginExplicitPinKeyboard;
            tools.KeyboardPinCompleted=ticket=>FocusPinnedKeyboardSurface(ticket);
            tools.Settings += () => SettingsRequested?.Invoke();
            tools.Snipping += Toggle;
            tools.SnippingAdmission=resume=>!gameActive&&!sliding&&PageScroll.Content is not Options{BlocksNavigation:true}&&AllowDictationNavigation(resume);
            tools.ScreenRecord.Click += (_,_) => RecordRequested?.Invoke();
            tools.Opened += OpenTool;
            tools.Picked += value => Notify(value, "\uE790");
            tools.Finished += () => Notify(Ui.Pick("Таймер завершён", "Timer finished"), "\uE823", true);
        }
        ConfigureToolsSection();
        calendar ??= new Widgets.MonthWidget();

#pragma warning disable WPF0001
        ThemeMode = ThemeMode.Dark;
#pragma warning restore WPF0001
        workspace = new Grid { Width = 914, Height = 264, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top, Margin = new(0,17,0,0) };
        if (compactMode) { BuildCompact(); return; }
        workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(212) });
        workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(350) });
        workspace.ColumnDefinitions.Add(new ColumnDefinition());

        Card(0, calendar);
        Player.Width = 416;
        playerHost = new Viewbox { Child = Player, Width = 350, StretchDirection = StretchDirection.DownOnly };
        Card(1, playerHost);

        var work = new DockPanel();
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(14,0,0,6) };
        DockPanel.SetDock(tabs, Dock.Top);
        utilitiesTab = Tab(Ui.Pick("Утилиты", "Tools"), false);
        filesTab = Tab(Ui.Pick("Файлы", "Files"), true);
        tabs.Children.Add(Shortcut(Ui.Pick("Микшер", "Mixer"), Ui.Pick("Микшер", "Mixer"), () => OpenPage(Ui.Pick("Микшер", "Mixer"), new Widgets.SoundAndDisplay { Height = 245 })));
        tabs.Children.Add(Shortcut(Ui.Pick("События", "Alerts"), Ui.Pick("События", "Alerts"), () => OpenPage(Ui.Pick("События", "Alerts"), new Widgets.InboxPage(inbox))));
        work.Children.Add(tabs);
        workspaceContent = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        work.Children.Add(workspaceContent);
        Card(2, work);
        Panel.Children.Add(workspace);
        ShowWorkspaceTab(filesSelected);

        Button Shortcut(string caption, string label, Action action)
        {
            var button = new Button { Content = caption,
                Background = Brushes.Transparent, BorderThickness = new(0), Padding = new(8,7,8,7),
                ToolTip = label, Margin = new(3,0,0,0), Focusable = false };
            System.Windows.Automation.AutomationProperties.SetName(button, label);
            button.Click += (_,_) => action();
            return button;
        }

        Button Tab(string label, bool files)
        {
            var tab = new Button { Content = label, Padding = new(9,6,9,6), Margin = new(0,0,5,0), Focusable = false, Style = (Style)FindResource("Action") };
            tab.Click += (_,_) => { ShowWorkspaceTab(files); if (files) shelf?.Activate(); };
            tabs.Children.Add(tab);
            return tab;
        }

        void Card(int column, FrameworkElement content)
        {
            var card = new Border { Child = content, BorderBrush = Widgets.Oled.BrushFrom("#252528"),
                BorderThickness = new Thickness(column == 0 ? 0 : 1,0,0,0), Margin = new(0,8,0,8) };
            Grid.SetColumn(card, column);
            workspace.Children.Add(card);
        }
    }

    internal void ShowWorkspaceTab(bool files)
    {
        EnsureWorkspace();
        if (compactMode) { ShowCompactTab(files ? CompactTab.Files : CompactTab.Tools); return; }
        bool changed = filesSelected != files;
        filesSelected = files;
        workspaceContent!.Content = files
            ? shelf ??= new Widgets.FileShelf(shelfStorage)
            : tools;
        if (changed) Transition(workspaceContent, files ? 18 : -18);
        var active = files ? filesTab! : utilitiesTab!;
        var inactive = files ? utilitiesTab! : filesTab!;
        inactive.Background = Brushes.Transparent;
        inactive.Foreground = Brushes.Silver;
        active.Background = Widgets.Oled.BrushFrom("#242427");
        active.Foreground = Brushes.White;
    }

    void DragFiles(object sender, DragEventArgs e)
    {
        if (PageScroll.Content is Widgets.ImageReader || shelf?.Exporting == true || ProtectedPageBlocksImplicitClose) return;
        if (gameActive || sliding || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        dragLeave.Stop();
        ShowDropTarget();
        e.Effects = (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    internal void ShowDropTarget()
    {
        if (dragging||ProtectedPageBlocksImplicitClose) return;
        openedForDrop = !Expanded;
        dragging = true;
        dwell.Stop();
        leave.Stop();
        toast.Stop();
        Expanded = true;
        DropZone.Visibility = Visibility.Visible;
        Page.Opacity = 0;
        UpdateShape();
    }

    void DragFilesLeave(object sender, DragEventArgs e)
    {
        if (dragging) dragLeave.Start();
    }

    async void DropFiles(object sender, DragEventArgs e)
    {
        if (!dragging || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        var effect = (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;
        e.Effects = effect;
        e.Handled = true;
        EndFileDrag(effect == DragDropEffects.Copy);
        if (effect == DragDropEffects.Copy) await shelf!.SaveFiles(paths);
    }

    internal void EndFileDrag(bool accepted)
    {
        if (!dragging) return;
        dragLeave.Stop();
        dragging = false;
        DropZone.Visibility = Visibility.Collapsed;
        Page.Opacity = 1;
        if (accepted)
        {
            if (PageOpen) ClosePage();
            preview = false;
            SyncInput();
            ShowWorkspaceTab(true);
        }
        else if (openedForDrop || preview && !hovering) { preview = false; Expanded = false; }
        UpdateShape();
    }

    internal void Notify(string caption, string icon, bool inInbox = false)
    {
        if (inInbox) inbox.Add(caption);
        if (Expanded || !IsVisible) return;
        toast.Stop();
        Caption.Text = caption;
        MiniIcon.Text = icon;
        MiniCover.ImageSource = null;
        toast.Start();
        UpdateShape();
    }

    bool collapsedResizeQueued;
    void QueueCollapsedResize()
    {
        if(collapsedResizeQueued||Expanded||!IsVisible||!CollapsedLayout.Adaptive(sectionPreferences))return;
        collapsedResizeQueued=true;
        Dispatcher.BeginInvoke(()=>
        {
            collapsedResizeQueued=false;
            if(!Expanded&&IsVisible)UpdateShape();
        },DispatcherPriority.Background);
    }

    bool GameOverlayShape=>gameActive&&gameMetrics!=0&&!Expanded;

    internal void UpdateShape()
    {
        UpdateGame();
        PruneKeyboardInput();
        bool game = GameOverlayShape;
        bool saved = revealClip != null && !game && !dragging;
        bool banner = saved && !Expanded;
        SavedClip.Visibility = saved ? Visibility.Visible : Visibility.Collapsed;
        bool column = Side && readings != null && !game;
        bool adaptive=CollapsedLayout.Adaptive(sectionPreferences);
        bool parallel=SectionFirstMode;
        var density=CollapsedLayout.For(sectionPreferences.Density,parallel);
        bool showRecording=recording&&!Expanded;
        // The game/slide HWND intentionally passes input through. A stop
        // button cannot work there; show a passive, explicitly labelled route.
        bool passiveRecording=showRecording&&(gameActive||sliding);
        RecordingStop.Visibility=showRecording&&!passiveRecording?Visibility.Visible:Visibility.Collapsed;
        RecordingStop.IsHitTestVisible=!passiveRecording;
        RecordingStop.Background=parallel?Brushes.Transparent:LegacyRecordingStopFill;
        SavedClip.Background=parallel?Brushes.Transparent:LegacySavedClipFill;
        RecordingStopGlyph.Width=RecordingStopGlyph.Height=parallel?14:10;
        RecordingIndicator.Visibility=passiveRecording?Visibility.Visible:Visibility.Collapsed;
        double elapsedSlot=0,recordingSlot=showRecording?32:0;
        RecordingElapsedLabel.Visibility=showRecording&&!passiveRecording?Visibility.Visible:Visibility.Collapsed;
        if(showRecording&&!passiveRecording)
        {
            // Side capsules keep the elapsed text upright. Long captures split
            // the hour from the minutes/seconds rather than widening the depth.
            bool sideTime=column;
            int separator=elapsedRecording.IndexOf(':');
            RecordingElapsedLabel.Text=sideTime&&separator>=0&&elapsedRecording.Count(c=>c==':')==2
                ?elapsedRecording[..separator]+":\n"+elapsedRecording[(separator+1)..]:elapsedRecording;
            RecordingElapsedRotation.Angle=sideTime?CounterAngle:0;
            RecordingElapsedLabel.FontSize=sideTime?10:11;
            // Do not feed the previous placement margin back into slot measurement.
            RecordingElapsedLabel.Margin=new(0);
            RecordingElapsedLabel.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            recordingElapsedHeight=RecordingElapsedLabel.DesiredSize.Height;elapsedSlot=Math.Ceiling(RecordingElapsedLabel.DesiredSize.Width)+6;
            recordingSlot+=elapsedSlot;
        }
        if(passiveRecording)
        {
            RecordingIndicatorLabel.Text="REC "+elapsedRecording+" · "+(recordingShortcut?"Ctrl+Shift+F9":Ui.Pick("трей: Стоп","tray: Stop"));
            string description=recordingShortcut
                ? Ui.Pick("Запись экрана · остановить Ctrl+Shift+F9", "Screen recording · stop with Ctrl+Shift+F9")
                : Ui.Pick("Запись экрана · остановить через меню WinNotch в трее", "Screen recording · stop from the WinNotch tray menu");
            System.Windows.Automation.AutomationProperties.SetName(RecordingIndicatorLabel,description);
            System.Windows.Automation.AutomationProperties.SetName(RecordingIndicator,description);
            RecordingIndicator.Margin=new(0);
            RecordingIndicator.Measure(new Size(double.PositiveInfinity,26));
            recordingSlot=Math.Ceiling(RecordingIndicator.DesiredSize.Width)+6;
        }
        Mini.Tag=SectionFirstMode?(toast.IsEnabled?CompactTab.Notifications:CompactTab.Player):null;
        Live.Tag=SectionFirstMode?CompactTab.Tools:null;
        Caption.Visibility=!adaptive || toast.IsEnabled || sectionPreferences.CollapsedMediaTitle&&(!parallel||sectionPreferences.Density!=CollapsedDensity.Compact) ? Visibility.Visible:Visibility.Collapsed;
        Caption.FontFamily=parallel?Widgets.Parallel.Font:new FontFamily("Segoe UI Variable Text, Segoe UI");
        Caption.FontSize=parallel?11.5:12;
        MiniArt.Width=MiniArt.Height=parallel?20:22;
        MiniArt.CornerRadius=new CornerRadius(parallel?4:7);
        LiveTime.FontFamily=Caption.FontFamily;LiveTime.FontSize=parallel?11.5:17;
        LiveTime.Foreground=parallel?Widgets.Parallel.Ink:Widgets.Oled.BrushFrom("#FFAE42");
        if(Live.Children[0] is Grid timerGlyph)
        {
            timerGlyph.Width=timerGlyph.Height=parallel?14:24;
            timerGlyph.Children[0].Visibility=Ring.Visibility=parallel?Visibility.Collapsed:Visibility.Visible;
        }
        LiveIcon.FontSize=parallel?12:10;
        Ring.StrokeThickness=3;Ring.Stroke=Widgets.Oled.BrushFrom("#FFAE42");
        LiveIcon.Foreground=parallel?Widgets.Parallel.Warning:Widgets.Oled.BrushFrom("#FFAE42");
        Caption.MaxWidth=adaptive&&!toast.IsEnabled?density.Title:double.PositiveInfinity;
        Mini.ToolTip=Caption.Text;
        System.Windows.Automation.AutomationProperties.SetName(Mini,Caption.Text);
        MiniCodec.Text = CollapsedCodec ?? "";
        MiniCodec.Visibility = !SystemNotice && CollapsedCodec != null && (!parallel||sectionPreferences.Density!=CollapsedDensity.Compact) ? Visibility.Visible : Visibility.Collapsed;
        bool details = !banner && !column && !game && (StripPlayer && Playing || toast.IsEnabled);
        bool live = !banner && !column && !game && LiveVisible;
        Live.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        Live.Margin = new(live && details ? 222 : 0, 6+StyleGap, 0, 0);
        Mini.Margin = new(0, 6+StyleGap, live ? 114 : 0, 0);
        Mini.Width = live ? 200 : 228;
        bool notch = style == CapsuleStyle.Notch && !game && !Expanded;
        bool bar = readings != null && !game;
        double stripWidth = 0;
        if (readings != null)
        {
            readings.Visibility = banner || game || Expanded ? Visibility.Collapsed : Visibility.Visible;
            double top = ReadingStyleTop(parallel,game);
            readings.Height=parallel?(column?CollapsedLayout.SideDepth(sectionPreferences.Density):32):30;
            double leading = readings.LeadingWidth;
            double trailing = readings.TrailingWidth;
            double gap=adaptive?density.Group:12;
            if(adaptive&&!toast.IsEnabled)
            {
                Caption.Measure(new Size(double.PositiveInfinity,30));
                MiniCodec.Measure(new Size(double.PositiveInfinity,30));
                MiniMeter.Measure(new Size(double.PositiveInfinity,30));
                double caption=Caption.Visibility==Visibility.Visible?Caption.DesiredSize.Width:0;
                double codec=MiniCodec.Visibility==Visibility.Visible?MiniCodec.DesiredSize.Width:0;
                double meter=MiniMeter.DesiredSize.Width;
                MiniArt.Margin=new(0,0,caption+codec+meter>0?parallel?8:density.Inner+1:0,0);
                Mini.Width=Math.Max(MiniArt.Width,MiniArt.Width+MiniArt.Margin.Right+caption+codec+meter+2);
            }
            else { Mini.Width=toast.IsEnabled?228:180; MiniArt.Margin=new(0,0,8,0); }
            double playerWidth = details ? Mini.Width : 0;
            LiveTime.Margin=new(adaptive?density.Inner+2:9,0,0,0);
            LiveTime.Measure(new Size(double.PositiveInfinity,30));
            double timerWidth = live ? (adaptive?(parallel?14:24)+LiveTime.DesiredSize.Width+2:104) : 0;
            if(adaptive && !column)
            {
                var dpi=VisualTreeHelper.GetDpi(this);
                double available=Math.Max(96,Math.Min(Body.Width-20,dockScreen is { } display?display.WorkArea.Width/dpi.DpiScaleX-28:952));
                double used=CollapsedLayout.Span(density,leading,playerWidth,timerWidth,trailing)+density.Outer+recordingSlot;
                double excess=Math.Max(0,used-available);
                if(excess>0&&details&&!toast.IsEnabled&&Caption.Visibility==Visibility.Visible)
                {
                    double old=Caption.DesiredSize.Width;
                    Caption.MaxWidth=Math.Max(0,old-excess);
                    Caption.Measure(new Size(double.PositiveInfinity,30));
                    double reduction=Math.Max(0,old-Caption.DesiredSize.Width);
                    Mini.Width=Math.Max(MiniArt.Width,Mini.Width-reduction);
                    playerWidth=Mini.Width; excess=Math.Max(0,excess-reduction);
                }
                if(parallel&&!Expanded)
                {
                    int externalGroups=(playerWidth>0?1:0)+(timerWidth>0?1:0);
                    double budget=available-density.Outer-recordingSlot-playerWidth-timerWidth-externalGroups*density.Group;
                    readings.FitTopDetails(budget,externalGroups);
                    leading=readings.LeadingWidth;trailing=readings.TrailingWidth;gap=readings.TopGroupGap;
                }
                int groups=new[]{leading,playerWidth,timerWidth,trailing}.Count(v=>v>0);
                if(excess>0&&groups>1&&!parallel)gap=Math.Max(2,gap-excess/(groups-1));
            }
            double before = leading > 0 && (details || live || trailing > 0) ? leading + gap : leading;
            double after = trailing > 0 && (details || live) ? trailing + gap : trailing;
            double between=adaptive&&details&&live?gap:0;
            readings.Width = before + playerWidth + between + timerWidth + after;
            readings.Margin = new(0, top, 0, 0);
            readings.MediaLeading(parallel&&!column&&details&&leading>0?playerWidth+gap:0);
            Mini.Margin = parallel&&!column?new(0,top,readings.Width-playerWidth,0):new(before, top, after + timerWidth + between, 0);
            Live.Margin = new(before + playerWidth + between, top, after, 0);
            if (column)
            {
                readings.ArrangeColumn(Playing, LiveVisible, LiveTime.Text, MiniCover, CollapsedCodec,Caption.Text,LiveIcon.Text);
                readings.Width = readings.SideLength;
            }
            stripWidth = Math.Max(parallel?64:adaptive?density.Outer+24:72, readings.Width + (parallel&&column?16:adaptive?density.Outer:30));
        }
        var extra = hovering && !Expanded;
        var panelSize = compactMode ? FitCompact() : (Width: 942d, Height: 298d);
        DropZone.Width = compactMode ? 450 : 910;
        width.Target = Expanded ? (dragging ? (compactMode ? 478 : 942) : PageOpen && !inlineTool ? 460 : panelSize.Width) : game ? GameOverlayLayout.WidthFor(gameStrip.StripWidth,showRecording) : bar ? stripWidth : (toast.IsEnabled ? 268 : live ? (details ? 352 : 144) : details ? 246 : style == CapsuleStyle.Notch ? 190 : 104) + (extra ? 12 : 0);
        height.Target = Expanded ? (PageOpen && !inlineTool ? 342 : panelSize.Height) : game ? GameOverlayLayout.Height : (toast.IsEnabled ? 48 : bar || live || details ? 42 : 30) + (extra ? 4 : 0);
        if(Expanded&&!dragging&&PageOpen&&!inlineTool&&PageScroll.Content is Widgets.SonyPage)
        {
            width.Target=Page.Width+44;
            height.Target=Page.Height+18;
        }
        if (bar && Side && !Expanded) height.Target = parallel?CollapsedLayout.SideDepth(sectionPreferences.Density):extra ? 40 : 38;
        if(SectionFirstMode&&Expanded&&(!PageOpen||InlineSectionDetail)&&!dragging)
        {
            // The Parallel C silhouette includes upright content; the side
            // attachment's 12 DIP along-edge shoulders lie outside that content.
            Panel.Margin=new Thickness(0,Side?12:StyleGap,0,0);
            if(Side)height.Target+=24;
        }
        else if (style == CapsuleStyle.Notch && Expanded) height.Target += 8;
        if (notch)
        {
            width.Target = Math.Max(adaptive?density.Minimum:200, width.Target);
            height.Target = parallel&&Side?CollapsedLayout.SideDepth(sectionPreferences.Density):toast.IsEnabled ? 48 : 32;
        }
        if(parallel&&!Expanded&&!game&&!banner&&!column&&!toast.IsEnabled)height.Target=32;
        if (saved)
        {
            bool sideBanner=parallel&&Side&&!Expanded;
            bool labelFits=sectionPreferences.Density!=CollapsedDensity.Compact;
            SavedClipContent.Orientation=sideBanner?Orientation.Vertical:Orientation.Horizontal;
            SavedClipRotation.Angle=sideBanner?CounterAngle:0;
            SavedClipLabel.Visibility=sideBanner&&!labelFits?Visibility.Collapsed:Visibility.Visible;
            SavedClipLabel.Text=sideBanner?Ui.Pick("Готово","Saved"):Ui.Pick("Запись завершена","Recording complete");
            SavedClipLabel.FontSize=sideBanner?10.5:13;
            SavedClipLabel.Margin=sideBanner?new(0,4,0,4):new(9,0,12,0);
            SavedClip.Padding=sideBanner?new(0):new(6,0,6,0);
            SavedClip.Width=sideBanner?(labelFits?70:54):216;
            SavedClip.Height=sideBanner?CollapsedLayout.SideDepth(sectionPreferences.Density)-4:28;
            if(banner)
            {
                width.Target=sideBanner?SavedClip.Width+12:228;
                height.Target=sideBanner?SavedClip.Height+4:notch?34:40;
            }
            SavedClip.Margin=new(0,SavedClipStyleTop(sideBanner),0,0);
        }
        GameHost.Margin=new(0,GameOverlayLayout.Inset,showRecording&&game?recordingSlot:0,0);
        if (showRecording)
        {
            width.Target += recordingSlot;
            var margin=new Thickness((Body.Width+width.Target)/2-recordingSlot-4,
                (readings?.Margin.Top??(game?8:StyleLerp(2,8)))+2,0,0);
            if(passiveRecording)RecordingIndicator.Margin=game?new Thickness((Body.Width+width.Target)/2-recordingSlot,GameOverlayLayout.Inset+2,0,0):margin;
            else if(parallel)
            {
                // Compact visible Stop with its whole 26 DIP hit target centered
                // in the actual outer silhouette; no extra right/depth inset.
                RecordingStop.Margin=new Thickness((Body.Width+width.Target)/2-recordingSlot+elapsedSlot+3,
                    Math.Max(0,(height.Target-RecordingStop.Height)/2+StyleGap),0,0);
            }
            else RecordingStop.Margin=margin with {Left=margin.Left+elapsedSlot};
            if(!passiveRecording)
                RecordingElapsedLabel.Margin=new Thickness((Body.Width+width.Target)/2-recordingSlot+3,
                    Math.Max(0,(height.Target-recordingElapsedHeight)/2+StyleGap),0,0);
            if(readings!=null)readings.Margin=readings.Margin with { Right=recordingSlot };
            Mini.Margin=Mini.Margin with { Right=Mini.Margin.Right+recordingSlot };
            Live.Margin=Live.Margin with { Right=Live.Margin.Right+recordingSlot };
        }
        LayoutDock();
        if (Expanded && compactMode && (!PageOpen||inlineTool) && Body.Height < height.Target + 4)
        {
            Body.Height = height.Target + 4;
            ResizePageHost();
        }
        Live.Opacity = Math.Max(0, 1 - reveal.Value * 3);
        if (details) Mini.Visibility = Visibility.Visible;
        radius.Target = game?GameOverlayLayout.Radius:SectionFirstMode&&!game&&(!PageOpen||InlineSectionDetail)?(Expanded?16:8):
            style == CapsuleStyle.Notch ? (Expanded ? compactMode && !PageOpen ? NotchRadius : 18 : 10) : Expanded ? 32 : Side ? 13 : height.Target / 2;
        attachment.Target = !game&&style == CapsuleStyle.Notch && !DockDragging && !DockAnimating &&
            (Position.Edge == DockEdge.Top || Side && (!Expanded||SectionFirstMode&&(!PageOpen||InlineSectionDetail))) ? 1 : 0;
        reveal.Target = Expanded ? 1 : 0;
        compact.Target = details ? 1 : 0;
        UpdateReveal();
        UpdateParallelAmbientInk();
        SyncCompactClock();
        ModeChanged?.Invoke();
        if (animating || !IsVisible) return;
        if (!DockAnimating && width.Value == width.Target && height.Value == height.Target && reveal.Value == reveal.Target
            && radius.Value == radius.Target && compact.Value == compact.Target && attachment.Value == attachment.Target&&styleGap.Value==styleGap.Target) return;
        animating = true;
        lastDraw = TimeSpan.MinValue;
        time.Restart();
        CompositionTarget.Rendering += Frame;
    }

    TimeSpan lastDraw;
    private void Frame(object? sender, EventArgs e)
    {
        var stamp = ((RenderingEventArgs)e).RenderingTime;
        if (lastDraw == stamp) return;
        lastDraw = stamp;
        var dt = SystemParameters.ClientAreaAnimation ? time.Elapsed.TotalSeconds : 2;
        time.Restart();
        bool moving=AdvancePresentationFrame(dt);
        if (!moving)
        {
            if (compact.Target == 0) Mini.Visibility = Visibility.Collapsed;
            RestorePageHost();
            EndFrames();
        }
    }

    void UpdateReveal()
    {
        var phase = reveal.Value;
        Live.Opacity = stripOpacity * Math.Max(0, 1 - phase * 3);
        Mini.Opacity = stripOpacity * Math.Clamp((compact.Value - .5) * 2, 0, 1) * Math.Max(0, 1 - phase * 3);
        Panel.Visibility = PageOpen && !inlineTool || !Expanded && phase <= .01 ? Visibility.Hidden : Visibility.Visible;
        Panel.Opacity = dragging || Side && !Expanded ? 0 : Math.Clamp((phase - .45) / .55, 0, 1);
        DropZone.Opacity = Math.Clamp((phase - .25) / .75, 0, 1);
        Panel.IsHitTestVisible = Expanded && !dragging && phase > .72;
        ((TranslateTransform)Panel.RenderTransform).Y = (phase - 1) * 16;
    }

    void DrawMask()
    {
        double x = (952 - width.Value) / 2, w = width.Value, h = height.Value, r = radius.Value;
        if(GameOverlayShape)
        {
            w=Math.Max(0,w);h=Math.Max(0,h);r=Math.Clamp(r,0,Math.Min(w,h)/2);
            Mask.Rect=new((Body.Width-w)/2,GameOverlayLayout.Inset,w,h);Mask.RadiusX=Mask.RadiusY=r;
            Body.Clip=Mask;GameFrame.Width=w;GameFrame.Height=h;GameFrame.CornerRadius=new CornerRadius(r);
            GameFrame.Visibility=w>1?Visibility.Visible:Visibility.Collapsed;
            UpdateParallelAmbientInk();return;
        }
        GameFrame.Visibility=Visibility.Collapsed;
        double gap=StyleGap;
        Mask.Rect = new(x,gap,w,h);
        Mask.RadiusX = Mask.RadiusY = r;
        if (attachment.Value <= .001)
        {
            Body.Clip = Mask;
            UpdateParallelAmbientInk();
            return;
        }
        // The signed upper edge offset interpolates from a concave shoulder to
        // a normal convex rounded corner. No translated shoulder survives a drag.
        if(SectionFirstMode&&Expanded&&Side&&(!PageOpen||InlineSectionDetail)&&h>24)
        {
            // Rotate the SHAPE only. Keep the actual WPF header/content upright.
            // While the style spring opens the Island gap, also release the
            // along-edge shoulders into the exact ordinary rounded outline.
            // At rest in Notch the original 12 DIP inset is unchanged.
            double inset=12*(1-gap/8);
            var edge=AttachedNotch(inset,h-2*inset,w,r,1,attachment.Value).Clone();
            edge.Transform=new MatrixTransform(Position.Edge==DockEdge.Left
                ?new Matrix(0,-1,1,0,x,h+gap):new Matrix(0,1,-1,0,x+w,gap));
            edge.Freeze();Body.Clip=edge;
        }
        else Body.Clip = OffsetAttached(AttachedNotch(x,w,h,r,reveal.Value,attachment.Value),gap);
        UpdateParallelAmbientInk();
    }

    internal static Geometry AttachedNotch(double x, double w, double h, double r, double reveal, double attached = 1)
    {
        r = Math.Clamp(r, 0, Math.Min(w,h) / 2);
        attached = Math.Clamp(attached,0,1);
        double shoulder = Math.Min(Math.Max(0,x), Math.Min(6 + 6 * Math.Clamp(reveal,0,1),h * .20));
        double shoulderDepth = Math.Min(h-r,shoulder * 1.05);
        double topOffset = r * (1-attached) - shoulder * attached;
        double topDepth = r * (1-attached) + shoulderDepth * attached;
        const double curve = .5522847498;
        var shape = new StreamGeometry();
        using (var ctx = shape.Open())
        {
            ctx.BeginFigure(new Point(x+topOffset, 0), true, true);
            ctx.BezierTo(new Point(x+topOffset*(1-curve),0), new Point(x,topDepth*(1-curve)),
                new Point(x,topDepth), true, false);
            ctx.LineTo(new Point(x,h-r),true,false);
            ctx.BezierTo(new Point(x,h-r*(1-curve)),new Point(x+r*(1-curve),h),new Point(x+r,h),true,false);
            ctx.LineTo(new Point(x+w-r,h),true,false);
            ctx.BezierTo(new Point(x+w-r*(1-curve),h),new Point(x+w,h-r*(1-curve)),new Point(x+w,h-r),true,false);
            ctx.LineTo(new Point(x+w,topDepth),true,false);
            ctx.BezierTo(new Point(x+w,topDepth*(1-curve)),new Point(x+w-topOffset*(1-curve),0),
                new Point(x+w-topOffset,0),true,false);
        }
        shape.Freeze();
        return shape;
    }

    private void EndFrames()
    {
        animating = false;
        CompositionTarget.Rendering -= Frame;
    }
}
