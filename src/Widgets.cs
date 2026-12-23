using System;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Pd200x;

static class Theme
{
    static SolidColorBrush B(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    // Black and white like the Danono mark; colour is kept for live, muted and warnings.
    public static readonly Brush Solid = B("#050506"), Tint = B("#E6070708"), Back = B("#66000000"), Side = B("#0CFFFFFF"),
        Line = B("#24FFFFFF"), Text = B("#F2F2F4"), Dim = B("#B4B4BC"), Accent = B("#FFC400"), Warn = B("#FF8A2B"),
        Good = B("#3FD67F"), Bad = B("#E5484D"), Hair = B("#22FFFFFF");

    /// Glass: a little light on top, and an edge that catches it.
    public static readonly Brush Card = Fade("#1AFFFFFF", "#10FFFFFF"), Edge = Fade("#66FFC400", "#1CFFFFFF");

    static Brush Fade(string top, string bottom)
    {
        var g = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(top), (Color)ColorConverter.ConvertFromString(bottom), 90);
        g.Freeze();
        return g;
    }
    public static readonly string[] ColorNames = { "白", "紅", "橙", "黃", "綠", "青", "藍", "粉", "彩虹", "靜態RGB" };

    public static Brush Swatch(int i) => i switch
    {
        0 => B("#EDEDF0"), 1 => B("#E5383B"), 2 => B("#F07A2B"), 3 => B("#E8D02F"), 4 => B("#2FBF4F"),
        5 => B("#22C7CF"), 6 => B("#3157E0"), 7 => B("#D94FC4"),
        8 => Gradient(0, "#FF4040", "#FFD030", "#30D060", "#30A0FF", "#C040FF"),
        _ => Gradient(90, "#FF3060", "#30FF80", "#3080FF"),
    };

    static Brush Gradient(double angle, params string[] stops)
    {
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = angle == 0 ? new Point(1, 1) : new Point(0, 1) };
        for (int i = 0; i < stops.Length; i++)
            g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(stops[i]), i / (stops.Length - 1.0)));
        g.Freeze();
        return g;
    }
}

static class Ui
{
    public static TextBlock Label(string text, double size = 14, Brush? color = null, bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = color ?? Theme.Text, TextWrapping = TextWrapping.Wrap,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center
    };

    public static StackPanel Stack(params UIElement[] children)
    {
        var s = new StackPanel();
        foreach (var c in children) s.Children.Add(c);
        return s;
    }

    public static StackPanel Row(params UIElement[] children)
    {
        var s = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in children)
        {
            if (c is FrameworkElement f && f.Margin.Right == 0) f.Margin = new Thickness(f.Margin.Left, f.Margin.Top, 10, f.Margin.Bottom);
            s.Children.Add(c);
        }
        return s;
    }

    public static Border Card(string title, params UIElement[] children)
    {
        var s = Stack();
        if (title.Length > 0)
        {
            var t = Label(title, 14.5, bold: true);
            var tick = new Border
            {
                Width = 3, Height = 14, CornerRadius = new CornerRadius(1.5), Background = Theme.Accent,
                Margin = new Thickness(0, 1, 10, 0)
            };
            s.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14), Children = { tick, t }
            });
        }
        foreach (var c in children) s.Children.Add(c);
        return new Border
        {
            Background = Theme.Card, BorderBrush = Theme.Edge, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(22, 18, 22, 18),
            Margin = new Thickness(0, 0, 0, 12), Child = s
        };
    }
    public static Button Button(string text, Action click)
    {
        var b = new Button { Content = text, Padding = new Thickness(14, 6, 14, 6) };
        b.Click += (_, _) => click();
        return b;
    }

    /// label | control | value
    public static Grid Line(string label, UIElement control, UIElement? tail = null, double labelWidth = 110)
    {
        var g = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelWidth) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
        g.Children.Add(Label(label, color: Theme.Dim));
        Grid.SetColumn(control, 1);
        g.Children.Add(control);
        if (tail != null)
        {
            Grid.SetColumn(tail, 2);
            if (tail is FrameworkElement f) f.Margin = new Thickness(12, 0, 0, 0);
            g.Children.Add(tail);
        }
        return g;
    }

    public static Ellipse Dot(Brush fill, double size) => new() { Width = size, Height = size, Fill = fill };
}

/// Segmented input level like on studio gear, -60 to 0 dB, with a peak that lingers for a second.
sealed class LevelMeter : FrameworkElement
{
    double _level = -60, _peak = -60;
    long _peakAt;

    public void Show(double db)
    {
        _level = db > _level ? db : Math.Max(db, _level - 2.5);
        if (_level >= _peak || Environment.TickCount64 - _peakAt > 1000) { _peak = _level; _peakAt = Environment.TickCount64; }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        const double wide = 3, step = 6;
        int count = (int)((ActualWidth + step - wide) / step);
        for (int i = 0; i < count; i++)
        {
            double db = -60 + 60.0 * (i + 1) / count, before = -60 + 60.0 * i / count;
            bool peak = _peak > -59 && _peak > before && _peak <= db;
            var lit = db > -3 ? Theme.Bad : db > -12 ? Theme.Warn : Theme.Accent;
            dc.DrawRoundedRectangle(before < _level && _level > -59 || peak ? lit : Theme.Hair, null,
                new Rect(i * step, 0, wide, ActualHeight), 1.5, 1.5);
        }
    }
}

/// Frequency response of the seven bands (RBJ cookbook biquads at 48 kHz).
sealed class EqGraph : FrameworkElement
{
    const double Rate = 48000, TopDb = 12, BottomDb = -24;
    int[] _values = Array.Empty<int>();

    public void Show(int[] values)
    {
        _values = values;
        InvalidateVisual();
    }

    static double Magnitude(int type, double f0, double gain, double q, double f)
    {
        f0 = Math.Clamp(f0, 10, Rate * 0.49);
        q = Math.Max(0.1, q);
        double w = 2 * Math.PI * f0 / Rate, cos = Math.Cos(w), alpha = Math.Sin(w) / (2 * q), a = Math.Pow(10, gain / 40);
        double b0, b1, b2, a0, a1, a2, sq = 2 * Math.Sqrt(a) * alpha;
        switch (type)
        {
            case 1: b0 = (1 - cos) / 2; b1 = 1 - cos; b2 = b0; a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha; break;
            case 2: b0 = (1 + cos) / 2; b1 = -(1 + cos); b2 = b0; a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha; break;
            case 3:
                b0 = a * (a + 1 - (a - 1) * cos + sq); b1 = 2 * a * (a - 1 - (a + 1) * cos); b2 = a * (a + 1 - (a - 1) * cos - sq);
                a0 = a + 1 + (a - 1) * cos + sq; a1 = -2 * (a - 1 + (a + 1) * cos); a2 = a + 1 + (a - 1) * cos - sq; break;
            case 4:
                b0 = a * (a + 1 + (a - 1) * cos + sq); b1 = -2 * a * (a - 1 + (a + 1) * cos); b2 = a * (a + 1 + (a - 1) * cos - sq);
                a0 = a + 1 - (a - 1) * cos + sq; a1 = 2 * (a - 1 - (a + 1) * cos); a2 = a + 1 - (a - 1) * cos - sq; break;
            default: b0 = 1 + alpha * a; b1 = -2 * cos; b2 = 1 - alpha * a; a0 = 1 + alpha / a; a1 = -2 * cos; a2 = 1 - alpha / a; break;
        }
        var z = Complex.Exp(new Complex(0, -2 * Math.PI * f / Rate));
        return 20 * Math.Log10(Math.Max(1e-6, Complex.Abs((b0 + b1 * z + b2 * z * z) / (a0 + a1 * z + a2 * z * z))));
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 10 || h < 10) return;
        dc.DrawRoundedRectangle(Theme.Back, null, new Rect(0, 0, w, h), 8, 8);
        double X(double f) => Math.Log10(f / 20) / 3 * w;
        double Y(double db) => (TopDb - Math.Clamp(db, BottomDb, TopDb)) / (TopDb - BottomDb) * h;
        var grid = new Pen(Theme.Line, 1);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Text(string s) => new(s, System.Globalization.CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, Theme.Dim, dpi);
        foreach (var (f, name) in new[] { (50.0, "50"), (100.0, "100"), (500.0, "500"), (1000.0, "1k"), (5000.0, "5k"), (10000.0, "10k") })
        {
            dc.DrawLine(grid, new Point(X(f), 0), new Point(X(f), h));
            dc.DrawText(Text(name), new Point(X(f) + 3, h - 16));
        }
        foreach (var db in new[] { 6, 0, -6, -12, -18 })
        {
            dc.DrawLine(db == 0 ? new Pen(Theme.Dim, 1) : grid, new Point(0, Y(db)), new Point(w, Y(db)));
            dc.DrawText(Text(db > 0 ? "+" + db : db.ToString()), new Point(4, Y(db) - 14));
        }
        if (_values.Length != EqPresets.Bands * EqPresets.Fields) return;

        var points = new System.Collections.Generic.List<Point>();
        for (int px = 0; px <= (int)w; px += 2)
        {
            double f = 20 * Math.Pow(1000, px / w), db = 0;
            for (int b = 0; b < EqPresets.Bands; b++)
            {
                int at = b * EqPresets.Fields;
                if (_values[at] == 0) continue;
                db += Magnitude(_values[at + 1], _values[at + 2], Reg.RawToDb(_values[at + 3]), _values[at + 4] / 100.0, f);
            }
            points.Add(new Point(px, Y(db)));
        }
        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            g.BeginFigure(points[0], false, false);
            g.PolyLineTo(points, true, false);
        }
        var area = new StreamGeometry();
        using (var g = area.Open())
        {
            g.BeginFigure(new Point(0, Y(0)), true, true);
            g.PolyLineTo(points, false, false);
            g.LineTo(new Point(points[^1].X, Y(0)), false, false);
        }
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(48, 255, 196, 0)), null, area);
        dc.DrawGeometry(null, new Pen(Theme.Accent, 1.8), line);
        dc.Pop();
    }
}
