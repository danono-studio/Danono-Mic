// Developer check (--selftest <log>): writes each setting, reads it back, then restores the original.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace Pd200x;

static class SelfTest
{
    public static int Run(string logPath)
    {
        var log = new StringBuilder();
        int failed = 0;
        using var mic = new Mic();
        int meter = 0, meterMin = int.MaxValue, meterMax = 0;
        mic.Reported += (a, v) =>
        {
            if (a != Reg.Meter) return;
            Interlocked.Increment(ref meter);
            meterMin = Math.Min(meterMin, v);
            meterMax = Math.Max(meterMax, v);
        };
        if (!mic.Open()) { File.WriteAllText(logPath, "no device"); return 1; }

        var original = mic.ReadSettings();
        log.AppendLine($"read {original.Count} registers");

        void Check(string name, ushort addr, int value, bool readBack = true)
        {
            bool ack = mic.Write((addr, value));
            int? got = readBack ? mic.Read(addr) : null;
            bool ok = ack && (!readBack || got == value);
            if (!ok) failed++;
            log.AppendLine($"{(ok ? "OK  " : "FAIL")} {name} = {value} (ack {ack}, read {got})");
        }

        try
        {
            mic.Write((Reg.Host, 1));
            Check("light on", Reg.Light, 1);
            foreach (var c in Enumerable.Range(0, 10)) { Check("colour", Reg.Color, c); Thread.Sleep(150); }
            Check("brightness", Reg.Bright, 40);
            Check("gain", Reg.Gain, 53);
            Check("phones", Reg.Phones, 56);
            Check("monitor", Reg.Monitor, original[Reg.Monitor] == Reg.MonitorOn ? Reg.MonitorOff : Reg.MonitorOn);
            Check("nc", Reg.Nc, 1);
            Check("nc level", Reg.NcLevel, 1400);
            Check("comp", Reg.Comp, 1);
            Check("comp db", Reg.CompDb, Reg.DbToRaw(-20));
            Check("limiter", Reg.Lim, 1);
            Check("limiter db", Reg.LimDb, Reg.DbToRaw(-6));
            Check("linkage off", Reg.Linkage, 0, false);
            Check("eq band1 gain", (ushort)(Reg.EqFirst + 3), Reg.DbToRaw(1.5));

            var sw = Stopwatch.StartNew();
            int acks = 0;
            for (int i = 0; i < 20; i++) if (mic.Write((Reg.Bright, 30 + i * 2))) acks++;
            log.AppendLine($"20 quick writes: {acks} acked in {sw.ElapsedMilliseconds} ms");

            // Level meter only streams while live: unmute briefly, and only if no app is recording.
            var user = MicInUse();
            if (user == null)
            {
                Check("unmute", Reg.Mute, 0);
                meter = 0;
                Thread.Sleep(1500);
                log.AppendLine($"meter packets in 1.5 s: {meter} (raw {meterMin}..{meterMax})");
            }
            else log.AppendLine("meter test skipped, mic in use by " + user);
        }
        finally
        {
            var restore = original.Where(kv => Reg.Writable(kv.Key) && kv.Key != Reg.Linkage && kv.Key != Reg.EqSelect)
                .OrderBy(kv => kv.Key == Reg.Mute ? 0 : 1).ToList();
            foreach (var kv in restore) mic.Write((kv.Key, kv.Value));
            mic.Write((Reg.Linkage, 1));
            var now = mic.ReadSettings();
            var diff = restore.Where(kv => !now.TryGetValue(kv.Key, out var v) || v != kv.Value).ToList();
            if (diff.Count > 0) failed++;
            log.AppendLine(diff.Count == 0
                ? $"restored: all {restore.Count} written registers match the original"
                : "NOT RESTORED: " + string.Join(", ", diff.Select(kv => $"0x{kv.Key:X4}")));
            File.WriteAllText(logPath, log.ToString());
        }
        return failed == 0 ? 0 : 1;
    }

    /// Name of an app currently recording from a microphone, or null.
    public static string? MicInUse()
    {
        const string root = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
        string? Scan(RegistryKey? key)
        {
            if (key == null) return null;
            foreach (var name in key.GetSubKeyNames())
            {
                using var sub = key.OpenSubKey(name);
                if (name == "NonPackaged") { var n = Scan(sub); if (n != null) return n; continue; }
                if (sub?.GetValue("LastUsedTimeStop") is long stop && stop == 0) return name.Split('#').Last();
            }
            return null;
        }
        using var k = Registry.CurrentUser.OpenSubKey(root);
        return Scan(k);
    }
}
