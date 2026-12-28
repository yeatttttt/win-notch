using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace WinNotch.Widgets;

// WPF's IsMoveToPointEnabled jumps on a rail click but does not transfer
// the pressed pointer to the thumb. Keep one capture from down to up instead.
public static class TrackDrag
{
    static readonly DependencyProperty GestureProperty=DependencyProperty.RegisterAttached("Gesture",typeof(Gesture),typeof(TrackDrag),new PropertyMetadata(null));
    public static readonly DependencyProperty EnabledProperty=DependencyProperty.RegisterAttached("Enabled",typeof(bool),typeof(TrackDrag),
        new PropertyMetadata(false,(d,e)=>{if(e.NewValue is true&&d is Slider slider)Attach(slider);}));
    public static bool GetEnabled(DependencyObject target)=>(bool)target.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject target,bool value)=>target.SetValue(EnabledProperty,value);
    internal static Gesture Attach(Slider slider)
    {
        if(slider.GetValue(GestureProperty) is Gesture current)return current;
        var gesture=new Gesture(slider);slider.SetValue(GestureProperty,gesture);return gesture;
    }
    internal static double ValueAt(double coordinate,double length,double thumb,double min,double max,bool reversed)
    {
        double travel=Math.Max(0,length-thumb);
        if(travel<=0||max<=min)return min;
        double fraction=Math.Clamp((coordinate-thumb/2)/travel,0,1);
        return min+(reversed?1-fraction:fraction)*(max-min);
    }
    internal static double Snap(double value,double min,double max,double frequency)
    {
        value=Math.Clamp(value,min,max);
        if(frequency<=0||value==min||value==max)return value;
        double lower=min+Math.Floor((value-min)/frequency)*frequency,upper=Math.Min(max,lower+frequency);
        return value-lower<upper-value?lower:upper;
    }
    internal sealed class Gesture
    {
        readonly Slider slider;
        Track? track;
        double offset;
        internal bool Active {get;private set;}
        internal event Action? Started, Finished;
        internal event Action<double>? Input;
        internal Gesture(Slider target)
        {
            slider=target;
            slider.AddHandler(Mouse.PreviewMouseDownEvent,new MouseButtonEventHandler(Down),true);
            slider.AddHandler(Mouse.PreviewMouseMoveEvent,new MouseEventHandler(Move),true);
            slider.AddHandler(Mouse.PreviewMouseUpEvent,new MouseButtonEventHandler(Up),true);
            slider.LostMouseCapture+=(_,_)=>{if(Active&&!slider.IsMouseCaptured)Finish();};
            slider.IsEnabledChanged+=(_,_)=>{if(!slider.IsEnabled)Finish();};
            slider.Unloaded+=(_,_)=>Finish();
        }
        bool Vertical=>slider.Orientation==Orientation.Vertical;
        bool Reversed=>Vertical!=slider.IsDirectionReversed;
        double Length=>Vertical?track!.ActualHeight:track!.ActualWidth;
        double Thumb=>Vertical?track!.Thumb.ActualHeight:track!.Thumb.ActualWidth;
        double Coordinate(MouseEventArgs e)
        {
            var point=e.GetPosition(track);
            return Vertical?point.Y:point.X;
        }
        void Down(object sender,MouseButtonEventArgs e)
        {
            if(e.ChangedButton!=MouseButton.Left||!slider.IsEnabled||Active)return;
            slider.ApplyTemplate();
            track=slider.Template?.FindName("PART_Track",slider) as Track;
            if(track?.Thumb==null||Length<=0)return;
            double pos=Coordinate(e),thumb=Thumb;
            double fraction=slider.Maximum<=slider.Minimum?0:(slider.Value-slider.Minimum)/(slider.Maximum-slider.Minimum);
            double center=thumb/2+(Reversed?1-fraction:fraction)*Math.Max(0,Length-thumb);
            offset=Math.Abs(pos-center)<=thumb/2?pos-center:0;
            if(!slider.CaptureMouse())return;
            Active=true;e.Handled=true;
            if(slider.Focusable)slider.Focus();
            Started?.Invoke();Update(e);
        }
        void Move(object sender,MouseEventArgs e)
        {
            if(!Active)return;
            if(e.LeftButton!=MouseButtonState.Pressed){Finish();return;}
            Update(e);e.Handled=true;
        }
        void Up(object sender,MouseButtonEventArgs e)
        {
            if(!Active||e.ChangedButton!=MouseButton.Left)return;
            Update(e);e.Handled=true;Finish();
        }
        void Update(MouseEventArgs e)
        {
            if(track==null||!Active)return;
            double value=ValueAt(Coordinate(e)-offset,Length,Thumb,slider.Minimum,slider.Maximum,Reversed);
            if(slider.IsSnapToTickEnabled)
            {
                if(slider.Ticks is {Count:>0} ticks)
                {
                    double nearest=slider.Minimum,dist=Math.Abs(value-nearest);
                    foreach(var tick in ticks)
                        if(tick>=slider.Minimum&&tick<=slider.Maximum&&Math.Abs(value-tick)<dist){nearest=tick;dist=Math.Abs(value-tick);}
                    value=Math.Abs(slider.Maximum-value)<dist?slider.Maximum:nearest;
                }
                else value=Snap(value,slider.Minimum,slider.Maximum,slider.TickFrequency);
            }
            slider.SetCurrentValue(RangeBase.ValueProperty,value);
            Input?.Invoke(slider.Value);
        }
        void Finish()
        {
            if(!Active)return;
            Active=false;track=null;
            if(slider.IsMouseCaptured)slider.ReleaseMouseCapture();
            Finished?.Invoke();
        }
    }
}
