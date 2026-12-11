using System.Text.RegularExpressions;

namespace NexoConverter.Core;

public sealed record SkippedRoot(PluginRoot Root, PluginRoot KeptInstead, string Reason);

/// <summary>
/// Many marketplace packs ship the same items several times: an ItemsAdder and an Oraxen (or Nexo) setup, or
/// "Current / Last / Old Version" folders. Converting all of them produces duplicate items, so roots whose item
/// ids mostly overlap are reduced to one: a native Nexo setup first, then the preferred source plugin, and among
/// copies of the same plugin the folder that looks newest.
/// </summary>
public static class RootDeduper
{
    public static List<SkippedRoot> Deduplicate(List<PluginRoot> roots, string preferSource)
    {
        var skipped = new List<SkippedRoot>();
        if (roots.Count < 2) return skipped;
        var ids = roots.ToDictionary(r => r, ItemIds);
        var nss = roots.ToDictionary(r => r, Namespaces);
        bool Same(PluginRoot a, PluginRoot b)
        {
            // a plain resource pack shipped next to its ItemsAdder setup: same asset namespaces
            var (rp, other) = a.Name == "ResourcePack" ? (a, b) : (b, a);
            if (rp.Name == "ResourcePack" && other.Name != "ResourcePack" && nss[rp].Count > 0)
                return nss[rp].Count(nss[other].Contains) * 2 >= nss[rp].Count;
            return SamePack(ids[a], ids[b]);
        }
        var kept = new List<PluginRoot>();
        foreach (var r in roots.OrderByDescending(r => Score(r, preferSource)))
        {
            var dup = kept.FirstOrDefault(k => Same(k, r));
            if (dup == null) { kept.Add(r); continue; }
            string why = dup.Name == r.Name
                ? $"same items as {dup.Path} (kept that copy)"
                : $"same items as the {dup.Name} setup at {dup.Path} (kept {dup.Name})";
            skipped.Add(new SkippedRoot(r, dup, why));
        }
        // keep the original order of the remaining roots
        roots.RemoveAll(r => skipped.Any(s => s.Root == r));
        return skipped;
    }

    private static bool SamePack(HashSet<string> a, HashSet<string> b)
    {
        if (a.Count == 0 || b.Count == 0) return false;
        int common = a.Count(b.Contains);
        return common >= 1 && common >= 0.6 * Math.Min(a.Count, b.Count);
    }

    private static int Score(PluginRoot r, string prefer)
    {
        int s = 0;
        if (r.Name == "Nexo") s += 100;
        else if (r.Name == "ResourcePack") s -= 30;   // configs beat generated items
        else if (r.Name.Equals(prefer, StringComparison.OrdinalIgnoreCase)) s += 50;
        var p = r.Path.ToLowerInvariant();
        if (Regex.IsMatch(p, @"\b(current|latest|newest|new)\b")) s += 10;
        if (Regex.IsMatch(p, @"\b(old|last|legacy|previous|backup|outdated|deprecated)\b")) s -= 10;
        if (Regex.IsMatch(p, @"1\.20\.1 or lower|or lower")) s -= 5;
        if (r.Origin == null && !p.Contains("nexoconv-")) s += 2;   // a real folder beats a zip/loose copy of it
        return s;
    }

    private static readonly Regex TopKey = new(@"^([A-Za-z0-9_\-.]+):", RegexOptions.Multiline);
    private static readonly Regex IaItemKey = new(@"^  ([A-Za-z0-9_\-.]+):", RegexOptions.Multiline);

    /// <summary>Item ids of a root (lower case, namespace dropped). Text based so broken YAML still counts.</summary>
    internal static HashSet<string> ItemIds(PluginRoot r)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 8 };
            if (r.Name == "ResourcePack")
            {
                foreach (var it in ResourcePackConverter.BuildPlan(r.Path).Items)
                {
                    set.Add(Norm(it.Id));
                    // the model name is what IA/Oraxen items are usually named after
                    set.Add(Norm(it.Model[(Math.Max(it.Model.LastIndexOf('/'), it.Model.LastIndexOf(':')) + 1)..]));
                }
            }
            else if (r.Name == "ItemsAdder")
            {
                foreach (var dir in new[] { System.IO.Path.Combine(r.Path, "contents"), System.IO.Path.Combine(r.Path, "data", "items_packs"),
                                            System.IO.Path.Combine(r.Path, "data", "items_pack") })
                {
                    if (!Directory.Exists(dir)) continue;
                    foreach (var f in Directory.EnumerateFiles(dir, "*.yml", opts))
                    {
                        var text = File.ReadAllText(f);
                        int i = Regex.Match(text, @"^items:\s*$", RegexOptions.Multiline).Index;
                        if (i <= 0 && !text.StartsWith("items:")) continue;
                        var body = text[i..];
                        var next = Regex.Match(body[6..], @"^[A-Za-z_]", RegexOptions.Multiline);
                        if (next.Success) body = body[..(next.Index + 6)];
                        foreach (Match m in IaItemKey.Matches(body)) set.Add(Norm(m.Groups[1].Value));
                    }
                }
            }
            else
            {
                var items = System.IO.Path.Combine(r.Path, "items");
                if (Directory.Exists(items))
                    foreach (var f in Directory.EnumerateFiles(items, "*.yml", opts))
                        foreach (Match m in TopKey.Matches(File.ReadAllText(f))) set.Add(Norm(m.Groups[1].Value));
            }
        }
        catch { }
        return set;
    }

    private static string Norm(string id) => id.ToLowerInvariant();

    /// <summary>Custom asset/config namespaces of a root (minecraft excluded).</summary>
    internal static HashSet<string> Namespaces(PluginRoot r)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (r.Name == "ResourcePack") return ResourcePackConverter.CustomNamespaces(r.Path);
            if (r.Name != "ItemsAdder") return set;
            void Assets(string assets)
            {
                if (!Directory.Exists(assets)) return;
                foreach (var d in Directory.EnumerateDirectories(assets)) set.Add(System.IO.Path.GetFileName(d));
            }
            var contents = System.IO.Path.Combine(r.Path, "contents");
            if (Directory.Exists(contents))
                foreach (var ns in Directory.EnumerateDirectories(contents))
                {
                    set.Add(System.IO.Path.GetFileName(ns));
                    foreach (var rp in new[] { "resourcepack", "resource_pack" }) Assets(System.IO.Path.Combine(ns, rp, "assets"));
                    foreach (var f in Directory.EnumerateFiles(ns, "*.yml", SearchOption.AllDirectories))
                    {
                        var m = Regex.Match(File.ReadAllText(f), @"^\s+namespace:\s*['""]?([A-Za-z0-9_\-.]+)", RegexOptions.Multiline);
                        if (m.Success) set.Add(m.Groups[1].Value);
                    }
                }
            Assets(System.IO.Path.Combine(r.Path, "data", "resource_pack", "assets"));
            set.Remove("minecraft");
        }
        catch { }
        return set;
    }
}
