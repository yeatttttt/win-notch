using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
using WinNotch.Integration;
using ZXing;
using ZXing.Common;
using FormatException = System.FormatException;

namespace WinNotch.Widgets;

internal sealed class Toolbox : IDisposable
{
    ClipboardHistory? history;
    readonly List<string> files = [];
    readonly Dictionary<string, Window> windows = [];
    static string Note => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinNotch", "note.txt");

    void Open(string title, Action<StackPanel, TextBlock> build)
    {
        if (windows.TryGetValue(title, out var existing)) { existing.Activate(); return; }
        var body = new StackPanel { Margin = new(20) };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0,8,0,0) };
        var window = new Window
        {
            Title = title + " · WinNotch", Width = 480, SizeToContent = SizeToContent.Height, MaxHeight = 660,
#pragma warning disable WPF0001
            ThemeMode = ThemeMode.Dark,
#pragma warning restore WPF0001
            Background = new SolidColorBrush(Color.FromRgb(32,32,32)),
            WindowStartupLocation = WindowStartupLocation.CenterScreen, FontSize = 14,
            Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
        };
        build(body, status);
        body.Children.Add(status);
        windows.Add(title, window);
        window.Closed += (_, _) => windows.Remove(title);
        window.Show();
    }

    static void Button(Panel parent, string label, Action click, TextBlock status)
        => AsyncButton(parent, label, () => { click(); return Task.CompletedTask; }, status);

    static void AsyncButton(Panel parent, string label, Func<Task> click, TextBlock status)
    {
        var button = new Button { Content = label, Margin = new(0,5,0,0), Padding = new(10,4,10,4) };
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await click(); }
            catch (Exception ex) { status.Text = $"Не удалось выполнить действие. {ex.Message}"; }
            finally { button.IsEnabled = true; }
        };
        parent.Children.Add(button);
    }

    static TextBox Editor(Panel body, double height, bool readOnly = false)
    {
        var editor = new TextBox { Height = height, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsReadOnly = readOnly, MaxLength = 100000 };
        body.Children.Add(editor);
        return editor;
    }

    internal void ShowNotes() => Open("Заметка", (body, status) =>
    {
        var editor = Editor(body, 200);
        editor.IsEnabled = false;
        editor.Loaded += async (_, _) =>
        {
            try
            {
                editor.Text = await Task.Run(() => File.Exists(Note) ? File.ReadAllText(Note) : "");
                editor.IsEnabled = true;
            }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        AsyncButton(body, "Сохранить заметку", async () =>
        {
            if (!editor.IsEnabled) return;
            var text = editor.Text;
            await Task.Run(() =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Note)!);
                File.WriteAllText(Note + ".tmp", text);
                File.Move(Note + ".tmp", Note, true);
            });
            status.Text = "Заметка сохранена";
        }, status);
    });

    internal void ShowClipboard() => Open("Буфер обмена", (body, status) =>
    {
        var clipboard = history ??= new ClipboardHistory();
        var toggle = new CheckBox { Content = "Запоминать скопированный текст до выхода",
            IsChecked = clipboard.Enabled, Margin = new(0,0,0,8) };
        body.Children.Add(toggle);
        var list = new ListBox { Height = 190 };
        body.Children.Add(list);
        void Refresh()
        {
            list.ItemsSource = clipboard.Entries.Select(text => text.Length <= 120 ? text : text[..120] + "…").ToArray();
        }
        Refresh();
        clipboard.Changed += Refresh;
        body.Unloaded += (_, _) => clipboard.Changed -= Refresh;
        toggle.Click += (_, _) =>
        {
            if (clipboard.SetEnabled(toggle.IsChecked == true)) return;
            status.Text = "Не удалось подключиться к буферу обмена.";
            toggle.IsChecked = false;
        };
        Button(body, "Скопировать выбранное", () =>
        {
            int index = list.SelectedIndex;
            if (index >= 0) Clipboard.SetText(clipboard.Entries[index]);
        }, status);
        Button(body, "Очистить историю WinNotch", clipboard.Clear, status);
    });

    internal void ShowShelf() => Open("Полка файлов", (body, status) =>
    {
        body.Children.Add(new TextBlock { Text = "Перетащите файлы сюда и заберите их перетаскиванием обратно." ,
            TextWrapping = TextWrapping.Wrap, Margin = new(0,0,0,8) });
        var list = new ListBox { Height = 195, AllowDrop = true, SelectionMode = SelectionMode.Extended };
        body.Children.Add(list);
        void Refresh() => list.ItemsSource = files.ToArray();
        Refresh();
        list.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
            e.Handled = true;
        };
        list.Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
                foreach (var path in paths)
                    if (files.Count < 50 && !files.Contains(path, StringComparer.OrdinalIgnoreCase)) files.Add(path);
            Refresh();
            e.Handled = true;
        };
        Point start = default;
        list.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(list);
        list.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || list.SelectedItems.Count == 0) return;
            Vector offset = e.GetPosition(list) - start;
            if (Math.Abs(offset.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(offset.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            string[] paths = list.SelectedItems.Cast<string>().Where(path => File.Exists(path) || Directory.Exists(path)).ToArray();
            if (paths.Length != 0)
                DragDrop.DoDragDrop(list, new DataObject(DataFormats.FileDrop, paths), DragDropEffects.Copy);
        };
        Button(body, "Убрать выбранное с полки", () =>
        {
            foreach (var path in list.SelectedItems.Cast<string>().ToArray()) files.Remove(path);
            Refresh();
        }, status);
    });

    static readonly HashSet<string> Tracking = new(StringComparer.OrdinalIgnoreCase)
        { "fbclid", "gclid", "dclid", "msclkid", "igshid", "mc_cid", "mc_eid" };

    internal static string CleanLink(string text)
    {
        text = text.Trim();
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new FormatException("Введите ссылку HTTP или HTTPS.");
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

    internal void ShowLink() => Open("Чистая ссылка", (body, status) =>
    {
        var editor = Editor(body, 90);
        Button(body, "Вставить из буфера", () => editor.Text = Clipboard.GetText(), status);
        Button(body, "Очистить и скопировать", () =>
        {
            editor.Text = CleanLink(editor.Text);
            Clipboard.SetText(editor.Text);
            status.Text = "Ссылка скопирована";
        }, status);
    });

    static BitmapSource ReadImage()
    {
        var image = Clipboard.GetImage() ?? throw new InvalidOperationException(
            "Скопируйте изображение или сделайте снимок фрагмента через «Ножницы».");
        if ((long)image.PixelWidth * image.PixelHeight > 24000000)
            throw new InvalidOperationException("Изображение слишком большое.");
        var pixels = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        pixels.Freeze();
        return pixels;
    }

    internal static BitmapSource EncodeQr(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 1000)
            throw new FormatException("Введите от 1 до 1000 символов.");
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

    internal void ShowQr() => Open("QR-код", (body, status) =>
    {
        var editor = Editor(body, 80);
        var preview = new Image { Width = 220, Height = 220, Visibility = Visibility.Collapsed, Margin = new(0,10,0,0) };
        body.Children.Add(preview);
        Button(body, "Создать QR-код", () =>
        {
            preview.Source = EncodeQr(editor.Text);
            preview.Visibility = Visibility.Visible;
            status.Text = "";
        }, status);
        Button(body, "Скопировать изображение QR", () =>
        {
            if (preview.Source is BitmapSource image) Clipboard.SetImage(image);
        }, status);
        AsyncButton(body, "Прочитать QR из буфера", async () =>
        {
            var image = ReadImage();
            var decoded = await Task.Run(() => DecodeQr(image));
            if (decoded == null) { status.Text = "QR-код не найден."; return; }
            editor.Text = decoded;
            status.Text = "QR-код прочитан";
        }, status);
    });

    internal void ShowImageTool(bool color) => Open(color ? "Пипетка" : "Текст с изображения", (body, status) =>
    {
        var result = Editor(body, color ? 34 : 140);
        if (color)
        {
            var preview = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center,
                MaxWidth = 420, MaxHeight = 320, Margin = new(0,10,0,0), Cursor = Cursors.Cross };
            body.Children.Add(preview);
            Button(body, "Вставить изображение", () =>
            {
                preview.Source = ReadImage();
                status.Text = "Щёлкните по нужной точке изображения.";
            }, status);
            preview.MouseLeftButtonUp += (_, e) =>
            {
                if (preview.Source is not BitmapSource image || preview.ActualWidth <= 0 || preview.ActualHeight <= 0) return;
                Point p = e.GetPosition(preview);
                int x = Math.Clamp((int)(p.X / preview.ActualWidth * image.PixelWidth), 0, image.PixelWidth - 1);
                int y = Math.Clamp((int)(p.Y / preview.ActualHeight * image.PixelHeight), 0, image.PixelHeight - 1);
                var pixel = new byte[4];
                image.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
                result.Text = $"#{pixel[2]:X2}{pixel[1]:X2}{pixel[0]:X2}";
            };
        }
        else
        {
            AsyncButton(body, "Распознать изображение из буфера", async () =>
            {
                var image = ReadImage();
                result.Text = await Task.Run(() => Recognize(image));
                status.Text = result.Text.Length == 0 ? "Текст не найден." : "Распознавание завершено";
            }, status);
        }
        Button(body, "Скопировать результат", () =>
        {
            if (result.Text.Length > 0) Clipboard.SetText(result.Text);
        }, status);
    });

    internal static async Task<string> Recognize(BitmapSource source)
    {
        var engine = OcrEngine.TryCreateFromUserProfileLanguages() ??
            throw new InvalidOperationException("Установите компонент OCR для языка Windows.");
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

    public void Dispose()
    {
        foreach (var window in windows.Values.ToArray()) window.Close();
        history?.Dispose();
    }
}
