using System.Collections.Generic;
using System.Windows.Automation;
using System.Windows.Controls;
using WinNotch.Headphones;

namespace WinNotch.Widgets;

// Same verified XM6 provider as the existing full settings page. The only
// new entry point is in Sound; no additional pairing or Bluetooth transport.
internal sealed class ParallelHeadphonePane : StackPanel
{
    readonly SonyHeadphoneProvider provider;
    readonly TextBlock connection=Parallel.Text("",11,Parallel.Muted);
    readonly TextBlock model=Parallel.Text("WH-1000XM6",12,Parallel.Ink,true);
    readonly Dictionary<NoiseMode,Button> modes=[];
    readonly Grid ambientRow=new(){Height=25,Margin=new(0,5,0,0)};
    readonly Slider ambient;
    readonly TextBlock ambientValue=Parallel.Text("—",11,Parallel.Ink,true);
    readonly Button settings;
    readonly LatestWriter<int> ambientWriter;
    bool updating,attached,modePending;
    internal event Action? LayoutChanged;

    internal ParallelHeadphonePane(SonyHeadphoneProvider provider,Action open)
    {
        this.provider=provider;
        ClipToBounds=true;
        var title=Parallel.Text(Ui.Pick("Наушники","Headphones"),15,Parallel.Ink,true);
        title.Margin=new(0,4,0,7);Children.Add(title);
        var identity=new DockPanel{Margin=new(0,0,0,7)};
        var glyph=new TextBlock{Text="\uE7F6",FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets"),FontSize=30,Width=36,
            Foreground=Parallel.Ink,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,8,0)};
        SetDockLeft(identity,glyph);
        var text=new StackPanel();text.Children.Add(model);text.Children.Add(connection);identity.Children.Add(text);Children.Add(identity);
        var heading=Parallel.Text(Ui.Pick("Режим звука","Ambient sound"),11,Parallel.Muted);
        heading.Margin=new(0,0,0,4);Children.Add(heading);
        var segments=new Grid{Height=25,Background=Brushes.Transparent};
        foreach(double weight in new[]{1.35,1.1,.55})segments.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(weight,GridUnitType.Star)});
        int index=0;
        foreach(var mode in new[]{NoiseMode.Anc,NoiseMode.Ambient,NoiseMode.Off})
        {
            string label=mode switch{NoiseMode.Anc=>Ui.Pick("Шумоподавление","Noise cancel"),NoiseMode.Ambient=>Ui.Pick("Прозрачность","Ambient"),_=>Ui.Pick("Выкл.","Off")};
            var button=new Button{Content=Parallel.Text(label,10.5,Parallel.Ink),ToolTip=label,Tag=mode,Padding=new(2,0,2,0),Height=25,
                BorderThickness=new(0),FontFamily=Parallel.Font,Background=Brushes.Transparent};
            AutomationProperties.SetName(button,label);button.Click+=async (_,_)=> await SelectMode(mode);
            Grid.SetColumn(button,index++);segments.Children.Add(button);modes[mode]=button;
        }
        Children.Add(new Border{CornerRadius=new(7),Background=Parallel.Fill,Child=segments});
        ambientRow.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        ambientRow.ColumnDefinitions.Add(new ColumnDefinition());
        ambientRow.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(23)});
        var labelLevel=Parallel.Text(Ui.Pick("Уровень","Level"),11,Parallel.Muted);
        labelLevel.VerticalAlignment=VerticalAlignment.Center;labelLevel.Margin=new(0,0,6,0);ambientRow.Children.Add(labelLevel);
        ambient=new Slider{Minimum=1,Maximum=20,TickFrequency=1,IsSnapToTickEnabled=true,Style=SoundAndDisplay.ParallelAudioSlider,Tag="sony-ambient",VerticalAlignment=VerticalAlignment.Center};
        AutomationProperties.SetName(ambient,Ui.Pick("Уровень прозрачности","Ambient sound level"));
        Grid.SetColumn(ambient,1);ambientRow.Children.Add(ambient);
        ambientValue.VerticalAlignment=VerticalAlignment.Center;ambientValue.TextAlignment=TextAlignment.Right;Grid.SetColumn(ambientValue,2);ambientRow.Children.Add(ambientValue);Children.Add(ambientRow);
        ambientWriter=new(async next=>
        {
            if(provider.State is{Connected:true,Ready:true,Noise:{Mode:NoiseMode.Ambient} n}&&next!=n.Level)
                await provider.Noise(NoiseMode.Ambient,next,n.Focus);
        },100);
        ambientWriter.Settled+=()=>{if(attached)Render();};
        ambient.ValueChanged+=(_,_)=>
        {
            if(updating)return;int next=(int)ambient.Value;ambientValue.Text=next.ToString();
            if(provider.State is{Connected:true,Ready:true,Noise:{Mode:NoiseMode.Ambient}}&&(!provider.State.Busy||ambientWriter.Busy))ambientWriter.Submit(next);
        };
        settings=new Button{Content=Ui.Pick("›  Настройки наушников","›  Headphone settings"),Height=25,Margin=new(0,8,0,0),
            HorizontalAlignment=HorizontalAlignment.Left,Padding=new(8,0,8,0),FontFamily=Parallel.Font,FontSize=11,Tag="open-sony-sound"};
        AutomationProperties.SetName(settings,Ui.Pick("Настройки наушников Sony","Sony headphone settings"));
        settings.Click+=(_,_)=>open();Children.Add(settings);
        Loaded+=(_,_)=>{if(!attached){attached=true;provider.Changed+=Render;}Render();};
        Unloaded+=(_,_)=>{if(attached){attached=false;provider.Changed-=Render;}ambientWriter.CancelPending();};
        Render();
    }

    static void SetDockLeft(DockPanel panel,UIElement child){DockPanel.SetDock(child,Dock.Left);panel.Children.Add(child);}

    async Task SelectMode(NoiseMode mode)
    {
        var state=provider.State;
        if(modePending||!state.Connected||!state.Ready||state.Busy||state.Noise is not {} current||current.Mode==mode)return;
        modePending=true;ambientWriter.CancelPending();Render();
        try{await provider.Noise(mode,Math.Clamp(current.Level,1,20),current.Focus);}
        finally{modePending=false;Render();}
    }

    internal void Render()
    {
        var state=provider.State;
        // A previously seen compatible device remains reachable for offline
        // local presets. A user with no recognized device has no vacant pane.
        bool shown=provider.HasPairedDevice||state.Seen||state.Connected;
        Visibility old=Visibility;Visibility=shown?Visibility.Visible:Visibility.Collapsed;
        model.Text=string.IsNullOrWhiteSpace(state.Model)?"WH-1000XM6":state.Model;
        model.ToolTip=model.Text;
        bool ready=state.Connected&&state.Ready&&state.Noise!=null;
        connection.Text=!state.Connected?Ui.Pick("Не подключены","Disconnected"):state.Error=="confirm"?Ui.Pick("Изменение не подтверждено","Change not confirmed"):
            !ready?Ui.Pick("Управление недоступно","Controls unavailable"):state.Busy||modePending?Ui.Pick("Обновление…","Updating…"):Ui.Pick("Подключены","Connected");
        if(provider.OutputCodec is{} codec)connection.Text+=" · "+codec;
        connection.Foreground=ready&&state.Error==null?Parallel.Muted:Parallel.Warning;
        connection.ToolTip=connection.Text;
        foreach(var (mode,button) in modes)
        {
            bool selected=ready&&state.Noise!.Mode==mode;
            button.Background=selected?Parallel.Selected:Brushes.Transparent;
            button.IsEnabled=ready&&!state.Busy&&!modePending;
            if(button.Content is TextBlock caption)caption.Foreground=selected?Parallel.Ink:Parallel.Muted;
            AutomationProperties.SetItemStatus(button,selected?Ui.Pick("Выбрано","Selected"):"");
        }
        bool showAmbient=ready&&state.Noise!.Mode==NoiseMode.Ambient;
        ambientRow.Visibility=showAmbient?Visibility.Visible:Visibility.Collapsed;
        if(!showAmbient)ambientWriter.CancelPending();
        ambient.IsEnabled=showAmbient&&(!state.Busy||ambientWriter.Busy)&&!modePending;
        updating=true;
        try
        {
            if(showAmbient&&!ambient.IsMouseCaptureWithin&&!ambientWriter.Busy)
            {ambient.Value=Math.Clamp(state.Noise!.Level,1,20);ambientValue.Text=state.Noise.Level is>=1 and<=20?state.Noise.Level.ToString():"—";}
        }
        finally{updating=false;}
        settings.IsEnabled=shown;
        if(old!=Visibility)LayoutChanged?.Invoke();
    }
}
