using System.Windows.Media.Animation;

namespace WinNotch;

public partial class Capsule
{
    bool firstAppearanceConsumed;

    internal static DoubleAnimation FirstAppearanceAnimation()=>new(.72,1,TimeSpan.FromMilliseconds(160))
    {
        EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},
        FillBehavior=FillBehavior.Stop
    };

    // The animation is purely visual: unlike the fullscreen slide, it never
    // changes placement, visibility, hit testing, capture or input gating.
    internal bool BeginFirstAppearance(bool motion)
    {
        if(firstAppearanceConsumed)return false;
        firstAppearanceConsumed=true;
        Body.Opacity=1;
        if(!motion)return false;
        Body.BeginAnimation(UIElement.OpacityProperty,FirstAppearanceAnimation());
        return true;
    }

    void EndFirstAppearance()
    {
        Body.BeginAnimation(UIElement.OpacityProperty,null);
        Body.Opacity=1;
    }
}