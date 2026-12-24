using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace NexoConverter.Core;

/// <summary>
/// YAML load/save that mimics Nexo (Configurate / SnakeYAML, YAML 1.1 resolver):
/// block style, 2-space indent, sequences not indented under their key, comments dropped,
/// insertion order kept, doubles written with Java Double.toString.
/// Mappings -> <see cref="YMap"/>, sequences -> List&lt;object?&gt;, scalars -> string/bool/int/long/BigInteger/double/null.
/// </summary>
public static class YamlIO
{
    // ---------------------------------------------------------------- resolver (SnakeYAML 1.1 Resolver)
    private static readonly Regex BoolRx = new(@"^(?:yes|Yes|YES|no|No|NO|true|True|TRUE|false|False|FALSE|on|On|ON|off|Off|OFF)$", RegexOptions.Compiled);
    private static readonly Regex IntRx = new(@"^(?:[-+]?0b[0-1_]+|[-+]?0[0-7_]+|[-+]?(?:0|[1-9][0-9_]*)|[-+]?0x[0-9a-fA-F_]+|[-+]?[1-9][0-9_]*(?::[0-5]?[0-9])+)$", RegexOptions.Compiled);
    private static readonly Regex FloatRx = new(@"^(?:[-+]?(?:[0-9][0-9_]*)?\.[0-9_]*(?:[eE][-+]?[0-9]+)?|[-+]?[0-9][0-9_]*(?:[eE][-+]?[0-9]+)|[-+]?[0-9][0-9_]*(?::[0-5]?[0-9])+\.[0-9_]*|[-+]?\.(?:inf|Inf|INF)|\.(?:nan|NaN|NAN))$", RegexOptions.Compiled);
    private static readonly Regex NullRx = new(@"^(?:~|null|Null|NULL|)$", RegexOptions.Compiled);

    /// <summary>Resolves a plain scalar like SnakeYAML's implicit resolver.</summary>
    public static object? ResolvePlain(string s)
    {
        if (NullRx.IsMatch(s)) return null;
        if (BoolRx.IsMatch(s))
        {
            char c = char.ToLowerInvariant(s[0]);
            return c == 't' || c == 'y' || (c == 'o' && s.Length == 2);
        }
        if (IntRx.IsMatch(s)) return ParseInt(s) ?? (object)s;
        if (FloatRx.IsMatch(s) && s != ".") return ParseFloat(s) ?? (object)s;
        return s;
    }

    private static object? ParseInt(string s)
    {
        try
        {
            string v = s.Replace("_", "");
            int sign = 1;
            if (v.StartsWith('-')) { sign = -1; v = v[1..]; } else if (v.StartsWith('+')) v = v[1..];
            BigInteger n;
            if (v.Contains(':'))
            {
                n = 0;
                foreach (var part in v.Split(':')) n = n * 60 + BigInteger.Parse(part, CultureInfo.InvariantCulture);
            }
            else if (v.StartsWith("0b")) { n = 0; foreach (char ch in v[2..]) n = n * 2 + (ch - '0'); }
            else if (v.StartsWith("0x")) n = BigInteger.Parse("0" + v[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            else if (v.Length > 1 && v.StartsWith('0')) { n = 0; foreach (char ch in v[1..]) n = n * 8 + (ch - '0'); }
            else n = BigInteger.Parse(v, CultureInfo.InvariantCulture);
            n *= sign;
            if (n >= int.MinValue && n <= int.MaxValue) return (int)n;
            if (n >= long.MinValue && n <= long.MaxValue) return (long)n;
            return n;
        }
        catch { return null; }
    }

    private static object? ParseFloat(string s)
    {
        string v = s.Replace("_", "");
        string low = v.ToLowerInvariant();
        if (low.EndsWith(".inf")) return v.StartsWith('-') ? double.NegativeInfinity : double.PositiveInfinity;
        if (low == ".nan") return double.NaN;
        if (v.Contains(':'))
        {
            int sign = v.StartsWith('-') ? -1 : 1;
            v = v.TrimStart('-', '+');
            double val = 0;
            foreach (var part in v.Split(':')) val = val * 60 + double.Parse(part, CultureInfo.InvariantCulture);
            return sign * val;
        }
        return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    // ---------------------------------------------------------------- load
    public static YMap Parse(string text)
    {
        if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
        var stream = new YamlStream();
        using (var reader = new StringReader(text)) stream.Load(reader);
        if (stream.Documents.Count == 0) return new YMap();
        var root = stream.Documents[0].RootNode;
        var o = Convert(root);
        if (o == null) return new YMap();
        if (o is YMap m) return m;
        throw new InvalidDataException("YAML root is not a mapping");
    }

    public static YMap Load(string path)
    {
        if (!File.Exists(path)) return new YMap();
        return Parse(File.ReadAllText(path, Encoding.UTF8));
    }

    private static object? Convert(YamlNode node)
    {
        // a self-referencing alias would overflow the stack, which cannot be caught; this throws instead
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        switch (node)
        {
            case YamlScalarNode sc:
            {
                string v = sc.Value ?? "";
                string? tag = sc.Tag.IsEmpty ? null : sc.Tag.Value;
                if (tag != null)
                {
                    if (tag.EndsWith(":str")) return v;
                    if (tag.EndsWith(":int")) return ParseInt(v) ?? (object)v;
                    if (tag.EndsWith(":float")) return ParseFloat(v) ?? (object)v;
                    if (tag.EndsWith(":bool")) return ResolvePlain(v) is bool b ? b : v;
                    if (tag.EndsWith(":null")) return null;
                }
                return sc.Style == ScalarStyle.Plain ? ResolvePlain(v) : v;
            }
            case YamlSequenceNode seq:
                return seq.Children.Select(Convert).ToList();
            case YamlMappingNode map:
            {
                var m = new YMap();
                var merges = new List<YMap>();
                foreach (var kv in map.Children)
                {
                    if (kv.Key is YamlScalarNode ks && ks.Value == "<<" && ks.Style == ScalarStyle.Plain)
                    {
                        var mv = Convert(kv.Value);
                        if (mv is YMap mm) merges.Add(mm);
                        else if (mv is List<object?> ml) merges.AddRange(ml.OfType<YMap>());
                        continue;
                    }
                    string key = KeyString(Convert(kv.Key));
                    m[key] = Convert(kv.Value);
                }
                foreach (var mm in merges)
                    foreach (var kv in mm) if (!m.ContainsKey(kv.Key)) m[kv.Key] = Nodes.DeepCopy(kv.Value);
                return m;
            }
            default:
                return null;
        }
    }

    private static string KeyString(object? k) => k switch
    {
        null => "null",
        bool b => b ? "true" : "false",
        double d => JavaFormat.Double(d),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => k.ToString() ?? "",
    };

    // ---------------------------------------------------------------- dump
    public static string Dump(YMap? map)
    {
        if (map == null || map.Count == 0) return "{}\n";
        var sb = new StringBuilder();
        WriteMap(sb, map, 0, false);
        return sb.ToString();
    }

    public static void Save(YMap map, string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, Dump(map), new UTF8Encoding(false));
    }

    private static bool IsEmptyCollection(object? v) => v is YMap { Count: 0 } || v is List<object?> { Count: 0 };

    /// <summary>Writes map entries. If firstInline, the first entry continues the current line (after "- ").</summary>
    private static void WriteMap(StringBuilder sb, YMap map, int indent, bool firstInline)
    {
        bool first = true;
        foreach (var kv in map)
        {
            if (!(first && firstInline)) sb.Append(' ', indent);
            first = false;
            sb.Append(Scalar(kv.Key)).Append(':');
            WriteValueAfterKey(sb, kv.Value, indent);
        }
    }

    private static void WriteValueAfterKey(StringBuilder sb, object? v, int indent)
    {
        switch (v)
        {
            case YMap m when m.Count > 0:
                sb.Append('\n');
                WriteMap(sb, m, indent + 2, false);
                break;
            case List<object?> l when l.Count > 0:
                sb.Append('\n');
                WriteList(sb, l, indent, false);
                break;
            case string s when TryLiteralBlock(s, indent + 2, out var block):
                sb.Append(' ').Append(block);
                break;
            default:
                sb.Append(' ').Append(Inline(v)).Append('\n');
                break;
        }
    }

    /// <summary>
    /// SnakeYAML (BLOCK flow style) writes multi-line strings as literal blocks: "|-" (no trailing newline),
    /// "|" (one) or "|+" (several). Falls back to quoting where SnakeYAML would (special chars, space before a
    /// line break, trailing spaces, lines starting with a space).
    /// Returns the header plus content lines, each terminated with '\n'.
    /// </summary>
    private static bool TryLiteralBlock(string s, int contentIndent, out string block)
    {
        block = "";
        if (!s.Contains('\n')) return false;
        foreach (char c in s)
        {
            if (c == '\n' || c == '\t') continue;
            if (char.IsControl(c) || c == '\uFEFF' || c == '\u0085' || c == '\u2028' || c == '\u2029') return false;
        }
        if (s.Contains(" \n") || s.EndsWith(' ') || s.StartsWith(' ') || s.Contains("\n ") || s.StartsWith('\n')) return false;

        string body = s.TrimEnd('\n');
        int trailing = s.Length - body.Length;
        string chomp = trailing == 0 ? "-" : trailing == 1 ? "" : "+";
        var sb = new StringBuilder("|").Append(chomp).Append('\n');
        foreach (var line in body.Split('\n'))
        {
            if (line.Length > 0) sb.Append(' ', contentIndent).Append(line);
            sb.Append('\n');
        }
        for (int i = 1; i < trailing; i++) sb.Append('\n');
        block = sb.ToString();
        return true;
    }

    private static void WriteList(StringBuilder sb, List<object?> list, int indent, bool firstInline)
    {
        bool first = true;
        foreach (var item in list)
        {
            if (!(first && firstInline)) sb.Append(' ', indent);
            first = false;
            sb.Append("- ");
            switch (item)
            {
                case YMap m when m.Count > 0:
                    WriteMap(sb, m, indent + 2, true);
                    break;
                case List<object?> l when l.Count > 0:
                    WriteList(sb, l, indent + 2, true);
                    break;
                case string s when TryLiteralBlock(s, indent + 2, out var block):
                    sb.Append(block);
                    break;
                default:
                    sb.Append(Inline(item)).Append('\n');
                    break;
            }
        }
    }

    private static string Inline(object? v) => v switch
    {
        null => "null",
        YMap => "{}",
        List<object?> => "[]",
        bool b => b ? "true" : "false",
        double d => double.IsNaN(d) ? ".NaN" : double.IsInfinity(d) ? (d > 0 ? ".inf" : "-.inf") : JavaFormat.Double(d),
        float f => JavaFormat.Float(f),
        int or long or BigInteger or short or byte => ((IFormattable)v).ToString(null, CultureInfo.InvariantCulture),
        decimal m => JavaFormat.Double((double)m),
        string s => Scalar(s),
        _ => Scalar(System.Convert.ToString(v, CultureInfo.InvariantCulture) ?? ""),
    };

    /// <summary>Emits a string scalar: plain when SnakeYAML would, else single-quoted, else double-quoted.</summary>
    public static string Scalar(string s)
    {
        if (NeedsDoubleQuotes(s)) return DoubleQuoted(s);
        if (CanBePlain(s)) return s;
        return "'" + s.Replace("'", "''") + "'";
    }

    private static bool NeedsDoubleQuotes(string s)
    {
        foreach (char c in s)
        {
            if (c == '\n' || c == '\r' || c == '\t') return true;
            if (char.IsControl(c) || c == '\uFEFF' || c == '\u0085' || c == '\u2028' || c == '\u2029') return true;
        }
        return false;
    }

    private static bool CanBePlain(string s)
    {
        if (s.Length == 0) return false;
        if (ResolvePlain(s) is not string) return false;               // would be read back as bool/number/null
        if (char.IsWhiteSpace(s[0]) || char.IsWhiteSpace(s[^1])) return false;
        char c0 = s[0];
        if ("#,[]{}&*!|>'\"%@`".IndexOf(c0) >= 0) return false;
        if ((c0 == '-' || c0 == '?' || c0 == ':') && (s.Length == 1 || s[1] == ' ')) return false;
        if (s.StartsWith("---") || s.StartsWith("...")) return false;
        if (s.Contains(": ") || s.Contains(" #") || s.EndsWith(':')) return false;
        return true;
    }

    private static string DoubleQuoted(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (char.IsControl(c) || c == '\uFEFF' || c == '\u0085' || c == '\u2028' || c == '\u2029')
                        sb.Append("\\u").Append(((int)c).ToString("X4"));
                    else sb.Append(c);
                    break;
            }
        }
        return sb.Append('"').ToString();
    }
}
