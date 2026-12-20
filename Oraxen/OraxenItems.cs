using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using NexoConverter.Core;

namespace NexoConverter.Oraxen;

/// <summary>
/// Port of <c>OraxenConverter.processItemConfigs</c> (spec §4, incl. food/noteblock/stringblock/furniture lambdas)
/// and <c>processRecipes</c> (spec §3) from Nexo 1.19.1 (port of the Java app's oraxen/OraxenItems.java).
/// Configurate "virtual node" semantics are emulated on <see cref="YMap"/>: a key that is absent or maps to null is
/// virtual; <c>node.string</c> is <see cref="Str"/> (null for maps/lists).
/// </summary>
internal sealed class OraxenItems
{
    /// <summary>CustomArmorType.itemIdRegex (full match).</summary>
    private static readonly Regex ItemIdRegex = new(
        @"^(?:(.*)_(helmet|chestplate|leggings|boots|elytra|wolf_armor|llama_armor|horse_armor|camel_saddle|donkey_saddle|horse_saddle|mule_saddle|pig_saddle|skeleton_horse_saddle|strider_saddle|zombie_horse_saddle|harness))\z",
        RegexOptions.CultureInvariant);

    private readonly ILog _log;
    private readonly bool _fixKnownBugs;
    private readonly string _customArmorType;

    public OraxenItems(ILog log, bool fixKnownBugs, string customArmorType)
    {
        _log = log;
        _fixKnownBugs = fixKnownBugs;
        _customArmorType = customArmorType;
    }

    // ------------------------------------------------------------------ helpers (Configurate-like)

    /// <summary>ConfigurationNode.getString(): null for missing / map / list values; Java String.valueOf otherwise.</summary>
    internal static string? Str(object? o) => o is null or YMap or List<object?> ? null : Nodes.Str(o);

    /// <summary>Java (int) cast of a double (saturating, NaN -> 0).</summary>
    internal static int D2I(double d)
    {
        if (double.IsNaN(d)) return 0;
        if (d >= int.MaxValue) return int.MaxValue;
        if (d <= int.MinValue) return int.MinValue;
        return (int)d;
    }

    /// <summary>Java Double.parseDouble (trims chars &lt;= ' ', optional f/F/d/D suffix).</summary>
    internal static bool JavaParseDouble(string s, out double d)
    {
        d = 0;
        int a = 0, b = s.Length;
        while (a < b && s[a] <= ' ') a++;
        while (b > a && s[b - 1] <= ' ') b--;
        var t = s[a..b];
        if (t.Length == 0) return false;
        if (t is "NaN" or "+NaN" or "-NaN") { d = double.NaN; return true; }
        if (t is "Infinity" or "+Infinity") { d = double.PositiveInfinity; return true; }
        if (t == "-Infinity") { d = double.NegativeInfinity; return true; }
        char last = t[^1];
        if (last is 'f' or 'F' or 'd' or 'D') t = t[..^1];
        if (t.Length == 0) return false;
        foreach (var ch in t)
            if (!(ch is >= '0' and <= '9' || ch is '.' or 'e' or 'E' or '+' or '-')) return false;
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out d);
    }

    /// <summary>Java Number.intValue().</summary>
    private static int? NumberIntValue(object? o) => o switch
    {
        int i => i,
        long l => unchecked((int)l),
        double x => D2I(x),
        float f => D2I(f),
        BigInteger bi => unchecked((int)(uint)(bi & uint.MaxValue)),
        _ => null,
    };

    private static double? NumberDoubleValue(object? o) => o switch
    {
        int i => i,
        long l => l,
        double x => x,
        float f => f,
        BigInteger bi => (double)bi,
        _ => null,
    };

    internal static int AsInt(object? o, int def)
    {
        if (NumberIntValue(o) is { } v) return v;
        if (o is string s) return JavaParseDouble(s, out var d) ? D2I(d) : def;
        return def;
    }

    internal static double AsDouble(object? o, double def)
    {
        if (NumberDoubleValue(o) is { } v) return v;
        if (o is string s) return JavaParseDouble(s, out var d) ? d : def;
        return def;
    }

    internal static bool AsBool(object? o, bool def)
    {
        if (o is bool b) return b;
        if (o is string str)
        {
            var s = str.Trim().ToLowerInvariant();
            if (s is "true" or "yes" or "on") return true;
            if (s is "false" or "no" or "off") return false;
        }
        return def;
    }

    /// <summary>getList(String)?.firstOrNull(): list → first element; scalar → itself; map/missing → null.</summary>
    private static string? FirstString(object? o)
    {
        if (o is List<object?> l) return l.Count == 0 || l[0] == null ? null : JavaValueOf(l[0]);
        return Str(o);
    }

    /// <summary>Java String.valueOf for any value (maps/lists approximated like Java's toString).</summary>
    internal static string JavaValueOf(object? o) => o switch
    {
        null => "null",
        YMap m => "{" + string.Join(", ", m.Select(kv => kv.Key + "=" + JavaValueOf(kv.Value))) + "}",
        List<object?> l => "[" + string.Join(", ", l.Select(JavaValueOf)) + "]",
        _ => Nodes.Str(o) ?? "null",
    };

    internal static YMap? AsMap(object? o) => o as YMap;

    private static bool Present(YMap? m, string key) => m != null && m[key] != null;

    /// <summary>Configurate node.empty(): no value, or an empty map / list.</summary>
    private static bool IsEmptyNode(object? o) =>
        o == null || (o is YMap m && m.Count == 0) || (o is List<object?> l && l.Count == 0);

    /// <summary>Ensures parent[key] is a map (Configurate turns a scalar into a map when a child is set).</summary>
    private static YMap MapChild(YMap parent, string key)
    {
        var m = AsMap(parent[key]);
        if (m == null) { m = new YMap(); parent[key] = m; }
        return m;
    }

    // ------------------------------------------------------------------ processItemConfigs

    public void ProcessItemConfigs(string file)
    {
        var name = Path.GetFileName(file);
        if (!name.EndsWith(".yml", StringComparison.Ordinal)) return;
        YMap root;
        try
        {
            root = YamlIO.Load(file);
        }
        catch (Exception e)
        {
            _log.Error("Failed to load " + name + " for parsing...", e);
            return;
        }
        foreach (var entry in root.ToList())
        {
            var itemId = entry.Key;
            if (IsEmptyNode(entry.Value)) continue;
            var item = AsMap(entry.Value);
            if (item == null) continue; // scalar item: every step is a no-op on it in the plugin
            try
            {
                ConvertItem(root, itemId, item);
            }
            catch (Exception e)
            {
                _log.Error("Failed to convert " + itemId + ": " + e.Message);
            }
        }
        try
        {
            YamlIO.Save(root, file);
        }
        catch (Exception)
        {
            _log.Warn("Failed to save " + name + " changes...");
        }
    }

    private void ConvertItem(YMap root, string itemId, YMap item)
    {
        // A. Pack.generate_model removed; fix: custom_model_data only as the item component (vanilla item definitions untouched)
        AsMap(item["Pack"])?.Remove("generate_model");
        if (_fixKnownBugs) CmdComponent.MoveFromPack(item);

        // B. displayname -> itemname, legacy § codes -> MiniMessage
        Nodes.Rename(item, "displayname", "itemname");
        var itemname = Str(item["itemname"]);
        if (LegacyText.ContainsLegacyCodes(itemname ?? ""))
            item["itemname"] = LegacyText.ToMiniMessage(itemname);

        // C. injectID -> injectId
        Nodes.Rename(item, "injectID", "injectId");

        // D. trim_pattern: replace "oraxen" -> "nexo"
        SetReplaced(item, "trim_pattern", "oraxen", "nexo");

        // E. Components.equippable.model -> asset_id (with oraxen -> nexo)
        var equippable = AsMap(Nodes.Get(item, "Components", "equippable"));
        if (equippable != null)
        {
            SetReplaced(equippable, "model", "oraxen", "nexo");
            Nodes.Rename(equippable, "model", "asset_id");
        }

        // Extra (fix mode, not in Nexo 1.19.1): Mechanics.hat -> Components.equippable.slot HEAD
        if (_fixKnownBugs && Nodes.Get(item, "Mechanics", "hat") != null)
        {
            var hat = Nodes.Pop(item, "Mechanics", "hat");
            bool enabled = hat is not YMap || Nodes.GetBool((YMap)hat, true, "enabled");
            if (enabled) Nodes.MapOrCreate(item, "Components", "equippable").PutIfAbsent("slot", "HEAD");
            var mech = AsMap(item["Mechanics"]);
            if (mech != null && mech.Count == 0) item.Remove("Mechanics");
        }

        // F. AttributeModifiers[*]: drop name/key/uuid
        if (item["AttributeModifiers"] is List<object?> mods)
        {
            foreach (var mod in mods)
            {
                var m = AsMap(mod);
                if (m != null) { m.Remove("name"); m.Remove("key"); m.Remove("uuid"); }
            }
        }

        // G. TRIMS armour material
        if (_customArmorType == "TRIMS" && ItemIdRegex.IsMatch(itemId))
        {
            var mat = Str(item["material"]);
            if (mat != null && mat.Contains('_'))
                item["material"] = "CHAINMAIL_" + mat[(mat.IndexOf('_') + 1)..];
        }

        // H. Mechanics.food -> Components.food, then food lambda on the target if it exists
        Nodes.Move(item, new[] { "Mechanics", "food" }, "Components", "food");
        var food = AsMap(Nodes.Get(item, "Components", "food"));
        if (food != null) ConvertFood(food);

        // I. Mechanics.durability.value -> Components.durability (Mechanics.durability always removed)
        var durability = AsMap(Nodes.Pop(item, "Mechanics", "durability"));
        if (durability != null && durability["value"] != null)
        {
            var merged = Nodes.MergeKeepExisting(Nodes.Get(item, "Components", "durability"), durability["value"]);
            Nodes.Set(item, merged, "Components", "durability");
        }

        // J. Mechanics.music_disc -> Components.jukebox_playable
        var musicDisc = AsMap(Nodes.Pop(item, "Mechanics", "music_disc"));
        if (musicDisc != null)
        {
            if (_fixKnownBugs)
            {
                // [INTENT] song_key = music_disc.song ; show_in_tooltip = true
                bool any = musicDisc.Values.Any(v => v != null);
                if (any)
                {
                    var song = Str(musicDisc["song"]);
                    if (song != null) Nodes.Set(item, song, "Components", "jukebox_playable", "song_key");
                    Nodes.Set(item, true, "Components", "jukebox_playable", "show_in_tooltip");
                }
            }
            else
            {
                // literal: iterates the CHILDREN of music_disc and reads child["song"]
                foreach (var child in musicDisc.Values)
                {
                    if (child == null) continue;
                    var cm = AsMap(child);
                    var song = cm == null ? null : Str(cm["song"]);
                    Nodes.Set(item, song, "Components", "jukebox_playable", "song_key");
                    Nodes.Set(item, true, "Components", "jukebox_playable", "show_in_tooltip");
                }
            }
        }

        // K/L/M. noteblock / stringblock -> custom_block, furniture
        var mechanics = AsMap(item["Mechanics"]);
        if (mechanics != null)
        {
            if (mechanics["noteblock"] != null)
            {
                ConvertNoteblock(MapChild(mechanics, "noteblock"));
                Nodes.Rename(mechanics, "noteblock", "custom_block");
            }
            if (mechanics["stringblock"] != null)
            {
                ConvertStringblock(MapChild(mechanics, "stringblock"));
                Nodes.Rename(mechanics, "stringblock", "custom_block");
            }
            if (mechanics["furniture"] != null)
            {
                ConvertFurniture(root, item, itemId, MapChild(mechanics, "furniture"));
            }
        }

        // N. drop empty Mechanics / Components
        if (IsEmptyNode(item["Mechanics"])) item.Remove("Mechanics");
        if (IsEmptyNode(item["Components"])) item.Remove("Components");
    }

    /// <summary>node.set(node.string?.replace(a, b)) — a missing node stays missing; a map/list value is removed.</summary>
    private static void SetReplaced(YMap parent, string key, string a, string b)
    {
        if (!parent.ContainsKey(key)) return;
        var s = Str(parent[key]);
        if (s == null) parent.Remove(key);
        else parent[key] = s.Replace(a, b, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ §4.1 food

    private static void ConvertFood(YMap food)
    {
        Nodes.Rename(food, "hunger", "nutrition");
        double p = AsDouble(food.Pop("effect_probability"), 1.0);
        var effects = AsMap(food["effects"]);
        if (effects == null) return;
        foreach (var e in effects)
        {
            var eff = AsMap(e.Value);
            if (eff == null) { eff = new YMap(); effects[e.Key] = eff; }
            eff["probability"] = p;
            Nodes.Rename(eff, "is_ambient", "ambient");
            Nodes.Rename(eff, "has_particles", "show_particles");
            Nodes.Rename(eff, "has_icon", "show_icon");
        }
    }

    // ------------------------------------------------------------------ shared drop handling

    /// <summary>drop.best_tools (list) -> drop.best_tool (first entry).</summary>
    private static void BestTools(YMap owner)
    {
        var drop = AsMap(owner["drop"]);
        if (drop == null) return;
        var bt = FirstString(drop.Pop("best_tools"));
        if (bt != null) Nodes.Set(owner, bt, "drop", "best_tool");
    }

    /// <summary>drop.loots[*].oraxen_item -> nexo_item.</summary>
    private static void Loots(YMap owner)
    {
        if (Nodes.Get(owner, "drop", "loots") is not List<object?> loots) return;
        foreach (var o in loots)
        {
            var loot = AsMap(o);
            if (loot == null) continue;
            var v = Str(loot.Pop("oraxen_item"));
            if (v != null) loot["nexo_item"] = v;
        }
    }

    // ------------------------------------------------------------------ §4.2 noteblock

    private static void ConvertNoteblock(YMap n)
    {
        n["type"] = "NOTEBLOCK";
        BestTools(n);
        Loots(n);
        // Bytecode: no virtual check — getInt() of a missing custom_variation is 0 and is converted too.
        int v = AsInt(n["custom_variation"], 0);
        int? modern = NoteblockVariation(v);
        if (modern != null) n["custom_variation"] = unchecked(modern.Value + 1);
    }

    /// <summary>
    /// NoteMechanicHelpers.legacyBlockData(v) + modernCustomVariation(...), exactly as in bytecode.
    /// Returns null when Instrument.getByType(...) is null. Throws like <c>new Note(v % 25)</c> for negative notes.
    /// </summary>
    internal static int? NoteblockVariation(int v)
    {
        sbyte type = unchecked((sbyte)(((v + 26) % 400) / 25));
        if (type < 0 || type > 15) return null; // Instrument.getByType -> null (PIANO=0 .. PLING=15)
        int note = v % 25;
        if (note < 0 || note > 24) throw new ArgumentException("The note value has to be between 0 and 24.");
        bool powered = v >= 400;
        return unchecked(type * 50 + note + (powered ? 25 : 0)); // Instrument enum index == type byte for 0..15
    }

    // ------------------------------------------------------------------ §4.3 stringblock

    private static readonly string[][] SaplingRenames =
    {
        new[] { "canGrowNaturally", "grows_naturally" }, new[] { "naturalGrowthTime", "natural_growth_time" },
        new[] { "canGrowFromBoneMeal", "grows_from_bonemeal" }, new[] { "boneMealGrowthSpeedup", "bonemeal_growth_speedup" },
        new[] { "growSound", "grow_sound" }, new[] { "minLightLevel", "min_light_level" },
        new[] { "requiresWaterSource", "requires_water_source" }, new[] { "schematicName", "schematic" },
        new[] { "shouldCopyBiomes", "copy_biomes" }, new[] { "shouldCopyEntities", "copy_entities" },
        new[] { "shouldReplaceBlocks", "replace_blocks" },
    };

    private static void ConvertStringblock(YMap n)
    {
        n["type"] = "STRINGBLOCK";
        BestTools(n);
        Loots(n);
        var sapling = AsMap(n["sapling"]);
        if (sapling != null) foreach (var r in SaplingRenames) Nodes.Rename(sapling, r[0], r[1]);
        int v = AsInt(n["custom_variation"], 0); // ALWAYS executed: missing -> 0
        n["custom_variation"] = StringblockVariation(v);
    }

    /// <summary>Legacy bits (LSB first) EAST, WEST, SOUTH, NORTH, attached, disarmed, powered -> modern N=1,S=2,E=4,W=8,16,32,64.</summary>
    internal static int StringblockVariation(int v) =>
        ((v & 1) != 0 ? 4 : 0) | ((v & 2) != 0 ? 8 : 0) | ((v & 4) != 0 ? 2 : 0) | ((v & 8) != 0 ? 1 : 0) | (v & 0x70);

    // ------------------------------------------------------------------ §4.4 furniture

    private void ConvertFurniture(YMap root, YMap item, string itemId, YMap f)
    {
        // 1. type
        var type = Str(f.Pop("type"));
        if (type != null && type != "DISPLAY_ENTITY")
        {
            _log.Warn("    Furniture <gold>" + itemId + "</gold> is using ITEM_FRAME type furniture");
            _log.Warn("This might cause issues due to Nexo only supporting DISPLAY_ENTITY");
            _log.Error("Be sure to back-up your world folders and run the world-converter");
            Nodes.Set(f, "FIXED", "properties", "display_transform");
        }
        // 2. loots
        Loots(f);
        // 3. display_entity_properties -> properties
        var props = AsMap(Nodes.Rename(f, "display_entity_properties", "properties"));
        if (props != null) ConvertProperties(props);
        // 4. farmblock_required -> farmland_required
        Nodes.Rename(f, "farmblock_required", "farmland_required");
        // 5. evolution
        var evolution = AsMap(f["evolution"]);
        if (evolution != null)
        {
            Nodes.Move(evolution, new[] { "rain_boost", "boost_tick" }, "rain_boost_tick");
            Nodes.Move(evolution, new[] { "bone_meal", "chance" }, "bone_meal_chance");
        }
        // 6. hitbox key renames
        var hitbox = AsMap(f["hitbox"]);
        if (hitbox != null)
        {
            if (!Present(hitbox, "interactions")) Nodes.Rename(hitbox, "interactionHitboxes", "interactions");
            else hitbox.Remove("interactionHitboxes");
            if (!Present(hitbox, "barriers")) Nodes.Rename(hitbox, "barrierHitboxes", "barriers");
            else hitbox.Remove("barrierHitboxes");
        }
        // 7. barrier / barriers
        var barrierSet = new List<string>(); // insertion-ordered set
        void AddBarrier(string s) { if (!barrierSet.Contains(s)) barrierSet.Add(s); }
        if (AsBool(f.Pop("barrier"), false)) AddBarrier("0,0,0");
        var barriers = f.Pop("barriers");
        if (barriers is List<object?> bl)
        {
            foreach (var b in bl)
            {
                var bm = AsMap(b);
                if (Str(b) == "origin") AddBarrier("0,0,0");
                else if (bm != null)
                {
                    var parts = new List<string>();
                    foreach (var a in new[] { "x", "y", "z" })
                        parts.Add(bm[a] != null ? AsInt(bm[a], 0).ToString(CultureInfo.InvariantCulture) : "0");
                    AddBarrier(string.Join(",", parts));
                }
                // string entries such as "1,0,0" are dropped (bytecode behaviour)
            }
        }
        if (barrierSet.Count > 0) Nodes.Set(f, barrierSet.Cast<object?>().ToList(), "hitbox", "barriers");
        // 8. template hitbox
        bool templateHasHitbox = false;
        var templateId = Str(item["template"]);
        if (templateId != null)
        {
            var tmpl = AsMap(root[templateId]);
            var hbRaw = tmpl == null ? null : Nodes.Get(tmpl, "Mechanics", "furniture", "hitbox");
            var hb = AsMap(hbRaw);
            if (hbRaw != null)
            {
                bool bothEmpty = ListEmpty(hb?["barriers"]) && ListEmpty(hb?["interactions"]);
                templateHasHitbox = !bothEmpty;
            }
        }
        // 9. width/height -> default interaction hitbox
        hitbox = AsMap(f["hitbox"]);
        double w = AsDouble(hitbox?.Pop("width"), 1.0);
        double h = AsDouble(hitbox?.Pop("height"), 1.0);
        bool shulkersEmpty = ListEmpty(hitbox?["shulkers"]);
        if (!templateHasHitbox && (w != 1.0 || h != 1.0 || (barrierSet.Count == 0 && shulkersEmpty)))
        {
            if (!Present(hitbox, "interactions") && !Present(hitbox, "barriers"))
            {
                var l = new List<object?> { "0,0,0 " + JavaFormat.Double(w) + "," + JavaFormat.Double(h) };
                Nodes.Set(f, l, "hitbox", "interactions");
            }
        }
        // 10. light -> lights (only with barriers)
        bool hadLight = f["light"] != null;
        var light = f.Pop("light");
        if (barrierSet.Count > 0 && AsInt(light, 0) != 0 && hadLight)
        {
            var lights = new List<object?>();
            foreach (var b in barrierSet)
            {
                var pos = b;
                if (_fixKnownBugs)
                {
                    // Nexo drops a light inside a barrier ("lights that overlap with the barrierHitboxes"): first free block above it
                    var p = b.Split(',');
                    int y = int.Parse(p[1], CultureInfo.InvariantCulture);
                    do y++; while (barrierSet.Contains(p[0] + "," + y + "," + p[2]));
                    pos = p[0] + "," + y + "," + p[2];
                    if (lights.Any(l => Str(l)!.StartsWith(pos + " ", StringComparison.Ordinal))) continue;
                }
                lights.Add(pos + " " + JavaValueOf(light));
            }
            Nodes.Set(f, lights, "lights");
        }
        // 11. seat -> seats (only with barriers and seat.height)
        var seat = AsMap(f.Pop("seat"));
        var seatHeight = seat?["height"];
        if (barrierSet.Count > 0 && seatHeight != null)
        {
            double adj = (JavaParseDouble(JavaValueOf(seatHeight), out var sh) ? sh : 0.0) - 0.6;
            var seats = new List<object?>();
            foreach (var b in barrierSet)
            {
                float[] vec = VectorFromString(b, 0f);
                double x = vec[0], y = (double)vec[1] - adj, z = vec[2];
                seats.Add(JavaFormat.Double(x) + "," + JavaFormat.Double(y) + "," + JavaFormat.Double(z));
            }
            Nodes.Set(f, seats, "seats");
        }
        // 12. drop.best_tools -> best_tool
        BestTools(f);
    }

    private void ConvertProperties(YMap props)
    {
        Nodes.Rename(props, "displayWidth", "display_width");
        Nodes.Rename(props, "displayHeight", "display_height");
        var s = props["scale"];
        if (s == null) return;
        bool fixedT = Str(props["display_transform"]) == "FIXED";
        var sm = AsMap(s);
        var parts = new List<string>();
        foreach (var a in new[] { "x", "y", "z" })
        {
            if (sm != null && sm[a] != null)
            {
                var d = JavaFormat.Double(AsDouble(sm[a], fixedT ? 0.5 : 1.0));
                if (_fixKnownBugs)
                {
                    // [INTENT] strip only a trailing ".0" (literal removes every ".0", e.g. "10.05" -> "105")
                    if (d.EndsWith(".0", StringComparison.Ordinal)) d = d[..^2];
                }
                else
                {
                    d = d.Replace(".0", "", StringComparison.Ordinal);
                }
                parts.Add(d);
            }
            else parts.Add(fixedT ? "0.5" : "1");
        }
        props["scale"] = string.Join(",", parts);
    }

    private static bool ListEmpty(object? o) => o is not List<object?> l || l.Count == 0;

    /// <summary>VectorUtils.vectorFromString(s, def): remove spaces, split ",", drop trailing empties, toFloatOrNull ?: def, pad to 3.</summary>
    internal static float[] VectorFromString(string s, float def)
    {
        var raw = s.Replace(" ", "", StringComparison.Ordinal).Split(',');
        int last = raw.Length;
        while (last > 0 && raw[last - 1].Length == 0) last--;
        var outv = new[] { def, def, def };
        for (int i = 0; i < Math.Min(3, last); i++)
            outv[i] = JavaParseDouble(raw[i], out _) && float.TryParse(raw[i].Trim().TrimEnd('f', 'F', 'd', 'D'),
                NumberStyles.Float, CultureInfo.InvariantCulture, out var fv) ? fv : def;
        return outv;
    }

    // ------------------------------------------------------------------ §3 recipes

    public void ProcessRecipes(string file)
    {
        var name = Path.GetFileName(file);
        YMap root;
        try
        {
            root = YamlIO.Load(file);
        }
        catch (Exception e)
        {
            _log.Error("Failed to load " + name + " for parsing...", e);
            return;
        }
        foreach (var recipeObj in root.Values)
        {
            var recipe = AsMap(recipeObj);
            if (recipe == null) continue;
            foreach (var section in new[] { "result", "input" })
            {
                var r = AsMap(recipe[section]);
                if (r == null) continue;
                var v = Str(r.Pop("oraxen_item"));
                if (v != null) Nodes.Set(recipe, v, section, "nexo_item");
            }
            var ingredients = AsMap(recipe["ingredients"]);
            if (ingredients != null)
            {
                foreach (var ingObj in ingredients.Values)
                {
                    var ing = AsMap(ingObj);
                    if (ing == null) continue;
                    var v = Str(ing.Pop("oraxen_item"));
                    if (v != null) ing["nexo_item"] = v;
                }
            }
        }
        try
        {
            YamlIO.Save(root, file);
        }
        catch (Exception)
        {
            _log.Warn("Failed to save " + name + " changes...");
        }
    }
}
