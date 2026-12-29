using Windows.System;

namespace WinNotch.Widgets;

public partial class ToolsPanel : System.Windows.Controls.UserControl, IDisposable
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Action timerFinishedSound;
    internal Toolbox Toolbox { get; } = new();

    TimeSpan duration = TimeSpan.FromMinutes(25), remaining = TimeSpan.FromMinutes(25);
    long deadline;
    readonly Stopwatch stopwatch = new();
    bool countingUp;

    void SwitchClock(object sender, RoutedEventArgs e)
    {
        if (Active) return;
        countingUp = !countingUp;
        More.Visibility = Less.Visibility = countingUp ? Visibility.Collapsed : Visibility.Visible;
        ResetClick(sender, e);
        NotifyToolsHeight();
    }
    internal bool Active { get; private set; }
    internal event Action? CountdownChanged;
    internal double Fraction => countingUp ? stopwatch.Elapsed.TotalSeconds % 60 / 60 : Math.Clamp(remaining.TotalSeconds / duration.TotalSeconds, 0, 1);
    internal bool Running => timer.IsEnabled;

    void BrightnessClick(object sender, RoutedEventArgs e) => Opened?.Invoke(Ui.Pick("Яркость мониторов", "Display brightness"), new BrightnessPanel());

    internal Headphones.SonyHeadphoneProvider? Sony { get; set; }
    internal Action? OpenSony { get; set; }
    void BatteryClick(object sender, RoutedEventArgs e) => Opened?.Invoke(Ui.Pick("Заряд устройств", "Batteries"), new Batteries(Sony,OpenSony));

    void Preset(object sender, RoutedEventArgs e)
    {
        if (Active) return;
        if (countingUp) SwitchClock(sender, e);
        var button = (System.Windows.Controls.Button)sender;
        remaining = duration = TimeSpan.FromMinutes(int.Parse((string)button.CommandParameter));ClearDurationDraft();
        TimerClick(sender, e);
    }
    internal event Action? Settings, Finished;
    internal event Action<string, FrameworkElement>? Opened;
    internal event Action<string>? Picked;

    public ToolsPanel():this(()=>System.Media.SystemSounds.Asterisk.Play()) { }

    internal ToolsPanel(Action timerFinishedSound)
    {
        this.timerFinishedSound=timerFinishedSound;
        InitializeComponent();
        ParallelImageReader.AttachPasteRoute(this,()=>ActivePinnedView as ParallelImageReader);
        Toolbox.Opened += (title, content) => Opened?.Invoke(title, content);
        timer.Tick += (_, _) => TimerTick();
        Loaded+=(_,_)=>{if(IsVisible)EnsurePinnedView();};
        Unloaded+=(_,_)=>SuspendPinnedView();
        IsVisibleChanged+=(_,e)=>{if(e.NewValue is true)EnsurePinnedView();else SuspendPinnedView();};
    }

    internal void TimerTick()
    {
        if(!Running)return;
        if(countingUp){RefreshTimer();return;}
        remaining=Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(),deadline);
        if(remaining<=TimeSpan.Zero)
        {
            Active=false;remaining=TimeSpan.Zero;timer.Stop();Status.Text="";
            try{timerFinishedSound();}catch(Exception ex){Trace.TraceWarning(ex.Message);}
            Finished?.Invoke();
        }
        RefreshTimer();
    }

    internal void ConfigureSectionFirst(bool enabled)
    {
        DevicesButton.Visibility=DisplayButton.Visibility=SettingsButton.Visibility=enabled?Visibility.Collapsed:Visibility.Visible;
        Toolbox.ParallelPresentation=enabled;
        ConfigureParallelPresentation(enabled);
    }

    internal void RefreshLanguage()
    {
        Status.Text = "";
        RefreshParallelLanguage();
        RefreshTimer();
    }

    void RefreshTimer()
    {
        SwitchMode.Content = countingUp ? Ui.Pick("Таймер", "Timer") : Ui.Pick("Секундомер", "Stopwatch");
        Presets.Visibility = Active ? Visibility.Collapsed : Visibility.Visible;
        SwitchMode.Visibility = Active ? Visibility.Collapsed : Visibility.Visible;
        int seconds = countingUp ? (int)stopwatch.Elapsed.TotalSeconds : (int)Math.Ceiling(remaining.TotalSeconds);
        TimeLabel.Text = $"{seconds / 60:00}:{seconds % 60:00}";
        TimerButton.Content = Running ? Ui.Pick("Пауза", "Pause") : Active ? Ui.Pick("Продолжить", "Resume") : Ui.Pick("Старт", "Start");
        TimerTitle.Text = countingUp ? Ui.Pick("Секундомер", "Stopwatch")
            : Running ? Ui.Pick("До ", "Until ") + DateTime.Now.Add(remaining).ToString("HH:mm")
            : Active ? Ui.Pick("Пауза", "Pause")
            : remaining == TimeSpan.Zero ? Ui.Pick("Время вышло", "Time’s up")
            : Ui.Pick("Таймер", "Timer");
        if (Running) timer.Interval = TimeSpan.FromMilliseconds(countingUp ? 1000 - stopwatch.ElapsedMilliseconds % 1000 : Math.Clamp(remaining.TotalMilliseconds - (seconds-1)*1000, 16, 1000));
        RefreshParallelTimer();
        CountdownChanged?.Invoke();
    }

    void Adjust(int minutes)
    {
        if (Running) remaining = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), deadline);
        if(!Active&&!countingUp&&parallelPresentation&&!CommitDurationInput())return;
        duration = TimeSpan.FromSeconds(Math.Clamp(duration.TotalSeconds + minutes*60, 1, 10800));
        ClearDurationDraft();
        remaining = Active
            ? TimeSpan.FromSeconds(Math.Clamp(remaining.TotalSeconds + minutes * 60, 1, 10800))
            : duration;
        if (timer.IsEnabled) SetDeadline();
        RefreshTimer();
    }

    void SetDeadline() => deadline = Stopwatch.GetTimestamp() + (long)(remaining.TotalSeconds * Stopwatch.Frequency);
    void SettingsClick(object sender, RoutedEventArgs e) => Settings?.Invoke();
    void MoreClick(object sender, RoutedEventArgs e) => Adjust(1);
    void LessClick(object sender, RoutedEventArgs e) => Adjust(-1);

    void ResetClick(object sender, RoutedEventArgs e)
    {
        timer.Stop();
        Active = false;
        stopwatch.Reset();
        remaining = duration;ClearDurationDraft();
        Status.Text = "";
        RefreshTimer();
    }

    void TimerClick(object sender, RoutedEventArgs e)
    {
        if(!Active&&!countingUp&&parallelPresentation&&!CommitDurationInput())return;
        Active = true;
        if (countingUp)
        {
            if (Running) { stopwatch.Stop(); timer.Stop(); }
            else { stopwatch.Start(); timer.Start(); }
            RefreshTimer();
            return;
        }
        if (Running)
        {
            remaining = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), deadline);
            if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
            timer.Stop();
        }
        else
        {
            if (remaining <= TimeSpan.Zero) remaining = duration;
            SetDeadline();
            Status.Text = "";
            timer.Start();
        }
        RefreshTimer();
    }

    async Task Launch(string uri, string error)
    {
        try { Status.Text = await Launcher.LaunchUriAsync(new Uri(uri)) ? "" : error; }
        catch (Exception ex) { Trace.TraceWarning(ex.Message); Status.Text = error; }
    }

    internal event Action? Snipping;

    internal Func<Action,bool>? SnippingAdmission;
    internal void RequestSnipping(Action action)
    {if(SnippingAdmission==null||SnippingAdmission(action))action();}
    void SnipClick(object sender,RoutedEventArgs e)=>RequestSnipping(()=>_=BeginSnipAsync());
    async Task BeginSnipAsync()
    {
        Snipping?.Invoke();
        await Task.Delay(350);
        await Launch("ms-screenclip:", Ui.Pick("Ножницы недоступны", "Snipping Tool unavailable"));
    }
    void NotesClick(object sender, RoutedEventArgs e) => Toolbox.ShowNotes();
    void LinkClick(object sender, RoutedEventArgs e) => Toolbox.ShowLink();
    void QrClick(object sender, RoutedEventArgs e) => Toolbox.ShowQr();
    void OcrClick(object sender, RoutedEventArgs e) => Toolbox.ShowImageTool();
    void ColorClick(object sender, RoutedEventArgs e)
    {
        var view = new PickerPreview(Toolbox.ParallelPresentation);
        view.Finished += value => Picked?.Invoke(value);
        Opened?.Invoke(Ui.Pick("Пипетка","Color picker"), view);
    }
    void VoiceClick(object sender, RoutedEventArgs e)=>ShowDictation();
    internal void ShowDictation(Voice.VoiceNote? view=null,Action? openNotes=null)
    {
        view??=new Voice.VoiceNote(Toolbox.ParallelPresentation);
        view.OpenNotesRequested+=openNotes??Toolbox.ShowNotes;
        Opened?.Invoke(Ui.Pick("Диктовка","Dictate"),view);
    }

    public void Dispose()
    {
        toolsDisposed=true;timer.Stop();ReleasePinnedView(true);
        Toolbox.Dispose();
    }

}
