using System.IO;
using System.Windows;
using System.Windows.Input;
using NexoConverter.App.Controls;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using NexoConverter.Core;

namespace NexoConverter.App.ViewModels;

/// <summary>Runs the conversion: progress, stage, log lines, cancel; hands the outcome to the result card and history.</summary>
public sealed class RunViewModel : LoggedRun
{
    private readonly MainViewModel _main;
    private readonly ScanViewModel _scan;
    private readonly OptionsViewModel _options;
    private readonly ResultViewModel _result;

    public RunViewModel(MainViewModel main, ScanViewModel scan, OptionsViewModel options, ResultViewModel result)
    {
        _main = main;
        _scan = scan;
        _options = options;
        _result = result;

        ConvertCommand = StartOrCancel(RunConversionAsync, () => !_scan.IsScanning && _scan.Session != null && _scan.ActiveRoots.Count > 0);
        Loc.LanguageChanged += RaiseAll;
    }

    public ICommand ConvertCommand { get; }

    public async Task<RunResult?> RunConversionAsync()
    {
        var session = _scan.Session;
        var roots = _scan.ActiveRoots;
        if (session == null || roots.Count == 0) return null;
        if (string.IsNullOrWhiteSpace(_options.OutputDir)) { _options.PickOutput(); if (string.IsNullOrWhiteSpace(_options.OutputDir)) { AppServices.Notify(Loc.T("Q.NeedOutput")); return null; } }

        var opts = _options.BuildOptions(_scan);
        var cts = RunCts = new CancellationTokenSource();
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
            opts.VanillaJar = await PackCheckViewModel.VanillaJarAsync(counter, cts.Token);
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
}
