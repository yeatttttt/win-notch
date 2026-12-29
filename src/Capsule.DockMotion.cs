using WinNotch.Settings;
using WinNotch.Windowing;

namespace WinNotch;

public partial class Capsule
{
    readonly Stopwatch dockClock = new();
    readonly RotateTransform iconRotation = new();
    readonly RotateTransform artRotation = new(0, .5, .5);
    Point releaseCenter;
    Point? motionOrigin;
    readonly RectangleGeometry morphClip = new();
    Vector releaseVelocity;
    double motionMilliseconds;
    bool switched;
    bool Morphing => DockAnimating && !Expanded && initialAngle != -CounterAngle;
    double stripOpacity = 1;
    double initialAngle, progress;
    internal bool DockAnimating => dockClock.IsRunning;

    Point BodyCenter => new(Body.Width / 2, height.Value / 2 + (style == CapsuleStyle.Island ? 8 : 0));

    void AnimateDock(Display screen, DockEdge edge, Vector velocity, double dpi)
    {
        if (SystemParameters.ClientAreaAnimation && IsVisible)
        {
            releaseCenter = PointToScreen(Body.TranslatePoint(BodyCenter, this));
            motionOrigin = null;
            initialAngle = Expanded ? 0 : -CounterAngle;
            double speed = velocity.Length / dpi;
            releaseVelocity = speed > 3000 ? velocity * (3000 / speed) : velocity;
            bool reshape = !Expanded && Side != (edge is DockEdge.Left or DockEdge.Right);
            motionMilliseconds = (reshape ? 300 : 250) - 65 * Math.Clamp(speed / 2000, 0, 1);
            switched = false;
            progress = 0;
            dockClock.Restart();
        }
        dockScreen = screen;
        SetDock(new DockPosition(screen.DeviceName, edge));
        if (!DockAnimating) PlaceDock(screen);
    }

    bool AdvanceDockMotion()
    {
        progress = Math.Min(1, dockClock.Elapsed.TotalMilliseconds / motionMilliseconds);
        if (Morphing && !switched && progress >= .5)
        {
            switched = true;
            readings?.Orient(CounterAngle);
            RotateIndicators(CounterAngle);
        }
        if (progress < 1 && SystemParameters.ClientAreaAnimation) return true;
        StopDockMotion();
        if (dockScreen != null) PlaceDock(dockScreen);
        return attachment.Value != attachment.Target;
    }

    void StopDockMotion()
    {
        if (!DockAnimating) return;
        dockClock.Reset();
        Height = Side ? Math.Max(952,Body.Height) : Body.Height;
        SetStripOpacity(1);
        readings?.Orient(CounterAngle);
        RotateIndicators(CounterAngle);
        UpdateShape();
        DrawMask();
        AlignDock();
    }

    void SetStripOpacity(double value)
    {
        stripOpacity = value;
        if (readings != null) readings.Opacity = value;
        RecordingStop.Opacity = value;
    }

    static double Smooth(double p)
    {
        p = Math.Clamp(p, 0, 1);
        return p * p * (3 - 2 * p);
    }

    void RotateIndicators(double angle)
    {
        readings?.Rotate(angle);
        iconRotation.Angle = artRotation.Angle = angle;
    }

    // Interpolate the visible silhouette in physical pixels. Its offset inside the
    // transparent window changes with the edge, so moving the HWND alone would jump.
    void DrawDockMotion(Matrix destination)
    {
        if (dockScreen == null) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var origin = Host.DockOrigin(this, dockScreen, Position.Edge);
        var center = BodyCenter;
        var local = destination.Transform(center);
        var target = new Point(origin.X + local.X * dpi.DpiScaleX, origin.Y + local.Y * dpi.DpiScaleY);
        double remaining = 1 - progress;
        double travel = 1 - remaining * remaining * remaining * (1 + 3 * progress);
        double momentum = motionMilliseconds / 1000 * progress * remaining * remaining * remaining;
        var current = releaseCenter + (target - releaseCenter) * travel + releaseVelocity * momentum;
        double angle = Expanded ? 0 : -CounterAngle;
        double scale = Math.Sqrt(destination.Determinant);
        double length = width.Value, thickness = height.Value;
        if (Morphing)
        {
            // Both axes meet in the same rounded shape. Swap the layout only while
            // the indicators are hidden, so neither the text nor the silhouette spins.
            double phase = Math.Abs(2 * progress - 1);
            double stretch = Smooth(phase);
            double waist = Math.Min(56, length);
            length = waist + (length - waist) * stretch;
            thickness += (waist - thickness) * (1 - stretch);
            angle = switched ? -CounterAngle : initialAngle;
            double rounding = Math.Min(length, thickness) / 2;
            morphClip.Rect = new(center.X - length / 2, center.Y - height.Value / 2, length, height.Value);
            morphClip.RadiusX = radius.Value * stretch + rounding * (1 - stretch);
            morphClip.RadiusY = morphClip.RadiusX * height.Value / thickness;
            if (style == CapsuleStyle.Notch && attachment.Value > .001)
                Body.Clip = AttachedNotch(center.X - length / 2,length,height.Value,morphClip.RadiusX,0,attachment.Value);
            else if (Body.Clip != morphClip) Body.Clip = morphClip;
            SetStripOpacity(Smooth((phase - .3) / .62));
        }
        // Animate inside the final HWND whenever possible. Move the native window
        // only for the part of a long throw that would otherwise be clipped.
        var anchor = new Point((current.X - origin.X) / dpi.DpiScaleX, (current.Y - origin.Y) / dpi.DpiScaleY);
        double radians = angle * Math.PI / 180;
        double sin = Math.Abs(Math.Sin(radians)), cos = Math.Abs(Math.Cos(radians));
        double halfWidth = Math.Min(Width, scale * (length * cos + thickness * sin)) / 2;
        double halfHeight = Math.Min(Height, scale * (length * sin + thickness * cos)) / 2;
        anchor.X = Math.Clamp(anchor.X, halfWidth, Width - halfWidth);
        anchor.Y = Math.Clamp(anchor.Y, halfHeight, Height - halfHeight);
        var transform = Matrix.Identity;
        transform.ScaleAt(scale, scale * thickness / height.Value, center.X, center.Y);
        transform.RotateAt(angle, center.X, center.Y);
        transform.Translate(anchor.X - center.X, anchor.Y - center.Y);
        placement.Matrix = transform;
        var next = new Point(Math.Round(current.X - anchor.X * dpi.DpiScaleX),
                             Math.Round(current.Y - anchor.Y * dpi.DpiScaleY));
        if (motionOrigin != next)
        {
            motionOrigin = next;
            Host.FollowPointer(this, next, default);
        }
    }
}
