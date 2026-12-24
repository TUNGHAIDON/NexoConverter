using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using NexoConverter.App.Controls;
using NexoConverter.App.Mvvm;
using NexoConverter.App.Services;
using NexoConverter.Core;

namespace NexoConverter.App.ViewModels;

/// <summary>Shared selection state of one (root, relative path); categories referencing the same file share it.</summary>
public sealed class SelectionNode : ObservableObject
{
    public required PluginRoot Root { get; init; }
    public required string RelPath { get; init; }
    private bool _checked = true;
    public bool IsChecked { get => _checked; set { if (Set(ref _checked, value)) Changed?.Invoke(); } }
    public event Action? Changed;
}

/// <summary>A path shown in the scan result, with where it really is (for the "open in Explorer" buttons).</summary>
public sealed class PathRef
{
    /// <summary>Folder or file to reveal (the .zip when the path is inside one).</summary>
    public required string Target { get; init; }
    public bool InZip { get; init; }
    /// <summary>Full path for the tooltip ("C:\packs\a.zip › inner/folder" for paths inside a zip).</summary>
    public required string Tip { get; init; }
}

/// <summary>Detected plugin root (or skipped duplicate) shown as a chip in the hero card.</summary>
public sealed class PluginChipVm : ObservableObject
{
    public required string Label { get; init; }
    public PathRef? Path { get; init; }
    public bool Skipped { get; init; }
    /// <summary>The root this chip belongs to (null for skipped duplicates).</summary>
    public PluginRoot? Root { get; init; }
    /// <summary>Folder (in the opened session) the chip stands for: the whole root, or one pack in contents/.</summary>
    public string? Folder { get; init; }
    public bool CanExclude => !Skipped && Root != null && Folder != null;
    private bool _excluded;
    /// <summary>Left out by the user: its entries are hidden from the scan and not converted.</summary>
    public bool IsExcluded { get => _excluded; set { if (Set(ref _excluded, value)) OnPropertyChanged(nameof(ExcludeTip)); } }
    public string ExcludeTip => Loc.T(IsExcluded ? "Q.RestorePack" : "Q.ExcludePack");
    /// <summary>The whole root (not one pack folder of it).</summary>
    public bool IsWholeRoot => Root != null && Folder != null
        && string.Equals(System.IO.Path.GetFullPath(Folder).TrimEnd('\\'), System.IO.Path.GetFullPath(Root.Path).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    /// <summary>Survives a rescan of the same input (temp folders of a zip change, the real path does not).</summary>
    public string Key => Root?.Name + "|" + (Path?.Tip ?? Folder ?? Label);
    internal void RaiseTexts() => OnPropertyChanged(nameof(ExcludeTip));
}

/// <summary>Detected roots of one kind (ItemsAdder, Oraxen, Nexo, resource pack) as one chip; expands to the members.</summary>
public sealed class PluginGroupVm : ObservableObject
{
    public required string Kind { get; init; }
    public string Label => Kind == "ResourcePack" ? "Resource pack" : Kind;
    public ObservableCollection<PluginChipVm> Members { get; } = new();
    /// <summary>Packs kept; "33/35" once some are left out.</summary>
    public string CountText
    {
        get
        {
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            int kept = Members.Count(m => !m.IsExcluded);
            return kept == Members.Count ? Members.Count.ToString(ci) : kept.ToString(ci) + "/" + Members.Count.ToString(ci);
        }
    }
    private bool _expanded;
    public bool IsExpanded { get => _expanded; set => Set(ref _expanded, value); }
    internal void RaiseCount() => OnPropertyChanged(nameof(CountText));
}

/// <summary>One converter feature switch of the options panel (grouped like docs.nexomc.com/configuration).</summary>
public sealed class FeatureVm : ObservableObject
{
    public ConvertFeature Feature { get; }
    public string Icon { get; }
    public string DocUrl { get; }
    public event Action<FeatureVm>? Changed;

    public FeatureVm(ConvertFeature f, string icon, string doc)
    {
        Feature = f; Icon = icon; DocUrl = doc;
    }
    /// <summary>16×16 pixel icon (see <see cref="Controls.PixelIcons"/>).</summary>
    public System.Windows.Media.ImageSource? Pixel => Controls.PixelIcons.ForFeature(Feature);

    public string Title => Loc.T("F." + Feature);
    public string Description => Loc.T("F." + Feature + ".Sub");
    public string DocTip => Loc.F("F.Docs", DocUrl);
    public bool HasDoc => DocUrl.Length > 0;

    private bool _on = true;
    public bool IsOn { get => _on; set { if (Set(ref _on, value)) Changed?.Invoke(this); } }
    internal void SetSilently(bool on) { _on = on; OnPropertyChanged(nameof(IsOn)); }

    private bool _available = true;
    /// <summary>False when a feature it depends on is off (e.g. music discs need items and sounds).</summary>
    public bool IsAvailable { get => _available; set { if (Set(ref _available, value)) { OnPropertyChanged(nameof(Note)); OnPropertyChanged(nameof(HasNote)); } } }

    private bool? _present;
    /// <summary>After a scan: whether the input has this kind of content (null = not scanned / unknown).</summary>
    public bool? Present { get => _present; set { if (Set(ref _present, value)) { OnPropertyChanged(nameof(Note)); OnPropertyChanged(nameof(HasNote)); } } }

    public string? DependsKey { get; set; }
    /// <summary>On and not blocked by a feature it depends on: what the conversion really does.</summary>
    public bool IsEffective => IsOn && IsAvailable;
    /// <summary>Rows that depend on another switch are indented below it.</summary>
    public Thickness Indent => new(DependsKey != null ? 22 : 0, 0, 0, 0);
    public string Note => !IsAvailable && DependsKey != null ? Loc.T(DependsKey) : Present == false ? Loc.T("F.NotInSource") : "";
    public bool HasNote => Note.Length > 0;
    internal void RaiseTexts() { RaiseAll(); }
}

public sealed class FeatureGroupVm
{
    public required string TitleKey { get; init; }
    public string Title => Loc.T(TitleKey);
    public List<FeatureVm> Features { get; } = new();
}

public sealed class EntryVm : ObservableObject
{
    public required ScanEntry Entry { get; init; }
    public required SelectionNode Node { get; init; }
    public required CategoryKind Kind { get; init; }
    /// <summary>Which item kinds are converted (Items entries count only those).</summary>
    public required Func<ConvertFeature, bool> IsEffective { get; init; }
    public int Count => Entry.ByFeature is { } by && Kind == CategoryKind.Items ? by.Where(x => IsEffective(x.Key)).Sum(x => x.Value) : Entry.Count;
    public PathRef? Path { get; init; }
    public string? PathTip => Path?.Tip;
    /// <summary>Comes from a plain resource pack (hidden while the "Resource pack" feature is off).</summary>
    public bool IsPlainPack => Entry.Root.Name.Equals("ResourcePack", StringComparison.OrdinalIgnoreCase);
    /// <summary>Full path of the entry in the opened session (the root itself for the resource-pack items marker).</summary>
    public string FullPath => Entry.RelPath == ResourcePackConverter.ItemsMarker
        ? System.IO.Path.GetFullPath(Entry.Root.Path)
        : System.IO.Path.GetFullPath(System.IO.Path.Combine(Entry.Root.Path, Entry.RelPath.Replace('/', System.IO.Path.DirectorySeparatorChar)));
    /// <summary>Its pack chip was left out by the user.</summary>
    public bool IsExcludedByPack { get; set; }
    public EntryVm() { }
    public void Hook() => Node.PropertyChanged += (_, _) => OnPropertyChanged(nameof(IsChecked));
    public bool IsChecked { get => Node.IsChecked; set => Node.IsChecked = value; }
    public string Label => Entry.Label;
    public string CountText => CategoryVm.FormatCount(Kind, Count, Entry.CountIsFiles) + (Entry.CountIsFiles ? " · " + AppServices.FormatBytes(Entry.Bytes) : "");
    public bool HasError => Entry.Error != null;
    public string? ErrorTip => Entry.Error == null ? null : Loc.F("Q.BrokenTip", Entry.Error);
}

public sealed class CategoryVm : ObservableObject, ISegment
{
    public CategoryKind Kind { get; }
    /// <summary>Entries shown (plain-pack entries are hidden while that feature is off, see ScanViewModel).</summary>
    public ObservableCollection<EntryVm> Entries { get; } = new();
    /// <summary>Every entry the scan found for this category.</summary>
    public List<EntryVm> AllEntries { get; } = new();
    public Brush Color { get; }
    public string Icon { get; }
    /// <summary>Every category can be switched on/off (header checkbox).</summary>
    public bool HasFlag => true;
    /// <summary>Item kinds shown on their own: subsets of Items.</summary>
    private bool IsPartOfItems => Kind is CategoryKind.PlainItems or CategoryKind.Armor or CategoryKind.Furniture or CategoryKind.Blocks;
    /// <summary>Counted in the hero number (item kinds are already counted as items).</summary>
    public bool CountsInTotal => !IsPartOfItems && Kind is not (CategoryKind.Assets or CategoryKind.ResourcePack);
    public ImageSource? Pixel => Controls.PixelIcons.ForCategory(Kind);
    public event Action? Changed;

    public CategoryVm(CategoryKind kind)
    {
        Kind = kind;
        (Icon, var c) = kind switch
        {
            CategoryKind.Items => ("", "#F59E0B"),
            CategoryKind.Glyphs => ("", "#8B5CF6"),
            CategoryKind.Recipes => ("", "#06B6D4"),
            CategoryKind.ResourcePack => ("", "#EC4899"),
            CategoryKind.Settings => ("", "#3B82F6"),
            CategoryKind.Armor => ("", "#10B981"),
            CategoryKind.Assets => ("", "#14B8A6"),
            _ => ("", "#F97316"),
        };
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c));
        b.Freeze();
        Color = b;
    }

    private FeatureVm? _feature;
    /// <summary>The options-panel switch this category's checkbox mirrors (Items, Glyphs, Recipes, ResourcePack, Settings).</summary>
    public FeatureVm? Feature
    {
        get => _feature;
        set
        {
            if (_feature != null) _feature.PropertyChanged -= OnFeatureChanged;
            _feature = value;
            if (_feature != null) _feature.PropertyChanged += OnFeatureChanged;
        }
    }
    private void OnFeatureChanged(object? s, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(FeatureVm.IsOn)) return;
        OnPropertyChanged(nameof(IsChecked)); OnPropertyChanged(nameof(IsActive));
        Changed?.Invoke();
    }

    private bool _checked = true;
    public bool IsChecked
    {
        get => _feature?.IsOn ?? _checked;
        set
        {
            if (_feature != null) { _feature.IsOn = value; return; }
            if (Set(ref _checked, value)) { Changed?.Invoke(); OnPropertyChanged(nameof(IsActive)); }
        }
    }
    public bool IsActive => !HasFlag || IsChecked;

    private bool _expanded;
    public event Action<CategoryVm>? ExpandedChanged;
    public bool IsExpanded { get => _expanded; set { if (Set(ref _expanded, value)) ExpandedChanged?.Invoke(this); } }

    public string Title => Loc.T("Cat." + Kind);
    public int Count => Entries.Sum(e => e.Count);
    public int SelectedCount => Entries.Where(e => e.IsChecked).Sum(e => e.Count);
    public int Files => Entries.Sum(e => e.Entry.Files);
    public long Bytes => Entries.Sum(e => e.Entry.Bytes);
    public int Broken => Entries.Count(e => e.HasError);
    public double Weight => Math.Max(1, Files);
    public string CountText
    {
        get
        {
            bool files = Kind is CategoryKind.ResourcePack or CategoryKind.Assets;
            int n = Entries.Where(e => e.IsChecked).Sum(e => e.Count);
            var s = FormatCount(Kind, n, files);
            if (files) s = AppServices.FormatBytes(Entries.Where(e => e.IsChecked).Sum(e => e.Entry.Bytes)) + " · " + s;
            return s;
        }
    }
    public string SubText => (IsPartOfItems ? Loc.T("Q.PartOfItems") + " · " : "") + Loc.F("Q.CountFiles", Entries.Count);
    public string BrokenText => Loc.F("Q.Broken", Broken);

    public static string FormatCount(CategoryKind k, int n, bool files) =>
        files ? Loc.F("Q.CountFiles", n) : k is CategoryKind.Items or CategoryKind.PlainItems or CategoryKind.Armor or CategoryKind.Furniture or CategoryKind.Blocks ? Loc.F("Q.CountItems", n) : Loc.F("Q.CountEntries", n);

    public void Refresh()
    {
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(SelectedCount));
    }
}
