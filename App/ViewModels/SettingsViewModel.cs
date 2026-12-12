using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Windows.Input;
using Microsoft.Win32;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using NexoConverter.Core;

namespace NexoConverter.App.ViewModels;
public sealed class SettingsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private AppSettings S => SettingsService.Current;

    // ---- Minecraft icons (read from the user's own client jar)
    public bool UseGameIcons
    {
        get => S.UseGameIcons;
        set { if (S.UseGameIcons == value) return; S.UseGameIcons = value; SettingsService.Save(); GameIcons.Reload(); RaiseIcons(); }
    }
    public string GameIconsStatus => !S.UseGameIcons ? Loc.T("Ic.Off")
        : GameIcons.ActiveJar is { } j ? Loc.F("Ic.Using", j)
        : !string.IsNullOrEmpty(S.MinecraftJarPath) ? Loc.F("Ic.BadPath", S.MinecraftJarPath)
        : Loc.T("Ic.NotFound");
    public bool HasCustomMcPath => !string.IsNullOrEmpty(S.MinecraftJarPath);
    public ICommand PickMcInstanceCommand { get; private set; } = null!;
    public ICommand PickMcJarCommand { get; private set; } = null!;
    public ICommand ResetMcCommand { get; private set; } = null!;

    private void SetMcPath(string? p)
    {
        S.MinecraftJarPath = p; SettingsService.Save();
        GameIcons.Reload(); RaiseIcons();
        if (p != null && GameIcons.ResolveJar(p) == null) AppServices.Toast?.Invoke(Loc.F("Ic.BadPath", p), true);
    }
    private void RaiseIcons()
    {
        OnPropertyChanged(nameof(UseGameIcons)); OnPropertyChanged(nameof(GameIconsStatus)); OnPropertyChanged(nameof(HasCustomMcPath));
        CommandManager.InvalidateRequerySuggested();
    }

    public SettingsViewModel(MainViewModel main)
    {
        _main = main;
        PickMcInstanceCommand = new RelayCommand(() =>
        {
            var d = new OpenFolderDialog { Title = Loc.T("Ic.PickInstance") };
            var inst = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PrismLauncher", "instances");
            if (Directory.Exists(inst)) d.InitialDirectory = inst;
            if (d.ShowDialog() == true) SetMcPath(d.FolderName);
        });
        PickMcJarCommand = new RelayCommand(() =>
        {
            var d = new OpenFileDialog { Filter = "Minecraft client (*.jar)|*.jar" };
            if (d.ShowDialog() == true) SetMcPath(d.FileName);
        });
        ResetMcCommand = new RelayCommand(() => SetMcPath(null), () => HasCustomMcPath);
        Loc.LanguageChanged += () => OnPropertyChanged(nameof(GameIconsStatus));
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
