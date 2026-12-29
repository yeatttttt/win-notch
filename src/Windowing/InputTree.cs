namespace WinNotch.Windowing;

// WPF mouse events can originate from a Run, Span or other ContentElement,
// not only a Visual. Walk across both parts of the input tree without casting.
internal static class InputTree
{
    internal static DependencyObject? Parent(DependencyObject node)
    {
        if (node is ContentElement content)
            return ContentOperations.GetParent(content) ?? (content as FrameworkContentElement)?.Parent;
        if (node is Visual or System.Windows.Media.Media3D.Visual3D)
            return VisualTreeHelper.GetParent(node) ?? (node as FrameworkElement)?.Parent;
        return LogicalTreeHelper.GetParent(node);
    }
}