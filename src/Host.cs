// Everything that runs with or without the window: tray, hotkeys, timers, push-to-talk, auto mute.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace Pd200x;

sealed class Host : IDisposable
{
    const uint TrayMessage = 0x8002;
    const int FastTimer = 1, SlowTimer = 2;

    readonly Controller _c;
    readonly MessageWindow _window;
    readonly Action _open, _quit;
    readonly IntPtr[] _icons = { Icons.Make(false), Icons.Make(true) };
    readonly uint _taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
    readonly Dictionary<int, Action> _hotkeys = new();
    Native.NOTIFYICONDATA _tray;
    uint _fastMs;
    bool _pttDown, _pttArmed, _autoMuted, _locked;

    public Host(Controller c, MessageWindow window, Action open, Action quit)
    {
        _c = c;
        _window = window;
        _open = open;
        _quit = quit;
        _window.Message = OnMessage;

        _tray = new Native.NOTIFYICONDATA
        {
            size = Marshal.SizeOf<Native.NOTIFYICONDATA>(), hwnd = window.Handle, id = 1, flags = 7,
            callback = (int)TrayMessage, icon = _icons[0], tip = "Danono Mic", info = "", infoTitle = ""
        };
        Native.Shell_NotifyIcon(0, ref _tray);
        Native.WTSRegisterSessionNotification(window.Handle, 0);
        Native.SetTimer(window.Handle, SlowTimer, 700, IntPtr.Zero);
        SetFastTimer();

        _c.Changed += UpdateTray;
        _c.MuteChanged += OnMuteChanged;
        _c.HotkeysChanged += RegisterHotkeys;
        RegisterHotkeys();
    }

    // ---- tray ---------------------------------------------------------------

    void UpdateTray()
    {
        bool muted = _c.Get(Reg.Mute) == 1;
        var icon = _icons[muted ? 1 : 0];
        var tip = !_c.Ready ? "Danono Mic：找不到麥克風" : (muted ? "Danono Mic：已靜音\n" : "Danono Mic：收音中\n") + _c.DeviceName;
        if (tip.Length > 127) tip = tip[..127];
        if (_tray.icon == icon && _tray.tip == tip) return;
        _tray.icon = icon;
        _tray.tip = tip;
        _tray.flags = 7;
        Native.Shell_NotifyIcon(1, ref _tray);
    }

    void Balloon(string text)
    {
        _tray.flags = 7 | 0x10;
        _tray.info = text;
        _tray.infoTitle = "Danono Mic";
        Native.Shell_NotifyIcon(1, ref _tray);
        _tray.flags = 7;
        _tray.info = "";
    }

    void ShowMenu()
    {
        var menu = Native.CreatePopupMenu();
        var actions = new List<Action>();
        void Item(string text, Action run, bool check = false)
        {
            actions.Add(run);
            Native.AppendMenu(menu, check ? 0x8 : 0, actions.Count, text);
        }
        void Line() => Native.AppendMenu(menu, 0x800, IntPtr.Zero, null);

        Item("開啟控制台", _open);
        Item("麥克風靜音", _c.ToggleMute, _c.Get(Reg.Mute) == 1);
        if (!_c.Generic)
        {
            Item("燈光", _c.ToggleLight, _c.Get(Reg.Light) == 1);
            Line();
            foreach (var p in _c.Cfg.Profiles) Item("套用：" + p.Name, () => _c.Apply(p), _c.ActiveProfile == p.Name);
        }
        Line();
        Item("結束", _quit);

        Native.GetCursorPos(out var point);
        Native.SetForegroundWindow(_window.Handle);
        int id = Native.TrackPopupMenu(menu, 0x100 | 0x2 /* return id, right button */, point.x, point.y, 0, _window.Handle, IntPtr.Zero);
        Native.DestroyMenu(menu);
        if (id > 0) actions[id - 1]();
    }

    // ---- hotkeys ------------------------------------------------------------

    void RegisterHotkeys()
    {
        foreach (var id in _hotkeys.Keys) Native.UnregisterHotKey(_window.Handle, id);
        _hotkeys.Clear();
        var map = new (string Id, Action Run)[]
        {
            ("mute", _c.ToggleMute), ("light", _c.ToggleLight), ("profile1", () => _c.ApplyIndex(0)),
            ("profile2", () => _c.ApplyIndex(1)), ("profile3", () => _c.ApplyIndex(2))
        };
        var taken = new List<string>();
        for (int i = 0; i < map.Length; i++)
        {
            var text = _c.Cfg.Hotkeys.GetValueOrDefault(map[i].Id, "");
            if (text.Length == 0 || !Keys.TryParse(text, out var mods, out var vk)) continue;
            if (Native.RegisterHotKey(_window.Handle, i + 1, mods | 0x4000 /* no repeat */, (uint)vk)) _hotkeys[i + 1] = map[i].Run;
            else taken.Add(Keys.Pretty(text));
        }
        if (taken.Count > 0) Balloon("快捷鍵被其他程式占用：" + string.Join("、", taken));
    }

    // ---- timers and events --------------------------------------------------

    void SetFastTimer()
    {
        // Only tick quickly when something needs it.
        uint ms = _c.Cfg.PttMode != 0 ? 25u : _c.NeedsFastTick ? 60u : 300u;
        if (ms == _fastMs) return;
        _fastMs = ms;
        Native.SetTimer(_window.Handle, FastTimer, ms, IntPtr.Zero);
    }

    bool OnMessage(uint msg, IntPtr w, IntPtr l)
    {
        switch (msg)
        {
            case 0x0113: // WM_TIMER
                if ((int)w == FastTimer) { PushToTalk(); _c.FastTick(); SetFastTimer(); }
                else if ((int)w == SlowTimer) { IdleMute(); _c.SlowTick(); }
                return true;
            case 0x0312: // WM_HOTKEY
                if (_hotkeys.TryGetValue((int)w, out var run)) run();
                return true;
            case TrayMessage:
                int mouse = (int)l & 0xFFFF;
                if (mouse == 0x202 /* left up */) _open();
                else if (mouse == 0x205 /* right up */) ShowMenu();
                return true;
            case 0x0218: // WM_POWERBROADCAST: after sleep the mic may have lost its settings
                if ((int)w == 0x12) _c.Reconnect();
                return false;
            case 0x02B1: // WM_WTSSESSION_CHANGE
                if ((int)w == 7) { _locked = true; if (_c.Cfg.MuteOnLock) AutoMute(); }
                else if ((int)w == 8) { _locked = false; AutoUnmute(); }
                return true;
            default:
                if (msg == _taskbarCreated) { _tray.flags = 7; Native.Shell_NotifyIcon(0, ref _tray); }
                return false;
        }
    }

    // ---- features -----------------------------------------------------------

    void OnMuteChanged(bool muted)
    {
        // Push-to-talk switches constantly; a tone each time would be noise.
        if (_c.Cfg.MuteSound && _c.Cfg.PttMode == 0) Sounds.Mute(muted);
    }

    void PushToTalk()
    {
        int mode = _c.Cfg.PttMode;
        if (mode == 0 || !Keys.TryParse(_c.Cfg.PttKey, out _, out var vk))
        {
            _pttArmed = false;
            ReleasePushToTalk();
            return;
        }
        if (!_c.Ready || _c.Calibrating)
        {
            _pttArmed = false;
            return;
        }
        if (_c.Cfg.PttRestore == null)
        {
            _c.Cfg.PttRestore = _c.Get(Reg.Mute);
            _c.Save();
        }
        bool down = (Native.GetAsyncKeyState(vk) & 0x8000) != 0;
        if (_pttArmed && down == _pttDown) return;
        _pttArmed = true;
        _pttDown = down;
        bool muted = mode == 1 ? !down : down; // 1 = hold to talk, 2 = hold to mute
        _c.Set(Reg.Mute, muted ? 1 : 0);
    }

    /// Puts the mic back as it was before push-to-talk: when it is switched off, and when the program really quits.
    public void ReleasePushToTalk()
    {
        if (_c.Cfg.PttRestore is not int before || !_c.Ready) return;
        _c.Cfg.PttRestore = null;
        _c.Save();
        _c.Set(Reg.Mute, before);
    }

    void AutoMute()
    {
        if (!_c.Ready || _c.Get(Reg.Mute) == 1) return;
        _autoMuted = true;
        _c.Set(Reg.Mute, 1);
    }

    void AutoUnmute()
    {
        if (!_autoMuted) return;
        _autoMuted = false;
        if (_c.Cfg.UnmuteOnReturn && _c.Ready) _c.Set(Reg.Mute, 0);
    }

    void IdleMute()
    {
        int minutes = _c.Cfg.IdleMinutes;
        if (_locked || minutes <= 0) return;
        var info = new Native.LASTINPUTINFO { size = 8 };
        if (!Native.GetLastInputInfo(ref info)) return;
        uint idle = unchecked((uint)Environment.TickCount - info.time);
        if (idle >= minutes * 60_000u) { if (!_autoMuted) AutoMute(); }
        else if (_autoMuted) AutoUnmute();
    }

    public void Dispose()
    {
        Native.KillTimer(_window.Handle, FastTimer);
        Native.KillTimer(_window.Handle, SlowTimer);
        foreach (var id in _hotkeys.Keys) Native.UnregisterHotKey(_window.Handle, id);
        Native.WTSUnRegisterSessionNotification(_window.Handle);
        _window.Message = null;
        _tray.flags = 0;
        Native.Shell_NotifyIcon(2, ref _tray);
        _c.Changed -= UpdateTray;
        _c.MuteChanged -= OnMuteChanged;
        _c.HotkeysChanged -= RegisterHotkeys;
        foreach (var icon in _icons) Native.DestroyIcon(icon);
    }
}
