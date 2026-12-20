using System.Text.Json.Nodes;

namespace NexoConverter.Core;

/// <summary>
/// Option "Textures to power-of-two sizes": resizes the textures Nexo logs as "bad resolution-ratio" (a side not
/// 2, 4, 8, 16…; lowers the mipmap level, blurry items). Nexo skips animated (.mcmeta), 3D-model (element UV),
/// font and textures/item/ textures, and so does this fix: what is left are flat item sprites, which the game
/// stretches over the item whatever their size. Nearest-neighbour, at least ×4 (up to 256 px) so pixels stay even.
/// </summary>
public sealed class PowerOfTwoTexturesFixup : IFixup
{
    public string Id => "texture.power-of-two";
    public FixupGroup Group => FixupGroup.Pack;
    public string Description => "Resize flat item textures whose sides are not powers of two (option, off by default)";

    public void Apply(FixupContext ctx)
    {
        if (!ctx.Options.PowerOfTwoTextures || !Directory.Exists(ctx.PackDir)) return;
        var (flat, skip) = Uses(ctx.PackDir, ctx.Root);
        int n = 0;
        foreach (var f in FileUtil.WalkFiles(ctx.PackDir))
        {
            ctx.Ct.ThrowIfCancellationRequested();
            var p = f.Replace('\\', '/');
            if (!p.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || File.Exists(f + ".mcmeta")) continue;
            var key = TextureKey(p);
            if (key == null || key.Contains(":item/") || !flat.Contains(key) || skip.Contains(key)) continue;
            if (Png.Size(f) is not var (w, h) || IsPow2(w) && IsPow2(h)) continue;
            var img = Png.Decode(File.ReadAllBytes(f));
            if (img == null) { ctx.Log.Warn($"Texture {FileUtil.Rel(ctx.PackDir, f)} is {w}x{h} but could not be read (interlaced PNG?), left unchanged"); continue; }
            int tw = Target(w), th = Target(h);
            File.WriteAllBytes(f, Png.Encode(Png.Resize(img, tw, th)));
            ctx.Fixed(Id, f, LogLevel.Info, $"Resized texture {key} {w}x{h} -> {tw}x{th} (power of two)");
            n++;
        }
        if (n > 0) ctx.Log.Success($"Resized {n} texture(s) to power-of-two sizes");
    }

    internal static bool IsPow2(int v) => v > 0 && (v & (v - 1)) == 0;

    /// <summary>Next power of two, at least 4x the side (pixels stay within 25% of each other), capped at 256 unless the side is larger.</summary>
    public static int Target(int side)
    {
        int t = 1;
        while (t < side) t <<= 1;
        while (t < side * 4 && t < 256) t <<= 1;
        return t;
    }

    /// <summary>"…/assets/ns/textures/a/b.png" → "ns:a/b", else null.</summary>
    internal static string? TextureKey(string path)
    {
        int a = path.LastIndexOf("/assets/", StringComparison.Ordinal);
        if (a < 0) return path.StartsWith("assets/") ? TextureKey("/" + path) : null;
        var rest = path[(a + 8)..];
        int slash = rest.IndexOf('/');
        if (slash <= 0 || !rest[(slash + 1)..].StartsWith("textures/", StringComparison.Ordinal)) return null;
        return rest[..slash] + ":" + rest[(slash + 1 + "textures/".Length)..^4];
    }

    private static readonly System.Text.RegularExpressions.Regex KeyToken = new(@"(?<![\w/.\-])([a-z0-9_.\-]+:[a-z0-9_./\-]+)");

    /// <summary>
    /// flat: textures of flat item models (no elements, parent item/… or none) and of item configs, the ones Nexo
    /// checks. skip: textures of 3D models (UV-mapped), fonts and glyph configs; resizing those would change how they look.
    /// </summary>
    private static (HashSet<string> Flat, HashSet<string> Skip) Uses(string packDir, string root)
    {
        var flat = new HashSet<string>(StringComparer.Ordinal);
        var skip = new HashSet<string>(StringComparer.Ordinal);
        static string Norm(string s)
        {
            s = s.ToLowerInvariant();
            if (s.EndsWith(".png")) s = s[..^4];
            return s.Contains(':') ? s : "minecraft:" + s;
        }
        foreach (var f in FileUtil.WalkFiles(packDir))
        {
            var p = f.Replace('\\', '/');
            if (!p.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            bool model = p.Contains("/models/"), font = p.Contains("/font/");
            if (!model && !font) continue;
            try
            {
                if (PackJson.Parse(FileUtil.ReadText(f), PackSanitizer.ReadOpts) is not JsonObject o) continue;
                if (model && o["textures"] is JsonObject tex)
                {
                    var parent = o["parent"] is JsonValue pv && pv.TryGetValue<string>(out var ps) ? ps.Replace("minecraft:", "") : null;
                    bool isFlat = o["elements"] is null && (parent == null || parent.StartsWith("item/") || parent.StartsWith("builtin/"));
                    foreach (var kv in tex)
                        if (kv.Value is JsonValue v && v.TryGetValue<string>(out var s) && !s.StartsWith('#')) (isFlat ? flat : skip).Add(Norm(s));
                }
                if (font && o["providers"] is JsonArray providers)
                    foreach (var pr in providers.OfType<JsonObject>())
                        if (pr["file"] is JsonValue fv && fv.TryGetValue<string>(out var s)) skip.Add(Norm(s));
            }
            catch { /* unreadable JSON: the pack checker reports it */ }
        }
        // Nexo builds item models from Pack.texture(s); glyph textures become font bitmaps
        foreach (var (dir, set) in new[] { ("items", flat), ("glyphs", skip) })
        {
            var d = Path.Combine(root, dir);
            if (!Directory.Exists(d)) continue;
            foreach (var y in Directory.EnumerateFiles(d, "*.yml", SearchOption.AllDirectories))
                foreach (System.Text.RegularExpressions.Match m in KeyToken.Matches(File.ReadAllText(y))) set.Add(Norm(m.Groups[1].Value));
        }
        return (flat, skip);
    }
}
