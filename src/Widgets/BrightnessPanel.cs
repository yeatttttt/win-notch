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
    long rowsRevision;
    string? writeFailure;
    readonly Func<bool,Task<List<MonitorBrightness.Entry>>> readDisplays;

    internal bool ParallelPresentation {get;}
    internal Button? ArrangementButton {get;}
    internal event Action? SectionHeightChanged;
    internal Task RefreshAsync()=>Reload(true);
    internal double HeightAt(double width){Measure(new Size(Math.Max(1,width),double.PositiveInfinity));return DesiredSize.Height;}

    internal BrightnessPanel(Func<bool,Task<List<MonitorBrightness.Entry>>>? readDisplays=null,bool parallel=false,Action? openArrangement=null)
    {
        this.readDisplays=readDisplays??MonitorBrightness.Get;ParallelPresentation=parallel;
        Margin = parallel?new(0):new(6);
        var header = new DockPanel { Margin = new(0,0,0,6) };
        System.Windows.Automation.AutomationProperties.SetName(refresh, Ui.Pick("Обновить список мониторов", "Refresh displays"));
        DockPanel.SetDock(refresh, Dock.Right);
        header.Children.Add(refresh);
        if(parallel)
        {
            Parallel.ApplyHeader(Resources);refresh.SetResourceReference(StyleProperty,"LinearNav");refresh.Width=24;refresh.Height=24;
            if(openArrangement!=null)
            {
                ArrangementButton=new Button{Content=Parallel.Text(Ui.Pick("› Расположение","› Arrangement"),11,Parallel.Muted),MinHeight=26,Padding=new(4,0,4,0),Margin=new(0,0,5,0)};
                ArrangementButton.SetResourceReference(StyleProperty,"LinearNav");
                System.Windows.Automation.AutomationProperties.SetName(ArrangementButton,Ui.Pick("Расположение мониторов","Display arrangement"));
                ArrangementButton.Click+=(_,_)=>openArrangement();DockPanel.SetDock(ArrangementButton,Dock.Right);header.Children.Add(ArrangementButton);
            }
            var heading=Parallel.Text(Ui.Pick("Яркость","Brightness"),15,Parallel.Ink,true);heading.VerticalAlignment=VerticalAlignment.Center;header.Children.Add(heading);
            status.FontFamily=Parallel.Font;status.Foreground=Parallel.Muted;status.FontSize=11;status.Visibility=Visibility.Collapsed;
            status.SizeChanged+=(_,_)=>SectionHeightChanged?.Invoke();
        }
        else header.Children.Add(new TextBlock { Text = Ui.Pick("Яркость мониторов", "Display brightness"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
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
        if(ParallelPresentation)status.Visibility=Visibility.Visible;
        try
        {
            var displays = await readDisplays(force);
            long revision=++rowsRevision;
            rows.Children.Clear();
            foreach (var display in displays)
            {
                var card = new StackPanel { Margin = new(0,0,0,ParallelPresentation?0:8) };
                var title = new DockPanel();
                var level = ParallelPresentation?Parallel.Text(display.Apply==null?"—":$"{display.Level}%",12,Parallel.Ink,true):new TextBlock { Text = display.Apply == null ? "" : $"{display.Level}%", Margin = new(8,0,0,0) };
                if(ParallelPresentation)
                {
                    var row=new Grid{MinHeight=48};row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(104)});row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(42)});
                    var name=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,8,0)};
                    var icon=new System.Windows.Shapes.Path{Data=Geometry.Parse("M2,2 H18 V13 H2 Z M10,13 V17 M6,17 H14"),Stroke=Parallel.Ink,StrokeThickness=1.2,Width=18,Height=18,Stretch=Stretch.Uniform,Margin=new(0,0,6,0),VerticalAlignment=VerticalAlignment.Center};
                    var label=Parallel.Text(display.Name,11.5);label.MaxWidth=72;label.ToolTip=display.Name;label.VerticalAlignment=VerticalAlignment.Center;name.Children.Add(icon);name.Children.Add(label);row.Children.Add(name);
                    level.VerticalAlignment=VerticalAlignment.Center;level.HorizontalAlignment=HorizontalAlignment.Right;Grid.SetColumn(level,2);row.Children.Add(level);
                    card.Children.Add(row);rows.Children.Add(card);
                    if(display.Apply==null)
                    {
                        var unsupported=Parallel.Text(Ui.Pick("Недоступно","Unavailable"),11,Parallel.Muted);unsupported.TextWrapping=TextWrapping.Wrap;unsupported.ToolTip=Ui.Pick("Управление яркостью недоступно","Brightness control unavailable");unsupported.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(unsupported,1);row.Children.Add(unsupported);
                    }
                    else
                    {
                        var nativeSlider=CreateSlider(display,level,revision);nativeSlider.Style=SoundAndDisplay.ParallelAudioSlider;nativeSlider.Margin=new(0);nativeSlider.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(nativeSlider,1);row.Children.Add(nativeSlider);
                    }
                    if(!ReferenceEquals(display,displays.LastOrDefault()))card.Children.Add(new Border{Background=Parallel.Hairline,Height=1});
                    continue;
                }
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
                card.Children.Add(CreateSlider(display,level,revision));
            }
            status.Text = displays.Count == 0 ? Ui.Pick("Активные экраны не найдены.", "No active displays.") : "";
        }
        catch (Exception ex)
        {
            Trace.TraceWarning(ex.Message);
            // A failed refresh is not a new identity/level snapshot. Remove
            // the old optimistic controls and invalidate their late events.
            ++rowsRevision;
            rows.Children.Clear();
            status.Text = Ui.Pick("Не удалось получить список экранов. Обновите список.", "Could not list displays. Refresh to retry.");
        }
        finally { reading = false; refresh.IsEnabled = rows.IsEnabled = true; UpdateParallelStatus(); }
    }

    Slider CreateSlider(MonitorBrightness.Entry display,TextBlock level,long revision)
    {
        var slider=new Slider{Minimum=0,Maximum=100,Value=display.Level,TickFrequency=1,IsSnapToTickEnabled=true,Margin=new(0,3,0,0)};
        System.Windows.Automation.AutomationProperties.SetName(slider,Ui.Pick($"Яркость — {display.Name}",$"Brightness — {display.Name}"));
        slider.ValueChanged+=(_,_)=>
        {
            if(reading||revision!=rowsRevision)return;
            int percent=(int)slider.Value;level.Text=$"{percent}%";pending[display]=percent;refresh.IsEnabled=false;
            if(!debounce.IsEnabled)debounce.Start();
        };
        return slider;
    }
    void UpdateParallelStatus()
    {
        if(!ParallelPresentation)return;
        status.Visibility=status.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
        SectionHeightChanged?.Invoke();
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
                    if(!applied)writeFailure=Ui.Pick($"{display.Name}: экран не принял настройку", $"{display.Name} rejected the change");
                    status.Text=writeFailure??"";
                }
                catch(Exception ex)
                {
                    Trace.TraceWarning(ex.Message);
                    status.Text=writeFailure=Ui.Pick($"{display.Name}: экран не принял настройку", $"{display.Name} rejected the change");
                }
            }
        }
        finally
        {
            writing = false;
            refresh.IsEnabled = pending.Count == 0;
        }
        if(writeFailure!=null&&pending.Count==0&&!debounce.IsEnabled)
        {
            string failure=writeFailure;writeFailure=null;
            await Reload(true);
            // Retain the failed write AND any unavailable readback. A
            // rejected optimistic percentage must never be shown as known.
            status.Text=string.IsNullOrEmpty(status.Text)||status.Text==failure?failure:failure+" · "+status.Text;
        }
        UpdateParallelStatus();
    }
}

internal static class MonitorBrightness
{
    internal sealed record Entry(string Name, int Level, Func<int, bool>? Apply);
    static Task<List<Entry>>? cache;
    static long expires,topologyGeneration;
    static long Generation()=>System.Threading.Interlocked.Read(ref topologyGeneration);
    // Accessed by the UI dispatcher. Enumeration and DDC/CI calls run off-thread.
    internal static Task<List<Entry>> Get(bool force = false)
    {
        if (cache == null || cache.IsCompleted && (force || cache.IsFaulted || Environment.TickCount64 >= System.Threading.Interlocked.Read(ref expires)))
        {
            System.Threading.Interlocked.Exchange(ref expires,Environment.TickCount64+60000);
            cache = Task.Run(Read);
        }
        return cache;
    }
    internal static void Invalidate() => System.Threading.Interlocked.Exchange(ref expires,0);
    // Notification can arrive off the dispatcher while a worker is preparing
    // an old handle. Ordinary brightness/cache refresh is not a topology change.
    internal static void InvalidateTopology()
    {
        System.Threading.Interlocked.Increment(ref topologyGeneration);
        Invalidate();
    }
    internal static void SetLevel(Entry display, int level)
    {
        if (cache is not { IsCompletedSuccessfully: true }) return;
        var rows = cache.Result;
        int index = rows.FindIndex(item => item.Apply == display.Apply);
        if (index >= 0) rows[index] = rows[index] with { Level = level };
    }
    static IReadOnlyList<BrightnessPath> ReadRoutes()
    {
        try{return WindowsMonitorLayoutAdapter.ReadActiveIdentities();}
        catch(Exception ex) when(ex is System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {Trace.TraceWarning("Display identity unavailable.");return [];}
    }

    internal static List<Entry> Read()
    {
        List<Entry> rows = [];
        long epoch=Generation();
        var internalDisplays = ReadWmi(epoch);
        var paths=ReadRoutes();
        var screens=Display.Handles();
        foreach(var (handle,screen) in screens)
        {
            string label=screen.Replace(@"\\.\DISPLAY",Ui.Pick("Экран ","Display "));
            var path=screens.Count(s=>string.Equals(s.Name,screen,StringComparison.OrdinalIgnoreCase))==1?
                BrightnessTargetGuard.Resolve(paths,screen):null;
            BrightnessTarget? target=path==null?null:new(path,epoch);
            WithPhysical(handle,monitors=>
            {
                bool identified=target!=null&&SameHandle(screen,handle)&&BrightnessTargetGuard.Matches(target,Generation,ReadRoutes);
                // Only an unambiguous hint may label a WMI provider row with
                // this GDI view. Its actual setter still uses the exact key.
                int wmi=identified&&monitors.Length<=1?
                    BrightnessTargetGuard.UniqueWmiAssociation(target!.Path,internalDisplays.Select(w=>w.Id).ToArray(),paths):-1;
                if(wmi>=0)
                {
                    var direct=internalDisplays[wmi];
                    if(direct.Entry.Apply!=null)
                    {
                        rows.Add(direct.Entry with{Name=label+Ui.Pick(" · Windows"," · Windows")});
                        internalDisplays.RemoveAt(wmi);
                        return true;
                    }
                }
                if(monitors.Length==0){rows.Add(new(label,0,null));return false;}
                for(int index=0;index<monitors.Length;index++)
                {
                    var monitor=monitors[index];
                    string title=$"{monitor.Name} · {label}";
                    if(monitors.Length!=1||!identified||!GetMonitorBrightness(monitor.Handle,out uint min,out uint current,out uint max)||
                       max<=min||!SameHandle(screen,handle)||!BrightnessTargetGuard.Matches(target!,Generation,ReadRoutes))
                    {
                        rows.Add(new(title,0,null));
                        continue;
                    }
                    int percent=(int)Math.Round(100.0*(Math.Clamp(current,min,max)-min)/(max-min));
                    var captured=target!;
                    rows.Add(new(title,percent,value=>SetDdc(captured,value)));
                }
                return true;
            });
        }
        rows.AddRange(internalDisplays.Select(w=>w.Entry));
        if(epoch!=Generation())return rows.Select(row=>row with{Apply=null}).ToList();
        return rows;
    }

    static bool SetDdc(BrightnessTarget target,int percent)=>
        BrightnessTargetGuard.WriteDdc<Physical>(target,percent,Generation,ReadRoutes,WithScreen,
            monitor=>GetMonitorBrightness(monitor.Handle,out uint min,out _,out uint max)?new BrightnessRange(min,max):null,
            (monitor,level)=>SetMonitorBrightness(monitor.Handle,level));

    static List<(string Id, Entry Entry)> ReadWmi(long generation)
    {
        List<(string Id, int Level)> found=[];
        try
        {
            string json = WmiCommand(
                "$rows = @(Get-CimInstance -Namespace root/wmi -ClassName WmiMonitorBrightness | Where-Object Active | Select-Object InstanceName,CurrentBrightness); ConvertTo-Json -InputObject $rows -Compress");
            using var result=JsonDocument.Parse(json);
            foreach(var item in result.RootElement.EnumerateArray())
            {
                string? key=item.GetProperty("InstanceName").GetString();
                if(string.IsNullOrWhiteSpace(key))throw new InvalidOperationException("WMI display identity missing.");
                int level=item.GetProperty("CurrentBrightness").GetInt32();
                if(level is <0 or >100)throw new InvalidOperationException("WMI brightness out of range.");
                found.Add((key,level));
            }
        }
        catch(Exception ex){found.Clear();Trace.TraceWarning(ex.Message);}

        List<(string Id,Entry Entry)> rows=[];
        foreach(var group in found.GroupBy(w=>w.Id,StringComparer.OrdinalIgnoreCase))
        {
            var first=group.First();
            bool unique=group.Count()==1;
            string key=first.Id;
            // Direct WMI row is deliberately not called a specific numbered
            // GDI screen unless the unique label hint above corroborates it.
            string label=Ui.Pick($"Экран Windows {rows.Count+1}",$"Windows display {rows.Count+1}");
            rows.Add((key,new(label,first.Level,unique?value=>SetWmi(key,generation,value):null)));
        }
        return rows;
    }

    static bool SetWmi(string key,long generation,int value)=>
        BrightnessTargetGuard.WriteWmi(key,generation,value,Generation,(id,percent)=>
        {
            string result=WmiCommand(
                "$monitor = @(Get-CimInstance -Namespace root/wmi -ClassName WmiMonitorBrightnessMethods | Where-Object { $_.Active -and $_.InstanceName -eq $env:WINNOTCH_DISPLAY_ID }); if ($monitor.Count -ne 1) { throw 'Display disconnected or ambiguous' }; (Invoke-CimMethod -InputObject $monitor[0] -MethodName WmiSetBrightness -Arguments @{Timeout=[uint32]0;Brightness=[byte]$env:WINNOTCH_BRIGHTNESS}).ReturnValue",
                id,percent);
            return result.Trim()=="0";
        });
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

    static bool WithScreen(string name,Func<Physical[],bool> callback)
    {
        var screens=Display.Handles().Where(s=>string.Equals(s.Name,name,StringComparison.OrdinalIgnoreCase)).ToArray();
        return screens.Length==1&&WithPhysical(screens[0].Handle,physical=>SameHandle(name,screens[0].Handle)&&callback(physical));
    }

    static bool SameHandle(string name,nint handle)
    {
        var screens=Display.Handles().Where(s=>string.Equals(s.Name,name,StringComparison.OrdinalIgnoreCase)).ToArray();
        return screens.Length==1&&screens[0].Handle==handle;
    }

    static bool WithPhysical(nint handle,Func<Physical[],bool> callback)
    {
        if(!GetNumberOfPhysicalMonitorsFromHMONITOR(handle,out uint count)||count==0||count>64)return callback([]);
        var monitors=new Physical[count];
        if(!GetPhysicalMonitorsFromHMONITOR(handle,count,monitors))return callback([]);
        try{return callback(monitors);}
        finally{DestroyPhysicalMonitors(count,monitors);}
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
