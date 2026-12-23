// PD200X HID protocol. Framing and register map from https://github.com/letopg/pd200x-linux (MIT).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Pd200x;

public static class Reg
{
    public const ushort Mute = 0x2022, Gain = 0x2023, EqSelect = 0x2025, Comp = 0x2026, CompDb = 0x2027,
        Lim = 0x202C, LimDb = 0x202D, Phones = 0x2030, Monitor = 0x2031, Meter = 0x2034, Host = 0x2035,
        Light = 0x2036, Bright = 0x2037, Color = 0x2038, Linkage = 0x2039, Nc = 0x203A, NcLevel = 0x203B,
        EqFirst = 0x204D, EqLast = 0x206F;

    public const int MonitorOn = 2000, MonitorOff = 3000;

    /// Only these are ever written. 0x1008 (DFU) and 0x100A (factory reset) can never get through.
    public static bool Writable(ushort a) =>
        a is Mute or Gain or EqSelect or Comp or CompDb or Lim or LimDb or Phones or Monitor or Host
            or Light or Bright or Color or Linkage or Nc or NcLevel
        || (a >= EqFirst && a <= EqLast);

    public static int DbToRaw(double db) => (int)Math.Round(db * 10) + 2000;
    public static double RawToDb(int raw) => (raw - 2000) / 10.0;
}

public sealed class Mic : IDisposable
{
    const byte ReportId = 0x4B;
    const int TAck = 2, TWrite = 3, TRead = 4, TRange = 6;

    FileStream? _in, _out;
    Thread? _reader, _writer;
    volatile bool _alive;

    readonly object _requestLock = new();
    readonly object _pendingLock = new();
    Func<int, ushort[], bool>? _match;
    ushort[]? _reply;
    readonly ManualResetEventSlim _replied = new(false);

    readonly object _queueLock = new();
    readonly List<(ushort Key, (ushort, int)[] Pairs)> _queue = new();
    readonly AutoResetEvent _queued = new(false);

    public bool Connected => _alive;
    /// Raised for changes the mic reports on its own (knob, button, level meter). Background thread.
    public event Action<ushort, int>? Reported;
    public event Action? Disconnected;
    public event Action<string>? Error;

    public bool Open()
    {
        Close();
        var path = FindPath();
        if (path == null) return false;
        try
        {
            _in = OpenStream(path, FileAccess.Read);
            _out = OpenStream(path, FileAccess.Write);
        }
        catch (Exception e)
        {
            Error?.Invoke("無法開啟麥克風：" + e.Message);
            Close();
            return false;
        }
        _alive = true;
        _reader = new Thread(ReadLoop) { IsBackground = true };
        _writer = new Thread(WriteLoop) { IsBackground = true };
        _reader.Start();
        _writer.Start();
        return true;
    }

    public void Close()
    {
        _alive = false;
        _queued.Set();
        _in?.Dispose();
        _out?.Dispose();
        _in = _out = null;
        _writer?.Join(1000);
        lock (_queueLock) _queue.Clear();
    }

    public void Dispose() => Close();

    // ---- packets ----------------------------------------------------------

    static byte[] Build(int type, IReadOnlyList<ushort> words)
    {
        var p = new byte[64];
        p[0] = ReportId;
        p[1] = 0xC4;
        p[2] = (byte)(7 + words.Count * 2);
        p[5] = (byte)type;
        int i = 6;
        foreach (var w in words) { p[i++] = (byte)w; p[i++] = (byte)(w >> 8); }
        int sum = 0;
        for (int k = 1; k < i; k++) sum += p[k];
        int c = -sum & 0xFFFF;
        p[i] = (byte)c;
        p[i + 1] = (byte)(c >> 8);
        return p;
    }

    static bool Parse(byte[] r, out int type, out ushort[] words)
    {
        type = 0;
        words = Array.Empty<ushort>();
        if (r[0] != ReportId || r[1] != 0xC4) return false;
        int len = r[2];
        if (len < 7 || len + 1 > r.Length) return false;
        int sum = 0;
        for (int k = 1; k < len - 1; k++) sum += r[k];
        if (((sum + (r[len - 1] | r[len] << 8)) & 0xFFFF) != 0) return false;
        type = r[5];
        words = new ushort[(len - 7) / 2];
        for (int i = 0; i < words.Length; i++) words[i] = (ushort)(r[6 + i * 2] | r[7 + i * 2] << 8);
        return true;
    }

    void ReadLoop()
    {
        var stream = _in!;
        var buf = new byte[64];
        try
        {
            while (_alive)
            {
                int n = stream.ReadAsync(buf, 0, buf.Length).GetAwaiter().GetResult();
                if (n <= 0) break;
                if (!Parse(buf, out var type, out var w)) continue;
                if (type == TWrite)
                {
                    for (int i = 0; i + 1 < w.Length; i += 2) Reported?.Invoke(w[i], w[i + 1]);
                    continue;
                }
                lock (_pendingLock)
                {
                    if (_match != null && _match(type, w)) { _reply = w; _match = null; _replied.Set(); }
                }
            }
        }
        catch (Exception) { /* unplugged or closed */ }
        if (_alive && ReferenceEquals(stream, _in))
        {
            _alive = false;
            _queued.Set();
            Disconnected?.Invoke();
        }
    }

    ushort[]? Transfer(int type, IReadOnlyList<ushort> words, Func<int, ushort[], bool> match, int timeoutMs = 500)
    {
        lock (_requestLock)
        {
            var stream = _out;
            if (!_alive || stream == null) return null;
            lock (_pendingLock) { _reply = null; _replied.Reset(); _match = match; }
            try
            {
                stream.Write(Build(type, words), 0, 64);
                stream.Flush();
            }
            catch (Exception) { return null; }
            _replied.Wait(timeoutMs);
            lock (_pendingLock) { _match = null; return _reply; }
        }
    }

    // ---- reads ------------------------------------------------------------

    public int? Read(ushort addr)
    {
        var r = Transfer(TRead, new[] { addr }, (t, w) => t == TRead && w.Length >= 2 && w[0] == addr);
        return r == null ? null : r[1];
    }

    public void ReadRange(ushort first, int count, IDictionary<ushort, int> into)
    {
        for (int done = 0; done < count;)
        {
            ushort addr = (ushort)(first + done);
            int n = Math.Min(16, count - done);
            var r = Transfer(TRange, new[] { addr, (ushort)n },
                (t, w) => t == TRange && w.Length >= 2 && w[0] == addr && w[1] == n);
            if (r != null)
                for (int i = 0; i < n && i + 2 < r.Length; i++) into[(ushort)(addr + i)] = r[i + 2];
            else
                for (int i = 0; i < n; i++)
                    if (Read((ushort)(addr + i)) is int v) into[(ushort)(addr + i)] = v;
            done += n;
        }
    }

    public Dictionary<ushort, int> ReadSettings()
    {
        var d = new Dictionary<ushort, int>();
        ReadRange(Reg.Mute, 10, d);
        ReadRange(Reg.Lim, 10, d);
        ReadRange(Reg.Light, 6, d);
        ReadRange(Reg.EqFirst, Reg.EqLast - Reg.EqFirst + 1, d);
        return d;
    }

    // ---- writes -----------------------------------------------------------

    /// Writes one packet and waits for the mic's ack. Returns false if refused or unanswered.
    public bool Write(params (ushort Addr, int Value)[] pairs)
    {
        var words = new List<ushort>();
        foreach (var (a, v) in pairs)
        {
            if (!Reg.Writable(a) || v < 0 || v > 0xFFFF)
                throw new InvalidOperationException($"拒絕寫入 0x{a:X4} = {v}");
            words.Add(a);
            words.Add((ushort)v);
        }
        var ack = Transfer(TWrite, words, (t, _) => t == TAck);
        return ack != null && (ack.Length == 0 || ack[0] == 0);
    }

    /// Non-blocking write. A newer value for the same first register replaces the queued one.
    public void Queue(params (ushort, int)[] pairs)
    {
        if (!_alive || pairs.Length == 0) return;
        lock (_queueLock)
        {
            int i = _queue.FindIndex(q => q.Key == pairs[0].Item1);
            if (i >= 0) _queue[i] = (pairs[0].Item1, pairs);
            else _queue.Add((pairs[0].Item1, pairs));
        }
        _queued.Set();
    }

    public bool Idle { get { lock (_queueLock) return _queue.Count == 0; } }

    void WriteLoop()
    {
        int failures = 0;
        while (_alive)
        {
            (ushort, int)[]? next = null;
            lock (_queueLock)
                if (_queue.Count > 0) { next = _queue[0].Pairs; _queue.RemoveAt(0); }
            if (next == null) { _queued.WaitOne(200); continue; }
            try
            {
                if (Write(next)) failures = 0;
                else if (++failures == 3) Error?.Invoke("麥克風沒有回應寫入指令，請重新插拔 USB。");
            }
            catch (Exception e) { Error?.Invoke(e.Message); }
            // The vendor app spaces its EQ packets about 50 ms apart.
            Thread.Sleep(next.Length > 1 ? 50 : 8);
        }
    }

    // ---- device discovery -------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    struct InterfaceData { public int Size; public Guid Class; public int Flags; public IntPtr Reserved; }

    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr enumerator, IntPtr parent, int flags);
    [DllImport("setupapi.dll")]
    static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr dev, ref Guid g, int index, ref InterfaceData data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref InterfaceData data, IntPtr detail, int size,
        out int required, IntPtr dev);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disposition,
        uint flags, IntPtr template);

    static string? FindPath()
    {
        HidD_GetHidGuid(out var guid);
        var set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, 0x12); // present | interfaces
        try
        {
            for (int i = 0; ; i++)
            {
                var data = new InterfaceData { Size = Marshal.SizeOf<InterfaceData>() };
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data)) return null;
                SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out int size, IntPtr.Zero);
                var mem = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.WriteInt32(mem, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref data, mem, size, out size, IntPtr.Zero)) continue;
                    var path = Marshal.PtrToStringUni(mem + 4)!;
                    if (path.Contains("vid_352f&pid_0104", StringComparison.OrdinalIgnoreCase)) return path;
                }
                finally { Marshal.FreeHGlobal(mem); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    static FileStream OpenStream(string path, FileAccess access)
    {
        uint a = access == FileAccess.Read ? 0x80000000u : 0x40000000u;
        var h = CreateFile(path, a, 3, IntPtr.Zero, 3, 0x40000000 /* overlapped */, IntPtr.Zero);
        if (h.IsInvalid) throw new IOException("CreateFile 錯誤 " + Marshal.GetLastWin32Error());
        return new FileStream(h, access, 1, true);
    }
}
