using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using WinNotch.Audio;

namespace WinNotch.Widgets;

internal sealed class SoundAndDisplay : Grid
{
    readonly StackPanel audioRows = new();
    readonly TextBlock status = Oled.Text("", 12);
    readonly Button refresh = new() { Content = "\uE72C", FontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets"), Width = 26, Height = 24, Padding = new(0), ToolTip = Ui.Pick("Обновить список звуковых сессий", "Refresh audio sessions") };
    readonly Dictionary<string, int> pending = [];
    readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(120) };
    bool loading, writing;

    readonly bool embedded;
    internal SoundAndDisplay(bool embedded = false)
    {
        this.embedded = embedded;
        Margin = new(7,4,7,6);
        var audio = new StackPanel { Margin = new(3,0,5,0) };
        var header = new DockPanel { Margin = new(0,0,0,6) };
        DockPanel.SetDock(refresh, Dock.Right);
        header.Children.Add(refresh);
        header.Children.Add(new TextBlock { Text = Ui.Pick("Громкость", "Volume"), FontSize = 15, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center });
        audio.Children.Add(header);
        audio.Children.Add(audioRows);
        audio.Children.Add(status);
        Children.Add(Oled.Scroll(audio));
        Loaded += async (_,_) => await Refresh();
        refresh.Click += async (_,_) => await Refresh();
        debounce.Tick += async (_,_) => { debounce.Stop(); await Apply(); };
    }

    async Task Refresh()
    {
        if (loading || writing || pending.Count > 0) return;
        loading = true;
        refresh.IsEnabled = false;
        try
        {
            var levels = await Task.Run(AppMixer.Read);
            audioRows.Children.Clear();
            foreach (var entry in levels)
            {
                if (embedded && entry.Key == "master") continue;
                var label = new DockPanel();
                var value = new TextBlock { Text = $"{entry.Percent}%" };
                DockPanel.SetDock(value, Dock.Right);
                label.Children.Add(value);
                FrameworkElement icon = entry.Icon != null ? new Image { Source = entry.Icon } :
                    new TextBlock { Text = "\uE767", FontFamily = new("Segoe Fluent Icons"), VerticalAlignment = VerticalAlignment.Center };
                icon.Width = icon.Height = 18;
                icon.Margin = new(0,0,7,0);
                label.Children.Add(icon);
                label.Children.Add(new TextBlock { Text = entry.Name, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = entry.Name });
                audioRows.Children.Add(label);
                var slider = new Slider { Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true, Value = entry.Percent,
                    Margin = new(0,0,0,5) };
                System.Windows.Automation.AutomationProperties.SetName(slider, Ui.Pick($"Громкость · {entry.Name}", $"Volume · {entry.Name}"));
                slider.ValueChanged += (_,_) =>
                {
                    int percent = (int)slider.Value;
                    value.Text = $"{percent}%";
                    pending[entry.Key] = percent;
                    debounce.Stop();
                    debounce.Start();
                };
                audioRows.Children.Add(slider);
            }
            status.Text = levels.Count == 0 ? Ui.Pick("Активные устройства вывода не найдены.", "No active audio outputs.") :
                levels.Count == 1 ? Ui.Pick("Приложения появляются здесь после открытия звуковой сессии.", "Apps appear here when they use audio.") : "";
        }
        catch (Exception ex) { Trace.TraceWarning(ex.Message); status.Text = Ui.Pick("Не удалось прочитать звуковые сессии.", "Could not read audio sessions."); }
        finally { loading = false; refresh.IsEnabled = true; }
    }

    async Task Apply()
    {
        if (writing) return;
        writing = true;
        try
        {
            while (pending.Count > 0 && !debounce.IsEnabled)
            {
                var (key, percent) = pending.First();
                pending.Remove(key);
                try
                {
                    bool applied = await Task.Run(() => AppMixer.Write(key, percent));
                    status.Text = applied ? "" : Ui.Pick("Сессия завершилась. Обновите список.", "Session ended. Refresh the list.");
                }
                catch (Exception ex) { Trace.TraceWarning(ex.Message); status.Text = Ui.Pick("Не удалось изменить громкость.", "Could not change volume."); }
            }
        }
        finally { writing = false; }
    }
}
