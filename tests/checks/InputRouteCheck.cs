using System.Reflection;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using WinNotch;

internal static class InputRouteCheck
{
    internal static void Run(Capsule shell)
    {
        var originalExpanded = shell.Expanded;
        var originalTab = shell.SelectedTab;
        var run = new Run("https://example.org");
        var text = new System.Windows.Controls.TextBlock();
        text.Inlines.Add(new Bold(run));
        var button = new System.Windows.Controls.Button { Content = text };
        shell.Panel.Children.Add(button);
        try
        {
            if (!shell.Expanded) shell.Toggle();
            for (int i = 0; i < 3; i++)
            {
                shell.ShowCompactTab(Capsule.CompactTab.System, false);
                shell.ShowCompactTab(Capsule.CompactTab.Home, false);
            }
            shell.ShowCompactTab(Capsule.CompactTab.Tools, false);
            shell.Toggle();
            shell.ShowRecording(true, false); // UI state only; no screen recording or mouse injection.
            shell.Toggle();
            if (!shell.Expanded) throw new InvalidOperationException("Recording indicator must allow reopening");
            button.Measure(new System.Windows.Size(200,24));
            button.Arrange(new Rect(0,0,200,24));
            button.UpdateLayout();
            var args = new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left)
            { RoutedEvent = UIElement.MouseLeftButtonDownEvent, Source = run };
            if (!ReferenceEquals(args.OriginalSource,run)) throw new InvalidOperationException("Expected the inline Run as the original input source");
            // Exactly the crash path from the OS event stack, without real mouse capture.
            var pressed = typeof(Capsule).GetMethod("Pressed",BindingFlags.Instance | BindingFlags.NonPublic)!;
            try { pressed.Invoke(shell,[shell.Body,args]); }
            catch (TargetInvocationException ex) when (ex.InnerException != null) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); }
            if (shell.Body.IsMouseCaptured) throw new InvalidOperationException("Interactive formatted text must not begin dragging the capsule");
            Console.WriteLine("OK formatted Run input safely reaches its interactive parent");
        }
        finally
        {
            shell.Panel.Children.Remove(button);
            shell.ShowRecording(false, false);
            shell.ShowCompactTab(originalTab, false);
            if (shell.Expanded != originalExpanded) shell.Toggle();
        }
    }
}