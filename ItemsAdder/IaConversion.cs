using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NexoConverter.Core;
using static NexoConverter.ItemsAdder.IaUtil;

namespace NexoConverter.ItemsAdder;

/// <summary>
/// One run of the ItemsAdder -> Nexo conversion (port of IaConversion.java / Nexo 1.19.1 ItemsAdderConverter.convert()).
/// Everything is first written to a private staging folder inside workDir (so "load existing target and merge" works
/// exactly like in the plugin), then moved into nexoFolder (the runner's staging folder).
/// </summary>
internal sealed class IaConversion
{
    private static readonly Regex AttrCamel = new("([a-z])([A-Z])", RegexOptions.CultureInvariant);
    private static readonly Regex NexoArmorId = new(
        "^(.*)_(helmet|chestplate|leggings|boots|elytra|wolf_armor|llama_armor|horse_armor|camel_saddle|donkey_saddle|horse_saddle|mule_saddle|pig_saddle|skeleton_horse_saddle|strider_saddle|zombie_horse_saddle|harness)\\z",
        RegexOptions.CultureInvariant);
    private const string Staging = ".nexo-converter-staging";

    private readonly string _iaFolder;
    private readonly string _nexoFolder;
    private readonly string _out;
    private readonly ConvertOptions _opt;
    private readonly bool _fix;
    private readonly ILog _log;
    private readonly CancellationToken _ct;

    private YMap _noteBlockVariationCache = new();
    private YMap _stringBlockVariationCache = new();
    private YMap _glyphCharCache = new();
    private YMap _customModelDataCache = new();

    // Java List<String> semantics (contains / add / remove-first-occurrence) as a multiset for O(1) lookups
    private readonly Dictionary<string, int> _registeredItemIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<YMap>> _recipeNodes = new(StringComparer.Ordinal);
    private readonly List<string> _recipeOrder = new();
    private readonly YMap _changedItemIds = new();
    // fix mode: namespaces whose config files (any of them) define custom armor; an IA hat in another file of the
    // same namespace (e.g. thewildset.yml vs thewildset_armor.yml) would otherwise clash with the armor's new id
    private readonly HashSet<string> _armorNamespaces = new(StringComparer.Ordinal);
    // fix mode: every item and armor texture set as "namespace:id" (a variant or an armor piece may be in another file)
    private readonly Dictionary<string, YMap> _iaItems = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string[]> _iaArmorLayers = new(StringComparer.Ordinal);
    private readonly List<(string Ns, string Type, string Id, YMap Recipe)> _iaRecipes = new();
    // fix mode: ItemsAdder settings that were left out -> who used them
    private readonly SortedDictionary<string, List<string>> _dropped = new(StringComparer.Ordinal);

    internal IaConversion(string workDir, string nexoFolder, ConvertOptions options, ILog log, CancellationToken ct)
    {
        _iaFolder = workDir;
        _nexoFolder = nexoFolder;
        _out = Path.Combine(workDir, Staging);
        _opt = options;
        _fix = options.FixKnownBugs;
        _log = log;
        _ct = ct;
    }

    // =====================================================================================================
    // convert()
    // =====================================================================================================

    internal void Run()
    {
        if (!Directory.Exists(_iaFolder) || FileUtil.IsEmptyDir(_iaFolder)) return;
        _log.Info("Starting conversion of ItemsAdder-setup...");
        FileUtil.DeleteRecursively(_out);
        _log.Progress(0.0, "collect");

        // 1. collect item/config YAML files
        var configFiles = ConfigFiles(_iaFolder);

        // 2. IA storage caches
        string storage = Path.Combine(_iaFolder, "storage");
        _noteBlockVariationCache = LoadQuiet(Path.Combine(storage, "real_blocks_note_ids_cache.yml"));
        _stringBlockVariationCache = LoadQuiet(Path.Combine(storage, "real_wire_ids_cache.yml"));
        _glyphCharCache = LoadQuiet(Path.Combine(storage, "font_images_unicode_cache.yml"));
        _customModelDataCache = LoadQuiet(Path.Combine(storage, "items_ids_cache.yml"));

        // 3. output pack dir
        string nexoIaPack = Path.Combine(_out, "pack", "external_packs", "ItemsAdder");
        Directory.CreateDirectory(Path.Combine(nexoIaPack, "assets"));

        // 4. resource pack
        if (_opt.ConvertResourcePack)
        {
            _ct.ThrowIfCancellationRequested();
            _log.Progress(0.02, "pack copy");
            try
            {
                ConvertResourcePack(nexoIaPack);
                if (_fix && _opt.ConvertSounds) WriteSoundsJson(configFiles, Path.Combine(nexoIaPack, "assets"));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                _log.Error("Failed to copy the ItemsAdder resource pack", e);
            }
        }

        // 5. items / glyphs / recipe collection
        // Nexo skips the whole file with convertItems off; its font_images are glyphs, not items
        if (_opt.ConvertItems || _fix && _opt.ConvertGlyphs)
        {
            if (_fix && _opt.ConvertItems) CollectArmorNamespaces(configFiles);
            for (int i = 0; i < configFiles.Count; i++)
            {
                _ct.ThrowIfCancellationRequested();
                _log.Progress(0.4 + 0.45 * i / Math.Max(1, configFiles.Count), $"items {i + 1}/{configFiles.Count}");
                ConvertFile(configFiles[i]);
            }
        }

        // 6. recipes
        _ct.ThrowIfCancellationRequested();
        _log.Progress(0.86, "recipes");
        if (_opt.ConvertRecipes) WriteRecipes();

        // 7. move staging into the Nexo (staging) folder, persist changedItemIds, clean up
        _ct.ThrowIfCancellationRequested();
        _log.Progress(0.9, "write");
        MergeIntoNexo();
        WriteConverterYml();
        foreach (var (what, who) in _dropped)
            _log.Warn($"Not converted, set it up in Nexo by hand: {what} ({who.Count}: {string.Join(", ", who.Take(5))}{(who.Count > 5 ? ", ..." : "")})");
        try { FileUtil.DeleteRecursively(_out); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        _log.Progress(1.0, "write");
        _log.Success("Finished conversion of ItemsAdder- to Nexo-setup!.");
    }

    // =====================================================================================================
    // 2. per file
    // =====================================================================================================

    private void ConvertFile(string itemFile)
    {
        string rel = FileUtil.Rel(_iaFolder, itemFile);
        YMap iaNode;
        try
        {
            iaNode = YamlIO.Load(itemFile);
        }
        catch (Exception e)
        {
            _log.Error("Failed to load & convert " + rel, e);
            return;
        }
        string ns = Nodes.GetString(iaNode, null, "info", "namespace") ?? "null";   // "null" like Kotlin concat
        // the namespace becomes a folder name: "C:/x" or "../.." would write outside the output folder
        if (!System.Text.RegularExpressions.Regex.IsMatch(ns, "^[A-Za-z0-9_.-]+$") || ns.Trim('.').Length == 0)
        {
            _log.Error($"Invalid namespace '{ns}' in {rel}, file skipped");
            return;
        }
        string fileName = Path.GetFileName(itemFile);
        string nexoItemFile = Path.Combine(_out, "items", "itemsadder", ns, fileName);
        YMap nexoItemNode;
        try
        {
            nexoItemNode = YamlIO.Load(nexoItemFile);
        }
        catch (Exception e)
        {
            _log.Error("Failed to load & convert " + rel, e);
            return;
        }

        // 2.1 armor layer table
        var armorLayerPaths = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var armorNodes = new YMap();
        foreach (var kv in ChildrenMap(Nodes.Get(iaNode, "armors_rendering"))) armorNodes[kv.Key] = kv.Value;
        foreach (var kv in ChildrenMap(Nodes.Get(iaNode, "equipments"))) armorNodes[kv.Key] = kv.Value;
        foreach (var kv in armorNodes)
        {
            YMap armorNode = AsMap(kv.Value);
            string? l1raw = Nodes.GetString(armorNode, null, "layer_1") ?? Nodes.GetString(armorNode, null, "layer_2");
            if (l1raw == null) continue;
            string layer1 = PrependIfMissing(l1raw, ns + ":");
            string? l2 = Nodes.GetString(armorNode, null, "layer_2");
            string layer2 = l2 != null ? PrependIfMissing(l2, ns + ":") : layer1;
            armorLayerPaths[kv.Key] = new[] { layer1, layer2 };
        }

        // 2.2 items
        YMap? items = Nodes.Map(iaNode, "items");
        if (items != null && _opt.ConvertItems)
        {
            foreach (var kv in items)
            {
                if (kv.Value == null) continue;
                try
                {
                    YMap iaItem = AsMap(kv.Value);
                    if (_fix)
                    {
                        if (Nodes.GetBool(iaItem, false, "template")) continue;   // only holds settings for its variants
                        iaItem = Resolve(ns, kv.Key, iaItem);
                        NoteDropped(ns + ":" + kv.Key, iaItem);
                    }
                    ConvertItem(kv.Key, iaItem, ns, nexoItemNode, armorLayerPaths);
                }
                catch (Exception ex)
                {
                    _log.Error("Failed to properly migrate " + kv.Key + " to Nexo... (" + rel + ")", ex);
                }
            }
        }

        // 2.10 glyphs
        string nexoGlyphFile = Path.Combine(_out, "glyphs", "itemsadder", ns, fileName);
        YMap glyphNode = new();
        if (_opt.ConvertGlyphs)
        {
            try
            {
                glyphNode = YamlIO.Load(nexoGlyphFile);
                ConvertGlyphs(iaNode, ns, glyphNode);
            }
            catch (Exception ex)
            {
                _log.Error("Failed to convert font_images of " + rel, ex);
            }
        }

        // 2.9 recipe collection
        if (_opt.ConvertRecipes && _opt.ConvertItems)
        {
            try
            {
                foreach (var kv in ChildrenMap(Nodes.Get(iaNode, "recipes")))
                {
                    if (_fix)
                    {
                        foreach (var r in Nodes.ChildMaps(kv.Value as YMap)) _iaRecipes.Add((ns, kv.Key, r.Key, r.Value));
                        continue;
                    }
                    string? nexoType = kv.Key switch
                    {
                        "crafting_table" => "shaped",
                        "cooking" => "furnace",
                        _ => null,
                    };
                    if (nexoType == null || kv.Value is not YMap group) continue;
                    if (!_recipeNodes.TryGetValue(nexoType, out var list))
                    {
                        list = new List<YMap>();
                        _recipeNodes[nexoType] = list;
                        _recipeOrder.Add(nexoType);
                    }
                    list.Add(group);
                }
            }
            catch (Exception ex)
            {
                _log.Error("Failed to collect recipes of " + rel, ex);
            }
        }

        // 2.11 save
        try
        {
            if (nexoItemNode.Count > 0) YamlIO.Save(nexoItemNode, nexoItemFile);
            if (glyphNode.Count > 0) YamlIO.Save(glyphNode, nexoGlyphFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Error("Failed to save converted file for " + rel, ex);
        }
    }

    // =====================================================================================================
    // 2.3 - 2.8 per item
    // =====================================================================================================

    private void Drop(string what, string who)
    {
        if (!_dropped.TryGetValue(what, out var l)) _dropped[what] = l = new List<string>();
        l.Add(who);
    }

    private void NoteDropped(string id, YMap iaItem)
    {
        foreach (var kv in ChildrenMap(iaItem["behaviours"]))
            if (kv.Key is not ("furniture" or "furniture_sit" or "hat" or "block") && !(kv.Value is false || kv.Value is YMap b && !Nodes.GetBool(b, true, "enabled")))
                Drop("behaviour " + kv.Key, id);
        if (iaItem["events"] != null) Drop("events (actions on click, break ...)", id);
        if (Nodes.GetInt(iaItem, 0, "specific_properties", "block", "light_level") > 0) Drop("light of a block", id);
        if (Nodes.Has(iaItem, "resource", "nexo_icon") || Nodes.Has(iaItem, "resource", "icon")) Drop("separate inventory icon", id);
    }

    /// <summary>Fix mode: the item in the older ItemsAdder syntax, with the settings of the template it is a variant_of.</summary>
    private YMap Resolve(string ns, string id, YMap iaItem, int depth = 0)
    {
        YMap item = IaModern.Normalize(iaItem);
        string? parent = Nodes.GetString(item, null, "variant_of");
        item.Remove("variant_of");
        item.Remove("template");
        if (parent == null) return item;
        if (depth > 8 || !_iaItems.TryGetValue(parent.Contains(':') ? parent : ns + ":" + parent, out var template))
        {
            _log.Warn($"Item {ns}:{id} is a variant of {parent}, which does not exist: converted without the template's settings");
            return item;
        }
        return IaModern.Merge(Resolve(ns, parent, template, depth + 1), item);
    }

    private bool IsRegistered(string id) => _registeredItemIds.ContainsKey(id);
    private void Register(string id) => _registeredItemIds[id] = _registeredItemIds.GetValueOrDefault(id) + 1;
    private void Unregister(string id)
    {
        if (!_registeredItemIds.TryGetValue(id, out var n)) return;
        if (n <= 1) _registeredItemIds.Remove(id); else _registeredItemIds[id] = n - 1;
    }

    private void ConvertItem(string id, YMap iaItem, string ns, YMap nexoItemNode, Dictionary<string, string[]> armorLayerPaths)
    {
        // 2.3 id + duplicates
        string itemId = id;
        if (IsRegistered(id))
        {
            itemId = ns + "_" + id;
            _changedItemIds[ns + ":" + id] = itemId;
            _log.Warn("Found duplicate Item-ID <i>" + id + "</i>, remapping to <i>" + itemId);
        }
        Register(itemId);
        string itemKey = itemId;
        YMap nexoItem = Nodes.MapOrCreate(nexoItemNode, itemKey);

        // 2.4 basic properties
        if (Nodes.Has(iaItem, "display_name"))
        {
            string? dn = Nodes.GetString(iaItem, null, "display_name");
            if (dn != null) nexoItem["itemname"] = IaText.DisplayName(dn);
        }
        nexoItem["material"] = Nodes.GetString(iaItem, "PAPER", "resource", "material");
        if (iaItem["nexo_color"] != null) nexoItem["color"] = iaItem["nexo_color"];
        foreach (var kv in ChildrenMap(iaItem["nexo_components"])) Nodes.Set(nexoItem, kv.Value, "Components", kv.Key);
        if (Nodes.Has(iaItem, "lore"))
        {
            var lore = Nodes.StringList(iaItem, "lore");
            if (lore.Count == 0) nexoItem.Remove("lore");
            else nexoItem["lore"] = lore.Select(s => (object?)IaText.ParseLegacy(s)).ToList();
        }
        if (Nodes.Has(iaItem, "enchantments")) nexoItem["Enchantments"] = Nodes.DeepCopy(Nodes.Get(iaItem, "enchantments"));
        ConvertAttributeModifiers(id, iaItem, nexoItem);
        MergeFrom(nexoItem, "unbreakable", Nodes.Get(iaItem, "durability", "unbreakable"));
        MergeFrom(nexoItem, "ItemFlags", Nodes.Get(iaItem, "item_flags"));
        ConvertNbt(iaItem, itemId, nexoItem);

        // 2.5 custom armor
        YMap? armor = Nodes.Map(iaItem, "specific_properties", "armor");
        if (armor != null)
        {
            string? renamed = ConvertCustomArmor(armor, id, itemId, itemKey, ns, nexoItemNode, nexoItem);
            if (renamed != null)
            {
                itemKey = renamed;
                nexoItem = AsMap(nexoItemNode[itemKey]);
            }
        }

        string? template = Nodes.GetString(iaItem, null, "template") ?? Nodes.GetString(iaItem, null, "variant_of");
        if (template != null) nexoItem["template"] = template;

        // 2.6 custom blocks
        object? typeNode = Nodes.Get(iaItem, "specific_properties", "block", "placed_model", "type");
        if (typeNode != null) ConvertCustomBlock(iaItem, ns, itemId, nexoItem, JavaString(typeNode));

        // 2.7 furniture
        if (Nodes.Has(iaItem, "behaviours", "furniture")) ConvertFurniture(iaItem, nexoItem);

        // 2.8 pack
        ConvertPack(iaItem, ns, itemId, nexoItem, armorLayerPaths);
        // fix: Nexo reads a block's model without a namespace as minecraft's
        if (_fix && Nodes.Map(nexoItem, "Mechanics", "custom_block") is { } cb && Nodes.Get(nexoItem, "Pack", "model") is { } blockModel) cb["model"] = blockModel;

        // Extra (fix mode, not in Nexo 1.19.1): behaviours.hat
        if (_fix && Nodes.GetBool(iaItem, false, "behaviours", "hat") && armor == null)
            ConvertHat(id, ns, itemKey, nexoItemNode, nexoItem, armorLayerPaths);
    }

    /// <summary>
    /// IA behaviours.hat: true -> Components.equippable.slot: HEAD. If the id also matches Nexo's custom-armor id scheme
    /// while the file defines custom armor, the item is renamed to &lt;prefix&gt;_hat and recorded in changedItemIds.
    /// </summary>
    private void ConvertHat(string id, string ns, string itemKey, YMap nexoItemNode, YMap nexoItem,
        Dictionary<string, string[]> armorLayerPaths)
    {
        YMap eq = Nodes.MapOrCreate(nexoItem, "Components", "equippable");
        eq.PutIfAbsent("slot", "HEAD");
        var m = NexoArmorId.Match(itemKey);
        if (!m.Success || (armorLayerPaths.Count == 0 && !_armorNamespaces.Contains(ns))) return;
        string newKey = m.Groups[1].Value + "_hat";
        if (IsRegistered(newKey) || nexoItemNode.ContainsKey(newKey)) newKey = itemKey + "_hat";
        Nodes.Rename(nexoItemNode, itemKey, newKey);
        Unregister(itemKey);
        Register(newKey);
        _changedItemIds[ns + ":" + id] = newKey;
        _log.Warn("Hat item <i>" + itemKey + "</i> matches Nexo's custom-armor id scheme, remapping to <i>" + newKey
                  + "</i> so its 3D model is shown on the head");
    }

    /// <summary>Fix mode: namespaces with armors_rendering/equipments layers or items with specific_properties.armor.</summary>
    private void CollectArmorNamespaces(List<string> configFiles)
    {
        foreach (var f in configFiles)
        {
            YMap ia;
            try { ia = YamlIO.Load(f); } catch { continue; }
            string ns = Nodes.GetString(ia, null, "info", "namespace") ?? "null";
            bool armor = false;
            foreach (var sec in new[] { "armors_rendering", "equipments" })
                foreach (var kv in ChildrenMap(Nodes.Get(ia, sec)))
                    if (kv.Value is YMap a && (Nodes.GetString(a, null, "layer_1") ?? Nodes.GetString(a, null, "layer_2")) is { } layer1)
                    {
                        armor = true;
                        string layer2 = Nodes.GetString(a, null, "layer_2") ?? layer1;
                        _iaArmorLayers[ns + ":" + kv.Key] = new[] { layer1.Contains(':') ? layer1 : ns + ":" + layer1, layer2.Contains(':') ? layer2 : ns + ":" + layer2 };
                    }
            foreach (var kv in Nodes.ChildMaps(Nodes.Map(ia, "items")))
            {
                _iaItems[ns + ":" + kv.Key] = kv.Value;
                if (Nodes.GetString(kv.Value, null, "specific_properties", "armor", "slot") is string s
                    && Upper(s) is "HEAD" or "CHEST" or "LEGS" or "FEET") armor = true;
            }
            if (armor) _armorNamespaces.Add(ns);
        }
    }

    private void ConvertAttributeModifiers(string iaItemKey, YMap iaItem, YMap nexoItem)
    {
        if (!Nodes.Has(iaItem, "attribute_modifiers")) return;
        object? attributeModifiersNode = Nodes.Get(iaItem, "attribute_modifiers");
        List<object?>? outList = null;
        foreach (var slot in ChildrenMap(attributeModifiersNode))
        {
            foreach (var attr in ChildrenMap(slot.Value))
            {
                string norm = Upper(AttrCamel.Replace(attr.Key, "${1}_${2}"));
                string? a = IaStaticData.Attribute(norm);
                if (a == null)
                {
                    _log.Warn("Failed to get attribute for " + attr.Key + " in item " + iaItemKey);
                    continue;
                }
                if (outList == null)
                {
                    if (nexoItem["AttributeModifiers"] is List<object?> existing) outList = existing;
                    else
                    {
                        outList = new List<object?>();
                        nexoItem["AttributeModifiers"] = outList;
                    }
                }
                var e = new YMap
                {
                    ["amount"] = ToDouble(attr.Value, 0.0),
                    ["attribute"] = a,
                    ["operation"] = 0,
                    ["slot"] = Upper(slot.Key),
                };
                outList.Add(e);
            }
        }
    }

    private void ConvertNbt(YMap iaItem, string itemId, YMap nexoItem)
    {
        string? nbt = Nodes.GetString(iaItem, null, "nbt");
        if (nbt == null) return;
        JValue obj;
        try
        {
            obj = ParseJsonLenient(nbt);
            if (obj.Kind != JKind.Object) return;    // getAsJsonObject throws -> ignored
        }
        catch (Exception)
        {
            return;
        }
        List<object?>? pd = null;
        foreach (var en in obj.Members!)
        {
            var p = en.Value;
            string type; object? value;
            if (p.Kind == JKind.Bool) { type = "BOOLEAN"; value = p.Bool; }
            else if (p.Kind == JKind.String) { type = "STRING"; value = p.Text; }
            else if (p.Kind == JKind.Number) { type = "FLOAT"; value = float.Parse(p.Text!, NumberStyles.Float, CultureInfo.InvariantCulture); }
            else continue;   // objects, arrays and null are not JsonPrimitives
            if (pd == null)
            {
                if (nexoItem["PersistentData"] is List<object?> existing) pd = existing;
                else
                {
                    pd = new List<object?>();
                    nexoItem["PersistentData"] = pd;
                }
            }
            pd.Add(new YMap { ["key"] = en.Key, ["type"] = type, ["value"] = value });
        }
    }

    /// <summary>Returns the new item key if the item node was renamed, else null.</summary>
    private string? ConvertCustomArmor(YMap armor, string id, string itemId, string itemKey, string ns, YMap nexoItemNode, YMap nexoItem)
    {
        string? slotStr = Nodes.GetString(armor, null, "slot");
        if (slotStr == null) return null;
        string material, suffix;
        switch (Upper(slotStr))
        {
            case "HEAD": material = "CHAINMAIL_HELMET"; suffix = "helmet"; break;
            case "CHEST": material = "CHAINMAIL_CHESTPLATE"; suffix = "chestplate"; break;
            case "LEGS": material = "CHAINMAIL_LEGGINGS"; suffix = "leggings"; break;
            case "FEET": material = "CHAINMAIL_BOOTS"; suffix = "boots"; break;
            default: return null;   // HAND, OFF_HAND, BODY, SADDLE, or invalid
        }
        if (_fix) nexoItem["material"] = Nodes.GetString(armor, material, "nexo_material");
        else nexoItemNode["material"] = material;   // literal Nexo bug: written on the file root

        var filtered = new StringBuilder();
        foreach (char c in itemKey) if (AllowedInValue(c)) filtered.Append(c);
        string prefix = RemoveSuffix(SubstringBefore(filtered.ToString(), suffix), "_");
        string newId = prefix + "_" + suffix;
        if (newId == itemId) return null;
        if (_fix)
        {
            // Nexo 1.19.1 never registers the remapped id, so an earlier item with that id silently clashes
            if (IsRegistered(newId) || nexoItemNode.ContainsKey(newId))
            {
                string alt = ns + "_" + newId;
                for (int n = 2; IsRegistered(alt) || nexoItemNode.ContainsKey(alt); n++) alt = ns + "_" + prefix + "_" + n + "_" + suffix;
                _log.Warn("CustomArmor Item-ID <i>" + newId + "</i> is already used, remapping <i>" + id + "</i> to <i>" + alt);
                newId = alt;
            }
            Unregister(itemId);
            Register(newId);
        }
        _changedItemIds[ns + ":" + id] = newId;
        _log.Warn("Found malformed CustomArmor Item-ID <i>" + id + "</i>, remapping to <i>" + newId);
        Nodes.Rename(nexoItemNode, itemKey, newId);
        return newId;
    }

    private void ConvertCustomBlock(YMap iaItem, string ns, string itemId, YMap nexoItem, string type)
    {
        YMap blockNode;
        string blockId = ns + ":" + itemId;
        if (_fix && type is "REAL" or "TILE" or "ENTITY" or "REAL_TRANSPARENT")
        {
            blockNode = Nodes.MapOrCreate(nexoItem, "Mechanics", "custom_block");
            blockNode["type"] = type == "REAL_TRANSPARENT" ? "CHORUSBLOCK" : "NOTEBLOCK";
            _log.Warn($"Block {blockId} has ItemsAdder's type {type}, converted to {blockNode["type"]}: place it again, the ones already in the world are not taken over");
        }
        // fix: a block the cache does not know (packs from a shop ship no cache) would get a made-up number shared with
        // the next one; Nexo picks a free number when there is none
        else if (_fix && type is "REAL_NOTE" or "REAL_WIRE" && Nodes.Get(type == "REAL_NOTE" ? _noteBlockVariationCache : _stringBlockVariationCache, blockId) == null)
        {
            blockNode = Nodes.MapOrCreate(nexoItem, "Mechanics", "custom_block");
            blockNode["type"] = type == "REAL_NOTE" ? "NOTEBLOCK" : "STRINGBLOCK";
            if (type == "REAL_WIRE") blockNode["is_tall"] = Nodes.GetBool(iaItem, false, "specific_properties", "block", "shift_up");
        }
        else if (type == "REAL_NOTE")
        {
            blockNode = Nodes.MapOrCreate(nexoItem, "Mechanics", "custom_block");
            blockNode["type"] = "NOTEBLOCK";
            int raw = Nodes.GetInt(_noteBlockVariationCache, 0, ns + ":" + itemId);
            int? mv = NoteModernVariation(raw - 256, itemId);
            if (mv != null) blockNode["custom_variation"] = mv.Value;
        }
        else if (type == "REAL_WIRE")
        {
            blockNode = Nodes.MapOrCreate(nexoItem, "Mechanics", "custom_block");
            blockNode["type"] = "STRINGBLOCK";
            blockNode["is_tall"] = Nodes.GetBool(iaItem, false, "specific_properties", "block", "shift_up");
            int raw = Nodes.GetInt(_stringBlockVariationCache, 0, ns + ":" + itemId);
            blockNode["custom_variation"] = StringModernVariation(raw - 1008);
        }
        else
        {
            _log.Error("Failed to properly migrate " + itemId + " to Nexo...");
            _log.Warn("      Item is a Custom-Block with unsupported type " + type);
            return;
        }
        object? model = Nodes.GetBool(iaItem, false, "resource", "generate") ? itemId : Nodes.GetString(iaItem, null, "resource", "model_path");
        if (model != null) blockNode["model"] = model; else blockNode.Remove("model");
        double hardness;
        if (_fix)
        {
            object? h = Nodes.Get(iaItem, "specific_properties", "block", "hardness") ?? Nodes.Get(iaItem, "block", "hardness");
            hardness = ToDouble(h, 2.0);
        }
        else
        {
            hardness = Nodes.GetDouble(iaItem, 2.0, "block", "hardness");
        }
        blockNode["hardness"] = hardness;
        if (_fix && Nodes.GetBool(iaItem, false, "specific_properties", "block", "no_explosion")) blockNode["blast_resistant"] = true;
        ConvertBlockSounds(blockNode, Nodes.Map(iaItem, "specific_properties", "block"));
        ConvertPlaceableOn(blockNode, iaItem);
    }

    /// <summary>NoteMechanicHelpers.modernCustomVariation(legacyBlockData(cv)); null if the instrument is invalid.</summary>
    private int? NoteModernVariation(int cv, string itemId)
    {
        sbyte instrumentType = unchecked((sbyte)(((cv + 26) % 400) / 25));
        if (instrumentType < 0 || instrumentType > 22) return null;
        int note = cv % 25;
        if (note < 0)
        {
            _log.Warn("Invalid note-block variation " + (cv + 256) + " for " + itemId + ", custom_variation not set");
            return null;
        }
        bool powered = cv >= 400;
        return instrumentType * 50 + note + (powered ? 25 : 0);
    }

    internal static int StringModernVariation(int cv) =>
        ((cv & 8) != 0 ? 1 : 0) | ((cv & 4) != 0 ? 2 : 0) | ((cv & 1) != 0 ? 4 : 0) | ((cv & 2) != 0 ? 8 : 0) | (cv & 0x70);

    private void ConvertBlockSounds(YMap target, YMap? source)
    {
        object? sound = source?["sound"];
        if (sound == null) { target.Remove("block_sounds"); return; }
        object? copy = Nodes.DeepCopy(sound);
        if (_fix && copy is YMap cm)
        {
            var renamed = new YMap();
            foreach (var e in cm)
            {
                string k = e.Key switch
                {
                    "placed" => "place",
                    "broken" => "break",
                    "stepped" => "step",
                    "fell" => "fall",
                    _ => e.Key,
                };
                object? v = e.Value;
                if (v is YMap vm) Nodes.Rename(vm, "name", "sound");
                renamed[k] = v;
            }
            copy = renamed;
        }
        target["block_sounds"] = copy;
    }

    private static void ConvertPlaceableOn(YMap target, YMap? source)
    {
        if (source == null) return;
        object? ceiling = source["ceiling"], walls = source["walls"], floor = source["floor"];
        if (ceiling != null) Nodes.MapOrCreate(target, "limited_placing")["roof"] = Nodes.DeepCopy(ceiling);
        if (walls != null) Nodes.MapOrCreate(target, "limited_placing")["wall"] = Nodes.DeepCopy(walls);
        if (floor != null) Nodes.MapOrCreate(target, "limited_placing")["floor"] = Nodes.DeepCopy(floor);
    }

    private bool EntityIs(string? entity, string expected)
    {
        if (entity == null) return false;
        return _fix ? string.Equals(expected, entity, StringComparison.OrdinalIgnoreCase) : expected == entity;
    }

    private void ConvertFurniture(YMap iaItem, YMap nexoItem)
    {
        YMap fn = Nodes.MapOrCreate(nexoItem, "Mechanics", "furniture");
        YMap iaF = AsMap(Nodes.Get(iaItem, "behaviours", "furniture"));
        YMap iaDT = AsMap(iaF["display_transformation"]);
        string? entity = Nodes.GetString(iaF, null, "entity");
        // fix: ItemsAdder's default entity is an armor stand; Nexo's converter leaves it out and loses the model's head display
        bool isArmorStand = EntityIs(entity, "ARMOR_STAND") || _fix && entity == null && iaDT.Count == 0;
        bool isItemFrame = EntityIs(entity, "ITEM_FRAME");
        string? adjust = Nodes.GetString(iaDT, null, "adjust_legacy_model");
        string transform = isArmorStand ? "HEAD" : isItemFrame ? "FIXED"
            : adjust == "armor_stand" ? "HEAD" : adjust == "item_frame" ? "FIXED" : "NONE";
        Nodes.Set(fn, Nodes.GetString(iaDT, transform, "transform"), "properties", "display_transform");
        if (iaDT["translation"] != null)
        {
            var parts = ChildrenMap(iaDT["translation"]).Select(kv => RemoveSuffix(JavaFormat.Double(ToDouble(kv.Value, 0.0)), ".0"));
            Nodes.Set(fn, string.Join(",", parts), "properties", "translation");
        }
        if (iaDT["scale"] != null)
        {
            double def = isItemFrame ? 0.5 : 1.0;
            var parts = ChildrenMap(iaDT["scale"]).Select(kv => RemoveSuffix(JavaFormat.Double(ToDouble(kv.Value, def)), ".0"));
            Nodes.Set(fn, string.Join(",", parts), "properties", "scale");
        }
        if (adjust is "armor_stand" or "item_frame")
        {
            bool asStand = adjust == "armor_stand";
            Nodes.Set(fn, asStand ? "0.65,0.65,0.65" : "0.5,0.5,0.5", "properties", "scale");
            Nodes.Set(fn, asStand ? "0,1.7,0" : "0,0,0", "properties", "translation");
            // fix: with limited_placing Nexo turns FIXED furniture to the surface itself; a second turn lays the model on its side
            if (!asStand && !(_fix && Nodes.Map(iaF, "placeable_on") != null)) Nodes.Set(fn, "0.707,0,0,-0.707", "properties", "right_rotation");
        }

        // fix: an armor stand wears the model at 0.625 of its size, 1.6885 blocks above the ground; Nexo's display is in the
        // block's centre (0.5) at full size, which puts these models two blocks under the floor
        if (_fix && (adjust == "armor_stand" || isArmorStand && iaDT["scale"] == null && iaDT["translation"] == null))
        {
            Nodes.Set(fn, "0.625,0.625,0.625", "properties", "scale");
            Nodes.Set(fn, "0,1.1885,0", "properties", "translation");
        }
        if (_fix) TurnToPlayer(fn, iaF, isItemFrame);

        YMap h = AsMap(iaF["hitbox"]);
        // Nexo reads furniture block positions with toIntOrNull: "1.0" becomes 0 (barriers collapse, lights land in a
        // barrier and are dropped), so fix mode writes whole numbers. Nexo's own converter writes doubles.
        string P(double v) => _fix ? ((int)Math.Floor(v)).ToString(CultureInfo.InvariantCulture) : JavaFormat.Double(v);
        var barrierSet = new HashSet<string>(StringComparer.Ordinal);
        if (Nodes.GetBool(iaF, false, "solid"))
        {
            double xo = Nodes.GetDouble(h, 0.0, "width_offset"), yo = Nodes.GetDouble(h, 0.0, "height_offset"),
                zo = Nodes.GetDouble(h, 0.0, "length_offset");
            // ItemsAdder's hitbox defaults to 1x1x1; Nexo's converter uses 0 (no barrier: furniture cannot be broken or sat on)
            int d = _fix ? 1 : 0;
            int xs = Nodes.GetInt(h, d, "width"), ys = Nodes.GetInt(h, d, "height"), zs = Nodes.GetInt(h, d, "length");
            var barriers = new List<object?>();
            for (int x = 0; x < xs; x++)
                for (int y = 0; y < ys; y++)
                    for (int z = 0; z < zs; z++)
                    {
                        var b = P(x + xo) + "," + P(y + yo) + "," + P(z + zo);
                        barriers.Add(b);
                        barrierSet.Add(b);
                    }
            Nodes.Set(fn, barriers, "hitbox", "barriers");
        }
        else
        {
            string s = S(Nodes.GetDouble(h, 0.0, "width_offset")) + "," + S(Nodes.GetDouble(h, 0.0, "height_offset")) + ","
                       + S(Nodes.GetDouble(h, 0.0, "length_offset")) + " " + S(Nodes.GetDouble(h, 1.0, "width")) + ","
                       + S(Nodes.GetDouble(h, 1.0, "height"));
            Nodes.Set(fn, new List<object?> { s }, "hitbox", "interactions");
        }
        if (iaF["light_level"] != null)
        {
            double off = RoundHalfEven2(Nodes.GetDouble(h, 0.0, "height") - Nodes.GetDouble(h, 0.0, "height_offset"));
            int ll = Math.Max(0, Math.Min(15, Nodes.GetInt(iaF, 0, "light_level")));
            string light = "0," + JavaFormat.Double(off) + ",0";
            if (_fix)
            {
                // a light inside a barrier is dropped by Nexo ("lights that overlap with the barrierHitboxes"): first free block above
                int ly = (int)Math.Floor(off);
                while (barrierSet.Contains("0," + ly + ",0")) ly++;
                light = "0," + ly + ",0";
            }
            fn["lights"] = new List<object?> { light + " " + ll.ToString(CultureInfo.InvariantCulture) };
        }
        if (Nodes.Get(iaItem, "behaviours", "furniture_sit") != null)
        {
            YMap sit = AsMap(Nodes.Get(iaItem, "behaviours", "furniture_sit"));
            double hh = RoundHalfEven2(Nodes.GetDouble(sit, 0.0, "sit_height") - 0.6);
            fn["seats"] = new List<object?> { "0," + JavaFormat.Double(hh) + ",0" };
        }
        if (_fix)
        {
            ConvertBlockSounds(fn, iaF);
            ConvertPlaceableOn(fn, Nodes.Map(iaF, "placeable_on"));
        }
        // literal: convertBlockSounds(fn, fn) and convertPlaceableOn(fn, fn.placeable_on) are no-ops
    }

    /// <summary>
    /// ItemsAdder places an armor stand facing the way the player looks, Nexo its display facing the player: half a turn
    /// apart. Item frames stand as in Nexo. opposite_direction is another half turn.
    /// </summary>
    private static void TurnToPlayer(YMap fn, YMap iaF, bool isItemFrame)
    {
        bool isHead = "HEAD".Equals(Nodes.GetString(fn, null, "properties", "display_transform"), StringComparison.OrdinalIgnoreCase);
        bool opposite = Nodes.GetBool(iaF, false, "opposite_direction");
        if (isHead ? opposite : !(isItemFrame && opposite)) return;
        // Nexo lays FIXED furniture against its surface: there the model's upright axis is z
        Nodes.Set(fn, isHead ? "0,1,0,0" : "0,0,1,0", "properties", "right_rotation");
        // the translation is applied after the turn, so it has to turn along
        if (!isHead || Nodes.GetString(fn, null, "properties", "translation")?.Split(',') is not { Length: 3 } t) return;
        string Minus(string v) => v == "0" ? v : v.StartsWith('-') ? v[1..] : "-" + v;
        Nodes.Set(fn, $"{Minus(t[0])},{t[1]},{Minus(t[2])}", "properties", "translation");
    }

    private static string S(double v) => RemoveSuffix(JavaFormat.Double(v), ".0");

    private void ConvertPack(YMap iaItem, string ns, string itemId, YMap nexoItem, Dictionary<string, string[]> armorLayerPaths)
    {
        bool attach = nexoItem["Pack"] is not YMap;
        YMap pack = attach ? new YMap() : (YMap)nexoItem["Pack"]!;

        string? t = Nodes.GetString(iaItem, null, "specific_properties", "block", "placed_model", "type");
        if (t == "REAL_NOTE" || _fix && t is "REAL" or "TILE" or "ENTITY" or "REAL_TRANSPARENT") pack["parent_model"] = "block/cube_all";
        else if (t == "REAL_WIRE") pack["parent_model"] = "block/cross";
        YMap? textureMap = _fix ? Nodes.Map(iaItem, "resource", "textures") : null;
        if (textureMap != null && t is not (null or "REAL_WIRE")) pack["parent_model"] = "block/cube";
        if (_fix && Nodes.GetString(iaItem, null, "resource", "nexo_parent") is { } ownParent) pack["parent_model"] = ParentModel(ownParent, ns);
        if (_fix && Nodes.GetBool(iaItem, false, "resource", "nexo_oversized_in_gui")) pack["oversized_in_gui"] = true;
        if (_fix && !Nodes.GetBool(iaItem, true, "resource", "nexo_hand_animation_on_swap")) pack["hand_swap_animation"] = false;

        bool modelRan = false;
        // fix: with generate: true IA builds the model from textures, model_path is only its name (no such file in the pack)
        bool generated = _fix && Nodes.GetBool(iaItem, false, "resource", "generate") && Nodes.Get(iaItem, "resource", "textures") != null;
        if (!generated && Nodes.Get(iaItem, "resource", "model_path") != null)
        {
            modelRan = true;
            string mp = Nodes.GetString(iaItem, null, "resource", "model_path")
                        ?? throw new NullReferenceException("resource.model_path is not a scalar");
            string full = mp.Contains(':') ? mp : ns + ":" + mp;
            pack["model"] = RemoveSuffix(RemovePrefix(full, "minecraft:"), ".json");
        }
        if (textureMap != null && !modelRan)
        {
            var map = new YMap();
            foreach (var kv in textureMap) map[kv.Key] = PackRef(JavaString(kv.Value), ns);
            pack["textures"] = map;
        }
        else if (!modelRan && Nodes.Get(iaItem, "resource", "textures") != null)
        {
            var list = new List<object?>();
            foreach (var s in Nodes.StringList(iaItem, "resource", "textures"))
            {
                string v = RemoveSuffix(RemovePrefix(s.Contains(':') ? s : ns + ":" + s, "minecraft:"), ".png");
                if (IsVanillaTexture(s, v)) continue;
                list.Add(v);
            }
            if (list.Count == 1) pack["texture"] = list[0];
            else if (list.Count > 0) pack["textures"] = list;
        }

        // custom model data
        string? material = Nodes.GetString(iaItem, null, "resource", "material");
        if (material == null && _fix) material = "PAPER";
        bool cmdSet = false;
        // fix: the item renders through its item_model; Pack.custom_model_data on a vanilla material makes Nexo 1.19.1
        // rewrite that vanilla item's definition (broken fallback = purple/black). ItemsAdder's own numbers are dropped,
        // a model_id the pack author chose (for MMOInventory/MMOCore, other plugins) stays as the item component only.
        if (_fix) cmdSet = true;
        if (_fix && Nodes.Get(iaItem, "resource", "model_id") != null)
            Nodes.Set(nexoItem, new List<object?> { Nodes.GetInt(iaItem, 0, "resource", "model_id") }, "Components", "custom_model_data", "floats");
        if (!cmdSet && material != null)
        {
            object? cmd = ChildrenMap(_customModelDataCache[material])[ns + ":" + itemId];
            if (cmd != null) { pack["custom_model_data"] = ToInt(cmd); cmdSet = true; }
        }
        if (!cmdSet && Nodes.Get(iaItem, "resource", "model_id") != null)
            pack["custom_model_data"] = Nodes.GetInt(iaItem, 0, "resource", "model_id");

        // special materials
        string prefix = pack["model"] == null ? "texture" : "model";
        string? raw;
        if (pack.ContainsKey("model")) raw = Nodes.GetString(iaItem, null, "resource", "model_path");
        else if (pack.ContainsKey("textures"))
        {
            var tx = Nodes.StringList(pack, "textures");
            raw = tx.Count == 0 ? itemId : tx[0];
        }
        // fix: Nexo names bow/crossbow states after the item id; IA's generated states follow the texture (catastrophe_0.png)
        else if (_fix && pack["texture"] is string single) raw = single;
        else raw = itemId;
        string path = raw != null ? RemoveSuffix(PrependIfMissing(raw, ns + ":"), ".png") : PrependIfMissing(itemId, ns + ":");
        // fix: "minecraft:x" and "other_pack:x" already have their namespace
        if (_fix && raw != null && raw.Contains(':')) path = PackRef(raw, ns);
        switch (JavaString(nexoItem["material"]))
        {
            case "BOW":
                pack["pulling_" + prefix + "s"] = new List<object?> { path + "_0", path + "_1", path + "_2" };
                break;
            case "CROSSBOW":
                pack["pulling_" + prefix + "s"] = new List<object?> { path + "_0", path + "_1", path + "_2" };
                pack["charged_" + prefix] = path + "_charged";
                pack["firework_" + prefix] = path + "_firework";
                break;
            case "FISHING_ROD": pack["cast_" + prefix] = path + "_cast"; break;
            case "SHIELD": pack["blocking_" + prefix] = path + "_blocking"; break;
        }

        // fix: states the item names itself instead of ItemsAdder's _0, _1 ... file names
        if (_fix && Nodes.Map(iaItem, "resource", "nexo_states") is { } states)
        {
            foreach (var key in new[] { "pulling_" + prefix + "s", "charged_" + prefix, "firework_" + prefix, "cast_" + prefix, "blocking_" + prefix }) pack.Remove(key);
            string kind = JavaString(states["kind"]);
            var pulling = states.Where(kv => kv.Key.StartsWith("pulling_", StringComparison.Ordinal))
                .OrderBy(kv => int.Parse(kv.Key[8..], CultureInfo.InvariantCulture)).Select(kv => (object?)PackRef(JavaString(kv.Value), ns)).ToList();
            if (pulling.Count > 0) pack["pulling_" + kind + "s"] = pulling;
            foreach (var (ia, nexo) in new[] { ("arrow", "charged_"), ("rocket", "firework_"), ("cast", "cast_"), ("blocking", "blocking_") })
                if (states[ia] != null) pack[nexo + kind] = PackRef(JavaString(states[ia]), ns);
        }

        // custom armor layers
        string? eq = Nodes.GetString(iaItem, null, "equipment", "id");
        if (eq != null) SetLayers(pack, ArmorLayers(eq, ns, armorLayerPaths));
        string? ca = Nodes.GetString(iaItem, null, "specific_properties", "armor", "custom_armor");
        if (ca != null) SetLayers(pack, ArmorLayers(ca, ns, armorLayerPaths));

        if (attach && pack.Count > 0) nexoItem["Pack"] = pack;
    }

    private string[]? ArmorLayers(string id, string ns, Dictionary<string, string[]> sameFile) =>
        sameFile.GetValueOrDefault(id) ?? _iaArmorLayers.GetValueOrDefault(id.Contains(':') ? id : ns + ":" + id);

    /// <summary>A model or texture path of an ItemsAdder config as Nexo wants it: with its namespace, without file ending.</summary>
    private static string PackRef(string path, string ns) =>
        RemoveSuffix(RemoveSuffix(RemovePrefix(path.Contains(':') ? path : ns + ":" + path, "minecraft:"), ".json"), ".png");

    /// <summary>A parent model without a namespace is the pack's own, or Minecraft's (block/cross) when the pack has none.</summary>
    private string ParentModel(string parent, string ns)
    {
        bool vanilla = !parent.Contains(':') && (parent.StartsWith("block/", StringComparison.Ordinal) || parent.StartsWith("item/", StringComparison.Ordinal))
            && !File.Exists(Path.Combine(_out, "pack", "external_packs", "ItemsAdder", "assets", ns, "models", RemoveSuffix(parent, ".json") + ".json"));
        return vanilla ? parent : PackRef(parent, ns);
    }

    private static void SetLayers(YMap pack, string[]? layers)
    {
        if (layers == null) return;
        YMap ca = Nodes.MapOrCreate(pack, "CustomArmor");
        ca["layer1"] = layers[0];
        ca["layer2"] = layers[1];
    }

    /// <summary>Approximation of vanillaTextures.contains(it) (see Java).</summary>
    private static bool IsVanillaTexture(string original, string converted) =>
        original.StartsWith("minecraft:", StringComparison.Ordinal) && !converted.Contains(':')
        && (converted.StartsWith("item/", StringComparison.Ordinal) || converted.StartsWith("block/", StringComparison.Ordinal));

    // =====================================================================================================
    // 2.10 glyphs
    // =====================================================================================================

    private void ConvertGlyphs(YMap iaNode, string ns, YMap g)
    {
        foreach (var e in ChildrenMap(Nodes.Get(iaNode, "font_images")))
        {
            string fontImageId = e.Key;
            YMap fi = AsMap(e.Value);
            string? path = Nodes.GetString(fi, null, "path");
            Nodes.Set(g, path == null ? null : (path.Contains(':') ? path : ns + ":" + path), fontImageId, "texture");
            Nodes.Set(g, Nodes.DeepCopy(fi["scale_ratio"]), fontImageId, "height");
            Nodes.Set(g, Nodes.DeepCopy(fi["y_position"]), fontImageId, "ascent");
            Nodes.Set(g, Nodes.DeepCopy(fi["permission"]), fontImageId, "permission");
            // fix: a pack without ItemsAdder's cache still names its fixed characters; other plugins' configs contain them
            object? ch = _glyphCharCache[ns + ":" + fontImageId] ?? (_fix ? fi["symbol"] : null);
            Nodes.Set(g, Nodes.DeepCopy(ch), fontImageId, "char");
        }
    }

    // =====================================================================================================
    // 2.9 recipes
    // =====================================================================================================

    /// <summary>
    /// Fix mode: sorts ItemsAdder's recipes into the files Nexo reads. Nexo's own converter writes shapeless recipes as
    /// shaped ones without a shape and furnace recipes under "ingredient" (Nexo reads "input"), so both fail to load.
    /// </summary>
    private void CollectRecipes()
    {
        // Nexo registers every recipe as nexo:<name>: one name for a crafting and a furnace recipe would clash
        var used = new HashSet<string>(StringComparer.Ordinal);
        void Add(string type, string ns, string name, YMap recipe)
        {
            string key = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9/._-]", "_");
            if (!used.Add(key))
            {
                string first = key;
                key = Lower(ns) + "_" + first;
                for (int n = 2; !used.Add(key); n++) key = Lower(ns) + "_" + first + "_" + n;
            }
            foreach (var part in new[] { recipe["result"], recipe["input"] }.Concat(ChildrenMap(recipe["ingredients"]).Select(kv => kv.Value)))
                if (Nodes.GetString(part as YMap, null, "nexo_item") is { } item && !IsRegistered(item))
                    _log.Warn($"Recipe {key} uses the item {item}, which is not in this pack: Nexo only loads it if the server has that item");
            if (!_recipeNodes.TryGetValue(type, out var list))
            {
                _recipeNodes[type] = list = new List<YMap>();
                _recipeOrder.Add(type);
            }
            list.Add(new YMap { [key] = recipe });
        }

        foreach (var (ns, type, id, source) in _iaRecipes)
        {
            if (!Nodes.GetBool(source, true, "enabled")) continue;
            if (type is not ("crafting_table" or "cooking")) { Drop("recipe type " + type, ns + ":" + id); continue; }
            try
            {
                var r = (YMap)Nodes.DeepCopy(source)!;
                if (r.Pop("return_items") != null) Drop("recipe return_items", ns + ":" + id);
                bool shapeless = Nodes.GetBool(r, false, "shapeless");
                r.Remove("shapeless");
                if (r["result"] is YMap res && res["item"] is string item) res["item"] = Qualify(item, ns);
                foreach (var kv in ChildrenMap(r["ingredients"])) ((YMap)r["ingredients"]!)[kv.Key] = Ingredient(kv.Value, ns, id);
                if (r["ingredient"] != null) r["ingredient"] = Ingredient(r["ingredient"], ns, id);

                if (type == "cooking")
                {
                    var machines = Nodes.StringList(r, "machines");
                    ConvertRecipe(r);
                    Nodes.Rename(r, "ingredient", "input");
                    r.PutIfAbsent("cookingTime", 200);
                    foreach (var machine in machines.Count > 0 ? machines : new List<string> { "FURNACE" })
                    {
                        string? nexoType = Upper(machine) switch { "FURNACE" => "furnace", "BLAST_FURNACE" => "blasting", "SMOKER" => "smoking", "CAMPFIRE" => "campfire", _ => null };
                        if (nexoType != null) Add(nexoType, ns, nexoType == "furnace" ? id : id + "_" + nexoType, (YMap)Nodes.DeepCopy(r)!);
                    }
                    continue;
                }

                var patterns = r.Where(kv => kv.Key.StartsWith("pattern", StringComparison.Ordinal)).ToList();
                foreach (var p in patterns) r.Remove(p.Key);
                if (shapeless)
                {
                    ConvertRecipe(r);
                    // Nexo adds an ingredient "amount" times; without the key that is 0 and the recipe has no ingredients
                    foreach (var kv in ChildrenMap(r["ingredients"])) (kv.Value as YMap)?.PutIfAbsent("amount", 1);
                    Add("shapeless", ns, id, r);
                    continue;
                }
                foreach (var p in patterns)
                {
                    var one = (YMap)Nodes.DeepCopy(r)!;
                    one["pattern"] = p.Value;
                    ConvertRecipe(one);
                    // Nexo drops the whole recipe over an ingredient letter that is not in the shape
                    string letters = string.Concat(Nodes.StringList(one, "shape"));
                    foreach (var kv in ChildrenMap(one["ingredients"]).ToList())
                        if (!letters.Contains(kv.Key, StringComparison.Ordinal)) ((YMap)one["ingredients"]!).Remove(kv.Key);
                    Add("shaped", ns, id + p.Key["pattern".Length..], one);
                }
            }
            catch (Exception e)
            {
                _log.Error($"Failed to convert recipe {ns}:{id}", e);
            }
        }
    }

    /// <summary>A bare custom id means the recipe's own namespace; materials stay as they are.</summary>
    private static string Qualify(string item, string ns) =>
        item.Contains(':') || IaStaticData.MatchMaterial(Upper(item)) ? item : ns + ":" + item;

    private object? Ingredient(object? v, string ns, string recipe)
    {
        if (v is YMap m)
        {
            if (m["potion_type"] != null) Drop("potion_type of a recipe ingredient (any potion works)", ns + ":" + recipe);
            v = m["item"] ?? v;
        }
        return v is string s ? Qualify(s, ns) : v;
    }

    private void WriteRecipes()
    {
        if (_fix) CollectRecipes();
        foreach (var type in _recipeOrder)
        {
            string f = Path.Combine(_out, "recipes", type + ".yml");
            YMap root;
            try
            {
                root = YamlIO.Load(f);
            }
            catch (Exception e)
            {
                _log.Error("Failed to load " + f, e);
                continue;
            }
            foreach (var group in _recipeNodes[type])
            {
                foreach (var re in group)
                {
                    try
                    {
                        if (re.Value is not YMap r) continue;
                        ConvertRecipe(r);
                        root[re.Key] = Nodes.DeepCopy(r);
                    }
                    catch (Exception e)
                    {
                        _log.Error("Failed to convert recipe " + re.Key, e);
                    }
                }
            }
            try
            {
                if (root.Count > 0) YamlIO.Save(root, f);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _log.Error("Failed to save " + f, e);
            }
        }
    }

    private void ConvertRecipe(YMap r)
    {
        r.Remove("enabled");
        object? shape = Nodes.Rename(r, "pattern", "shape");
        if (shape != null)
        {
            var rows = Nodes.StringList(r, "shape").Select(row => (object?)row.Replace("X", " ")).ToList();
            r["shape"] = rows;
        }
        if (r["result"] is YMap res)
        {
            object? itemObj = res.Pop("item");
            string? item = itemObj == null ? null : JavaString(itemObj);
            if (item != null)
            {
                if (_fix && IsVanillaRef(item)) res["minecraft_type"] = VanillaName(item);
                else if (item.Contains(':')) res["nexo_item"] = ChangedOr(item, SubstringAfter(item, ":"));
                else if (IaStaticData.MatchMaterial(Upper(item))) res["minecraft_type"] = Upper(item);
                else res["nexo_item"] = ChangedOr(item, SubstringAfter(item, ":"));
            }
        }
        if (r["ingredients"] is YMap ing)
        {
            foreach (var e in ing)
            {
                object? v = MapIngredient(e.Value);
                if (v != null) ing[e.Key] = v;
            }
        }
        if (r["ingredient"] != null)
        {
            object? v = MapIngredient(r["ingredient"]);
            if (v != null) r["ingredient"] = v;
        }
        Nodes.Rename(r, "exp", "experience");
        Nodes.Rename(r, "cook_time", "cookingTime");
        r.Remove("machines");
    }

    private object? ChangedOr(string key, string def) => _changedItemIds.ContainsKey(key) ? _changedItemIds[key] : def;

    private object? MapIngredient(object? v)
    {
        if (v == null || v is YMap || v is List<object?>) return null;
        string s = JavaString(v);
        if (_fix && IsVanillaRef(s)) return new YMap { ["minecraft_type"] = VanillaName(s) };
        if (s.Contains(':')) return new YMap { ["nexo_item"] = SubstringAfter(JavaString(ChangedOr(s, s)), ":") };
        if (Upper(s) == s) return new YMap { ["minecraft_type"] = s };
        // fix mode: a bare lower-case id is resolved like the result item (Nexo cannot read a plain string)
        if (_fix) return IaStaticData.MatchMaterial(Upper(s)) ? new YMap { ["minecraft_type"] = Upper(s) } : new YMap { ["nexo_item"] = ChangedOr(s, s) };
        return s;
    }

    /// <summary>Fix mode only: a vanilla minecraft:&lt;material&gt; reference becomes minecraft_type.</summary>
    private static bool IsVanillaRef(string s) => s.StartsWith("minecraft:", StringComparison.Ordinal) && IaStaticData.MatchMaterial(s);

    private static string VanillaName(string s) => Upper(s["minecraft:".Length..]);

    // =====================================================================================================
    // 3. resource pack
    // =====================================================================================================

    /// <summary>
    /// fix: ItemsAdder 4.0.12+ generates sounds.json from the "sounds:" sections of the configs; Nexo's converter
    /// ignores them, so the sound files would have no ids.
    /// </summary>
    private void WriteSoundsJson(List<string> configFiles, string assets)
    {
        foreach (var file in configFiles)
        {
            YMap y;
            try { y = YamlIO.Load(file); } catch { continue; } // reported by ConvertFile
            var ns = Nodes.GetString(y, null, "info", "namespace");
            if (ns == null || !Regex.IsMatch(ns, "^[a-z0-9_.-]+$") || ns.Trim('.').Length == 0 || Nodes.Map(y, "sounds") is not { } sounds) continue;
            var target = Path.Combine(assets, ns, "sounds.json");
            JsonObject json;
            try { json = File.Exists(target) ? (JsonObject)JsonNode.Parse(FileUtil.ReadText(target))! : new JsonObject(); }
            catch (Exception e) { _log.Warn($"{ns}/sounds.json could not be read, sounds of {FileUtil.Rel(_iaFolder, file)} left out: {e.Message}"); continue; }
            foreach (var (id, sound) in Nodes.ChildMaps(sounds))
            {
                if (json.ContainsKey(id) || Nodes.GetString(sound, null, "path") is not { } path) continue;
                if (path.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)) path = path[..^4];
                var entry = new JsonObject { ["name"] = path.Contains(':') ? path : ns + ":" + path };
                var settings = Nodes.Map(sound, "settings");
                foreach (var k in new[] { "volume", "pitch", "weight", "attenuation_distance" })
                    if (Nodes.TryDouble(Nodes.Get(settings, k), out var d)) entry[k] = d;
                foreach (var k in new[] { "stream", "preload" })
                    if (Nodes.GetBool(settings, false, k)) entry[k] = true;
                var ev = new JsonObject { ["sounds"] = new JsonArray(entry) };
                if (Nodes.GetString(settings, null, "subtitle") is { } sub) ev["subtitle"] = sub;
                json[id] = ev;
                if (Nodes.GetBool(sound, false, "jukebox", "enabled"))
                    _log.Warn($"Sound {ns}:{id}: jukebox settings are not converted, add jukebox_playable to it in Nexo's sounds.yml");
            }
            if (json.Count == 0) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            FileUtil.WriteText(target, json.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
    }

    private void ConvertResourcePack(string nexoIaPack)
    {
        string assets = Path.Combine(nexoIaPack, "assets");
        string legacy = Path.Combine(_iaFolder, "data", "resource_pack");
        if (Exists(legacy)) CopyOverwrite(legacy, nexoIaPack);

        string contents = Path.Combine(_iaFolder, "contents");
        var dirs = new List<string>();
        WalkDirsBottomUp(contents, dirs);
        foreach (var d in dirs)
        {
            foreach (var name in new[] { "resourcepack", "resource_pack" })
            {
                string p = Path.Combine(d, name);
                if (Exists(p))
                {
                    string target = Exists(Path.Combine(p, "assets")) ? nexoIaPack : assets;
                    CopyOverwrite(p, target);
                }
            }
        }

        var nsDirs = Children(contents);
        for (int i = 0; i < nsDirs.Count; i++)
        {
            string ns = nsDirs[i];
            _log.Progress(0.05 + 0.35 * i / Math.Max(1, nsDirs.Count), "pack copy");
            string nsName = Path.GetFileName(ns);
            if (!Directory.Exists(ns) || nsName == "resourcepack" || nsName == "resource_pack") continue;
            foreach (var dir in Children(ns))
            {
                string dn = Path.GetFileName(dir);
                if (!Directory.Exists(dir) || dn == "configs" || dn == "resourcepack" || dn == "resource_pack") continue;
                string target = dn == "assets" ? assets : Path.Combine(assets, nsName, dn);
                CopyOverwrite(dir, target);
            }
        }
        // d) vanilla filtering: has no on-disk effect in Nexo 1.19.1 -> skipped
    }

    // =====================================================================================================
    // output merge + converter.yml
    // =====================================================================================================

    /// <summary>
    /// Moves the private staging tree into nexoFolder. nexoFolder is the runner's (normally empty) staging folder;
    /// if an earlier root already wrote the same file, YAML configs get only missing keys added (Java behaviour).
    /// </summary>
    private void MergeIntoNexo()
    {
        if (!Directory.Exists(_out)) return;
        Directory.CreateDirectory(_nexoFolder);
        MergeDir(_out, _nexoFolder);
    }

    private void MergeDir(string srcDir, string dstDir)
    {
        foreach (var src in Directory.GetFileSystemEntries(srcDir).OrderBy(p => p, StringComparer.Ordinal))
        {
            _ct.ThrowIfCancellationRequested();
            string rel = FileUtil.Rel(_out, src);
            string dst = Path.Combine(dstDir, Path.GetFileName(src));
            try
            {
                if (Directory.Exists(src))
                {
                    if (!Directory.Exists(dst) && !File.Exists(dst))
                    {
                        try { Directory.Move(src, dst); continue; }
                        catch (IOException) { /* e.g. different volume: fall back to per-file */ }
                    }
                    Directory.CreateDirectory(dst);
                    MergeDir(src, dst);
                    continue;
                }
                if (!File.Exists(dst))
                {
                    File.Move(src, dst);
                }
                else if (rel.EndsWith(".yml", StringComparison.Ordinal) && (rel.StartsWith("items/", StringComparison.Ordinal)
                         || rel.StartsWith("glyphs/", StringComparison.Ordinal) || rel.StartsWith("recipes/", StringComparison.Ordinal)))
                {
                    YMap existing = YamlIO.Load(dst);
                    YMap ours = YamlIO.Load(src);
                    var skipped = new List<string>();
                    foreach (var e in ours)
                    {
                        if (existing.ContainsKey(e.Key)) skipped.Add(e.Key);
                        else existing[e.Key] = e.Value;
                    }
                    if (skipped.Count < ours.Count) YamlIO.Save(existing, dst);
                    if (skipped.Count > 0)
                        _log.Warn("Skipped " + skipped.Count + " entries already present in existing " + rel + ": [" + string.Join(", ", skipped) + "]");
                }
                else if (_fix && PackJsonMerge.CanMerge(rel) && PackJsonMerge.Merge(dst, src) is var added && added >= 0)
                {
                    // several packs ship minecraft/font/default.json, atlases/blocks.json ...: keep the entries of both
                    if (added > 0) _log.Info($"Merged {added} entr{(added == 1 ? "y" : "ies")} into existing " + rel);
                }
                else
                {
                    _log.Warn("Skipped existing file " + rel);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                _log.Error("Failed to write " + rel, e);
            }
        }
    }

    private void WriteConverterYml()
    {
        string f = Path.Combine(_nexoFolder, "converter.yml");
        try
        {
            YMap root = YamlIO.Load(f);
            bool hadSection = root["itemsadderConverter"] is YMap;
            YMap sec = Nodes.MapOrCreate(root, "itemsadderConverter");
            if (!hadSection)
            {
                // defaults from the active Nexo profile (built-in 1.19.1 or the user's imported nexo.jar)
                YMap? tpl = null;
                try { tpl = YamlIO.Parse(NexoProfile.ConverterYmlTemplate)["itemsadderConverter"] as YMap; } catch { }
                if (tpl != null)
                {
                    foreach (var kv in tpl) if (kv.Key != "changedItemIds") sec[kv.Key] = kv.Value;
                }
                else
                {
                    sec["convertItems"] = true;
                    sec["convertResourcePack"] = true;
                    sec["convertFurnitureOnLoad"] = true;
                }
            }
            YMap ids = Nodes.MapOrCreate(sec, "changedItemIds");
            foreach (var kv in _changedItemIds) ids[kv.Key] = kv.Value;
            YamlIO.Save(root, f);
            if (_changedItemIds.Count > 0) _log.Info("Wrote " + _changedItemIds.Count + " changed item id(s) to converter.yml");
        }
        catch (Exception e)
        {
            _log.Error("Failed to write converter.yml", e);
        }
    }

    // =====================================================================================================
    // helpers
    // =====================================================================================================

    private YMap LoadQuiet(string f)
    {
        try
        {
            return YamlIO.Load(f);
        }
        catch (Exception e)
        {
            _log.Warn("Failed to load " + FileUtil.Rel(_iaFolder, f) + ": " + e.Message);
            return new YMap();
        }
    }

    private static bool Exists(string p) => File.Exists(p) || Directory.Exists(p);

    /// <summary>Direct children sorted case-insensitively (stand-in for File.listFiles order).</summary>
    private static List<string> Children(string dir)
    {
        if (!Directory.Exists(dir)) return new List<string>();
        try
        {
            var l = Directory.GetFileSystemEntries(dir);
            Array.Sort(l, (a, b) => JavaCaseInsensitive(Path.GetFileName(a), Path.GetFileName(b)));
            return l.ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new List<string>();
        }
    }

    /// <summary>Java String.CASE_INSENSITIVE_ORDER.</summary>
    private static int JavaCaseInsensitive(string a, string b)
    {
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++)
        {
            char c1 = a[i], c2 = b[i];
            if (c1 == c2) continue;
            c1 = char.ToUpperInvariant(c1); c2 = char.ToUpperInvariant(c2);
            if (c1 == c2) continue;
            c1 = char.ToLowerInvariant(c1); c2 = char.ToLowerInvariant(c2);
            if (c1 != c2) return c1 - c2;
        }
        return a.Length - b.Length;
    }

    /// <summary>Every config file of an ItemsAdder folder: any .yml below contents/PACK (not only configs/) and data/items_packs.</summary>
    internal static List<string> ConfigFiles(string iaFolder)
    {
        var files = new List<string>();
        foreach (var dir in Children(Path.Combine(iaFolder, "contents"))) WalkYml(dir, files);
        WalkYml(Path.Combine(iaFolder, "data", "items_packs"), files);
        return files;
    }

    /// <summary>walkBottomUp().filter { extension == "yml" } (files only), depth-first in listing order.</summary>
    private static void WalkYml(string dir, List<string> acc)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var c in Children(dir))
        {
            if (Directory.Exists(c)) WalkYml(c, acc);
            else if (c.EndsWith(".yml", StringComparison.Ordinal) && File.Exists(c)) acc.Add(c);
        }
    }

    /// <summary>walkBottomUp(dir).filter(isDirectory): children before parents, dir itself last.</summary>
    private static void WalkDirsBottomUp(string dir, List<string> acc)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var c in Children(dir)) if (Directory.Exists(c)) WalkDirsBottomUp(c, acc);
        acc.Add(dir);
    }

    /// <summary>Kotlin copyRecursively(target, overwrite = true): merges directories, overwrites files.</summary>
    private void CopyOverwrite(string src, string dst)
    {
        if (Directory.Exists(src))
        {
            _ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(dst);
            foreach (var c in Children(src)) CopyOverwrite(c, Path.Combine(dst, Path.GetFileName(c)));
        }
        else if (File.Exists(src))
        {
            // parent directories are created by the directory branch above (or exist for top-level file sources)
            string? parent = Path.GetDirectoryName(dst);
            if (parent != null && !Directory.Exists(parent)) Directory.CreateDirectory(parent);
            File.Copy(src, dst, true);
        }
    }

    /// <summary>mergeFrom: copy src into dst[key] where dst has no value yet (dst wins).</summary>
    private static void MergeFrom(YMap dst, string key, object? src)
    {
        if (src == null) return;
        dst[key] = Nodes.MergeKeepExisting(dst[key], src);
    }

    private static YMap AsMap(object? o) => o as YMap ?? new YMap();

    private static readonly YMap EmptyMap = new();
    private static YMap ChildrenMap(object? o) => o as YMap ?? EmptyMap;

    private static double ToDouble(object? o, double def)
    {
        if (o is string or int or long or double or float or System.Numerics.BigInteger && Nodes.TryDouble(o, out var d)) return d;
        return def;
    }

    private static int ToInt(object? o)
    {
        switch (o)
        {
            case int i: return i;
            case long l: return unchecked((int)l);
            case System.Numerics.BigInteger bi: return unchecked((int)(uint)(bi & uint.MaxValue));
            case double or float or string when Nodes.TryDouble(o, out var d): return JavaD2I(d);
            default: return 0;
        }
    }

    /// <summary>Java (int) cast of a double: NaN -> 0, saturating.</summary>
    private static int JavaD2I(double d) => double.IsNaN(d) ? 0 : d >= int.MaxValue ? int.MaxValue : d <= int.MinValue ? int.MinValue : (int)d;

    /// <summary>net.kyori Key.allowedInValue: [a-z0-9_.\-/].</summary>
    private static bool AllowedInValue(char c) =>
        c == '_' || c == '-' || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '/';
}
