using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using NexoConverter.App.Services;
using NexoConverter.Core;

namespace NexoConverter.App.Controls;

/// <summary>value.ToString() == parameter → true; ConvertBack returns the parameter (for radio groups).</summary>
public sealed class EqConverter : IValueConverter
{
    public object Convert(object? v, Type t, object? p, CultureInfo c) => string.Equals(v?.ToString(), p?.ToString(), StringComparison.OrdinalIgnoreCase);
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c)
    {
        if (v is not true) return Binding.DoNothing;
        if (t.IsEnum && p != null) return Enum.Parse(t, p.ToString()!);
        if (t == typeof(bool) && p != null) return bool.Parse(p.ToString()!);
        return p ?? Binding.DoNothing;
    }
}

/// <summary>value == parameter → Visible (string compare, ignore case).</summary>
public sealed class EqVis : IValueConverter
{
    public object Convert(object? v, Type t, object? p, CultureInfo c) =>
        string.Equals(v?.ToString(), p?.ToString(), StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class BoolVis : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object? v, Type t, object? p, CultureInfo c)
    {
        bool b = v switch { bool x => x, int i => i != 0, string s => !string.IsNullOrEmpty(s), null => false, _ => true };
        return b ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>bool → !bool.</summary>
public sealed class NotConverter : IValueConverter
{
    public static NotConverter Instance { get; } = new();
    public object Convert(object? v, Type t, object? p, CultureInfo c) => v is not true;
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => v is not true;
}

public sealed class LevelBrush : IValueConverter
{
    public object Convert(object? v, Type t, object? p, CultureInfo c)
    {
        string key = v switch
        {
            LogLevel.Success => "B.Success",
            LogLevel.Warn => "B.Warn",
            LogLevel.Error => "B.Error",
            IssueSeverity.Error => "B.Error",
            IssueSeverity.Warning => "B.Warn",
            IssueSeverity.Info => "B.Info",
            LogOrigin.App => "B.Error",
            LogOrigin.Stale => "B.Warn",
            LogOrigin.Other => "B.Info",
            _ => "B.Text2",
        };
        if (p is string s && s == "soft") key += "Soft";
        if (key == "B.Text2Soft") key = "B.Track";
        return Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;
    }
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Horizontal panel that sizes children proportionally to <see cref="WeightProperty"/> with a fixed gap.</summary>
public sealed class ProportionalPanel : Panel
{
    public static readonly DependencyProperty WeightProperty = DependencyProperty.RegisterAttached("Weight", typeof(double), typeof(ProportionalPanel),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsParentArrange | FrameworkPropertyMetadataOptions.AffectsParentMeasure));
    public static double GetWeight(DependencyObject o) => (double)o.GetValue(WeightProperty);
    public static void SetWeight(DependencyObject o, double v) => o.SetValue(WeightProperty, v);

    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(nameof(Gap), typeof(double), typeof(ProportionalPanel),
        new FrameworkPropertyMetadata(4.0, FrameworkPropertyMetadataOptions.AffectsArrange));
    public double Gap { get => (double)GetValue(GapProperty); set => SetValue(GapProperty, value); }

    /// <summary>Minimum width of a segment so tiny categories stay visible.</summary>
    public double MinSegment { get; set; } = 6;

    private static UIElement Leaf(UIElement e) => e is ContentPresenter cp && VisualTreeHelper.GetChildrenCount(cp) > 0 ? (UIElement)VisualTreeHelper.GetChild(cp, 0) : e;

    private double WeightOf(UIElement e)
    {
        var w = GetWeight(e);
        if (w == 1.0 && e is ContentPresenter cp && cp.Content is ISegment s) w = s.Weight;
        return Math.Max(0, w);
    }

    protected override Size MeasureOverride(Size available)
    {
        double h = 0;
        foreach (UIElement c in InternalChildren) { c.Measure(new Size(double.PositiveInfinity, available.Height)); h = Math.Max(h, c.DesiredSize.Height); }
        return new Size(double.IsInfinity(available.Width) ? 0 : available.Width, h);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var kids = InternalChildren.Cast<UIElement>().ToList();
        if (kids.Count == 0) return final;
        double gaps = Gap * (kids.Count - 1);
        double avail = Math.Max(0, final.Width - gaps);
        var weights = kids.Select(WeightOf).ToList();
        double total = weights.Sum();
        if (total <= 0) { weights = weights.Select(_ => 1.0).ToList(); total = weights.Count; }
        // reserve the minimum for each segment, distribute the rest
        double reserve = MinSegment * kids.Count;
        double rest = Math.Max(0, avail - reserve);
        double x = 0;
        for (int i = 0; i < kids.Count; i++)
        {
            double w = (avail >= reserve ? MinSegment : avail / kids.Count) + rest * weights[i] / total;
            kids[i].Arrange(new Rect(x, 0, w, final.Height));
            x += w + Gap;
        }
        return final;
    }
}

public interface ISegment { double Weight { get; } }

/// <summary>Visible when any bound value is true / non-zero.</summary>
public sealed class AnyTrueVis : IMultiValueConverter
{
    public static AnyTrueVis Instance { get; } = new();
    public object Convert(object[] values, Type t, object? p, CultureInfo c) =>
        values.Any(v => v is true || (v is int i && i != 0) || (v is string s && s.Length > 0)) ? Visibility.Visible : Visibility.Collapsed;
    public object[] ConvertBack(object v, Type[] t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>True while the UI scale is not 100 % (styles drop their shadow effects then, see Styles.xaml "Card").</summary>
public sealed class UiScaleState : System.ComponentModel.INotifyPropertyChanged
{
    public static UiScaleState Instance { get; } = new();
    private bool _scaled;
    public bool IsScaled
    {
        get => _scaled;
        set { if (_scaled == value) return; _scaled = value; PropertyChanged?.Invoke(this, new(nameof(IsScaled))); }
    }
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}
