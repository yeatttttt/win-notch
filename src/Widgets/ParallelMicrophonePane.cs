using System.Windows.Automation;
using System.Windows.Controls;
using WinNotch.Audio;

namespace WinNotch.Widgets;

internal sealed class ParallelMicrophonePane:Border
{
    readonly MicrophoneController controller;
    readonly Func<bool> routeSafe;
    readonly TextBlock endpoint=Parallel.Text("",12,Parallel.Ink,true);
    readonly TextBlock state=Parallel.Text("",11,Parallel.Muted);
    readonly Button action=new(){Tag="microphone-mute",Height=28,MinWidth=90,Padding=new(9,0,9,0)};
    readonly Button refresh=new(){Tag="microphone-refresh",Height=28,Width=28,Content="\uE72C",FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets")};
    MicrophoneSnapshot displayed;
    bool subscribed;
    internal ParallelMicrophonePane(MicrophoneController controller,Func<bool> routeSafe)
    {
        this.controller=controller;this.routeSafe=routeSafe;
        Tag="microphone-pane";Margin=new(0,8,0,6);Padding=new(10,8,10,8);
        CornerRadius=new(8);Background=Parallel.Fill;
        var body=new StackPanel();
        var caption=Parallel.Text(Ui.Pick("Микрофон · связь","Microphone · communications"),11,Parallel.Muted,true);
        body.Children.Add(caption);
        endpoint.Margin=new(0,4,0,0);body.Children.Add(endpoint);
        state.Margin=new(0,2,0,6);body.Children.Add(state);
        var buttons=new DockPanel();
        refresh.SetResourceReference(StyleProperty,"LinearNav");action.SetResourceReference(StyleProperty,"LinearNav");action.Foreground=Parallel.Ink;
        refresh.ToolTip=Ui.Pick("Обновить состояние микрофона","Refresh microphone status");
        AutomationProperties.SetName(refresh,(string)refresh.ToolTip);
        DockPanel.SetDock(refresh,Dock.Right);buttons.Children.Add(refresh);
        action.HorizontalAlignment=HorizontalAlignment.Left;buttons.Children.Add(action);body.Children.Add(buttons);
        var note=Parallel.Text(Ui.Pick("Только программное отключение Windows, не физическая защита.","Windows software mute only, not hardware privacy."),10.5,Parallel.Muted);
        note.Tag="microphone-privacy-disclosure";note.TextWrapping=TextWrapping.Wrap;note.TextTrimming=TextTrimming.None;note.Margin=new(0,7,0,0);
        body.Children.Add(note);Child=body;
        refresh.Click+=(_,_)=>{if(routeSafe()){Subscribe();controller.Refresh(this);Render();}};
        action.Click+=(_,_)=>{if(routeSafe()&&displayed.Reading is {} value)
            {controller.Submit(this,new(displayed.Revision,value,!value.Muted));Render();}};
        Loaded+=(_,_)=>{if(routeSafe()){Subscribe();controller.Refresh(this);Render();}};
        Unloaded+=(_,_)=>Retire();
        IsVisibleChanged+=(_,_)=>{if(!IsVisible)Retire();else Render();};
        Render();
    }
    void Subscribe(){if(subscribed)return;subscribed=true;controller.Changed+=Render;}
    internal void Retire()
    {
        if(subscribed){subscribed=false;controller.Changed-=Render;}
        controller.Close(this);Render();
    }
    void Render()
    {
        displayed=controller.Snapshot(this);
        endpoint.Text=displayed.Reading?.Name??Ui.Pick("Устройство не подтверждено","No verified device");
        endpoint.ToolTip=displayed.Reading?.Name;
        state.Text=displayed.Busy?Ui.Pick("Проверка…","Checking…"):
            displayed.Reading is {} value?value.Muted?Ui.Pick("Программно выключен","Software muted"):Ui.Pick("Не выключен программно","Not software muted"):
            Ui.Pick("Недоступно · обновите","Unavailable · refresh");
        state.Foreground=displayed.Reading is {Muted:true}?Parallel.Warning:Parallel.Muted;
        action.Content=displayed.Reading is {Muted:true}?Ui.Pick("Включить","Unmute"):Ui.Pick("Выключить","Mute");
        AutomationProperties.SetName(action,Ui.Pick("Микрофон: ","Microphone: ")+action.Content);
        action.IsEnabled=displayed.Reading.HasValue&&!displayed.Busy&&routeSafe();
        refresh.IsEnabled=!displayed.Busy;
    }
}
