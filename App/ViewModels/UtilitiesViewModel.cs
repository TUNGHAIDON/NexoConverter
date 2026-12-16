using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using NexoConverter.Core;

namespace NexoConverter.App.ViewModels;

/// <summary>
/// The Utilities page: Nexo extras (PackSquash, LobFile, Text Effects by Akis) installed into a local Nexo folder or
/// straight onto the server through NixSCP, plus the tool cards that used to be in Settings (NixSCP, Nexo plugin jar,
/// reference check, data folder) — those bind to <see cref="Settings"/> — and the conversion options card
/// (fixes &amp; cleanup, output, loose model folders), bound to <see cref="Options"/>.
/// </summary>
public sealed class UtilitiesViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private CancellationTokenSource? _cts;

    public SettingsViewModel Settings => _main.Settings;
    public PushViewModel Push => _main.Push;
    /// <summary>Conversion options shown on this page (fixes, cleanup, output, loose folders); shared with Quick convert.</summary>
    public OptionsViewModel Options => _main.Quick.Options;

    public UtilitiesViewModel(MainViewModel main)
    {
        _main = main;
        _local = SettingsService.Current.UtilityNexoFolder
                 ?? (SettingsService.Current.LastOutputDir is { } o ? Path.Combine(o, "Nexo") : "");
        _onServer = SettingsService.Current.UtilityOnServer;

        BrowseLocalCommand = new RelayCommand(() =>
        {
            var d = new OpenFolderDialog { Title = Loc.T("U.PickNexo") };
            if (Directory.Exists(LocalFolder)) d.InitialDirectory = LocalFolder;
            if (d.ShowDialog() == true) LocalFolder = d.FolderName;
        }, () => !IsBusy);
        LoadSitesCommand = new AsyncCommand(Push.LoadSitesAsync, () => !IsBusy);
        RefreshCommand = new AsyncCommand(RefreshStateAsync, () => !IsBusy && TargetReady);
        InstallPackSquashCommand = new AsyncCommand(() => RunAsync(Loc.T("U.PS.Title"),
            (t, w, l, ct) => NexoUtilities.InstallPackSquashAsync(t, Platform, w, l, ct)), CanRun);
        DisablePackSquashCommand = new AsyncCommand(() => RunAsync(Loc.T("U.PS.Title"), NexoUtilities.DisablePackSquashAsync), CanRun);
        ApplyLobFileCommand = new AsyncCommand(() => RunAsync(Loc.T("U.Lob.Title"),
            (t, w, l, ct) => NexoUtilities.ApplyLobFileAsync(t, LobKey, w, l, ct)), () => CanRun() && !string.IsNullOrWhiteSpace(LobKey));
        InstallTextEffectsCommand = new AsyncCommand(() => RunAsync(Loc.T("U.TE.Title"), NexoUtilities.InstallTextEffectsAsync), CanRun);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsBusy);
        OpenUrlCommand = new RelayCommand(p => AppServices.OpenUrl(p?.ToString()));
        CopyCommand = new RelayCommand(p =>
        {
            try { Clipboard.SetText(p?.ToString() ?? ""); AppServices.Notify(Loc.F("U.Copied", p)); } catch { }
        });

        Effects = NexoUtilities.TextEffects.Select(e => new TextEffectVm(e.Hex, e.Name)).ToList();
        Push.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PushViewModel.SelectedSite)) { OnPropertyChanged(nameof(TargetReady)); OnPropertyChanged(nameof(TargetText)); }
        };
        Loc.LanguageChanged += RaiseAll;
    }

    public ICommand BrowseLocalCommand { get; }
    public ICommand LoadSitesCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand InstallPackSquashCommand { get; }
    public ICommand DisablePackSquashCommand { get; }
    public ICommand ApplyLobFileCommand { get; }
    public ICommand InstallTextEffectsCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand OpenUrlCommand { get; }
    public ICommand CopyCommand { get; }

    public List<TextEffectVm> Effects { get; }

    /// <summary>Called when the page is shown: loads the server sites once.</summary>
    public void OnShown()
    {
        if (OnServer && Push.Sites.Count == 0) _ = Push.LoadSitesAsync();
    }

    // ------------------------------------------------------------------ target
    private bool _onServer;
    public bool OnServer
    {
        get => _onServer;
        set
        {
            if (!Set(ref _onServer, value)) return;
            SettingsService.Current.UtilityOnServer = value; SettingsService.Save();
            OnPropertyChanged(nameof(OnLocal)); OnPropertyChanged(nameof(TargetReady)); OnPropertyChanged(nameof(TargetText));
            State = null;
            if (value) OnShown();
        }
    }
    public bool OnLocal { get => !OnServer; set => OnServer = !value; }

    private string _local;
    public string LocalFolder
    {
        get => _local;
        set
        {
            if (!Set(ref _local, value)) return;
            SettingsService.Current.UtilityNexoFolder = value; SettingsService.Save();
            OnPropertyChanged(nameof(TargetReady)); OnPropertyChanged(nameof(TargetText));
            State = null;
        }
    }

    public bool TargetReady => OnServer ? Push.SelectedSite != null && File.Exists(Push.NixPath) : Directory.Exists(LocalFolder);
    public string TargetText => OnServer
        ? (Push.SelectedSite is { } s ? $"{s.Name}:{Push.RemoteBase}" : Loc.T("U.NoSite"))
        : (string.IsNullOrEmpty(LocalFolder) ? Loc.T("U.NoFolder") : LocalFolder);

    private INexoTarget MakeTarget() => OnServer
        ? new ServerNexoTarget(new NixScpClient(Push.NixPath), Push.SelectedSite!.Name, Push.RemoteBase,
            Path.Combine(WorkDir, "tmp"))
        : new LocalNexoTarget(LocalFolder);

    private static string WorkDir => Path.Combine(SettingsService.Dir, "utilities");

    // ------------------------------------------------------------------ state of settings.yml
    private NexoUtilities.State? _state;
    public NexoUtilities.State? State
    {
        get => _state;
        private set { if (Set(ref _state, value)) { OnPropertyChanged(nameof(StateText)); OnPropertyChanged(nameof(HasState)); } }
    }
    public bool HasState => State != null;
    public string StateText => State == null ? ""
        : !State.HasSettings ? Loc.T("U.NoSettings")
        : Loc.F("U.StateLine", State.PackSquashOn ? Loc.T("U.On") : Loc.T("U.Off"), State.ServerType ?? "—");

    private async Task RefreshStateAsync()
    {
        IsBusy = true;
        try { State = await NexoUtilities.ReadStateAsync(MakeTarget(), CancellationToken.None); }
        catch (Exception e) { Status = e.Message; StatusIsError = true; }
        finally { IsBusy = false; }
    }

    // ------------------------------------------------------------------ options
    public NexoUtilities.PackSquashPlatform Platform
    {
        get => SettingsService.Current.PackSquashPlatform;
        set { SettingsService.Current.PackSquashPlatform = value; SettingsService.Save(); OnPropertyChanged(); }
    }

    private string _lobKey = "";
    /// <summary>Typed by the user; only written into settings.yml, never stored by the app.</summary>
    public string LobKey { get => _lobKey; set { if (Set(ref _lobKey, value)) CommandManager.InvalidateRequerySuggested(); } }

    // ------------------------------------------------------------------ run
    private bool _busy;
    public bool IsBusy { get => _busy; private set { if (Set(ref _busy, value)) CommandManager.InvalidateRequerySuggested(); } }
    private double _progress;
    public double Progress { get => _progress; private set => Set(ref _progress, value); }
    private string? _status;
    public string? Status { get => _status; private set => Set(ref _status, value); }
    private bool _statusError;
    public bool StatusIsError { get => _statusError; private set => Set(ref _statusError, value); }
    public ObservableCollection<LogLine> Log { get; } = new();
    public bool HasLog => Log.Count > 0;

    private bool CanRun() => !IsBusy && TargetReady;

    private async Task RunAsync(string title, Func<INexoTarget, string, ILog, CancellationToken, Task> action)
    {
        var cts = _cts = new CancellationTokenSource();
        IsBusy = true; Progress = 0; StatusIsError = false;
        Status = title + " · " + Loc.T("U.Working");
        Log.Clear();
        var log = new UtilLog(this);
        try
        {
            var target = MakeTarget();
            log.Log(LogLevel.Info, "→ " + target.Describe);
            await Task.Run(() => action(target, WorkDir, log, cts.Token), cts.Token);
            Status = title + " · " + Loc.T(OnServer ? "U.DoneServer" : "U.DoneLocal");
            State = await NexoUtilities.ReadStateAsync(target, CancellationToken.None);
        }
        catch (OperationCanceledException) { Status = Loc.T("U.Cancelled"); StatusIsError = true; }
        catch (Exception e) { Status = title + " · " + e.Message; StatusIsError = true; log.Log(LogLevel.Error, e.Message); }
        finally { IsBusy = false; Progress = 0; OnPropertyChanged(nameof(HasLog)); }
    }

    private sealed class UtilLog : ILog
    {
        private readonly UtilitiesViewModel _vm;
        public UtilLog(UtilitiesViewModel vm) => _vm = vm;
        public void Log(LogLevel level, string message) =>
            Application.Current.Dispatcher.BeginInvoke(() =>
            {
                _vm.Log.Add(new LogLine { Time = DateTime.Now.ToString("HH:mm:ss"), Level = level, Text = ILog.StripTags(message) });
                _vm.OnPropertyChanged(nameof(HasLog));
            });
        public void Progress(double fraction, string stage) =>
            Application.Current.Dispatcher.BeginInvoke(() => _vm.Progress = fraction);
    }
}

public sealed class TextEffectVm
{
    public TextEffectVm(string hex, string name) { Hex = hex; Name = name; Swatch = Frozen(hex); }
    public string Hex { get; }
    public string Name { get; }
    public string Tag => $"<{Hex}>";
    public System.Windows.Media.Brush Swatch { get; }
    private static System.Windows.Media.Brush Frozen(string hex)
    {
        var b = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}
