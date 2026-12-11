using System.Globalization;
using System.Numerics;

namespace NexoConverter.Core;

/// <summary>
/// Configurate-like node helpers on <see cref="YMap"/> trees (port of the Java app's core/Nodes.java).
/// Paths are key arrays, e.g. <c>Nodes.Get(item, "Pack", "model")</c>. Missing segments give null.
/// </summary>
public static class Nodes
{
    public static object? Get(YMap? root, params string[] path)
    {
        object? cur = root;
        foreach (var k in path)
        {
            if (cur is not YMap m) return null;
            cur = m[k];
            if (cur == null) return null;
        }
        return cur;
    }

    public static bool Has(YMap? root, params string[] path) => Get(root, path) != null;

    public static YMap? Map(YMap? root, params string[] path) => Get(root, path) as YMap;

    public static List<object?>? List(YMap? root, params string[] path) => Get(root, path) as List<object?>;

    /// <summary>Returns the map at path, creating intermediate maps (Configurate "attach on set").</summary>
    public static YMap MapOrCreate(YMap root, params string[] path)
    {
        var cur = root;
        foreach (var k in path)
        {
            if (cur[k] is not YMap next) { next = new YMap(); cur[k] = next; }
            cur = next;
        }
        return cur;
    }

    /// <summary>Sets value at path; null removes the key (leaves empty parents, like Configurate).</summary>
    public static void Set(YMap root, object? value, params string[] path)
    {
        if (path.Length == 0) return;
        var parentPath = path[..^1];
        if (value == null) { Map(root, parentPath)?.Remove(path[^1]); return; }
        MapOrCreate(root, parentPath)[path[^1]] = value;
    }

    /// <summary>Removes and returns the value at path (Configurate removeChildNode / "pop").</summary>
    public static object? Pop(YMap root, params string[] path)
    {
        if (path.Length == 0) return null;
        var p = Map(root, path[..^1]);
        return p?.Pop(path[^1]);
    }

    /// <summary>
    /// ConfigHelpersKt.renameNode: moves parent[oldKey] to parent[newKey], merging into an existing value where
    /// existing target values win. A new key goes to the end of the map. Returns the value now at newKey.
    /// </summary>
    public static object? Rename(YMap? parent, string oldKey, string newKey)
    {
        if (parent == null) return null;
        if (!parent.ContainsKey(oldKey)) return parent[newKey];
        if (oldKey == newKey) return parent[oldKey];
        var src = parent.Pop(oldKey);
        var merged = MergeKeepExisting(parent[newKey], src);
        parent.Remove(newKey);
        parent[newKey] = merged;
        return merged;
    }

    /// <summary>Moves the value at srcPath into dstPath (merge, existing target wins).</summary>
    public static object? Move(YMap root, string[] srcPath, params string[] dstPath)
    {
        if (!Has(root, srcPath)) return Get(root, dstPath);
        var src = Pop(root, srcPath);
        var merged = MergeKeepExisting(Get(root, dstPath), src);
        Set(root, merged, dstPath);
        return merged;
    }

    /// <summary>Configurate mergeFrom: target values win, maps merge recursively.</summary>
    public static object? MergeKeepExisting(object? target, object? source)
    {
        if (target == null) return DeepCopy(source);
        if (target is YMap t && source is YMap s)
        {
            foreach (var kv in s) t[kv.Key] = MergeKeepExisting(t[kv.Key], kv.Value);
            return t;
        }
        return target;
    }

    public static object? DeepCopy(object? o) => o switch
    {
        YMap m => CopyMap(m),
        List<object?> l => l.Select(DeepCopy).ToList(),
        _ => o,
    };

    private static YMap CopyMap(YMap m)
    {
        var r = new YMap();
        foreach (var kv in m) r[kv.Key] = DeepCopy(kv.Value);
        return r;
    }

    // ---- typed getters (Configurate-like coercion) ----

    /// <summary>Scalar to string the way Java String.valueOf would print it (doubles as Java Double.toString).</summary>
    public static string? Str(object? o) => o switch
    {
        null => null,
        string s => s,
        bool b => b ? "true" : "false",
        double d => JavaFormat.Double(d),
        float f => JavaFormat.Float(f),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        YMap or List<object?> => null,
        _ => o.ToString(),
    };

    public static string? GetString(YMap? root, string? def, params string[] path)
    {
        var o = Get(root, path);
        return o is null or YMap or List<object?> ? def : Str(o);
    }

    public static bool GetBool(YMap? root, bool def, params string[] path)
    {
        var o = Get(root, path);
        if (o is bool b) return b;
        if (o is string s)
        {
            s = s.Trim().ToLowerInvariant();
            if (s is "true" or "yes" or "on") return true;
            if (s is "false" or "no" or "off") return false;
        }
        return def;
    }

    public static int GetInt(YMap? root, int def, params string[] path)
    {
        var o = Get(root, path);
        if (TryDouble(o, out var d)) return (int)d;
        return def;
    }

    public static double GetDouble(YMap? root, double def, params string[] path)
    {
        var o = Get(root, path);
        return TryDouble(o, out var d) ? d : def;
    }

    public static bool TryDouble(object? o, out double d)
    {
        switch (o)
        {
            case int i: d = i; return true;
            case long l: d = l; return true;
            case double x: d = x; return true;
            case float f: d = f; return true;
            case BigInteger bi: d = (double)bi; return true;
            case string s when double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v): d = v; return true;
            default: d = 0; return false;
        }
    }

    public static List<string> StringList(YMap? root, params string[] path)
    {
        var o = Get(root, path);
        var r = new List<string>();
        if (o is List<object?> l) { foreach (var x in l) if (x != null && Str(x) is { } s) r.Add(s); }
        else if (o != null && o is not YMap && Str(o) is { } s2) r.Add(s2);
        return r;
    }

    /// <summary>Entries whose value is a map.</summary>
    public static IEnumerable<KeyValuePair<string, YMap>> ChildMaps(YMap? section)
    {
        if (section == null) yield break;
        foreach (var kv in section)
            if (kv.Value is YMap m) yield return new KeyValuePair<string, YMap>(kv.Key, m);
    }
}
