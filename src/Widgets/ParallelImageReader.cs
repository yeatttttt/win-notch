using System.IO;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace WinNotch.Widgets;

internal sealed record ParallelOcrOperations(
    Func<Task<BitmapSource?>> ChooseImage,
    Func<Task<BitmapSource?>> PasteImage,
    Func<string,Task<BitmapSource>> LoadImage,
    Func<BitmapSource,Task<string>> Recognize,
    Func<string,Task> CopyText)
{
    internal static ParallelOcrOperations Native()
    {
        var images=ParallelQrOperations.Native(null);
        return new(images.ChooseImage,images.PasteImage,
            path=>Task.Run(()=>ParallelQrOperations.LoadImage(path)),
            image=>Task.Run(()=>Toolbox.Recognize(image)),images.CopyText);
    }
}

internal sealed class ParallelImageReader : StackPanel
{
    internal enum Stage { Idle, Recognizing, Result, NoText, Error }
    readonly ParallelOcrOperations ops;
    readonly DockPanel pickPanel=new(){LastChildFill=true};
    readonly Border pickBorder=new(){BorderBrush=Parallel.Track,BorderThickness=new(1),CornerRadius=new(8),MinHeight=112};
    readonly StackPanel prompt=new(){VerticalAlignment=VerticalAlignment.Center};
    readonly WrapPanel pickActions=new(){HorizontalAlignment=HorizontalAlignment.Center,Margin=new(0,7,0,10)};
    readonly Grid panes=new(){Visibility=Visibility.Collapsed};
    readonly StackPanel samplePane=new(), textPane=new(), skeleton=new();
    readonly Border divider=new(){Background=Parallel.Hairline,IsHitTestVisible=false};
    readonly Image sample=new(){Height=137,Stretch=Stretch.Uniform};
    readonly TextBox result=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,Height=105,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
    readonly TextBlock resultTitle=Parallel.Text("",14), status=Parallel.Text("",11,Parallel.Muted);
    readonly Button choose,paste,copy;
    bool busy,narrow,arranged;
    int revision;
    internal Stage State{get;private set;}
    internal Image Preview=>sample;
    internal TextBox Result=>result;
    internal TextBlock Status=>status;
    internal Button ChooseButton=>choose;
    internal Button PasteButton=>paste;
    internal Button CopyButton=>copy;
    internal bool IsBusy=>busy;

    // ApplicationCommands.Paste owns the native Ctrl+V gesture. Register
    // at the actual active route as well as the child so focus on a sibling
    // Tools tile or read-only result cannot make the gesture disappear.
    // Preview command handling claims only an OCR owner and one operation.
    internal static void AttachPasteRoute(UIElement scope,Func<ParallelImageReader?> active)
    {
        var binding=new CommandBinding(ApplicationCommands.Paste);
        CanExecuteRoutedEventHandler canExecute=(_,e)=>
        {
            if(active() is not {} reader)return;
            e.CanExecute=!reader.IsBusy;e.Handled=true;
        };
        ExecutedRoutedEventHandler execute=(_,e)=>
        {
            if(active() is not {} reader)return;
            e.Handled=true;
            if(!reader.IsBusy)_=reader.ReadAsync(reader.ops.PasteImage);
        };
        binding.PreviewCanExecute+=canExecute;binding.CanExecute+=canExecute;
        binding.PreviewExecuted+=execute;binding.Executed+=execute;
        scope.CommandBindings.Add(binding);
    }

    static Button Action(string text,int height=25)
    {
        var button=new Button{Content=text,MinHeight=height,FontFamily=Parallel.Font,FontSize=11,Padding=new(8,3,8,3)};
        AutomationProperties.SetName(button,text);return button;
    }

    internal ParallelImageReader(ParallelOcrOperations operations)
    {
        ops=operations;Parallel.ApplyHeader(Resources);Margin=new(0,0,0,4);AllowDrop=Focusable=true;
        var glyph=new TextBlock{Text="\uE8A5",FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets"),FontSize=30,Foreground=Parallel.Ink,HorizontalAlignment=HorizontalAlignment.Center,Margin=new(0,9,0,0)};
        prompt.Children.Add(glyph);
        var title=Parallel.Text(Ui.Pick("Выберите или вставьте изображение","Choose or paste an image"),12,Parallel.Ink,true);
        title.TextAlignment=TextAlignment.Center;title.TextWrapping=TextWrapping.Wrap;title.Margin=new(8,5,8,0);prompt.Children.Add(title);
        var local=Parallel.Text(Ui.Pick("Распознавание локально, без отправки изображения","Recognized locally, no image upload"),10.5,Parallel.Muted);
        local.TextAlignment=TextAlignment.Center;local.TextWrapping=TextWrapping.Wrap;local.Margin=new(8,4,8,0);prompt.Children.Add(local);
        choose=Action(Ui.Pick("Выбрать файл","Choose image"));paste=Action(Ui.Pick("Вставить","Paste"));
        paste.ToolTip=Ui.Pick("Вставить изображение (Ctrl+V)","Paste image (Ctrl+V)");
        choose.Margin=new(0,0,5,0);pickActions.Children.Add(choose);pickActions.Children.Add(paste);
        DockPanel.SetDock(pickActions,Dock.Bottom);pickPanel.Children.Add(pickActions);pickPanel.Children.Add(prompt);
        pickBorder.Child=pickPanel;Children.Add(pickBorder);
        choose.Click+=async(_,_)=>await ReadAsync(ops.ChooseImage);
        paste.Click+=async(_,_)=>await ReadAsync(ops.PasteImage);

        var sampleTitle=Parallel.Text(Ui.Pick("Изображение","Image"),14);
        sampleTitle.Margin=new(0,0,0,6);samplePane.Children.Add(sampleTitle);
        sample.HorizontalAlignment=HorizontalAlignment.Stretch;RenderOptions.SetBitmapScalingMode(sample,BitmapScalingMode.HighQuality);
        samplePane.Children.Add(new Border{Background=Parallel.Fill,CornerRadius=new(5),ClipToBounds=true,Child=sample});
        resultTitle.Margin=new(0,0,0,6);textPane.Children.Add(resultTitle);
        foreach(double width in new[]{96d,69d,82d})
            skeleton.Children.Add(new Border{Width=width,Height=9,CornerRadius=new(3),Background=Parallel.Fill,HorizontalAlignment=HorizontalAlignment.Left,Margin=new(0,0,0,7)});
        textPane.Children.Add(skeleton);
        result.FontFamily=Parallel.Font;result.FontSize=12;result.Background=Brushes.Transparent;result.BorderThickness=new(0);
        result.Padding=new(0,3,0,0);AutomationProperties.SetName(result,Ui.Pick("Распознанный текст","Recognized text"));textPane.Children.Add(result);
        copy=Action(Ui.Pick("Копировать текст","Copy text"));copy.HorizontalAlignment=HorizontalAlignment.Right;copy.Margin=new(0,6,0,0);
        copy.Click+=async(_,_)=>await CopyAsync();textPane.Children.Add(copy);
        panes.Children.Add(samplePane);panes.Children.Add(divider);panes.Children.Add(textPane);Children.Add(panes);
        status.Margin=new(0,7,0,0);status.TextWrapping=TextWrapping.Wrap;status.Visibility=Visibility.Collapsed;Children.Add(status);

        AttachPasteRoute(this,()=>this);
        DataObject.AddPastingHandler(this,(_,e)=>
        {
            // The input provider is external and may already have expired.
            // Admission happens before ReadAsync owns a new image/result.
            try
            {
                if(!e.SourceDataObject.GetDataPresent(DataFormats.Bitmap)&&!e.SourceDataObject.GetDataPresent("PNG"))return;
            }
            catch(Exception ex) when(InputProviderUnavailable(ex))
            {
                e.CancelCommand();ReportInputProviderFailure(ex);return;
            }
            e.CancelCommand();_=ReadAsync(ops.PasteImage);
        });
        DragOver+=(_,e)=>
        {
            e.Handled=true;e.Effects=DragDropEffects.None;
            if(busy)return;
            try
            {
                if(e.Data.GetDataPresent(DataFormats.FileDrop)||e.Data.GetDataPresent(DataFormats.Bitmap))
                    e.Effects=DragDropEffects.Copy;
            }
            // An unavailable provider is not an allowed drop. Avoid logging
            // or repainting on every pointer movement over the same object.
            catch(Exception ex) when(InputProviderUnavailable(ex)){}
        };
        Drop+=async(_,e)=>
        {
            e.Handled=true;e.Effects=DragDropEffects.None;
            if(busy)return;
            string? path=null;BitmapSource? image=null;
            try
            {
                // Never request a format the provider did not advertise.
                if(e.Data.GetDataPresent(DataFormats.FileDrop)&&e.Data.GetData(DataFormats.FileDrop) is string[] paths&&paths.Length>0)
                    path=paths[0];
                else if(e.Data.GetDataPresent(DataFormats.Bitmap)&&e.Data.GetData(DataFormats.Bitmap) is BitmapSource supplied)
                    image=supplied;
            }
            catch(Exception ex) when(InputProviderUnavailable(ex))
            {
                ReportInputProviderFailure(ex);return;
            }
            if(path!=null){e.Effects=DragDropEffects.Copy;await ReadAsync(async()=>await ops.LoadImage(path));}
            else if(image!=null){e.Effects=DragDropEffects.Copy;await ReadAsync(()=>Task.FromResult<BitmapSource?>(Normalize(image)));}
        };
        SizeChanged+=(_,e)=>{if(e.WidthChanged)Fit(e.NewSize.Width);};
        Unloaded+=(_,_)=>CancelPending();
        IsVisibleChanged+=(_,e)=>{if(e.NewValue is false)CancelPending();};
        Fit(596);SetStage(Stage.Idle);
    }

    // Only the external data-object boundary is guarded here. Decoder and
    // OCR failures remain owned by ReadAsync, with their existing semantics.
    static bool InputProviderUnavailable(Exception ex)=>ex is System.Runtime.InteropServices.ExternalException or
        InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException or
        InvalidCastException or FormatException or System.Security.SecurityException or OperationCanceledException;

    void ReportInputProviderFailure(Exception ex)
    {
        if(!busy)Report(Ui.Pick("Не удалось получить изображение. Попробуйте ещё раз.","Could not read the image. Try again."),true);
        Trace.TraceWarning("OCR image provider unavailable: {0}",ex.GetType().Name);
    }

    static BitmapSource Normalize(BitmapSource source)
    {
        if((long)source.PixelWidth*source.PixelHeight>24000000)throw new InvalidDataException();
        if(source.Format==PixelFormats.Bgra32&&source.IsFrozen)return source;
        var converted=new FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0);
        int stride=checked(converted.PixelWidth*4);var pixels=new byte[checked(stride*converted.PixelHeight)];
        converted.CopyPixels(pixels,stride,0);
        var image=BitmapSource.Create(converted.PixelWidth,converted.PixelHeight,96,96,PixelFormats.Bgra32,null,pixels,stride);
        image.Freeze();return image;
    }

    void Fit(double width)
    {
        bool compact=width<420;
        if(arranged&&compact==narrow)return;
        arranged=true;narrow=compact;
        panes.ColumnDefinitions.Clear();panes.RowDefinitions.Clear();
        sample.Height=compact?79:137;result.Height=compact?76:105;
        if(compact)
        {
            panes.ColumnDefinitions.Add(new ColumnDefinition());
            panes.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            panes.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1)});
            panes.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            Grid.SetRow(samplePane,0);Grid.SetRow(divider,1);Grid.SetRow(textPane,2);
            Grid.SetColumn(samplePane,0);Grid.SetColumn(divider,0);Grid.SetColumn(textPane,0);
            samplePane.Margin=new(0,0,0,8);textPane.Margin=new(0,7,0,0);
        }
        else
        {
            panes.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            panes.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(.9,GridUnitType.Star)});
            panes.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1)});
            panes.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.25,GridUnitType.Star)});
            Grid.SetRow(samplePane,0);Grid.SetRow(divider,0);Grid.SetRow(textPane,0);
            Grid.SetColumn(samplePane,0);Grid.SetColumn(divider,1);Grid.SetColumn(textPane,2);
            samplePane.Margin=new(0,0,13,0);textPane.Margin=new(13,0,0,0);
        }
    }

    void SetStage(Stage stage)
    {
        State=stage;
        bool hasImage=sample.Source!=null;
        prompt.Visibility=hasImage?Visibility.Collapsed:Visibility.Visible;
        pickBorder.BorderThickness=hasImage?new(0):new(1);
        pickBorder.MinHeight=hasImage?0:112;
        pickActions.HorizontalAlignment=hasImage?HorizontalAlignment.Right:HorizontalAlignment.Center;
        pickActions.Margin=hasImage?new(0,0,0,7):new(0,7,0,10);
        panes.Visibility=hasImage?Visibility.Visible:Visibility.Collapsed;
        resultTitle.Text=stage switch
        {
            Stage.Recognizing=>Ui.Pick("Распознавание…","Recognizing…"),
            Stage.NoText=>Ui.Pick("Текст не найден","No text found"),
            Stage.Error=>Ui.Pick("Не удалось распознать текст","Could not recognize text"),
            _=>Ui.Pick("Распознанный текст","Recognized text")
        };
        skeleton.Visibility=stage==Stage.Recognizing?Visibility.Visible:Visibility.Collapsed;
        result.Visibility=copy.Visibility=stage==Stage.Result?Visibility.Visible:Visibility.Collapsed;
        RefreshControls();
    }

    void RefreshControls()
    {
        choose.IsEnabled=paste.IsEnabled=!busy;
        copy.IsEnabled=!busy&&State==Stage.Result&&!string.IsNullOrWhiteSpace(result.Text);
    }

    void Report(string message,bool error=false)
    {
        status.Text=message;status.Foreground=error?Parallel.Danger:Parallel.Muted;
        status.Visibility=string.IsNullOrEmpty(message)?Visibility.Collapsed:Visibility.Visible;
    }
    bool Owns(int token)=>token==revision&&Parent!=null&&(!IsLoaded||IsVisible);
    void CancelPending()
    {
        revision++;
        if(!busy)return;
        busy=false;
        if(State==Stage.Recognizing){sample.Source=null;result.Clear();SetStage(Stage.Idle);}
        Report("");RefreshControls();
    }

    internal async Task ReadAsync(Func<Task<BitmapSource?>> source)
    {
        if(busy)return;
        int token=++revision;busy=true;RefreshControls();Report(Ui.Pick("Чтение изображения…","Reading image…"));
        try
        {
            if(!Owns(token))return;
            BitmapSource? image=await source();
            if(!Owns(token))return;
            if(image==null){Report("");return;} // Cancel preserves the previous result.
            image=Normalize(image);
            sample.Source=image;result.Clear();Report("");SetStage(Stage.Recognizing);
            string text=await ops.Recognize(image);
            if(!Owns(token))return;
            result.Text=text??"";
            if(string.IsNullOrWhiteSpace(text)){SetStage(Stage.NoText);Report(Ui.Pick("Попробуйте другое изображение.","Try another image."));}
            else SetStage(Stage.Result);
        }
        catch(Exception ex)
        {
            if(Owns(token))
            {
                result.Clear();
                if(State!=Stage.Recognizing)sample.Source=null;
                SetStage(Stage.Error);
                Report(Ui.Pick("Не удалось распознать текст. Проверьте изображение или поддержку OCR в Windows.","Could not recognize text. Check the image or Windows OCR language support."),true);
            }
            Trace.TraceWarning(ex.GetType().Name);
        }
        finally{if(token==revision){busy=false;RefreshControls();}}
    }

    internal async Task CopyAsync()
    {
        if(busy||State!=Stage.Result||string.IsNullOrWhiteSpace(result.Text))return;
        int token=++revision;busy=true;RefreshControls();
        try { if(!Owns(token))return;await ops.CopyText(result.Text);if(Owns(token))Report(Ui.Pick("Текст скопирован","Text copied")); }
        catch(Exception ex){if(Owns(token))Report(Ui.Pick("Не удалось скопировать текст.","Could not copy text."),true);Trace.TraceWarning(ex.GetType().Name);}
        finally{if(token==revision){busy=false;RefreshControls();}}
    }
}
