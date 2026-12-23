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
        int mute = c.Get(Reg.Mute), original = c.Get(Reg.Gain), gain = original;
        bool keep = false;
        c.Calibrating = true;
        try
        {
            c.Set(Reg.Mute, 0);
            for (int round = 1; round <= 3; round++)
            {
                status($"第 {round} 次測量（最多 3 次）：請用平常的音量持續說話…");
                await Task.Delay(700, token);
                c.Recorder.StartRecording();
                await Task.Delay(5000, token);
                c.Recorder.StopRecording();
                if (c.Recorder.Failure is { } why) return why + "，增益維持原本的數值。";
                var level = SpeechLevel(c.Recorder.Take());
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
        catch (OperationCanceledException) { return "已取消，增益維持原本的數值。"; }
        finally
        {
            c.Recorder.StopRecording();
            if (!keep) c.Set(Reg.Gain, original);
            c.Set(Reg.Mute, mute);
            c.Calibrating = false;
        }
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
