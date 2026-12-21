using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NexoConverter.Core;

/// <summary>
/// <see cref="SoundFormat.Nexo"/>: every sounds.json the converters staged becomes entries of Nexo's sounds.yml and the
/// .ogg files move to pack/assets/&lt;ns&gt;/sounds. Sound ids do not change, so plugins playing them keep working.
/// A sounds.json with anything sounds.yml cannot express stays as it is.
/// </summary>
public static class SoundsConverter
{
    private static readonly Regex KeyRx = new(@"^[a-z0-9_.-]+:[a-z0-9_./-]+\z", RegexOptions.CultureInvariant);
    private static readonly string[] Attributes = { "stream", "preload", "volume", "pitch", "weight", "attenuation_distance" };

    /// <returns>Moved or replaced files: old path → new path (null: now part of sounds.yml), relative to <paramref name="nexo"/>.</returns>
    public static Dictionary<string, string?> Run(string nexo, ILog log)
    {
        var replaced = new Dictionary<string, string?>(StringComparer.Ordinal);
        var assets = Path.Combine(nexo, "pack", "assets");
        var namespaces = new[] { Path.Combine(nexo, "pack", "external_packs", "ItemsAdder", "assets"), assets }
            .Where(Directory.Exists).SelectMany(Directory.GetDirectories).ToList();

        var ymlFile = Path.Combine(nexo, "sounds.yml");
        YMap yml;
        try { yml = YamlIO.Load(ymlFile); }
        catch (Exception e) { log.Warn("sounds.yml could not be read, sounds stay in sounds.json: " + e.Message); return replaced; }
        if (Nodes.Get(yml, "sounds") is { } s and not List<object?>)
        {
            log.Warn("sounds.yml does not list its sounds, sounds stay in sounds.json");
            return replaced;
        }
        var list = Nodes.List(yml, "sounds") ?? new List<object?>();
        var ids = Ids(list);
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in list.OfType<YMap>())
            foreach (var f in Nodes.StringList(e, "sounds").Append(Nodes.GetString(e, "", "sound")!)) used.Add(Key(f));
        int before = list.Count;

        foreach (var ns in namespaces)
        {
            var file = Path.Combine(ns, "sounds.json");
            if (!File.Exists(file)) continue;
            JsonObject json;
            try { json = (JsonObject)JsonNode.Parse(FileUtil.ReadText(file), null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!; }
            catch (Exception e) { log.Warn($"{FileUtil.Rel(nexo, file)} could not be read, left as it is: {e.Message}"); continue; }
            foreach (var f in json.SelectMany(kv => Files(kv.Value))) used.Add(f);
            var entries = json.Select(kv => (kv.Key, Entry: Entry(Path.GetFileName(ns) + ":" + kv.Key, kv.Value))).ToList();
            if (entries.FirstOrDefault(x => x.Entry == null).Key is { } bad)
            {
                log.Warn($"{FileUtil.Rel(nexo, file)} kept: sound \"{bad}\" has settings Nexo's sounds.yml cannot hold");
                continue;
            }
            foreach (var (_, entry) in entries)
                if (ids.Add(Nodes.GetString(entry, null, "id")!)) list.Add(entry);
            File.Delete(file);
            replaced[FileUtil.Rel(nexo, file)] = null;
        }

        foreach (var ns in namespaces)
        {
            var name = Path.GetFileName(ns);
            var dir = Path.Combine(ns, "sounds");
            if (!Directory.Exists(dir)) continue;
            foreach (var ogg in FileUtil.WalkFiles(dir).Where(f => f.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)))
            {
                var rel = FileUtil.Rel(dir, ogg);
                var target = Path.Combine(assets, name, "sounds", rel);
                if (!File.Exists(target))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Move(ogg, target);
                    replaced[FileUtil.Rel(nexo, ogg)] = FileUtil.Rel(nexo, target);
                }
                // a sound file no sounds.json names cannot be played: give it an id (minecraft: files replace vanilla ones by path)
                var key = name + ":" + rel[..^4];
                var id = name + ":" + rel[..^4].Replace('/', '.');
                if (name == "minecraft" || used.Contains(key) || !KeyRx.IsMatch(key) || !ids.Add(id)) continue;
                list.Add(new YMap { ["id"] = id, ["sound"] = key + ".ogg" });
            }
        }

        if (list.Count == before) return replaced;
        if (!Nodes.Has(yml, "settings", "generate_sounds")) Nodes.Set(yml, true, "settings", "generate_sounds");
        yml["sounds"] = list;
        YamlIO.Save(yml, ymlFile);
        log.Info($"Wrote {list.Count - before} sound(s) to sounds.yml, moved {replaced.Values.Count(v => v != null)} .ogg file(s) to pack/assets");
        return replaced;
    }

    /// <summary>Adds the sounds of <paramref name="incoming"/> whose id <paramref name="existingText"/> lacks; existing entries win.</summary>
    /// <remarks>shortcut: comments of the existing file are lost when a sound is added, insert as text if users miss them</remarks>
    public static (string Text, int Added) Merge(string existingText, string incoming)
    {
        YMap old;
        try { old = YamlIO.Parse(existingText); }
        catch (Exception e) { throw new InvalidDataException("existing sounds.yml could not be read, not replaced: " + e.Message); }
        var add = YamlIO.Load(incoming);
        if (!Nodes.Has(old, "sounds")) old["sounds"] = new List<object?>();
        if (Nodes.List(old, "sounds") is not { } list || Nodes.List(add, "sounds") is not { } news)
        {
            // an old id → settings map on either side: only its keys can be compared
            var before = YamlIO.Dump(old);
            Nodes.MergeKeepExisting(old, add);
            var merged = YamlIO.Dump(old);
            return merged == before ? (existingText, 0) : (merged, 1);
        }
        var ids = Ids(list);
        int added = 0;
        foreach (var e in news.OfType<YMap>())
            if (Nodes.GetString(e, null, "id") is { } id && ids.Add(id)) { list.Add(e); added++; }
        return added == 0 ? (existingText, 0) : (YamlIO.Dump(old), added);
    }

    private static HashSet<string> Ids(List<object?> list) =>
        list.OfType<YMap>().Select(e => Nodes.GetString(e, null, "id")).OfType<string>().ToHashSet(StringComparer.Ordinal);

    private static string Key(string f)
    {
        if (f.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)) f = f[..^4];
        return f.Contains(':') ? f : "minecraft:" + f;
    }

    private static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static IEnumerable<string> Files(JsonNode? ev) =>
        ((ev as JsonObject)?["sounds"] as JsonArray ?? new JsonArray())
            .Select(x => Text(x is JsonObject o ? o["name"] : x)).OfType<string>().Select(Key);

    /// <summary>One sounds.json event as a sounds.yml entry; null when that would lose something.</summary>
    private static YMap? Entry(string id, JsonNode? node)
    {
        if (node is not JsonObject ev || !KeyRx.IsMatch(id)) return null;
        var entry = new YMap { ["id"] = id };
        var files = new List<object?>();
        string? shared = null;
        var sounds = ev["sounds"] as JsonArray ?? new JsonArray();
        foreach (var snd in sounds)
        {
            var o = snd as JsonObject;
            if (Text(o == null ? snd : o["name"]) is not { } name || !KeyRx.IsMatch(Key(name))) return null;
            if (Text(o?["type"]) == "event")
            {
                if (sounds.Count > 1 || Attributes.Any(a => o![a] != null)) return null;
                entry["type"] = "EVENT";
                entry["reference_id"] = Key(name);
                continue;
            }
            // sounds.yml has one set of settings per entry, sounds.json one per file
            var settings = new YMap();
            foreach (var a in Attributes)
                if (o?[a] is { } v)
                {
                    if (v.GetValueKind() is not (JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)) return null;
                    settings[a] = YamlIO.ResolvePlain(v.ToJsonString());
                }
            var dump = YamlIO.Dump(settings);
            if (shared != null && shared != dump) return null;
            if (shared == null) foreach (var kv in settings) entry[kv.Key] = kv.Value;
            shared = dump;
            files.Add(Key(name) + ".ogg");
        }
        if (files.Count == 1) entry["sound"] = files[0];
        else if (!entry.ContainsKey("type")) entry["sounds"] = files;
        if (ev["replace"] is JsonValue rv && rv.TryGetValue<bool>(out var replace) && replace) entry["replace"] = true;
        if (Text(ev["subtitle"]) is { } sub) entry["subtitle"] = sub;
        return entry;
    }
}
