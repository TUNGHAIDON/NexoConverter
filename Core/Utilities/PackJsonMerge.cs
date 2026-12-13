using System.Text.Json;
using System.Text.Json.Nodes;

namespace NexoConverter.Core;

/// <summary>
/// Merges two copies of a resource pack JSON file that several packs share (assets/&lt;ns&gt;/font/*.json providers,
/// atlases/*.json sources, sounds.json and lang/*.json keys), so a second pack does not lose its glyphs/atlas entries
/// when both land in the same external pack folder.
/// </summary>
public static class PackJsonMerge
{
    /// <summary>True if <paramref name="rel"/> (forward slashes) is a pack JSON file that can be merged.</summary>
    public static bool CanMerge(string rel)
    {
        rel = rel.Replace('\\', '/');
        if (!rel.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return false;
        return rel.Contains("/font/", StringComparison.OrdinalIgnoreCase)
               || rel.Contains("/atlases/", StringComparison.OrdinalIgnoreCase)
               || rel.Contains("/lang/", StringComparison.OrdinalIgnoreCase)
               || rel.EndsWith("/sounds.json", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Adds the entries of <paramref name="incomingFile"/> missing from <paramref name="existingFile"/>.
    /// Returns how many entries were added, or -1 if either file could not be read as the expected JSON.</summary>
    public static int Merge(string existingFile, string incomingFile)
    {
        var opts = new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
        JsonObject? existing, incoming;
        try
        {
            existing = JsonNode.Parse(File.ReadAllText(existingFile), documentOptions: opts) as JsonObject;
            incoming = JsonNode.Parse(File.ReadAllText(incomingFile), documentOptions: opts) as JsonObject;
        }
        catch (Exception) { return -1; }
        if (existing == null || incoming == null) return -1;

        string rel = existingFile.Replace('\\', '/');
        string? listKey = rel.Contains("/font/", StringComparison.OrdinalIgnoreCase) ? "providers"
            : rel.Contains("/atlases/", StringComparison.OrdinalIgnoreCase) ? "sources" : null;
        int added = 0;
        if (listKey != null)
        {
            if (incoming[listKey] is not JsonArray src) return 0;
            if (existing[listKey] is not JsonArray dst) existing[listKey] = dst = new JsonArray();
            var seen = new HashSet<string>(dst.Select(n => n?.ToJsonString() ?? "null"), StringComparer.Ordinal);
            foreach (var n in src)
            {
                string key = n?.ToJsonString() ?? "null";
                if (!seen.Add(key)) continue;
                dst.Add(n?.DeepClone());
                added++;
            }
        }
        else
        {
            foreach (var kv in incoming)
            {
                if (existing.ContainsKey(kv.Key)) continue;
                existing[kv.Key] = kv.Value?.DeepClone();
                added++;
            }
        }
        if (added > 0)
            File.WriteAllText(existingFile, existing.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return added;
    }
}
