using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using WinNotch.Integration.Connect;
using Scope=WinNotch.Integration.Connect.DeferredPhoneSendQueue.VerifiedScope;

namespace WinNotch.Widgets;

// Detached, owner-injected inline view. No capsule production route is mounted.
internal sealed class ParallelConnectSendPage:StackPanel,IDisposable
{
    readonly IConnectSendViewOwner owner;
    readonly TimeProvider clock;
    readonly ComboBox peers=new(){MinHeight=32,MaxDropDownHeight=150};
    readonly StackPanel draft=new(),queue=new(),consentPanel=new();
    readonly TextBlock queueTitle=Line("",13,true);
    readonly TextBlock peerPlaceholder=Line("",12),intro=Line("",12),identity=Line("",11),warning=Line("",11),notice=Line("",11);
    readonly Button send,defer,decline,showIdentity;
    readonly Dictionary<Guid,Button> cancels=[];
    readonly Dictionary<Guid,TextBlock> states=[];
    SendViewSnapshot? shown;
    bool closed,busy,rebuilding,showingIdentity;
    int renderQueued;
    long? submittedDraftRevision;
    readonly Dictionary<Guid,long> submittedCancels=[];
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(1)};
    internal ComboBox Peers=>peers;
    internal Button Send=>send;
    internal Button Defer=>defer;
    internal Button Decline=>decline;
    internal Button Identity=>showIdentity;
    internal TextBlock IdentityText=>identity;
    internal TextBlock Warning=>warning;
    internal TextBlock Intro=>intro;
    internal IReadOnlyDictionary<Guid,Button> Cancels=>cancels;
    internal IReadOnlyDictionary<Guid,TextBlock> States=>states;
    internal int QueueBadge=>shown?.Queue.Count(x=>x.Phase is SendQueuePhase.Pending or SendQueuePhase.Ready or SendQueuePhase.Sending or SendQueuePhase.NeedsConfirmation)??0;
    static string T(string ru,string en)=>Ui.Pick(ru,en);
    static TextBlock Line(string value,double size=11,bool strong=false,Brush? color=null)=>new(){Text=value,FontFamily=Parallel.Font,
        FontSize=size,Foreground=color??(strong?Parallel.Ink:Parallel.Muted),FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal,
        TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,4)};
    static Border Card(UIElement content)=>new(){Child=content,Background=Parallel.Fill,CornerRadius=new(8),Padding=new(10),Margin=new(0,0,0,8)};
    static Button Action(string text,Action work,bool primary=false,bool danger=false)
    {
        var b=new Button{Content=text,MinHeight=30,FontFamily=Parallel.Font,FontSize=12,Padding=new(9,4,9,4),Margin=new(0,0,5,4),
            Background=primary?Parallel.Ink:Parallel.Fill,Foreground=primary?Brushes.Black:danger?Parallel.Danger:Parallel.Ink,
            BorderBrush=Brushes.Transparent,Cursor=Cursors.Hand};
        b.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");AutomationProperties.SetName(b,text);b.Click+=(_,_)=>work();return b;
    }
    static WrapPanel Actions(params Button[] items){var w=new WrapPanel{Margin=new(0,4,0,0)};foreach(var b in items)w.Children.Add(b);return w;}
    internal ParallelConnectSendPage(IConnectSendViewOwner owner,TimeProvider? clock=null)
    {
        this.owner=owner;this.clock=clock??TimeProvider.System;Parallel.ApplySystem(Resources);Margin=new(0,2,0,0);
        Children.Add(Line(T("Отправить на телефон","Send to phone"),14,true));Children.Add(consentPanel);consentPanel.Children.Add(intro);
        AutomationProperties.SetName(peers,T("Проверенный телефон","Verified phone"));peers.SelectionChanged+=(_,_)=>{if(!rebuilding){showingIdentity=false;Sync();}};
        peers.SetResourceReference(StyleProperty,"LinearSelect");peers.FontFamily=Parallel.Font;peers.FontSize=12;
        var peerField=new Grid();peerField.Children.Add(peers);peerPlaceholder.Text=T("Выберите телефон","Choose phone");
        peerPlaceholder.Margin=new(10,0,26,0);peerPlaceholder.VerticalAlignment=VerticalAlignment.Center;peerPlaceholder.IsHitTestVisible=false;peerField.Children.Add(peerPlaceholder);consentPanel.Children.Add(peerField);
        showIdentity=Action(T("Показать отпечаток","Show fingerprint"),()=>{showingIdentity=!showingIdentity;Sync();});
        consentPanel.Children.Add(showIdentity);consentPanel.Children.Add(identity);consentPanel.Children.Add(Card(draft));consentPanel.Children.Add(warning);
        warning.Foreground=Parallel.Warning;AutomationProperties.SetLiveSetting(warning,AutomationLiveSetting.Polite);
        send=Action(T("Отправить сейчас","Send now"),()=>_=ApproveAsync(false),true);
        defer=Action(T("В очередь на 30 мин","Queue for 30 min"),()=>_=ApproveAsync(true));
        decline=Action(T("Не отправлять","Do not send"),()=>_=DeclineAsync());
        consentPanel.Children.Add(Actions(send,defer,decline));Children.Add(notice);
        Children.Add(queueTitle);Children.Add(queue);
        owner.Changed+=Changed;timer.Tick+=(_,_)=>Sync();timer.Start();Render(owner.Snapshot);
    }
    SendPeerView? Selected=>(peers.SelectedItem as ComboBoxItem)?.Tag as SendPeerView;
    static bool Digest(string s)=>s.Length==64&&s.All(Uri.IsHexDigit);
    static bool Valid(SendPeerView? peer)=>peer!=null&&peer.PreviouslyVerified&&Digest(peer.ExactScope.PhoneDerSha256);
    static bool SameDraft(SendDraftView? a,SendDraftView? b)=>a!=null&&b!=null&&a.Nonce==b.Nonce&&a.ViewInstance==b.ViewInstance&&
        a.RouteRevision==b.RouteRevision&&a.ManifestSha256==b.ManifestSha256&&a.ShelfCopied==b.ShelfCopied&&a.Files.SequenceEqual(b.Files);
    bool ValidDraft(SendDraftView? d)=>d!=null&&d.Nonce!=Guid.Empty&&d.ViewInstance!=Guid.Empty&&d.RouteRevision>=0&&Digest(d.ManifestSha256)&&
        d.Files.Count is >0 and <=16&&d.Files.All(x=>!string.IsNullOrWhiteSpace(x.Id)&&x.Bytes>=0)&&d.Files.Select(x=>x.Id).Distinct(StringComparer.Ordinal).Count()==d.Files.Count;
    void Changed(SendViewSnapshot _)
    {
        if(System.Threading.Interlocked.Exchange(ref renderQueued,1)!=0)return;
        Dispatcher.BeginInvoke(new Action(()=>{System.Threading.Interlocked.Exchange(ref renderQueued,0);if(!closed)Render(owner.Snapshot);}),DispatcherPriority.Background);
    }
    void Render(SendViewSnapshot snapshot)
    {
        // Retain an immutable presentation snapshot, never a caller-owned mutable list.
        snapshot=snapshot with{Peers=Array.AsReadOnly(snapshot.Peers.ToArray()),Draft=snapshot.Draft is {} d0?d0 with{Files=Array.AsReadOnly(d0.Files.ToArray())}:null,
            Queue=Array.AsReadOnly(snapshot.Queue.Select(q=>q with{Files=Array.AsReadOnly(q.Files.ToArray())}).ToArray())};
        var prior=Selected;shown=snapshot;rebuilding=true;peers.Items.Clear();
        if(submittedDraftRevision!=snapshot.Revision)submittedDraftRevision=null;
        foreach(var nonce in submittedCancels.Where(x=>x.Value!=snapshot.Revision).Select(x=>x.Key).ToArray())submittedCancels.Remove(nonce);
        foreach(var p in snapshot.Peers.Where(Valid).GroupBy(p=>p.ExactScope).Where(g=>g.Count()==1).Select(g=>g.Single()))
        {
            var label=p.Label+(p.Reachable?T(" · в сети"," · online"):T(" · не в сети"," · offline"));
            var item=new ComboBoxItem{Tag=p,Content=label,Foreground=Parallel.Ink};AutomationProperties.SetName(item,label);
            peers.Items.Add(item);if(prior?.ExactScope==p.ExactScope)peers.SelectedItem=item;
        }
        rebuilding=false;if(Selected==null)showingIdentity=false;
        draft.Children.Clear();var d=snapshot.Draft;consentPanel.Visibility=d==null?Visibility.Collapsed:Visibility.Visible;
        queueTitle.Text=T("Очередь на этом ПК","Queue on this PC")+" · "+QueueBadge;
        draft.Children.Add(Line(d==null?T("Нет выбранных файлов","No selected files"):d.ShelfCopied?
            T("Копия на полке готова. Телефону пока ничего не отправлено.","Shelf copy ready. Nothing has been sent to the phone."):
            T("Файлы выбраны. Отправка ещё не разрешена.","Files selected. Sending is not yet approved."),12,true));
        if(d!=null)foreach(var f in d.Files.Take(16))draft.Children.Add(Line(f.Name+" · "+f.Bytes+" B"));
        queue.Children.Clear();cancels.Clear();states.Clear();
        if(snapshot.Queue.Count==0)queue.Children.Add(Line(T("Нет задач в очереди","No queued jobs")));
        foreach(var row in snapshot.Queue.Take(8))
        {
            var panel=new StackPanel();panel.Children.Add(Line(row.Label,12,true));
            var status=Line(Status(row),11,true,row.Phase==SendQueuePhase.NeedsConfirmation?Parallel.Warning:Parallel.Ink);states[row.Nonce]=status;
            panel.Children.Add(status);panel.Children.Add(Line(T("Срок: ","Expires: ")+row.ExpiresAt.ToLocalTime().ToString("HH:mm")));
            foreach(var item in row.Files.Take(16))panel.Children.Add(Line(item.File.Name+" · "+Item(item.State)));
            if(Cancellable(row.Phase)){var cancel=Action(T("Отменить","Cancel"),()=>_=CancelAsync(row),danger:true);cancels[row.Nonce]=cancel;panel.Children.Add(cancel);}
            queue.Children.Add(Card(panel));
        }
        Sync();
    }
    static bool Cancellable(SendQueuePhase p)=>p is SendQueuePhase.Pending or SendQueuePhase.Ready or SendQueuePhase.Sending;
    static string Item(SendItemPhase p)=>p switch {
        SendItemPhase.Acknowledged=>T("подтверждено телефоном","phone acknowledged"),SendItemPhase.Uncertain=>T("доставка не подтверждена","delivery uncertain"),
        SendItemPhase.Sending=>T("отправляется","sending"),SendItemPhase.NotSent=>T("не отправлено","not sent"),_=>T("ожидает","pending")};
    static string Status(SendQueueView q)=>q.Phase switch {
        SendQueuePhase.Pending=>T("Ожидает тот же проверенный телефон","Waiting for the same verified phone"),SendQueuePhase.Ready=>T("Готово к отправке","Ready for sending"),
        SendQueuePhase.Sending=>T("Отправляется","Sending"),SendQueuePhase.Acknowledged=>q.Files.Count>0&&q.Files.All(x=>x.State==SendItemPhase.Acknowledged)?T("Телефон подтвердил приём; сохранение не проверено","Phone acknowledged; saving not verified"):T("Нужна проверка статусов файлов","Review individual file status"),
        SendQueuePhase.NeedsConfirmation=>T("Нужна проверка; повтор не запустится автоматически","Review required; no automatic retry"),
        SendQueuePhase.Failed=>q.Files.Any(x=>x.State is SendItemPhase.Acknowledged or SendItemPhase.Uncertain)?T("Не завершено; проверьте статусы файлов","Not completed; check individual files"):T("Не отправлено","Not sent"),SendQueuePhase.Cancelled=>T("Отменено; проверьте статусы файлов","Cancelled; check individual files"),
        SendQueuePhase.Revoked=>T("Разрешение отозвано","Permission revoked"),SendQueuePhase.Expired=>T("Срок истёк; отправка остановлена","Expired; sending stopped"),_=>""};
    void Sync()
    {
        if(closed)return;var selected=Selected;bool selectedValid=Valid(selected);bool available=!busy&&submittedDraftRevision==null&&ValidDraft(shown?.Draft)&&selectedValid;
        send.IsEnabled=available&&selected!.Reachable;defer.IsEnabled=available;decline.IsEnabled=!busy&&submittedDraftRevision==null&&shown?.Draft!=null;
        peers.IsEnabled=!busy;peerPlaceholder.Visibility=selectedValid?Visibility.Collapsed:Visibility.Visible;showIdentity.IsEnabled=selectedValid;showIdentity.Content=showingIdentity?T("Скрыть отпечаток","Hide fingerprint"):T("Показать отпечаток","Show fingerprint");AutomationProperties.SetName(showIdentity,(string)showIdentity.Content);identity.Visibility=showingIdentity&&selectedValid?Visibility.Visible:Visibility.Collapsed;
        identity.Text=selectedValid?T("SHA-256 телефона: ","Phone SHA-256: ")+selected!.ExactScope.PhoneDerSha256:"";
        intro.Text=selectedValid?T("Выбран проверенный телефон. Проверьте отпечаток при сомнениях.","Verified phone selected. Check its fingerprint if unsure."):
            T("Выберите ранее проверенный телефон. Ничего не отправляется автоматически.","Choose a previously verified phone. Nothing sends automatically.");
        warning.Text=submittedDraftRevision!=null?T("Запрос принят к обработке. Ждём подтверждения состояния.","Request submitted; waiting for authoritative status."):available?T("Очередь хранится локально до 30 минут. Только тот же телефон и файлы; при изменении нужна новая проверка.",
            "Queue is local for up to 30 minutes. Same phone and files only; any change requires review."):
            T("Нет подтверждённой отправки. Копии на полке сохраняются.","No approved send. Shelf copies remain available.");
        foreach(var row in shown?.Queue??[])
        {
            // Expiry is local presentation only; never claim stopped until owner confirms.
            if(cancels.TryGetValue(row.Nonce,out var b))b.IsEnabled=!busy&&!submittedCancels.ContainsKey(row.Nonce);
            if(states.TryGetValue(row.Nonce,out var t))t.Text=Cancellable(row.Phase)&&row.ExpiresAt<=clock.GetUtcNow()?
                T("Срок истёк; ждём подтверждения остановки","Time limit reached; awaiting stop confirmation"):Status(row);
        }
    }
    internal async Task<bool> ApproveAsync(bool deferred)
    {
        var live=owner.Snapshot;var chosen=Selected;var d=shown?.Draft;
        if(closed||busy||submittedDraftRevision!=null||shown?.Revision!=live.Revision||!ValidDraft(d)||!SameDraft(d,live.Draft)||!Valid(chosen)||
            live.Peers.Count(p=>p==chosen)!=1||!deferred&&!chosen!.Reachable)return false;
        var proof=new SendApproval(shown.Revision,d!.Nonce,d.ViewInstance,d.RouteRevision,d.ManifestSha256,chosen!.ExactScope,
            Array.AsReadOnly(d.Files.Select(f=>f.Id).ToArray()),deferred,TimeSpan.FromMinutes(30));
        submittedDraftRevision=live.Revision;return await Run(()=>owner.ApproveAsync(proof));
    }
    internal Task<bool> CancelAsync(SendQueueView expected)
    {
        var live=owner.Snapshot;if(closed||busy||submittedCancels.ContainsKey(expected.Nonce)||shown?.Revision!=live.Revision||!Cancellable(expected.Phase)||
            live.Queue.Count(q=>q.Nonce==expected.Nonce&&q.ExactScope==expected.ExactScope&&q.Phase==expected.Phase)!=1)return Task.FromResult(false);
        submittedCancels[expected.Nonce]=live.Revision;return Run(()=>owner.CancelAsync(live.Revision,expected.Nonce,expected.ExactScope));
    }
    internal Task<bool> DeclineAsync()
    {
        var live=owner.Snapshot;var d=shown?.Draft;if(closed||busy||submittedDraftRevision!=null||shown?.Revision!=live.Revision||!SameDraft(d,live.Draft))return Task.FromResult(false);
        submittedDraftRevision=live.Revision;return Run(()=>owner.DeclineDraftAsync(live.Revision,d!.Nonce,d.ViewInstance,d.RouteRevision));
    }
    async Task<bool> Run(Func<Task> work)
    {
        busy=true;notice.Text="";Sync();try{await work();return true;}catch(Exception){notice.Text=T("Действие не подтверждено. Проверьте состояние очереди.","Action not confirmed. Check queue status.");return false;}
        finally{busy=false;if(!closed)Render(owner.Snapshot);}
    }
    public void Dispose(){if(closed)return;closed=true;timer.Stop();owner.Changed-=Changed;}
}
