using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using NexoConverter.Core;

namespace NexoConverter.App.ViewModels;

/// <summary>One line of the reference check's result list.</summary>
public sealed record ReferenceRow(string Mark, string Text, bool IsProblem, bool IsHeader = false);

/// <summary>
/// Settings › "Compare with Nexo's own converter": converts an input with the app (--literal) and with the loaded
/// nexo.jar on a local test server (<see cref="ReferenceCheck"/>), then lists the differences. Never starts the
/// server before the user accepted the Minecraft EULA, and asks before downloading Java / Paper.
/// </summary>
public sealed class ReferenceViewModel : ObservableObject
{
    private AppSettings S => SettingsService.Current;
    private CancellationTokenSource? _cts;

    public ReferenceViewModel()
    {
        BrowseInputCommand = new RelayCommand(() =>
        {
            var d = new OpenFolderDialog { Title = Loc.T("R.Input") };
            if (Directory.Exists(Input)) d.InitialDirectory = Input;
            if (d.ShowDialog() == true) Input = d.FolderName;
        });
        RunCommand = new RelayCommand(async () => await RunOrCancelAsync(), () => IsRunning || CanRun);
        OpenResultCommand = new RelayCommand(() => AppServices.OpenFolder(Path.Combine(ReferenceDir, "last-check")),
            () => Directory.Exists(Path.Combine(ReferenceDir, "last-check")));
        OpenEulaCommand = new RelayCommand(() =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(NexoReferenceServer.EulaUrl) { UseShellExecute = true }); }
            catch { }
        });
        Loc.LanguageChanged += () => { OnPropertyChanged(nameof(JarText)); OnPropertyChanged(nameof(Status)); };
    }

    /// <summary>Downloads, test servers and the last check: next to the data of a portable copy, else in %LOCALAPPDATA% (large, machine-local).</summary>
    public static string ReferenceDir => SettingsService.IsPortable
        ? Path.Combine(SettingsService.Dir, "reference")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexoConverter", "reference");

    public string Input
    {
        get => S.ReferenceInput ?? "";
        set { S.ReferenceInput = value; SettingsService.Save(); OnPropertyChanged(); CommandManager.InvalidateRequerySuggested(); }
    }

    /// <summary>The user's acceptance of the Minecraft EULA (required to start the test server).</summary>
    public bool EulaAccepted
    {
        get => S.ReferenceEulaAccepted;
        set { S.ReferenceEulaAccepted = value; SettingsService.Save(); OnPropertyChanged(); CommandManager.InvalidateRequerySuggested(); }
    }

    public string JarText => NexoProfile.Jar is { } j ? Loc.F("R.Jar", j.Version, Path.GetFileName(j.Path)) : Loc.T("R.NoJar");

    private bool CanRun => NexoProfile.Jar != null && EulaAccepted && (Directory.Exists(Input) || File.Exists(Input));

    private bool _isRunning;
    public bool IsRunning { get => _isRunning; private set { if (Set(ref _isRunning, value)) { OnPropertyChanged(nameof(RunLabel)); CommandManager.InvalidateRequerySuggested(); } } }
    public string RunLabel => IsRunning ? Loc.T("R.Cancel") : Loc.T("R.Run");

    private string _status = "";
    public string Status { get => _status; private set => Set(ref _status, value); }
    private double _progress;
    public double Progress { get => _progress; private set => Set(ref _progress, value); }

    public BulkObservableCollection<LogLine> Log { get; } = new();
    public ObservableCollection<ReferenceRow> Rows { get; } = new();
    private bool _hasResult;
    public bool HasResult { get => _hasResult; private set => Set(ref _hasResult, value); }

    public ICommand BrowseInputCommand { get; }
    public ICommand RunCommand { get; }
    public ICommand OpenResultCommand { get; }
    public ICommand OpenEulaCommand { get; }

    public void RaiseJar() { OnPropertyChanged(nameof(JarText)); CommandManager.InvalidateRequerySuggested(); }

    private async Task RunOrCancelAsync()
    {
        if (IsRunning) { _cts?.Cancel(); return; }
        var jar = NexoProfile.Jar;
        if (jar == null || !EulaAccepted) return;
        var profile = NexoProfile.Active;
        var dir = ReferenceDir;

        // downloads need the user's go-ahead: say what and how much
        bool needJava = JavaRuntime.Find(dir, profile.Reference.JavaMajor) == null;
        var serverDir = Path.Combine(dir, "paper-" + profile.Reference.PaperVersion);
        bool needPaper = !File.Exists(Path.Combine(serverDir, "paper.jar"));
        if (needJava || needPaper)
        {
            var parts = new List<string>();
            if (needJava) parts.Add(Loc.F("R.DlJava", profile.Reference.JavaMajor, JavaRuntime.DownloadSizeMb));
            if (needPaper) parts.Add(Loc.F("R.DlPaper", profile.Reference.PaperVersion, PaperDownload.DownloadSizeMb));
            var msg = Loc.F("R.DlAsk", string.Join("\n", parts), dir);
            if (MessageBox.Show(msg, "Nexo Converter", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        }

        IsRunning = true;
        HasResult = false;
        Rows.Clear();
        Log.Clear();
        Progress = 0;
        Status = Loc.T("R.Running");
        _cts = new CancellationTokenSource();
        using var log = new UiLog(Log, (f, s) => { Progress = f < 0 ? 0 : f; });
        try
        {
            var opts = new ReferenceCheck.Options
            {
                Input = Input, NexoJar = jar.Path, ReferenceDir = dir, EulaAccepted = EulaAccepted, AllowJavaDownload = needJava,
            };
            var report = await Task.Run(() => ReferenceCheck.RunAsync(opts, AppServices.CreateConverters(), log, _cts.Token));
            log.Flush();
            Fill(report);
            Status = report.Roots.Count == 0 ? Loc.T("R.NothingToCompare")
                : report.Problems == 0 ? Loc.F("R.AllSame", report.NexoVersion) : Loc.F("R.Problems", report.Problems);
        }
        catch (OperationCanceledException) { Status = Loc.T("R.Cancelled"); }
        catch (Exception e) { Status = Loc.F("R.Failed", e.Message); }
        finally
        {
            IsRunning = false;
            _cts.Dispose(); _cts = null;
        }
    }

    private void Fill(ReferenceReport report)
    {
        foreach (var r in report.Roots)
        {
            Rows.Add(new ReferenceRow(r.Problems == 0 ? "✓" : "✗",
                Loc.F("R.RootLine", r.Plugin, r.Same, r.Known, r.Problems, r.SourcePath), r.Problems > 0, true));
            foreach (var d in r.Diffs.Where(d => d.Kind != ReferenceDiffKind.Same).OrderBy(d => d.IsProblem ? 0 : 1).ThenBy(d => d.Path))
                Rows.Add(new ReferenceRow(d.IsProblem ? "✗" : "≈", $"{d.Path}  ·  {KindText(d)}", d.IsProblem));
        }
        foreach (var s in report.SkippedRoots) Rows.Add(new ReferenceRow("–", s, false));
        HasResult = Rows.Count > 0;
    }

    private static string KindText(ReferenceDiff d) => d.Kind switch
    {
        ReferenceDiffKind.Known => Loc.T("R.Known." + d.Reason),
        ReferenceDiffKind.Different => Loc.T("R.Different"),
        ReferenceDiffKind.OnlyApp => Loc.T("R.OnlyApp"),
        ReferenceDiffKind.OnlyReference => Loc.T("R.OnlyNexo"),
        _ => "",
    };
}
