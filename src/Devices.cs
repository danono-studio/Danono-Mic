// Every Windows microphone, through Core Audio: list, mute, volume and the default device.
// This is all that can be done for a mic whose own protocol is unknown.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Pd200x;

public sealed record MicDevice(string Id, string Name, bool IsDefault)
{
    public bool IsPd200x => Name.Contains("PD200X", StringComparison.OrdinalIgnoreCase);
}

static class AudioDevices
{
    const int Capture = 1, Active = 1;

    public static List<MicDevice> List()
    {
        var found = new List<MicDevice>();
        try
        {
            var all = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            var fallback = "";
            if (all.GetDefaultAudioEndpoint(Capture, 0, out var preferred) == 0) preferred.GetId(out fallback);
            if (all.EnumAudioEndpoints(Capture, Active, out var list) != 0) return found;
            list.GetCount(out int count);
            for (int i = 0; i < count; i++)
                if (list.Item(i, out var device) == 0 && device.GetId(out var id) == 0)
                    found.Add(new MicDevice(id, Name(device), id == fallback));
        }
        catch (COMException e) { Log.Write(e); }
        return found;
    }

    public static Endpoint? Open(string id)
    {
        try
        {
            var all = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (all.GetDevice(id, out var device) != 0) return null;
            var iid = typeof(IAudioEndpointVolume).GUID;
            return device.Activate(ref iid, 23 /* all */, IntPtr.Zero, out var volume) == 0
                ? new Endpoint((IAudioEndpointVolume)volume) : null;
        }
        catch (COMException e) { Log.Write(e); return null; }
    }

    /// Makes this the microphone Windows and other programs use. Windows has no public API for it.
    public static bool SetDefault(string id)
    {
        try
        {
            var policy = (IPolicyConfig)new PolicyConfigClient();
            bool ok = true;
            for (int role = 0; role < 3; role++) ok &= policy.SetDefaultEndpoint(id, role) == 0;
            return ok;
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { Log.Write(e); return false; }
    }

    static string Name(IMMDevice device)
    {
        if (device.OpenPropertyStore(0, out var store) != 0) return "麥克風";
        var key = new PropertyKey { Format = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 }; // friendly name
        if (store.GetValue(ref key, out var value) != 0) return "麥克風";
        var name = value.Type == 31 /* string */ ? Marshal.PtrToStringUni(value.Pointer) : null;
        PropVariantClear(ref value);
        return name ?? "麥克風";
    }

    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant v);
}

sealed class Endpoint : IDisposable
{
    readonly IAudioEndpointVolume _volume;
    Guid _context = Guid.Empty;

    public Endpoint(IAudioEndpointVolume volume) => _volume = volume;

    /// False once the device is gone.
    public bool TryRead(out bool mute, out int volume)
    {
        volume = 0;
        mute = false;
        if (_volume.GetMute(out mute) != 0 || _volume.GetMasterVolumeLevelScalar(out var level) != 0) return false;
        volume = (int)Math.Round(level * 100);
        return true;
    }

    public bool Mute { set => _volume.SetMute(value, ref _context); }
    public int Volume { set => _volume.SetMasterVolumeLevelScalar(Math.Clamp(value, 0, 100) / 100f, ref _context); }

    /// Raises or lowers by decibels. False if the device is already at that end of its range.
    public bool Shift(float db)
    {
        if (_volume.GetVolumeRange(out var min, out var max, out _) != 0) return false;
        if (_volume.GetMasterVolumeLevel(out var now) != 0) return false;
        float next = Math.Clamp(now + db, min, max);
        if (Math.Abs(next - now) < 0.3f) return false;
        return _volume.SetMasterVolumeLevel(next, ref _context) == 0;
    }

    public void Dispose() => Marshal.ReleaseComObject(_volume);
}

// ---- COM declarations (method order is the binary interface) -----------------

[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }
[ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] class PolicyConfigClient { }

struct PropertyKey { public Guid Format; public int Id; }

[StructLayout(LayoutKind.Sequential)]
struct PropVariant { public ushort Type, R1, R2, R3; public IntPtr Pointer, Second; }

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int flow, int states, out IMMDeviceCollection devices);
    [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
}

[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceCollection
{
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int Item(int index, out IMMDevice device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDevice
{
    [PreserveSig] int Activate(ref Guid iid, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
    [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
}

[ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IPropertyStore
{
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetAt(int index, out PropertyKey key);
    [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
}

[ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioEndpointVolume
{
    [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
    [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
    [PreserveSig] int GetChannelCount(out int count);
    [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid context);
    [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
    [PreserveSig] int GetMasterVolumeLevel(out float db);
    [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
    [PreserveSig] int SetChannelVolumeLevel(int channel, float db, ref Guid context);
    [PreserveSig] int SetChannelVolumeLevelScalar(int channel, float level, ref Guid context);
    [PreserveSig] int GetChannelVolumeLevel(int channel, out float db);
    [PreserveSig] int GetChannelVolumeLevelScalar(int channel, out float level);
    [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
    [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    [PreserveSig] int GetVolumeStepInfo(out int step, out int count);
    [PreserveSig] int VolumeStepUp(ref Guid context);
    [PreserveSig] int VolumeStepDown(ref Guid context);
    [PreserveSig] int QueryHardwareSupport(out int mask);
    [PreserveSig] int GetVolumeRange(out float min, out float max, out float step);
}

[ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IPolicyConfig
{
    // unused methods, declared only to keep SetDefaultEndpoint in the eleventh slot
    void GetMixFormat(); void GetDeviceFormat(); void ResetDeviceFormat(); void SetDeviceFormat(); void GetProcessingPeriod();
    void SetProcessingPeriod(); void GetShareMode(); void SetShareMode(); void GetPropertyValue(); void SetPropertyValue();
    [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
}
