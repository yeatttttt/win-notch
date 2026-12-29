using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed class WeatherPage : DockPanel
{
    readonly StackPanel body = new();
    readonly TextBlock status = Oled.Label("", "LinearCaption");
    readonly LiveData source;

    internal WeatherPage(LiveData data, Action enterCity)
    {
        source = data;
        Margin = new(8);
        var footer = new DockPanel();
        SetDock(footer, Dock.Bottom);
        Children.Add(footer);
        var change = new Button { Content = Ui.Pick("Изменить город", "Change city") };
        change.Click += (_,_) => enterCity();
        SetDock(change, Dock.Right);
        footer.Children.Add(change);
        status.VerticalAlignment = VerticalAlignment.Center;
        footer.Margin = new(0,8,0,0);
        footer.Children.Add(status);
        Children.Add(Oled.Scroll(body));
        Loaded += (_,_) => { source.ForecastChanged += Update; Update(); };
        Unloaded += (_,_) => source.ForecastChanged -= Update;
        void Update()
        {
            body.Children.Clear();
            change.Visibility = source.City.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (source.Weather is { } forecast) Render(forecast);
            else if (source.City.Length == 0)
            {
                body.Children.Add(Oled.Label(Ui.Pick("Местный прогноз", "Local forecast"), "LinearTitle"));
                body.Children.Add(Oled.Label(Ui.Pick("Выберите город для прогноза.", "Choose a city to see its forecast."), "LinearBody"));
                var choose = new Button { Content = Ui.Pick("Выбрать город", "Choose city"), Margin = new(0,8,0,0),
                    HorizontalAlignment = HorizontalAlignment.Left, Padding = new(10,4,10,4) };
                choose.Click += (_,_) => enterCity();
                body.Children.Add(choose);
                status.Text = "Open-Meteo · GeoNames";
            }
            else body.Children.Add(Oled.Label(source.City, "LinearTitle"));
            if (source.WeatherFailed) status.Text = Ui.Pick("Проверьте город и сеть.", "Check city and connection.");
            else if (source.City.Length > 0 && source.Weather == null) status.Text = Ui.Pick("Загружаем прогноз…", "Loading forecast…");
        }
    }

    internal static string Icon(int code) => code switch { 0 => "☀", <= 3 => "☁", 45 or 48 => "≋", >= 95 => "ϟ", >= 71 and <= 77 or 85 or 86 => "❄", _ => "☂" };

    internal void Render(Forecast weather)
    {
        status.Text = "Open-Meteo · GeoNames  " + source.ForecastTime.ToString("HH:mm");
        body.Children.Clear();
        var head = new DockPanel { Margin = new(0,2,0,8) };
        var temp = Oled.Label($"{Icon(weather.Code)}  {weather.Temperature:0}°C", "LinearValue");
        temp.SetResourceReference(TextBlock.ForegroundProperty, "LinearText");
        SetDock(temp, Dock.Right);
        head.Children.Add(temp);
        var text = new StackPanel();
        var place = Oled.Label(weather.Place, "LinearTitle");
        place.TextTrimming = TextTrimming.CharacterEllipsis;
        text.Children.Add(place);
        text.Children.Add(Oled.Text(Ui.Pick("Влажность ", "Humidity ") + $"{weather.Humidity}%  ·  " +
            Ui.Pick("Ветер ", "Wind ") + $"{weather.Wind:0}" + Ui.Pick(" км/ч", " km/h"), 12));
        head.Children.Add(text);
        var header = new Border { BorderThickness = new(0,0,0,1), Margin = new(0,0,0,4), Child = head };
        header.SetResourceReference(Border.BorderBrushProperty, "LinearBorder");
        body.Children.Add(header);
        var days = new UniformGrid { Rows = 1 };
        var culture = System.Globalization.CultureInfo.GetCultureInfo(Ui.English ? "en-US" : "ru-RU");
        foreach (var day in weather.Days)
        {
            var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var dayName = Oled.Label(day.Date.ToString("ddd d", culture), "LinearCaption");
            dayName.HorizontalAlignment = HorizontalAlignment.Center;
            panel.Children.Add(dayName);
            panel.Children.Add(new TextBlock { Text = Icon(day.Code), FontSize = 19,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0,4,0,4) });
            panel.Children.Add(Oled.Text($"{day.Low:0}°  /  {day.High:0}°", 14));
            var dayCell = new Border { BorderThickness = new(days.Children.Count == 0 ? 0 : 1,0,0,0),
                Padding = new(4,4,4,4), Child = panel };
            dayCell.SetResourceReference(Border.BorderBrushProperty, "LinearBorder");
            days.Children.Add(dayCell);
        }
        body.Children.Add(days);
    }
}
