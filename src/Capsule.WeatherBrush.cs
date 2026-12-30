using System.Linq;
using System.Windows.Media.Animation;

namespace WinNotch;

public partial class Capsule
{
    void UpdateParallelAmbientInk()
    {
        if(TryUpdateParallelUsageInk())SetWeatherGlow(false,false);
        else UpdateParallelWeatherInk();
    }

    // Rev2.2 distant-light is a brush on the actual outer capsule geometry.
    // It is not a nested page/card or overlay. Absolute mapping is important:
    // Body is the transparent 952-DIP virtual canvas, not the visible capsule.
    readonly RadialGradientBrush parallelWeatherInk=new()
    {
        MappingMode=BrushMappingMode.Absolute,
        ColorInterpolationMode=ColorInterpolationMode.SRgbLinearInterpolation,
        GradientStops=new GradientStopCollection
        {
            new(Color.FromRgb(0x10,0x20,0x2C),0),
            new(Color.FromRgb(0x0E,0x1A,0x25),.22),
            new(Color.FromRgb(0x08,0x10,0x18),.50),
            new(Color.FromRgb(0x02,0x06,0x0A),.73),
            new(Colors.Black,1)
        }
    };
    static readonly Color[] weatherIdle=[Color.FromRgb(0x10,0x20,0x2C),Color.FromRgb(0x0E,0x1A,0x25),Color.FromRgb(0x08,0x10,0x18),Color.FromRgb(0x02,0x06,0x0A),Colors.Black];
    static readonly Color[] weatherHover=[Color.FromRgb(0x17,0x3B,0x5A),Color.FromRgb(0x12,0x30,0x4A),Color.FromRgb(0x0B,0x1C,0x2A),Color.FromRgb(0x03,0x0B,0x12),Colors.Black];
    bool weatherGlowBright;
    long weatherGlowRevision;
    void SetWeatherGlow(bool bright,bool animate)
    {
        if(weatherGlowBright==bright&&(animate||!parallelWeatherInk.GradientStops.Any(stop=>stop.HasAnimatedProperties)))return;
        weatherGlowBright=bright;long revision=++weatherGlowRevision;
        Color[] colors=bright?weatherHover:weatherIdle;
        for(int i=0;i<colors.Length;i++)
        {
            var stop=parallelWeatherInk.GradientStops[i];Color from=stop.Color,to=colors[i];
            stop.BeginAnimation(GradientStop.ColorProperty,null);stop.Color=to;
            if(!animate||from==to)continue;
            var animation=new ColorAnimation(from,to,TimeSpan.FromMilliseconds(180))
            {FillBehavior=FillBehavior.Stop,EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}};
            animation.Completed+=(_,_)=>{if(revision==weatherGlowRevision)stop.BeginAnimation(GradientStop.ColorProperty,null);};
            stop.BeginAnimation(GradientStop.ColorProperty,animation);
        }
    }
    void UpdateParallelWeatherInk()
    {
        bool valid=SectionFirstMode&&Expanded&&!PageOpen&&!dragging&&!gameActive&&!DockDragging&&
            compactTab==CompactTab.Weather&&weather is { HasFreshAmbient:true };
        if(!valid)
        {
            SetWeatherGlow(false,false);
            if(ReferenceEquals(Body.Background,parallelWeatherInk))Body.Background=Brushes.Black;
            return;
        }
        SetWeatherGlow(weather!.WeatherGlowHovered,weather.WeatherGlowAnimate);
        var bounds=Body.Clip.Bounds;
        if(bounds.IsEmpty||bounds.Width<=0||bounds.Height<=0)return;
        // Coordinates remain upright even on a side edge. The native clip
        // controls the final shape, including attached shoulders.
        var centre=new Point(bounds.X+bounds.Width*.228,bounds.Y+bounds.Height*.451);
        double radiusX=bounds.Width*.23,radiusY=bounds.Height*.64;
        if(weather!.WeatherStacked)
        {
            // In a portrait reflow, the observation sits ABOVE the forecast.
            // Adapt the same outer brush to the measured observation height,
            // ending its natural falloff by that group's bottom. Do not mask
            // or paint a separate rectangular weather surface.
            var group=weather.ObservationBounds(Body);
            if(!group.IsEmpty)
            {centre.Y=group.Top+group.Height*.40;radiusY=group.Height*.60;radiusX=bounds.Width*.50;}
        }
        parallelWeatherInk.Center=parallelWeatherInk.GradientOrigin=centre;
        parallelWeatherInk.RadiusX=radiusX;parallelWeatherInk.RadiusY=radiusY;
        if(!ReferenceEquals(Body.Background,parallelWeatherInk))Body.Background=parallelWeatherInk;
    }
}
