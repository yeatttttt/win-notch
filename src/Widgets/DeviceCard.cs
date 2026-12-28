using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Shapes;
using Path = System.IO.Path;

namespace WinNotch.Widgets;

internal sealed class DeviceCard : Border
{
    static string FileName => Path.Combine(Voice.ObsidianNotes.DataFolder, "device-types.json");
    static readonly object gate = new();
    internal static Dictionary<string,int> Load()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string,int>>(File.ReadAllText(FileName)) ?? []; }
        catch { return []; }
    }
    static void Save(string id, int value)
    {
        lock (gate)
        {
            var types = Load();
            if (value == 0) types.Remove(id); else types[id] = value;
            Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
            File.WriteAllText(FileName + ".tmp", JsonSerializer.Serialize(types));
            File.Move(FileName + ".tmp", FileName, true);
        }
    }

    internal static readonly string[] Icons = ["\uE772","\uE7F6","\uE962","\uE765","\uE7F8","\uE7FC","\uE8EA","\uE995"];
    internal static int Kind(string id,string name,IReadOnlyDictionary<string,int> types)
        => types.TryGetValue(id,out int kind)&&kind>0&&kind<Icons.Length?kind:Guess(id,name);
    static int Guess(string id, string name)
    {
        var n = name.ToLowerInvariant();
        if (id == "pc") return 4;
        if (id == "g435" || Headphones.SonyProtocol.IsXm6(name) || n.Contains("head") || n.Contains("buds") || n.Contains("науш") || n.Contains("pods")) return 1;
        if (id == "r1se" || n.Contains("mouse") || n.Contains("мыш")) return 2;
        if (n.Contains("cidoo") || n.Contains("qk61") || n.Contains("keyboard") || n.Contains("клав")) return 3;
        if (n.Contains("gamepad") || n.Contains("controller") || n.Contains("xbox")) return 5;
        if (n.Contains("станция") || n.Contains("speaker")) return 7;
        return 0;
    }

    internal DeviceCard(string id, string name, int? level, Dictionary<string,int> types, Action? open = null, string? connection = null)
    {
        Margin = new(3); Padding = new(3,0,3,7);
        CornerRadius = new(7);
        SetResourceReference(BackgroundProperty, "LinearSurface");
        var panel = new StackPanel();
        var root = new Grid();
        Child = root;
        root.Children.Add(panel);
        var dial = new Grid { Height = 64, Width = 66, Margin = new(0,12,0,0) };
        if (open != null)
        {
            var launch = SonyUi.Button("",open,true);
            launch.Content = dial; launch.Padding = new(0); launch.BorderThickness = new(0); launch.Background = Brushes.Transparent;
            System.Windows.Automation.AutomationProperties.SetName(launch, Ui.Pick("Управление наушниками Sony", "Sony headphone controls"));
            panel.Children.Add(launch);
        }
        else panel.Children.Add(dial);
        var color = level switch { null => Brushes.Silver, <= 20 => Brushes.Orange, _ => Brushes.MediumSpringGreen };
        void Arc(double fraction, Brush brush)
        {
            if (fraction <= 0) return;
            dial.Children.Add(new Ellipse { Width = 57, Height = 57, Stroke = brush, StrokeThickness = 4,
                StrokeDashCap = PenLineCap.Round, StrokeDashArray = new DoubleCollection { Math.PI * 53 / 4 * .76 * fraction, 60 },
                RenderTransformOrigin = new(.5,.5), RenderTransform = new RotateTransform(133.2) });
        }
        Arc(1, Oled.BrushFrom("#343441")); Arc((level ?? 0)/100d, color);
        string[] icons=Icons;
        var glyph = new TextBlock { FontFamily = new("Segoe Fluent Icons"), FontSize = 19,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        dial.Children.Add(glyph);
        dial.Children.Add(new TextBlock { Text = level is int p ? $"{p}%" : "—", Foreground = color, FontSize = 11, FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom });
        panel.Children.Add(new TextBlock { Text = name, TextAlignment = TextAlignment.Center, ToolTip = name,
            TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 11, Margin = new(0,5,0,0) });
        string[] labels = Ui.English ? ["Auto","Headphones","Mouse","Keyboard","PC","Gamepad","Phone","Speaker"]
            : ["Авто","Наушники","Мышь","Клавиатура","ПК","Геймпад","Телефон","Колонка"];
        var kind = new ComboBox { ItemsSource = labels, SelectedIndex = Math.Clamp(types.GetValueOrDefault(id),0,icons.Length-1),
            FontSize = 11, ToolTip = Ui.Pick("Тип устройства","Device type") };
        void Show() => glyph.Text = icons[kind.SelectedIndex > 0 ? kind.SelectedIndex : Guess(id,name)];
        Show();
        kind.SelectionChanged += async (_,_) =>
        {
            Show();
            int index = kind.SelectedIndex;
            kind.IsEnabled = false;
            try { await Task.Run(() => Save(id,index)); }
            catch (Exception ex) { kind.ToolTip = ex.Message; }
            finally { kind.IsEnabled = true; }
        };
        kind.Width = kind.Height = 22;
        kind.HorizontalAlignment = HorizontalAlignment.Right;
        kind.VerticalAlignment = VerticalAlignment.Top;
        kind.SetResourceReference(ItemsControl.ItemContainerStyleProperty,"DeviceTypeChoice");
        kind.SetResourceReference(Control.TemplateProperty,"DeviceTypeEditor");
        System.Windows.Automation.AutomationProperties.SetName(kind,Ui.Pick("Изменить тип устройства", "Edit device type"));
        root.Children.Add(kind);
        if (open != null)
        {
            panel.Children.Add(SonyUi.Text(connection ?? "", 10));
            panel.Children.Add(SonyUi.Button(Ui.Pick("Управление", "Controls"), open, true));
        }
    }
}
