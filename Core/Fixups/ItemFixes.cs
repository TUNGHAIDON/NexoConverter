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
    public string Description => "Rename item ids defined twice (Nexo would load only one); ItemsAdder renames go to converter.yml changedItemIds";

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
                if (!seen.TryGetValue(id, out var firstRel)) { seen[id] = rel; continue; }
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
