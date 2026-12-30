using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Shapes;
using Path = System.IO.Path;

namespace WinNotch.Widgets;

internal sealed class DeviceCard : Border
{
    static string FileName => Path.Combine(Voice.ObsidianNotes.DataFolder, "device-types.json");
    static readonly object gate = new();
    internal static Dictionary<string,int> Load()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string,int>>(File.ReadAllText(FileName)) ?? []; }
        catch { return []; }
    }
    static void Save(string id, int value)
    {
        lock (gate)
        {
            var types = Load();
            if (value == 0) types.Remove(id); else types[id] = value;
            Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
            File.WriteAllText(FileName + ".tmp", JsonSerializer.Serialize(types));
            File.Move(FileName + ".tmp", FileName, true);
        }
    }

    internal static readonly string[] Icons = ["\uE772","\uE7F6","\uE962","\uE765","\uE7F8","\uE7FC","\uE8EA","\uE995"];
    internal static int Kind(string id,string name,IReadOnlyDictionary<string,int> types)
        => types.TryGetValue(id,out int kind)&&kind>0&&kind<Icons.Length?kind:Guess(id,name);
    static int Guess(string id, string name)
    {
        var n = name.ToLowerInvariant();
        if (id == "pc") return 4;
        if (id == "g435" || Headphones.SonyProtocol.IsXm6(name) || n.Contains("head") || n.Contains("buds") || n.Contains("науш") || n.Contains("pods")) return 1;
        if (id == "r1se" || n.Contains("mouse") || n.Contains("мыш")) return 2;
        if (n.Contains("cidoo") || n.Contains("qk61") || n.Contains("keyboard") || n.Contains("клав")) return 3;
        if (n.Contains("gamepad") || n.Contains("controller") || n.Contains("xbox")) return 5;
        if(n.Contains("phone")||n.Contains("телефон"))return 6;
        if (n.Contains("станция") || n.Contains("speaker")) return 7;
        return 0;
    }

    internal static Brush ChargeColor(int? level, bool charging)
        => Oled.BrushFrom(charging ? "#45D88C" : level switch { < 20 => "#FF6775", < 50 => "#F2C45D", _ => "#F2F2F3" });

    internal static Brush ParallelChargeColor(int? level,bool charging)=>charging?Parallel.Positive:level switch{<20=>Parallel.Danger,<50=>Parallel.Warning,_=>Parallel.Ink};

    static readonly ControlTemplate DeviceActionTemplate=(ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
          <Border x:Name="Face" Background="Transparent" CornerRadius="6">
            <ContentPresenter HorizontalAlignment="Stretch" VerticalAlignment="Stretch"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Face" Property="Background" Value="#121212"/></Trigger>
            <Trigger Property="IsPressed" Value="True"><Setter TargetName="Face" Property="Background" Value="#242424"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    internal DeviceCard(string id, string name, int? level, Dictionary<string,int> types, Action? open = null, string? connection = null, bool? charging = null, bool? connected = null,
        bool parallel=false,bool compact=false,bool? powered=null)
    {
        Margin = new(1); Padding = new(2,0,2,0); VerticalAlignment = VerticalAlignment.Top;
        Background = Brushes.Transparent;
        Focusable = true;
        System.Windows.Automation.AutomationProperties.SetName(this, name);
        var panel = new StackPanel();
        var root = new Grid();
        Child = root;
        root.Children.Add(panel);
        var dialSize=parallel?(compact?40d:68d):42d;
        var dial = new Grid { Height = dialSize, Width = dialSize, Margin = parallel?new(0,0,0,6):new(0),Tag="device-ring" };
        panel.Children.Add(dial);
        int? reading=parallel&&(connected==false||level is not (>=0 and<=100))?null:level;
        var color = parallel?ParallelChargeColor(reading,charging==true&&connected!=false):ChargeColor(level,charging == true);
        void Arc(double fraction, Brush brush)
        {
            if (fraction <= 0) return;
            if(parallel)
            {
                double stroke=compact?3.5:5, circumference=Math.PI*(dialSize-stroke)/stroke;
                var arc=new Ellipse{Width=dialSize,Height=dialSize,Stroke=brush,StrokeThickness=stroke,
                    StrokeDashCap=PenLineCap.Round,RenderTransformOrigin=new(.5,.5),RenderTransform=new RotateTransform(-90)};
                if(fraction<1)arc.StrokeDashArray=new DoubleCollection{circumference*fraction,circumference+1};
                dial.Children.Add(arc);
            }
            else dial.Children.Add(new Ellipse { Width = 38, Height = 38, Stroke = brush, StrokeThickness = 3,
                StrokeDashCap = PenLineCap.Round, StrokeDashArray = new DoubleCollection { Math.PI * 35 / 3 * .76 * fraction, 60 },
                RenderTransformOrigin = new(.5,.5), RenderTransform = new RotateTransform(133.2) });
        }
        Arc(1, parallel?Parallel.Track:Oled.BrushFrom("#343441")); Arc(Math.Clamp(reading ?? 0,0,100)/100d, color);
        var glyph = new TextBlock { FontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = parallel?(compact?15:23):17,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Text = Icons[Kind(id,name,types)] };
        if(parallel)glyph.Foreground=Parallel.Ink;dial.Children.Add(glyph);
        var percent = new TextBlock { Text = reading is int p ? $"{p}%" : "—", Foreground = color, FontSize = parallel?(compact?18:21):14,
            FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center,Tag="device-value" };
        if(parallel){percent.FontFamily=Parallel.Font;System.Windows.Documents.Typography.SetNumeralAlignment(percent,FontNumeralAlignment.Tabular);}
        if (charging == true) percent.ToolTip = Ui.Pick("Заряжается","Charging"); else if (reading == null) percent.ToolTip = Ui.Pick("Нет данных о заряде","Battery level unavailable"); else if (charging == null) percent.ToolTip = Ui.Pick("Устройство не сообщает состояние зарядки","Device does not report charging status");
        panel.Children.Add(percent);
        var caption = new TextBlock { Text = name, TextAlignment = TextAlignment.Center, ToolTip = name,
            TextTrimming = TextTrimming.CharacterEllipsis, FontSize = parallel?12:11, Margin = parallel?new(0,5,0,1):new(0) };
        if(parallel){caption.FontFamily=Parallel.Font;caption.Foreground=Parallel.Ink;caption.TextWrapping=TextWrapping.NoWrap;}
        Button? sonyAction=null;
        if(parallel&&open!=null)
        {
            // One existing contextual action: the card itself, with a small
            // disclosure cue alongside its name, never another Settings gear.
            var captionRow=new DockPanel{LastChildFill=true,HorizontalAlignment=HorizontalAlignment.Center};
            var arrow=Parallel.Text("›",15,Parallel.Ink,true);
            arrow.VerticalAlignment=VerticalAlignment.Center;arrow.Margin=new(3,3,0,0);
            arrow.IsHitTestVisible=false;DockPanel.SetDock(arrow,Dock.Right);
            captionRow.Children.Add(arrow);captionRow.Children.Add(caption);panel.Children.Add(captionRow);
        }
        else panel.Children.Add(caption);
        if(parallel)
        {
            string state=connected==false?Ui.Pick("Не подключено","Disconnected"):charging==true?Ui.Pick("Заряжается","Charging"):
                powered==true?Ui.Pick("От сети","Powered"):reading==null?Ui.Pick("Нет данных","Unknown"):
                reading<20?Ui.Pick("Низкий заряд","Battery low"):reading<50?Ui.Pick("Заряд снижается","Getting low"):"";
            var status=Parallel.Text(state,10.5,connected==false||reading==null&&charging!=true?Parallel.Muted:color);
            status.Height=16;status.TextAlignment=TextAlignment.Center;status.Tag="device-status";status.ToolTip=state;
            panel.Children.Add(status);
            string description=name+" · "+percent.Text+(state.Length>0?" · "+state:"");
            string rightHint=Ui.Pick("ПКМ — изменить тип устройства","Right-click — change device type");
            string hint=description+"\n"+rightHint;
            if(open!=null)
            {
                string openHint=Ui.Pick("Открыть настройки Sony","Open Sony controls");
                hint=description+"\n"+openHint+"\n"+rightHint;
                root.Children.Remove(panel);sonyAction=new Button{Tag="device-open-sony",Focusable=true,Content=panel,Padding=new(0),Margin=new(0),BorderThickness=new(0),
                    Background=Brushes.Transparent,HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch,
                    Cursor=System.Windows.Input.Cursors.Hand,ToolTip=hint,Template=DeviceActionTemplate,Foreground=Parallel.Ink};
                sonyAction.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");
                System.Windows.Automation.AutomationProperties.SetName(sonyAction,description+" · "+openHint);
                System.Windows.Automation.AutomationProperties.SetHelpText(sonyAction,rightHint);
                sonyAction.Click+=(_,_)=>open();
                root.Children.Add(sonyAction);Focusable=false;
            }
            ToolTip=caption.ToolTip=hint;
            percent.ToolTip=(percent.ToolTip is string batteryHint?batteryHint+"\n":"")+rightHint;
            System.Windows.Automation.AutomationProperties.SetName(this,description);
            System.Windows.Automation.AutomationProperties.SetHelpText(this,rightHint);
        }
        else if (connection != null)
        {
            var state = Oled.Text(connection, 11);
            state.TextAlignment = TextAlignment.Center;
            state.SetResourceReference(TextBlock.ForegroundProperty,"LinearMuted");
            panel.Children.Add(state);
        }
        if (open != null && !parallel)
        {
            // A card-local action is visibly attached to its device, unlike the global gear.
            // SonyPage can show connection information and edit local presets even while disconnected.
            bool offline = connected == false;
            var action = new Button
            {
                Content="\uE76C", Tag="device-detail-action", FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize=14, Width=24, Height=24, MinHeight=0, Padding=new(0),
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0,1,0,0),
                ToolTip = offline ? Ui.Pick("Сведения Sony и локальные пресеты. Для управления подключите наушники.",
                    "Sony details and local presets. Connect headphones for live controls.") :
                    Ui.Pick("Управление звуком Sony", "Sony headphone controls")
            };
            // A small right-facing context action belongs to this single card;
            // it is not another Settings gear or a wide secondary button.
            action.SetResourceReference(StyleProperty,"LinearNav");
            System.Windows.Automation.AutomationProperties.SetName(action, offline ? Ui.Pick("Сведения о наушниках Sony", "Sony headphone details") :
                Ui.Pick("Управление звуком Sony", "Sony headphone controls"));
            action.Click += (_,_) => open();
            panel.Children.Add(action);
        }

        // Automatic detection remains the default. Override is a secondary action,
        // not an always-visible pencil on every device.
        string[] labels = Ui.English ? ["Auto","Headphones","Mouse","Keyboard","PC","Gamepad","Phone","Speaker"]
            : ["Авто","Наушники","Мышь","Клавиатура","ПК","Геймпад","Телефон","Колонка"];
        var menu = new System.Windows.Controls.Primitives.Popup
        {
            StaysOpen = false, AllowsTransparency = true, PlacementTarget = this,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom
        };
        var choices = new StackPanel { Width = 150 };
        var popupFace = new Border { Child = choices, Padding = new(4), CornerRadius = new(6), BorderThickness = new(1) };
        popupFace.SetResourceReference(BackgroundProperty,"LinearSurface");
        popupFace.SetResourceReference(BorderBrushProperty,"LinearBorder");
        menu.Child = popupFace;
        root.Children.Add(menu);
        foreach (var (label, index) in labels.Select((label,index) => (label,index)))
        {
            var choice = new Button { Content = label, Height = 25, HorizontalContentAlignment = HorizontalAlignment.Left };
            choice.Click += async (_,_) =>
            {
                menu.IsOpen = false;
                try
                {
                    await Task.Run(() => Save(id,index));
                    if (index == 0) types.Remove(id); else types[id] = index;
                    glyph.Text = Icons[Kind(id,name,types)];
                }
                catch (Exception ex) { Trace.TraceWarning(ex.Message); }
            };
            choices.Children.Add(choice);
        }
        Capsule? menuOwner = null;
        menu.Closed += (_,_) =>
        {
            if (menuOwner is { PageOpen:false, IsVisible:true }) Windowing.Host.Input(menuOwner,false,this);
            menuOwner = null;
        };
        void ShowMenu()
        {
            if (Window.GetWindow(this) is Capsule owner && !owner.IsActive)
            {
                menuOwner = owner;
                Windowing.Host.Input(owner,true,this);
            }
            menu.IsOpen = true;
            ((Button)choices.Children[Math.Clamp(types.GetValueOrDefault(id),0,labels.Length-1)]).Focus();
        }
        MouseRightButtonUp += (_,e) => { ShowMenu(); e.Handled = true; };
        KeyDown += (_,e) =>
        {
            if (e.Key == System.Windows.Input.Key.Apps ||
                e.Key == System.Windows.Input.Key.F10 && System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift))
            { ShowMenu(); e.Handled = true; }
        };
        choices.PreviewKeyDown += (_,e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape) return;
            menu.IsOpen = false;
            if(sonyAction!=null)sonyAction.Focus();else Focus();
            e.Handled = true;
        };
        Unloaded += (_,_) => menu.IsOpen = false;
    }
}
