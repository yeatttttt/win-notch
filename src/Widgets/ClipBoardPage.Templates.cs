using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Controls;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed partial class ClipBoardPage
{
    readonly ClipboardTemplateSession templateSession;
    DockPanel? templateRoot;
    StackPanel? templateContent,templateActions;
    Button? templateToggle;
    readonly List<TextBox> templateInputs=[];
    TextBlock? templatePreview;
    long templateEpoch;
    ClipboardTemplateCopyGate.Ticket? templateReservation;
    // Detached route tests can pause before any OLE publication admission.
    internal Func<Func<bool>,Task<bool>>? TemplateWorkerFixture{get;set;}
    bool TemplateOpen=>templateRoot?.Visibility==Visibility.Visible;
    bool TemplateRouteCurrent=>DetachedClipboardRouteCurrent&&templateSession.CopyGate.SessionAvailable;
    bool TemplateTicket(long ticket)=>TemplateOpen&&TemplateRouteCurrent&&ticket==templateEpoch;
    internal bool TemplateEditorOpen=>TemplateOpen;
    internal void BuildTemplateSurface(DockPanel footer)
    {
        templateToggle=new Button{Content=Ui.Pick("Шаблоны","Templates"),Tag="clip-templates",Height=22,Padding=new(6,0,6,0),Margin=new(5,0,0,0)};
        templateToggle.SetResourceReference(StyleProperty,"LinearNav");
        AutomationProperties.SetName(templateToggle,templateToggle.Content.ToString());
        // Dock before the fill/status child.
        SetDock(templateToggle,Dock.Right);footer.Children.Insert(0,templateToggle);
        templateToggle.Click+=(_,_)=>{if(TemplateOpen)CloseTemplates();else OpenTemplates();};
        templateRoot=new DockPanel{Visibility=Visibility.Collapsed,LastChildFill=true};
        templateActions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,3,4,0)};
        SetDock(templateActions,Dock.Bottom);templateRoot.Children.Add(templateActions);
        templateContent=new StackPanel{Margin=new(3,0,4,0)};
        templateRoot.Children.Add(Oled.Scroll(templateContent));parallelBody!.Children.Add(templateRoot);
    }
    void OpenTemplates()
    {
        if(!TemplateRouteCurrent||ClearDialogOpen||TemplateOpen||templateRoot==null)return;
        CloseSearch(release:false,render:false);CancelGroupEdit();InvalidateSearchMenus();searchRowEpoch++;
        foreach(var row in rows.Children.OfType<FrameworkElement>())CloseDetachedRowMenus(row);
        rows.Children.Clear();templateRoot.Visibility=Visibility.Visible;
        if(parallelRows!=null)parallelRows.Visibility=Visibility.Collapsed;
        if(parallelHeader!=null)parallelHeader.IsEnabled=false;
        ShowTemplateList();UpdateTemplateFooter();
    }
    void UpdateTemplateFooter()
    {
        if(!TemplateOpen){status.ToolTip=null;return;}
        status.Text=Ui.Pick("Без истории и облака¹","Exclude history & sync¹");
        status.ToolTip=Ui.Pick("¹ Запрошено исключение из истории и облака. Другие приложения могут читать системный буфер.","¹ Requested exclusion from history and cloud sync. Other apps may read the Windows clipboard.");
    }
    void ClearTemplateControls()
    {
        templateSession.CopyGate.Revoke(templateReservation);templateReservation=null;
        Interlocked.Increment(ref templateEpoch); // stale editors/commands can never become current again
        foreach(var input in templateInputs)input.Clear();
        templateInputs.Clear();
        if(templatePreview!=null)templatePreview.Text="";
        templatePreview=null;templateContent?.Children.Clear();templateActions?.Children.Clear();
    }
    internal bool TryCloseTemplates()
    {
        if(!TemplateOpen)return false;CloseTemplates();return true;
    }
    void CloseTemplates(bool release=true,bool render=true)
    {
        if(!TemplateOpen)return;
        ClearTemplateControls();templateRoot!.Visibility=Visibility.Collapsed;
        if(parallelRows!=null)parallelRows.Visibility=Visibility.Visible;
        if(parallelHeader!=null)parallelHeader.IsEnabled=!ClearDialogOpen;
        UpdateTemplateFooter();InvalidateSearchMenus();
        if(release&&Window.GetWindow(this) is Capsule owner)owner.ReleaseKeyboardInput(this,restorePrevious:true);
        if(render)Render();
    }
    void TemplateLabel(string text,double size=11,bool strong=false)
    {
        var label=Parallel.Text(text,size,strong?Parallel.Ink:Parallel.Muted,strong);
        label.TextWrapping=TextWrapping.Wrap;label.Margin=new(0,1,0,4);
        templateContent!.Children.Add(label);
    }
    Button TemplateAction(string label,string tag,Action action,long ticket,bool pinned=false)
    {
        var button=new Button{Content=label,Tag=tag,MinHeight=26,Padding=new(7,3,7,3),Margin=new(0,1,0,3)};
        AutomationProperties.SetName(button,label);button.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");
        button.Click+=(_,_)=>{if(button.IsEnabled&&TemplateTicket(ticket))action();};
        if(pinned){button.Margin=new(3,0,0,0);button.MinHeight=24;templateActions!.Children.Add(button);}
        else templateContent!.Children.Add(button);return button;
    }
    TextBox TemplateBox(string label,string tag,int max,string initial="",bool multiline=false,bool compact=false)
    {
        if(!compact)TemplateLabel(label);
        var input=new TextBox{Tag=tag,MaxLength=max,IsUndoEnabled=false,Text=initial,
            Height=multiline?61:29,Padding=new(6,3,6,3),Margin=new(0,0,0,4),
            VerticalContentAlignment=multiline?VerticalAlignment.Top:VerticalAlignment.Center,
            TextWrapping=multiline?TextWrapping.Wrap:TextWrapping.NoWrap,
            AcceptsReturn=multiline,VerticalScrollBarVisibility=multiline?ScrollBarVisibility.Auto:ScrollBarVisibility.Disabled};
        AutomationProperties.SetName(input,label);templateInputs.Add(input);
        if(compact)
        {
            // Do not let the input's default context menu/shortcut bypass the
            // protected result publication path. Pasting remains available.
            foreach(var command in new[]{System.Windows.Input.ApplicationCommands.Copy,System.Windows.Input.ApplicationCommands.Cut})
                input.CommandBindings.Add(new System.Windows.Input.CommandBinding(command,(_,e)=>e.Handled=true,(_,e)=>{e.CanExecute=false;e.Handled=true;}));
            input.ToolTip=Ui.Pick("Используйте кнопку Копировать для приватной копии результата.","Use Copy for protected result publication.");
            var row=new DockPanel();var caption=Parallel.Text(label,11,Parallel.Muted);caption.Width=79;caption.Margin=new(0,0,5,4);
            caption.TextTrimming=TextTrimming.CharacterEllipsis;caption.VerticalAlignment=VerticalAlignment.Center;caption.ToolTip=label;
            SetDock(caption,Dock.Left);row.Children.Add(caption);row.Children.Add(input);templateContent!.Children.Add(row);
        }
        else templateContent!.Children.Add(input);return input;
    }
    void ShowTemplateList()
    {
        ClearTemplateControls();long ticket=templateEpoch;
        if(Window.GetWindow(this) is Capsule owner)owner.ReleaseKeyboardInput(this,restorePrevious:false);
        TemplateLabel(Ui.Pick("Шаблоны • только до выхода","Templates • this session only"),12,true);
        TemplateLabel(Ui.Pick("Введите свой текст с полями. Заполненные значения не сохраняются.","Write your own text with fields. Filled values are not retained."));
        TemplateAction(Ui.Pick("Создать шаблон","New template"),"clip-template-new",ShowTemplateEditor,ticket).IsEnabled=templateSession.Items.Count<ClipboardTemplateSession.Capacity;
        foreach(var model in templateSession.Items)
            TemplateAction(model.Title,"clip-template-use",()=>ShowTemplateFill(model),ticket);
        TemplateAction(Ui.Pick("К истории","Back to history"),"clip-template-back",()=>CloseTemplates(),ticket,pinned:true);
    }
    void ShowTemplateEditor()
    {
        ClearTemplateControls();long ticket=templateEpoch;
        TemplateLabel(Ui.Pick("Новый шаблон • до выхода","New template • this session"),12,true);
        var title=TemplateBox(Ui.Pick("Название","Name"),"clip-template-title",ClipboardTemplate.MaxTitle);
        var body=TemplateBox(Ui.Pick("Текст с полями {{имя}}","Text with {{name}} fields"),"clip-template-body",ClipboardTemplate.MaxBody,multiline:true);
        var feedback=Parallel.Text("",11,Parallel.Muted);feedback.TextWrapping=TextWrapping.Wrap;templateContent!.Children.Add(feedback);
        var save=TemplateAction(Ui.Pick("Сохранить шаблон","Save template"),"clip-template-save",()=>
        {
            if(ClipboardTemplate.Parse(title.Text,body.Text) is not {} model||!templateSession.Add(model))return;
            ShowTemplateList();
        },ticket,pinned:true);
        void Validate()
        {
            if(!TemplateTicket(ticket))return;
            bool valid=ClipboardTemplate.Parse(title.Text,body.Text)!=null&&
                !templateSession.Items.Any(t=>StringComparer.OrdinalIgnoreCase.Equals(t.Title,title.Text.Trim()))&&templateSession.Items.Count<ClipboardTemplateSession.Capacity;
            save.IsEnabled=valid;
            feedback.Text=valid?"":Ui.Pick("Укажите уникальное название и от 1 до 8 полей.","Enter a unique name and 1–8 valid fields.");
        }
        title.TextChanged+=(_,_)=>Validate();body.TextChanged+=(_,_)=>Validate();Validate();
        TemplateAction(Ui.Pick("Отмена","Cancel"),"clip-template-cancel",ShowTemplateList,ticket,pinned:true);
        if(Window.GetWindow(this) is Capsule owner)owner.RequestKeyboardInput(this,title);
    }
    void ShowTemplateFill(ClipboardTemplate model)
    {
        ClearTemplateControls();long ticket=templateEpoch;
        TemplateLabel(model.Title,12,true);
        TemplateLabel(Ui.Pick("Предпросмотр • буфер доступен другим приложениям","Preview • other apps may read clipboard"),10.5);
        var preview=templatePreview=Parallel.Text("",12,Parallel.Ink);preview.Tag="clip-template-preview";preview.TextWrapping=TextWrapping.Wrap;preview.Margin=new(0,0,0,5);
        templateContent!.Children.Add(preview);
        var fields=new Dictionary<string,TextBox>(StringComparer.OrdinalIgnoreCase);
        foreach(var name in model.Fields)fields.Add(name,TemplateBox(name,"clip-template-field",ClipboardTemplate.MaxValue,compact:true));
        string? Filled()=>model.Fill(fields.ToDictionary(pair=>pair.Key,pair=>pair.Value.Text,StringComparer.OrdinalIgnoreCase));
        Button? copy=null,remove=null;
        void EnableFill(bool pending)
        {
            foreach(var input in fields.Values)input.IsEnabled=!pending;
            if(remove!=null)remove.IsEnabled=!pending;
            if(copy!=null)copy.IsEnabled=!pending&&Filled()!=null;
        }
        void Refresh()
        {
            if(!TemplateTicket(ticket))return;
            // A programmatic or late text edit can arrive even though the
            // pending editor has been disabled. Revoke before refreshing.
            var outcome=templateSession.CopyGate.Revoke(templateReservation);
            templateReservation=null;EnableFill(false);
            if(outcome==ClipboardTemplateCopyGate.Revocation.AlreadyWriting)status.Text=Ui.Pick("Копирование уже начато","Copy already started");
            var text=Filled();preview.Text=text??Ui.Pick("Заполните все поля","Complete all fields");
        }
        copy=TemplateAction(Ui.Pick("Копировать","Copy"),"clip-template-copy",()=>
        {
            var result=Filled();if(result==null||templateReservation!=null)return;
            var reservation=templateSession.CopyGate.Reserve();
            if(reservation==null){status.Text=Ui.Pick("Копирование пока недоступно","Copy not ready");return;}
            templateReservation=reservation;EnableFill(true);
            LastCopyCompletion=CopyFilledTemplate(result,ticket,reservation,()=>EnableFill(false));
        },ticket,pinned:true);
        // Keep a compact warning next to the preview, not below the fields.
        preview.ToolTip=Ui.Pick("Другие приложения могут читать системный буфер.","Other apps may read the Windows clipboard.");
        copy.ToolTip=Ui.Pick("Запрашивает исключение из истории и облака; другие приложения могут читать буфер.","Requests history and cloud exclusion; other apps may read the clipboard.");
        remove=TemplateAction(Ui.Pick("Удалить","Remove"),"clip-template-remove",()=>{templateSession.Remove(model);ShowTemplateList();},ticket,pinned:true);
        TemplateAction(Ui.Pick("Отмена","Cancel"),"clip-template-cancel",()=>
        {
            var outcome=templateSession.CopyGate.Revoke(templateReservation);
            ShowTemplateList();
            if(outcome==ClipboardTemplateCopyGate.Revocation.AlreadyWriting)status.Text=Ui.Pick("Копирование уже начато","Copy already started");
        },ticket,pinned:true);
        foreach(var input in fields.Values)input.TextChanged+=(_,_)=>Refresh();
        Refresh();
        if(Window.GetWindow(this) is Capsule owner)owner.RequestKeyboardInput(this,fields.Values.First());
    }
    async Task CopyFilledTemplate(string result,long ticket,ClipboardTemplateCopyGate.Ticket reservation,Action restoreInputs)
    {
        bool copied=false,failed=false;
        try
        {
            var writer=ClipboardPublisherFixture??(data=>Clipboard.SetDataObject(data,true));
            var worker=TemplateWorkerFixture??OnSta<bool>;
            copied=await worker(()=>
            {
                if(!templateSession.CopyGate.IsPending(reservation))return false;
                ClipboardHistoryPublication.CopyTemplate(result,data=>
                {
                    if(!templateSession.CopyGate.Admit(reservation))throw new OperationCanceledException();
                    writer(data); // irrevocably admitted OLE call, no second writer can enter
                });return true;
            });
        }
        catch(OperationCanceledException){}
        catch{failed=true;}
        finally{templateSession.CopyGate.Complete(reservation);}
        if(!TemplateTicket(ticket)||!ReferenceEquals(templateReservation,reservation))return;
        templateReservation=null;
        if(copied){ShowTemplateList();status.Text=Ui.Pick("Скопировано","Copied");}
        else {restoreInputs();status.Text=failed?Ui.Pick("Буфер недоступен","Clipboard unavailable"):Ui.Pick("Копирование отменено","Copy cancelled");}
    }
}
