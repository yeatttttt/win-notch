using System.IO;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace WinNotch.Widgets;

internal sealed class ImageReader : StackPanel
{
    readonly TextBlock hint = Oled.Text(Ui.Pick("Перетащите фото сюда или нажмите Ctrl+V","Drop a photo here or press Ctrl+V"));
    readonly TextBox result = new() { AcceptsReturn = true, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 111 };
    readonly Image preview = new() { MaxHeight = 59, Stretch = Stretch.Uniform };
    readonly DockPanel output = new() { Visibility = Visibility.Collapsed, Margin = new(0,9,0,0) };
    int sequence;

    internal ImageReader()
    {
        Focusable = AllowDrop = true;
        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        body.Children.Add(preview);
        var glyph = new TextBlock { Text = "\uE91B", FontFamily = new("Segoe Fluent Icons"), FontSize = 23,
            Margin = new(0,0,0,8), HorizontalAlignment = HorizontalAlignment.Center };
        glyph.SetResourceReference(TextBlock.ForegroundProperty,"Accent");
        body.Children.Add(glyph);
        preview.IsVisibleChanged += (_,_) => glyph.Visibility = preview.Source == null ? Visibility.Visible : Visibility.Collapsed;
        preview.Visibility = Visibility.Collapsed;
        hint.TextAlignment = TextAlignment.Center;
        body.Children.Add(hint);
        var zone = new Border { Background = Oled.BrushFrom("#181820"), CornerRadius = new(14), Height = 102,
            Padding = new(8), Cursor = Cursors.Hand, Child = body, ToolTip = Ui.Pick("Вставить из буфера","Paste image") };
        Children.Add(zone);
        var copy = new Button { Content = "\uE8C8", FontFamily = new("Segoe Fluent Icons"), ToolTip = Ui.Pick("Скопировать","Copy"),
            VerticalAlignment = VerticalAlignment.Top, Margin = new(5,0,0,0) };
        DockPanel.SetDock(copy,Dock.Right);
        copy.Click += async (_,_) =>
        {
            string text = result.Text;
            try { await ClipBoardPage.OnSta(() => { Clipboard.SetText(text); return true; }); hint.Text = Ui.Pick("Скопировано","Copied"); }
            catch (Exception ex) { hint.Text = ex.Message; }
        };
        output.Children.Add(copy); output.Children.Add(result); Children.Add(output);
        zone.MouseLeftButtonUp += (_,_) => Paste();
        PreviewKeyDown += (_,e) =>
        {
            if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; Paste(); }
        };
        DataObject.AddPastingHandler(this, (_,e) =>
        {
            if (!e.SourceDataObject.GetDataPresent(DataFormats.Bitmap)) return;
            e.CancelCommand(); Paste();
        });
        DragOver += (_,e) => { e.Handled = true; e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.Bitmap) ? DragDropEffects.Copy : DragDropEffects.None; };
        Drop += (_,e) =>
        {
            e.Handled = true;
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0) Process(Task.Run(() => Load(paths[0])));
            else if (e.Data.GetData(DataFormats.Bitmap) is BitmapSource image && image.CanFreeze)
            {
                image.Freeze();
                Process(Task.Run(() => Convert(image)));
            }
        };
    }

    void Paste() => Process(ClipBoardPage.OnSta(Toolbox.ReadImage));
    static BitmapSource Load(string file)
    {
        using var stream = File.OpenRead(file);
        var source = BitmapDecoder.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None).Frames[0];
        return Convert(source);
    }

    static BitmapSource Convert(BitmapSource source)
    {
        if ((long)source.PixelWidth * source.PixelHeight > 24000000) throw new InvalidDataException(Ui.Pick("Слишком большое фото","Image too large"));
        var image = new FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0);
        int stride = image.PixelWidth * 4;
        var pixels = new byte[stride * image.PixelHeight];
        image.CopyPixels(pixels,stride,0);
        var bitmap = BitmapSource.Create(image.PixelWidth,image.PixelHeight,96,96,PixelFormats.Bgra32,null,pixels,stride);
        bitmap.Freeze();
        return bitmap;
    }

    async void Process(Task<BitmapSource> source)
    {
        int request = ++sequence;
        output.Visibility = Visibility.Collapsed;
        hint.Text = Ui.Pick("Распознавание…","Reading…");
        try
        {
            var image = await source;
            if (request != sequence) return;
            preview.Source = image;
            preview.Visibility = Visibility.Visible;
            string text = await Task.Run(() => Toolbox.Recognize(image));
            if (request != sequence) return;
            result.Text = text;
            hint.Text = text.Length == 0 ? Ui.Pick("Текст не найден","No text found") : Ui.Pick("Вставить другое фото","Paste another image");
            if (text.Length != 0) output.Visibility = Visibility.Visible;
        }
        catch (Exception ex) { if (request == sequence) hint.Text = ex.Message; }
    }
}
