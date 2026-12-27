using System.Text.Json;
using System.Text.Json.Nodes;

namespace NexoConverter.Core;

public enum IssueSeverity { Error, Warning, Info }

/// <summary>One check of the pack checker: stable id (also the text key in <see cref="DiagText"/>), severity and
/// the fixup that repairs it, if any.</summary>
public sealed record ValidationRule(string Code, IssueSeverity Severity, string? FixupId = null);

/// <summary>Every rule of <see cref="PackValidator"/>.</summary>
public static class ValidationRules
{
    public static readonly ValidationRule JsonInvalid = new("json.invalid", IssueSeverity.Error);
    public static readonly ValidationRule JsonNotObject = new("json.not-object", IssueSeverity.Error);
    public static readonly ValidationRule YamlInvalid = new("yaml.invalid", IssueSeverity.Error);
    public static readonly ValidationRule ParentInvalid = new("model.parent-invalid", IssueSeverity.Error, "model.invalid-parent");
    public static readonly ValidationRule ParentMissing = new("model.parent-missing", IssueSeverity.Warning);
    public static readonly ValidationRule EmptyElements = new("model.empty-elements", IssueSeverity.Error, "model.empty-elements");
    public static readonly ValidationRule TextureInvalid = new("model.texture-invalid", IssueSeverity.Error, "model.missing-textures");
    public static readonly ValidationRule TextureMissing = new("model.texture-missing", IssueSeverity.Error, "model.missing-textures");
    public static readonly ValidationRule TextureModelEngine = new("model.texture-modelengine", IssueSeverity.Info);
    public static readonly ValidationRule OverlayName = new("pack.overlay-name", IssueSeverity.Error, "pack.overlay-names");
    public static readonly ValidationRule DuplicateId = new("item.duplicate-id", IssueSeverity.Error, "item.duplicate-ids");
    public static readonly ValidationRule ItemModelInvalid = new("item.model-invalid", IssueSeverity.Error);
    public static readonly ValidationRule ItemModelMissing = new("item.model-missing", IssueSeverity.Error);
    public static readonly ValidationRule ItemTextureInvalid = new("item.texture-invalid", IssueSeverity.Error);
    public static readonly ValidationRule ItemTextureMissing = new("item.texture-missing", IssueSeverity.Error);
    public static readonly ValidationRule Unreferenced = new("model.unreferenced", IssueSeverity.Info);
    // ClientPackCheck: the built pack.zip against a client jar
    public static readonly ValidationRule ClientModelMissing = new("client.model-missing", IssueSeverity.Error);
    public static readonly ValidationRule ClientTextureMissing = new("client.texture-missing", IssueSeverity.Error);
    public static readonly ValidationRule ClientFontTextureMissing = new("client.font-texture-missing", IssueSeverity.Error);
    public static readonly ValidationRule ClientItemFieldsLost = new("client.item-fields-lost", IssueSeverity.Warning);

    public static IReadOnlyList<ValidationRule> All { get; } = new[]
    {
        JsonInvalid, JsonNotObject, YamlInvalid, ParentInvalid, ParentMissing, EmptyElements, TextureInvalid, TextureMissing, TextureModelEngine,
        OverlayName, DuplicateId, ItemModelInvalid, ItemModelMissing, ItemTextureInvalid, ItemTextureMissing, Unreferenced,
        ClientModelMissing, ClientTextureMissing, ClientFontTextureMissing, ClientItemFieldsLost,
    };
}

public sealed class PackIssue
{
    public required ValidationRule Rule { get; init; }
    public IssueSeverity Severity => Rule.Severity;
    public string Code => Rule.Code;
    public required string FilePath { get; init; }
    public required string RelPath { get; init; }
    /// <summary>Text key in <see cref="DiagText"/> (usually <see cref="Code"/>) and its arguments.</summary>
    public required string TextKey { get; init; }
    public IReadOnlyList<string> Args { get; init; } = Array.Empty<string>();
    /// <summary>Pack folder to hand to <see cref="PackSanitizer.Sanitize"/> when the issue is auto-fixable.</summary>
    public string? FixPackDir { get; init; }
    public bool Fixable => FixPackDir != null;

    public string Message(string lang) => DiagText.Format(lang, TextKey, Args);
    public override string ToString() => $"{Code}: {Message("en")}";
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
        void Add(ValidationRule rule, string file, string? fix, params string[] args) => AddKey(rule, rule.Code, file, fix, args);
        void AddKey(ValidationRule rule, string key, string file, string? fix, params string[] args) => report.Issues.Add(new PackIssue
        {
            Rule = rule, FilePath = file, RelPath = SafeRel(nexoDir, file), TextKey = key, Args = args, FixPackDir = fix,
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
                    try { node = PackJson.Parse(FileUtil.ReadText(f), JOpts); }
                    catch (Exception e) { Add(ValidationRules.JsonInvalid, f, null, e.Message); continue; }
                    if (node is not JsonObject o) { Add(ValidationRules.JsonNotObject, f, null); continue; }

                    if (o["parent"] is JsonValue pv && pv.TryGetValue<string>(out var parent))
                    {
                        if (!PackSanitizer.KeyRx.IsMatch(parent))
                            Add(ValidationRules.ParentInvalid, f, p.Dir, parent);
                        else
                        {
                            var key = NormKey(parent);
                            referencedModels.Add(key);
                            if (!IsVanilla(key) && !models.ContainsKey(key) && !parent.StartsWith("builtin/"))
                                Add(ValidationRules.ParentMissing, f, null, parent);
                        }
                    }
                    if (o["elements"] is JsonArray els)
                    {
                        int bad = els.Count(e => e is not JsonObject eo || eo["faces"] is not JsonObject || eo["from"] is not JsonArray || eo["to"] is not JsonArray);
                        if (bad > 0) Add(ValidationRules.EmptyElements, f, p.Dir, bad.ToString());
                    }
                    if (o["textures"] is JsonObject tex)
                    {
                        foreach (var kv in tex)
                        {
                            if (kv.Value is not JsonValue tv || !tv.TryGetValue<string>(out var v) || v.StartsWith('#')) continue;
                            if (!PackSanitizer.KeyRx.IsMatch(v))
                            {
                                bool fixable = PackSanitizer.KeyRx.IsMatch(v.ToLowerInvariant());
                                Add(ValidationRules.TextureInvalid, f, fixable ? p.Dir : null, kv.Key, v);
                                continue;
                            }
                            var key = NormKey(StripPng(v));
                            if (key.StartsWith(PackSanitizer.ModelEngineNs, StringComparison.Ordinal) && !textures.Contains(key))
                                Add(ValidationRules.TextureModelEngine, f, null, kv.Key, v);
                            else if (!IsVanilla(key) && !textures.Contains(key))
                            {
                                var fix = PackSanitizer.ResolveTexture(StripPng(v), Path.GetFileName(nsDir), textures);
                                var where = $"assets/{key.Split(':')[0]}/textures/{key.Split(':')[1]}.png";
                                if (fix != null) AddKey(ValidationRules.TextureMissing, "model.texture-missing.fix", f, p.Dir, kv.Key, v, where, fix);
                                else Add(ValidationRules.TextureMissing, f, null, kv.Key, v, where);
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
                    try { CollectModelStrings(PackJson.Parse(FileUtil.ReadText(f), JOpts), referencedModels); }
                    catch (Exception e) { Add(ValidationRules.JsonInvalid, f, null, e.Message); }
                }
            }
        }

        // ---- pack.mcmeta overlays: one invalid directory name makes Nexo reject the whole pack.mcmeta
        var metaRoots = packs.Count > 0 && packs[0].Dir == nexoDir ? new[] { nexoDir } : new[] { main };
        foreach (var meta in metaRoots.SelectMany(PackSanitizer.PackMetas))
        {
            try
            {
                foreach (var (_, dir) in PackSanitizer.OverlayEntries(PackJson.Parse(FileUtil.ReadText(meta), JOpts)))
                    if (!PackSanitizer.OverlayDirRx.IsMatch(dir))
                        Add(ValidationRules.OverlayName, meta, Path.GetDirectoryName(meta), dir);
            }
            catch (Exception e) { Add(ValidationRules.JsonInvalid, meta, null, e.Message); }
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
            catch (Exception e) { Add(ValidationRules.YamlInvalid, f, null, e.Message); continue; }
            foreach (var (id, item) in Nodes.ChildMaps(y))
            {
                if (itemIds.TryGetValue(id, out var firstFile))
                    Add(ValidationRules.DuplicateId, f, null, id, firstFile);
                else itemIds[id] = SafeRel(nexoDir, f);
                var pack = Nodes.Map(item, "Pack");
                if (pack == null) continue;
                bool generate = Nodes.GetBool(pack, false, "generate_model");

                void CheckModel(string? m, string field)
                {
                    if (string.IsNullOrWhiteSpace(m)) return;
                    if (!PackSanitizer.KeyRx.IsMatch(m)) { Add(ValidationRules.ItemModelInvalid, f, null, id, field, m); return; }
                    var key = NormKey(m);
                    referencedModels.Add(key);
                    if (!IsVanilla(key) && !models.ContainsKey(key))
                        Add(ValidationRules.ItemModelMissing, f, null, id, field, m);
                }
                void CheckTexture(string? t, string field)
                {
                    if (string.IsNullOrWhiteSpace(t)) return;
                    var s = StripPng(t);
                    if (!PackSanitizer.KeyRx.IsMatch(s)) { Add(ValidationRules.ItemTextureInvalid, f, null, id, field, t); return; }
                    var key = NormKey(s);
                    if (!IsVanilla(key) && !textures.Contains(key))
                        Add(ValidationRules.ItemTextureMissing, f, null, id, field, t);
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
            Add(ValidationRules.Unreferenced, file, null, key);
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

    internal static string NormKey(string s)
    {
        s = s.Trim();
        int i = s.IndexOf(':');
        return i < 0 ? "minecraft:" + s : s;
    }

    internal static string StripPng(string s) => s.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s;
    private static string StripExt(string rel) { int i = rel.LastIndexOf('.'); return i > rel.LastIndexOf('/') ? rel[..i] : rel; }

    private static string SafeRel(string b, string p) { try { return FileUtil.Rel(b, p); } catch { return p; } }

    private static IEnumerable<string> SafeFiles(string dir, string pattern)
    {
        if (!Directory.Exists(dir)) return Array.Empty<string>();
        try { return Directory.EnumerateFiles(dir, pattern, new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).ToList(); }
        catch { return Array.Empty<string>(); }
    }
}
