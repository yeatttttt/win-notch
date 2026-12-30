using System.Windows.Controls;

namespace WinNotch.Widgets;

internal static class Oled
{
    internal static readonly (string Name, string Hex)[] Accents =
    [
        ("Фиолетовый", "#AD7BFF"), ("Салатовый", "#B9EA69"), ("Синий", "#4285FF"),
        ("Зелёный", "#24F29A"), ("Розовый", "#FF46BC"), ("Белый", "#FFFFFF"), ("Синий Parallel", "#0A84FF")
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
        target["LinearFocus"] = Accent(accent);
    }

    // Palette pilot overrides are local to the two approved section hosts.
    // Never replace the saved Accent resource or the rest of the app's styles.
    static readonly (string Key,string Hex)[] ImpulseTokens=[
        ("LinearText","#FFFFFF"),("LinearMuted","#B9BEC8"),("LinearBorder","#2B2C32"),
        ("LinearSurface","#101014"),("LinearHover","#1B1B22"),("LinearPressed","#202029"),
        ("LinearCpu","#189FFF"),("LinearRam","#19D8DE"),("LinearGpu","#FF63B0"),
        ("LinearPositive","#3BDF72"),("LinearError","#FF4E60"),("LinearRail","#282C32"),
        ("LinearMetricSurface","#101014"),("LinearStorage","#A8B1BD"),
        ("LinearFocus","#AC60FF"),("LinearNavFocus","#AC60FF")
    ];
    internal static void ApplyImpulse(ResourceDictionary target,bool enabled)
    {
        foreach(var (key,hex) in ImpulseTokens)
        {
            if(enabled)target[key]=BrushFrom(hex);
            else target.Remove(key);
        }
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
