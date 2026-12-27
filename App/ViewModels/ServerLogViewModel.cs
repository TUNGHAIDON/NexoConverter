using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using NexoConverter.Core;

namespace NexoConverter.App.ViewModels;

public sealed class LogHeaderRow
{
    public LogOrigin Origin { get; init; }
    public string Title { get; init; } = "";
    public int Count { get; init; }
    /// <summary>Only the "not made by the app" group can be folded.</summary>
    public bool CanFold => Origin == LogOrigin.Other;
    public bool Folded { get; init; }
}

public sealed class LogRow
{
    public required LogEntry Entry { get; init; }
    public IssueSeverity Severity => Entry.Severity;
    public LogOrigin Origin => Entry.Origin;
    public string Message => Entry.Text(Loc.I.Language);
    public string? Hint => Entry.Hint(Loc.I.Language);
    public bool HasHint => Hint != null;
    public string Location => $"L{Entry.Line}  {Entry.Time}" + (Entry.File != null ? "  ·  " + Entry.File : "") + (Entry.Count > 1 ? $"  ·  ×{Entry.Count}" : "");
    public string Raw => Entry.Message + (Entry.Stack.Count > 0 ? "\n" + string.Join("\n", Entry.Stack) : "");
    public bool CanOpen => Entry.LocalPath != null;
    public string Glyph => Entry.Severity switch { IssueSeverity.Error => "", IssueSeverity.Warning => "", _ => "" };
}

/// <summary>
/// Pack checks › Server log: fetch logs/latest.log through NixSCP (or open / drop a log file), analyse it with
/// <see cref="LogAnalyzer"/> against the manifest of the Nexo folder and list problems by origin.
/// </summary>
public sealed class ServerLogViewModel : ObservableObject
{
    private readonly Func<string> _nexoFolder;
    private LogReport? _report;
    private bool _showIgnored;
    public ObservableCollection<NixSite> Sites { get; } = new();
    public BulkObservableCollection<object> Rows { get; } = new();

    public ServerLogViewModel(Func<string> nexoFolder)
    {
        _nexoFolder = nexoFolder;
        _remotePath = SettingsService.Current.ServerLogPath;
        _logFile = SettingsService.Current.LastServerLog ?? "";
        FetchCommand = new AsyncCommand(FetchAsync, () => !IsBusy);
        LoadSitesCommand = new AsyncCommand(LoadSitesAsync, () => !IsBusy);
        BrowseCommand = new AsyncCommand(BrowseAsync, () => !IsBusy);
        AnalyzeCommand = new AsyncCommand(AnalyzeAsync, () => !IsBusy && File.Exists(LogFile));
        OpenFileCommand = new RelayCommand(p => { if (p is LogRow r && r.Entry.LocalPath != null) AppServices.OpenFile(r.Entry.LocalPath); });
        RevealCommand = new RelayCommand(p => { if (p is LogRow r && r.Entry.LocalPath != null) AppServices.OpenFolder(r.Entry.LocalPath); });
        CopyCommand = new RelayCommand(p => { if (p is LogRow r) Copy(r.Raw); });
        CopyStaleCommand = new RelayCommand(CopyStale, () => StalePaths.Count > 0);
        OpenLogCommand = new RelayCommand(() => AppServices.OpenFile(LogFile), () => File.Exists(LogFile));
        ToggleIgnoredCommand = new RelayCommand(() => { _showIgnored = !_showIgnored; Rebuild(); });
        Loc.LanguageChanged += () => { RaiseAll(); Rebuild(); };
    }

    public string NixPath => SettingsService.Current.NixScpPath;

    private NixSite? _site;
    public NixSite? SelectedSite
    {
        get => _site;
        set { if (Set(ref _site, value) && value != null) { SettingsService.Current.LastSite = value.Name; SettingsService.Save(); } }
    }

    private string _remotePath;
    public string RemotePath
    {
        get => _remotePath;
        set { if (Set(ref _remotePath, value)) { SettingsService.Current.ServerLogPath = value; SettingsService.Save(); } }
    }

    private string _logFile;
    public string LogFile { get => _logFile; set { if (Set(ref _logFile, value)) CommandManager.InvalidateRequerySuggested(); } }

    private bool _wholeLog;
    public bool WholeLog { get => _wholeLog; set { if (Set(ref _wholeLog, value) && _report != null && !IsBusy) _ = AnalyzeAsync(); } }

    private bool _busy;
    public bool IsBusy { get => _busy; private set { if (Set(ref _busy, value)) CommandManager.InvalidateRequerySuggested(); } }

    private string? _status;
    public string? Status { get => _status; private set => Set(ref _status, value); }
    private bool _statusError;
    public bool StatusError { get => _statusError; private set { if (Set(ref _statusError, value)) OnPropertyChanged(nameof(StatusLevel)); } }
    public object? StatusLevel => StatusError ? IssueSeverity.Error : null;

    public bool HasReport => _report != null;
    public int AppCount => _report?.AppProblems.Count(e => e.Origin == LogOrigin.App) ?? 0;
    public int StaleCount => _report?.AppProblems.Count(e => e.Origin == LogOrigin.Stale) ?? 0;
    public int ProblemCount => AppCount + StaleCount;
    public int IgnoredCount => _report?.Ignored.Count() ?? 0;
    public bool IsClean => _report != null && ProblemCount == 0;
    public bool NoManifest => _report != null && !_report.HasManifest;
    public List<string> StalePaths => _report?.Entries.Where(e => e.Origin == LogOrigin.Stale && e.File != null)
        .Select(e => e.File!).Distinct().ToList() ?? new List<string>();
    public string SummaryText => _report == null
        ? Loc.T("L.NotRun")
        : Loc.F("L.Summary", _report.StartLine, _report.TotalLines, _report.StartText ?? Loc.T("L.FromStart"));

    public ICommand FetchCommand { get; }
    public ICommand LoadSitesCommand { get; }
    public ICommand BrowseCommand { get; }
    public ICommand AnalyzeCommand { get; }
    public ICommand OpenFileCommand { get; }
    public ICommand RevealCommand { get; }
    public ICommand CopyCommand { get; }
    public ICommand CopyStaleCommand { get; }
    public ICommand OpenLogCommand { get; }
    public ICommand ToggleIgnoredCommand { get; }

    public async Task LoadSitesAsync()
    {
        StatusError = false;
        if (!File.Exists(NixPath)) { Status = Loc.T("P.ExeMissing"); StatusError = true; return; }
        IsBusy = true;
        try
        {
            var sites = await new NixScpClient(NixPath).ListSitesAsync(CancellationToken.None);
            Sites.Clear();
            foreach (var s in sites) Sites.Add(s);
            SelectedSite = Sites.FirstOrDefault(s => s.Name == SettingsService.Current.LastSite) ?? Sites.FirstOrDefault();
            Status = Loc.F("P.SitesLoaded", Sites.Count);
        }
        catch (Exception e) { Status = e.Message; StatusError = true; }
        finally { IsBusy = false; }
    }

    private async Task FetchAsync()
    {
        if (SelectedSite == null) await LoadSitesAsync();
        if (SelectedSite == null) { if (!StatusError) { Status = Loc.T("P.NoSite"); StatusError = true; } return; }
        var local = Path.Combine(SettingsService.Dir, "logs", "latest.log");
        IsBusy = true;
        StatusError = false;
        Status = Loc.F("L.Fetching", RemotePath);
        try
        {
            await new NixScpClient(NixPath).FetchLogAsync(SelectedSite.Name, local, CancellationToken.None, string.IsNullOrWhiteSpace(RemotePath) ? NixScpClient.DefaultLogPath : RemotePath.Trim());
            Status = Loc.F("L.Fetched", RemotePath, DateTime.Now.ToString("HH:mm:ss"));
        }
        catch (Exception e) { Status = e.Message; StatusError = true; return; }
        finally { IsBusy = false; }
        await LoadFileAsync(local);
    }

    private async Task BrowseAsync()
    {
        var d = new OpenFileDialog { Filter = "Log (*.log;*.txt)|*.log;*.txt|*.*|*.*" };
        if (File.Exists(LogFile)) d.InitialDirectory = Path.GetDirectoryName(LogFile);
        if (d.ShowDialog() == true) await LoadFileAsync(d.FileName);
    }

    /// <summary>Opens a log file (browse, drop, fetch) and analyses it.</summary>
    public async Task LoadFileAsync(string path)
    {
        LogFile = path;
        SettingsService.Current.LastServerLog = path;
        SettingsService.Save();
        await AnalyzeAsync();
    }

    /// <summary>Analyses pasted log text (saved next to the fetched log so it can be reopened).</summary>
    public async Task LoadTextAsync(string text)
    {
        var p = Path.Combine(SettingsService.Dir, "logs", "pasted.log");
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        await File.WriteAllTextAsync(p, text);
        await LoadFileAsync(p);
    }

    public async Task AnalyzeAsync()
    {
        if (!File.Exists(LogFile)) { AppServices.Notify(Loc.F("Err.NotFound", LogFile)); return; }
        if (StatusError) { Status = null; StatusError = false; }
        IsBusy = true;
        try
        {
            var file = LogFile;
            var nexo = _nexoFolder();
            var whole = WholeLog;
            _report = await Task.Run(() => LogAnalyzer.AnalyzeFile(file, new LogAnalyzer.Options
            {
                Profile = NexoProfile.Active, NexoDir = Directory.Exists(nexo) ? nexo : null, WholeLog = whole,
            }));
        }
        catch (Exception e) { _report = null; Status = e.Message; StatusError = true; }
        finally { IsBusy = false; }
        Rebuild();
        RaiseAll();
    }

    private void Rebuild()
    {
        if (_report == null) { Rows.ReplaceAll(Array.Empty<object>()); return; }
        var list = new List<object>();
        foreach (var g in _report.Entries.GroupBy(e => e.Origin).OrderBy(g => g.Key))
        {
            bool folded = g.Key == LogOrigin.Other && !_showIgnored;
            list.Add(new LogHeaderRow
            {
                Origin = g.Key, Count = g.Count(), Folded = folded,
                Title = DiagText.Get(Loc.I.Language, "log.origin." + g.Key.ToString().ToLowerInvariant()),
            });
            if (!folded) list.AddRange(g.Select(e => new LogRow { Entry = e }));
        }
        Rows.ReplaceAll(list);
    }

    private void CopyStale()
    {
        var baseRemote = (SettingsService.Current.RemoteBasePath ?? "").TrimEnd('/');
        Copy(string.Join(Environment.NewLine, StalePaths.Select(p => baseRemote + "/" + p)));
        AppServices.Notify(Loc.F("L.Copied", StalePaths.Count));
    }

    private static void Copy(string text)
    {
        try { Clipboard.SetText(text); } catch { }
    }
}
