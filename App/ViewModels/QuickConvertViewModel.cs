using System.Collections.ObjectModel;
using System.Windows.Input;
using NexoConverter.App.Controls;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using NexoConverter.Core;

namespace NexoConverter.App.ViewModels;

/// <summary>
/// The Quick-convert page. It owns the four focused view models (<see cref="Scan"/>, <see cref="Options"/>,
/// <see cref="Run"/>, <see cref="Result"/>) and forwards their members, so the view's bindings stay flat
/// (<c>{Binding InputPath}</c>) and each child's PropertyChanged is re-raised on the page under the same name.
/// </summary>
public sealed class QuickConvertViewModel : ObservableObject
{
    public ScanViewModel Scan { get; }
    public OptionsViewModel Options { get; }
    public RunViewModel Run { get; }
    public ResultViewModel ResultCard { get; }

    public QuickConvertViewModel(MainViewModel main)
    {
        RunViewModel? run = null;
        Func<bool> isRunning = () => run?.IsRunning ?? false;
        Options = new OptionsViewModel(isRunning);
        ResultCard = new ResultViewModel(main, Options);
        Scan = new ScanViewModel(Options, isRunning);
        Run = run = new RunViewModel(main, Scan, Options, ResultCard);

        Scan.Opening += ResultCard.Clear;
        DefaultsCommand = new RelayCommand(RestoreDefaults, () => !IsRunning);

        foreach (var child in new ObservableObject[] { Scan, Options, Run, ResultCard })
            child.PropertyChanged += (_, e) =>
            {
                OnPropertyChanged(e.PropertyName);
                // state that combines scanning and running
                if (e.PropertyName is nameof(IsScanning) or nameof(IsRunning))
                {
                    OnPropertyChanged(nameof(IsBusy)); OnPropertyChanged(nameof(ShowSegments));
                    if (e.PropertyName == nameof(IsRunning)) OnPropertyChanged(nameof(ConvertLabel));
                }
            };
    }

    public ICommand DefaultsCommand { get; }

    private void RestoreDefaults()
    {
        Scan.CheckAllSilently();
        Options.RestoreDefaults();   // saved defaults; factory default: every content feature on (refreshes the scan counts)
    }

    public static string FormatDuration(double s) => s < 60 ? s.ToString("0.0", Loc.Culture) + "s" : $"{(int)(s / 60)}m {s % 60:00}s";

    // ------------------------------------------------------------------ combined state
    public bool IsBusy => IsScanning || IsRunning;
    public bool ShowSegments => !IsRunning && !IsScanning;
    public string ConvertLabel => IsRunning ? Loc.T("Q.Cancel") : Loc.T("Q.Convert");

    // ------------------------------------------------------------------ Scan
    public ObservableCollection<CategoryVm> Categories => Scan.Categories;
    public ObservableCollection<PluginGroupVm> PluginGroups => Scan.PluginGroups;
    public ObservableCollection<PluginChipVm> SkippedPlugins => Scan.SkippedPlugins;
    public bool HasSkipped => Scan.HasSkipped;
    public string SkippedText => Scan.SkippedText;
    public bool ShowSkipped { get => Scan.ShowSkipped; set => Scan.ShowSkipped = value; }
    public string? ContentsNotice => Scan.ContentsNotice;
    public bool HasContentsNotice => Scan.HasContentsNotice;
    public bool CanScanPluginFolder => Scan.CanScanPluginFolder;
    public string ScanPluginFolderLabel => Scan.ScanPluginFolderLabel;
    public ICommand ScanPluginFolderCommand => Scan.ScanPluginFolderCommand;
    public bool ScanCollapsed { get => Scan.ScanCollapsed; set => Scan.ScanCollapsed = value; }
    public bool ScanExpanded { get => Scan.ScanExpanded; set => Scan.ScanExpanded = value; }
    public bool ShowCategories => Scan.ShowCategories;
    public string ScanSummary => Scan.ScanSummary;
    public string InputPath => Scan.InputPath;
    public bool HasInput => Scan.HasInput;
    public bool IsScanning => Scan.IsScanning;
    public string? Status => Scan.Status;
    public bool CanBuildLoose => Scan.CanBuildLoose;
    public ICommand BuildLooseCommand => Scan.BuildLooseCommand;
    public bool HasCategories => Scan.HasCategories;
    public bool ShowDropZone => Scan.ShowDropZone;
    public int SelectedCount => Scan.SelectedCount;
    public string SelectedText => Scan.SelectedText;
    public string FoundText => Scan.FoundText;
    public bool? AllSelected { get => Scan.AllSelected; set => Scan.AllSelected = value; }
    public ICommand PickInputCommand => Scan.PickInputCommand;
    public ICommand RescanCommand => Scan.RescanCommand;
    public ICommand CancelScanCommand => Scan.CancelScanCommand;
    public ICommand OpenPathCommand => Scan.OpenPathCommand;
    public ICommand OpenSourceCommand => Scan.OpenSourceCommand;
    public ICommand ExpandAllCommand => Scan.ExpandAllCommand;
    public ICommand CollapseAllCommand => Scan.CollapseAllCommand;
    public double ScanProgress => Scan.ScanProgress;
    public string ScanPercentText => Scan.ScanPercentText;
    public string ScanStage => Scan.ScanStage;
    public int ExcludedCount => Scan.ExcludedCount;
    public bool HasExcluded => Scan.HasExcluded;
    public ICommand ToggleExcludeCommand => Scan.ToggleExcludeCommand;
    public ICommand RestoreExcludedCommand => Scan.RestoreExcludedCommand;
    public Task OpenInputAsync(string path) => Scan.OpenInputAsync(path);
    public void CancelScan() => Scan.CancelScan();

    // ------------------------------------------------------------------ Options
    public List<FeatureGroupVm> FeatureGroups => Options.FeatureGroups;
    public FeatureVm FeatureOf(ConvertFeature f) => Options.FeatureOf(f);
    public bool AllFeaturesOn => Options.AllFeaturesOn;
    public string FeaturesSummary => Options.FeaturesSummary;
    public string AllFeaturesLabel => Options.AllFeaturesLabel;
    public bool FixKnownBugs { get => Options.FixKnownBugs; set => Options.FixKnownBugs = value; }
    public bool SanitizePack { get => Options.SanitizePack; set => Options.SanitizePack = value; }
    public bool ZipOutput { get => Options.ZipOutput; set => Options.ZipOutput = value; }
    public ConflictMode Conflict { get => Options.Conflict; set => Options.Conflict = value; }
    public PlainPackMode PlainPack { get => Options.PlainPack; set => Options.PlainPack = value; }
    public bool OptionsOpen { get => Options.OptionsOpen; set => Options.OptionsOpen = value; }
    public string OutputDir { get => Options.OutputDir; set => Options.OutputDir = value; }
    public ICommand PickOutputCommand => Options.PickOutputCommand;
    public ICommand ToggleAllFeaturesCommand => Options.ToggleAllFeaturesCommand;
    public ICommand OpenDocsCommand => Options.OpenDocsCommand;
    public ConvertOptions BuildOptions() => Options.BuildOptions(Scan);

    // ------------------------------------------------------------------ Run
    public bool IsRunning => Run.IsRunning;
    public double Progress => Run.Progress;
    public string ProgressText => Run.ProgressText;
    public string Stage => Run.Stage;
    public BulkObservableCollection<LogLine> Log => Run.Log;
    public bool IsLogOpen { get => Run.IsLogOpen; set => Run.IsLogOpen = value; }
    public bool HasLog => Run.HasLog;
    public int LogWarnings => Run.LogWarnings;
    public int LogErrors => Run.LogErrors;
    public ICommand ConvertCommand => Run.ConvertCommand;
    public ICommand ToggleLogCommand => Run.ToggleLogCommand;
    public ICommand ClearLogCommand => Run.ClearLogCommand;
    public ICommand CopyLogCommand => Run.CopyLogCommand;
    public Task<RunResult?> RunConversionAsync() => Run.RunConversionAsync();

    // ------------------------------------------------------------------ Result
    public ResultVm? Result => ResultCard.Result;
    public bool HasResult => ResultCard.HasResult;
    public ICommand OpenOutputCommand => ResultCard.OpenOutputCommand;
    public ICommand GoCheckCommand => ResultCard.GoCheckCommand;
    public ICommand GoPushCommand => ResultCard.GoPushCommand;
    public ICommand DismissResultCommand => ResultCard.DismissResultCommand;
}
