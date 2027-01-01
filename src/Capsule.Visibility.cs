using System.Windows.Media.Animation;
using WinNotch.Windowing;

namespace WinNotch;

public partial class Capsule
{
    readonly TranslateTransform edgeShift = new();
    bool wantsVisible, sliding, changingVisibility;
    int visibilityGeneration;

    internal bool Sliding => sliding;


    internal void SetDesktopVisibility(bool visible, bool animate = true)
    {
        if(ProtectedPageBlocksImplicitClose){deferredDictationVisibility=(visible,animate);return;}
        deferredDictationVisibility=null;
        if (visible == wantsVisible && (sliding ? animate : IsVisible == visible)) return;
        wantsVisible = visible;
        if(!visible){EndFirstAppearance();ReleaseAllKeyboardInput();}
        int generation = ++visibilityGeneration;
        double from = IsVisible ? edgeShift.Y : -Body.Height;
        edgeShift.BeginAnimation(TranslateTransform.YProperty, null);
        sliding = animate && SystemParameters.ClientAreaAnimation;
        if (!visible && IsVisible)
        {
            if (dragging) EndFileDrag(false);
            if (Expanded) Toggle();
            dwell.Stop();
            leave.Stop();
            outside.Stop();
        }
        if (!visible && !IsVisible) { sliding = false; SyncGameDemand(); return; }
        if (visible && !IsVisible)
        {
            changingVisibility = true;
            try { Show(); }
            finally { changingVisibility = false; }
        }
        SyncInput();
        if (!sliding)
        {
            edgeShift.Y = 0;
            if (!visible) Hide();
            return;
        }

        // The resting position is just past the silhouette, so the window exits through the edge.
        double pastEdge = -Math.Max(30, Body.Clip.Bounds.Bottom + 4);
        bool bottom = !GameOverlayShape&&Position.Edge == Settings.DockEdge.Bottom;
        if (bottom) pastEdge = -pastEdge;
        double end = visible ? 0 : pastEdge;
        if (visible && from <= -Body.Height) from = pastEdge;
        edgeShift.Y = end;
        var animation = new DoubleAnimation(from, end, TimeSpan.FromMilliseconds(visible ? 240 : 215))
        {
            EasingFunction = new CubicEase { EasingMode = visible ? EasingMode.EaseOut : EasingMode.EaseIn },
            FillBehavior = FillBehavior.Stop
        };
        animation.Completed += (_,_) =>
        {
            if (generation != visibilityGeneration) return;
            sliding = false;
            if (!visible)
            {
                Hide();
                edgeShift.Y = 0;
            }
            SyncInput();
        };
        edgeShift.BeginAnimation(TranslateTransform.YProperty, animation);
    }

    void SyncInput()
    {
        Host.PassMouseThrough(this, gameActive || sliding);
        SyncGameDemand();
        if (Integration.GameOverlayDemand.OutsideObserver(IsVisible,sliding,changingVisibility,gameActive,Expanded,preview))outside.Start();
        else outside.Stop();
    }
}
