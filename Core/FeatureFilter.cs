using System.Text.RegularExpressions;

namespace NexoConverter.Core;

/// <summary>
/// Content features of a Nexo setup, grouped like the configuration menu of docs.nexomc.com. Each one can be left
/// out of the conversion (<see cref="ConvertOptions"/>).
/// </summary>
public enum ConvertFeature
{
    Settings, ResourcePack, Items, MobArmor, Elytras, PlayerArmor, Glyphs, Sounds, Paintings, MusicDiscs, Dialogs, Recipes, Furniture,
    PlainItems, Blocks,
}

/// <summary>What kind of item a config entry is (<see cref="FeatureFilter.Classify"/> returns exactly one).</summary>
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
    Block = 64,
    /// <summary>Everything else: weapons, tools, food, cosmetics...</summary>
    Plain = 128,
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
    private static readonly Regex MobIdRegex = new(@"_(wolf_armor|llama_armor|horse_armor|nautilus_armor)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly HashSet<string> PlayerSlots = new(StringComparer.OrdinalIgnoreCase) { "HEAD", "CHEST", "LEGS", "FEET" };
    private static readonly HashSet<string> MobSlots = new(StringComparer.OrdinalIgnoreCase) { "BODY", "SADDLE" };

    /// <summary>
    /// The one kind an item entry belongs to. The structure decides first (furniture, block, disc, painting, elytra, mob
    /// armor), because materials such as PAPER or LEATHER_BOOTS are used for anything; then armor material or armor
    /// structure; what is left is a plain item. Works on Nexo/Oraxen item configs (material, Components,
    /// Pack/CustomArmor, Mechanics) and on ItemsAdder ones (resource.material, behaviours, equipment, specific_properties).
    /// </summary>
    public static ItemTraits Classify(string id, YMap item)
    {
        string material = (Nodes.GetString(item, null, "material") ?? Nodes.GetString(item, null, "resource", "material") ?? "")
            .Trim().ToUpperInvariant();
        if (material.StartsWith("MINECRAFT:", StringComparison.Ordinal)) material = material["MINECRAFT:".Length..];
        var comps = Nodes.Map(item, "Components");
        var equip = Nodes.Map(comps, "equippable");
        string slot = Nodes.GetString(equip, "", "slot")!.Trim();
        bool hasAsset = Nodes.GetString(equip, null, "asset_id") != null || Nodes.GetString(equip, null, "model") != null;
        var ca = Nodes.Map(item, "CustomArmor") ?? Nodes.Map(item, "Pack", "CustomArmor");

        if (IsFurniture(item)) return ItemTraits.Furniture;
        if (IsBlock(item)) return ItemTraits.Block;

        if (Nodes.Has(comps, "jukebox_playable") || material.StartsWith("MUSIC_DISC_", StringComparison.Ordinal)
            || Nodes.Has(item, "Mechanics", "music_disc") || Nodes.Has(item, "behaviours", "music_disc"))
            return ItemTraits.MusicDisc;

        if (Nodes.Has(comps, "painting_variant") || material == "PAINTING") return ItemTraits.Painting;

        if (material == "ELYTRA" || Nodes.Has(comps, "glider") || Nodes.Has(ca, "elytra")
            || Nodes.Has(item, "Mechanics", "elytra") || Nodes.Has(item, "behaviours", "elytra"))
            return ItemTraits.Elytra;

        // (a mob armor material alone says nothing: LEATHER_HORSE_ARMOR is the usual base of dyeable cosmetics/backpacks;
        //  Oraxen-style sets are recognised by id suffix + material like Nexo's CustomArmorType.itemIdRegex)
        bool mobKey = ca != null && ca.Keys.Any(k => MobArmorKey.IsMatch(k));
        if (mobKey || MobSlots.Contains(slot) && hasAsset
            || MobArmorMaterial.IsMatch(material) && MobIdRegex.IsMatch(id)
            || Nodes.GetString(item, "", "specific_properties", "armor", "slot") is { } iaSlot && MobSlots.Contains(iaSlot))
            return ItemTraits.MobArmor;

        bool layers = ca != null && (ca.ContainsKey("layer1") || ca.ContainsKey("layer2") || ca.ContainsKey("id"));
        if (PlayerArmorMaterial.IsMatch(material) || layers || PlayerSlots.Contains(slot) || hasAsset && slot.Length == 0
            || Nodes.Has(item, "trim_pattern") || Nodes.Has(item, "equipment") || Nodes.Has(item, "specific_properties", "armor")
            || Nodes.GetBool(item, false, "behaviours", "hat"))
            return ItemTraits.PlayerArmor;

        return ItemTraits.Plain;
    }

    /// <summary>Classifies entries that may build on each other: each one together with what it takes from its templates
    /// (ItemsAdder: variant_of).</summary>
    /// <param name="others">Entries of other files their templates may come from (own entries win on the same id).</param>
    public static Dictionary<string, ItemTraits> ClassifyAll(IEnumerable<KeyValuePair<string, YMap>> entries, Dictionary<string, YMap>? others = null)
    {
        var maps = new Dictionary<string, YMap>(StringComparer.Ordinal);
        foreach (var kv in entries) maps[kv.Key] = kv.Value;
        var kinds = new Dictionary<string, ItemTraits>(StringComparer.Ordinal);
        foreach (var (id, map) in maps)
            kinds[id] = Classify(id, WithTemplates(map, t => maps.GetValueOrDefault(t) ?? others?.GetValueOrDefault(t), new HashSet<string>(StringComparer.Ordinal) { id }));
        return kinds;
    }

    /// <summary>The entry merged like Nexo does (ItemTemplate.parserTemplates): its own values win, then the last template's.</summary>
    internal static YMap WithTemplates(YMap item, Func<string, YMap?> find, HashSet<string> seen)
    {
        var merged = item;
        foreach (var t in Enumerable.Reverse(TemplatesOf(item)))
        {
            if (!seen.Add(t) || find(t) is not { } parent) continue;
            if (ReferenceEquals(merged, item)) merged = (YMap)Nodes.DeepCopy(item)!;
            Nodes.MergeKeepExisting(merged, WithTemplates(parent, find, seen));
        }
        return merged;
    }

    /// <summary>template (Nexo: one id or a list) or variant_of, without namespace.</summary>
    private static List<string> TemplatesOf(YMap item) =>
        Nodes.StringList(item, Nodes.Has(item, "template") ? "template" : "variant_of").Select(t => t[(t.IndexOf(':') + 1)..]).ToList();

    private static readonly string[] BlockMechanics = { "custom_block", "noteblock", "stringblock", "chorusblock" };

    /// <summary>Mechanics.furniture (Nexo, Oraxen) or behaviours.furniture (ItemsAdder).</summary>
    public static bool IsFurniture(YMap item) =>
        Nodes.Has(item, "Mechanics", "furniture") || Nodes.Has(item, "behaviours", "furniture");

    /// <summary>Mechanics.custom_block/noteblock/stringblock/chorusblock (Nexo, Oraxen), behaviours.block or
    /// specific_properties.block (ItemsAdder).</summary>
    public static bool IsBlock(YMap item) =>
        BlockMechanics.Any(m => Nodes.Has(item, "Mechanics", m))
        || Nodes.Has(item, "behaviours", "block") || Nodes.Has(item, "specific_properties", "block");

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
        if (!o.ConvertBlocks) t |= ItemTraits.Block;
        if (!o.ConvertPlainItems) t |= ItemTraits.Plain;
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
        // recipes point at the converted items
        if (!o.ConvertRecipes || !o.ConvertItems) Remove(nexo, log, "recipes", "recipes");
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
            var files = new List<(string File, YMap Yaml)>();
            foreach (var f in YamlFiles(items))
            {
                ct.ThrowIfCancellationRequested();
                try { files.Add((f, YamlIO.Load(f))); } catch { }
            }
            var entries = files.SelectMany(x => Nodes.ChildMaps(x.Yaml)).ToList();
            var kinds = ClassifyAll(entries);
            // a template of a kept item stays, whatever its own kind
            var needed = new HashSet<string>(StringComparer.Ordinal);
            var maps = entries.GroupBy(kv => kv.Key).ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.Ordinal);
            void Need(YMap map)
            {
                foreach (var t in TemplatesOf(map))
                    if (needed.Add(t) && maps.TryGetValue(t, out var parent)) Need(parent);
            }
            foreach (var (id, map) in maps)
                if ((kinds[id] & off) == ItemTraits.None) Need(map);
            foreach (var (f, y) in files)
            {
                ct.ThrowIfCancellationRequested();
                bool changed = false;
                foreach (var kv in Nodes.ChildMaps(y).ToList())
                {
                    var kind = kinds[kv.Key];
                    if ((kind & off) == ItemTraits.None || needed.Contains(kv.Key)) continue;
                    y.Remove(kv.Key);
                    removed.Add(kv.Key);
                    changed = true;
                    perTrait[kind] = perTrait.GetValueOrDefault(kind) + 1;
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
