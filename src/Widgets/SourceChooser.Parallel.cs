using System.Collections.Generic;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using WinNotch.Integration;
using Windows.Graphics.Capture;

namespace WinNotch.Widgets;

// Only the production operation opens a GraphicsCaptureItem, after the
// existing handle/identity validation in CaptureSource.Open. Fixtures supply
// metadata and a callback; they never enumerate or open the desktop.
internal readonly record struct RecordingPlan(bool System,bool Microphone,int Height,int Fps,int Mbps);
internal sealed record ConfirmedRecordingSource(Action<RecordingPlan,Action<GraphicsCaptureItem,RecordingPlan>> Deliver);
internal sealed record RecordingSourceOperations(
    Func<bool,Task<IReadOnlyList<CaptureSource>>> ListAsync,
    Func<CaptureSource,Task<ConfirmedRecordingSource>> OpenAsync,
    bool RequireVisible=true)
{
    internal static RecordingSourceOperations Native()=>new(
        displays=>Task.Run<IReadOnlyList<CaptureSource>>(()=>CaptureSource.List(displays)),
        source=>Task.Run(()=>{
            var item=source.Open();
            return new ConfirmedRecordingSource((plan,begin)=>begin(item,plan));
        }));
}

internal sealed partial class SourceChooser
{
    internal enum SourceState { Loading, Ready, Selected, Empty, Unavailable, Failed, Opening }
    readonly RecordingSourceOperations? operations;
    UniformGrid? parallelTiles;
    Button? refreshParallel;
    SourceState parallelState;int confirmationVersion;bool retired;
    internal SourceState PresentationState=>parallelState;
    internal CaptureSource? SelectedSource=>selection;
    internal bool CanConfirm=>!retired&&operations!=null&&parallelState==SourceState.Selected&&selection!=null;
    internal void RetireParallel(){retired=true;request++;confirmationVersion++;selection=null;selected=null;SourceStateChanged?.Invoke();}
    internal bool ParallelPresentation=>operations!=null;
    internal event Action? SourceStateChanged;
    internal Button? BackAction {get;private set;}
    internal void AttachBack(Action close)
    {
        if(BackAction!=null||Children[0] is not DockPanel heading)return;
        var title=heading.Children.OfType<TextBlock>().Single();title.Text=Ui.Pick("Запись экрана","Record screen");
        var back=BackAction=new Button{Content="‹",Width=24,Height=24,FontSize=18,Margin=new(0,0,4,0),Padding=new(0),Background=Brushes.Transparent,Foreground=Parallel.Muted,BorderThickness=new(0)};
        AutomationProperties.SetName(back,Ui.Pick("Назад к утилитам","Back to tools"));back.ToolTip=Ui.Pick("Назад к утилитам","Back to tools");
        back.Click+=(_,_)=>close();SetDock(back,Dock.Left);heading.Children.Insert(1,back);
    }

    internal SourceChooser(RecordingSourceOperations operations)
    {
        this.operations=operations;
        Height=258;Parallel.ApplyHeader(Resources);
        var heading=new DockPanel{Margin=new(0,0,0,7)};
        refreshParallel=new Button{Content="\uE72C",FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets"),FontSize=14,
            Width=28,Height=26,Background=Brushes.Transparent,BorderThickness=new(0),Padding=new(4),Foreground=Parallel.Muted};
        refreshParallel.ToolTip=Ui.Pick("Обновить список","Refresh sources");
        AutomationProperties.SetName(refreshParallel,Ui.Pick("Обновить источники","Refresh recording sources"));
        refreshParallel.Click+=async (_,_)=>{if(parallelState!=SourceState.Opening)await LoadParallelAsync(monitors);};
        SetDock(refreshParallel,Dock.Right);heading.Children.Add(refreshParallel);
        var title=Parallel.Text(Ui.Pick("Источник","Source"),15,Parallel.Ink,true);
        title.VerticalAlignment=VerticalAlignment.Center;heading.Children.Add(title);
        SetDock(heading,Dock.Top);Children.Add(heading);

        var tabs=new UniformGrid{Rows=1,Margin=new(0,0,0,8)};
        foreach(var tab in new[]{screens,windows})
        {
            tab.Height=26;tab.FontFamily=Parallel.Font;tab.FontSize=11.5;tab.Padding=new(4,2,4,2);tab.BorderThickness=new(0);
            tabs.Children.Add(tab);
        }
        windows.Margin=new(3,0,0,0);
        AutomationProperties.SetName(screens,Ui.Pick("Экраны","Displays"));
        AutomationProperties.SetName(windows,Ui.Pick("Окна","Windows"));
        screens.Click+=async (_,_)=>{if(parallelState!=SourceState.Opening)await LoadParallelAsync(true);};
        windows.Click+=async (_,_)=>{if(parallelState!=SourceState.Opening)await LoadParallelAsync(false);};
        var tabRail=new Border{Child=tabs};
        SetDock(tabRail,Dock.Top);Children.Add(tabRail);

        hint.FontFamily=Parallel.Font;hint.FontSize=10.5;hint.Foreground=Parallel.Muted;
        hint.TextWrapping=TextWrapping.Wrap;hint.TextTrimming=TextTrimming.None;hint.Margin=new(0,0,0,6);
        AutomationProperties.SetLiveSetting(hint,AutomationLiveSetting.Polite);
        SetDock(hint,Dock.Top);Children.Add(hint);
        parallelTiles=new UniformGrid{Columns=2,HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Top,ClipToBounds=true};
        scroll=Oled.Scroll(parallelTiles);ScrollViewer.SetCanContentScroll(scroll,false);
        Children.Add(scroll);
        SizeChanged+=(_,e)=>{if(e.WidthChanged)parallelTiles.Columns=e.NewSize.Width<260?1:2;};
        Loaded+=async (_,_)=>await LoadParallelAsync(monitors);
        Unloaded+=(_,_)=>{request++;selection=null;selected=null;};
        ApplyParallelTabs();
        SetParallelState(SourceState.Loading,Ui.Pick("Поиск источников…","Finding sources…"));
    }

    void ApplyParallelTabs()
    {
        foreach(var tab in new[]{screens,windows})
        {
            bool current=(tab==screens)==monitors;
            tab.Background=current?Parallel.Selected:Parallel.Fill;tab.Foreground=current?Parallel.Ink:Parallel.Muted;
            AutomationProperties.SetItemStatus(tab,current?Ui.Pick("Выбрано","Selected"):"");
        }
    }

    void SetParallelState(SourceState state,string message)
    {
        parallelState=state;hint.Text=message;
        hint.ToolTip=null;AutomationProperties.SetHelpText(hint,"");
        hint.Foreground=state is SourceState.Unavailable or SourceState.Failed?Parallel.Danger:Parallel.Muted;
        bool opening=state==SourceState.Opening;
        screens.IsEnabled=windows.IsEnabled=!opening;
        if(refreshParallel!=null)refreshParallel.IsEnabled=!opening;
        if(parallelTiles!=null)parallelTiles.IsEnabled=!opening;
        SourceStateChanged?.Invoke();
    }

    internal async Task LoadParallelAsync(bool displays)
    {
        if(retired||operations==null||parallelTiles==null)return;
        monitors=displays;int id=++request;
        selected=null;selection=null;confirmationVersion++;parallelTiles.Children.Clear();scroll.ScrollToTop();ApplyParallelTabs();
        SetParallelState(SourceState.Loading,Ui.Pick("Поиск источников…","Finding sources…"));
        try
        {
            var sources=await operations.ListAsync(displays);
            if(id!=request)return;
            foreach(var source in sources)
            {
                var tile=ParallelSourceTile(source,id);
                parallelTiles.Children.Add(tile);
            }
            SetParallelState(sources.Count==0?SourceState.Empty:SourceState.Ready,sources.Count==0?
                Ui.Pick("Нет доступных источников. Обновите список.","No sources available. Refresh to try again."):
                displays?Ui.Pick("Выберите экран целиком.","Choose an entire display."):
                Ui.Pick("Выберите окно. Свёрнутые окна скрыты.","Choose a window. Minimized windows are hidden."));
        }
        catch(Exception ex)
        {
            if(id==request)
            {
                SetParallelState(SourceState.Failed,Ui.Pick("Не удалось получить источники. Обновите список.","Could not load sources. Refresh to try again."));
                hint.ToolTip=ex.Message;AutomationProperties.SetHelpText(hint,ex.Message);
            }
        }
    }

    Button ParallelSourceTile(CaptureSource source,int id)
    {
        // Genuine titles/geometry or process label only. Icons identify the
        // source type; they are not screenshots, previews or active capture.
        var content=new StackPanel{HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Center,ClipToBounds=true};
        var glyph=new TextBlock{Text=source.Monitor?"\uE7F4":"\uE8A7",FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize=24,Foreground=Parallel.Muted,HorizontalAlignment=HorizontalAlignment.Center,Margin=new(0,2,0,5)};
        content.Children.Add(glyph);
        var name=Parallel.Text(source.Name,11.5,Parallel.Ink,true);name.TextAlignment=TextAlignment.Center;
        name.MaxWidth=172;content.Children.Add(name);
        if(!string.IsNullOrWhiteSpace(source.Detail))
        {
            var detail=Parallel.Text(source.Detail,10,Parallel.Muted);detail.TextAlignment=TextAlignment.Center;
            detail.MaxWidth=172;detail.Margin=new(0,2,0,0);content.Children.Add(detail);
        }
        var tile=new Button{Content=content,MinHeight=80,Margin=new(2,0,2,6),Padding=new(5,5,5,5),
            HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Center,
            BorderThickness=new(1),BorderBrush=Parallel.Hairline,Background=Brushes.Transparent,ToolTip=source.Name};
        AutomationProperties.SetName(tile,source.Name);
        AutomationProperties.SetHelpText(tile,source.Detail);
        // Keep the text constrained to the actual equal-width tile, even for
        // very long window titles, and expose the complete title in the tooltip.
        tile.SizeChanged+=(_,e)=>
        {
            if(!e.WidthChanged)return;
            double width=Math.Max(0,e.NewSize.Width-14);
            foreach(var text in content.Children.OfType<TextBlock>())text.MaxWidth=width;
        };
        tile.Click+=(_,_)=>{
            if(id!=request||parallelState==SourceState.Opening)return;
            ClearParallelSelection();
            selection=source;selected=tile;tile.BorderBrush=Parallel.Cpu;tile.Background=Parallel.Fill;
            glyph.Foreground=Parallel.Ink;
            AutomationProperties.SetItemStatus(tile,Ui.Pick("Выбрано","Selected"));
            SetParallelState(SourceState.Selected,Ui.Pick("Источник выбран.","Source selected."));
        };
        return tile;
    }

    void ClearParallelSelection()
    {
        if(selected!=null)
        {
            selected.BorderBrush=Parallel.Hairline;selected.Background=Brushes.Transparent;
            if(selected.Content is StackPanel content&&content.Children.Count>0&&content.Children[0] is TextBlock glyph)
                glyph.Foreground=Parallel.Muted;
            AutomationProperties.SetItemStatus(selected,"");
        }
        selected=null;selection=null;confirmationVersion++;
    }

    internal void ReportParallelStartFailure(Exception error)
    {
        ClearParallelSelection();
        SetParallelState(SourceState.Failed,Ui.Pick("Не удалось начать запись. ","Could not start recording. ")+error.Message);
    }

    internal async Task<ConfirmedRecordingSource?> ConfirmParallelAsync()
    {
        if(operations==null||!CanConfirm||selection is not CaptureSource target||(operations.RequireVisible&&!IsVisible))return null;
        int id=request,version=++confirmationVersion;
        SetParallelState(SourceState.Opening,Ui.Pick("Проверка выбранного источника…","Checking selected source…"));
        try
        {
            var confirmed=await operations.OpenAsync(target);
            if(id!=request||version!=confirmationVersion||!ReferenceEquals(selection,target)||(operations.RequireVisible&&!IsVisible))return null;
            SetParallelState(SourceState.Selected,Ui.Pick("Источник проверен.","Source verified."));
            bool delivered=false;
            return new ConfirmedRecordingSource((plan,begin)=>{
                // A verified item is a one-shot result belonging to this
                // exact selection and route, not a reusable permission.
                if(delivered||id!=request||version!=confirmationVersion||!ReferenceEquals(selection,target)||(operations.RequireVisible&&!IsVisible))return;
                delivered=true;confirmed.Deliver(plan,begin);
            });
        }
        catch(Exception ex)
        {
            if(id==request)
            {
                ClearParallelSelection();
                SetParallelState(SourceState.Unavailable,Ui.Pick("Источник недоступен. Запись не начата. Обновите список.","Source unavailable. Recording did not start. Refresh sources."));
                hint.ToolTip=ex.Message;AutomationProperties.SetHelpText(hint,ex.Message);
            }
            return null;
        }
    }
}
