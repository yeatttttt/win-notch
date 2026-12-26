using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Input;

namespace WinNotch.Widgets;

internal sealed class FileShelf : DockPanel
{
    readonly string directory;
    readonly ListBox list = new() { SelectionMode = SelectionMode.Extended };
    readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Silver, Margin = new(0,0,0,8) };
    bool busy;

    internal FileShelf(string? storage = null)
    {
        directory = storage ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinNotch", "Shelf");
        Margin = new(12,5,12,12);
        DockPanel.SetDock(message, Dock.Top);
        Children.Add(message);
        list.SetResourceReference(ItemsControl.ItemTemplateProperty, "FileTile");
        list.SetResourceReference(ItemsControl.ItemsPanelProperty, "FileGrid");
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        Children.Add(list);
        Loaded += async (_,_) => await Refresh();
        Point start = default;
        list.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(list);
        list.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || list.SelectedItems.Count == 0) return;
            Vector offset = e.GetPosition(list) - start;
            if (Math.Abs(offset.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(offset.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            var paths = list.SelectedItems.Cast<Tile>().Select(file => file.FullName).ToArray();
            DragDrop.DoDragDrop(list, new DataObject(DataFormats.FileDrop, paths), DragDropEffects.Copy);
        };
    }

    internal sealed record Tile(string FullName, string Name, string Glyph, string Color, string Kind)
    {
        internal static Tile From(FileInfo file)
        {
            string ext = file.Extension.TrimStart('.').ToUpperInvariant();
            var (glyph, color) = ext switch
            {
                "XLS" or "XLSX" or "CSV" or "ODS" => ("\uE80A", "#53DA98"),
                "PDF" => ("\uEA90", "#FF7979"),
                "DOC" or "DOCX" or "RTF" or "ODT" => ("\uE8A5", "#76AEFF"),
                "PPT" or "PPTX" => ("\uE7F4", "#FF946B"),
                "ZIP" or "RAR" or "7Z" or "GZ" or "TAR" => ("\uF012", "#FFD06C"),
                "PNG" or "JPG" or "JPEG" or "WEBP" or "GIF" or "SVG" or "BMP" => ("\uEB9F", "#BF98FF"),
                "MP3" or "FLAC" or "WAV" or "OGG" or "M4A" => ("\uE8D6", "#F28CC3"),
                "MP4" or "WEBM" or "MKV" or "AVI" or "MOV" => ("\uE714", "#88D1FF"),
                "CS" or "JS" or "TS" or "PY" or "JSON" or "XML" or "HTML" or "CSS" or "CPP" => ("\uE943", "#76E5DD"),
                "MD" or "TXT" or "LOG" => ("\uE8A5", "#CED5E1"),
                "EXE" or "MSI" => ("\uECAA", "#8DA4FF"),
                _ => ("\uE7C3", "#ADB1BE")
            };
            return new(file.FullName, file.Name, glyph, color, ext.Length is > 0 and <= 6 ? ext : "•");
        }
    }

    async Task Refresh()
    {
        try
        {
            var entries = await Task.Run(() =>
                Directory.Exists(directory)
                    ? new DirectoryInfo(directory).GetFiles().OrderByDescending(file => file.LastWriteTimeUtc).Select(Tile.From).ToArray()
                    : []);
            list.ItemsSource = entries;
            message.Text = entries.Length == 0 ? Ui.Pick("Полка пуста. Перетащите файл на остров.", "Drop files on WinNotch to keep a copy here.") :
                Ui.Pick($"Файлов: {entries.Length} · Перетащите файл отсюда, чтобы забрать копию.", $"Files: {entries.Length} · Drag a file out to copy it.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            message.Text = Ui.Pick("Не удалось открыть полку файлов.", "Could not open files.");
        }
    }

    internal async Task SaveFiles(string[] paths)
    {
        if (busy) { message.Text = Ui.Pick("Дождитесь окончания текущего копирования.", "Wait for copying to finish."); return; }
        busy = true;
        message.Text = Ui.Pick("Копирование файлов…", "Copying files…");
        try
        {
            var result = await Task.Run(() => CopyFiles(directory, paths));
            await Refresh();
            if (result.Failed > 0)
                message.Text = Ui.Pick($"Сохранено: {result.Saved}. Пропущено: {result.Failed}. Полка принимает файлы.", $"Saved: {result.Saved}. Skipped: {result.Failed}. Only files are supported.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            message.Text = Ui.Pick("Не удалось сохранить файлы.", "Could not save files.");
        }
        finally { busy = false; }
    }

    internal static (int Saved, int Failed) CopyFiles(string directory, IEnumerable<string> paths)
    {
        Directory.CreateDirectory(directory);
        string incoming = Directory.CreateDirectory(Path.Combine(directory, ".incoming")).FullName;
        int saved = 0, failed = 0;
        foreach (var path in paths)
        {
            if (!Path.IsPathFullyQualified(path) || !File.Exists(path) ||
                string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), directory, StringComparison.OrdinalIgnoreCase))
            {
                failed++;
                continue;
            }

            string name = Path.GetFileName(path);
            string destination = Path.Combine(directory, name);
            string temporary = Path.Combine(incoming, $"{Guid.NewGuid():N}.tmp");
            try
            {
                File.Copy(path, temporary);
                for (int suffix = 2; File.Exists(destination); suffix++)
                    destination = Path.Combine(directory, $"{Path.GetFileNameWithoutExtension(name)} ({suffix}){Path.GetExtension(name)}");
                File.Move(temporary, destination);
                saved++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed++; }
            finally
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Trace.TraceWarning(ex.Message); }
            }
        }
        return (saved, failed);
    }
}
