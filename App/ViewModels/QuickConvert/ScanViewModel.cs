using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using Microsoft.Win32;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using NexoConverter.Core;

namespace NexoConverter.App.ViewModels;

/// <summary>Input selection (pick / drop / rescan), scanning, and the detected plugin roots and category list.</summary>
public sealed class ScanViewModel : ObservableObject
{
    private readonly OptionsViewModel _options;
    private readonly Func<bool> _isRunning;
    private InputSession? _session;
    private CancellationTokenSource? _cts;
    private readonly Dictionary<string, SelectionNode> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private ScanResult? _scan;

    /// <summary>Raised when a new input is being opened (the page clears the previous result card).</summary>
    public event Action? Opening;

    public ScanViewModel(OptionsViewModel options, Func<bool> isRunning)
    {
        _options = options;
        _isRunning = isRunning;
        options.FeaturesBulkChanged += SelectionChanged;

        PickFolderCommand = new AsyncCommand(PickFolder, () => !IsBusy);
        PickZipCommand = new AsyncCommand(PickZip, () => !IsBusy);
        RescanCommand = new AsyncCommand(Rescan, () => !IsBusy && !string.IsNullOrEmpty(InputPath));
        CancelScanCommand = new RelayCommand(CancelScan, () => IsScanning);
        OpenPathCommand = new RelayCommand(p => { if (p is PathRef r) AppServices.OpenFolder(r.Target); });
        OpenSourceCommand = new RelayCommand(() => AppServices.OpenFolder(InputPath), () => HasInput);
        ExpandAllCommand = new RelayCommand(() => SetAllExpanded(true), () => HasCategories);
        CollapseAllCommand = new RelayCommand(() => SetAllExpanded(false), () => HasCategories);
        Loc.LanguageChanged += () =>
        {
            foreach (var c in Categories) { c.RaiseAll(); foreach (var e in c.Entries) e.RaiseAll(); }
            RaiseAll();
        };
    }

    public ICommand PickFolderCommand { get; }
    public ICommand PickZipCommand { get; }
    public ICommand RescanCommand { get; }
    public ICommand CancelScanCommand { get; }
    public ICommand OpenPathCommand { get; }
    public ICommand OpenSourceCommand { get; }
    public ICommand ExpandAllCommand { get; }
    public ICommand CollapseAllCommand { get; }

    public ObservableCollection<CategoryVm> Categories { get; } = new();
    public ObservableCollection<PluginChipVm> Plugins { get; } = new();
    /// <summary>Duplicate roots left out (shown on demand so they don't flood the hero card).</summary>
    public ObservableCollection<PluginChipVm> SkippedPlugins { get; } = new();
    public bool HasSkipped => SkippedPlugins.Count > 0;
    public string SkippedText => Loc.F("Q.SkippedCount", SkippedPlugins.Count);
    private bool _showSkipped;
    public bool ShowSkipped { get => _showSkipped; set => Set(ref _showSkipped, value); }

    /// <summary>The opened input; null until a scan finished with roots.</summary>
    public InputSession? Session => _session;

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

    private bool _scanning;
    public bool IsScanning { get => _scanning; private set { if (Set(ref _scanning, value)) { OnPropertyChanged(nameof(IsBusy)); CommandManager.InvalidateRequerySuggested(); } } }
    public bool IsBusy => IsScanning || _isRunning();

    private string? _status;
    /// <summary>Transient status line (opening, scanning, errors).</summary>
    public string? Status { get => _status; private set => Set(ref _status, value); }

    public bool HasCategories => Categories.Count > 0;
    public bool ShowDropZone => !HasCategories && !IsScanning;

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
            SetAllChecked(v);
        }
    }

    private void SetAllChecked(bool v)
    {
        _suspend = true;
        foreach (var c in Categories) { if (c.HasFlag) c.IsChecked = v; }
        foreach (var n in _nodes.Values) n.IsChecked = v;
        _suspend = false;
        SelectionChanged();
    }

    /// <summary>Ticks every category and entry (the selection part of "restore defaults").</summary>
    public void CheckAllSilently()
    {
        _suspend = true;
        foreach (var c in Categories) c.IsChecked = true;
        foreach (var n in _nodes.Values) n.IsChecked = true;
        _suspend = false;
    }

    // ------------------------------------------------------------------ pickers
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

    private Task Rescan() => OpenInputAsync(InputPath);

    // ------------------------------------------------------------------ open + scan
    public async Task OpenInputAsync(string path)
    {
        if (_isRunning()) return;
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        InputPath = Path.GetFullPath(path);
        SettingsService.Current.LastInput = File.Exists(InputPath) ? Path.GetDirectoryName(InputPath) : InputPath;
        SettingsService.Save();
        Opening?.Invoke();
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
        _options.ClearPresence();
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
                CategoryKind.Items => _options.FeatureOf(ConvertFeature.Items),
                CategoryKind.Glyphs => _options.FeatureOf(ConvertFeature.Glyphs),
                CategoryKind.Recipes => _options.FeatureOf(ConvertFeature.Recipes),
                CategoryKind.ResourcePack => _options.FeatureOf(ConvertFeature.ResourcePack),
                CategoryKind.Settings => _options.FeatureOf(ConvertFeature.Settings),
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
        _options.ApplyPresence(scan.Present);
        OnPropertyChanged(nameof(ScanSummary));
        SelectionChanged();
    }

    private bool _suspend;
    public void SelectionChanged()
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
}
