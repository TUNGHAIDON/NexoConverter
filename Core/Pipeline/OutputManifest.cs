using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NexoConverter.Core;

/// <summary>
/// Nexo/.nexoconverter/manifest.json: every file the app has written into this output folder, with its hash, the
/// source pack it came from and (for item / glyph YAML) the ids it defines. Runs into the same folder are merged;
/// entries whose file no longer exists are dropped. Used to tell "made by the app" from other files, e.g. when
/// reading Nexo's server log. The folder is app metadata: never zipped or uploaded.
/// </summary>
public static class OutputManifest
{
    public const string Folder = ".nexoconverter";
    public const string RelPath = Folder + "/manifest.json";
    public const int Format = 1;

    /// <summary>True for paths (relative to the Nexo folder, either slash) that belong to the app, not to Nexo.</summary>
    public static bool IsAppMetadata(string rel) =>
        rel.Replace('\\', '/').StartsWith(Folder + "/", StringComparison.OrdinalIgnoreCase);

    /// <param name="Fixes">Ids of the fixups that changed this file (see <see cref="Fixups.Catalog"/>).</param>
    public sealed record Entry(string Path, string Sha256, string Source, string SourcePath, string Run, IReadOnlyList<string> Ids,
        IReadOnlyList<string> Fixes);

    public sealed record Manifest(string Generator, string Updated, IReadOnlyDictionary<string, Entry> Files);

    public static string PathIn(string nexoDir) => System.IO.Path.Combine(nexoDir, Folder, "manifest.json");

    /// <summary>Reads the manifest of an output Nexo folder; null if there is none or it cannot be read.</summary>
    public static Manifest? Load(string nexoDir)
    {
        var p = PathIn(nexoDir);
        if (!File.Exists(p)) return null;
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(p)) as JsonObject;
            if (root == null) return null;
            var files = new SortedDictionary<string, Entry>(StringComparer.Ordinal);
            if (root["files"] is JsonObject fo)
                foreach (var (rel, node) in fo)
                {
                    if (node is not JsonObject e) continue;
                    var ids = StrList(e, "ids");
                    files[rel] = new Entry(rel, Str(e, "sha256"), Str(e, "source"), Str(e, "sourcePath"), Str(e, "run"), ids, StrList(e, "fixes"));
                }
            return new Manifest(Str(root, "generator"), Str(root, "updated"), files);
        }
        catch { return null; }
    }

    private static string Str(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    private static List<string> StrList(JsonObject o, string key) =>
        (o[key] as JsonArray)?.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : "").Where(x => x.Length > 0).ToList() ?? new List<string>();

    /// <summary>Name and path of the source pack a staged file came from; ("app", "") when a fixup step created it.</summary>
    internal static (string Name, string Path) SourceOf(ConversionContext ctx, string? staged)
    {
        if (staged == null || !ctx.StagedBy.TryGetValue(staged, out var idx)) return ("app", "");
        var root = ctx.Roots[idx];
        var real = ctx.Session.ResolveReal(root.Path);
        return (root.Name, real.InZip && real.Inner.Length > 0 ? real.Path + " › " + real.Inner : real.Path);
    }

    /// <summary>The path inside the Nexo folder; null when a (hand-edited) manifest points outside it.</summary>
    private static string? Full(string nexo, string rel)
    {
        var root = System.IO.Path.GetFullPath(nexo).TrimEnd('\\', '/');
        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, rel));
        return full.StartsWith(root + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    /// <summary>True when the file is still exactly what the app wrote (the user did not edit it).</summary>
    public static bool IsUnchanged(string nexo, Entry e) =>
        Full(nexo, e.Path) is { } full && File.Exists(full) && Sha256(full) == e.Sha256;

    /// <summary>Deletes a file of the Nexo folder and the folders it leaves empty.</summary>
    public static void DeleteFile(string nexo, string rel)
    {
        if (Full(nexo, rel) is not { } full) return;
        File.Delete(full);
        var root = System.IO.Path.GetFullPath(nexo).TrimEnd('\\', '/');
        for (var d = System.IO.Path.GetDirectoryName(full)!; d.Length > root.Length && FileUtil.IsEmptyDir(d); d = System.IO.Path.GetDirectoryName(d)!)
            if (Directory.Exists(d)) Directory.Delete(d);
    }

    internal static void Update(ConversionContext ctx)
    {
        var nexo = ctx.OutputNexo;
        var now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
        var files = new SortedDictionary<string, Entry>(StringComparer.Ordinal);
        var old = Load(nexo);
        if (old != null)
            foreach (var e in old.Files.Values)
                if (File.Exists(System.IO.Path.Combine(nexo, e.Path)) && !IsAppMetadata(e.Path))
                    files[e.Path] = e;

        var fixesByFile = ctx.Result.Fixes.GroupBy(x => x.Path, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(x => x.FixId).Distinct().ToList(), StringComparer.Ordinal);
        foreach (var rel in ctx.Result.ProducedFiles.Distinct())
        {
            var full = System.IO.Path.Combine(nexo, rel);
            if (!File.Exists(full)) continue;
            ctx.Result.ProducedFrom.TryGetValue(rel, out var staged);
            var (source, sourcePath) = SourceOf(ctx, staged);
            if (sourcePath.Length == 0 && rel == "converter.yml") source = "merged";
            // an earlier run's file brought up to date in place keeps its source
            if (staged == null && old != null && old.Files.TryGetValue(rel, out var prev))
            {
                files[rel] = prev with { Sha256 = Sha256(full), Run = now };
                continue;
            }
            var fixes = staged != null && fixesByFile.TryGetValue(staged, out var fl) ? fl : (IReadOnlyList<string>)Array.Empty<string>();
            files[rel] = new Entry(rel, Sha256(full), source, sourcePath, now, DefinedIds(rel, full), fixes);
        }

        var json = new JsonObject
        {
            ["format"] = Format,
            ["generator"] = Generator(),
            ["updated"] = now,
        };
        var fo = new JsonObject();
        foreach (var e in files.Values)
        {
            var o = new JsonObject
            {
                ["sha256"] = e.Sha256,
                ["source"] = e.Source,
            };
            if (e.SourcePath.Length > 0) o["sourcePath"] = e.SourcePath;
            o["run"] = e.Run;
            if (e.Ids.Count > 0) o["ids"] = new JsonArray(e.Ids.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray());
            if (e.Fixes.Count > 0) o["fixes"] = new JsonArray(e.Fixes.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray());
            fo[e.Path] = o;
        }
        json["files"] = fo;
        var p = PathIn(nexo);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
        File.WriteAllText(p, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }

    /// <summary>Top-level keys of item and glyph YAML files = the ids Nexo registers from them.</summary>
    private static IReadOnlyList<string> DefinedIds(string rel, string full)
    {
        if (!(rel.StartsWith("items/") || rel.StartsWith("glyphs/"))) return Array.Empty<string>();
        if (!(rel.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)))
            return Array.Empty<string>();
        try { return YamlIO.Load(full).Keys.ToList(); }
        catch { return Array.Empty<string>(); }
    }

    private static string Sha256(string file)
    {
        using var s = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(s));
    }

    private static string Generator()
    {
        var a = Assembly.GetEntryAssembly() ?? typeof(OutputManifest).Assembly;
        var v = a.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? a.GetName().Version?.ToString() ?? "";
        int plus = v.IndexOf('+');
        return "Nexo Converter " + (plus > 0 ? v[..plus] : v);
    }
}
