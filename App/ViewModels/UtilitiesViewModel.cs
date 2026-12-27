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
/// The Utilities page: Nexo extras (PackSquash, LobFile, Text Effects by Akis), each installed into a local Nexo
/// folder (follows Quick convert's output) or straight onto the server through NixSCP, plus the tool cards that used
/// to be in Settings (Nexo plugin jar, reference check, data folder) — those bind to <see cref="Settings"/> — and the
/// conversion options card (fixes &amp; cleanup, output, loose model folders), bound to <see cref="Options"/>.
/// </summary>
public sealed class UtilitiesViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private CancellationTokenSource? _cts;

    public SettingsViewModel Settings => _main.Settings;
    public PushViewModel Push => _main.Push;
    /// <summary>Conversion options shown on this page (fixes, cleanup, output, loose folders); shared with Quick convert.</summary>
    public OptionsViewModel Options => _main.Quick.Options;

    public SectionStates Open { get; } = new();

    /// <summary>Where each tool installs to (folder or NixSCP), chosen on its own card.</summary>
    public TargetChoice PsTarget { get; }
    public TargetChoice LobTarget { get; }
    public TargetChoice TeTarget { get; }

    public UtilitiesViewModel(MainViewModel main)
    {
        _main = main;
        _local = SettingsService.Current.UtilityNexoFolder ?? FromOutput(Options.OutputDir);
        PsTarget = new TargetChoice(this); LobTarget = new TargetChoice(this); TeTarget = new TargetChoice(this);

        BrowseLocalCommand = new RelayCommand(() =>
        {
            var d = new OpenFolderDialog { Title = Loc.T("U.PickNexo") };
            if (Directory.Exists(LocalFolder)) d.InitialDirectory = LocalFolder;
            if (d.ShowDialog() == true) LocalFolder = d.FolderName;
        }, () => !IsBusy);
        GoNixCommand = new RelayCommand(() => { _main.Navigate("push"); AppServices.Notify(Loc.T("U.NeedNix")); });
        InstallPackSquashCommand = new AsyncCommand(p => RunAsync((TargetChoice)p!, Loc.T("U.PS.Title"),
            (t, w, l, ct) => NexoUtilities.InstallPackSquashAsync(t, Platform, w, l, ct)), CanRun);
        DisablePackSquashCommand = new AsyncCommand(p => RunAsync((TargetChoice)p!, Loc.T("U.PS.Title"), NexoUtilities.DisablePackSquashAsync), CanRun);
        ApplyLobFileCommand = new AsyncCommand(p => RunAsync((TargetChoice)p!, Loc.T("U.Lob.Title"),
            (t, w, l, ct) => NexoUtilities.ApplyLobFileAsync(t, LobKey, w, l, ct)), p => CanRun(p) && !string.IsNullOrWhiteSpace(LobKey));
        InstallTextEffectsCommand = new AsyncCommand(p => RunAsync((TargetChoice)p!, Loc.T("U.TE.Title"),
            (t, w, l, ct) => NexoUtilities.InstallTextEffectsAsync(t, SettingsService.Current.TextEffectsConfig, w, l, ct), "U.TE.Done"), p => CanRun(p) && EffectsError == null);
        ResetEffectsCommand = new RelayCommand(() => EffectsConfig = NexoUtilities.DefaultTextEffectsConfig, () => SettingsService.Current.TextEffectsConfig != null);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsBusy);
        OpenUrlCommand = new RelayCommand(p => AppServices.OpenUrl(p?.ToString()));
        CopyCommand = new RelayCommand(p =>
        {
            try { Clipboard.SetText(p?.ToString() ?? ""); AppServices.Notify(Loc.F("U.Copied", p)); } catch { }
        });

        _effectsConfig = SettingsService.Current.TextEffectsConfig ?? NexoUtilities.DefaultTextEffectsConfig;
        RebuildEffects();
        Loc.LanguageChanged += RebuildEffects;
        Push.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PushViewModel.SelectedSite) or nameof(PushViewModel.NixExists) or nameof(PushViewModel.RemoteBase))
            { OnPropertyChanged(nameof(ServerReady)); OnPropertyChanged(nameof(ServerText)); CommandManager.InvalidateRequerySuggested(); }
        };
        // the folder follows Quick convert's output folder
        Options.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(OptionsViewModel.OutputDir)) LocalFolder = FromOutput(Options.OutputDir); };
        Loc.LanguageChanged += RaiseAll;
    }

    private static string FromOutput(string? output) => string.IsNullOrWhiteSpace(output) ? "" : Path.Combine(output, "Nexo");

    public ICommand BrowseLocalCommand { get; }
    public ICommand GoNixCommand { get; }
    public ICommand InstallPackSquashCommand { get; }
    public ICommand DisablePackSquashCommand { get; }
    public ICommand ApplyLobFileCommand { get; }
    public ICommand InstallTextEffectsCommand { get; }
    public ICommand ResetEffectsCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand OpenUrlCommand { get; }
    public ICommand CopyCommand { get; }

    // ------------------------------------------------------------------ Text Effects (text_effects_config.glsl)
    private string _effectsConfig;
    /// <summary>The TEXT_EFFECT lines written into the pack; saved as null while they equal the pack's own.</summary>
    public string EffectsConfig
    {
        get => _effectsConfig;
        set
        {
            if (!Set(ref _effectsConfig, value)) return;
            var lines = value.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);
            var def = NexoUtilities.DefaultTextEffectsConfig.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);
            SettingsService.Current.TextEffectsConfig = lines.SequenceEqual(def) ? null : value;
            SettingsService.Save();
            RebuildEffects();
        }
    }
    public List<TextEffectVm> Effects { get; private set; } = new();
    /// <summary>First problem of <see cref="EffectsConfig"/> (null = installable).</summary>
    public string? EffectsError { get; private set; }

    private void RebuildEffects()
    {
        var rules = NexoUtilities.ParseTextEffects(_effectsConfig);
        var defaults = NexoUtilities.ParseTextEffects(NexoUtilities.DefaultTextEffectsConfig).ToDictionary(r => r.Hex, r => r.Calls);
        Effects = rules.Where(r => r.Hex.Length > 0).Select(r => new TextEffectVm(r.Hex,
            defaults.TryGetValue(r.Hex, out var c) && c == r.Calls && EffectNames.TryGetValue(r.Hex, out var n) ? (Loc.I.Language == "en" ? n.En : n.Vi) : r.Calls, r.Calls)).ToList();
        EffectsError = rules.Select(r => r.Error).FirstOrDefault(e => e != null);
        OnPropertyChanged(nameof(Effects)); OnPropertyChanged(nameof(EffectsError)); OnPropertyChanged(nameof(EffectUses));
        CommandManager.InvalidateRequerySuggested();   // the text binding updates after a delay, past WPF's own requery
    }

    /// <summary>"How to use": one example per place the coloured text can go (names and notes: Loc U.TE.Use.*).</summary>
    public IEnumerable<TextEffectUse> EffectUses => new (string Key, string Code)[]
    {
        ("Command", "/minecraft:tellraw @a {\"text\":\"Rainbow\",\"color\":\"#E6FFFE\"}"),
        ("Title", "/minecraft:title @a title {\"text\":\"NEXO\",\"color\":\"#E6EBFE\"}"),
        ("Chat", "<#E6FFFE>Rainbow"),
        ("Nexo", "itemname: \"<#E6FFFE>Rainbow Sword\""),
        ("DeluxeMenus", "display_name: '&#E6FFFEVIP Shop'"),
        ("Tab", "customtabname: \"&#E6FFFE%player%\""),
        ("LuckPerms", "/lp group vip meta setprefix 100 \"&#E6EBFEVIP &f\""),
        ("Hologram", "&#E6EFFAWELCOME"),
    }.Select(u => new TextEffectUse(Loc.T("U.TE.Use." + u.Key), Loc.T("U.TE.Use." + u.Key + ".Note"), u.Code));

    private static readonly Dictionary<string, (string Vi, string En)> EffectNames = new()
    {
        ["#4E5C24"] = ("Trắng, không bóng", "White, no shadow"), ["#E6FFFE"] = ("Cầu vồng", "Rainbow"), ["#E6FFFA"] = ("Gợn sóng", "Wave"),
        ["#E6FBFE"] = ("Cầu vồng gợn sóng", "Rainbow wave"), ["#E6FBFA"] = ("Nhảy", "Jump"), ["#E6F7FE"] = ("Cầu vồng nhảy", "Rainbow jump"),
        ["#E6F7FA"] = ("Nhấp nháy", "Blink"), ["#E6F3FE"] = ("Viền", "Outline"), ["#E6F3FA"] = ("Cầu vồng có viền", "Rainbow outline"),
        ["#E6EFFE"] = ("Chuyển màu", "Gradient"), ["#E6EFFA"] = ("3D tím", "Purple 3D"), ["#E6EBFE"] = ("3D cam", "Orange 3D"),
        ["#E6EBFA"] = ("Màu chảy", "Flowing colors"), ["#E6E7FE"] = ("Phát sáng", "Glow"), ["#E6E7FA"] = ("Vàng lấp lánh", "Gold shine & sparkle"),
        ["#E6E3FE"] = ("Rung", "Shake"), ["#E6E3FA"] = ("Nhiễu", "Glitch"), ["#E6DFFE"] = ("Lắc ngang", "Sway"),
        ["#E6DFFA"] = ("Nhịp đập", "Pulse"), ["#E6DBFE"] = ("Bóng hồng", "Pink shadow"), ["#E6DBFA"] = ("Lệch màu", "Chromatic aberration"),
        ["#E6D7FE"] = ("Nảy", "Bounce"),
    };

    /// <summary>Called when the page is shown: loads the server sites once, so the NixSCP choice can be used.</summary>
    public void OnShown()
    {
        if (Push.Sites.Count == 0 && Push.NixExists) _ = Push.LoadSitesAsync();
    }

    // ------------------------------------------------------------------ target
    private string _local;
    public string LocalFolder
    {
        get => _local;
        set
        {
            if (!Set(ref _local, value)) return;
            SettingsService.Current.UtilityNexoFolder = value; SettingsService.Save();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>NixSCP is set up (nixscp.exe found and a site picked on the NixSCP page).</summary>
    public bool ServerReady => Push.SelectedSite != null && Push.NixExists;
    public string ServerText => Push.SelectedSite is { } s ? $"{s.Name}:{Push.RemoteBase}" : Loc.T("U.NeedNix");

    private INexoTarget MakeTarget(TargetChoice c, bool plugins = false) => c.OnServer
        ? new ServerNexoTarget(new NixScpClient(Push.NixPath), Push.SelectedSite!.Name, plugins ? PluginsDir(true) : Push.RemoteBase,
            Path.Combine(WorkDir, "tmp"))
        : new LocalNexoTarget(plugins ? PluginsDir(false) : LocalFolder);

    /// <summary>The plugins folder around the chosen Nexo folder, and the Nexo folder's name in it.</summary>
    public (INexoTarget Plugins, string NexoName) PluginsTarget(TargetChoice c) => (MakeTarget(c, true), NexoName(c.OnServer));
    public bool PluginsReady(TargetChoice c) => (c.OnServer ? ServerReady : !string.IsNullOrWhiteSpace(LocalFolder)) && PluginsDir(c.OnServer).Length > 0;

    // a mob pack also has files for MythicMobs and ModelEngine: the folders next to Nexo ("" = the Nexo folder has no parent)
    private string NexoName(bool server) => Path.GetFileName((server ? Push.RemoteBase : LocalFolder).TrimEnd('/', '\\'));
    private string PluginsDir(bool server)
    {
        var parent = Path.GetDirectoryName((server ? Push.RemoteBase : LocalFolder).TrimEnd('/', '\\')) ?? "";
        return server ? parent.Replace('\\', '/').TrimEnd('/') : parent;
    }

    private static string WorkDir => Path.Combine(SettingsService.Dir, "utilities");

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

    private bool CanRun(object? p) => !IsBusy && p is TargetChoice c && (c.OnServer ? ServerReady : !string.IsNullOrWhiteSpace(LocalFolder));

    private async Task RunAsync(TargetChoice choice, string title, Func<INexoTarget, string, ILog, CancellationToken, Task> action, string done = "U.Done")
    {
        var cts = _cts = new CancellationTokenSource();
        IsBusy = true; Progress = 0; StatusIsError = false;
        Status = title + " · " + Loc.T("U.Working");
        Log.Clear();
        var log = new UtilLog(this);
        try
        {
            var target = MakeTarget(choice);
            log.Log(LogLevel.Info, "→ " + target.Describe);
            await Task.Run(() => action(target, WorkDir, log, cts.Token), cts.Token);
            Status = title + " · " + Loc.T(done + (choice.OnServer ? "Server" : "Local"));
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

/// <summary>Which Utilities sections are open, saved so they survive a page switch (the view is rebuilt each time) and a restart.</summary>
public sealed class SectionStates : ObservableObject
{
    public bool this[string key]
    {
        // the cards and the effect colours start open, the guide and the editor closed
        get => SettingsService.Current.UtilitySections.TryGetValue(key, out var open) ? open : key is not ("TeUse" or "TeEdit");
        set
        {
            if (this[key] == value) return;
            SettingsService.Current.UtilitySections[key] = value; SettingsService.Save();
            OnPropertyChanged("Item[]");
        }
    }
}

public sealed record TextEffectUse(string Name, string Note, string Code);

public sealed class TextEffectVm
{
    public TextEffectVm(string hex, string name, string calls) { Hex = hex; Name = name; Calls = calls; }
    public string Hex { get; }
    public string Name { get; }
    /// <summary>The effect functions of the line (tooltip, animated preview).</summary>
    public string Calls { get; }
    public string Tag => $"<{Hex}>";
}

/// <summary>Folder or NixSCP, for one tool card.</summary>
public sealed class TargetChoice : ObservableObject
{
    public TargetChoice(UtilitiesViewModel vm) => Vm = vm;
    public UtilitiesViewModel Vm { get; }
    private bool _server;
    public bool OnServer
    {
        get => _server;
        set { if (Set(ref _server, value)) { OnPropertyChanged(nameof(OnLocal)); CommandManager.InvalidateRequerySuggested(); } }
    }
    public bool OnLocal { get => !OnServer; set => OnServer = !value; }
}
