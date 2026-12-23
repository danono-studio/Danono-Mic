// Developer check (--apptest <log>): runs the features in the background form, then restores the mic.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Pd200x;

static class AppTest
{
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, int flags, IntPtr extra);

    public static int Run(string logPath)
    {
        var log = new StringBuilder();
        int failed = 0;
        void Result(bool ok, string text)
        {
            if (!ok) failed++;
            log.AppendLine((ok ? "OK   " : "FAIL ") + text);
        }

        using var window = new MessageWindow();
        SynchronizationContext.SetSynchronizationContext(window);

        async void Body()
        {
            using var c = new Controller { NoSave = true };
            using var host = new Host(c, window, () => { }, () => { });
            Dictionary<ushort, int>? original = null;
            try
            {
                for (int i = 0; i < 50 && !c.Ready; i++) await Task.Delay(100);
                Result(c.Ready, "connected, EQ = " + (c.Ready ? c.EqName() : "?"));
                if (!c.Ready) return;
                original = await Task.Run(c.Mic.ReadSettings);
                c.Cfg.Effect = new EffectSettings();
                c.Cfg.PttMode = 0;
                c.Cfg.DeviceId = "";

                Task<int?> Read(ushort a) => Task.Run(() => c.Mic.Read(a));
                async Task Drain()
                {
                    var clock = Stopwatch.StartNew();
                    while (!c.Mic.Idle && clock.ElapsedMilliseconds < 10000) await Task.Delay(20);
                    await Task.Delay(300);
                }

                foreach (var p in c.Cfg.Profiles.Take(3))
                {
                    c.Apply(p);
                    await Drain();
                    var now = await Task.Run(c.Mic.ReadSettings);
                    var bad = p.Regs.Where(kv =>
                    {
                        var a = Convert.ToUInt16(kv.Key, 16);
                        return a is not (Reg.Color or Reg.Bright) && (!now.TryGetValue(a, out var v) || v != kv.Value);
                    }).Select(kv => kv.Key).ToList();
                    Result(bad.Count == 0, $"profile {p.Name}: EQ = {c.EqName()} {(bad.Count == 0 ? "" : "mismatch " + string.Join(",", bad))}");
                }

                c.Set(Reg.Light, 1);
                c.Set(Reg.Color, 6);
                c.Set(Reg.Bright, 100);
                await Drain();
                foreach (var mode in new[] { EffectMode.Breathe, EffectMode.Cycle, EffectMode.MuteStatus })
                {
                    c.SetEffect(new EffectSettings { Mode = mode, Speed = 9, Colors = new() { 1, 4, 6 } });
                    var colors = new HashSet<int>();
                    var brights = new HashSet<int>();
                    for (int i = 0; i < 12; i++)
                    {
                        await Task.Delay(180);
                        if (await Read(Reg.Color) is int col) colors.Add(col);
                        if (await Read(Reg.Bright) is int br) brights.Add(br);
                    }
                    bool ok = mode switch
                    {
                        EffectMode.Breathe => brights.Count > 3,
                        EffectMode.Cycle => colors.Count > 1,
                        _ => colors.Contains(c.Get(Reg.Mute) == 1 ? 1 : 4),
                    };
                    Result(ok, $"effect {mode}: colours [{string.Join(",", colors)}], {brights.Count} brightness values");
                }
                c.SetEffect(new EffectSettings());
                await Task.Delay(600);
                Result(await Read(Reg.Color) == 6 && await Read(Reg.Bright) == 100, "effect off restores colour and brightness");

                // push-to-talk with F24, a key nothing else uses
                c.Cfg.PttKey = "F24";
                c.Cfg.PttMode = 1;
                await Task.Delay(500);
                var released = await Read(Reg.Mute);
                keybd_event(0x87, 0, 0, IntPtr.Zero);
                await Task.Delay(500);
                var held = await Read(Reg.Mute);
                float level = c.LevelDb;
                keybd_event(0x87, 0, 2, IntPtr.Zero);
                await Task.Delay(500);
                var after = await Read(Reg.Mute);
                Result(released == 1 && held == 0 && after == 1, $"push-to-talk: released {released}, held {held}, released {after}");
                Result(level > -60, $"level reported by the mic while live: {level:0} dB");
                c.Cfg.PttMode = 0;
                await Task.Delay(400);

                c.Recorder.StartRecording();
                await Task.Delay(1500);
                c.Recorder.StopRecording();
                var wav = c.Recorder.Wav();
                Result(wav != null && wav.Length > 100000, $"test recording: {c.Recorder.RecordedSeconds:0.0} s");
                c.Recorder.StartRecording();
                await Task.Delay(700);
                c.Recorder.StopRecording();
                Result(c.Recorder.RecordedSeconds > 0.3, $"second take right away: {c.Recorder.RecordedSeconds:0.0} s");
                await Task.Delay(500);
                Result(!c.Recorder.Running, "input closed after recording");

                int gain = c.Get(Reg.Gain), mute = c.Get(Reg.Mute);
                var message = await AutoGain.Run(c, _ => { }, CancellationToken.None);
                await Drain();
                Result(c.Get(Reg.Mute) == mute && !c.Calibrating, $"auto gain ({gain} -> {c.Get(Reg.Gain)}): {message}");

                var file = logPath + ".export.json";
                c.Export(file);
                var count = c.Cfg.Profiles.Count;
                c.Import(file);
                Result(c.Cfg.Profiles.Count == count, $"export and import: {count} profiles");
                File.Delete(file);

                // the other-microphone path, exercised on the PD200X's own Windows endpoint
                var devices = AudioDevices.List();
                Result(devices.Count > 0, "microphones: " + string.Join(" | ", devices.Select(d => d.Name + (d.IsDefault ? " (default)" : ""))));
                if (devices.FirstOrDefault(d => d.IsDefault) is { } current)
                    Result(AudioDevices.SetDefault(current.Id), "set default (kept on the current one)");
                foreach (var device in devices)
                {
                    using var endpoint = AudioDevices.Open(device.Id);
                    bool ok = endpoint != null && endpoint.TryRead(out var muted, out var volume);
                    Result(ok, "endpoint volume readable: " + device.Name);
                }
                if (devices.FirstOrDefault(d => d.IsPd200x) is { } pd)
                {
                    using var endpoint = AudioDevices.Open(pd.Id)!;
                    endpoint.TryRead(out var muteBefore, out var volumeBefore);
                    endpoint.Mute = !muteBefore;
                    endpoint.Volume = volumeBefore > 50 ? volumeBefore - 10 : volumeBefore + 10;
                    endpoint.TryRead(out var muteNow, out var volumeNow);
                    Result(muteNow != muteBefore && volumeNow != volumeBefore, $"endpoint mute and volume change: {volumeBefore} -> {volumeNow}");
                    endpoint.Mute = muteBefore;
                    endpoint.Volume = volumeBefore;
                    c.Recorder.DeviceId = pd.Id;
                    c.Recorder.StartRecording();
                    await Task.Delay(1500);
                    c.Recorder.StopRecording();
                    Result(c.Recorder.RecordedSeconds > 0.5, $"recording by device id: {c.Recorder.RecordedSeconds:0.0} s");
                    c.Recorder.Stop();
                    c.Recorder.DeviceId = null;
                }

                c.Set(Reg.Mute, 0); // the mic's own mute silences every path
                await Drain();
                c.NoHid = true;
                c.Reconnect();
                for (int i = 0; i < 50 && !c.Ready; i++) await Task.Delay(100);
                Result(c.Ready && c.Generic, $"Windows-only mode: {c.DeviceName}");
                if (c.Generic)
                {
                    int g = c.Get(Reg.Gain), m = c.Get(Reg.Mute);
                    c.ToggleMute();
                    await Task.Delay(1000);
                    Result(c.Get(Reg.Mute) != m, "Windows-only mode: mute toggles");
                    c.Set(Reg.Mute, 0);
                    c.WindowVisible = true;
                    await Task.Delay(1500);
                    int before = c.Recorder.Buffers;
                    await Task.Delay(500);
                    Result(c.Recorder.Running && c.Recorder.Buffers > before,
                        $"Windows-only mode: level bar fed by {c.Recorder.Buffers - before} audio blocks in 0.5 s, {c.LevelDb:0} dB");
                    c.WindowVisible = false;
                    await Task.Delay(800);
                    Result(!c.Recorder.Running, "input closed when the window is hidden");
                    Result(c.ShiftGain(-4), $"Windows-only mode: gain {g} -> {c.Get(Reg.Gain)}");
                    c.Set(Reg.Gain, g);
                    c.Set(Reg.Mute, m);
                }
                c.NoHid = false;
                c.Reconnect();
                for (int i = 0; i < 50 && !(c.Ready && !c.Generic); i++) await Task.Delay(100);
                Result(c.Ready && !c.Generic, "back to full control");

                var saved = c.Capture("").Regs;
                saved[Reg.Phones.ToString("X4")] = 52;
                saved[Reg.Gain.ToString("X4")] = 61;
                c.Cfg.LastState = saved;
                c.Reconnect();
                for (int i = 0; i < 100 && !(c.Ready && c.Mic.Idle); i++) await Task.Delay(100);
                await Task.Delay(500);
                var back = await Task.Run(c.Mic.ReadSettings);
                Result(back[Reg.Phones] == 52 && back[Reg.Gain] == 61, $"reconnect restores saved settings (phones {back[Reg.Phones]}, gain {back[Reg.Gain]})");
            }
            catch (Exception e) { Result(false, e.ToString()); }
            finally
            {
                if (original != null)
                {
                    c.Cfg.PttMode = 0;
                    c.SetEffect(new EffectSettings());
                    await Task.Delay(400);
                    var restore = original.Where(kv => Reg.Writable(kv.Key) && kv.Key is not (Reg.Linkage or Reg.EqSelect)).ToList();
                    var diff = await Task.Run(() =>
                    {
                        foreach (var kv in restore) c.Mic.Write((kv.Key, kv.Value));
                        c.Mic.Write((Reg.Linkage, c.Cfg.LinkOffWhenMuted ? 1 : 0));
                        var now = c.Mic.ReadSettings();
                        return restore.Where(kv => !now.TryGetValue(kv.Key, out var v) || v != kv.Value)
                            .Select(kv => kv.Key.ToString("X4")).ToList();
                    });
                    Result(diff.Count == 0, diff.Count == 0 ? "mic restored" : "not restored: " + string.Join(",", diff));
                }
                File.WriteAllText(logPath, log.ToString());
                Native.PostQuitMessage(failed == 0 ? 0 : 1);
            }
        }

        window.Post(_ => Body(), null);
        MessageWindow.Loop();
        return failed == 0 ? 0 : 1;
    }
}
