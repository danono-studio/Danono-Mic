// Plain Win32: hidden window with message loop, tray icon, hotkeys, timers, sounds.
// Nothing here loads WPF, so the background process stays small.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Pd200x;

static class Native
{
    public delegate IntPtr WndProc(IntPtr h, uint msg, IntPtr w, IntPtr l);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WNDCLASS
    {
        public uint style; public WndProc proc; public int clsExtra, wndExtra;
        public IntPtr instance, icon, cursor, background; public string? menu; public string name;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG { public IntPtr hwnd; public uint message; public IntPtr w, l; public uint time; public int x, y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct NOTIFYICONDATA
    {
        public int size; public IntPtr hwnd; public int id, flags, callback; public IntPtr icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string tip;
        public int state, stateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string info;
        public int version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string infoTitle;
        public int infoFlags; public Guid guid; public IntPtr balloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] public struct LASTINPUTINFO { public int size; public uint time; }
    [StructLayout(LayoutKind.Sequential)]
    public struct ICONINFO { public bool isIcon; public int x, y; public IntPtr mask, color; }
    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public int size, width, height; public short planes, bits; public int compression, sizeImage, xppm, yppm, used, important;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern ushort RegisterClass(ref WNDCLASS c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr CreateWindowEx(int ex, string cls, string name, int style, int x, int y, int w, int h,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr DefWindowProc(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] public static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr DispatchMessage(ref MSG m);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern void PostQuitMessage(int code);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string s);
    [DllImport("user32.dll")] public static extern IntPtr SetTimer(IntPtr h, IntPtr id, uint ms, IntPtr proc);
    [DllImport("user32.dll")] public static extern bool KillTimer(IntPtr h, IntPtr id);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref LASTINPUTINFO i);
    [DllImport("user32.dll")] public static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool AppendMenu(IntPtr menu, int flags, IntPtr id, string? text);
    [DllImport("user32.dll")] public static extern int TrackPopupMenu(IntPtr menu, int flags, int x, int y, int r, IntPtr h, IntPtr rect);
    [DllImport("user32.dll")] public static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr CreateIconIndirect(ref ICONINFO i);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int MessageBox(IntPtr h, string text, string title, int type);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER h, int usage, out IntPtr bits, IntPtr section, int offset);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateBitmap(int w, int h, int planes, int bpp, byte[] bits);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr o);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern bool Shell_NotifyIcon(int msg, ref NOTIFYICONDATA d);
    [DllImport("wtsapi32.dll")] public static extern bool WTSRegisterSessionNotification(IntPtr h, int flags);
    [DllImport("wtsapi32.dll")] public static extern bool WTSUnRegisterSessionNotification(IntPtr h);
    [DllImport("winmm.dll")] public static extern bool PlaySound(IntPtr sound, IntPtr module, int flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr LoadImage(IntPtr module, IntPtr name, int type, int w, int h, int flags);
    [DllImport("user32.dll")] public static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int w, int h, int step, IntPtr brush, int flags);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
}

/// A hidden top-level window (so it also receives broadcasts) and a matching SynchronizationContext.
sealed class MessageWindow : SynchronizationContext, IDisposable
{
    const uint WmRun = 0x8001;
    readonly ConcurrentQueue<(SendOrPostCallback, object?)> _posted = new();
    readonly Native.WndProc _proc; // kept alive for the lifetime of the window
    public IntPtr Handle { get; }
    public Func<uint, IntPtr, IntPtr, bool>? Message;

    public MessageWindow()
    {
        _proc = Proc;
        var c = new Native.WNDCLASS { proc = _proc, name = "DanonoMicHost", instance = Native.GetModuleHandle(null) };
        Native.RegisterClass(ref c);
        Handle = Native.CreateWindowEx(0, c.name, "Danono Mic", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, c.instance, IntPtr.Zero);
    }

    public override void Post(SendOrPostCallback d, object? state)
    {
        _posted.Enqueue((d, state));
        Native.PostMessage(Handle, WmRun, IntPtr.Zero, IntPtr.Zero);
    }

    IntPtr Proc(IntPtr h, uint msg, IntPtr w, IntPtr l)
    {
        try
        {
            if (msg == WmRun)
            {
                while (_posted.TryDequeue(out var item)) item.Item1(item.Item2);
                return IntPtr.Zero;
            }
            if (Message != null && Message(msg, w, l)) return IntPtr.Zero;
        }
        catch (Exception e) { Log.Write(e); }
        return Native.DefWindowProc(h, msg, w, l);
    }

    public static void Loop()
    {
        while (Native.GetMessage(out var m, IntPtr.Zero, 0, 0) > 0)
        {
            Native.TranslateMessage(ref m);
            Native.DispatchMessage(ref m);
        }
    }

    public void Dispose() => Native.DestroyWindow(Handle);
}

static class Log
{
    public static void Write(Exception e)
    {
        try
        {
            var path = Path.Combine(AppConfig.Folder, "error.log");
            Directory.CreateDirectory(AppConfig.Folder);
            if (File.Exists(path) && new FileInfo(path).Length > 200_000) File.Delete(path);
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {e}\n");
        }
        catch (Exception) { }
    }
}

/// Key names as stored in the config ("Ctrl+Alt+D1", "F8", "XButton1"); they match WPF's Key names.
static class Keys
{
    static readonly Dictionary<string, int> Map = Build();

    static Dictionary<string, int> Build()
    {
        var m = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["XButton1"] = 5, ["XButton2"] = 6, ["MButton"] = 4, ["Pause"] = 0x13, ["Capital"] = 0x14, ["CapsLock"] = 0x14,
            ["Space"] = 0x20, ["PageUp"] = 0x21, ["Prior"] = 0x21, ["PageDown"] = 0x22, ["Next"] = 0x22, ["End"] = 0x23,
            ["Home"] = 0x24, ["Left"] = 0x25, ["Up"] = 0x26, ["Right"] = 0x27, ["Down"] = 0x28, ["Insert"] = 0x2D,
            ["Multiply"] = 0x6A, ["Add"] = 0x6B, ["Subtract"] = 0x6D, ["Decimal"] = 0x6E, ["Divide"] = 0x6F,
            ["Scroll"] = 0x91, ["OemSemicolon"] = 0xBA, ["Oem1"] = 0xBA, ["OemPlus"] = 0xBB, ["OemComma"] = 0xBC,
            ["OemMinus"] = 0xBD, ["OemPeriod"] = 0xBE, ["OemQuestion"] = 0xBF, ["Oem2"] = 0xBF, ["OemTilde"] = 0xC0,
            ["Oem3"] = 0xC0, ["OemOpenBrackets"] = 0xDB, ["Oem4"] = 0xDB, ["Oem5"] = 0xDC, ["OemPipe"] = 0xDC,
            ["Oem6"] = 0xDD, ["OemCloseBrackets"] = 0xDD, ["Oem7"] = 0xDE, ["OemQuotes"] = 0xDE, ["OemBackslash"] = 0xE2,
        };
        for (char c = 'A'; c <= 'Z'; c++) m[c.ToString()] = c;
        for (int i = 0; i <= 9; i++) { m["D" + i] = '0' + i; m["NumPad" + i] = 0x60 + i; }
        for (int i = 1; i <= 24; i++) m["F" + i] = 0x6F + i;
        return m;
    }

    public static bool Known(string name) => Map.ContainsKey(name);

    public static bool TryParse(string text, out uint mods, out int vk)
    {
        mods = 0;
        var parts = text.Split('+');
        foreach (var p in parts[..^1]) mods |= p switch { "Alt" => 1u, "Ctrl" => 2u, "Shift" => 4u, _ => 0u };
        return Map.TryGetValue(parts[^1], out vk);
    }

    public static string Pretty(string text)
    {
        if (text.Length == 0) return "";
        var parts = text.Split('+');
        var k = parts[^1];
        parts[^1] = k switch
        {
            "XButton1" => "滑鼠側鍵 1", "XButton2" => "滑鼠側鍵 2", "MButton" => "滑鼠中鍵",
            _ => k.Length == 2 && k[0] == 'D' && char.IsDigit(k[1]) ? k[1..] : k
        };
        return string.Join("+", parts);
    }
}

/// The program's own icon at tray size; with a red dot in the corner while muted.
static class Icons
{
    public static IntPtr Make(bool muted)
    {
        int size = Math.Max(16, Native.GetSystemMetrics(49 /* small icon width */));
        var plain = Native.LoadImage(Native.GetModuleHandle(null), (IntPtr)32512, 1, size, size, 0);
        if (!muted) return plain;

        var header = new Native.BITMAPINFOHEADER { size = 40, width = size, height = -size, planes = 1, bits = 32 };
        var color = Native.CreateDIBSection(IntPtr.Zero, ref header, 0, out var bits, IntPtr.Zero, 0);
        var dc = Native.CreateCompatibleDC(IntPtr.Zero);
        var previous = Native.SelectObject(dc, color);
        Native.DrawIconEx(dc, 0, 0, plain, size, size, 0, IntPtr.Zero, 3);
        Native.SelectObject(dc, previous);
        Native.DeleteDC(dc);

        double radius = size * 0.3, center = size - radius;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                double d = Math.Sqrt((x + 0.5 - center) * (x + 0.5 - center) + (y + 0.5 - center) * (y + 0.5 - center));
                if (d <= radius) Marshal.WriteInt32(bits, (y * size + x) * 4, unchecked((int)0xFFF0484A));
            }

        var mask = Native.CreateBitmap(size, size, 1, 1, new byte[(size + 15) / 16 * 2 * size]);
        var info = new Native.ICONINFO { isIcon = true, mask = mask, color = color };
        var icon = Native.CreateIconIndirect(ref info);
        Native.DeleteObject(mask);
        Native.DeleteObject(color);
        Native.DestroyIcon(plain);
        return icon;
    }
}

/// Two short tones: falling when muting, rising when going live.
static class Sounds
{
    static readonly Dictionary<bool, IntPtr> Cache = new();

    public static void Mute(bool muted)
    {
        if (!Cache.TryGetValue(muted, out var memory))
        {
            var wav = Tones(muted ? new[] { 880.0, 520.0 } : new[] { 520.0, 880.0 });
            memory = Marshal.AllocHGlobal(wav.Length); // stays allocated: playback is asynchronous
            Marshal.Copy(wav, 0, memory, wav.Length);
            Cache[muted] = memory;
        }
        Native.PlaySound(memory, IntPtr.Zero, 0x0001 | 0x0004 /* async | from memory */);
    }

    static byte[] Tones(double[] frequencies)
    {
        const int rate = 22050, each = rate * 7 / 100;
        int bytes = each * frequencies.Length * 2;
        var stream = new MemoryStream();
        var w = new BinaryWriter(stream);
        w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVEfmt "u8); w.Write(16);
        w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(bytes);
        foreach (var f in frequencies)
            for (int i = 0; i < each; i++)
            {
                double envelope = Math.Min(1, Math.Min(i, each - i) / 120.0);
                w.Write((short)(Math.Sin(2 * Math.PI * f * i / rate) * envelope * 6000));
            }
        w.Flush();
        return stream.ToArray();
    }
}
