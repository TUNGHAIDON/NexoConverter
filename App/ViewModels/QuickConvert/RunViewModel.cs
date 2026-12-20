using System.IO;
using System.Windows;
using System.Windows.Input;
using NexoConverter.App.Controls;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using NexoConverter.Core;

namespace NexoConverter.App.ViewModels;

/// <summary>Runs the conversion: progress, stage, log lines, cancel; hands the outcome to the result card and history.</summary>
public sealed class RunViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly ScanViewModel _scan;
    private readonly OptionsViewModel _options;
    private readonly ResultViewModel _result;
    private CancellationTokenSource? _cts;

    public RunViewModel(MainViewModel main, ScanViewModel scan, OptionsViewModel options, ResultViewModel result)
    {
        _main = main;
        _scan = scan;
        _options = options;
        _result = result;

        ConvertCommand = new AsyncCommand(ConvertOrCancel, () => IsRunning || (!_scan.IsScanning && _scan.Session != null && _scan.ActiveRoots.Count > 0));
        ToggleLogCommand = new RelayCommand(() => IsLogOpen = !IsLogOpen);
        ClearLogCommand = new RelayCommand(() => { Log.ReplaceAll(Array.Empty<LogLine>()); IsLogOpen = false; OnPropertyChanged(nameof(HasLog)); });
        CopyLogCommand = new RelayCommand(() => { try { Clipboard.SetText(string.Join(Environment.NewLine, Log.Select(l => $"{l.Time} [{l.Level}] {l.Text}"))); } catch { } });
        Loc.LanguageChanged += RaiseAll;
    }

    public ICommand ConvertCommand { get; }
    public ICommand ToggleLogCommand { get; }
    public ICommand ClearLogCommand { get; }
    public ICommand CopyLogCommand { get; }

    private bool _running;
    public bool IsRunning { get => _running; private set { if (Set(ref _running, value)) CommandManager.InvalidateRequerySuggested(); } }

    public double Progress { get => _progress; private set { if (Set(ref _progress, value)) OnPropertyChanged(nameof(ProgressText)); } }
    private double _progress;
    public string ProgressText => $"{Progress * 100:0}%";
    private string _stage = "";
    public string Stage { get => _stage; private set => Set(ref _stage, value); }

    // log
    public BulkObservableCollection<LogLine> Log { get; } = new();
    private bool _logOpen;
    public bool IsLogOpen { get => _logOpen; set => Set(ref _logOpen, value); }
    public bool HasLog => Log.Count > 0;
    private int _warns, _errors;
    public int LogWarnings { get => _warns; private set => Set(ref _warns, value); }
    public int LogErrors { get => _errors; private set => Set(ref _errors, value); }

    private async Task ConvertOrCancel()
    {
        if (IsRunning) { _cts?.Cancel(); return; }
        await RunConversionAsync();
    }

    public async Task<RunResult?> RunConversionAsync()
    {
        var session = _scan.Session;
        var roots = _scan.ActiveRoots;
        if (session == null || roots.Count == 0) return null;
        if (string.IsNullOrWhiteSpace(_options.OutputDir)) { _options.PickOutput(); if (string.IsNullOrWhiteSpace(_options.OutputDir)) { AppServices.Notify(Loc.T("Q.NeedOutput")); return null; } }

        var opts = _options.BuildOptions(_scan);
        var cts = _cts = new CancellationTokenSource();
        var output = _options.OutputDir;
        _result.Clear();
        IsRunning = true;
        Progress = 0; Stage = "";
        LogWarnings = 0; LogErrors = 0;
        Log.ReplaceAll(Array.Empty<LogLine>());
        // the log is opened from the result card when the run is done (progress is shown in the hero card)
        IsLogOpen = false;
        var history = new HistoryEntry
        {
            Input = _scan.InputPath, OutputDir = output, OutputNexo = Path.Combine(output, "Nexo"),
            Plugins = roots.Select(r => r.Name).ToList(),
        };
        var started = DateTime.Now;
        var uiLog = new UiLog(Log, (f, s) => { Progress = Math.Clamp(f, 0, 1); Stage = s; });
        var counter = new CountingWrapper(uiLog);
        RunResult? result = null;
        try
        {
            // client jar of the server's version (Pack check > server jar): full vanilla item definitions
            if (SettingsService.Current.ServerJarPath is { } serverJar && File.Exists(serverJar))
                try { opts.VanillaJar = await MinecraftClientJar.EnsureAsync(serverJar, PackCheckViewModel.ClientJarCache, counter, cts.Token); }
                catch (Exception e) when (e is not OperationCanceledException) { counter.Warn("Server jar " + Path.GetFileName(serverJar) + ": " + e.Message); }
            result = await Task.Run(() => ConversionRunner.Run(session, roots, output, opts, counter, cts.Token), cts.Token);
            history.Status = "ok";
            history.FilesWritten = result.FilesWritten; history.FilesSkipped = result.FilesSkipped; history.FilesOverwritten = result.FilesOverwritten;
            history.Warnings = result.Warnings; history.Errors = result.Errors; history.ZipPath = result.ZipPath;
            history.OutputNexo = result.OutputNexo;
            history.ProducedFiles = result.ProducedFiles.ToList();
            history.DurationSeconds = result.Duration.TotalSeconds;
            Progress = 1;
        }
        catch (OperationCanceledException)
        {
            history.Status = "cancelled";
            uiLog.Log(LogLevel.Warn, "Cancelled");
        }
        catch (Exception e)
        {
            history.Status = "failed";
            history.FailureMessage = e.Message;
            uiLog.Log(LogLevel.Error, e.Message);
        }
        finally
        {
            uiLog.Dispose();
            if (history.DurationSeconds == 0) history.DurationSeconds = (DateTime.Now - started).TotalSeconds;
            if (result == null) { history.Warnings = counter.Warnings; history.Errors = counter.Errors; }
            LogWarnings = counter.Warnings; LogErrors = counter.Errors;
            OnPropertyChanged(nameof(HasLog));
            IsRunning = false;
        }

        SettingsService.AddHistory(history);
        _main.OnRunFinished(history);
        _result.Show(history, result?.Fixes);
        return result;
    }

    private sealed class CountingWrapper : ILog
    {
        private readonly ILog _inner;
        public int Warnings, Errors;
        public CountingWrapper(ILog inner) => _inner = inner;
        public void Log(LogLevel level, string message)
        {
            if (level == LogLevel.Warn) Interlocked.Increment(ref Warnings);
            else if (level == LogLevel.Error) Interlocked.Increment(ref Errors);
            _inner.Log(level, message);
        }
        public void Progress(double fraction, string stage) => _inner.Progress(fraction, stage);
    }
}
