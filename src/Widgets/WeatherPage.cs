using System.Linq;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using WinNotch.Integration;

namespace WinNotch.Widgets;

internal sealed partial class WeatherPage : DockPanel
{
    readonly StackPanel body = new();
    readonly TextBlock status = Oled.Label("", "LinearCaption");
    readonly LiveData source;
    readonly Action enterCity;
    readonly bool parallel;

    internal WeatherPage(LiveData data, Action enterCity,bool parallel=false)
    {
        source = data;
        this.enterCity=enterCity;this.parallel=parallel;
        if(parallel){BuildParallelWeather();return;}
        Margin = new(8);
        var footer = new DockPanel();
        SetDock(footer, Dock.Bottom);
        Children.Add(footer);
        status.VerticalAlignment = VerticalAlignment.Center;
        footer.Margin = new(0,8,0,0);
        footer.Children.Add(status);
        Children.Add(Oled.Scroll(body));
        Loaded += (_,_) => { source.ForecastChanged += Update; Update(); };
        Unloaded += (_,_) => source.ForecastChanged -= Update;
        void Update()
        {
            body.Children.Clear();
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
            else body.Children.Add(CityHeader(source.City));
            if (source.WeatherFailed) status.Text = Ui.Pick("Проверьте город и сеть.", "Check city and connection.");
            else if (source.City.Length > 0 && source.Weather == null) status.Text = Ui.Pick("Загружаем прогноз…", "Loading forecast…");
        }
    }

    internal static string Icon(int code) => code switch { 0 => "☀", <= 3 => "☁", 45 or 48 => "≋", >= 95 => "ϟ", >= 71 and <= 77 or 85 or 86 => "❄", _ => "☂" };

    static FrameworkElement Range(double low, double high, double lowest, double highest)
    {
        const double width = 46, thickness = 3;
        var rail = new Grid { Width = width, Height = thickness, Margin = new(0,5,0,2),
            HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false };
        var baseline = new Border { CornerRadius = new(1.5) };
        baseline.SetResourceReference(Border.BackgroundProperty, "LinearBorder");
        rail.Children.Add(baseline);
        double span = highest - lowest;
        double start = span > 0 ? width * Math.Clamp((low - lowest) / span, 0, 1) : width / 2;
        double stop = span > 0 ? width * Math.Clamp((high - lowest) / span, 0, 1) : start;
        var segment = new Border { CornerRadius = new(1.5), Width = Math.Max(thickness, stop - start),
            Margin = new(Math.Min(start, width - thickness),0,0,0), HorizontalAlignment = HorizontalAlignment.Left };
        segment.Background = Oled.BrushFrom("#789AB5");
        rail.Children.Add(segment);
        return rail;
    }

    internal void Render(Forecast weather)
    {
        if(parallel){RenderParallelState(weather,source.WeatherFailed,source.City,source.ForecastTime,source.WeatherFetching);return;}
        status.Text = "Open-Meteo · GeoNames  " + source.ForecastTime.ToString("HH:mm");
        body.Children.Clear();
        var todayCard = new StackPanel { Margin = new(12,7,12,7) };
        todayCard.Children.Add(CityHeader(weather.Place));

        // One weather observation: large temperature, compact condition art and related text.
        var head = new Grid { Margin = new(0,3,0,3) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition());
        var temp = Oled.Text($"{weather.Temperature:0}°C", 30);
        temp.FontWeight = FontWeights.SemiBold;
        temp.Foreground = Brushes.White;
        temp.VerticalAlignment = VerticalAlignment.Center;
        temp.Margin = new(0,0,12,0);
        head.Children.Add(temp);
        var scene = Illustration(weather.Code, 52, 42);
        scene.Margin = new(0,0,7,0);
        Grid.SetColumn(scene,1);
        head.Children.Add(scene);
        var conditionBlock = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var condition = Oled.Text(Condition(weather.Code), 12);
        condition.Foreground = Oled.BrushFrom("#CBE1FF");
        conditionBlock.Children.Add(condition);
        if (weather.Days.FirstOrDefault() is { } today)
        {
            var minmax = Oled.Text(Ui.Pick("Мин. ", "Low ") + $"{today.Low:0}°  ·  " + Ui.Pick("Макс. ", "High ") + $"{today.High:0}°",12);
            minmax.SetResourceReference(TextBlock.ForegroundProperty,"LinearMuted");
            conditionBlock.Children.Add(minmax);
        }
        Grid.SetColumn(conditionBlock,2);
        head.Children.Add(conditionBlock);
        todayCard.Children.Add(head);

        // Humidity and wind are peers, not parts of the temperature/condition block.
        var separator = new Border { Height = 1, Margin = new(0,2,0,5) };
        separator.SetResourceReference(Border.BackgroundProperty,"LinearBorder");
        todayCard.Children.Add(separator);
        var metrics = new Grid { Name = "WeatherMetrics" };
        metrics.ColumnDefinitions.Add(new ColumnDefinition());
        metrics.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        metrics.ColumnDefinitions.Add(new ColumnDefinition());
        var humidity = Metric("WeatherHumidity",Ui.Pick("Влажность", "Humidity"),$"{weather.Humidity}%");
        var wind = Metric("WeatherWind",Ui.Pick("Ветер", "Wind"),$"{weather.Wind:0}" + Ui.Pick(" км/ч", " km/h"));
        metrics.Children.Add(humidity);
        Grid.SetColumn(wind,2);
        metrics.Children.Add(wind);
        todayCard.Children.Add(metrics);
        var hero = new Border { Name = "WeatherToday", Background = Oled.BrushFrom("#111111"),
            CornerRadius = new(12), Margin = new(0,0,0,5), Child = todayCard };
        body.Children.Add(hero);
        var heading = Oled.Label(Ui.Pick("Прогноз на 4 дня", "4-day forecast"), "LinearCaption");
        heading.Margin = new(0,2,0,4);
        body.Children.Add(heading);
        var days = new UniformGrid { Rows = 1 };
        var culture = System.Globalization.CultureInfo.GetCultureInfo(Ui.English ? "en-US" : "ru-RU");
        var upcoming = weather.Days.Skip(1).Take(4).ToArray();
        var lowest = upcoming.Length == 0 ? 0 : upcoming.Min(d => d.Low);
        var highest = upcoming.Length == 0 ? 0 : upcoming.Max(d => d.High);
        foreach (var day in upcoming)
        {
            var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var dayName = Oled.Label(day.Date.ToString("ddd d", culture), "LinearCaption");
            dayName.HorizontalAlignment = HorizontalAlignment.Center;
            panel.Children.Add(dayName);
            panel.Children.Add(Illustration(day.Code, 38, 29));
            panel.Children.Add(Oled.Text($"{day.Low:0}°  /  {day.High:0}°", 14));
            // Use one temperature domain for all days. Each bar shows the real
            // daily range, so position is comparable even when it stays below zero.
            panel.Children.Add(Range(day.Low, day.High, lowest, highest));
            var dayCell = new Border { BorderThickness = new(days.Children.Count == 0 ? 0 : 1,0,0,0),
                Padding = new(3,3,3,3), Child = panel };
            dayCell.SetResourceReference(Border.BorderBrushProperty, "LinearBorder");
            days.Children.Add(dayCell);
        }
        body.Children.Add(days);
    }
    FrameworkElement CityHeader(string city)
    {
        var line=new DockPanel();
        var change=new Button { Name="WeatherChangeCity",Content=Ui.Pick("Сменить ›","Change ›"),
            ToolTip=Ui.Pick("Изменить город","Change city"),FontSize=11,Height=24,MinHeight=0,
            Padding=new(6,0,6,0),Margin=new(6,0,0,0),VerticalAlignment=VerticalAlignment.Center };
        change.SetResourceReference(Control.StyleProperty,"LinearNav");
        change.SetResourceReference(Control.ForegroundProperty,"LinearMuted");
        change.Width=double.NaN;
        System.Windows.Automation.AutomationProperties.SetName(change,(string)change.ToolTip);
        change.Click+=(_,_)=>enterCity();
        SetDock(change,Dock.Right);line.Children.Add(change);
        var place=Oled.Label(city,"LinearTitle");
        place.TextWrapping=TextWrapping.NoWrap;place.TextTrimming=TextTrimming.CharacterEllipsis;
        place.ToolTip=city;place.VerticalAlignment=VerticalAlignment.Center;
        line.Children.Add(place);return line;
    }

    static Grid Metric(string name, string label, string value)
    {
        var cell = new Grid { Name = name, HorizontalAlignment = HorizontalAlignment.Center };
        cell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        cell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var caption = Oled.Text(label, 12);
        caption.TextWrapping = TextWrapping.NoWrap;
        caption.VerticalAlignment = VerticalAlignment.Center;
        caption.SetResourceReference(TextBlock.ForegroundProperty,"LinearMuted");
        cell.Children.Add(caption);
        var reading = Oled.Text(value, 14);
        reading.FontWeight = FontWeights.SemiBold;
        reading.TextWrapping = TextWrapping.NoWrap;
        reading.VerticalAlignment = VerticalAlignment.Center;
        reading.HorizontalAlignment = HorizontalAlignment.Right;
        reading.Margin = new(10,0,0,0);
        Grid.SetColumn(reading,1);
        cell.Children.Add(reading);
        return cell;
    }

    internal static string Condition(int code) => code switch
    {
        0 => Ui.Pick("Ясно","Clear"), 1 or 2 => Ui.Pick("Переменная облачность","Partly cloudy"),
        3 => Ui.Pick("Облачно","Overcast"), 45 or 48 => Ui.Pick("Туман","Fog"),
        >= 95 => Ui.Pick("Гроза","Thunderstorm"), >= 71 and <= 77 or 85 or 86 => Ui.Pick("Снег","Snow"),
        >= 51 and <= 57 => Ui.Pick("Морось","Drizzle"), >= 61 and <= 67 or 80 or 81 or 82 => Ui.Pick("Дождь","Rain"),
        _ => Ui.Pick("Нет данных","Unknown conditions")
    };

    // Native, fixed vector art, no network image dependencies or live animation.
    static Image Illustration(int code, double width, double height)
    {
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,120,100));
            var moon = Oled.BrushFrom("#F6D582");
            if (code is 0 or 1 or 2)
            {
                var sun = new RadialGradientBrush(Color.FromRgb(255,230,161),Color.FromRgb(228,161,70));
                dc.DrawEllipse(sun,null,new Point(77,33), code == 0 ? 25 : 20,code == 0 ? 25 : 20);
                var pen = new Pen(moon,2.1) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                for (int i=0;i<8;i++)
                {
                    double a = Math.PI*i/4;
                    dc.DrawLine(pen,new Point(77+29*Math.Cos(a),33+29*Math.Sin(a)),new Point(77+35*Math.Cos(a),33+35*Math.Sin(a)));
                }
            }
            if (code != 0)
            {
                var cloud = new LinearGradientBrush(Color.FromRgb(222,239,255),Color.FromRgb(105,134,173),85);
                dc.DrawGeometry(cloud,null,Geometry.Parse("M25,71 C10,70 9,48 25,43 C26,26 50,22 62,37 C76,30 93,39 93,52 C111,54 111,73 93,74 Z"));
                var rain = new Pen(Oled.BrushFrom("#69C9FF"),3) { StartLineCap=PenLineCap.Round, EndLineCap=PenLineCap.Round };
                if (code is 45 or 48)
                    for (int i=0;i<3;i++) dc.DrawLine(rain,new Point(23+i*7,77+i*6),new Point(95-i*7,77+i*6));
                else if (code is >=71 and <=77 or 85 or 86)
                    for (int i=0;i<3;i++) dc.DrawEllipse(Brushes.White,null,new Point(38+i*22,83+i%2*8),3,3);
                else if (code >=95)
                    dc.DrawGeometry(moon,null,Geometry.Parse("M64,65 L49,84 H60 L54,98 L76,77 H65 Z"));
                else if (code >=51)
                    for (int i=0;i<3;i++) dc.DrawLine(rain,new Point(38+i*22,80),new Point(32+i*22,91));
            }
        }
        group.Freeze();
        var image = new DrawingImage(group); image.Freeze();
        return new Image { Source=image, Width=width, Height=height, Stretch=Stretch.Uniform,
            HorizontalAlignment=HorizontalAlignment.Center, VerticalAlignment=VerticalAlignment.Center, ToolTip=Condition(code) };
    }
}
