using System.Text;
using System.Text.RegularExpressions;

namespace NexoConverter.ItemsAdder;

/// <summary>
/// Port of IaText.java — offline equivalent of Nexo's AdventureUtils.parseLegacy: legacy section-sign codes
/// serialized as MiniMessage, then backslashes not followed by u/n/" removed. Ampersand codes are NOT converted.
/// </summary>
internal static class IaText
{
    // Java \w (no UNICODE_CHARACTER_CLASS) = [a-zA-Z_0-9]
    internal static readonly Regex LegacyDetect = new("[&§][a-zA-Z_0-9]", RegexOptions.CultureInvariant);
    private static readonly Regex Backslash = new("\\\\(?!u)(?!n)(?!\")", RegexOptions.CultureInvariant);
    private const string Hex = "0123456789abcdefABCDEF";

    private static readonly string[] ColorNames =
    {
        "black", "dark_blue", "dark_green", "dark_aqua", "dark_red", "dark_purple", "gold", "gray",
        "dark_gray", "blue", "green", "aqua", "red", "light_purple", "yellow", "white",
    };

    /// <summary>display_name -> itemname.</summary>
    internal static string? DisplayName(string? s)
    {
        if (s == null) return null;
        return LegacyDetect.IsMatch(s) ? ParseLegacy(s) : s;
    }

    internal static string? ParseLegacy(string? msg)
    {
        if (msg == null) return null;
        var output = new StringBuilder();
        string? openColor = null;
        var openDecos = new List<string>();
        string? pendColor = null;
        var pendDecos = new List<string>();
        int i = 0, n = msg.Length;
        while (i < n)
        {
            char c = msg[i];
            if (c == '§' && i + 1 < n)
            {
                char code = char.ToLowerInvariant(msg[i + 1]);
                if (code == 'x' && i + 14 <= n && IsUnusualHex(msg, i + 2))
                {
                    var hex = new StringBuilder("#");
                    for (int k = 0; k < 6; k++) hex.Append(char.ToLowerInvariant(msg[i + 3 + k * 2]));
                    pendColor = hex.ToString(); pendDecos = new List<string>();
                    i += 14; continue;
                }
                if (code == '#' && i + 8 <= n && IsHex(msg, i + 2, 6))
                {
                    pendColor = "#" + msg.Substring(i + 2, 6).ToLowerInvariant(); pendDecos = new List<string>();
                    i += 8; continue;
                }
                int ci = "0123456789abcdef".IndexOf(code);
                if (ci >= 0) { pendColor = ColorNames[ci]; pendDecos = new List<string>(); i += 2; continue; }
                string? deco = code switch
                {
                    'k' => "obfuscated", 'l' => "bold", 'm' => "strikethrough",
                    'n' => "underlined", 'o' => "italic", _ => null,
                };
                if (deco != null) { if (!pendDecos.Contains(deco)) pendDecos.Add(deco); i += 2; continue; }
                if (code == 'r') { pendColor = null; pendDecos = new List<string>(); i += 2; continue; }
                // unknown code: kept as literal text
            }
            if (pendColor != openColor || !pendDecos.SequenceEqual(openDecos))
            {
                bool extend = pendColor == openColor && pendDecos.Count > openDecos.Count
                              && pendDecos.Take(openDecos.Count).SequenceEqual(openDecos);
                if (extend)
                {
                    for (int k = openDecos.Count; k < pendDecos.Count; k++) output.Append('<').Append(pendDecos[k]).Append('>');
                }
                else
                {
                    for (int k = openDecos.Count - 1; k >= 0; k--) output.Append("</").Append(openDecos[k]).Append('>');
                    if (openColor != null) output.Append("</").Append(openColor).Append('>');
                    if (pendColor != null) output.Append('<').Append(pendColor).Append('>');
                    foreach (var d in pendDecos) output.Append('<').Append(d).Append('>');
                }
                openColor = pendColor; openDecos = new List<string>(pendDecos);
            }
            output.Append(c);
            i++;
        }
        return Backslash.Replace(output.ToString(), "");
    }

    private static bool IsUnusualHex(string s, int from)
    {
        for (int k = 0; k < 6; k++)
        {
            int p = from + k * 2;
            if (s[p] != '§' || Hex.IndexOf(s[p + 1]) < 0) return false;
        }
        return true;
    }

    private static bool IsHex(string s, int from, int len)
    {
        for (int k = 0; k < len; k++) if (Hex.IndexOf(s[from + k]) < 0) return false;
        return true;
    }
}
