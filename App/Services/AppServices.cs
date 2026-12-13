using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using NexoConverter.App.Mvvm;
using NexoConverter.Core;

namespace NexoConverter.App.Services;

public static class AppServices
{
    public static IConverter[] CreateConverters() =>
        new IConverter[] { new NexoPassthroughConverter(), new NexoConverter.Oraxen.OraxenConverter(), new NexoConverter.ItemsAdder.ItemsAdderConverter(), new ResourcePackConverter(new NexoConverter.ItemsAdder.ItemsAdderConverter()) };

    /// <summary>Set by MainViewModel: shows a transient message in the window.</summary>
    public static Action<string, bool>? Toast { get; set; }

    public static void ReportError(Exception e)
    {
        Debug.WriteLine(e);
        if (Toast != null) Toast(e.Message, true);
        else MessageBox.Show(e.Message, "Nexo Converter", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    public static void Notify(string message) => Toast?.Invoke(message, false);

    /// <summary>Opens an http(s) link in the default browser.</summary>
    public static void OpenUrl(string? url)
    {
        if (string.IsNullOrEmpty(url) || !(url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception e) { ReportError(e); }
    }

    public static void OpenFolder(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (Directory.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            else Notify(Loc.F("Err.NotFound", path));
        }
        catch (Exception e) { ReportError(e); }
    }

    public static void OpenFile(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) { OpenFolder(path); return; }
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch { OpenFolder(path); }
    }

    public static void ApplyTheme(string theme)
    {
        var res = Application.Current.Resources.MergedDictionaries;
        var src = new Uri($"pack://application:,,,/NexoConverter;component/Themes/Colors.{(theme == "dark" ? "Dark" : "Light")}.xaml");
        var existing = res.FirstOrDefault(d => d.Source != null && d.Source.OriginalString.Contains("/Themes/Colors."));
        var dict = new ResourceDictionary { Source = src };
        if (existing != null) res[res.IndexOf(existing)] = dict; else res.Insert(0, dict);
    }

    public static string FormatBytes(long b)
    {
        string[] u = { "B", "KB", "MB", "GB" };
        double v = b; int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{b} B" : $"{v:0.##} {u[i]}";
    }

    public static (string Number, string Unit) SplitBytes(long b)
    {
        var s = FormatBytes(b);
        int sp = s.LastIndexOf(' ');
        return (s[..sp], s[(sp + 1)..]);
    }
}

public sealed class LogLine
{
    public LogLevel Level { get; init; }
    public string Text { get; init; } = "";
    public string Time { get; init; } = "";
}

/// <summary>
/// ILog that buffers messages from any thread and flushes them to the UI in batches (every 120 ms) so thousands of
/// lines never flood the dispatcher. Progress is sampled the same way.
/// </summary>
public sealed class UiLog : ILog, IDisposable
{
    private readonly ConcurrentQueue<LogLine> _queue = new();
    private readonly DispatcherTimer _timer;
    private readonly BulkObservableCollection<LogLine> _target;
    private readonly Action<double, string>? _progress;
    private double _fraction = -1; private string _stage = "";
    private volatile bool _progressDirty;
    public const int MaxLines = 20000;

    public UiLog(BulkObservableCollection<LogLine> target, Action<double, string>? progress)
    {
        _target = target; _progress = progress;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(120), DispatcherPriority.Background, (_, _) => Flush(), Application.Current.Dispatcher);
        _timer.Start();
    }

    public void Log(LogLevel level, string message) =>
        _queue.Enqueue(new LogLine { Level = level, Text = ILog.StripTags(message), Time = DateTime.Now.ToString("HH:mm:ss") });

    public void Progress(double fraction, string stage)
    {
        lock (_queue) { _fraction = fraction; _stage = stage; }
        _progressDirty = true;
    }

    public void Flush()
    {
        if (!_queue.IsEmpty)
        {
            var batch = new List<LogLine>();
            while (batch.Count < 5000 && _queue.TryDequeue(out var l)) batch.Add(l);
            _target.AddRange(batch);
            _target.TrimFront(MaxLines);
        }
        if (_progressDirty)
        {
            _progressDirty = false;
            double f; string s;
            lock (_queue) { f = _fraction; s = _stage; }
            _progress?.Invoke(f, s);
        }
    }

    public void Dispose() { _timer.Stop(); Flush(); }
}
