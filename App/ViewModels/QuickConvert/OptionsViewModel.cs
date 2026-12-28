using System.IO;
using System.Windows.Input;
using Microsoft.Win32;
using NexoConverter.App.Controls;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using NexoConverter.Core;

namespace NexoConverter.App.ViewModels;

/// <summary>The three option groups (content to convert, fixes &amp; cleanup, output) and the <see cref="ConvertOptions"/> they produce.</summary>
public sealed class OptionsViewModel : ObservableObject
{
    private const string Docs = "https://docs.nexomc.com/configuration/";
    private readonly Func<bool> _isRunning;
    private readonly Dictionary<ConvertFeature, FeatureVm> _features = new();

    /// <summary>Raised after every feature was switched at once (select all / defaults); the scan list refreshes its counts.</summary>
    public event Action? FeaturesBulkChanged;
    /// <summary>Raised after one feature was switched (the scan list shows only switched-on content).</summary>
    public event Action? FeatureToggled;
    /// <summary>Raised when the loose-pack mode changed: it decides what the scan finds, so an opened input is scanned again.</summary>
    public event Action? LoosePackChanged;

    public OptionsViewModel(Func<bool> isRunning)
    {
        _isRunning = isRunning;
        _output = SettingsService.Current.LastOutputDir ?? "";
        FeatureGroups = BuildFeatures();
        LoadDefaults();

        PickOutputCommand = new RelayCommand(PickOutput, () => !_isRunning());
        ToggleAllFeaturesCommand = new RelayCommand(() => SetAllFeatures(!AllFeaturesOn), () => !_isRunning());
        OpenDocsCommand = new RelayCommand(p =>
        {
            if (p is FeatureVm { HasDoc: true } f)
                try { AppServices.OpenUrl(f.DocUrl); }
                catch (Exception e) { AppServices.ReportError(e); }
        });
        Loc.LanguageChanged += () =>
        {
            foreach (var f in _features.Values) f.RaiseAll();
            RaiseAll();
        };
    }

    public ICommand PickOutputCommand { get; }
    public ICommand ToggleAllFeaturesCommand { get; }
    public ICommand OpenDocsCommand { get; }

    // ------------------------------------------------------------------ content features (options panel)
    public List<FeatureGroupVm> FeatureGroups { get; }
    public FeatureVm FeatureOf(ConvertFeature f) => _features[f];

    private List<FeatureGroupVm> BuildFeatures()
    {
        FeatureVm F(ConvertFeature f, string icon, string? doc, string? depends = null)
        {
            var vm = new FeatureVm(f, icon, doc == null ? "" : (doc.StartsWith("mechanics/") ? "https://docs.nexomc.com/" : Docs) + doc) { DependsKey = depends };
            vm.Changed += OnFeatureChanged;
            _features[f] = vm;
            return vm;
        }
        var groups = new List<FeatureGroupVm>
        {
            new() { TitleKey = "FG.Core", Features = { F(ConvertFeature.Settings, "", "plugin-settings"), F(ConvertFeature.ResourcePack, "", "resourcepack") } },
            // Items is the master switch, the rows below it are the kinds of items (FeatureFilter.Classify)
            new() { TitleKey = "FG.Items", Features =
            {
                F(ConvertFeature.Items, "", "items"),
                F(ConvertFeature.PlainItems, "", "items", "F.NeedsItems"),
                F(ConvertFeature.PlayerArmor, "", "custom-armors", "F.NeedsItems"),
                F(ConvertFeature.MobArmor, "", "custom-mob-armor-1.21.2+", "F.NeedsItems"),
                F(ConvertFeature.Elytras, "", "custom-elytras-1.21.2+", "F.NeedsItems"),
                F(ConvertFeature.Furniture, "", "mechanics/furniture-mechanics", "F.NeedsItems"),
                F(ConvertFeature.Blocks, "", "mechanics/custom-block-mechanics", "F.NeedsItems"),
                F(ConvertFeature.Paintings, "", "custom-paintings", "F.NeedsItems"),
                F(ConvertFeature.MusicDiscs, "", "custom-music-discs", "F.NeedsItemsSounds"),
                F(ConvertFeature.Recipes, "", null, "F.NeedsItems"),
            } },
            new() { TitleKey = "FG.Glyphs", Features = { F(ConvertFeature.Glyphs, "", "glyphs") } },
            new() { TitleKey = "FG.Sounds", Features = { F(ConvertFeature.Sounds, "", "sounds") } },
            new() { TitleKey = "FG.Dialogs", Features = { F(ConvertFeature.Dialogs, "", "dialogs") } },
        };
        var off = SettingsService.Current.Defaults.DisabledFeatures;
        foreach (var f in _features.Values) f.SetSilently(!off.Contains(f.Feature.ToString()));
        UpdateAvailability();
        return groups;
    }

    private bool _featureSuspend;
    private void OnFeatureChanged(FeatureVm f)
    {
        UpdateAvailability();
        if (_featureSuspend) return;
        SaveFeatures();
        OnPropertyChanged(nameof(AllFeaturesOn));
        OnPropertyChanged(nameof(AllFeaturesLabel));
        OnPropertyChanged(nameof(FeaturesSummary));
        FeatureToggled?.Invoke();
    }

    private void SaveFeatures()
    {
        SettingsService.Current.Defaults.DisabledFeatures = _features.Values.Where(x => !x.IsOn).Select(x => x.Feature.ToString()).ToList();
        SettingsService.Save();
    }

    private void UpdateAvailability()
    {
        bool items = _features.TryGetValue(ConvertFeature.Items, out var it) && it.IsOn;
        bool sounds = _features.TryGetValue(ConvertFeature.Sounds, out var so) && so.IsOn;
        foreach (var f in _features.Values)
            f.IsAvailable = f.Feature switch
            {
                ConvertFeature.Recipes or ConvertFeature.PlayerArmor or ConvertFeature.MobArmor or ConvertFeature.Elytras or ConvertFeature.Paintings
                    or ConvertFeature.Furniture or ConvertFeature.Blocks or ConvertFeature.PlainItems => items,
                ConvertFeature.MusicDiscs => items && sounds,
                _ => true,
            };
    }

    public bool AllFeaturesOn => _features.Values.All(f => f.IsOn);
    public string FeaturesSummary => Loc.F("F.Summary", _features.Values.Count(f => f.IsEffective), _features.Count);
    public string AllFeaturesLabel => Loc.T(AllFeaturesOn ? "F.SelectNone" : "F.SelectAll");

    private void SetAllFeatures(bool on)
    {
        _featureSuspend = true;
        foreach (var f in _features.Values) f.IsOn = on;
        _featureSuspend = false;
        UpdateAvailability();
        SaveFeatures();
        OnPropertyChanged(nameof(AllFeaturesOn)); OnPropertyChanged(nameof(AllFeaturesLabel)); OnPropertyChanged(nameof(FeaturesSummary));
        FeaturesBulkChanged?.Invoke();
    }

    /// <summary>Forgets which features were found in the input (scan cleared).</summary>
    public void ClearPresence()
    {
        foreach (var f in _features.Values) f.Present = null;
    }

    /// <summary>Marks which features were found in the scanned input.</summary>
    public void ApplyPresence(ISet<ConvertFeature> present)
    {
        foreach (var f in _features.Values) f.Present = present.Contains(f.Feature);
    }

    // ------------------------------------------------------------------ fixes, cleanup and output
    private bool _fix, _sanitize, _pow2, _zip, _mmo; private ConflictMode _conflict; private PlainPackMode _plainPack; private SoundFormat _sounds; private LoosePackMode _loosePack;
    // remembered for the next start (the Settings page no longer has its own copy of these options)
    public bool FixKnownBugs { get => _fix; set { if (Set(ref _fix, value)) SaveDefaults(); } }
    public bool SanitizePack { get => _sanitize; set { if (Set(ref _sanitize, value)) SaveDefaults(); } }
    public bool PowerOfTwoTextures { get => _pow2; set { if (Set(ref _pow2, value)) SaveDefaults(); } }
    public bool ZipOutput { get => _zip; set { if (Set(ref _zip, value)) SaveDefaults(); } }
    public bool MmoItems { get => _mmo; set { if (Set(ref _mmo, value)) SaveDefaults(); } }
    public ConflictMode Conflict { get => _conflict; set { if (Set(ref _conflict, value)) SaveDefaults(); } }
    public PlainPackMode PlainPack { get => _plainPack; set { if (Set(ref _plainPack, value)) SaveDefaults(); } }
    public SoundFormat SoundFormat { get => _sounds; set { if (Set(ref _sounds, value)) SaveDefaults(); } }
    public LoosePackMode LoosePack
    {
        get => _loosePack;
        set { if (Set(ref _loosePack, value)) { SaveDefaults(); if (!_loadingDefaults) LoosePackChanged?.Invoke(); } }
    }
    private bool _loadingDefaults;
    private void SaveDefaults()
    {
        if (_loadingDefaults) return;
        var d = SettingsService.Current.Defaults;
        d.FixKnownBugs = _fix; d.SanitizePack = _sanitize; d.PowerOfTwoTextures = _pow2; d.ZipOutput = _zip; d.MmoItems = _mmo; d.Conflict = _conflict; d.PlainPack = _plainPack; d.SoundFormat = _sounds; d.LoosePack = _loosePack;
        SettingsService.Save();
    }
    private bool _optionsOpen;
    public bool OptionsOpen { get => _optionsOpen; set => Set(ref _optionsOpen, value); }

    private string _output;
    public string OutputDir
    {
        get => _output;
        set { if (Set(ref _output, value)) { SettingsService.Current.LastOutputDir = value; SettingsService.Save(); } }
    }

    public void PickOutput()
    {
        var d = new OpenFolderDialog { Title = Loc.T("Q.Output") };
        if (Directory.Exists(OutputDir)) d.InitialDirectory = OutputDir;
        if (d.ShowDialog() == true) OutputDir = d.FolderName;
    }

    private void LoadDefaults()
    {
        var d = SettingsService.Current.Defaults;
        _loadingDefaults = true;
        FixKnownBugs = d.FixKnownBugs; SanitizePack = d.SanitizePack; PowerOfTwoTextures = d.PowerOfTwoTextures; ZipOutput = d.ZipOutput; MmoItems = d.MmoItems; Conflict = d.Conflict; PlainPack = d.PlainPack; SoundFormat = d.SoundFormat; LoosePack = d.LoosePack;
        _loadingDefaults = false;
    }

    /// <summary>Factory defaults: fixes and cleanup on, no zip, skip existing files, loose folders left out, every content feature on.</summary>
    public void RestoreDefaults()
    {
        FixKnownBugs = true; SanitizePack = true; PowerOfTwoTextures = true; ZipOutput = false; MmoItems = false; Conflict = ConflictMode.Skip; PlainPack = PlainPackMode.ItemsAdder; SoundFormat = SoundFormat.ItemsAdder; LoosePack = LoosePackMode.Off;
        SetAllFeatures(true);
    }

    public ConvertOptions BuildOptions(ScanViewModel scan)
    {
        var o = new ConvertOptions
        {
            FixKnownBugs = FixKnownBugs,
            SanitizePack = SanitizePack,
            PowerOfTwoTextures = PowerOfTwoTextures,
            ZipOutput = ZipOutput,
            MmoItems = MmoItems,
            Conflict = Conflict,
            PlainPackMode = PlainPack,
            SoundFormat = SoundFormat,
            LoosePackMode = LoosePack,
            // only the fixups the target Nexo version's profile lists
            Profile = NexoProfile.Active,
        };
        // the scan categories' checkboxes are the same switches as the options panel
        foreach (var f in _features.Values) o[f.Feature] = f.IsEffective;
        // only exclude unchecked sub-entries of shown categories that are themselves enabled; a switched-off
        // category without its own feature (model & texture folders) leaves out all of its entries
        foreach (var c in scan.Categories)
            foreach (var e in c.Entries.Where(e => !e.IsChecked || c.Feature == null && !c.IsChecked))
            {
                var root = Path.GetFullPath(e.Node.Root.Path);
                if (!o.Excluded.TryGetValue(root, out var set)) o.Excluded[root] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                set.Add(e.Node.RelPath);
            }
        // packs the user left out (a whole root that is left out is not passed to the run at all)
        foreach (var (r, rel) in scan.ExcludedFolders)
        {
            var root = Path.GetFullPath(r.Path);
            if (!o.Excluded.TryGetValue(root, out var set)) o.Excluded[root] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            set.Add(rel);
        }
        return o;
    }
}
