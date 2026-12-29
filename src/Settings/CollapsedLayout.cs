using System.Linq;

namespace WinNotch.Settings;

// Logical DIP spacing only. Optional text is measured in WPF rather than
// reserving a fixed 180-DIP media or 104-DIP timer slot, and the presets never
// suppress an enabled live reading or control.
internal static class CollapsedLayout
{
    internal record struct Preset(double Outer, double Group, double Inner, double Minimum, double Title);
    internal static Preset For(CollapsedDensity value,bool parallel=false)=>parallel?new(44,8,4,64,value switch{CollapsedDensity.Compact=>0,CollapsedDensity.Detailed=>148,_=>96}):value switch
    {
        CollapsedDensity.Compact => new(18,6,3,96,96),
        CollapsedDensity.Detailed => new(36,14,7,200,220),
        _ => new(26,10,5,144,148)
    };
    internal static double SideDepth(CollapsedDensity value)=>value switch{CollapsedDensity.Compact=>32,CollapsedDensity.Detailed=>72,_=>44};
    internal static bool Adaptive(Preferences p)=>p.SectionFirst || p.Density!=CollapsedDensity.Standard ||
        !p.CollapsedMediaTitle || !p.CollapsedQuotaReset || !p.CollapsedWeatherTemperature || !p.CollapsedBatteryPercent;
    internal static double Span(Preset preset,params double[] segments)
    {
        var visible=segments.Where(v=>v>0).ToArray();
        return visible.Sum()+Math.Max(0,visible.Length-1)*preset.Group;
    }
    internal static bool BatteryText(bool showPercent,int level)=>showPercent || level<=5;
}
