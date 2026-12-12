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

/// <summary>A path shown in the scan result, with where it really is (for the "open in Explorer" buttons).</summary>
public sealed class PathRef
{
    /// <summary>Folder or file to reveal (the .zip when the path is inside one).</summary>
    public required string Target { get; init; }
    public bool InZip { get; init; }
    /// <summary>Full path for the tooltip ("C:\packs\a.zip › inner/folder" for paths inside a zip).</summary>
    public required string Tip { get; init; }
}

/// <summary>Detected plugin root (or skipped duplicate) shown as a chip in the hero card.</summary>
public sealed class PluginChipVm
{
    public required string Label { get; init; }
    public PathRef? Path { get; init; }
    public bool Skipped { get; init; }
}

/// <summary>One converter feature switch of the options panel (grouped like docs.nexomc.com/configuration).</summary>
public sealed class FeatureVm : ObservableObject
{
    public ConvertFeature Feature { get; }
    public string Icon { get; }
    public string DocUrl { get; }
    public event Action<FeatureVm>? Changed;

    public FeatureVm(ConvertFeature f, string icon, string doc) { Feature = f; Icon = icon; DocUrl = doc; }

    public string Title => Loc.T("F." + Feature);
    public string Description => Loc.T("F." + Feature + ".Sub");
    public string DocTip => Loc.F("F.Docs", DocUrl);
    public bool HasDoc => DocUrl.Length > 0;

    private bool _on = true;
    public bool IsOn { get => _on; set { if (Set(ref _on, value)) Changed?.Invoke(this); } }
    internal void SetSilently(bool on) { _on = on; OnPropertyChanged(nameof(IsOn)); }

    private bool _available = true;
    /// <summary>False when a feature it depends on is off (e.g. music discs need items and sounds).</summary>
    public bool IsAvailable { get => _available; set { if (Set(ref _available, value)) OnPropertyChanged(nameof(Note)); } }

    private bool? _present;
    /// <summary>After a scan: whether the input has this kind of content (null = not scanned / unknown).</summary>
    public bool? Present { get => _present; set { if (Set(ref _present, value)) { OnPropertyChanged(nameof(Note)); OnPropertyChanged(nameof(HasNote)); } } }

    public string? DependsKey { get; set; }
    public string Note => !IsAvailable && DependsKey != null ? Loc.T(DependsKey) : Present == false ? Loc.T("F.NotInSource") : "";
    public bool HasNote => Note.Length > 0;
    internal void RaiseTexts() { RaiseAll(); }
}

public sealed class FeatureGroupVm
{
    public required string TitleKey { get; init; }
    public string Title => Loc.T(TitleKey);
    public List<FeatureVm> Features { get; } = new();
}

public sealed class EntryVm : ObservableObject
{
    public required ScanEntry Entry { get; init; }
    public required SelectionNode Node { get; init; }
    public required CategoryKind Kind { get; init; }
    public PathRef? Path { get; init; }
    public string? PathTip => Path?.Tip;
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

    private FeatureVm? _feature;
    /// <summary>The options-panel switch this category's checkbox mirrors (Items, Glyphs, Recipes, ResourcePack, Settings).</summary>
    public FeatureVm? Feature
    {
        get => _feature;
        set
        {
            if (_feature != null) _feature.PropertyChanged -= OnFeatureChanged;
            _feature = value;
            if (_feature != null) _feature.PropertyChanged += OnFeatureChanged;
        }
    }
    private void OnFeatureChanged(object? s, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(FeatureVm.IsOn)) return;
        OnPropertyChanged(nameof(IsChecked)); OnPropertyChanged(nameof(IsActive));
        Changed?.Invoke();
    }

    private bool _checked = true;
    public bool IsChecked
    {
        get => _feature?.IsOn ?? _checked;
        set
        {
            if (_feature != null) { _feature.IsOn = value; return; }
            if (Set(ref _checked, value)) { Changed?.Invoke(); OnPropertyChanged(nameof(IsActive)); }
        }
    }
    public bool IsActive => !HasFlag || IsChecked;

    private bool _expanded;
    public event Action<CategoryVm>? ExpandedChanged;
    public bool IsExpanded { get => _expanded; set { if (Set(ref _expanded, value)) ExpandedChanged?.Invoke(this); } }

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
    public ObservableCollection<PluginChipVm> Plugins { get; } = new();
    /// <summary>Duplicate roots left out (shown on demand so they don't flood the hero card).</summary>
    public ObservableCollection<PluginChipVm> SkippedPlugins { get; } = new();
    public bool HasSkipped => SkippedPlugins.Count > 0;
    public string SkippedText => Loc.F("Q.SkippedCount", SkippedPlugins.Count);
    private bool _showSkipped;
    public bool ShowSkipped { get => _showSkipped; set => Set(ref _showSkipped, value); }
    public BulkObservableCollection<LogLine> Log { get; } = new();

    // ------------------------------------------------------------------ content features (options panel)
    private const string Docs = "https://docs.nexomc.com/configuration/";
    public List<FeatureGroupVm> FeatureGroups { get; }
    private readonly Dictionary<ConvertFeature, FeatureVm> _features = new();
    public FeatureVm FeatureOf(ConvertFeature f) => _features[f];

    private List<FeatureGroupVm> BuildFeatures()
    {
        FeatureVm F(ConvertFeature f, string icon, string? doc, string? depends = null)
        {
            var vm = new FeatureVm(f, icon, doc == null ? "" : Docs + doc) { DependsKey = depends };
            vm.Changed += OnFeatureChanged;
            _features[f] = vm;
            return vm;
        }
        var groups = new List<FeatureGroupVm>
        {
            new() { TitleKey = "FG.Core", Features = { F(ConvertFeature.Settings, "", "plugin-settings"), F(ConvertFeature.ResourcePack, "", "resourcepack") } },
            new() { TitleKey = "FG.Items", Features = { F(ConvertFeature.Items, "", "items"), F(ConvertFeature.Recipes, "", null, "F.NeedsItems") } },
            new() { TitleKey = "FG.Armor", Features =
            {
                F(ConvertFeature.PlayerArmor, "", "custom-armors", "F.NeedsItems"),
                F(ConvertFeature.MobArmor, "", "custom-mob-armor-1.21.2+", "F.NeedsItems"),
                F(ConvertFeature.Elytras, "", "custom-elytras-1.21.2+", "F.NeedsItems"),
            } },
            new() { TitleKey = "FG.Glyphs", Features = { F(ConvertFeature.Glyphs, "", "glyphs") } },
            new() { TitleKey = "FG.Sounds", Features =
            {
                F(ConvertFeature.Sounds, "", "sounds"),
                F(ConvertFeature.Paintings, "", "custom-paintings", "F.NeedsItems"),
                F(ConvertFeature.MusicDiscs, "", "custom-music-discs", "F.NeedsItemsSounds"),
            } },
            new() { TitleKey = "FG.Dialogs", Features = { F(ConvertFeature.Dialogs, "", "dialogs") } },
        };
        var off = SettingsService.Current.Defaults.DisabledFeatures;
        foreach (var f in _features.Values) f.SetSilently(!off.Contains(f.Feature.ToString()));
        UpdateAvailability();
        return groups;
    }

    private bool _featureSuspend;
    private void OnFeatureChanged(FeatureVm f)
    {
        UpdateAvailability();
        if (_featureSuspend) return;
        SaveFeatures();
        OnPropertyChanged(nameof(AllFeaturesOn));
        OnPropertyChanged(nameof(AllFeaturesLabel));
        OnPropertyChanged(nameof(FeaturesSummary));
    }

    private void SaveFeatures()
    {
        SettingsService.Current.Defaults.DisabledFeatures = _features.Values.Where(x => !x.IsOn).Select(x => x.Feature.ToString()).ToList();
        SettingsService.Save();
    }

    private void UpdateAvailability()
    {
        bool items = _features.TryGetValue(ConvertFeature.Items, out var it) && it.IsOn;
        bool sounds = _features.TryGetValue(ConvertFeature.Sounds, out var so) && so.IsOn;
        foreach (var f in _features.Values)
            f.IsAvailable = f.Feature switch
            {
                ConvertFeature.Recipes or ConvertFeature.PlayerArmor or ConvertFeature.MobArmor or ConvertFeature.Elytras or ConvertFeature.Paintings => items,
                ConvertFeature.MusicDiscs => items && sounds,
                _ => true,
            };
    }

    public bool AllFeaturesOn => _features.Values.All(f => f.IsOn);
    public string FeaturesSummary => Loc.F("F.Summary", _features.Values.Count(f => f.IsOn), _features.Count);
    public string AllFeaturesLabel => Loc.T(AllFeaturesOn ? "F.SelectNone" : "F.SelectAll");

    private void SetAllFeatures(bool on)
    {
        _featureSuspend = true;
        foreach (var f in _features.Values) f.IsOn = on;
        _featureSuspend = false;
        UpdateAvailability();
        SaveFeatures();
        OnPropertyChanged(nameof(AllFeaturesOn)); OnPropertyChanged(nameof(AllFeaturesLabel)); OnPropertyChanged(nameof(FeaturesSummary));
        SelectionChanged();
    }

    // ------------------------------------------------------------------ scan section state (remembered)
    public bool ScanCollapsed
    {
        get => SettingsService.Current.ScanCollapsed;
        set
        {
            if (SettingsService.Current.ScanCollapsed == value) return;
            SettingsService.Current.ScanCollapsed = value; SettingsService.Save();
            OnPropertyChanged(); OnPropertyChanged(nameof(ScanExpanded)); OnPropertyChanged(nameof(ShowCategories));
        }
    }
    public bool ScanExpanded { get => !ScanCollapsed; set => ScanCollapsed = !value; }
    public bool ShowCategories => HasCategories && !ScanCollapsed;
    public string ScanSummary => Loc.F("Q.ScanSummary", Categories.Count, Categories.Sum(c => c.Entries.Count));

    private void OnGroupExpanded(CategoryVm c)
    {
        if (_suspendExpand) return;
        var list = SettingsService.Current.ExpandedGroups;
        list.Remove(c.Kind.ToString());
        if (c.IsExpanded) list.Add(c.Kind.ToString());
        SettingsService.Save();
    }
    private bool _suspendExpand;
    private void SetAllExpanded(bool expanded)
    {
        _suspendExpand = true;
        foreach (var c in Categories) c.IsExpanded = expanded;
        _suspendExpand = false;
        SettingsService.Current.ExpandedGroups = expanded ? Enum.GetNames<CategoryKind>().ToList() : new List<string>();
        SettingsService.Save();
    }

    public QuickConvertViewModel(MainViewModel main)
    {
        _main = main;
        var s = SettingsService.Current;
        _output = s.LastOutputDir ?? "";
        FeatureGroups = BuildFeatures();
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
        CancelScanCommand = new RelayCommand(CancelScan, () => IsScanning);
        OpenPathCommand = new RelayCommand(p => { if (p is PathRef r) AppServices.OpenFolder(r.Target); });
        OpenSourceCommand = new RelayCommand(() => AppServices.OpenFolder(InputPath), () => HasInput);
        ExpandAllCommand = new RelayCommand(() => SetAllExpanded(true), () => HasCategories);
        CollapseAllCommand = new RelayCommand(() => SetAllExpanded(false), () => HasCategories);
        ToggleAllFeaturesCommand = new RelayCommand(() => SetAllFeatures(!AllFeaturesOn), () => !IsRunning);
        OpenDocsCommand = new RelayCommand(p =>
        {
            if (p is FeatureVm { HasDoc: true } f)
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(f.DocUrl) { UseShellExecute = true }); }
                catch (Exception e) { AppServices.ReportError(e); }
        });
        Loc.LanguageChanged += () =>
        {
            foreach (var c in Categories) { c.RaiseAll(); foreach (var e in c.Entries) e.RaiseAll(); }
            foreach (var f in _features.Values) f.RaiseAll();
            RaiseAll();
        };
    }

    public ICommand CancelScanCommand { get; }
    public ICommand OpenPathCommand { get; }
    public ICommand OpenSourceCommand { get; }
    public ICommand ExpandAllCommand { get; }
    public ICommand CollapseAllCommand { get; }
    public ICommand ToggleAllFeaturesCommand { get; }
    public ICommand OpenDocsCommand { get; }

    private bool _userCancelledScan;
    /// <summary>Stops the running open/scan (zip extraction, root search, category scan).</summary>
    public void CancelScan()
    {
        if (!IsScanning) return;
        _userCancelledScan = true;
        Status = Loc.T("Q.Cancelling");
        _cts?.Cancel();
    }

    /// <summary>Real location of a path seen in the (possibly extracted) input.</summary>
    private PathRef? MakeRef(string path)
    {
        if (_session == null || string.IsNullOrEmpty(path)) return null;
        var (real, inZip, inner) = _session.ResolveReal(path);
        return new PathRef { Target = real, InZip = inZip, Tip = inZip ? real + (inner.Length > 0 ? " › " + inner : "") : real };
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
        ? (IsScanning ? Loc.T("Q.Scanning") : HasInput ? Loc.T("Q.NotScanned") : Loc.T("Q.NoInput"))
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
        _userCancelledScan = false;
        IsScanning = true;
        Status = Loc.T("Q.Opening");
        ClearScan();
        var old = _session; _session = null;
        var input = InputPath;
        InputSession? session = null;
        try
        {
            // the old session is disposed even when this scan is cancelled before it starts
            await Task.Run(() => old?.Dispose());
            cts.Token.ThrowIfCancellationRequested();
            session = await Task.Run(() => InputSession.Open(input, AppServices.CreateConverters(), ct: cts.Token), cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            _session = session;
            foreach (var r in session.Roots) Plugins.Add(new PluginChipVm { Label = PluginLabel(r), Path = MakeRef(r.Path) });
            foreach (var s in session.SkippedRoots)
                SkippedPlugins.Add(new PluginChipVm { Label = Loc.F("Q.SkippedRoot", s.Root.Name, s.KeptInstead.Name), Path = MakeRef(s.Root.Path), Skipped = true });
            OnPropertyChanged(nameof(SkippedText)); OnPropertyChanged(nameof(HasSkipped));
            if (session.Roots.Count == 0)
            {
                Status = session.Unsupported.Count > 0
                    ? Loc.F("Q.NoPluginsFound", string.Join(", ", session.Unsupported))
                    : Loc.T("Q.NoPlugins");
                return;
            }

            Status = Loc.T("Q.Scanning");
            var scan = await Task.Run(() => Scanner.Scan(session.Roots, cts.Token), cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            ApplyScan(scan);
            Status = null;
        }
        catch (OperationCanceledException)
        {
            // cancelled by the user (or replaced by a newer scan): leave a clean, empty page
            if (_cts == cts)
            {
                if (session != null && _session == session) _session = null;
                session?.Dispose();
                ClearScan();
                Status = null;
                if (_userCancelledScan) AppServices.Notify(Loc.T("Q.ScanCancelled"));
            }
            else session?.Dispose();
        }
        catch (Exception e) { Status = Loc.F("Q.ScanFailed", e.Message); }
        finally
        {
            if (_cts == cts) { IsScanning = false; _userCancelledScan = false; }
            NotifyHero();
        }
    }

    private void ClearScan()
    {
        Plugins.Clear();
        SkippedPlugins.Clear();
        OnPropertyChanged(nameof(SkippedText)); OnPropertyChanged(nameof(HasSkipped));
        Categories.Clear();
        _nodes.Clear();
        _scan = null;
        foreach (var f in _features.Values) f.Present = null;
        NotifyHero();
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
        var expanded = SettingsService.Current.ExpandedGroups;
        foreach (var c in scan.Categories)
        {
            var vm = new CategoryVm(c.Kind);
            vm.Feature = c.Kind switch
            {
                CategoryKind.Items => _features[ConvertFeature.Items],
                CategoryKind.Glyphs => _features[ConvertFeature.Glyphs],
                CategoryKind.Recipes => _features[ConvertFeature.Recipes],
                CategoryKind.ResourcePack => _features[ConvertFeature.ResourcePack],
                CategoryKind.Settings => _features[ConvertFeature.Settings],
                _ => null,
            };
            foreach (var e in c.Entries)
            {
                var key = e.Root.Path + "|" + e.RelPath;
                if (!_nodes.TryGetValue(key, out var node))
                {
                    node = new SelectionNode { Root = e.Root, RelPath = e.RelPath };
                    node.Changed += SelectionChanged;
                    _nodes[key] = node;
                }
                // the resource-pack "models → items" marker is not a real path: open the pack root instead
                var path = e.RelPath == ResourcePackConverter.ItemsMarker ? e.Root.Path : Path.Combine(e.Root.Path, e.RelPath.Replace('/', Path.DirectorySeparatorChar));
                var evm = new EntryVm { Entry = e, Node = node, Kind = c.Kind, Path = MakeRef(path) };
                evm.Hook();
                vm.Entries.Add(evm);
            }
            vm.IsExpanded = expanded.Contains(c.Kind.ToString());
            vm.Changed += SelectionChanged;
            vm.ExpandedChanged += OnGroupExpanded;
            Categories.Add(vm);
        }
        foreach (var f in _features.Values) f.Present = scan.Present.Contains(f.Feature);
        OnPropertyChanged(nameof(ScanSummary));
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
        OnPropertyChanged(nameof(ShowCategories));
        OnPropertyChanged(nameof(ScanSummary));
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
        SetAllFeatures(true);   // factory default: every content feature on
    }

    // ------------------------------------------------------------------ convert
    public ConvertOptions BuildOptions()
    {
        var o = new ConvertOptions
        {
            FixKnownBugs = FixKnownBugs,
            SanitizePack = SanitizePack,
            ZipOutput = ZipOutput,
            Conflict = Conflict,
            // only the fixups the target Nexo version's profile lists
            Profile = NexoProfile.Active,
        };
        // the scan categories' checkboxes are the same switches as the options panel
        foreach (var f in _features.Values) o[f.Feature] = f.IsOn;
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
