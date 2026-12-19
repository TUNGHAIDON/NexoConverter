using System.Text.RegularExpressions;

namespace NexoConverter.Core;

/// <summary>Merges itemsadderConverter.changedItemIds of a local converter.yml into a remote copy, keeping comments when possible.</summary>
public static class ConverterYmlMerger
{
    /// <returns>Merged text and how many ids were added/changed.</returns>
    public static (string Text, int Changed) Merge(string remoteText, string localPath)
    {
        var local = YamlIO.Load(localPath);
        var localIds = Nodes.Map(local, "itemsadderConverter", "changedItemIds");
        if (localIds == null || localIds.Count == 0) return (remoteText, 0);

        YMap remote;
        try { remote = YamlIO.Parse(remoteText); }
        catch (Exception e) { throw new InvalidDataException("server converter.yml could not be read, not replaced: " + e.Message); }
        var remoteIds = Nodes.Map(remote, "itemsadderConverter", "changedItemIds");

        var toAdd = new List<KeyValuePair<string, object?>>();
        bool needsRewrite = false;
        foreach (var kv in localIds)
        {
            if (remoteIds != null && remoteIds.TryGetValue(kv.Key, out var existing))
            {
                if (!Equals(Nodes.Str(existing), Nodes.Str(kv.Value))) needsRewrite = true; // changed value -> fallback
            }
            else toAdd.Add(kv);
        }
        if (toAdd.Count == 0 && !needsRewrite) return (remoteText, 0);

        if (!needsRewrite)
        {
            var text = TryTextInsert(remoteText, toAdd);
            if (text != null)
            {
                try
                {
                    // verify the edit parses and contains every id
                    var check = Nodes.Map(YamlIO.Parse(text), "itemsadderConverter", "changedItemIds");
                    if (check != null && toAdd.All(kv => check.ContainsKey(kv.Key))) return (text, toAdd.Count);
                }
                catch { }
            }
        }

        // fallback: structured merge (comments of the remote file are lost)
        var ids = Nodes.MapOrCreate(remote, "itemsadderConverter", "changedItemIds");
        int changed = 0;
        foreach (var kv in localIds) { if (!Equals(Nodes.Str(ids[kv.Key]), Nodes.Str(kv.Value))) changed++; ids[kv.Key] = kv.Value; }
        return (YamlIO.Dump(remote), changed);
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
