using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Pd200x;

// No Windows capture, HID connection, config reads, tray or real key events.
public sealed class AudioMeter
{
    public bool Running, Recording;
    public float LevelDb;
    public string? DeviceId, Failure;
    public void Start() => Running = true;
    public void Stop() => Running = false;
    public void StartRecording() => Recording = true;
    public void StopRecording() => Recording = false;
    public short[] Take() => Array.Empty<short>();
}

sealed partial class Host
{
    readonly Controller _c = (Controller)RuntimeHelpers.GetUninitializedObject(typeof(Controller));
    bool _locked;
    void Field(string name, object value) =>
        typeof(Controller).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.SetValue(_c, value);
    void Attach(string id, int mute, int gain = 60)
    {
        Field("<DeviceId>k__BackingField", id);
        Field("<Ready>k__BackingField", true);
        Field("_regs", new Dictionary<ushort, int>{{Reg.Mute,mute},{Reg.Gain,gain}});
    }
    Host()
    {
        _c.NoSave = true;
        Field("Mic", new Mic()); // unopened, no writer thread
        Field("Recorder", new AudioMeter());
        Field("<Cfg>k__BackingField", new AppConfig{ PttKey="F24", UnmuteOnReturn=true });
        Attach("A",0);
    }
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }
    int Mute => _c.Get(Reg.Mute);
    void Press(int mode, bool down = false)
    {
        _c.Cfg.PttMode = mode;
        TickMute(true, down);
    }
    static async Task Main()
    {
        var h = new Host();
        var c = h._c;
        var task = AutoGain.Run(c, _=>{}, default);
        c.Set(Reg.Mute,1);
        await task;
        Check(h.Mute==1 && !c.Calibrating,"manual mute cancels calibration");
        task = AutoGain.Run(c, _=>{}, default);
        Check(h.Mute==0,"calibration started");
        c.Reconnect();
        Check(h.Mute==1,"old device restored before detach");
        h.Attach("B",1,20);
        c.Recorder.Recording=true;
        await task;
        Check(h.Mute==1 && c.Get(Reg.Gain)==20 && c.Recorder.Recording,"replacement untouched");
        c.Recorder.Recording=false;
        using var cancel = new CancellationTokenSource();
        task = AutoGain.Run(c, _=>{}, cancel.Token);
        cancel.Cancel();
        await task;
        Check(h.Mute==1 && !c.Calibrating,"window cancellation restores mute");

        h = new Host();
        h.Press(1);
        Check(h.Mute==1,"hold to talk released");
        h.Press(2);
        Check(h.Mute==0,"mode changed without key edge");
        h.Press(1);
        Check(h.Mute==1,"reverse mode");
        h.Press(1,true);
        Check(h.Mute==0,"talk while held");
        h.Press(1);
        h.Press(0);
        Check(h.Mute==0,"ordinary disable restores");
        h.Press(1);
        h._c.Reconnect();
        h.Attach("B",1);
        h.Press(0);
        Check(h.Mute==1,"no release on B");
        h.Press(2);
        h.Press(0);
        Check(h.Mute==1,"hold to mute respects muted B");

        h = new Host();
        h.AutoMute();
        Check(h.Mute==1,"lock mutes");
        h.AutoUnmute();
        Check(h.Mute==0,"unlock same device");
        h.AutoMute();
        h._c.Reconnect();
        h.Attach("B",1);
        h.AutoUnmute();
        Check(h.Mute==1,"unlock different device");
        h = new Host();
        h.AutoMute();
        h._c.Set(Reg.Mute,0);
        h._c.Set(Reg.Mute,1);
        h.AutoUnmute();
        Check(h.Mute==1,"manual mute overrides unlock");
        h = new Host();
        h.AutoMute();
        h._c.Reconnect();
        h.Attach("A",1);
        h.AutoUnmute();
        Check(h.Mute==1,"same ID new connection");
        h = new Host();
        h._locked=true;
        h.AutoMute();
        h.Press(1,true);
        Check(h.Mute==1,"lock blocks PTT");
        h = new Host();
        h.Press(1,true);
        h._c.Set(Reg.Mute,1);
        h.Press(1,true);
        Check(h.Mute==1,"held key cannot undo manual mute");
        h.Press(1);
        h.Press(1,true);
        Check(h.Mute==0,"fresh press works");
        h._c.Reconnect();
        h.Attach("B",1);
        h.Press(1,true);
        Check(h.Mute==1,"held key cannot open B");
        h = new Host();
        task = AutoGain.Run(h._c, _=>{}, default);
        await Task.Delay(850);
        Check(h._c.Recorder.Recording,"simulated capture active");
        h._c.Set(Reg.Mute,1);
        await task;
        Check(h.Mute==1 && !h._c.Recorder.Recording,"mute during active recording");
    }
}
