using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NexoConverter.Core;

/// <summary>
/// A plain Minecraft resource pack (assets/&lt;ns&gt;/models, textures ...) without ItemsAdder/Oraxen configs, as
/// shipped by MMOItems / ModelEngine / cosmetics packs. Two modes (<see cref="ConvertOptions.PlainPackMode"/>):
/// <list type="bullet">
/// <item><see cref="PlainPackMode.ItemsAdder"/>: the pack becomes an ItemsAdder namespace (contents/&lt;pack&gt;/configs +
///   resourcepack) and runs through the ItemsAdder converter, so the output is the same as for an IA pack:
///   items/itemsadder/&lt;pack&gt;/&lt;pack&gt;.yml and pack/external_packs/ItemsAdder/assets. One item per custom model:
///   <list type="bullet">
///   <item>vanilla override files (assets/minecraft/models/item/&lt;material&gt;.json with custom_model_data predicates):
///     same material and same custom_model_data (resource.model_id), so plugins that refer to the CMD
///     (MMOItems "custom-model-data: 10001") keep working. The override file itself is not copied, Nexo regenerates it.</item>
///   <item>1.21.4+ item definitions (assets/&lt;ns&gt;/items/&lt;id&gt;.json): one item using the model it points to.</item>
///   <item>models nothing else uses (not a parent, not in an override) outside minecraft/models/item|block: one PAPER item each.</item>
///   </list></item>
/// <item><see cref="PlainPackMode.External"/>: a third-party pack: copied unchanged to pack/external_packs/&lt;pack&gt;
///   (like an IA pack's assets, CMD overrides included), no Nexo items.</item>
/// </list>
/// </summary>
public sealed class ResourcePackConverter : IConverter
{
    private readonly IConverter? _itemsAdder;

    /// <param name="itemsAdder">The ItemsAdder converter (Core cannot reference it); needed for <see cref="PlainPackMode.ItemsAdder"/>.</param>
    public ResourcePackConverter(IConverter? itemsAdder = null) => _itemsAdder = itemsAdder;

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
        if (string.IsNullOrEmpty(plan.PackName)) plan.PackName = PackId(Path.GetFileName(workDir.TrimEnd('\\', '/')));
        if (File.Exists(Path.Combine(workDir, NoItemsFile)))
        {
            log.Info($"Resource pack <gold>{plan.PackName}</gold>: models → items left out, assets only");
            plan.Items.Clear();
            plan.Excluded.Clear();   // no items: the CMD override files must stay, nothing regenerates them
        }

        var mode = options.PlainPackMode;
        if (mode == PlainPackMode.ItemsAdder && _itemsAdder == null)
        {
            log.Warn("ItemsAdder converter not available: copying the pack as a third-party pack instead");
            mode = PlainPackMode.External;
        }
        switch (mode)
        {
            case PlainPackMode.External: ConvertExternal(workDir, nexoFolder, options, plan, log); break;
            case PlainPackMode.Nexo: ConvertAsNexo(workDir, nexoFolder, options, plan, log); break;
            default: ConvertAsItemsAdder(workDir, nexoFolder, options, plan, log, ct); break;
        }
        log.Progress(1.0, "done");
    }

    /// <summary>
    /// Native Nexo layout: items/&lt;pack&gt;.yml (one item per model, same material + custom_model_data) and the assets
    /// in pack/assets; the CMD override files are left out because Nexo regenerates them for the items.
    /// </summary>
    private static void ConvertAsNexo(string workDir, string nexoFolder, ConvertOptions options, Plan plan, ILog log)
    {
        log.Info($"Resource pack <gold>{plan.PackName}</gold>: {plan.Items.Count} item(s) from models, Nexo layout (items/{plan.PackName}.yml, pack/assets)");
        foreach (var w in plan.Warnings) log.Warn(w);
        if (options.ConvertItems && plan.Items.Count > 0)
        {
            var y = new YMap();
            foreach (var it in plan.Items)
            {
                var pack = new YMap { ["model"] = it.Model.StartsWith("minecraft:") ? it.Model["minecraft:".Length..] : it.Model };
                var item = new YMap { ["itemname"] = Title(it.Id), ["material"] = it.Material, ["Pack"] = pack };
                // fix: the number stays on the item only, Nexo does not rewrite the vanilla item (CmdComponent)
                if (it.Cmd != null && options.FixKnownBugs) Nodes.Set(item, new List<object?> { it.Cmd.Value }, "Components", "custom_model_data", "floats");
                else if (it.Cmd != null) pack["custom_model_data"] = it.Cmd.Value;
                y[it.Id] = item;
            }
            var file = Path.Combine(nexoFolder, "items", plan.PackName + ".yml");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            YamlIO.Save(y, file);
            log.Success($"items/{plan.PackName}.yml: {plan.Items.Count} item(s)");
        }
        if (!options.ConvertResourcePack) return;
        log.Progress(0.5, "pack copy");
        FileUtil.CopyRecursively(Path.Combine(workDir, "assets"), Path.Combine(nexoFolder, "pack", "assets"),
            include: rel => !plan.Excluded.Contains("assets/" + rel));
        log.Success("Copied the assets to pack/assets");
    }

    /// <summary>Third-party pack: assets, pack.mcmeta and pack.png copied unchanged; no items.</summary>
    private static void ConvertExternal(string workDir, string nexoFolder, ConvertOptions options, Plan plan, ILog log)
    {
        log.Info($"Resource pack <gold>{plan.PackName}</gold>: third-party pack (pack/external_packs/{plan.PackName}), no items");
        if (!options.ConvertResourcePack) return;
        log.Progress(0.1, "pack copy");
        var target = Path.Combine(nexoFolder, "pack", "external_packs", plan.PackName);
        FileUtil.CopyRecursively(workDir, target, include: IsPackFile);
        log.Success($"Copied the pack to pack/external_packs/{plan.PackName}");
    }

    /// <summary>
    /// Builds an ItemsAdder folder next to the work dir (contents/&lt;ns&gt;/configs/&lt;ns&gt;.yml + resourcepack/assets)
    /// and runs the ItemsAdder converter on it, so items and assets land where an IA pack's would.
    /// </summary>
    private void ConvertAsItemsAdder(string workDir, string nexoFolder, ConvertOptions options, Plan plan, ILog log, CancellationToken ct)
    {
        string ns = plan.PackName;
        log.Info($"Resource pack <gold>{plan.PackName}</gold>: {plan.Items.Count} item(s) from models, converted as ItemsAdder namespace <gold>{ns}</gold>");
        foreach (var w in plan.Warnings) log.Warn(w);

        string iaFolder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(workDir).TrimEnd('\\', '/'))!, "ia-" + ns);
        FileUtil.DeleteRecursively(iaFolder);
        string nsDir = Path.Combine(iaFolder, "contents", ns);
        log.Progress(0.05, "prepare");
        FileUtil.CopyRecursively(workDir, Path.Combine(nsDir, "resourcepack"), include: rel =>
            !plan.Excluded.Contains(rel) && rel.StartsWith("assets/", StringComparison.OrdinalIgnoreCase));
        Directory.CreateDirectory(Path.Combine(nsDir, "resourcepack", "assets"));

        var config = new YMap();
        var info = new YMap();
        info["namespace"] = ns;
        config["info"] = info;
        if (plan.Items.Count > 0)
        {
            var items = new YMap();
            foreach (var it in plan.Items)
            {
                var resource = new YMap();
                resource["material"] = it.Material;
                resource["generate"] = false;
                resource["model_path"] = it.Model;
                if (it.Cmd != null) resource["model_id"] = it.Cmd.Value;
                var item = new YMap();
                item["display_name"] = Title(it.Id);
                item["resource"] = resource;
                items[it.Id] = item;
            }
            config["items"] = items;
        }
        string configFile = Path.Combine(nsDir, "configs", ns + ".yml");
        Directory.CreateDirectory(Path.GetDirectoryName(configFile)!);
        YamlIO.Save(config, configFile);

        ct.ThrowIfCancellationRequested();
        try
        {
            _itemsAdder!.Convert(iaFolder, nexoFolder, options, log, ct);
        }
        finally
        {
            try { FileUtil.DeleteRecursively(iaFolder); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static bool IsPackFile(string rel) =>
        rel.StartsWith("assets", StringComparison.OrdinalIgnoreCase)
        || rel.Equals("pack.mcmeta", StringComparison.OrdinalIgnoreCase)
        || rel.Equals("pack.png", StringComparison.OrdinalIgnoreCase);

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
                    if (ns.Equals("minecraft", StringComparison.OrdinalIgnoreCase))
                    {
                        // vanilla item redefinition (select on custom_model_data ...): regenerated by Nexo
                        plan.Excluded.Add(Rel(dir, f));
                        continue;
                    }
                    foreach (var m in models) used.Add(FullModel(m));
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
            return PackJson.Parse(File.ReadAllText(f));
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
