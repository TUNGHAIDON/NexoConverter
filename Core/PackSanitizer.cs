using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NexoConverter.Core;

/// <summary>
/// Repairs pack files that Nexo's pack reader (creative / adventure Key) rejects or cannot resolve. Only changed
/// files are rewritten. Not part of Nexo's converter.
/// <list type="bullet">
/// <item>invalid "parent" (Blockbench leftover such as "Pixelmonpack") / upper-case keys;</item>
/// <item>empty or face-less "elements" entries (ModelEngine bone/locator models: <c>"elements":[{}]</c>) that make
///   the reader throw a NullPointerException;</item>
/// <item>texture references that do not exist: a namespace-less "purplestar/x" inside assets/blood_dagger/ that only
///   exists as blood_dagger:purplestar/x is re-pointed there, and a name that only differs by a suffix
///   ("quyentruong" vs. the only file "quyentruongtexture.png") is re-pointed to that file. Fonts get the same fix.</item>
/// </list>
/// </summary>
public static class PackSanitizer
{
    public static readonly Regex KeyRx = new(@"^([a-z0-9_.\-]+:)?[a-z0-9_./\-]+$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions Compact = new() { WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonDocumentOptions ReadOpts = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>All textures in the pack ("ns:path" without .png), over pack/assets and every external pack.</summary>
    private sealed class TextureIndex
    {
        public readonly HashSet<string> Keys = new(StringComparer.Ordinal);
        public readonly Dictionary<string, List<string>> ByDir = new(StringComparer.Ordinal);   // "ns:dir" -> names

        public TextureIndex(string packDir)
        {
            foreach (var assets in AssetRoots(packDir))
                foreach (var nsDir in Directory.EnumerateDirectories(assets))
                {
                    var ns = Path.GetFileName(nsDir);
                    var tex = Path.Combine(nsDir, "textures");
                    if (!Directory.Exists(tex)) continue;
                    foreach (var f in Directory.EnumerateFiles(tex, "*.png", SearchOption.AllDirectories))
                    {
                        var rel = Path.GetRelativePath(tex, f).Replace('\\', '/')[..^4];
                        Keys.Add(ns + ":" + rel);
                        int slash = rel.LastIndexOf('/');
                        var dirKey = ns + ":" + (slash < 0 ? "" : rel[..slash]);
                        if (!ByDir.TryGetValue(dirKey, out var l)) ByDir[dirKey] = l = new List<string>();
                        l.Add(slash < 0 ? rel : rel[(slash + 1)..]);
                    }
                }
        }

        public string? Resolve(string reference, string ownerNs) => ResolveTexture(reference, ownerNs, Keys, ByDir);
    }

    /// <summary>
    /// Replacement for a missing texture reference ("ns:path" or "path", no .png), or null when it exists or no
    /// safe replacement is found. <paramref name="keys"/> holds every existing texture as "ns:path".
    /// </summary>
    public static string? ResolveTexture(string reference, string ownerNs, ISet<string> keys,
        IReadOnlyDictionary<string, List<string>>? byDir = null)
    {
        var Keys = keys;
        if (!KeyRx.IsMatch(reference)) return null;
        {
            bool implicitNs = !reference.Contains(':');
            var full = implicitNs ? "minecraft:" + reference : reference;
            if (Keys.Contains(full)) return null;
            int c = full.IndexOf(':');
            string ns = full[..c], path = full[(c + 1)..];
            // 1. namespace-less reference inside a custom namespace
            //    (or an explicit minecraft: one, e.g. fonts written as "minecraft:purplestar/x.png" inside assets/blood_dagger)
            if (ns == "minecraft" && ownerNs != "minecraft" && Keys.Contains(ownerNs + ":" + path)) return ownerNs + ":" + path;
            // 2. the only file in that folder whose name starts with the missing name
            int slash = path.LastIndexOf('/');
            string dir = slash < 0 ? "" : path[..slash], name = slash < 0 ? path : path[(slash + 1)..];
            if (name.Length >= 3)
            {
                IEnumerable<string> names;
                if (byDir != null) names = byDir.TryGetValue(ns + ":" + dir, out var l) ? l : Enumerable.Empty<string>();
                else
                {
                    var prefix = ns + ":" + (dir.Length > 0 ? dir + "/" : "");
                    names = Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal) && k.IndexOf('/', prefix.Length) < 0)
                                .Select(k => k[prefix.Length..]);
                }
                var cands = names.Where(n => n.StartsWith(name, StringComparison.Ordinal) && n != name).ToList();
                if (cands.Count == 1) return ns + ":" + (dir.Length > 0 ? dir + "/" : "") + cands[0];
            }
            return null;
        }
    }

    // vanilla texture folders: a minecraft:<folder>/... reference is assumed to exist in the game's own assets
    private static readonly string[] VanillaTextureDirs =
    { "block/", "item/", "entity/", "misc/", "gui/", "environment/", "painting/", "particle/", "mob_effect/",
      "models/", "trims/", "colormap/", "effect/", "font/", "map/", "trim_material/" };

    private static bool IsVanillaTexture(string fullKey) =>
        fullKey.StartsWith("minecraft:", StringComparison.Ordinal)
        && VanillaTextureDirs.Any(d => fullKey.AsSpan(10).StartsWith(d, StringComparison.Ordinal));

    /// <summary>
    /// Deletes models that nothing uses (no item config, parent, override or item definition refers to them) and
    /// that point to textures missing from every pack: they can never be shown and only make Nexo log
    /// "is trying to use texture ... but it does not exist" (Blockbench leftovers such as a full-armor preview).
    /// <paramref name="nexoDirs"/>: the Nexo folder(s) whose configs may reference the models; the first one's
    /// pack/ is cleaned.
    /// </summary>
    public static int PruneOrphanBrokenModels(ILog log, params string[] nexoDirs)
    {
        var packDir = Path.Combine(nexoDirs[0], "pack");
        if (!Directory.Exists(packDir)) return 0;
        var index = new TextureIndex(packDir);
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
            try { node = JsonNode.Parse(FileUtil.ReadText(f), documentOptions: ReadOpts); } catch { continue; }
            var p = f.Replace('\\', '/');
            int mi = p.IndexOf("/models/", StringComparison.Ordinal);
            if (mi > 0 && node is JsonObject mo)
            {
                var ns = OwnerNs(p);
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
                .Where(s => s != null && !s.StartsWith('#') && KeyRx.IsMatch(s))
                .Select(s => s!.Contains(':') ? s! : "minecraft:" + s)
                .Where(k => !index.Keys.Contains(k) && !IsVanillaTexture(k))
                .Distinct().ToList();
            if (missing.Count == 0) continue;
            try
            {
                File.Delete(file);
                removed++;
                log.Warn($"Removed unused model {key}: its texture(s) {string.Join(", ", missing)} do not exist in any pack");
            }
            catch (Exception e) { log.Warn($"Could not remove unused model {key}: {e.Message}"); }
        }
        return removed;
    }

    private static IEnumerable<string> AssetRoots(string packDir)
    {
        var direct = Path.Combine(packDir, "assets");
        if (Directory.Exists(direct)) yield return direct;
        var ext = Path.Combine(packDir, "external_packs");
        if (Directory.Exists(ext))
            foreach (var p in Directory.EnumerateDirectories(ext))
            {
                var a = Path.Combine(p, "assets");
                if (Directory.Exists(a)) yield return a;
            }
    }

    /// <summary>Namespace of a file below .../assets/&lt;ns&gt;/..., or "minecraft".</summary>
    private static string OwnerNs(string path)
    {
        var parts = path.Replace('\\', '/').Split('/');
        for (int i = parts.Length - 2; i >= 0; i--)
            if (parts[i] == "assets" && i + 1 < parts.Length) return parts[i + 1];
        return "minecraft";
    }

    public static int Sanitize(string packDir, ILog log)
    {
        if (!Directory.Exists(packDir)) return 0;
        int fixedCount = 0;
        // an external pack (pack/external_packs/X) is merged with all others by Nexo: index the whole pack folder
        var parent = Path.GetDirectoryName(Path.GetFullPath(packDir).TrimEnd('\\', '/'));
        var indexRoot = parent != null && Path.GetFileName(parent).Equals("external_packs", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(parent)! : packDir;
        var index = new TextureIndex(indexRoot);
        fixedCount += FixOverlays(packDir, log);
        foreach (var f in FileUtil.WalkFiles(packDir))
        {
            var p = f.Replace('\\', '/');
            if (!p.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            bool isModel = p.Contains("/models/"), isFont = p.Contains("/font/");
            if (!isModel && !isFont) continue;
            var rel = FileUtil.Rel(packDir, f);
            try
            {
                if (JsonNode.Parse(FileUtil.ReadText(f), documentOptions: ReadOpts) is not JsonObject o) continue;
                bool changed = isModel ? FixModel(o, rel, OwnerNs(p), index, log) : FixFont(o, rel, OwnerNs(p), index, log);
                if (changed) { FileUtil.WriteText(f, o.ToJsonString(Compact)); fixedCount++; }
            }
            catch (Exception e)
            {
                log.Warn($"Could not check {(isModel ? "model" : "font")} {rel}: {e.Message}");
            }
        }
        if (fixedCount > 0) log.Success($"Sanitized {fixedCount} pack file(s) for Nexo's pack reader");
        return fixedCount;
    }

    /// <summary>Overlay directory names accepted by Nexo's pack reader (creative: [a-z0-9-_]+).</summary>
    public static readonly Regex OverlayDirRx = new("^[a-z0-9_\\-]+$", RegexOptions.CultureInvariant);
    private static readonly Regex OverlayBadChar = new("[^a-z0-9_\\-]", RegexOptions.CultureInvariant);

    /// <summary>pack.mcmeta files of a pack folder: its own and those of pack/external_packs/*.</summary>
    public static IEnumerable<string> PackMetas(string packDir)
    {
        var own = Path.Combine(packDir, "pack.mcmeta");
        if (File.Exists(own)) yield return own;
        var ext = Path.Combine(packDir, "external_packs");
        if (Directory.Exists(ext))
            foreach (var p in Directory.EnumerateDirectories(ext).OrderBy(p => p, StringComparer.Ordinal))
            {
                var m = Path.Combine(p, "pack.mcmeta");
                if (File.Exists(m)) yield return m;
            }
    }

    /// <summary>overlays.entries[].directory values of a parsed pack.mcmeta.</summary>
    public static IEnumerable<(JsonObject Entry, string Dir)> OverlayEntries(JsonNode? meta)
    {
        if (meta?["overlays"]?["entries"] is not JsonArray arr) yield break;
        foreach (var e in arr)
            if (e is JsonObject o && o["directory"] is JsonValue v && v.TryGetValue<string>(out var d)) yield return (o, d);
    }

    /// <summary>
    /// A pack.mcmeta overlay whose "directory" is not [a-z0-9-_]+ makes Nexo reject the whole pack.mcmeta
    /// ("Invalid directory name"). Renames such overlays (lower case, other characters -> '_', unique) on disk
    /// and in pack.mcmeta. Returns the number of pack.mcmeta files changed.
    /// </summary>
    private static int FixOverlays(string packDir, ILog log)
    {
        int changedFiles = 0;
        foreach (var meta in PackMetas(packDir))
        {
            var root = Path.GetDirectoryName(meta)!;
            var rel = FileUtil.Rel(packDir, meta);
            try
            {
                var node = JsonNode.Parse(FileUtil.ReadText(meta), documentOptions: ReadOpts);
                var entries = OverlayEntries(node).ToList();
                if (entries.All(e => OverlayDirRx.IsMatch(e.Dir))) continue;
                var used = new HashSet<string>(entries.Where(e => OverlayDirRx.IsMatch(e.Dir)).Select(e => e.Dir), StringComparer.OrdinalIgnoreCase);
                foreach (var d in Directory.EnumerateDirectories(root)) used.Add(Path.GetFileName(d));
                var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (entry, dir) in entries)
                {
                    if (OverlayDirRx.IsMatch(dir)) continue;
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
                        log.Warn($"Renamed resource-pack overlay \"{dir}\" to \"{nd}\" in {rel} (Nexo only accepts [a-z0-9-_] overlay folders)");
                    }
                    entry["directory"] = nd;
                }
                FileUtil.WriteText(meta, node!.ToJsonString(new JsonSerializerOptions(Compact) { WriteIndented = true }));
                changedFiles++;
            }
            catch (Exception e)
            {
                log.Warn($"Could not check overlays of {rel}: {e.Message}");
            }
        }
        return changedFiles;
    }

    private static bool FixModel(JsonObject o, string rel, string ownerNs, TextureIndex index, ILog log)
    {
        bool changed = false;
        if (o["parent"] is JsonValue pv && pv.TryGetValue<string>(out var parent) && !KeyRx.IsMatch(parent))
        {
            var lower = parent.ToLowerInvariant();
            if (o.ContainsKey("elements") || !KeyRx.IsMatch(lower))
            {
                o.Remove("parent");
                log.Warn($"Removed invalid parent '{parent}' from model {rel}");
            }
            else
            {
                o["parent"] = lower;
                log.Warn($"Lower-cased parent '{parent}' in model {rel}");
            }
            changed = true;
        }

        // elements without faces crash the reader (ModelEngine bones / locators export "elements":[{}])
        if (o["elements"] is JsonArray els)
        {
            int before = els.Count;
            for (int i = els.Count - 1; i >= 0; i--)
                if (els[i] is not JsonObject e || e["faces"] is not JsonObject || e["from"] is not JsonArray || e["to"] is not JsonArray)
                    els.RemoveAt(i);
            if (els.Count != before)
            {
                if (els.Count == 0) o.Remove("elements");
                log.Warn($"Removed {before - els.Count} empty element(s) from model {rel}");
                changed = true;
            }
        }

        if (o["textures"] is JsonObject tex)
        {
            foreach (var key in tex.Select(kv => kv.Key).ToList())
            {
                if (tex[key] is not JsonValue tv || !tv.TryGetValue<string>(out var v)) continue;
                if (v.StartsWith('#')) continue;
                if (!KeyRx.IsMatch(v))
                {
                    var lower = v.ToLowerInvariant();
                    if (KeyRx.IsMatch(lower))
                    {
                        log.Warn($"Lower-cased texture '{v}' in model {rel}");
                        tex[key] = v = lower;
                        changed = true;
                    }
                    else { log.Warn($"Model {rel} has an invalid texture reference '{v}' (left unchanged)"); continue; }
                }
                var fix = index.Resolve(v, ownerNs);
                if (fix != null)
                {
                    tex[key] = fix;
                    log.Warn($"Texture '{v}' does not exist, model {rel} now uses '{fix}'");
                    changed = true;
                }
            }
        }
        return changed;
    }

    private static bool FixFont(JsonObject o, string rel, string ownerNs, TextureIndex index, ILog log)
    {
        if (o["providers"] is not JsonArray providers) return false;
        bool changed = false;
        foreach (var pr in providers.OfType<JsonObject>())
        {
            if (pr["file"] is not JsonValue fv || !fv.TryGetValue<string>(out var file) || !file.EndsWith(".png")) continue;
            var reference = file[..^4];
            // font "file" without namespace means minecraft too
            var fix = index.Resolve(reference, ownerNs);
            if (fix == null) continue;
            pr["file"] = fix + ".png";
            log.Warn($"Font texture '{file}' does not exist, font {rel} now uses '{fix}.png'");
            changed = true;
        }
        return changed;
    }
}
