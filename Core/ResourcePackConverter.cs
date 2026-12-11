using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NexoConverter.Core;

/// <summary>
/// A plain Minecraft resource pack (assets/&lt;ns&gt;/models, textures ...) without ItemsAdder/Oraxen configs, as
/// shipped by MMOItems / ModelEngine / cosmetics packs. The pack is copied to pack/external_packs/&lt;Pack&gt; and a
/// Nexo item is generated for every custom model:
/// <list type="bullet">
/// <item>vanilla override files (assets/minecraft/models/item/&lt;material&gt;.json with custom_model_data predicates):
///   one item per override, same material and same custom_model_data, so plugins that refer to the CMD
///   (MMOItems "custom-model-data: 10001") keep working. The override file itself is not copied, Nexo regenerates it.</item>
/// <item>1.21.4+ item definitions (assets/&lt;ns&gt;/items/&lt;id&gt;.json): one item using the model it points to.</item>
/// <item>models nothing else uses (not a parent, not in an override) outside minecraft/models/item|block: one PAPER item each.</item>
/// </list>
/// Fonts, atlases, sounds, shaders are kept in the external pack unchanged.
/// </summary>
public sealed class ResourcePackConverter : IConverter
{
    public string Name => "ResourcePack";

    /// <summary>Pseudo path: excluding it (ConvertOptions.Excluded) skips item generation; the runner drops a marker file.</summary>
    public const string ItemsMarker = "#items";
    public const string NoItemsFile = ".nexoconv-noitems";
    /// <summary>Work dirs are named after the converter, so the runner passes the real pack name in this file.</summary>
    public const string NameFile = ".nexoconv-name";

    public bool Detect(string dir)
    {
        var assets = Path.Combine(dir, "assets");
        if (!Directory.Exists(assets)) return false;
        // IA/Oraxen/Nexo layouts are handled by their own converters
        foreach (var d in new[] { "contents", "items", "configs" })
            if (Directory.Exists(Path.Combine(dir, d))) return false;
        try
        {
            return Directory.EnumerateDirectories(assets).Any(ns => Directory.Exists(Path.Combine(ns, "models")) || Directory.Exists(Path.Combine(ns, "items")));
        }
        catch { return false; }
    }

    public sealed record PlannedItem(string Id, string Material, string Model, int? Cmd, string Source);

    public sealed class Plan
    {
        public string PackName = "";
        public List<PlannedItem> Items { get; } = new();
        /// <summary>Pack-relative paths (forward slashes) not copied because Nexo regenerates them.</summary>
        public HashSet<string> Excluded { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Warnings { get; } = new();
    }

    public void Convert(string workDir, string nexoFolder, ConvertOptions options, ILog log, CancellationToken ct)
    {
        var plan = BuildPlan(workDir);
        var nameFile = Path.Combine(workDir, NameFile);
        if (File.Exists(nameFile)) plan.PackName = File.ReadAllText(nameFile).Trim();
        if (File.Exists(Path.Combine(workDir, NoItemsFile))) plan.Items.Clear();
        log.Info($"Resource pack <gold>{plan.PackName}</gold>: {plan.Items.Count} item(s) from models");
        foreach (var w in plan.Warnings) log.Warn(w);

        if (options.ConvertResourcePack)
        {
            log.Progress(0.1, "pack copy");
            var target = Path.Combine(nexoFolder, "pack", "external_packs", plan.PackName);
            FileUtil.CopyRecursively(workDir, target, include: rel =>
                !plan.Excluded.Contains(rel) && (rel.StartsWith("assets", StringComparison.OrdinalIgnoreCase)
                                                 || rel.Equals("pack.mcmeta", StringComparison.OrdinalIgnoreCase)
                                                 || rel.Equals("pack.png", StringComparison.OrdinalIgnoreCase)));
        }

        if (options.ConvertItems && plan.Items.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            log.Progress(0.7, "items");
            var root = new YMap();
            foreach (var it in plan.Items)
            {
                var item = new YMap();
                item["itemname"] = "<white>" + Title(it.Id);
                item["material"] = it.Material;
                var pack = new YMap();
                pack["model"] = it.Model;
                if (it.Cmd != null) pack["custom_model_data"] = it.Cmd.Value;
                item["Pack"] = pack;
                root[it.Id] = item;
            }
            var file = Path.Combine(nexoFolder, "items", "resourcepack", plan.PackName + ".yml");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            YamlIO.Save(root, file);
            log.Success($"Wrote {plan.Items.Count} item(s) to items/resourcepack/{plan.PackName}.yml");
        }
        log.Progress(1.0, "done");
    }

    // ------------------------------------------------------------------ planning (also used by RootDeduper)

    public static Plan BuildPlan(string dir)
    {
        var plan = new Plan { PackName = PackId(dir) };
        var assets = Path.Combine(dir, "assets");
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);     // "ns:path" models in overrides / item defs
        var parents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);  // models used as parent
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string UniqueId(string baseName)
        {
            var id = Regex.Replace(baseName.ToLowerInvariant(), "[^a-z0-9_]", "_").Trim('_');
            if (id.Length == 0) id = "item";
            var cand = id;
            for (int i = 2; ids.Contains(cand); i++) cand = $"{id}_{i}";
            ids.Add(cand);
            return cand;
        }

        // 1. vanilla overrides
        var vanillaItems = Path.Combine(assets, "minecraft", "models", "item");
        if (Directory.Exists(vanillaItems))
        {
            foreach (var f in Directory.EnumerateFiles(vanillaItems, "*.json"))
            {
                var json = ReadJson(f);
                if (json?["overrides"] is not JsonArray overrides) continue;
                string material = Path.GetFileNameWithoutExtension(f).ToUpperInvariant();
                bool any = false;
                int missing = 0;
                foreach (var o in overrides)
                {
                    var pred = o?["predicate"] as JsonObject;
                    var model = o?["model"]?.GetValue<string>();
                    if (pred == null || model == null || pred["custom_model_data"] == null) continue;
                    any = true;
                    var full = FullModel(model);
                    used.Add(full);
                    if (!ModelExists(assets, full)) { missing++; continue; }   // cumulative packs list other packs' models
                    if (pred.Count > 1)
                    {
                        // pulling / charged / damage variants of a CMD item: the model stays in the pack, no own item
                        continue;
                    }
                    int cmd;
                    try { cmd = (int)Math.Round(pred["custom_model_data"]!.GetValue<double>()); } catch { continue; }
                    plan.Items.Add(new PlannedItem(UniqueId(Path.GetFileName(model)), material, full, cmd, Rel(dir, f)));
                }
                if (missing > 0)
                    plan.Warnings.Add($"{Rel(dir, f)}: {missing} override(s) point to models that are not in this pack, skipped");
                if (any)
                {
                    plan.Excluded.Add(Rel(dir, f));
                    var variants = overrides.Count(o => (o?["predicate"] as JsonObject)?.Count > 1);
                    if (variants > 0)
                        plan.Warnings.Add($"{Rel(dir, f)}: {variants} state override(s) (pulling/charged/...) are not converted, only the base models");
                }
            }
        }

        // 2. 1.21.4+ item definitions
        if (Directory.Exists(assets))
        {
            foreach (var nsDir in Directory.EnumerateDirectories(assets))
            {
                string ns = Path.GetFileName(nsDir);
                var itemsDir = Path.Combine(nsDir, "items");
                if (!Directory.Exists(itemsDir)) continue;
                foreach (var f in Directory.EnumerateFiles(itemsDir, "*.json", SearchOption.AllDirectories))
                {
                    var json = ReadJson(f);
                    var models = new List<string>();
                    CollectModels(json?["model"], models);
                    if (models.Count == 0) continue;
                    foreach (var m in models) used.Add(FullModel(m));
                    if (ns.Equals("minecraft", StringComparison.OrdinalIgnoreCase))
                    {
                        // vanilla item redefinition (select on custom_model_data ...): regenerated by Nexo
                        plan.Excluded.Add(Rel(dir, f));
                        continue;
                    }
                    var rel = Path.GetRelativePath(itemsDir, f).Replace('\\', '/');
                    plan.Items.Add(new PlannedItem(UniqueId(Path.GetFileNameWithoutExtension(rel)), "PAPER", FullModel(models[0]), null, Rel(dir, f)));
                    if (models.Distinct().Count() > 1)
                        plan.Warnings.Add($"{Rel(dir, f)} switches between {models.Distinct().Count()} models; the item uses the first one ({models[0]})");
                }
            }
        }

        // 3. standalone models
        var candidates = new List<(string full, string file)>();
        if (Directory.Exists(assets))
        {
            foreach (var nsDir in Directory.EnumerateDirectories(assets))
            {
                string ns = Path.GetFileName(nsDir);
                var modelsDir = Path.Combine(nsDir, "models");
                if (!Directory.Exists(modelsDir)) continue;
                foreach (var f in Directory.EnumerateFiles(modelsDir, "*.json", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(modelsDir, f).Replace('\\', '/');
                    var path = rel[..^5];
                    var json = ReadJson(f);
                    var parent = json?["parent"]?.GetValue<string>();
                    if (parent != null) parents.Add(FullModel(parent));
                    if (ns.Equals("minecraft", StringComparison.OrdinalIgnoreCase)
                        && (path.StartsWith("item/") || path.StartsWith("block/") || path.StartsWith("builtin/"))) continue;
                    candidates.Add((ns + ":" + path, f));
                }
            }
        }
        foreach (var (full, f) in candidates)
        {
            if (used.Contains(full) || parents.Contains(full)) continue;
            plan.Items.Add(new PlannedItem(UniqueId(Path.GetFileNameWithoutExtension(f)), "PAPER", full, null, Rel(dir, f)));
        }
        return plan;
    }

    private static void CollectModels(JsonNode? n, List<string> into)
    {
        switch (n)
        {
            case JsonObject o:
                if (o["type"]?.GetValue<string>() is string t && t.EndsWith("model") && o["model"] is JsonValue v
                    && v.TryGetValue<string>(out var m)) into.Add(m);
                foreach (var kv in o) if (kv.Key != "tints") CollectModels(kv.Value, into);
                break;
            case JsonArray a:
                foreach (var x in a) CollectModels(x, into);
                break;
        }
    }

    private static bool ModelExists(string assets, string full)
    {
        int c = full.IndexOf(':');
        var path = Path.Combine(assets, full[..c], "models", full[(c + 1)..].Replace('/', Path.DirectorySeparatorChar) + ".json");
        return File.Exists(path);
    }

    /// <summary>Asset namespaces other than minecraft (used to match a pack with its ItemsAdder setup).</summary>
    public static HashSet<string> CustomNamespaces(string dir)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var assets = Path.Combine(dir, "assets");
        if (Directory.Exists(assets))
            foreach (var ns in Directory.EnumerateDirectories(assets))
            {
                var n = Path.GetFileName(ns);
                if (!n.Equals("minecraft", StringComparison.OrdinalIgnoreCase)) set.Add(n);
            }
        return set;
    }

    private static string FullModel(string m) => m.Contains(':') ? m.ToLowerInvariant() : "minecraft:" + m.ToLowerInvariant();

    private static JsonNode? ReadJson(string f)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(f), documentOptions: new JsonDocumentOptions
            { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch { return null; }
    }

    private static string Rel(string dir, string f) => Path.GetRelativePath(dir, f).Replace('\\', '/');

    /// <summary>Folder name -> pack id ("Blood Dagger" -> "blood_dagger").</summary>
    public static string PackId(string dir)
    {
        var name = Path.GetFileName(dir.TrimEnd('\\', '/'));
        var id = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9_]+", "_").Trim('_');
        return id.Length == 0 ? "resourcepack" : id;
    }

    private static string Title(string id) =>
        string.Join(' ', id.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
}
