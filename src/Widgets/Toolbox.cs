using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
using ZXing;
using ZXing.Common;
using FormatException = System.FormatException;

namespace WinNotch.Widgets;

internal sealed class Toolbox : IDisposable
{
    internal event Action<string, FrameworkElement>? Opened;
    internal static string Note => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinNotch", "note.txt");

    internal class QrContent : StackPanel { }
    internal bool ParallelPresentation {get;set;}

    void Open(string title, Action<StackPanel, TextBlock> build, StackPanel? content=null)
    {
        var body = content ?? new StackPanel();
        body.Margin = new(6);
        var status = Oled.Label("", "LinearCaption");
        status.TextWrapping = TextWrapping.Wrap;
        status.Margin = new(0,8,0,0);
        build(body, status);
        body.Children.Add(status);
        body.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key != Key.V || Keyboard.Modifiers != ModifierKeys.Control) return;
            if (body.Tag is not Func<BitmapSource, Task> paste) return;
            try
            {
                var image = await ClipBoardPage.OnSta(() => Clipboard.ContainsImage() || Clipboard.ContainsData("PNG") ? ReadImage() : null);
                if (image != null && body.IsVisible) await paste(image);
            }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        Opened?.Invoke(title, body);
    }

    static Button AsyncButton(Panel parent, string label, Func<Task> click, TextBlock status)
    {
        var button = new Button { Content = label, Margin = new(0,7,0,0), Padding = new(10,4,10,4) };
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await click(); }
            catch (Exception ex) { status.Text = Ui.Pick($"Не удалось выполнить действие. {ex.Message}", $"Action failed. {ex.Message}"); }
            finally { button.IsEnabled = true; }
        };
        parent.Children.Add(button);
        return button;
    }

    internal void ShowNotes()=>OpenNotes(null);
    internal void ShowNotes(string syntheticStorage)=>OpenNotes(syntheticStorage);
    void OpenNotes(string? storage)=>Opened?.Invoke(Ui.Pick("Заметки","Notes"),new NoteBook(storage,ParallelPresentation));

    static readonly HashSet<string> Tracking = new(StringComparer.OrdinalIgnoreCase)
        { "fbclid", "gclid", "dclid", "msclkid", "igshid", "mc_cid", "mc_eid" };

    internal static string CleanLink(string text)
    {
        text = text.Trim();
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new FormatException(Ui.Pick("Введите ссылку HTTP или HTTPS.", "Enter an HTTP or HTTPS link."));
        int fragment = text.IndexOf('#');
        int end = fragment < 0 ? text.Length : fragment;
        int query = text.IndexOf('?');
        if (query < 0 || query > end) return text;
        var keep = text[(query + 1)..end].Split('&').Where(part =>
        {
            string key = Uri.UnescapeDataString(part.Split('=', 2)[0]);
            return !key.StartsWith("utm_", StringComparison.OrdinalIgnoreCase) && !Tracking.Contains(key);
        });
        var result = string.Join("&", keep);
        return text[..query] + (result.Length > 0 ? "?" + result : "") + text[end..];
    }

    internal void ShowLink(ParallelLinkOperations? operations=null)
    {
        if(ParallelPresentation||operations!=null){Opened?.Invoke(Ui.Pick("Очистка ссылки","Clean Link"),new ParallelCleanLinkPage(operations));return;}
        ShowLegacyLink();
    }
    void ShowLegacyLink() => Open(Ui.Pick("Очистить ссылку от меток", "Remove tracking tags"), (body, status) =>
    {
        var hint = Oled.Text(Ui.Pick("Убирает рекламные метки utm_*, gclid и fbclid. Другие параметры и раздел страницы сохраняются.",
            "Removes tracking tags such as utm_*, gclid and fbclid. Other parameters and the page fragment stay intact."), 12);
        hint.Foreground = Brushes.Silver;
        body.Children.Add(hint);
        var line = new DockPanel { Margin = new(0,10,0,6) };
        var paste = new Button { Content = Ui.Pick("Вставить","Paste"), Padding = new(9,3,9,3), Margin = new(6,0,0,0) };
        DockPanel.SetDock(paste,Dock.Right);
        line.Children.Add(paste);
        var editor = new TextBox { MaxLength = 8192, ToolTip = Ui.Pick("Исходная ссылка","Original link") };
        line.Children.Add(editor);
        body.Children.Add(line);
        var result = new TextBox { IsReadOnly = true, Foreground = Brushes.LightGreen, Visibility = Visibility.Collapsed };
        body.Children.Add(result);
        var copy = AsyncButton(body, Ui.Pick("Скопировать чистую ссылку","Copy clean link"), async () =>
        {
            var link = result.Text;
            await ClipBoardPage.OnSta(() => { Clipboard.SetText(link); return true; });
            status.Text = Ui.Pick("Чистая ссылка скопирована","Clean link copied");
        }, status);
        void Preview()
        {
            result.Visibility = Visibility.Collapsed;
            copy.IsEnabled = false;
            result.Clear();
            if (string.IsNullOrWhiteSpace(editor.Text))
            {
                status.Text = Ui.Pick("Вставьте ссылку, чтобы увидеть результат до копирования.","Paste a link to preview the result.");
                return;
            }
            try
            {
                result.Text = CleanLink(editor.Text);
                result.Visibility = Visibility.Visible;
                bool changed = result.Text != editor.Text.Trim();
                status.Text = changed ? Ui.Pick("Метки удалены. Ниже исходной ссылки показан результат.","Tracking tags removed. See the result below the original.")
                    : Ui.Pick("Известных меток в ссылке нет.","No recognized tracking tags found.");
                copy.IsEnabled = true;
            }
            catch (FormatException ex) { status.Text = ex.Message; }
        }
        editor.TextChanged += (_,_) => Preview();
        paste.Click += async (_,_) =>
        {
            try { editor.Text = await ClipBoardPage.OnSta(Clipboard.GetText); }
            catch { status.Text = Ui.Pick("Буфер недоступен","Clipboard unavailable"); }
        };
        Preview();
    });

    internal static BitmapSource ReadImage()
    {
        BitmapSource? image = null;
        if (Clipboard.ContainsData("PNG") && Clipboard.GetData("PNG") is Stream png)
        {
            using (png)
            {
                if (png.CanSeek) png.Position = 0;
                var frame = System.Windows.Media.Imaging.BitmapFrame.Create(png,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
                if ((long)frame.PixelWidth * frame.PixelHeight > 24000000) throw new InvalidDataException(Ui.Pick("Фото слишком большое","Image too large"));
                var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
                int stride = frame.PixelWidth * 4;
                var bytes = new byte[stride * frame.PixelHeight];
                converted.CopyPixels(bytes,stride,0);
                image = BitmapSource.Create(frame.PixelWidth,frame.PixelHeight,96,96,PixelFormats.Bgra32,null,bytes,stride);
            }
        }
        image ??= Clipboard.GetImage() ?? throw new InvalidOperationException(
            Ui.Pick("Скопируйте изображение или сделайте снимок фрагмента через «Ножницы».", "Copy an image or capture a screenshot first."));
        if ((long)image.PixelWidth * image.PixelHeight > 24000000)
            throw new InvalidOperationException(Ui.Pick("Изображение слишком большое.", "Image too large."));
        var pixels = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        pixels.Freeze();
        return pixels;
    }

    internal static BitmapSource EncodeQr(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 1000)
            throw new FormatException(Ui.Pick("Введите от 1 до 1000 символов.", "Enter 1 to 1,000 characters."));
        var writer = new BarcodeWriterPixelData
        {
            Format = BarcodeFormat.QR_CODE,
            Options = new ZXing.QrCode.QrCodeEncodingOptions
            { Width = 440, Height = 440, Margin = 4, CharacterSet = "UTF-8" }
        };
        var qr = writer.Write(value);
        var image = BitmapSource.Create(qr.Width, qr.Height, 96, 96, PixelFormats.Bgra32, null, qr.Pixels, qr.Width * 4);
        image.Freeze();
        return image;
    }

    internal static string? DecodeQr(BitmapSource image)
    {
        int stride = image.PixelWidth * 4;
        var pixels = new byte[stride * image.PixelHeight];
        image.CopyPixels(pixels, stride, 0);
        var reader = new BarcodeReaderGeneric
        {
            AutoRotate = true,
            Options = new DecodingOptions { PossibleFormats = [BarcodeFormat.QR_CODE], TryHarder = true }
        };
        return reader.Decode(new RGBLuminanceSource(pixels, image.PixelWidth,
            image.PixelHeight, RGBLuminanceSource.BitmapFormat.BGRA32))?.Text;
    }

    internal void ShowQr(Func<BitmapSource,Task>? copyImage=null,ParallelQrOperations? operations=null)
    {
        if(ParallelPresentation&&(copyImage==null||operations!=null))
        {
            Opened?.Invoke(Ui.Pick("QR-код","QR code"),new ParallelQrPage(operations??ParallelQrOperations.Native(copyImage)));
            return;
        }
        ShowLegacyQr(copyImage);
    }
    void ShowLegacyQr(Func<BitmapSource,Task>? copyImage) => Open(Ui.Pick("QR-код", "QR code"), (body, status) =>
    {
        body.Children.Add(Oled.Text(Ui.Pick("Ссылка для QR-кода","Link for QR code")));
        var editor = new TextBox { MaxLength = 1000, MinHeight=34, Margin = new(0,5,0,0), ToolTip = "https://…" };
        System.Windows.Automation.AutomationProperties.SetName(editor,Ui.Pick("Текст или ссылка для QR-кода","Text or link for QR code"));
        body.Children.Add(editor);
        body.Tag = (Func<BitmapSource, Task>)(async image =>
        {
            var decoded = await Task.Run(() => DecodeQr(image));
            if (decoded == null) { status.Text = Ui.Pick("QR-код не найден.", "No QR code found."); return; }
            editor.Text = decoded;
            status.Text = Ui.Pick("QR-код прочитан", "QR code scanned");
        });
        var preview = new Image { Width = 134, Height = 134, Visibility = Visibility.Collapsed, Margin = new(0,10,0,0) };
        editor.TextChanged += (_,_) => { preview.Source = null; preview.Visibility = Visibility.Collapsed; };
        AsyncButton(body, Ui.Pick("Создать QR-код и скопировать", "Create and copy QR code"), async () =>
        {
            var text = editor.Text;
            var image = await Task.Run(() => EncodeQr(text));
            // Navigation removes this actual page from the host. A late QR job
            // may never write the clipboard after its owner has been closed.
            if (body.Parent==null || body.IsLoaded&&!editor.IsVisible || text != editor.Text) return;
            preview.Source = image;
            preview.Visibility = Visibility.Visible;
            if(copyImage!=null) await copyImage(image);
            else await ClipBoardPage.OnSta(() => { Clipboard.SetImage(image); return true; });
            status.Text = Ui.Pick("QR-код скопирован", "QR code copied");
        }, status);
        // Keep the action ahead of the optional preview, even on a short screen.
        body.Children.Add(preview);
    },new QrContent());

    internal void ShowImageTool(ParallelOcrOperations? operations=null) => Opened?.Invoke(Ui.Pick("Текст с фото","Image to text"), ParallelPresentation ? new ParallelImageReader(operations??ParallelOcrOperations.Native()) : new ImageReader());

    internal static async Task<string> Recognize(BitmapSource source)
    {
        var engine = OcrEngine.TryCreateFromUserProfileLanguages() ??
            throw new InvalidOperationException(Ui.Pick("Установите компонент OCR для языка Windows.", "Install OCR support for your Windows language."));
        double scale = Math.Min(1, (double)OcrEngine.MaxImageDimension / Math.Max(source.PixelWidth, source.PixelHeight));
        BitmapSource image = scale < 1 ? new TransformedBitmap(source, new ScaleTransform(scale, scale)) : source;
        var pixels = new byte[image.PixelWidth * image.PixelHeight * 4];
        image.CopyPixels(pixels, image.PixelWidth * 4, 0);
        using var buffer = new DataWriter();
        buffer.WriteBytes(pixels);
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(buffer.DetachBuffer(), BitmapPixelFormat.Bgra8,
            image.PixelWidth, image.PixelHeight);
        return (await engine.RecognizeAsync(bitmap)).Text;
    }

    public void Dispose() { }
}
