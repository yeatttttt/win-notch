using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace WinNotch.Integration;

internal sealed class ClipboardHistory : IDisposable
{
    readonly HwndSource source = new(new HwndSourceParameters("WinNotch.Clipboard")
    {
        ParentWindow = new nint(-3), Width = 0, Height = 0
    });
    readonly List<string> entries = [];
    internal IReadOnlyList<string> Entries => entries;
    internal bool Enabled { get; private set; }
    internal event Action? Changed;

    internal ClipboardHistory() => source.AddHook(Receive);

    internal bool SetEnabled(bool enabled)
    {
        if (Enabled == enabled) return true;
        if (!enabled)
        {
            RemoveClipboardFormatListener(source.Handle);
            Enabled = false;
            Clear();
            return true;
        }
        Enabled = AddClipboardFormatListener(source.Handle);
        return Enabled;
    }

    internal void Clear()
    {
        entries.Clear();
        Changed?.Invoke();
    }

    nint Receive(nint h, int message, nint w, nint l, ref bool handled)
    {
        if (!Enabled || message != 0x031D) return 0;
        try
        {
            if (Clipboard.ContainsData("ExcludeClipboardContentFromMonitorProcessing")) return 0;
            if (Clipboard.ContainsData("CanIncludeInClipboardHistory") &&
                (Clipboard.GetData("CanIncludeInClipboardHistory") is not System.IO.MemoryStream flag ||
                    flag.Length < 4 || BitConverter.ToInt32(flag.ToArray(), 0) == 0)) return 0;
            if (!Clipboard.ContainsText()) return 0;
            string text = Clipboard.GetText();
            if (string.IsNullOrWhiteSpace(text) || text.Length > 16384) return 0;
            entries.Remove(text);
            entries.Insert(0, text);
            if (entries.Count > 20) entries.RemoveAt(20);
            Changed?.Invoke();
        }
        catch (ExternalException) { }
        return 0;
    }

    public void Dispose()
    {
        SetEnabled(false);
        source.Dispose();
    }

    [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(nint hwnd);
    [DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(nint hwnd);

}
