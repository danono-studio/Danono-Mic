// Sets the mic gain from a few seconds of the user's speech.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Pd200x;

static class AutoGain
{
    const double TargetDb = -10; // loudest parts of normal speech

    public static async Task<string> Run(Controller c, Action<string> status, CancellationToken token)
    {
        if (!c.Ready) return "找不到麥克風";
        if (c.Calibrating || c.Recorder.Recording) return "請先停止錄音或校準";
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        int connection = c.Connection, manual = c.ManualMuteVersion;
        int mute = c.Get(Reg.Mute), original = c.Get(Reg.Gain), gain = original;
        bool keep = false;
        bool finished = false;
        // Run synchronously before detaching the old endpoint. An old continuation
        // must never stop a new recording or write to a replacement microphone.
        void Finish(bool restoreMute)
        {
            if (finished) return;
            finished = true;
            c.AbortCalibration = null;
            if (connection != c.Connection) return;
            c.Recorder.StopCalibration();
            if (!c.Ready) return;
            if (!keep && c.Get(Reg.Gain) != original) c.Set(Reg.Gain, original);
            if (restoreMute && manual == c.ManualMuteVersion && c.Get(Reg.Mute) != mute)
                c.AutomaticMute(mute);
        }
        c.AbortCalibration = restore => { Finish(restore); stop.Cancel(); };
        try
        {
            stop.Token.ThrowIfCancellationRequested();
            c.AutomaticMute(0);
            for (int round = 1; round <= 3; round++)
            {
                status($"第 {round} 次測量（最多 3 次）：請用平常的音量持續說話…");
                await Task.Delay(700, stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                c.Recorder.StartCalibration();
                await Task.Delay(5000, stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                c.Recorder.StopCalibration();
                if (c.Recorder.CalibrationFailure is { } why) return why + "，增益維持原本的數值。";
                var level = SpeechLevel(c.Recorder.CalibrationSamples());
                if (level == null) return "沒聽到說話聲，增益維持原本的數值。";
                double diff = TargetDb - level.Value;
                if (Math.Abs(diff) <= 3)
                {
                    keep = true;
                    return $"完成：增益 {gain}，說話最大音量約 {level:0} dB。";
                }
                if (!c.ShiftGain(Math.Clamp(diff, -20, 20))) break;
                gain = c.Get(Reg.Gain);
            }
            keep = true;
            return $"已把增益調到 {gain}。覺得不對可以再跑一次，或手動微調。";
        }
        catch (OperationCanceledException) { return "校準已取消。"; }
        finally { Finish(true); }
    }

    /// 95th percentile of the 30 ms block peaks that are louder than room noise; null if nobody spoke.
    static double? SpeechLevel(short[] samples)
    {
        var loud = new List<double>();
        for (int at = 0; at + 1440 <= samples.Length; at += 1440)
        {
            int peak = 0;
            for (int i = at; i < at + 1440; i++) peak = Math.Max(peak, Math.Abs((int)samples[i]));
            double db = peak == 0 ? -96 : 20 * Math.Log10(peak / 32768.0);
            if (db > -42) loud.Add(db);
        }
        if (loud.Count < 25) return null;
        loud.Sort();
        return loud[(int)(loud.Count * 0.95)];
    }
}
