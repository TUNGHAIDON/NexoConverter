using System.IO;
using NexoConverter.Core;

namespace NexoConverter.App.Services;

public enum CategoryKind { Items, Glyphs, Recipes, ResourcePack, Settings, Armor, Furniture }

/// <summary>A selectable piece of input: a file or folder relative to a plugin root.</summary>
public sealed class ScanEntry
{
    public required PluginRoot Root { get; init; }
    /// <summary>Path relative to the root, forward slashes (what goes into ConvertOptions.Excluded).</summary>
    public required string RelPath { get; init; }
    public required string Label { get; init; }
    /// <summary>Number of entries (items, glyphs, recipes...) or files for pack entries.</summary>
    public int Count { get; set; }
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
}

/// <summary>Inspects detected plugin roots and builds the category list shown on the Quick-convert page.</summary>
public static class Scanner
{
    public static ScanResult Scan(IReadOnlyList<PluginRoot> roots, CancellationToken ct)
    {
        var cats = new Dictionary<CategoryKind, ScanCategory>();
        ScanCategory Cat(CategoryKind k) => cats.TryGetValue(k, out var c) ? c : cats[k] = new ScanCategory { Kind = k };
        var result = new ScanResult();

        foreach (var root in roots)
        {
            ct.ThrowIfCancellationRequested();
            var files = SafeWalk(root.Path);
            result.TotalFiles += files.Count;
            result.TotalBytes += files.Sum(f => f.Length);
            // a native Nexo folder has the Oraxen layout (items/, glyphs/, pack/)
            if (root.Name.Equals("Oraxen", StringComparison.OrdinalIgnoreCase) || root.Name.Equals("Nexo", StringComparison.OrdinalIgnoreCase))
                ScanOraxen(root, Cat, ct);
            else if (root.Name.Equals("ResourcePack", StringComparison.OrdinalIgnoreCase))
                ScanResourcePack(root, Cat, ct);
            else ScanItemsAdder(root, Cat, ct);
        }

        foreach (var k in Enum.GetValues<CategoryKind>())
            if (cats.TryGetValue(k, out var c) && c.Entries.Count > 0) result.Categories.Add(c);
        return result;
    }

    // ------------------------------------------------------------------ plain resource pack
    private static void ScanResourcePack(PluginRoot root, Func<CategoryKind, ScanCategory> cat, CancellationToken ct)
    {
        var plan = ResourcePackConverter.BuildPlan(root.Path);
        string prefix = "Pack " + plan.PackName;
        if (plan.Items.Count > 0)
            cat(CategoryKind.Items).Entries.Add(new ScanEntry
            {
                Root = root, RelPath = ResourcePackConverter.ItemsMarker, Label = $"{prefix} · models → items",
                Count = plan.Items.Count, Files = plan.Items.Select(i => i.Source).Distinct().Count(),
            });
        foreach (var ns in FileUtil.List(Path.Combine(root.Path, "assets")).Where(Directory.Exists))
        {
            ct.ThrowIfCancellationRequested();
            var rel = FileUtil.Rel(root.Path, ns);
            var fs = SafeWalk(ns);
            cat(CategoryKind.ResourcePack).Entries.Add(new ScanEntry
            {
                Root = root, RelPath = rel, Label = $"{prefix} · {rel}", CountIsFiles = true,
                Count = fs.Count, Files = fs.Count, Bytes = fs.Sum(x => x.Length),
            });
        }
    }

    // ------------------------------------------------------------------ Oraxen
    private static void ScanOraxen(PluginRoot root, Func<CategoryKind, ScanCategory> cat, CancellationToken ct)
    {
        string prefix = root.Name;
        void YamlDir(string sub, CategoryKind kind, bool deep)
        {
            var dir = Path.Combine(root.Path, sub);
            if (!Directory.Exists(dir)) return;
            foreach (var f in FileUtil.ListYamlFiles(dir, deep).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                var rel = FileUtil.Rel(root.Path, f);
                var e = new ScanEntry { Root = root, RelPath = rel, Label = $"{prefix} · {rel}", Files = 1, Bytes = Len(f) };
                try { e.Count = Nodes.ChildMaps(YamlIO.Load(f)).Count(); }
                catch (Exception ex) { e.Error = ex.Message; }
                cat(kind).Entries.Add(e);
            }
        }
        YamlDir("items", CategoryKind.Items, true);
        YamlDir("glyphs", CategoryKind.Glyphs, true);
        YamlDir("recipes", CategoryKind.Recipes, true);

        var pack = Path.Combine(root.Path, "pack");
        if (Directory.Exists(pack))
        {
            foreach (var child in FileUtil.List(pack))
            {
                ct.ThrowIfCancellationRequested();
                var rel = FileUtil.Rel(root.Path, child);
                var fs = Directory.Exists(child) ? SafeWalk(child) : new List<FileInfo> { new(child) };
                cat(CategoryKind.ResourcePack).Entries.Add(new ScanEntry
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
                var fs = SafeWalk(p);
                cat(CategoryKind.Settings).Entries.Add(new ScanEntry
                {
                    Root = root, RelPath = name, Label = $"{prefix} · {name}/", CountIsFiles = true,
                    Count = fs.Count, Files = fs.Count, Bytes = fs.Sum(x => x.Length),
                });
            }
        }
    }

    // ------------------------------------------------------------------ ItemsAdder
    private static void ScanItemsAdder(PluginRoot root, Func<CategoryKind, ScanCategory> cat, CancellationToken ct)
    {
        string prefix = root.Name;
        var contents = Path.Combine(root.Path, "contents");
        foreach (var nsDir in FileUtil.List(contents).Where(Directory.Exists))
        {
            ct.ThrowIfCancellationRequested();
            var ns = Path.GetFileName(nsDir);
            var configs = Path.Combine(nsDir, "configs");
            if (Directory.Exists(configs))
            {
                foreach (var f in FileUtil.ListYamlFiles(configs, true).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    ct.ThrowIfCancellationRequested();
                    var rel = FileUtil.Rel(root.Path, f);
                    var label = $"{prefix} · {ns}/{FileUtil.Rel(configs, f)}";
                    long len = Len(f);
                    YMap? y = null; string? err = null;
                    try { y = YamlIO.Load(f); } catch (Exception ex) { err = ex.Message; }

                    int items = 0, glyphs = 0, recipes = 0, armor = 0, furniture = 0;
                    if (y != null)
                    {
                        var itemSec = Nodes.Map(y, "items");
                        foreach (var kv in Nodes.ChildMaps(itemSec))
                        {
                            items++;
                            if (Nodes.Has(kv.Value, "behaviours", "furniture") || Nodes.Has(kv.Value, "specific_properties", "block")
                                || Nodes.Has(kv.Value, "behaviours", "block"))
                                furniture++;
                        }
                        glyphs = Nodes.ChildMaps(Nodes.Map(y, "font_images")).Count();
                        foreach (var kv in Nodes.ChildMaps(Nodes.Map(y, "recipes")))
                            recipes += Nodes.ChildMaps(kv.Value).Count();
                        armor = Nodes.ChildMaps(Nodes.Map(y, "armors_rendering")).Count()
                              + Nodes.ChildMaps(Nodes.Map(y, "equipments")).Count();
                    }

                    void Add(CategoryKind k, int count)
                    {
                        if (count == 0 && !(err != null && k == CategoryKind.Items)) return;
                        cat(k).Entries.Add(new ScanEntry { Root = root, RelPath = rel, Label = label, Count = count, Files = 1, Bytes = len, Error = err });
                    }
                    Add(CategoryKind.Items, items);
                    Add(CategoryKind.Glyphs, glyphs);
                    Add(CategoryKind.Recipes, recipes);
                    Add(CategoryKind.Armor, armor);
                    Add(CategoryKind.Furniture, furniture);
                }
            }

            foreach (var sub in new[] { "resourcepack", "textures", "models", "sounds" })
            {
                var d = Path.Combine(nsDir, sub);
                if (!Directory.Exists(d)) continue;
                var fs = SafeWalk(d);
                if (fs.Count == 0) continue;
                cat(CategoryKind.ResourcePack).Entries.Add(new ScanEntry
                {
                    Root = root, RelPath = FileUtil.Rel(root.Path, d), Label = $"{prefix} · {ns}/{sub}", CountIsFiles = true,
                    Count = fs.Count, Files = fs.Count, Bytes = fs.Sum(x => x.Length),
                });
            }
        }

        var rp = Path.Combine(root.Path, "data", "resource_pack");
        if (Directory.Exists(rp))
        {
            var fs = SafeWalk(rp);
            cat(CategoryKind.ResourcePack).Entries.Add(new ScanEntry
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

    private static List<FileInfo> SafeWalk(string dir)
    {
        try
        {
            return new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).ToList();
        }
        catch { return new List<FileInfo>(); }
    }
}
