using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using R=WinNotch.Integration.FlightRecorderTimeline;

namespace WinNotch.Widgets;

// Dormant view adapter: owner supplies bounded immutable aggregate snapshots.
// This control does not read hardware, run a collector, persist, export or send.
// The permission is opaque to the view, and is minted/revoked only by the owner.
internal sealed record FlightRecorderViewState(long Revision,R.Snapshot History,bool PrivacyBlocked=false,object? FrozenExportPermission=null);
internal sealed record FlightRecorderExportViewReceipt(long Revision,object ExactPermission,int PreparedBytes);
internal enum FlightRecorderViewAction { Arm,Freeze,MarkIncident,Clear }
internal interface IFlightRecorderViewOwner
{
    FlightRecorderViewState State{get;}
    event Action<FlightRecorderViewState>? Changed;
    Task RequestAsync(long expectedRevision,FlightRecorderViewAction action);
}
// A real candidate view owns only its subscription/route lease. Closing it
// does not implicitly arm, restart or dispose the shared recorder feed.
internal interface IFlightRecorderViewSessionOwner:IFlightRecorderViewOwner
{
    void CloseView();
}
// Optional proof-only capability. The view requests preparation, never a path,
// picker, file save, upload, or raw byte buffer. An owner must authorize the
// exact displayed revision and opaque permission atomically before serialization.
internal interface IFlightRecorderExportViewOwner:IFlightRecorderViewOwner
{
    Task<FlightRecorderExportViewReceipt?> RequestFrozenExportAsync(long expectedRevision,object exactPermission,CancellationToken cancel);
    void CloseExportView();
}
internal sealed class ParallelFlightRecorderPage:StackPanel,IDisposable
{
    readonly IFlightRecorderViewOwner owner;
    readonly IFlightRecorderExportViewOwner? exportOwner;
    CancellationTokenSource? exportCancellation;Task? exportCancellationDrain;
    long? exportRevision;object? exportPermission;bool exportSubmitted;
    readonly TextBlock exportNotice=Label("",11);
    readonly TextBlock mode=Label("",12,true),note=Label("",11),incident=Label("",12,true,Parallel.Warning),incidentReadings=Label("",11),axis=Label("",11),notice=Label("",11);
    readonly StackPanel events=new(),confirm=new();
    readonly Border historyCard;
    readonly FlightHistoryPlot chart=new();
    readonly Button arm,freeze,mark,clear,confirmAction,cancel,exportFrozen;
    FlightRecorderViewState? shown;
    FlightRecorderViewAction? pendingConfirmation;
    long? confirmationRevision,submittedRevision;
    bool closed,busy;int refreshQueued;
    internal event Action? SectionHeightChanged;
    internal bool IsRetired=>closed;
    internal Button Arm=>arm;internal Button Freeze=>freeze;internal Button Mark=>mark;internal Button Clear=>clear;
    internal Button ExportFrozen=>exportFrozen;internal TextBlock ExportNotice=>exportNotice;
    internal Button Confirm=>confirmAction;internal Button Cancel=>cancel;
    internal TextBlock ModeText=>mode;internal TextBlock IncidentText=>incident;internal TextBlock AxisText=>axis;internal TextBlock IncidentReadings=>incidentReadings;
    internal FlightHistoryPlot Chart=>chart;internal Border HistoryCard=>historyCard;
    internal StackPanel EventRows=>events;
    static string T(string ru,string en)=>Ui.Pick(ru,en);
    static TextBlock Label(string value,double size=11,bool strong=false,Brush? color=null)
    {var t=Parallel.Text(value,size,color??(strong?Parallel.Ink:Parallel.Muted),strong);t.TextWrapping=TextWrapping.Wrap;t.TextTrimming=TextTrimming.None;t.Margin=new(0,0,0,5);return t;}
    static Button Action(string text,Action work,bool primary=false,bool danger=false)
    {
        var b=new Button{Content=text,MinHeight=30,FontFamily=Parallel.Font,FontSize=12,Padding=new(9,4,9,4),Margin=new(0,0,5,4),
            Background=primary?Parallel.Ink:Parallel.Fill,Foreground=primary?Brushes.Black:danger?Parallel.Danger:Parallel.Ink,BorderBrush=Brushes.Transparent,Cursor=Cursors.Hand};
        b.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");AutomationProperties.SetName(b,text);b.Click+=(_,_)=>work();return b;
    }
    static WrapPanel Actions(params Button[] bs){var p=new WrapPanel{Margin=new(0,4,0,0)};foreach(var b in bs)p.Children.Add(b);return p;}
    static Border Card(UIElement content)=>new(){Child=content,Background=Parallel.Fill,CornerRadius=new(8),Padding=new(10),Margin=new(0,0,0,8)};
    internal ParallelFlightRecorderPage(IFlightRecorderViewOwner owner,bool inlineHeader=false)
    {
        this.owner=owner;exportOwner=owner as IFlightRecorderExportViewOwner;Parallel.ApplySystem(Resources);Margin=new(0,2,0,0);
        if(!inlineHeader)Children.Add(Label(T("Бортовой журнал","Flight Recorder"),15,true));
        Children.Add(Label(T("Посмотрите, что происходило перед проблемой, а не только текущую нагрузку.","See what happened before a problem, not just current load."),11));
        var actions=new StackPanel();actions.Children.Add(mode);actions.Children.Add(note);
        AutomationProperties.SetLiveSetting(mode,AutomationLiveSetting.Polite);
        arm=Action(T("Начать запись","Arm recorder"),()=>{if(shown?.History.State==R.Mode.Frozen)Ask(FlightRecorderViewAction.Arm);else _=RequestAsync(FlightRecorderViewAction.Arm);},true);
        freeze=Action(T("Зафиксировать","Freeze history"),()=>_=RequestAsync(FlightRecorderViewAction.Freeze),true);
        mark=Action(T("Отметить проблему","Mark incident"),()=>_=RequestAsync(FlightRecorderViewAction.MarkIncident));
        clear=Action(T("Очистить","Clear history"),()=>Ask(FlightRecorderViewAction.Clear),danger:true);
        exportFrozen=Action(T("Экспорт снимка","Export frozen snapshot"),()=>_=RequestFrozenExportAsync());
        actions.Children.Add(Actions(arm,mark,freeze,clear,exportFrozen));
        actions.Children.Add(exportNotice);AutomationProperties.SetLiveSetting(exportNotice,AutomationLiveSetting.Polite);
        var confirmationLabel=Label("",11,false,Parallel.Warning);confirm.Children.Add(confirmationLabel);
        confirmAction=Action(T("Подтвердить","Confirm"),()=>{if(pendingConfirmation is {} next)_=RequestAsync(next,true);},danger:true);
        cancel=Action(T("Отмена","Cancel"),()=>{pendingConfirmation=null;confirmationRevision=null;Sync();SectionHeightChanged?.Invoke();});
        confirm.Children.Add(Actions(confirmAction,cancel));actions.Children.Add(confirm);Children.Add(Card(actions));Children.Add(notice);
        var history=new StackPanel();history.Children.Add(Label(T("Недавняя история","Recent history"),13,true));
        history.Children.Add(incident);history.Children.Add(incidentReadings);history.Children.Add(chart);
        var axisRow=new DockPanel{Margin=new(34,0,5,0),LastChildFill=true};DockPanel.SetDock(axis,Dock.Left);axisRow.Children.Add(axis);
        axisRow.Children.Add(new TextBlock{Text=T("конец истории","history end"),FontFamily=Parallel.Font,FontSize=11,Foreground=Parallel.Muted,HorizontalAlignment=HorizontalAlignment.Right});history.Children.Add(axisRow);
        history.Children.Add(Label(T("Разрывы — нет показаний. Линии 0–100%.","Gaps mean missing readings. Lanes run from 0 to 100%.")));
        history.Children.Add(Label(T("События","Events"),12,true));history.Children.Add(events);
        historyCard=Card(history);Children.Add(historyCard);
        owner.Changed+=Changed;Render(owner.State);
    }
    void Changed(FlightRecorderViewState next)
    {
        // Privacy retirement takes precedence over ordinary sampling refresh.
        if(next.PrivacyBlocked)
        {
            void RetirePrivacy()
            {
                if(closed)return;
                // Always retire the old visible snapshot on the lock event,
                // even if an unlock/rearm advanced the authoritative owner
                // before this urgent dispatcher callback could run.
                Render(next with{History=new R.Snapshot(R.Mode.Disabled,0,[],[]),FrozenExportPermission=null});
                if(owner.State.Revision!=next.Revision)
                    Dispatcher.BeginInvoke(new Action(()=>{if(!closed)Render(owner.State);}),DispatcherPriority.Background);
            }
            if(Dispatcher.CheckAccess())RetirePrivacy();
            else Dispatcher.BeginInvoke(new Action(RetirePrivacy),DispatcherPriority.Send);
            return;
        }
        if(System.Threading.Interlocked.Exchange(ref refreshQueued,1)!=0)return;
        Dispatcher.BeginInvoke(new Action(()=>{System.Threading.Interlocked.Exchange(ref refreshQueued,0);if(!closed)Render(owner.State);}),DispatcherPriority.Background);
    }
    static string TimeLabel(long delta)
    {
        long secs=Math.Max(0,delta)/1000;return secs>=60?$"{secs/60}:{secs%60:00}":$"{secs} "+T("с","s");
    }
    static string Relative(long end,long at)=>at==end?T("0 сек","0 s"):"−"+TimeLabel(Math.Max(0,end-at));
    static string EventName(R.EventKind kind)=>kind switch{
        R.EventKind.Incident=>T("Отметка проблемы","Incident marked"),R.EventKind.DisplayChanged=>T("Изменение дисплея","Display changed"),
        R.EventKind.ScreenRecordingStarted=>T("Запись экрана началась","Screen recording started"),R.EventKind.ScreenRecordingStopped=>T("Запись экрана завершилась","Screen recording stopped"),_=>""};
    void Render(FlightRecorderViewState snapshot)
    {
        if(snapshot.PrivacyBlocked||snapshot.History.State!=R.Mode.Frozen||exportRevision!=snapshot.Revision||!ReferenceEquals(exportPermission,snapshot.FrozenExportPermission))RetireExport();
        shown=snapshot;if(submittedRevision!=snapshot.Revision)submittedRevision=null;
        if(snapshot.PrivacyBlocked||confirmationRevision!=snapshot.Revision){confirmationRevision=null;pendingConfirmation=null;}
        var h=snapshot.PrivacyBlocked||snapshot.History.State==R.Mode.Disabled?new R.Snapshot(R.Mode.Disabled,0,[],[]):snapshot.History;
        if(!ReferenceEquals(h,snapshot.History))shown=snapshot with{History=h,FrozenExportPermission=null};
        mode.Text=snapshot.PrivacyBlocked?T("Запись недоступна до разблокировки","Recorder paused for privacy"):h.State switch{
            R.Mode.Armed=>T("Запись включена","Recorder armed"),R.Mode.Frozen=>T("История зафиксирована","History frozen"),_=>T("Журнал выключен","Recorder off")};
        mode.Foreground=h.State==R.Mode.Armed?Parallel.Positive:h.State==R.Mode.Frozen?Parallel.Ink:Parallel.Muted;
        note.Text=snapshot.PrivacyBlocked?T("История удалена из памяти. После разблокировки включите запись вручную.","History cleared from RAM. Explicitly arm after unlocking."):h.State switch{
            R.Mode.Armed=>T("До 10 минут в оперативной памяти. Отметьте проблему и зафиксируйте историю.","Up to 10 minutes in RAM. Mark a problem and freeze its history."),
            R.Mode.Frozen=>T("Это сохранённый в памяти снимок, не текущая нагрузка. Новая запись удалит его.","This is a RAM snapshot, not current load. A new recording replaces it."),
            _=>T("Включается только вручную. CPU/GPU/RAM и события, без имён процессов. Не сохраняется на диск.","Opt-in only. CPU/GPU/RAM and events, no process names. Nothing is written to disk.")};
        historyCard.Visibility=h.State==R.Mode.Disabled?Visibility.Collapsed:Visibility.Visible;
        var focus=h.Events.Where(e=>e.Kind==R.EventKind.Incident).Select(e=>(long?)e.ElapsedMs).LastOrDefault();
        if(h.State==R.Mode.Disabled)chart.Reset();else chart.Set(h,focus);incident.Text=focus.HasValue?T("Проблема отмечена ","Incident marked ")+Relative(h.AsOfMs,focus.Value)+T(" до конца истории"," before history end"):
            T("Проблема не отмечена","No incident marked");
        axis.Text=Relative(h.AsOfMs,chart.WindowStart);
        R.Point? sample=focus is long marked?h.Points.Where(p=>p.ElapsedMs<=marked&&marked-p.ElapsedMs<=1000).Select(p=>(R.Point?)p).LastOrDefault():null;
        static string P(ushort? value)=>value.HasValue?$"{value.Value/10d:0.#}%":"—";
        incidentReadings.Visibility=focus.HasValue?Visibility.Visible:Visibility.Collapsed;
        incidentReadings.Text=sample is {} observed?T("При отметке: ","At mark: ")+$"CPU {P(observed.CpuPermille)} · GPU {P(observed.GpuPermille)} · RAM {P(observed.RamPermille)}":T("Рядом с отметкой нет показаний.","No reading close to the incident.");
        events.Children.Clear();if(h.Events.Count==0)events.Children.Add(Label(T("Нет отмеченных событий","No marked events")));
        else foreach(var e in h.Events.TakeLast(5).Reverse())
            events.Children.Add(Label(Relative(h.AsOfMs,e.ElapsedMs)+"  ·  "+EventName(e.Kind),11,e.Kind==R.EventKind.Incident,e.Kind==R.EventKind.Incident?Parallel.Warning:Parallel.Muted));
        if(h.Events.Count>5)events.Children.Add(Label(T("В графике показаны более ранние отметки.","Earlier markers remain on the plot.")));
        Sync();SectionHeightChanged?.Invoke();
    }
    void Ask(FlightRecorderViewAction action)
    {
        if(closed||busy||shown==null||shown.PrivacyBlocked||submittedRevision!=null||action is not (FlightRecorderViewAction.Clear or FlightRecorderViewAction.Arm))return;
        if(action==FlightRecorderViewAction.Arm&&shown.History.State!=R.Mode.Frozen||action==FlightRecorderViewAction.Clear&&shown.History.State==R.Mode.Disabled)return;
        pendingConfirmation=action;confirmationRevision=shown.Revision;Sync();SectionHeightChanged?.Invoke();
    }
    void Sync()
    {
        if(closed||shown==null)return;notice.Visibility=string.IsNullOrEmpty(notice.Text)?Visibility.Collapsed:Visibility.Visible;var state=shown.History.State;bool available=!busy&&!shown.PrivacyBlocked&&submittedRevision==null&&pendingConfirmation==null;
        arm.Visibility=state==R.Mode.Armed?Visibility.Collapsed:Visibility.Visible;arm.IsEnabled=available&&state!=R.Mode.Armed;
        arm.Content=state==R.Mode.Frozen?T("Новая запись","New recording"):T("Начать запись","Arm recorder");AutomationProperties.SetName(arm,(string)arm.Content);
        freeze.Visibility=mark.Visibility=state==R.Mode.Armed?Visibility.Visible:Visibility.Collapsed;freeze.IsEnabled=mark.IsEnabled=available&&state==R.Mode.Armed;
        clear.Visibility=state==R.Mode.Disabled?Visibility.Collapsed:Visibility.Visible;clear.IsEnabled=available&&state!=R.Mode.Disabled;
        bool canExport=exportOwner!=null&&!shown.PrivacyBlocked&&state==R.Mode.Frozen&&shown.FrozenExportPermission!=null;
        exportFrozen.Visibility=canExport?Visibility.Visible:Visibility.Collapsed;exportFrozen.IsEnabled=canExport&&available&&exportCancellation==null&&!exportSubmitted;
        exportNotice.Visibility=canExport&&!string.IsNullOrEmpty(exportNotice.Text)?Visibility.Visible:Visibility.Collapsed;
        confirm.Visibility=pendingConfirmation!=null?Visibility.Visible:Visibility.Collapsed;
        ((TextBlock)confirm.Children[0]).Text=pendingConfirmation==FlightRecorderViewAction.Arm?T("Удалить зафиксированную историю и начать новую?","Replace the frozen history with a new recording?"):
            T("Остановить запись и удалить историю из памяти?","Stop recording and clear history from RAM?");
        confirmAction.IsEnabled=!busy&&submittedRevision==null&&pendingConfirmation!=null&&confirmationRevision==shown.Revision;
    }
    internal async Task<bool> RequestAsync(FlightRecorderViewAction action,bool confirmed=false)
    {
        if(closed||busy||submittedRevision!=null||shown==null||shown.PrivacyBlocked)return false;
        var live=owner.State; if(live.PrivacyBlocked||live.Revision!=shown.Revision||live.History.State!=shown.History.State)return false;
        bool allowed=action switch{
            FlightRecorderViewAction.Arm=>live.History.State==R.Mode.Disabled||live.History.State==R.Mode.Frozen&&confirmed,
            FlightRecorderViewAction.MarkIncident or FlightRecorderViewAction.Freeze=>live.History.State==R.Mode.Armed,
            FlightRecorderViewAction.Clear=>confirmed&&live.History.State!=R.Mode.Disabled,_=>false};
        if(!allowed||confirmed&&(pendingConfirmation!=action||confirmationRevision!=live.Revision)||!confirmed&&pendingConfirmation!=null)return false;
        if(action is FlightRecorderViewAction.Arm or FlightRecorderViewAction.Clear)RetireExport();
        pendingConfirmation=null;confirmationRevision=null;submittedRevision=live.Revision;busy=true;notice.Text="";Sync();
        try{await owner.RequestAsync(live.Revision,action);return true;}catch(Exception){notice.Text=T("Действие не подтверждено.","Action not confirmed.");return false;}
        finally{busy=false;if(!closed)Render(owner.State);}
    }
    void RetireExport()
    {
        // Cancellation is advisory to the asynchronous boundary; identity and
        // revision checks below also discard a late result that ignores it.
        // CancelAsync marks the token cancelled immediately, but never executes
        // an arbitrary owner cancellation callback on the WPF dispatcher.
        if(exportCancellation is {} cancellation)exportCancellationDrain??=cancellation.CancelAsync();
        exportRevision=null;exportPermission=null;exportSubmitted=false;exportNotice.Text="";
    }
    Task<T> OnViewDispatcher<T>(Func<T> work)=>Dispatcher.CheckAccess()?Task.FromResult(work()):Dispatcher.InvokeAsync(work).Task;
    Task OnViewDispatcher(Action work)=>Dispatcher.CheckAccess()?RunInline(work):Dispatcher.InvokeAsync(work).Task;
    static Task RunInline(Action work){work();return Task.CompletedTask;}
    internal async Task<bool> RequestFrozenExportAsync()
    {
        if(closed||busy||pendingConfirmation!=null||submittedRevision!=null||exportCancellation!=null||exportSubmitted||exportOwner==null||
            shown is not {PrivacyBlocked:false,History.State:R.Mode.Frozen,FrozenExportPermission:{} permission} display)return false;
        var live=owner.State;
        if(live.PrivacyBlocked||live.History.State!=R.Mode.Frozen||live.Revision!=display.Revision||
            !ReferenceEquals(live.FrozenExportPermission,permission))return false;
        using var request=new CancellationTokenSource();exportCancellation=request;exportCancellationDrain=null;exportRevision=display.Revision;exportPermission=permission;exportSubmitted=true;
        exportNotice.Text=T("Подготовка снимка в памяти…","Preparing snapshot in memory…");Sync();SectionHeightChanged?.Invoke();
        bool Current()=>!closed&&!request.IsCancellationRequested&&exportRevision==display.Revision&&ReferenceEquals(exportPermission,permission)&&
            owner.State is {PrivacyBlocked:false,History.State:R.Mode.Frozen} exact&&exact.Revision==display.Revision&&ReferenceEquals(exact.FrozenExportPermission,permission);
        try
        {
            var receipt=await exportOwner.RequestFrozenExportAsync(display.Revision,permission,request.Token).ConfigureAwait(false);
            return await OnViewDispatcher(()=>
            {
                if(!Current())return false;
                if(receipt is not {PreparedBytes:>0 and <=WinNotch.Integration.FlightRecorderExport.MaximumExportBytes}||receipt.Revision!=display.Revision||!ReferenceEquals(receipt.ExactPermission,permission))
                {exportNotice.Text=T("Подготовка снимка не подтверждена.","Snapshot preparation not confirmed.");return false;}
                exportNotice.Text=T("Тестовый снимок подготовлен в памяти. Файл не сохранён.","Test snapshot prepared in memory. No file was saved.");return true;
            }).ConfigureAwait(false);
        }
        catch(Exception)
        {
            await OnViewDispatcher(()=>{if(Current())exportNotice.Text=T("Подготовка снимка не подтверждена.","Snapshot preparation not confirmed.");}).ConfigureAwait(false);return false;
        }
        finally
        {
            // Keep the single request reserved until both operation and its
            // cancellation callbacks drain. Explicit Dispatcher admission
            // avoids relying on the caller's SynchronizationContext.
            while(true)
            {
                // Inspect and retire the reservation in one dispatcher turn;
                // a privacy event cannot race a null drain read and disposal.
                var pending=await OnViewDispatcher(()=>
                {
                    if(ReferenceEquals(exportCancellation,request))
                    {
                        if(exportCancellationDrain is {IsCompleted:false} drain)return drain;
                        _=exportCancellationDrain?.Exception;exportCancellation=null;exportCancellationDrain=null;
                    }
                    if(!closed){Render(owner.State);SectionHeightChanged?.Invoke();}
                    return (Task?)null;
                }).ConfigureAwait(false);
                if(pending==null)break;
                try{await pending.ConfigureAwait(false);}catch(Exception){/* cancellation callback cannot authorize export */}
            }
        }
    }
    public void Dispose()
    {
        if(closed)return;closed=true;RetireExport();owner.Changed-=Changed;SectionHeightChanged=null;shown=null;chart.Reset();events.Children.Clear();incident.Text="";incidentReadings.Text="";axis.Text="";historyCard.Visibility=Visibility.Collapsed;
        try{exportOwner?.CloseExportView();}catch(Exception){/* local view retirement remains fail-closed */}
        if(owner is IFlightRecorderViewSessionOwner session)try{session.CloseView();}catch(Exception){/* local route is already retired */}
    }
}

// One plot, three equally scaled lanes and a shared relative time origin. No
// interpolation through gaps, no invented zeros, no live chart animation.
internal sealed class FlightHistoryPlot:FrameworkElement
{
    R.Snapshot? snapshot;long? focus;
    internal long WindowStart{get;private set;}
    internal int Segments{get;private set;}
    internal int SampleDots{get;private set;}
    internal int EventTicks{get;private set;}
    internal bool IncidentVisible{get;private set;}
    internal FlightHistoryPlot(){Height=155;Margin=new(0,3,0,3);}
    internal void Set(R.Snapshot history,long? incident)
    {
        snapshot=history;focus=incident;long oldest=Math.Min(history.Points.Count==0?history.AsOfMs:history.Points[0].ElapsedMs,history.Events.Count==0?history.AsOfMs:history.Events[0].ElapsedMs);
        WindowStart=Math.Max(0,Math.Max(history.AsOfMs-R.WindowMilliseconds,Math.Min(oldest,history.AsOfMs-60_000)));
        AutomationProperties.SetName(this,Ui.Pick("График CPU, GPU и RAM, пропуски не соединяются","CPU, GPU and RAM timelines, missing samples are not joined"));InvalidateVisual();
    }
    internal void Reset(){snapshot=null;focus=null;WindowStart=0;Segments=SampleDots=EventTicks=0;IncidentVisible=false;InvalidateVisual();}
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);Segments=SampleDots=EventTicks=0;IncidentVisible=false;if(snapshot is not {} h||ActualWidth<80)return;
        const double left=34,top=15,lane=41,plotHeight=29;double right=ActualWidth-5,width=Math.Max(1,right-left),duration=Math.Max(1000,h.AsOfMs-WindowStart);
        double X(long t)=>left+Math.Clamp((t-WindowStart)/duration,0,1)*width;
        void Text(string s,double x,double y,Brush b){var f=new FormattedText(s,System.Globalization.CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,new Typeface(Parallel.Font,FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal),10,b,VisualTreeHelper.GetDpi(this).PixelsPerDip);dc.DrawText(f,new Point(x,y));}
        var grid=new Pen(Parallel.Track,.7);var tick=new Pen(Parallel.Muted,1);var incidentPen=new Pen(Parallel.Warning,1.2);
        var colors=new[]{Parallel.Cpu,Parallel.Gpu,Parallel.Ram};var names=new[]{"CPU","GPU","RAM"};
        if(focus is long at&&at>=WindowStart&&at<=h.AsOfMs){double x=X(at);dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(22,229,200,144)),null,new Rect(Math.Max(left,x-4),top,Math.Min(8,right-Math.Max(left,x-4)),lane*3-8));dc.DrawLine(incidentPen,new Point(x,top-5),new Point(x,top+lane*3-7));IncidentVisible=true;}
        for(int i=0;i<3;i++)
        {
            double y=top+i*lane;Text(names[i],0,y+7,colors[i]);dc.DrawLine(grid,new Point(left,y),new Point(right,y));dc.DrawLine(grid,new Point(left,y+plotHeight),new Point(right,y+plotHeight));
            var pen=new Pen(colors[i],1.6);Point? prior=null;long priorTime=0;
            foreach(var p in h.Points)
            {
                ushort? v=i switch{0=>p.CpuPermille,1=>p.GpuPermille,_=>p.RamPermille};
                if(p.ElapsedMs<WindowStart||p.ElapsedMs>h.AsOfMs||v==null||v>1000){prior=null;continue;}
                var point=new Point(X(p.ElapsedMs),y+plotHeight-(double)v.Value/1000*plotHeight);
                if(prior is {} before&&!p.GapBefore&&p.ElapsedMs-priorTime<=2000){dc.DrawLine(pen,before,point);Segments++;}
                else{dc.DrawEllipse(colors[i],null,point,1.5,1.5);SampleDots++;}
                prior=point;priorTime=p.ElapsedMs;
            }
        }
        foreach(var e in h.Events.Where(e=>e.ElapsedMs>=WindowStart&&e.ElapsedMs<=h.AsOfMs))
        {double x=X(e.ElapsedMs);dc.DrawLine(e.Kind==R.EventKind.Incident?incidentPen:tick,new Point(x,top-5),new Point(x,top-1));EventTicks++;}
    }
}
