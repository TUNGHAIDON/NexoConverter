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
        new InvalidParentFix(), new EmptyElementsFix(), new MissingModelTexturesFix(), new MissingFontTexturesFix(), new SoundNamespaceFix(), new AtlasMissingSourcesFix(),
    };
}

/// <summary>
/// Runs <see cref="PackJsonFixes"/> over every model and font JSON of the pack; each file is parsed once and
/// rewritten (compact) only if a fix changed it.
/// </summary>
public sealed class PackJsonFixup : IFixup
{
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
                if (PackJson.Parse(FileUtil.ReadText(f), PackSanitizer.ReadOpts) is not JsonObject o) continue;
                bool changed = false;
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
        if (o["parent"] is not JsonValue pv || !pv.TryGetValue<string>(out var parent) || PackSanitizer.KeyRx.IsMatch(parent)) return false;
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
                .Where(k => !index.Keys.Contains(k) && !PackSanitizer.IsVanillaTexture(k))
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
