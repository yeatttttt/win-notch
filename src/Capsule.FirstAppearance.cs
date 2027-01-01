using System.Windows.Media.Animation;
using WinNotch.Settings;

namespace WinNotch;

public partial class Capsule
{
    const double FirstAppearanceOpacity=.45;
    const double FirstAppearanceLength=.92;
    const double FirstAppearanceDepth=.82;
    static readonly TimeSpan FirstAppearanceDuration=TimeSpan.FromMilliseconds(260);
    // This transform precedes the existing visibility/placement transforms.
    // It changes only rendered pixels, never the canonical mask, layout or HWND.
    readonly ScaleTransform firstAppearanceScale=new(1,1);
    bool firstAppearanceConsumed,firstAppearancePending;
    ClockGroup? firstAppearanceClock;

    internal static ParallelTimeline FirstAppearanceTimeline()
    {
        DoubleAnimation Travel(double from)=>new(from,1,FirstAppearanceDuration)
        {
            EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},
            FillBehavior=FillBehavior.Stop
        };
        return new ParallelTimeline
        {
            Duration=new Duration(FirstAppearanceDuration),FillBehavior=FillBehavior.Stop,
            Children={Travel(FirstAppearanceOpacity),Travel(FirstAppearanceLength),Travel(FirstAppearanceDepth)}
        };
    }

    // The local top edge maps to the screen-facing edge for left/right docked
    // collapsed capsules. Bottom is the only inverted local anchor.
    void AnchorFirstAppearance()
    {
        if(!firstAppearancePending&&firstAppearanceClock==null)return;
        var bounds=Body.Clip.Bounds;
        firstAppearanceScale.CenterX=bounds.Left+bounds.Width/2;
        firstAppearanceScale.CenterY=Position.Edge==DockEdge.Bottom?bounds.Bottom:bounds.Top;
    }

    // Visibility can be raised during synchronous startup work before the
    // compositor paints. Hold the initial state, then start the one-shot clock
    // on the first rendering callback, never on a startup delay/timer.
    internal bool BeginFirstAppearance(bool motion)
    {
        if(firstAppearanceConsumed)return false;
        firstAppearanceConsumed=true;
        if(!motion)return false;
        firstAppearancePending=true;
        AnchorFirstAppearance();
        firstAppearanceScale.ScaleX=FirstAppearanceLength;
        firstAppearanceScale.ScaleY=FirstAppearanceDepth;
        Body.Opacity=FirstAppearanceOpacity;
        if(IsVisible)CompositionTarget.Rendering+=FirstAppearanceFrame;
        return true;
    }

    void FirstAppearanceFrame(object? sender,EventArgs e)
    {
        if(!SystemParameters.ClientAreaAnimation||sliding||gameActive){EndFirstAppearance();return;}
        StartFirstAppearanceFrame();
    }

    // Detached fixtures use the same timeline and clocks without native HWND.
    internal ClockGroup? StartFirstAppearanceFrame()
    {
        CompositionTarget.Rendering-=FirstAppearanceFrame;
        if(!firstAppearancePending)return null;
        AnchorFirstAppearance();
        firstAppearancePending=false;
        Body.Opacity=firstAppearanceScale.ScaleX=firstAppearanceScale.ScaleY=1;
        var clock=(ClockGroup)FirstAppearanceTimeline().CreateClock(true);
        firstAppearanceClock=clock;
        clock.Completed+=(_,_)=>{if(ReferenceEquals(firstAppearanceClock,clock))EndFirstAppearance();};
        Body.ApplyAnimationClock(UIElement.OpacityProperty,(AnimationClock)clock.Children[0]);
        firstAppearanceScale.ApplyAnimationClock(ScaleTransform.ScaleXProperty,(AnimationClock)clock.Children[1]);
        firstAppearanceScale.ApplyAnimationClock(ScaleTransform.ScaleYProperty,(AnimationClock)clock.Children[2]);
        return clock;
    }

    void EndFirstAppearance()
    {
        if(!firstAppearancePending&&firstAppearanceClock==null)return;
        CompositionTarget.Rendering-=FirstAppearanceFrame;
        firstAppearancePending=false;
        var clock=firstAppearanceClock;firstAppearanceClock=null;
        Body.BeginAnimation(UIElement.OpacityProperty,null);
        firstAppearanceScale.BeginAnimation(ScaleTransform.ScaleXProperty,null);
        firstAppearanceScale.BeginAnimation(ScaleTransform.ScaleYProperty,null);
        Body.Opacity=firstAppearanceScale.ScaleX=firstAppearanceScale.ScaleY=1;
        firstAppearanceScale.CenterX=firstAppearanceScale.CenterY=0;
        clock?.Controller?.Remove();
    }
}
