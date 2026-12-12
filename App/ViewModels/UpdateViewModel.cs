using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using QRCoder;

namespace NexoConverter.App.ViewModels;
public sealed class UpdateViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private AppSettings S => SettingsService.Current;
    private UpdateInfo? _info;

    public UpdateViewModel(MainViewModel main)
    {
        _main = main;
        CheckCommand = new AsyncCommand(() => CheckAsync(silent: false), () => !IsChecking);
        UpdateCommand = new AsyncCommand(RunUpdateAsync, () => !IsDownloading);
        OpenNotesCommand = new RelayCommand(() =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ReleaseUrl!) { UseShellExecute = true }); } catch { }
        }, () => ReleaseUrl != null);
        ShowDialogCommand = new RelayCommand(() => IsDialogOpen = true, () => IsAvailable);
        LaterCommand = new RelayCommand(() => IsDialogOpen = false, () => !IsDownloading);
        Loc.LanguageChanged += () =>
        {
            OnPropertyChanged(nameof(CardTitle)); OnPropertyChanged(nameof(ButtonText)); OnPropertyChanged(nameof(CurrentLine));
            BuildNotes(); RefreshStatus();
        };
    }

    // ------------------------------------------------------------------ in-app "new version" dialog
    private bool _dialog;
    /// <summary>The update dialog (summary of the release notes + download progress).</summary>
    public bool IsDialogOpen { get => _dialog; set { if (Set(ref _dialog, value)) CommandManager.InvalidateRequerySuggested(); } }
    public ICommand ShowDialogCommand { get; }
    public ICommand LaterCommand { get; }
    public string CurrentLine => Loc.F("Upd.YouHave", CurrentVersion);
    public System.Collections.ObjectModel.ObservableCollection<ReleaseNoteLine> Notes { get; } = new();
    public bool HasNotes => Notes.Count > 0;
    public string ProgressText => $"{(int)Math.Round(Progress * 100)}%";

    private string? _body;
    private void BuildNotes()
    {
        Notes.Clear();
        foreach (var l in ReleaseNotes.Summarize(_body, Loc.I.Language)) Notes.Add(l);
        OnPropertyChanged(nameof(HasNotes));
    }

    public string CurrentVersion => MainViewModel.AppVersion;
    public string CurrentVersionDisplay => MainViewModel.AppVersionDisplay;
    public bool AutoCheck { get => S.AutoCheckUpdates; set { S.AutoCheckUpdates = value; SettingsService.Save(); OnPropertyChanged(); } }
    public bool AutoInstall
    {
        get => S.AutoInstallUpdates;
        set
        {
            S.AutoInstallUpdates = value; SettingsService.Save(); OnPropertyChanged();
            if (value && IsAvailable && !IsReady && !IsDownloading) _ = DownloadAsync(silent: true);
        }
    }

    private bool _checking;
    public bool IsChecking { get => _checking; private set { if (Set(ref _checking, value)) CommandManager.InvalidateRequerySuggested(); } }

    private bool _available;
    /// <summary>A newer release exists (drives the sidebar card).</summary>
    public bool IsAvailable { get => _available; private set => Set(ref _available, value); }

    private string _newVersion = "";
    public string NewVersion { get => _newVersion; private set { if (Set(ref _newVersion, value)) { OnPropertyChanged(nameof(CardTitle)); OnPropertyChanged(nameof(DialogTitle)); } } }
    public string CardTitle => Loc.F("Upd.NewVersion", NewVersion);
    public string DialogTitle => Loc.F("Upd.Available", NewVersion);

    private bool _downloading;
    public bool IsDownloading { get => _downloading; private set { if (Set(ref _downloading, value)) { OnPropertyChanged(nameof(ButtonText)); OnPropertyChanged(nameof(DialogButtonText)); CommandManager.InvalidateRequerySuggested(); } } }

    private double _progress;
    public double Progress { get => _progress; private set { if (Set(ref _progress, value)) { OnPropertyChanged(nameof(ButtonText)); OnPropertyChanged(nameof(ProgressText)); } } }

    private string? _downloaded;
    public bool IsReady => _downloaded != null;

    public string ButtonText =>
        IsDownloading ? Loc.F("Upd.Downloading", (int)Math.Round(Progress * 100)) :
        IsReady ? Loc.T("Upd.Restart") : Loc.T("Upd.Update");

    public string DialogButtonText =>
        IsDownloading ? Loc.T("Upd.DownloadingShort") : IsReady ? Loc.T("Upd.Restart") : Loc.T("Upd.Now");

    private string? _releaseUrl;
    public string? ReleaseUrl { get => _releaseUrl; private set { if (Set(ref _releaseUrl, value)) CommandManager.InvalidateRequerySuggested(); } }

    // settings-page status line
    private string _statusKey = ""; private object? _statusArg;
    private bool _statusError;
    public bool StatusIsError { get => _statusError; private set => Set(ref _statusError, value); }
    public string StatusText => _statusKey == "" ? "" : Loc.F(_statusKey, _statusArg);
    private void SetStatus(string key, object? arg = null, bool error = false)
    {
        _statusKey = key; _statusArg = arg; StatusIsError = error; OnPropertyChanged(nameof(StatusText));
    }
    private void RefreshStatus() => OnPropertyChanged(nameof(StatusText));

    public ICommand CheckCommand { get; }
    public ICommand UpdateCommand { get; }
    public ICommand OpenNotesCommand { get; }

    private bool Busy => _main.Quick.IsRunning || _main.Push.IsUploading;

    /// <summary>Startup: background check when enabled and the last check is older than 6 hours.</summary>
    public void StartupCheck()
    {
        if (!S.AutoCheckUpdates) return;
        if (S.LastUpdateCheck is { } last && DateTime.Now - last < TimeSpan.FromHours(6)) return;
        _ = CheckAsync(silent: true);
    }

    public async Task CheckAsync(bool silent)
    {
        if (IsChecking) return;
        IsChecking = true;
        if (!silent) SetStatus("Upd.Checking");
        try
        {
            var info = await UpdateService.GetLatestAsync();
            S.LastUpdateCheck = DateTime.Now; SettingsService.Save();
            if (info == null) { SetStatus("Upd.UpToDate", CurrentVersion); return; }
            ReleaseUrl = info.HtmlUrl;
            if (!UpdateService.IsNewer(info, CurrentVersion)) { SetStatus("Upd.UpToDate", CurrentVersion); return; }
            _info = info;
            NewVersion = info.VersionText;
            _body = info.Body;
            BuildNotes();
            IsAvailable = true;
            // show the summary once per start (unless an update is installed silently)
            if (!S.AutoInstallUpdates && !Busy) IsDialogOpen = true;
            SetStatus("Upd.Available", NewVersion);
            UpdateService.Log($"update available: {info.Tag} (asset {info.AssetName ?? "none"})");
            if (S.AutoInstallUpdates && !IsReady) _ = DownloadAsync(silent: true);
        }
        catch (Exception e)
        {
            UpdateService.Log("check failed: " + e.Message);
            if (!silent) SetStatus("Upd.Error", e.Message, error: true);
        }
        finally { IsChecking = false; }
    }

    private async Task<bool> DownloadAsync(bool silent)
    {
        if (_info == null || IsDownloading) return false;
        IsDownloading = true; Progress = 0;
        try
        {
            var p = new Progress<double>(f => Progress = f);
            _downloaded = await UpdateService.DownloadAsync(_info, p);
            OnPropertyChanged(nameof(IsReady)); OnPropertyChanged(nameof(ButtonText)); OnPropertyChanged(nameof(DialogButtonText));
            if (silent) SetStatus("Upd.Ready", NewVersion);
            return true;
        }
        catch (Exception e)
        {
            UpdateService.Log("download failed: " + e.Message);
            if (!silent) AppServices.Toast?.Invoke(Loc.F("Upd.DownloadFailed", e.Message), true);
            return false;
        }
        finally { IsDownloading = false; }
    }

    private async Task RunUpdateAsync()
    {
        if (Busy) { AppServices.Toast?.Invoke(Loc.T("Upd.Busy"), true); return; }
        if (!IsReady && !await DownloadAsync(silent: false)) return;
        if (Busy) { AppServices.Toast?.Invoke(Loc.T("Upd.Busy"), true); return; }
        try
        {
            if (_info is { Portable: true })
                UpdateService.StartPortableSwap(_downloaded!, _info);   // waits for this process, swaps the exe, relaunches
            else
                UpdateService.StartInstaller(_downloaded!);
            Application.Current.Shutdown();
        }
        catch (Exception e) { AppServices.ReportError(e); }
    }

    /// <summary>Snapshot mode only: pretend a newer release exists.</summary>
    internal void FakeAvailable(string version, bool ready = false, string? body = null, double progress = -1)
    {
        NewVersion = version; IsAvailable = true; ReleaseUrl = $"https://github.com/{UpdateService.Repo}/releases";
        _body = body; BuildNotes();
        if (body != null) IsDialogOpen = true;
        IsDownloading = progress >= 0; Progress = Math.Max(0, progress);
        SetStatus("Upd.Available", version);
        _downloaded = ready ? "fake" : null;
        OnPropertyChanged(nameof(IsReady)); OnPropertyChanged(nameof(ButtonText));
    }
}
