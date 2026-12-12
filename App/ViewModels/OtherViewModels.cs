using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Windows.Input;
using Microsoft.Win32;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using NexoConverter.Core;

namespace NexoConverter.App.ViewModels;

public sealed class HistoryItemVm : ObservableObject
{
    public HistoryEntry E { get; }
    public HistoryItemVm(HistoryEntry e) => E = e;
    public string Time => E.Time.ToString("dd/MM/yyyy  HH:mm");
    public string Input => E.Input;
    public string Output => E.OutputNexo;
    public string Plugins => string.Join(" + ", E.Plugins);
    public string Line => Loc.F("H.Line", E.FilesWritten, E.FilesSkipped, E.Warnings, E.Errors, QuickConvertViewModel.FormatDuration(E.DurationSeconds));
    public string StatusText => Loc.T("H.Status." + E.Status);
    public string Status => E.Status;
    public string? Failure => E.FailureMessage;
}

public sealed class HistoryViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    public ObservableCollection<HistoryItemVm> Items { get; } = new();

    public HistoryViewModel(MainViewModel main)
    {
        _main = main;
        OpenCommand = new RelayCommand(p => { if (p is HistoryItemVm h) AppServices.OpenFolder(h.E.OutputNexo); });
        RescanCommand = new AsyncCommand(async p =>
        {
            if (p is not HistoryItemVm h) return;
            _main.Navigate("quick");
            await _main.Quick.OpenInputAsync(h.E.Input);
        });
        DeleteCommand = new RelayCommand(p =>
        {
            if (p is not HistoryItemVm h) return;
            SettingsService.Current.History.Remove(h.E);
            SettingsService.Save();
            Items.Remove(h);
            OnPropertyChanged(nameof(IsEmpty));
        });
        ClearCommand = new RelayCommand(Clear, () => Items.Count > 0);
        Loc.LanguageChanged += () => { foreach (var i in Items) i.RaiseAll(); };
        Reload();
    }

    public bool IsEmpty => Items.Count == 0;
    public ICommand OpenCommand { get; }
    public ICommand RescanCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand ClearCommand { get; }

    public void Reload()
    {
        Items.Clear();
        foreach (var h in SettingsService.Current.History) Items.Add(new HistoryItemVm(h));
        OnPropertyChanged(nameof(IsEmpty));
    }

    public void Clear()
    {
        SettingsService.Current.History.Clear();
        SettingsService.Save();
        Reload();
    }
}

public sealed class SettingsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private AppSettings S => SettingsService.Current;

    public SettingsViewModel(MainViewModel main)
    {
        _main = main;
        BrowseNixCommand = new RelayCommand(() =>
        {
            var d = new OpenFileDialog { Filter = "nixscp.exe|nixscp.exe|*.exe|*.exe" };
            if (File.Exists(NixPath)) d.InitialDirectory = Path.GetDirectoryName(NixPath);
            if (d.ShowDialog() == true) NixPath = d.FileName;
        });
        ClearHistoryCommand = new RelayCommand(() => { _main.History.Clear(); AppServices.Notify(Loc.T("S.HistoryCleared")); });
        OpenSettingsFolderCommand = new RelayCommand(() => AppServices.OpenFolder(File.Exists(SettingsService.FilePath) ? SettingsService.FilePath : SettingsService.Dir));
        BrowseJarCommand = new RelayCommand(async () =>
        {
            var d = new OpenFileDialog { Filter = "Nexo plugin (*.jar)|*.jar" };
            if (d.ShowDialog() == true) await ImportJarAsync(d.FileName);
        });
        ResetJarCommand = new RelayCommand(() =>
        {
            S.NexoJarPath = null; SettingsService.Save();
            NexoProfile.Use(null);
            RaiseJar();
            AppServices.Notify(Loc.F("J.Reset", NexoJarInfo.BaselineVersion));
        }, () => NexoProfile.Jar != null);
        Loc.LanguageChanged += RaiseJar;
    }

    /// <summary>Loads the saved jar at startup (quietly falls back to the built-in profile).</summary>
    public static void LoadSavedJar()
    {
        var p = SettingsService.Current.NexoJarPath;
        if (string.IsNullOrEmpty(p)) return;
        // a portable folder may have been moved: the imported copy always lives in the settings folder
        if (!File.Exists(p) && File.Exists(Path.Combine(SettingsService.Dir, "nexo-plugin.jar")))
            p = Path.Combine(SettingsService.Dir, "nexo-plugin.jar");
        if (!File.Exists(p)) return;
        try { NexoProfile.Use(NexoJarInfo.Read(p)); } catch { NexoProfile.Use(null); }
    }

    public async Task ImportJarAsync(string path)
    {
        try
        {
            var info = await Task.Run(() => NexoJarInfo.Read(path));
            Directory.CreateDirectory(SettingsService.Dir);
            var dest = Path.Combine(SettingsService.Dir, "nexo-plugin.jar");
            if (!Path.GetFullPath(path).Equals(Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                File.Copy(path, dest, true);
            info = await Task.Run(() => NexoJarInfo.Read(dest));
            NexoProfile.Use(info);
            S.NexoJarPath = dest; SettingsService.Save();
            RaiseJar();
            AppServices.Notify(Loc.F(info.ConverterUnchanged ? "J.ImportedSame" : "J.ImportedChanged", info.Version));
        }
        catch (Exception e)
        {
            AppServices.Toast?.Invoke(Loc.F("J.Failed", e.Message), true);
        }
    }

    private void RaiseJar()
    {
        OnPropertyChanged(nameof(JarTitle)); OnPropertyChanged(nameof(JarStatus)); OnPropertyChanged(nameof(JarDetails));
        OnPropertyChanged(nameof(HasJar)); OnPropertyChanged(nameof(JarChanged));
        _main.RaiseNexoVersion();
        Reference.RaiseJar();
        CommandManager.InvalidateRequerySuggested();
    }

    public bool HasJar => NexoProfile.Jar != null;
    public bool JarChanged => NexoJarInfo.HasDetailedBaseline && NexoProfile.Jar is { ConverterUnchanged: false };
    public string JarTitle => NexoProfile.Jar is { } j
        ? Loc.F("J.Loaded", j.Version, Path.GetFileName(j.Path))
        : Loc.F("J.BuiltIn", NexoJarInfo.BaselineVersion);
    public string JarStatus
    {
        get
        {
            var j = NexoProfile.Jar;
            if (j == null) return Loc.T("J.BuiltInSub");
            if (j.ConverterUnchanged) return Loc.F("J.Same", NexoProfile.Active.NexoVersion);
            // the list of changed strings needs the detailed 1.19.1 fingerprint (local builds only)
            if (!NexoJarInfo.HasDetailedBaseline) return Loc.F("J.ChangedNoDetail", NexoProfile.Active.NexoVersion);
            return Loc.F("J.Changed", NexoJarInfo.BaselineVersion, j.AddedStrings.Count, j.RemovedStrings.Count,
                j.AddedClasses.Count + j.RemovedClasses.Count);
        }
    }
    /// <summary>Changed converter strings/classes and converter.yml keys, one per line (shown in a scroll box).</summary>
    public string JarDetails
    {
        get
        {
            var j = NexoProfile.Jar;
            if (j == null || !NexoJarInfo.HasDetailedBaseline || j.ConverterUnchanged && j.ConverterYmlChanges.Count == 0) return "";
            var sb = new System.Text.StringBuilder();
            foreach (var c in j.AddedClasses) sb.Append("+ class ").AppendLine(c);
            foreach (var c in j.RemovedClasses) sb.Append("- class ").AppendLine(c);
            foreach (var s in j.ConverterYmlChanges) sb.Append("converter.yml ").AppendLine(s);
            foreach (var s in j.AddedStrings) sb.Append("+ \"").Append(NexoJarInfo.Escape(s)).AppendLine("\"");
            foreach (var s in j.RemovedStrings) sb.Append("- \"").Append(NexoJarInfo.Escape(s)).AppendLine("\"");
            return sb.ToString().TrimEnd();
        }
    }

    /// <summary>Settings › compare with Nexo's own converter.</summary>
    public ReferenceViewModel Reference { get; } = new();

    public ICommand BrowseJarCommand { get; }
    public ICommand ResetJarCommand { get; }
    public string CreditsText => _main.CreditsText;
    internal void RaiseCredits() => OnPropertyChanged(nameof(CreditsText));

    public string Language
    {
        get => S.Language;
        set { if (S.Language == value) return; S.Language = value; Loc.I.Language = value; SettingsService.Save(); OnPropertyChanged(); }
    }
    public string Theme
    {
        get => S.Theme;
        set { if (S.Theme == value) return; S.Theme = value; AppServices.ApplyTheme(value); SettingsService.Save(); OnPropertyChanged(); }
    }
    public bool FixKnownBugs { get => S.Defaults.FixKnownBugs; set { S.Defaults.FixKnownBugs = value; Save(); } }
    public bool SanitizePack { get => S.Defaults.SanitizePack; set { S.Defaults.SanitizePack = value; Save(); } }
    public bool ZipOutput { get => S.Defaults.ZipOutput; set { S.Defaults.ZipOutput = value; Save(); } }
    public ConflictMode Conflict { get => S.Defaults.Conflict; set { S.Defaults.Conflict = value; Save(); } }
    public string NixPath { get => S.NixScpPath; set { S.NixScpPath = value; Save(); _main.Push.RefreshNix(); } }
    public string RemotePath { get => S.RemoteBasePath; set { S.RemoteBasePath = value; Save(); } }
    public string SettingsFile => SettingsService.FilePath;
    public string Version => MainViewModel.AppVersionDisplay;
    public UpdateViewModel Updates => _main.Updates;
    /// <summary>"90" / "100" / "110" / "125" / "150" for the segmented control.</summary>
    public string ScaleKey
    {
        get => ((int)Math.Round(_main.UiScale * 100)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        set { if (int.TryParse(value, out var pct)) _main.UiScale = pct / 100.0; }
    }
    internal void RaiseScale() => OnPropertyChanged(nameof(ScaleKey));
    public ICommand ShowLicenseCommand => _main.ShowLicenseCommand;
    public ICommand ShowNoticesCommand => _main.ShowNoticesCommand;

    public ICommand BrowseNixCommand { get; }
    public ICommand ClearHistoryCommand { get; }
    public ICommand OpenSettingsFolderCommand { get; }

    private void Save([System.Runtime.CompilerServices.CallerMemberName] string? n = null) { SettingsService.Save(); OnPropertyChanged(n); }
}

public sealed class MainViewModel : ObservableObject
{
    public static string AppVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v == null ? "1.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    public QuickConvertViewModel Quick { get; }
    public PackCheckViewModel Check { get; }
    public PushViewModel Push { get; }
    public HistoryViewModel History { get; }
    public SettingsViewModel Settings { get; }

    public MainViewModel()
    {
        Quick = new QuickConvertViewModel(this);
        Check = new PackCheckViewModel();
        Push = new PushViewModel();
        History = new HistoryViewModel(this);
        Settings = new SettingsViewModel(this);
        _current = Quick;
        NavigateCommand = new RelayCommand(p => Navigate(p?.ToString() ?? "quick"));
        HelpCommand = new RelayCommand(() => IsHelpOpen = !IsHelpOpen);
        Donate = new DonateViewModel();
        Updates = new UpdateViewModel(this);
        DonateCommand = new RelayCommand(() => IsDonateOpen = !IsDonateOpen);
        ShowLicenseCommand = new RelayCommand(() => ShowText("Lic.License", "LICENSE.txt"));
        ShowNoticesCommand = new RelayCommand(() => ShowText("Lic.Notices", "THIRD-PARTY-NOTICES.txt"));
        CloseOverlayCommand = new RelayCommand(() => CloseTopOverlay());
        AppServices.Toast = ShowToast;
        Loc.LanguageChanged += () => { OnPropertyChanged(nameof(VersionText)); OnPropertyChanged(nameof(CreditsText)); OnPropertyChanged(nameof(TextTitle)); };
    }

    private string _page = "quick";
    public string Page { get => _page; set { if (value != null && value != _page) Navigate(value); } }

    private object _current;
    public object Current { get => _current; private set => Set(ref _current, value); }

    public ICommand NavigateCommand { get; }
    public ICommand HelpCommand { get; }

    private bool _help;
    public bool IsHelpOpen { get => _help; set => Set(ref _help, value); }

    // ---- donate / text overlays
    public DonateViewModel Donate { get; }
    public UpdateViewModel Updates { get; }
    public ICommand DonateCommand { get; }
    public ICommand ShowLicenseCommand { get; }
    public ICommand ShowNoticesCommand { get; }
    public ICommand CloseOverlayCommand { get; }

    private bool _donate;
    public bool IsDonateOpen { get => _donate; set => Set(ref _donate, value); }

    private bool _textOpen;
    public bool IsTextOpen { get => _textOpen; set => Set(ref _textOpen, value); }
    private string _textTitleKey = "Lic.License";
    public string TextTitle => Loc.T(_textTitleKey);
    private string _textBody = "";
    public string TextBody { get => _textBody; private set => Set(ref _textBody, value); }

    public void ShowText(string titleKey, string asset)
    {
        _textTitleKey = titleKey; OnPropertyChanged(nameof(TextTitle));
        TextBody = ReadAsset(asset);
        IsTextOpen = true;
    }

    /// <summary>Reads a text file embedded as a WPF resource (Assets\*.txt).</summary>
    public static string ReadAsset(string name)
    {
        try
        {
            var info = System.Windows.Application.GetResourceStream(new Uri($"pack://application:,,,/NexoConverter;component/Assets/{name}"));
            if (info == null) return name;
            using var r = new StreamReader(info.Stream);
            return r.ReadToEnd().Replace("\r\n", "\n").TrimEnd();
        }
        catch (Exception e) { return e.Message; }
    }

    /// <summary>Closes the top-most overlay; false when none was open.</summary>
    public bool CloseTopOverlay()
    {
        if (IsTextOpen) { IsTextOpen = false; return true; }
        if (IsDonateOpen) { IsDonateOpen = false; return true; }
        if (IsHelpOpen) { IsHelpOpen = false; return true; }
        return false;
    }

    // ---- ui scale
    public static readonly double[] ScaleSteps = { 0.9, 1.0, 1.1, 1.25, 1.5 };
    public double UiScale
    {
        get => SettingsService.Current.UiScale;
        set
        {
            double v = ScaleSteps.OrderBy(s => Math.Abs(s - value)).First();
            if (Math.Abs(SettingsService.Current.UiScale - v) < 0.001) return;
            SettingsService.Current.UiScale = v; SettingsService.Save();
            OnPropertyChanged(); Settings?.RaiseScale();
        }
    }
    public void StepScale(int dir)
    {
        int i = Array.FindIndex(ScaleSteps, s => Math.Abs(s - UiScale) < 0.001);
        if (i < 0) i = 1;
        if (dir == 0) UiScale = 1.0;
        else UiScale = ScaleSteps[Math.Clamp(i + dir, 0, ScaleSteps.Length - 1)];
    }

    public string VersionText => Loc.F("Nav.Version", AppVersionDisplay);
    /// <summary>"1.3.0" or "1.3.0 · Portable".</summary>
    public static string AppVersionDisplay => SettingsService.IsPortable ? AppVersion + " · Portable" : AppVersion;
    /// <summary>"Based on Nexo X converter" for the active profile (built-in or imported jar).</summary>
    public string CreditsText => Loc.F("S.Credits", NexoProfile.Version);
    public void RaiseNexoVersion() { OnPropertyChanged(nameof(CreditsText)); Settings?.RaiseCredits(); }

    public void Navigate(string page)
    {
        _page = page;
        OnPropertyChanged(nameof(Page));
        Current = page switch
        {
            "check" => Check,
            "push" => Push,
            "history" => History,
            "settings" => Settings,
            _ => Quick,
        };
    }

    public void OpenCheck(string? folder)
    {
        if (!string.IsNullOrEmpty(folder)) Check.Folder = folder;
        Navigate("check");
        if (Directory.Exists(Check.Folder)) _ = Check.ValidateAsync();
    }

    public void OnRunFinished(HistoryEntry h)
    {
        History.Reload();
        if (h.Status == "ok")
        {
            Check.Folder = h.OutputNexo;
            Push.UseRun(h);
        }
    }

    // ---- toast
    private string? _toast;
    public string? ToastText { get => _toast; private set => Set(ref _toast, value); }
    private bool _toastError;
    public bool ToastIsError { get => _toastError; private set => Set(ref _toastError, value); }
    private bool _toastVisible;
    public bool ToastVisible { get => _toastVisible; private set => Set(ref _toastVisible, value); }
    private int _toastId;

    private async void ShowToast(string text, bool error)
    {
        int id = ++_toastId;
        ToastText = text; ToastIsError = error; ToastVisible = true;
        await Task.Delay(error ? 6000 : 3500);
        if (id == _toastId) ToastVisible = false;
    }
}
