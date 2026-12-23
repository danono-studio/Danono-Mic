// Developer check (--mictest <log>): records a few seconds in memory, reports levels, restores mute.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Pd200x;

static class MicTest
{
    [DllImport("winmm.dll")] static extern int waveInMessage(IntPtr device, int msg, out int p1, out int p2);
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern int waveInGetDevCapsW(IntPtr id, byte[] caps, int size);

    static string DefaultInput()
    {
        if (waveInMessage(new IntPtr(-1), 0x2015 /* preferred device */, out int id, out _) != 0) return "?";
        var caps = new byte[80];
        return waveInGetDevCapsW(new IntPtr(id), caps, caps.Length) == 0
            ? Encoding.Unicode.GetString(caps, 8, 64).TrimEnd('\0') : "?";
    }

    public static int Run(string logPath)
    {
        var log = new StringBuilder("default input: " + DefaultInput() + "\n");
        using var mic = new Mic();
        if (!mic.Open()) { File.WriteAllText(logPath, log + "no HID device"); return 1; }
        int? muted = mic.Read(Reg.Mute);
        var meter = new AudioMeter();
        try
        {
            var busy = SelfTest.MicInUse();
            if (busy != null) { log.AppendLine("skipped, mic in use by " + busy); return 2; }
            mic.Write((Reg.Mute, 0));
            Thread.Sleep(400);
            meter.StartRecording();
            Thread.Sleep(4000);
            meter.StopRecording();
            var wav = meter.Wav();
            if (wav == null) { log.AppendLine("no audio received"); return 1; }
            int n = (wav.Length - 44) / 2, peak = 0, nonZero = 0;
            double sum = 0;
            for (int i = 0; i < n; i++)
            {
                int s = BitConverter.ToInt16(wav, 44 + i * 2);
                peak = Math.Max(peak, Math.Abs(s));
                sum += (double)s * s;
                if (s != 0) nonZero++;
            }
            double Db(double v) => v <= 0 ? -96 : 20 * Math.Log10(v / 32768);
            log.AppendLine($"{n / 48000.0:0.0} s, peak {Db(peak):0.0} dB, rms {Db(Math.Sqrt(sum / n)):0.0} dB, non-zero {100.0 * nonZero / n:0}%");
            return 0;
        }
        finally
        {
            meter.Stop();
            if (muted is int m) mic.Write((Reg.Mute, m));
            log.AppendLine($"mute before {muted}, after {mic.Read(Reg.Mute)}");
            File.WriteAllText(logPath, log.ToString());
        }
    }
}
