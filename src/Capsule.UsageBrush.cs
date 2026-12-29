using System.Linq;
using WinNotch.Integration;

namespace WinNotch;

public partial class Capsule
{
    // Rev3 retains the accepted dim Rev2 lights on the outer Capsule path.
    // These are static geometry drawings, not WPF panels, effects or bitmaps.
    // Cache the last exact mask/placements: polling and unrelated layout passes
    // must not introduce their own render loop.
    DrawingBrush? parallelUsageInk;
    Rect usageInkBounds=Rect.Empty;
    (string Id,Point Center,double Rx,double Ry)[] usageInkLights=[];

    static RadialGradientBrush UsageLight(string id)
    {
        Color color=id switch
        {
            AiUsageProviders.Codex=>Color.FromRgb(0x1C,0x31,0x54),
            AiUsageProviders.Claude=>Color.FromRgb(0x3B,0x26,0x18),
            AiUsageProviders.Antigravity=>Color.FromRgb(0x29,0x1C,0x41),
            _=>Color.FromRgb(0x30,0x30,0x36)
        };
        var factors=new[]{1d,.91,.48,.12,0};
        var offsets=new[]{0d,.18,.45,.72,1};
        var brush=new RadialGradientBrush
        {
            MappingMode=BrushMappingMode.RelativeToBoundingBox,
            ColorInterpolationMode=ColorInterpolationMode.SRgbLinearInterpolation,
            Center=new(.5,.5),GradientOrigin=new(.5,.5),RadiusX=.5,RadiusY=.5
        };
        for(int i=0;i<offsets.Length;i++)
            brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Round(255*.68*factors[i]),color.R,color.G,color.B),offsets[i]));
        brush.Freeze();
        return brush;
    }

    bool TryUpdateParallelUsageInk()
    {
        bool valid=SectionFirstMode&&Expanded&&!PageOpen&&!dragging&&!gameActive&&!DockDragging&&
            compactTab==CompactTab.Codex&&usage!=null;
        Rect bounds=Body.Clip.Bounds;
        var groups=valid?usage!.AmbientGroups(Body):[];
        if(!valid||bounds.IsEmpty||bounds.Width<=0||bounds.Height<=0||groups.Length==0)
        {
            if(parallelUsageInk!=null&&ReferenceEquals(Body.Background,parallelUsageInk))Body.Background=Brushes.Black;
            return false;
        }
        // Wide approved C: measured equal columns give x 113/291/469/647
        // inside 760 DIP, y 125 (137 with side shoulder). On narrow screens
        // anchor to the live reflowed provider row rather than invisible slots.
        bool roomy=usage!.FourColumns&&bounds.Width>=700;
        var lights=groups.Select(group=>
        {
            var lane=group.Bounds;
            return (Id:group.Id,Center:new Point(lane.Left+lane.Width/2,
                roomy?bounds.Top+125+(Side?12:0):lane.Top+lane.Height*.6),
                Rx:roomy?104:Math.Min(104,lane.Width*.58),
                Ry:roomy?98:Math.Min(98,lane.Height*.86));
        }).ToArray();

        if(parallelUsageInk==null||usageInkBounds!=bounds||!usageInkLights.SequenceEqual(lights))
        {
            var drawing=new DrawingGroup();
            drawing.Children.Add(new GeometryDrawing(Brushes.Black,null,new RectangleGeometry(bounds)));
            foreach(var light in lights)
                drawing.Children.Add(new GeometryDrawing(UsageLight(light.Id),null,new EllipseGeometry(light.Center,light.Rx,light.Ry)));
            var brush=new DrawingBrush(drawing)
            {
                ViewboxUnits=BrushMappingMode.Absolute,ViewportUnits=BrushMappingMode.Absolute,
                Viewbox=bounds,Viewport=bounds,Stretch=Stretch.Fill,TileMode=TileMode.None
            };
            brush.Freeze();
            parallelUsageInk=brush;usageInkBounds=bounds;usageInkLights=lights;
        }
        if(!ReferenceEquals(Body.Background,parallelUsageInk))Body.Background=parallelUsageInk;
        return true;
    }
}
