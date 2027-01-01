using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Text;
using System.Linq;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using WinNotch.Integration.Connect;

namespace WinNotch.Widgets;

// Detached UI only. Controller owns admission, lease, validation, staging and
// no-overwrite publication; this surface never binds or reads a network/file.
internal sealed class ParallelConnectReceivePage : StackPanel, IDisposable
{
    readonly IConnectReceiveController controller;
    readonly IConnectSetupController? setupOwner;
    readonly Func<ConnectFile,string?> choosePath;
    readonly ComboBox networks=new(){MinHeight=32,MaxDropDownHeight=210};
    readonly Grid networkBox=new();
    readonly TextBlock networkPlaceholder=Wrap("",12);
    readonly Button refresh,start,stop,accept,decline,discard,confirmDiscard,cancelDiscard;
    readonly Button refreshSetup,installAddon,allowPermission,notNow,revokePermission,confirmRevoke,cancelRevoke;
    readonly Border setupCard,receiveCard;
    readonly StackPanel revokeConfirm=new();
    readonly TextBlock setupTitle=Wrap("",13,true),setupDetail=Wrap("",11),permissionStatus=Wrap("",12,true),scopeDetail=Wrap("",11),permissionHint=Wrap("",11);
    long? revokeRevision;
    readonly TextBlock status=Wrap("",13,true),detail=Wrap("",11),message=Wrap("",11),
        offerSender=Wrap("",12,true),offerIdentity=Wrap("",11),selection=Wrap("",11),
        readyHint=Wrap("",11),destination=Wrap("",11,false,Parallel.Ink);
    readonly StackPanel offerPanel=new(),offerFiles=new(),readyPanel=new(),readyFiles=new(),discardConfirm=new();
    readonly Dictionary<string,CheckBox> selections=new(StringComparer.Ordinal);
    readonly Dictionary<string,Button> saves=new(StringComparer.Ordinal),saveAs=new(StringComparer.Ordinal);
    readonly Dictionary<string,TextBox> names=new(StringComparer.Ordinal);
    readonly Dictionary<string,ReadyRow> rows=new(StringComparer.Ordinal);
    sealed record ReadyRow(ConnectFile File,TextBox Name,Button Save,Button SaveAs,TextBlock Hint,long Revision,string? Folder);
    readonly object readyGate=new();
    ConnectFile[] observedReady=[];
    string? observedFolder;
    long readyRevision,shownReadyRevision=-1;
    readonly DispatcherTimer countdown=new(){Interval=TimeSpan.FromSeconds(1)};
    ConnectSnapshot? view;
    ConnectOffer? shownOffer;
    ConnectFile[] shownReady=[];
    ConnectNicOption[] shownNetworks=[];
    bool closed,busy,rendering,discardArmed,pickerActive;
    int refreshQueued;
    Task? pending;
    string? notice;
    internal event Action? SectionHeightChanged;

    internal ComboBox Networks=>networks;
    internal Button RefreshButton=>refresh;
    internal Button RefreshSetupButton=>refreshSetup;
    internal Button InstallAddonButton=>installAddon;
    internal Button AllowPermissionButton=>allowPermission;
    internal Button NotNowButton=>notNow;
    internal Button RevokePermissionButton=>revokePermission;
    internal Button ConfirmRevokeButton=>confirmRevoke;
    internal Button CancelRevokeButton=>cancelRevoke;
    internal TextBlock SetupStatusText=>setupTitle;
    internal TextBlock PermissionStatusText=>permissionStatus;
    internal TextBlock PermissionScopeText=>scopeDetail;
    internal Border SetupCard=>setupCard;
    internal Button StartButton=>start;
    internal Button StopButton=>stop;
    internal Button AcceptButton=>accept;
    internal Button DeclineButton=>decline;
    internal Button DiscardButton=>discard;
    internal Button ConfirmDiscardButton=>confirmDiscard;
    internal Button CancelDiscardButton=>cancelDiscard;
    internal IReadOnlyDictionary<string,CheckBox> Selections=>selections;
    internal IReadOnlyDictionary<string,Button> SaveButtons=>saves;
    internal IReadOnlyDictionary<string,Button> SaveAsButtons=>saveAs;
    internal IReadOnlyDictionary<string,TextBox> SaveNames=>names;
    internal TextBlock DestinationText=>destination;
    internal TextBlock StatusText=>status;
    internal TextBlock DetailText=>detail;
    internal TextBlock MessageText=>message;
    internal bool Pending=>busy;
    internal bool IsChoosingPath=>pickerActive;
    internal Task CloseCompletion {get;private set;}=Task.CompletedTask;

    static string T(string ru,string en)=>Ui.Pick(ru,en);
    static TextBlock Wrap(string value,double size=12,bool bold=false,Brush? ink=null)
    {
        var label=Parallel.Text(value,size,ink??(bold?Parallel.Ink:Parallel.Muted),bold);
        label.TextWrapping=TextWrapping.Wrap;label.TextTrimming=TextTrimming.None;return label;
    }
    static string SizeLabel(long bytes)=> bytes<1024 ? $"{bytes} B" :
        (bytes<1024*1024 ? $"{bytes/1024d:0.#} KiB" : $"{bytes/(1024d*1024):0.##} MiB")+$" ({bytes} B)";
    static string FileDetails(ConnectFile f)=>SizeLabel(f.Size)+(f.Sha256!=null?"\nSHA-256: "+f.Sha256:"");
    bool LeaseExpired=>view?.LeaseExpiresAt is {} expires&&expires<=DateTimeOffset.UtcNow;
    static Button ActionButton(string caption,Action action,bool primary=false,bool danger=false)
    {
        var b=new Button{Content=caption,MinHeight=30,FontFamily=Parallel.Font,FontSize=12,
            Padding=new(10,4,10,4),Margin=new(0,0,6,5),Background=primary?Parallel.Ink:Parallel.Fill,
            Foreground=primary?Brushes.Black:danger?Parallel.Danger:Parallel.Ink,
            BorderBrush=Brushes.Transparent,Cursor=Cursors.Hand};
        b.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");
        AutomationProperties.SetName(b,caption);b.Click+=(_,_)=>action();return b;
    }
    static Border Card(UIElement content)=>new(){Child=content,Background=Parallel.Fill,
        CornerRadius=new(8),Padding=new(10),Margin=new(0,0,0,8)};
    static WrapPanel Actions(params Button[] buttons)
    {
        var line=new WrapPanel{Margin=new(0,8,0,0)};
        foreach(var b in buttons)line.Children.Add(b);return line;
    }
    static TextBlock Heading(string name)=>Wrap(name,14,true);

    internal ParallelConnectReceivePage(IConnectReceiveController controller,Func<ConnectFile,string?>? savePath=null)
    {
        this.controller=controller;setupOwner=controller as IConnectSetupController;choosePath=savePath??ChooseSavePath;
        Parallel.ApplySystem(Resources);
        System.Windows.Documents.TextElement.SetFontFamily(this,Parallel.Font);
        Margin=new(0,2,0,0);
        Children.Add(Heading(T("Получение с телефона","Receive from phone")));
        var lead=Wrap(T("Выберите доверенную частную сеть. Приём начинается только по вашей команде.",
            "Choose a trusted private network. Receiving starts only when you request it."),11.5);
        lead.Margin=new(0,3,0,10);Children.Add(lead);
        var setupPanel=new StackPanel();
        setupPanel.Children.Add(setupTitle);setupDetail.Margin=new(0,3,0,7);setupPanel.Children.Add(setupDetail);
        permissionStatus.Margin=new(0,4,0,3);setupPanel.Children.Add(permissionStatus);
        scopeDetail.Margin=new(0,0,0,5);setupPanel.Children.Add(scopeDetail);
        permissionHint.Margin=new(0,0,0,3);setupPanel.Children.Add(permissionHint);
        AutomationProperties.SetLiveSetting(setupTitle,AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(permissionStatus,AutomationLiveSetting.Polite);
        refreshSetup=ActionButton(T("Обновить статус","Refresh status"),()=>_=RunSetupAsync(SetupCommand.Refresh));
        installAddon=ActionButton(T("Установить дополнение","Install add-on"),()=>_=RunSetupAsync(SetupCommand.Install),true);
        allowPermission=ActionButton(T("Разрешить частную сеть","Allow private network"),()=>_=RunSetupAsync(SetupCommand.Allow),true);
        notNow=ActionButton(T("Не сейчас","Not now"),()=>_=RunSetupAsync(SetupCommand.Decline));
        revokePermission=ActionButton(T("Отозвать доступ","Revoke access"),()=>
        {
            if(revokePermission?.IsEnabled==true&&view?.Setup is {} current){revokeRevision=current.Revision;SyncActions();SectionHeightChanged?.Invoke();}
        },danger:true);
        setupPanel.Children.Add(Actions(installAddon,allowPermission,notNow,revokePermission,refreshSetup));
        revokeConfirm.Children.Add(Wrap(T("Остановить приём и отозвать доступ? Уже полученные временные файлы останутся.",
            "Stop receiving and revoke access? Already received staged files will remain."),11,false,Parallel.Warning));
        confirmRevoke=ActionButton(T("Отозвать доступ","Revoke access"),()=>_=RunSetupAsync(SetupCommand.Revoke),danger:true);
        cancelRevoke=ActionButton(T("Отмена","Cancel"),()=>{revokeRevision=null;SyncActions();SectionHeightChanged?.Invoke();});
        revokeConfirm.Children.Add(Actions(confirmRevoke,cancelRevoke));setupPanel.Children.Add(revokeConfirm);
        setupCard=Card(setupPanel);Children.Add(setupCard);
        var intro=new StackPanel();
        intro.Children.Add(status);detail.Margin=new(0,3,0,8);intro.Children.Add(detail);
        AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
        AutomationProperties.SetName(networks,T("Частная сеть","Private network"));
        networks.SetResourceReference(StyleProperty,"LinearSelect");
        networks.FontFamily=Parallel.Font;networks.FontSize=12;
        networks.SelectionChanged+=(_,_)=>{if(!rendering){SyncActions();SectionHeightChanged?.Invoke();}};
        networkBox.Children.Add(networks);
        networkPlaceholder.Text=T("Выберите частную сеть","Select a private network");
        networkPlaceholder.Margin=new(10,0,28,0);networkPlaceholder.VerticalAlignment=VerticalAlignment.Center;
        networkPlaceholder.IsHitTestVisible=false;networkBox.Children.Add(networkPlaceholder);intro.Children.Add(networkBox);
        refresh=ActionButton(T("Обновить сети","Refresh networks"),()=>{if(refresh?.IsEnabled==true)_=RunAsync(()=>controller.RefreshInterfacesAsync());});
        start=ActionButton(T("Начать приём","Start receiving"),()=>_=StartAsync(),true);
        stop=ActionButton(T("Остановить","Stop receiving"),()=>{if(stop?.IsEnabled==true)_=RunAsync(()=>controller.StopAsync());},danger:true);
        intro.Children.Add(Actions(refresh,start,stop));receiveCard=Card(intro);Children.Add(receiveCard);

        offerPanel.Children.Add(Heading(T("Входящие файлы","Incoming offer")));
        offerSender.Margin=new(0,5,0,0);offerPanel.Children.Add(offerSender);
        offerIdentity.Margin=new(0,3,0,8);offerPanel.Children.Add(offerIdentity);
        offerPanel.Children.Add(offerFiles);
        selection.Margin=new(0,4,0,0);offerPanel.Children.Add(selection);
        accept=ActionButton(T("Принять выбранные","Accept selected"),()=>_=DecideAsync(false),true);
        decline=ActionButton(T("Отклонить все","Decline all"),()=>_=DecideAsync(true),danger:true);
        offerPanel.Children.Add(Actions(accept,decline));Children.Add(Card(offerPanel));

        readyPanel.Children.Add(Heading(T("Полученные файлы","Received files")));
        readyHint.Margin=new(0,3,0,5);readyPanel.Children.Add(readyHint);
        destination.Margin=new(0,0,0,8);readyPanel.Children.Add(destination);readyPanel.Children.Add(readyFiles);
        discard=ActionButton(T("Удалить несохранённые","Discard unsaved"),()=>{discardArmed=true;SyncActions();SectionHeightChanged?.Invoke();},danger:true);
        readyPanel.Children.Add(Actions(discard));
        discardConfirm.Children.Add(Wrap(T("Удалить все несохранённые файлы? Это нельзя отменить.",
            "Discard all unsaved files? This cannot be undone."),11,false,Parallel.Warning));
        confirmDiscard=ActionButton(T("Удалить файлы","Discard files"),()=>_=DiscardAsync(),danger:true);
        cancelDiscard=ActionButton(T("Отмена","Cancel"),()=>{discardArmed=false;SyncActions();SectionHeightChanged?.Invoke();});
        discardConfirm.Children.Add(Actions(confirmDiscard,cancelDiscard));readyPanel.Children.Add(discardConfirm);
        Children.Add(Card(readyPanel));
        message.Margin=new(0,3,0,5);AutomationProperties.SetLiveSetting(message,AutomationLiveSetting.Polite);
        Children.Add(message);

        controller.Changed+=Changed;
        countdown.Tick+=(_,_)=>{RefreshStatus();SyncActions();};
        Loaded+=(_,_)=>{if(!closed)countdown.Start();};
        Unloaded+=(_,_)=>countdown.Stop();
        Render(controller.Snapshot);
    }

    // Never call a focus API in response to a peer event. Coalesce queued
    // notifications and read the authoritative current immutable snapshot.
    void Changed(ConnectSnapshot next)
    {
        ObserveReady(next);
        if(Interlocked.Exchange(ref refreshQueued,1)!=0)return;
        Dispatcher.BeginInvoke(new Action(()=>
        {
            Interlocked.Exchange(ref refreshQueued,0);
            if(!closed)Render(controller.Snapshot);
        }),DispatcherPriority.Background);
    }
    void ObserveReady(ConnectSnapshot snapshot)
    {
        lock(readyGate)
        {
            if(observedReady.SequenceEqual(snapshot.Ready)&&string.Equals(observedFolder,snapshot.ExportFolder,StringComparison.Ordinal))return;
            observedReady=snapshot.Ready.ToArray();observedFolder=snapshot.ExportFolder;readyRevision++;
        }
    }
    long ReadyRevision{get{lock(readyGate)return readyRevision;}}
    static bool SameOffer(ConnectOffer? a,ConnectOffer? b)=>
        a==null?b==null:b!=null&&a.OfferId==b.OfferId&&a.Alias==b.Alias&&a.Peer==b.Peer&&
        a.Fingerprint==b.Fingerprint&&a.Files.SequenceEqual(b.Files);

    void Render(ConnectSnapshot snapshot)
    {
        if(closed)return;
        ObserveReady(snapshot);
        rendering=true;
        try
        {
            view=snapshot;
            var eligible=snapshot.Error=="interfaces-restart-required"?Array.Empty<ConnectNicOption>():snapshot.Interfaces;
            if(!shownNetworks.SequenceEqual(eligible))
            {
                var old=(networks.SelectedItem as ComboBoxItem)?.Tag as ConnectNicOption;
                shownNetworks=eligible.ToArray();networks.Items.Clear();
                foreach(var option in shownNetworks)
                {
                    var name=$"{option.Label}  ·  {option.Address}";
                    var item=new ComboBoxItem{Tag=option,Content=Wrap(name,12,false,Parallel.Ink)};
                    AutomationProperties.SetName(item,name);networks.Items.Add(item);
                }
                // No default NIC. Preserve only the exact previously selected
                // current option, never infer from a label or interface index.
                networks.SelectedItem=networks.Items.OfType<ComboBoxItem>().FirstOrDefault(i=>Equals(i.Tag,old));
            }
            if(!SameOffer(shownOffer,snapshot.Offer))
            {
                shownOffer=snapshot.Offer;offerFiles.Children.Clear();selections.Clear();
                if(shownOffer is { } offer)
                {
                    offerSender.Text=T("Отправитель (не проверен): ","Sender (unverified): ")+offer.Alias;
                    offerIdentity.Text=T("Адрес: ","Address: ")+offer.Peer+
                        "\n"+T("Отпечаток SHA-256: ","SHA-256 fingerprint: ")+offer.Fingerprint;
                    foreach(var f in offer.Files)
                    {
                        var content=new StackPanel();
                        content.Children.Add(Wrap(f.Name,12,false,Parallel.Ink));
                        content.Children.Add(Wrap(FileDetails(f),10.5));
                        var box=new CheckBox{Content=content,IsChecked=false,Foreground=Parallel.Ink,Margin=new(0,4,0,4),
                            Cursor=Cursors.Hand,VerticalContentAlignment=VerticalAlignment.Center};
                        box.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");
                        AutomationProperties.SetName(box,f.Name+" · "+FileDetails(f));
                        box.Checked+=(_,_)=>SyncActions();box.Unchecked+=(_,_)=>SyncActions();
                        selections.Add(f.Id,box);offerFiles.Children.Add(box);
                    }
                }
            }
            if(shownReadyRevision!=ReadyRevision||!shownReady.SequenceEqual(snapshot.Ready))
            {
                shownReadyRevision=ReadyRevision;shownReady=snapshot.Ready.ToArray();
                readyFiles.Children.Clear();saves.Clear();saveAs.Clear();names.Clear();rows.Clear();discardArmed=false;
                foreach(var f in shownReady)BuildReadyRow(f,shownReadyRevision,snapshot.ExportFolder);
            }
            RefreshStatus();SyncActions();
        }
        finally{rendering=false;}
        SectionHeightChanged?.Invoke();
    }
    void BuildReadyRow(ConnectFile file,long version,string? folder)
    {
        var row=new StackPanel{Margin=new(0,4,0,9)};
        row.Children.Add(Wrap(file.Name,12,true,Parallel.Ink));row.Children.Add(Wrap(FileDetails(file),10.5));
        var label=Wrap(T("Имя для сохранения","Save filename"),11);label.Margin=new(0,7,0,3);row.Children.Add(label);
        var name=new TextBox{Text=ValidBasename(file.Name)?file.Name:"received-file",MaxLength=180,MinHeight=30,
            Padding=new(8,3,8,3),FontFamily=Parallel.Font,FontSize=12,VerticalContentAlignment=VerticalAlignment.Center};
        name.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");
        AutomationProperties.SetName(name,T("Имя для сохранения: ","Save filename: ")+file.Name);row.Children.Add(name);
        var hint=Wrap("",10.5);hint.Margin=new(0,3,0,0);row.Children.Add(hint);
        ReadyRow? current=null;
        var save=ActionButton(T("Сохранить","Save"),()=>{if(current!=null)_=SaveInlineAsync(current);},true);
        var picker=ActionButton(T("Сохранить как…","Save as…"),()=>{if(current!=null)_=SaveAsAsync(current);});
        AutomationProperties.SetName(save,T("Сохранить: ","Save: ")+file.Name);
        AutomationProperties.SetName(picker,T("Сохранить как: ","Save as: ")+file.Name);
        current=new(file,name,save,picker,hint,version,folder);
        rows.Add(file.Id,current);saves.Add(file.Id,save);saveAs.Add(file.Id,picker);names.Add(file.Id,name);
        name.TextChanged+=(_,_)=>{if(ReferenceEquals(rows.GetValueOrDefault(file.Id),current)){SyncActions();SectionHeightChanged?.Invoke();}};
        row.Children.Add(Actions(save,picker));readyFiles.Children.Add(row);
    }
    void RefreshStatus()
    {
        if(closed||view is not {} snapshot)return;
        status.Text=snapshot.State switch
        {
            ConnectReceiveState.Starting=>T("Запуск приёма…","Starting receiver…"),
            ConnectReceiveState.Receiving when LeaseExpired=>T("Время приёма истекло","Receive lease expired"),
            ConnectReceiveState.Receiving=>T("Приём включён","Receiving enabled"),
            ConnectReceiveState.Stopping=>T("Остановка…","Stopping…"),
            ConnectReceiveState.StoppedWithFiles when snapshot.Ready.Count==0=>T("Приём остановлен","Receiver stopped"),
            ConnectReceiveState.StoppedWithFiles=>T("Приём остановлен · файлы сохранены временно","Receiver stopped · files staged"),
            ConnectReceiveState.Error=>T("Приём недоступен","Receiver unavailable"),
            _=>T("Приём выключен","Receiving off")
        };
        status.Foreground=snapshot.State==ConnectReceiveState.Receiving?(LeaseExpired?Parallel.Warning:Parallel.Positive):
            snapshot.State==ConnectReceiveState.Error?Parallel.Danger:Parallel.Ink;
        string next=snapshot.Error=="interfaces-restart-required"?
            T("Обновление сети недоступно до перезапуска WinNotch.","Network refresh is unavailable until WinNotch is restarted."):snapshot.State switch
        {
            ConnectReceiveState.Receiving when LeaseExpired=>T("Дождитесь остановки или остановите приём вручную.","Wait for the receiver to stop, or stop it manually."),
            ConnectReceiveState.Receiving when snapshot.LeaseExpiresAt is {} expires=>
                T("Осталось: ","Time left: ")+TimeRemaining(expires)+" · "+
                T("Новые файлы требуют подтверждения.","New offers require approval."),
            ConnectReceiveState.Receiving=>T("Новые файлы требуют подтверждения.","New offers require approval."),
            ConnectReceiveState.Starting or ConnectReceiveState.Stopping=>T("Подождите завершения операции.","Wait for the current operation."),
            ConnectReceiveState.StoppedWithFiles=>T("Сохраните нужные файлы или удалите их.","Save the files you need or discard them."),
            ConnectReceiveState.Error when snapshot.Error is "recovery-blocked" or "package-cleanup-blocked" or "package-cleanup-locked"=>T(
                "Повторный запуск заблокирован, пока безопасная очистка не подтверждена.","Restart is blocked until safe cleanup is verified."),
            ConnectReceiveState.Error=>T("Проверьте сеть и обновите список. Файлы не принимаются автоматически.","Check the network and refresh the list. Files are never accepted automatically."),
            _ when shownNetworks.Length==0=>T("Обновите список. Нужна активная частная сеть; VPN, профиль сети Windows или ограничения маршрута могут помешать обнаружению.","Refresh the list. An active private network is required; VPN routing, Windows network profile or route restrictions may affect discovery."),
            _=>T("Выберите одну частную сеть для приёма.","Select one private network for receiving.")
        };
        detail.Text=next;
        if(snapshot.State==ConnectReceiveState.Receiving&&!LeaseExpired&&snapshot.ReceiveEndpoint is {} endpoint)
            detail.Text+="\n"+T("Адрес для подключения: ","Connect endpoint: ")+endpoint;
        if(snapshot.State==ConnectReceiveState.Receiving&&!LeaseExpired&&snapshot.ReceiverFingerprint is {} receiverPin)
            detail.Text+="\n"+T("Отпечаток получателя SHA-256: ","Receiver SHA-256 fingerprint: ")+receiverPin;
        if(snapshot.State==ConnectReceiveState.Receiving&&!LeaseExpired&&snapshot.Offer==null&&snapshot.Ready.Count==0)
            detail.Text+="\n"+T("Не найдено на телефоне? Проверьте одну частную сеть на обоих устройствах, VPN и локальные сетевые разрешения.","Not visible on the phone? Check that both devices use the same private network, VPN routing and local-network permissions.");
        readyHint.Text=T("Файлы находятся во временном хранилище. Сохранение не заменяет существующие файлы.",
            "Files are staged locally. Saving does not replace existing files.")+
            (snapshot.ExportFolder!=null?"\n"+T("В тестовой версии доступна только выделенная папка экспорта.",
                "This test receiver can save only to its dedicated export folder."):"");
        destination.Text=snapshot.ExportFolder is {} folder&&ValidFolder(folder)?T("Папка назначения: ","Destination folder: ")+folder:
            T("Папка назначения не подтверждена. Сохранение отключено.","Destination folder not verified. Saving is disabled.");
    }
    static string TimeRemaining(DateTimeOffset expires)
    {
        var remaining=expires-DateTimeOffset.UtcNow;
        return remaining<=TimeSpan.Zero?"00:00":$"{(int)remaining.TotalMinutes:00}:{remaining.Seconds:00}";
    }
    static bool ScopeValid(ConnectSetupSnapshot setup,ConnectPermissionScope? scope)=>scope!=null&&
        setup.Addon==ConnectAddonState.Verified&&!string.IsNullOrWhiteSpace(setup.VerifiedVersion)&&
        string.Equals(scope.HelperVersion,setup.VerifiedVersion,StringComparison.Ordinal)&&scope.PrivateOnly&&scope.TcpPort==53317&&
        !string.IsNullOrWhiteSpace(scope.Interface.Id)&&!string.IsNullOrWhiteSpace(scope.Interface.Address)&&
        !string.IsNullOrWhiteSpace(scope.LocalPrefix)&&!string.IsNullOrWhiteSpace(scope.RemoteScope)&&!string.IsNullOrWhiteSpace(scope.HelperPath);
    ConnectNicOption? SelectedNetwork=>(networks.SelectedItem as ComboBoxItem)?.Tag as ConnectNicOption;
    static ConnectPermissionScope? RequestScope(ConnectSetupSnapshot setup,ConnectNicOption? selected)
    {
        if(selected==null||setup.RequestScopes==null)return null;
        var matches=setup.RequestScopes.Where(s=>s.Interface==selected&&ScopeValid(setup,s)).Take(2).ToArray();
        return matches.Length==1?matches[0]:null;
    }
    bool VerifiedGrant(ConnectSnapshot snapshot)=>setupOwner==null||snapshot.Setup is {Permission:ConnectPermissionState.Granted} setup&&ScopeValid(setup,setup.GrantedScope)&&snapshot.Interfaces.Contains(setup.GrantedScope!.Interface);
    bool SetupAllowsStart(ConnectSnapshot snapshot,ConnectNicOption? selected)=>setupOwner==null||
        selected!=null&&snapshot.Interfaces.Contains(selected)&&snapshot.Setup is {Permission:ConnectPermissionState.Granted} setup&&ScopeValid(setup,setup.GrantedScope)&&setup.GrantedScope!.Interface==selected;
    enum SetupCommand { Refresh,Install,Allow,Decline,Revoke }
    void PresentSetup(ConnectSnapshot snapshot,bool allowed)
    {
        setupCard.Visibility=setupOwner!=null?Visibility.Visible:Visibility.Collapsed;
        if(setupOwner==null){receiveCard.Visibility=Visibility.Visible;return;}
        var setup=snapshot.Setup;var selected=SelectedNetwork;
        bool verified=setup?.Addon==ConnectAddonState.Verified&&!string.IsNullOrWhiteSpace(setup.VerifiedVersion);
        bool idle=snapshot.State is ConnectReceiveState.Off or ConnectReceiveState.Error;
        bool active=snapshot.State is ConnectReceiveState.Starting or ConnectReceiveState.Receiving or ConnectReceiveState.Stopping;
        receiveCard.Visibility=verified||active?Visibility.Visible:Visibility.Collapsed;
        setupTitle.Text=setup?.Addon switch
        {
            ConnectAddonState.Unavailable=>T("Дополнение пока недоступно","Add-on unavailable"),
            ConnectAddonState.Missing=>T("Дополнение не установлено","Add-on not installed"),
            ConnectAddonState.Installing=>T("Установка дополнения: ожидание","Installing add-on…"),
            ConnectAddonState.Verified when verified=>T("Дополнение проверено · ","Add-on verified · ")+setup!.VerifiedVersion,
            ConnectAddonState.Refused=>T("Дополнение не прошло проверку","Add-on verification failed"),
            ConnectAddonState.InstallFailed=>T("Установка не подтверждена","Installation not confirmed"),
            _=>T("Статус дополнения не подтверждён","Add-on status not verified")
        };
        setupDetail.Text=setup?.Addon switch
        {
            ConnectAddonState.Unavailable=>T("Доверенный выпуск ещё недоступен. Приём не может быть включён.","A trusted release is not available yet. Receiving cannot be enabled."),
            ConnectAddonState.Missing=>T("Для передачи файлов нужно отдельное проверенное дополнение. Установка не запускает приём.","File transfer needs a verified add-on. Installing it does not start receiving."),
            ConnectAddonState.Installing=>T("Дождитесь подтверждения установки. Приём выключен.","Wait for installation verification. Receiving is off."),
            ConnectAddonState.Refused or ConnectAddonState.InstallFailed=>T("Приём и запрос доступа заблокированы до проверки установленного дополнения.","Receiving and permission requests are blocked until the installed add-on is verified."),
            _ when verified=>T("Установка, разрешение сети и запуск приёма — три отдельные действия.","Installation, network permission and starting receiving are separate actions."),
            _=>T("Не удалось подтвердить состояние. Приём не запускается.","The state could not be verified. Receiving will not start.")
        };
        var requested=setup!=null?RequestScope(setup,selected):null;
        var grant=setup?.Permission==ConnectPermissionState.Granted&&ScopeValid(setup,setup.GrantedScope)&&snapshot.Interfaces.Contains(setup.GrantedScope!.Interface)?setup.GrantedScope:null;
        bool matchesGrant=grant!=null&&selected==grant.Interface;
        permissionStatus.Visibility=verified||setup?.CanRevokePermission==true?Visibility.Visible:Visibility.Collapsed;
        permissionStatus.Text=setup?.Permission switch
        {
            ConnectPermissionState.Requesting=>T("Ожидаем подтверждения разрешения","Waiting for permission confirmation"),
            ConnectPermissionState.Revoking=>T("Отзыв доступа: ожидание подтверждения","Waiting for access revocation confirmation"),
            ConnectPermissionState.Revoked=>T("Доступ отозван","Access revoked"),
            ConnectPermissionState.Denied=>T("Доступ не предоставлен","Access not granted"),
            ConnectPermissionState.Failed=>T("Изменение доступа не подтверждено","Permission change not verified"),
            ConnectPermissionState.Granted when grant==null=>T("Область разрешения не подтверждена","Permission scope not verified"),
            ConnectPermissionState.Granted when selected!=null&&!matchesGrant=>T("Разрешение для другой сети","Permission is for another network"),
            ConnectPermissionState.Granted when active=>T("Частная сеть разрешена","Private network allowed"),
            ConnectPermissionState.Granted=>T("Частная сеть разрешена · приём выключен","Private network allowed · receiving off"),
            ConnectPermissionState.NotGranted=>T("Нет разрешения на частную сеть","Private-network permission not granted"),
            _=>T("Статус разрешения не подтверждён","Permission status not verified")
        };
        permissionStatus.Foreground=grant!=null&&(selected==null||matchesGrant)?Parallel.Positive:Parallel.Ink;
        bool relevantRequest=requested!=null&&(setup?.Permission==ConnectPermissionState.Requesting||idle&&snapshot.Ready.Count==0&&setup?.CanRequestPermission==true&&
            setup.Permission is ConnectPermissionState.NotGranted or ConnectPermissionState.Denied or ConnectPermissionState.Revoked or ConnectPermissionState.Failed);
        var shownScope=grant??(relevantRequest?requested:null);
        scopeDetail.Visibility=shownScope!=null&&permissionStatus.Visibility==Visibility.Visible?Visibility.Visible:Visibility.Collapsed;
        scopeDetail.Text=shownScope==null?"":
            T("Интерфейс: ","Interface: ")+shownScope.Interface.Label+" · "+shownScope.Interface.Address+" ("+shownScope.Interface.Id+")\n"+
            T("Локальная сеть: ","Local prefix: ")+shownScope.LocalPrefix+"\n"+T("Удалённая область: ","Remote scope: ")+shownScope.RemoteScope+"\n"+
            T("Только частная сеть · TCP 53317","Private profile only · TCP 53317")+"\n"+T("Проверенное дополнение: ","Verified helper: ")+shownScope.HelperPath+" · "+shownScope.HelperVersion;
        permissionHint.Text=grant!=null?
            T("Доступ сохраняется до отзыва или удаления дополнения; сам по себе он не запускает приём.","Permission persists until revoked or uninstalled; it does not start receiving."):
            setup?.Permission==ConnectPermissionState.Requesting?T("Дождитесь подтверждения разрешения Windows.","Wait for Windows permission confirmation."):
            relevantRequest?T("Windows может показать системный запрос разрешения. Это не включает приём; его нужно запустить отдельно.","Windows may show a system permission or elevation prompt. This does not start receiving; start it separately."):
            snapshot.Ready.Count>0?T("Сохраните или удалите полученные файлы перед новым приёмом.","Save or discard staged files before receiving again."):
            verified?T("Выберите частную сеть и проверьте область разрешения.","Choose a private network and verify the permission scope."):"";
        permissionHint.Visibility=permissionHint.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
        bool transitioning=setup?.Addon==ConnectAddonState.Installing||setup?.Permission is ConnectPermissionState.Requesting or ConnectPermissionState.Revoking;
        if(revokeRevision!=setup?.Revision)revokeRevision=null;
        bool revokingConfirmed=revokeRevision.HasValue;
        bool canTransact=idle&&snapshot.Error is not("recovery-blocked" or "package-cleanup-blocked" or "package-cleanup-locked" or "interfaces-restart-required");
        bool canInstall=setup?.CanInstall==true&&setup.Addon is ConnectAddonState.Missing or ConnectAddonState.Refused or ConnectAddonState.InstallFailed&&canTransact&&snapshot.Ready.Count==0;
        bool canAsk=verified&&setup?.CanRequestPermission==true&&requested!=null&&canTransact&&snapshot.Ready.Count==0&&
            setup.Permission is ConnectPermissionState.NotGranted or ConnectPermissionState.Denied or ConnectPermissionState.Revoked or ConnectPermissionState.Failed;
        bool canRevoke=setup?.CanRevokePermission==true&&!transitioning&&snapshot.State!=ConnectReceiveState.Stopping;
        installAddon.Content=setup?.Addon==ConnectAddonState.Refused?T("Переустановить дополнение","Repair add-on"):
            setup?.Addon==ConnectAddonState.InstallFailed?T("Повторить установку","Retry install"):T("Установить дополнение","Install add-on");
        AutomationProperties.SetName(installAddon,installAddon.Content.ToString());
        allowPermission.Content=setup?.Permission is ConnectPermissionState.Denied or ConnectPermissionState.Failed?T("Повторить запрос","Request again"):T("Разрешить частную сеть","Allow private network");
        AutomationProperties.SetName(allowPermission,allowPermission.Content.ToString());
        void ActionState(Button b,bool visible,bool enabled){b.Visibility=visible?Visibility.Visible:Visibility.Collapsed;b.IsEnabled=visible&&enabled;}
        ActionState(refreshSetup,setup!=null,allowed&&!transitioning&&!active&&!revokingConfirmed);
        ActionState(installAddon,canInstall,allowed&&!transitioning&&!revokingConfirmed);
        ActionState(allowPermission,canAsk,allowed&&!transitioning&&!revokingConfirmed);
        ActionState(notNow,canAsk&&setup?.Permission!=ConnectPermissionState.Denied,allowed&&!transitioning&&!revokingConfirmed);
        ActionState(revokePermission,canRevoke&&!revokingConfirmed,allowed);
        revokeConfirm.Visibility=canRevoke&&revokingConfirmed?Visibility.Visible:Visibility.Collapsed;
        confirmRevoke.IsEnabled=allowed&&canRevoke&&revokingConfirmed;cancelRevoke.IsEnabled=allowed&&revokingConfirmed;
    }
    Task<bool> RunSetupAsync(SetupCommand command)
    {
        if(setupOwner is not {} owner||view?.Setup is not {} shown||controller.Snapshot.Setup is not {} live||shown.Revision!=live.Revision)return Task.FromResult(false);
        var selected=SelectedNetwork;
        switch(command)
        {
            case SetupCommand.Refresh when refreshSetup.IsEnabled:return RunAsync(()=>owner.RefreshSetupAsync(live.Revision));
            case SetupCommand.Install when installAddon.IsEnabled:return RunAsync(()=>owner.InstallAddonAsync(live.Revision));
            case SetupCommand.Allow when allowPermission.IsEnabled&&selected!=null&&RequestScope(live,selected)!=null&&controller.Snapshot.Interfaces.Contains(selected):
                return RunAsync(()=>owner.RequestPrivatePermissionAsync(live.Revision,selected));
            case SetupCommand.Decline when notNow.IsEnabled&&selected!=null&&RequestScope(live,selected)!=null&&controller.Snapshot.Interfaces.Contains(selected):
                return RunAsync(()=>owner.DeclinePrivatePermissionAsync(live.Revision,selected));
            case SetupCommand.Revoke when confirmRevoke.IsEnabled&&revokeRevision==live.Revision:
                revokeRevision=null;return RunAsync(()=>owner.RevokePrivatePermissionAsync(live.Revision));
            default:return Task.FromResult(false);
        }
    }
    void SyncActions()
    {
        if(view is not {} snapshot)return;
        bool idle=snapshot.State is ConnectReceiveState.Off or ConnectReceiveState.Error;
        bool canRestart=idle&&snapshot.Error is not("recovery-blocked" or "package-cleanup-blocked" or "package-cleanup-locked" or "interfaces-restart-required");
        bool receiving=snapshot.State==ConnectReceiveState.Receiving;
        bool stopped=snapshot.State==ConnectReceiveState.StoppedWithFiles;
        bool allowed=!closed&&!busy;
        PresentSetup(snapshot,allowed);
        bool verifiedAddon=setupOwner==null||snapshot.Setup is {Addon:ConnectAddonState.Verified} currentSetup&&!string.IsNullOrWhiteSpace(currentSetup.VerifiedVersion);
        bool setupTransition=setupOwner!=null&&(snapshot.Setup?.Addon==ConnectAddonState.Installing||snapshot.Setup?.Permission is ConnectPermissionState.Requesting or ConnectPermissionState.Revoking);
        bool transportReady=verifiedAddon&&!setupTransition&&!revokeRevision.HasValue;
        bool hasOffer=snapshot.Offer!=null&&SameOffer(shownOffer,snapshot.Offer);
        bool hasReady=shownReady.Length>0;
        var count=selections.Values.Count(b=>b.IsChecked==true);
        networkBox.Visibility=idle?Visibility.Visible:Visibility.Collapsed;
        networkPlaceholder.Visibility=networks.SelectedItem==null?Visibility.Visible:Visibility.Collapsed;
        networks.IsEnabled=allowed&&canRestart&&transportReady;
        refresh.Visibility=idle?Visibility.Visible:Visibility.Collapsed;refresh.IsEnabled=allowed&&canRestart&&transportReady;
        start.Visibility=idle&&(setupOwner==null||SetupAllowsStart(snapshot,SelectedNetwork))?Visibility.Visible:Visibility.Collapsed;
        start.IsEnabled=allowed&&canRestart&&transportReady&&!hasReady&&SelectedNetwork!=null&&SetupAllowsStart(snapshot,SelectedNetwork);
        stop.Visibility=receiving||snapshot.State==ConnectReceiveState.Starting?Visibility.Visible:Visibility.Collapsed;
        stop.IsEnabled=allowed&&(receiving||snapshot.State==ConnectReceiveState.Starting);
        ((Border)offerPanel.Parent).Visibility=hasOffer?Visibility.Visible:Visibility.Collapsed;
        foreach(var box in selections.Values)box.IsEnabled=allowed&&receiving&&!LeaseExpired&&hasOffer&&VerifiedGrant(snapshot)&&!revokeRevision.HasValue;
        selection.Text=$"{T("Выбрано","Selected")}: {count}/{selections.Count}";
        accept.IsEnabled=allowed&&receiving&&!LeaseExpired&&hasOffer&&count>0&&VerifiedGrant(snapshot)&&!revokeRevision.HasValue;
        decline.IsEnabled=allowed&&receiving&&!LeaseExpired&&hasOffer;
        ((Border)readyPanel.Parent).Visibility=hasReady?Visibility.Visible:Visibility.Collapsed;
        foreach(var row in rows.Values)
        {
            bool rowAvailable=allowed&&(receiving||stopped||idle)&&!discardArmed&&CurrentReadyRow(row);
            bool validFolder=row.Folder!=null&&ValidFolder(row.Folder);
            string? path=InlinePath(row.Folder,row.Name.Text);
            row.Name.IsEnabled=rowAvailable&&validFolder;
            row.Save.IsEnabled=rowAvailable&&path!=null;
            row.SaveAs.IsEnabled=rowAvailable&&validFolder;
            row.Hint.Text=path==null?T("Введите допустимое имя файла без пути.","Enter a valid filename, not a path."):
                T("Путь сохранения: ","Save to: ")+path;
            row.Hint.Foreground=path==null?Parallel.Warning:Parallel.Muted;
        }
        discard.IsEnabled=allowed&&hasReady&&!discardArmed&&(receiving||stopped||idle);
        discardConfirm.Visibility=discardArmed&&hasReady?Visibility.Visible:Visibility.Collapsed;
        confirmDiscard.IsEnabled=allowed&&discardArmed&&hasReady;cancelDiscard.IsEnabled=allowed&&discardArmed;
        message.Text=snapshot.Error switch
        {
            "interfaces-restart-required"=>T("Проверка сетевых интерфейсов Windows не завершилась. Перезапустите WinNotch перед повтором; прежние интерфейсы больше не считаются доступными.",
                "The Windows network-interface check did not finish. Restart WinNotch before retrying; previously listed interfaces are no longer eligible."),
            "interfaces-unavailable"=>T("Не удалось прочитать список сетевых интерфейсов. Проверьте подключение и разрешения Windows; затем обновите список.",
                "Could not read network interfaces. Check the connection and Windows permissions, then refresh."),
            "nic-not-private"=>T("Для этой сети не подтверждён частный профиль Windows. Выберите доверенную частную сеть.",
                "Windows has not verified this as a private network. Choose a trusted private network."),
            "nic-not-physical"=>T("Для приёма нужен подходящий физический интерфейс Wi-Fi или Ethernet, не виртуальный адаптер.",
                "Receiving requires an eligible physical Wi-Fi or Ethernet interface, not a virtual adapter."),
            "nic-interface-isolation-unavailable"=>T("Windows не подтвердил изоляцию трафика выбранного интерфейса. Приём не запущен; выберите другой доверенный частный адаптер или обновите список.",
                "Windows could not verify traffic isolation for this interface. Receiving was not started; choose another trusted private adapter or refresh."),
            "nic-address-unsupported"=>T("IPv4-адрес этого интерфейса не подходит для частного приёма. Выберите другой частный Wi-Fi или Ethernet.",
                "This interface's IPv4 address is not eligible for private receiving. Choose another private Wi-Fi or Ethernet interface."),
            "nic-address-ambiguous"=>T("Адрес сети неоднозначен. Выберите однозначный частный интерфейс.",
                "The network address is ambiguous. Choose an unambiguous private interface."),
            "nic-peer-route-conflict" or "nic-multicast-route-conflict"=>T("Маршрут выбранной сети конфликтует с другим интерфейсом. Проверьте VPN и сетевые маршруты, затем обновите.",
                "The selected network route conflicts with another interface. Check VPN routing and network routes, then refresh."),
            "nic-route-unavailable"=>T("Для выбранной сети не подтверждён маршрут. Проверьте подключение и обновите список.",
                "A route for this network could not be verified. Check the connection and refresh."),
            "port-in-use"=>T("Порт LocalSend 53317 занят. Проверьте другой запущенный получатель перед повтором; запасной порт автоматически не выбирается.",
                "LocalSend port 53317 is busy. Free it before retrying; no alternative port is chosen automatically."),
            "start-refused"=>T("Не удалось запустить приём. Проверьте частную сеть, локальные разрешения и брандмауэр.",
                "The receiver could not start. Check the private network, local permissions and firewall."),
            "stale-offer"=>T("Входящий запрос изменился или истёк. Проверьте текущий список файлов.",
                "The incoming offer changed or expired. Review the current file list."),
            "save-refused"=>T("Сохранение не подтверждено. Выберите свободное имя в защищённой папке и проверьте разрешения.",
                "Saving was not confirmed. Choose an unused filename in the protected folder and check permissions."),
            "discard-refused"=>T("Удаление временных файлов не подтверждено. Проверьте текущий список и повторите при необходимости.",
                "Discard was not confirmed. Review the current list and retry if needed."),
            "command-refused"=>T("Действие не подтверждено. Проверьте текущее состояние приёма.",
                "The action was not confirmed. Check the current receive state."),
            "package-cleanup-locked"=>T("Временный пакет помощника занят другим процессом. Приём заблокирован; ничего не удалено принудительно.",
                "The temporary helper package is locked. Receiving is blocked; nothing was forcibly removed."),
            "package-cleanup-blocked"=>T("Не удалось безопасно очистить временный пакет помощника. Новый приём заблокирован.",
                "The temporary helper package could not be safely cleaned. New receiving is blocked."),
            "saved-source-retained"=>T("Файл сохранён, но временная копия осталась. Удалите её вручную после сохранения нужных файлов.",
                "File saved; staging copy retained. Discard manually after saving the other files you need."),
            "recovery-blocked"=>T("Восстановление заблокировано. Временные файлы не удалены автоматически.",
                "Recovery blocked. Staged files were not automatically deleted."),
            {}=>notice??T("Не удалось выполнить операцию. Обновите сети или повторите действие.",
                "The operation could not be completed. Refresh networks or retry."),
            _=>notice??""
        };
        message.Foreground=notice!=null||snapshot.Error!=null?Parallel.Warning:Parallel.Muted;
        message.Visibility=message.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
    }

    bool SameDisplayedGrant(ConnectSnapshot live,out long revision,out ConnectPermissionScope grant)
    {
        revision=0;grant=null!;
        if(view?.Setup is not {Permission:ConnectPermissionState.Granted,GrantedScope:{} shownGrant} shown||
            live.Setup is not {Permission:ConnectPermissionState.Granted} current||
            shown.Revision!=current.Revision||shownGrant!=current.GrantedScope||
            !VerifiedGrant(view)||!VerifiedGrant(live))return false;
        revision=shown.Revision;grant=shownGrant;return true;
    }
    internal Task<bool> StartAsync()
    {
        var live=controller.Snapshot;
        if(!start.IsEnabled||networks.SelectedItem is not ComboBoxItem{Tag:ConnectNicOption selected}||
            !live.Interfaces.Contains(selected)||!SetupAllowsStart(live,selected))return Task.FromResult(false);
        if(setupOwner==null)return RunAsync(()=>controller.StartAsync(selected));
        if(!SameDisplayedGrant(live,out long revision,out var grant)||grant.Interface!=selected)return Task.FromResult(false);
        return RunAsync(()=>setupOwner.StartVerifiedAsync(revision,grant));
    }
    internal Task<bool> DecideAsync(bool reject)
    {
        var live=controller.Snapshot;
        if(LeaseExpired||live.LeaseExpiresAt is {} expires&&expires<=DateTimeOffset.UtcNow||
            !(reject?decline:accept).IsEnabled||shownOffer is not {} exact||
            live.State!=ConnectReceiveState.Receiving||!SameOffer(exact,live.Offer))return Task.FromResult(false);
        var ids=reject?Array.Empty<string>():exact.Files.Where(f=>selections[f.Id].IsChecked==true).Select(f=>f.Id).ToArray();
        if(!reject&&ids.Length==0)return Task.FromResult(false);
        if(reject||setupOwner==null)return RunAsync(()=>controller.DecideAsync(exact.OfferId,ids));
        if(!SameDisplayedGrant(live,out long revision,out var grant)||live.LeaseExpiresAt is not {} lease||view?.LeaseExpiresAt!=lease)
            return Task.FromResult(false);
        return RunAsync(()=>setupOwner.DecideVerifiedAsync(revision,grant,lease,exact.OfferId,ids));
    }
    static bool ValidBasename(string name)
    {
        if(name.Length is 0 or >180||name.Trim()!=name||name is "." or ".."||name.EndsWith('.')||
            name.Any(c=>char.IsControl(c)||char.IsSurrogate(c)||char.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)||
            name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||name.Contains('/')||name.Contains('\\')||name.Contains(':')||!name.IsNormalized(NormalizationForm.FormC))return false;
        string stem=name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CLOCK$" or "CONIN$" or "CONOUT$")&&
            !(stem.Length==4&&(stem.StartsWith("COM",StringComparison.Ordinal)||stem.StartsWith("LPT",StringComparison.Ordinal))&&
            "0123456789¹²³".Contains(stem[3]));
    }
    static bool ValidFolder(string folder)
    {
        try{return folder.Length>3&&folder[1]==':'&&Path.IsPathFullyQualified(folder)&&!folder.AsSpan(2).Contains(':')&&
            string.Equals(Path.GetFullPath(folder),folder,StringComparison.Ordinal);}
        catch(ArgumentException){return false;}catch(NotSupportedException){return false;}
    }
    static string? InlinePath(string? folder,string name)=>folder!=null&&ValidFolder(folder)&&ValidBasename(name)?Path.Combine(folder,name):null;
    static bool PathWithinFolder(string path,string? folder)
    {
        try{return folder!=null&&ValidFolder(folder)&&Path.IsPathFullyQualified(path)&&
            string.Equals(Path.GetDirectoryName(path),folder,StringComparison.OrdinalIgnoreCase)&&
            string.Equals(Path.GetFullPath(path),path,StringComparison.Ordinal)&&ValidBasename(Path.GetFileName(path));}
        catch(ArgumentException){return false;}catch(NotSupportedException){return false;}
    }
    bool CurrentReadyRow(ReadyRow row)=>!closed&&ReferenceEquals(rows.GetValueOrDefault(row.File.Id),row)&&
        row.Revision==ReadyRevision&&controller.Snapshot.Ready.Contains(row.File)&&
        string.Equals(row.Folder,controller.Snapshot.ExportFolder,StringComparison.Ordinal);
    string? ChooseSavePath(ConnectFile file)
    {
        // Never interpret a peer name as a path or directory. The trusted local
        // picker returns an explicit destination. Existing paths are rejected
        // by the controller, not an overwrite prompt.
        string filename=file.Name;
        if(!ValidBasename(filename))
            filename="received-file";
        var dialog=new SaveFileDialog{FileName=filename,AddExtension=false,CheckPathExists=true,
            OverwritePrompt=false,ValidateNames=true,Title=T("Сохранить полученный файл","Save received file")};
        if(controller.Snapshot.ExportFolder is {} folder)dialog.InitialDirectory=folder;
        var owner=Window.GetWindow(this);
        return (owner!=null?dialog.ShowDialog(owner):dialog.ShowDialog())==true?dialog.FileName:null;
    }
    Task<bool> SaveInlineAsync(ReadyRow row)
    {
        if(!row.Save.IsEnabled||!CurrentReadyRow(row)||InlinePath(row.Folder,row.Name.Text) is not {} path)
            return Task.FromResult(false);
        // This is the explicitly confirmed local basename and authoritative
        // protected export directory, never a peer-provided path.
        return RunAsync(()=>controller.SaveAsync(row.File.Id,path));
    }
    Task<bool> SaveAsAsync(ReadyRow row)
    {
        if(!row.SaveAs.IsEnabled||!CurrentReadyRow(row))return Task.FromResult(false);
        return RunAsync(async ()=>
        {
            string? path;
            pickerActive=true;
            try{path=choosePath(row.File);}
            finally{pickerActive=false;SectionHeightChanged?.Invoke();}
            if(closed||path==null)return;
            if(!CurrentReadyRow(row))
            {
                notice=T("Список полученных файлов изменился. Выберите файл заново.","Received files changed. Select the file again.");return;
            }
            if(!PathWithinFolder(path,row.Folder))
            {notice=T("Выберите файл внутри указанной защищённой папки.","Choose a destination inside the specified protected folder.");return;}
            await controller.SaveAsync(row.File.Id,path);
        });
    }
    internal Task<bool> DiscardAsync()
    {
        if(!confirmDiscard.IsEnabled||shownReadyRevision!=ReadyRevision||!shownReady.SequenceEqual(controller.Snapshot.Ready))return Task.FromResult(false);
        discardArmed=false;return RunAsync(()=>controller.DiscardAsync());
    }
    Task<bool> RunAsync(Func<Task> work)
    {
        if(busy||closed)return Task.FromResult(false);
        busy=true;notice=null;SyncActions();var task=RunCoreAsync(work);pending=task;return task;
    }
    async Task<bool> RunCoreAsync(Func<Task> work)
    {
        try{await work();return true;}
        catch(Exception)
        {
            notice=T("Действие не завершено. Проверьте состояние и повторите. Существующие файлы не заменены.",
                "Action not completed. Check the state and retry. Existing files were not replaced.");
            return false;
        }
        finally{busy=false;if(!closed)Render(controller.Snapshot);}
    }
    public void Dispose()
    {
        if(closed)return;
        closed=true;controller.Changed-=Changed;countdown.Stop();SyncActions();
        // Leaving the detail ends listening; unsaved ready bytes remain
        // available on reopening. Do not block dispatcher or discard files.
        CloseCompletion=StopOnCloseAsync(controller,pending);
    }
    static async Task StopOnCloseAsync(IConnectReceiveController controller,Task? task)
    {
        try
        {
            if(task!=null)await task;
            if(controller.Snapshot.State is ConnectReceiveState.Receiving or ConnectReceiveState.Starting)
                await controller.StopAsync();
        }
        catch(Exception){} // a failed call is not proof of terminal state
        await WaitForTerminalAsync(controller);
    }
    static bool Terminal(ConnectReceiveState state)=>state is ConnectReceiveState.Off or ConnectReceiveState.StoppedWithFiles or ConnectReceiveState.Error;
    // An external Stop may already be in progress, or Stop may throw before
    // authoritative child exit. Keep re-entry fail closed until the controller
    // actually publishes a terminal state; this observer never opens a page.
    internal static async Task WaitForTerminalAsync(IConnectReceiveController controller)
    {
        if(Terminal(controller.Snapshot.State))return;
        var completed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void ChangedState(ConnectSnapshot _){if(Terminal(controller.Snapshot.State))completed.TrySetResult();}
        controller.Changed+=ChangedState;
        try{ChangedState(controller.Snapshot);await completed.Task;}
        finally{controller.Changed-=ChangedState;}
    }
}
