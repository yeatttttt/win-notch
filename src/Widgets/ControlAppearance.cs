using System.Globalization;
using System.Windows.Data;

namespace WinNotch.Widgets;

// Placeholder lives in the same template, font, and inner padding as the
// editable text; callers must not overlay a second, differently aligned label.
public static class InputField
{
    public static readonly DependencyProperty PlaceholderProperty=DependencyProperty.RegisterAttached(
        "Placeholder",typeof(string),typeof(InputField),new FrameworkPropertyMetadata(""));
    public static string GetPlaceholder(DependencyObject target)=>(string)target.GetValue(PlaceholderProperty);
    public static void SetPlaceholder(DependencyObject target,string value)=>target.SetValue(PlaceholderProperty,value??"");
}

// A filled action retains its own semantic surface during pointer interaction.
// In particular light actions never become charcoal with unreadable dark text.
// Keyboard focus is WPF's separate, neutral focus-visual adorner.
public sealed class ControlSurfaceConverter : IMultiValueConverter
{
    internal static Brush StateBrush(Brush original,bool hover,bool pressed,bool enabled)
    {
        if(!enabled||(!hover&&!pressed)||original is not SolidColorBrush solid)return original;
        Color color=solid.Color;
        if(color.A<8)return Oled.BrushFrom(pressed?"#29292D":"#202023");
        // Preserve hue, alpha and contrasting foreground. Light primary fills
        // become slightly muted, dark surfaces become a little brighter.
        double bright=(color.R*.2126+color.G*.7152+color.B*.0722)/255;
        double amount=pressed?.16:.085;
        int target=bright>.65?0:255;
        byte Mix(byte component)=>(byte)Math.Clamp(Math.Round(component+(target-component)*amount),0,255);
        var brush=new SolidColorBrush(Color.FromArgb(color.A,Mix(color.R),Mix(color.G),Mix(color.B))){Opacity=solid.Opacity};
        brush.Freeze();return brush;
    }
    public object Convert(object[] values,Type targetType,object parameter,CultureInfo culture)
    {
        if(values.Length<4||values[0] is not Brush brush)return DependencyProperty.UnsetValue;
        return StateBrush(brush,values[1] is true,values[2] is true,values[3] is true);
    }
    public object[] ConvertBack(object value,Type[] targetTypes,object parameter,CultureInfo culture)=>throw new NotSupportedException();
}
