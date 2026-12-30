using System.Windows.Media.Animation;

namespace WinNotch;

public partial class Capsule
{
    const double FirstAppearanceOpacity=.30;
    bool firstAppearanceConsumed,firstAppearancePending;

    internal static DoubleAnimation FirstAppearanceAnimation()=>new(FirstAppearanceOpacity,1,TimeSpan.FromMilliseconds(220))
    {
        EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},
        FillBehavior=FillBehavior.Stop
    };

    // Visibility can be raised during synchronous startup work, before WPF
    // has painted even one frame. Hold the initial opacity until rendering
    // actually begins; the short clock cannot expire off-screen.
    internal bool BeginFirstAppearance(bool motion)
    {
        if(firstAppearanceConsumed)return false;
        firstAppearanceConsumed=true;
        Body.Opacity=1;
        if(!motion)return false;
        firstAppearancePending=true;
        Body.Opacity=FirstAppearanceOpacity;
        if(IsVisible)CompositionTarget.Rendering+=FirstAppearanceFrame;
        return true;
    }

    void FirstAppearanceFrame(object? sender,EventArgs e)=>StartFirstAppearanceFrame();

    // Detached fixtures drive this same frame entry explicitly, without a
    // desktop HWND; production calls it only on the first rendering callback.
    internal AnimationClock? StartFirstAppearanceFrame()
    {
        CompositionTarget.Rendering-=FirstAppearanceFrame;
        if(!firstAppearancePending)return null;
        firstAppearancePending=false;
        Body.Opacity=1;
        var clock=(AnimationClock)FirstAppearanceAnimation().CreateClock(true);
        Body.ApplyAnimationClock(UIElement.OpacityProperty,clock);
        return clock;
    }

    void EndFirstAppearance()
    {
        CompositionTarget.Rendering-=FirstAppearanceFrame;
        firstAppearancePending=false;
        Body.BeginAnimation(UIElement.OpacityProperty,null);
        Body.Opacity=1;
    }
}