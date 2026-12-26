// State shared by the window and the background process: a copy of the mic's registers,
// profiles, light effects and remembered settings. Runs on one thread; no WPF types.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Pd200x;

public sealed class Controller : IDisposable
{
    public readonly Mic Mic = new();
    public readonly AudioMeter Recorder = new();
    public AppConfig Cfg { get; private set; } = AppConfig.Load();
    readonly Dictionary<ushort, int> _regs = new();
    readonly SynchronizationContext _sync = SynchronizationContext.Current
        ?? throw new InvalidOperationException("Controller needs a message loop");
    readonly bool _readOnly;

    /// Settings changed: redraw.
    public event Action? Changed;
    public event Action<string>? Notice;
    public event Action<bool>? MuteChanged;
    public event Action? HotkeysChanged;

    public bool Ready { get; private set; }
    public bool VendorAppRunning { get; private set; }
    public string ActiveProfile { get; private set; } = "";
    /// The Windows endpoint in use when the mic is not controlled over HID.
    Endpoint? _other;
    /// True for mics other than the PD200X: only mute, volume and recording are available.
    public bool Generic => _other != null;
    public string DeviceName { get; private set; } = "";
    public string DeviceId { get; private set; } = "";
    long _rescanAt, _meterStarted;
    public bool WindowVisible;
    internal Action<bool>? AbortCalibration;
    public bool Calibrating => AbortCalibration != null;
    internal int Connection { get; private set; }
    internal int ManualMuteVersion { get; private set; }

    internal Action? LeavingDevice;

    /// Call while the old mic is still attached, before switching to another one.
    internal void LeaveDevice()
    {
        AbortCalibration?.Invoke(true);
        LeavingDevice?.Invoke();
        // Closing the mic drops queued writes, so let them go out first.
        for (int i = 0; i < 50 && !Mic.Idle; i++) Thread.Sleep(20);
        if (Mic.Connected) Thread.Sleep(80);
    }

    void InvalidateConnection()
    {
        Ready = false;
        AbortCalibration?.Invoke(false);
        Connection++;
        if (Cfg.PttRestore != null)
        {
            Cfg.PttRestore = null;
            Cfg.PttDevice = "";
            Save();
        }
    }
    /// Set by the developer test so it does not touch the user's config file.
    public bool NoSave;

    bool _connecting, _polling, _dirty, _disposed;
    long _lastSet;

    // input level as reported by the mic itself (only while unmuted)
    volatile float _level = -60;
    long _levelAt;

    // effect state: what was last sent to the mic, to avoid needless writes
    int _sentColor = -1, _sentBright = -1, _cycleIndex;
    bool _effectRunning;
    EffectMode _runningMode;
    double _phase;
    float _smoothed = -60;
    long _lastTick, _lastSwitch, _vendorChecked;
    string _lastRuleProfile = "";

    /// Developer check: treat every microphone like one without its own protocol.
    public bool NoHid;

    public Controller(bool readOnly = false, bool noHid = false)
    {
        _readOnly = readOnly;
        NoHid = noHid;
        Mic.Reported += OnReported;
        Mic.Disconnected += () => _sync.Post(_ => { if (!Generic) { InvalidateConnection(); Changed?.Invoke(); } }, null);
        Mic.Error += m => _sync.Post(_ => Notice?.Invoke(m), null);
        Connect();
    }

    void OnReported(ushort a, int v)
    {
        if (a == Reg.Meter)
        {
            _level = (float)Math.Max(-60, Reg.RawToDb(v));
            Interlocked.Exchange(ref _levelAt, Environment.TickCount64);
            return;
        }
        _sync.Post(_ =>
        {
            if (!Ready || Generic || _effectRunning && a is Reg.Color or Reg.Bright) return;
            Store(a, v);
            _dirty = true;
            Changed?.Invoke();
        }, null);
    }

    public float LevelDb => Generic ? (Recorder.Running ? Recorder.LevelDb : -60)
        : Environment.TickCount64 - Interlocked.Read(ref _levelAt) < 300 ? _level : -60;

    public int Get(ushort a, int fallback = 0) => _regs.TryGetValue(a, out var v) ? v : fallback;

    void Store(ushort a, int v, bool automatic = false)
    {
        bool muteFlip = a == Reg.Mute && _regs.TryGetValue(a, out var old) && old != v;
        _regs[a] = v;
        if (muteFlip && !automatic)
        {
            ManualMuteVersion++;
            AbortCalibration?.Invoke(false);
        }
        if (muteFlip) MuteChanged?.Invoke(v == 1);
    }

    public void Set(ushort a, int v) => Write(a, v, false);
    internal void AutomaticMute(int value) => Write(Reg.Mute, value, true);

    void Write(ushort a, int v, bool automatic)
    {
        if (!Ready || _readOnly) return;
        if (a == Reg.Mute && !automatic && Get(a) == v)
        {
            ManualMuteVersion++;
            AbortCalibration?.Invoke(false);
        }
        if (_other != null)
        {
            if (a == Reg.Mute) _other.Mute = v == 1;
            else if (a == Reg.Gain) _other.Volume = v;
            else return;
            Store(a, v, automatic);
            _lastSet = Environment.TickCount64;
            Changed?.Invoke();
            return;
        }
        Store(a, v, automatic);
        _lastSet = Environment.TickCount64;
        if (a != Reg.Mute) _dirty = true;
        Mic.Queue((a, v));
        if (a == Reg.Color) _sentColor = -1;
        if (a == Reg.Bright) _sentBright = -1;
        Changed?.Invoke();
    }

    public async void Connect()
    {
        if (_connecting || Ready || _disposed) return;
        _connecting = true;
        try
        {
            int connection = Connection;
            var devices = AudioDevices.List();
            var chosen = devices.FirstOrDefault(d => d.Id == Cfg.DeviceId);
            Dictionary<ushort, int>? read = null;
            if (!NoHid && (chosen == null || chosen.IsPd200x))
                read = await Task.Run(() =>
                {
                    if (!Mic.Open()) return null;
                    Mic.Write((Reg.Host, 1)); // the vendor app sends this on connect
                    return Mic.ReadSettings();
                });
            if (_disposed || connection != Connection) return;
            if (read == null)
            {
                UseWindows(chosen ?? devices.FirstOrDefault(d => d.IsDefault) ?? devices.FirstOrDefault());
                return;
            }
            if (!read.ContainsKey(Reg.Mute) || !read.ContainsKey(Reg.EqLast)) return;
            DeviceName = "PD200X";
            DeviceId = devices.FirstOrDefault(d => d.IsPd200x)?.Id ?? "";
            Recorder.DeviceId = null;
            _regs.Clear();
            foreach (var kv in read) _regs[kv.Key] = kv.Value;
            Ready = true;
            _effectRunning = false;
            _sentColor = _sentBright = -1;
            if (!_readOnly)
            {
                // Linkage cannot be read back, so the saved choice is authoritative.
                Mic.Queue((Reg.Linkage, Cfg.LinkOffWhenMuted ? 1 : 0));
                if (Cfg.RestoreOnConnect && Cfg.LastState != null) Restore(Cfg.LastState);
                else _dirty = true;
            }
            Changed?.Invoke();
        }
        catch (Exception e) { Log.Write(e); }
        finally { _connecting = false; }
    }

    /// Drops the connection; the slow tick opens it again and restores the settings.
    public void Reconnect()
    {
        AbortCalibration?.Invoke(true);
        InvalidateConnection();
        _other?.Dispose();
        _other = null;
        Changed?.Invoke();
    }

    // ---- choosing a microphone --------------------------------------------

    void UseWindows(MicDevice? device)
    {
        if (device == null || AudioDevices.Open(device.Id) is not { } endpoint) return;
        if (!endpoint.TryRead(out var mute, out var volume)) { endpoint.Dispose(); return; }
        Mic.Close();
        _other = endpoint;
        DeviceName = device.Name;
        DeviceId = device.Id;
        Recorder.DeviceId = device.Id;
        _regs.Clear();
        _regs[Reg.Mute] = mute ? 1 : 0;
        _regs[Reg.Gain] = volume;
        _effectRunning = false;
        Ready = true;
        Changed?.Invoke();
    }

    /// "" picks automatically: the PD200X if present, otherwise the Windows default.
    public void SelectDevice(string id)
    {
        if (_readOnly) return;
        AbortCalibration?.Invoke(true);
        Cfg.DeviceId = id;
        Save();
        if (_effectRunning) RestoreLight();
        _lastSet = 0;
        Remember();
        Recorder.StopRecording();
        Recorder.Stop();
        if (id != DeviceId) LeaveDevice();
        Reconnect();
        Connect();
    }

    /// Raises or lowers the gain by about this many dB. False if it cannot go further.
    public bool ShiftGain(double db)
    {
        if (_other != null)
        {
            if (!_other.Shift((float)db) || !_other.TryRead(out _, out var volume)) return false;
            Store(Reg.Gain, volume);
            Changed?.Invoke();
            return true;
        }
        int next = Math.Clamp(Get(Reg.Gain) + (int)Math.Round(db), 0, 100);
        if (next == Get(Reg.Gain)) return false;
        Set(Reg.Gain, next);
        return true;
    }

    /// Follows changes made elsewhere and notices when a better microphone appears or this one leaves.
    void PollWindows()
    {
        if (!_other!.TryRead(out var mute, out var volume)) { Reconnect(); return; }
        bool changed = false;
        if (Get(Reg.Mute) != (mute ? 1 : 0)) { Store(Reg.Mute, mute ? 1 : 0); changed = true; }
        if (Get(Reg.Gain) != volume) { Store(Reg.Gain, volume); changed = true; }
        if (changed) Changed?.Invoke();

        if (Calibrating || Recorder.Recording || Environment.TickCount64 - _rescanAt < 3000) return;
        _rescanAt = Environment.TickCount64;
        var devices = AudioDevices.List();
        var chosen = devices.FirstOrDefault(d => d.Id == Cfg.DeviceId);
        bool move;
        if (devices.All(d => d.Id != DeviceId)) move = true;
        else if (chosen != null) move = chosen.Id != DeviceId;
        // In automatic mode: go to the PD200X once it can be controlled, otherwise follow the Windows default.
        else move = !NoHid && devices.Any(d => d.IsPd200x) && Mic.Open()
                    || !devices.Any(d => d.IsPd200x && d.Id == DeviceId) && devices.Any(d => d.IsDefault && d.Id != DeviceId);
        if (move) { LeaveDevice(); Reconnect(); }
    }

    // ---- remembered settings ----------------------------------------------

    void Restore(Dictionary<string, int> saved)
    {
        var eq = EqValues();
        bool eqChanged = false;
        int count = 0;
        foreach (var (key, value) in saved)
        {
            if (!ushort.TryParse(key, System.Globalization.NumberStyles.HexNumber, null, out var a)) continue;
            if (value < 0 || value > 0xFFFF || Get(a, -1) == value) continue;
            if (a >= Reg.EqFirst && a <= Reg.EqLast) { eq[a - Reg.EqFirst] = value; eqChanged = true; }
            else if (ProfileRegs.Contains(a) || a == Reg.Phones) { Set(a, value); count++; }
        }
        if (eqChanged) ApplyEq(eq);
        if (count > 0 || eqChanged) Notice?.Invoke("已還原上次的麥克風設定");
    }

    void Remember()
    {
        if (!_dirty || !Ready || Generic || _readOnly || Environment.TickCount64 - _lastSet < 1500) return;
        _dirty = false;
        var state = Capture("").Regs;
        if (_regs.TryGetValue(Reg.Phones, out var phones)) state[Reg.Phones.ToString("X4")] = phones;
        Cfg.LastState = state;
        Save();
    }

    // ---- common actions ---------------------------------------------------

    public void ToggleMute() => Set(Reg.Mute, Get(Reg.Mute) == 1 ? 0 : 1);
    public void ToggleLight() => Set(Reg.Light, Get(Reg.Light) == 1 ? 0 : 1);

    public void SetLinkage(bool on)
    {
        Cfg.LinkOffWhenMuted = on;
        Save();
        // The mute-status effect needs the light to stay on; it restores this when it stops.
        if (Ready && !(_effectRunning && _runningMode == EffectMode.MuteStatus)) Mic.Queue((Reg.Linkage, on ? 1 : 0));
    }

    public void SetHotkey(string id, string value)
    {
        Cfg.Hotkeys[id] = value;
        Save();
        HotkeysChanged?.Invoke();
    }

    public void Save()
    {
        if (_readOnly || NoSave) return;
        try { Cfg.Save(); }
        catch (Exception e) { Notice?.Invoke("設定檔存檔失敗：" + e.Message); }
    }

    public void Export(string path) => Cfg.SaveTo(path);

    /// Replaces the whole configuration with an exported one. Throws if the file is not one.
    public void Import(string path)
    {
        var imported = AppConfig.LoadFrom(path);
        Cfg.SaveTo(System.IO.Path.Combine(AppConfig.Folder, "config.before-import.json"));
        imported.PttDevice = Cfg.PttDevice;
        imported.PttRestore = Cfg.PttRestore; // belongs to this computer's mic right now, not to the file
        Cfg = imported;
        _lastRuleProfile = "";
        _dirty = false;
        Save();
        HotkeysChanged?.Invoke();
        _sentColor = _sentBright = -1;
        if (Ready && !Generic && !_readOnly)
        {
            Mic.Queue((Reg.Linkage, Cfg.LinkOffWhenMuted ? 1 : 0));
            if (Cfg.LastState != null) Restore(Cfg.LastState);
        }
        Changed?.Invoke();
    }

    // ---- EQ ---------------------------------------------------------------

    static ushort BandBase(int band) => (ushort)(Reg.EqFirst + band * EqPresets.Fields);

    public int[] EqValues() =>
        Enumerable.Range(0, EqPresets.Bands * EqPresets.Fields).Select(i => Get((ushort)(Reg.EqFirst + i))).ToArray();

    public int Band(int band, int field) => Get((ushort)(BandBase(band) + field));

    public void SetBand(int band, int field, int value)
    {
        if (!Ready || Generic || _readOnly) return;
        _regs[(ushort)(BandBase(band) + field)] = value;
        _lastSet = Environment.TickCount64;
        _dirty = true;
        SelectCustomEq();
        QueueBand(band);
        Changed?.Invoke();
    }

    void SelectCustomEq()
    {
        Mic.Queue((Reg.Host, 1));
        Mic.Queue((Reg.EqSelect, 20));
    }

    void QueueBand(int band)
    {
        ushort b = BandBase(band);
        Mic.Queue(Enumerable.Range(0, EqPresets.Fields).Select(i => ((ushort)(b + i), Get((ushort)(b + i)))).ToArray());
    }

    public void ApplyEq(int[] values)
    {
        if (!Ready || Generic || _readOnly || values.Length != EqPresets.Bands * EqPresets.Fields) return;
        for (int i = 0; i < values.Length; i++) _regs[(ushort)(Reg.EqFirst + i)] = values[i];
        _lastSet = Environment.TickCount64;
        _dirty = true;
        SelectCustomEq();
        for (int b = 0; b < EqPresets.Bands; b++) QueueBand(b);
        Changed?.Invoke();
    }

    /// Name of the preset matching the mic's EQ; settings of switched-off bands are ignored.
    public string EqName()
    {
        var now = EqValues();
        bool Same(int[] p) => Enumerable.Range(0, EqPresets.Bands).All(b =>
        {
            int at = b * EqPresets.Fields;
            if (p[at] != now[at]) return false;
            if (p[at] == 0) return true;
            int fields = b < 5 ? EqPresets.Fields : 3; // filters: only on/off, type, frequency
            return Enumerable.Range(0, fields).All(f => p[at + f] == now[at + f]);
        });
        return EqPresets.All.Concat(Cfg.CustomEqs).FirstOrDefault(e => e.Values.Length == now.Length && Same(e.Values))?.Name
               ?? "自訂";
    }

    // ---- profiles ---------------------------------------------------------

    static readonly ushort[] ProfileRegs =
    {
        Reg.Gain, Reg.Monitor, Reg.Nc, Reg.NcLevel, Reg.Comp, Reg.CompDb, Reg.Lim, Reg.LimDb,
        Reg.Light, Reg.Color, Reg.Bright
    };

    public Profile Capture(string name)
    {
        var p = new Profile { Name = name, Effect = Cfg.Effect.Clone() };
        foreach (var a in ProfileRegs.Concat(Enumerable.Range(Reg.EqFirst, Reg.EqLast - Reg.EqFirst + 1).Select(x => (ushort)x)))
            if (_regs.TryGetValue(a, out var v)) p.Regs[a.ToString("X4")] = v;
        return p;
    }

    public void Apply(Profile p)
    {
        if (!Ready || Generic || _readOnly) return;
        var eq = EqValues();
        bool hasEq = false;
        if (p.Effect != null)
        {
            // A profile without an effect only stops the current one; it keeps the chosen colours and speed.
            var effect = (p.Effect.Mode == EffectMode.None ? Cfg.Effect : p.Effect).Clone();
            effect.Mode = p.Effect.Mode;
            SetEffect(effect);
        }
        foreach (var (key, value) in p.Regs)
        {
            if (!ushort.TryParse(key, System.Globalization.NumberStyles.HexNumber, null, out var a)) continue;
            if (a >= Reg.EqFirst && a <= Reg.EqLast) { eq[a - Reg.EqFirst] = value; hasEq = true; }
            else if (ProfileRegs.Contains(a) && value >= 0 && value <= 0xFFFF) Set(a, value);
        }
        if (hasEq) ApplyEq(eq);
        ActiveProfile = p.Name;
        Changed?.Invoke();
        Notice?.Invoke("已套用設定檔：" + p.Name);
    }

    public void ApplyIndex(int i)
    {
        if (i < Cfg.Profiles.Count) Apply(Cfg.Profiles[i]);
    }

    public void DeleteProfile(Profile p)
    {
        Cfg.Profiles.Remove(p);
        Cfg.Rules.RemoveAll(r => r.Profile == p.Name);
        if (Cfg.FallbackProfile == p.Name) Cfg.FallbackProfile = "";
        Save();
    }

    // ---- light effects ----------------------------------------------------

    public void SetEffect(EffectSettings e)
    {
        Cfg.Effect = e;
        _sentColor = _sentBright = -1;
        _cycleIndex = 0;
        _phase = 0;
        Save();
        Changed?.Invoke();
    }

    public bool NeedsFastTick => Cfg.Effect.Mode != EffectMode.None || _effectRunning || Recorder.Recording || Recorder.Running
        || Generic && WindowVisible;

    /// Recording and light effects. The host calls this often.
    public void FastTick()
    {
        if (Recorder.Recording && !Ready) Recorder.StopRecording();
        // Other mics report no level of their own, so the input stays open while the window shows the bar.
        if (Ready && Generic && WindowVisible)
        {
            if (!Recorder.Running && Environment.TickCount64 - _meterStarted > 2000)
            {
                _meterStarted = Environment.TickCount64;
                Recorder.Start();
            }
        }
        else if (!Recorder.Recording && Recorder.Running) Recorder.Stop(); // close the input as soon as possible

        if (!Ready || Generic || _readOnly) return;
        var e = Cfg.Effect;
        bool run = e.Mode != EffectMode.None && Get(Reg.Light) == 1;
        // A different effect starts from the saved colour, brightness and linkage again.
        if (_effectRunning && (!run || e.Mode != _runningMode)) RestoreLight();
        if (!run) return;
        if (!_effectRunning)
        {
            _effectRunning = true;
            _runningMode = e.Mode;
            _sentColor = _sentBright = -1;
            // Keep the light on while muted so the status colour can be seen.
            if (e.Mode == EffectMode.MuteStatus) Mic.Queue((Reg.Linkage, 0));
        }

        long now = Environment.TickCount64;
        if (now - _lastTick < 100) return; // at most ~10 light writes per second
        double dt = Math.Min(0.5, (now - _lastTick) / 1000.0);
        _lastTick = now;

        var colors = e.Colors.Count > 0 ? e.Colors : new List<int> { Get(Reg.Color) };
        int min = Math.Min(e.MinBright, e.MaxBright), max = Math.Max(e.MinBright, e.MaxBright);
        float level = LevelDb;
        _smoothed = level > _smoothed ? level : Math.Max(level, _smoothed - 4);
        double loud = Math.Clamp((_smoothed + 45) / 35.0, 0, 1); // -45 dB quiet .. -10 dB loud

        int color = Get(Reg.Color), bright = Get(Reg.Bright);
        switch (e.Mode)
        {
            case EffectMode.Breathe:
                double period = 8.5 - e.Speed * 0.7;
                double next = _phase + dt / period;
                if (next >= 1) { next -= 1; _cycleIndex++; }
                _phase = next;
                bright = (int)Math.Round(min + (max - min) * (0.5 - 0.5 * Math.Cos(_phase * 2 * Math.PI)));
                color = colors[_cycleIndex % colors.Count];
                break;
            case EffectMode.Cycle:
                if (now - _lastSwitch > 3300 - e.Speed * 300) { _cycleIndex++; _lastSwitch = now; }
                color = colors[_cycleIndex % colors.Count];
                break;
            case EffectMode.VoiceBright:
                bright = (int)Math.Round(min + (max - min) * loud);
                break;
            case EffectMode.VoiceColor:
                color = colors[Math.Min(colors.Count - 1, (int)(loud * colors.Count))];
                break;
            case EffectMode.MuteStatus:
                color = Get(Reg.Mute) == 1 ? e.MutedColor : e.LiveColor;
                break;
        }
        if (color != _sentColor) { Mic.Queue((Reg.Color, color)); _sentColor = color; }
        if (Math.Abs(bright - _sentBright) >= 3 || (bright != _sentBright && (bright == min || bright == max)))
        {
            Mic.Queue((Reg.Bright, bright));
            _sentBright = bright;
        }
    }

    void RestoreLight()
    {
        _effectRunning = false;
        if (!Ready) return;
        Mic.Queue((Reg.Color, Get(Reg.Color)));
        Mic.Queue((Reg.Bright, Get(Reg.Bright, 100)));
        Mic.Queue((Reg.Linkage, Cfg.LinkOffWhenMuted ? 1 : 0));
    }

    // ---- polling and auto switching --------------------------------------

    internal static bool ShouldLeaveHid(string preferred, string current, List<MicDevice> devices)
    {
        // Connect uses the first PD200X for HID, even when another PD200X was selected.
        return preferred.Length != 0 && preferred != current
            && devices.Any(d => d.Id == preferred && !d.IsPd200x);
    }

    /// Reconnecting, auto switching, saving and reading knob changes. About once a second.
    public async void SlowTick()
    {
        if (_disposed) return;
        if (WindowVisible && Environment.TickCount64 - _vendorChecked > 5000)
        {
            _vendorChecked = Environment.TickCount64;
            var found = Process.GetProcessesByName("Maono Link");
            foreach (var p in found) p.Dispose();
            if (found.Length > 0 != VendorAppRunning) { VendorAppRunning = found.Length > 0; Changed?.Invoke(); }
        }

        if (!Ready) { Connect(); return; }
        if (Generic) { PollWindows(); return; }
        if (!Calibrating && !Recorder.Recording && Cfg.DeviceId.Length != 0
            && Environment.TickCount64 - _rescanAt >= 3000)
        {
            _rescanAt = Environment.TickCount64;
            if (ShouldLeaveHid(Cfg.DeviceId, DeviceId, AudioDevices.List()))
            {
                if (_effectRunning) RestoreLight();
                _lastSet = 0;
                Remember();
                Recorder.Stop();
                LeaveDevice();
                Reconnect();
                return;
            }
        }
        AutoSwitch();
        Remember();

        if (_polling || !Mic.Idle || Calibrating) return;
        _polling = true;
        try
        {
            // The knob and the mute button change these on the mic itself.
            ushort[] watch = { Reg.Mute, Reg.Gain, Reg.Phones, Reg.Monitor, Reg.Light };
            int connection = Connection;
            long started = Environment.TickCount64;
            var values = await Task.Run(() => watch.Select(Mic.Read).ToArray());
            if (_disposed || connection != Connection || _lastSet >= started - 700 || !Mic.Idle) return;
            bool changed = false;
            for (int i = 0; i < watch.Length; i++)
                if (values[i] is int v && Get(watch[i], -1) != v)
                {
                    Store(watch[i], v);
                    changed = true;
                    if (watch[i] != Reg.Mute) _dirty = true;
                }
            if (changed) Changed?.Invoke();
        }
        catch (Exception e) { Log.Write(e); }
        finally { _polling = false; }
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    void AutoSwitch()
    {
        if (!Cfg.AutoSwitch || _readOnly) { _lastRuleProfile = ""; return; }
        string name;
        try
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
            if (pid == Environment.ProcessId) return;
            using var process = Process.GetProcessById((int)pid);
            name = process.ProcessName;
        }
        catch (Exception) { return; } // the window closed, or the process cannot be opened

        var rule = Cfg.Rules.FirstOrDefault(r => string.Equals(r.Process, name, StringComparison.OrdinalIgnoreCase));
        var target = rule?.Profile ?? Cfg.FallbackProfile;
        if (target.Length == 0) { _lastRuleProfile = ""; return; }
        if (target == _lastRuleProfile) return;
        var profile = Cfg.Profiles.FirstOrDefault(p => p.Name == target);
        if (profile == null) return;
        _lastRuleProfile = target;
        Apply(profile);
    }

    public void Dispose()
    {
        AbortCalibration?.Invoke(true);
        Recorder.Stop();
        if (_effectRunning) RestoreLight();
        _lastSet = 0;
        Remember();
        _disposed = true;
        for (int i = 0; i < 50 && !Mic.Idle; i++) Thread.Sleep(20);
        Thread.Sleep(80);
        Mic.Dispose();
        _other?.Dispose();
    }
}
