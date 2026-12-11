using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NexoConverter.Oraxen;

/// <summary>
/// Best-effort port of Nexo's legacy-colour handling used for <c>itemname</c> (port of the Java app's
/// oraxen/LegacyText.java): <c>AdventureUtils.containsLegacyCodes</c> plus a § legacy serializer
/// (hex colors, unusual repeated-x hex format) followed by MiniMessage serialisation.
/// Only § codes are parsed; &amp; codes pass through as plain text. Existing MiniMessage tags are kept verbatim.
/// </summary>
internal static class LegacyText
{
    // Java \w is ASCII-only by default
    private static readonly Regex Legacy = new("[&§][a-zA-Z0-9_]", RegexOptions.CultureInvariant);

    private static readonly string[] Colors =
    {
        "black", "dark_blue", "dark_green", "dark_aqua", "dark_red", "dark_purple", "gold", "gray",
        "dark_gray", "blue", "green", "aqua", "red", "light_purple", "yellow", "white",
    };

    /// <summary>AdventureUtils.containsLegacyCodes: regex <c>[&amp;§]\w</c>, containsMatchIn.</summary>
    public static bool ContainsLegacyCodes(string? s) => s != null && Legacy.IsMatch(s);

    private sealed class Style
    {
        public string? Color; // MiniMessage tag name, e.g. "red" or "#a1b2c3"; null = none
        public readonly List<string> Decorations = new(); // insertion-ordered set

        public Style Copy()
        {
            var s = new Style { Color = Color };
            s.Decorations.AddRange(Decorations);
            return s;
        }

        public void AddDecoration(string d) { if (!Decorations.Contains(d)) Decorations.Add(d); }

        public List<string> Tags()
        {
            var t = new List<string>();
            if (Color != null) t.Add(Color);
            t.AddRange(Decorations);
            return t;
        }

        public bool SameAs(Style o) =>
            Color == o.Color && Decorations.Count == o.Decorations.Count && Decorations.All(o.Decorations.Contains);
    }

    /// <summary>Java Character.digit(c, 16).</summary>
    private static int Digit16(char c)
    {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        if (c >= 'Ａ' && c <= 'Ｆ') return c - 'Ａ' + 10; // fullwidth A-F
        if (c >= 'ａ' && c <= 'ｆ') return c - 'ａ' + 10; // fullwidth a-f
        if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.DecimalDigitNumber)
        {
            int v = CharUnicodeInfo.GetDecimalDigitValue(c);
            return v is >= 0 and <= 9 ? v : -1;
        }
        return -1;
    }

    private static bool IsHex(char c) => Digit16(c) >= 0;

    private static string Lower(string s) => s.ToLowerInvariant();
    private static char Lower(char c) => char.ToLowerInvariant(c);

    /// <summary>Converts §-legacy formatting to MiniMessage.</summary>
    public static string? ToMiniMessage(string? input)
    {
        if (input == null || input.IndexOf('§') < 0) return input;
        var styles = new List<Style>();
        var texts = new List<string>();
        var cur = new Style();
        var buf = new StringBuilder();
        int i = 0, n = input.Length;
        while (i < n)
        {
            char c = input[i];
            if (c == '§' && i + 1 < n)
            {
                char code = Lower(input[i + 1]);
                Style? next = null;
                int consumed = 0;
                if (code == 'x' && i + 14 <= n && UnusualHex(input, i + 2))
                {
                    var hex = new StringBuilder("#");
                    for (int k = 0; k < 6; k++) hex.Append(Lower(input[i + 3 + 2 * k]));
                    next = new Style { Color = hex.ToString() };
                    consumed = 14;
                }
                else if (code == '#' && i + 8 <= n && AllHex(input, i + 2, 6))
                {
                    next = new Style { Color = "#" + Lower(input.Substring(i + 2, 6)) };
                    consumed = 8;
                }
                else if (Digit16(code) >= 0)
                {
                    next = new Style { Color = Colors[Digit16(code)] };
                    consumed = 2;
                }
                else if ("klmno".IndexOf(code) >= 0)
                {
                    next = cur.Copy();
                    next.AddDecoration(code switch
                    {
                        'k' => "obfuscated", 'l' => "bold", 'm' => "strikethrough", 'n' => "underlined", _ => "italic",
                    });
                    consumed = 2;
                }
                else if (code == 'r')
                {
                    next = new Style();
                    consumed = 2;
                }
                if (next != null)
                {
                    if (buf.Length > 0) { styles.Add(cur); texts.Add(buf.ToString()); buf.Clear(); }
                    cur = next;
                    i += consumed;
                    continue;
                }
            }
            buf.Append(c);
            i++;
        }
        if (buf.Length > 0) { styles.Add(cur); texts.Add(buf.ToString()); }

        var outp = new StringBuilder();
        var open = new Style();
        for (int k = 0; k < texts.Count; k++)
        {
            var s = styles[k];
            if (!s.SameAs(open))
            {
                bool extend = s.Color == open.Color && open.Decorations.All(s.Decorations.Contains);
                if (extend)
                {
                    foreach (var d in s.Decorations) if (!open.Decorations.Contains(d)) outp.Append('<').Append(d).Append('>');
                }
                else
                {
                    var close = open.Tags();
                    for (int j = close.Count - 1; j >= 0; j--) outp.Append("</").Append(close[j]).Append('>');
                    foreach (var t in s.Tags()) outp.Append('<').Append(t).Append('>');
                }
                open = s;
            }
            outp.Append(texts[k]);
        }
        return outp.ToString();
    }

    private static bool UnusualHex(string s, int from)
    {
        // expects §R§R§G§G§B§B starting at from
        for (int k = 0; k < 6; k++)
        {
            int p = from + 2 * k;
            if (s[p] != '§' || !IsHex(s[p + 1])) return false;
        }
        return true;
    }

    private static bool AllHex(string s, int from, int len)
    {
        for (int k = 0; k < len; k++) if (!IsHex(s[from + k])) return false;
        return true;
    }
}
