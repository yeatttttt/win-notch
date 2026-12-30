using System.Globalization;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace WinNotch.Widgets;

// A session is sampled only after the Color picker tool is explicitly opened
// or Pick again is pressed. Tests inject a synthetic session (no global hooks).
internal interface IColorPickerSession : IDisposable
{
    event Action<BitmapSource,string>? Preview;
    event Action<string>? Picked;
    event Action? Cancelled;
    Func<Point,bool>? Inside{set;}
    bool Start();
    void Stop();
}

internal sealed class NativeColorPickerSession : IColorPickerSession
{
    readonly Windowing.ColorPicker picker=new();
    public event Action<BitmapSource,string>? Preview { add=>picker.Preview+=value; remove=>picker.Preview-=value; }
    public event Action<string>? Picked { add=>picker.Picked+=value; remove=>picker.Picked-=value; }
    public event Action? Cancelled { add=>picker.Cancelled+=value; remove=>picker.Cancelled-=value; }
    public Func<Point,bool>? Inside{set=>picker.Inside=value;}
    public bool Start()=>picker.Start();
    public void Stop()=>picker.Dispose();
    public void Dispose()=>picker.Dispose();
}

internal sealed class PickerPreview : Grid, IDisposable
{
    internal enum Stage { Idle, Picking, Selected, Cancelled, Unavailable }
    readonly Windowing.ColorPicker? legacyPicker;
    readonly IColorPickerSession? session;
    readonly Func<string,Task>? copyHex;
    readonly StackPanel samplePane=new(), info=new();
    readonly Border divider=new(){Background=Parallel.Hairline,IsHitTestVisible=false};
    readonly Grid zoom=new(){HorizontalAlignment=HorizontalAlignment.Center,Width=136,Height=136};
    readonly Image pixels=new(){Stretch=Stretch.Fill,Visibility=Visibility.Collapsed};
    readonly Border blackRing=new(){BorderBrush=Brushes.Black,BorderThickness=new(2),Visibility=Visibility.Collapsed};
    readonly Border whiteRing=new(){BorderBrush=Brushes.White,BorderThickness=new(1),Visibility=Visibility.Collapsed};
    readonly TextBlock placeholder=Parallel.Text("—",24,Parallel.Muted);
    readonly TextBlock sampleHint=Parallel.Text("",10.5,Parallel.Muted), title=Parallel.Text("",14);
    readonly Border swatch=new(){Background=Parallel.Fill,Height=28,CornerRadius=new(5)};
    readonly TextBlock hex=Parallel.Text("HEX  —",12,Parallel.Ink,true), rgb=Parallel.Text("RGB  —",11);
    readonly Button primary=new(){MinHeight=27,FontFamily=Parallel.Font,FontSize=11,FontWeight=FontWeights.SemiBold};
    readonly Button again=new(){MinHeight=25,FontFamily=Parallel.Font,FontSize=11,Visibility=Visibility.Collapsed};
    readonly TextBlock status=Parallel.Text("",10.5,Parallel.Muted);
    bool began,disposed,arranged,narrow,stacked,copying;
    int revision;
    string? previewHex,selectedHex;
    internal Stage State{get;private set;}
    internal event Action<string>? Finished;
    internal TextBlock Hex=>hex;
    internal TextBlock Rgb=>rgb;
    internal TextBlock Status=>status;
    internal Image Preview=>pixels;
    internal Button PrimaryButton=>primary;
    internal Button AgainButton=>again;
    internal string? SelectedHex=>selectedHex;

    internal PickerPreview(bool parallel=false,IColorPickerSession? session=null,Func<string,Task>? copyHex=null,bool autoBegin=true)
    {
        if(!parallel)
        {
            legacyPicker=new Windowing.ColorPicker();
            BuildLegacy(legacyPicker);
            return;
        }
        this.session=session??new NativeColorPickerSession();
        this.copyHex=copyHex??(async value=>{await ClipBoardPage.OnSta(()=>{Clipboard.SetText(value);return true;});});
        BuildParallel(this.session,autoBegin);
    }

    bool IsInside(Point point)=>Window.GetWindow(this) is Capsule { IsVisible:true } w&&w.Body.Clip?.FillContains(w.Body.PointFromScreen(point))==true;

    void BuildParallel(IColorPickerSession picker,bool autoBegin)
    {
        Parallel.ApplyHeader(Resources);Margin=new(0,0,0,4);Focusable=true;
        var sampleTitle=Parallel.Text(Ui.Pick("Предпросмотр","Preview"),14);sampleTitle.Margin=new(0,0,0,5);samplePane.Children.Add(sampleTitle);
        sampleHint.TextWrapping=TextWrapping.Wrap;sampleHint.Margin=new(0,0,0,7);samplePane.Children.Add(sampleHint);
        placeholder.HorizontalAlignment=HorizontalAlignment.Center;placeholder.VerticalAlignment=VerticalAlignment.Center;
        RenderOptions.SetBitmapScalingMode(pixels,BitmapScalingMode.NearestNeighbor);zoom.Background=Parallel.Fill;
        zoom.Children.Add(placeholder);zoom.Children.Add(pixels);zoom.Children.Add(blackRing);zoom.Children.Add(whiteRing);
        samplePane.Children.Add(new Border{Child=zoom,CornerRadius=new(5),ClipToBounds=true,HorizontalAlignment=HorizontalAlignment.Left});

        title.Margin=new(0,0,0,6);title.TextWrapping=TextWrapping.Wrap;info.Children.Add(title);
        swatch.Margin=new(0,0,0,7);info.Children.Add(swatch);
        info.Children.Add(new Border{Background=Parallel.Fill,BorderBrush=Parallel.Hairline,BorderThickness=new(1),CornerRadius=new(5),Padding=new(8,5,8,5),Child=hex,Margin=new(0,0,0,5)});
        info.Children.Add(new Border{Background=Parallel.Fill,BorderBrush=Parallel.Hairline,BorderThickness=new(1),CornerRadius=new(5),Padding=new(8,5,8,5),Child=rgb});
        status.TextWrapping=TextWrapping.Wrap;status.TextTrimming=TextTrimming.CharacterEllipsis;status.Height=27;status.Margin=new(0,5,0,0);info.Children.Add(status);
        primary.Margin=new(0,9,0,0);again.Margin=new(0,5,0,0);info.Children.Add(primary);info.Children.Add(again);
        Children.Add(samplePane);Children.Add(divider);Children.Add(info);
        primary.Click+=async(_,_)=>{if(State==Stage.Picking)CancelSelection();else if(State==Stage.Selected)await CopySelectedAsync();else BeginSelection();};
        again.Click+=(_,_)=>BeginSelection();
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape&&State==Stage.Picking){e.Handled=true;CancelSelection();}};
        picker.Inside=IsInside;
        picker.Preview+=ApplyPreview;picker.Picked+=ApplyPicked;picker.Cancelled+=ApplyCancelled;
        Loaded+=(_,_)=>{if(autoBegin&&!began){began=true;BeginSelection();}};
        IsVisibleChanged+=(_,e)=>{if(e.NewValue is false)StopIfPicking();};
        Unloaded+=(_,_)=>StopIfPicking();
        SizeChanged+=(_,e)=>{if(e.WidthChanged)Fit(e.NewSize.Width);};
        Fit(412);SetStage(Stage.Idle);
    }

    void Fit(double width)
    {
        bool compact=width<345,stack=width<270;
        if(arranged&&compact==narrow&&stack==stacked)return;
        arranged=true;narrow=compact;stacked=stack;
        zoom.Width=zoom.Height=compact?99:136;
        blackRing.Width=blackRing.Height=zoom.Width/13+2;whiteRing.Width=whiteRing.Height=zoom.Width/13;
        RowDefinitions.Clear();ColumnDefinitions.Clear();
        if(stack)
        {
            ColumnDefinitions.Add(new ColumnDefinition());
            RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            RowDefinitions.Add(new RowDefinition{Height=new GridLength(1)});
            RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            Grid.SetRow(samplePane,0);Grid.SetRow(divider,1);Grid.SetRow(info,2);
            Grid.SetColumn(samplePane,0);Grid.SetColumn(divider,0);Grid.SetColumn(info,0);
            samplePane.Margin=new(0,0,0,8);info.Margin=new(0,7,0,0);
        }
        else
        {
            RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(compact?.9:1.05,GridUnitType.Star)});
            ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1)});
            ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            Grid.SetRow(samplePane,0);Grid.SetRow(divider,0);Grid.SetRow(info,0);
            Grid.SetColumn(samplePane,0);Grid.SetColumn(divider,1);Grid.SetColumn(info,2);
            samplePane.Margin=new(0,0,compact?9:13,0);info.Margin=new(compact?9:13,0,0,0);
        }
    }

    static bool TryColor(string value,out Color color)
    {
        color=Colors.Transparent;
        if(value.Length!=7||value[0]!='#'||!uint.TryParse(value.AsSpan(1),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out uint digits))return false;
        color=Color.FromRgb((byte)(digits>>16),(byte)(digits>>8),(byte)digits);return true;
    }

    void SetColor(string value,Color color)
    {
        if(swatch.Background is SolidColorBrush brush&&brush.Color==color&&hex.Text==value)return;
        var next=new SolidColorBrush(color);next.Freeze();swatch.Background=next;
        hex.Text=value.ToUpperInvariant();rgb.Text=$"RGB  {color.R} {color.G} {color.B}";
    }
    void ClearPreview()
    {
        previewHex=null;selectedHex=null;pixels.Source=null;
        pixels.Visibility=blackRing.Visibility=whiteRing.Visibility=Visibility.Collapsed;placeholder.Visibility=Visibility.Visible;
        swatch.Background=Parallel.Fill;hex.Text="HEX  —";rgb.Text="RGB  —";
    }
    void Report(string message,bool error=false)
    {
        status.Text=message;status.Foreground=error?Parallel.Danger:Parallel.Muted;
        status.ToolTip=string.IsNullOrEmpty(message)?null:message;status.Visibility=string.IsNullOrEmpty(message)?Visibility.Hidden:Visibility.Visible;
    }

    void SetStage(Stage stage)
    {
        State=stage;
        title.Text=stage switch
        {
            Stage.Picking=>Ui.Pick("Цвет под курсором","Color under pointer"),
            Stage.Selected=>Ui.Pick("Выбранный цвет","Selected color"),
            Stage.Cancelled=>Ui.Pick("Выбор отменён","Selection canceled"),
            Stage.Unavailable=>Ui.Pick("Пипетка недоступна","Color picker unavailable"),
            _=>Ui.Pick("Выберите цвет","Choose a color")
        };
        sampleHint.Text=stage switch
        {
            Stage.Picking=>Ui.Pick("Нажмите за пределами капсулы · Esc — отмена","Click outside the capsule · Esc cancels"),
            Stage.Selected when pixels.Source!=null=>Ui.Pick("Последний предпросмотр перед выбором","Last preview before selection"),
            Stage.Selected=>Ui.Pick("Цвет выбран; просмотр изменился","Color selected; preview changed"),
            Stage.Cancelled when pixels.Source!=null=>Ui.Pick("Последний предпросмотр · не выбран","Last preview · not selected"),
            _=>Ui.Pick("При выборе показывается область под курсором","A small area under the pointer appears while picking")
        };
        primary.Content=stage==Stage.Picking?Ui.Pick("Отмена","Cancel"):
            stage==Stage.Selected?Ui.Pick("Копировать HEX","Copy HEX"):Ui.Pick("Выбрать цвет","Pick color");
        AutomationProperties.SetName(primary,primary.Content.ToString());
        // Choose/Retry and Copy are the single primary action. Cancel during
        // actual sampling stays neutral; no automatic capture is introduced.
        bool mainAction=stage!=Stage.Picking;
        primary.Background=mainAction?Parallel.Ink:Parallel.Fill;primary.Foreground=mainAction?Brushes.Black:Parallel.Ink;
        primary.BorderBrush=mainAction?Brushes.Transparent:Parallel.Hairline;
        primary.IsEnabled=!copying&&!disposed;
        again.Content=Ui.Pick("Выбрать другой","Pick again");AutomationProperties.SetName(again,again.Content.ToString());
        again.Visibility=stage==Stage.Selected?Visibility.Visible:Visibility.Collapsed;again.IsEnabled=!copying&&!disposed;
        Cursor=stage==Stage.Picking?Cursors.Cross:Cursors.Arrow;
    }

    internal void BeginSelection()
    {
        if(session==null||disposed||copying)return;
        revision++;ClearPreview();Report("");SetStage(Stage.Picking);
        bool started;
        try{started=session.Start();}catch(Exception ex){Trace.TraceWarning(ex.GetType().Name);started=false;}
        if(!started){SetStage(Stage.Unavailable);Report(Ui.Pick("Не удалось начать выбор. Попробуйте снова.","Could not start picking. Try again."),true);}
    }

    void ApplyPreview(BitmapSource bitmap,string value)
    {
        if(disposed||State!=Stage.Picking||!TryColor(value,out Color color))return;
        // The transparency-free native 13×13 sample is displayed exactly, not
        // sampled again by this presentation.
        if(!ReferenceEquals(pixels.Source,bitmap))pixels.Source=bitmap;
        var next=value.ToUpperInvariant();
        if(pixels.Visibility!=Visibility.Visible){pixels.Visibility=blackRing.Visibility=whiteRing.Visibility=Visibility.Visible;placeholder.Visibility=Visibility.Collapsed;}
        if(previewHex!=next){previewHex=next;SetColor(next,color);}
    }

    void ApplyPicked(string value)
    {
        if(disposed||State!=Stage.Picking||!TryColor(value,out Color color))return;
        selectedHex=value.ToUpperInvariant();
        // Native Picked supplies the exact final HEX but not a final bitmap.
        // Never depict an earlier sample as the final point when colors differ.
        if(previewHex!=selectedHex)
        {
            pixels.Source=null;pixels.Visibility=blackRing.Visibility=whiteRing.Visibility=Visibility.Collapsed;placeholder.Visibility=Visibility.Visible;
        }
        SetColor(selectedHex,color);Report("");SetStage(Stage.Selected);
    }

    void ApplyCancelled()
    {
        if(disposed||State!=Stage.Picking)return;
        revision++;selectedHex=null;Report("");SetStage(Stage.Cancelled);
    }
    internal void CancelSelection()
    {
        if(session==null||State!=Stage.Picking)return;
        session.Stop();ApplyCancelled();
    }
    void StopIfPicking()
    {
        if(State==Stage.Picking)CancelSelection();
        else revision++;
    }
    internal async Task CopySelectedAsync()
    {
        if(copyHex==null||State!=Stage.Selected||copying||disposed||selectedHex is not {} value||Parent==null||IsLoaded&&!IsVisible)return;
        int token=++revision;copying=true;SetStage(State);Report("");
        try
        {
            await copyHex(value);
            if(disposed||token!=revision)return;
            Report(Ui.Pick("HEX скопирован","HEX copied"));Finished?.Invoke(value);
        }
        catch(Exception ex)
        {
            if(!disposed&&token==revision)Report(Ui.Pick("Не удалось скопировать HEX.","Could not copy HEX."),true);
            Trace.TraceWarning(ex.GetType().Name);
        }
        finally{copying=false;if(!disposed)SetStage(State);}
    }

    void BuildLegacy(Windowing.ColorPicker picker)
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
            hint.Text = picker.Start() ? Ui.Pick("Пипетка активна · щёлкни вне окна. Esc для отмены.","Click outside the panel. Esc cancels.") :
                Ui.Pick("Пипетка недоступна","Color picker unavailable");
        }
        again.Click += (_,_) => Start();
        picker.Inside = IsInside;
        picker.Preview += (image,hex) => { if(!ReferenceEquals(pixels.Source,image))pixels.Source=image; if(code.Text!=hex){color.Background=Oled.BrushFrom(hex);code.Text=hex;} };
        picker.Picked += async value =>
        {
            color.Background = Oled.BrushFrom(value);
            code.Text = value;
            try
            {
                await ClipBoardPage.OnSta(() => { Clipboard.SetText(value); return true; });
                hint.Text = Ui.Pick("Скопировано","Copied");
                Finished?.Invoke(value);
            }
            catch (Exception ex) { hint.Text = ex.Message; }
            again.Visibility = Visibility.Visible;
        };
        picker.Cancelled += () => { hint.Text = Ui.Pick("Выбор отменён","Cancelled"); again.Visibility = Visibility.Visible; };
        Loaded += (_,_) => Start();
        IsVisibleChanged += (_,_) => { if (!IsVisible) picker.Dispose(); };
        Unloaded += (_,_) => picker.Dispose();
    }

    public void Dispose()
    {
        legacyPicker?.Dispose();
        if(session==null||disposed)return;
        disposed=true;revision++;
        session.Preview-=ApplyPreview;session.Picked-=ApplyPicked;session.Cancelled-=ApplyCancelled;
        session.Dispose();
    }
}
