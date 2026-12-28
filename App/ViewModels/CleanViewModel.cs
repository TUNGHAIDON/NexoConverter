using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.VisualBasic.FileIO;
using NexoConverter.App.Controls;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using NexoConverter.Core;

namespace NexoConverter.App.ViewModels;

/// <summary>One thing the Clean-up page can remove.</summary>
public sealed class CleanItem : ObservableObject
{
    /// <summary>Text key: Cl.&lt;Id&gt; (title) and Cl.&lt;Id&gt;.Sub (what it is).</summary>
    public required string Id { get; init; }
    public required string Icon { get; init; }
    /// <summary>Folder or file shown to the user; also what "Open folder" opens.</summary>
    public string? Path { get; init; }
    public required Func<(int Count, long Bytes)> Measure { get; init; }
    public required Action Clean { get; init; }

    public ImageSource? Image => PixelIcons.Pick(Icon);
    public string Title => Loc.T("Cl." + Id);
    public string Sub => Loc.T("Cl." + Id + ".Sub");

    private bool _checked;
    public bool IsChecked { get => _checked; set => Set(ref _checked, value); }
    private int _count;
    public int Count { get => _count; private set => Set(ref _count, value); }
    public long Bytes { get; private set; }
    public string SizeText => Bytes > 0 ? Loc.F("Cl.Size", Count, AppServices.FormatBytes(Bytes)) : Loc.F("Cl.Entries", Count);

    public void Set((int Count, long Bytes) m) { Bytes = m.Bytes; Count = m.Count; OnPropertyChanged(nameof(SizeText)); }
}

/// <summary>Clean-up page: old conversions, history, logs, backups and downloads. User files go to the recycle bin.</summary>
public sealed class CleanViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    public ObservableCollection<CleanItem> Items { get; } = new();
    /// <summary>The list below the clean-up items.</summary>
    public HistoryViewModel History => _main.History;

    public CleanViewModel(MainViewModel main)
    {
        _main = main;
        RefreshCommand = new AsyncCommand(RefreshAsync, () => !IsBusy);
        CleanCommand = new AsyncCommand(CleanAsync, () => !IsBusy && Items.Any(i => i.IsChecked));
        OpenCommand = new RelayCommand(p => { if (p is CleanItem i) AppServices.OpenFolder(i.Path); });
        Loc.LanguageChanged += () => { foreach (var i in Items) i.RaiseAll(); RaiseAll(); };
    }

    public ICommand RefreshCommand { get; }
    public ICommand CleanCommand { get; }
    public ICommand OpenCommand { get; }

    private bool _busy;
    public bool IsBusy { get => _busy; private set { if (Set(ref _busy, value)) CommandManager.InvalidateRequerySuggested(); } }
    private bool _scanned;
    public bool IsEmpty => _scanned && Items.Count == 0;
    public string TotalText => Loc.F("Cl.Total", AppServices.FormatBytes(Items.Sum(i => i.Bytes)));

    private static readonly EnumerationOptions Deep = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };

    private static (int, long) Measure(IEnumerable<string> paths)
    {
        int n = 0; long b = 0;
        foreach (var p in paths)
            foreach (var f in File.Exists(p) ? new[] { p } : Directory.Exists(p) ? Directory.EnumerateFiles(p, "*", Deep) : Array.Empty<string>())
                try { b += new FileInfo(f).Length; n++; } catch (IOException) { }
        return (n, b);
    }

    /// <summary>Temp folders of runs that crashed; a run that is still going has touched its folder recently.</summary>
    private static List<string> TempLeftovers()
    {
        var temp = new DirectoryInfo(Path.GetTempPath());
        return new[] { "nexoconv-*", "NexoConverter-update*", "NexoConverter-debug-*", "nexoconverter-update-*.cmd" }
            .SelectMany(p => temp.EnumerateFileSystemInfos(p)).Where(f => f.LastWriteTime < DateTime.Now.AddHours(-12))
            .Select(f => f.FullName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static CleanItem Folders(string id, string icon, bool on, string open, Func<IEnumerable<string>> paths) => new()
    {
        Id = id, Icon = icon, Path = open, IsChecked = on, Measure = () => Measure(paths()), Clean = () => { foreach (var p in paths().ToList()) Delete(p); },
    };

    private static void Delete(string p)
    {
        if (File.Exists(p)) File.Delete(p);
        else if (Directory.Exists(p)) Directory.Delete(p, true);
    }

    private IEnumerable<CleanItem> Candidates()
    {
        string data = SettingsService.Dir, utils = Path.Combine(data, "utilities"), reference = ReferenceViewModel.ReferenceDir;
        yield return Folders("Temp", "block", true, Path.GetTempPath(), TempLeftovers);
        yield return Folders("Logs", "book", true, Path.Combine(data, "logs"), () => new[] { Path.Combine(data, "logs") });
        yield return new CleanItem
        {
            Id = "History", Icon = "painting", Measure = () => (SettingsService.Current.History.Count, 0),
            Clean = () => Application.Current.Dispatcher.Invoke(_main.History.Clear),
        };
        var outputs = SettingsService.Current.History.Select(h => h.OutputNexo)
            .Append(SettingsService.Current.LastOutputDir is { Length: > 0 } o ? Path.Combine(o, "Nexo") : "")
            .Where(p => p.Length > 0).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists);
        foreach (var nexo in outputs)
            yield return new CleanItem
            {
                Id = "Output", Icon = "chest", Path = nexo,
                Measure = () => Measure(OutputCleaner.AppFiles(nexo).Select(rel => Path.Combine(nexo, rel))),
                Clean = () =>
                {
                    if (OutputCleaner.MoveOut(nexo) is { } trash)
                        FileSystem.DeleteDirectory(trash, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                },
            };
        yield return Folders("Backup", "saddle", false, Path.Combine(utils, "backup"), () => new[] { Path.Combine(utils, "backup") });
        yield return Folders("Downloads", "bundle", false, utils, () => new[] { "packsquash", "text-effects", "tmp" }.Select(d => Path.Combine(utils, d)));
        yield return Folders("Reference", "java", false, reference, () => new[] { reference });
    }

    public async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            var kept = Items.ToDictionary(i => i.Id + i.Path, i => i.IsChecked);
            var all = Candidates().ToList();
            var sizes = await Task.Run(() => all.Select(i => { try { return i.Measure(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (0, 0L); } }).ToList());
            Items.Clear();
            for (int i = 0; i < all.Count; i++)
            {
                if (sizes[i].Item1 == 0) continue;
                all[i].Set(sizes[i]);
                if (kept.TryGetValue(all[i].Id + all[i].Path, out var on)) all[i].IsChecked = on;
                Items.Add(all[i]);
            }
            _scanned = true;
        }
        finally { IsBusy = false; }
        OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(TotalText));
    }

    private async Task CleanAsync()
    {
        if (_main.IsWorking)
        {
            AppServices.Notify(Loc.T("Cl.Busy"));
            return;
        }
        var chosen = Items.Where(i => i.IsChecked).ToList();
        var msg = Loc.F("Cl.Confirm", string.Join("\n", chosen.Select(i => "• " + i.Title + " · " + i.SizeText + (i.Id == "Output" ? "\n   " + i.Path : ""))));
        if (MessageBox.Show(msg, "Nexo Converter", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        IsBusy = true;
        var failed = new List<string>();
        await Task.Run(() =>
        {
            foreach (var i in chosen)
                try { i.Clean(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException) { failed.Add(i.Title + ": " + e.Message); }
        });
        IsBusy = false;
        foreach (var i in chosen) i.IsChecked = false;
        await RefreshAsync();
        if (failed.Count > 0) AppServices.ReportError(new IOException(string.Join("\n", failed)));
        else AppServices.Notify(Loc.T("Cl.Done"));
    }
}
