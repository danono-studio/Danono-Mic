using System;
using System.Collections.Generic;

namespace Pd200x;

sealed partial class Host
{
    static void CheckTakesAndHid()
    {
        var takes = new Takes();
        takes.Trial.Start();
        takes.Append([1, -2, 3]);
        takes.Trial.Stop();
        var wav = takes.Trial.Wav();
        Check(wav?.Length == 50 && BitConverter.ToInt16(wav, 46) == -2, "trial WAV data");
        takes.Calibration.Start();
        takes.Append([4, 5]);
        takes.Trial.Stop();
        takes.Append([6]);
        Check(takes.Recording && !takes.Trial.Recording && takes.Calibration.Samples() is [4, 5, 6],
            "stopping trial cannot interrupt calibration");
        takes.Calibration.Stop();
        takes.Calibration.Start();
        takes.Append([7]);
        Check(takes.Calibration.Samples() is [7], "fresh calibration round");
        takes.Fail("capture failed");
        Check(!takes.Recording && takes.Calibration.Failure != null && takes.Trial.Failure == null
            && takes.Trial.RecordedSeconds == 3 / 48000.0 && wav.AsSpan().SequenceEqual(takes.Trial.Wav()),
            "calibration preserves trial WAV, duration and error state");
        takes.Trial.Start();
        takes.Append(new short[48000 * 60 + 1]);
        Check(!takes.Recording && takes.Trial.RecordedSeconds == 60, "trial time limit");

        var devices = new List<MicDevice> { new("A", "PD200X", false), new("B", "USB", true),
            new("C", "Other pd200x", false) };
        Check(Controller.ShouldLeaveHid("B", "A", devices), "return to selected USB mic");
        Check(!Controller.ShouldLeaveHid("", "A", devices) && !Controller.ShouldLeaveHid("missing", "A", devices),
            "keep HID in automatic mode or while preferred mic is missing");
        Check(!Controller.ShouldLeaveHid("A", "A", devices) && !Controller.ShouldLeaveHid("C", "A", devices),
            "no HID reconnect loop for either PD200X");
    }
}
