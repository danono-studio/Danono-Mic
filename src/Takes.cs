// One in-memory 48 kHz mono take, shared by the capture thread and the UI.
using System;
using System.Collections.Generic;

namespace Pd200x;

sealed class Takes
{
    public readonly TakeBuffer Trial = new(), Calibration = new();
    public bool Recording => Trial.Recording || Calibration.Recording;

    public void Append(ReadOnlySpan<short> samples)
    {
        if (Calibration.Recording) Calibration.Append(samples);
        else if (Trial.Recording) Trial.Append(samples);
    }

    public void Fail(string why)
    {
        Trial.Fail(why);
        Calibration.Fail(why);
    }
}

sealed class TakeBuffer
{
    const int MaxSamples = 48000 * 60;
    readonly List<short> _take = new();
    public volatile bool Recording;
    public volatile string? Failure;

    public double RecordedSeconds { get { lock (_take) return _take.Count / 48000.0; } }
    public short[] Samples() { lock (_take) return _take.ToArray(); }

    public void Start()
    {
        lock (_take)
        {
            _take.Clear();
            Failure = null;
            Recording = true;
        }
    }

    public void Stop()
    {
        lock (_take) Recording = false;
    }

    public void Fail(string why)
    {
        lock (_take)
        {
            if (!Recording) return;
            Failure = why;
            Recording = false;
        }
    }

    public void Append(ReadOnlySpan<short> samples)
    {
        lock (_take)
        {
            if (!Recording) return;
            _take.AddRange(samples[..Math.Min(samples.Length, MaxSamples - _take.Count)]);
            if (_take.Count >= MaxSamples) Recording = false;
        }
    }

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
}
