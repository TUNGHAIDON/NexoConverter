using System.Text.RegularExpressions;

namespace NexoConverter.Core;

/// <summary>
/// Merges a new converter.yml into an existing one: only what the existing file lacks is added (new
/// itemsadderConverter.changedItemIds lines, missing keys); existing values and comments are kept as they are.
/// </summary>
public static class ConverterYmlMerger
{
    /// <returns>Merged text and how many ids were added.</returns>
    public static (string Text, int Changed) Merge(string existingText, string newPath)
    {
        var incoming = YamlIO.Load(newPath);
        YMap existing;
        try { existing = YamlIO.Parse(existingText); }
        catch (Exception e) { throw new InvalidDataException("existing converter.yml could not be read, not replaced: " + e.Message); }

        var existingIds = Nodes.Map(existing, "itemsadderConverter", "changedItemIds");
        var toAdd = (Nodes.Map(incoming, "itemsadderConverter", "changedItemIds") ?? new YMap())
            .Where(kv => existingIds == null || !existingIds.ContainsKey(kv.Key)).ToList();
        if (toAdd.Count == 0 && Complete(existing, incoming)) return (existingText, 0);

        var text = toAdd.Count == 0 ? existingText : TryTextInsert(existingText, toAdd);
        if (text != null)
        {
            try { if (Complete(YamlIO.Parse(text), incoming)) return (text, toAdd.Count); }
            catch { }
        }

        // fallback: structured merge, existing values win (comments of the existing file are lost)
        Nodes.MergeKeepExisting(existing, incoming);
        return (YamlIO.Dump(existing), toAdd.Count);
    }

    /// <summary>True when <paramref name="existing"/> already has every key of <paramref name="incoming"/>.</summary>
    private static bool Complete(YMap existing, YMap incoming)
    {
        var before = YamlIO.Dump(existing);
        return YamlIO.Dump((YMap)Nodes.MergeKeepExisting(YamlIO.Parse(before), incoming)!) == before;
    }
    private static string? TryTextInsert(string text, List<KeyValuePair<string, object?>> add)
    {
        var nl = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        int sec = lines.FindIndex(l => Regex.IsMatch(l, @"^itemsadderConverter:\s*(#.*)?$"));
        if (sec < 0) return null;
        for (int i = sec + 1; i < lines.Count; i++)
        {
            var l = lines[i];
            if (l.Length > 0 && !char.IsWhiteSpace(l[0]) && !l.TrimStart().StartsWith('#')) break; // left the section
            var m = Regex.Match(l, @"^(\s+)changedItemIds:\s*(\{\s*\})?\s*(#.*)?$");
            if (!m.Success) continue;
            string indent = m.Groups[1].Value;
            string child = indent + "  ";
            // detect the indentation of existing children
            if (!m.Groups[2].Success && i + 1 < lines.Count)
            {
                var cm = Regex.Match(lines[i + 1], @"^(\s+)\S");
                if (cm.Success && cm.Groups[1].Value.Length > indent.Length) child = cm.Groups[1].Value;
            }
            var newLines = add.Select(kv => $"{child}{YamlIO.Scalar(kv.Key)}: {YamlIO.Scalar(Nodes.Str(kv.Value) ?? "")}").ToList();
            if (m.Groups[2].Success) lines[i] = indent + "changedItemIds:" + (m.Groups[3].Success ? " " + m.Groups[3].Value : "");
            lines.InsertRange(i + 1, newLines);
            return string.Join(nl, lines);
        }
        return null;
    }
}
