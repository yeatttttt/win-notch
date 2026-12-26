using System.Windows.Controls;

namespace WinNotch.Widgets;

public partial class Player : UserControl
{
    internal event Action? Collapse, Settings, Tools;
    public Player() => InitializeComponent();
    private void CollapseClick(object sender, RoutedEventArgs e) => Collapse?.Invoke();
    private void SettingsClick(object sender, RoutedEventArgs e) => Settings?.Invoke();
    private void ToolsClick(object sender, RoutedEventArgs e) => Tools?.Invoke();
}
