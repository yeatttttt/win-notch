using System.Windows.Controls;
using System.Windows.Input;

namespace WinNotch.Widgets;

internal sealed class PickerPreview : Grid, IDisposable
{
    readonly Windowing.ColorPicker picker = new();
    internal event Action<string>? Finished;
    internal PickerPreview()
    {
        Cursor = Cursors.Cross;
        Height = 212;
        var pixels = new Image { Width = 182, Height = 182, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(pixels,BitmapScalingMode.NearestNeighbor);
        var zoom = new Grid { HorizontalAlignment = HorizontalAlignment.Left, Margin = new(8,0,0,0) };
        zoom.Children.Add(pixels);
        zoom.Children.Add(new Border { Width = 18, Height = 18, BorderBrush = Brushes.Black, BorderThickness = new(2) });
        zoom.Children.Add(new Border { Width = 15, Height = 15, BorderBrush = Brushes.White, BorderThickness = new(1) });
        Children.Add(zoom);
        var info = new StackPanel { Margin = new(208,0,8,0),VerticalAlignment = VerticalAlignment.Center };
        Children.Add(info);
        var color = new Border { Height = 46, CornerRadius = new(10) };
        var code = Oled.Text("",20);
        var hint = Oled.Text("",12);
        var again = new Button { Content = Ui.Pick("Ещё цвет","Pick again"),Visibility = Visibility.Collapsed };
        info.Children.Add(color); info.Children.Add(code); info.Children.Add(hint); info.Children.Add(again);
        void Start()
        {
            again.Visibility = Visibility.Collapsed;
            hint.Text = picker.Start() ? Ui.Pick("Пипетка активна · щёлкните вне панели. Esc для отмены.","Click outside the panel. Esc cancels.") :
                Ui.Pick("Пипетка недоступна","Color picker unavailable");
        }
        again.Click += (_,_) => Start();
        picker.Inside = point => Window.GetWindow(this) is Capsule { IsVisible:true } w && w.Body.Clip.FillContains(w.Body.PointFromScreen(point));
        picker.Preview += (image,hex) => { pixels.Source = image; color.Background = Oled.BrushFrom(hex); code.Text = hex; };
        picker.Picked += async hex =>
        {
            color.Background = Oled.BrushFrom(hex);
            code.Text = hex;
            try
            {
                await ClipBoardPage.OnSta(() => { Clipboard.SetText(hex); return true; });
                hint.Text = Ui.Pick("Скопировано","Copied");
                Finished?.Invoke(hex);
            }
            catch (Exception ex) { hint.Text = ex.Message; }
            again.Visibility = Visibility.Visible;
        };
        picker.Cancelled += () => { hint.Text = Ui.Pick("Выбор отменён","Cancelled"); again.Visibility = Visibility.Visible; };
        Loaded += (_,_) => Start();
        IsVisibleChanged += (_,_) => { if (!IsVisible) Dispose(); };
        Unloaded += (_,_) => Dispose();
    }
    public void Dispose() => picker.Dispose();
}
