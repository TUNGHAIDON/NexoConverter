using System.Text.RegularExpressions;

namespace NexoConverter.Core;

internal static class ItemFixUtil
{
    /// <summary>CustomArmorType.itemIdRegex of Nexo 1.19.1 (used with Regex.replace(id, "$1") for the armor prefix).</summary>
    public static readonly Regex ArmorIdRx = new(
        "(.*)_(helmet|chestplate|leggings|boots|elytra|wolf_armor|llama_armor|horse_armor|camel_saddle|donkey_saddle|horse_saddle|mule_saddle|pig_saddle|skeleton_horse_saddle|strider_saddle|zombie_horse_saddle|harness)",
        RegexOptions.CultureInvariant);

    public static List<string> ItemFiles(string itemsDir) =>
        Directory.Exists(itemsDir)
            ? Directory.GetFiles(itemsDir, "*.*", SearchOption.AllDirectories)
                .Where(p => p.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => FileUtil.Rel(itemsDir, p), StringComparer.Ordinal).ToList()
            : new();

    public static bool HasItems(FixupContext ctx) => Directory.Exists(Path.Combine(ctx.Root, "items"));
}

/// <summary>
/// Duplicate item ids across files: Nexo keeps only one of them. The later one (ordinal path order, existing
/// output files first) is renamed; ItemsAdder items get the rename in converter.yml changedItemIds.
/// </summary>
public sealed class DuplicateItemIdsFixup : IFixup
{
    public string Id => "item.duplicate-ids";
    public FixupGroup Group => FixupGroup.Items;
    public string Description => "Rename item ids defined twice or used by Nexo's default items (Nexo would load only one); ItemsAdder renames go to converter.yml changedItemIds";

    // shortcut: item ids of Nexo 1.19.1's items/nexo_defaults (from the jar); a newer Nexo with new default items needs this list updated
    internal static readonly string[] NexoDefaultItemIds =
    {
        "arm_chair", "coffee_table", "connectable", "double_bed", "end_table",
        "forest_axe", "forest_boots", "forest_chestplate", "forest_elytra", "forest_helmet", "forest_hoe", "forest_horse_armor",
        "forest_leggings", "forest_llama_armor", "forest_pickaxe", "forest_shield", "forest_shovel", "forest_sword", "forest_trident",
        "forest_wolf_armor", "large_wooden_door", "large_wooden_sliding_door", "sofa", "storage_chest", "table_lamp",
        "cancel_icon", "directory_icon", "next_page_icon", "previous_page_icon",
    };

    public void Apply(FixupContext ctx)
    {
        if (!ItemFixUtil.HasItems(ctx)) return;
        try { DedupeIds(ctx); }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) { ctx.Log.Warn("Duplicate item id check failed: " + e.Message); }
    }

    private void DedupeIds(FixupContext ctx)
    {
        string staging = ctx.Root;
        var log = ctx.Log;
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);   // id -> rel file (relative to the Nexo folder)
        // files already in the output folder that this run does not replace stay next to the new ones
        if (ctx.OutputNexo != null)
        {
            var outItems = Path.Combine(ctx.OutputNexo, "items");
            foreach (var f in ItemFixUtil.ItemFiles(outItems))
            {
                var rel = FileUtil.Rel(ctx.OutputNexo, f);
                if (File.Exists(Path.Combine(staging, rel))) continue;
                try { foreach (var (id, _) in Nodes.ChildMaps(YamlIO.Load(f))) seen.TryAdd(id, rel); } catch { }
            }
        }

        // Nexo's own default items (items/nexo_defaults) stay as they are: a converted item with one of their ids is renamed
        foreach (var id in NexoDefaultItemIds) seen[id] = "items/nexo_defaults (Nexo default)";
        var files = ItemFixUtil.ItemFiles(Path.Combine(staging, "items"));
        // every id of this run is reserved first, so a new name never takes an id defined further down
        var all = new HashSet<string>(seen.Keys, StringComparer.Ordinal);
        var loaded = new List<(string File, string Rel, YMap Y)>();
        foreach (var f in files)
        {
            YMap y;
            try { y = YamlIO.Load(f); } catch { continue; }
            loaded.Add((f, FileUtil.Rel(staging, f), y));
            foreach (var (id, _) in Nodes.ChildMaps(y)) all.Add(id);
        }

        YMap? conv = null;
        var convFile = Path.Combine(staging, "converter.yml");
        int renamed = 0;
        foreach (var (f, rel, y) in loaded)
        {
            ctx.Ct.ThrowIfCancellationRequested();
            bool changed = false;
            foreach (var (id, _) in Nodes.ChildMaps(y).ToList())
            {
                // a Nexo folder passed through keeps its own items/nexo_defaults
                if (!seen.TryGetValue(id, out var firstRel) || rel.StartsWith("items/nexo_defaults/", StringComparison.OrdinalIgnoreCase)) { seen[id] = rel; continue; }
                string? ns = IaNamespace(rel);
                string newId = NewId(id, ns, all);
                all.Add(newId);
                seen[newId] = rel;
                RenameKeepOrder(y, id, newId);
                changed = true;
                renamed++;
                ctx.Fixed(Id, f, LogLevel.Warn, $"Duplicate item id {id} in {rel} (also in {firstRel}): renamed to {newId}");
                if (ns == null) continue;
                // ItemsAdder item: let Nexo move existing world items to the new id
                conv ??= File.Exists(convFile) ? YamlIO.Load(convFile) : new YMap();
                var ids = Nodes.MapOrCreate(conv, "itemsadderConverter", "changedItemIds");
                var mapped = ids.Where(kv => kv.Key.StartsWith(ns + ":", StringComparison.Ordinal) && Nodes.Str(kv.Value) == id)
                    .Select(kv => kv.Key).ToList();
                // the renamed item is the one mapped to `id` (if any), else its IA id is ns:id; with both items in the
                // same namespace that cannot be told apart (the IA converter itself prevents that case in fix mode)
                if (IaNamespace(firstRel) == ns || mapped.Count > 1)
                {
                    log.Warn($"Could not tell which ItemsAdder item became {id}; changedItemIds not updated for {newId}");
                    continue;
                }
                var iaId = mapped.Count == 1 ? mapped[0] : ns + ":" + id;
                ids[iaId] = newId;
                lock (ctx.Records) ctx.Records.Add(new FixRecord(Id, "converter.yml", $"changedItemIds {iaId}: {newId}"));
            }
            if (changed) YamlIO.Save(y, f);
        }
        if (conv != null) YamlIO.Save(conv, convFile);
        if (renamed > 0) log.Success($"Renamed {renamed} duplicate item id(s) so Nexo loads every item");
    }

    /// <summary>"items/itemsadder/&lt;ns&gt;/..." -> ns, else null.</summary>
    private static string? IaNamespace(string rel)
    {
        var parts = rel.Replace('\\', '/').Split('/');
        return parts.Length >= 4 && parts[0] == "items" && parts[1] == "itemsadder" ? parts[2] : null;
    }

    private static string NewId(string id, string? ns, HashSet<string> taken)
    {
        if (ns != null && !id.StartsWith(ns + "_", StringComparison.Ordinal) && !taken.Contains(ns + "_" + id)) return ns + "_" + id;
        var m = ItemFixUtil.ArmorIdRx.Match(id);
        // armor keeps its _helmet/_chestplate... suffix so Nexo still treats it as custom armor
        bool armor = m.Success && m.Index == 0 && m.Length == id.Length;
        for (int n = 2; ; n++)
        {
            var c = armor ? $"{m.Groups[1].Value}_{n}_{m.Groups[2].Value}" : $"{id}_{n}";
            if (!taken.Contains(c)) return c;
        }
    }

    private static void RenameKeepOrder(YMap y, string oldKey, string newKey)
    {
        var entries = y.ToList();
        y.Clear();
        foreach (var kv in entries) y[kv.Key == oldKey ? newKey : kv.Key] = kv.Value;
    }
}

/// <summary>
/// Shields keep no custom_model_data: with one, Nexo rewrites assets/minecraft/items/shield.json and its pack
/// library drops the "transformation" the 26.x shield needs, so every vanilla shield is held upside down. Without
/// it Nexo gives the item its own item_model (blocking_model kept) and the client's shield.json stays untouched.
/// </summary>
public sealed class ShieldNoCmdFixup : IFixup
{
    public string Id => "item.shield-no-cmd";
    public FixupGroup Group => FixupGroup.Items;
    public string Description => "Remove custom_model_data from SHIELD items so Nexo leaves the vanilla shield definition alone";

    public void Apply(FixupContext ctx)
    {
        if (!ItemFixUtil.HasItems(ctx)) return;
        foreach (var f in ItemFixUtil.ItemFiles(Path.Combine(ctx.Root, "items")))
        {
            ctx.Ct.ThrowIfCancellationRequested();
            YMap y;
            try { y = YamlIO.Load(f); } catch { continue; }
            bool changed = false;
            foreach (var (id, item) in Nodes.ChildMaps(y))
            {
                if (!string.Equals(Nodes.GetString(item, null, "material"), "SHIELD", StringComparison.OrdinalIgnoreCase)
                    || Nodes.Pop(item, "Pack", "custom_model_data") is not { } cmd) continue;
                changed = true;
                ctx.Fixed(Id, f, LogLevel.Warn, $"Removed custom_model_data {cmd} from shield {id}: Nexo would rewrite the vanilla shield (held upside down on 26.x clients)");
            }
            if (changed) YamlIO.Save(y, f);
        }
    }
}

/// <summary>
/// Nexo 1.19.1 turns the custom_model_data overrides of a vanilla material into assets/minecraft/items/&lt;m&gt;.json
/// with fallback "minecraft:&lt;m&gt;" (no item/) when the pack has no item definition for &lt;m&gt;: on 1.21.4+ clients
/// the plain vanilla item is then missing (purple/black). An item definition in the pack makes Nexo keep its
/// model as the fallback, so one is written for every such material that has none.
/// </summary>
public sealed class VanillaItemDefinitionsFixup : IFixup
{
    public string Id => "item.vanilla-definitions";
    public FixupGroup Group => FixupGroup.Items;
    public string Description => "Write assets/minecraft/items/<material>.json for vanilla materials with custom_model_data items, so Nexo keeps the vanilla model as fallback";

    // vanilla definitions that are not a plain model (tints / special renderer); defaults as in the client jar
    private const string PotionTint = "\"tints\":[{\"type\":\"minecraft:potion\",\"default\":-13083194}]";
    private const string DyeTint = "\"tints\":[{\"type\":\"minecraft:dye\",\"default\":-6265536}]";
    private static string Definition(string m) => m switch
    {
        "shield" => "{\"model\":{\"type\":\"minecraft:condition\",\"property\":\"minecraft:using_item\","
            + "\"on_false\":{\"type\":\"minecraft:special\",\"base\":\"minecraft:item/shield\",\"model\":{\"type\":\"minecraft:shield\"}},"
            + "\"on_true\":{\"type\":\"minecraft:special\",\"base\":\"minecraft:item/shield_blocking\",\"model\":{\"type\":\"minecraft:shield\"}}}}",
        "potion" or "splash_potion" or "lingering_potion" => $"{{\"model\":{{\"type\":\"minecraft:model\",\"model\":\"minecraft:item/{m}\",{PotionTint}}}}}",
        _ when m.StartsWith("leather_") && m != "leather" => $"{{\"model\":{{\"type\":\"minecraft:model\",\"model\":\"minecraft:item/{m}\",{DyeTint}}}}}",
        _ => $"{{\"model\":{{\"type\":\"minecraft:model\",\"model\":\"minecraft:{(BlockItems.Value.TryGetValue(m, out var b) ? "block/" + b : "item/" + m)}\"}}}}",
    };

    // shortcut: block items of the 26.3 client; a newer block item gets item/<m> (purple) until the list is updated
    private static readonly Lazy<Dictionary<string, string>> BlockItems = new(() =>
    {
        var asm = typeof(VanillaItemDefinitionsFixup).Assembly;
        using var r = new StreamReader(asm.GetManifestResourceStream(asm.GetManifestResourceNames().First(n => n.EndsWith("vanilla-block-items.txt")))!);
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        while (r.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            int eq = line.IndexOf('=');
            if (eq < 0) d[line] = line; else d[line[..eq]] = line[(eq + 1)..];
        }
        return d;
    });

    public void Apply(FixupContext ctx)
    {
        if (!ItemFixUtil.HasItems(ctx) || !ctx.Options.ConvertResourcePack) return;
        var materials = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var dir in new[] { ctx.Root, ctx.OutputNexo }.Where(d => d != null))
            foreach (var f in ItemFixUtil.ItemFiles(Path.Combine(dir!, "items")))
            {
                ctx.Ct.ThrowIfCancellationRequested();
                // an output file this run writes again counts as the new staged copy only
                if (dir == ctx.OutputNexo && File.Exists(Path.Combine(ctx.Root, Path.GetRelativePath(dir!, f)))) continue;
                YMap y;
                try { y = YamlIO.Load(f); } catch { continue; }
                foreach (var (_, item) in Nodes.ChildMaps(y))
                    if (Nodes.Has(item, "Pack", "custom_model_data") && Nodes.GetString(item, null, "material") is { Length: > 0 } m)
                        materials.Add(m.ToLowerInvariant());
            }
        // shortcut: an item definition already shipped by any pack (staged or output, external packs included) wins
        var packs = new[] { ctx.PackDir, ctx.OutputNexo == null ? null : Path.Combine(ctx.OutputNexo, "pack") }.Where(p => p != null && Directory.Exists(p)).ToList();
        // legacy vanilla models with overrides shipped by a pack (potion.json of an ItemsAdder pack) are converted the same way
        foreach (var p in packs)
            foreach (var root in new[] { p! }.Concat(Directory.Exists(Path.Combine(p!, "external_packs")) ? Directory.EnumerateDirectories(Path.Combine(p!, "external_packs")) : []))
            {
                // the sanitize step removes these overrides (model.vanilla-overrides): no definition needed for them
                if (p == ctx.PackDir && root.EndsWith(Path.Combine("external_packs", "ItemsAdder"), StringComparison.OrdinalIgnoreCase)
                    && ctx.Options.SanitizePack && !ctx.IsDisabled("model.vanilla-overrides")) continue;
                var dir = Path.Combine(root, "assets", "minecraft", "models", "item");
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.EnumerateFiles(dir, "*.json"))
                    if (FileUtil.ReadText(f).Contains("\"overrides\"")) materials.Add(Path.GetFileNameWithoutExtension(f));
            }
        materials.Remove("player_head");   // Nexo builds its own player_head definition
        // an output file holding the plain definition an earlier run wrote is replaced (now possibly the full one)
        bool Ours(string f, string m) => f.StartsWith(Path.Combine(ctx.OutputNexo ?? "\0", "pack"), StringComparison.OrdinalIgnoreCase) && FileUtil.ReadText(f) == Definition(m);
        bool Exists(string m) => packs.Any(p =>
            File.Exists(Path.Combine(p!, "assets", "minecraft", "items", m + ".json")) && !Ours(Path.Combine(p!, "assets", "minecraft", "items", m + ".json"), m)
            || Directory.Exists(Path.Combine(p!, "external_packs"))
               && Directory.EnumerateDirectories(Path.Combine(p!, "external_packs")).Any(e => File.Exists(Path.Combine(e, "assets", "minecraft", "items", m + ".json"))));
        // the full vanilla definitions of the server's version (trim cases, bow pulling, ...) when its client jar is known
        using var jar = ctx.Options.VanillaJar is { } vj && File.Exists(vj) ? System.IO.Compression.ZipFile.OpenRead(vj) : null;
        int n = 0, full = 0;
        foreach (var m in materials)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(m, "^[a-z0-9_]+$") || Exists(m)) continue;
            var file = Path.Combine(ctx.PackDir, "assets", "minecraft", "items", m + ".json");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if (jar?.GetEntry($"assets/minecraft/items/{m}.json") is { } e)
            {
                using (var src = e.Open()) using (var dst = File.Create(file)) src.CopyTo(dst);
                full++;
            }
            else File.WriteAllText(file, Definition(m));
            lock (ctx.Records) ctx.Records.Add(new FixRecord(Id, FileUtil.Rel(ctx.Root, file), $"minecraft:{m}: item definition so Nexo keeps the vanilla model as fallback"));
            n++;
        }
        if (n > 0) ctx.Log.Info($"Wrote {n} vanilla item definition(s) (assets/minecraft/items, {full} copied from {(jar == null ? "-" : Path.GetFileName(ctx.Options.VanillaJar))}) so Nexo's custom_model_data fallback stays the vanilla model");
        if (n > full && jar == null) ctx.Log.Warn("No server jar chosen: vanilla item definitions are plain models (armor trims, bow pulling, crossbow charge, fishing rod cast are lost). Choose the server jar in Pack check > Against the server's Minecraft");
    }
}

/// <summary>
/// Items with Pack.CustomArmor and no equippable asset get Components.equippable slot + asset_id exactly as
/// Nexo's ComponentCustomArmor assigns at load ("does not have an equippable-component set").
/// </summary>
public sealed class ArmorEquippableFixup : IFixup
{
    public string Id => "item.armor-equippable";
    public FixupGroup Group => FixupGroup.Items;
    public string Description => "Give CustomArmor helmets/chestplates/leggings/boots Components.equippable (slot + asset_id nexo:<prefix>) as Nexo does at load";

    public void Apply(FixupContext ctx)
    {
        if (!ItemFixUtil.HasItems(ctx)) return;
        try { AddArmorEquippable(ctx); }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) { ctx.Log.Warn("CustomArmor equippable fix failed: " + e.Message); }
    }

    private void AddArmorEquippable(FixupContext ctx)
    {
        string staging = ctx.Root;
        // Nexo only assigns the component for CustomArmor.type COMPONENT (the default); a TRIMS/NONE server must not get it
        var settings = Path.Combine(staging, "settings.yml");
        if (File.Exists(settings))
        {
            try
            {
                var t = Nodes.GetString(YamlIO.Load(settings), null, "CustomArmor", "type");
                if (t != null && !t.Equals("COMPONENT", StringComparison.OrdinalIgnoreCase)) return;
            }
            catch { }
        }
        int added = 0;
        foreach (var f in ItemFixUtil.ItemFiles(Path.Combine(staging, "items")))
        {
            ctx.Ct.ThrowIfCancellationRequested();
            YMap y;
            try { y = YamlIO.Load(f); } catch { continue; }
            bool changed = false;
            foreach (var (id, item) in Nodes.ChildMaps(y))
            {
                if (Nodes.Map(item, "Pack", "CustomArmor") is not YMap ca) continue;
                if (!Nodes.Has(ca, "layer1") && !Nodes.Has(ca, "layer2")) continue;
                var m = ItemFixUtil.ArmorIdRx.Match(id);
                if (!m.Success) continue;
                string? slot = m.Groups[2].Value switch
                {
                    "helmet" => "HEAD", "chestplate" => "CHEST", "leggings" => "LEGS", "boots" => "FEET", _ => null,
                };
                if (slot == null) continue;
                // ComponentCustomArmor: itemIdRegex.replace(itemId, "$1") -> nexo:<prefix>
                string prefix = ItemFixUtil.ArmorIdRx.Replace(id, "$1");
                if (prefix.Length == 0) continue;
                var existing = Nodes.Map(item, "Components", "equippable");
                if (existing != null && (Nodes.Has(existing, "asset_id") || Nodes.Has(existing, "model"))) continue;
                var eq = Nodes.MapOrCreate(item, "Components", "equippable");
                eq.PutIfAbsent("slot", slot);
                eq.PutIfAbsent("asset_id", "nexo:" + prefix);
                changed = true;
                added++;
                lock (ctx.Records) ctx.Records.Add(new FixRecord(Id, FileUtil.Rel(staging, f), $"{id}: equippable slot {slot}, asset_id nexo:{prefix}"));
            }
            if (changed) YamlIO.Save(y, f);
        }
        if (added > 0) ctx.Log.Info($"Set Components.equippable (slot + asset_id nexo:<armor prefix>) on {added} CustomArmor item(s), as Nexo would at load");
    }
}

/// <summary>
/// Converted items keep the pack author's custom_model_data only as the item component
/// (Components.custom_model_data.floats): Pack.custom_model_data makes Nexo 1.19.1 rewrite the vanilla material's item
/// definition (broken fallback: the plain vanilla item turns purple/black). The item renders through its item_model;
/// plugins that read the item's custom_model_data still see the number. User choice 21/12.
/// </summary>
public static class CmdComponent
{
    public static void MoveFromPack(YMap item)
    {
        if (Nodes.Pop(item, "Pack", "custom_model_data") is not { } cmd) return;
        if (Nodes.Get(item, "Components", "custom_model_data") == null)
            Nodes.Set(item, new List<object?> { cmd }, "Components", "custom_model_data", "floats");
    }
}

/// <summary>
/// Bow / crossbow / fishing rod states given as textures (pulling_textures, charged_texture, ...): through an
/// item_model Nexo 1.19.1 points the state at a model named after the texture but never writes that model
/// (client: purple/black while pulling). The model is written next to the texture and the item names it
/// (pulling_models, charged_model, ...). Converted items only (items/itemsadder, items/oraxen_items).
/// </summary>
public sealed class StateTextureModelsFixup : IFixup
{
    public string Id => "item.state-models";
    public FixupGroup Group => FixupGroup.Items;
    public string Description => "Write models for bow/crossbow/fishing rod state textures (Nexo's item_model path references them without generating them)";

    private static readonly string[] Keys = { "pulling", "charged", "firework", "cast" };

    public void Apply(FixupContext ctx)
    {
        if (!ItemFixUtil.HasItems(ctx) || !ctx.Options.ConvertResourcePack) return;
        var roots = new List<string> { ctx.PackDir };
        var ext = Path.Combine(ctx.PackDir, "external_packs");
        if (Directory.Exists(ext)) roots.AddRange(Directory.EnumerateDirectories(ext));
        int written = 0;
        foreach (var sub in new[] { "itemsadder", "oraxen_items" })
            foreach (var f in ItemFixUtil.ItemFiles(Path.Combine(ctx.Root, "items", sub)))
            {
                ctx.Ct.ThrowIfCancellationRequested();
                YMap y;
                try { y = YamlIO.Load(f); } catch { continue; }
                bool changed = false;
                foreach (var (id, item) in Nodes.ChildMaps(y))
                {
                    if (Nodes.Map(item, "Pack") is not YMap pack) continue;
                    var material = (Nodes.GetString(item, null, "material") ?? "").ToLowerInvariant();
                    string parent = material is "bow" or "crossbow" or "fishing_rod" ? "minecraft:item/" + material : "minecraft:item/generated";
                    foreach (var k in Keys)
                    {
                        bool list = k == "pulling";
                        string tk = k + (list ? "_textures" : "_texture"), mk = k + (list ? "_models" : "_model");
                        if (!pack.ContainsKey(tk) || pack.ContainsKey(mk)) continue;
                        var textures = list ? Nodes.StringList(pack, tk) : Nodes.GetString(pack, null, tk) is { } one ? new List<string> { one } : new List<string>();
                        if (textures.Count == 0 || !textures.All(t => EnsureModel(t, parent, roots, ref written))) continue;
                        pack.Remove(tk);
                        pack[mk] = list ? textures.Cast<object?>().ToList() : textures[0];
                        changed = true;
                        lock (ctx.Records) ctx.Records.Add(new FixRecord(Id, FileUtil.Rel(ctx.Root, f), $"{id}: {tk} -> {mk}"));
                    }
                }
                if (changed) YamlIO.Save(y, f);
            }
        if (written > 0) ctx.Log.Info($"Wrote {written} state model(s) (bow pulling, crossbow charged ...) that Nexo's item models need but do not generate");
    }

    /// <summary>True when model "ns:path" exists or was written next to texture "ns:path"; false if neither exists.</summary>
    private static bool EnsureModel(string reference, string parent, List<string> roots, ref int written)
    {
        int c = reference.IndexOf(':');
        string ns = c < 0 ? "minecraft" : reference[..c], path = (c < 0 ? reference : reference[(c + 1)..]).Replace('\\', '/');
        if (path.EndsWith(".png")) path = path[..^4];
        if (roots.Any(r => File.Exists(Path.Combine(r, "assets", ns, "models", path + ".json")))) return true;
        var root = roots.FirstOrDefault(r => File.Exists(Path.Combine(r, "assets", ns, "textures", path + ".png")));
        if (root == null) return false;
        var file = Path.Combine(root, "assets", ns, "models", path + ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, $"{{\"parent\":\"{parent}\",\"textures\":{{\"layer0\":\"{ns}:{path}\"}}}}");
        written++;
        return true;
    }
}
