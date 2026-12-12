using System.Text.RegularExpressions;

namespace NexoConverter.App.Services;

/// <summary>One line of the update dialog's "what's new" box: a sub-heading or a bullet.</summary>
public sealed record ReleaseNoteLine(string Text, bool IsHeader)
{
    public bool IsBullet => !IsHeader;
}

/// <summary>
/// Turns a GitHub release body (Markdown, Vietnamese + English sections) into a short list for the update dialog:
/// the section of the app language ("## Tiếng Việt" / "## English") when there is one, its "###" sub-headings and
/// bullets, without Markdown marks. At most <c>max</c> bullets.
/// </summary>
public static partial class ReleaseNotes
{
    public static List<ReleaseNoteLine> Summarize(string? body, string language, int max = 8)
    {
        var result = new List<ReleaseNoteLine>();
        if (string.IsNullOrWhiteSpace(body)) return result;
        var lines = body.Replace("\r\n", "\n").Split('\n');

        // sections by "## " heading; pick the one for the language
        var sections = new List<(string Head, List<string> Lines)> { ("", new List<string>()) };
        foreach (var l in lines)
        {
            if (Regex.IsMatch(l, @"^\s{0,3}##\s+") && !l.TrimStart().StartsWith("###")) sections.Add((l.Trim('#', ' '), new List<string>()));
            else sections[^1].Lines.Add(l);
        }
        bool vi = language == "vi";
        var pick = sections.FirstOrDefault(s => vi
            ? s.Head.Contains("Việt", StringComparison.OrdinalIgnoreCase) || s.Head.Contains("Viet", StringComparison.OrdinalIgnoreCase)
            : s.Head.Contains("English", StringComparison.OrdinalIgnoreCase));
        var use = pick.Lines ?? sections.SelectMany(s => s.Lines).ToList();

        int bullets = 0;
        foreach (var raw in use)
        {
            var l = raw.Trim();
            if (l.StartsWith("###")) { result.Add(new ReleaseNoteLine(Clean(l.TrimStart('#')), true)); continue; }
            var m = Regex.Match(l, @"^[-*+]\s+(.*)$");
            if (!m.Success) continue;
            if (++bullets > max) break;
            result.Add(new ReleaseNoteLine(Clean(m.Groups[1].Value), false));
        }
        // drop headings that ended up without bullets
        for (int i = result.Count - 1; i >= 0; i--)
            if (result[i].IsHeader && (i == result.Count - 1 || result[i + 1].IsHeader)) result.RemoveAt(i);
        return result;
    }

    private static string Clean(string s)
    {
        s = Regex.Replace(s, @"\[([^\]]+)\]\([^)]+\)", "$1");   // links
        s = s.Replace("**", "").Replace("__", "").Replace("`", "");
        return s.Trim();
    }
}
