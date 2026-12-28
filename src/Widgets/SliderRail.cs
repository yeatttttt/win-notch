using System.Windows.Controls;

namespace WinNotch.Widgets;

// Layout-independent rail: the indicated fraction is always the slider value,
// not the size of a RepeatButton supplied by a ControlTemplate.
public sealed class SliderRail : FrameworkElement
{
    static DependencyProperty Number(string name,double value) => DependencyProperty.Register(name,typeof(double),typeof(SliderRail),
        new FrameworkPropertyMetadata(value,FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MinimumProperty=Number(nameof(Minimum),0);
    public static readonly DependencyProperty MaximumProperty=Number(nameof(Maximum),1);
    public static readonly DependencyProperty ValueProperty=Number(nameof(Value),0);
    public static readonly DependencyProperty ThumbSizeProperty=Number(nameof(ThumbSize),12);
    public static readonly DependencyProperty ThicknessProperty=Number(nameof(Thickness),4);
    public static readonly DependencyProperty ThumbCenteredEndsProperty=DependencyProperty.Register(nameof(ThumbCenteredEnds),typeof(bool),typeof(SliderRail),
        new FrameworkPropertyMetadata(false,FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty OrientationProperty=DependencyProperty.Register(nameof(Orientation),typeof(Orientation),typeof(SliderRail),
        new FrameworkPropertyMetadata(Orientation.Horizontal,FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty RailBrushProperty=DependencyProperty.Register(nameof(RailBrush),typeof(Brush),typeof(SliderRail),
        new FrameworkPropertyMetadata(Brushes.DimGray,FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FillBrushProperty=DependencyProperty.Register(nameof(FillBrush),typeof(Brush),typeof(SliderRail),
        new FrameworkPropertyMetadata(Brushes.White,FrameworkPropertyMetadataOptions.AffectsRender));
    public double Minimum {get=>(double)GetValue(MinimumProperty);set=>SetValue(MinimumProperty,value);}
    public double Maximum {get=>(double)GetValue(MaximumProperty);set=>SetValue(MaximumProperty,value);}
    public double Value {get=>(double)GetValue(ValueProperty);set=>SetValue(ValueProperty,value);}
    public double ThumbSize {get=>(double)GetValue(ThumbSizeProperty);set=>SetValue(ThumbSizeProperty,value);}
    public double Thickness {get=>(double)GetValue(ThicknessProperty);set=>SetValue(ThicknessProperty,value);}
    public bool ThumbCenteredEnds {get=>(bool)GetValue(ThumbCenteredEndsProperty);set=>SetValue(ThumbCenteredEndsProperty,value);}
    public Orientation Orientation {get=>(Orientation)GetValue(OrientationProperty);set=>SetValue(OrientationProperty,value);}
    public Brush RailBrush {get=>(Brush)GetValue(RailBrushProperty);set=>SetValue(RailBrushProperty,value);}
    public Brush FillBrush {get=>(Brush)GetValue(FillBrushProperty);set=>SetValue(FillBrushProperty,value);}
    internal static double FillLength(double length,double thumb,double min,double max,double value)
    {
        if(length<=0 || max<=min || !double.IsFinite(value))return 0;
        double fraction=Math.Clamp((value-min)/(max-min),0,1);
        if(fraction==0)return 0;
        if(fraction==1)return length;
        double half=Math.Clamp(thumb,0,length)/2;
        return half+fraction*(length-2*half);
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        bool vertical=Orientation==System.Windows.Controls.Orientation.Vertical;
        double length=vertical?ActualHeight:ActualWidth, cross=vertical?ActualWidth:ActualHeight;
        if(length<=0||cross<=0)return;
        double thick=Math.Min(Thickness,cross), offset=(cross-thick)/2, r=thick/2, fill=FillLength(length,ThumbSize,Minimum,Maximum,Value);
        double inset=ThumbCenteredEnds?Math.Clamp(ThumbSize/2,0,length/2):0;
        double usable=length-2*inset;
        if(usable<=0)return;
        if(ThumbCenteredEnds)fill=FillLength(usable,0,Minimum,Maximum,Value);
        Rect Area(double start,double size)=>vertical?new(offset,inset+start,thick,size):new(inset+start,offset,size,thick);
        dc.DrawRoundedRectangle(RailBrush,null,Area(0,usable),r,r);
        if(fill>0)dc.DrawRoundedRectangle(FillBrush,null,Area(vertical?usable-fill:0,fill),r,r);
    }
}
