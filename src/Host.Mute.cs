namespace Pd200x;

sealed partial class Host
{
    (int Connection, int Manual, string Device) Current =>
        (_c.Connection, _c.ManualMuteVersion, _c.DeviceId);
    (int Connection, int Manual, string Device)? _autoOwner, _pttOwner;
    bool _waitForRelease;
    bool _autoMuted => _autoOwner == Current;
    (int Mode, string Key, bool Down)? _lastKey;

    void TickMute(bool valid, bool down)
    {
        var cfg = _c.Cfg;
        if (!valid || cfg.PttMode == 0)
        {
            ReleasePushToTalk();
            return;
        }
        if (!_c.Ready || _c.Calibrating || _locked || _autoMuted) return;
        var key = (cfg.PttMode, cfg.PttKey, down);
        if (_pttOwner != Current)
        {
            // A held key from the previous device or before a manual mute
            // is not a new request to open the microphone.
            _waitForRelease = down && (_pttOwner != null || cfg.PttMode == 1);
            // Only carry the original value across a UI/tray handover on the same endpoint.
            if (_pttOwner != null || _c.DeviceId.Length == 0 || cfg.PttDevice != _c.DeviceId
                || cfg.PttRestore is not (0 or 1))
            {
                cfg.PttRestore = _c.Get(Reg.Mute);
                cfg.PttDevice = _c.DeviceId;
                _c.Save();
            }
            _pttOwner = Current;
            _lastKey = null;
        }
        if (_waitForRelease && down) return;
        _waitForRelease = false;
        if (_lastKey == key) return;
        _lastKey = key;
        // Hold-to-mute restores the starting state, including an already muted device.
        bool mute = cfg.PttMode == 1 ? !down : down || cfg.PttRestore == 1;
        if (_c.Get(Reg.Mute) != (mute ? 1 : 0)) _c.AutomaticMute(mute ? 1 : 0);
    }

    public void ReleasePushToTalk()
    {
        var cfg = _c.Cfg;
        var owner = _pttOwner;
        _pttOwner = null;
        _lastKey = null;
        if (cfg.PttRestore is not int before) return;
        cfg.PttRestore = null;
        cfg.PttDevice = "";
        _c.Save();
        if (_c.Ready && owner == Current && !_locked && !_autoMuted && !_c.Calibrating
            && before is 0 or 1 && before != _c.Get(Reg.Mute))
            _c.AutomaticMute(before);
    }

    int? _idleDone;

    void TickIdle(uint idle)
    {
        int minutes = _c.Cfg.IdleMinutes;
        if (_locked || minutes <= 0) return;
        if (idle < minutes * 60_000u)
        {
            _idleDone = null;
            if (_autoMuted) AutoUnmute();
        }
        else if (_c.Ready && _idleDone != _c.Connection)
        {
            // Once only: unmuting with the mic's own button is not keyboard or mouse input.
            _idleDone = _c.Connection;
            AutoMute();
        }
    }

    /// Puts the mic being switched away from back the way push-to-talk found it.
    /// The owner is kept, so a key still held cannot open the next mic.
    public void LeavePushToTalk()
    {
        var owner = _pttOwner;
        ReleasePushToTalk();
        _pttOwner = owner;
    }

    void AutoMute()
    {
        if (!_c.Ready) return;
        _c.AbortCalibration?.Invoke(true);
        if (_c.Get(Reg.Mute) == 1) return;
        _autoOwner = Current;
        _c.AutomaticMute(1);
    }

    void AutoUnmute()
    {
        bool owned = _autoMuted;
        _autoOwner = null;
        if (owned && _c.Cfg.UnmuteOnReturn && _c.Ready && !_c.Calibrating && _c.Get(Reg.Mute) == 1)
            _c.AutomaticMute(0);
    }
}
