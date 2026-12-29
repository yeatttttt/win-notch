namespace WinNotch;

public partial class Capsule
{
    void UpdateParallelAmbientInk()
    {
        if(!TryUpdateParallelUsageInk())UpdateParallelWeatherInk();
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
    void UpdateParallelWeatherInk()
    {
        bool valid=SectionFirstMode&&Expanded&&!PageOpen&&!dragging&&!gameActive&&!DockDragging&&
            compactTab==CompactTab.Weather&&weather is { HasFreshAmbient:true };
        if(!valid)
        {
            if(ReferenceEquals(Body.Background,parallelWeatherInk))Body.Background=Brushes.Black;
            return;
        }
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
