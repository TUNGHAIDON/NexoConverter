using System.Windows;
using System.Windows.Input;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using NexoConverter.Core;

namespace NexoConverter.App.ViewModels;

/// <summary>Progress, cancel and log drawer of a page's long run (Quick convert, Install mobs).</summary>
public abstract class LoggedRun : ObservableObject
{
    protected CancellationTokenSource? RunCts;

    protected LoggedRun()
    {
        ToggleLogCommand = new RelayCommand(() => IsLogOpen = !IsLogOpen);
        ClearLogCommand = new RelayCommand(() => { Log.ReplaceAll(Array.Empty<LogLine>()); IsLogOpen = false; OnPropertyChanged(nameof(HasLog)); });
        CopyLogCommand = new RelayCommand(() => { try { Clipboard.SetText(string.Join(Environment.NewLine, Log.Select(l => $"{l.Time} [{l.Level}] {l.Text}"))); } catch { } });
    }

    public ICommand ToggleLogCommand { get; }
    public ICommand ClearLogCommand { get; }
    public ICommand CopyLogCommand { get; }

    /// <summary>One button that starts the run and cancels it (an AsyncCommand alone is disabled while it runs, so it could not cancel).</summary>
    protected ICommand StartOrCancel(Func<Task> run, Func<bool> canStart)
    {
        var start = new AsyncCommand(run);
        long startedAt = 0;
        return new RelayCommand(() =>
        {
            if (!IsRunning) { startedAt = Environment.TickCount64; start.Execute(null); }
            // the second click of a double click must not cancel what the first one started
            else if (Environment.TickCount64 - startedAt > 600) RunCts?.Cancel();
        }, () => IsRunning || canStart());
    }

    private bool _running;
    public bool IsRunning { get => _running; protected set { if (Set(ref _running, value)) CommandManager.InvalidateRequerySuggested(); } }

    public double Progress { get => _progress; protected set { if (Set(ref _progress, value)) OnPropertyChanged(nameof(ProgressText)); } }
    private double _progress;
    public string ProgressText => $"{Progress * 100:0}%";
    private string _stage = "";
    public string Stage { get => _stage; protected set => Set(ref _stage, value); }

    public BulkObservableCollection<LogLine> Log { get; } = new();
    private bool _logOpen;
    public bool IsLogOpen { get => _logOpen; set => Set(ref _logOpen, value); }
    public bool HasLog => Log.Count > 0;
    private int _warns, _errors;
    public int LogWarnings { get => _warns; protected set => Set(ref _warns, value); }
    public int LogErrors { get => _errors; protected set => Set(ref _errors, value); }

    protected sealed class CountingWrapper : ILog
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
