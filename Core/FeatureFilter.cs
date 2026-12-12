using System.Text.RegularExpressions;

namespace NexoConverter.Core;

/// <summary>
/// Content features of a Nexo setup, grouped like the configuration menu of docs.nexomc.com. Each one can be left
/// out of the conversion (<see cref="ConvertOptions"/>).
/// </summary>
public enum ConvertFeature
{
    Settings, ResourcePack, Items, MobArmor, Elytras, PlayerArmor, Glyphs, Sounds, Paintings, MusicDiscs, Dialogs, Recipes, Furniture,
}

/// <summary>What kind of special item a config entry is (several may apply).</summary>
[Flags]
public enum ItemTraits
{
    None = 0,
    Elytra = 1,
    PlayerArmor = 2,
    MobArmor = 4,
    MusicDisc = 8,
    Painting = 16,
    Furniture = 32,
}

/// <summary>
/// Removes switched-off features from the staging Nexo folder after the converters ran (before sanitize + merge).
/// With every feature on it does nothing, so the output stays byte-identical to the plain conversion.
/// <para>Config entries are removed (item entries, recipe entries that use them, sounds.yml, paintings.yml, dialogs/ ...).
/// Pack assets are only removed where they cannot be used by anything else: sound files (assets/*/sounds,
/// sounds.json) and painting textures (assets/*/textures/painting). Armor/elytra layer textures stay in the pack
/// (they may be shared and are harmless when unused).</para>
/// </summary>
public static class FeatureFilter
{
    private static readonly Regex PlayerArmorMaterial = new(
        @"^(LEATHER|CHAINMAIL|IRON|GOLDEN|DIAMOND|NETHERITE|COPPER)_(HELMET|CHESTPLATE|LEGGINGS|BOOTS)$|^TURTLE_HELMET$",
        RegexOptions.CultureInvariant);
    private static readonly Regex MobArmorMaterial = new(
        @"^((LEATHER|IRON|GOLDEN|DIAMOND|COPPER|NETHERITE)_(HORSE|NAUTILUS)_ARMOR|WOLF_ARMOR)$", RegexOptions.CultureInvariant);
    /// <summary>CustomArmor keys of the Custom Mob Armor page (wolf/llama/horse/nautilus armor, saddles, harness).</summary>
    private static readonly Regex MobArmorKey = new(@"^(wolf_armor|llama_armor|horse_armor|nautilus_armor|[a-z_]*saddle|harness)$",
        RegexOptions.CultureInvariant);
    private static readonly Regex PlayerIdRegex = new(@"_(helmet|chestplate|leggings|boots)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex MobIdRegex = new(@"_(wolf_armor|llama_armor|horse_armor|nautilus_armor)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly HashSet<string> PlayerSlots = new(StringComparer.OrdinalIgnoreCase) { "HEAD", "CHEST", "LEGS", "FEET" };
    private static readonly HashSet<string> MobSlots = new(StringComparer.OrdinalIgnoreCase) { "BODY", "SADDLE" };

    /// <summary>
    /// Classifies one item entry. Works on Nexo/Oraxen item configs (material, Components, Pack/CustomArmor, Mechanics)
    /// and on ItemsAdder item configs (resource.material, behaviours, equipment, specific_properties.armor).
    /// </summary>
    public static ItemTraits Classify(string id, YMap item)
    {
        var t = ItemTraits.None;
        string material = (Nodes.GetString(item, null, "material") ?? Nodes.GetString(item, null, "resource", "material") ?? "")
            .Trim().ToUpperInvariant();
        var comps = Nodes.Map(item, "Components");
        var equip = Nodes.Map(comps, "equippable");
        string slot = Nodes.GetString(equip, "", "slot")!.Trim();
        bool hasAsset = Nodes.GetString(equip, null, "asset_id") != null || Nodes.GetString(equip, null, "model") != null;
        var ca = Nodes.Map(item, "CustomArmor") ?? Nodes.Map(item, "Pack", "CustomArmor");

        // elytra
        if (material == "ELYTRA" || Nodes.Has(comps, "glider") || Nodes.Has(ca, "elytra")
            || Nodes.Has(item, "Mechanics", "elytra") || Nodes.Has(item, "behaviours", "elytra"))
            t |= ItemTraits.Elytra;

        // mob armor
        // (a material alone says nothing: LEATHER_HORSE_ARMOR is the usual base of dyeable cosmetics/backpacks;
        //  Oraxen-style sets are recognised by id suffix + material like Nexo's CustomArmorType.itemIdRegex)
        bool mobKey = ca != null && ca.Keys.Any(k => MobArmorKey.IsMatch(k));
        if (mobKey || MobSlots.Contains(slot) && hasAsset
            || MobArmorMaterial.IsMatch(material) && MobIdRegex.IsMatch(id)
            || Nodes.GetString(item, "", "specific_properties", "armor", "slot") is { } iaSlot && MobSlots.Contains(iaSlot))
            t |= ItemTraits.MobArmor;

        // player armor
        if ((t & (ItemTraits.Elytra | ItemTraits.MobArmor)) == 0)
        {
            bool layers = ca != null && (ca.ContainsKey("layer1") || ca.ContainsKey("layer2") || ca.ContainsKey("id"));
            if (layers || PlayerArmorMaterial.IsMatch(material) && PlayerIdRegex.IsMatch(id)
                || hasAsset && (slot.Length == 0 || PlayerSlots.Contains(slot))
                || Nodes.Has(item, "trim_pattern") || Nodes.Has(item, "equipment") || Nodes.Has(item, "specific_properties", "armor"))
                t |= ItemTraits.PlayerArmor;
        }

        // music discs
        if (Nodes.Has(comps, "jukebox_playable") || material.StartsWith("MUSIC_DISC_", StringComparison.Ordinal)
            || Nodes.Has(item, "Mechanics", "music_disc") || Nodes.Has(item, "behaviours", "music_disc"))
            t |= ItemTraits.MusicDisc;

        // paintings
        if (Nodes.Has(comps, "painting_variant") || material == "PAINTING")
            t |= ItemTraits.Painting;

        // furniture / custom blocks
        if (IsFurniture(item)) t |= ItemTraits.Furniture;
        return t;
    }

    private static readonly string[] BlockMechanics = { "furniture", "custom_block", "noteblock", "stringblock", "chorusblock" };

    /// <summary>Furniture or a custom block: Mechanics.furniture/custom_block/noteblock/stringblock (Nexo, Oraxen),
    /// behaviours.furniture/block or specific_properties.block (ItemsAdder).</summary>
    public static bool IsFurniture(YMap item)
    {
        foreach (var m in BlockMechanics)
            if (Nodes.Has(item, "Mechanics", m)) return true;
        return Nodes.Has(item, "behaviours", "furniture") || Nodes.Has(item, "behaviours", "block")
            || Nodes.Has(item, "specific_properties", "block");
    }

    /// <summary>Item traits that are switched off by the options.</summary>
    public static ItemTraits DisabledTraits(ConvertOptions o)
    {
        var t = ItemTraits.None;
        if (!o.ConvertElytras) t |= ItemTraits.Elytra;
        if (!o.ConvertPlayerArmor) t |= ItemTraits.PlayerArmor;
        if (!o.ConvertMobArmor) t |= ItemTraits.MobArmor;
        // a disc plays a sound from sounds.yml: without sounds it cannot work either
        if (!o.ConvertMusicDiscs || !o.ConvertSounds) t |= ItemTraits.MusicDisc;
        if (!o.ConvertPaintings) t |= ItemTraits.Painting;
        if (!o.ConvertFurniture) t |= ItemTraits.Furniture;
        return t;
    }

    /// <summary>True when every feature is on (the filter is a no-op).</summary>
    public static bool AllOn(ConvertOptions o) => Enum.GetValues<ConvertFeature>().All(f => o[f]);

    public static void Apply(string nexo, ConvertOptions o, ILog log, CancellationToken ct = default)
    {
        if (AllOn(o) || !Directory.Exists(nexo)) return;

        // ---- whole files / folders
        if (!o.ConvertSettings)
            Remove(nexo, log, "settings", "settings.yml", "mechanics.yml", "messages", "languages", "hud.yml", "font.yml");
        if (!o.ConvertSounds) Remove(nexo, log, "sounds", "sounds.yml", "sound.yml");
        if (!o.ConvertPaintings) Remove(nexo, log, "paintings", "paintings.yml");
        if (!o.ConvertDialogs) Remove(nexo, log, "dialogs", "dialogs");
        if (!o.ConvertGlyphs) Remove(nexo, log, "glyphs", "glyphs");
        if (!o.ConvertRecipes) Remove(nexo, log, "recipes", "recipes");
        if (!o.ConvertItems) Remove(nexo, log, "items", "items");
        if (!o.ConvertResourcePack) Remove(nexo, log, "resource pack", "pack");

        // ---- pack assets that only these features use
        var pack = Path.Combine(nexo, "pack");
        if (Directory.Exists(pack) && (!o.ConvertSounds || !o.ConvertPaintings))
        {
            int files = 0;
            foreach (var assets in Directory.GetDirectories(pack, "assets", SearchOption.AllDirectories))
                foreach (var ns in Directory.GetDirectories(assets))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!o.ConvertSounds)
                    {
                        files += Delete(Path.Combine(ns, "sounds"));
                        files += Delete(Path.Combine(ns, "sounds.json"));
                    }
                    if (!o.ConvertPaintings) files += Delete(Path.Combine(ns, "textures", "painting"));
                }
            if (files > 0) log.Info($"Feature filter: removed {files} sound/painting asset file(s) from pack/");
        }

        // ---- music discs are kept but sounds.yml loses its jukebox_playable parts
        var soundsYml = Path.Combine(nexo, "sounds.yml");
        if (o.ConvertSounds && !o.ConvertMusicDiscs && File.Exists(soundsYml))
        {
            try
            {
                var y = YamlIO.Load(soundsYml);
                if (RemoveKeyDeep(y, "jukebox_playable") > 0) { YamlIO.Save(y, soundsYml); log.Info("Feature filter: removed jukebox_playable from sounds.yml"); }
            }
            catch (Exception e) { log.Warn("Feature filter: could not edit sounds.yml: " + e.Message); }
        }

        // ---- item entries
        var off = DisabledTraits(o);
        var removed = new HashSet<string>(StringComparer.Ordinal);
        var items = Path.Combine(nexo, "items");
        if (off != ItemTraits.None && Directory.Exists(items))
        {
            var perTrait = new Dictionary<ItemTraits, int>();
            foreach (var f in YamlFiles(items))
            {
                ct.ThrowIfCancellationRequested();
                YMap y;
                try { y = YamlIO.Load(f); } catch { continue; }
                bool changed = false;
                foreach (var kv in Nodes.ChildMaps(y).ToList())
                {
                    var traits = Classify(kv.Key, kv.Value) & off;
                    if (traits == ItemTraits.None) continue;
                    y.Remove(kv.Key);
                    removed.Add(kv.Key);
                    changed = true;
                    foreach (var tr in Enum.GetValues<ItemTraits>())
                        if (tr != ItemTraits.None && traits.HasFlag(tr)) { perTrait.TryGetValue(tr, out var n); perTrait[tr] = n + 1; break; }
                }
                if (!changed) continue;
                if (Nodes.ChildMaps(y).Any()) YamlIO.Save(y, f);
                else { File.Delete(f); log.Info($"Feature filter: removed empty {FileUtil.Rel(nexo, f)}"); }
            }
            foreach (var kv in perTrait) log.Info($"Feature filter: left out {kv.Value} {kv.Key} item(s)");
        }

        // ---- references to removed items (recipes using them, drops of other items)
        if (removed.Count > 0)
        {
            var recipes = Path.Combine(nexo, "recipes");
            int recipeCount = 0;
            foreach (var f in YamlFiles(recipes))
            {
                ct.ThrowIfCancellationRequested();
                YMap y;
                try { y = YamlIO.Load(f); } catch { continue; }
                bool changed = false;
                foreach (var kv in Nodes.ChildMaps(y).ToList())
                    if (References(kv.Value, removed)) { y.Remove(kv.Key); recipeCount++; changed = true; }
                if (!changed) continue;
                if (y.Count > 0) YamlIO.Save(y, f); else File.Delete(f);
            }
            if (recipeCount > 0) log.Info($"Feature filter: removed {recipeCount} recipe(s) that used left-out items");

            int refs = 0;
            foreach (var f in YamlFiles(items))
            {
                YMap y;
                try { y = YamlIO.Load(f); } catch { continue; }
                int n = PruneListRefs(y, removed);
                if (n > 0) { YamlIO.Save(y, f); refs += n; }
            }
            if (refs > 0) log.Info($"Feature filter: removed {refs} drop/loot reference(s) to left-out items");
        }
    }

    private static IEnumerable<string> YamlFiles(string dir) =>
        Directory.Exists(dir)
            ? Directory.GetFiles(dir, "*.*", SearchOption.AllDirectories)
                .Where(p => p.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p, StringComparer.Ordinal)
            : Enumerable.Empty<string>();

    private static void Remove(string nexo, ILog log, string what, params string[] names)
    {
        int n = 0;
        foreach (var name in names) n += Delete(Path.Combine(nexo, name));
        if (n > 0) log.Info($"Feature filter: left out {what} ({n} file(s))");
    }

    /// <summary>Deletes a file or folder; returns the number of files removed.</summary>
    private static int Delete(string p)
    {
        if (File.Exists(p)) { FileUtil.DeleteRecursively(p); return 1; }
        if (!Directory.Exists(p)) return 0;
        int n = Directory.GetFiles(p, "*", SearchOption.AllDirectories).Length;
        FileUtil.DeleteRecursively(p);
        return n;
    }

    private static int RemoveKeyDeep(object? node, string key)
    {
        int n = 0;
        if (node is YMap m)
        {
            if (m.Remove(key)) n++;
            foreach (var kv in m) n += RemoveKeyDeep(kv.Value, key);
        }
        else if (node is List<object?> l) foreach (var x in l) n += RemoveKeyDeep(x, key);
        return n;
    }

    private static readonly string[] RefKeys = { "nexo_item", "oraxen_item" };

    /// <summary>Does the subtree use one of the ids (nexo_item: id)?</summary>
    private static bool References(object? node, HashSet<string> ids)
    {
        if (node is YMap m)
        {
            foreach (var k in RefKeys)
                if (m[k] is string s && ids.Contains(s)) return true;
            foreach (var kv in m) if (References(kv.Value, ids)) return true;
        }
        else if (node is List<object?> l) foreach (var x in l) if (References(x, ids)) return true;
        return false;
    }

    /// <summary>Removes list elements (loot entries) that point at a removed id.</summary>
    private static int PruneListRefs(object? node, HashSet<string> ids)
    {
        int n = 0;
        if (node is YMap m) foreach (var kv in m) n += PruneListRefs(kv.Value, ids);
        else if (node is List<object?> l)
        {
            for (int i = l.Count - 1; i >= 0; i--)
            {
                if (l[i] is YMap e && RefKeys.Any(k => e[k] is string s && ids.Contains(s))) { l.RemoveAt(i); n++; }
                else n += PruneListRefs(l[i], ids);
            }
        }
        return n;
    }
}
