using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using NexoConverter.App.Controls;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using NexoConverter.Core;

namespace NexoConverter.App.ViewModels;

/// <summary>Shared selection state of one (root, relative path); categories referencing the same file share it.</summary>
public sealed class SelectionNode : ObservableObject
{
    public required PluginRoot Root { get; init; }
    public required string RelPath { get; init; }
    private bool _checked = true;
    public bool IsChecked { get => _checked; set { if (Set(ref _checked, value)) Changed?.Invoke(); } }
    public event Action? Changed;
}

public sealed class EntryVm : ObservableObject
{
    public required ScanEntry Entry { get; init; }
    public required SelectionNode Node { get; init; }
    public required CategoryKind Kind { get; init; }
    public EntryVm() { }
    public void Hook() => Node.PropertyChanged += (_, _) => OnPropertyChanged(nameof(IsChecked));
    public bool IsChecked { get => Node.IsChecked; set => Node.IsChecked = value; }
    public string Label => Entry.Label;
    public string CountText => CategoryVm.FormatCount(Kind, Entry.Count, Entry.CountIsFiles) + (Entry.CountIsFiles ? " · " + AppServices.FormatBytes(Entry.Bytes) : "");
    public bool HasError => Entry.Error != null;
    public string? ErrorTip => Entry.Error == null ? null : Loc.F("Q.BrokenTip", Entry.Error);
}

public sealed class CategoryVm : ObservableObject, ISegment
{
    public CategoryKind Kind { get; }
    public ObservableCollection<EntryVm> Entries { get; } = new();
    public Brush Color { get; }
    public string Icon { get; }
    /// <summary>Has its own ConvertOptions flag (otherwise informational, part of Items).</summary>
    public bool HasFlag => Kind is not (CategoryKind.Armor or CategoryKind.Furniture);
    public event Action? Changed;

    public CategoryVm(CategoryKind kind)
    {
        Kind = kind;
        (Icon, var c) = kind switch
        {
            CategoryKind.Items => ("", "#F59E0B"),
            CategoryKind.Glyphs => ("", "#8B5CF6"),
            CategoryKind.Recipes => ("", "#06B6D4"),
            CategoryKind.ResourcePack => ("", "#EC4899"),
            CategoryKind.Settings => ("", "#3B82F6"),
            CategoryKind.Armor => ("", "#10B981"),
            _ => ("", "#F97316"),
        };
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c));
        b.Freeze();
        Color = b;
    }

    private bool _checked = true;
    public bool IsChecked { get => _checked; set { if (Set(ref _checked, value)) { Changed?.Invoke(); OnPropertyChanged(nameof(IsActive)); } } }
    public bool IsActive => !HasFlag || IsChecked;

    private bool _expanded;
    public bool IsExpanded { get => _expanded; set => Set(ref _expanded, value); }

    public string Title => Loc.T("Cat." + Kind);
    public int Count => Entries.Sum(e => e.Entry.Count);
    public int SelectedCount => Entries.Where(e => e.IsChecked).Sum(e => e.Entry.Count);
    public int Files => Entries.Sum(e => e.Entry.Files);
    public long Bytes => Entries.Sum(e => e.Entry.Bytes);
    public int Broken => Entries.Count(e => e.HasError);
    public double Weight => Math.Max(1, Files);
    public string CountText
    {
        get
        {
            bool files = Kind == CategoryKind.ResourcePack;
            int n = Entries.Where(e => e.IsChecked).Sum(e => e.Entry.Count);
            var s = FormatCount(Kind, n, files);
            if (files) s = AppServices.FormatBytes(Entries.Where(e => e.IsChecked).Sum(e => e.Entry.Bytes)) + " · " + s;
            return s;
        }
    }
    public string SubText => (HasFlag ? "" : Loc.T("Q.PartOfItems") + " · ") + Loc.F("Q.CountFiles", Entries.Count);
    public string BrokenText => Loc.F("Q.Broken", Broken);

    public static string FormatCount(CategoryKind k, int n, bool files) =>
        files ? Loc.F("Q.CountFiles", n) : k == CategoryKind.Items || k == CategoryKind.Furniture ? Loc.F("Q.CountItems", n) : Loc.F("Q.CountEntries", n);

    public void Refresh()
    {
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(SelectedCount));
    }
}

public sealed class ResultVm
{
    public HistoryEntry? Entry { get; init; }
    public string Title => Loc.T(Status switch { "ok" => "Q.ResultTitle", "cancelled" => "Q.ResultCancelled", _ => "Q.ResultFailed" });
    public string Line => Entry == null ? "" : Status == "failed" ? Entry.FailureMessage ?? ""
        : Loc.F("Q.ResultLine", Entry.FilesWritten, Entry.FilesSkipped, Entry.Warnings, Entry.Errors, QuickConvertViewModel.FormatDuration(Entry.DurationSeconds));
    public string OutputNexo { get; init; } = "";
    public string? ZipPath { get; init; }
    public string Status { get; init; } = "ok";
    public bool Ok => Status == "ok";
    public string? Failure { get; init; }
}

public sealed class QuickConvertViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private InputSession? _session;
    private CancellationTokenSource? _cts;
    private readonly Dictionary<string, SelectionNode> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private ScanResult? _scan;

    public ObservableCollection<CategoryVm> Categories { get; } = new();
    public ObservableCollection<string> Plugins { get; } = new();
    public BulkObservableCollection<LogLine> Log { get; } = new();

    public QuickConvertViewModel(MainViewModel main)
    {
        _main = main;
        var s = SettingsService.Current;
        _output = s.LastOutputDir ?? "";
        LoadDefaults();

        PickFolderCommand = new AsyncCommand(PickFolder, () => !IsBusy);
        PickZipCommand = new AsyncCommand(PickZip, () => !IsBusy);
        PickOutputCommand = new RelayCommand(PickOutput, () => !IsRunning);
        RescanCommand = new AsyncCommand(Rescan, () => !IsBusy && !string.IsNullOrEmpty(InputPath));
        ConvertCommand = new AsyncCommand(ConvertOrCancel, () => IsRunning || (!IsScanning && _session != null && _session.Roots.Count > 0));
        DefaultsCommand = new RelayCommand(RestoreDefaults, () => !IsRunning);
        ToggleLogCommand = new RelayCommand(() => IsLogOpen = !IsLogOpen);
        ClearLogCommand = new RelayCommand(() => { Log.ReplaceAll(Array.Empty<LogLine>()); OnPropertyChanged(nameof(HasLog)); });
        CopyLogCommand = new RelayCommand(() => { try { Clipboard.SetText(string.Join(Environment.NewLine, Log.Select(l => $"{l.Time} [{l.Level}] {l.Text}"))); } catch { } });
        OpenOutputCommand = new RelayCommand(() => AppServices.OpenFolder(Result?.OutputNexo ?? Path.Combine(OutputDir, "Nexo")));
        GoCheckCommand = new RelayCommand(() => _main.OpenCheck(Result?.OutputNexo));
        GoPushCommand = new RelayCommand(() => _main.Navigate("push"));
        DismissResultCommand = new RelayCommand(() => Result = null);
        Loc.LanguageChanged += () =>
        {
            foreach (var c in Categories) { c.RaiseAll(); foreach (var e in c.Entries) e.RaiseAll(); }
            RaiseAll();
        };
    }

    // ------------------------------------------------------------------ state
    private string _input = "";
    public string InputPath { get => _input; private set { if (Set(ref _input, value)) OnPropertyChanged(nameof(HasInput)); } }
    public bool HasInput => !string.IsNullOrEmpty(InputPath);

    private string _output;
    public string OutputDir
    {
        get => _output;
        set { if (Set(ref _output, value)) { SettingsService.Current.LastOutputDir = value; SettingsService.Save(); } }
    }

    private bool _scanning;
    public bool IsScanning { get => _scanning; private set { if (Set(ref _scanning, value)) { OnPropertyChanged(nameof(IsBusy)); OnPropertyChanged(nameof(ShowSegments)); CommandManager.InvalidateRequerySuggested(); } } }
    private bool _running;
    public bool IsRunning { get => _running; private set { if (Set(ref _running, value)) { OnPropertyChanged(nameof(IsBusy)); OnPropertyChanged(nameof(ShowSegments)); OnPropertyChanged(nameof(ConvertLabel)); CommandManager.InvalidateRequerySuggested(); } } }
    public bool IsBusy => IsScanning || IsRunning;
    public bool ShowSegments => !IsRunning;

    private string? _status;
    /// <summary>Transient status line (opening, scanning, errors).</summary>
    public string? Status { get => _status; private set => Set(ref _status, value); }

    public bool HasCategories => Categories.Count > 0;
    public bool ShowDropZone => !HasCategories && !IsScanning;
    public string ConvertLabel => IsRunning ? Loc.T("Q.Cancel") : Loc.T("Q.Convert");

    public int SelectedCount => Categories.Where(c => c.HasFlag && c.IsChecked).Sum(c => c.SelectedCount);
    public string SelectedText => SelectedCount.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
    public string FoundText => _scan == null
        ? (HasInput ? Loc.T("Q.Scanning") : Loc.T("Q.NoInput"))
        : Loc.F("Q.Found", _scan.ItemCount, _scan.TotalFiles, AppServices.FormatBytes(_scan.TotalBytes));

    public bool? AllSelected
    {
        get
        {
            var all = Categories.Where(c => c.HasFlag).SelectMany(c => c.Entries.Select(e => e.IsChecked).Prepend(c.IsChecked)).ToList();
            if (all.Count == 0) return false;
            if (all.All(x => x)) return true;
            if (all.All(x => !x)) return false;
            return null;
        }
        set
        {
            bool v = value != false && AllSelected != true;
            if (value == true) v = true;
            _suspend = true;
            foreach (var c in Categories) { if (c.HasFlag) c.IsChecked = v; }
            foreach (var n in _nodes.Values) n.IsChecked = v;
            _suspend = false;
            SelectionChanged();
        }
    }

    // progress
    private double _progress;
    public double Progress { get => _progress; private set { if (Set(ref _progress, value)) OnPropertyChanged(nameof(ProgressText)); } }
    public string ProgressText => $"{Progress * 100:0}%";
    private string _stage = "";
    public string Stage { get => _stage; private set => Set(ref _stage, value); }

    // options
    private bool _fix, _sanitize, _zip; private ConflictMode _conflict;
    public bool FixKnownBugs { get => _fix; set => Set(ref _fix, value); }
    public bool SanitizePack { get => _sanitize; set => Set(ref _sanitize, value); }
    public bool ZipOutput { get => _zip; set => Set(ref _zip, value); }
    public ConflictMode Conflict { get => _conflict; set => Set(ref _conflict, value); }
    private bool _optionsOpen;
    public bool OptionsOpen { get => _optionsOpen; set => Set(ref _optionsOpen, value); }

    // log
    private bool _logOpen;
    public bool IsLogOpen { get => _logOpen; set => Set(ref _logOpen, value); }
    public bool HasLog => Log.Count > 0;
    private int _warns, _errors;
    public int LogWarnings { get => _warns; private set => Set(ref _warns, value); }
    public int LogErrors { get => _errors; private set => Set(ref _errors, value); }

    private ResultVm? _result;
    public ResultVm? Result { get => _result; private set { if (Set(ref _result, value)) OnPropertyChanged(nameof(HasResult)); } }
    public bool HasResult => Result != null;

    // ------------------------------------------------------------------ commands
    public ICommand PickFolderCommand { get; }
    public ICommand PickZipCommand { get; }
    public ICommand PickOutputCommand { get; }
    public ICommand RescanCommand { get; }
    public ICommand ConvertCommand { get; }
    public ICommand DefaultsCommand { get; }
    public ICommand ToggleLogCommand { get; }
    public ICommand ClearLogCommand { get; }
    public ICommand CopyLogCommand { get; }
    public ICommand OpenOutputCommand { get; }
    public ICommand GoCheckCommand { get; }
    public ICommand GoPushCommand { get; }
    public ICommand DismissResultCommand { get; }

    private Task PickFolder()
    {
        var d = new OpenFolderDialog { Title = Loc.T("Q.PickFolder") };
        if (Directory.Exists(SettingsService.Current.LastInput)) d.InitialDirectory = SettingsService.Current.LastInput;
        return d.ShowDialog() == true ? OpenInputAsync(d.FolderName) : Task.CompletedTask;
    }

    private Task PickZip()
    {
        var d = new OpenFileDialog { Filter = "Zip (*.zip)|*.zip", Title = Loc.T("Q.PickZip") };
        return d.ShowDialog() == true ? OpenInputAsync(d.FileName) : Task.CompletedTask;
    }

    private void PickOutput()
    {
        var d = new OpenFolderDialog { Title = Loc.T("Q.Output") };
        if (Directory.Exists(OutputDir)) d.InitialDirectory = OutputDir;
        if (d.ShowDialog() == true) OutputDir = d.FolderName;
    }

    private Task Rescan() => OpenInputAsync(InputPath);

    // ------------------------------------------------------------------ open + scan
    public async Task OpenInputAsync(string path)
    {
        if (IsRunning) return;
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        InputPath = Path.GetFullPath(path);
        SettingsService.Current.LastInput = File.Exists(InputPath) ? Path.GetDirectoryName(InputPath) : InputPath;
        SettingsService.Save();
        Result = null;
        IsScanning = true;
        Status = Loc.T("Q.Opening");
        Plugins.Clear();
        Categories.Clear();
        _nodes.Clear();
        _scan = null;
        NotifyHero();
        var old = _session; _session = null;
        try
        {
            var session = await Task.Run(() =>
            {
                old?.Dispose();
                return InputSession.Open(InputPath, AppServices.CreateConverters());
            }, cts.Token);
            if (cts.IsCancellationRequested) { session.Dispose(); return; }
            _session = session;
            foreach (var r in session.Roots) Plugins.Add(PluginLabel(r));
            foreach (var s in session.SkippedRoots) Plugins.Add(Loc.F("Q.SkippedRoot", s.Root.Name, s.KeptInstead.Name));
            if (session.Roots.Count == 0)
            {
                Status = session.Unsupported.Count > 0
                    ? Loc.F("Q.NoPluginsFound", string.Join(", ", session.Unsupported))
                    : Loc.T("Q.NoPlugins");
                return;
            }

            Status = Loc.T("Q.Scanning");
            var scan = await Task.Run(() => Scanner.Scan(session.Roots, cts.Token), cts.Token);
            if (cts.IsCancellationRequested) return;
            ApplyScan(scan);
            Status = null;
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Status = Loc.F("Q.ScanFailed", e.Message); }
        finally
        {
            if (_cts == cts) IsScanning = false;
            NotifyHero();
        }
    }

    private string PluginLabel(PluginRoot r)
    {
        var name = Path.GetFileName(r.Path.TrimEnd('\\', '/'));
        if (_session != null && string.Equals(Path.GetFullPath(r.Path).TrimEnd('\\'), Path.GetFullPath(_session.SourceDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            name = Path.GetFileNameWithoutExtension(InputPath);
        if (r.Name.Equals("ItemsAdder", StringComparison.OrdinalIgnoreCase))
        {
            var ns = FileUtil.List(Path.Combine(r.Path, "contents")).Where(Directory.Exists).Count();
            return $"{r.Name} · contents ({ns})";
        }
        return name.Equals(r.Name, StringComparison.OrdinalIgnoreCase) ? r.Name : $"{r.Name} · {name}";
    }

    private void ApplyScan(ScanResult scan)
    {
        _scan = scan;
        Categories.Clear();
        _nodes.Clear();
        foreach (var c in scan.Categories)
        {
            var vm = new CategoryVm(c.Kind);
            foreach (var e in c.Entries)
            {
                var key = e.Root.Path + "|" + e.RelPath;
                if (!_nodes.TryGetValue(key, out var node))
                {
                    node = new SelectionNode { Root = e.Root, RelPath = e.RelPath };
                    node.Changed += SelectionChanged;
                    _nodes[key] = node;
                }
                var evm = new EntryVm { Entry = e, Node = node, Kind = c.Kind };
                evm.Hook();
                vm.Entries.Add(evm);
            }
            vm.Changed += SelectionChanged;
            Categories.Add(vm);
        }
        SelectionChanged();
    }

    private bool _suspend;
    private void SelectionChanged()
    {
        if (_suspend) return;
        foreach (var c in Categories) c.Refresh();
        NotifyHero();
    }

    private void NotifyHero()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedText));
        OnPropertyChanged(nameof(FoundText));
        OnPropertyChanged(nameof(AllSelected));
        OnPropertyChanged(nameof(HasCategories));
        OnPropertyChanged(nameof(ShowDropZone));
        CommandManager.InvalidateRequerySuggested();
    }

    private void LoadDefaults()
    {
        var d = SettingsService.Current.Defaults;
        FixKnownBugs = d.FixKnownBugs; SanitizePack = d.SanitizePack; ZipOutput = d.ZipOutput; Conflict = d.Conflict;
    }

    private void RestoreDefaults()
    {
        _suspend = true;
        foreach (var c in Categories) c.IsChecked = true;
        foreach (var n in _nodes.Values) n.IsChecked = true;
        _suspend = false;
        LoadDefaults();
        SelectionChanged();
    }

    // ------------------------------------------------------------------ convert
    public ConvertOptions BuildOptions()
    {
        bool Flag(CategoryKind k) => Categories.FirstOrDefault(c => c.Kind == k)?.IsChecked ?? true;
        var o = new ConvertOptions
        {
            ConvertItems = Flag(CategoryKind.Items),
            ConvertGlyphs = Flag(CategoryKind.Glyphs),
            ConvertRecipes = Flag(CategoryKind.Recipes),
            ConvertResourcePack = Flag(CategoryKind.ResourcePack),
            ConvertSettings = Flag(CategoryKind.Settings),
            FixKnownBugs = FixKnownBugs,
            SanitizePack = SanitizePack,
            ZipOutput = ZipOutput,
            Conflict = Conflict,
        };
        // only exclude unchecked sub-entries of categories that are themselves enabled
        foreach (var c in Categories.Where(c => c.IsActive))
            foreach (var e in c.Entries.Where(e => !e.IsChecked))
            {
                var root = Path.GetFullPath(e.Node.Root.Path);
                if (!o.Excluded.TryGetValue(root, out var set)) o.Excluded[root] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                set.Add(e.Node.RelPath);
            }
        return o;
    }

    private async Task ConvertOrCancel()
    {
        if (IsRunning) { _cts?.Cancel(); return; }
        await RunConversionAsync();
    }

    public async Task<RunResult?> RunConversionAsync()
    {
        if (_session == null || _session.Roots.Count == 0) return null;
        if (string.IsNullOrWhiteSpace(OutputDir)) { PickOutput(); if (string.IsNullOrWhiteSpace(OutputDir)) { AppServices.Notify(Loc.T("Q.NeedOutput")); return null; } }

        var opts = BuildOptions();
        var cts = _cts = new CancellationTokenSource();
        var session = _session;
        var output = OutputDir;
        Result = null;
        IsRunning = true;
        Progress = 0; Stage = "";
        LogWarnings = 0; LogErrors = 0;
        Log.ReplaceAll(Array.Empty<LogLine>());
        IsLogOpen = true;
        var history = new HistoryEntry
        {
            Input = InputPath, OutputDir = output, OutputNexo = Path.Combine(output, "Nexo"),
            Plugins = session.Roots.Select(r => r.Name).ToList(),
        };
        var started = DateTime.Now;
        var uiLog = new UiLog(Log, (f, s) => { Progress = Math.Clamp(f, 0, 1); Stage = s; });
        var counter = new CountingWrapper(uiLog);
        RunResult? result = null;
        try
        {
            result = await Task.Run(() => ConversionRunner.Run(session, session.Roots, output, opts, counter, cts.Token), cts.Token);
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
        Result = new ResultVm
        {
            Status = history.Status,
            Entry = history,
            OutputNexo = history.OutputNexo,
            ZipPath = history.ZipPath,
        };
        return result;
    }

    public static string FormatDuration(double s) => s < 60 ? $"{s:0.0}s" : $"{(int)(s / 60)}m {s % 60:00}s";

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
