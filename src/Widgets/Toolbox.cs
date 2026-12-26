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

    void Open(string title, Action<StackPanel, TextBlock> build)
    {
        var body = new StackPanel { Margin = new(6) };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0,8,0,0) };
        build(body, status);
        body.Children.Add(status);
        body.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key != Key.V || Keyboard.Modifiers != ModifierKeys.Control) return;
            if (body.Tag is not Func<BitmapSource, Task> paste) return;
            try
            {
                if (!Clipboard.ContainsImage()) return;
                e.Handled = true;
                await paste(ReadImage());
            }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        Opened?.Invoke(title, body);
    }

    static void Button(Panel parent, string label, Action click, TextBlock status)
        => AsyncButton(parent, label, () => { click(); return Task.CompletedTask; }, status);

    static Button AsyncButton(Panel parent, string label, Func<Task> click, TextBlock status)
    {
        var button = new Button { Content = label, Margin = new(0,7,0,0), Padding = new(10,8,10,8) };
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

    static TextBox Editor(Panel body, double height, bool readOnly = false)
    {
        var editor = new TextBox { Height = height, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsReadOnly = readOnly, MaxLength = 100000 };
        body.Children.Add(editor);
        return editor;
    }

    internal void ShowNotes() => Open(Ui.Pick("Заметка", "Note"), (body, status) =>
    {
        var editor = Editor(body, 176);
        editor.IsEnabled = false;
        editor.Loaded += async (_, _) =>
        {
            try
            {
                editor.Text = await Task.Run(() => File.Exists(Note) ? File.ReadAllText(Note) : "");
                editor.IsEnabled = true;
                if (editor.IsVisible && Window.GetWindow(editor)?.IsActive == true) editor.Focus();
            }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        var save = AsyncButton(body, Ui.Pick("Сохранить заметку", "Save note") + "   ·   Ctrl+S", async () =>
        {
            if (!editor.IsEnabled) return;
            var text = editor.Text;
            await Task.Run(() =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Note)!);
                File.WriteAllText(Note + ".tmp", text);
                File.Move(Note + ".tmp", Note, true);
            });
            status.Text = Ui.Pick("Заметка сохранена", "Note saved");
        }, status);
        editor.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.S || Keyboard.Modifiers != ModifierKeys.Control) return;
            e.Handled = true;
            if (save.IsEnabled && !e.IsRepeat) save.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        };
    });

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

    internal void ShowLink() => Open(Ui.Pick("Ссылка", "Clean link"), (body, status) =>
    {
        var editor = Editor(body, 90);
        var clean = AsyncButton(body, "", () =>
        {
            editor.Text = CleanLink(string.IsNullOrWhiteSpace(editor.Text) ? Clipboard.GetText() : editor.Text);
            Clipboard.SetText(editor.Text);
            status.Text = Ui.Pick("Ссылка скопирована", "Link copied");
            return Task.CompletedTask;
        }, status);
        void Label() => clean.Content = string.IsNullOrWhiteSpace(editor.Text)
            ? Ui.Pick("Очистить ссылку в буфере обмена", "Clean link on clipboard")
            : Ui.Pick("Очистить и скопировать", "Clean and copy");
        editor.TextChanged += (_,_) => { Label(); status.Text = ""; };
        Label();
    });

    static BitmapSource ReadImage()
    {
        var image = Clipboard.GetImage() ?? throw new InvalidOperationException(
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

    internal void ShowQr() => Open(Ui.Pick("QR-код", "QR code"), (body, status) =>
    {
        var editor = Editor(body, 54);
        body.Tag = (Func<BitmapSource, Task>)(async image =>
        {
            var decoded = await Task.Run(() => DecodeQr(image));
            if (decoded == null) { status.Text = Ui.Pick("QR-код не найден.", "No QR code found."); return; }
            editor.Text = decoded;
            status.Text = Ui.Pick("QR-код прочитан", "QR code scanned");
        });
        var preview = new Image { Width = 134, Height = 134, Visibility = Visibility.Collapsed, Margin = new(0,10,0,0) };
        body.Children.Add(preview);
        editor.TextChanged += (_,_) => { preview.Source = null; preview.Visibility = Visibility.Collapsed; };
        AsyncButton(body, Ui.Pick("Создать QR-код и скопировать", "Create and copy QR code"), async () =>
        {
            var text = editor.Text;
            var image = await Task.Run(() => EncodeQr(text));
            if (!editor.IsVisible || text != editor.Text) return;
            preview.Source = image;
            preview.Visibility = Visibility.Visible;
            Clipboard.SetImage(image);
            status.Text = Ui.Pick("QR-код скопирован", "QR code copied");
        }, status);
        AsyncButton(body, Ui.Pick("Прочитать QR из буфера", "Scan clipboard"), async () =>
        {
            var image = ReadImage();
            var decoded = await Task.Run(() => DecodeQr(image));
            if (decoded == null) { status.Text = Ui.Pick("QR-код не найден.", "No QR code found."); return; }
            editor.Text = decoded;
            status.Text = Ui.Pick("QR-код прочитан", "QR code scanned");
        }, status);
    });

    internal void ShowImageTool() => Open(Ui.Pick("Текст с изображения", "Image to text"), (body, status) =>
    {
        var result = Editor(body, 100);
        body.Tag = (Func<BitmapSource, Task>)(async image =>
        {
            result.Text = await Task.Run(() => Recognize(image));
            status.Text = result.Text.Length == 0 ? Ui.Pick("Текст не найден.", "No text found.") : Ui.Pick("Распознавание завершено", "Text recognized");
        });
        AsyncButton(body, Ui.Pick("Распознать изображение из буфера", "Read clipboard image"), async () =>
        {
            var image = ReadImage();
            result.Text = await Task.Run(() => Recognize(image));
            status.Text = result.Text.Length == 0 ? Ui.Pick("Текст не найден.", "No text found.") : Ui.Pick("Распознавание завершено", "Text recognized");
        }, status);
        Button(body, Ui.Pick("Скопировать результат", "Copy text"), () =>
        {
            if (result.Text.Length > 0) Clipboard.SetText(result.Text);
        }, status);
    });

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
