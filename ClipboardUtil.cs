using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Bookmarks;

// Буфер обмена через Win32 напрямую. WPF Clipboard при занятом буфере (история Win+V, облако)
// повторяет попытки с паузами по 100 мс и может висеть секундами.
public static class ClipboardUtil
{
    public static IntPtr Owner { get; set; }
    static int _gen;

    const uint CF_UNICODETEXT = 13;
    const uint GMEM_MOVEABLE = 0x0002;

    [DllImport("user32.dll", SetLastError = true)] static extern bool OpenClipboard(IntPtr h);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll")] static extern IntPtr SetClipboardData(uint format, IntPtr mem);
    [DllImport("user32.dll")] static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr h);

    public static bool CopyText(string text) => Put(text);

    // Копируем с конца: первое значение остаётся в буфере последним (Ctrl+V вставит его),
    // остальные лежат в истории Win+V друг за другом. Буфер сами не чистим.
    // История Win+V читает буфер асинхронно: если сменить его раньше, чем она прочитала,
    // промежуточное значение теряется. Поэтому между значениями пауза и ожидание, пока буфер освободится.
    public static async Task CopyAsync(IReadOnlyList<(string Label, string Value)> items, int gapMs)
    {
        int gen = ++_gen;
        int gap = Math.Max(400, gapMs);
        try
        {
            for (int i = items.Count - 1; i >= 0; i--)
            {
                if (gen != _gen) return; // запущено новое копирование
                if (items.Count > 1) await WaitFree();
                if (!Put(items[i].Value)) { Toast.Show("Буфер занят", "Попробуй ещё раз"); return; }
                if (i > 0) await Task.Delay(gap);
            }
            // контроль: в буфере должно остаться первое значение (его вставит Ctrl+V)
            if (items.Count > 1)
            {
                await Task.Delay(150);
                if (gen != _gen) return;
                if (Read() != items[0].Value) { await WaitFree(); Put(items[0].Value); }
            }
            if (items.Count == 1) Toast.Show($"Скопировано: {items[0].Label}");
            else Toast.Show($"Скопировано: {string.Join(", ", items.Select(x => x.Label))}",
                            $"Ctrl+V вставит «{items[0].Label}», остальное в истории Win+V");
        }
        catch (Exception ex) { Toast.Show("Не удалось скопировать", ex.Message); }
    }

    // Ждём, пока буфер никто не держит открытым (например, служба истории Win+V)
    static async Task WaitFree()
    {
        for (int k = 0; k < 40; k++)
        {
            if (OpenClipboard(Owner)) { CloseClipboard(); return; }
            await Task.Delay(15);
        }
    }

    static string? Read()
    {
        for (int attempt = 0; attempt < 25; attempt++)
        {
            if (OpenClipboard(Owner))
            {
                try
                {
                    var h = GetClipboardData(CF_UNICODETEXT);
                    if (h == IntPtr.Zero) return null;
                    var p = GlobalLock(h);
                    if (p == IntPtr.Zero) return null;
                    try { return Marshal.PtrToStringUni(p); }
                    finally { GlobalUnlock(h); }
                }
                finally { CloseClipboard(); }
            }
            Thread.Sleep(8);
        }
        return null;
    }

    static bool Put(string text)
    {
        for (int attempt = 0; attempt < 25; attempt++)
        {
            if (OpenClipboard(Owner))
            {
                try
                {
                    EmptyClipboard();
                    var h = AllocText(text);
                    if (h == IntPtr.Zero) return false;
                    if (SetClipboardData(CF_UNICODETEXT, h) == IntPtr.Zero) { GlobalFree(h); return false; }

                    // в облачный буфер не синхронизируем (в локальную историю Win+V попадает)
                    var z = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)4u);
                    if (z != IntPtr.Zero)
                    {
                        var p = GlobalLock(z);
                        Marshal.WriteInt32(p, 0);
                        GlobalUnlock(z);
                        if (SetClipboardData(RegisterClipboardFormat("CanUploadToCloudClipboard"), z) == IntPtr.Zero) GlobalFree(z);
                    }
                    return true;
                }
                finally { CloseClipboard(); }
            }
            Thread.Sleep(8); // буфер занят другим процессом
        }
        return false;
    }

    static IntPtr AllocText(string s)
    {
        var h = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)(uint)((s.Length + 1) * 2));
        if (h == IntPtr.Zero) return h;
        var p = GlobalLock(h);
        Marshal.Copy(s.ToCharArray(), 0, p, s.Length);
        Marshal.WriteInt16(p, s.Length * 2, 0);
        GlobalUnlock(h);
        return h;
    }
}
