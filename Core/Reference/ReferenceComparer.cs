using System.Text.RegularExpressions;

namespace NexoConverter.Core;

public enum ReferenceDiffKind
{
    /// <summary>Byte-identical.</summary>
    Same,
    /// <summary>Different bytes, explained by a known difference of the profile (not an app bug).</summary>
    Known,
    /// <summary>Real difference: the app's literal output does not match Nexo's converter.</summary>
    Different,
    OnlyApp,
    OnlyReference,
}

/// <param name="Path">Relative to the Nexo folder, forward slashes.</param>
/// <param name="Reason">Known-difference id for <see cref="ReferenceDiffKind.Known"/>, else a short detail.</param>
public sealed record ReferenceDiff(string Path, ReferenceDiffKind Kind, string Reason = "")
{
    public bool IsProblem => Kind is ReferenceDiffKind.Different or ReferenceDiffKind.OnlyApp or ReferenceDiffKind.OnlyReference;
}

/// <summary>
/// Compares the app's --literal output with the output of Nexo's own converter (<see cref="NexoReferenceServer"/>).
/// Differences that come from running on a real server, not from the converter, are classified as Known when the
/// profile lists their id:
/// <list type="bullet">
/// <item><c>converter-yml-merged</c>: Nexo merges the converter's converter.yml into its full default file;
/// the sections the app writes must be equal.</item>
/// <item><c>nexo-own-files</c>: Nexo's own config files (settings.yml, sounds.yml ...) that only the server has.</item>
/// <item><c>skipped-existing</c>: files Nexo did not copy because its own file already exists
/// ("Skipping copying of ... as it already exists"), e.g. an Oraxen settings.yml.</item>
/// <item><c>load-time-item-rewrite</c>: item YAML Nexo rewrites while loading (key order, a <c>textures</c> list of
/// identical entries becoming <c>texture</c>); equal after normalising.</item>
/// </list>
/// </summary>
public static class ReferenceComparer
{
    public static readonly IReadOnlyList<string> KnownDifferenceIds =
        new[] { "converter-yml-merged", "nexo-own-files", "skipped-existing", "load-time-item-rewrite" };

    /// <summary>Folders the converters write into; any other reference-only file is Nexo's own.</summary>
    private static readonly string[] ConverterAreas = { "items/", "glyphs/", "recipes/", "pack/external_packs/" };

    private static readonly Regex SkippedRx = new(@"Skipping copying of (?<p>.+?) as it already exists", RegexOptions.CultureInvariant);

    public static List<ReferenceDiff> Compare(string appNexo, string referenceNexo, string referenceLog, NexoVersionProfile profile)
    {
        var known = new HashSet<string>(profile.KnownDifferences, StringComparer.OrdinalIgnoreCase);
        var app = Files(appNexo, skipAppMetadata: true);
        var reference = Files(referenceNexo, skipAppMetadata: false);
        var skipped = SkippedFiles(referenceLog);
        var result = new List<ReferenceDiff>();

        foreach (var rel in app.Keys.Union(reference.Keys).OrderBy(r => r, StringComparer.Ordinal))
        {
            bool inApp = app.TryGetValue(rel, out var a), inRef = reference.TryGetValue(rel, out var r);
            if (inApp && inRef)
            {
                if (FileUtil.SameContent(a!, r!)) { result.Add(new(rel, ReferenceDiffKind.Same)); continue; }
                var why = ExplainChanged(rel, a!, r!, skipped, known);
                result.Add(why != null ? new(rel, ReferenceDiffKind.Known, why) : new(rel, ReferenceDiffKind.Different, "content"));
            }
            else if (inApp)
            {
                result.Add(known.Contains("skipped-existing") && IsSkipped(rel, skipped)
                    ? new(rel, ReferenceDiffKind.Known, "skipped-existing")
                    : new(rel, ReferenceDiffKind.OnlyApp));
            }
            else
            {
                result.Add(known.Contains("nexo-own-files") && !ConverterAreas.Any(rel.StartsWith)
                    ? new(rel, ReferenceDiffKind.Known, "nexo-own-files")
                    : new(rel, ReferenceDiffKind.OnlyReference));
            }
        }
        return result;
    }

    private static string? ExplainChanged(string rel, string appFile, string refFile, ISet<string> skipped, ISet<string> known)
    {
        if (rel == "converter.yml" && known.Contains("converter-yml-merged") && ConverterYmlSectionsEqual(appFile, refFile))
            return "converter-yml-merged";
        if (known.Contains("skipped-existing") && IsSkipped(rel, skipped))
            return "skipped-existing";
        if (known.Contains("load-time-item-rewrite") && rel.StartsWith("items/") && IsYaml(rel) && YamlEquivalent(appFile, refFile))
            return "load-time-item-rewrite";
        return null;
    }

    private static bool IsYaml(string rel) => rel.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase);

    /// <summary>Every top-level section of the app's converter.yml is equal in Nexo's (merged) file.</summary>
    internal static bool ConverterYmlSectionsEqual(string appFile, string refFile)
    {
        try
        {
            var a = YamlIO.Load(appFile);
            var r = YamlIO.Load(refFile);
            return a.All(kv => r.ContainsKey(kv.Key) && DeepEqual(Normalize(kv.Value), Normalize(r[kv.Key])));
        }
        catch { return false; }
    }

    internal static bool YamlEquivalent(string appFile, string refFile)
    {
        try { return DeepEqual(Normalize(YamlIO.Load(appFile)), Normalize(YamlIO.Load(refFile))); }
        catch { return false; }
    }

    /// <summary>Order-insensitive maps; a "textures" list of identical entries (no "texture" key) becomes "texture".</summary>
    private static object? Normalize(object? n)
    {
        switch (n)
        {
            case YMap m:
            {
                var d = new SortedDictionary<string, object?>(StringComparer.Ordinal);
                foreach (var kv in m) d[kv.Key] = Normalize(kv.Value);
                if (!d.ContainsKey("texture") && d.TryGetValue("textures", out var t) && t is List<object?> l && l.Count > 0
                    && l.All(x => x is string s && s == (string)l[0]!))
                {
                    d.Remove("textures");
                    d["texture"] = l[0];
                }
                return d;
            }
            case string s: return s;
            case System.Collections.IEnumerable e: return e.Cast<object?>().Select(Normalize).ToList();
            default: return n;
        }
    }

    private static bool DeepEqual(object? a, object? b)
    {
        switch (a)
        {
            case SortedDictionary<string, object?> da when b is SortedDictionary<string, object?> db:
                return da.Count == db.Count && da.All(kv => db.TryGetValue(kv.Key, out var v) && DeepEqual(kv.Value, v));
            case List<object?> la when b is List<object?> lb:
                return la.Count == lb.Count && la.Zip(lb).All(p => DeepEqual(p.First, p.Second));
            case null: return b == null;
            default: return b != null && Convert.ToString(a, System.Globalization.CultureInfo.InvariantCulture)
                                         == Convert.ToString(b, System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Paths of "Skipping copying of plugins\Nexo\converter\&lt;Plugin&gt;\x as it already exists" → "x".</summary>
    internal static HashSet<string> SkippedFiles(string log)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in SkippedRx.Matches(log))
        {
            var p = m.Groups["p"].Value.Replace('\\', '/');
            int i = p.IndexOf("/converter/", StringComparison.OrdinalIgnoreCase);
            if (i >= 0)
            {
                p = p[(i + "/converter/".Length)..];
                int slash = p.IndexOf('/');
                p = slash >= 0 ? p[(slash + 1)..] : p;   // drop the plugin folder
            }
            set.Add(p);
        }
        return set;
    }

    private static bool IsSkipped(string rel, ISet<string> skipped) => skipped.Contains(rel);

    private static Dictionary<string, string> Files(string dir, bool skipAppMetadata)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!Directory.Exists(dir)) return map;
        foreach (var f in FileUtil.WalkFiles(dir))
        {
            var rel = FileUtil.Rel(dir, f);
            if (skipAppMetadata && OutputManifest.IsAppMetadata(rel)) continue;
            map[rel] = f;
        }
        return map;
    }
}
