// The frame around the pages: own title bar, side bar with icons, and the channel strip (mic, level, mute).
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Pd200x;

sealed partial class MainWindow
{
    readonly ScrollViewer _scroll = new();

    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int index, int value);

    static readonly FontFamily Glyphs = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    static readonly FontFamily Display = new("Segoe UI Variable Display, Segoe UI, Microsoft JhengHei UI");

    static BitmapFrame Picture(string name) => BitmapFrame.Create(new Uri("pack://application:,,,/" + name));

    void BuildShell()
    {
        // Own title bar, so the window is one surface; Windows still handles dragging, resizing and snapping.
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 44, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(-1),
            UseAeroCaptionButtons = false, CornerRadius = new CornerRadius(0)
        });

        // Windows would otherwise still draw its own caption buttons behind ours, showing through the glass.
        SourceInitialized += (_, _) =>
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            SetWindowLong(handle, -16 /* style */, GetWindowLong(handle, -16) & ~0x80000 /* system menu */);
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.System && e.SystemKey == System.Windows.Input.Key.F4) { e.Handled = true; Close(); }
        };

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(188) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        foreach (var height in new[] { new GridLength(44), GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            root.RowDefinitions.Add(new RowDefinition { Height = height });

        void Put(UIElement element, int row, int column, int rows = 1, int columns = 1)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            Grid.SetRowSpan(element, rows);
            Grid.SetColumnSpan(element, columns);
            root.Children.Add(element);
        }

        var glow = new RadialGradientBrush
        {
            Center = new Point(0.6, 0), GradientOrigin = new Point(0.6, 0), RadiusX = 0.75, RadiusY = 0.55,
            GradientStops = { new GradientStop(Color.FromArgb(46, 255, 196, 0), 0), new GradientStop(Color.FromArgb(0, 255, 196, 0), 1) }
        };
        Put(new Border { Background = glow, IsHitTestVisible = false }, 0, 1, 4);

        // the mark from the logo, barely there, for the glass to sit over
        Put(new Image
        {
            Source = Picture("watermark.png"), Width = 520, Height = 520, Opacity = 0.09, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, -90, -90)
        }, 1, 1, 3);

        Put(new Border { Background = Theme.Side, BorderBrush = Theme.Hair, BorderThickness = new Thickness(0, 0, 1, 0) }, 0, 0, 4);
        Put(TitleBar(), 0, 0, 1, 2);
        Put(Header(), 1, 1);
        BuildNav();
        Put(_nav, 1, 0, 2);

        var version = Ui.Label("版本 " + Update.Current, 11, Theme.Dim);
        version.Margin = new Thickness(23, 0, 0, 14);
        Put(version, 3, 0);

        _scroll.Content = _page;
        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _scroll.Padding = new Thickness(24, 18, 18, 0);
        Put(_scroll, 2, 1);

        _toast.Margin = new Thickness(24, 8, 24, 10);
        Put(_toast, 3, 1);

        Content = new Border { Background = Theme.Tint, Child = root };
        _nav.SelectedIndex = 0;
        // A maximised window with its own title bar hangs over the screen edges by the frame width.
        StateChanged += (_, _) => root.Margin = new Thickness(WindowState == WindowState.Maximized ? 7 : 0);
    }

    void BuildNav()
    {
        _nav.Background = Brushes.Transparent;
        _nav.BorderThickness = new Thickness(0);
        _nav.Padding = new Thickness(0);
        _nav.Margin = new Thickness(10, 8, 11, 0);
        _nav.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        foreach (var p in _pages)
        {
            int glyph = p.Name switch
            {
                "基本" => 0xE720, "麥克風裝置" => 0xE772, "聲音處理" => 0xE9D9, "EQ 等化器" => 0xE9E9,
                "燈光" => 0xE706, "便利功能" => 0xE945, "設定檔" => 0xE8FD, _ => 0xE713
            };
            var icon = new TextBlock
            {
                Text = char.ConvertFromUtf32(glyph), FontFamily = Glyphs, FontSize = 15, Width = 28,
                VerticalAlignment = VerticalAlignment.Center
            };
            var caption = new TextBlock { Text = p.Name, FontSize = 13.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var item = new ListBoxItem
            {
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, caption } },
                Padding = new Thickness(12, 9, 8, 9)
            };
            // These only work over the PD200X's own protocol.
            if (p.Name is "聲音處理" or "EQ 等化器" or "燈光" or "設定檔")
                _refresh.Add(() =>
                {
                    item.Visibility = _c.Generic ? Visibility.Collapsed : Visibility.Visible;
                    if (_c.Generic && item.IsSelected) _nav.SelectedIndex = 0;
                });
            _nav.Items.Add(item);
        }
        _nav.SelectionChanged += (_, _) =>
        {
            if (_nav.SelectedIndex < 0) return;
            _page.Content = _pages[_nav.SelectedIndex].Page;
            _scroll.ScrollToTop();
        };
    }

    FrameworkElement TitleBar()
    {
        var logo = new Image { Width = 22, Height = 22, Source = Picture("logo.png") };
        var name = Ui.Label("Danono Mic", 13, bold: true);
        name.Margin = new Thickness(10, 0, 0, 0);
        var title = new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(18, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, Children = { logo, name }
        };

        var update = Ui.Button("", InstallUpdate);
        update.Padding = new Thickness(12, 3, 12, 3);
        update.Margin = new Thickness(0, 0, 10, 0);
        update.FontSize = 12;
        update.VerticalAlignment = VerticalAlignment.Center;
        WindowChrome.SetIsHitTestVisibleInChrome(update, true);
        _refresh.Add(() =>
        {
            update.Visibility = _release == null ? Visibility.Collapsed : Visibility.Visible;
            update.Content = _release == null ? "" : "更新到 " + _release.Version;
        });

        Button Caption(int glyph, string tip, Action click)
        {
            var b = new Button
            {
                Content = char.ConvertFromUtf32(glyph), ToolTip = tip,
                Style = (Style)Application.Current.FindResource("Caption")
            };
            b.Click += (_, _) => click();
            WindowChrome.SetIsHitTestVisibleInChrome(b, true);
            return b;
        }
        var minimize = Caption(0xE921, "最小化", () => WindowState = WindowState.Minimized);
        var maximize = Caption(0xE922, "最大化", () =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
        StateChanged += (_, _) =>
            maximize.Content = char.ConvertFromUtf32(WindowState == WindowState.Maximized ? 0xE923 : 0xE922);
        var close = Caption(0xE8BB, "關閉", Close);
        close.Background = Theme.Bad;

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { update, minimize, maximize, close }
        };
        return new Grid { Children = { title, buttons } };
    }

    /// The strip that stays on every page: which mic, how loud, and the mute button.
    FrameworkElement Header()
    {
        var device = Ui.Label("", 22, bold: true);
        device.FontFamily = Display;
        device.TextWrapping = TextWrapping.NoWrap;
        device.TextTrimming = TextTrimming.CharacterEllipsis;
        var status = Ui.Label("", 12, Theme.Dim);
        var warn = Ui.Label("", 12, Theme.Warn);
        var dot = Ui.Dot(Theme.Bad, 6);
        dot.Margin = new Thickness(1, 1, 8, 0);
        var name = Ui.Stack(device, new StackPanel { Orientation = Orientation.Horizontal, Children = { dot, status } }, warn);
        name.Width = 230;
        name.VerticalAlignment = VerticalAlignment.Center;

        var meter = new LevelMeter { Height = 22, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 12, 0) };
        var db = Ui.Label("", 13, Theme.Dim);
        db.Width = 56;
        db.TextAlignment = TextAlignment.Right;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) =>
        {
            if (!IsVisible || WindowState == WindowState.Minimized) return;
            float level = _c.LevelDb;
            meter.Show(level);
            db.Text = level <= -60 ? "— dB" : $"{level:0} dB";
        };
        timer.Start();

        var mute = new Button
        {
            Width = 118, Height = 42, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(20, 0, 0, 0)
        };
        mute.Click += (_, _) => _c.ToggleMute();

        _refresh.Add(() =>
        {
            bool muted = _c.Get(Reg.Mute) == 1;
            device.Text = !_c.Ready ? "找不到麥克風" : _c.DeviceName;
            device.ToolTip = _c.Ready ? _c.DeviceName : null;
            dot.Fill = _c.Ready ? Theme.Good : Theme.Bad;
            status.Text = !_c.Ready ? "請插上麥克風" : _c.Generic ? "基本控制" : "已連線，完整控制";
            warn.Text = _c.VendorAppRunning ? "Maono Link 也在執行，可能互相覆蓋設定" : "";
            mute.IsEnabled = _c.Ready;
            mute.Content = muted ? "已靜音" : "收音中";
            mute.Background = muted ? Theme.Bad : Theme.Accent;
            mute.BorderBrush = mute.Background;
            mute.Foreground = muted ? Brushes.White : Brushes.Black;
        });

        var g = new Grid { Margin = new Thickness(24, 8, 24, 18) };
        var parts = new FrameworkElement[] { name, meter, db, mute };
        for (int i = 0; i < parts.Length; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = parts[i] == meter ? new GridLength(1, GridUnitType.Star) : GridLength.Auto
            });
            Grid.SetColumn(parts[i], i);
            g.Children.Add(parts[i]);
        }
        return new Border { BorderBrush = Theme.Hair, BorderThickness = new Thickness(0, 0, 0, 1), Child = g };
    }
}
