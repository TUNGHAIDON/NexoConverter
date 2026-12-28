using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NexoConverter.Core;

/// <summary>
/// Makes MMOItems items of Nexo items: plugins/MMOItems/item/&lt;type&gt;.yml. Each entry renders with the model Nexo
/// generates (nexo:&lt;id&gt;), so the server needs the Nexo items too. Entries already in those files stay untouched
/// (they may carry stats). Keys are the stat ids of MMOItems 6.10.1.
/// </summary>
public static class MmoItems
{
    /// <summary>The types of MMOItems 6.10.1's item-types.yml, grouped for the page (the group is a Loc key suffix).</summary>
    public static readonly IReadOnlyList<(string Group, string[] Types)> TypeGroups = new[]
    {
        ("Melee", new[] { "sword", "dagger", "greatsword", "long_sword", "katana", "thrusting_sword", "axe", "greataxe", "halberd", "spear", "lance", "hammer", "greathammer", "gauntlet", "whip" }),
        ("Ranged", new[] { "bow", "greatbow", "crossbow", "musket", "staff", "greatstaff", "stave", "wand", "lute", "tome" }),
        ("Worn", new[] { "armor", "shield", "ring", "amulet", "bracelet", "gloves", "artifact", "talisman", "ornament", "accessory", "catalyst", "off_catalyst", "main_catalyst" }),
        ("Other", new[] { "tool", "consumable", "material", "gem_stone", "skin", "block", "miscellaneous" }),
    };
    public static readonly IReadOnlyList<string> Types = TypeGroups.SelectMany(g => g.Types).ToArray();

    /// <summary>"gem_stone" → "Gem Stone", as MMOItems names it.</summary>
    public static string TypeName(string type) => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(type.Replace('_', ' '));

    /// <param name="Id">MMOItems id (upper case).</param>
    /// <param name="Type">File name without .yml; one of <see cref="Types"/>.</param>
    public sealed record Item(string Id, string Type, YMap Base);

    /// <param name="LeftOut">Items that only work through Nexo (furniture, blocks, discs, paintings, templates).</param>
    /// <param name="WithStats">Items with attributes, which are not carried over.</param>
    public sealed record ReadResult(IReadOnlyList<Item> Items, int LeftOut, int WithStats);

    public sealed record InstallResult(int Added, int Kept);

    private const ItemTraits Supported = ItemTraits.Plain | ItemTraits.PlayerArmor | ItemTraits.MobArmor | ItemTraits.Elytra;
    private static readonly Regex Hex = new("^#?([0-9a-fA-F]{6})$", RegexOptions.CultureInvariant);

    /// <summary>Reads any input the converter takes (ItemsAdder, Oraxen, Nexo; folder or zip). The items go through the
    /// normal conversion, so their ids are the ones Convert Pack gives them.</summary>
    public static ReadResult ReadInput(string input, IEnumerable<IConverter> converters, ConvertOptions options, ILog log, CancellationToken ct)
    {
        var temp = Path.Combine(Path.GetTempPath(), "nexoconv-mmo-" + Guid.NewGuid().ToString("N")[..10]);
        try
        {
            var r = ConversionRunner.Run(input, temp, converters, options, log, ct: ct);
            return ReadNexo(Path.Combine(r.OutputNexo, "items"), log);
        }
        finally { try { FileUtil.DeleteRecursively(temp); } catch { } }
    }

    /// <summary>Reads the items of a Nexo items folder.</summary>
    public static ReadResult ReadNexo(string itemsDir, ILog log)
    {
        var all = new Dictionary<string, YMap>(StringComparer.Ordinal);
        foreach (var f in ItemFixUtil.ItemFiles(itemsDir))
        {
            try { foreach (var (id, item) in Nodes.ChildMaps(YamlIO.Load(f))) all.TryAdd(id, item); }
            catch (Exception e) { log.Warn($"MMOItems: could not read {FileUtil.Rel(itemsDir, f)}: {e.Message}"); }
        }
        var kinds = FeatureFilter.ClassifyAll(all);
        var items = new Dictionary<string, Item>(StringComparer.Ordinal);
        int left = 0, stats = 0;
        foreach (var (id, raw) in all)
        {
            var item = FeatureFilter.WithTemplates(raw, t => all.GetValueOrDefault(t), new HashSet<string>(StringComparer.Ordinal) { id });
            var material = Material(item);
            // furniture, blocks, discs and paintings only work through Nexo; MMOItems has no glider stat
            if ((kinds[id] & Supported) == 0 || material == null || Nodes.Has(item, "Components", "glider") && material != "ELYTRA") { left++; continue; }
            if (Nodes.Has(item, "AttributeModifiers")) stats++;
            var key = Normal(id);
            items.TryAdd(key, new Item(key, TypeOf(id, material, item), Entry(id, material, item)));
        }
        return new ReadResult(items.Values.ToList(), left, stats);
    }

    /// <summary>Appends the items their type's file does not have to MMOItems/item/ in <paramref name="plugins"/>. An id that
    /// is already in the file of any type is kept as it is. Changed files are first copied to <paramref name="backupDir"/>.</summary>
    public static async Task<InstallResult> InstallAsync(INexoTarget plugins, IReadOnlyList<Item> items, string? backupDir, ILog log, CancellationToken ct)
    {
        static string Rel(string type) => $"MMOItems/item/{type}.yml";
        // everything is read before anything is written: a file that cannot be read stops the run with nothing changed
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        var there = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < Types.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var type = Types[i];
            log.Progress(0.7 * i / Types.Count, Rel(type));
            if (await plugins.ReadTextAsync(Rel(type), ct) is not { } text) continue;
            texts[type] = text.TrimStart('\uFEFF');
            try { foreach (var id in YamlIO.Parse(texts[type]).Keys) there.TryAdd(Normal(id), type); }
            catch (Exception e) { throw new IOException($"{Rel(type)}: {e.Message}", e); }
        }
        var types = items.GroupBy(i => i.Type).Select(g => (Type: g.Key, Items: g.Where(i => !there.ContainsKey(i.Id)).ToList())).Where(g => g.Items.Count > 0).ToList();
        var write = types.Select(g => (g.Type, Text: Append(texts.GetValueOrDefault(g.Type, ""), g.Type, g.Items), g.Items.Count)).ToList();
        foreach (var i in items)
            if (there.TryGetValue(i.Id, out var other) && other != i.Type) log.Info($"MMOItems: {i.Id} is already in {other}.yml, kept there");

        int added = 0;
        for (int i = 0; i < write.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (type, text, count) = write[i];
            log.Progress(0.7 + 0.3 * i / write.Count, Rel(type));
            if (backupDir != null && texts.TryGetValue(type, out var old)) FileUtil.WriteText(Path.Combine(backupDir, type + ".yml"), old);
            await plugins.WriteTextAsync(Rel(type), text, ct);
            log.Info($"MMOItems: {type}.yml +{count}");
            added += count;
        }
        if (backupDir != null && Directory.Exists(backupDir)) log.Info($"MMOItems: the files from before are in {backupDir}");
        log.Success($"MMOItems: added {added} item(s) to {plugins.Describe}, kept {items.Count - added} that were already there");
        return new InstallResult(added, items.Count - added);
    }

    private static string Normal(string id) => id.ToUpperInvariant().Replace('-', '_').Replace(' ', '_');

    /// <summary>The file's text with the items added at the end; the existing text stays as it is.</summary>
    private static string Append(string old, string type, IReadOnlyList<Item> items)
    {
        int have = YamlIO.Parse(old).Count;
        var add = new YMap();
        foreach (var i in items) add[i.Id] = new YMap { ["base"] = i.Base };
        var text = new StringBuilder();
        if (have > 0) text.Append(old).Append(old.EndsWith('\n') ? "" : "\n");
        else text.Append($"# Add these entries to plugins/MMOItems/item/{type}.yml. Do not replace a file that already has items.\n");
        text.Append(YamlIO.Dump(add));
        if (YamlIO.Parse(text.ToString()).Count != have + add.Count) throw new IOException($"the items cannot be appended to {type}.yml");
        return text.ToString();
    }

    private static string? Material(YMap item)
    {
        var m = Nodes.GetString(item, null, "material")?.Trim().ToUpperInvariant();
        return m?.StartsWith("MINECRAFT:", StringComparison.Ordinal) == true ? m["MINECRAFT:".Length..] : m;
    }

    // What the id says the item is. Of several words the last one counts ("fire_sword_ring" is a ring).
    private static readonly (string Type, Regex Word)[] Words = new (string, string)[]
    {
        ("greatsword", "great_?sword|claymore"), ("long_sword", "long_?sword"), ("thrusting_sword", "thrusting_?sword|rapier"), ("katana", "katana"),
        ("dagger", "dagger|knife"), ("greataxe", "great_?axe|battle_?axe"), ("halberd", "halberd"), ("lance", "lance"), ("spear", "spear|trident"),
        ("greathammer", "great_?hammer"), ("hammer", "hammer|mace"), ("gauntlet", "gauntlet"), ("whip", "whip"), ("sword", "sword"), ("axe", "axe"),
        ("musket", "musket"), ("greatstaff", "great_?staff"), ("staff", "staff|scepter|sceptre"), ("stave", "stave"), ("wand", "wand"), ("lute", "lute"), ("tome", "tome"),
        ("ring", "ring"), ("amulet", "amulet|necklace|pendant"), ("bracelet", "bracelet"), ("gloves", "glove"), ("artifact", "artifact"),
        ("talisman", "talisman"), ("ornament", "ornament"), ("catalyst", "catalyst"), ("gem_stone", "gem_?stone"), ("material", "ingot"),
    }.Select(w => (w.Item1, new Regex($"(?:^|_)(?:{w.Item2})s?[0-9]*(?=_|$)", RegexOptions.CultureInvariant | RegexOptions.RightToLeft))).ToArray();

    /// <summary>The type the id names; <paramref name="atEnd"/>: only when the word ends the id (numbers after it aside).</summary>
    private static string? TypeByName(string id, bool atEnd)
    {
        id = Regex.Replace(id.ToLowerInvariant().Replace('-', '_'), "(_[0-9]+)+$", "");
        return Words.Select(w => (w.Type, M: w.Word.Match(id))).Where(w => w.M.Success && (!atEnd || w.M.Index + w.M.Length == id.Length))
            .OrderByDescending(w => w.M.Index + w.M.Length).ThenByDescending(w => w.M.Length).Select(w => w.Type).FirstOrDefault();
    }

    private static string TypeOf(string id, string material, YMap item)
    {
        var slot = Nodes.GetString(item, "", "Components", "equippable", "slot")!.ToUpperInvariant();
        if (slot is "HEAD" or "CHEST" or "LEGS" or "FEET" || material == "ELYTRA" || ArmorSlot(material) != null) return "armor";
        if (Regex.IsMatch(material, "_(PICKAXE|SHOVEL)$") || material is "SHEARS" or "FISHING_ROD") return "tool";
        if (material.EndsWith("_SWORD", StringComparison.Ordinal)) return TypeByName(id, false) ?? "sword";
        if (material.EndsWith("_AXE", StringComparison.Ordinal)) return TypeByName(id, false) ?? "axe";
        if (material.EndsWith("_SPEAR", StringComparison.Ordinal)) return "spear";
        // hoes are the usual carrier of custom models
        if (material.EndsWith("_HOE", StringComparison.Ordinal)) return TypeByName(id, false) ?? "tool";
        return material switch
        {
            "BOW" => Regex.IsMatch(id, "great_?bow", RegexOptions.IgnoreCase) ? "greatbow" : "bow",
            "CROSSBOW" => "crossbow", "TRIDENT" => "spear", "MACE" => "hammer", "SHIELD" => "shield",
            _ => Nodes.Has(item, "Components", "food") ? "consumable" : TypeByName(id, true) ?? "miscellaneous",
        };
    }

    private static string? ArmorSlot(string material) => material[(material.LastIndexOf('_') + 1)..] switch
    {
        "HELMET" => "HEAD", "CHESTPLATE" => "CHEST", "LEGGINGS" => "LEGS", "BOOTS" => "FEET", _ => null,
    };

    private static YMap Entry(string id, string material, YMap item)
    {
        var e = new YMap { ["material"] = material };
        var name = Nodes.GetString(item, null, "itemname") ?? Nodes.GetString(item, null, "customname") ?? Nodes.GetString(item, null, "displayname");
        // without a colour in front the client shows custom names and lore in italics
        if (!string.IsNullOrEmpty(name)) e["name"] = Coloured(name, "&f");
        var lore = Nodes.StringList(item, "lore");
        if (lore.Count > 0) e["lore"] = lore.Select(l => (object?)Coloured(l, "&7")).ToList();

        var own = Nodes.GetString(item, null, "Components", "item_model");
        int cmd = Nodes.GetInt(item, 0, "Pack", "custom_model_data");
        if (own != null) e["model"] = own;
        else if (cmd > 0) e["custom-model-data"] = cmd;   // Nexo then renders it through the vanilla item's definition
        else if (Nodes.Has(item, "Pack")) e["model"] = "nexo:" + id;
        if (Nodes.List(item, "Components", "custom_model_data", "floats") is { Count: > 0 } floats)
            e["custom-model-data-floats"] = floats.Select(f => (object?)Nodes.Str(f)).ToList();

        var asset = Nodes.GetString(item, null, "Components", "equippable", "asset_id") ?? Nodes.GetString(item, null, "Components", "equippable", "model");
        var slot = Nodes.GetString(item, null, "Components", "equippable", "slot")?.ToUpperInvariant() ?? (asset == null ? null : ArmorSlot(material));
        if (slot != null) e["equippable-slot"] = slot;
        if (asset != null) e["equippable-model"] = asset;

        if (Nodes.Map(item, "Enchantments") is { Count: > 0 } ench)
        {
            var m = new YMap();
            foreach (var (k, v) in ench) m[k[(k.IndexOf(':') + 1)..].ToLowerInvariant()] = v;
            e["enchants"] = m;
        }
        if (Nodes.GetBool(item, false, "unbreakable")) e["unbreakable"] = true;
        if (Nodes.GetInt(item, 0, "Components", "max_damage") is > 0 and var damage) e["max-item-damage"] = damage;
        if (Nodes.GetInt(item, 0, "Components", "max_stack_size") is > 0 and var stack) e["max-stack-size"] = stack;
        if (Nodes.GetString(item, null, "Components", "tooltip_style") is { } tooltip) e["tooltip-style"] = tooltip;
        if (Nodes.GetString(item, null, "color") is { } color && Rgb(color) is { } rgb) e["dye-color"] = rgb;
        return e;
    }

    private static string Coloured(string s, string colour) => s.Length == 0 || s[0] is '&' or '§' or '<' ? s : colour + s;

    /// <summary>"#RRGGBB" or "r, g, b" as MMOItems' "r g b"; null when it is neither.</summary>
    private static string? Rgb(string color)
    {
        if (Hex.Match(color.Trim()) is { Success: true } m)
        {
            int v = int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return $"{v >> 16} {v >> 8 & 255} {v & 255}";
        }
        var p = color.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        return p.Length == 3 && p.All(x => byte.TryParse(x, out _)) ? string.Join(' ', p) : null;
    }
}
