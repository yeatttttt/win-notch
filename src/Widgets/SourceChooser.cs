using System.Windows.Controls;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed partial class SourceChooser : DockPanel
{
    readonly Button screens = new() { Content = Ui.Pick("Экраны","Displays") };
    readonly Button windows = new() { Content = Ui.Pick("Окна","Windows") };
    readonly Button start = new() { Content = Ui.Pick("●   Начать запись","●   Start recording"),
        Background = Oled.BrushFrom("#73243D"), IsEnabled = false, Margin = new(0,6,0,0) };
    readonly StackPanel rows = new();
    readonly TextBlock hint = Oled.Text("",12);
    readonly ScrollViewer scroll;
    CaptureSource? selection;
    Button? selected;
    bool monitors = true;
    int request;

    internal SourceChooser(Action back, Action<Windows.Graphics.Capture.GraphicsCaptureItem> begin)
    {
        Height = 222;
        var tabs = new DockPanel();
        var settings = new Button { Content = Ui.Pick("‹  Параметры","‹  Settings"), Margin = new(0,0,10,0) };
        settings.Click += (_,_) => back();
        tabs.Children.Add(settings);
        var refresh = new Button { FontFamily = new("Segoe Fluent Icons"), Content = "\uE72C", Margin = new(10,0,0,0),
            ToolTip = Ui.Pick("Обновить список","Refresh sources") };
        refresh.Click += (_,_) => Load(monitors);
        SetDock(refresh,Dock.Right);
        tabs.Children.Add(refresh);
        var group = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
        group.Children.Add(screens);
        group.Children.Add(windows);
        windows.Margin = new(4,0,0,0);
        screens.Click += (_,_) => Load(true);
        windows.Click += (_,_) => Load(false);
        tabs.Children.Add(group);
        SetDock(tabs,Dock.Top);
        Children.Add(tabs);
        SetDock(start,Dock.Bottom);
        Children.Add(start);
        hint.Foreground = Brushes.Silver;
        hint.Margin = new(0,6,0,4);
        SetDock(hint,Dock.Top);
        Children.Add(hint);
        scroll = Oled.Scroll(rows);
        Children.Add(scroll);
        Loaded += (_,_) => Load(true);
        Unloaded += (_,_) => request++;
        start.Click += async (_,_) =>
        {
            if (selection is not { } target || !IsEnabled) return;
            IsEnabled = false;
            int id = request;
            try
            {
                var item = await Task.Run(target.Open);
                if (id == request && IsVisible) begin(item);
            }
            catch (Exception ex) { hint.Text = ex.Message; }
            finally { IsEnabled = true; }
        };
    }

    async void Load(bool displays)
    {
        monitors = displays;
        int id = ++request;
        selected = null;
        selection = null;
        start.IsEnabled = false;
        rows.Children.Clear();
        scroll.ScrollToTop();
        hint.Text = Ui.Pick("Поиск источников…","Finding sources…");
        foreach (var tab in new[] { screens,windows })
        {
            bool current = (tab == screens) == displays;
            tab.Background = current ? Oled.BrushFrom("#363043") : Brushes.Transparent;
            tab.Foreground = current ? Brushes.White : Brushes.Silver;
        }
        try
        {
            var sources = await Task.Run(() => CaptureSource.List(displays));
            if (id != request) return;
            hint.Text = displays ? Ui.Pick("Выберите экран целиком","Choose an entire display") :
                Ui.Pick("Выберите окно. Свёрнутые окна не показаны.","Choose a window. Minimized windows are hidden.");
            if (sources.Count == 0) hint.Text = Ui.Pick("Нет доступных источников. Обновите список.","No sources available. Refresh to try again.");
            foreach (var source in sources)
            {
                var line = new DockPanel { Width = 311 };
                line.Children.Add(new TextBlock { Text = displays ? "\uE7F4" : "\uE8A7", FontFamily = new("Segoe Fluent Icons"),
                    Width = 35, FontSize = 19, VerticalAlignment = VerticalAlignment.Center });
                var caption = new StackPanel();
                caption.Children.Add(new TextBlock { Text = source.Name, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13 });
                caption.Children.Add(new TextBlock { Text = source.Detail, FontSize = 11, Foreground = Brushes.Silver });
                line.Children.Add(caption);
                var tile = new Button { Content = line, Padding = new(4,6,4,6), Margin = new(0,1,3,3), ToolTip = source.Name };
                tile.Click += (_,_) =>
                {
                    if (selected != null) selected.ClearValue(BackgroundProperty);
                    selected = tile;
                    selection = source;
                    tile.Background = Oled.BrushFrom("#403059");
                    start.IsEnabled = true;
                };
                rows.Children.Add(tile);
            }
        }
        catch (Exception ex) { if (id == request) hint.Text = ex.Message; }
    }
}
