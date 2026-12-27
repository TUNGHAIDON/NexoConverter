using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using NexoConverter.App.Controls;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using NexoConverter.Core;

namespace NexoConverter.App.ViewModels;

/// <summary>The Install mobs page: scan an archive or folder for mob packs, tick the wanted ones, install them (see <see cref="MobPacks"/>).</summary>
public sealed class MobsViewModel : LoggedRun
{
    private readonly UtilitiesViewModel _tools;
    private CancellationTokenSource? _scanCts;
    private MobPacks.ScanResult? _scan;

    public MobsViewModel(UtilitiesViewModel tools)
    {
        _tools = tools;
        Target = new TargetChoice(tools);
        PickInputCommand = new AsyncCommand(PickInput, () => !IsRunning);
        RescanCommand = new AsyncCommand(() => OpenInputAsync(InputPath), () => !IsRunning && HasInput);
        CancelScanCommand = new RelayCommand(() => _scanCts?.Cancel());
        InstallCommand = StartOrCancel(InstallAsync, () => !IsScanning && Packs.Any(p => p.IsChecked) && tools.PluginsReady(Target));
        ExpandAllCommand = new RelayCommand(() => { foreach (var p in Packs) p.IsExpanded = true; });
        CollapseAllCommand = new RelayCommand(() => { foreach (var p in Packs) p.IsExpanded = false; });
        OpenOutputCommand = new RelayCommand(() => AppServices.OpenFolder(_result?.Folder));
        DismissResultCommand = new RelayCommand(() => SetResult(null));
        OpenUrlCommand = tools.OpenUrlCommand;
        CopyCommand = tools.CopyCommand;
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsRunning)) { OnPropertyChanged(nameof(ShowSegments)); OnPropertyChanged(nameof(InstallLabel)); }
        };
        Loc.LanguageChanged += () => { foreach (var p in Packs) p.RaiseAll(); RaiseAll(); };
    }

    public ICommand PickInputCommand { get; }
    public ICommand RescanCommand { get; }
    public ICommand CancelScanCommand { get; }
    public ICommand InstallCommand { get; }
    public ICommand ExpandAllCommand { get; }
    public ICommand CollapseAllCommand { get; }
    public ICommand OpenOutputCommand { get; }
    public ICommand DismissResultCommand { get; }
    public ICommand OpenUrlCommand { get; }
    public ICommand CopyCommand { get; }

    public TargetChoice Target { get; }

    // ------------------------------------------------------------------ scan
    private string _input = "";
    public string InputPath { get => _input; private set { if (Set(ref _input, value)) OnPropertyChanged(nameof(HasInput)); } }
    public bool HasInput => InputPath.Length > 0;
    private bool _scanning;
    public bool IsScanning { get => _scanning; private set { if (Set(ref _scanning, value)) { OnPropertyChanged(nameof(ShowSegments)); RaisePacks(); } } }
    public bool ShowSegments => !IsScanning && !IsRunning;
    private string? _status;
    public string? Status { get => _status; private set => Set(ref _status, value); }

    public ObservableCollection<MobPackVm> Packs { get; } = new();
    public bool HasPacks => Packs.Count > 0;
    public bool ShowDropZone => !HasPacks && !IsScanning;
    public string SelectedText => Packs.Where(p => p.IsChecked).Sum(p => p.Mobs).ToString("N0", Loc.Culture);
    public string FoundText => !HasPacks ? Loc.T("M.NoneYet")
        : Loc.F("M.Found", Packs.Count, Packs.Sum(p => p.Models), Packs.Sum(p => p.Mobs)) + (_scan!.Copies.Count > 0 ? " · " + Loc.F("M.Copies", _scan.Copies.Count) : "");
    public string ScanSummary => Loc.F("M.Summary", Packs.Count(p => p.IsChecked), Packs.Count);
    public bool? AllSelected
    {
        get => Packs.All(p => p.IsChecked) ? true : Packs.Any(p => p.IsChecked) ? null : false;
        set { foreach (var p in Packs) p.IsChecked = value ?? false; RaisePacks(); }
    }
    private void RaisePacks()
    {
        foreach (var n in new[] { nameof(HasPacks), nameof(ShowDropZone), nameof(SelectedText), nameof(FoundText), nameof(ScanSummary), nameof(AllSelected) }) OnPropertyChanged(n);
        CommandManager.InvalidateRequerySuggested();
    }

    private Task PickInput()
    {
        var start = File.Exists(InputPath) ? Path.GetDirectoryName(InputPath) : InputPath;
        var path = SourcePicker.Show(Application.Current?.MainWindow, Loc.T("U.Mob.Pick"), Loc.T("Q.PickThisFolder"), Loc.T("Q.ZipFilter"),
            Directory.Exists(start) ? start : null, "*.zip;*.rar;*.7z");
        return path != null ? OpenInputAsync(path) : Task.CompletedTask;
    }

    public async Task OpenInputAsync(string path)
    {
        if (IsRunning) return;
        _scanCts?.Cancel();
        var cts = _scanCts = new CancellationTokenSource();
        InputPath = path;
        SetResult(null); Status = null;
        Packs.Clear();
        Progress = 0; Stage = Loc.T("Q.Opening");
        IsScanning = true; RaisePacks();
        Log.ReplaceAll(Array.Empty<LogLine>());
        var old = _scan; _scan = null;
        var ui = new UiLog(Log, (f, s) => { if (cts == _scanCts) { Progress = Math.Clamp(f, 0, 1); Stage = s; } });
        var log = new CountingWrapper(ui);
        MobPacks.ScanResult? scan = null;
        string? status = null;
        try
        {
            await Task.Run(() => old?.Dispose());
            scan = await Task.Run(() => MobPacks.Scan(path, log, cts.Token), cts.Token);
            if (scan.Packs.Count == 0) status = Loc.F("M.NoPacks", Path.GetFileName(path));
        }
        catch (OperationCanceledException) { status = Loc.T("Q.ScanCancelled"); }
        catch (Exception e) { status = e.Message; }
        finally { ui.Dispose(); }
        // a newer scan took over while this one was finishing
        if (cts != _scanCts || cts.IsCancellationRequested) { scan?.Dispose(); scan = null; status = Loc.T("Q.ScanCancelled"); }
        if (cts != _scanCts) return;
        _scan = scan;
        LogWarnings = log.Warnings; LogErrors = log.Errors; OnPropertyChanged(nameof(HasLog));
        if (scan != null)
            for (int i = 0; i < scan.Packs.Count; i++)
                Packs.Add(new MobPackVm(scan.Packs[i], i, RaisePacks) { IsExpanded = scan.Packs.Count == 1 });
        Status = status;
        IsScanning = false; RaisePacks();
    }

    /// <summary>Deletes the unpacked archives (window closed).</summary>
    public void DisposeScan() { _scanCts?.Cancel(); _scan?.Dispose(); }

    // ------------------------------------------------------------------ install
    public string InstallLabel => IsRunning ? Loc.T("Q.Cancel") : Loc.T("U.Mob.Install");

    private async Task InstallAsync()
    {
        if (_scan is not { } scan) return;
        var packs = Packs.Where(p => p.IsChecked).Select(p => p.Pack).ToList();
        var cts = RunCts = new CancellationTokenSource();
        bool server = Target.OnServer;
        SetResult(null); Status = null;
        Progress = 0; Stage = "";
        Log.ReplaceAll(Array.Empty<LogLine>());
        IsRunning = true;
        var ui = new UiLog(Log, (f, s) => { Progress = Math.Clamp(f, 0, 1); Stage = s; });
        var log = new CountingWrapper(ui);
        var started = DateTime.Now;
        MobPacks.InstallResult? done = null;
        string status = "ok", error = "", folder = "";
        try
        {
            var (target, nexo) = _tools.PluginsTarget(Target);
            folder = server ? "" : target.Describe;
            log.Log(LogLevel.Info, "→ " + target.Describe);
            var options = new ConvertOptions { VanillaJar = await PackCheckViewModel.VanillaJarAsync(log, cts.Token) };
            done = await Task.Run(() => MobPacks.InstallAsync(target, nexo, scan, packs, options, log, cts.Token), cts.Token);
        }
        catch (OperationCanceledException) { status = "cancelled"; log.Log(LogLevel.Warn, "Cancelled"); }
        catch (Exception e) { status = "failed"; error = e.Message; log.Log(LogLevel.Error, e.Message); }
        finally
        {
            ui.Dispose();
            LogWarnings = log.Warnings; LogErrors = log.Errors; OnPropertyChanged(nameof(HasLog));
            IsRunning = false;
        }
        SetResult(new ResultState(status, done, error, server, folder, log.Warnings, (DateTime.Now - started).TotalSeconds));
    }

    private sealed record ResultState(string Status, MobPacks.InstallResult? Done, string Error, bool Server, string Folder, int Warnings, double Seconds);
    private ResultState? _result;
    private void SetResult(ResultState? r)
    {
        _result = r;
        foreach (var n in new[] { nameof(HasResult), nameof(ResultOk), nameof(ResultTitle), nameof(ResultLine), nameof(ResultNext), nameof(ResultFolder) }) OnPropertyChanged(n);
    }
    public bool HasResult => _result != null;
    public bool ResultOk => _result?.Status == "ok";
    public string ResultTitle => _result == null ? "" : Loc.T(_result.Status switch { "ok" => "M.Done", "cancelled" => "M.Cancelled", _ => "M.Failed" });
    public string ResultLine => _result?.Done is { } d
        ? Loc.F("M.DoneLine", d.Packs, d.Models, d.Mobs, d.Copied, d.Same, d.Kept, _result.Warnings, QuickConvertViewModel.FormatDuration(_result.Seconds))
        : _result?.Status == "cancelled" ? Loc.T("M.CancelledLine") : _result?.Error ?? "";
    /// <summary>What to do next (reload order).</summary>
    public string? ResultNext => !ResultOk ? null : Loc.T(_result!.Server ? "M.NextServer" : "M.NextLocal");
    public string? ResultFolder => string.IsNullOrEmpty(_result?.Folder) ? null : _result.Folder;
}

/// <summary>One pack of the scan, with its mobs and models as rows.</summary>
public sealed class MobPackVm : ObservableObject, ISegment
{
    private static readonly Brush[] Palette = new[] { "#F59E0B", "#8B5CF6", "#06B6D4", "#EC4899", "#3B82F6", "#10B981", "#14B8A6", "#F97316" }
        .Select(c => { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)); b.Freeze(); return (Brush)b; }).ToArray();
    private readonly Action _changed;

    public MobPackVm(MobPacks.Pack pack, int index, Action changed)
    {
        Pack = pack; _changed = changed; Color = Palette[index % Palette.Length];
        Entries = pack.Mobs.Select(m => new MobEntryVm(m, "/mm mobs spawn " + m))
            .Concat(pack.Models.Select(m => new MobEntryVm(m + ".bbmodel", null))).ToList();
    }

    public MobPacks.Pack Pack { get; }
    public string Name => Pack.Name;
    public Brush Color { get; }
    public int Mobs => Pack.Mobs.Count;
    public int Models => Pack.Models.Count;
    public double Weight => Math.Max(1, Mobs);
    public string SubText => Loc.F("M.PackSub", Mobs, Models);
    public IReadOnlyList<MobEntryVm> Entries { get; }

    private bool _checked = true;
    public bool IsChecked { get => _checked; set { if (Set(ref _checked, value)) _changed(); } }
    private bool _expanded;
    public bool IsExpanded { get => _expanded; set => Set(ref _expanded, value); }
}

/// <param name="Command">The mob's spawn command; null for a model.</param>
public sealed record MobEntryVm(string Label, string? Command);
