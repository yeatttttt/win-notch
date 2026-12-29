using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace WinNotch.Windowing;

internal readonly record struct ShortcutKeys(uint Modifiers, uint VirtualKey)
{
    internal bool MatchesMessage(nint data)
    {
        uint packed=unchecked((uint)(long)data);
        return VirtualKey!=0&&(packed&0xF)==Modifiers&&(packed>>16)==VirtualKey;
    }
    internal static bool TryParse(string? text, out ShortcutKeys keys)
    {
        keys = default;
        if (string.IsNullOrWhiteSpace(text)) return true;
        var parts = text.Trim().Split('+', StringSplitOptions.TrimEntries);
        // Alt++ is the same physical OEM key as Alt+=.
        bool plus = parts.Length >= 3 && parts[^1] == "" && parts[^2] == "";
        if (plus) parts = [.. parts[..^2], "="];
        if (parts.Length < 2) return false;
        uint modifiers = 0;
        foreach (var part in parts[..^1])
        {
            uint bit = part.ToUpperInvariant() switch { "ALT" => 1, "CTRL" => 2, "SHIFT" => 4, _ => 0 };
            if (bit == 0 || (modifiers & bit) != 0) return false;
            modifiers |= bit;
        }
        if ((modifiers & 3) == 0) return false;
        string last = parts[^1].ToUpperInvariant();
        uint key = 0;
        if (last == "=") key = 0xBB;
        else if (last.Length == 1 && (last[0] is >= 'A' and <= 'Z' or >= '0' and <= '9')) key = last[0];
        else if (last.StartsWith('F') && int.TryParse(last[1..], out int function) && function is >= 1 and <= 24 && function != 12)
            key = (uint)(0x6F + function);
        if (key == 0) return false;
        keys = new(modifiers, key);
        return true;
    }
}

// Registered only during a recognized game. The hidden window remains reachable while the island is hidden.
internal sealed class GameShortcut : IDisposable
{
    const int Id = 0x4E57;
    const int WmHotkey = 0x0312;
    readonly HwndSource source;
    ShortcutKeys registered;
    internal event Action? Pressed;

    internal GameShortcut()
    {
        source = new HwndSource(new HwndSourceParameters("WinNotch.GameShortcut") { ParentWindow = new nint(-3), Width = 0, Height = 0 });
        source.AddHook(Receive);
    }

    internal bool Set(ShortcutKeys keys)
    {
        if (keys == registered) return true;
        if (registered.VirtualKey != 0) UnregisterHotKey(source.Handle, Id);
        registered = default;
        if (keys.VirtualKey == 0) return true;
        if (!RegisterHotKey(source.Handle, Id, keys.Modifiers | 0x4000, keys.VirtualKey)) return false;
        registered = keys;
        return true;
    }

    nint Receive(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WmHotkey && wParam == Id && registered.MatchesMessage(lParam))
        {
            handled = true;
            Pressed?.Invoke();
        }
        return 0;
    }

    public void Dispose()
    {
        Set(default);
        source.RemoveHook(Receive);
        source.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint hwnd, int id);
}
