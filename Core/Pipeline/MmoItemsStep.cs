using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NexoConverter.Core;

/// <summary>
/// Adds the converted items to MMOItems as well: &lt;output&gt;/MMOItems/item/&lt;type&gt;.yml, next to the Nexo folder. Each
/// entry renders with the model Nexo generates (nexo:&lt;id&gt;), so the Nexo output is still needed. Entries already in
/// those files stay untouched (they may carry stats). Keys are the stat ids of MMOItems 6.10.1.
/// </summary>
public sealed class MmoItemsStep : IPipelineStep
{
    private const ItemTraits Supported = ItemTraits.Plain | ItemTraits.PlayerArmor | ItemTraits.MobArmor | ItemTraits.Elytra;
    private static readonly Regex Hex = new("^#?([0-9a-fA-F]{6})$", RegexOptions.CultureInvariant);

    public string Id => "mmoitems";

    public void Run(ConversionContext ctx)
    {
        if (!ctx.Options.MmoItems) return;
        var log = ctx.Counting;
        var all = new Dictionary<string, YMap>(StringComparer.Ordinal);
        foreach (var f in ItemFixUtil.ItemFiles(Path.Combine(ctx.Staging, "items")))
        {
            try { foreach (var (id, item) in Nodes.ChildMaps(YamlIO.Load(f))) all.TryAdd(id, item); }
            catch (Exception e) { log.Warn($"MMOItems: could not read {FileUtil.Rel(ctx.Staging, f)}: {e.Message}"); }
        }
        var kinds = FeatureFilter.ClassifyAll(all);
        var byType = new SortedDictionary<string, YMap>(StringComparer.Ordinal);
        int left = 0, stats = 0;
        foreach (var (id, raw) in all)
        {
            var item = FeatureFilter.WithTemplates(raw, t => all.GetValueOrDefault(t), new HashSet<string>(StringComparer.Ordinal) { id });
            var material = Material(item);
            // furniture, blocks, discs and paintings only work through Nexo; MMOItems has no glider stat
            if ((kinds[id] & Supported) == 0 || material == null || Nodes.Has(item, "Components", "glider") && material != "ELYTRA") { left++; continue; }
            if (Nodes.Has(item, "AttributeModifiers")) stats++;
            var type = TypeOf(material, item);
            if (!byType.TryGetValue(type, out var entries)) byType[type] = entries = new YMap();
            entries.PutIfAbsent(id.ToUpperInvariant().Replace('-', '_'), new YMap { ["base"] = Entry(id, material, item) });
        }
        var dir = Path.Combine(ctx.OutputDir, "MMOItems", "item");
        int added = 0, kept = 0;
        foreach (var (type, entries) in byType)
        {
            var file = Path.Combine(dir, type + ".yml");
            try
            {
                var (a, k) = Append(file, type, entries);
                added += a; kept += k;
            }
            catch (Exception e) { log.Error($"MMOItems: {file} was not changed: {e.Message}"); }
        }
        log.Info($"MMOItems: added {added} item(s) to {dir}, kept {kept} that were already there, left out {left} (furniture, blocks, discs, paintings)");
        if (stats > 0) log.Warn($"MMOItems: {stats} item(s) have attributes (damage, armor ...) that are not carried over, set them as MMOItems stats");
    }

    private static string? Material(YMap item)
    {
        var m = Nodes.GetString(item, null, "material")?.Trim().ToUpperInvariant();
        return m?.StartsWith("MINECRAFT:", StringComparison.Ordinal) == true ? m["MINECRAFT:".Length..] : m;
    }

    /// <summary>MMOItems type (file name) of an item; only types of its default item-types.yml.</summary>
    private static string TypeOf(string material, YMap item)
    {
        var slot = Nodes.GetString(item, "", "Components", "equippable", "slot")!.ToUpperInvariant();
        if (slot is "HEAD" or "CHEST" or "LEGS" or "FEET" || material == "ELYTRA" || ArmorSlot(material) != null) return "armor";
        if (material.EndsWith("_SWORD", StringComparison.Ordinal)) return "sword";
        if (material.EndsWith("_AXE", StringComparison.Ordinal)) return "axe";
        if (Regex.IsMatch(material, "_(PICKAXE|SHOVEL|HOE)$") || material is "SHEARS" or "FISHING_ROD") return "tool";
        return material switch
        {
            "BOW" => "bow", "CROSSBOW" => "crossbow", "TRIDENT" => "spear", "MACE" => "hammer", "SHIELD" => "shield",
            _ => Nodes.Has(item, "Components", "food") ? "consumable" : "miscellaneous",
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

    /// <summary>Appends the entries whose id the file does not have; the existing text stays as it is.</summary>
    private static (int Added, int Kept) Append(string file, string type, YMap entries)
    {
        var old = File.Exists(file) ? FileUtil.ReadText(file) : "";
        var have = YamlIO.Parse(old);
        var ids = have.Keys.Select(k => k.ToUpperInvariant().Replace('-', '_')).ToHashSet(StringComparer.Ordinal);
        var add = new YMap();
        foreach (var (id, e) in entries)
            if (!ids.Contains(id)) add[id] = e;
        if (add.Count == 0) return (0, entries.Count);

        var text = new StringBuilder();
        if (have.Count > 0) text.Append(old).Append(old.EndsWith('\n') ? "" : "\n");
        else text.Append($"# Add these entries to plugins/MMOItems/item/{type}.yml. Do not replace a file that already has items.\n");
        text.Append(YamlIO.Dump(add));
        if (YamlIO.Parse(text.ToString()).Count != have.Count + add.Count) throw new IOException("the items cannot be appended to this file");

        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, text.ToString(), FileUtil.Utf8NoBom);
        File.Move(tmp, file, true);
        return (add.Count, entries.Count - add.Count);
    }
}
