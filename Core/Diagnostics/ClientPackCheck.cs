using System.IO.Compression;
using System.Text.Json;

namespace NexoConverter.Core;

/// <summary>
/// Checks the pack.zip Nexo built against the client jar of the server's Minecraft version (<see cref="MinecraftClientJar"/>): every model an item definition, parent or
/// override names, every model texture and every font bitmap must be in the pack (base or an overlay) or in the
/// game. The server log does not report a missing client asset, so this is the only place
/// such problems show before players see purple/black items or a rejected font. Also flags vanilla item
/// definitions the pack replaced while losing fields the client's own one has (trim cases, bow pulling).
/// </summary>
public static class ClientPackCheck
{
    private static readonly JsonDocumentOptions JOpts = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static ValidationReport Check(string packZip, string clientJar, CancellationToken ct = default)
    {
        var report = new ValidationReport { PackCount = 1 };
        using var pack = ZipFile.OpenRead(packZip);
        using var jar = ZipFile.OpenRead(clientJar);
        var packNames = pack.Entries.Select(e => e.FullName).ToHashSet(StringComparer.Ordinal);
        var roots = new List<string> { "" };
        if (pack.GetEntry("pack.mcmeta") is { } meta)
            try
            {
                using var d = JsonDocument.Parse(Read(meta), JOpts);
                if (d.RootElement.TryGetProperty("overlays", out var ov) && ov.TryGetProperty("entries", out var en) && en.ValueKind == JsonValueKind.Array)
                    foreach (var o in en.EnumerateArray())
                        if (o.TryGetProperty("directory", out var dir) && dir.GetString() is { Length: > 0 } s) roots.Add(s + "/");
            }
            catch (JsonException) { }

        bool Exists(string reference, string kind, string ext)
        {
            if (reference.EndsWith(ext, StringComparison.Ordinal)) reference = reference[..^ext.Length];
            int c = reference.IndexOf(':');
            var rel = $"assets/{(c < 0 ? "minecraft" : reference[..c])}/{kind}/{(c < 0 ? reference : reference[(c + 1)..])}{ext}";
            return roots.Any(r => packNames.Contains(r + rel)) || jar.GetEntry(rel) != null;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(ValidationRule rule, string rel, params string[] args)
        {
            if (seen.Add(rule.Code + "|" + rel + "|" + string.Join("|", args)))
                report.Issues.Add(new PackIssue { Rule = rule, FilePath = packZip, RelPath = rel, TextKey = rule.Code, Args = args });
        }
        void Model(string? m, string rel)
        {
            if (string.IsNullOrEmpty(m) || m.StartsWith("builtin/") || m.StartsWith("minecraft:builtin/")) return;
            if (!Exists(m, "models", ".json")) Add(ValidationRules.ClientModelMissing, rel, m);
        }

        foreach (var e in pack.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var name = e.FullName;
            if (!name.EndsWith(".json", StringComparison.Ordinal)) continue;
            var root = roots.Where(r => r.Length > 0 && name.StartsWith(r + "assets/", StringComparison.Ordinal)).FirstOrDefault() ?? "";
            if (!name.AsSpan(root.Length).StartsWith("assets/")) continue;
            var parts = name[root.Length..].Split('/');
            if (parts.Length < 4) continue;
            var kind = parts[2];
            if (kind is not ("items" or "models" or "font")) continue;
            JsonDocument doc;
            try { doc = JsonDocument.Parse(Read(e), JOpts); } catch (JsonException) { continue; }
            using (doc)
            {
                var r = doc.RootElement;
                if (r.ValueKind != JsonValueKind.Object) continue;
                if (kind == "items")
                {
                    report.ItemConfigsChecked++;
                    Walk(r, o =>
                    {
                        var type = Str(o, "type");
                        if (type is "model" or "minecraft:model") Model(Str(o, "model"), name);
                        Model(Str(o, "base"), name);
                    });
                    // a vanilla definition the pack replaced: fields of the client's own one that the pack's lacks
                    if (root.Length == 0 && parts[1] == "minecraft" && jar.GetEntry(name) is { } v)
                        try
                        {
                            using var vd = JsonDocument.Parse(Read(v), JOpts);
                            var missing = Keys(vd.RootElement).Except(Keys(r)).ToList();
                            if (missing.Count > 0) Add(ValidationRules.ClientItemFieldsLost, name, string.Join(", ", missing));
                        }
                        catch (JsonException) { }
                }
                else if (kind == "models")
                {
                    report.ModelsChecked++;
                    Model(Str(r, "parent"), name);
                    if (r.TryGetProperty("textures", out var tx) && tx.ValueKind == JsonValueKind.Object)
                        foreach (var t in tx.EnumerateObject())
                            if (t.Value.ValueKind == JsonValueKind.String && t.Value.GetString() is { Length: > 0 } tv && tv[0] != '#' && !Exists(tv, "textures", ".png"))
                                Add(ValidationRules.ClientTextureMissing, name, t.Name, tv);
                    if (r.TryGetProperty("overrides", out var ov) && ov.ValueKind == JsonValueKind.Array)
                        foreach (var o in ov.EnumerateArray()) Model(Str(o, "model"), name);
                }
                else if (r.TryGetProperty("providers", out var pv) && pv.ValueKind == JsonValueKind.Array)
                    foreach (var p in pv.EnumerateArray())
                        if (Str(p, "type") is "bitmap" or "minecraft:bitmap" && Str(p, "file") is { Length: > 0 } f && !Exists(f, "textures", ".png"))
                            Add(ValidationRules.ClientFontTextureMissing, name, f);
            }
        }
        return report;
    }

    private static string Read(ZipArchiveEntry e) { using var r = new StreamReader(e.Open()); return r.ReadToEnd(); }
    private static string? Str(JsonElement o, string p) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static void Walk(JsonElement e, Action<JsonElement> onObject)
    {
        if (e.ValueKind == JsonValueKind.Object) { onObject(e); foreach (var p in e.EnumerateObject()) Walk(p.Value, onObject); }
        else if (e.ValueKind == JsonValueKind.Array) foreach (var x in e.EnumerateArray()) Walk(x, onObject);
    }

    /// <summary>Every property name in the tree (outermost first) — enough to spot a field a rewrite dropped.</summary>
    private static List<string> Keys(JsonElement root)
    {
        var l = new List<string>();
        Walk(root, o => { foreach (var p in o.EnumerateObject()) if (!l.Contains(p.Name)) l.Add(p.Name); });
        return l;
    }
}
