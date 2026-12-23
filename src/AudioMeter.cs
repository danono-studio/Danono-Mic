// Test recording, gain calibration and (for mics other than the PD200X) the level bar, from waveIn.
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Pd200x;

public sealed class AudioMeter
{
    [StructLayout(LayoutKind.Sequential)]
    struct WaveFormat { public short Tag, Channels; public int Rate, BytesPerSec; public short Align, Bits, Extra; }

    [StructLayout(LayoutKind.Sequential)]
    struct WaveHeader
    {
        public IntPtr Data; public int Length, Recorded; public IntPtr User; public int Flags, Loops;
        public IntPtr Next, Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WaveCaps
    {
        public short Mid, Pid; public int Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        public int Formats; public short Channels, Reserved;
    }

    [DllImport("winmm.dll")] static extern int waveInGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern int waveInGetDevCaps(IntPtr id, out WaveCaps caps, int size);
    [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr h, int id, ref WaveFormat f, IntPtr callback, IntPtr inst, int flags);
    [DllImport("winmm.dll")] static extern int waveInPrepareHeader(IntPtr h, IntPtr hdr, int size);
    [DllImport("winmm.dll")] static extern int waveInUnprepareHeader(IntPtr h, IntPtr hdr, int size);
    [DllImport("winmm.dll")] static extern int waveInAddBuffer(IntPtr h, IntPtr hdr, int size);
    [DllImport("winmm.dll")] static extern int waveInStart(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveInReset(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveInClose(IntPtr h);

    [DllImport("winmm.dll")] static extern int waveInMessage(IntPtr device, int msg, ref IntPtr p1, IntPtr p2);
    [DllImport("winmm.dll")] static extern int waveInMessage(IntPtr device, int msg, IntPtr p1, IntPtr p2);

    const int Samples = 1440, BufferCount = 4; // 30 ms each at 48 kHz

    /// Windows endpoint to record from; null means the PD200X.
    public string? DeviceId;

    Thread? _thread;
    volatile bool _run;
    public int Buffers;

    /// Peak level in dBFS, -60 when silent or stopped.
    public volatile float LevelDb = -60;

    public bool Running => _thread is { IsAlive: true };

    // ---- test recording, kept in memory only until exported ----
    const int MaxSamples = 48000 * 60;
    readonly System.Collections.Generic.List<short> _take = new();
    public volatile bool Recording;
    /// Why the last recording could not start; null if it did.
    public volatile string? Failure;

    public double RecordedSeconds { get { lock (_take) return _take.Count / 48000.0; } }

    public void StartRecording()
    {
        lock (_take) _take.Clear();
        Failure = null;
        Recording = true;
        Start();
    }

    public void StopRecording() => Recording = false;

    public short[] Take() { lock (_take) return _take.ToArray(); }

    /// The take as a 48 kHz mono 16-bit WAV file, or null if there is none.
    public byte[]? Wav()
    {
        lock (_take)
        {
            if (_take.Count == 0) return null;
            var stream = new System.IO.MemoryStream();
            var w = new System.IO.BinaryWriter(stream);
            int bytes = _take.Count * 2;
            w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVEfmt "u8); w.Write(16);
            w.Write((short)1); w.Write((short)1); w.Write(48000); w.Write(96000); w.Write((short)2); w.Write((short)16);
            w.Write("data"u8); w.Write(bytes);
            foreach (var s in _take) w.Write(s);
            w.Flush();
            return stream.ToArray();
        }
    }

    public void Start()
    {
        if (Running) return;
        _run = true;
        _thread = new Thread(Capture) { IsBackground = true };
        _thread.Start();
    }

    public void Stop()
    {
        _run = false;
        _thread?.Join(500);
        LevelDb = -60;
    }

    int FindDevice()
    {
        for (int i = 0; i < waveInGetNumDevs(); i++)
        {
            if (DeviceId != null) { if (EndpointId(i) == DeviceId) return i; }
            else if (waveInGetDevCaps(i, out var c, Marshal.SizeOf<WaveCaps>()) == 0 && c.Name.Contains("PD200X")) return i;
        }
        return -1;
    }

    static string? EndpointId(int device)
    {
        var size = IntPtr.Zero;
        if (waveInMessage(device, 0x0812 /* DRV_QUERYFUNCTIONINSTANCEIDSIZE */, ref size, IntPtr.Zero) != 0) return null;
        var memory = Marshal.AllocHGlobal(size);
        try { return waveInMessage(device, 0x0811 /* DRV_QUERYFUNCTIONINSTANCEID */, memory, size) == 0 ? Marshal.PtrToStringUni(memory) : null; }
        finally { Marshal.FreeHGlobal(memory); }
    }

    void Fail(string why)
    {
        if (!Recording) return; // only the level bar was asking
        Failure = why;
        Recording = false;
    }

    void Capture()
    {
        int device = FindDevice();
        if (device < 0) { Fail("找不到這支麥克風的錄音裝置"); return; }
        var format = new WaveFormat { Tag = 1, Channels = 1, Rate = 48000, BytesPerSec = 96000, Align = 2, Bits = 16 };
        using var ready = new AutoResetEvent(false);
        if (waveInOpen(out var handle, device, ref format, ready.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero,
                0x50000 /* CALLBACK_EVENT */) != 0) { Fail("無法開啟麥克風錄音，請檢查 Windows 的麥克風權限"); return; }

        int size = Marshal.SizeOf<WaveHeader>();
        var headers = new IntPtr[BufferCount];
        var data = new IntPtr[BufferCount];
        var samples = new short[Samples];
        try
        {
            for (int i = 0; i < BufferCount; i++)
            {
                data[i] = Marshal.AllocHGlobal(Samples * 2);
                headers[i] = Marshal.AllocHGlobal(size);
                Marshal.StructureToPtr(new WaveHeader { Data = data[i], Length = Samples * 2 }, headers[i], false);
                waveInPrepareHeader(handle, headers[i], size);
                waveInAddBuffer(handle, headers[i], size);
            }
            waveInStart(handle);
            int next = 0;
            while (_run)
            {
                if (!ready.WaitOne(200)) continue;
                while (_run)
                {
                    var h = Marshal.PtrToStructure<WaveHeader>(headers[next]);
                    if ((h.Flags & 1) == 0) break; // not done yet
                    int count = Math.Min(h.Recorded / 2, Samples);
                    Marshal.Copy(data[next], samples, 0, count);
                    int peak = 0;
                    for (int i = 0; i < count; i++) peak = Math.Max(peak, Math.Abs((int)samples[i]));
                    LevelDb = peak == 0 ? -60 : (float)Math.Max(-60, 20 * Math.Log10(peak / 32768.0));
                    if (Recording)
                        lock (_take)
                        {
                            for (int i = 0; i < count && _take.Count < MaxSamples; i++) _take.Add(samples[i]);
                            if (_take.Count >= MaxSamples) Recording = false;
                        }
                    Buffers++;
                    waveInAddBuffer(handle, headers[next], size);
                    next = (next + 1) % BufferCount;
                }
            }
        }
        finally
        {
            waveInReset(handle);
            for (int i = 0; i < BufferCount; i++)
            {
                if (headers[i] == IntPtr.Zero) continue;
                waveInUnprepareHeader(handle, headers[i], size);
                Marshal.FreeHGlobal(headers[i]);
                Marshal.FreeHGlobal(data[i]);
            }
            waveInClose(handle);
            LevelDb = -60;
        }
    }
}
