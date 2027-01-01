using System.Windows.Media.Animation;

namespace WinNotch.Settings;

public partial class Options
{
    // One incoming native content panel, never the navigation or scroll host.
    // No motion for construction, programmatic restoration or validation.
    static readonly TimeSpan CategoryMotionDuration=TimeSpan.FromMilliseconds(160);
    FrameworkElement? categoryMotionOwner;
    Transform? categoryMotionOriginal;
    TranslateTransform? categoryMotionTranslation;
    ClockGroup? categoryMotionClock;
    double categoryMotionOpacity;
    // Explicit detached fixture only; production never assigns this delegate.
    internal Func<bool>? CategoryMotionAdmissionFixture{get;set;}

    internal static ParallelTimeline CategoryMotionTimeline(double opacity)
    {
        DoubleAnimation Travel(double from,double to)=>new(from,to,CategoryMotionDuration)
        {
            EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},
            FillBehavior=FillBehavior.Stop
        };
        return new ParallelTimeline
        {
            Duration=new Duration(CategoryMotionDuration),FillBehavior=FillBehavior.Stop,
            Children={Travel(.72*opacity,opacity),Travel(4,0)}
        };
    }

    void InitializeCategoryMotion()
    {
        PreviewMouseDown+=(_,_)=>CancelCategoryTransition();
        PreviewMouseWheel+=(_,_)=>CancelCategoryTransition();
        PreviewKeyDown+=(_,_)=>CancelCategoryTransition();
        PreviewTouchDown+=(_,_)=>CancelCategoryTransition();
        IsVisibleChanged+=(_,_)=>{if(!IsVisible)CancelCategoryTransition();};
        IsEnabledChanged+=(_,_)=>{if(!IsEnabled)CancelCategoryTransition();};
        Unloaded+=(_,_)=>CancelCategoryTransition();
    }

    void StartCategoryTransition(FrameworkElement content)
    {
        // Do not compose another effect onto an independently animated panel.
        if(!ReferenceEquals(categoryContent?.Child,content)||content.HasAnimatedProperties||
            !content.RenderTransform.Value.IsIdentity||
            !(CategoryMotionAdmissionFixture?.Invoke()??(IsLoaded&&IsVisible&&SystemParameters.ClientAreaAnimation)))return;
        categoryMotionOwner=content;
        categoryMotionOriginal=content.RenderTransform;
        categoryMotionOpacity=content.Opacity;
        var translation=new TranslateTransform();
        categoryMotionTranslation=translation;
        content.RenderTransform=translation;
        var clock=(ClockGroup)CategoryMotionTimeline(categoryMotionOpacity).CreateClock(true);
        categoryMotionClock=clock;
        clock.Completed+=(_,_)=>{if(ReferenceEquals(categoryMotionClock,clock)&&ReferenceEquals(categoryMotionOwner,content))CancelCategoryTransition();};
        content.ApplyAnimationClock(UIElement.OpacityProperty,(AnimationClock)clock.Children[0]);
        translation.ApplyAnimationClock(TranslateTransform.YProperty,(AnimationClock)clock.Children[1]);
    }

    internal void CancelCategoryTransition()
    {
        if(categoryMotionOwner is not {} content)return;
        var clock=categoryMotionClock;var translation=categoryMotionTranslation;
        var original=categoryMotionOriginal;double opacity=categoryMotionOpacity;
        categoryMotionOwner=null;categoryMotionClock=null;categoryMotionTranslation=null;categoryMotionOriginal=null;
        content.BeginAnimation(UIElement.OpacityProperty,null);
        content.Opacity=opacity;
        if(translation!=null)
        {
            translation.BeginAnimation(TranslateTransform.YProperty,null);translation.Y=0;
            if(ReferenceEquals(content.RenderTransform,translation)&&original!=null)content.RenderTransform=original;
        }
        clock?.Controller?.Remove();
    }
}
