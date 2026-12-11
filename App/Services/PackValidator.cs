using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using NexoConverter.Core;

namespace NexoConverter.App.Services;

public enum IssueSeverity { Error, Warning, Info }

public sealed class PackIssue
{
    public required IssueSeverity Severity { get; init; }
    public required string FilePath { get; init; }
    public required string RelPath { get; init; }
    public required string Message { get; init; }
    /// <summary>Pack folder to hand to <see cref="PackSanitizer.Sanitize"/> when the issue is auto-fixable.</summary>
    public string? FixPackDir { get; init; }
    public bool Fixable => FixPackDir != null;
}

public sealed class ValidationReport
{
    public List<PackIssue> Issues { get; } = new();
    public int ModelsChecked { get; set; }
    public int ItemConfigsChecked { get; set; }
    public int PackCount { get; set; }
}

/// <summary>
/// Validates a Nexo folder: model JSON, Minecraft keys, missing textures/models, item config references,
/// and unreferenced models. Never writes anything (fixing goes through PackSanitizer).
/// </summary>
public static class PackValidator
{
    private static readonly JsonDocumentOptions JOpts = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>A pack root = folder that contains "assets".</summary>
    private sealed record Pack(string Dir, string Name);

    public static ValidationReport Validate(string nexoDir, CancellationToken ct, ILog? log = null)
    {
        var report = new ValidationReport();
        nexoDir = Path.GetFullPath(nexoDir);

        var packs = new List<Pack>();
        var main = Path.Combine(nexoDir, "pack");
        if (Directory.Exists(Path.Combine(main, "assets"))) packs.Add(new Pack(main, "pack"));
        var ext = Path.Combine(main, "external_packs");
        foreach (var d in FileUtil.List(ext).Where(Directory.Exists))
            if (Directory.Exists(Path.Combine(d, "assets"))) packs.Add(new Pack(d, "external_packs/" + Path.GetFileName(d)));
        // allow pointing directly at a pack folder
        if (packs.Count == 0 && Directory.Exists(Path.Combine(nexoDir, "assets"))) packs.Add(new Pack(nexoDir, Path.GetFileName(nexoDir)));
        report.PackCount = packs.Count;

        // existence index: "ns:path" for textures and models found in any pack
        var textures = new HashSet<string>(StringComparer.Ordinal);
        var models = new Dictionary<string, string>(StringComparer.Ordinal); // key -> file
        foreach (var p in packs)
        {
            var assets = Path.Combine(p.Dir, "assets");
            foreach (var nsDir in FileUtil.List(assets).Where(Directory.Exists))
            {
                ct.ThrowIfCancellationRequested();
                var ns = Path.GetFileName(nsDir);
                var tdir = Path.Combine(nsDir, "textures");
                foreach (var f in SafeFiles(tdir, "*.png"))
                    textures.Add(ns + ":" + StripExt(FileUtil.Rel(tdir, f)));
                var mdir = Path.Combine(nsDir, "models");
                foreach (var f in SafeFiles(mdir, "*.json"))
                    models.TryAdd(ns + ":" + StripExt(FileUtil.Rel(mdir, f)), f);
            }
        }

        var referencedModels = new HashSet<string>(StringComparer.Ordinal);
        void Add(IssueSeverity s, string file, string msg, string? fix = null) => report.Issues.Add(new PackIssue
        {
            Severity = s, FilePath = file, RelPath = SafeRel(nexoDir, file), Message = msg, FixPackDir = fix,
        });

        // ---- models
        foreach (var p in packs)
        {
            var assets = Path.Combine(p.Dir, "assets");
            foreach (var nsDir in FileUtil.List(assets).Where(Directory.Exists))
            {
                foreach (var f in SafeFiles(Path.Combine(nsDir, "models"), "*.json"))
                {
                    ct.ThrowIfCancellationRequested();
                    report.ModelsChecked++;
                    JsonNode? node;
                    try { node = JsonNode.Parse(FileUtil.ReadText(f), documentOptions: JOpts); }
                    catch (Exception e) { Add(IssueSeverity.Error, f, $"JSON: {e.Message}"); continue; }
                    if (node is not JsonObject o) { Add(IssueSeverity.Error, f, "JSON root is not an object"); continue; }

                    if (o["parent"] is JsonValue pv && pv.TryGetValue<string>(out var parent))
                    {
                        if (!PackSanitizer.KeyRx.IsMatch(parent))
                            Add(IssueSeverity.Error, f, $"parent \"{parent}\" is not a valid Minecraft key", p.Dir);
                        else
                        {
                            var key = NormKey(parent);
                            referencedModels.Add(key);
                            if (!IsVanilla(key) && !models.ContainsKey(key) && !parent.StartsWith("builtin/"))
                                Add(IssueSeverity.Warning, f, $"parent model \"{parent}\" not found in any pack");
                        }
                    }
                    if (o["elements"] is JsonArray els)
                    {
                        int bad = els.Count(e => e is not JsonObject eo || eo["faces"] is not JsonObject || eo["from"] is not JsonArray || eo["to"] is not JsonArray);
                        if (bad > 0) Add(IssueSeverity.Error, f, $"{bad} element(s) without from/to/faces — Nexo fails to read this model", p.Dir);
                    }
                    if (o["textures"] is JsonObject tex)
                    {
                        foreach (var kv in tex)
                        {
                            if (kv.Value is not JsonValue tv || !tv.TryGetValue<string>(out var v) || v.StartsWith('#')) continue;
                            if (!PackSanitizer.KeyRx.IsMatch(v))
                            {
                                bool fixable = PackSanitizer.KeyRx.IsMatch(v.ToLowerInvariant());
                                Add(IssueSeverity.Error, f, $"texture \"{kv.Key}\": \"{v}\" is not a valid Minecraft key", fixable ? p.Dir : null);
                                continue;
                            }
                            var key = NormKey(StripPng(v));
                            if (!IsVanilla(key) && !textures.Contains(key))
                            {
                                var fix = PackSanitizer.ResolveTexture(StripPng(v), Path.GetFileName(nsDir), textures);
                                Add(IssueSeverity.Error, f, $"texture \"{kv.Key}\": \"{v}\" → assets/{key.Split(':')[0]}/textures/{key.Split(':')[1]}.png missing"
                                    + (fix != null ? $" (auto-fix: use \"{fix}\")" : ""), fix != null ? p.Dir : null);
                            }
                        }
                    }
                    if (o["overrides"] is JsonArray ov)
                        foreach (var e in ov)
                            if (e?["model"] is JsonValue mv && mv.TryGetValue<string>(out var m)) referencedModels.Add(NormKey(m));
                }

                // 1.21.4+ item model definitions reference models via "model" strings
                foreach (var f in SafeFiles(Path.Combine(nsDir, "items"), "*.json"))
                {
                    try { CollectModelStrings(JsonNode.Parse(FileUtil.ReadText(f), documentOptions: JOpts), referencedModels); }
                    catch (Exception e) { Add(IssueSeverity.Error, f, $"JSON: {e.Message}"); }
                }
            }
        }

        // ---- pack.mcmeta overlays: one invalid directory name makes Nexo reject the whole pack.mcmeta
        var metaRoots = packs.Count > 0 && packs[0].Dir == nexoDir ? new[] { nexoDir } : new[] { main };
        foreach (var meta in metaRoots.SelectMany(PackSanitizer.PackMetas))
        {
            try
            {
                foreach (var (_, dir) in PackSanitizer.OverlayEntries(JsonNode.Parse(FileUtil.ReadText(meta), documentOptions: JOpts)))
                    if (!PackSanitizer.OverlayDirRx.IsMatch(dir))
                        Add(IssueSeverity.Error, meta, $"overlay directory \"{dir}\" is not [a-z0-9-_]: Nexo rejects this pack.mcmeta", Path.GetDirectoryName(meta));
            }
            catch (Exception e) { Add(IssueSeverity.Error, meta, $"JSON: {e.Message}"); }
        }

        // ---- item configs
        var itemsDir = Path.Combine(nexoDir, "items");
        var itemIds = new Dictionary<string, string>(StringComparer.Ordinal);   // id -> first file (rel)
        foreach (var f in FileUtil.ListYamlFiles(itemsDir, true).OrderBy(p => SafeRel(nexoDir, p), StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            report.ItemConfigsChecked++;
            YMap y;
            try { y = YamlIO.Load(f); }
            catch (Exception e) { Add(IssueSeverity.Error, f, $"YAML: {e.Message}"); continue; }
            foreach (var (id, item) in Nodes.ChildMaps(y))
            {
                if (itemIds.TryGetValue(id, out var firstFile))
                    Add(IssueSeverity.Error, f, $"{id}: duplicate item id (also in {firstFile}); Nexo loads only one of them");
                else itemIds[id] = SafeRel(nexoDir, f);
                var pack = Nodes.Map(item, "Pack");
                if (pack == null) continue;
                bool generate = Nodes.GetBool(pack, false, "generate_model");

                void CheckModel(string? m, string field)
                {
                    if (string.IsNullOrWhiteSpace(m)) return;
                    if (!PackSanitizer.KeyRx.IsMatch(m)) { Add(IssueSeverity.Error, f, $"{id}: {field} \"{m}\" is not a valid key"); return; }
                    var key = NormKey(m);
                    referencedModels.Add(key);
                    if (!IsVanilla(key) && !models.ContainsKey(key))
                        Add(IssueSeverity.Error, f, $"{id}: {field} \"{m}\" → model not found");
                }
                void CheckTexture(string? t, string field)
                {
                    if (string.IsNullOrWhiteSpace(t)) return;
                    var s = StripPng(t);
                    if (!PackSanitizer.KeyRx.IsMatch(s)) { Add(IssueSeverity.Error, f, $"{id}: {field} \"{t}\" is not a valid key"); return; }
                    var key = NormKey(s);
                    if (!IsVanilla(key) && !textures.Contains(key))
                        Add(IssueSeverity.Error, f, $"{id}: {field} \"{t}\" → texture not found");
                }

                if (!generate) CheckModel(Nodes.GetString(pack, null, "model"), "model");
                else referencedModels.Add(NormKey(Nodes.GetString(pack, "", "model") ?? ""));
                CheckModel(Nodes.GetString(pack, null, "blocking_model"), "blocking_model");
                CheckModel(Nodes.GetString(pack, null, "charged_model"), "charged_model");
                CheckModel(Nodes.GetString(pack, null, "firework_model"), "firework_model");
                CheckModel(Nodes.GetString(pack, null, "cast_model"), "cast_model");
                foreach (var listKey in new[] { "pulling_models", "damaged_models" })
                    foreach (var m in Nodes.StringList(pack, listKey)) CheckModel(m, listKey);

                CheckTexture(Nodes.GetString(pack, null, "texture"), "texture");
                var texs = Nodes.Get(pack, "textures");
                if (texs is List<object?> tl) foreach (var t in tl) CheckTexture(Nodes.Str(t), "textures");
                else if (texs is YMap tm) foreach (var kv in tm) CheckTexture(Nodes.Str(kv.Value), "textures." + kv.Key);
                else if (texs != null) CheckTexture(Nodes.Str(texs), "textures");
            }
        }

        // ---- unreferenced models (info)
        foreach (var (key, file) in models)
        {
            if (IsVanilla(key) || referencedModels.Contains(key)) continue;
            Add(IssueSeverity.Info, file, $"model \"{key}\" is not referenced by any item or model");
        }

        report.Issues.Sort((a, b) =>
        {
            int c = a.Severity.CompareTo(b.Severity);
            return c != 0 ? c : string.CompareOrdinal(a.RelPath, b.RelPath);
        });
        return report;
    }

    private static void CollectModelStrings(JsonNode? n, HashSet<string> into)
    {
        switch (n)
        {
            case JsonObject o:
                foreach (var kv in o)
                {
                    if (kv.Key == "model" && kv.Value is JsonValue v && v.TryGetValue<string>(out var s)) into.Add(NormKey(s));
                    else CollectModelStrings(kv.Value, into);
                }
                break;
            case JsonArray a:
                foreach (var e in a) CollectModelStrings(e, into);
                break;
        }
    }

    private static bool IsVanilla(string key) => key.StartsWith("minecraft:", StringComparison.Ordinal);

    private static string NormKey(string s)
    {
        s = s.Trim();
        int i = s.IndexOf(':');
        return i < 0 ? "minecraft:" + s : s;
    }

    private static string StripPng(string s) => s.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s;
    private static string StripExt(string rel) { int i = rel.LastIndexOf('.'); return i > rel.LastIndexOf('/') ? rel[..i] : rel; }

    private static string SafeRel(string b, string p) { try { return FileUtil.Rel(b, p); } catch { return p; } }

    private static IEnumerable<string> SafeFiles(string dir, string pattern)
    {
        if (!Directory.Exists(dir)) return Array.Empty<string>();
        try { return Directory.EnumerateFiles(dir, pattern, new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).ToList(); }
        catch { return Array.Empty<string>(); }
    }
}
