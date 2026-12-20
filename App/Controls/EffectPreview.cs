using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;

namespace NexoConverter.App.Controls;

/// <summary>
/// Animated preview of one Text Effects by Akis line: draws <see cref="Text"/> glyph by glyph and applies the
/// functions of <see cref="Calls"/> (rainbow(); wave(); outline(0x000000); …) roughly the way the core shader does.
/// It only animates while visible.
/// </summary>
public sealed class EffectPreview : FrameworkElement
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(EffectPreview),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure, (d, _) => ((EffectPreview)d)._glyphs = null));
    public static readonly DependencyProperty CallsProperty = DependencyProperty.Register(nameof(Calls), typeof(string), typeof(EffectPreview),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure, (d, _) => ((EffectPreview)d).ParseCalls()));

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public string Calls { get => (string)GetValue(CallsProperty); set => SetValue(CallsProperty, value); }

    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private const double Size = 15, Pad = 5;
    private readonly Dictionary<string, Color[]> _fx = new();
    private List<(Geometry Shape, double X)>? _glyphs;
    private double _width, _height;

    public EffectPreview()
    {
        IsVisibleChanged += (_, _) => Hook();
        Loaded += (_, _) => Hook();
        Unloaded += (_, _) => CompositionTarget.Rendering -= Tick;
    }

    private void Hook()
    {
        CompositionTarget.Rendering -= Tick;
        if (IsVisible && IsLoaded) CompositionTarget.Rendering += Tick;
    }

    private double _lastFrame;
    // ~30 fps is enough for these effects and halves the redraws (tiles keep animating while scrolled out of view)
    private void Tick(object? s, EventArgs e)
    {
        double now = Clock.Elapsed.TotalSeconds;
        if (now - _lastFrame < 1 / 30.0) return;
        _lastFrame = now;
        InvalidateVisual();
    }

    private void ParseCalls()
    {
        _fx.Clear();
        foreach (Match m in Regex.Matches(Calls ?? "", @"(\w+)\s*\(([^)]*)\)"))
            _fx[m.Groups[1].Value] = Regex.Matches(m.Groups[2].Value, @"0x([0-9A-Fa-f]{6})")
                .Select(c => Hex(c.Groups[1].Value)).ToArray();
    }

    private static Color Hex(string h) => Color.FromRgb(
        byte.Parse(h[..2], NumberStyles.HexNumber), byte.Parse(h[2..4], NumberStyles.HexNumber), byte.Parse(h[4..], NumberStyles.HexNumber));

    private void BuildGlyphs()
    {
        _glyphs = new();
        var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip, x = 0, h = 0;
        foreach (var ch in StringInfoElements(Text ?? ""))
        {
            var ft = new FormattedText(ch, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, Size, Brushes.White, dpi);
            _glyphs.Add((ft.BuildGeometry(new Point(0, 0)), x));
            x += ft.WidthIncludingTrailingWhitespace;
            h = Math.Max(h, ft.Height);
        }
        _width = x; _height = h;
    }

    private static IEnumerable<string> StringInfoElements(string s)
    {
        var e = StringInfo.GetTextElementEnumerator(s);
        while (e.MoveNext()) yield return (string)e.Current;
    }

    protected override Size MeasureOverride(Size available)
    {
        if (_glyphs == null) BuildGlyphs();
        return new Size(_width + Pad * 2, _height + Pad * 2);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_glyphs == null) BuildGlyphs();
        double t = Clock.Elapsed.TotalSeconds;
        int n = _glyphs!.Count;
        // whole-line effects
        if (Has("blink") && (int)(t * 2) % 2 == 1) return;
        double alpha = Has("pulse") ? 0.55 + 0.45 * (0.5 + 0.5 * Math.Sin(t * 4)) : 1;
        double lineX = Has("sway") ? Math.Sin(t * 3) * 2.5 : 0;
        double lineY = Has("bounce") ? -Math.Abs(Math.Sin(t * 4)) * 4 : 0;
        bool glitchNow = Has("glitch") && Math.Sin(t * 13) > 0.85;

        for (int i = 0; i < n; i++)
        {
            var (shape, gx) = _glyphs[i];
            double x = Pad + gx + lineX, y = Pad + lineY;
            if (Has("wave")) y += Math.Sin(t * 5 + i * 0.7) * 2.5;
            if (Has("jump")) y -= Math.Max(0, Math.Sin(t * 5 - i * 0.5)) * 4;
            if (Has("shake")) { x += Noise(t, i, 1) * 1.2; y += Noise(t, i, 2) * 1.2; }
            if (glitchNow) x += Noise(t, i, 3) * 3;

            var color = Base(t, i, n);
            if (glitchNow && Noise(t, i, 4) > 0.3) color = Colors.White;
            if (Has("shine")) color = Lerp(color, Colors.White, Math.Max(0, 1 - Math.Abs((t * 8 % (n + 8)) - 4 - i) / 2) * 0.8);
            color.A = (byte)(255 * alpha);

            // under-layers: glow, extrude, outline, chromatic, shadow
            if (Arg("glow") is { } glow)
                foreach (var (dx, dy) in Ring(2)) Draw(dc, shape, x + dx, y + dy, WithAlpha(glow, 0.35 * alpha));
            if (_fx.TryGetValue("extrude", out var ex) && ex.Length > 0)
                for (int k = 2; k >= 1; k--) Draw(dc, shape, x + k, y + k, WithAlpha(ex[0], alpha));
            if (Arg("outline") is { } outline)
                foreach (var (dx, dy) in Ring(1)) Draw(dc, shape, x + dx, y + dy, WithAlpha(outline, alpha));
            if (Has("chromatic"))
            {
                Draw(dc, shape, x - 1.2, y, Color.FromArgb((byte)(170 * alpha), 255, 40, 60));
                Draw(dc, shape, x + 1.2, y, Color.FromArgb((byte)(170 * alpha), 40, 200, 255));
            }
            if (!Has("noShadow") && !_fx.ContainsKey("outline") && !_fx.ContainsKey("extrude"))
            {
                var sh = Arg("shadowColor") ?? Color.FromRgb((byte)(color.R / 4), (byte)(color.G / 4), (byte)(color.B / 4));
                Draw(dc, shape, x + 1.5, y + 1.5, WithAlpha(sh, alpha));
            }

            if (_fx.TryGetValue("bands", out var bands) && bands.Length >= 3 && !Has("rainbow"))
            {
                var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
                g.GradientStops.Add(new GradientStop(WithAlpha(bands[0], alpha), 0.33));
                g.GradientStops.Add(new GradientStop(WithAlpha(bands[1], alpha), 0.34));
                g.GradientStops.Add(new GradientStop(WithAlpha(bands[1], alpha), 0.66));
                g.GradientStops.Add(new GradientStop(WithAlpha(bands[2], alpha), 0.67));
                Draw(dc, shape, x, y, g);
            }
            else Draw(dc, shape, x, y, color);

            if (Has("sparkle") && Noise(Math.Floor(t * 3), i, 5) > 0.75)
                dc.DrawEllipse(Brushes.White, null, new Point(x + 3 + Noise(t, i, 6) * 3, y + 4), 1.3, 1.3);
        }
    }

    private bool Has(string fn) => _fx.ContainsKey(fn);
    private Color? Arg(string fn) => _fx.TryGetValue(fn, out var a) && a.Length > 0 ? a[0] : null;

    private Color Base(double t, int i, int n)
    {
        if (Has("rainbow")) return FromHue((t * 0.35 + i * 0.07) % 1);
        if (_fx.TryGetValue("gradient", out var g) && g.Length >= 2) return Lerp(g[0], g[1], n <= 1 ? 0 : i / (double)(n - 1));
        if (_fx.TryGetValue("flow", out var f) && f.Length >= 2) return Lerp(f[0], f[1], 0.5 + 0.5 * Math.Sin(t * 3 - i * 0.5));
        return Arg("recolor") ?? Colors.White;
    }

    private static readonly (double, double)[] Ring1 = { (-1, 0), (1, 0), (0, -1), (0, 1), (-1, -1), (1, 1), (-1, 1), (1, -1) };
    private static IEnumerable<(double, double)> Ring(double r) => Ring1.Select(p => (p.Item1 * r, p.Item2 * r));

    private static void Draw(DrawingContext dc, Geometry g, double x, double y, Color c) => Draw(dc, g, x, y, new SolidColorBrush(c));
    private static void Draw(DrawingContext dc, Geometry g, double x, double y, Brush b)
    {
        dc.PushTransform(new TranslateTransform(x, y));
        dc.DrawGeometry(b, null, g);
        dc.Pop();
    }

    /// <summary>Repeatable pseudo-random value in [-1, 1] that changes ~12 times a second.</summary>
    private static double Noise(double t, int i, int salt)
    {
        int h = HashCode.Combine((int)(t * 12), i, salt);
        return (h & 0xFFFF) / 32767.5 - 1;
    }

    private static Color WithAlpha(Color c, double a) => Color.FromArgb((byte)(255 * a), c.R, c.G, c.B);
    private static Color Lerp(Color a, Color b, double k) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * k), (byte)(a.G + (b.G - a.G) * k), (byte)(a.B + (b.B - a.B) * k));

    private static Color FromHue(double h)
    {
        double r = Math.Abs(h * 6 - 3) - 1, g = 2 - Math.Abs(h * 6 - 2), b = 2 - Math.Abs(h * 6 - 4);
        static byte B(double v) => (byte)(255 * Math.Clamp(v, 0, 1));
        return Color.FromRgb(B(r), B(g), B(b));
    }
}
