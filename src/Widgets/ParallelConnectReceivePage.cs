using System.Collections.Generic;
using System.IO;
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
    readonly Func<ConnectFile,string?> choosePath;
    readonly ComboBox networks=new(){MinHeight=32,MaxDropDownHeight=210};
    readonly Grid networkBox=new();
    readonly TextBlock networkPlaceholder=Wrap("",12);
    readonly Button refresh,start,stop,accept,decline,discard,confirmDiscard,cancelDiscard;
    readonly TextBlock status=Wrap("",13,true),detail=Wrap("",11),message=Wrap("",11),
        offerSender=Wrap("",12,true),offerIdentity=Wrap("",11),selection=Wrap("",11),
        readyHint=Wrap("",11);
    readonly StackPanel offerPanel=new(),offerFiles=new(),readyPanel=new(),readyFiles=new(),discardConfirm=new();
    readonly Dictionary<string,CheckBox> selections=new(StringComparer.Ordinal);
    readonly Dictionary<string,Button> saves=new(StringComparer.Ordinal);
    readonly object readyGate=new();
    ConnectFile[] observedReady=[];
    long readyRevision;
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
    internal Button StartButton=>start;
    internal Button StopButton=>stop;
    internal Button AcceptButton=>accept;
    internal Button DeclineButton=>decline;
    internal Button DiscardButton=>discard;
    internal Button ConfirmDiscardButton=>confirmDiscard;
    internal Button CancelDiscardButton=>cancelDiscard;
    internal IReadOnlyDictionary<string,CheckBox> Selections=>selections;
    internal IReadOnlyDictionary<string,Button> SaveButtons=>saves;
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
        this.controller=controller;choosePath=savePath??ChooseSavePath;
        Parallel.ApplySystem(Resources);
        System.Windows.Documents.TextElement.SetFontFamily(this,Parallel.Font);
        Margin=new(0,2,0,0);
        Children.Add(Heading(T("Получение с телефона","Receive from phone")));
        var lead=Wrap(T("Выберите доверенную частную сеть. Приём начинается только по вашей команде.",
            "Choose a trusted private network. Receiving starts only when you request it."),11.5);
        lead.Margin=new(0,3,0,10);Children.Add(lead);
        var intro=new StackPanel();
        intro.Children.Add(status);detail.Margin=new(0,3,0,8);intro.Children.Add(detail);
        AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
        AutomationProperties.SetName(networks,T("Частная сеть","Private network"));
        networks.SetResourceReference(StyleProperty,"LinearSelect");
        networks.FontFamily=Parallel.Font;networks.FontSize=12;
        networks.SelectionChanged+=(_,_)=>{if(!rendering)SyncActions();};
        networkBox.Children.Add(networks);
        networkPlaceholder.Text=T("Выберите частную сеть","Select a private network");
        networkPlaceholder.Margin=new(10,0,28,0);networkPlaceholder.VerticalAlignment=VerticalAlignment.Center;
        networkPlaceholder.IsHitTestVisible=false;networkBox.Children.Add(networkPlaceholder);intro.Children.Add(networkBox);
        refresh=ActionButton(T("Обновить сети","Refresh networks"),()=>_=RunAsync(()=>controller.RefreshInterfacesAsync()));
        start=ActionButton(T("Начать приём","Start receiving"),()=>_=StartAsync(),true);
        stop=ActionButton(T("Остановить","Stop receiving"),()=>_=RunAsync(()=>controller.StopAsync()),danger:true);
        intro.Children.Add(Actions(refresh,start,stop));Children.Add(Card(intro));

        offerPanel.Children.Add(Heading(T("Входящие файлы","Incoming offer")));
        offerSender.Margin=new(0,5,0,0);offerPanel.Children.Add(offerSender);
        offerIdentity.Margin=new(0,3,0,8);offerPanel.Children.Add(offerIdentity);
        offerPanel.Children.Add(offerFiles);
        selection.Margin=new(0,4,0,0);offerPanel.Children.Add(selection);
        accept=ActionButton(T("Принять выбранные","Accept selected"),()=>_=DecideAsync(false),true);
        decline=ActionButton(T("Отклонить все","Decline all"),()=>_=DecideAsync(true),danger:true);
        offerPanel.Children.Add(Actions(accept,decline));Children.Add(Card(offerPanel));

        readyPanel.Children.Add(Heading(T("Полученные файлы","Received files")));
        readyHint.Margin=new(0,3,0,8);readyPanel.Children.Add(readyHint);readyPanel.Children.Add(readyFiles);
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
            if(observedReady.SequenceEqual(snapshot.Ready))return;
            observedReady=snapshot.Ready.ToArray();readyRevision++;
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
            if(!shownNetworks.SequenceEqual(snapshot.Interfaces))
            {
                var old=(networks.SelectedItem as ComboBoxItem)?.Tag as ConnectNicOption;
                shownNetworks=snapshot.Interfaces.ToArray();networks.Items.Clear();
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
            if(!shownReady.SequenceEqual(snapshot.Ready))
            {
                shownReady=snapshot.Ready.ToArray();readyFiles.Children.Clear();saves.Clear();discardArmed=false;
                foreach(var f in shownReady)
                {
                    var row=new DockPanel{Margin=new(0,4,0,5),LastChildFill=true};
                    var save=ActionButton(T("Сохранить как","Save as"),()=>_=SaveAsync(f));
                    save.Margin=new(8,0,0,0);AutomationProperties.SetName(save,T("Сохранить как: ","Save as: ")+f.Name);
                    saves.Add(f.Id,save);DockPanel.SetDock(save,Dock.Right);row.Children.Add(save);
                    var data=new StackPanel();data.Children.Add(Wrap(f.Name,12,false,Parallel.Ink));
                    data.Children.Add(Wrap(FileDetails(f),10.5));row.Children.Add(data);readyFiles.Children.Add(row);
                }
            }
            RefreshStatus();SyncActions();
        }
        finally{rendering=false;}
        SectionHeightChanged?.Invoke();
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
            ConnectReceiveState.StoppedWithFiles=>T("Приём остановлен · файлы сохранены временно","Receiver stopped · files staged"),
            ConnectReceiveState.Error=>T("Приём недоступен","Receiver unavailable"),
            _=>T("Приём выключен","Receiving off")
        };
        status.Foreground=snapshot.State==ConnectReceiveState.Receiving?(LeaseExpired?Parallel.Warning:Parallel.Positive):
            snapshot.State==ConnectReceiveState.Error?Parallel.Danger:Parallel.Ink;
        string next=snapshot.State switch
        {
            ConnectReceiveState.Receiving when LeaseExpired=>T("Дождитесь остановки или остановите приём вручную.","Wait for the receiver to stop, or stop it manually."),
            ConnectReceiveState.Receiving when snapshot.LeaseExpiresAt is {} expires=>
                T("Осталось: ","Time left: ")+TimeRemaining(expires)+" · "+
                T("Новые файлы требуют подтверждения.","New offers require approval."),
            ConnectReceiveState.Receiving=>T("Новые файлы требуют подтверждения.","New offers require approval."),
            ConnectReceiveState.Starting or ConnectReceiveState.Stopping=>T("Подождите завершения операции.","Wait for the current operation."),
            ConnectReceiveState.StoppedWithFiles=>T("Сохраните нужные файлы или удалите их.","Save the files you need or discard them."),
            ConnectReceiveState.Error=>T("Проверьте сеть и обновите список. Файлы не принимаются автоматически.","Check the network and refresh the list. Files are never accepted automatically."),
            _ when shownNetworks.Length==0=>T("Обновите список доступных сетей.","Refresh to find available networks."),
            _=>T("Выберите одну частную сеть для приёма.","Select one private network for receiving.")
        };
        detail.Text=next;
        if(snapshot.State==ConnectReceiveState.Receiving&&!LeaseExpired&&snapshot.ReceiveEndpoint is {} endpoint)
            detail.Text+="\n"+T("Адрес для подключения: ","Connect endpoint: ")+endpoint;
        if(snapshot.State==ConnectReceiveState.Receiving&&!LeaseExpired&&snapshot.ReceiverFingerprint is {} receiverPin)
            detail.Text+="\n"+T("Отпечаток получателя SHA-256: ","Receiver SHA-256 fingerprint: ")+receiverPin;
        readyHint.Text=T("Файлы находятся во временном хранилище. Сохранение не заменяет существующие файлы.",
            "Files are staged locally. Saving does not replace existing files.")+
            (snapshot.ExportFolder!=null?"\n"+T("В тестовой версии доступна только выделенная папка экспорта.",
                "This test receiver can save only to its dedicated export folder."):"");
    }
    static string TimeRemaining(DateTimeOffset expires)
    {
        var remaining=expires-DateTimeOffset.UtcNow;
        return remaining<=TimeSpan.Zero?"00:00":$"{(int)remaining.TotalMinutes:00}:{remaining.Seconds:00}";
    }
    void SyncActions()
    {
        if(view is not {} snapshot)return;
        bool idle=snapshot.State is ConnectReceiveState.Off or ConnectReceiveState.Error;
        bool canRestart=idle&&snapshot.Error is not("recovery-blocked" or "package-cleanup-blocked" or "package-cleanup-locked");
        bool receiving=snapshot.State==ConnectReceiveState.Receiving;
        bool stopped=snapshot.State==ConnectReceiveState.StoppedWithFiles;
        bool allowed=!closed&&!busy;
        bool hasOffer=snapshot.Offer!=null&&SameOffer(shownOffer,snapshot.Offer);
        bool hasReady=shownReady.Length>0;
        var count=selections.Values.Count(b=>b.IsChecked==true);
        networkBox.Visibility=idle?Visibility.Visible:Visibility.Collapsed;
        networkPlaceholder.Visibility=networks.SelectedItem==null?Visibility.Visible:Visibility.Collapsed;
        networks.IsEnabled=allowed&&canRestart;
        refresh.Visibility=idle?Visibility.Visible:Visibility.Collapsed;refresh.IsEnabled=allowed&&canRestart;
        start.Visibility=idle?Visibility.Visible:Visibility.Collapsed;
        start.IsEnabled=allowed&&canRestart&&!hasReady&&networks.SelectedItem is ComboBoxItem{Tag:ConnectNicOption};
        stop.Visibility=receiving||snapshot.State==ConnectReceiveState.Starting?Visibility.Visible:Visibility.Collapsed;
        stop.IsEnabled=allowed&&(receiving||snapshot.State==ConnectReceiveState.Starting);
        ((Border)offerPanel.Parent).Visibility=hasOffer?Visibility.Visible:Visibility.Collapsed;
        foreach(var box in selections.Values)box.IsEnabled=allowed&&receiving&&!LeaseExpired&&hasOffer;
        selection.Text=$"{T("Выбрано","Selected")}: {count}/{selections.Count}";
        accept.IsEnabled=allowed&&receiving&&!LeaseExpired&&hasOffer&&count>0;
        decline.IsEnabled=allowed&&receiving&&!LeaseExpired&&hasOffer;
        ((Border)readyPanel.Parent).Visibility=hasReady?Visibility.Visible:Visibility.Collapsed;
        foreach(var save in saves.Values)save.IsEnabled=allowed&&(receiving||stopped||idle)&&!discardArmed;
        discard.IsEnabled=allowed&&hasReady&&!discardArmed&&(receiving||stopped||idle);
        discardConfirm.Visibility=discardArmed&&hasReady?Visibility.Visible:Visibility.Collapsed;
        confirmDiscard.IsEnabled=allowed&&discardArmed&&hasReady;cancelDiscard.IsEnabled=allowed&&discardArmed;
        message.Text=snapshot.Error switch
        {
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

    internal Task<bool> StartAsync()
    {
        if(!start.IsEnabled||networks.SelectedItem is not ComboBoxItem{Tag:ConnectNicOption selected}||
            !controller.Snapshot.Interfaces.Contains(selected))return Task.FromResult(false);
        return RunAsync(()=>controller.StartAsync(selected));
    }
    internal Task<bool> DecideAsync(bool reject)
    {
        if(LeaseExpired||!(reject?decline:accept).IsEnabled||shownOffer is not {} exact||
            !SameOffer(exact,controller.Snapshot.Offer))return Task.FromResult(false);
        var ids=reject?Array.Empty<string>():exact.Files.Where(f=>selections[f.Id].IsChecked==true).Select(f=>f.Id).ToArray();
        if(!reject&&ids.Length==0)return Task.FromResult(false);
        return RunAsync(()=>controller.DecideAsync(exact.OfferId,ids));
    }
    string? ChooseSavePath(ConnectFile file)
    {
        // Never interpret a peer name as a path or directory. The trusted local
        // picker returns an explicit destination. Existing paths are rejected
        // by the controller, not an overwrite prompt.
        string filename=file.Name;
        if(filename.IndexOfAny(Path.GetInvalidFileNameChars())>=0||filename is "." or ".."||Path.IsPathRooted(filename))
            filename="received-file";
        var dialog=new SaveFileDialog{FileName=filename,AddExtension=false,CheckPathExists=true,
            OverwritePrompt=false,ValidateNames=true,Title=T("Сохранить полученный файл","Save received file")};
        if(controller.Snapshot.ExportFolder is {} folder)dialog.InitialDirectory=folder;
        var owner=Window.GetWindow(this);
        return (owner!=null?dialog.ShowDialog(owner):dialog.ShowDialog())==true?dialog.FileName:null;
    }
    internal Task<bool> SaveAsync(ConnectFile file)
    {
        if(!saves.TryGetValue(file.Id,out var b)||!b.IsEnabled||!controller.Snapshot.Ready.Contains(file))
            return Task.FromResult(false);
        var revision=ReadyRevision;
        return RunAsync(async ()=>
        {
            string? path;
            pickerActive=true;
            try{path=choosePath(file);}
            finally{pickerActive=false;SectionHeightChanged?.Invoke();}
            if(closed||path==null)return;
            if(ReadyRevision!=revision||!controller.Snapshot.Ready.Contains(file))
            {
                notice=T("Список полученных файлов изменился. Выберите файл заново.","Received files changed. Select the file again.");return;
            }
            await controller.SaveAsync(file.Id,path);
        });
    }
    internal Task<bool> DiscardAsync()
    {
        if(!confirmDiscard.IsEnabled||!shownReady.SequenceEqual(controller.Snapshot.Ready))return Task.FromResult(false);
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
