using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using Microsoft.Win32;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using NexoConverter.Core;

namespace NexoConverter.App.ViewModels;

public enum PushStatus { Pending, Uploading, Done, Merged, Failed }

public sealed class PushFileVm : ObservableObject
{
    public required string Rel { get; init; }
    public required string Local { get; init; }
    public long Size { get; init; }
    public string SizeText => AppServices.FormatBytes(Size);
    private bool _checked = true;
    public bool IsChecked { get => _checked; set { if (Set(ref _checked, value)) Changed?.Invoke(); } }
    private PushStatus _status;
    public PushStatus Status { get => _status; set { if (Set(ref _status, value)) { OnPropertyChanged(nameof(StatusText)); OnPropertyChanged(nameof(StatusKey)); } } }
    public string StatusKey => Status.ToString();
    public string StatusText => Loc.T("P.Status." + Status);
    private string? _message;
    public string? Message { get => _message; set => Set(ref _message, value); }
    public event Action? Changed;
}

public sealed class PushViewModel : ObservableObject
{
    private CancellationTokenSource? _cts;
    public ObservableCollection<NixSite> Sites { get; } = new();
    public BulkObservableCollection<PushFileVm> Files { get; } = new();

    public PushViewModel()
    {
        var s = SettingsService.Current;
        _remote = s.RemoteBasePath;
        _merge = s.MergeConverterYml;
        LoadSitesCommand = new AsyncCommand(LoadSitesAsync, () => !IsUploading);
        UseLastRunCommand = new RelayCommand(UseLastRun, () => !IsUploading);
        PickLocalCommand = new AsyncCommand(PickLocalAsync, () => !IsUploading);
        UploadCommand = new AsyncCommand(() => UploadAsync(false), () => !IsUploading && SelectedSite != null && Files.Any(f => f.IsChecked));
        RetryCommand = new AsyncCommand(() => UploadAsync(true), () => !IsUploading && SelectedSite != null && Files.Any(f => f.Status == PushStatus.Failed));
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsUploading);
        OpenLocalCommand = new RelayCommand(() => AppServices.OpenFolder(LocalFolder));
        Loc.LanguageChanged += () => { RaiseAll(); foreach (var f in Files) f.RaiseAll(); };
        UseLastRun();
    }

    public string NixPath => SettingsService.Current.NixScpPath;
    public bool NixExists => File.Exists(NixPath);

    private NixSite? _site;
    public NixSite? SelectedSite
    {
        get => _site;
        set { if (Set(ref _site, value)) { if (value != null) { SettingsService.Current.LastSite = value.Name; SettingsService.Save(); } CommandManager.InvalidateRequerySuggested(); } }
    }

    private string _remote;
    public string RemoteBase { get => _remote; set { if (Set(ref _remote, value)) { SettingsService.Current.RemoteBasePath = value; SettingsService.Save(); } } }

    private bool _merge;
    public bool MergeConverterYml { get => _merge; set { if (Set(ref _merge, value)) { SettingsService.Current.MergeConverterYml = value; SettingsService.Save(); } } }

    private string _local = "";
    public string LocalFolder { get => _local; private set => Set(ref _local, value); }

    private bool _uploading;
    public bool IsUploading { get => _uploading; private set { if (Set(ref _uploading, value)) CommandManager.InvalidateRequerySuggested(); } }

    private double _progress;
    public double Progress { get => _progress; private set => Set(ref _progress, value); }

    private string? _summary;
    public string? Summary { get => _summary; private set => Set(ref _summary, value); }
    private string? _finished;
    /// <summary>Big "upload finished" banner text (null while idle / uploading).</summary>
    public string? FinishedText { get => _finished; private set => Set(ref _finished, value); }
    private bool _finishedErr;
    public bool FinishedWithErrors { get => _finishedErr; private set => Set(ref _finishedErr, value); }
    private string? _siteStatus;
    public string? SiteStatus { get => _siteStatus; private set => Set(ref _siteStatus, value); }
    private bool _siteError;
    public bool SiteError { get => _siteError; private set => Set(ref _siteError, value); }

    public bool HasFiles => Files.Count > 0;
    public string FilesText => Loc.F("P.Files", Files.Count(f => f.IsChecked), Files.Count, AppServices.FormatBytes(Files.Where(f => f.IsChecked).Sum(f => f.Size)));

    public bool? AllChecked
    {
        get => Files.Count == 0 ? false : Files.All(f => f.IsChecked) ? true : Files.All(f => !f.IsChecked) ? false : null;
        set
        {
            bool v = value != false && AllChecked != true;
            if (value == true) v = true;
            _suspend = true;
            foreach (var f in Files) f.IsChecked = v;
            _suspend = false;
            FilesChanged();
        }
    }

    public ICommand LoadSitesCommand { get; }
    public ICommand UseLastRunCommand { get; }
    public ICommand PickLocalCommand { get; }
    public ICommand UploadCommand { get; }
    public ICommand RetryCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand OpenLocalCommand { get; }

    public void RefreshNix() { OnPropertyChanged(nameof(NixPath)); OnPropertyChanged(nameof(NixExists)); }

    public async Task LoadSitesAsync()
    {
        RefreshNix();
        SiteError = false;
        if (!NixExists) { SiteStatus = Loc.T("P.ExeMissing"); SiteError = true; return; }
        try
        {
            var client = new NixScpClient(NixPath);
            var sites = await client.ListSitesAsync(CancellationToken.None);
            Sites.Clear();
            foreach (var s in sites) Sites.Add(s);
            SelectedSite = Sites.FirstOrDefault(s => s.Name == SettingsService.Current.LastSite) ?? Sites.FirstOrDefault();
            SiteStatus = Loc.F("P.SitesLoaded", Sites.Count);
        }
        catch (Exception e) { SiteStatus = e.Message; SiteError = true; }
    }

    /// <summary>Called after a conversion: offers exactly the files that run produced.</summary>
    public void UseRun(HistoryEntry h)
    {
        if (!Directory.Exists(h.OutputNexo)) return;
        LocalFolder = h.OutputNexo;
        SetFiles(h.ProducedFiles.Select(r => (r, Path.Combine(h.OutputNexo, r.Replace('/', Path.DirectorySeparatorChar)))));
    }

    private void UseLastRun()
    {
        var h = SettingsService.Current.History.FirstOrDefault(x => x.Status == "ok" && x.ProducedFiles.Count > 0 && Directory.Exists(x.OutputNexo));
        if (h != null) UseRun(h);
    }

    private async Task PickLocalAsync()
    {
        var d = new OpenFolderDialog { Title = Loc.T("P.Local") };
        if (Directory.Exists(LocalFolder)) d.InitialDirectory = LocalFolder;
        if (d.ShowDialog() != true) return;
        var dir = d.FolderName;
        LocalFolder = dir;
        // .nexoconverter/ is the app's own metadata (manifest), never uploaded to the server
        var files = await Task.Run(() => FileUtil.WalkFiles(dir).Select(f => (Rel: FileUtil.Rel(dir, f), f))
            .Where(x => !OutputManifest.IsAppMetadata(x.Rel)).ToList());
        SetFiles(files);
    }

    private bool _suspend;
    private void SetFiles(IEnumerable<(string Rel, string Local)> files)
    {
        var list = new List<PushFileVm>();
        foreach (var (rel, local) in files)
        {
            long size = 0;
            try { size = new FileInfo(local).Length; } catch { continue; }
            var vm = new PushFileVm { Rel = rel, Local = local, Size = size };
            vm.Changed += FilesChanged;
            list.Add(vm);
        }
        list.Sort((a, b) => string.CompareOrdinal(a.Rel, b.Rel));
        Files.ReplaceAll(list);
        Summary = null; Progress = 0;
        FilesChanged();
        OnPropertyChanged(nameof(HasFiles));
    }

    private void FilesChanged()
    {
        if (_suspend) return;
        OnPropertyChanged(nameof(FilesText));
        OnPropertyChanged(nameof(AllChecked));
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task UploadAsync(bool retryOnly)
    {
        if (SelectedSite == null) { AppServices.Notify(Loc.T("P.NoSite")); return; }
        if (!NixExists) { AppServices.Notify(Loc.T("P.ExeMissing")); return; }
        var site = SelectedSite.Name;
        var client = new NixScpClient(NixPath);
        var baseRemote = (RemoteBase ?? "").TrimEnd('/');
        var todo = Files.Where(f => retryOnly ? f.Status == PushStatus.Failed : f.IsChecked).ToList();
        if (todo.Count == 0) return;
        foreach (var f in todo) { f.Status = PushStatus.Pending; f.Message = null; }
        var cts = _cts = new CancellationTokenSource();
        IsUploading = true; Progress = 0; Summary = null; FinishedText = null; FinishedWithErrors = false;
        int done = 0;
        bool merge = MergeConverterYml;
        var gate = new SemaphoreSlim(3);
        try
        {
            var tasks = todo.Select(async f =>
            {
                await gate.WaitAsync(cts.Token);
                try
                {
                    f.Status = PushStatus.Uploading;
                    var remote = baseRemote + "/" + f.Rel;
                    string local = f.Local;
                    string? temp = null;
                    bool merged = false;
                    try
                    {
                        if (merge && f.Rel.Equals("converter.yml", StringComparison.OrdinalIgnoreCase))
                        {
                            var dl = Path.Combine(Path.GetTempPath(), "nexoconv-remote-" + Guid.NewGuid().ToString("N")[..8] + ".yml");
                            var get = await client.GetAsync(site, remote, dl, cts.Token);
                            if (get.Ok && File.Exists(dl))
                            {
                                var remoteText = FileUtil.ReadText(dl);
                                var (text, changed) = await Task.Run(() => ConverterYmlMerger.Merge(remoteText, f.Local));
                                temp = dl;
                                File.WriteAllText(temp, text, FileUtil.Utf8NoBom);
                                local = temp;
                                merged = true;
                                f.Message = $"+{changed} changedItemIds";
                            }
                            else try { File.Delete(dl); } catch { }
                        }
                        var r = await client.PutAsync(site, local, remote, cts.Token);
                        if (r.Ok) f.Status = merged ? PushStatus.Merged : PushStatus.Done;
                        else { f.Status = PushStatus.Failed; f.Message = r.Message; }
                    }
                    finally { if (temp != null) try { File.Delete(temp); } catch { } }
                }
                catch (OperationCanceledException) { f.Status = PushStatus.Pending; }
                catch (Exception e) { f.Status = PushStatus.Failed; f.Message = e.Message; }
                finally
                {
                    gate.Release();
                    Progress = (double)Interlocked.Increment(ref done) / todo.Count;
                }
            }).ToList();
            try { await Task.WhenAll(tasks); } catch (OperationCanceledException) { }
        }
        finally
        {
            IsUploading = false;
            int ok = todo.Count(f => f.Status is PushStatus.Done or PushStatus.Merged);
            int failed = todo.Count(f => f.Status == PushStatus.Failed);
            Summary = Loc.F("P.Done", ok, failed);
            bool cancelled = cts.IsCancellationRequested;
            FinishedWithErrors = failed > 0 || cancelled;
            FinishedText = cancelled ? Loc.F("P.Cancelled", ok, todo.Count)
                : failed > 0 ? Loc.F("P.FinishedErrors", ok, failed)
                : Loc.F("P.Finished", ok);
            if (FinishedWithErrors) AppServices.Toast?.Invoke(FinishedText, true); else AppServices.Notify(FinishedText);
            CommandManager.InvalidateRequerySuggested();
        }
    }
}
