using System.Windows.Controls;

namespace WinNotch.Widgets;

internal static class Oled
{
    internal static readonly (string Name, string Hex)[] Accents =
    [
        ("Фиолетовый", "#AD7BFF"), ("Салатовый", "#B9EA69"), ("Синий", "#4285FF"),
        ("Зелёный", "#24F29A"), ("Розовый", "#FF46BC"), ("Белый", "#FFFFFF")
    ];
    internal static Brush Accent(int index) => BrushFrom(Accents[Math.Clamp(index, 0, Accents.Length - 1)].Hex);
    internal static SolidColorBrush BrushFrom(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    internal static void Apply(ResourceDictionary target, int accent)
    {
        target["Accent"] = Accent(accent);
    }

    internal static TextBlock Text(string value, double size = 13) => new()
    {
        Text = value, FontSize = size, TextWrapping = TextWrapping.Wrap
    };

    // Bind the style at run time, so content created before it joins the shell
    // picks up its theme and the active window's resource dictionary.
    internal static TextBlock Label(string value, string role = "LinearBody")
    {
        var label = new TextBlock { Text = value };
        label.SetResourceReference(FrameworkElement.StyleProperty, role);
        return label;
    }

    internal static ScrollViewer Scroll(FrameworkElement child)
    {
        var view = new ScrollViewer
        {
            Content = child, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        view.SetResourceReference(FrameworkElement.StyleProperty, "OledScroll");
        return view;
    }
}
