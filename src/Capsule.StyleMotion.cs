using WinNotch.Animation;
using WinNotch.Settings;

namespace WinNotch;

public partial class Capsule
{
    // The preference is the target, not the current silhouette. Reuse the
    // current rendering loop and critically damped spring, rather than a
    // second timer, storyboard or a style-specific HWND.
    readonly Spring styleGap=new(8); // default CapsuleStyle.Island
    double StyleGap=>Math.Clamp(styleGap.Value,0,8);
    double StyleLerp(double notch,double island)=>notch+(island-notch)*StyleGap/8;

    // The explicit animation policy is shared by the real preference setter
    // and detached geometry fixtures. No fixture needs a native visible HWND.
    internal void SetCapsuleMode(CapsuleStyle value,bool animate)
    {
        if(style==value)return;
        style=value;styleGap.Target=value==CapsuleStyle.Island?8:0;
        if(!animate)styleGap.Advance(2);
        UpdateShape();
        // Hidden startup/reduced motion has no intermediate style outline.
        // An ordinary visible transition retains the previous spring values
        // and velocities until the very next composition frame.
        if(!animate){attachment.Advance(2);radius.Advance(2);}
        DrawMask();AlignDock();
    }

    bool AdvanceShapeSprings(double seconds)
    {
        // File drop uses the same critically damped non-linear spring with
        // a faster initial travel and smooth settling. Normal capsule motion
        // keeps its original frequency; reduced motion still jumps to rest.
        double dropFrequency=fileDropShapeTransition?44:26;
        bool moving=width.Advance(seconds,dropFrequency)|height.Advance(seconds,dropFrequency)|radius.Advance(seconds)|
            reveal.Advance(seconds,dropFrequency)|compact.Advance(seconds)|attachment.Advance(seconds);
        if(fileDropShapeTransition&&width.Value==width.Target&&height.Value==height.Target&&reveal.Value==reveal.Target)fileDropShapeTransition=false;
        double before=StyleGap;moving|=styleGap.Advance(seconds);
        if(before!=StyleGap)ApplyStyleOffsets();
        return moving;
    }

    // Both the compositor tick and detached native tests drive this same
    // frame. The latter never starts the CompositionTarget subscription.
    internal bool AdvancePresentationFrame(double seconds)
    {
        bool moving=AdvanceShapeSprings(seconds);
        if(!Morphing)DrawMask();
        if(DockAnimating)moving|=AdvanceDockMotion();
        AlignDock();
        double restingHeight=SectionFirstMode&&!toast.IsEnabled?Side?CollapsedLayout.SideDepth(sectionPreferences.Density):32:
            StyleLerp(toast.IsEnabled?48:32,Side&&readings!=null?38:42);
        ((TranslateTransform)Mini.RenderTransform).Y=(Math.Min(height.Value,restingHeight+10)-restingHeight)/2;
        UpdateReveal();return moving;
    }

    // These are the exact old endpoint offsets. The one interpolated value
    // keeps the existing visual content and action hit areas aligned with the
    // moving mask, without rebuilding routes, changing focus or moving HWNDs.
    double ReadingStyleTop(bool parallel,bool game)
    {
        if(parallel&&!toast.IsEnabled)return StyleGap;
        double notch=!game&&!Expanded?(toast.IsEnabled?9:1):6-(Side?2:0);
        return StyleLerp(notch,14-(Side?2:0));
    }
    double SavedClipStyleTop(bool sideBanner)=>sideBanner?StyleLerp(2,10):Expanded?height.Target-40:StyleLerp(3,14);

    void ApplyStyleOffsets()
    {
        bool game=GameOverlayShape,parallel=SectionFirstMode;
        double top=readings!=null?ReadingStyleTop(parallel,game):6+StyleGap;
        if(readings!=null)readings.Margin=readings.Margin with{Top=top};
        Mini.Margin=Mini.Margin with{Top=top};Live.Margin=Live.Margin with{Top=top};
        if(parallel&&Expanded&&(!PageOpen||InlineSectionDetail)&&!dragging)
            Panel.Margin=Panel.Margin with{Top=Side?12:StyleGap};
        if(revealClip!=null&&!game&&!dragging)
            SavedClip.Margin=SavedClip.Margin with{Top=SavedClipStyleTop(parallel&&Side&&!Expanded)};
        if(recording&&!Expanded&&!game)
        {
            double fallback=(readings?.Margin.Top??StyleLerp(2,8))+2;
            if(RecordingElapsedLabel.Visibility==Visibility.Visible)
                RecordingElapsedLabel.Margin=RecordingElapsedLabel.Margin with{Top=Math.Max(0,(height.Target-recordingElapsedHeight)/2+StyleGap)};
            if(gameActive||sliding)RecordingIndicator.Margin=RecordingIndicator.Margin with{Top=fallback};
            else if(parallel)RecordingStop.Margin=RecordingStop.Margin with{Top=Math.Max(0,(height.Target-RecordingStop.Height)/2+StyleGap)};
            else RecordingStop.Margin=RecordingStop.Margin with{Top=fallback};
        }
    }

    static Geometry OffsetAttached(Geometry shape,double gap)
    {
        if(gap==0)return shape;
        var translated=shape.Clone();translated.Transform=new TranslateTransform(0,gap);translated.Freeze();return translated;
    }
}
