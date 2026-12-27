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
        options.FeaturesBulkChanged += RebuildVisible;
        options.FeatureToggled += RebuildVisible;
        // loose model folders are built (or not) while the input is opened: scan again when they were found
        options.LoosePackChanged += () =>
        {
            if (_session is { LooseModelDirs.Count: > 0 } && !IsBusy && !string.IsNullOrEmpty(InputPath)) _ = Rescan();
        };

        PickInputCommand = new AsyncCommand(PickInput, () => !IsBusy);
        RescanCommand = new AsyncCommand(Rescan, () => !IsBusy && !string.IsNullOrEmpty(InputPath));
        CancelScanCommand = new RelayCommand(CancelScan, () => IsScanning);
        OpenPathCommand = new RelayCommand(p => { if (p is PathRef r) AppServices.OpenFolder(r.Target); });
        BuildLooseCommand = new RelayCommand(() => _options.LoosePack = LoosePackMode.Nexo, () => CanBuildLoose);
        OpenSourceCommand = new RelayCommand(() => AppServices.OpenFolder(InputPath), () => HasInput);
        ExpandAllCommand = new RelayCommand(() => SetAllExpanded(true), () => HasCategories);
        CollapseAllCommand = new RelayCommand(() => SetAllExpanded(false), () => HasCategories);
        ToggleExcludeCommand = new RelayCommand(p => { if (p is PluginChipVm c) ToggleExclude(c); }, p => !IsBusy && p is PluginChipVm { CanExclude: true });
        RestoreExcludedCommand = new RelayCommand(RestoreExcluded, () => !IsBusy && HasExcluded);
        Loc.LanguageChanged += () =>
        {
            foreach (var c in Categories) { c.RaiseAll(); foreach (var e in c.Entries) e.RaiseAll(); }
            foreach (var c in Chips) c.RaiseTexts();
            if (HasContentsNotice) SetContentsNotice(_session);
            RaiseAll();
        };
    }

    /// <summary>One button for both kinds of input: a Windows file dialog that takes a .zip or the current folder.</summary>
    public ICommand PickInputCommand { get; }
    public ICommand RescanCommand { get; }
    public ICommand CancelScanCommand { get; }
    public ICommand OpenPathCommand { get; }
    public ICommand OpenSourceCommand { get; }
    /// <summary>Turns "loose model folders" on, which scans the input again.</summary>
    public ICommand BuildLooseCommand { get; }
    public bool CanBuildLoose => !IsBusy && _session is { Roots.Count: 0, LooseModelDirs.Count: > 0 } && _options.LoosePack == LoosePackMode.Off;
    public ICommand ExpandAllCommand { get; }
    public ICommand CollapseAllCommand { get; }

    public ObservableCollection<CategoryVm> Categories { get; } = new();
    /// <summary>Detected roots grouped by kind (one chip per kind, expandable).</summary>
    public ObservableCollection<PluginGroupVm> PluginGroups { get; } = new();
    private List<CategoryVm> _allCategories = new();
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
    public string ScanSummary => Loc.F("Q.ScanSummary", Categories.Count, Categories.Sum(c => c.Entries.Count))
        + (HiddenCount > 0 ? " · " + Loc.F("Q.HiddenGroups", HiddenCount) : "");
    /// <summary>Scanned categories not shown because their feature is off in "Content to convert".</summary>
    public int HiddenCount => _allCategories.Count(c => !IsVisible(c) && VisibleEntries(c).Any());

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
        ScanStage = Loc.T("Q.Cancelling");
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

    private Func<string>? _status;
    /// <summary>Why the scan gave no result, or null. Kept as a function so it follows a language switch.</summary>
    public string? Status => _status?.Invoke();
    private void SetStatus(Func<string>? text) { _status = text; OnPropertyChanged(nameof(Status)); OnPropertyChanged(nameof(CanBuildLoose)); }

    public bool HasCategories => Categories.Count > 0;
    public bool ShowDropZone => !HasCategories && !IsScanning;

    public int SelectedCount => Categories.Where(c => c.CountsInTotal && c.IsChecked).Sum(c => c.SelectedCount);
    public string SelectedText => SelectedCount.ToString("N0", Loc.Culture);
    public string FoundText => _scan == null
        ? Loc.T(IsScanning ? "Q.Scanning" : !HasInput ? "Q.NoInput" : _session != null ? "Q.NothingFound" : "Q.NotScanned")
        : Loc.F("Q.Found", _scan.ItemCount, _scan.TotalFiles, AppServices.FormatBytes(_scan.TotalBytes))
          + (ExcludedCount > 0 ? " · " + Loc.F("Q.ExcludedCount", ExcludedCount) : "");

    // ------------------------------------------------------------------ scan progress (0–100 %)
    private double _scanProgress;
    /// <summary>0..1 while opening (zip extraction) and scanning.</summary>
    public double ScanProgress { get => _scanProgress; private set { if (Set(ref _scanProgress, value)) OnPropertyChanged(nameof(ScanPercentText)); } }
    public string ScanPercentText => ((int)Math.Floor(ScanProgress * 100)).ToString(System.Globalization.CultureInfo.InvariantCulture) + "%";
    private string _scanStage = "";
    public string ScanStage { get => _scanStage; private set => Set(ref _scanStage, value); }
    /// <summary>Opening is 0–20 % of the bar, reading the roots 20–100 %.</summary>
    private const double OpenShare = 0.2;

    /// <summary>
    /// A progress callback for a worker thread: posts to the UI only when the whole percent changes (a scan
    /// reports per file), and never goes backwards.
    /// </summary>
    private Action<double> ProgressSink(CancellationTokenSource cts, double from, double to)
    {
        var ui = System.Windows.Application.Current?.Dispatcher;
        int last = (int)Math.Floor(from * 100);
        return f =>
        {
            var v = from + (to - from) * Math.Clamp(f, 0, 1);
            int pct = (int)Math.Floor(v * 100);
            if (pct <= Volatile.Read(ref last)) return;
            Volatile.Write(ref last, pct);
            void Apply() { if (_cts == cts && pct / 100.0 > ScanProgress) ScanProgress = pct / 100.0; }
            if (ui == null || ui.CheckAccess()) Apply(); else ui.BeginInvoke(Apply);
        };
    }

    // ------------------------------------------------------------------ packs left out by the user
    /// <summary>Chips the user left out, by <see cref="PluginChipVm.Key"/>; kept across a rescan of the same input.</summary>
    private readonly HashSet<string> _excludedKeys = new(StringComparer.OrdinalIgnoreCase);
    private string? _excludedFor;
    public ICommand ToggleExcludeCommand { get; }
    public ICommand RestoreExcludedCommand { get; }
    public int ExcludedCount => PluginGroups.Sum(g => g.Members.Count(m => m.IsExcluded));
    public bool HasExcluded => ExcludedCount > 0;

    private IEnumerable<PluginChipVm> Chips => PluginGroups.SelectMany(g => g.Members);

    private void ToggleExclude(PluginChipVm chip)
    {
        if (!chip.CanExclude || IsBusy) return;
        chip.IsExcluded = !chip.IsExcluded;
        if (chip.IsExcluded) _excludedKeys.Add(chip.Key); else _excludedKeys.Remove(chip.Key);
        ApplyExclusions();
    }

    private void RestoreExcluded()
    {
        foreach (var c in Chips) c.IsExcluded = false;
        _excludedKeys.Clear();
        ApplyExclusions();
    }

    /// <summary>Marks the scanned entries under left-out chips, then rebuilds the shown list and the counts.</summary>
    private void ApplyExclusions()
    {
        var folders = Chips.Where(c => c.IsExcluded && c.Folder != null)
            .Select(c => Path.GetFullPath(c.Folder!).TrimEnd('\\')).ToList();
        foreach (var e in _allCategories.SelectMany(c => c.AllEntries))
        {
            var p = e.FullPath.TrimEnd('\\');
            e.IsExcludedByPack = folders.Any(f => p.Equals(f, StringComparison.OrdinalIgnoreCase)
                                                  || p.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase));
        }
        foreach (var g in PluginGroups) g.RaiseCount();
        OnPropertyChanged(nameof(ExcludedCount)); OnPropertyChanged(nameof(HasExcluded));
        RebuildVisible();
    }

    /// <summary>Roots to convert: those with at least one chip kept.</summary>
    public IReadOnlyList<PluginRoot> ActiveRoots => _session == null ? Array.Empty<PluginRoot>()
        : _session.Roots.Where(r => !Chips.Any(c => c.Root == r) || Chips.Any(c => c.Root == r && !c.IsExcluded)).ToList();

    /// <summary>Left-out pack folders inside roots that are still converted (root, forward-slash relative path).</summary>
    public IEnumerable<(PluginRoot Root, string RelPath)> ExcludedFolders =>
        Chips.Where(c => c.IsExcluded && c.Root != null && c.Folder != null && !c.IsWholeRoot)
             .Select(c => (c.Root!, FileUtil.Rel(c.Root!.Path, c.Folder!)));

    public bool? AllSelected
    {
        get
        {
            var all = Categories.SelectMany(c => c.Entries.Select(e => e.IsChecked).Prepend(c.IsChecked)).ToList();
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
        foreach (var c in Categories) c.IsChecked = v;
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
    private Task PickInput()
    {
        var start = SettingsService.Current.LastInput;
        var path = Controls.SourcePicker.Show(System.Windows.Application.Current?.MainWindow, Loc.T("Q.PickSource"),
            Loc.T("Q.PickThisFolder"), Loc.T("Q.ZipFilter"), Directory.Exists(start) ? start : null);
        return path != null ? OpenInputAsync(path) : Task.CompletedTask;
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
        ScanProgress = 0;
        SetStatus(null);
        ScanStage = Loc.T("Q.Opening");
        ClearScan();
        var old = _session; _session = null;
        var input = InputPath;
        InputSession? session = null;
        try
        {
            // the old session is disposed even when this scan is cancelled before it starts
            await Task.Run(() => old?.Dispose());
            cts.Token.ThrowIfCancellationRequested();
            var openProgress = ProgressSink(cts, 0, OpenShare);
            session = await Task.Run(() => InputSession.Open(input, AppServices.CreateConverters(), ct: cts.Token, progress: openProgress, loose: _options.LoosePack), cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            _session = session;
            foreach (var r in session.Roots)
            {
                var g = PluginGroups.FirstOrDefault(x => x.Kind.Equals(r.Name, StringComparison.OrdinalIgnoreCase));
                if (g == null) PluginGroups.Add(g = new PluginGroupVm { Kind = r.Name });
                // an ItemsAdder setup with several packs: one chip per pack folder in contents/, not one chip
                // with the name of the server folder that holds them all
                var packs = r.Name.Equals("ItemsAdder", StringComparison.OrdinalIgnoreCase)
                    ? FileUtil.List(Path.Combine(r.Path, "contents")).Where(Directory.Exists).ToList()
                    : new List<string>();
                if (packs.Count > 1)
                    foreach (var p in packs)
                        g.Members.Add(new PluginChipVm { Label = Path.GetFileName(p), Path = MakeRef(p), Root = r, Folder = p });
                else
                    g.Members.Add(new PluginChipVm { Label = PluginLabel(r), Path = MakeRef(r.Path), Root = r, Folder = r.Path });
                g.RaiseCount();
            }
            // packs left out before a rescan of the same input stay out
            if (!string.Equals(_excludedFor, input, StringComparison.OrdinalIgnoreCase)) { _excludedKeys.Clear(); _excludedFor = input; }
            foreach (var c in Chips) c.IsExcluded = c.CanExclude && _excludedKeys.Contains(c.Key);
            SetContentsNotice(session);
            foreach (var s in session.SkippedRoots)
                SkippedPlugins.Add(new PluginChipVm { Label = Loc.F("Q.SkippedRoot", s.Root.Name, s.KeptInstead.Name), Path = MakeRef(s.Root.Path), Skipped = true });
            OnPropertyChanged(nameof(SkippedText)); OnPropertyChanged(nameof(HasSkipped));
            if (session.Roots.Count == 0)
            {
                SetStatus(() => session.LooseModelDirs.Count > 0 ? Loc.F("Q.LooseFound", session.LooseModelDirs.Count)
                    : session.Unsupported.Count > 0 ? Loc.F("Q.NoPluginsFound", string.Join(", ", session.Unsupported))
                        + (session.Unsupported.Any(u => u.Contains("Mythic") || u.Contains("ModelEngine") || u.Contains("bbmodel")) ? ". " + Loc.T("Q.UseMobCard") : "")
                    : Loc.T("Q.NoPlugins"));
                return;
            }

            ScanStage = Loc.T("Q.Scanning");
            ScanProgress = Math.Max(ScanProgress, OpenShare);
            var scanProgress = ProgressSink(cts, OpenShare, 1);
            // name of the pack being read under the bar: the chip's label for a root with one chip,
            // the contents/ folder name for an ItemsAdder root with several packs
            var rootLabels = Chips.Where(c => c.Root != null).GroupBy(c => c.Root!)
                .ToDictionary(g => g.Key, g => g.Count() == 1 ? g.First().Label : null);
            var ui = System.Windows.Application.Current?.Dispatcher;
            string scanning = Loc.T("Q.Scanning");
            void OnPack(PluginRoot r, string? pack)
            {
                var name = pack ?? (rootLabels.TryGetValue(r, out var l) ? l : null);
                if (name == null) return;
                void Apply() { if (_cts == cts && IsScanning && !_userCancelledScan) ScanStage = scanning + " · " + name; }
                if (ui == null || ui.CheckAccess()) Apply(); else ui.BeginInvoke(Apply);
            }
            var scan = await Task.Run(() => Scanner.Scan(session.Roots, cts.Token, scanProgress, OnPack), cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            ScanProgress = 1;
            ApplyScan(scan);
        }
        catch (OperationCanceledException)
        {
            // cancelled by the user (or replaced by a newer scan): leave a clean, empty page
            if (_cts == cts)
            {
                if (session != null && _session == session) _session = null;
                session?.Dispose();
                ClearScan();
                if (_userCancelledScan) AppServices.Notify(Loc.T("Q.ScanCancelled"));
            }
            else session?.Dispose();
        }
        catch (Exception e) when (_cts == cts) { SetStatus(() => Loc.F("Q.ScanFailed", e.Message)); }
        catch (Exception) { }
        finally
        {
            if (_cts == cts) { IsScanning = false; _userCancelledScan = false; OnPropertyChanged(nameof(CanBuildLoose)); }
            NotifyHero();
        }
    }

    private void ClearScan()
    {
        PluginGroups.Clear();
        SkippedPlugins.Clear();
        SetContentsNotice(null);
        foreach (var c in _allCategories) c.Feature = null;
        _allCategories = new List<CategoryVm>();
        OnPropertyChanged(nameof(SkippedText)); OnPropertyChanged(nameof(HasSkipped));
        Categories.Clear();
        _nodes.Clear();
        _scan = null;
        _options.ClearPresence();
        NotifyHero();
    }

    /// <summary>Short name of a detected root: the pack folder or zip it came from (not the generic "ItemsAdder").</summary>
    private string PluginLabel(PluginRoot r)
    {
        var full = Path.GetFullPath(r.Path).TrimEnd('\\', '/');
        if (_session != null && string.Equals(full, Path.GetFullPath(_session.SourceDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            return Path.GetFileNameWithoutExtension(InputPath);
        var real = MakeRef(r.Path);
        if (real is { InZip: true }) return Path.GetFileNameWithoutExtension(real.Target);
        // walk up past generic folder names (ItemsAdder, Oraxen, plugins, Nexo, Configs, numbered temp folders …)
        // to the pack's own folder
        var generic = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "ItemsAdder", "Oraxen", "Nexo", "plugins", "data", "contents", "resourcepack", "assets", "configs", "Nexo Configs", "ItemsAdder Configs", "Oraxen Configs" };
        var d = new DirectoryInfo(real?.Target ?? full);
        while (d.Parent != null && (generic.Contains(d.Name) || d.Name.All(char.IsDigit))) d = d.Parent;
        string name = d.Name;
        if (r.Name.Equals("ItemsAdder", StringComparison.OrdinalIgnoreCase))
        {
            var nsDirs = FileUtil.List(Path.Combine(r.Path, "contents")).Where(Directory.Exists).ToList();
            // a loose namespace folder (wrapped in temp/loose/N/ItemsAdder): name it after itself, not the folder
            // that held it, or every namespace of one contents/ folder gets the same label
            bool loose = full.Contains("nexoconv-", StringComparison.OrdinalIgnoreCase)
                         && Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(full)) ?? "").Equals("loose", StringComparison.OrdinalIgnoreCase);
            if (loose && nsDirs.Count == 1) return Path.GetFileName(nsDirs[0]);
        }
        return name;
    }

    // ------------------------------------------------------------------ "only contents/ was picked" notice
    private string? _contentsNotice;
    /// <summary>Shown when an ItemsAdder contents/ folder was scanned without its plugin folder (glyph characters are in storage/).</summary>
    public string? ContentsNotice { get => _contentsNotice; private set { if (Set(ref _contentsNotice, value)) OnPropertyChanged(nameof(HasContentsNotice)); } }
    public bool HasContentsNotice => !string.IsNullOrEmpty(ContentsNotice);
    private string? _pluginFolder;
    /// <summary>The ItemsAdder folder to scan instead (null: none found, the notice has no button).</summary>
    public bool CanScanPluginFolder => _pluginFolder != null;
    public string ScanPluginFolderLabel => Loc.F("Q.ScanPluginFolder", Path.GetFileName(_pluginFolder ?? "ItemsAdder"));
    public ICommand ScanPluginFolderCommand => _scanPluginFolder ??= new AsyncCommand(
        () => _pluginFolder != null ? OpenInputAsync(_pluginFolder) : Task.CompletedTask, () => !IsBusy && _pluginFolder != null);
    private ICommand? _scanPluginFolder;

    private void SetContentsNotice(InputSession? session)
    {
        var c = session?.ContentsOnly.FirstOrDefault();
        _pluginFolder = c?.PluginFolder;
        OnPropertyChanged(nameof(CanScanPluginFolder)); OnPropertyChanged(nameof(ScanPluginFolderLabel));
        ContentsNotice = c == null ? null
            : c.PluginFolder == null ? Loc.T("Q.ContentsOnly.NoPlugin")
            : c.HasGlyphCache ? Loc.F("Q.ContentsOnly.Cache", Path.GetFileName(c.PluginFolder))
            : Loc.F("Q.ContentsOnly", Path.GetFileName(c.PluginFolder));
        // loose model folders the app built a pack structure for
        if (ContentsNotice == null && session is { LoosePacks.Count: > 0 } s)
            ContentsNotice = Loc.F("Q.LooseBuilt", s.LoosePacks.Count, s.LoosePacks.Sum(p => p.Items),
                Loc.T(s.LoosePacks[0].Mode == LoosePackMode.Nexo ? "U.Loose.Nexo" : "U.Loose.Ia"));
    }

    private void ApplyScan(ScanResult scan)
    {
        _scan = scan;
        Categories.Clear();
        foreach (var c in _allCategories) c.Feature = null;
        _allCategories = new List<CategoryVm>();
        _nodes.Clear();
        var expanded = SettingsService.Current.ExpandedGroups;
        foreach (var c in scan.Categories)
        {
            var vm = new CategoryVm(c.Kind);
            vm.Feature = c.Kind switch
            {
                CategoryKind.Items => _options.FeatureOf(ConvertFeature.Items),
                CategoryKind.PlainItems => _options.FeatureOf(ConvertFeature.PlainItems),
                CategoryKind.Blocks => _options.FeatureOf(ConvertFeature.Blocks),
                CategoryKind.Armor => _options.FeatureOf(ConvertFeature.PlayerArmor),
                CategoryKind.Furniture => _options.FeatureOf(ConvertFeature.Furniture),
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
                var evm = new EntryVm { Entry = e, Node = node, Kind = c.Kind, IsEffective = f => _options.FeatureOf(f).IsEffective, Path = MakeRef(path) };
                evm.Hook();
                vm.AllEntries.Add(evm);
            }
            vm.IsExpanded = expanded.Contains(c.Kind.ToString());
            vm.Changed += SelectionChanged;
            vm.ExpandedChanged += OnGroupExpanded;
            _allCategories.Add(vm);
        }
        _options.ApplyPresence(scan.Present);
        ApplyExclusions();
    }

    /// <summary>
    /// "Content to convert" decides what the scan shows: a category whose feature is off is hidden (and not
    /// converted); entries of plain resource packs are hidden while "Resource pack" is off.
    /// </summary>
    private bool IsVisible(CategoryVm c) => (c.Feature is not { } f || f.IsEffective) && VisibleEntries(c).Any();
    private IEnumerable<EntryVm> VisibleEntries(CategoryVm c)
    {
        bool plain = _options.FeatureOf(ConvertFeature.ResourcePack).IsOn;
        return c.AllEntries.Where(e => !e.IsExcludedByPack && (plain || !e.IsPlainPack));
    }

    private void RebuildVisible()
    {
        Categories.Clear();
        foreach (var c in _allCategories)
        {
            c.Entries.Clear();
            if (!IsVisible(c)) continue;
            foreach (var e in VisibleEntries(c)) c.Entries.Add(e);
            c.RaiseAll();
            Categories.Add(c);
        }
        OnPropertyChanged(nameof(ScanSummary));
        OnPropertyChanged(nameof(HiddenCount));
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
        OnPropertyChanged(nameof(ExcludedCount));
        OnPropertyChanged(nameof(HasExcluded));
        CommandManager.InvalidateRequerySuggested();
    }
}
