using System.IO;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace WinNotch.Widgets;

// Both the production dialog/clipboard actions and the safe fixture use this
// same presentation; no external action is run until the user clicks it.
internal sealed record ParallelQrOperations(
    Func<BitmapSource,Task> CopyImage,
    Func<BitmapSource,Task<bool>> SaveImage,
    Func<Task<BitmapSource?>> ChooseImage,
    Func<Task<BitmapSource?>> PasteImage,
    Func<string,Task> CopyText)
{
    internal static ParallelQrOperations Native(Func<BitmapSource,Task>? copyImage) => new(
        copyImage??(async image=>{await ClipBoardPage.OnSta(()=>{Clipboard.SetImage(image);return true;});}),
        async image=>
        {
            var dialog=new Microsoft.Win32.SaveFileDialog{Filter="PNG image (*.png)|*.png",DefaultExt=".png",AddExtension=true,
                FileName="QR-code.png",OverwritePrompt=true};
            if(dialog.ShowDialog()!=true)return false;
            await Task.Run(()=>
            {
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
                using var output=new FileStream(dialog.FileName,FileMode.Create,FileAccess.Write,FileShare.None);png.Save(output);
            });
            return true;
        },
        async ()=>
        {
            var dialog=new Microsoft.Win32.OpenFileDialog{Filter="Images (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tiff;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tiff;*.webp|All files (*.*)|*.*",
                CheckFileExists=true,Multiselect=false};
            return dialog.ShowDialog()==true?await Task.Run(()=>LoadImage(dialog.FileName)):null;
        },
        async ()=>await ClipBoardPage.OnSta(Toolbox.ReadImage),
        async value=>{await ClipBoardPage.OnSta(()=>{Clipboard.SetText(value);return true;});});

    internal static BitmapSource LoadImage(string path)
    {
        using var stream=File.OpenRead(path);
        if(stream.Length>64L*1024*1024)throw new InvalidDataException(Ui.Pick("Слишком большой файл изображения.","Image file too large."));
        var source=BitmapDecoder.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None).Frames[0];
        if((long)source.PixelWidth*source.PixelHeight>24000000)
            throw new InvalidDataException(Ui.Pick("Слишком большое изображение.","Image too large."));
        var converted=new FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0);
        int stride=checked(converted.PixelWidth*4);var bytes=new byte[checked(stride*converted.PixelHeight)];
        converted.CopyPixels(bytes,stride,0);
        var image=BitmapSource.Create(converted.PixelWidth,converted.PixelHeight,96,96,PixelFormats.Bgra32,null,bytes,stride);
        image.Freeze();return image;
    }
}

internal sealed class ParallelQrPage : Toolbox.QrContent
{
    readonly ParallelQrOperations ops;
    readonly Grid create=new(), modes=new(), imageWell=new();
    readonly Border modeBar=new(){Background=Parallel.Fill,CornerRadius=new(7),Margin=new(0,0,0,9),HorizontalAlignment=HorizontalAlignment.Left};
    readonly StackPanel inputs=new(), previewPane=new(), scan=new();
    readonly Border divider=new(){Background=Parallel.Hairline,IsHitTestVisible=false};
    readonly TextBox editor=new(){MaxLength=1000,MinHeight=30};
    readonly TextBox decoded=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,MinHeight=50,MaxHeight=90,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    readonly TextBlock createStatus=Parallel.Text("",10.5,Parallel.Muted), scanStatus=Parallel.Text("",10.5,Parallel.Muted);
    readonly StackPanel placeholder=new(){VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
    readonly Image qr=new(){Width=116,Height=116,Stretch=Stretch.Uniform,Visibility=Visibility.Collapsed};
    readonly WrapPanel imageActions=new(){HorizontalAlignment=HorizontalAlignment.Center,Visibility=Visibility.Collapsed};
    readonly StackPanel scanResult=new(){Visibility=Visibility.Collapsed};
    readonly Button createMode, scanMode, generate, copy, save, choose, paste, copyText, useText;
    bool scanning, busy, narrow, arranged;
    int revision;
    internal TextBox Editor=>editor;
    internal TextBox Decoded=>decoded;
    internal Image Preview=>qr;
    internal Button GenerateButton=>generate;
    internal Button CopyButton=>copy;
    internal Button SaveButton=>save;
    internal Button CopyTextButton=>copyText;
    internal Button ChooseButton=>choose;
    internal Button PasteButton=>paste;
    internal TextBlock Status=>scanning?scanStatus:createStatus;
    internal bool Scanning=>scanning;
    internal bool IsBusy=>busy;

    static Button Action(string label,double height=25)
    {
        var b=new Button{Content=label,MinHeight=height,FontFamily=Parallel.Font,FontSize=11,Padding=new(8,3,8,3),Margin=new(0)};
        AutomationProperties.SetName(b,label);
        return b;
    }

    static TextBlock Glyph(double size)=>new(){Text="\uED14",FontFamily=new("Segoe Fluent Icons, Segoe MDL2 Assets"),
        FontSize=size,Foreground=Parallel.Ink,HorizontalAlignment=HorizontalAlignment.Center};

    internal ParallelQrPage(ParallelQrOperations operations)
    {
        ops=operations;
        Parallel.ApplyHeader(Resources);
        Margin=new(0,0,0,4);
        createMode=Action(Ui.Pick("Создать","Create"),23);scanMode=Action(Ui.Pick("Сканировать","Scan"),23);
        createMode.BorderThickness=scanMode.BorderThickness=new(0);
        createMode.Margin=new(2);scanMode.Margin=new(2);
        modes.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        modes.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        Grid.SetColumn(scanMode,1);modes.Children.Add(createMode);modes.Children.Add(scanMode);
        modeBar.Child=modes;Children.Add(modeBar);
        createMode.Click+=(_,_)=>SetMode(false);scanMode.Click+=(_,_)=>SetMode(true);

        var label=Parallel.Text(Ui.Pick("Ссылка или текст","Link or text"),12,Parallel.Ink,true);
        label.Margin=new(0,0,0,5);inputs.Children.Add(label);
        editor.FontFamily=Parallel.Font;editor.FontSize=12;editor.TextWrapping=TextWrapping.Wrap;
        editor.AcceptsReturn=true;editor.MaxHeight=78;editor.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        editor.Background=Parallel.Fill;editor.BorderBrush=Parallel.Hairline;
        AutomationProperties.SetName(editor,label.Text);
        inputs.Children.Add(editor);
        generate=Action(Ui.Pick("Создать QR-код","Generate"),29);generate.Margin=new(0,8,0,0);
        generate.Background=Parallel.Ink;generate.Foreground=Brushes.Black;generate.BorderBrush=Parallel.Ink;
        inputs.Children.Add(generate);
        generate.Click+=async(_,_)=>await GenerateAsync();
        createStatus.TextWrapping=TextWrapping.Wrap;createStatus.Margin=new(0,7,0,0);inputs.Children.Add(createStatus);

        placeholder.Children.Add(Glyph(32));
        var empty=Parallel.Text(Ui.Pick("Здесь будет QR-код","Preview appears here"),10.5,Parallel.Muted);
        empty.TextAlignment=TextAlignment.Center;empty.TextWrapping=TextWrapping.Wrap;empty.Margin=new(0,6,0,0);
        placeholder.Children.Add(empty);
        imageWell.Height=116;imageWell.Children.Add(placeholder);
        RenderOptions.SetBitmapScalingMode(qr,BitmapScalingMode.NearestNeighbor);imageWell.Children.Add(qr);
        previewPane.Children.Add(imageWell);
        copy=Action(Ui.Pick("Копировать","Copy"));save=Action(Ui.Pick("Сохранить","Save"));
        copy.Margin=new(0,0,4,0);imageActions.Margin=new(0,7,0,0);imageActions.Children.Add(copy);imageActions.Children.Add(save);
        previewPane.Children.Add(imageActions);
        copy.Click+=async(_,_)=>await CopyAsync();save.Click+=async(_,_)=>await SaveAsync();
        create.Children.Add(inputs);create.Children.Add(divider);create.Children.Add(previewPane);Children.Add(create);

        var scanPicker=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Margin=new(9)};
        scanPicker.Children.Add(Glyph(29));
        var pickHint=Parallel.Text(Ui.Pick("Выберите или вставьте изображение","Choose or paste an image"),12,Parallel.Ink,true);
        pickHint.TextAlignment=TextAlignment.Center;pickHint.TextWrapping=TextWrapping.Wrap;pickHint.Margin=new(0,7,0,0);scanPicker.Children.Add(pickHint);
        var pickActions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center,Margin=new(0,7,0,0)};
        choose=Action(Ui.Pick("Выбрать файл","Choose image"));paste=Action(Ui.Pick("Вставить","Paste"));
        choose.Margin=new(0,0,5,0);pickActions.Children.Add(choose);pickActions.Children.Add(paste);scanPicker.Children.Add(pickActions);
        scan.Children.Add(new Border{BorderBrush=Parallel.Track,BorderThickness=new(1),CornerRadius=new(9),Child=scanPicker,MinHeight=94});
        scanStatus.TextWrapping=TextWrapping.Wrap;scanStatus.Margin=new(0,7,0,0);scan.Children.Add(scanStatus);
        var decodedLabel=Parallel.Text(Ui.Pick("Распознанный текст","Decoded text"),12,Parallel.Ink,true);
        decodedLabel.Margin=new(0,8,0,4);scanResult.Children.Add(decodedLabel);
        decoded.FontFamily=Parallel.Font;decoded.FontSize=12;AutomationProperties.SetName(decoded,decodedLabel.Text);scanResult.Children.Add(decoded);
        var resultActions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,5,0,0)};
        copyText=Action(Ui.Pick("Копировать текст","Copy text"));useText=Action(Ui.Pick("В редактор","Use as input"));
        copyText.Margin=new(0,0,5,0);resultActions.Children.Add(copyText);resultActions.Children.Add(useText);scanResult.Children.Add(resultActions);
        scan.Children.Add(scanResult);Children.Add(scan);
        choose.Click+=async(_,_)=>await ScanAsync(ops.ChooseImage);
        paste.Click+=async(_,_)=>await ScanAsync(ops.PasteImage);
        copyText.Click+=async(_,_)=>await CopyDecodedAsync();
        useText.Click+=(_,_)=>{string value=decoded.Text;SetMode(false);editor.Text=value;};

        editor.TextChanged+=(_,_)=>{revision++;busy=false;ResetPreview();SetStatus(createStatus,"");RefreshControls();};
        PreviewKeyDown+=async(_,e)=>
        {
            if(!scanning||e.Key!=Key.V||Keyboard.Modifiers!=ModifierKeys.Control)return;
            e.Handled=true;await ScanAsync(ops.PasteImage);
        };
        SizeChanged+=(_,e)=>{if(e.WidthChanged)Fit(e.NewSize.Width);};
        Unloaded+=(_,_)=>CancelPending();
        IsVisibleChanged+=(_,e)=>{if(e.NewValue is false)CancelPending();};
        SetMode(false);Fit(520);
    }

    void Fit(double width)
    {
        bool compact=width<390;
        modeBar.Width=Math.Max(0,Math.Min(340,compact?width:(width-1)*1.7/2.7-13));
        if(arranged&&compact==narrow)return;
        arranged=true;narrow=compact;
        qr.Width=qr.Height=imageWell.Height=compact?100:116;
        create.ColumnDefinitions.Clear();create.RowDefinitions.Clear();
        if(compact)
        {
            create.ColumnDefinitions.Add(new ColumnDefinition());
            create.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            create.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1)});
            create.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            Grid.SetRow(inputs,0);Grid.SetRow(divider,1);Grid.SetRow(previewPane,2);
            Grid.SetColumn(inputs,0);Grid.SetColumn(divider,0);Grid.SetColumn(previewPane,0);
            inputs.Margin=new(0,0,0,9);previewPane.Margin=new(0,8,0,0);
        }
        else
        {
            create.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            create.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.7,GridUnitType.Star)});
            create.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1)});
            create.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            Grid.SetRow(inputs,0);Grid.SetRow(divider,0);Grid.SetRow(previewPane,0);
            Grid.SetColumn(inputs,0);Grid.SetColumn(divider,1);Grid.SetColumn(previewPane,2);
            inputs.Margin=new(0,0,13,0);previewPane.Margin=new(13,0,0,0);
        }
    }

    internal void SetMode(bool scanModeSelected)
    {
        revision++;busy=false;scanning=scanModeSelected;
        create.Visibility=scanning?Visibility.Collapsed:Visibility.Visible;
        scan.Visibility=scanning?Visibility.Visible:Visibility.Collapsed;
        createMode.Background=scanning?Brushes.Transparent:Parallel.Selected;
        scanMode.Background=scanning?Parallel.Selected:Brushes.Transparent;
        createMode.Foreground=scanning?Parallel.Muted:Parallel.Ink;
        scanMode.Foreground=scanning?Parallel.Ink:Parallel.Muted;
        SetStatus(createStatus,"");SetStatus(scanStatus,"");RefreshControls();
    }

    void RefreshControls()
    {
        generate.IsEnabled=!busy&&!string.IsNullOrWhiteSpace(editor.Text);
        generate.Background=generate.IsEnabled?Parallel.Ink:Parallel.Fill;
        generate.Foreground=generate.IsEnabled?Brushes.Black:Parallel.Muted;
        generate.BorderBrush=generate.IsEnabled?Parallel.Ink:Parallel.Hairline;
        copy.IsEnabled=save.IsEnabled=!busy&&qr.Source!=null;
        choose.IsEnabled=paste.IsEnabled=!busy;
        copyText.IsEnabled=!busy&&!string.IsNullOrWhiteSpace(decoded.Text);
        useText.IsEnabled=copyText.IsEnabled&&decoded.Text.Length<=editor.MaxLength;
        useText.ToolTip=decoded.Text.Length>editor.MaxLength?Ui.Pick("Максимум 1000 символов для создания QR-кода","Maximum 1,000 characters for generation"):null;
    }
    void CancelPending()
    {
        revision++;if(busy){busy=false;SetStatus(createStatus,"");SetStatus(scanStatus,"");RefreshControls();}
    }
    void ResetPreview()
    {
        qr.Source=null;qr.Visibility=imageActions.Visibility=Visibility.Collapsed;placeholder.Visibility=Visibility.Visible;
    }
    static void SetStatus(TextBlock block,string text,bool error=false)
    {
        block.Text=text;block.Foreground=error?Parallel.Danger:Parallel.Muted;
        block.Visibility=string.IsNullOrEmpty(text)?Visibility.Collapsed:Visibility.Visible;
    }
    bool Owns(int token)=>token==revision&&Parent!=null&&(!IsLoaded||IsVisible);
    int Begin(TextBlock status,string label)
    {
        busy=true;int token=++revision;SetStatus(status,label);RefreshControls();return token;
    }
    void End(int token)
    {
        if(token!=revision)return;busy=false;RefreshControls();
    }

    internal async Task GenerateAsync()
    {
        if(scanning||busy||string.IsNullOrWhiteSpace(editor.Text))return;
        string text=editor.Text;int token=Begin(createStatus,Ui.Pick("Создание…","Generating…"));ResetPreview();
        try
        {
            var image=await Task.Run(()=>Toolbox.EncodeQr(text));
            if(!Owns(token)||text!=editor.Text)return;
            qr.Source=image;placeholder.Visibility=Visibility.Collapsed;
            qr.Visibility=imageActions.Visibility=Visibility.Visible;SetStatus(createStatus,"");
        }
        catch(Exception ex)
        {
            if(Owns(token))SetStatus(createStatus,Ui.Pick("Не удалось создать QR-код. Проверьте текст.","Could not generate QR code. Check the input."),true);
            Trace.TraceWarning(ex.GetType().Name);
        }
        finally{End(token);}
    }

    internal async Task CopyAsync()
    {
        if(scanning||busy||qr.Source is not BitmapSource image)return;
        int token=Begin(createStatus,"");
        try { if(!Owns(token))return;await ops.CopyImage(image);if(Owns(token))SetStatus(createStatus,Ui.Pick("QR-код скопирован","QR code copied")); }
        catch(Exception ex){if(Owns(token))SetStatus(createStatus,Ui.Pick("Не удалось скопировать QR-код.","Could not copy QR code."),true);Trace.TraceWarning(ex.GetType().Name);}
        finally{End(token);}
    }

    internal async Task SaveAsync()
    {
        if(scanning||busy||qr.Source is not BitmapSource image)return;
        int token=Begin(createStatus,"");
        try { if(!Owns(token))return;bool saved=await ops.SaveImage(image);if(Owns(token))SetStatus(createStatus,saved?Ui.Pick("QR-код сохранён","QR code saved"):""); }
        catch(Exception ex){if(Owns(token))SetStatus(createStatus,Ui.Pick("Не удалось сохранить QR-код.","Could not save QR code."),true);Trace.TraceWarning(ex.GetType().Name);}
        finally{End(token);}
    }

    internal async Task ScanAsync(Func<Task<BitmapSource?>> source)
    {
        if(!scanning||busy)return;
        int token=Begin(scanStatus,Ui.Pick("Чтение…","Reading…"));
        try
        {
            if(!Owns(token))return;var image=await source();if(!Owns(token))return;
            if(image==null){SetStatus(scanStatus,"");return;}
            decoded.Clear();scanResult.Visibility=Visibility.Collapsed;RefreshControls();
            if((long)image.PixelWidth*image.PixelHeight>24000000)throw new InvalidDataException();
            // The chosen/pasted native projections supply a frozen BGRA32 image.
            string? value=await Task.Run(()=>Toolbox.DecodeQr(image));
            if(!Owns(token))return;
            if(value==null){SetStatus(scanStatus,Ui.Pick("QR-код не найден. Выберите другое изображение.","No QR code found. Choose another image."),true);return;}
            decoded.Text=value;scanResult.Visibility=Visibility.Visible;SetStatus(scanStatus,"");
        }
        catch(Exception ex)
        {
            if(Owns(token)){decoded.Clear();scanResult.Visibility=Visibility.Collapsed;SetStatus(scanStatus,Ui.Pick("Не удалось прочитать QR-код. Проверьте изображение.","Could not read QR code. Check the image."),true);}
            Trace.TraceWarning(ex.GetType().Name);
        }
        finally{End(token);}
    }

    internal async Task CopyDecodedAsync()
    {
        if(!scanning||busy||string.IsNullOrWhiteSpace(decoded.Text))return;
        string value=decoded.Text;int token=Begin(scanStatus,"");
        try { if(!Owns(token))return;await ops.CopyText(value);if(Owns(token))SetStatus(scanStatus,Ui.Pick("Текст скопирован","Text copied")); }
        catch(Exception ex){if(Owns(token))SetStatus(scanStatus,Ui.Pick("Не удалось скопировать текст.","Could not copy text."),true);Trace.TraceWarning(ex.GetType().Name);}
        finally{End(token);}
    }
}
