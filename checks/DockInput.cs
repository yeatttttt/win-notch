using System.Runtime.InteropServices;
using System.Windows.Interop;
using WinNotch;
using WinNotch.Settings;
using WinNotch.Windowing;
using Display = WinNotch.Windowing.Display;

// Opt-in interactive test. Only press on a verified handle of the test window.
internal static class DockInput
{
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint dx, uint dy, uint data, nuint extra);

    internal static async Task CheckHandles(Capsule window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var screens = Display.All();
        var primary = screens.First(d => d.Primary);
        var other = screens.FirstOrDefault(d => !d.Primary) ?? primary;
        var previous = Cursor.Position;
        window.HoverToOpen = true;
        await Task.Delay(2600);
        try
        {
            await Drag(window.Body, other, false);
            window.Playing = true;
            window.UpdateShape();
            await Task.Delay(800);
            var quota = window.Body.PointToScreen(new(window.Mask.Rect.Left + 55, 27));
            Cursor.Position = new((int)quota.X, (int)quota.Y);
            await Task.Delay(700);
            for (int i = 0; i < 15; i++)
            {
                if (!window.Expanded) throw new Exception("Side preview closed under a stationary cursor");
                await Task.Delay(100);
            }
            Console.WriteLine("OK stationary cursor holds side preview");
            Cursor.Position = new(other.WorkArea.Left + 200, other.WorkArea.Top + 200);
            await Task.Delay(1000);
            if (window.Expanded) throw new Exception("Side preview stayed open after leaving both areas");
            Console.WriteLine("OK leaving both areas closes preview");
            window.Toggle();
            await Task.Delay(750);
            await Drag(window.Grip, primary, true);
        }
        finally { Cursor.Position = previous; }

        async Task Drag(System.Windows.FrameworkElement grip, Display screen, bool expanded)
        {
            Point Center()
            {
                var point = grip.PointToScreen(expanded ? new(grip.ActualWidth / 2, grip.ActualHeight / 2) : new(window.Mask.Rect.Left + 8, 24));
                return new((int)point.X, (int)point.Y);
            }
            var initial = Center();
            Cursor.Position = initial;
            await Task.Delay(expanded ? 850 : 70);
            if (!grip.IsMouseOver || window.Expanded != expanded || Host.WindowFromPoint(Cursor.Position) != handle ||
                Control.MouseButtons != MouseButtons.None)
                throw new Exception($"Cannot grab {grip.Name}, expanded={window.Expanded}, over={grip.IsMouseOver}, initial={initial}, current={Center()}, cursor={Cursor.Position}, own={Host.WindowFromPoint(Cursor.Position)==handle}, visible={grip.IsVisible}");
            Console.WriteLine($"OK hover over {grip.Name}");
            var start = Cursor.Position;
            var middle = new Point(start.X + (expanded ? -110 : 110), start.Y + 60);
            int x = expanded ? screen.WorkArea.Left + 18 : screen.WorkArea.Right - 18;
            var target = new Point(x, screen.WorkArea.Top + screen.WorkArea.Height / 2);
            mouse_event(2, 0, 0, 0, 0);
            try
            {
                await Task.Delay(100);
                if (!window.Body.IsMouseCaptured) throw new Exception("Mouse capture failed");
                Cursor.Position = middle;
                await Task.Delay(360);
                var actual = Center();
                var pointer = Cursor.Position;
                if (!window.DockDragging || window.Expanded != expanded ||
                    Math.Abs(actual.X - pointer.X) > 14 || Math.Abs(actual.Y - pointer.Y) > 14 || (actual == start))
                    throw new Exception($"Drag {grip.Name}: pointer {pointer}, requested {middle}, actual {actual}, expanded={window.Expanded}");
                Console.WriteLine($"OK {grip.Name} follows mouse");
                Cursor.Position = target;
                await Task.Delay(180);
            }
            finally { mouse_event(4, 0, 0, 0, 0); }
            await Task.Delay(700);
            for (int i = 0; i < 40 && window.DockAnimating; i++) await Task.Delay(25);
            if (window.DockAnimating || window.Expanded != expanded || window.Position.Monitor != screen.DeviceName ||
                window.Position.Edge != (expanded ? DockEdge.Left : DockEdge.Right) || window.Body.IsMouseCaptured)
                throw new Exception($"Drop {grip.Name}: {window.Position}, expanded={window.Expanded}");
            Console.WriteLine($"OK drop {grip.Name} on {window.Position}");
        }
    }
}
