using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NexoConverter.Core;

/// <summary>What to do with a folder of loose models and textures (model .json + .png, no assets/ structure).</summary>
public enum LoosePackMode
{
    /// <summary>Not converted; the scan only reports the folder.</summary>
    Off,
    /// <summary>Built as a Nexo folder: items/&lt;ns&gt;.yml + pack/assets/&lt;ns&gt;/models|textures.</summary>
    Nexo,
    /// <summary>Built as an ItemsAdder namespace (configs + resourcepack/assets) and converted like one:
    /// items/itemsadder/&lt;ns&gt; + pack/external_packs/ItemsAdder/assets/&lt;ns&gt;.</summary>
    ItemsAdder,
}

/// <summary>A loose model folder turned into a pack while opening the input.</summary>
public sealed record LoosePackInfo(string Source, string Namespace, LoosePackMode Mode, int Items, int Models, int Textures,
    IReadOnlyList<string> Notes, IReadOnlyList<string> Warnings);

/// <summary>
/// Folders that hold Blockbench exports side by side (sword.json + sword.png ..., texture references like
/// "set_name:sword") without a resource pack structure. <see cref="Build"/> puts the files where a resource pack
/// expects them (models/item, textures/item, textures/armor), rewrites the references, drops parents Minecraft
/// does not know and writes one item per model, either as a Nexo folder or as an ItemsAdder namespace.
/// </summary>
public static class LoosePack
{
    private static readonly HashSet<string> SubDirs = new(StringComparer.OrdinalIgnoreCase) { "models", "model", "textures", "texture" };
    private static readonly JsonDocumentOptions ReadOpts = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static readonly JsonSerializerOptions WriteOpts = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Model state suffixes that belong to another model of the folder (bow pulling, crossbow charged ...).</summary>
    private static readonly Regex VariantSuffix = new(
        @"^(\d+|pulling(_\d+)?|charged|firework|arrow|cast|blocking|self(_\d+)?|normal(_\d+)?|open|closed|on|off|damaged(_\d+)?|broken|inventory|gui|hand|held|worn)$",
        RegexOptions.Compiled);

    // ------------------------------------------------------------------ detection

    /// <summary>
    /// True when <paramref name="dir"/> has no assets/ folder but holds model JSON (elements / textures / parent) and
    /// PNG textures, directly or in models/ and textures/ subfolders.
    /// </summary>
    public static bool IsLooseModelDir(string dir)
    {
        try
        {
            if (!Directory.Exists(dir) || Directory.Exists(Path.Combine(dir, "assets"))) return false;
            var files = Files(dir);
            if (!files.Any(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase))) return false;
            return files.Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).Take(20).Any(f => ReadModel(f) != null);
        }
        catch { return false; }
    }

    /// <summary>Top-level files plus everything under models/ and textures/ subfolders.</summary>
    private static List<string> Files(string dir)
    {
        var list = Directory.EnumerateFiles(dir).ToList();
        foreach (var d in Directory.EnumerateDirectories(dir))
            if (SubDirs.Contains(Path.GetFileName(d)))
                list.AddRange(Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories));
        return list;
    }

    private static JsonObject? ReadModel(string f)
    {
        try
        {
            if (new FileInfo(f).Length > 16 << 20) return null;
            var text = File.ReadAllText(f);
            if (JsonNode.Parse(text, documentOptions: ReadOpts) is not JsonObject o) return null;
            return o.ContainsKey("elements") || o.ContainsKey("textures") || o.ContainsKey("parent") ? o : null;
        }
        catch { return null; }
    }

    // ------------------------------------------------------------------ analysis

    private sealed class Model
    {
        public required string Name;
        public required JsonObject Json;
        public string? Base;           // set when this model is a state of another model (bow_0 -> bow)
    }

    private sealed class Analysis
    {
        public string Ns = "";
        public readonly Dictionary<string, Model> Models = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, string> Pngs = new(StringComparer.OrdinalIgnoreCase);       // name -> file
        public readonly Dictionary<string, string> TexKey = new(StringComparer.OrdinalIgnoreCase);     // png name -> path below textures/ (no .png)
        public string? ArmorPrefix;
        public string? Layer1, Layer2;   // png names
        public readonly List<string> Notes = new();
    }

    private static string Clean(string s)
    {
        var r = Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9_.\-]", "_").Trim('_');
        return r.Length == 0 ? "pack" : r;
    }

    private static Analysis Analyze(string dir)
    {
        var a = new Analysis();
        foreach (var f in Files(dir).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var name = Clean(Path.GetFileNameWithoutExtension(f));
            if (f.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                if (!a.Pngs.TryAdd(name, f)) a.Notes.Add($"Two textures named {name}.png, kept {Path.GetFileName(a.Pngs[name])}");
            }
            else if (f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && ReadModel(f) is { } json)
            {
                if (!a.Models.TryAdd(name, new Model { Name = name, Json = json })) a.Notes.Add($"Two models named {name}.json, kept the first");
            }
        }

        // namespace: the one the models' texture references use most, else the folder name
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var m in a.Models.Values)
            foreach (var v in TextureValues(m.Json))
            {
                int c = v.IndexOf(':');
                if (c <= 0) continue;
                var ns = v[..c].ToLowerInvariant();
                if (ns != "minecraft") counts[ns] = counts.GetValueOrDefault(ns) + 1;
            }
        a.Ns = counts.Count > 0 ? Clean(counts.OrderByDescending(k => k.Value).ThenBy(k => k.Key).First().Key) : Clean(Path.GetFileName(dir.TrimEnd('\\', '/')));

        // model states: name = <other model>_<state>
        foreach (var m in a.Models.Values)
            foreach (var other in a.Models.Keys.OrderByDescending(k => k.Length))
                if (m.Name.Length > other.Length + 1 && m.Name.StartsWith(other + "_", StringComparison.OrdinalIgnoreCase)
                    && VariantSuffix.IsMatch(m.Name[(other.Length + 1)..]))
                { m.Base = other; break; }

        // armor layers: 2:1 textures named *_layer_1 / *_chestplate (layer 1) and *_layer_2 / *_leggings (layer 2)
        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in a.Models.Values)
            foreach (var v in TextureValues(m.Json)) referenced.Add(Clean(LastSegment(v)));
        foreach (var (name, file) in a.Pngs)
        {
            var (w, h) = PngSize(file);
            if (w < 64 || w != h * 2) continue;
            var l1 = Regex.Match(name, @"^(.+?)(_armor)?_(layer_?1|chestplate|chest)$");
            var l2 = Regex.Match(name, @"^(.+?)(_armor)?_(layer_?2|leggings|legs)$");
            if (l1.Success && a.Layer1 == null) { a.Layer1 = name; a.ArmorPrefix ??= l1.Groups[1].Value; }
            else if (l2.Success && a.Layer2 == null) { a.Layer2 = name; a.ArmorPrefix ??= l2.Groups[1].Value; }
        }

        // where each texture goes
        foreach (var name in a.Pngs.Keys)
            a.TexKey[name] = name == a.Layer1 ? $"armor/{a.ArmorPrefix}_layer_1"
                           : name == a.Layer2 ? $"armor/{a.ArmorPrefix}_layer_2"
                           : "item/" + name;
        return a;
    }

    private static IEnumerable<string> TextureValues(JsonObject model)
    {
        if (model["textures"] is not JsonObject t) yield break;
        foreach (var kv in t)
            if (kv.Value is JsonValue v && v.TryGetValue<string>(out var s) && !s.StartsWith('#')) yield return s;
    }

    private static string LastSegment(string v)
    {
        var s = v.Contains(':') ? v[(v.IndexOf(':') + 1)..] : v;
        if (s.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        return s[(s.LastIndexOf('/') + 1)..];
    }

    private static (int W, int H) PngSize(string f)
    {
        try
        {
            using var s = File.OpenRead(f);
            var b = new byte[24];
            if (s.Read(b, 0, 24) < 24 || b[1] != 'P' || b[2] != 'N' || b[3] != 'G') return (0, 0);
            return ((b[16] << 24) | (b[17] << 16) | (b[18] << 8) | b[19], (b[20] << 24) | (b[21] << 16) | (b[22] << 8) | b[23]);
        }
        catch { return (0, 0); }
    }

    /// <summary>Texture reference → "ns:path" in the built pack, or null when it is vanilla or cannot be found.</summary>
    private static string? MapTexture(Analysis a, string v, out bool missing)
    {
        missing = false;
        int c = v.IndexOf(':');
        var ns = c > 0 ? v[..c].ToLowerInvariant() : "minecraft";
        var path = c > 0 ? v[(c + 1)..] : v;
        var name = Clean(LastSegment(v));
        bool ours = ns == a.Ns || c <= 0 && !path.Contains('/');
        if (!ours && ns != "minecraft") { missing = !a.Pngs.ContainsKey(name); return missing ? null : a.Ns + ":" + a.TexKey[name]; }
        if (a.Pngs.ContainsKey(name)) return a.Ns + ":" + a.TexKey[name];
        // references to layer files under another name (<prefix>_armor_layer_1 -> the chestplate layer texture)
        if (a.Layer1 != null && Regex.IsMatch(name, @"(_|^)layer_?1$")) return a.Ns + ":" + a.TexKey[a.Layer1];
        if (a.Layer2 != null && Regex.IsMatch(name, @"(_|^)layer_?2$")) return a.Ns + ":" + a.TexKey[a.Layer2];
        if (ns == "minecraft" && path.Contains('/')) return null;    // vanilla texture
        missing = true;
        return null;
    }

    // ------------------------------------------------------------------ items

    private sealed record PlannedItem(string Id, string Material, string? Model, string? Texture, string? Slot, bool Hat);

    private static readonly (string[] Words, string Material)[] Materials =
    {
        (new[] { "crossbow" }, "CROSSBOW"),
        (new[] { "bow", "longbow", "shortbow" }, "BOW"),
        (new[] { "shield" }, "SHIELD"),
        (new[] { "rod" }, "FISHING_ROD"),
        (new[] { "trident" }, "TRIDENT"),
        (new[] { "mace", "hammer" }, "MACE"),
        (new[] { "pickaxe", "pick" }, "DIAMOND_PICKAXE"),
        (new[] { "axe", "hatchet" }, "DIAMOND_AXE"),
        (new[] { "shovel", "spade" }, "DIAMOND_SHOVEL"),
        (new[] { "hoe" }, "DIAMOND_HOE"),
        (new[] { "sword", "knife", "dagger", "katana", "blade", "scythe", "sickle", "spear", "saber", "sabre", "rapier", "cleaver" }, "DIAMOND_SWORD"),
    };
    private static readonly HashSet<string> HatWords = new(StringComparer.OrdinalIgnoreCase) { "helmet", "hat", "cap", "crown", "mask", "hood", "headband" };

    private static string MaterialOf(string id)
    {
        var words = id.Split('_', '-', '.');
        foreach (var (w, m) in Materials)
            if (words.Any(x => w.Contains(x, StringComparer.OrdinalIgnoreCase))) return m;
        return "PAPER";
    }

    private static List<PlannedItem> PlanItems(Analysis a)
    {
        var items = new List<PlannedItem>();
        foreach (var m in a.Models.Values.Where(m => m.Base == null).OrderBy(m => m.Name, StringComparer.Ordinal))
        {
            bool hat = m.Name.Split('_').Any(HatWords.Contains);
            // a hat named like an armor piece (x_helmet) would be taken for custom armor by Nexo: x_hat instead,
            // as the ItemsAdder converter does
            var id = hat ? Regex.Replace(m.Name, "_(helmet|chestplate|leggings|boots)$", "_hat") : m.Name;
            if (id != m.Name && a.Models.ContainsKey(id)) id = m.Name;
            items.Add(new PlannedItem(id, hat ? "PAPER" : MaterialOf(m.Name), $"{a.Ns}:item/{m.Name}", null, hat ? "HEAD" : null, hat));
        }
        // flat icons without a model: <id>_icon.png (armor pieces wear the layer textures)
        foreach (var name in a.Pngs.Keys.Where(n => n.EndsWith("_icon", StringComparison.OrdinalIgnoreCase)).OrderBy(n => n, StringComparer.Ordinal))
        {
            var id = name[..^5];
            if (id.Length == 0 || a.Models.ContainsKey(id) || items.Any(i => i.Id == id)) continue;
            var piece = Regex.Match(id, @"_(helmet|chestplate|leggings|boots)$");
            string? slot = piece.Success ? piece.Groups[1].Value switch { "helmet" => "HEAD", "chestplate" => "CHEST", "leggings" => "LEGS", _ => "FEET" } : null;
            string material = piece.Success && a.Layer1 != null ? "CHAINMAIL_" + piece.Groups[1].Value.ToUpperInvariant() : MaterialOf(id);
            items.Add(new PlannedItem(id, material, null, $"{a.Ns}:{a.TexKey[name]}", a.Layer1 != null ? slot : null, false));
        }
        return items;
    }

    private static string DisplayName(string id) =>
        string.Join(' ', id.Split('_', '-').Where(w => w.Length > 0).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));

    // ------------------------------------------------------------------ build

    /// <summary>
    /// Writes the pack built from <paramref name="dir"/> into <paramref name="target"/>: for <see cref="LoosePackMode.Nexo"/>
    /// the target is a "Nexo" folder (items/, pack/), for <see cref="LoosePackMode.ItemsAdder"/> it is the namespace
    /// folder (configs/, resourcepack/). Returns what was built.
    /// </summary>
    public static LoosePackInfo Build(string dir, string target, LoosePackMode mode, CancellationToken ct = default)
    {
        if (mode == LoosePackMode.Off) throw new ArgumentException("mode");
        var a = Analyze(dir);
        string assets = mode == LoosePackMode.Nexo
            ? Path.Combine(target, "pack", "assets", a.Ns)
            : Path.Combine(target, "resourcepack", "assets", a.Ns);

        // textures
        foreach (var (name, file) in a.Pngs)
        {
            ct.ThrowIfCancellationRequested();
            var dst = Path.Combine(assets, "textures", a.TexKey[name].Replace('/', Path.DirectorySeparatorChar) + ".png");
            FileUtil.CopyFile(file, dst, overwrite: true);
            var meta = file + ".mcmeta";
            if (File.Exists(meta)) FileUtil.CopyFile(meta, dst + ".mcmeta", overwrite: true);
        }

        // models
        var droppedParents = new SortedSet<string>(StringComparer.Ordinal);
        var missingTex = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var m in a.Models.Values)
        {
            ct.ThrowIfCancellationRequested();
            var json = m.Json;
            json.Remove("credit");
            if (json["parent"] is JsonValue pv && pv.TryGetValue<string>(out var parent))
            {
                var pn = Clean(LastSegment(parent));
                if (a.Models.ContainsKey(pn) && !parent.Contains('/')) json["parent"] = $"{a.Ns}:item/{pn}";
                else if (!parent.Contains('/') && !parent.Contains(':')) { json.Remove("parent"); droppedParents.Add(parent); }
            }
            if (json["textures"] is JsonObject tex)
                foreach (var key in tex.Select(k => k.Key).ToList())
                {
                    if (tex[key] is not JsonValue tv || !tv.TryGetValue<string>(out var v) || v.StartsWith('#')) continue;
                    var mapped = MapTexture(a, v, out bool missing);
                    if (mapped != null) tex[key] = mapped;
                    else if (missing) missingTex.Add($"{v} ({m.Name})");
                }
            var dst = Path.Combine(assets, "models", "item", m.Name + ".json");
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.WriteAllText(dst, json.ToJsonString(WriteOpts), FileUtil.Utf8NoBom);
        }

        var items = PlanItems(a);
        var notes = new List<string>();
        var warnings = new List<string>(a.Notes);
        if (droppedParents.Count > 0) warnings.Add("Removed unknown model parent(s): " + string.Join(", ", droppedParents));
        if (missingTex.Count > 0) warnings.Add("Texture(s) not found: " + string.Join(", ", missingTex));
        int states = a.Models.Values.Count(m => m.Base != null);
        if (states > 0) notes.Add($"{states} model state(s) kept for their item ({string.Join(", ", a.Models.Values.Where(m => m.Base != null).Select(m => m.Name).OrderBy(x => x).Take(6))}{(states > 6 ? ", ..." : "")})");
        if (a.ArmorPrefix != null)
            notes.Add($"Armor layers: {a.Layer1 ?? "-"}.png -> armor/{a.ArmorPrefix}_layer_1, {a.Layer2 ?? "-"}.png -> armor/{a.ArmorPrefix}_layer_2");

        if (mode == LoosePackMode.Nexo) WriteNexoItems(a, items, target);
        else WriteIaConfig(a, items, target);
        return new LoosePackInfo(dir, a.Ns, mode, items.Count, a.Models.Count, a.Pngs.Count, notes, warnings);
    }

    private static void WriteNexoItems(Analysis a, List<PlannedItem> items, string nexoDir)
    {
        var y = new YMap();
        foreach (var it in items)
        {
            var item = new YMap { ["itemname"] = DisplayName(it.Id), ["material"] = it.Material };
            var pack = new YMap();
            if (it.Model != null) pack["model"] = it.Model;
            else pack["texture"] = it.Texture;
            var path = it.Model ?? it.Texture!;
            // state models by Nexo's names (the same names the ItemsAdder converter fills in)
            switch (it.Material)
            {
                case "BOW":
                case "CROSSBOW":
                    var pulling = Enumerable.Range(0, 3).Select(i => $"{it.Id}_{i}").Where(a.Models.ContainsKey).Select(n => (object?)$"{a.Ns}:item/{n}").ToList();
                    if (pulling.Count > 0) pack["pulling_models"] = pulling;
                    if (it.Material == "CROSSBOW")
                    {
                        if (a.Models.ContainsKey(it.Id + "_charged")) pack["charged_model"] = path + "_charged";
                        if (a.Models.ContainsKey(it.Id + "_firework")) pack["firework_model"] = path + "_firework";
                    }
                    break;
                case "FISHING_ROD": if (a.Models.ContainsKey(it.Id + "_cast")) pack["cast_model"] = path + "_cast"; break;
                case "SHIELD": if (a.Models.ContainsKey(it.Id + "_blocking")) pack["blocking_model"] = path + "_blocking"; break;
            }
            if (it.Slot != null && !it.Hat && a.ArmorPrefix != null)
                pack["CustomArmor"] = new YMap { ["layer1"] = $"{a.Ns}:armor/{a.ArmorPrefix}_layer_1", ["layer2"] = $"{a.Ns}:armor/{a.ArmorPrefix}_layer_2" };
            item["Pack"] = pack;
            if (it.Slot != null)
            {
                var eq = new YMap { ["slot"] = it.Slot };
                if (!it.Hat && a.ArmorPrefix != null) eq["asset_id"] = "nexo:" + a.ArmorPrefix;
                item["Components"] = new YMap { ["equippable"] = eq };
            }
            y[it.Id] = item;
        }
        var file = Path.Combine(nexoDir, "items", a.Ns + ".yml");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        YamlIO.Save(y, file);
    }

    private static void WriteIaConfig(Analysis a, List<PlannedItem> items, string nsDir)
    {
        var y = new YMap { ["info"] = new YMap { ["namespace"] = a.Ns } };
        var list = new YMap();
        foreach (var it in items)
        {
            var res = new YMap { ["material"] = it.Slot != null && !it.Hat ? it.Material.Replace("CHAINMAIL_", "LEATHER_") : it.Material };
            if (it.Model != null) { res["generate"] = false; res["model_path"] = it.Model[(it.Model.IndexOf(':') + 1)..]; }
            else { res["generate"] = true; res["textures"] = new List<object?> { it.Texture![(it.Texture!.IndexOf(':') + 1)..] + ".png" }; }
            var item = new YMap { ["display_name"] = DisplayName(it.Id), ["resource"] = res };
            if (it.Hat) item["behaviours"] = new YMap { ["hat"] = true };
            else if (it.Slot != null && a.ArmorPrefix != null)
                item["specific_properties"] = new YMap { ["armor"] = new YMap { ["slot"] = it.Slot switch { "HEAD" => "head", "CHEST" => "chest", "LEGS" => "legs", _ => "feet" }, ["custom_armor"] = a.ArmorPrefix } };
            list[it.Id] = item;
        }
        y["items"] = list;
        if (a.ArmorPrefix != null && items.Any(i => i.Slot != null && !i.Hat))
            y["equipments"] = new YMap { [a.ArmorPrefix] = new YMap { ["type"] = "armor", ["layer_1"] = $"armor/{a.ArmorPrefix}_layer_1", ["layer_2"] = $"armor/{a.ArmorPrefix}_layer_2" } };
        var file = Path.Combine(nsDir, "configs", a.Ns + ".yml");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        YamlIO.Save(y, file);
    }
}
