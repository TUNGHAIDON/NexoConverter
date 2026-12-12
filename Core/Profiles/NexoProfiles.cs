using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexoConverter.Core;

/// <summary>
/// What the app knows about one Nexo version's converter (Core/Profiles/nexo-&lt;version&gt;.json, embedded).
/// Holds no content extracted from the Nexo jar: only the SHA-256 of its converter fingerprint.
/// </summary>
public sealed class NexoVersionProfile
{
    [JsonPropertyName("nexoVersion")] public string NexoVersion { get; init; } = "";
    /// <summary><see cref="NexoJarInfo.FingerprintSha256"/> of this version's converter.</summary>
    [JsonPropertyName("converterFingerprintSha256")] public string ConverterFingerprintSha256 { get; init; } = "";
    [JsonPropertyName("converterClasses")] public int ConverterClasses { get; init; }
    /// <summary>Fixup ids that apply to this version's output (see <see cref="Fixups.Catalog"/>).</summary>
    [JsonPropertyName("fixups")] public List<string> Fixups { get; init; } = new();
    /// <summary>Server used to run this version's own converter for the reference check.</summary>
    [JsonPropertyName("reference")] public ReferenceSettings Reference { get; init; } = new();
    /// <summary>Ids of the known reference differences (see <see cref="ReferenceComparer"/>) for this version.</summary>
    [JsonPropertyName("knownDifferences")] public List<string> KnownDifferences { get; init; } = new();

    /// <summary>How to read this version's server log (see <see cref="LogAnalyzer"/>).</summary>
    [JsonPropertyName("log")] public LogSettings Log { get; init; } = new();

    public sealed class LogSettings
    {
        /// <summary>Regexes of lines where a Nexo load starts (plugin enable, /nexo reload): analysis starts at the last one.</summary>
        [JsonPropertyName("anchors")] public List<string> Anchors { get; init; } = new();
        [JsonPropertyName("patterns")] public List<LogPattern> Patterns { get; init; } = new();
    }

    /// <summary>
    /// A known Nexo log message. Named groups model / texture / item / file / atlas are looked up in the output
    /// manifest; <see cref="Args"/> lists the groups shown in the message (text key "log.&lt;id&gt;").
    /// </summary>
    public sealed class LogPattern
    {
        [JsonPropertyName("id")] public string Id { get; init; } = "";
        [JsonPropertyName("regex")] public string Regex { get; init; } = "";
        /// <summary>error | warning | info | skip (drop the line).</summary>
        [JsonPropertyName("severity")] public string Severity { get; init; } = "error";
        /// <summary>Never caused by the app's files (e.g. Nexo's own atlas).</summary>
        [JsonPropertyName("ignore")] public bool Ignore { get; init; }
        /// <summary>Nexo repairs it by itself while loading.</summary>
        [JsonPropertyName("nexoHandles")] public bool NexoHandles { get; init; }
        [JsonPropertyName("fixup")] public string? Fixup { get; init; }
        [JsonPropertyName("args")] public List<string> Args { get; init; } = new();
    }

    public sealed class ReferenceSettings
    {
        [JsonPropertyName("paperVersion")] public string PaperVersion { get; init; } = "";
        [JsonPropertyName("javaMajor")] public int JavaMajor { get; init; } = 21;
    }

    public override string ToString() => "Nexo " + NexoVersion;
}

public enum ProfileMatch
{
    /// <summary>Same converter fingerprint: the app's conversion is exact for this jar.</summary>
    Exact,
    /// <summary>Unknown converter: the closest profile (same or nearest older version) is used.</summary>
    Nearest,
}

public static class NexoProfiles
{
    private static readonly Lazy<IReadOnlyList<NexoVersionProfile>> _all = new(Load);

    /// <summary>Every embedded profile, oldest version first.</summary>
    public static IReadOnlyList<NexoVersionProfile> All => _all.Value;

    /// <summary>The version the app's converters were ported from (used when no jar is loaded).</summary>
    public static NexoVersionProfile BuiltIn => All.First(p => p.NexoVersion == NexoJarInfo.BaselineVersion);

    public static NexoVersionProfile? FindByFingerprint(string sha256) =>
        All.FirstOrDefault(p => p.ConverterFingerprintSha256.Equals(sha256, StringComparison.OrdinalIgnoreCase));

    /// <summary>Profile for a loaded jar: exact fingerprint match, else the newest profile not newer than the jar, else the oldest.</summary>
    public static (NexoVersionProfile Profile, ProfileMatch Match) Match(NexoJarInfo jar)
    {
        var exact = FindByFingerprint(jar.FingerprintSha256);
        if (exact != null) return (exact, ProfileMatch.Exact);
        var v = ParseVersion(jar.Version);
        var older = All.Where(p => ParseVersion(p.NexoVersion).CompareTo(v) <= 0).ToList();
        return (older.Count > 0 ? older[^1] : All[0], ProfileMatch.Nearest);
    }

    /// <summary>"1.19.1" / "1.20.0-SNAPSHOT" → comparable version (unparsable parts count as 0).</summary>
    public static Version ParseVersion(string s)
    {
        var parts = s.Split('-', '+')[0].Split('.').Select(p => int.TryParse(p, out var n) ? n : 0).ToList();
        while (parts.Count < 3) parts.Add(0);
        return new Version(parts[0], parts[1], parts[2]);
    }

    private static IReadOnlyList<NexoVersionProfile> Load()
    {
        var asm = typeof(NexoProfiles).Assembly;
        var list = new List<NexoVersionProfile>();
        foreach (var name in asm.GetManifestResourceNames().Where(n => n.Contains(".Profiles.nexo-") && n.EndsWith(".json")))
        {
            using var s = asm.GetManifestResourceStream(name)!;
            var p = JsonSerializer.Deserialize<NexoVersionProfile>(s, new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip })
                    ?? throw new InvalidDataException("Empty profile " + name);
            list.Add(p);
        }
        if (list.Count == 0) throw new InvalidOperationException("No Nexo profile is embedded in NexoConverter.Core");
        return list.OrderBy(p => ParseVersion(p.NexoVersion)).ToList();
    }
}
