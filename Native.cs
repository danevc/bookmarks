using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Bookmarks;

static class Native
{
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

    // Тёмный заголовок у обычного окна
    public static void DarkTitleBar(IntPtr h)
    {
        int on = 1;
        if (DwmSetWindowAttribute(h, 20, ref on, 4) != 0) DwmSetWindowAttribute(h, 19, ref on, 4);
    }

    // Windows 11: скруглённые углы, тень и тонкая рамка у окна без заголовка (на Windows 10 просто игнорируется)
    public static void RoundedPopup(IntPtr h)
    {
        int round = 2;              // DWMWCP_ROUND
        DwmSetWindowAttribute(h, 33, ref round, 4);
        int border = 0x003E3430;    // #30343E в формате 0x00BBGGRR
        DwmSetWindowAttribute(h, 34, ref border, 4);
    }

    // Окно-тост не должно забирать фокус, иначе Ctrl+V уйдёт не туда
    public static void NoActivate(IntPtr h)
    {
        const int GWL_EXSTYLE = -20;
        SetWindowLong(h, GWL_EXSTYLE, GetWindowLong(h, GWL_EXSTYLE) | 0x08000000 /*NOACTIVATE*/ | 0x80 /*TOOLWINDOW*/);
    }
}

public sealed class HotkeyHost : IDisposable
{
    public const uint Alt = 1, Ctrl = 2, Shift = 4, Win = 8;
    readonly HwndSource _src;
    readonly Dictionary<int, Action> _map = new();
    int _next = 1;

    public HotkeyHost()
    {
        var p = new HwndSourceParameters("BookmarksHotkeys") { ParentWindow = new IntPtr(-3) }; // HWND_MESSAGE
        _src = new HwndSource(p);
        _src.AddHook(Hook);
    }

    public IntPtr Handle => _src.Handle;

    public bool Register(uint mods, uint vk, Action action)
    {
        int id = _next++;
        if (!Native.RegisterHotKey(_src.Handle, id, mods | 0x4000 /*NOREPEAT*/, vk)) return false;
        _map[id] = action;
        return true;
    }

    IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == 0x0312 && _map.TryGetValue(w.ToInt32(), out var a)) { handled = true; a(); }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        foreach (var id in _map.Keys) Native.UnregisterHotKey(_src.Handle, id);
        _src.Dispose();
    }
}
