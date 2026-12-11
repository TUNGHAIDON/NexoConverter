using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace NexoConverter.Core;

/// <summary>
/// Insertion-ordered string-keyed map (Java LinkedHashMap semantics): re-putting an existing key keeps its
/// position, removing then adding a key appends it at the end. All YAML mappings are represented as YMap,
/// sequences as List&lt;object?&gt;, scalars as string / bool / int / long / BigInteger / double / null.
/// </summary>
public sealed class YMap : IDictionary<string, object?>
{
    private readonly List<string> _keys = new();
    private readonly Dictionary<string, object?> _map = new(StringComparer.Ordinal);

    public object? this[string key]
    {
        get => _map.TryGetValue(key, out var v) ? v : null;   // missing key -> null (Configurate "virtual")
        set { if (!_map.ContainsKey(key)) _keys.Add(key); _map[key] = value; }
    }

    public ICollection<string> Keys => _keys.ToList();
    public ICollection<object?> Values => _keys.Select(k => _map[k]).ToList();
    public int Count => _keys.Count;
    public bool IsReadOnly => false;

    public void Add(string key, object? value)
    {
        if (_map.ContainsKey(key)) throw new ArgumentException("Duplicate key " + key);
        this[key] = value;
    }
    public void Add(KeyValuePair<string, object?> item) => Add(item.Key, item.Value);
    public void Clear() { _keys.Clear(); _map.Clear(); }
    public bool Contains(KeyValuePair<string, object?> item) => _map.TryGetValue(item.Key, out var v) && Equals(v, item.Value);
    public bool ContainsKey(string key) => _map.ContainsKey(key);
    public void CopyTo(KeyValuePair<string, object?>[] array, int arrayIndex)
    {
        foreach (var kv in this) array[arrayIndex++] = kv;
    }
    public bool Remove(string key)
    {
        if (!_map.Remove(key)) return false;
        _keys.Remove(key);
        return true;
    }
    public bool Remove(KeyValuePair<string, object?> item) => Contains(item) && Remove(item.Key);
    public bool TryGetValue(string key, [MaybeNullWhen(false)] out object? value) => _map.TryGetValue(key, out value);

    /// <summary>Removes key and returns its value (null if absent).</summary>
    public object? Pop(string key) { if (!_map.TryGetValue(key, out var v)) return null; Remove(key); return v; }

    /// <summary>Java putIfAbsent.</summary>
    public object? PutIfAbsent(string key, object? value)
    {
        if (_map.TryGetValue(key, out var v) && v != null) return v;
        this[key] = value;
        return null;
    }

    public IEnumerator<KeyValuePair<string, object?>> GetEnumerator()
    {
        // snapshot so callers may modify while iterating
        foreach (var k in _keys.ToArray())
            if (_map.TryGetValue(k, out var v)) yield return new KeyValuePair<string, object?>(k, v);
    }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
