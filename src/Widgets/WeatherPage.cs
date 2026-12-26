using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed class WeatherPage : DockPanel
{
    readonly StackPanel body = new();
    readonly TextBlock status = Oled.Text("", 13);
    readonly LiveData source;

    internal WeatherPage(LiveData data, Action enterCity)
    {
        source = data;
        Margin = new(8,10,8,8);
        var footer = new DockPanel();
        SetDock(footer, Dock.Bottom);
        Children.Add(footer);
        var change = new Button { Content = Ui.Pick("Изменить город", "Change city") };
        change.Click += (_,_) => enterCity();
        SetDock(change, Dock.Right);
        footer.Children.Add(change);
        status.VerticalAlignment = VerticalAlignment.Center;
        status.Foreground = Brushes.Silver;
        footer.Children.Add(status);
        Children.Add(body);
        Loaded += (_,_) => { source.ForecastChanged += Update; Update(); };
        Unloaded += (_,_) => source.ForecastChanged -= Update;
        void Update()
        {
            body.Children.Clear();
            change.Visibility = source.City.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (source.Weather is { } forecast) Render(forecast);
            else if (source.City.Length == 0)
            {
                var choose = new Button { Content = Ui.Pick("＋  Выбрать город", "＋  Choose a city"), Margin = new(40,70,40,12), FontSize = 18, Padding = new(16) };
                choose.Click += (_,_) => enterCity();
                body.Children.Add(choose);
                status.Text = "Open-Meteo · GeoNames";
            }
            else body.Children.Add(Oled.Text(source.City, 21));
            if (source.WeatherFailed) status.Text = Ui.Pick("Проверьте город и сеть.", "Check city and connection.");
            else if (source.City.Length > 0 && source.Weather == null) status.Text = Ui.Pick("Загружаем прогноз…", "Loading forecast…");
        }
    }

    internal static string Icon(int code) => code switch { 0 => "☀", <= 3 => "☁", 45 or 48 => "≋", >= 95 => "ϟ", >= 71 and <= 77 or 85 or 86 => "❄", _ => "☂" };

    internal void Render(Forecast weather)
    {
        status.Text = "Open-Meteo · GeoNames  " + source.ForecastTime.ToString("HH:mm");
        body.Children.Clear();
        var head = new DockPanel { Margin = new(12,14,12,14) };
        var temp = Oled.Text($"{Icon(weather.Code)}  {weather.Temperature:0}°C", 36);
        temp.Foreground = Oled.BrushFrom("#97D6FF");
        SetDock(temp, Dock.Right);
        head.Children.Add(temp);
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = weather.Place, FontSize = 20, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(Oled.Text(Ui.Pick("Влажность ", "Humidity ") + $"{weather.Humidity}%  ·  " +
            Ui.Pick("Ветер ", "Wind ") + $"{weather.Wind:0}" + Ui.Pick(" км/ч", " km/h"), 12));
        head.Children.Add(text);
        body.Children.Add(new Border { Background = new LinearGradientBrush(Color.FromRgb(28,66,100), Color.FromRgb(16,26,52), 30),
            CornerRadius = new(18), Margin = new(0,0,0,10), Child = head });
        var days = new UniformGrid { Rows = 1 };
        var culture = System.Globalization.CultureInfo.GetCultureInfo(Ui.English ? "en-US" : "ru-RU");
        foreach (var day in weather.Days)
        {
            var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            panel.Children.Add(Oled.Text(day.Date.ToString("ddd d", culture)));
            panel.Children.Add(new TextBlock { Text = Icon(day.Code), FontSize = 25, Foreground = Brushes.SkyBlue,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0,6,0,6) });
            panel.Children.Add(Oled.Text($"{day.Low:0}°  /  {day.High:0}°", 14));
            days.Children.Add(new Border { Background = Oled.BrushFrom("#121B26"), Margin = new(2), Padding = new(4,15,4,15), CornerRadius = new(14), Child = panel });
        }
        body.Children.Add(days);
    }
}
