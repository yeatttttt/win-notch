
using System.Globalization;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls; using System.Windows.Input;
using System.Windows.Media.Animation;

using WinNotch.Integration;

namespace WinNotch.Widgets;

// Parallel C: the current-weather content is transparent. The distant light
// belongs exclusively to Capsule's actual outer Body.Clip background, not here.
internal sealed partial class WeatherPage
{
    readonly Grid parallelLayout=new();
    readonly StackPanel currentWeather=new(), forecastWeather=new();
    Border? weatherDivider;
    TextBlock? cityName;
    readonly ContentControl cityHeaderSlot=new(){HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Top};
    Button? cityTitleButton,citySave,cityCancel;
    TextBox? cityDraft;
    TextBlock? cityEditStatus;
    Capsule? cityInputOwner;
    string expectedCityQuery="",lastCityQuery="";
    Forecast? lastParallelForecast;
    bool lastWeatherFailed,lastWeatherFetching,lastWeatherStale;
    DateTime lastForecastUpdated;
    int cityEditGeneration;
    internal Func<string,string,Task>? SaveCityRequested {get;set;}
    internal bool CityEditing {get;private set;}
    internal bool CitySaving {get;private set;}
    Image? weatherArtwork;
    TranslateTransform? weatherMotion;
    bool weatherStacked;
    bool hasArrangedWeather;
    bool hasFreshObservation;
    ScrollViewer? weatherScroller,hourlyScroller;
    StackPanel? detailLayout,detailContent;
    TextBlock? detailHeading;
    Button? detailBack,currentHeroButton;
    Grid? detailSummary;
    DockPanel? detailNowLine;
    WrapPanel? detailMeasures;
    DateTimeOffset[] shownHours=[];
    bool shownHoursUtc;
    internal bool DetailOpen {get;private set;}
    internal Func<DateTimeOffset> DetailClock {get;set;}=()=>DateTimeOffset.UtcNow;
    internal bool HasFreshAmbient=>hasFreshObservation&&!DetailOpen;
    internal bool HasForecast { get; private set; }
    internal event Action? SectionHeightChanged,AmbientGeometryChanged;
    internal bool WeatherStacked=>weatherStacked;
    internal Rect ObservationBounds(Visual ancestor)
    {
        if(currentWeather.ActualWidth<=0||currentWeather.ActualHeight<=0)return Rect.Empty;
        try{return currentWeather.TransformToAncestor(ancestor).TransformBounds(new Rect(new Point(),currentWeather.RenderSize));}
        catch(InvalidOperationException){return Rect.Empty;}
    }

    void BuildParallelWeather()
    {
        Parallel.ApplyHeader(Resources);
        Margin=new(0);parallelLayout.Margin=new(0,4,0,4);
        weatherDivider=new Border{Background=Parallel.Hairline,IsHitTestVisible=false};
        currentWeather.Children.Add(cityHeaderSlot);
        parallelLayout.Children.Add(currentWeather);parallelLayout.Children.Add(weatherDivider);parallelLayout.Children.Add(forecastWeather);
        weatherScroller=Oled.Scroll(parallelLayout);Children.Add(weatherScroller);
        SizeChanged+=(_,e)=>{if(e.WidthChanged)FitParallelWeather(e.NewSize.Width);};
        currentWeather.SizeChanged+=(_,_)=>AmbientGeometryChanged?.Invoke();
        IsVisibleChanged+=(_,_)=>SyncWeatherMotion();
        Loaded+=(_,_)=>{source.ForecastChanged-=RefreshParallelWeather;source.ForecastChanged+=RefreshParallelWeather;RefreshParallelWeather();};
        Unloaded+=(_,_)=>{source.ForecastChanged-=RefreshParallelWeather;StopWeatherMotion();if(CityEditing&&!CitySaving)EndInlineCity(false);if(DetailOpen)CloseWeatherDetail(false,notify:false);};
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape&&TryCloseParallelDetailOrEdit())e.Handled=true;};
        RefreshParallelWeather();
    }

    void RefreshParallelWeather()=>RenderParallelState(source.Weather,source.WeatherFailed,source.City,source.ForecastTime,source.WeatherFetching);
    internal static bool KnownWeather(int code)=>code is 0 or 1 or 2 or 3 or 45 or 48 or 51 or 53 or 55 or 56 or 57 or
        61 or 63 or 65 or 66 or 67 or 71 or 73 or 75 or 77 or 80 or 81 or 82 or 85 or 86 or 95 or 96 or 99;

    void FitParallelWeather(double width)
    {
        width=Math.Max(1,width);
        bool stacked=width<490;
        if(!hasArrangedWeather||weatherStacked!=stacked)
        {
            weatherStacked=stacked;hasArrangedWeather=true;
            parallelLayout.RowDefinitions.Clear();parallelLayout.ColumnDefinitions.Clear();
            if(stacked)
            {
                parallelLayout.ColumnDefinitions.Add(new ColumnDefinition());
                parallelLayout.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
                parallelLayout.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1)});
                parallelLayout.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
                Grid.SetColumn(currentWeather,0);Grid.SetColumn(weatherDivider!,0);Grid.SetColumn(forecastWeather,0);
                Grid.SetRow(currentWeather,0);Grid.SetRow(weatherDivider!,1);Grid.SetRow(forecastWeather,2);
                currentWeather.Margin=new(0,0,0,8);forecastWeather.Margin=new(0,8,0,0);
                weatherDivider!.Width=double.NaN;weatherDivider.Height=1;
            }
            else
            {
                parallelLayout.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
                parallelLayout.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(2,GridUnitType.Star)});
                parallelLayout.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1)});
                parallelLayout.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(3,GridUnitType.Star)});
                Grid.SetRow(currentWeather,0);Grid.SetRow(weatherDivider!,0);Grid.SetRow(forecastWeather,0);
                Grid.SetColumn(currentWeather,0);Grid.SetColumn(weatherDivider!,1);Grid.SetColumn(forecastWeather,2);
                currentWeather.Margin=new(0,0,14,0);forecastWeather.Margin=new(14,0,0,0);
                weatherDivider!.Width=1;weatherDivider.Height=double.NaN;
            }
        }
        double currentWidth=stacked?width:Math.Max(1,(width-1)*.4-14);
        if(cityName!=null)cityName.MaxWidth=Math.Max(28,currentWidth);
        // Keep the quiet silhouette in the right part of the current group.
        // On very narrow layouts reduce only the decorative artwork, never text.
        if(weatherArtwork!=null)weatherArtwork.Width=Math.Clamp(currentWidth*.45,65,120);
        if(DetailOpen)FitDetailSummary(width);
    }

    internal double HeightAt(double width)
    {
        if(!parallel)return DesiredSize.Height;
        FitParallelWeather(width);
        if(DetailOpen&&detailLayout!=null)
        {
            detailLayout.InvalidateMeasure();detailLayout.Measure(new Size(Math.Max(1,width),double.PositiveInfinity));return detailLayout.DesiredSize.Height;
        }
        cityHeaderSlot.ApplyTemplate();
        cityHeaderSlot.InvalidateMeasure();currentWeather.InvalidateMeasure();forecastWeather.InvalidateMeasure();parallelLayout.InvalidateMeasure();
        parallelLayout.Measure(new Size(Math.Max(1,width),double.PositiveInfinity));
        return parallelLayout.DesiredSize.Height;
    }

    // Shared by real ForecastChanged updates and isolated synthetic WPF fixtures.
    // Previously measured values can be shown as stale, never as current data.
    internal void RenderParallelState(Forecast? weather,bool failed,string city,DateTime updated,bool fetching=false)
    {
        if(!parallel)return;
        StopWeatherMotion();weatherArtwork=null;weatherMotion=null;currentHeroButton=null;
        // Keep the existing inline editor in its own stable slot. Forecast
        // changes must not destroy the draft, caret, error or active save.
        while(currentWeather.Children.Count>1)currentWeather.Children.RemoveAt(currentWeather.Children.Count-1);
        forecastWeather.Children.Clear();
        lastParallelForecast=weather;lastCityQuery=city;lastWeatherFailed=failed;lastForecastUpdated=updated;lastWeatherFetching=fetching;
        HasForecast=weather!=null;
        bool stale=weather!=null&&(failed||updated!=default&&DateTime.Now-updated>TimeSpan.FromMinutes(45));
        lastWeatherStale=stale;hasFreshObservation=weather is {} observed&&!stale&&KnownWeather(observed.Code)&&double.IsFinite(observed.Temperature);
        if(!CityEditing)cityHeaderSlot.Content=ParallelCity(weather?.Place??city);
        ForecastHeading();
        if(weather is null)
        {
            string primary=fetching?Ui.Pick("Обновляем прогноз","Updating forecast"):failed?Ui.Pick("Погода недоступна","Weather unavailable"):
                city.Length==0?Ui.Pick("Выберите город","Choose a city"):Ui.Pick("Обновляем прогноз","Updating forecast");
            string detail=fetching?Ui.Pick("Ожидаем данные","Waiting for data"):failed?Ui.Pick("Проверьте город и подключение","Check city and connection"):
                city.Length==0?Ui.Pick("Укажите город для прогноза","Enter a city to see its forecast"):Ui.Pick("Ожидаем данные","Waiting for data");
            var state=new StackPanel{Margin=new(0,26,0,8)};
            state.Children.Add(Parallel.Text(primary,13,Parallel.Ink,true));
            var description=Parallel.Text(detail,11,Parallel.Muted);description.Margin=new(0,4,0,8);description.TextWrapping=TextWrapping.Wrap;state.Children.Add(description);
            if(!fetching&&(city.Length==0||failed))
            {
                var action=new Button{Content=city.Length==0?Ui.Pick("Выбрать город","Choose city"):Ui.Pick("Повторить","Retry"),
                    Height=26,HorizontalAlignment=HorizontalAlignment.Left,Padding=new(8,0,8,0),FontFamily=Parallel.Font,FontSize=12};
                action.Click+=(_,_)=>{if(city.Length==0)BeginInlineCity();else source.RefreshWeather();};state.Children.Add(action);
            }
            currentWeather.Children.Add(state);
            var absent=Parallel.Text(Ui.Pick("Прогноз недоступен","Forecast not available"),13,Parallel.Ink,true);
            absent.Margin=new(0,32,0,0);forecastWeather.Children.Add(absent);
        }
        else
        {
            var hero=new Grid{Height=76};
            if(hasFreshObservation)
            {
                weatherArtwork=ParallelIllustration(weather.Code,120,78,true);
                weatherArtwork.HorizontalAlignment=HorizontalAlignment.Right;weatherArtwork.VerticalAlignment=VerticalAlignment.Top;
                weatherArtwork.Margin=new(0,0,2,0);weatherArtwork.Opacity=.72;
                weatherArtwork.IsHitTestVisible=false;weatherArtwork.Tag="weather-hero-art";
                weatherMotion=new TranslateTransform();weatherArtwork.RenderTransform=weatherMotion;
                hero.Children.Add(weatherArtwork);
            }
            var observations=new Grid{VerticalAlignment=VerticalAlignment.Center};
            observations.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            observations.ColumnDefinitions.Add(new ColumnDefinition());
            var temperature=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,12,0)};
            var degrees=Parallel.Text(double.IsFinite(weather.Temperature)?$"{weather.Temperature:0}":"—",46,Parallel.Ink);
            temperature.Children.Add(degrees);
            if(double.IsFinite(weather.Temperature))
                temperature.Children.Add(Parallel.Text("°C",20,Parallel.Ink));
            observations.Children.Add(temperature);
            var condition=new StackPanel{VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Left};
            var line=new DockPanel();
            if(KnownWeather(weather.Code))
            {
                var symbol=ParallelIllustration(weather.Code,18,16,false);
                symbol.Margin=new(0,0,6,0);DockPanel.SetDock(symbol,Dock.Left);line.Children.Add(symbol);
            }
            var title=Parallel.Text(KnownWeather(weather.Code)?Condition(weather.Code):Ui.Pick("Нет данных","Unknown conditions"),12,Parallel.Ink);
            title.TextWrapping=TextWrapping.Wrap;title.TextTrimming=TextTrimming.None;
            line.Children.Add(title);condition.Children.Add(line);
            if(weather.Days.FirstOrDefault() is {} today&&double.IsFinite(today.Low)&&double.IsFinite(today.High)&&today.Low<=today.High)
            {
                var range=Parallel.Text($"{today.Low:0} / {today.High:0}°C",11.5,Parallel.Muted);
                range.ToolTip=Ui.Pick("Минимум / максимум","Low / high");range.Margin=new(0,3,0,0);condition.Children.Add(range);
            }
            Grid.SetColumn(condition,1);observations.Children.Add(condition);hero.Children.Add(observations);
            currentHeroButton=new Button{Name="WeatherCurrentDetails",Tag="weather-current-details",Content=hero,Height=76,Margin=new(0,0,0,6),
                HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch,
                Padding=new(0),BorderThickness=new(0),Background=Brushes.Transparent,Template=WeatherHeroTemplate,
                Cursor=Cursors.Hand,Focusable=true,IsEnabled=!CityEditing,ToolTip=Ui.Pick("Подробности погоды на сегодня","Today's weather details")};
            currentHeroButton.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");
            AutomationProperties.SetName(currentHeroButton,currentHeroButton.ToolTip.ToString());
            currentHeroButton.Click+=(_,_)=>OpenWeatherDetail();
            currentHeroButton.MouseEnter+=(sender,_)=>{if(ReferenceEquals(sender,currentHeroButton)&&IsLoaded&&IsVisible)PresentWeatherHover(true,SystemParameters.ClientAreaAnimation);};
            currentHeroButton.MouseLeave+=(sender,_)=>{if(ReferenceEquals(sender,currentHeroButton)&&IsLoaded&&IsVisible)PresentWeatherHover(false,SystemParameters.ClientAreaAnimation);};
            currentWeather.Children.Add(currentHeroButton);
            currentWeather.Children.Add(new Border{Height=1,Background=Parallel.Hairline,Margin=new(0,0,0,8)});
            var metrics=new StackPanel{Orientation=Orientation.Horizontal};
            metrics.Children.Add(ParallelMetric("WeatherHumidity",Ui.Pick("Влажность","Humidity"),
                weather.Humidity is >=0 and <=100?$"{weather.Humidity}%":"—"));
            // Open-Meteo's existing response uses km/h (default), exactly convert
            // to the approved m/s display without changing request or source data.
            metrics.Children.Add(ParallelMetric("WeatherWind",Ui.Pick("Ветер","Wind"),
                double.IsFinite(weather.Wind)&&weather.Wind>=0?(weather.Wind/3.6).ToString("0.#",CultureInfo.GetCultureInfo(Ui.English?"en-US":"ru-RU"))+Ui.Pick(" м/с"," m/s"):"—"));
            currentWeather.Children.Add(metrics);
            var footer=new DockPanel{Margin=new(0,9,0,0)};
            if(city.Length>0)
            {
                var refresh=new Button{Content="\uE72C",FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets"),FontSize=14,
                    Width=24,Height=24,Padding=new(0),IsEnabled=!fetching,ToolTip=fetching?Ui.Pick("Обновляем прогноз","Updating forecast"):Ui.Pick("Обновить прогноз","Refresh forecast")};
                refresh.SetResourceReference(StyleProperty,"SectionNav");
                AutomationProperties.SetName(refresh,refresh.ToolTip.ToString());refresh.Click+=(_,_)=>source.RefreshWeather();
                DockPanel.SetDock(refresh,Dock.Right);footer.Children.Add(refresh);
            }
            var metadata=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            string timestamp=updated==default?"":Ui.Pick("Обновлено ","Updated ")+updated.ToString("HH:mm");
            if(stale)timestamp=(timestamp.Length>0?timestamp+" · ":"")+Ui.Pick("Устарело","Stale");
            if(fetching)timestamp=(timestamp.Length>0?timestamp+" · ":"")+Ui.Pick("Обновляем…","Updating…");
            if(timestamp.Length>0)
            {
                var stamp=Parallel.Text(timestamp,10,stale?Parallel.Warning:Parallel.Muted);stamp.TextWrapping=TextWrapping.Wrap;metadata.Children.Add(stamp);
            }
            metadata.Children.Add(Parallel.Text("Open-Meteo · GeoNames",10,Parallel.Subtle));
            footer.Children.Add(metadata);currentWeather.Children.Add(footer);
            ForecastRows(weather);
        }
        FitParallelWeather(ActualWidth>0?ActualWidth:712);
        if(DetailOpen)RenderWeatherDetail();
        SyncWeatherMotion();
        SectionHeightChanged?.Invoke();
    }

    FrameworkElement ParallelCity(string city)
    {
        string place=city.Length==0?Ui.Pick("Город","City"):city;
        cityName=Parallel.Text(place,15,Parallel.Ink);cityName.VerticalAlignment=VerticalAlignment.Center;cityName.ToolTip=place;
        cityTitleButton=new Button{Name="WeatherChangeCity",Content=cityName,Height=26,Padding=new(0),HorizontalAlignment=HorizontalAlignment.Left,
            ToolTip=Ui.Pick("Изменить город: ","Change city: ")+place,Focusable=true};
        cityTitleButton.SetResourceReference(StyleProperty,"SectionNav");
        AutomationProperties.SetName(cityTitleButton,cityTitleButton.ToolTip.ToString());
        cityTitleButton.Click+=(_,_)=>BeginInlineCity();return cityTitleButton;
    }

    void BeginInlineCity()
    {
        if(CityEditing||CitySaving)return;
        // Old/general route may still use the separate editor. The Parallel
        // shell attaches the durable, expected-query city callback.
        if(SaveCityRequested==null){enterCity();return;}
        CityEditing=true;StopWeatherMotion();expectedCityQuery=lastCityQuery;cityEditGeneration++;if(currentHeroButton!=null)currentHeroButton.IsEnabled=false;
        cityDraft=new TextBox{Tag="weather-city-draft",Text=expectedCityQuery,MaxLength=100,MinHeight=30,
            FontFamily=Parallel.Font,FontSize=12,Margin=new(0,0,0,5),HorizontalAlignment=HorizontalAlignment.Stretch};
        AutomationProperties.SetName(cityDraft,Ui.Pick("Город и страна","City and country"));
        cityDraft.ToolTip=Ui.Pick("Город и страна, например Казань, Россия","City and country, e.g. Berlin, Germany");
        var editor=new StackPanel{Margin=new(0,0,0,6)};
        editor.Children.Add(cityDraft);
        cityEditStatus=Parallel.Text(Ui.Pick("Город и страна","City and country"),10.5,Parallel.Muted);
        cityEditStatus.TextWrapping=TextWrapping.Wrap;cityEditStatus.TextTrimming=TextTrimming.None;
        AutomationProperties.SetLiveSetting(cityEditStatus,AutomationLiveSetting.Polite);
        editor.Children.Add(cityEditStatus);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,5,0,0)};
        cityCancel=new Button{Tag="weather-city-cancel",Content=Ui.Pick("Отмена","Cancel"),Height=25,Padding=new(7,0,7,0),Margin=new(0,0,4,0)};
        citySave=new Button{Tag="weather-city-save",Height=25,MinWidth=66,Padding=new(7,0,7,0),Background=Parallel.Ink,Foreground=Brushes.Black};
        foreach(var b in new[]{cityCancel,citySave})b.SetResourceReference(FocusVisualStyleProperty,"SectionNavFocus");
        cityCancel.Click+=(_,_)=>{if(!CitySaving)EndInlineCity(true);};
        citySave.Click+=async (_,_)=>await CommitInlineCityAsync();
        cityDraft.TextChanged+=(_,_)=>RefreshCitySaveCaption();
        cityDraft.PreviewKeyDown+=async (_,e)=>{if(e.Key==Key.Enter&&!CitySaving){e.Handled=true;await CommitInlineCityAsync();}};
        actions.Children.Add(cityCancel);actions.Children.Add(citySave);editor.Children.Add(actions);
        cityHeaderSlot.Content=editor;RefreshCitySaveCaption();
        SectionHeightChanged?.Invoke();
        if(IsLoaded&&IsVisible)
        {
            if(Window.GetWindow(this) is Capsule owner&&owner.IsVisible&&!owner.IsActive)
            {cityInputOwner=owner;Windowing.Host.Input(owner,true,this);}
            Dispatcher.BeginInvoke(()=>{if(CityEditing&&cityDraft!=null){cityDraft.Focus();cityDraft.SelectAll();}},DispatcherPriority.Input);
        }
    }

    void RefreshCitySaveCaption()
    {
        if(citySave==null||cityDraft==null)return;
        citySave.Content=CitySaving?Ui.Pick("Сохраняем…","Saving…"):string.IsNullOrWhiteSpace(cityDraft.Text)?
            Ui.Pick("Отключить прогноз","Disable forecast"):Ui.Pick("Сохранить","Save");
        AutomationProperties.SetName(citySave,citySave.Content.ToString());
    }

    internal async Task CommitInlineCityAsync()
    {
        if(!CityEditing||CitySaving||cityDraft==null||SaveCityRequested is not {} save)return;
        string original=expectedCityQuery,desired=cityDraft.Text.Trim();int generation=cityEditGeneration;
        if(string.Equals(original,desired,StringComparison.Ordinal)){EndInlineCity(true);return;}
        CitySaving=true;cityDraft.IsEnabled=citySave!.IsEnabled=cityCancel!.IsEnabled=false;
        cityEditStatus!.Text=Ui.Pick("Сохраняем город…","Saving city…");cityEditStatus.Foreground=Parallel.Muted;RefreshCitySaveCaption();
        SectionHeightChanged?.Invoke();
        try
        {
            // Expected query is the persisted input, not a resolved display
            // label. The shell saves durably before requesting fresh data.
            await save(original,desired);
            if(generation==cityEditGeneration&&CityEditing)
            {
                CitySaving=false;EndInlineCity(true);
            }
        }
        catch
        {
            if(generation==cityEditGeneration&&CityEditing)
            {
                CitySaving=false;cityDraft.IsEnabled=citySave.IsEnabled=cityCancel.IsEnabled=true;
                cityEditStatus.Text=Ui.Pick("Не удалось сохранить город. Повторите или отмените.","Could not save city. Retry or cancel.");
                cityEditStatus.Foreground=Parallel.Danger;RefreshCitySaveCaption();
                SectionHeightChanged?.Invoke();
            }
        }
        finally
        {
            if(generation==cityEditGeneration)CitySaving=false;
        }
    }

    void EndInlineCity(bool restoreFocus)
    {
        if(!CityEditing||CitySaving)return;
        CityEditing=false;cityEditGeneration++;if(currentHeroButton!=null)currentHeroButton.IsEnabled=true;SyncWeatherMotion();
        cityDraft=null;citySave=null;cityCancel=null;cityEditStatus=null;
        cityHeaderSlot.Content=ParallelCity(lastParallelForecast?.Place??lastCityQuery);
        FitParallelWeather(ActualWidth>0?ActualWidth:712);SectionHeightChanged?.Invoke();
        if(restoreFocus&&IsLoaded&&IsVisible)cityTitleButton?.Focus();
        if(cityInputOwner is {IsVisible:true,PageOpen:false} owner)Windowing.Host.Input(owner,false,this);
        cityInputOwner=null;
    }

    // Shell-first Escape and implicit navigation guard use the same local route.
    // Once an explicit durable save is in flight, Escape cannot pretend to
    // cancel an already admitted mutation.
    internal bool TryCloseParallelDetailOrEdit()
    {
        if(!parallel)return false;
        if(CityEditing){if(!CitySaving)EndInlineCity(true);return true;}
        if(DetailOpen){CloseWeatherDetail(true);return true;}
        return false;
    }

    // Transparent composition uses the exact approved hero geometry; only a
    // quiet pointer/keyboard affordance is added, never another card or arrow.
    static readonly ControlTemplate WeatherHeroTemplate=(ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
          <Border x:Name="Face" Background="Transparent" CornerRadius="6">
            <ContentPresenter HorizontalAlignment="Stretch" VerticalAlignment="Stretch"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsPressed" Value="True"><Setter TargetName="Face" Property="Opacity" Value="0.94"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    internal bool OpenWeatherDetail()
    {
        if(!parallel||DetailOpen||CityEditing||lastParallelForecast==null||weatherScroller==null)return false;
        DetailOpen=true;StopWeatherMotion();
        detailLayout=new StackPanel{Margin=new(0,4,0,4)};
        var header=new DockPanel{Height=26,Margin=new(0,0,0,8)};
        detailBack=new Button{Tag="weather-detail-back",Content="‹",Width=24,Height=24,Padding=new(0),FontSize=18,
            HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center,ToolTip=Ui.Pick("Назад к прогнозу на 4 дня","Back to 4-day forecast")};
        detailBack.SetResourceReference(StyleProperty,"SectionNav");AutomationProperties.SetName(detailBack,detailBack.ToolTip.ToString());
        detailBack.Click+=(_,_)=>CloseWeatherDetail(true);SetDock(detailBack,Dock.Left);header.Children.Add(detailBack);
        detailHeading=Parallel.Text("",15,Parallel.Ink,true);detailHeading.VerticalAlignment=VerticalAlignment.Center;detailHeading.Margin=new(5,0,0,0);
        header.Children.Add(detailHeading);detailLayout.Children.Add(header);
        detailContent=new StackPanel();detailLayout.Children.Add(detailContent);
        RenderWeatherDetail();
        weatherScroller.Content=detailLayout;weatherScroller.ScrollToTop();
        AmbientGeometryChanged?.Invoke();SectionHeightChanged?.Invoke();
        if(IsLoaded&&IsVisible)detailBack.Focus();
        return true;
    }

    void CloseWeatherDetail(bool restoreFocus,bool notify=true)
    {
        if(!DetailOpen||weatherScroller==null)return;
        DetailOpen=false;weatherScroller.Content=parallelLayout;weatherScroller.ScrollToTop();
        detailLayout=null;detailContent=null;detailHeading=null;detailBack=null;hourlyScroller=null;detailSummary=null;detailNowLine=null;detailMeasures=null;shownHours=[];
        FitParallelWeather(ActualWidth>0?ActualWidth:712);SyncWeatherMotion();
        if(notify){AmbientGeometryChanged?.Invoke();SectionHeightChanged?.Invoke();}
        if(restoreFocus&&IsLoaded&&IsVisible)currentHeroButton?.Focus();
    }

    void RenderWeatherDetail()
    {
        if(!DetailOpen||detailHeading==null||detailContent==null)return;
        var forecast=lastParallelForecast;
        var detail=forecast?.Detail;
        double previousOffset=hourlyScroller?.HorizontalOffset??0;
        bool hadHourlyFocus=hourlyScroller?.IsKeyboardFocusWithin==true;
        hourlyScroller=null;detailContent.Children.Clear();detailSummary=null;detailNowLine=null;detailMeasures=null;
        detailHeading.Text=Ui.Pick("Погода","Weather")+" · "+(forecast?.Place??lastCityQuery);
        detailHeading.ToolTip=detailHeading.Text;
        if(forecast==null)
        {
            var unavailable=Parallel.Text(lastWeatherFetching?Ui.Pick("Обновляем прогноз","Updating forecast"):Ui.Pick("Погода недоступна","Weather unavailable"),12,Parallel.Muted);
            unavailable.TextWrapping=TextWrapping.Wrap;detailContent.Children.Add(unavailable);return;
        }
        var culture=CultureInfo.GetCultureInfo(Ui.English?"en-US":"ru-RU");
        var today=forecast.Days.FirstOrDefault();
        var providerDate=detail?.ProviderDate??(today==null?(DateOnly?)null:DateOnly.FromDateTime(today.Date));
        // Current reading validity and fetch receipt are different. If the
        // provider has no usable timezone, say UTC rather than using PC time.
        string dateLabel=providerDate?.ToString("d MMMM",culture)??"";
        var currentAt=detail?.CurrentLocalTime??detail?.CurrentValidAtUtc?.ToUniversalTime();
        if(currentAt is {} time)
        {
            dateLabel+=(dateLabel.Length>0?" · ":"")+time.ToString("HH:mm",culture)+(detail?.CurrentLocalTime==null?" UTC":"");
        }
        if(lastWeatherStale)dateLabel=(dateLabel.Length>0?dateLabel+" · ":"")+Ui.Pick("Устарело","Stale");
        if(lastWeatherFetching)dateLabel=(dateLabel.Length>0?dateLabel+" · ":"")+Ui.Pick("Обновляем…","Updating…");
        if(dateLabel.Length>0)
        {
            var stamp=Parallel.Text(dateLabel,10.5,lastWeatherStale?Parallel.Warning:Parallel.Muted);
            stamp.TextWrapping=TextWrapping.Wrap;stamp.Margin=new(0,0,0,7);detailContent.Children.Add(stamp);
        }
        var nowLine=new DockPanel{Margin=new(0,0,0,7)};
        var temp=Parallel.Text(double.IsFinite(forecast.Temperature)?$"{forecast.Temperature:0}°C":"—",28,Parallel.Ink,true);
        temp.VerticalAlignment=VerticalAlignment.Center;temp.Margin=new(0,0,12,0);SetDock(temp,Dock.Left);nowLine.Children.Add(temp);
        var conditionStack=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        var conditionLine=new DockPanel();
        if(KnownWeather(forecast.Code)){var icon=ParallelIllustration(forecast.Code,20,20,false);icon.Margin=new(0,0,6,0);SetDock(icon,Dock.Left);conditionLine.Children.Add(icon);}
        var condition=Parallel.Text(KnownWeather(forecast.Code)?Condition(forecast.Code):Ui.Pick("Нет данных","Unknown conditions"),12,Parallel.Ink);
        condition.TextWrapping=TextWrapping.Wrap;condition.TextTrimming=TextTrimming.None;conditionLine.Children.Add(condition);conditionStack.Children.Add(conditionLine);
        bool hasRange=today!=null&&double.IsFinite(today.Low)&&double.IsFinite(today.High)&&today.Low<=today.High&&
            (providerDate==null||DateOnly.FromDateTime(today.Date)==providerDate);
        if(hasRange)
        {
            var range=Parallel.Text(Ui.Pick("Мин / макс ","Low / high ")+$"{today!.Low:0} / {today.High:0}°C",11,Parallel.Muted);
            range.Margin=new(0,3,0,0);range.TextWrapping=TextWrapping.Wrap;conditionStack.Children.Add(range);
        }
        nowLine.Children.Add(conditionStack);detailNowLine=nowLine;
        var measures=new WrapPanel{Margin=new(0,0,0,9)};
        measures.Children.Add(ParallelMetric("WeatherDetailHumidity",Ui.Pick("Влажность","Humidity"),forecast.Humidity is >=0 and <=100?$"{forecast.Humidity}%":"—"));
        measures.Children.Add(ParallelMetric("WeatherDetailWind",Ui.Pick("Ветер","Wind"),double.IsFinite(forecast.Wind)&&forecast.Wind>=0?
            (forecast.Wind/3.6).ToString("0.#",culture)+Ui.Pick(" м/с"," m/s"):"—"));
        if(lastForecastUpdated!=default)
        {
            var receipt=ParallelMetric("WeatherDetailReceipt",Ui.Pick("Получено (ПК)","Received (PC)"),lastForecastUpdated.ToString("HH:mm",culture));
            measures.Children.Add(receipt);
        }
        detailMeasures=measures;detailSummary=new Grid{Margin=new(0,0,0,8)};
        detailSummary.Children.Add(nowLine);detailSummary.Children.Add(measures);
        detailContent.Children.Add(detailSummary);FitDetailSummary(ActualWidth>0?ActualWidth:712);
        detailContent.Children.Add(new Border{Height=1,Background=Parallel.Hairline,Margin=new(0,0,0,8)});

        var head=new DockPanel{Height=24,Margin=new(0,0,0,4)};
        var hours=detail?.Next24Hours(DetailClock())??Array.Empty<ForecastHour>();
        var caption=Parallel.Text(Ui.Pick("Следующие 24 ч","Next 24 hours"),14,Parallel.Ink,true);caption.VerticalAlignment=VerticalAlignment.Center;
        if(hours.Count==0)
        {
            shownHours=[];head.Children.Add(caption);detailContent.Children.Add(head);
            var absent=Parallel.Text(Ui.Pick("Почасовой прогноз недоступен","Hourly forecast unavailable"),11.5,Parallel.Muted);
            absent.TextWrapping=TextWrapping.Wrap;detailContent.Children.Add(absent);
        }
        else
        {
            var next=new Button{Tag="weather-hour-next",Content="›",Width=24,Height=24,FontSize=17,Padding=new(0),ToolTip=Ui.Pick("Следующие часы","Next hours")};
            var previous=new Button{Tag="weather-hour-previous",Content="‹",Width=24,Height=24,FontSize=17,Padding=new(0),ToolTip=Ui.Pick("Предыдущие часы","Previous hours")};
            foreach(var b in new[]{next,previous}){b.SetResourceReference(StyleProperty,"SectionNav");AutomationProperties.SetName(b,b.ToolTip.ToString());SetDock(b,Dock.Right);head.Children.Add(b);}
            head.Children.Add(caption);detailContent.Children.Add(head);
            bool useUtc=hours.Any(h=>h.LocalTime==null);
            var countLabel=Parallel.Text((culture.Name.StartsWith("ru")?$"Доступно: {hours.Count}":$"Available: {hours.Count}")+
                (useUtc?Ui.Pick(" · UTC, часовой пояс не подтверждён"," · UTC, city timezone unavailable"):Ui.Pick(" · местное время"," · local city time")),10.5,Parallel.Muted);
            countLabel.TextWrapping=TextWrapping.Wrap;countLabel.TextTrimming=TextTrimming.None;countLabel.Margin=new(0,0,0,6);detailContent.Children.Add(countLabel);
            var newInstants=hours.Select(h=>h.ValidAtUtc).ToArray();
            if(previousOffset>0&&shownHours.Length>0&&shownHoursUtc==useUtc)
            {
                int oldIndex=Math.Clamp((int)(previousOffset/84),0,shownHours.Length-1);
                int newIndex=Array.IndexOf(newInstants,shownHours[oldIndex]);
                previousOffset=newIndex<0?0:newIndex*84+previousOffset%84;
            }
            else previousOffset=0;
            shownHours=newInstants;shownHoursUtc=useUtc;
            var rail=new StackPanel{Orientation=Orientation.Horizontal};
            var duplicateLocal=hours.Where(h=>h.LocalTime!=null).GroupBy(h=>h.LocalTime!.Value.DateTime)
                .Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
            DateOnly? precedingDay=null;
            foreach(var sample in hours)
            {
                var display=useUtc?sample.ValidAtUtc.ToUniversalTime():sample.LocalTime!.Value;
                var day=DateOnly.FromDateTime(display.DateTime);
                var cell=new StackPanel{Tag="weather-hour",Width=78,Margin=new(0,0,6,0)};
                var date=Parallel.Text(day!=precedingDay?day.ToString("d MMM",culture):"",10,Parallel.Muted);
                date.Height=14;date.TextAlignment=TextAlignment.Center;cell.Children.Add(date);
                precedingDay=day;
                bool repeated=!useUtc&&duplicateLocal.Contains(display.DateTime);
                var hour=Parallel.Text(display.ToString("HH:mm",culture)+(repeated?" "+display.ToString("zzz",culture):""),11.5,Parallel.Ink,true);
                hour.TextAlignment=TextAlignment.Center;cell.Children.Add(hour);
                if(sample.Code is int code&&KnownWeather(code))
                {
                    var weatherIcon=ParallelIllustration(code,23,23,false);weatherIcon.Margin=new(0,5,0,3);cell.Children.Add(weatherIcon);
                }
                else
                {
                    var iconUnknown=Parallel.Text("—",15,Parallel.Muted);iconUnknown.TextAlignment=TextAlignment.Center;iconUnknown.Height=23;iconUnknown.Margin=new(0,5,0,3);cell.Children.Add(iconUnknown);
                }
                string degrees=sample.Temperature is double t&&double.IsFinite(t)?$"{t:0}°":"—";
                var degree=Parallel.Text(degrees,17,Parallel.Ink,true);degree.TextAlignment=TextAlignment.Center;cell.Children.Add(degree);
                string precipitation=sample.PrecipitationProbability is >=0 and <=100?$"{sample.PrecipitationProbability}%":"—";
                var precip=Parallel.Text(Ui.Pick("Ос. ","Precip. ")+precipitation,10,Parallel.Muted);precip.TextAlignment=TextAlignment.Center;precip.Margin=new(0,3,0,2);cell.Children.Add(precip);
                string full=display.ToString("f",culture)+" "+display.ToString("zzz",culture)+(useUtc?" UTC":"")+
                    " · "+(sample.Code is int known&&KnownWeather(known)?Condition(known):Ui.Pick("Нет данных","Unknown conditions"))+
                    " · "+degrees+" · "+Ui.Pick("Вероятность осадков ","Precipitation probability ")+precipitation+
                    " · "+Ui.Pick("Влажность ","Humidity ")+(sample.Humidity is >=0 and <=100?$"{sample.Humidity}%":"—")+
                    " · "+Ui.Pick("Ветер ","Wind ")+(sample.WindKmh is double wind&&double.IsFinite(wind)&&wind>=0?
                        (wind/3.6).ToString("0.#",culture)+Ui.Pick(" м/с"," m/s"):"—");
                cell.ToolTip=full;AutomationProperties.SetName(cell,full);rail.Children.Add(cell);
            }
            hourlyScroller=new WeatherHourlyRail{Content=rail,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,Focusable=true};
            hourlyScroller.SetResourceReference(StyleProperty,"OledScroll");
            AutomationProperties.SetName(hourlyScroller,Ui.Pick("Почасовой прогноз, прокрутка по горизонтали","Hourly forecast, horizontal scrolling"));
            var scroller=hourlyScroller;
            void UpdateScroll(){previous.IsEnabled=scroller.HorizontalOffset>.5;next.IsEnabled=scroller.HorizontalOffset<scroller.ScrollableWidth-.5;}
            previous.Click+=(_,_)=>scroller.ScrollToHorizontalOffset(Math.Max(0,scroller.HorizontalOffset-Math.Max(84,scroller.ViewportWidth-84)));
            next.Click+=(_,_)=>scroller.ScrollToHorizontalOffset(Math.Min(scroller.ScrollableWidth,scroller.HorizontalOffset+Math.Max(84,scroller.ViewportWidth-84)));
            scroller.ScrollChanged+=(_,_)=>UpdateScroll();UpdateScroll();detailContent.Children.Add(scroller);
            if(previousOffset>0)scroller.ScrollToHorizontalOffset(previousOffset);
            if(hadHourlyFocus&&IsLoaded&&IsVisible)scroller.Focus();
        }
        var sourceLine=Parallel.Text("Open-Meteo · GeoNames",10,Parallel.Subtle);sourceLine.Margin=new(0,7,0,0);detailContent.Children.Add(sourceLine);
    }

    void FitDetailSummary(double width)
    {
        if(detailSummary==null||detailNowLine==null||detailMeasures==null)return;
        bool wide=width>=500;
        bool alreadyWide=detailSummary.ColumnDefinitions.Count==2;
        if(detailSummary.RowDefinitions.Count>0&&wide==alreadyWide)return;
        detailSummary.RowDefinitions.Clear();detailSummary.ColumnDefinitions.Clear();
        detailSummary.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        if(wide)
        {
            detailSummary.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            detailSummary.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            Grid.SetRow(detailNowLine,0);Grid.SetColumn(detailNowLine,0);
            Grid.SetRow(detailMeasures,0);Grid.SetColumn(detailMeasures,1);
            detailNowLine.Margin=new(0);detailMeasures.Margin=new(0);detailMeasures.HorizontalAlignment=HorizontalAlignment.Right;
            detailMeasures.VerticalAlignment=VerticalAlignment.Center;
        }
        else
        {
            detailSummary.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            Grid.SetRow(detailNowLine,0);Grid.SetColumn(detailNowLine,0);
            Grid.SetRow(detailMeasures,1);Grid.SetColumn(detailMeasures,0);
            detailNowLine.Margin=new(0,0,0,7);detailMeasures.Margin=new(0);
            detailMeasures.HorizontalAlignment=HorizontalAlignment.Left;detailMeasures.VerticalAlignment=VerticalAlignment.Center;
        }
    }

    static FrameworkElement ParallelMetric(string name,string label,string value)
    {
        var metric=new StackPanel{Name=name,MinWidth=74,Margin=new(0,0,10,0)};
        metric.Children.Add(Parallel.Text(label,10.5,Parallel.Muted));
        var reading=Parallel.Text(value,12,Parallel.Ink,true);reading.Margin=new(0,2,0,0);metric.Children.Add(reading);
        AutomationProperties.SetName(metric,label+" · "+value);return metric;
    }

    void ForecastHeading()
    {
        var header=new DockPanel{Height=26,Margin=new(0,0,0,4)};
        var units=Parallel.Text("°C",10,Parallel.Muted);units.VerticalAlignment=VerticalAlignment.Center;
        DockPanel.SetDock(units,Dock.Right);header.Children.Add(units);
        var title=Parallel.Text(Ui.Pick("Прогноз на 4 дня","4-day forecast"),15,Parallel.Ink);title.VerticalAlignment=VerticalAlignment.Center;header.Children.Add(title);
        forecastWeather.Children.Add(header);
    }

    void ForecastRows(Forecast weather)
    {
        // Retain the established next-four-day forecast rather than silently
        // dropping the last day to repeat today's mini-range in the right pane.
        var days=weather.Days.Skip(1).Take(4).ToArray();
        var finite=days.Where(d=>double.IsFinite(d.Low)&&double.IsFinite(d.High)&&d.Low<=d.High).ToArray();
        double min=finite.Length>0?finite.Min(d=>d.Low):0,max=finite.Length>0?finite.Max(d=>d.High):0;
        var culture=CultureInfo.GetCultureInfo(Ui.English?"en-US":"ru-RU");
        foreach(var day in days)
        {
            var row=new Grid{Height=36,Tag="weather-forecast-day"};
            foreach(double fixedWidth in new[]{58d,24d,34d,0d,32d})
                row.ColumnDefinitions.Add(new ColumnDefinition{Width=fixedWidth==0?new GridLength(1,GridUnitType.Star):new GridLength(fixedWidth)});
            var date=Parallel.Text(day.Date.Date==DateTime.Today?Ui.Pick("Сегодня","Today"):day.Date.ToString("ddd d",culture),11,Parallel.Ink,true);
            date.ToolTip=day.Date.ToString("D",culture);
            date.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(date);
            if(KnownWeather(day.Code)){var icon=ParallelIllustration(day.Code,20,20,false);Grid.SetColumn(icon,1);row.Children.Add(icon);}
            bool valid=double.IsFinite(day.Low)&&double.IsFinite(day.High)&&day.Low<=day.High;
            var low=Parallel.Text(valid?$"{day.Low:0}°":"—",11,Parallel.Muted);low.VerticalAlignment=VerticalAlignment.Center;
            Grid.SetColumn(low,2);row.Children.Add(low);
            if(valid)
            {
                var rail=ParallelRange(day.Low,day.High,min,max);
                Grid.SetColumn(rail,3);row.Children.Add(rail);
            }
            var high=Parallel.Text(valid?$"{day.High:0}°":"—",11,Parallel.Ink,true);
            high.HorizontalAlignment=HorizontalAlignment.Right;high.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(high,4);row.Children.Add(high);
            AutomationProperties.SetName(row,date.ToolTip+" · "+(KnownWeather(day.Code)?Condition(day.Code):Ui.Pick("Нет данных","Unknown conditions"))+" · "+low.Text+" / "+high.Text);
            forecastWeather.Children.Add(row);
        }
        if(days.Length==0)forecastWeather.Children.Add(Parallel.Text(Ui.Pick("Прогноз недоступен","Forecast not available"),12,Parallel.Muted));
    }

    static FrameworkElement ParallelRange(double low,double high,double minimum,double maximum)
    {
        double span=maximum-minimum;
        double start=span>0?Math.Clamp((low-minimum)/span,0,1):.5;
        double stop=span>0?Math.Clamp((high-minimum)/span,0,1):.5;
        var lane=new Grid{Height=4,Margin=new(2,0,8,0),VerticalAlignment=VerticalAlignment.Center,
            Tag="weather-range",ClipToBounds=true,IsHitTestVisible=false};
        lane.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(start,GridUnitType.Star)});
        lane.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(Math.Max(.000001,stop-start),GridUnitType.Star),MinWidth=2});
        lane.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1-stop,GridUnitType.Star)});
        var track=new Border{Background=Parallel.Track,CornerRadius=new(2)};
        Grid.SetColumnSpan(track,3);lane.Children.Add(track);
        var fill=new LinearGradientBrush(Color.FromRgb(156,185,255),Color.FromRgb(212,213,223),0);fill.Freeze();
        var range=new Border{Background=fill,CornerRadius=new(2)};
        Grid.SetColumn(range,1);lane.Children.Add(range);return lane;
    }

    // Only the hourly rail translates wheel movement; at either boundary leave
    // the event unhandled so a containing vertical scroller can still move.
    internal sealed class WeatherHourlyRail:ScrollViewer
    {
        double? wheelTarget;
        internal bool TryScrollWheel(int delta)
        {
            if(delta==0||ScrollableWidth<=.5)return false;
            double from=Math.Clamp(wheelTarget??HorizontalOffset,0,ScrollableWidth);
            double to=Math.Clamp(from-delta*84d/120,0,ScrollableWidth);
            if(Math.Abs(to-from)<.5)return false;
            wheelTarget=to;ScrollToHorizontalOffset(to);return true;
        }
        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {if(!e.Handled&&TryScrollWheel(e.Delta))e.Handled=true;}
        protected override void OnScrollChanged(ScrollChangedEventArgs e)
        {if(e.HorizontalChange!=0||e.ExtentWidthChange!=0||e.ViewportWidthChange!=0)wheelTarget=null;base.OnScrollChanged(e);}
    }

    void StopWeatherMotion()
    {
        if(weatherMotion!=null)
        {
            weatherMotion.BeginAnimation(TranslateTransform.XProperty,null);weatherMotion.X=0;
            weatherMotion.BeginAnimation(TranslateTransform.YProperty,null);weatherMotion.Y=0;
        }
        if(weatherArtwork!=null){weatherArtwork.BeginAnimation(OpacityProperty,null);weatherArtwork.Opacity=.72;}
    }
    void SyncWeatherMotion()
    {
        StopWeatherMotion();
        if(IsLoaded&&IsVisible&&currentHeroButton?.IsMouseOver==true)
            PresentWeatherHover(true,SystemParameters.ClientAreaAnimation);
    }
    // Animate only the existing frozen illustration, not its hitbox or layout.
    // Reduced motion gets the same static hover feedback without a clock.
    internal void PresentWeatherHover(bool hovered,bool animationsEnabled)
    {
        if(!HasFreshAmbient||CityEditing||weatherMotion==null||weatherArtwork==null){StopWeatherMotion();return;}
        void Move(Animatable target,DependencyProperty property,double value)
        {
            double from=(double)target.GetValue(property);
            target.BeginAnimation(property,null);target.SetCurrentValue(property,value);
            if(animationsEnabled&&Math.Abs(from-value)>.001)
                target.BeginAnimation(property,Transition(from,value));
        }
        DoubleAnimation Transition(double from,double to)=>new(from,to,TimeSpan.FromMilliseconds(180))
        {FillBehavior=FillBehavior.Stop,EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}};
        Move(weatherMotion,TranslateTransform.XProperty,hovered?-2:0);
        Move(weatherMotion,TranslateTransform.YProperty,hovered?-1:0);
        double opacity=weatherArtwork.Opacity,targetOpacity=hovered?.90:.72;
        weatherArtwork.BeginAnimation(OpacityProperty,null);weatherArtwork.Opacity=targetOpacity;
        if(animationsEnabled&&Math.Abs(opacity-targetOpacity)>.001)
            weatherArtwork.BeginAnimation(OpacityProperty,Transition(opacity,targetOpacity));
    }

    // All geometry is original local vector artwork from simple ellipses and
    // curves. No external images, nested colored rectangle or source font.
    static Image ParallelIllustration(int code,double width,double height,bool hero)
    {
        var group=new DrawingGroup();
        using(var dc=group.Open())
        {
            dc.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,120,90));
            Brush cloudBack=hero?Oled.BrushFrom("#263746"):Parallel.Muted;
            Brush cloudFront=hero?Oled.BrushFrom("#40556A"):Parallel.Ink;
            Brush sunlight=hero?Oled.BrushFrom("#796643"):Parallel.Warning;
            Brush rain=hero?Oled.BrushFrom("#5486A8"):Oled.BrushFrom("#9CB9FF");
            bool sun=code is 0 or 1 or 2;
            if(sun)
            {
                double x=code==0?60:76,y=code==0?43:27,r=code==0?25:22;
                dc.DrawEllipse(sunlight,null,new Point(x,y),r,r);
                var ray=new Pen(sunlight,hero?1.5:5){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
                for(int i=0;i<8;i++){double a=Math.PI*i/4;dc.DrawLine(ray,new Point(x+(r+4)*Math.Cos(a),y+(r+4)*Math.Sin(a)),new Point(x+(r+11)*Math.Cos(a),y+(r+11)*Math.Sin(a)));}
            }
            if(code!=0)
            {
                dc.DrawGeometry(cloudBack,null,Geometry.Parse("M20 60 C8 60 8 44 20 38 C24 23 43 24 52 35 C63 18 86 23 91 40 C110 37 118 63 102 66 Z"));
                dc.DrawGeometry(cloudFront,null,Geometry.Parse("M24 72 C8 72 8 55 21 51 C24 38 38 37 47 48 C57 34 78 39 85 51 C106 46 114 72 98 72 Z"));
                var pen=new Pen(rain,hero?2:5){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
                if(code is 45 or 48)
                    for(int i=0;i<3;i++)dc.DrawLine(pen,new Point(28+i*8,75+i*5),new Point(94-i*8,75+i*5));
                else if(code is 71 or 73 or 75 or 77 or 85 or 86)
                    for(int i=0;i<4;i++)dc.DrawEllipse(hero?Oled.BrushFrom("#A6BACD"):Parallel.Ink,null,new Point(33+i*18,78+i%2*6),hero?2:4,hero?2:4);
                else if(code is 95 or 96 or 99)
                    dc.DrawGeometry(sunlight,null,Geometry.Parse("M64 60 L50 75 H61 L54 89 L78 70 H67 Z"));
                else if(code>=51)
                    for(int i=0;i<4;i++)dc.DrawLine(pen,new Point(35+i*17,75),new Point(30+i*17,85));
            }
        }
        group.Freeze();var picture=new DrawingImage(group);picture.Freeze();
        return new Image{Source=picture,Width=width,Height=height,Stretch=Stretch.Uniform,
            VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center,
            ToolTip=Condition(code),IsHitTestVisible=false};
    }
}

