using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace Pd200x;

public enum EffectMode { None, Breathe, Cycle, VoiceBright, VoiceColor, MuteStatus }

public sealed class EffectSettings
{
    public EffectMode Mode { get; set; }
    public List<int> Colors { get; set; } = new() { 6, 5, 7 };
    public int Speed { get; set; } = 5;          // 1 slow .. 10 fast
    public int MinBright { get; set; } = 10;
    public int MaxBright { get; set; } = 100;
    public int LiveColor { get; set; } = 4;
    public int MutedColor { get; set; } = 1;

    public void Clean()
    {
        static bool Color(int c) => c is >= 0 and <= 9;
        if (!Enum.IsDefined(Mode)) Mode = EffectMode.None;
        Colors ??= new();
        Colors.RemoveAll(c => !Color(c));
        Speed = Math.Clamp(Speed, 1, 10);
        MinBright = Math.Clamp(MinBright, 0, 100);
        MaxBright = Math.Clamp(MaxBright, 0, 100);
        if (!Color(LiveColor)) LiveColor = 4;
        if (!Color(MutedColor)) MutedColor = 1;
    }

    public EffectSettings Clone() => new()
    {
        Mode = Mode, Colors = Colors.ToList(), Speed = Speed, MinBright = MinBright, MaxBright = MaxBright,
        LiveColor = LiveColor, MutedColor = MutedColor
    };
}

public sealed class Profile
{
    public string Name { get; set; } = "";
    /// Register address (hex) to value. Only the listed settings are applied.
    public Dictionary<string, int> Regs { get; set; } = new();
    public EffectSettings? Effect { get; set; }
}

public sealed class NamedEq
{
    public string Name { get; set; } = "";
    public int[] Values { get; set; } = Array.Empty<int>();
}

public sealed class AppRule
{
    public string Process { get; set; } = "";
    public string Profile { get; set; } = "";
}

public sealed class AppConfig
{
    public List<Profile> Profiles { get; set; } = new();
    public List<NamedEq> CustomEqs { get; set; } = new();
    public EffectSettings Effect { get; set; } = new();
    public bool LinkOffWhenMuted { get; set; } = true;
    /// None until the user sets them.
    public Dictionary<string, string> Hotkeys { get; set; } = new();
    public bool AutoSwitch { get; set; }
    public List<AppRule> Rules { get; set; } = new();
    public string FallbackProfile { get; set; } = "";
    public bool CloseToTray { get; set; } = true;
    /// The mic may forget settings when unplugged, so they are kept here and written back on connect.
    public bool RestoreOnConnect { get; set; } = true;
    public Dictionary<string, int>? LastState { get; set; }

    public int PttMode { get; set; }                  // 0 off, 1 hold to talk, 2 hold to mute
    public string PttKey { get; set; } = "";
    /// Mute state from before push-to-talk took over; kept here so it survives the window/tray handover.
    public int? PttRestore { get; set; }
    public string PttDevice { get; set; } = "";
    public bool MuteSound { get; set; }
    public bool MuteOnLock { get; set; }
    public int IdleMinutes { get; set; }              // 0 = off
    public bool UnmuteOnReturn { get; set; } = true;
    public bool Glass { get; set; } = true;
    public string DeviceId { get; set; } = "";        // "" = automatic
    public bool CheckUpdates { get; set; } = true;

    static string AppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    public static string Folder => Path.Combine(AppData, "DanonoMic");
    static string FilePath => Path.Combine(Folder, "config.json");
    /// Settings of the previous name, "PD200X 控制台".
    static string OldFilePath => Path.Combine(AppData, "PD200XControl", "config.json");

    static ConfigJson Json => new(new JsonSerializerOptions
    {
        WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    });

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(FilePath)) return LoadFrom(FilePath);
            if (File.Exists(OldFilePath))
            {
                var old = LoadFrom(OldFilePath);
                old.Hotkeys.Clear(); // the previous version filled these in by itself
                if (old.PttMode == 0) old.PttKey = "";
                return old;
            }
        }
        catch (Exception)
        {
            try { File.Copy(FilePath, FilePath + ".bad", true); } catch (IOException) { }
        }
        return Default();
    }

    public static AppConfig LoadFrom(string path)
    {
        var text = File.ReadAllText(path);
        // Every property has a default, so look at the file itself to tell a settings file from any other JSON.
        using (var document = JsonDocument.Parse(text))
        {
            var root = document.RootElement;
            bool Has(string name, JsonValueKind kind) => root.TryGetProperty(name, out var v) && v.ValueKind == kind;
            if (root.ValueKind != JsonValueKind.Object || !Has("Profiles", JsonValueKind.Array)
                || !Has("Effect", JsonValueKind.Object) || !Has("Hotkeys", JsonValueKind.Object))
                throw new InvalidDataException("這不是 Danono Mic 的設定檔");
        }
        var c = JsonSerializer.Deserialize(text, Json.AppConfig);
        if (c == null || c.Profiles == null || c.Effect == null || c.Hotkeys == null || c.Rules == null || c.CustomEqs == null)
            throw new InvalidDataException("這不是 Danono Mic 的設定檔");
        c.Clean();
        return c;
    }

    /// Drops empty entries and brings numbers into range, so a damaged file cannot break the window.
    void Clean()
    {
        Profiles.RemoveAll(p => p == null || string.IsNullOrWhiteSpace(p.Name));
        foreach (var p in Profiles)
        {
            p.Regs ??= new();
            p.Effect?.Clean();
        }
        CustomEqs.RemoveAll(e => e == null || e.Name == null || e.Values?.Length != EqPresets.Bands * EqPresets.Fields);
        Rules.RemoveAll(r => r == null || r.Process == null || r.Profile == null);
        foreach (var key in Hotkeys.Where(h => h.Value == null).Select(h => h.Key).ToList()) Hotkeys.Remove(key);
        Effect.Clean();
        if (PttMode is < 0 or > 2) PttMode = 0;
        if (IdleMinutes is not (0 or 5 or 10 or 30 or 60)) IdleMinutes = 0;
        PttKey ??= "";
        FallbackProfile ??= "";
        DeviceId ??= "";
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        SaveTo(FilePath + ".tmp");
        File.Move(FilePath + ".tmp", FilePath, true);
    }

    public void SaveTo(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, Json.AppConfig));

    static AppConfig Default()
    {
        var c = new AppConfig();
        c.Profiles.Add(Starter("遊戲", "低切＋中頻加強", nc: 25, comp: null, lim: -3, color: 6));
        c.Profiles.Add(Starter("直播", "自然", nc: 20, comp: -20, lim: -6, color: 7));
        c.Profiles.Add(Starter("錄音", "平直", nc: null, comp: null, lim: -3, color: 1));
        return c;
    }

    static Profile Starter(string name, string eq, int? nc, int? comp, int lim, int color)
    {
        var p = new Profile { Name = name, Effect = new EffectSettings() };
        void Put(ushort a, int v) => p.Regs[a.ToString("X4")] = v;
        Put(Reg.Nc, nc == null ? 0 : 1);
        if (nc != null) Put(Reg.NcLevel, (nc.Value + 120) * 10);
        Put(Reg.Comp, comp == null ? 0 : 1);
        if (comp != null) Put(Reg.CompDb, Reg.DbToRaw(comp.Value));
        Put(Reg.Lim, 1);
        Put(Reg.LimDb, Reg.DbToRaw(lim));
        var values = EqPresets.All.First(e => e.Name == eq).Values;
        for (int i = 0; i < values.Length; i++) Put((ushort)(Reg.EqFirst + i), values[i]);
        Put(Reg.Light, 1);
        Put(Reg.Color, color);
        Put(Reg.Bright, 100);
        return p;
    }
}

[JsonSerializable(typeof(AppConfig))]
internal partial class ConfigJson : JsonSerializerContext { }

/// Seven bands of [enable, type, freq, gain, Q]: five peak/shelf, then high-pass and low-pass.
/// Values from https://github.com/advnpzn/pd200x (MIT), captured from the vendor app.
public static class EqPresets
{
    public const int Bands = 7, Fields = 5;
    const int Peak = 0, LowShelf = 3;

    static int[] B(bool on, int type, int freq, double gain, double q) =>
        new[] { on ? 1 : 0, type, freq, Reg.DbToRaw(gain), (int)Math.Round(q * 100) };
    static int[] Hp(bool on, int freq, double q = 1.0) => B(on, 2, freq, 0, q);
    static int[] Lp(bool on, int freq) => B(on, 1, freq, 0, 1.0);
    static int[] Off(int freq, double q = 0.69, double gain = 0) => B(false, Peak, freq, gain, q);
    static int[] P(int freq, double gain, double q) => B(true, Peak, freq, gain, q);

    static NamedEq Make(string name, params int[][] bands) =>
        new() { Name = name, Values = bands.SelectMany(x => x).ToArray() };

    static NamedEq Basic(string name, bool mid, bool lowCut) => Make(name,
        B(mid, Peak, 3000, 3, 1.39), Off(1000), Off(1000), Off(1000), Off(5000, 1.0),
        Hp(lowCut, 108, 0.69), Lp(false, 22000));

    public static readonly IReadOnlyList<NamedEq> All = new[]
    {
        Basic("平直", false, false),
        Basic("低切", false, true),
        Basic("中頻加強", true, false),
        Basic("低切＋中頻加強", true, true),
        Make("渾厚", P(110, 3, 0.5), P(500, 0, 1), P(1000, 0, 1), P(2000, 0, 1), P(5000, 0, 1),
            Hp(false, 10), Lp(true, 7000)),
        Make("明亮", B(true, LowShelf, 200, -5, 0.8), P(366, -2, 0.5), P(1000, 0, 1), P(5000, 0, 1),
            P(10000, 3, 0.5), Hp(true, 110), Lp(false, 22000)),
        Make("自然", P(120, -3, 1.5), P(500, 0, 1), P(1320, 2.5, 1), P(4310, 2, 1.5), P(5000, 0, 1),
            Hp(true, 80), Lp(false, 22000)),
        Make("經典", P(400, -8, 3), P(250, -3, 1.5), P(1300, 2.5, 0.69), P(10000, 0, 1), P(5000, 0, 1),
            Hp(true, 50), Lp(false, 22000)),
    };
}
