using System.Globalization;
using System.Numerics;
using System.Text;
using NexoConverter.Core;

namespace NexoConverter.ItemsAdder;

/// <summary>Small Java-compatible helpers used by the ItemsAdder port.</summary>
internal static class IaUtil
{
    /// <summary>Java toUpperCase(Locale.ROOT).</summary>
    internal static string Upper(string s) => s.ToUpperInvariant();
    /// <summary>Java toLowerCase(Locale.ROOT).</summary>
    internal static string Lower(string s) => s.ToLowerInvariant();

    internal static string PrependIfMissing(string s, string p) => s.StartsWith(p, StringComparison.Ordinal) ? s : p + s;
    internal static string RemoveSuffix(string s, string suf) => s.EndsWith(suf, StringComparison.Ordinal) ? s[..^suf.Length] : s;
    internal static string RemovePrefix(string s, string pre) => s.StartsWith(pre, StringComparison.Ordinal) ? s[pre.Length..] : s;
    internal static string SubstringBefore(string s, string d) { int i = s.IndexOf(d, StringComparison.Ordinal); return i < 0 ? s : s[..i]; }
    internal static string SubstringAfter(string s, string d) { int i = s.IndexOf(d, StringComparison.Ordinal); return i < 0 ? s : s[(i + d.Length)..]; }

    /// <summary>Java String.valueOf for a YAML value (containers printed like Java's AbstractMap/AbstractCollection.toString).</summary>
    internal static string JavaString(object? o) => o switch
    {
        null => "null",
        YMap m => "{" + string.Join(", ", m.Select(kv => kv.Key + "=" + JavaString(kv.Value))) + "}",
        List<object?> l => "[" + string.Join(", ", l.Select(JavaString)) + "]",
        _ => Nodes.Str(o) ?? "null",
    };

    /// <summary>new BigDecimal(d).setScale(2, RoundingMode.HALF_EVEN).doubleValue(), computed exactly.</summary>
    internal static double RoundHalfEven2(double d)
    {
        if (double.IsNaN(d) || double.IsInfinity(d)) throw new FormatException("Infinite or NaN");   // BigDecimal(double) throws
        if (d == 0) return 0.0;
        long bits = BitConverter.DoubleToInt64Bits(d);
        bool neg = bits < 0;
        int exp = (int)((bits >> 52) & 0x7FF);
        long mant = bits & 0xFFFFFFFFFFFFFL;
        if (exp == 0) exp = 1; else mant |= 1L << 52;
        exp -= 1075;                                  // value = mant * 2^exp
        BigInteger num = new BigInteger(mant) * 100;
        BigInteger q;
        if (exp >= 0) q = num << exp;
        else
        {
            BigInteger den = BigInteger.One << -exp;
            q = BigInteger.DivRem(num, den, out var r);
            int cmp = (r * 2).CompareTo(den);
            if (cmp > 0 || (cmp == 0 && !q.IsEven)) q += 1;
        }
        if (neg) q = -q;
        // BigDecimal.doubleValue is correctly rounded; so is double.Parse
        return double.Parse(q.ToString(CultureInfo.InvariantCulture) + "E-2", NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    // =====================================================================================================
    // Minimal lenient JSON reader (Gson JsonParser.parseString semantics for the subset IA nbt strings use)
    // =====================================================================================================

    internal enum JKind { Object, Array, Null, Bool, String, Number }

    internal sealed class JValue
    {
        public JKind Kind;
        public bool Bool;
        public string? Text;                         // string value or number literal
        public List<KeyValuePair<string, JValue>>? Members;
    }

    /// <summary>Parses like Gson's lenient JsonParser.parseString. Throws FormatException on malformed input.</summary>
    internal static JValue ParseJsonLenient(string s)
    {
        var p = new JsonReader(s);
        p.SkipWs();
        if (p.AtEnd) return new JValue { Kind = JKind.Null };     // empty document -> JsonNull
        var v = p.ReadValue();
        if (v.Kind != JKind.Null)
        {
            p.SkipWs();
            if (!p.AtEnd) throw new FormatException("Did not consume the entire document.");
        }
        return v;
    }

    private sealed class JsonReader
    {
        private readonly string _s;
        private int _i;
        public JsonReader(string s) { _s = s; }
        public bool AtEnd => _i >= _s.Length;

        public void SkipWs()
        {
            while (_i < _s.Length)
            {
                char c = _s[_i];
                if (c is ' ' or '\t' or '\n' or '\r') { _i++; continue; }
                if (c == '#') { SkipLine(); continue; }
                if (c == '/' && _i + 1 < _s.Length)
                {
                    if (_s[_i + 1] == '/') { SkipLine(); continue; }
                    if (_s[_i + 1] == '*')
                    {
                        int e = _s.IndexOf("*/", _i + 2, StringComparison.Ordinal);
                        if (e < 0) throw new FormatException("Unterminated comment");
                        _i = e + 2; continue;
                    }
                }
                break;
            }
        }

        private void SkipLine()
        {
            while (_i < _s.Length && _s[_i] != '\n' && _s[_i] != '\r') _i++;
        }

        private char Peek() { SkipWs(); if (AtEnd) throw new FormatException("End of input"); return _s[_i]; }

        public JValue ReadValue()
        {
            char c = Peek();
            switch (c)
            {
                case '{': _i++; return ReadObject();
                case '[': _i++; return ReadArray();
                case '"': case '\'': _i++; return new JValue { Kind = JKind.String, Text = ReadQuoted(c) };
            }
            string lit = ReadLiteral();
            if (lit.Length == 0) throw new FormatException("Expected value at " + _i);
            if (IsKeyword(lit, "true")) return new JValue { Kind = JKind.Bool, Bool = true };
            if (IsKeyword(lit, "false")) return new JValue { Kind = JKind.Bool, Bool = false };
            if (IsKeyword(lit, "null")) return new JValue { Kind = JKind.Null };
            if (IsJsonNumber(lit)) return new JValue { Kind = JKind.Number, Text = lit };
            return new JValue { Kind = JKind.String, Text = lit };
        }

        private static bool IsKeyword(string lit, string kw) => lit.Length == kw.Length && string.Equals(lit, kw, StringComparison.OrdinalIgnoreCase)
            && lit.Zip(kw).All(t => t.First == t.Second || t.First == char.ToUpperInvariant(t.Second));

        /// <summary>Gson peekNumber: -?(0|[1-9]digits)(.digits)?([eE][+-]?digits)?</summary>
        private static bool IsJsonNumber(string s)
        {
            int i = 0;
            if (i < s.Length && s[i] == '-') i++;
            if (i >= s.Length || !char.IsAsciiDigit(s[i])) return false;
            if (s[i] == '0') { i++; if (i < s.Length && char.IsAsciiDigit(s[i])) return false; }
            else while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
            if (i < s.Length && s[i] == '.')
            {
                i++;
                if (i >= s.Length || !char.IsAsciiDigit(s[i])) return false;
                while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
            }
            if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
            {
                i++;
                if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
                if (i >= s.Length || !char.IsAsciiDigit(s[i])) return false;
                while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
            }
            return i == s.Length;
        }

        private static bool IsLiteralChar(char c) => c switch
        {
            '/' or '\\' or ';' or '#' or '=' or '{' or '}' or '[' or ']' or ':' or ',' or ' ' or '\t' or '\f' or '\r' or '\n' or '"' or '\'' => false,
            _ => true,
        };

        private string ReadLiteral()
        {
            int st = _i;
            while (_i < _s.Length && IsLiteralChar(_s[_i])) _i++;
            return _s[st.._i];
        }

        private string ReadQuoted(char q)
        {
            var sb = new StringBuilder();
            while (true)
            {
                if (_i >= _s.Length) throw new FormatException("Unterminated string");
                char c = _s[_i++];
                if (c == q) return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (_i >= _s.Length) throw new FormatException("Unterminated escape");
                char e = _s[_i++];
                switch (e)
                {
                    case 'u':
                        if (_i + 4 > _s.Length) throw new FormatException("Unterminated escape");
                        sb.Append((char)int.Parse(_s.AsSpan(_i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        _i += 4; break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 'f': sb.Append('\f'); break;
                    case '\n': case '\'': case '"': case '\\': case '/': sb.Append(e); break;
                    default: throw new FormatException("Invalid escape sequence");
                }
            }
        }

        private string ReadName()
        {
            char c = Peek();
            if (c == '"' || c == '\'') { _i++; return ReadQuoted(c); }
            string lit = ReadLiteral();
            if (lit.Length == 0) throw new FormatException("Expected name at " + _i);
            return lit;
        }

        private JValue ReadObject()
        {
            var members = new List<KeyValuePair<string, JValue>>();
            if (Peek() == '}') { _i++; return new JValue { Kind = JKind.Object, Members = members }; }
            while (true)
            {
                string name = ReadName();
                char sep = Peek();
                if (sep == ':') _i++;
                else if (sep == '=') { _i++; if (_i < _s.Length && _s[_i] == '>') _i++; }
                else throw new FormatException("Expected ':' at " + _i);
                var v = ReadValue();
                int idx = members.FindIndex(m => m.Key == name);
                if (idx >= 0) members[idx] = new KeyValuePair<string, JValue>(name, v);
                else members.Add(new KeyValuePair<string, JValue>(name, v));
                char c = Peek();
                if (c == '}') { _i++; break; }
                if (c == ',' || c == ';') { _i++; continue; }
                throw new FormatException("Unterminated object at " + _i);
            }
            return new JValue { Kind = JKind.Object, Members = members };
        }

        private JValue ReadArray()
        {
            if (Peek() == ']') { _i++; return new JValue { Kind = JKind.Array }; }
            while (true)
            {
                ReadValue();
                char c = Peek();
                if (c == ']') { _i++; break; }
                if (c == ',' || c == ';') { _i++; continue; }
                throw new FormatException("Unterminated array at " + _i);
            }
            return new JValue { Kind = JKind.Array };
        }
    }
}
