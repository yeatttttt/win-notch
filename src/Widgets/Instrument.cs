namespace WinNotch.Widgets;

// Pilot-only font family. Three official static faces rather than WPF's variable-font
// default instance (Thin); the URI resolves embedded resources, never system fonts.
internal static class Instrument
{
    internal static readonly FontFamily Font = new(new Uri("pack://application:,,,/WinNotch;component/"), "./Fonts/#Montserrat, Segoe UI");
    internal static readonly Brush Text = Oled.BrushFrom("#F4F5F7");
    internal static readonly Brush Muted = Oled.BrushFrom("#A9AFB9");
    internal static readonly Brush Track = Oled.BrushFrom("#626872");
}