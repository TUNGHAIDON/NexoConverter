using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using NexoConverter.App.Controls;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using NexoConverter.Core;

namespace NexoConverter.App.ViewModels;

/// <summary>The Convert MMOItems page: reads the items of a pack or Nexo folder, sorts them into MMOItems types and adds
/// the chosen ones to MMOItems next to the chosen Nexo folder (see <see cref="MmoItems"/>).</summary>
public sealed class MmoItemsViewModel : LoggedRun
{
    private readonly UtilitiesViewModel _tools;
    private CancellationTokenSource? _scanCts;
    private MmoItems.ReadResult? _scan;

    public MmoItemsViewModel(UtilitiesViewModel tools)
    {
        _tools = tools;
        Target = new TargetChoice(tools);
        var off = SettingsService.Current.MmoTypesOff;
        Groups = MmoItems.TypeGroups.Select(g => new MmoGroupVm(g.Group, g.Types.Select(t => new MmoTypeVm(t, !off.Contains(t), TypeChanged)).ToList())).ToList();
        Types = Groups.SelectMany(g => g.Types).ToList();
        PickInputCommand = new AsyncCommand(PickInput, () => !IsRunning);
        RescanCommand = new AsyncCommand(() => OpenInputAsync(InputPath), () => !IsRunning && HasInput);
        CancelScanCommand = new RelayCommand(() => _scanCts?.Cancel());
        InstallCommand = StartOrCancel(InstallAsync, () => !IsScanning && Chosen.Any() && tools.PluginsReady(Target));
        ToggleTypesCommand = new RelayCommand(() => SetTypes(!Types.All(t => t.IsOn)), () => !IsRunning);
        ExpandAllCommand = new RelayCommand(() => { foreach (var t in Types) t.IsExpanded = true; });
        CollapseAllCommand = new RelayCommand(() => { foreach (var t in Types) t.IsExpanded = false; });
        OpenOutputCommand = new RelayCommand(() => AppServices.OpenFolder(_result?.Folder));
        DismissResultCommand = new RelayCommand(() => SetResult(null));
        OpenUrlCommand = tools.OpenUrlCommand;
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsRunning)) { OnPropertyChanged(nameof(ShowSegments)); OnPropertyChanged(nameof(InstallLabel)); }
        };
        Loc.LanguageChanged += () => { foreach (var g in Groups) g.RaiseAll(); foreach (var t in Types) t.RaiseAll(); RaiseAll(); };
    }

    public ICommand PickInputCommand { get; }
    public ICommand RescanCommand { get; }
    public ICommand CancelScanCommand { get; }
    public ICommand InstallCommand { get; }
    public ICommand ToggleTypesCommand { get; }
    public ICommand ExpandAllCommand { get; }
    public ICommand CollapseAllCommand { get; }
    public ICommand OpenOutputCommand { get; }
    public ICommand DismissResultCommand { get; }
    public ICommand OpenUrlCommand { get; }

    public TargetChoice Target { get; }

    // ------------------------------------------------------------------ types
    public List<MmoGroupVm> Groups { get; }
    public List<MmoTypeVm> Types { get; }
    public string TypesSummary => Loc.F("MI.TypesOn", Types.Count(t => t.IsOn), Types.Count);
    public string ToggleTypesLabel => Loc.T(Types.All(t => t.IsOn) ? "F.SelectNone" : "F.SelectAll");
    private IEnumerable<MmoEntryVm> Chosen => Types.Where(t => t.IsOn).SelectMany(t => t.Entries).Where(e => e.IsChecked);

    private bool _bulk;
    private void SetTypes(bool on)
    {
        _bulk = true;
        foreach (var t in Types) t.IsOn = on;
        _bulk = false;
        TypeChanged();
    }

    private void TypeChanged()
    {
        if (_bulk) return;
        SettingsService.Current.MmoTypesOff = Types.Where(t => !t.IsOn).Select(t => t.Type).ToList();
        SettingsService.Save();
        RaiseItems();
    }

    /// <summary>The user picked another type for an item: its row moves there.</summary>
    private void Move(MmoEntryVm entry, string from)
    {
        var to = Types.First(t => t.Type == entry.Type);
        Types.First(t => t.Type == from).Entries.Remove(entry);
        to.Entries.Add(entry);
        to.IsOn = true;   // picked by hand: it must not vanish into a type that is switched off
        RaiseItems();
    }

    // ------------------------------------------------------------------ scan
    private string _input = "";
    public string InputPath { get => _input; private set { if (Set(ref _input, value)) OnPropertyChanged(nameof(HasInput)); } }
    public bool HasInput => InputPath.Length > 0;
    private bool _scanning;
    public bool IsScanning { get => _scanning; private set { if (Set(ref _scanning, value)) { OnPropertyChanged(nameof(ShowSegments)); RaiseItems(); } } }
    public bool ShowSegments => !IsScanning && !IsRunning;
    private string? _status;
    public string? Status { get => _status; private set => Set(ref _status, value); }

    public bool HasItems => _scan is { Items.Count: > 0 };
    public bool ShowDropZone => !HasItems && !IsScanning;
    public string SelectedText => Chosen.Count().ToString("N0", Loc.Culture);
    public string FoundText => !HasItems ? Loc.T("MI.NoneYet") : Loc.F("MI.Found", _scan!.Items.Count, _scan.LeftOut);
    private void RaiseItems()
    {
        foreach (var t in Types) t.RaiseCounts();
        foreach (var n in new[] { nameof(HasItems), nameof(ShowDropZone), nameof(SelectedText), nameof(FoundText), nameof(TypesSummary), nameof(ToggleTypesLabel) }) OnPropertyChanged(n);
        CommandManager.InvalidateRequerySuggested();
    }

    private Task PickInput()
    {
        var start = File.Exists(InputPath) ? Path.GetDirectoryName(InputPath) : InputPath;
        var path = SourcePicker.Show(Application.Current?.MainWindow, Loc.T("Q.PickSourceTip"), Loc.T("Q.PickThisFolder"), Loc.T("Q.ZipFilter"), Directory.Exists(start) ? start : null);
        return path != null ? OpenInputAsync(path) : Task.CompletedTask;
    }

    /// <summary>Starts with what Convert Pack made last, until the user picks a source.</summary>
    public void OnShown()
    {
        var made = Path.Combine(_tools.Options.OutputDir, "Nexo");
        if (!HasInput && !IsRunning && _tools.Options.OutputDir.Length > 0 && Directory.Exists(Path.Combine(made, "items"))) _ = OpenInputAsync(made);
    }

    /// <summary>Convert Pack wrote this folder again: read it anew when the page is shown.</summary>
    public void Forget(string outputNexo)
    {
        if (IsRunning || !InputPath.Equals(outputNexo, StringComparison.OrdinalIgnoreCase)) return;
        _scanCts?.Cancel();
        InputPath = "";
    }

    public async Task OpenInputAsync(string path)
    {
        if (IsRunning) return;
        _scanCts?.Cancel();
        var cts = _scanCts = new CancellationTokenSource();
        InputPath = path;
        SetResult(null); Status = null;
        _scan = null;
        foreach (var t in Types) t.Entries.ReplaceAll(Array.Empty<MmoEntryVm>());
        Progress = 0; Stage = Loc.T("Q.Opening");
        IsScanning = true; RaiseItems();
        Log.ReplaceAll(Array.Empty<LogLine>());
        var ui = new UiLog(Log, (f, s) => { if (cts == _scanCts) { Progress = Math.Clamp(f, 0, 1); Stage = s; } });
        var log = new CountingWrapper(ui);
        // only the items matter here, the pack stays with Nexo
        var options = new ConvertOptions
        {
            FixKnownBugs = _tools.Options.FixKnownBugs, LoosePackMode = _tools.Options.LoosePack, Profile = NexoProfile.Active,
            ConvertResourcePack = false, ConvertGlyphs = false, ConvertSounds = false, ConvertRecipes = false, ConvertDialogs = false, ConvertSettings = false,
        };
        MmoItems.ReadResult? scan = null;
        string? status = null;
        try
        {
            scan = await Task.Run(() => MmoItems.ReadInput(path, AppServices.CreateConverters(), options, log, cts.Token), cts.Token);
            if (scan.Items.Count == 0) status = Loc.F("MI.NoItems", Path.GetFileName(path));
            else if (scan.WithStats > 0) status = Loc.F("MI.WithStats", scan.WithStats);
        }
        catch (OperationCanceledException) { status = Loc.T("Q.ScanCancelled"); }
        catch (Exception e) { status = e.Message; }
        finally { ui.Dispose(); }
        if (cts != _scanCts) return;   // a newer scan took over
        if (cts.IsCancellationRequested) { scan = null; status = HasInput ? Loc.T("Q.ScanCancelled") : null; }
        _scan = scan;
        LogWarnings = log.Warnings; LogErrors = log.Errors; OnPropertyChanged(nameof(HasLog));
        var byType = scan?.Items.ToLookup(i => i.Type);
        if (byType != null)
            foreach (var t in Types) t.Entries.ReplaceAll(byType[t.Type].Select(i => new MmoEntryVm(i, RaiseItems, Move)));
        Status = status;
        IsScanning = false; RaiseItems();
    }

    // ------------------------------------------------------------------ install
    public string InstallLabel => Loc.T(IsRunning ? "Q.Cancel" : "Q.Convert");

    private async Task InstallAsync()
    {
        var items = Chosen.Select(e => e.Item with { Type = e.Type }).ToList();
        var cts = RunCts = new CancellationTokenSource();
        bool server = Target.OnServer;
        SetResult(null); Status = null;
        Progress = 0; Stage = "";
        Log.ReplaceAll(Array.Empty<LogLine>());
        IsRunning = true;
        var ui = new UiLog(Log, (f, s) => { Progress = Math.Clamp(f, 0, 1); Stage = s; });
        var log = new CountingWrapper(ui);
        var started = DateTime.Now;
        MmoItems.InstallResult? done = null;
        string status = "ok", error = "", folder = "";
        try
        {
            var target = _tools.PluginsTarget(Target).Plugins;
            folder = server ? "" : Path.Combine(target.Describe, "MMOItems", "item");
            var backup = Path.Combine(SettingsService.Dir, "backups", "mmoitems-" + started.ToString("yyyyMMdd-HHmmss"));
            done = await Task.Run(() => MmoItems.InstallAsync(target, items, backup, log, cts.Token), cts.Token);
        }
        catch (OperationCanceledException) { status = "cancelled"; log.Log(LogLevel.Warn, "Cancelled"); }
        catch (Exception e) { status = "failed"; error = e.Message; log.Log(LogLevel.Error, e.Message); }
        finally
        {
            ui.Dispose();
            LogWarnings = log.Warnings; LogErrors = log.Errors; OnPropertyChanged(nameof(HasLog));
            IsRunning = false;
        }
        SetResult(new ResultState(status, done, error, server, folder, (DateTime.Now - started).TotalSeconds));
    }

    private sealed record ResultState(string Status, MmoItems.InstallResult? Done, string Error, bool Server, string Folder, double Seconds);
    private ResultState? _result;
    private void SetResult(ResultState? r)
    {
        _result = r;
        foreach (var n in new[] { nameof(HasResult), nameof(ResultOk), nameof(ResultTitle), nameof(ResultLine), nameof(ResultNext), nameof(ResultFolder) }) OnPropertyChanged(n);
    }
    public bool HasResult => _result != null;
    public bool ResultOk => _result?.Status == "ok";
    public string ResultTitle => _result == null ? "" : Loc.T(_result.Status switch { "ok" => "MI.Done", "cancelled" => "MI.Cancelled", _ => "MI.Failed" });
    public string ResultLine => _result?.Done is { } d ? Loc.F("MI.DoneLine", d.Added, d.Kept, QuickConvertViewModel.FormatDuration(_result.Seconds))
        : _result?.Status == "cancelled" ? Loc.T("MI.CancelledLine") : _result?.Error ?? "";
    public string? ResultNext => !ResultOk ? null : Loc.T(_result!.Server ? "MI.NextServer" : "MI.NextLocal");
    public string? ResultFolder => string.IsNullOrEmpty(_result?.Folder) ? null : _result.Folder;
}

public sealed class MmoGroupVm : ObservableObject
{
    private readonly string _key;
    public MmoGroupVm(string key, List<MmoTypeVm> types) { _key = key; Types = types; }
    public string Title => Loc.T("MI.G." + _key);
    public ImageSource? Icon => PixelIcons.Pick(_key switch { "Melee" => "sword", "Ranged" => "glyph", "Worn" => "chestplate", _ => "chest" });
    public List<MmoTypeVm> Types { get; }
}

/// <summary>One MMOItems type: its switch (saved) and the items sorted into it.</summary>
public sealed class MmoTypeVm : ObservableObject
{
    private readonly Action _changed;
    public MmoTypeVm(string type, bool on, Action changed) { Type = type; _on = on; _changed = changed; }

    public string Type { get; }
    public string Name => MmoItems.TypeName(Type);
    public BulkObservableCollection<MmoEntryVm> Entries { get; } = new();
    public bool HasEntries => Entries.Count > 0;
    public string CountText => HasEntries ? Entries.Count.ToString("N0", Loc.Culture) : "";
    public string SubText => Loc.F("MI.TypeSub", IsOn ? Entries.Count(e => e.IsChecked) : 0, Entries.Count);

    private bool _on;
    public bool IsOn { get => _on; set { if (Set(ref _on, value)) _changed(); } }
    private bool _expanded;
    public bool IsExpanded { get => _expanded; set => Set(ref _expanded, value); }
    public void RaiseCounts() { OnPropertyChanged(nameof(HasEntries)); OnPropertyChanged(nameof(CountText)); OnPropertyChanged(nameof(SubText)); }
}

/// <summary>One item with its own tick and type.</summary>
public sealed class MmoEntryVm : ObservableObject
{
    private readonly Action _changed;
    private readonly Action<MmoEntryVm, string> _move;
    public MmoEntryVm(MmoItems.Item item, Action changed, Action<MmoEntryVm, string> move) { Item = item; _type = item.Type; _changed = changed; _move = move; }

    public MmoItems.Item Item { get; }
    public string Label => Item.Id;
    private bool _checked = true;
    public bool IsChecked { get => _checked; set { if (Set(ref _checked, value)) _changed(); } }

    public static IReadOnlyList<MmoTypeChoice> TypeChoices { get; } = MmoItems.Types.Select(t => new MmoTypeChoice(t, MmoItems.TypeName(t))).ToList();
    private string _type;
    public string Type
    {
        get => _type;
        // null: the row's box is being recycled
        set { var from = _type; if (value != null && Set(ref _type, value)) _move(this, from); }
    }
}

public sealed record MmoTypeChoice(string Type, string Name)
{
    /// <summary>The app's ComboBox template shows the selected item through ToString().</summary>
    public override string ToString() => Name;
}
