using System.Windows.Controls;

namespace WinNotch.Widgets;

public partial class Player : UserControl
{
    internal event Action? Collapse, Settings;
    public Player() => InitializeComponent();
    private void CollapseClick(object sender, RoutedEventArgs e) => Collapse?.Invoke();
    private void SettingsClick(object sender, RoutedEventArgs e) => Settings?.Invoke();
}
