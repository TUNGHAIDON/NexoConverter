using System.Text.RegularExpressions;

namespace NexoConverter.Core;

/// <summary>
/// Reads and sets single scalar keys of a block-style YAML file (Nexo's settings.yml) by editing lines in place,
/// so comments, key order and formatting of everything else stay as they are. Missing keys are appended at
/// the end of their parent block.
/// </summary>
public static class YamlPatch
{
    private static readonly Regex KeyLine = new(@"^(?<ind> *)(?<key>[^#\s][^:]*?):(?<rest>(\s.*)?)$", RegexOptions.CultureInvariant);

    public static string? Get(string text, params string[] path)
    {
        var lines = Split(text, out _);
        var (idx, _, _) = Find(lines, path);
        if (idx < 0) return null;
        var m = KeyLine.Match(lines[idx]);
        return Unquote(StripComment(m.Groups["rest"].Value).Trim());
    }

    /// <summary>Sets <paramref name="path"/> to <paramref name="value"/> (a scalar); returns the new text.</summary>
    public static string Set(string text, string value, params string[] path)
    {
        var lines = Split(text, out var nl);
        var (idx, depth, insertAt) = Find(lines, path);
        var scalar = Quote(value);
        if (idx >= 0)
        {
            var m = KeyLine.Match(lines[idx]);
            lines[idx] = $"{m.Groups["ind"].Value}{m.Groups["key"].Value}: {scalar}";
        }
        else
        {
            // depth = number of path keys that exist; insertAt = line after the last one's block
            int baseIndent = depth == 0 ? 0 : ChildIndent(lines, path, depth);
            var add = new List<string>();
            for (int i = depth; i < path.Length; i++)
            {
                var pad = new string(' ', baseIndent + (i - depth) * 2);
                add.Add(i == path.Length - 1 ? $"{pad}{path[i]}: {scalar}" : $"{pad}{path[i]}:");
            }
            lines.InsertRange(insertAt, add);
        }
        return string.Join(nl, lines) + (text.EndsWith('\n') ? nl : "");
    }

    private static List<string> Split(string text, out string nl)
    {
        nl = text.Contains("\r\n") ? "\r\n" : "\n";
        var t = text.Replace("\r\n", "\n");
        if (t.EndsWith('\n')) t = t[..^1];
        return t.Length == 0 ? new List<string>() : t.Split('\n').ToList();
    }

    private static int Indent(string l) => l.Length - l.TrimStart(' ').Length;
    private static bool Blank(string l) => l.Trim().Length == 0 || l.TrimStart().StartsWith('#');

    /// <summary>(index of the full path's line or -1, how many keys were found, where to insert the missing ones).</summary>
    private static (int Index, int Depth, int InsertAt) Find(List<string> lines, string[] path)
    {
        int start = 0, end = lines.Count, parentIndent = -1, found = -1;
        for (int d = 0; d < path.Length; d++)
        {
            int hit = -1;
            for (int i = start; i < end; i++)
            {
                if (Blank(lines[i])) continue;
                var m = KeyLine.Match(lines[i]);
                if (!m.Success) continue;
                int ind = m.Groups["ind"].Length;
                if (ind <= parentIndent) break;
                if (Unquote(m.Groups["key"].Value.Trim()) == path[d] && IsDirectChild(lines, start, i, ind)) { hit = i; break; }
            }
            if (hit < 0) return (-1, d, TrimBlankTail(lines, start, end));
            found = hit;
            parentIndent = Indent(lines[hit]);
            start = hit + 1;
            end = BlockEnd(lines, hit);
        }
        return (found, path.Length, end);
    }

    /// <summary>True when no shallower key sits between the block start and the line (it belongs to this block level).</summary>
    private static bool IsDirectChild(List<string> lines, int start, int i, int ind)
    {
        for (int k = start; k < i; k++)
            if (!Blank(lines[k]) && Indent(lines[k]) < ind) return false;
        return true;
    }

    private static int BlockEnd(List<string> lines, int keyLine)
    {
        int ind = Indent(lines[keyLine]);
        int i = keyLine + 1;
        for (; i < lines.Count; i++)
            if (!Blank(lines[i]) && Indent(lines[i]) <= ind) break;
        return TrimBlankTail(lines, keyLine + 1, i);
    }

    private static int TrimBlankTail(List<string> lines, int start, int end)
    {
        while (end > start && lines[end - 1].Trim().Length == 0) end--;
        return end;
    }

    private static int ChildIndent(List<string> lines, string[] path, int depth)
    {
        var (idx, _, _) = Find(lines, path[..depth]);
        int parent = idx >= 0 ? Indent(lines[idx]) : 0;
        for (int i = idx + 1; i < lines.Count; i++)
        {
            if (Blank(lines[i])) continue;
            int ind = Indent(lines[i]);
            return ind > parent ? ind : parent + 2;
        }
        return parent + 2;
    }

    private static string StripComment(string s)
    {
        if (s.TrimStart().StartsWith('\'') || s.TrimStart().StartsWith('"')) return s;
        int h = s.IndexOf(" #", StringComparison.Ordinal);
        return h >= 0 ? s[..h] : s;
    }

    private static string Unquote(string s) =>
        s.Length >= 2 && (s[0] == '\'' && s[^1] == '\'' || s[0] == '"' && s[^1] == '"') ? s[1..^1] : s;

    private static string Quote(string v) =>
        Regex.IsMatch(v, @"^[A-Za-z0-9_./\-]+$") ? v : "'" + v.Replace("'", "''") + "'";
}
