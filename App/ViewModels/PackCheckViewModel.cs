using System.IO;
using System.Windows.Input;
using Microsoft.Win32;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using NexoConverter.Core;

namespace NexoConverter.App.ViewModels;

public sealed class IssueHeaderRow
{
    public IssueSeverity Severity { get; init; }
    public string Title { get; init; } = "";
    public int Count { get; init; }
}

public sealed class IssueRow
{
    public required PackIssue Issue { get; init; }
    public IssueSeverity Severity => Issue.Severity;
    public string RelPath => Issue.RelPath;
    public string Message => Issue.Message(Loc.I.Language);
    public string Code => Issue.Code;
    public bool Fixable => Issue.Fixable;
    public string Glyph => Issue.Severity switch { IssueSeverity.Error => "", IssueSeverity.Warning => "", _ => "" };
}

/// <summary>One line of the "what the app can fix" list.</summary>
public sealed record FixInfo(string Text, string Where);
public sealed record FixGroup(string Title, IReadOnlyList<FixInfo> Items);

public sealed class PackCheckViewModel : ObservableObject
{
    // the folder tab and the "server's Minecraft" tab each keep their own result
    private ValidationReport? _folderReport, _clientReport;
    private ValidationReport? _report => IsClient ? _clientReport : _folderReport;
    private CancellationTokenSource? _cts;
    public BulkObservableCollection<object> Rows { get; } = new();

    public PackCheckViewModel()
    {
        var last = SettingsService.Current.History.FirstOrDefault(h => Directory.Exists(h.OutputNexo));
        _folder = last?.OutputNexo ?? "";
        Log = new ServerLogViewModel(() => Folder);
        BrowseCommand = new RelayCommand(Browse, () => !IsBusy);
        ValidateCommand = new AsyncCommand(ValidateAsync, () => !IsBusy && Directory.Exists(Folder));
        FixCommand = new AsyncCommand(p => FixAsync(p as IssueRow), _ => !IsBusy);
        FixAllCommand = new AsyncCommand(() => FixAsync(null), () => !IsBusy && FixableCount > 0);
        FixListCommand = new RelayCommand(() => IsFixListOpen = !IsFixListOpen);
        OpenFileCommand = new RelayCommand(p => { if (p is IssueRow r) AppServices.OpenFile(r.Issue.FilePath); });
        RevealCommand = new RelayCommand(p => { if (p is IssueRow r) AppServices.OpenFolder(r.Issue.FilePath); });
        OpenFolderCommand = new RelayCommand(() => AppServices.OpenFolder(Folder));
        BrowseJarCommand = new RelayCommand(() =>
        {
            var d = new OpenFileDialog { Filter = "Minecraft server jar|*.jar" };
            if (d.ShowDialog() != true) return;
            string? v = null;
            try { v = MinecraftClientJar.Version(d.FileName); } catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException) { }
            if (v == null) { AppServices.Notify(Loc.T("C.ServerJarBad")); return; }
            ServerJar = d.FileName;
        }, () => !IsBusy);
        ClientZipCommand = new AsyncCommand(async () =>
        {
            var d = new OpenFileDialog { Filter = "pack.zip|*.zip" };
            if (d.ShowDialog() == true) await CheckClientAsync(d.FileName);
        }, () => !IsBusy);
        ClientServerCommand = new AsyncCommand(async () =>
        {
            if (Log.SelectedSite == null) await Log.LoadSitesAsync();
            if (Log.SelectedSite == null) { AppServices.Notify(Loc.T("P.NoSite")); return; }
            var local = Path.Combine(SettingsService.Dir, "logs", "pack.zip");
            var remote = (SettingsService.Current.RemoteBasePath ?? "/plugins/Nexo").TrimEnd('/') + "/pack/pack.zip";
            IsBusy = true;
            try { await new NixScpClient(Log.NixPath).FetchLogAsync(Log.SelectedSite.Name, local, CancellationToken.None, remote); }
            catch (Exception e) { AppServices.Notify(e.Message); return; }
            finally { IsBusy = false; }
            await CheckClientAsync(local);
        }, () => !IsBusy);
        Loc.LanguageChanged += () => { RaiseAll(); Rebuild(); };
    }

    // ------------------------------------------------------------------ pack.zip against the server's Minecraft version
    /// <summary>Client jars downloaded for server versions (MinecraftClientJar).</summary>
    public static string ClientJarCache => Path.Combine(ReferenceViewModel.ReferenceDir, "minecraft");
    /// <summary>Client jar of the chosen server jar's version (full vanilla item definitions for a conversion), or null.</summary>
    public static async Task<string?> VanillaJarAsync(ILog log, CancellationToken ct)
    {
        if (SettingsService.Current.ServerJarPath is not { } serverJar || !File.Exists(serverJar)) return null;
        try { return await MinecraftClientJar.EnsureAsync(serverJar, ClientJarCache, log, ct); }
        catch (Exception e) when (e is not OperationCanceledException) { log.Warn("Server jar " + Path.GetFileName(serverJar) + ": " + e.Message); return null; }
    }
    /// <summary>Server jar players join (remembered): its version.json picks the client jar the pack is checked against.</summary>
    public string ServerJar
    {
        get => SettingsService.Current.ServerJarPath ?? "";
        set { SettingsService.Current.ServerJarPath = value; SettingsService.Save(); OnPropertyChanged(); OnPropertyChanged(nameof(ServerJarVersion)); }
    }
    public string ServerJarVersion
    {
        get { try { return File.Exists(ServerJar) ? MinecraftClientJar.Version(ServerJar) ?? "" : ""; } catch { return ""; } }
    }
    /// <summary>Minecraft version of the last client check (summary names it) while the list shows one instead of a folder check.</summary>
    private string? _checkedJar;
    public ICommand BrowseJarCommand { get; }
    public ICommand ClientZipCommand { get; }
    public ICommand ClientServerCommand { get; }

    private async Task CheckClientAsync(string zip)
    {
        if (!File.Exists(ServerJar)) { AppServices.Notify(Loc.T("C.ClientNoJar")); return; }
        var serverJar = ServerJar;
        IsBusy = true;
        try
        {
            var jar = await MinecraftClientJar.EnsureAsync(serverJar, ClientJarCache, new ListLog(), CancellationToken.None);
            _clientReport = await Task.Run(() => ClientPackCheck.Check(zip, jar));
            _checkedJar = MinecraftClientJar.Version(jar);
        }
        catch (Exception e) { AppServices.Notify(e.Message); return; }
        finally { IsBusy = false; }
        Filter = "all";
        Rebuild();
        RaiseAll();
    }

    private string _folder;
    public string Folder { get => _folder; set { if (Set(ref _folder, value)) CommandManager.InvalidateRequerySuggested(); } }

    private bool _busy;
    public bool IsBusy { get => _busy; private set { if (Set(ref _busy, value)) CommandManager.InvalidateRequerySuggested(); } }

    /// <summary>Server log tab (folder tab = this view model).</summary>
    public ServerLogViewModel Log { get; }

    private string _tab = "folder";
    /// <summary>"folder" | "client" | "log".</summary>
    public string Tab
    {
        get => _tab;
        set
        {
            if (!Set(ref _tab, value)) return;
            IsFixListOpen = false;
            Rebuild();
            RaiseAll();
            if (value == "log" && Log.Sites.Count == 0 && File.Exists(Log.NixPath)) _ = Log.LoadSitesAsync();
        }
    }
    public bool IsClient => _tab == "client";
    public bool IsLog => _tab == "log";

    private bool _fixList;
    public bool IsFixListOpen { get => _fixList; set { if (Set(ref _fixList, value)) OnPropertyChanged(nameof(ShowResults)); } }
    public bool ShowResults => !IsLog && !IsFixListOpen;
    /// <summary>Every repair the app knows by category, readable before anything was scanned or converted.</summary>
    public IReadOnlyList<FixGroup> FixList => Fixups.Catalog().Select(f => f.Id).Concat(DiagText.ConverterFixes)
        .GroupBy(DiagText.FixCategory).OrderBy(g => Array.IndexOf(DiagText.FixCategories, g.Key))
        .Select(g => new FixGroup(DiagText.Get(Loc.I.Language, "fixcat." + g.Key), g
            .Select(id => (Auto: PackSanitizer.AutoFixIds.Contains(id), Id: id)).OrderByDescending(f => f.Auto)
            .Select(f => new FixInfo(DiagText.Get(Loc.I.Language, "fix." + f.Id), Loc.T(f.Auto ? "C.FixWhereAuto" : "C.FixWhereConvert"))).ToList())).ToList();

    private string _filter = "all";
    public string Filter { get => _filter; set { if (Set(ref _filter, value)) Rebuild(); } }

    public bool HasReport => _report != null;
    public int ErrorCount => _report?.Issues.Count(i => i.Severity == IssueSeverity.Error) ?? 0;
    public int WarningCount => _report?.Issues.Count(i => i.Severity == IssueSeverity.Warning) ?? 0;
    public int InfoCount => _report?.Issues.Count(i => i.Severity == IssueSeverity.Info) ?? 0;
    public int ProblemCount => ErrorCount + WarningCount;
    public int FixableCount => _report?.Issues.Count(i => i.Fixable) ?? 0;
    public string SummaryText => _report == null ? Loc.T(IsClient ? "C.ClientNotRun" : "C.NotRun")
        : IsClient ? Loc.F("C.ClientSummary", _report.ModelsChecked, _report.ItemConfigsChecked, _checkedJar)
        : Loc.F("C.Summary", _report.ModelsChecked, _report.ItemConfigsChecked, _report.PackCount);
    public bool IsClean => _report != null && _report.Issues.Count == 0;

    public ICommand BrowseCommand { get; }
    public ICommand ValidateCommand { get; }
    public ICommand FixCommand { get; }
    public ICommand FixAllCommand { get; }
    public ICommand FixListCommand { get; }
    public ICommand OpenFileCommand { get; }
    public ICommand RevealCommand { get; }
    public ICommand OpenFolderCommand { get; }

    private void Browse()
    {
        var d = new OpenFolderDialog { Title = Loc.T("C.Folder") };
        if (Directory.Exists(Folder)) d.InitialDirectory = Folder;
        if (d.ShowDialog() == true) Folder = d.FolderName;
    }

    public async Task ValidateAsync()
    {
        if (!Directory.Exists(Folder)) { AppServices.Notify(Loc.T("C.NoFolder")); return; }
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        IsBusy = true;
        try
        {
            var folder = Folder;
            _folderReport = await Task.Run(() => PackValidator.Validate(folder, cts.Token), cts.Token);
        }
        finally { IsBusy = false; }
        Rebuild();
        RaiseAll();
    }

    private async Task FixAsync(IssueRow? row)
    {
        if (_report == null) return;
        var dirs = row != null
            ? new[] { row.Issue.FixPackDir! }
            : _report.Issues.Where(i => i.Fixable).Select(i => i.FixPackDir!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        IsBusy = true;
        int n;
        try
        {
            n = await Task.Run(() =>
            {
                var log = new ListLog();
                int total = 0;
                foreach (var d in dirs) total += PackSanitizer.Sanitize(d, log);
                return total;
            });
        }
        finally { IsBusy = false; }
        AppServices.Notify(Loc.F("C.Fixed", n));
        await ValidateAsync();
    }

    private void Rebuild()
    {
        if (_report == null) { Rows.ReplaceAll(Array.Empty<object>()); return; }
        var list = new List<object>();
        foreach (var sev in new[] { IssueSeverity.Error, IssueSeverity.Warning, IssueSeverity.Info })
        {
            if (Filter != "all" && !Filter.Equals(sev.ToString(), StringComparison.OrdinalIgnoreCase)) continue;
            var items = _report.Issues.Where(i => i.Severity == sev).ToList();
            if (items.Count == 0) continue;
            list.Add(new IssueHeaderRow
            {
                Severity = sev, Count = items.Count,
                Title = Loc.T(sev switch { IssueSeverity.Error => "C.Errors", IssueSeverity.Warning => "C.Warnings", _ => "C.Infos" }),
            });
            list.AddRange(items.Select(i => new IssueRow { Issue = i }));
        }
        Rows.ReplaceAll(list);
    }

    private sealed class ListLog : ILog
    {
        public void Log(LogLevel level, string message) { }
    }
}
