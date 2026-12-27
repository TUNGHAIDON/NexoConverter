using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NexoConverter.Core;

/// <summary>
/// Shared helpers of the pack fixups (texture index, key rules, overlays) and the entry point of the pack checker's
/// "Auto-fix": <see cref="Sanitize"/> runs the pack.overlay-names fixup and the model/font JSON fixes
/// (<see cref="PackJsonFixes"/>) on one pack folder. The fixes themselves live in Core/Fixups.
/// </summary>
public static class PackSanitizer
{
    /// <summary>The fixups <see cref="Sanitize"/> runs on an existing pack; the others need the source and only run while converting.</summary>
    public static IReadOnlySet<string> AutoFixIds { get; } = PackJsonFixes.All.Select(f => f.Id).Append("pack.overlay-names").ToHashSet(StringComparer.Ordinal);

    public static readonly Regex KeyRx = new(@"^([a-z0-9_.\-]+:)?[a-z0-9_./\-]+$", RegexOptions.Compiled);
    internal static readonly JsonSerializerOptions Compact = new() { WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    internal static readonly JsonDocumentOptions ReadOpts = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>All textures in the pack ("ns:path" without .png), over pack/assets and every external pack.</summary>
    internal sealed class TextureIndex
    {
        public readonly HashSet<string> Keys = new(StringComparer.Ordinal);
        public readonly Dictionary<string, List<string>> ByDir = new(StringComparer.Ordinal);   // "ns:dir" -> names
        /// <summary>All models in the pack ("ns:path" without .json).</summary>
        public readonly HashSet<string> Models = new(StringComparer.Ordinal);

        public TextureIndex(string packDir)
        {
            foreach (var assets in AssetRoots(packDir))
                foreach (var nsDir in Directory.EnumerateDirectories(assets))
                {
                    var ns = Path.GetFileName(nsDir);
                    var models = Path.Combine(nsDir, "models");
                    if (Directory.Exists(models))
                        foreach (var f in Directory.EnumerateFiles(models, "*.json", SearchOption.AllDirectories))
                            Models.Add(ns + ":" + Path.GetRelativePath(models, f).Replace('\\', '/')[..^5]);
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

    /// <summary>The ModelEngine plugin writes these textures on the server, from its own model files: they are never in a pack to convert.</summary>
    internal const string ModelEngineNs = "modelengine:";

    internal static bool IsVanillaTexture(string fullKey) =>
        fullKey.StartsWith("minecraft:", StringComparison.Ordinal)
        && VanillaTextureDirs.Any(d => fullKey.AsSpan(10).StartsWith(d, StringComparison.Ordinal));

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
    internal static string OwnerNs(string path)
    {
        var parts = path.Replace('\\', '/').Split('/');
        for (int i = parts.Length - 2; i >= 0; i--)
            if (parts[i] == "assets" && i + 1 < parts.Length) return parts[i + 1];
        return "minecraft";
    }

    /// <summary>
    /// Repairs one pack folder (overlay names, then model/font JSON). Returns the number of files changed.
    /// Used by the pack checker; a conversion runs the same fixups from its pipeline.
    /// </summary>
    public static int Sanitize(string packDir, ILog log)
    {
        if (!Directory.Exists(packDir)) return 0;
        var ctx = new FixupContext { Root = packDir, PackDir = packDir, Options = new ConvertOptions(), Log = log };
        int fixedCount = new OverlayNamesFixup().Run(ctx) + PackJsonFixup.Run(ctx);
        if (fixedCount > 0) log.Success($"Sanitized {fixedCount} pack file(s) for Nexo's pack reader");
        return fixedCount;
    }

    /// <summary>Overlay directory names accepted by Nexo's pack reader (creative: [a-z0-9-_]+).</summary>
    public static readonly Regex OverlayDirRx = new("^[a-z0-9_\\-]+$", RegexOptions.CultureInvariant);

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

}
