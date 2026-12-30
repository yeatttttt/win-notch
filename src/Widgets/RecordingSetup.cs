using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using WinNotch.Settings;

namespace WinNotch.Widgets;

internal sealed partial class RecordingSetup : StackPanel,IDisposable
{
    internal event Action<Windows.Graphics.Capture.GraphicsCaptureItem,bool,bool,int,int,int>? Start;
    internal RecordingSetup(Preferences current,bool parallel=false,RecordingSourceOperations? operations=null)
    {
        if(parallel){BuildParallel(current,operations??RecordingSourceOperations.Native());return;}
        Margin = new(3,0,3,0);
        int height = current.VideoHeight is 720 or 1080 or 1440 or 2160 ? current.VideoHeight : 1080;
        int fps = current.VideoFps is 24 or 30 or 60 ? current.VideoFps : 60;
        var rate = new Slider { Minimum = 2, Maximum = 60, TickFrequency = 1, IsSnapToTickEnabled = true, Value = Math.Clamp(current.VideoMbps,2,60) };
        void Options(string title, int[] values, int initial, string suffix, Action<int> select)
        {
            var line = new DockPanel { Margin = new(0,0,0,7) };
            var caption = Oled.Text(title);
            caption.Width = 98;
            caption.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(caption);
            var choices = new UniformGrid { Rows = 1 };
            line.Children.Add(choices);
            foreach (var value in values)
            {
                var button = new Button { Content = value + suffix, Padding = new(2,5,2,5), Margin = new(2,0,0,0), BorderThickness = new(0) };
                choices.Children.Add(button);
                void Mark()
                {
                    foreach (Button b in choices.Children) { b.Background = Oled.BrushFrom("#19191F"); b.Foreground = Brushes.White; }
                    button.SetResourceReference(BackgroundProperty,"Accent");
                    button.Foreground = Brushes.Black;
                    select(value);
                }
                button.Click += (_,_) => Mark();
                if (initial == value) Mark();
            }
            Children.Add(line);
        }
        Options(Ui.Pick("Качество","Resolution"),[720,1080,1440,2160],height,"p",v => height = v);
        Options(Ui.Pick("Кадров/с","Frame rate"),[24,30,60],fps,"",v => fps = v);
        var bitrate = new DockPanel { Margin = new(0,3,0,9) };
        var label = Oled.Text("");
        label.Width = 150;
        void Value() => label.Text = Ui.Pick("Битрейт  ", "Bitrate  ") + $"{rate.Value:0}" + Ui.Pick(" Мбит/с"," Mbps");
        Value();
        rate.ValueChanged += (_,_) => Value();
        bitrate.Children.Add(label); bitrate.Children.Add(rate); Children.Add(bitrate);
        var audio = new UniformGrid { Rows = 1 };
        var output = new CheckBox { Content = Ui.Pick("Системный звук","System audio"), IsChecked = current.RecordSystem };
        var mic = new CheckBox { Content = Ui.Pick("Микрофон","Microphone"), IsChecked = current.RecordMic };
        audio.Children.Add(output); audio.Children.Add(mic); Children.Add(audio);
        var hint = Oled.Text(Ui.Pick("Системный звук включает все приложения, даже при записи одного окна.","System audio includes all apps even when capturing one window."),11);
        hint.Foreground = Brushes.Silver; hint.Margin = new(0,3,0,9); Children.Add(hint);
        var start = new Button { Content = Ui.Pick("Выбрать окно или экран  ›","Select a window or screen  ›"), Foreground = Brushes.Black, Padding = new(6,8,6,8) };
        start.SetResourceReference(BackgroundProperty,"Accent");
        start.Click += (_,_) =>
        {
            var controls = new System.Collections.Generic.List<UIElement>();
            foreach (UIElement element in Children) controls.Add(element);
            Children.Clear();
            Children.Add(new SourceChooser(() =>
            {
                Children.Clear();
                foreach (var element in controls) Children.Add(element);
            }, item => Start?.Invoke(item,output.IsChecked == true,mic.IsChecked == true,height,fps,(int)rate.Value)));
        };
        Children.Add(start);
    }
}
