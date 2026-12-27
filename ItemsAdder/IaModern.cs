using System.Globalization;
using System.Text.RegularExpressions;
using NexoConverter.Core;
using static NexoConverter.ItemsAdder.IaUtil;

namespace NexoConverter.ItemsAdder;

/// <summary>
/// Fix mode: rewrites one item of the newer ItemsAdder syntax (4.0.9+: name, enchants, behaviours.block; 4.0.13+: material
/// and graphics) to the older keys the converter reads. Nexo 1.19.1's own converter ignores these keys, so such items came
/// out as nameless paper. What the older syntax cannot say goes into keys that start with "nexo_".
/// </summary>
internal static class IaModern
{
    // Bukkit's old enchantment names; Nexo looks enchantments up by their Minecraft key
    private static readonly Dictionary<string, string> OldEnchants = new(StringComparer.Ordinal)
    {
        ["protection_environmental"] = "protection", ["protection_fire"] = "fire_protection", ["protection_fall"] = "feather_falling",
        ["protection_explosions"] = "blast_protection", ["protection_projectile"] = "projectile_protection", ["oxygen"] = "respiration",
        ["water_worker"] = "aqua_affinity", ["damage_all"] = "sharpness", ["damage_undead"] = "smite", ["damage_arthropods"] = "bane_of_arthropods",
        ["loot_bonus_mobs"] = "looting", ["dig_speed"] = "efficiency", ["durability"] = "unbreaking", ["loot_bonus_blocks"] = "fortune",
        ["arrow_damage"] = "power", ["arrow_knockback"] = "punch", ["arrow_fire"] = "flame", ["arrow_infinite"] = "infinity", ["luck"] = "luck_of_the_sea",
    };
    private static readonly Regex StateKey = new("^(normal|pulling_[0-9]+|arrow|rocket|cast|blocking|throwing)$", RegexOptions.CultureInvariant);
    private static readonly Dictionary<string, string> ArmorSlots = new(StringComparer.Ordinal)
    { ["HELMET"] = "head", ["CHESTPLATE"] = "chest", ["LEGGINGS"] = "legs", ["BOOTS"] = "feet" };

    /// <summary>A template's settings with the variant's own on top (maps are merged, everything else is replaced).</summary>
    internal static YMap Merge(YMap template, YMap variant)
    {
        var r = (YMap)Nodes.DeepCopy(template)!;
        foreach (var kv in variant)
            r[kv.Key] = kv.Value is YMap v && r[kv.Key] is YMap t ? Merge(t, v) : Nodes.DeepCopy(kv.Value);
        return r;
    }

    /// <summary>A copy of the item with only the older keys.</summary>
    internal static YMap Normalize(YMap source)
    {
        var item = (YMap)Nodes.DeepCopy(source)!;
        if (item["display_name"] == null && item["name"] != null) item["display_name"] = item["name"];
        if ((item["enchants"] ?? item["enchantments"]) is { } ench)
        {
            var map = Enchantments(ench);
            if (map.Count > 0) item["enchantments"] = map; else item.Remove("enchantments");
        }

        string? material = Nodes.GetString(item, null, "resource", "material") ?? Nodes.GetString(item, null, "material");
        if (material != null)
        {
            material = Upper(RemovePrefix(material.Trim().ToLowerInvariant(), "minecraft:"));
            Nodes.Set(item, material, "resource", "material");
        }

        if (Nodes.Map(item, "behaviours", "block") is { } block && Nodes.Get(item, "specific_properties", "block") == null)
            Nodes.Set(item, block, "specific_properties", "block");
        if (Nodes.Map(item, "graphics") is { } graphics) Graphics(item, graphics);
        Components(item);
        Equipment(item, material);

        // Nexo already shows an uncoloured dyeable item as white
        if (Nodes.GetString(item, null, "specific_properties", "leather_horse_armor", "color") is { } color)
            try
            {
                var c = System.Drawing.ColorTranslator.FromHtml(color);
                if ((c.ToArgb() & 0xFFFFFF) != 0xFFFFFF) item["nexo_color"] = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            }
            catch (Exception e) when (e is FormatException or ArgumentException) { }   // not a colour name or #RRGGBB
        return item;
    }

    /// <summary>"ARROW_FIRE:1", "plugin:custom:6" entries or a name: level map, as Minecraft key -> level.</summary>
    private static YMap Enchantments(object source)
    {
        var r = new YMap();
        void Add(string name, object? level)
        {
            name = RemovePrefix(name.Trim().ToLowerInvariant(), "minecraft:");
            if (name.Length > 0) r[OldEnchants.GetValueOrDefault(name, name)] = Nodes.TryDouble(level, out var d) ? (int)d : 1;
        }
        if (source is YMap m) foreach (var kv in m) Add(kv.Key, kv.Value);
        else if (source is List<object?> l)
            foreach (var s in l.Select(Nodes.Str))
            {
                if (s == null) continue;
                int i = s.LastIndexOf(':');
                bool hasLevel = i > 0 && int.TryParse(s.AsSpan(i + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
                Add(hasLevel ? s[..i] : s, hasLevel ? s[(i + 1)..] : "1");
            }
        return r;
    }

    private static void Graphics(YMap item, YMap g)
    {
        YMap res = Nodes.MapOrCreate(item, "resource");
        foreach (var key in new[] { "parent", "icon", "oversized_in_gui", "hand_animation_on_swap" })
            if (g[key] != null) res["nexo_" + key] = g[key];
        if (res["textures"] != null || res["model_path"] != null) return;   // the older setting is still there: it wins

        void States(YMap m, string kind)
        {
            var states = new YMap { ["kind"] = kind };
            foreach (var kv in m) if (kv.Key != "normal") states[kv.Key] = kv.Value;
            res["nexo_states"] = states;
        }
        if (g["textures"] is YMap tm && tm.ContainsKey("normal") && tm.All(kv => StateKey.IsMatch(kv.Key)))
        {
            res["textures"] = new List<object?> { tm["normal"] };
            States(tm, "texture");
        }
        else if ((g["textures"] ?? g["texture"]) is { } tex)
            res["textures"] = tex is YMap or List<object?> ? tex : new List<object?> { tex };
        else if (g["models"] is YMap mm && mm["normal"] != null)
        {
            res["model_path"] = mm["normal"];
            States(mm, "model");
        }
        else if (g["model"] != null) res["model_path"] = g["model"];
        else return;
        res["generate"] = res["textures"] != null;
    }

    private static void Components(YMap item)
    {
        var c = new YMap();
        if (Nodes.TryDouble(Nodes.Get(item, "durability", "max_durability") ?? Nodes.Get(item, "durability", "max_custom_durability"), out var max) && max >= 1)
        {
            c["max_damage"] = (int)max;
            c["max_stack_size"] = 1;   // Minecraft rejects an item that both stacks and wears out
        }
        else if (Nodes.TryDouble(item["max_stack_size"], out var stack)) c["max_stack_size"] = Math.Clamp((int)stack, 1, 99);
        if (item["glint"] != null) c["enchantment_glint_override"] = Nodes.GetBool(item, false, "glint");
        if (Nodes.GetString(item, null, "item_model") is { } im) c["item_model"] = im;
        if (c.Count > 0) item["nexo_components"] = c;
    }

    /// <summary>equipment (4.0.5+): the wear texture and attributes, with the slot taken from the material.</summary>
    private static void Equipment(YMap item, string? material)
    {
        if (Nodes.Map(item, "equipment") is not { } eq || material == null
            || !ArmorSlots.TryGetValue(material[(material.LastIndexOf('_') + 1)..], out var slot)) return;
        foreach (var kv in Nodes.Map(eq, "slot_attribute_modifiers") ?? new YMap())
            if (Nodes.Get(item, "attribute_modifiers", slot, kv.Key) == null) Nodes.Set(item, kv.Value, "attribute_modifiers", slot, kv.Key);
        if (Nodes.GetString(eq, null, "id") is { } id && Nodes.Get(item, "specific_properties", "armor") == null)
            Nodes.Set(item, new YMap { ["slot"] = slot, ["custom_armor"] = id, ["nexo_material"] = material }, "specific_properties", "armor");
    }
}
