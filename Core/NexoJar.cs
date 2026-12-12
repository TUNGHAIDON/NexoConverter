using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace NexoConverter.Core;

/// <summary>
/// Reads a Nexo plugin jar: plugin version, its default converter.yml, and the string constants of its converter
/// classes (com/nexomc/nexo/converter). Comparing those constants with the embedded Nexo 1.19.1 baseline (the
/// version this app's converters were ported from) shows whether the plugin's converter changed: new config keys,
/// paths and messages appear as added strings. The app cannot recompile Java code, so a changed converter is
/// reported, and only data (converter.yml defaults, version) is taken over automatically.
/// </summary>
public sealed class NexoJarInfo
{
    public const string BaselineVersion = "1.19.1";
    private const string ConverterPackage = "com/nexomc/nexo/converter/";

    public string Path { get; init; } = "";
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public string? ApiVersion { get; init; }
    /// <summary>The jar's default converter.yml (null if missing).</summary>
    public string? ConverterYml { get; init; }
    /// <summary>Converter class file names (without package).</summary>
    public List<string> ConverterClasses { get; init; } = new();
    public SortedSet<string> ConverterStrings { get; init; } = new(StringComparer.Ordinal);

    /// <summary>Strings found in this jar's converter but not in 1.19.1 (new keys, paths, messages).</summary>
    public List<string> AddedStrings { get; private set; } = new();
    /// <summary>Strings of 1.19.1's converter that this jar no longer has.</summary>
    public List<string> RemovedStrings { get; private set; } = new();
    public List<string> AddedClasses { get; private set; } = new();
    public List<string> RemovedClasses { get; private set; } = new();
    /// <summary>converter.yml keys added/removed compared to 1.19.1.</summary>
    public List<string> ConverterYmlChanges { get; private set; } = new();

    /// <summary>
    /// Converter changes can always be detected: every profile stores the SHA-256 of its converter fingerprint.
    /// Listing WHICH strings changed needs the detailed fingerprint (<see cref="HasDetailedBaseline"/>), which is
    /// extracted from the proprietary Nexo jar and therefore only embedded in local builds.
    /// </summary>
    public static bool CanCompare => true;

    /// <summary>The profile whose converter fingerprint equals this jar's (null: a converter the app does not know).</summary>
    public NexoVersionProfile? MatchingProfile => NexoProfiles.FindByFingerprint(FingerprintSha256);

    /// <summary>True when this jar's converter is one the app has a profile for (byte-for-byte same logic).</summary>
    public bool ConverterUnchanged => MatchingProfile != null;

    public static NexoJarInfo Read(string jarPath)
    {
        using var zip = ZipFile.OpenRead(jarPath);
        string? desc = ReadText(zip, "paper-plugin.yml") ?? ReadText(zip, "plugin.yml");
        if (desc == null) throw new InvalidDataException("Not a Bukkit/Paper plugin jar (no plugin.yml)");
        string name = Field(desc, "name") ?? "";
        if (!name.Equals("Nexo", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"This jar is the plugin '{name}', not Nexo");

        var classes = new List<string>();
        var strings = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var e in zip.Entries)
        {
            if (!e.FullName.StartsWith(ConverterPackage, StringComparison.Ordinal) || !e.FullName.EndsWith(".class")) continue;
            classes.Add(e.FullName[ConverterPackage.Length..]);
            using var s = e.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            foreach (var str in ClassConstants.Utf8(ms.ToArray()))
                if (IsInteresting(str)) strings.Add(str);
        }
        classes.Sort(StringComparer.Ordinal);

        var info = new NexoJarInfo
        {
            Path = jarPath, Name = name, Version = Field(desc, "version") ?? "?", ApiVersion = Field(desc, "api-version"),
            ConverterYml = ReadText(zip, "converter.yml"), ConverterClasses = classes, ConverterStrings = strings,
        };
        info.CompareWithBaseline();
        return info;
    }

    private void CompareWithBaseline()
    {
        var (bClasses, bStrings) = Baseline.Value;
        // without the detailed baseline the lists stay empty (the change itself is still known from the hash)
        if (!HasDetailedBaseline) bClasses = new HashSet<string>(ConverterClasses, StringComparer.Ordinal);
        if (!HasDetailedBaseline) bStrings = new HashSet<string>(ConverterStrings, StringComparer.Ordinal);
        AddedClasses = ConverterClasses.Where(c => !bClasses.Contains(c)).ToList();
        RemovedClasses = bClasses.Where(c => !ConverterClasses.Contains(c)).ToList();
        AddedStrings = ConverterStrings.Where(s => !bStrings.Contains(s)).ToList();
        RemovedStrings = bStrings.Where(s => !ConverterStrings.Contains(s)).OrderBy(s => s, StringComparer.Ordinal).ToList();
        if (ConverterYml != null)
        {
            var now = YamlKeys(ConverterYml);
            var was = YamlKeys(BaselineConverterYml);
            ConverterYmlChanges = now.Where(k => !was.Contains(k)).Select(k => "+ " + k)
                .Concat(was.Where(k => !now.Contains(k)).Select(k => "- " + k)).ToList();
        }
    }

    /// <summary>Kotlin/JVM noise (descriptors, internal names, intrinsics) is ignored; keys, paths and messages remain.</summary>
    private static bool IsInteresting(string s)
    {
        if (s.Length < 2 || s.Length > 300) return false;
        if (s.StartsWith('(') || s.StartsWith('L') && s.EndsWith(';') || s.StartsWith('[')) return false;  // descriptors
        if (s.Contains("kotlin/") || s.Contains("java/") || s.Contains("com/nexomc/") || s.Contains("org/bukkit/")
            || s.Contains("net/kyori/") || s.Contains("io/papermc/")) return false;
        if (s is "Code" or "LineNumberTable" or "LocalVariableTable" or "StackMapTable" or "SourceFile" or "InnerClasses"
            or "RuntimeVisibleAnnotations" or "RuntimeInvisibleParameterAnnotations" or "RuntimeInvisibleAnnotations"
            or "Signature" or "EnclosingMethod" or "Exceptions" or "NestMembers" or "NestHost" or "BootstrapMethods"
            or "MethodParameters" or "ConstantValue" or "SourceDebugExtension" or "Deprecated" or "Synthetic" or "this") return false;
        if (s.StartsWith("$i$") || s.StartsWith("$this") || s.StartsWith("access$") || s.StartsWith("<")) return false;
        if (s.EndsWith(".kt")) return false;
        if (Regex.IsMatch(s, "^-?[0-9]+$")) return false;   // build ids / hashes
        if (s.StartsWith("SMAP")) return false;
        // local/field/method identifiers in lowerCamelCase without any separator are code, not data
        if (Regex.IsMatch(s, "^[a-z][A-Za-z0-9]*\\$?[A-Za-z0-9]*$") && Regex.IsMatch(s, "[A-Z]")) return false;
        return true;
    }

    private static HashSet<string> YamlKeys(string yml)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var stack = new List<(int indent, string key)>();
        foreach (var raw in yml.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var t = line.TrimStart();
            if (t.Length == 0 || t.StartsWith('#') || t.StartsWith('-')) continue;
            int colon = t.IndexOf(':');
            if (colon <= 0) continue;
            int indent = line.Length - t.Length;
            while (stack.Count > 0 && stack[^1].indent >= indent) stack.RemoveAt(stack.Count - 1);
            stack.Add((indent, t[..colon].Trim()));
            keys.Add(string.Join('.', stack.Select(x => x.key)));
        }
        return keys;
    }

    private static string? ReadText(ZipArchive zip, string entry)
    {
        var e = zip.GetEntry(entry);
        if (e == null) return null;
        using var r = new StreamReader(e.Open(), Encoding.UTF8);
        return r.ReadToEnd();
    }

    private static string? Field(string yml, string key)
    {
        var m = Regex.Match(yml, "^" + Regex.Escape(key) + @":\s*['""]?([^'""\r\n#]+?)['""]?\s*(#.*)?$", RegexOptions.Multiline);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    // ---------------------------------------------------------------- baseline (Nexo 1.19.1)

    /// <summary>Default converter.yml shipped in Nexo 1.19.1.</summary>
    public const string BaselineConverterYml =
        "oraxenConverter:\n  convertItems: true\n  convertResourcePack: true\n  convertSettings: true\n  convertFurnitureOnLoad: true\n\n" +
        "itemsadderConverter:\n  convertItems: true\n  convertResourcePack: true\n  convertFurnitureOnLoad: true\n  changedItemIds: {}\n\n" +
        "nexoConverter:\n  furnitureConverter: []\n";

    private static readonly Lazy<(HashSet<string> classes, HashSet<string> strings)> Baseline = new(LoadBaseline);

    /// <summary>Embedded resource "nexo-1.19.1-converter.txt": lines "class:&lt;name&gt;" and "str:&lt;escaped&gt;".</summary>
    private static (HashSet<string>, HashSet<string>) LoadBaseline()
    {
        var classes = new HashSet<string>(StringComparer.Ordinal);
        var strings = new HashSet<string>(StringComparer.Ordinal);
        var asm = typeof(NexoJarInfo).Assembly;
        var res = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("nexo-1.19.1-converter.txt"));
        if (res == null) return (classes, strings);
        using var r = new StreamReader(asm.GetManifestResourceStream(res)!, Encoding.UTF8);
        string? line;
        while ((line = r.ReadLine()) != null)
        {
            if (line.StartsWith("class:")) classes.Add(line[6..]);
            else if (line.StartsWith("str:")) strings.Add(Unescape(line[4..]));
        }
        return (classes, strings);
    }

    /// <summary>Writes the baseline file format for this jar (used to regenerate the embedded resource).</summary>
    public string ToBaselineText() =>
        "# Nexo " + Version + " converter fingerprint (class names + string constants)\n" + FingerprintBody(ConverterClasses, ConverterStrings);

    private static string FingerprintBody(IEnumerable<string> classes, IEnumerable<string> strings)
    {
        var sb = new StringBuilder();
        foreach (var c in classes.OrderBy(c => c, StringComparer.Ordinal)) sb.Append("class:").Append(c).Append('\n');
        foreach (var s in strings.OrderBy(s => s, StringComparer.Ordinal)) sb.Append("str:").Append(Escape(s)).Append('\n');
        return sb.ToString();
    }

    /// <summary>
    /// SHA-256 (hex, lower case) of the converter fingerprint (class names + string constants, version-independent).
    /// Equal hashes = same converter logic. Profiles store only this hash, never the extracted strings.
    /// </summary>
    public string FingerprintSha256 => Sha256Hex(FingerprintBody(ConverterClasses, ConverterStrings));

    internal static string Sha256Hex(string text) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>The detailed 1.19.1 fingerprint is embedded (local builds only): changed strings can be listed.</summary>
    public static bool HasDetailedBaseline => Baseline.Value.classes.Count > 0;

    public static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\n", "\\n").Replace("\r", "\\r");
    private static string Unescape(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\' && i + 1 < s.Length)
            {
                char n = s[++i];
                sb.Append(n switch { 'n' => '\n', 'r' => '\r', _ => n });
            }
            else sb.Append(s[i]);
        }
        return sb.ToString();
    }
}

/// <summary>Active Nexo plugin profile: built-in 1.19.1 or a jar the user imported.</summary>
public static class NexoProfile
{
    /// <summary>Version shown in the UI and used in messages.</summary>
    public static string Version { get; private set; } = NexoJarInfo.BaselineVersion;
    /// <summary>converter.yml defaults used when the output has none yet.</summary>
    public static string ConverterYmlTemplate { get; private set; } = NexoJarInfo.BaselineConverterYml;
    public static NexoJarInfo? Jar { get; private set; }
    /// <summary>Profile of the loaded jar (or the built-in one): decides which fixups apply.</summary>
    public static NexoVersionProfile Active { get; private set; } = NexoProfiles.BuiltIn;
    /// <summary>Exact: the jar's converter is one the app knows; Nearest: unknown converter, closest profile used.</summary>
    public static ProfileMatch ActiveMatch { get; private set; } = ProfileMatch.Exact;

    public static void Use(NexoJarInfo? jar)
    {
        Jar = jar;
        Version = jar?.Version ?? NexoJarInfo.BaselineVersion;
        ConverterYmlTemplate = jar?.ConverterYml ?? NexoJarInfo.BaselineConverterYml;
        (Active, ActiveMatch) = jar != null ? NexoProfiles.Match(jar) : (NexoProfiles.BuiltIn, ProfileMatch.Exact);
    }
}

/// <summary>Minimal Java class-file reader: returns the CONSTANT_Utf8 entries that are String literals or names.</summary>
internal static class ClassConstants
{
    public static IEnumerable<string> Utf8(byte[] b)
    {
        var list = new List<string>();
        if (b.Length < 10 || b[0] != 0xCA || b[1] != 0xFE || b[2] != 0xBA || b[3] != 0xBE) return list;
        int count = (b[8] << 8) | b[9];
        int p = 10;
        var utf8 = new Dictionary<int, string>();
        var stringRefs = new HashSet<int>();
        try
        {
            for (int i = 1; i < count; i++)
            {
                byte tag = b[p++];
                switch (tag)
                {
                    case 1:
                        int len = (b[p] << 8) | b[p + 1]; p += 2;
                        utf8[i] = DecodeModifiedUtf8(b, p, len); p += len; break;
                    case 8: stringRefs.Add((b[p] << 8) | b[p + 1]); p += 2; break;      // CONSTANT_String
                    case 7: case 16: case 19: case 20: p += 2; break;                  // Class, MethodType, Module, Package
                    case 15: p += 3; break;                                            // MethodHandle
                    case 3: case 4: case 9: case 10: case 11: case 12: case 17: case 18: p += 4; break;
                    case 5: case 6: p += 8; i++; break;                                 // Long/Double take two slots
                    default: return list;
                }
            }
        }
        catch (IndexOutOfRangeException) { return list; }
        // String literals are the behaviour-relevant data (YAML keys, paths, messages)
        foreach (var r in stringRefs) if (utf8.TryGetValue(r, out var s)) list.Add(s);
        return list;
    }

    private static string DecodeModifiedUtf8(byte[] b, int p, int len)
    {
        var sb = new StringBuilder(len);
        int end = p + len;
        while (p < end)
        {
            int c = b[p++];
            if (c < 0x80) sb.Append((char)c);
            else if ((c & 0xE0) == 0xC0 && p < end) sb.Append((char)(((c & 0x1F) << 6) | (b[p++] & 0x3F)));
            else if ((c & 0xF0) == 0xE0 && p + 1 < end) { sb.Append((char)(((c & 0x0F) << 12) | ((b[p] & 0x3F) << 6) | (b[p + 1] & 0x3F))); p += 2; }
        }
        return sb.ToString();
    }
}
