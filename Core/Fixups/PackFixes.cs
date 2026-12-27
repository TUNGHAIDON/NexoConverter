using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NexoConverter.Core;

/// <summary>
/// A pack.mcmeta overlay whose "directory" is not [a-z0-9-_]+ makes Nexo reject the whole pack.mcmeta
/// ("Invalid directory name"). Renames such overlays (lower case, other characters -> '_', unique) on disk
/// and in pack.mcmeta.
/// </summary>
public sealed class OverlayNamesFixup : IFixup
{
    public string Id => "pack.overlay-names";
    public FixupGroup Group => FixupGroup.Pack;
    public string Description => "Rename resource-pack overlay folders that are not [a-z0-9-_] (Nexo rejects the pack.mcmeta)";

    private static readonly Regex OverlayBadChar = new("[^a-z0-9_\\-]", RegexOptions.CultureInvariant);

    public void Apply(FixupContext ctx) => Run(ctx);

    /// <summary>Returns the number of pack.mcmeta files changed.</summary>
    internal int Run(FixupContext ctx)
    {
        var packDir = ctx.PackDir;
        if (!Directory.Exists(packDir)) return 0;
        int changedFiles = 0;
        foreach (var meta in PackSanitizer.PackMetas(packDir))
        {
            var root = Path.GetDirectoryName(meta)!;
            var rel = FileUtil.Rel(packDir, meta);
            try
            {
                var node = PackJson.Parse(FileUtil.ReadText(meta), PackSanitizer.ReadOpts);
                var entries = PackSanitizer.OverlayEntries(node).ToList();
                if (entries.All(e => PackSanitizer.OverlayDirRx.IsMatch(e.Dir))) continue;
                var used = new HashSet<string>(entries.Where(e => PackSanitizer.OverlayDirRx.IsMatch(e.Dir)).Select(e => e.Dir), StringComparer.OrdinalIgnoreCase);
                foreach (var d in Directory.EnumerateDirectories(root)) used.Add(Path.GetFileName(d));
                var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (entry, dir) in entries)
                {
                    if (PackSanitizer.OverlayDirRx.IsMatch(dir)) continue;
                    // only a folder directly in the pack: "C:/x" or "../.." must never move a folder of the PC
                    if (dir.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || dir.Contains("..")) continue;
                    if (!renamed.TryGetValue(dir, out var nd))
                    {
                        var bas = OverlayBadChar.Replace(dir.ToLowerInvariant(), "_");
                        if (bas.Length == 0) bas = "overlay";
                        nd = bas;
                        // the old folder itself may differ only in case/characters: it does not block its new name
                        for (int n = 2; used.Contains(nd) && !nd.Equals(dir, StringComparison.OrdinalIgnoreCase); n++) nd = bas + "_" + n;
                        used.Add(nd);
                        renamed[dir] = nd;
                        var src = Path.Combine(root, dir);
                        if (Directory.Exists(src))
                        {
                            var tmp = Path.Combine(root, nd + ".overlay-rename-tmp");
                            Directory.Move(src, tmp);   // two steps: a case-only rename on Windows
                            Directory.Move(tmp, Path.Combine(root, nd));
                        }
                        ctx.Fixed(Id, meta, LogLevel.Warn, $"Renamed resource-pack overlay \"{dir}\" to \"{nd}\" in {rel} (Nexo only accepts [a-z0-9-_] overlay folders)");
                    }
                    entry["directory"] = nd;
                }
                FileUtil.WriteText(meta, node!.ToJsonString(new JsonSerializerOptions(PackSanitizer.Compact) { WriteIndented = true }));
                changedFiles++;
            }
            catch (Exception e)
            {
                ctx.Log.Warn($"Could not check overlays of {rel}: {e.Message}");
            }
        }
        return changedFiles;
    }
}

public enum PackJsonKind { Model, Font, Sounds, Atlas }

/// <summary>A model/font JSON file being repaired.</summary>
public sealed record PackJsonFile(string FullPath, string Rel, string OwnerNs, PackJsonKind Kind);

/// <summary>A repair of one parsed model or font JSON; returns true if it changed the object.</summary>
public interface IPackJsonFix
{
    string Id { get; }
    PackJsonKind Kind { get; }
    string Description { get; }
    bool Apply(JsonObject o, PackJsonFile file, PackJsonFixContext ctx);
}

public sealed class PackJsonFixContext
{
    internal PackJsonFixContext(FixupContext fixup, PackSanitizer.TextureIndex index) { Fixup = fixup; Index = index; }
    public FixupContext Fixup { get; }
    internal PackSanitizer.TextureIndex Index { get; }
    /// <summary>Replacement for a texture reference that does not exist in any pack, or null (see <see cref="PackSanitizer.ResolveTexture"/>).</summary>
    public string? ResolveTexture(string reference, string ownerNs) => Index.Resolve(reference, ownerNs);
    /// <summary>True when the texture ("ns:path" or "path" = minecraft) is in some pack or is a vanilla one.</summary>
    public bool TextureExists(string reference)
    {
        var full = reference.Contains(':') ? reference : "minecraft:" + reference;
        return Index.Keys.Contains(full) || PackSanitizer.IsVanillaTexture(full);
    }
}

/// <summary>The per-file model/font fixes in the order they are applied to each file.</summary>
public static class PackJsonFixes
{
    public static IReadOnlyList<IPackJsonFix> All { get; } = new IPackJsonFix[]
    {
        new InvalidParentFix(), new EmptyElementsFix(), new MissingModelTexturesFix(), new VanillaOverridesFix(), new OverrideRefsFix(), new MissingFontTexturesFix(), new SoundNamespaceFix(), new AtlasMissingSourcesFix(),
    };
}

/// <summary>
/// Runs <see cref="PackJsonFixes"/> over every model and font JSON of the pack; each file is parsed once and
/// rewritten (compact) only if a fix changed it.
/// </summary>
public sealed class PackJsonFixup : IFixup
{
    internal const string TrailingTextId = "pack.json-trailing-text";

    public string Id => "pack.json";
    public FixupGroup Group => FixupGroup.Pack;
    public string Description => "Model and font JSON repairs (see the model.* and font.* fixes)";

    public void Apply(FixupContext ctx)
    {
        int n = Run(ctx);
        if (n > 0) ctx.Log.Success($"Sanitized {n} pack file(s) for Nexo's pack reader");
    }

    /// <summary>Returns the number of files rewritten.</summary>
    internal static int Run(FixupContext ctx)
    {
        var packDir = ctx.PackDir;
        if (!Directory.Exists(packDir)) return 0;
        var fixes = PackJsonFixes.All.Where(f => !ctx.IsDisabled(f.Id)).ToList();
        if (fixes.Count == 0) return 0;
        // an external pack (pack/external_packs/X) is merged with all others by Nexo: index the whole pack folder
        var parent = Path.GetDirectoryName(Path.GetFullPath(packDir).TrimEnd('\\', '/'));
        var indexRoot = parent != null && Path.GetFileName(parent).Equals("external_packs", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(parent)! : packDir;
        var jctx = new PackJsonFixContext(ctx, new PackSanitizer.TextureIndex(indexRoot));
        int fixedCount = 0;
        foreach (var f in FileUtil.WalkFiles(packDir))
        {
            ctx.Ct.ThrowIfCancellationRequested();
            var p = f.Replace('\\', '/');
            if (!p.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            bool isModel = p.Contains("/models/"), isFont = p.Contains("/font/"), isSounds = p.EndsWith("/sounds.json", StringComparison.OrdinalIgnoreCase), isAtlas = p.Contains("/atlases/");
            if (!isModel && !isFont && !isSounds && !isAtlas) continue;
            var file = new PackJsonFile(f, FileUtil.Rel(packDir, f), PackSanitizer.OwnerNs(p), isModel ? PackJsonKind.Model : isFont ? PackJsonKind.Font : isAtlas ? PackJsonKind.Atlas : PackJsonKind.Sounds);
            try
            {
                var text = FileUtil.ReadText(f);
                bool changed = false;
                JsonNode? node;
                try { node = PackJson.Parse(text, PackSanitizer.ReadOpts); }
                catch (JsonException) when (!ctx.IsDisabled(TrailingTextId))
                {
                    node = PackJson.ParseFirstValue(text);   // throws again when the JSON itself is broken
                    if (node is not JsonObject) throw;
                    changed = true;
                    ctx.Fixed(TrailingTextId, f, LogLevel.Warn, $"Removed leftover text after the end of the JSON in {file.Rel}");
                }
                if (node is not JsonObject o) continue;
                foreach (var fix in fixes)
                    if (fix.Kind == file.Kind && fix.Apply(o, file, jctx)) changed = true;
                if (changed) { FileUtil.WriteText(f, o.ToJsonString(PackSanitizer.Compact)); fixedCount++; }
            }
            catch (Exception e)
            {
                ctx.Log.Warn($"Could not check {file.Kind.ToString().ToLowerInvariant()} {file.Rel}: {e.Message}");
            }
        }
        return fixedCount;
    }
}

/// <summary>Invalid "parent" (Blockbench leftover such as "Pixelmonpack") is removed; an upper-case one is lower-cased.</summary>
public sealed class InvalidParentFix : IPackJsonFix
{
    public string Id => "model.invalid-parent";
    public PackJsonKind Kind => PackJsonKind.Model;
    public string Description => "Remove an invalid model \"parent\" (or lower-case it when that makes it valid)";

    public bool Apply(JsonObject o, PackJsonFile file, PackJsonFixContext ctx)
    {
        if (o["parent"] is not JsonValue pv || !pv.TryGetValue<string>(out var parent)) return false;
        if (PackSanitizer.KeyRx.IsMatch(parent))
        {
            // a valid name for a model that exists nowhere ("pixelmonpack"): harmless to drop when the model has its own elements
            var full = parent.Contains(':') ? parent : "minecraft:" + parent;
            if (!o.ContainsKey("elements") || ctx.Index.Models.Contains(full)
                || full.StartsWith("minecraft:item/") || full.StartsWith("minecraft:block/") || full.StartsWith("minecraft:builtin/")) return false;
            o.Remove("parent");
            ctx.Fixup.Fixed(Id, file.FullPath, LogLevel.Warn, $"Removed parent '{parent}' (no such model) from model {file.Rel}");
            return true;
        }
        var lower = parent.ToLowerInvariant();
        if (o.ContainsKey("elements") || !PackSanitizer.KeyRx.IsMatch(lower))
        {
            o.Remove("parent");
            ctx.Fixup.Fixed(Id, file.FullPath, LogLevel.Warn, $"Removed invalid parent '{parent}' from model {file.Rel}");
        }
        else
        {
            o["parent"] = lower;
            ctx.Fixup.Fixed(Id, file.FullPath, LogLevel.Warn, $"Lower-cased parent '{parent}' in model {file.Rel}");
        }
        return true;
    }
}

/// <summary>Elements without faces crash Nexo's reader (ModelEngine bones / locators export "elements":[{}]).</summary>
public sealed class EmptyElementsFix : IPackJsonFix
{
    public string Id => "model.empty-elements";
    public PackJsonKind Kind => PackJsonKind.Model;
    public string Description => "Remove empty or face-less model elements (\"elements\":[{}]) that make Nexo's reader throw";

    public bool Apply(JsonObject o, PackJsonFile file, PackJsonFixContext ctx)
    {
        if (o["elements"] is not JsonArray els) return false;
        int before = els.Count;
        for (int i = els.Count - 1; i >= 0; i--)
            if (els[i] is not JsonObject e || e["faces"] is not JsonObject || e["from"] is not JsonArray || e["to"] is not JsonArray)
                els.RemoveAt(i);
        if (els.Count == before) return false;
        if (els.Count == 0) o.Remove("elements");
        ctx.Fixup.Fixed(Id, file.FullPath, LogLevel.Warn, $"Removed {before - els.Count} empty element(s) from model {file.Rel}");
        return true;
    }
}

/// <summary>
/// Texture references of a model that do not exist: upper-case keys are lower-cased; a namespace-less "purplestar/x"
/// inside assets/blood_dagger/ that only exists as blood_dagger:purplestar/x is re-pointed there, and a name that
/// only differs by a suffix ("quyentruong" vs. the only file "quyentruongtexture.png") is re-pointed to that file.
/// </summary>
public sealed class MissingModelTexturesFix : IPackJsonFix
{
    public string Id => "model.missing-textures";
    public PackJsonKind Kind => PackJsonKind.Model;
    public string Description => "Re-point model textures that do not exist to the one file they clearly mean (missing namespace, suffix, upper case)";

    public bool Apply(JsonObject o, PackJsonFile file, PackJsonFixContext ctx)
    {
        if (o["textures"] is not JsonObject tex) return false;
        bool changed = false;
        foreach (var key in tex.Select(kv => kv.Key).ToList())
        {
            if (tex[key] is not JsonValue tv || !tv.TryGetValue<string>(out var v)) continue;
            if (v.StartsWith('#')) continue;
            if (!PackSanitizer.KeyRx.IsMatch(v))
            {
                var lower = v.ToLowerInvariant();
                if (PackSanitizer.KeyRx.IsMatch(lower))
                {
                    ctx.Fixup.Fixed(Id, file.FullPath, LogLevel.Warn, $"Lower-cased texture '{v}' in model {file.Rel}");
                    tex[key] = v = lower;
                    changed = true;
                }
                else { ctx.Fixup.Log.Warn($"Model {file.Rel} has an invalid texture reference '{v}' (left unchanged)"); continue; }
            }
            var fix = ctx.ResolveTexture(v, file.OwnerNs);
            // "particle": "x" next to "0": "folder/x": the one texture of this model with that file name
            if (fix == null && !v.Contains('/') && !ctx.TextureExists(v))
            {
                var same = tex.Select(kv => kv.Value is JsonValue ov && ov.TryGetValue<string>(out var s) ? s : null)
                              .Where(s => s != null && s.EndsWith("/" + v.Split(':')[^1]) && ctx.TextureExists(s)).Distinct().ToList();
                if (same.Count == 1) fix = same[0];
            }
            if (fix != null)
            {
                tex[key] = fix;
                ctx.Fixup.Fixed(Id, file.FullPath, LogLevel.Warn, $"Texture '{v}' does not exist, model {file.Rel} now uses '{fix}'");
                changed = true;
            }
        }
        return changed;
    }
}

/// <summary>
/// custom_model_data overrides of legacy item models. A bare model name that only exists in one other namespace
/// ("shaman_model/x" for shaman:shaman_model/x) gets that namespace; an override to a model that exists nowhere is
/// removed (the client shows purple/black for it). Overrides of a vanilla item model put outside the minecraft
/// namespace (assets/shaman/models/item/coal.json) never apply and only make Nexo build a broken shaman:coal
/// item: they are removed.
/// </summary>
public sealed class OverrideRefsFix : IPackJsonFix
{
    public string Id => "model.override-refs";
    public PackJsonKind Kind => PackJsonKind.Model;
    public string Description => "Fix or remove custom_model_data overrides that point to missing models or sit outside the minecraft namespace";

    // may have a second predicate: a shield's {"blocking":1,"custom_model_data":1}
    private static bool IsCmd(JsonNode? n) => n is JsonObject e && e["predicate"] is JsonObject p && p.ContainsKey("custom_model_data");

    /// <summary>The model an override shows: itself, or the only one of that name in another namespace; null when there is none.</summary>
    private static string? Target(string m, HashSet<string> models)
    {
        var full = m.Contains(':') ? m : "minecraft:" + m;
        // vanilla models (item/bow_pulling_0) are not in the pack but exist in the game
        if (models.Contains(full) || full.StartsWith("minecraft:item/") || full.StartsWith("minecraft:block/") || full.StartsWith("minecraft:builtin/")) return m;
        var owners = m.Contains(':') ? new List<string>() : models.Where(k => k.EndsWith(":" + m, StringComparison.Ordinal)).ToList();
        return owners.Count == 1 ? owners[0] : null;
    }

    /// <summary>False when this fix leaves no custom_model_data override in the model.</summary>
    internal static bool KeepsOverrides(string json, HashSet<string> models)
    {
        try
        {
            return PackJson.Parse(json) is not JsonObject o || o["overrides"] is JsonArray ov
                && ov.Any(e => IsCmd(e) && (e!["model"] is not JsonValue v || !v.TryGetValue<string>(out var m) || Target(m, models) != null));
        }
        catch (System.Text.Json.JsonException) { return true; }
    }

    public bool Apply(JsonObject o, PackJsonFile file, PackJsonFixContext ctx)
    {
        if (o["overrides"] is not JsonArray ov || ov.Count == 0) return false;
        if (file.OwnerNs != "minecraft" && file.Rel.Replace('\\', '/').Contains("/models/item/") && ov.All(IsCmd))
        {
            o.Remove("overrides");
            ctx.Fixup.Fixed(Id, file.FullPath, LogLevel.Warn, $"Removed {ov.Count} custom_model_data override(s) of {file.Rel}: overrides only work on minecraft item models");
            return true;
        }
        var models = ctx.Index.Models;
        bool changed = false;
        for (int i = ov.Count - 1; i >= 0; i--)
        {
            if (!IsCmd(ov[i]) || ov[i]!["model"] is not JsonValue mv || !mv.TryGetValue<string>(out var m)) continue;
            var target = Target(m, models);
            if (target == m) continue;
            if (target != null)
            {
                ov[i]!["model"] = target;
                ctx.Fixup.Fixed(Id, file.FullPath, LogLevel.Warn, $"Override model '{m}' of {file.Rel} does not exist, now uses '{target}'");
            }
            else
            {
                ov.RemoveAt(i);
                ctx.Fixup.Fixed(Id, file.FullPath, LogLevel.Warn, $"Removed override of {file.Rel} to model '{m}', which does not exist in any pack");
            }
            changed = true;
        }
        // Nexo rewrites the vanilla item's definition for any override left, also vanilla's own (a shield's "blocking"), which
        // turns the shield around on 26.x clients.
        // shortcut: clients before 1.21.4 lose that vanilla pose; delete the file instead if such servers matter
        if (changed && !ov.Any(IsCmd)) o.Remove("overrides");
        return changed;
    }
}

/// <summary>
/// custom_model_data overrides that a converted ItemsAdder pack ships in a vanilla item model
/// (external_packs/ItemsAdder/assets/minecraft/models/item/potion.json of HMCCosmetics' CosmeticsDefault) make Nexo
/// 1.19.1 rewrite that vanilla item's definition with a broken fallback (plain potions purple/black). The converted
/// items render through their own models, so the overrides are removed. Nexo folders and third-party external
/// packs are left as they are.
/// </summary>
public sealed class VanillaOverridesFix : IPackJsonFix
{
    public string Id => "model.vanilla-overrides";
    public PackJsonKind Kind => PackJsonKind.Model;
    public string Description => "Remove custom_model_data overrides from vanilla item models of converted ItemsAdder packs (Nexo would rewrite the vanilla item)";

    public bool Apply(JsonObject o, PackJsonFile file, PackJsonFixContext ctx)
    {
        if (o["overrides"] is not JsonArray ov || file.OwnerNs != "minecraft") return false;
        var rel = file.Rel.Replace('\\', '/');
        if (!rel.StartsWith("external_packs/ItemsAdder/", StringComparison.OrdinalIgnoreCase) || !rel.Contains("/models/item/")) return false;
        o.Remove("overrides");
        ctx.Fixup.Fixed(Id, file.FullPath, LogLevel.Warn,
            $"Removed {ov.Count} override(s) of vanilla model {rel}: Nexo would rewrite the vanilla item; a plugin that shows these custom_model_data numbers (cosmetics) loses them");
        return true;
    }
}

/// <summary>Font bitmap providers whose "file" does not exist get the same re-pointing as model textures.</summary>
public sealed class MissingFontTexturesFix : IPackJsonFix
{
    public string Id => "font.missing-textures";
    public PackJsonKind Kind => PackJsonKind.Font;
    public string Description => "Re-point font bitmap files that do not exist to the one file they clearly mean";

    public bool Apply(JsonObject o, PackJsonFile file, PackJsonFixContext ctx)
    {
        if (o["providers"] is not JsonArray providers) return false;
        bool changed = false;
        foreach (var pr in providers.OfType<JsonObject>())
        {
            if (pr["file"] is not JsonValue fv || !fv.TryGetValue<string>(out var f) || !f.EndsWith(".png")) continue;
            var reference = f[..^4];
            // font "file" without namespace means minecraft too
            var fix = ctx.ResolveTexture(reference, file.OwnerNs);
            if (fix == null) continue;
            pr["file"] = fix + ".png";
            ctx.Fixup.Fixed(Id, file.FullPath, LogLevel.Warn, $"Font texture '{f}' does not exist, font {file.Rel} now uses '{fix}.png'");
            changed = true;
        }
        return changed;
    }
}

/// <summary>
/// Glyphs drawn from vanilla textures the pack does not ship (an emoji pack using minecraft:item/apple) move to
/// a font of their own per texture, nexo:vanilla_glyphs/<texture path>. The client rejects a whole font when one
/// bitmap is missing, and newer clients drop vanilla textures (item/filled_map_markings, item/spawn_egg in 26.x):
/// in nexo:default that would break every Nexo glyph (menu backgrounds), in one shared font every emoji.
/// An item/block texture the server's own Minecraft version does not have can never be drawn: that glyph is left out.
/// Other paths (gui/...) are often custom and may come from another pack on the server: those glyphs stay.
/// </summary>
public sealed class VanillaGlyphFontFixup : IFixup
{
    public const string FontPrefix = "nexo:vanilla_glyphs/";
    public string Id => "font.vanilla-glyphs";
    public FixupGroup Group => FixupGroup.Pack;
    public string Description => "Give glyphs that use vanilla textures (not in the pack) a font per texture (" + FontPrefix + "<path>) so a client missing one breaks only that glyph; leave out glyphs whose item/block texture that Minecraft version does not have";

    public void Apply(FixupContext ctx)
    {
        var glyphs = Path.Combine(ctx.Root, "glyphs");
        if (!Directory.Exists(glyphs)) return;
        var shipped = Directory.Exists(ctx.PackDir) ? new PackSanitizer.TextureIndex(ctx.PackDir).Keys : new HashSet<string>();
        using var jar = ctx.Options.VanillaJar is { } vj && File.Exists(vj) ? System.IO.Compression.ZipFile.OpenRead(vj) : null;
        // no jar chosen: only the textures every version since 1.21.5 lacks (spawn eggs got one texture each)
        bool Gone(string path) => jar != null
            ? (path.StartsWith("item/", StringComparison.Ordinal) || path.StartsWith("block/", StringComparison.Ordinal)) && jar.GetEntry($"assets/minecraft/textures/{path}.png") == null
            : path is "item/spawn_egg" or "item/spawn_egg_overlay";
        int moved = 0;
        foreach (var f in Directory.EnumerateFiles(glyphs, "*.yml", SearchOption.AllDirectories))
        {
            ctx.Ct.ThrowIfCancellationRequested();
            YMap y;
            try { y = YamlIO.Load(f); } catch { continue; }
            bool changed = false;
            foreach (var (id, g) in Nodes.ChildMaps(y).ToList())
            {
                var tex = Nodes.GetString(g, null, "texture");
                if (tex == null || Nodes.Has(g, "font")) continue;
                if (tex.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) tex = tex[..^4];
                var key = tex.Contains(':') ? tex : "minecraft:" + tex;   // Nexo: glyph texture without namespace = minecraft
                if (!key.StartsWith("minecraft:", StringComparison.Ordinal) || shipped.Contains(key)) continue;
                var path = key["minecraft:".Length..];
                changed = true;
                if (Gone(path))
                {
                    y.Remove(id);
                    ctx.Fixed(Id, f, LogLevel.Warn, $"Left out glyph {id} ({FileUtil.Rel(ctx.Root, f)}): neither Minecraft nor the pack has its texture {key}");
                    continue;
                }
                var font = FontPrefix + path;
                g["font"] = font;
                moved++;
                lock (ctx.Records) ctx.Records.Add(new FixRecord(Id, FileUtil.Rel(ctx.Root, f), $"{id}: vanilla texture {key}, font {font}"));
            }
            if (!changed) continue;
            if (y.Count > 0) YamlIO.Save(y, f); else File.Delete(f);
        }
        if (moved > 0) ctx.Log.Warn($"Gave {moved} glyph(s) using vanilla textures a font per texture ({FontPrefix}...): a client without one of those textures would otherwise reject nexo:default (Nexo menus)");
    }
}

/// <summary>
/// Nexo's own glyphs come first: a converted glyph whose char is one Nexo's glyphs use (glyphs/nexo_defaults,
/// or the chars Nexo assigns them itself: exit_icon U+A40F, then U+A410.. in file order) gets a free private-use
/// char instead, with a warning so the user can update texts that type the old char. The new char is scattered (easy to
/// search for) but follows from the glyph's id: converting again must not break the texts already updated.
/// </summary>
public sealed class NexoGlyphCharsFixup : IFixup
{
    public string Id => "font.glyph-nexo-chars";
    public FixupGroup Group => FixupGroup.Pack;
    public string Description => "Give converted glyphs that use a char of Nexo's own glyphs (menu backgrounds, exit icon) a free char";

    // Glyph.REQUIRED_CHAR and what Glyph.calculateGlyphUnicodes hands menu_items, menu_items_search, brewing_stand_recipe_builder
    private static readonly int[] NexoAutoChars = { 0xA40F, 0xA410, 0xA411, 0xA412 };

    public void Apply(FixupContext ctx)
    {
        var glyphs = Path.Combine(ctx.Root, "glyphs");
        if (!Directory.Exists(glyphs)) return;
        static bool IsNexo(string f) => f.Replace('\\', '/').Contains("/glyphs/nexo_defaults/", StringComparison.OrdinalIgnoreCase);
        var dirs = new[] { glyphs, ctx.OutputNexo == null ? null : Path.Combine(ctx.OutputNexo, "glyphs") }
            .Where(d => d != null && Directory.Exists(d)).Distinct(StringComparer.OrdinalIgnoreCase);
        var all = dirs.SelectMany(d => Directory.EnumerateFiles(d!, "*.yml", SearchOption.AllDirectories)).ToList();

        var nexo = NexoAutoChars.Select(c => ((char)c).ToString()).ToHashSet();
        var used = nexo.ToDictionary(c => c, _ => "");   // char -> glyph id
        foreach (var f in all)
        {
            YMap y;
            try { y = YamlIO.Load(f); } catch { continue; }
            foreach (var (id, g) in Nodes.ChildMaps(y))
                if (Nodes.GetString(g, null, "char") is { Length: > 0 } c) { used.TryAdd(c, id); if (IsNexo(f)) nexo.Add(c); }
        }
        const int First = 0xE000, Count = 0xF900 - First;
        foreach (var f in all.Where(f => !IsNexo(f) && f.StartsWith(glyphs + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
        {
            ctx.Ct.ThrowIfCancellationRequested();
            YMap y;
            try { y = YamlIO.Load(f); } catch { continue; }
            bool changed = false;
            foreach (var (id, g) in Nodes.ChildMaps(y))
            {
                // shortcut: only "char" is checked, not rows/unicodes grids (IA converts to single chars)
                if (Nodes.GetString(g, null, "char") is not { Length: > 0 } c || !nexo.Contains(c)) continue;
                int start = (int)(BitConverter.ToUInt32(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(id))) % Count);
                // a char this same glyph got in an earlier run counts as free
                int next = Enumerable.Range(0, Count).Select(i => First + (start + i) % Count)
                    .FirstOrDefault(n => !used.TryGetValue(((char)n).ToString(), out var owner) || owner == id);
                if (next == 0) { ctx.Log.Warn($"Glyph {id} uses a char of a Nexo glyph and no free private-use char is left"); continue; }
                used[((char)next).ToString()] = id;
                g["char"] = ((char)next).ToString();
                changed = true;
                ctx.Fixed(Id, f, LogLevel.Warn, $"Glyph {id} ({FileUtil.Rel(ctx.Root, f)}): U+{(int)c[0]:X4} -> U+{next:X4} {(char)next}");
            }
            if (changed) YamlIO.Save(y, f);
        }
    }
}

/// <summary>
/// Deletes models that nothing uses (no item config, parent, override or item definition refers to them) and
/// that point to textures missing from every pack: they can never be shown and only make Nexo log
/// "is trying to use texture ... but it does not exist" (Blockbench leftovers such as a full-armor preview).
/// Configs of the staged folder and of the output folder count as references.
/// </summary>
public sealed class UnusedBrokenModelsFixup : IFixup
{
    public string Id => "model.unused-broken";
    public FixupGroup Group => FixupGroup.Pack;
    public string Description => "Delete models nothing uses whose textures exist in no pack (Nexo only logs errors for them)";

    public void Apply(FixupContext ctx)
    {
        var dirs = ctx.OutputNexo != null ? new[] { ctx.Root, ctx.OutputNexo } : new[] { ctx.Root };
        Prune(ctx, Path.Combine(ctx.Root, "pack"), dirs);
    }

    internal int Prune(FixupContext ctx, string packDir, string[] nexoDirs)
    {
        if (!Directory.Exists(packDir)) return 0;
        var index = new PackSanitizer.TextureIndex(packDir);
        var tokens = new HashSet<string>(StringComparer.Ordinal);

        void AddToken(string s)
        {
            s = s.Trim();
            if (s.Length == 0 || s.Length > 300) return;
            tokens.Add(s.ToLowerInvariant());
        }
        void FromJson(JsonNode? n)
        {
            switch (n)
            {
                case JsonObject o: foreach (var kv in o) FromJson(kv.Value); break;
                case JsonArray a: foreach (var x in a) FromJson(x); break;
                case JsonValue v when v.TryGetValue<string>(out var s): AddToken(s); break;
            }
        }
        void FromYaml(object? n)
        {
            switch (n)
            {
                case YMap m: foreach (var kv in m) FromYaml(kv.Value); break;
                case System.Collections.IEnumerable e when n is not string: foreach (var x in e) FromYaml(x); break;
                case string s: AddToken(s); break;
            }
        }

        // configs of every given Nexo folder (items, glyphs, furniture ...)
        foreach (var dir in nexoDirs.Where(Directory.Exists))
            foreach (var f in Directory.EnumerateFiles(dir, "*.y*ml", SearchOption.AllDirectories))
            {
                if (f.Replace('\\', '/').Contains("/pack/")) continue;
                try { FromYaml(YamlIO.Load(f)); } catch { }
            }
        // every JSON in the pack (parents, overrides, item definitions, atlases ...)
        var models = new List<(string file, string key, JsonObject json)>();
        foreach (var f in Directory.EnumerateFiles(packDir, "*.json", SearchOption.AllDirectories))
        {
            JsonNode? node;
            try { node = PackJson.Parse(FileUtil.ReadText(f), PackSanitizer.ReadOpts); } catch { continue; }
            var p = f.Replace('\\', '/');
            int mi = p.IndexOf("/models/", StringComparison.Ordinal);
            if (mi > 0 && node is JsonObject mo)
            {
                var ns = PackSanitizer.OwnerNs(p);
                var path = p[(mi + 8)..^5];
                if (!(ns == "minecraft" && (path.StartsWith("item/") || path.StartsWith("block/") || path.StartsWith("builtin/"))))
                    models.Add((f, ns + ":" + path, mo));
                // a model's own textures are not references to other models; only its parent is
                if (mo["parent"] is JsonValue pv && pv.TryGetValue<string>(out var parent)) AddToken(parent);
                if (mo["overrides"] is JsonArray ov) FromJson(ov);
                continue;
            }
            FromJson(node);
        }

        int removed = 0;
        foreach (var (file, key, json) in models)
        {
            int c = key.IndexOf(':');
            string ns = key[..c], path = key[(c + 1)..];
            bool used = tokens.Contains(key) || (ns == "minecraft" && tokens.Contains(path));
            if (used || json["textures"] is not JsonObject tex) continue;
            var missing = tex.Select(kv => kv.Value is JsonValue v && v.TryGetValue<string>(out var s) ? s : null)
                .Where(s => s != null && !s.StartsWith('#') && PackSanitizer.KeyRx.IsMatch(s))
                .Select(s => s!.Contains(':') ? s! : "minecraft:" + s)
                .Where(k => !index.Keys.Contains(k) && !PackSanitizer.IsVanillaTexture(k) && !k.StartsWith(PackSanitizer.ModelEngineNs, StringComparison.Ordinal))
                .Distinct().ToList();
            if (missing.Count == 0) continue;
            try
            {
                File.Delete(file);
                removed++;
                ctx.Fixed(Id, file, LogLevel.Warn, $"Removed unused model {key}: its texture(s) {string.Join(", ", missing)} do not exist in any pack");
            }
            catch (Exception e) { ctx.Log.Warn($"Could not remove unused model {key}: {e.Message}"); }
        }
        return removed;
    }
}

/// <summary>Sound names with the namespace written twice ("shaman:shaman:x") make Nexo drop the whole sounds.json.</summary>
public sealed class SoundNamespaceFix : IPackJsonFix
{
    public string Id => "sounds.double-namespace";
    public PackJsonKind Kind => PackJsonKind.Sounds;
    public string Description => "Sound names with a repeated namespace (\"ns:ns:path\") keep one namespace";

    public bool Apply(JsonObject o, PackJsonFile file, PackJsonFixContext ctx)
    {
        int n = 0;
        foreach (var (_, ev) in o)
        {
            if (ev is not JsonObject e || e["sounds"] is not JsonArray sounds) continue;
            for (int i = 0; i < sounds.Count; i++)
            {
                if (sounds[i] is JsonObject so) { if (Fix(so["name"]) is string s) { so["name"] = s; n++; } }
                else if (Fix(sounds[i]) is string s) { sounds[i] = s; n++; }
            }
        }
        if (n > 0) ctx.Fixup.Fixed(Id, file.FullPath, LogLevel.Warn, $"{n} sound name(s) in {file.Rel} had the namespace twice");
        return n > 0;

        static string? Fix(JsonNode? v)
        {
            if (v is not JsonValue jv || !jv.TryGetValue<string>(out var s)) return null;
            var parts = s.Split(':');
            return parts.Length > 2 ? parts[^2] + ":" + parts[^1] : null;
        }
    }
}

/// <summary>
/// Atlas "single" sources pointing to a custom texture no pack has (e.g. a cosmetics pack shipped without its
/// textures) are dropped: Nexo logs each one and the client would stitch a missing texture.
/// minecraft: sources are left alone (the game's own assets are not indexed).
/// </summary>
public sealed class AtlasMissingSourcesFix : IPackJsonFix
{
    public string Id => "atlas.missing-sources";
    public PackJsonKind Kind => PackJsonKind.Atlas;
    public string Description => "Remove atlas sources whose custom texture does not exist in any pack";

    public bool Apply(JsonObject o, PackJsonFile file, PackJsonFixContext ctx)
    {
        if (o["sources"] is not JsonArray sources) return false;
        var dead = sources.OfType<JsonObject>().Where(s =>
            s["type"]?.GetValueKind() == System.Text.Json.JsonValueKind.String && (string?)s["type"] is "single" or "minecraft:single"
            && s["resource"] is JsonValue rv && rv.TryGetValue<string>(out var r) && r.Contains(':') && !r.StartsWith("minecraft:")
            && !ctx.TextureExists(r)).ToList();
        foreach (var s in dead) sources.Remove(s);
        if (dead.Count > 0)
            ctx.Fixup.Fixed(Id, file.FullPath, LogLevel.Warn, $"Removed {dead.Count} source(s) from atlas {file.Rel}: their textures do not exist in any pack");
        return dead.Count > 0;
    }
}
