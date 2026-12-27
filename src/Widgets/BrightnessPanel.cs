using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Linq;
using System.Text.Json;
using System.Windows.Controls;
using WinNotch.Windowing;

namespace WinNotch.Widgets;

internal sealed class BrightnessPanel : StackPanel
{
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0,4,0,0) };
    readonly StackPanel rows = new();
    readonly Button refresh = new()
    {
        Content = "\uE72C", FontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets"),
        ToolTip = Ui.Pick("Обновить список мониторов", "Refresh displays"), Width = 26, Height = 24, Padding = new(0)
    };
    readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(180) };
    readonly Dictionary<MonitorBrightness.Entry, int> pending = [];
    bool reading, writing, initialized;

    internal BrightnessPanel()
    {
        Margin = new(6);
        var header = new DockPanel { Margin = new(0,0,0,6) };
        System.Windows.Automation.AutomationProperties.SetName(refresh, Ui.Pick("Обновить список мониторов", "Refresh displays"));
        DockPanel.SetDock(refresh, Dock.Right);
        header.Children.Add(refresh);
        header.Children.Add(new TextBlock { Text = Ui.Pick("Яркость мониторов", "Display brightness"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        Children.Add(header);
        Children.Add(rows);
        Children.Add(status);
        Loaded += async (_,_) => { if (!initialized) await Reload(); };
        refresh.Click += async (_,_) => await Reload(true);
        debounce.Tick += async (_,_) =>
        {
            debounce.Stop();
            await ApplyPending();
        };
    }

    async Task Reload(bool force = false)
    {
        if (reading || writing || pending.Count > 0) return;
        initialized = reading = true;
        refresh.IsEnabled = rows.IsEnabled = false;
        status.Text = Ui.Pick("Поиск экранов…", "Finding displays…");
        try
        {
            var displays = await MonitorBrightness.Get(force);
            rows.Children.Clear();
            foreach (var display in displays)
            {
                var card = new StackPanel { Margin = new(0,0,0,8) };
                var title = new DockPanel();
                var level = new TextBlock { Text = display.Apply == null ? "" : $"{display.Level}%", Margin = new(8,0,0,0) };
                DockPanel.SetDock(level, Dock.Right);
                title.Children.Add(level);
                title.Children.Add(new TextBlock { Text = display.Name, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = display.Name });
                card.Children.Add(title);
                rows.Children.Add(card);
                if (display.Apply == null)
                {
                    card.Children.Add(new TextBlock { Text = Ui.Pick("Управление яркостью недоступно", "Brightness control unavailable"), Foreground = Brushes.Silver });
                    continue;
                }
                var slider = new Slider { Minimum = 0, Maximum = 100, Value = display.Level, TickFrequency = 1,
                    IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, Margin = new(0,3,0,0) };
                System.Windows.Automation.AutomationProperties.SetName(slider, Ui.Pick($"Яркость · {display.Name}", $"Brightness · {display.Name}"));
                slider.ValueChanged += (_,_) =>
                {
                    int percent = (int)slider.Value;
                    level.Text = $"{percent}%";
                    pending[display] = percent;
                    refresh.IsEnabled = false;
                    debounce.Stop();
                    debounce.Start();
                };
                card.Children.Add(slider);
            }
            status.Text = displays.Count == 0 ? Ui.Pick("Активные экраны не найдены.", "No active displays.") : "";
        }
        catch (Exception ex) { Trace.TraceWarning(ex.Message); status.Text = Ui.Pick("Не удалось получить список экранов.", "Could not list displays."); }
        finally { reading = false; refresh.IsEnabled = rows.IsEnabled = true; }
    }

    async Task ApplyPending()
    {
        if (writing) return;
        writing = true;
        try
        {
            while (pending.Count > 0 && !debounce.IsEnabled)
            {
                var (display, percent) = pending.First();
                pending.Remove(display);
                try
                {
                    bool applied = await Task.Run(() => display.Apply!(percent));
                    if (applied) MonitorBrightness.SetLevel(display, percent);
                    status.Text = applied ? "" : Ui.Pick($"{display.Name}: экран не принял настройку", $"{display.Name} rejected the change");
                }
                catch (Exception ex) { Trace.TraceWarning(ex.Message); status.Text = Ui.Pick($"{display.Name}: экран не принял настройку", $"{display.Name} rejected the change"); }
            }
        }
        finally
        {
            writing = false;
            refresh.IsEnabled = pending.Count == 0;
        }
    }
}

internal static class MonitorBrightness
{
    internal sealed record Entry(string Name, int Level, Func<int, bool>? Apply);
    static Task<List<Entry>>? cache;
    static long expires;
    // Accessed by the UI dispatcher. Enumeration and DDC/CI calls run off-thread.
    internal static Task<List<Entry>> Get(bool force = false)
    {
        if (cache == null || cache.IsCompleted && (force || cache.IsFaulted || Environment.TickCount64 >= expires))
        {
            expires = Environment.TickCount64 + 60000;
            cache = Task.Run(Read);
        }
        return cache;
    }
    internal static void Invalidate() => expires = 0;
    internal static void SetLevel(Entry display, int level)
    {
        if (cache is not { IsCompletedSuccessfully: true }) return;
        var rows = cache.Result;
        int index = rows.FindIndex(item => item.Apply == display.Apply);
        if (index >= 0) rows[index] = rows[index] with { Level = level };
    }
    internal static List<Entry> Read()
    {
        List<Entry> rows = [];
        var internalDisplays = ReadWmi();
        Visit((screen, monitors) =>
        {
            string? path = Display.MonitorInterface(screen);
            var reported = internalDisplays.FirstOrDefault(w => Matches(path, w.Id));
            if (reported.Entry != null && monitors.Length <= 1)
            {
                rows.Add(reported.Entry with { Name = screen.Replace(@"\\.\DISPLAY", Ui.Pick("Экран ", "Display ")) + Ui.Pick(" · встроенный", " · built-in") });
                internalDisplays.Remove(reported);
                return;
            }
            if (monitors.Length == 0)
            {
                rows.Add(new(screen, 0, null));
                return;
            }
            for (int i = 0; i < monitors.Length; i++)
            {
                int index = i;
                var monitor = monitors[index];
                string description = monitor.Name;
                string title = $"{description} · {screen.Replace(@"\\.\DISPLAY", Ui.Pick("Экран ", "Display "))}";
                if (!GetMonitorBrightness(monitor.Handle, out uint min, out uint current, out uint max) || max <= min)
                {
                    rows.Add(new(title, 0, null));
                    continue;
                }
                int percent = (int)Math.Round(100.0 * (Math.Clamp(current, min, max) - min) / (max - min));
                rows.Add(new(title, percent, value => SetDdc(screen, index, description, value)));
            }
        });
        rows.AddRange(internalDisplays.Select(w => w.Entry));
        return rows;
    }

    static bool Matches(string? path, string id)
    {
        if (path == null) return false;
        string[] parts = path.Split('#');
        return parts.Length >= 3 && id.StartsWith($@"DISPLAY\{parts[1]}\{parts[2]}_", StringComparison.OrdinalIgnoreCase);
    }

    static bool SetDdc(string screen, int index, string name, int percent)
    {
        bool updated = false;
        Visit((device, monitors) =>
        {
            if (device != screen || index >= monitors.Length || monitors[index].Name != name) return;
            var monitor = monitors[index].Handle;
            if (GetMonitorBrightness(monitor, out uint min, out _, out uint max) && max > min)
                updated = SetMonitorBrightness(monitor, min + (uint)Math.Round((max - min) * percent / 100.0));
        }, screen);
        return updated;
    }

    static List<(string Id, Entry Entry)> ReadWmi()
    {
        List<(string, Entry)> rows = [];
        try
        {
            string json = WmiCommand(
                "$rows = @(Get-CimInstance -Namespace root/wmi -ClassName WmiMonitorBrightness | Where-Object Active | Select-Object InstanceName,CurrentBrightness); ConvertTo-Json -InputObject $rows -Compress");
            using var result = JsonDocument.Parse(json);
            foreach (var item in result.RootElement.EnumerateArray())
            {
                string? key = item.GetProperty("InstanceName").GetString();
                if (string.IsNullOrEmpty(key)) continue;
                int level = item.GetProperty("CurrentBrightness").GetInt32();
                rows.Add((key, new(Ui.Pick($"Встроенный экран {rows.Count + 1}", $"Built-in display {rows.Count + 1}"), level, value => SetWmi(key, value))));
            }
        }
        catch (Exception ex) { Trace.TraceWarning(ex.Message); }
        return rows;
    }

    static bool SetWmi(string key, int value)
    {
        string result = WmiCommand(
            "$monitor = Get-CimInstance -Namespace root/wmi -ClassName WmiMonitorBrightnessMethods | Where-Object { $_.Active -and $_.InstanceName -eq $env:WINNOTCH_DISPLAY_ID }; if (!$monitor) { throw 'Display disconnected' }; (Invoke-CimMethod -InputObject $monitor -MethodName WmiSetBrightness -Arguments @{Timeout=[uint32]0;Brightness=[byte]$env:WINNOTCH_BRIGHTNESS}).ReturnValue",
            key, value);
        return result.Trim() == "0";
    }

    static string WmiCommand(string command, string? id = null, int value = 0)
    {
        var info = new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", "$ErrorActionPreference='Stop'; " + command }
        };
        if (id != null)
        {
            info.Environment["WINNOTCH_DISPLAY_ID"] = id;
            info.Environment["WINNOTCH_BRIGHTNESS"] = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        using var process = Process.Start(info) ?? throw new InvalidOperationException(Ui.Pick("Windows PowerShell недоступен.", "Windows PowerShell unavailable."));
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(8000))
        {
            process.Kill();
            throw new TimeoutException(Ui.Pick("Запрос яркости не завершился.", "Brightness request timed out."));
        }
        if (process.ExitCode != 0) throw new InvalidOperationException(error.GetAwaiter().GetResult().Trim());
        return output.GetAwaiter().GetResult();
    }

    static void Visit(Action<string, Physical[]> callback, string? onlyScreen = null)
    {
        foreach (var (handle, name) in Display.Handles())
        {
            if (onlyScreen != null && name != onlyScreen) continue;
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(handle, out uint count) || count == 0 || count > 64)
            {
                callback(name, []);
                continue;
            }

            var monitors = new Physical[count];
            if (!GetPhysicalMonitorsFromHMONITOR(handle, count, monitors)) { callback(name, []); continue; }
            try { callback(name, monitors); }
            finally { DestroyPhysicalMonitors(count, monitors); }
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Physical
    {
        public nint Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Name;
    }

    [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint display, out uint count);
    [DllImport("dxva2.dll")] static extern bool GetPhysicalMonitorsFromHMONITOR(nint display, uint count, [Out] Physical[] monitors);
    [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitors(uint count, [In] Physical[] monitors);
    [DllImport("dxva2.dll")] static extern bool GetMonitorBrightness(nint monitor, out uint min, out uint value, out uint max);
    [DllImport("dxva2.dll")] static extern bool SetMonitorBrightness(nint monitor, uint value);
}
