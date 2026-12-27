using System.Windows.Input;
using WinNotch.Settings;
using WinNotch.Windowing;

namespace WinNotch;

public partial class Capsule
{
    readonly MatrixTransform placement = new();
    Point? dockStart, dropPoint;

    bool HoverAfterDrop()
    {
        if (dropPoint is not Point released) return false;
        if (!IsVisible || PresentationSource.FromVisual(this) == null) return true;
        var current = PointToScreen(Mouse.GetPosition(this));
        if ((current - released).Length <= 6 * VisualTreeHelper.GetDpi(this).DpiScaleX) return true;
        dropPoint = null;
        return false;
    }
    readonly Animation.ThrowVelocity throwVelocity = new();
    Point dragAnchor;
    bool gripPressed, timerPressed;
    CompactTab? pressedTab;
    int CounterAngle => Position.Edge switch { DockEdge.Left => 90, DockEdge.Right => -90, _ => 0 };
    Display? dockScreen;
    internal DockPosition Position { get; private set; } = new();
    internal bool DockDragging { get; private set; }
    internal event Action<DockPosition>? DockChanged;
    bool Side => Position.Edge is DockEdge.Left or DockEdge.Right;

    internal static DockEdge NearestEdge(System.Drawing.Rectangle bounds, Point cursor)
    {
        double left = cursor.X - bounds.Left, right = bounds.Right - cursor.X;
        double top = cursor.Y - bounds.Top, bottom = bounds.Bottom - cursor.Y;
        if (Math.Min(left, right) < Math.Min(top, bottom))
            return left < right ? DockEdge.Left : DockEdge.Right;
        return top <= bottom ? DockEdge.Top : DockEdge.Bottom;
    }

    internal void SetDock(DockPosition position)
    {
        bool changed = Position.Edge != position.Edge;
        Position = position;
        if (changed)
        {
            readings?.Orient(Morphing ? (int)-initialAngle : CounterAngle);
            QuickToggle.LayoutTransform = iconRotation;
            MiniIcon.RenderTransformOrigin = new(.5, .5);
            MiniIcon.RenderTransform = iconRotation;
            MiniCover.RelativeTransform = artRotation;
            RotateIndicators(Morphing ? -initialAngle : CounterAngle);
        }
        Height = Side || (DockAnimating && initialAngle != 0) ? 952 : 376;
        DockLock.Content = position.Locked ? "\uE72E" : "\uE785";
        DockLock.ToolTip = position.Locked ? Ui.Pick("Разрешить перемещение", "Unlock position")
            : Ui.Pick("Закрепить положение", "Lock position");
        Grip.ToolTip = position.Locked ? DockLock.ToolTip : Ui.Pick("Перетащите к краю экрана", "Drag to a screen edge");
        Grip.Cursor = position.Locked ? Cursors.Arrow : Cursors.SizeAll;
        Grip.Opacity = position.Locked ? .35 : 1;
        UpdateShape();
        DrawMask();
        AlignDock();
    }

    internal void PlaceDock(Display screen)
    {
        dockScreen = screen;
        if (DockAnimating) return;
        AlignDock();
        Host.Place(this, screen, Position.Edge);
    }

    void ToggleLock(object sender, RoutedEventArgs args)
    {
        SetDock(Position with { Locked = !Position.Locked });
        DockChanged?.Invoke(Position);
    }

    void LayoutDock()
    {
        bool show = Expanded && !PageOpen && !dragging;
        DockBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show)
        {
            DockBar.Margin = new(0, height.Target - (style == CapsuleStyle.Notch ? 12 : 4), 0, 0);
            height.Target += 24;
        }
        AlignDock();
    }

    void AlignDock()
    {
        var matrix = Matrix.Identity;
        double center = Body.Width / 2;
        double gap = style == CapsuleStyle.Notch ? 0 : 8;
        double depth = height.Value + 2 * gap;
        if (Side && !Expanded)
        {
            matrix.RotateAt(Position.Edge == DockEdge.Left ? -90 : 90, center, 0);
            matrix.Translate((Position.Edge == DockEdge.Left ? 0 : Width) - center, Height / 2);
        }
        else if (Side)
        {
            double offset = (Width - width.Value) / 2 - gap;
            matrix.Translate(Position.Edge == DockEdge.Left ? -offset : offset, (Height - depth) / 2);
        }
        else if (Position.Edge == DockEdge.Bottom)
            matrix.Translate(0, Height - depth);

        if (dockScreen is { } display)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            double available = (Side && !Expanded ? display.WorkArea.Height : display.WorkArea.Width) / dpi.DpiScaleX;
            double scale = Math.Min(1, available / (width.Value + 16));
            if (scale < 1)
                matrix.ScaleAt(scale, scale, Side ? (Position.Edge == DockEdge.Left ? 0 : Width) : center,
                    Side ? Height / 2 : Position.Edge == DockEdge.Bottom ? Height : 0);
        }
        if (DockAnimating) DrawDockMotion(matrix);
        else placement.Matrix = matrix;
    }

    void BeginDock(MouseButtonEventArgs e)
    {
        if (!BeginDock(PointToScreen(e.GetPosition(this)))) return;
        throwVelocity.Start(dockStart!.Value, e.Timestamp);
        e.Handled = true;
        if (Expanded) return;
        for (var item = e.OriginalSource as DependencyObject; item != null && item != Body; item = VisualTreeHelper.GetParent(item))
        {
            if (item is not FrameworkElement { Tag: CompactTab tab }) continue;
            pressedTab = tab;
            break;
        }
    }

    internal bool BeginDock(Point point)
    {
        if (dockStart != null || DockAnimating) return false;
        pressedTab = null;
        gripPressed = Grip.IsMouseOver;
        timerPressed = !Expanded && Live.IsMouseOver;
        if (!Body.CaptureMouse()) return false;
        dockStart = point;
        dragAnchor = PointFromScreen(point);
        dwell.Stop();
        leave.Stop();
        return true;
    }

    void DockMove(object sender, MouseEventArgs e)
    {
        if (DockAnimating) return;
        if (dropPoint != null && !HoverAfterDrop() && hovering && !Expanded && HoverToOpen)
            dwell.Start();
        if (dockStart == null || Position.Locked || e.LeftButton != MouseButtonState.Pressed) return;
        var cursor = PointToScreen(e.GetPosition(this));
        throwVelocity.Add(cursor, e.Timestamp);
        PreviewDock(cursor);
    }

    internal void PreviewDock(Point cursor)
    {
        if (Position.Locked || dockStart is not Point start) return;
        if (!DockDragging && (cursor - start).Length < 6 * VisualTreeHelper.GetDpi(this).DpiScaleX) return;
        if (!DockDragging)
        {
            DockDragging = true;
            preview = false;
            leave.Stop();
            dwell.Stop();
            Body.Cursor = Cursors.SizeAll;
        }
        Host.FollowPointer(this, cursor, dragAnchor);
    }

    void DockRelease(object sender, MouseButtonEventArgs e)
    {
        if (dockStart == null) return;
        var cursor = PointToScreen(e.GetPosition(this));
        FinishDock(cursor, throwVelocity.Release(cursor, e.Timestamp));
        e.Handled = true;
    }

    internal static DockEdge ThrowTarget(System.Drawing.Rectangle bounds, Point cursor, Vector velocity, double dpi)
    {
        double speed = velocity.Length / dpi;
        if (speed <= 450) return NearestEdge(bounds, cursor);
        // Project a quick flick far enough to reach an edge on a high-resolution display.
        double strength = Math.Clamp((speed - 450) / 1600, 0, 1);
        double reach = Math.Max(bounds.Width, bounds.Height) * .8 * strength * strength;
        return NearestEdge(bounds, cursor + velocity * (reach / velocity.Length));
    }

    internal void FinishDock(Point cursor, Vector velocity = default)
    {
        if (dockStart == null) return;
        PreviewDock(cursor);
        bool moved = DockDragging;
        bool click = (cursor - dockStart.Value).Length < 6 * VisualTreeHelper.GetDpi(this).DpiScaleX;
        EndDock();
        Body.ReleaseMouseCapture();
        if (moved)
        {
            dropPoint = cursor;
            dwell.Stop();
            var screens = Display.All();
            var screen = screens.Find(d => d.Bounds.Contains((int)Math.Floor(cursor.X), (int)Math.Floor(cursor.Y)));
            if (screen == null) { RestoreDock(); return; }
            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var target = ThrowTarget(screen.Bounds, cursor, velocity, dpi);
            AnimateDock(screen, target, velocity, dpi);
            SyncInput();
            DockChanged?.Invoke(Position);
        }
        else if (click && !gripPressed)
        {
            if (pressedTab is CompactTab tab)
            {
                Toggle();
                if (compactMode) Navigate(tab);
            }
            else ClickBody();
        }
    }

    void DockLost(object sender, MouseEventArgs e)
    {
        if (dockStart == null || Body.IsMouseCaptured) return;
        bool moved = DockDragging;
        EndDock();
        if (moved) RestoreDock();
    }

    void EndDock()
    {
        dockStart = null;
        DockDragging = false;
        Body.ClearValue(CursorProperty);
    }

    void RestoreDock()
    {
        SyncInput();
        var screens = Display.All();
        if ((screens.Find(s => s.DeviceName == Position.Monitor) ?? screens.Find(s => s.Primary)) is { } screen)
            PlaceDock(screen);
    }
}
