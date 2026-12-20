using System.Text.RegularExpressions;

namespace NexoConverter.Core;

/// <summary>Who is responsible for a Nexo log problem, judged with the output manifest.</summary>
public enum LogOrigin
{
    /// <summary>The file is in the manifest: the app made it.</summary>
    App,
    /// <summary>Not in the current output, but inside a pack folder / namespace the app writes: a file left on the
    /// server by an earlier run (SFTP cannot delete it).</summary>
    Stale,
    /// <summary>Another pack, Nexo itself, vanilla: ignored.</summary>
    Other,
}

public sealed class LogEntry
{
    /// <summary>1-based line number in the log file.</summary>
    public int Line { get; init; }
    public string Time { get; init; } = "";
    /// <summary>Level written by the server (INFO / WARN / ERROR).</summary>
    public string Level { get; init; } = "";
    /// <summary>The message without the "[time thread/LEVEL]:" prefix and Nexo's "Nexo | " tag.</summary>
    public string Message { get; init; } = "";
    /// <summary>Pattern id from the Nexo profile, or "generic".</summary>
    public string PatternId { get; init; } = "generic";
    public IssueSeverity Severity { get; init; }
    public LogOrigin Origin { get; set; }
    public IReadOnlyList<string> Args { get; init; } = Array.Empty<string>();
    /// <summary>Model / texture / item ids and file paths read from the message.</summary>
    public List<string> Refs { get; } = new();
    /// <summary>Manifest path (relative to the Nexo folder) of the responsible file; for <see cref="LogOrigin.Stale"/> the path it most likely has on the server.</summary>
    public string? File { get; set; }
    /// <summary>The file in the local output folder, when it exists.</summary>
    public string? LocalPath { get; set; }
    public string? FixupId { get; init; }
    public string? HintKey { get; set; }
    public List<string> HintArgs { get; } = new();
    public List<string> Stack { get; } = new();
    /// <summary>Times the same message appeared in the analysed section.</summary>
    public int Count { get; set; } = 1;

    public bool IsProblem => Severity != IssueSeverity.Info && Origin != LogOrigin.Other;

    public string Text(string lang)
    {
        var key = "log." + PatternId;
        return DiagText.Has(key) ? DiagText.Format(lang, key, Args) : Message;
    }

    public string? Hint(string lang) => HintKey == null ? null : DiagText.Format(lang, HintKey, HintArgs);
    public override string ToString() => $"{Origin} {Severity} {PatternId}: {Text("en")}";
}

public sealed class LogReport
{
    public List<LogEntry> Entries { get; } = new();
    public int TotalLines { get; set; }
    /// <summary>1-based line where the analysed section starts (the last Nexo enable / reload).</summary>
    public int StartLine { get; set; } = 1;
    public string? StartText { get; set; }
    public bool HasManifest { get; set; }

    /// <summary>Problems caused by files the app made (now or in an earlier run): the acceptance criterion is zero.</summary>
    public IEnumerable<LogEntry> AppProblems => Entries.Where(e => e.IsProblem);
    public IEnumerable<LogEntry> Ignored => Entries.Where(e => e.Origin == LogOrigin.Other);
}

/// <summary>
/// Reads a Minecraft server log (logs/latest.log or a console copy), keeps the part since the last Nexo enable or
/// /nexo reload, picks out Nexo's problems with the message patterns of the Nexo profile plus a generic fallback,
/// and sorts them into "made by the app" / "old app file" / "not the app" with the output manifest.
/// </summary>
public static class LogAnalyzer
{
    public sealed class Options
    {
        public NexoVersionProfile Profile { get; init; } = NexoProfiles.BuiltIn;
        /// <summary>Output Nexo folder: its manifest decides the origin of each problem.</summary>
        public string? NexoDir { get; init; }
        /// <summary>Analyse the whole log instead of the part since the last Nexo load.</summary>
        public bool WholeLog { get; init; }
    }

    private static readonly Regex Prefix = new(
        @"^\[(?<time>\d{1,2}:\d{2}:\d{2})(?:\s+(?<lvl1>[A-Z]+))?\](?:\s*\[(?<thread>[^\]]*?)/(?<lvl2>[A-Z]+)\])?:?\s?(?<msg>.*)$",
        RegexOptions.Compiled);
    private static readonly Regex Ansi = new(@"\x1B\[[0-9;]*[A-Za-z]|§[0-9a-fk-orx]", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Keywords = new(
        @"\b(fail(ed|ure|s)?|errors?|exception|could ?n[o']t|unable|invalid|does not exist|not found|missing|duplicated?|malformed)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex KeyRef = new(@"(?<![\w/.\-])([a-z0-9_.\-]+:[a-z0-9_./\-]+)", RegexOptions.Compiled);
    private static readonly Regex FileRef = new(
        @"(?:[A-Za-z]:)?[\w .\-\\/]*?(?:plugins[\\/]Nexo[\\/])?(?<rel>(?:items|pack|glyphs|recipes|sounds|dialogs|paintings|assets)[\\/][^\s'"",;()\[\]]+?\.(?:ya?ml|json|png|mcmeta|ogg))",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Word = new(@"[a-z0-9_\-]+", RegexOptions.Compiled);

    private sealed record Raw(int Line, string Time, string Level, string Thread, string Message, List<string> Stack);

    public static LogReport AnalyzeFile(string logPath, Options? opts = null) =>
        Analyze(File.ReadAllLines(logPath), opts);

    public static LogReport Analyze(IReadOnlyList<string> lines, Options? opts = null)
    {
        opts ??= new Options();
        var report = new LogReport { TotalLines = lines.Count };

        // ---- records: a timestamped line plus its continuation lines (stack traces)
        var raws = new List<Raw>();
        for (int i = 0; i < lines.Count; i++)
        {
            var l = Ansi.Replace(lines[i], "").TrimEnd();
            var m = Prefix.Match(l);
            if (m.Success)
            {
                var lvl = m.Groups["lvl2"].Success ? m.Groups["lvl2"].Value : m.Groups["lvl1"].Value;
                raws.Add(new Raw(i + 1, m.Groups["time"].Value, lvl, m.Groups["thread"].Value, m.Groups["msg"].Value, new List<string>()));
            }
            else if (raws.Count > 0 && l.Length > 0) raws[^1].Stack.Add(l.Trim());
            else if (l.Length > 0) raws.Add(new Raw(i + 1, "", "", "", l, new List<string>()));
        }

        // ---- section since the last Nexo load
        int start = 0;
        if (!opts.WholeLog)
        {
            var anchors = opts.Profile.Log.Anchors.Select(a => new Regex(a, RegexOptions.IgnoreCase)).ToList();
            bool found = false;
            for (int i = raws.Count - 1; i >= 0; i--)
                if (anchors.Any(a => a.IsMatch(raws[i].Message))) { start = i; found = true; break; }
            // "/nexo reload all" logs one "Successfully reloaded <part>" line per part (dialogs, configs, items,
            // recipes…): go back to the earliest anchor of that burst, over the Nexo lines right before it (no pause > 10 s)
            for (int j = start; found && j > 0 && IsNexo(raws[j - 1].Message) && Seconds(raws[j].Time) is int t1
                     && Seconds(raws[j - 1].Time) is int t0 && t1 - t0 is >= 0 and <= 10; j--)
                if (anchors.Any(a => a.IsMatch(raws[j - 1].Message))) start = j - 1;
            if (found) report.StartText = StripNexoTag(raws[start].Message);
        }
        if (start < raws.Count) report.StartLine = raws[start].Line;

        var patterns = opts.Profile.Log.Patterns.Select(p => (P: p, Rx: new Regex(p.Regex, RegexOptions.CultureInvariant))).ToList();
        var index = ManifestIndex.Build(opts.NexoDir);
        report.HasManifest = index != null;
        var seen = new Dictionary<string, LogEntry>(StringComparer.Ordinal);

        for (int i = start; i < raws.Count; i++)
        {
            var r = raws[i];
            bool nexoLine = IsNexo(r.Message);
            var msg = StripNexoTag(r.Message);
            LogEntry? e = null;

            foreach (var (p, rx) in patterns)
            {
                var m = rx.Match(msg);
                if (!m.Success) continue;
                if (p.Severity == "skip") goto next;
                e = new LogEntry
                {
                    Line = r.Line, Time = r.Time, Level = r.Level, Message = msg, PatternId = p.Id,
                    Severity = ParseSeverity(p.Severity), FixupId = p.Fixup,
                    Args = p.Args.Select(a => m.Groups[a].Success ? m.Groups[a].Value : "").ToList(),
                };
                foreach (var g in new[] { "file", "model", "item", "texture", "atlas" })
                    if (m.Groups[g].Success) e.Refs.Add(g + "=" + m.Groups[g].Value);
                // pattern without model/item/file groups (e.g. "Failed to deserialize <anything>"): read refs from the text
                if (e.Refs.Count == 0) foreach (var t in GenericRefs(msg + "\n" + string.Join("\n", r.Stack.Take(3)), index)) e.Refs.Add(t);
                Classify(e, index, p.Ignore, p.NexoHandles);
                break;
            }

            if (e == null)
            {
                bool bad = r.Level is "WARN" or "ERROR" or "SEVERE" or "WARNING";
                bool nexoStack = r.Stack.Any(s => s.Contains("com.nexomc", StringComparison.Ordinal));
                if (!((nexoLine && (bad || Keywords.IsMatch(msg))) || (bad && nexoStack))) continue;
                e = new LogEntry
                {
                    Line = r.Line, Time = r.Time, Level = r.Level, Message = msg, PatternId = "generic",
                    Severity = r.Level is "ERROR" or "SEVERE" || r.Stack.Count > 0 ? IssueSeverity.Error : IssueSeverity.Warning,
                    Args = new[] { msg },
                };
                foreach (var t in GenericRefs(msg + "\n" + string.Join("\n", r.Stack.Take(3)), index)) e.Refs.Add(t);
                Classify(e, index, false, false);
            }
            e.Stack.AddRange(r.Stack.Take(40));

            var key = e.PatternId + "\u0001" + e.Message;
            if (seen.TryGetValue(key, out var prev)) { prev.Count++; continue; }
            seen[key] = e;
            report.Entries.Add(e);
            next:;
        }

        report.Entries.Sort((a, b) =>
        {
            int c = a.Origin.CompareTo(b.Origin);
            if (c != 0) return c;
            c = a.Severity.CompareTo(b.Severity);
            return c != 0 ? c : a.Line.CompareTo(b.Line);
        });
        return report;
    }

    private static bool IsNexo(string msg) =>
        msg.StartsWith("Nexo |", StringComparison.Ordinal) || msg.StartsWith("[Nexo]", StringComparison.Ordinal)
        || msg.StartsWith("Nexo:", StringComparison.Ordinal);

    private static int? Seconds(string time)
    {
        var p = time.Split(':');
        return p.Length == 3 && int.TryParse(p[0], out var h) && int.TryParse(p[1], out var m) && int.TryParse(p[2], out var s)
            ? h * 3600 + m * 60 + s : null;
    }

    private static string StripNexoTag(string msg)
    {
        if (msg.StartsWith("Nexo |", StringComparison.Ordinal)) return msg[6..].Trim();
        return msg;
    }

    private static IssueSeverity ParseSeverity(string s) => s.ToLowerInvariant() switch
    {
        "warning" or "warn" => IssueSeverity.Warning,
        "info" => IssueSeverity.Info,
        _ => IssueSeverity.Error,
    };

    private static IEnumerable<string> GenericRefs(string text, ManifestIndex? index)
    {
        foreach (Match m in FileRef.Matches(text)) yield return "file=" + m.Groups["rel"].Value.Replace('\\', '/');
        foreach (Match m in KeyRef.Matches(text))
        {
            var k = m.Groups[1].Value.TrimEnd('.');
            if (k.StartsWith("http", StringComparison.Ordinal) || k.Count(c => c == ':') != 1) continue;
            yield return "key=" + k;
        }
        if (index != null)
            foreach (Match m in Word.Matches(text))
                if (index.ItemFile.ContainsKey(m.Value)) yield return "item=" + m.Value;
    }

    /// <summary>Sets Origin, File, LocalPath and the hint of an entry from its refs.</summary>
    private static void Classify(LogEntry e, ManifestIndex? index, bool ignore, bool nexoHandles)
    {
        e.Origin = LogOrigin.Other;
        if (ignore || index == null) { Finish(e, nexoHandles); return; }

        string? stale = null;
        // a "model uses texture" problem belongs to the model; texture refs only count when nothing else matched
        foreach (var r in e.Refs.OrderBy(r => r.StartsWith("texture=") ? 1 : 0))
        {
            int eq = r.IndexOf('=');
            var kind = r[..eq];
            var val = r[(eq + 1)..];
            IEnumerable<string> candidates = kind switch
            {
                "file" => new[] { NormRel(val) },
                "model" => new[] { AssetPath(val, "models", ".json") },
                "texture" => new[] { AssetPath(PackValidator.StripPng(val), "textures", ".png") },
                "key" => new[] { AssetPath(val, "models", ".json"), AssetPath(PackValidator.StripPng(val), "textures", ".png") },
                _ => Array.Empty<string>(),
            };
            if (kind == "item")
            {
                if (index.ItemFile.TryGetValue(val, out var f)) { SetApp(e, index, f); break; }
                continue;
            }
            foreach (var c in candidates)
            {
                if (c.Length == 0) continue;
                var hit = index.Find(c);
                if (hit != null) { SetApp(e, index, hit); goto done; }
                stale ??= index.StaleGuess(c);
            }
            // a model Nexo generates from an item's texture list (pulling_textures…) is no file: blame that item config
            if (kind == "model" && index.ItemYmlFor(PackValidator.NormKey(val)) is string yml) { SetApp(e, index, yml); goto done; }
        }
        done:
        if (e.Origin == LogOrigin.Other && stale != null && kindIsNotTextureOnly(e))
        {
            e.Origin = LogOrigin.Stale;
            e.File = stale;
            e.HintKey = "log.hint.stale";
            e.HintArgs.Add(stale);
            return;
        }
        Finish(e, nexoHandles);

        static bool kindIsNotTextureOnly(LogEntry x) => x.Refs.Any(r => !r.StartsWith("texture="));
    }

    private static void SetApp(LogEntry e, ManifestIndex index, string rel)
    {
        e.Origin = LogOrigin.App;
        e.File = rel;
        if (index.NexoDir != null)
        {
            var full = Path.Combine(index.NexoDir, rel.Replace('/', Path.DirectorySeparatorChar));
            if (System.IO.File.Exists(full)) e.LocalPath = full;
        }
    }

    private static void Finish(LogEntry e, bool nexoHandles)
    {
        if (nexoHandles) { e.HintKey = "log.hint.nexo-auto"; return; }
        if (e.Origin == LogOrigin.App && e.FixupId == "texture.power-of-two") e.HintKey = "log.hint.pow2"; // an option, not a fix to enable
        else if (e.Origin == LogOrigin.App && e.FixupId != null) { e.HintKey = "log.hint.fixup"; e.HintArgs.Add(e.FixupId); }
    }

    /// <summary>"ns:path" → "assets/ns/&lt;folder&gt;/path&lt;ext&gt;" (no namespace = minecraft).</summary>
    private static string AssetPath(string key, string folder, string ext)
    {
        key = PackValidator.NormKey(key);
        int c = key.IndexOf(':');
        var ns = key[..c];
        var path = key[(c + 1)..];
        if (path.Length == 0) return "";
        if (path.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) path = path[..^ext.Length];
        return $"assets/{ns}/{folder}/{path}{ext}";
    }

    private static string NormRel(string p)
    {
        p = p.Replace('\\', '/');
        int i = p.IndexOf("plugins/Nexo/", StringComparison.OrdinalIgnoreCase);
        return i >= 0 ? p[(i + "plugins/Nexo/".Length)..] : p.TrimStart('/');
    }

    /// <summary>Lookups over the output manifest.</summary>
    private sealed class ManifestIndex
    {
        public string? NexoDir { get; private init; }
        private readonly HashSet<string> _files = new(StringComparer.Ordinal);
        /// <summary>"assets/ns/..." → manifest paths ending with it.</summary>
        private readonly Dictionary<string, List<string>> _bySuffix = new(StringComparer.Ordinal);
        /// <summary>"assets/ns/" → pack roots (manifest prefix before it, e.g. "pack/external_packs/ItemsAdder/").</summary>
        private readonly Dictionary<string, SortedSet<string>> _nsRoots = new(StringComparer.Ordinal);
        private readonly HashSet<string> _dirs = new(StringComparer.Ordinal);
        public Dictionary<string, string> ItemFile { get; } = new(StringComparer.Ordinal);

        public static ManifestIndex? Build(string? nexoDir)
        {
            if (string.IsNullOrEmpty(nexoDir)) return null;
            var m = OutputManifest.Load(nexoDir);
            if (m == null) return null;
            var ix = new ManifestIndex { NexoDir = nexoDir };
            foreach (var e in m.Files.Values)
            {
                var p = e.Path.Replace('\\', '/');
                ix._files.Add(p);
                int slash = p.LastIndexOf('/');
                if (slash > 0) ix._dirs.Add(p[..slash]);
                int a = p.IndexOf("assets/", StringComparison.Ordinal);
                if (a >= 0 && (a == 0 || p[a - 1] == '/'))
                {
                    var suffix = p[a..];
                    if (!ix._bySuffix.TryGetValue(suffix, out var l)) ix._bySuffix[suffix] = l = new List<string>();
                    l.Add(p);
                    int nsEnd = suffix.IndexOf('/', "assets/".Length);
                    if (nsEnd > 0)
                    {
                        var ns = suffix[..(nsEnd + 1)];
                        if (!ix._nsRoots.TryGetValue(ns, out var roots)) ix._nsRoots[ns] = roots = new SortedSet<string>(StringComparer.Ordinal);
                        roots.Add(p[..a]);
                    }
                }
                foreach (var id in e.Ids) ix.ItemFile.TryAdd(id, p);
            }
            return ix;
        }

        private Dictionary<string, string>? _keyYml;
        /// <summary>App item config (manifest path) whose text names this "ns:path" key, or null.</summary>
        public string? ItemYmlFor(string key)
        {
            if (_keyYml == null)
            {
                _keyYml = new(StringComparer.Ordinal);
                foreach (var p in _files.Where(p => p.StartsWith("items/", StringComparison.Ordinal) && p.EndsWith(".yml", StringComparison.Ordinal)))
                {
                    var full = NexoDir == null ? null : Path.Combine(NexoDir, p.Replace('/', Path.DirectorySeparatorChar));
                    if (full == null || !System.IO.File.Exists(full)) continue;
                    foreach (Match m in KeyRef.Matches(System.IO.File.ReadAllText(full))) _keyYml.TryAdd(PackValidator.NormKey(m.Groups[1].Value), p);
                }
            }
            return _keyYml.TryGetValue(key, out var f) ? f : null;
        }

        /// <summary>Manifest path for a Nexo-relative path or an "assets/..." suffix, or null.</summary>
        public string? Find(string relOrSuffix)
        {
            if (_files.Contains(relOrSuffix)) return relOrSuffix;
            if (relOrSuffix.StartsWith("assets/", StringComparison.Ordinal) && _bySuffix.TryGetValue(relOrSuffix, out var l)) return l[0];
            return null;
        }

        /// <summary>
        /// Where a missing file would sit if an earlier run wrote it: same namespace (assets/ns/) or same folder as
        /// files in the manifest, and not present in the local output. Null when the app has nothing there.
        /// </summary>
        public string? StaleGuess(string relOrSuffix)
        {
            string? guess = null;
            if (relOrSuffix.StartsWith("assets/", StringComparison.Ordinal))
            {
                int nsEnd = relOrSuffix.IndexOf('/', "assets/".Length);
                if (nsEnd > 0 && _nsRoots.TryGetValue(relOrSuffix[..(nsEnd + 1)], out var roots) && roots.Count == 1)
                    guess = roots.Min + relOrSuffix;
                // the namespace is vanilla's (minecraft:) or shared by several packs: no single place to point at
            }
            else
            {
                int slash = relOrSuffix.LastIndexOf('/');
                if (slash > 0 && _dirs.Contains(relOrSuffix[..slash])) guess = relOrSuffix;
            }
            if (guess == null || guess.Contains("/assets/minecraft/", StringComparison.Ordinal) || guess.StartsWith("assets/minecraft/")) return null;
            if (NexoDir != null && System.IO.File.Exists(Path.Combine(NexoDir, guess.Replace('/', Path.DirectorySeparatorChar)))) return null;
            return guess;
        }
    }
}
