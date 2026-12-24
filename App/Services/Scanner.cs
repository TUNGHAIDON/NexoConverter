using System.IO;
using NexoConverter.Core;
using NexoConverter.ItemsAdder;

namespace NexoConverter.App.Services;

public enum CategoryKind { Items, PlainItems, Armor, Furniture, Blocks, Glyphs, Recipes, Assets, ResourcePack, Settings }

/// <summary>A selectable piece of input: a file or folder relative to a plugin root.</summary>
public sealed class ScanEntry
{
    public required PluginRoot Root { get; init; }
    /// <summary>Path relative to the root, forward slashes (what goes into ConvertOptions.Excluded).</summary>
    public required string RelPath { get; init; }
    public required string Label { get; init; }
    /// <summary>Number of entries (items, glyphs, recipes...) or files for pack entries.</summary>
    public int Count { get; set; }
    /// <summary>Items entries: how many of <see cref="Count"/> belong to each item kind.</summary>
    public Dictionary<ConvertFeature, int>? ByFeature { get; set; }
    public int Files { get; set; }
    public long Bytes { get; set; }
    public string? Error { get; set; }
    public bool CountIsFiles { get; init; }
}

public sealed class ScanCategory
{
    public required CategoryKind Kind { get; init; }
    public List<ScanEntry> Entries { get; } = new();
    public int Count => Entries.Sum(e => e.Count);
    public int Files => Entries.Sum(e => e.Files);
    public long Bytes => Entries.Sum(e => e.Bytes);
    public int Broken => Entries.Count(e => e.Error != null);
}

public sealed class ScanResult
{
    public List<ScanCategory> Categories { get; } = new();
    public int TotalFiles { get; set; }
    public long TotalBytes { get; set; }
    public int ItemCount => Categories.FirstOrDefault(c => c.Kind == CategoryKind.Items)?.Count ?? 0;
    /// <summary>Content features the converters will produce from this input (cheap detection, see Scanner).</summary>
    public HashSet<ConvertFeature> Present { get; } = new();
}

/// <summary>Inspects detected plugin roots and builds the category list shown on the Quick-convert page.</summary>
public static class Scanner
{
    /// <summary>Share of the progress bar spent listing files before the roots are read.</summary>
    private const double WalkShare = 0.15;

    /// <param name="progress">Optional: fraction 0..1 done (called from the scanning thread).</param>
    /// <param name="onPack">Optional: the root being read, and the pack folder inside it (ItemsAdder contents/PACK; null for the root as a whole).</param>
    public static ScanResult Scan(IReadOnlyList<PluginRoot> roots, CancellationToken ct, Action<double>? progress = null, Action<PluginRoot, string?>? onPack = null)
    {
        var cats = new Dictionary<CategoryKind, ScanCategory>();
        ScanCategory Cat(CategoryKind k) => cats.TryGetValue(k, out var c) ? c : cats[k] = new ScanCategory { Kind = k };
        var result = new ScanResult();
        void Report(double f) => progress?.Invoke(Math.Clamp(f, 0, 1));

        // list every root first: the file counts weight each root's share of the bar
        var walks = new List<List<FileInfo>>(roots.Count);
        for (int i = 0; i < roots.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            walks.Add(SafeWalk(roots[i].Path, ct));
            Report(WalkShare * (i + 1) / roots.Count);
        }
        double total = Math.Max(1, walks.Sum(w => Math.Max(1, w.Count))), done = 0;

        for (int i = 0; i < roots.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var root = roots[i];
            onPack?.Invoke(root, null);
            var files = walks[i];
            double share = Math.Max(1, files.Count) / total, start = done;
            void Part(double f) => Report(WalkShare + (1 - WalkShare) * (start + share * Math.Clamp(f, 0, 1)));
            result.TotalFiles += files.Count;
            result.TotalBytes += files.Sum(f => f.Length);
            // a native Nexo folder has the Oraxen layout (items/, glyphs/, pack/)
            if (root.Name.Equals("Oraxen", StringComparison.OrdinalIgnoreCase) || root.Name.Equals("Nexo", StringComparison.OrdinalIgnoreCase))
                ScanOraxen(root, Cat, result.Present, ct, Part);
            else if (root.Name.Equals("ResourcePack", StringComparison.OrdinalIgnoreCase))
                ScanResourcePack(root, Cat, result.Present, ct, Part);
            else ScanItemsAdder(root, Cat, result.Present, ct, Part, ns => onPack?.Invoke(root, ns));
            DetectPackFeatures(files, result.Present);
            done += share;
            Report(WalkShare + (1 - WalkShare) * done);
        }
        Report(1);

        foreach (var k in Enum.GetValues<CategoryKind>())
            if (cats.TryGetValue(k, out var c) && c.Entries.Count > 0) result.Categories.Add(c);
        foreach (var c in result.Categories)
            switch (c.Kind)
            {
                case CategoryKind.Items: result.Present.Add(ConvertFeature.Items); break;
                case CategoryKind.Glyphs: result.Present.Add(ConvertFeature.Glyphs); break;
                case CategoryKind.Recipes: result.Present.Add(ConvertFeature.Recipes); break;
                case CategoryKind.ResourcePack: result.Present.Add(ConvertFeature.ResourcePack); break;
            }
        return result;
    }

    /// <summary>Sound files and painting textures anywhere in a root's resource pack folders.</summary>
    private static void DetectPackFeatures(List<FileInfo> files, HashSet<ConvertFeature> present)
    {
        foreach (var f in files)
        {
            var p = f.FullName.Replace('\\', '/');
            if (p.EndsWith("/sounds.json", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase))
                present.Add(ConvertFeature.Sounds);
            else if (p.Contains("/textures/painting/", StringComparison.OrdinalIgnoreCase))
                present.Add(ConvertFeature.Paintings);
        }
    }

    /// <summary>Adds the Items entries of a root's files (all at once: a template may be in another file).</summary>
    private static void AddItems(Func<CategoryKind, ScanCategory> cat, HashSet<ConvertFeature> present, List<(ScanEntry Entry, List<KeyValuePair<string, YMap>> Items)> files)
    {
        var all = new Dictionary<string, YMap>(StringComparer.Ordinal);
        foreach (var kv in files.SelectMany(f => f.Items)) all.TryAdd(kv.Key, kv.Value);
        foreach (var (e, items) in files) AddItems(cat, present, e, FeatureFilter.ClassifyAll(items, all).Values);
    }

    /// <summary>Adds the Items entry of one file and, for the kinds with their own category, the part of it they take.</summary>
    private static void AddItems(Func<CategoryKind, ScanCategory> cat, HashSet<ConvertFeature> present, ScanEntry e, IEnumerable<ItemTraits> kinds)
    {
        e.ByFeature = kinds.GroupBy(FeatureOf).ToDictionary(g => g.Key, g => g.Count());
        e.Count = e.ByFeature.Values.Sum();
        cat(CategoryKind.Items).Entries.Add(e);
        foreach (var (f, n) in e.ByFeature)
        {
            present.Add(f);
            CategoryKind? kind = f switch
            {
                ConvertFeature.PlainItems => CategoryKind.PlainItems,
                ConvertFeature.PlayerArmor => CategoryKind.Armor,
                ConvertFeature.Furniture => CategoryKind.Furniture,
                ConvertFeature.Blocks => CategoryKind.Blocks,
                _ => null,
            };
            if (kind is { } k) cat(k).Entries.Add(new ScanEntry { Root = e.Root, RelPath = e.RelPath, Label = e.Label, Count = n, Files = e.Files, Bytes = e.Bytes });
        }
    }

    private static ConvertFeature FeatureOf(ItemTraits t) => t switch
    {
        ItemTraits.Elytra => ConvertFeature.Elytras,
        ItemTraits.PlayerArmor => ConvertFeature.PlayerArmor,
        ItemTraits.MobArmor => ConvertFeature.MobArmor,
        ItemTraits.MusicDisc => ConvertFeature.MusicDiscs,
        ItemTraits.Painting => ConvertFeature.Paintings,
        ItemTraits.Furniture => ConvertFeature.Furniture,
        ItemTraits.Block => ConvertFeature.Blocks,
        _ => ConvertFeature.PlainItems,
    };

    // ------------------------------------------------------------------ plain resource pack
    private static void ScanResourcePack(PluginRoot root, Func<CategoryKind, ScanCategory> cat, HashSet<ConvertFeature> present, CancellationToken ct, Action<double> report)
    {
        ct.ThrowIfCancellationRequested();
        var plan = ResourcePackConverter.BuildPlan(root.Path);
        report(0.5);
        ct.ThrowIfCancellationRequested();
        string prefix = "Pack " + plan.PackName;
        if (plan.Items.Count > 0)
            AddItems(cat, present, new ScanEntry
            {
                Root = root, RelPath = ResourcePackConverter.ItemsMarker, Label = $"{prefix} · models → items",
                Files = plan.Items.Select(i => i.Source).Distinct().Count(),
            }, FeatureFilter.ClassifyAll(plan.Items.Select(i => KeyValuePair.Create(i.Id, new YMap { ["material"] = i.Material }))).Values);
        foreach (var ns in FileUtil.List(Path.Combine(root.Path, "assets")).Where(Directory.Exists))
        {
            ct.ThrowIfCancellationRequested();
            var rel = FileUtil.Rel(root.Path, ns);
            var fs = SafeWalk(ns, ct);
            cat(CategoryKind.ResourcePack).Entries.Add(new ScanEntry
            {
                Root = root, RelPath = rel, Label = $"{prefix} · {rel}", CountIsFiles = true,
                Count = fs.Count, Files = fs.Count, Bytes = fs.Sum(x => x.Length),
            });
        }
    }

    // ------------------------------------------------------------------ Oraxen
    private static void ScanOraxen(PluginRoot root, Func<CategoryKind, ScanCategory> cat, HashSet<ConvertFeature> present, CancellationToken ct, Action<double> report)
    {
        string prefix = root.Name;
        bool isNexo = root.Name.Equals("Nexo", StringComparison.OrdinalIgnoreCase);
        var itemFiles = new List<(ScanEntry, List<KeyValuePair<string, YMap>>)>();
        void YamlDir(string sub, CategoryKind kind, bool deep)
        {
            var dir = Path.Combine(root.Path, sub);
            if (!Directory.Exists(dir)) return;
            foreach (var f in FileUtil.ListYamlFiles(dir, deep).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                var rel = FileUtil.Rel(root.Path, f);
                var e = new ScanEntry { Root = root, RelPath = rel, Label = $"{prefix} · {rel}", Files = 1, Bytes = Len(f) };
                var children = new List<KeyValuePair<string, YMap>>();
                try { children = Nodes.ChildMaps(YamlIO.Load(f)).ToList(); } catch (Exception ex) { e.Error = ex.Message; }
                e.Count = children.Count;
                if (kind == CategoryKind.Items) itemFiles.Add((e, children)); else cat(kind).Entries.Add(e);
            }
        }
        // what the converter copies besides items/glyphs/recipes/pack (the Nexo passthrough takes only sounds.yml)
        if (File.Exists(Path.Combine(root.Path, "sound.yml")) || File.Exists(Path.Combine(root.Path, "sounds.yml"))) present.Add(ConvertFeature.Sounds);
        if (!isNexo)
        {
            if (File.Exists(Path.Combine(root.Path, "settings.yml")) || File.Exists(Path.Combine(root.Path, "mechanics.yml"))
                || Directory.Exists(Path.Combine(root.Path, "messages")))
                present.Add(ConvertFeature.Settings);
            if (File.Exists(Path.Combine(root.Path, "paintings.yml"))) present.Add(ConvertFeature.Paintings);
            if (Directory.Exists(Path.Combine(root.Path, "dialogs"))) present.Add(ConvertFeature.Dialogs);
        }
        YamlDir("items", CategoryKind.Items, true);
        AddItems(cat, present, itemFiles);
        report(0.5);
        YamlDir("glyphs", CategoryKind.Glyphs, true);
        report(0.65);
        YamlDir("recipes", CategoryKind.Recipes, true);
        report(0.8);

        var pack = Path.Combine(root.Path, "pack");
        if (Directory.Exists(pack))
        {
            foreach (var child in FileUtil.List(pack))
            {
                ct.ThrowIfCancellationRequested();
                var rel = FileUtil.Rel(root.Path, child);
                var fs = Directory.Exists(child) ? SafeWalk(child, ct) : new List<FileInfo> { new(child) };
                cat(CategoryKind.Assets).Entries.Add(new ScanEntry
                {
                    Root = root, RelPath = rel, Label = $"{prefix} · {rel}", CountIsFiles = true,
                    Count = fs.Count, Files = fs.Count, Bytes = fs.Sum(x => x.Length),
                });
            }
        }

        foreach (var name in new[] { "settings.yml", "sound.yml", "mechanics.yml", "messages", "languages" })
        {
            var p = Path.Combine(root.Path, name);
            if (File.Exists(p))
            {
                var e = new ScanEntry { Root = root, RelPath = name, Label = $"{prefix} · {name}", Count = 1, Files = 1, Bytes = Len(p) };
                try { YamlIO.Load(p); } catch (Exception ex) { e.Error = ex.Message; }
                cat(CategoryKind.Settings).Entries.Add(e);
            }
            else if (Directory.Exists(p))
            {
                var fs = SafeWalk(p, ct);
                cat(CategoryKind.Settings).Entries.Add(new ScanEntry
                {
                    Root = root, RelPath = name, Label = $"{prefix} · {name}/", CountIsFiles = true,
                    Count = fs.Count, Files = fs.Count, Bytes = fs.Sum(x => x.Length),
                });
            }
        }
    }

    // ------------------------------------------------------------------ ItemsAdder
    private static void ScanItemsAdder(PluginRoot root, Func<CategoryKind, ScanCategory> cat, HashSet<ConvertFeature> present, CancellationToken ct, Action<double> report, Action<string> onPack)
    {
        string prefix = root.Name;
        var contents = Path.Combine(root.Path, "contents");
        var itemFiles = new List<(ScanEntry, List<KeyValuePair<string, YMap>>)>();
        void ScanConfig(string f, string name)
        {
            ct.ThrowIfCancellationRequested();
            var rel = FileUtil.Rel(root.Path, f);
            var label = $"{prefix} · {name}";
            long len = Len(f);
            YMap? y = null; string? err = null;
            try { y = YamlIO.Load(f); } catch (Exception ex) { err = ex.Message; }

            int glyphs = 0, recipes = 0;
            if (y != null)
            {
                glyphs = Nodes.ChildMaps(Nodes.Map(y, "font_images")).Count();
                foreach (var kv in Nodes.ChildMaps(Nodes.Map(y, "recipes")))
                    recipes += Nodes.ChildMaps(kv.Value).Count();
            }

            void Add(CategoryKind k, int count)
            {
                if (count == 0) return;
                cat(k).Entries.Add(new ScanEntry { Root = root, RelPath = rel, Label = label, Count = count, Files = 1, Bytes = len });
            }
            var itemSec = Nodes.ChildMaps(Nodes.Map(y, "items")).ToList();
            if (itemSec.Count > 0 || err != null)
                itemFiles.Add((new ScanEntry { Root = root, RelPath = rel, Label = label, Files = 1, Bytes = len, Error = err }, itemSec));
            Add(CategoryKind.Glyphs, glyphs);
            Add(CategoryKind.Recipes, recipes);
        }

        var nsDirs = FileUtil.List(contents).Where(Directory.Exists).ToList();
        var configFiles = ItemsAdderConverter.ConfigFiles(root.Path);
        int nsDone = 0;
        foreach (var nsDir in nsDirs)
        {
            ct.ThrowIfCancellationRequested();
            report(0.9 * nsDone++ / nsDirs.Count);
            var ns = Path.GetFileName(nsDir);
            onPack(ns);
            var configs = Path.Combine(nsDir, "configs") + Path.DirectorySeparatorChar;
            foreach (var f in configFiles.Where(x => x.StartsWith(nsDir + Path.DirectorySeparatorChar, StringComparison.Ordinal)).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                ScanConfig(f, $"{ns}/{FileUtil.Rel(f.StartsWith(configs, StringComparison.Ordinal) ? configs : nsDir, f)}");

            foreach (var sub in new[] { "resourcepack", "textures", "models", "sounds" })
            {
                var d = Path.Combine(nsDir, sub);
                if (!Directory.Exists(d)) continue;
                var fs = SafeWalk(d, ct);
                if (fs.Count == 0) continue;
                cat(CategoryKind.Assets).Entries.Add(new ScanEntry
                {
                    Root = root, RelPath = FileUtil.Rel(root.Path, d), Label = $"{prefix} · {ns}/{sub}", CountIsFiles = true,
                    Count = fs.Count, Files = fs.Count, Bytes = fs.Sum(x => x.Length),
                });
            }
        }

        var itemsPacks = Path.Combine(root.Path, "data", "items_packs") + Path.DirectorySeparatorChar;
        foreach (var f in configFiles.Where(x => x.StartsWith(itemsPacks, StringComparison.Ordinal)))
            ScanConfig(f, "data/items_packs/" + FileUtil.Rel(itemsPacks, f));
        AddItems(cat, present, itemFiles);

        var rp = Path.Combine(root.Path, "data", "resource_pack");
        if (Directory.Exists(rp))
        {
            var fs = SafeWalk(rp, ct);
            cat(CategoryKind.Assets).Entries.Add(new ScanEntry
            {
                Root = root, RelPath = "data/resource_pack", Label = $"{prefix} · data/resource_pack", CountIsFiles = true,
                Count = fs.Count, Files = fs.Count, Bytes = fs.Sum(x => x.Length),
            });
        }

        var cfg = Path.Combine(root.Path, "config.yml");
        if (File.Exists(cfg))
        {
            var e = new ScanEntry { Root = root, RelPath = "config.yml", Label = $"{prefix} · config.yml", Count = 1, Files = 1, Bytes = Len(cfg) };
            try { YamlIO.Load(cfg); } catch (Exception ex) { e.Error = ex.Message; }
            cat(CategoryKind.Settings).Entries.Add(e);
        }
    }

    private static long Len(string f) { try { return new FileInfo(f).Length; } catch { return 0; } }

    private static List<FileInfo> SafeWalk(string dir, CancellationToken ct)
    {
        var list = new List<FileInfo>();
        try
        {
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            {
                if ((list.Count & 255) == 0) ct.ThrowIfCancellationRequested();
                list.Add(f);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        return list;
    }
}
