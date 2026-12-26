using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Pd200x;

sealed partial class MainWindow : Window
{
    readonly Controller _c;
    readonly List<Action> _refresh = new();
    bool _loading;

    readonly ContentControl _page = new();
    readonly List<(string Name, FrameworkElement Page)> _pages = new();
    readonly ListBox _nav = new();
    readonly TextBlock _toast = Ui.Label("", 13, Theme.Accent);
    readonly DispatcherTimer _toastTimer;

    /// The configuration was replaced: the window process should start again.
    public event Action? RestartRequested;
    /// An update's installer has been started: get out of its way.
    public event Action? QuitRequested;
    Release? _release;
    string _updateStatus = "尚未檢查";
    bool _updating;
    readonly CancellationTokenSource _closing = new();

    public MainWindow(Controller c)
    {
        _c = c;
        Title = "Danono Mic";
        Width = 1080;
        Height = 780;
        UseLayoutRounding = true;
        MinWidth = 880;
        MinHeight = 600;
        Background = Theme.Solid;
        SourceInitialized += (_, _) => Glass.Apply(this, _c.Cfg.Glass);
        ContentRendered += (_, _) => Glass.Apply(this, _c.Cfg.Glass); // after the theme's own backdrop
        Closed += (_, _) => _closing.Cancel();
        Foreground = Theme.Text;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft JhengHei UI");
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _pages.Add(("基本", BasicPage()));
        _pages.Add(("麥克風裝置", DevicesPage()));
        _pages.Add(("聲音處理", DynamicsPage()));
        _pages.Add(("EQ 等化器", EqPage()));
        _pages.Add(("燈光", LightPage()));
        _pages.Add(("便利功能", ToolsPage()));
        _pages.Add(("設定檔", ProfilePage()));
        _pages.Add(("程式設定", SettingsPage()));

        BuildShell();

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _toastTimer.Tick += (_, _) => { _toast.Text = ""; _toastTimer.Stop(); };
        _c.Notice += m => { _toast.Text = m; _toastTimer.Stop(); _toastTimer.Start(); };
        _c.Changed += Refresh;
        IsVisibleChanged += (_, _) => _c.WindowVisible = IsVisible;
        Loaded += (_, _) => { if (_c.Cfg.CheckUpdates) CheckUpdate(); };
        StateChanged += (_, _) => _c.WindowVisible = IsVisible && WindowState != WindowState.Minimized;
        Refresh();
    }

    void Refresh()
    {
        _loading = true;
        try { foreach (var r in _refresh) r(); }
        finally { _loading = false; }
    }

    // ---- controls bound to the controller ---------------------------------

    CheckBox Check(string text, Func<bool> get, Action<bool> set)
    {
        var box = new CheckBox { Content = text, Foreground = Theme.Text, MinWidth = 0 };
        box.Click += (_, _) => { if (!_loading) set(box.IsChecked == true); };
        _refresh.Add(() => box.IsChecked = get());
        return box;
    }

    Grid SliderLine(string label, int min, int max, Func<int> get, Action<int> set, Func<int, string> show, int step = 1)
    {
        var slider = new Slider
        {
            Minimum = min, Maximum = max, SmallChange = step, LargeChange = step * 5, TickFrequency = step,
            IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center
        };
        var value = Ui.Label("", 15);
        value.FontFamily = Display;
        value.HorizontalAlignment = HorizontalAlignment.Right;
        slider.ValueChanged += (_, _) =>
        {
            int v = (int)Math.Round(slider.Value);
            value.Text = show(v);
            if (!_loading) set(v);
        };
        _refresh.Add(() =>
        {
            int v = Math.Clamp(get(), min, max);
            if (!slider.IsMouseCaptureWithin) slider.Value = v;
            value.Text = show((int)Math.Round(slider.Value));
        });
        return Ui.Line(label, slider, value);
    }

    Grid RegSlider(string label, ushort reg, int min, int max, Func<int, string> show) =>
        SliderLine(label, min, max, () => _c.Get(reg), v => _c.Set(reg, v), show);

    CheckBox RegCheck(string text, ushort reg) =>
        Check(text, () => _c.Get(reg) == 1, on => _c.Set(reg, on ? 1 : 0));

    ComboBox Combo(IEnumerable<string> items, Func<int> get, Action<int> set, double width = 180)
    {
        var box = new ComboBox { Width = width };
        foreach (var i in items) box.Items.Add(i);
        box.SelectionChanged += (_, _) => { if (!_loading && box.SelectedIndex >= 0) set(box.SelectedIndex); };
        _refresh.Add(() => { if (!box.IsDropDownOpen) box.SelectedIndex = get(); });
        return box;
    }

    Button ColorButton(int color, Func<bool> selected, Action click, double size = 38)
    {
        var ring = new Border
        {
            Width = size + 8, Height = size + 8, CornerRadius = new CornerRadius((size + 8) / 2), BorderThickness = new Thickness(2.5),
            Child = Ui.Dot(Theme.Swatch(color), size - 4)
        };
        var button = new Button
        {
            Content = ring, Padding = new Thickness(0), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            ToolTip = Theme.ColorNames[color], Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand
        };
        button.Click += (_, _) => click();
        _refresh.Add(() => ring.BorderBrush = selected() ? Theme.Accent : Brushes.Transparent);
        return button;
    }

    // ---- pages ------------------------------------------------------------

    FrameworkElement RecorderCard()
    {
        var player = new System.Media.SoundPlayer();
        var status = Ui.Label("最長 60 秒。錄音只暫存在記憶體，按匯出才會存成檔案。", 12, Theme.Dim);
        var record = new Button { Content = "開始錄音", Padding = new Thickness(14, 6, 14, 6) };
        var play = Ui.Button("播放", () =>
        {
            if (_c.Calibrating) return;
            var wav = _c.Recorder.Wav();
            if (wav == null) return;
            player.Stop();
            player.Stream = new System.IO.MemoryStream(wav);
            player.Play();
        });
        var stop = Ui.Button("停止播放", () => player.Stop());
        var export = Ui.Button("匯出 WAV", () =>
        {
            if (_c.Calibrating) return;
            var wav = _c.Recorder.Wav();
            if (wav == null) return;
            var dialog = new SaveFileDialog { Filter = "WAV 音訊|*.wav", FileName = $"麥克風試錄 {DateTime.Now:MMdd-HHmm}.wav" };
            if (dialog.ShowDialog(this) != true) return;
            try { System.IO.File.WriteAllBytes(dialog.FileName, wav); }
            catch (Exception e) { _toast.Text = "存檔失敗：" + e.Message; }
        });
        record.Click += (_, _) =>
        {
            if (_c.Calibrating) return;
            if (_c.Recorder.Recording) { _c.Recorder.StopRecording(); return; }
            if (!_c.Ready) return;
            player.Stop();
            _c.Recorder.StartRecording();
        };

        bool wasRecording = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            bool recording = !_c.Calibrating && _c.Recorder.Recording;
            double seconds = _c.Recorder.RecordedSeconds;
            record.Content = recording ? "停止錄音" : "開始錄音";
            play.IsEnabled = stop.IsEnabled = export.IsEnabled = !recording && seconds > 0;
            if (recording)
                status.Text = _c.Get(Reg.Mute) == 1 ? "目前是靜音，錄到的會是無聲" : $"錄音中 {seconds:0} 秒";
            else if (_c.Recorder.Failure is { } why)
                status.Text = why;
            else if (wasRecording)
                status.Text = $"已錄 {seconds:0.0} 秒";
            wasRecording = recording;
        };
        timer.Start();

        var controls = Ui.Row(record, play, stop, export);
        _refresh.Add(() =>
        {
            controls.IsEnabled = !_c.Calibrating;
            if (_c.Calibrating) player.Stop();
        });
        return Ui.Card("錄音試聽", controls, new Border { Height = 8 }, status);
    }

    StackPanel CalibrateControls()
    {
        var status = Ui.Label("按下後對著麥克風正常說話約 5～15 秒，程式會幫你調增益。", 12, Theme.Dim);
        var button = new Button { Content = "自動校準增益", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 6) };
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { status.Text = await AutoGain.Run(_c, s => status.Text = s, _closing.Token); }
            finally { button.IsEnabled = true; Refresh(); }
        };
        return Ui.Stack(button, status);
    }

    FrameworkElement ToolsPage()
    {
        var keyBox = KeyBox(() => _c.Cfg.PttKey, v => { _c.Cfg.PttKey = v; _c.Save(); }, needModifier: false);
        var mode = Combo(new[] { "關閉", "按住說話（放開就靜音）", "按住靜音（放開恢復）" },
            () => _c.Cfg.PttMode, v =>
            {
                _c.Cfg.PttMode = v;
                _c.Save();
                // The background host mutes and restores, so it can remember how the mic was before.
                if (v != 0 && _c.Cfg.PttKey.Length == 0) _toast.Text = "先在下面的「按鍵」欄位設定一個鍵";
            }, 240);
        mode.HorizontalAlignment = HorizontalAlignment.Left;

        int[] minutes = { 0, 5, 10, 30, 60 };
        var idle = Combo(new[] { "不使用", "5 分鐘", "10 分鐘", "30 分鐘", "60 分鐘" },
            () => Array.IndexOf(minutes, _c.Cfg.IdleMinutes), v => { _c.Cfg.IdleMinutes = minutes[v]; _c.Save(); }, 140);
        idle.HorizontalAlignment = HorizontalAlignment.Left;

        return Ui.Stack(
            Ui.Card("按鍵通話",
                Ui.Line("模式", mode),
                Ui.Line("按鍵", keyBox),
                Ui.Label("點按鍵欄位後按想用的鍵，滑鼠中鍵和側鍵也可以。遊戲若用系統管理員身分執行，可能偵測不到。", 12, Theme.Dim)),
            Ui.Card("靜音提示音",
                Check("靜音／開麥時播放提示音", () => _c.Cfg.MuteSound, on => { _c.Cfg.MuteSound = on; _c.Save(); if (on) Sounds.Mute(false); }),
                Ui.Label("快捷鍵、機身按鈕都會響。使用按鍵通話時不播放。", 12, Theme.Dim)),
            Ui.Card("離開時自動靜音",
                Check("鎖定電腦時靜音", () => _c.Cfg.MuteOnLock, on => { _c.Cfg.MuteOnLock = on; _c.Save(); }),
                Ui.Line("沒有操作超過", idle),
                Check("回來時自動取消靜音（只限程式自己靜音的）", () => _c.Cfg.UnmuteOnReturn, on => { _c.Cfg.UnmuteOnReturn = on; _c.Save(); })));
    }

    /// Read-only box that records the next key (and optionally mouse middle/side buttons).
    TextBox KeyBox(Func<string> get, Action<string> set, bool needModifier)
    {
        static string Shown(string key) => key.Length == 0 ? "N/A" : Keys.Pretty(key);
        var box = new TextBox { Width = 220, IsReadOnly = true, HorizontalAlignment = HorizontalAlignment.Left, Text = Shown(get()) };
        void Take(string value)
        {
            set(value);
            box.Text = Shown(value);
        }
        box.PreviewKeyDown += (_, e) =>
        {
            // With a Chinese input method on, the real key arrives as ImeProcessedKey.
            var key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
            if (key == Key.Tab) return;
            e.Handled = true;
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
                return;
            if (key is Key.Delete or Key.Back or Key.Escape) { Take(""); return; }
            var name = key.ToString();
            if (!Keys.Known(name)) { _toast.Text = "這個按鍵不支援，請換一個"; return; }
            if (!needModifier) { Take(name); return; }
            var m = Keyboard.Modifiers;
            if (!(key >= Key.F1 && key <= Key.F24) && (m & (ModifierKeys.Control | ModifierKeys.Alt)) == 0)
            {
                _toast.Text = "快捷鍵要包含 Ctrl 或 Alt（F1–F24 可以單獨用）";
                return;
            }
            Take((m.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") + (m.HasFlag(ModifierKeys.Alt) ? "Alt+" : "")
                 + (m.HasFlag(ModifierKeys.Shift) ? "Shift+" : "") + name);
        };
        if (!needModifier)
            box.PreviewMouseDown += (_, e) =>
            {
                string? name = e.ChangedButton switch
                {
                    MouseButton.Middle => "MButton", MouseButton.XButton1 => "XButton1", MouseButton.XButton2 => "XButton2", _ => null
                };
                if (name != null) { e.Handled = true; Take(name); }
            };
        return box;
    }

    FrameworkElement BackupCard() => Ui.Card("設定備份",
        Ui.Label("把設定檔、自訂音色、燈效和快捷鍵存成一個檔案，重灌或換電腦時匯入。", 12, Theme.Dim),
        new Border { Height = 8 },
        Ui.Row(
            Ui.Button("匯出設定", () =>
            {
                var dialog = new SaveFileDialog { Filter = "設定檔|*.json", FileName = $"Danono Mic 設定 {DateTime.Now:yyyyMMdd}.json" };
                if (dialog.ShowDialog(this) != true) return;
                try { _c.Export(dialog.FileName); _toast.Text = "已匯出"; }
                catch (Exception e) { _toast.Text = "匯出失敗：" + e.Message; }
            }),
            Ui.Button("匯入設定", () =>
            {
                var dialog = new OpenFileDialog { Filter = "設定檔|*.json" };
                if (dialog.ShowDialog(this) != true || !Confirm("匯入會取代目前所有設定（原設定會備份成 config.before-import.json），繼續？")) return;
                try { _c.Import(dialog.FileName); RestartRequested?.Invoke(); }
                catch (Exception e) { _toast.Text = "匯入失敗：" + e.Message; }
            })));

    FrameworkElement BasicPage()
    {
        var phones = Ui.Card("耳機",
            RegSlider("耳機音量", Reg.Phones, 0, 100, v => v.ToString()),
            Ui.Line("", Check("監聽自己的聲音", () => _c.Get(Reg.Monitor) == Reg.MonitorOn,
                on => _c.Set(Reg.Monitor, on ? Reg.MonitorOn : Reg.MonitorOff))));
        var note = Ui.Card("", Ui.Label("這支麥克風用 Windows 的音量控制：靜音、增益、音量表、錄音試聽、快捷鍵和自動靜音都能用。EQ、降噪、燈光這些是 PD200X 才有的功能。", 12, Theme.Dim));
        _refresh.Add(() =>
        {
            phones.Visibility = _c.Generic ? Visibility.Collapsed : Visibility.Visible;
            note.Visibility = _c.Generic ? Visibility.Visible : Visibility.Collapsed;
        });
        return Ui.Stack(
            note,
            Ui.Card("麥克風",
                RegSlider("增益", Reg.Gain, 0, 100, v => v.ToString()),
                Ui.Line("", RegCheck("靜音", Reg.Mute)),
                Ui.Line("", CalibrateControls())),
            phones,
            RecorderCard());
    }

    FrameworkElement DevicesPage()
    {
        var list = new StackPanel();
        var auto = new CheckBox { Content = "自動選擇（有 PD200X 就用它，否則用 Windows 預設的麥克風）", Foreground = Theme.Text };
        string shown = "?";
        int count = 0;

        void Fill(bool force)
        {
            var devices = AudioDevices.List();
            count = devices.Count;
            var key = string.Join("|", devices.Select(d => d.Id + d.IsDefault)) + "/" + (_c.Ready ? _c.DeviceId : "");
            if (!force && key == shown) return;
            shown = key;
            list.Children.Clear();
            foreach (var d in devices)
            {
                bool inUse = _c.Ready && d.Id == _c.DeviceId;
                var tags = new List<string>();
                if (inUse) tags.Add("● 使用中");
                if (d.IsDefault) tags.Add("Windows 預設");
                tags.Add(d.IsPd200x ? "完整控制" : "基本控制");
                var use = Ui.Button("使用這支", () => { _c.SelectDevice(d.Id); Fill(true); });
                use.IsEnabled = !inUse;
                var preferred = Ui.Button("設為 Windows 預設", () =>
                {
                    if (!AudioDevices.SetDefault(d.Id)) _toast.Text = "Windows 不接受，請到「聲音設定」裡改";
                    Fill(true);
                });
                preferred.IsEnabled = !d.IsDefault;
                list.Children.Add(Ui.Card("",
                    Ui.Label(d.Name, 15, bold: true),
                    Ui.Label(string.Join("　", tags), 12, inUse ? Theme.Accent : Theme.Dim),
                    new Border { Height = 8 },
                    Ui.Row(use, preferred)));
            }
            if (devices.Count == 0) list.Children.Add(Ui.Card("", Ui.Label("找不到任何麥克風。插上之後按「重新搜尋」。", 13)));
        }

        auto.Click += (_, _) => { _c.SelectDevice(auto.IsChecked == true ? "" : _c.DeviceId); Fill(true); };
        _refresh.Add(() => auto.IsChecked = _c.Cfg.DeviceId.Length == 0);
        _refresh.Add(() => { if (list.IsVisible) Fill(false); });
        list.IsVisibleChanged += (_, _) => { if (list.IsVisible) Fill(false); };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => { if (list.IsVisible) Fill(false); };
        timer.Start();

        var search = Ui.Button("重新搜尋", () => { Fill(true); _toast.Text = $"找到 {count} 支麥克風"; });
        search.HorizontalAlignment = HorizontalAlignment.Left;
        return Ui.Stack(
            Ui.Card("麥克風裝置", auto, new Border { Height = 8 }, search),
            list);
    }

    // ---- updates ----------------------------------------------------------

    async void CheckUpdate()
    {
        _updateStatus = "檢查中…";
        Refresh();
        (_release, _updateStatus) = await Update.Check();
        Refresh();
    }

    async void InstallUpdate()
    {
        if (_release is not { } release || _updating) return;
        if (!Confirm($"下載並安裝 {release.Version}？程式會自動關閉，裝好後重新開啟。")) return;
        _updating = true;
        try
        {
            var setup = await Update.Download(release, p => { _updateStatus = $"下載中 {p}%"; _toast.Text = _updateStatus; });
            Update.Install(setup);
            QuitRequested?.Invoke();
        }
        catch (Exception e)
        {
            Log.Write(e);
            _toast.Text = _updateStatus = "更新失敗：" + e.Message;
            Refresh();
        }
        finally { _updating = false; }
    }

    FrameworkElement UpdateCard()
    {
        var state = Ui.Label("", 13);
        var install = Ui.Button("下載並安裝", InstallUpdate);
        _refresh.Add(() =>
        {
            state.Text = $"目前版本 {Update.Current}　{_updateStatus}";
            install.Visibility = _release == null ? Visibility.Collapsed : Visibility.Visible;
        });
        return Ui.Card("更新", state, new Border { Height = 8 },
            Ui.Row(Ui.Button("檢查更新", CheckUpdate), install),
            new Border { Height = 8 },
            Check("開啟視窗時自動檢查更新", () => _c.Cfg.CheckUpdates, on => { _c.Cfg.CheckUpdates = on; _c.Save(); }));
    }

    FrameworkElement DynamicsPage()
    {
        Grid Threshold(string label, ushort reg) => SliderLine(label, -60, 0,
            () => (int)Math.Round(Reg.RawToDb(_c.Get(reg, 2000))), v => _c.Set(reg, Reg.DbToRaw(v)), v => v + " dB");

        return Ui.Stack(
            Ui.Card("降噪",
                RegCheck("開啟降噪", Reg.Nc),
                SliderLine("強度", 0, 40, () => _c.Get(Reg.NcLevel, 1200) / 10 - 120,
                    v => _c.Set(Reg.NcLevel, (v + 120) * 10), v => v.ToString())),
            Ui.Card("壓縮器",
                Ui.Label("把忽大忽小的聲音壓得比較平均。門檻越低，壓得越多。", 12, Theme.Dim),
                RegCheck("開啟壓縮器", Reg.Comp),
                Threshold("門檻", Reg.CompDb)),
            Ui.Card("限幅器",
                Ui.Label("擋住突然的大聲，避免爆音。", 12, Theme.Dim),
                RegCheck("開啟限幅器", Reg.Lim),
                Threshold("門檻", Reg.LimDb)));
    }

    FrameworkElement EqPage()
    {
        var graph = new EqGraph { Height = 220, Margin = new Thickness(0, 0, 0, 12) };
        var current = Ui.Label("", 13, Theme.Accent);
        _refresh.Add(() => { graph.Show(_c.EqValues()); current.Text = "目前：" + _c.EqName(); });

        var presets = new WrapPanel();
        void FillPresets()
        {
            presets.Children.Clear();
            foreach (var eq in EqPresets.All.Concat(_c.Cfg.CustomEqs))
            {
                var b = Ui.Button(eq.Name, () => _c.ApplyEq(eq.Values));
                b.Margin = new Thickness(0, 0, 8, 8);
                if (_c.Cfg.CustomEqs.Contains(eq))
                {
                    var delete = new MenuItem { Header = "刪除這個音色" };
                    delete.Click += (_, _) =>
                    {
                        if (!Confirm($"刪除音色「{eq.Name}」？")) return;
                        _c.Cfg.CustomEqs.Remove(eq); _c.Save(); FillPresets(); Refresh();
                    };
                    b.ContextMenu = new ContextMenu { Items = { delete } };
                }
                presets.Children.Add(b);
            }
        }
        FillPresets();

        var name = new TextBox { Width = 180 };
        var save = Ui.Button("把目前 EQ 存成音色", () =>
        {
            var n = name.Text.Trim();
            if (n.Length == 0 || !_c.Ready) { _toast.Text = "先輸入音色名稱"; return; }
            if (_c.Cfg.CustomEqs.Any(e => e.Name == n) && !Confirm($"已經有音色「{n}」，用目前的 EQ 覆蓋？")) return;
            _c.Cfg.CustomEqs.RemoveAll(e => e.Name == n);
            _c.Cfg.CustomEqs.Add(new NamedEq { Name = n, Values = _c.EqValues() });
            _c.Save();
            name.Clear();
            FillPresets();
            Refresh();
        });

        var bands = new StackPanel();
        string[] titles = { "頻段 1", "頻段 2", "頻段 3", "頻段 4", "頻段 5", "高通（切低音）", "低通（切高音）" };
        for (int i = 0; i < EqPresets.Bands; i++)
        {
            int b = i;
            var on = Check(titles[b], () => _c.Band(b, 0) == 1, v => _c.SetBand(b, 0, v ? 1 : 0));
            on.FontWeight = FontWeights.SemiBold;
            var rows = Ui.Stack(SliderLine("頻率", 0, 1000,
                () => (int)Math.Round(1000 * Math.Log(Math.Max(20, _c.Band(b, 2)) / 20.0) / Math.Log(1100)),
                v => _c.SetBand(b, 2, (int)Math.Round(20 * Math.Pow(1100, v / 1000.0))),
                _ => _c.Band(b, 2) + " Hz"));
            var head = Ui.Row(on);
            if (b < 5)
            {
                int[] types = { 0, 3, 4 };
                head.Children.Add(Combo(new[] { "峰值", "低頻擱架", "高頻擱架" },
                    () => Array.IndexOf(types, _c.Band(b, 1)), v => _c.SetBand(b, 1, types[v]), 140));
                rows.Children.Add(SliderLine("增減", -120, 120,
                    () => (int)Math.Round(Reg.RawToDb(_c.Band(b, 3)) * 10), v => _c.SetBand(b, 3, v + 2000),
                    v => $"{v / 10.0:+0.0;-0.0;0.0} dB", 5));
                rows.Children.Add(SliderLine("Q（寬窄）", 1, 100, () => _c.Band(b, 4) / 10, v => _c.SetBand(b, 4, v * 10),
                    _ => $"{_c.Band(b, 4) / 100.0:0.00}"));
            }
            bands.Children.Add(Ui.Card("", head, rows));
        }

        return Ui.Stack(
            Ui.Card("", graph, current, new Border { Height = 8 }, presets,
                Ui.Row(name, save), Ui.Label("自己存的音色按右鍵可以刪除。", 12, Theme.Dim)),
            bands);
    }

    FrameworkElement LightPage()
    {
        var colors = new WrapPanel();
        for (int i = 0; i < Theme.ColorNames.Length; i++)
        {
            int color = i;
            var button = ColorButton(color, () => _c.Get(Reg.Color) == color, () =>
            {
                if (_c.Cfg.Effect.Mode != EffectMode.None) Edit(x => x.Mode = EffectMode.None);
                _c.Set(Reg.Light, 1);
                _c.Set(Reg.Color, color);
            });
            var caption = Ui.Label(Theme.ColorNames[color], 11, Theme.Dim);
            caption.HorizontalAlignment = HorizontalAlignment.Center;
            var item = Ui.Stack(button, caption);
            item.Margin = new Thickness(0, 0, 8, 6);
            colors.Children.Add(item);
        }

        void Edit(Action<EffectSettings> change)
        {
            var e = _c.Cfg.Effect.Clone();
            change(e);
            _c.SetEffect(e);
        }

        var cycle = new WrapPanel();
        var order = Ui.Label("", 12, Theme.Dim);
        for (int i = 0; i < Theme.ColorNames.Length; i++)
        {
            int color = i;
            cycle.Children.Add(ColorButton(color, () => _c.Cfg.Effect.Colors.Contains(color),
                () => Edit(e => { if (!e.Colors.Remove(color)) e.Colors.Add(color); }), 28));
        }
        _refresh.Add(() => order.Text = "順序：" + (_c.Cfg.Effect.Colors.Count == 0
            ? "（沒有選顏色）" : string.Join(" → ", _c.Cfg.Effect.Colors.Select(x => Theme.ColorNames[x]))));

        var colorList = Ui.Stack(Ui.Label("燈效使用的顏色（點一下加入或移除）", 13), cycle, order);
        var speed = SliderLine("速度", 1, 10, () => _c.Cfg.Effect.Speed, v => Edit(e => e.Speed = v), v => v.ToString());
        var min = SliderLine("最暗", 0, 100, () => _c.Cfg.Effect.MinBright, v => Edit(e => e.MinBright = v), v => v + "%");
        var max = SliderLine("最亮", 0, 100, () => _c.Cfg.Effect.MaxBright, v => Edit(e => e.MaxBright = v), v => v + "%");
        var live = Ui.Line("收音時", Combo(Theme.ColorNames, () => _c.Cfg.Effect.LiveColor, v => Edit(e => e.LiveColor = v)));
        var muted = Ui.Line("靜音時", Combo(Theme.ColorNames, () => _c.Cfg.Effect.MutedColor, v => Edit(e => e.MutedColor = v)));
        var hint = Ui.Label("", 12, Theme.Dim);

        var mode = Combo(new[] { "無（固定顏色）", "呼吸燈", "顏色輪播", "聲控亮度", "聲控變色", "靜音提示燈" },
            () => (int)_c.Cfg.Effect.Mode, v =>
            {
                if (v != 0) _c.Set(Reg.Light, 1);
                Edit(e => e.Mode = (EffectMode)v);
            }, 220);
        mode.HorizontalAlignment = HorizontalAlignment.Left;
        _refresh.Add(() =>
        {
            var m = _c.Cfg.Effect.Mode;
            static Visibility V(bool b) => b ? Visibility.Visible : Visibility.Collapsed;
            colorList.Visibility = V(m is EffectMode.Breathe or EffectMode.Cycle or EffectMode.VoiceColor);
            speed.Visibility = V(m is EffectMode.Breathe or EffectMode.Cycle);
            min.Visibility = max.Visibility = V(m is EffectMode.Breathe or EffectMode.VoiceBright);
            live.Visibility = muted.Visibility = V(m == EffectMode.MuteStatus);
            hint.Text = m switch
            {
                EffectMode.None => "顏色和亮度存在麥克風裡，關掉程式也會保留。",
                EffectMode.VoiceColor => "由小聲到大聲，依序換成選的顏色。燈效要程式開著才會動。",
                EffectMode.VoiceBright => "講話越大聲燈越亮。燈效要程式開著才會動。",
                _ => "燈效要程式開著才會動（縮到系統匣也可以）。它會持續寫入麥克風，長時間使用的影響未知。"
            };
        });

        return Ui.Stack(
            Ui.Card("燈光",
                RegCheck("開啟燈光", Reg.Light),
                Check("靜音時熄燈", () => _c.Cfg.LinkOffWhenMuted, _c.SetLinkage),
                new Border { Height = 8 },
                RegSlider("亮度", Reg.Bright, 0, 100, v => v + "%"),
                new Border { Height = 8 },
                colors),
            Ui.Card("動態燈效", mode, new Border { Height = 8 }, hint, live, muted, speed, min, max, colorList));
    }

    FrameworkElement ProfilePage()
    {
        var list = new StackPanel();
        var rules = new StackPanel();
        var ruleProfile = new ComboBox { Width = 130 };
        var fallback = new ComboBox { Width = 160 };

        void Fill()
        {
            _loading = true;
            list.Children.Clear();
            for (int i = 0; i < _c.Cfg.Profiles.Count; i++)
            {
                var p = _c.Cfg.Profiles[i];
                var name = Ui.Label(p.Name, 15, bold: true);
                name.Width = 150;
                var key = Ui.Label(i < 3 ? Keys.Pretty(_c.Cfg.Hotkeys.GetValueOrDefault($"profile{i + 1}", "")) : "", 12, Theme.Dim);
                key.Width = 90;
                var row = Ui.Row(name, key,
                    Ui.Button("套用", () => _c.Apply(p)),
                    Ui.Button("用目前設定覆蓋", () =>
                    {
                        if (!_c.Ready || !Confirm($"用目前的設定覆蓋「{p.Name}」？")) return;
                        _c.Cfg.Profiles[_c.Cfg.Profiles.IndexOf(p)] = _c.Capture(p.Name);
                        _c.Save(); Fill();
                    }),
                    Ui.Button("刪除", () =>
                    {
                        if (!Confirm($"刪除設定檔「{p.Name}」？")) return;
                        _c.DeleteProfile(p);
                        Fill();
                    }));
                row.Margin = new Thickness(0, 0, 0, 8);
                list.Children.Add(row);
            }

            rules.Children.Clear();
            foreach (var r in _c.Cfg.Rules)
            {
                var text = Ui.Label($"{r.Process}  →  {r.Profile}");
                text.Width = 300;
                var row = Ui.Row(text, Ui.Button("移除", () => { _c.Cfg.Rules.Remove(r); _c.Save(); Fill(); }));
                row.Margin = new Thickness(0, 0, 0, 6);
                rules.Children.Add(row);
            }

            ruleProfile.Items.Clear();
            fallback.Items.Clear();
            fallback.Items.Add("（維持不變）");
            foreach (var p in _c.Cfg.Profiles) { ruleProfile.Items.Add(p.Name); fallback.Items.Add(p.Name); }
            ruleProfile.SelectedIndex = ruleProfile.Items.Count > 0 ? 0 : -1;
            fallback.SelectedIndex = Math.Max(0, fallback.Items.IndexOf(_c.Cfg.FallbackProfile));
            _loading = false;
        }

        fallback.SelectionChanged += (_, _) =>
        {
            if (_loading || fallback.SelectedIndex < 0) return;
            _c.Cfg.FallbackProfile = fallback.SelectedIndex == 0 ? "" : (string)fallback.SelectedItem;
            _c.Save();
        };

        var newName = new TextBox { Width = 180 };
        var add = Ui.Button("把目前設定存成新設定檔", () =>
        {
            var n = newName.Text.Trim();
            if (!_c.Ready || n.Length == 0 || _c.Cfg.Profiles.Any(p => p.Name == n))
            {
                _toast.Text = "請輸入一個沒用過的名稱";
                return;
            }
            _c.Cfg.Profiles.Add(_c.Capture(n));
            _c.Save();
            newName.Clear();
            Fill();
        });

        var process = new ComboBox { Width = 200, IsEditable = true };
        process.DropDownOpened += (_, _) =>
        {
            var typed = process.Text;
            process.Items.Clear();
            foreach (var n in Process.GetProcesses().Where(p => p.MainWindowHandle != IntPtr.Zero)
                         .Select(p => p.ProcessName).Distinct().OrderBy(x => x))
                process.Items.Add(n);
            process.Text = typed;
        };
        var addRule = Ui.Button("新增規則", () =>
        {
            var n = process.Text.Trim();
            if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n[..^4];
            if (n.Length == 0 || ruleProfile.SelectedItem is not string target) return;
            _c.Cfg.Rules.RemoveAll(r => string.Equals(r.Process, n, StringComparison.OrdinalIgnoreCase));
            _c.Cfg.Rules.Add(new AppRule { Process = n, Profile = target });
            _c.Save();
            process.Text = "";
            Fill();
        });

        Fill();
        _c.HotkeysChanged += Fill;
        return Ui.Stack(
            Ui.Card("設定檔",
                Ui.Label("一次切換降噪、壓縮、限幅、EQ 和燈光。前三個有快捷鍵。內建的三組是建議起始值，可以自己覆蓋。", 12, Theme.Dim),
                new Border { Height = 10 }, list, Ui.Row(newName, add)),
            Ui.Card("依使用中的程式自動切換",
                Check("啟用自動切換", () => _c.Cfg.AutoSwitch, on => { _c.Cfg.AutoSwitch = on; _c.Save(); }),
                new Border { Height = 8 }, rules,
                Ui.Row(Ui.Label("程式"), process, Ui.Label("套用"), ruleProfile, addRule),
                new Border { Height = 8 },
                Ui.Row(Ui.Label("切到其他程式時"), fallback)));
    }

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "DanonoMic";

    FrameworkElement SettingsPage()
    {
        var keys = new StackPanel();
        foreach (var (id, label) in new[]
                 {
                     ("mute", "靜音／取消靜音"), ("light", "開關燈光"),
                     ("profile1", "套用第 1 個設定檔"), ("profile2", "套用第 2 個設定檔"), ("profile3", "套用第 3 個設定檔")
                 })
        {
            var box = KeyBox(() => _c.Cfg.Hotkeys.GetValueOrDefault(id, ""), v => _c.SetHotkey(id, v), needModifier: true);
            keys.Children.Add(Ui.Line(label, box, labelWidth: 150));
        }

        var autostart = Check("開機時自動啟動（縮在系統匣）",
            () => { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue(RunName) != null; },
            on =>
            {
                using var k = Registry.CurrentUser.CreateSubKey(RunKey);
                if (on) k.SetValue(RunName, $"\"{Environment.ProcessPath}\" --tray");
                else k.DeleteValue(RunName, false);
            });

        return Ui.Stack(
            Ui.Card("一般",
                Check("按關閉按鈕時縮到系統匣", () => _c.Cfg.CloseToTray, on => { _c.Cfg.CloseToTray = on; _c.Save(); }),
                autostart,
                Check("毛玻璃透明背景", () => _c.Cfg.Glass, on => { _c.Cfg.Glass = on; _c.Save(); Glass.Apply(this, on); }),
                Check("連接麥克風時，還原上次的設定（建議開啟）", () => _c.Cfg.RestoreOnConnect,
                    on => { _c.Cfg.RestoreOnConnect = on; _c.Save(); })),
            Ui.Card("全域快捷鍵（遊戲中也能用）",
                Ui.Label("點一下欄位再按想要的組合鍵；按 Delete 清除。燈光和設定檔的快捷鍵只對 PD200X 有效。", 12, Theme.Dim), keys),
            BackupCard(),
            UpdateCard(),
            Ui.Card("關於",
                Ui.Label("Danono Studio 製作的非官方工具。PD200X 可以完整控制，代替 Maono Link 日常使用；更新韌體仍要用 Maono Link。", 13),
                Ui.Label("控制協定參考：letopg/pd200x-linux、advnpzn/pd200x（MIT 授權）。", 12, Theme.Dim)));
    }

    bool Confirm(string text) =>
        MessageBox.Show(this, text, Title, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;

    /// Developer check (--shot): captures this window, page by page, as it appears on screen.
    public async System.Threading.Tasks.Task SaveShots(string folder)
    {
        System.IO.Directory.CreateDirectory(folder);
        for (int i = 0; i < _pages.Count; i++)
        {
            if (((ListBoxItem)_nav.Items[i]!).Visibility != Visibility.Visible) continue;
            _nav.SelectedIndex = i;
            Refresh();
            await System.Threading.Tasks.Task.Delay(500);
            var root = (FrameworkElement)Content;
            var from = root.PointToScreen(new Point(0, 0));
            var to = root.PointToScreen(new Point(root.ActualWidth, root.ActualHeight));
            Capture((int)from.X, (int)from.Y, (int)(to.X - from.X), (int)(to.Y - from.Y),
                System.IO.Path.Combine(folder, $"page{i + 1}.png"));
        }

        // The window has its own title bar, so check that Windows still maximises, minimises and closes it.
        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        var report = new System.Text.StringBuilder();
        async System.Threading.Tasks.Task Command(int command)
        {
            PostMessage(handle, 0x112 /* WM_SYSCOMMAND */, command, IntPtr.Zero);
            await System.Threading.Tasks.Task.Delay(800);
        }
        _nav.SelectedIndex = 0;
        await Command(0xF030);
        report.AppendLine($"maximise: {WindowState}");
        var area = (FrameworkElement)Content;
        var a = area.PointToScreen(new Point(0, 0));
        var b = area.PointToScreen(new Point(area.ActualWidth, area.ActualHeight));
        Capture((int)a.X, (int)a.Y, (int)(b.X - a.X), (int)(b.Y - a.Y), System.IO.Path.Combine(folder, "max.png"));
        await Command(0xF120);
        report.AppendLine($"restore: {WindowState}");
        await Command(0xF020);
        report.AppendLine($"minimise: {WindowState}");
        await Command(0xF120);
        bool closed = false;
        Closed += (_, _) => closed = true;
        await Command(0xF060);
        report.AppendLine($"close: {closed}");
        System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "window.txt"), report.ToString());
    }

    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int message, nint wParam, IntPtr lParam);

    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int sx, int sy, int rop);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);

    static void Capture(int x, int y, int width, int height, string path)
    {
        var screen = GetDC(IntPtr.Zero);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        var previous = SelectObject(memory, bitmap);
        BitBlt(memory, 0, 0, width, height, screen, x, y, 0x40CC0020);
        SelectObject(memory, previous);
        var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty,
            BitmapSizeOptions.FromEmptyOptions());
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(source));
        using (var file = System.IO.File.Create(path)) png.Save(file);
        Native.DeleteObject(bitmap);
        DeleteDC(memory);
        ReleaseDC(IntPtr.Zero, screen);
    }
}
