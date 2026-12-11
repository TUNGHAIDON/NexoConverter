namespace NexoConverter.Core;

/// <summary>A detected plugin data folder inside the input.</summary>
public sealed record PluginRoot(string Path, IConverter Converter)
{
    public string Name => Converter.Name;
    /// <summary>The .zip this root was extracted from (dropped zip or a zip inside the dropped folder); null for plain folders.</summary>
    public string? Origin { get; init; }
}

public sealed class RunResult
{
    public string OutputNexo { get; init; } = "";
    public string? ZipPath { get; set; }
    public int FilesWritten { get; set; }
    public int FilesSkipped { get; set; }
    public int FilesOverwritten { get; set; }
    /// <summary>Files saved under a numbered name (ConflictMode.Rename).</summary>
    public int FilesRenamed { get; set; }
    public int Warnings { get; set; }
    public int Errors { get; set; }
    public List<string> SkippedFiles { get; } = new();
    /// <summary>Relative paths (forward slashes, relative to the Nexo folder) of every file this run produced.</summary>
    public List<string> ProducedFiles { get; } = new();
    public TimeSpan Duration { get; set; }
}

/// <summary>
/// An opened input (folder or .zip). Zips are extracted once into a temp folder so the UI can scan and then
/// convert without extracting twice. Dispose removes temp data.
/// </summary>
public sealed class InputSession : IDisposable
{
    public string Input { get; }
    public string SourceDir { get; }
    public IReadOnlyList<PluginRoot> Roots { get; }
    private readonly string _temp;

    private InputSession(string input, string sourceDir, IReadOnlyList<PluginRoot> roots, string temp)
    { Input = input; SourceDir = sourceDir; Roots = roots; _temp = temp; }

    /// <summary>Roots left out because another root holds the same pack (e.g. the Oraxen copy of an ItemsAdder pack, or an "Old Version" folder).</summary>
    public IReadOnlyList<SkippedRoot> SkippedRoots { get; private init; } = Array.Empty<SkippedRoot>();
    /// <summary>When nothing convertible was found: other plugin folders / file kinds seen in the input (MMOItems, ModelEngine, .bbmodel ...).</summary>
    public IReadOnlyList<string> Unsupported { get; private init; } = Array.Empty<string>();

    private static readonly string[] KnownOtherPlugins =
    { "MMOItems", "ModelEngine", "MythicMobs", "MythicLib", "MMOCore", "MCCosmetics", "HMCCosmetics", "CosmeticsCore",
      "MagicCosmetics", "MythicCrucible", "ExecutableItems" };

    private static List<string> FindUnsupported(string src)
    {
        var found = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = MaxSearchDepth };
            foreach (var d in Directory.EnumerateDirectories(src, "*", opts))
            {
                var n = System.IO.Path.GetFileName(d);
                var k = KnownOtherPlugins.FirstOrDefault(p => p.Equals(n, StringComparison.OrdinalIgnoreCase));
                if (k != null) found.Add(k);
            }
            if (Directory.EnumerateFiles(src, "*.bbmodel", opts).Any()) found.Add(".bbmodel (Blockbench)");
            if (Directory.EnumerateFiles(src, "pack.mcmeta", opts).Any()) found.Add("resource pack (pack.mcmeta)");
        }
        catch { }
        return found.ToList();
    }

    public static InputSession Open(string input, IEnumerable<IConverter> converters, string? onlyConverter = null,
        string preferSource = "ItemsAdder", CancellationToken ct = default)
    {
        input = System.IO.Path.GetFullPath(input);
        var temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nexoconv-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(temp);
        try
        {
            string src = input;
            var map = new Dictionary<string, (string Real, bool InZip)>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(input))
            {
                if (!input.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Input must be a folder or a .zip file");
                src = System.IO.Path.Combine(temp, "input");
                FileUtil.Unzip(input, src, ct);
                map[src] = (input, true);
            }
            else if (!Directory.Exists(input)) throw new IOException("Input not found: " + input);

            var list = converters.Where(c => onlyConverter == null || c.Name.Equals(onlyConverter, StringComparison.OrdinalIgnoreCase)).ToList();
            var roots = new List<PluginRoot>();
            var looseNs = new List<string>();
            var ia = list.FirstOrDefault(c => c.Name.Equals("ItemsAdder", StringComparison.OrdinalIgnoreCase));
            Search(src, 0, list, roots, ia != null ? looseNs : null, new SearchCtx { Temp = temp, Origin = File.Exists(input) ? input : null, Ct = ct, Map = map });
            ct.ThrowIfCancellationRequested();
            if (ia != null && looseNs.Count > 0)
                foreach (var synthetic in WrapLooseNamespaces(looseNs, roots, temp, map, ct))
                    roots.Add(new PluginRoot(synthetic, ia));
            ct.ThrowIfCancellationRequested();
            var skipped = RootDeduper.Deduplicate(roots, preferSource);
            var unsupported = roots.Count == 0 ? FindUnsupported(src) : new List<string>();
            ct.ThrowIfCancellationRequested();
            return new InputSession(input, src, roots, temp) { SkippedRoots = skipped, Unsupported = unsupported, _realMap = map };
        }
        catch
        {
            try { FileUtil.DeleteRecursively(temp); } catch { }
            throw;
        }
    }

    /// <summary>Temp folder (extracted zip / copied loose namespace) → the real file or folder it came from.</summary>
    private Dictionary<string, (string Real, bool InZip)> _realMap = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Where a path seen during the scan really lives: paths inside the temp copy of a .zip map to that .zip
    /// (<c>InZip</c> = true), paths inside a copied loose namespace map to the original folder. Other paths are returned unchanged.
    /// </summary>
    public (string Path, bool InZip, string Inner) ResolveReal(string path)
    {
        var full = System.IO.Path.GetFullPath(path).TrimEnd('\\', '/');
        // longest matching prefix wins (a zip inside a zip, a loose namespace inside an extracted zip)
        foreach (var kv in _realMap.OrderByDescending(k => k.Key.Length))
        {
            var key = kv.Key.TrimEnd('\\', '/');
            if (full.Equals(key, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(key + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                var rest = full.Length > key.Length ? full[(key.Length + 1)..] : "";
                if (kv.Value.InZip)
                {
                    rest = rest.Replace('\\', '/');
                    // a zip that itself came out of the dropped zip: show the outer zip
                    var outer = ResolveReal(kv.Value.Real);
                    if (outer.InZip)
                        return (outer.Path, true, outer.Inner + (rest.Length > 0 ? " › " + rest : ""));
                    return (kv.Value.Real, true, rest);
                }
                return ResolveReal(rest.Length == 0 ? kv.Value.Real : System.IO.Path.Combine(kv.Value.Real, rest));
            }
        }
        return (full, false, "");
    }

    /// <summary>How deep below the dropped folder plugin roots / namespace folders are searched.</summary>
    public const int MaxSearchDepth = 7;

    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    { "assets", "textures", "models", "sounds", "font", "lang", "shaders", "optifine", "__MACOSX", ".git", "node_modules" };

    /// <summary>Zips found inside the input are extracted and searched too (packs often sit next to each other as .zip).</summary>
    private sealed class SearchCtx
    {
        public required string Temp;
        public int ZipCount;
        public long ZipBytes;
        public string? Origin;
        public CancellationToken Ct;
        public required Dictionary<string, (string Real, bool InZip)> Map;
    }
    private const int MaxNestedZips = 60;
    private const long MaxNestedZipBytes = 2L << 30;

    private static void Search(string dir, int depth, List<IConverter> cands, List<PluginRoot> found, List<string>? looseNs, SearchCtx ctx)
    {
        ctx.Ct.ThrowIfCancellationRequested();
        foreach (var c in cands)
            if (c.Detect(dir)) { found.Add(new PluginRoot(dir, c) { Origin = ctx.Origin }); return; }
        if (looseNs != null && IsIaNamespaceDir(dir)) { looseNs.Add(dir); return; }
        if (depth >= MaxSearchDepth) return;
        foreach (var child in FileUtil.List(dir))
        {
            if (Directory.Exists(child))
            {
                if (!SkipDirs.Contains(System.IO.Path.GetFileName(child)))
                    Search(child, depth + 1, cands, found, looseNs, ctx);
            }
            else if (child.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                var len = new FileInfo(child).Length;
                if (ctx.ZipCount >= MaxNestedZips || ctx.ZipBytes + len > MaxNestedZipBytes) continue;
                var target = System.IO.Path.Combine(ctx.Temp, "zips", (++ctx.ZipCount).ToString(), System.IO.Path.GetFileNameWithoutExtension(child));
                ctx.ZipBytes += len;
                try { FileUtil.Unzip(child, target, ctx.Ct); }
                catch (OperationCanceledException) { throw; }
                catch { continue; }
                ctx.Map[target] = (child, true);
                var saved = ctx.Origin;
                ctx.Origin = child;
                Search(target, depth + 1, cands, found, looseNs, ctx);
                ctx.Origin = saved;
            }
        }
    }

    /// <summary>
    /// A bare ItemsAdder namespace folder (what normally lives in ItemsAdder/contents/&lt;ns&gt;): it has configs/
    /// (or config/) with an IA YAML (info.namespace / items / font_images ...) or a resourcepack/assets folder
    /// next to such YAML.
    /// </summary>
    public static bool IsIaNamespaceDir(string dir)
    {
        if (!Directory.Exists(dir)) return false;
        string name = System.IO.Path.GetFileName(dir);
        if (name.Equals("contents", StringComparison.OrdinalIgnoreCase)) return false;
        bool hasCfgDir = false;
        foreach (var cfg in new[] { "configs", "config" })
        {
            // exact (lower-case) name: a "Configs" folder holding several plugin setups is not a namespace
            var p = Directory.EnumerateDirectories(dir).FirstOrDefault(d => System.IO.Path.GetFileName(d) == cfg);
            if (p == null) continue;
            // a folder with whole plugin setups inside (ItemsAdder/, Oraxen/, Nexo/ ...) is a container, not a namespace
            if (Directory.EnumerateDirectories(p).Any(d => KnownSetupDirs.Contains(System.IO.Path.GetFileName(d)))) continue;
            hasCfgDir = true;
            if (HasIaYaml(p)) return true;
        }
        bool hasPack = Directory.Exists(System.IO.Path.Combine(dir, "resourcepack", "assets"))
                       || Directory.Exists(System.IO.Path.Combine(dir, "resource_pack", "assets"));
        // resourcepack + IA yaml directly inside the folder (some packs skip configs/)
        return hasPack && (hasCfgDir || HasIaYaml(dir, SearchOption.TopDirectoryOnly));
    }

    private static readonly HashSet<string> KnownSetupDirs = new(StringComparer.OrdinalIgnoreCase)
    { "ItemsAdder", "Oraxen", "Nexo", "contents", "HMCCosmetics", "CosmeticsCore", "MagicCosmetics", "MMOItems", "ModelEngine", "MythicMobs" };

    private static bool HasIaYaml(string dir, SearchOption opt = SearchOption.AllDirectories)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.y*ml", new EnumerationOptions
                     { RecurseSubdirectories = opt == SearchOption.AllDirectories, IgnoreInaccessible = true, MaxRecursionDepth = 3 }))
            {
                string text;
                try { using var r = new StreamReader(f); var buf = new char[16384]; int n = r.Read(buf, 0, buf.Length); text = new string(buf, 0, n); }
                catch { continue; }
                if (System.Text.RegularExpressions.Regex.IsMatch(text,
                        @"^(info|items|font_images|recipes|armors_rendering|equipments|categories|loots|emotes):",
                        System.Text.RegularExpressions.RegexOptions.Multiline)
                    && (text.Contains("namespace:") || text.Contains("resource:") || text.Contains("path:")))
                    return true;
            }
        }
        catch { }
        return false;
    }

    /// <summary>
    /// Copies loose namespace folders into temp/loose/ItemsAdder/contents/&lt;name&gt; so the normal ItemsAdder
    /// converter can handle them. Namespaces already present inside a detected ItemsAdder root are skipped.
    /// </summary>
    /// <summary>One synthetic root per namespace, so duplicate detection works per pack.</summary>
    private static List<string> WrapLooseNamespaces(List<string> nsDirs, List<PluginRoot> roots, string temp,
        Dictionary<string, (string Real, bool InZip)> map, CancellationToken ct)
    {
        var result = new List<string>();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in roots)
        {
            var c = System.IO.Path.Combine(r.Path, "contents");
            if (Directory.Exists(c))
                foreach (var d in Directory.EnumerateDirectories(c)) known.Add(System.IO.Path.GetFileName(d));
        }
        int n = 0;
        foreach (var ns in nsDirs)
        {
            var name = System.IO.Path.GetFileName(ns);
            if (known.Contains(name)) continue;
            var root = System.IO.Path.Combine(temp, "loose", (++n).ToString(), "ItemsAdder");
            var copy = System.IO.Path.Combine(root, "contents", name);
            FileUtil.CopyRecursively(ns, copy, ct: ct);
            map[copy] = (ns, false);
            map[root] = (System.IO.Path.GetDirectoryName(ns) ?? ns, false);
            known.Add(name);
            result.Add(root);
        }
        return result;
    }

    internal string NewTempDir(string name)
    {
        var d = System.IO.Path.Combine(_temp, name);
        if (Directory.Exists(d)) FileUtil.DeleteRecursively(d);
        Directory.CreateDirectory(d);
        return d;
    }

    public void Dispose()
    {
        try { FileUtil.DeleteRecursively(_temp); } catch { }
    }
}

/// <summary>Orchestrates conversion: work copy -> converter -> staging -> sanitize -> merge into output (+zip).</summary>
public static class ConversionRunner
{
    /// <summary>Convenience: open, convert all detected roots, dispose.</summary>
    public static RunResult Run(string input, string outputDir, IEnumerable<IConverter> converters, ConvertOptions opts,
        ILog log, string? onlyConverter = null, CancellationToken ct = default)
    {
        using var session = InputSession.Open(input, converters, onlyConverter, ct: ct);
        return Run(session, session.Roots, outputDir, opts, log, ct);
    }

    /// <summary>Pack id for a plain resource pack root: its folder name, or the input's name when the root is the extracted zip itself.</summary>
    public static string PackDisplayId(InputSession session, PluginRoot root)
    {
        var p = System.IO.Path.GetFullPath(root.Path).TrimEnd('\\', '/');
        string name = System.IO.Path.GetFileName(p);
        if (p.Equals(System.IO.Path.GetFullPath(session.SourceDir).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
            || name.Equals("input", StringComparison.OrdinalIgnoreCase) && p.Contains("nexoconv-"))
            name = System.IO.Path.GetFileNameWithoutExtension(root.Origin ?? session.Input);
        return ResourcePackConverter.PackId(name);
    }

    /// <summary>Config YAML (items/, glyphs/, recipes/ ...) can be saved under another name; pack files cannot.</summary>
    internal static bool IsRenamableConfig(string rel)
    {
        if (rel.StartsWith("pack/", StringComparison.OrdinalIgnoreCase)) return false;
        if (rel.Equals("converter.yml", StringComparison.OrdinalIgnoreCase)) return false;
        return rel.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>items/foo.yml -> items/foo_1.yml, foo_2.yml ... (first name not taken); null if one of them already has the same content as source.</summary>
    internal static (string rel, string full)? NextFreeName(string nexo, string rel, string source)
    {
        string dir = System.IO.Path.GetDirectoryName(rel.Replace('/', System.IO.Path.DirectorySeparatorChar)) ?? "";
        string stem = System.IO.Path.GetFileNameWithoutExtension(rel);
        string ext = System.IO.Path.GetExtension(rel);
        for (int i = 1; ; i++)
        {
            string name = $"{stem}_{i}{ext}";
            string full = System.IO.Path.Combine(nexo, dir, name);
            if (!File.Exists(full))
                return ((dir.Length > 0 ? dir.Replace('\\', '/') + "/" : "") + name, full);
            if (FileUtil.SameContent(source, full)) return null;
        }
    }

    public static RunResult Run(InputSession session, IEnumerable<PluginRoot> roots, string outputDir, ConvertOptions opts,
        ILog log, CancellationToken ct = default)
    {
        var started = DateTime.UtcNow;
        var counting = new CountingLog(log);
        var rootList = roots.ToList();
        if (rootList.Count == 0)
            throw new IOException("No Oraxen/ItemsAdder data folder found in " + session.Input
                                  + (session.Unsupported.Count > 0 ? " (found only: " + string.Join(", ", session.Unsupported) + " - not supported)" : ""));
        foreach (var s in session.SkippedRoots)
            counting.Warn($"Skipped {s.Root.Name} at {s.Root.Path}: {s.Reason}");

        string nexo = System.IO.Path.Combine(System.IO.Path.GetFullPath(outputDir), "Nexo");
        if (nexo.StartsWith(System.IO.Path.GetFullPath(session.SourceDir) + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The output folder must not be inside the input folder");
        var result = new RunResult { OutputNexo = nexo };
        string staging = session.NewTempDir("staging");
        var usedPackNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < rootList.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var root = rootList[i];
            var c = root.Converter;
            counting.Info($"== {c.Name} detected at: {root.Path}");
            string work = System.IO.Path.Combine(session.NewTempDir("work" + i), c.Name);
            opts.Excluded.TryGetValue(System.IO.Path.GetFullPath(root.Path), out var excluded);
            FileUtil.CopyRecursively(root.Path, work, include: rel => !IsExcluded(rel, excluded));
            if (c is ResourcePackConverter)
            {
                Directory.CreateDirectory(work);
                var name = PackDisplayId(session, root);
                for (int n = 2; !usedPackNames.Add(name); n++) name = PackDisplayId(session, root) + "_" + n;
                File.WriteAllText(System.IO.Path.Combine(work, ResourcePackConverter.NameFile), name);
                if (excluded != null && excluded.Contains(ResourcePackConverter.ItemsMarker))
                    File.WriteAllText(System.IO.Path.Combine(work, ResourcePackConverter.NoItemsFile), "");
            }
            var scoped = new ScopedProgressLog(counting, i, rootList.Count);
            try
            {
                c.Convert(work, staging, opts, scoped, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                counting.Error($"{c.Name} conversion failed", e);
            }
        }

        ct.ThrowIfCancellationRequested();
        // features the user switched off (elytras, sounds ...): no-op when everything is on
        FeatureFilter.Apply(staging, opts, counting, ct);
        // fix mode only: duplicate item ids across files, CustomArmor items without an equippable component
        ItemFixups.Apply(staging, nexo, opts, counting, ct);
        if (opts.SanitizePack && opts.ConvertResourcePack)
        {
            PackSanitizer.Sanitize(System.IO.Path.Combine(staging, "pack"), counting);
            // items already in the output folder may use a staged model too, so both folders count as references
            PackSanitizer.PruneOrphanBrokenModels(counting, staging, nexo);
        }

        // merge staging -> output
        log.Progress(0.97, "merge");
        Directory.CreateDirectory(nexo);
        // a merged converter.yml is still part of this run's output (the push page must upload/merge it)
        if (MergeConverterYml(staging, nexo, counting)) { result.FilesWritten++; result.ProducedFiles.Add("converter.yml"); }
        foreach (var f in FileUtil.WalkFiles(staging))
        {
            var rel = FileUtil.Rel(staging, f);
            var target = System.IO.Path.Combine(nexo, rel);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            if (File.Exists(target))
            {
                if (opts.Conflict == ConflictMode.Rename)
                {
                    if (FileUtil.SameContent(f, target))
                    {
                        result.FilesSkipped++;
                        result.SkippedFiles.Add(rel);
                        continue; // identical file already there: nothing to rename
                    }
                    if (IsRenamableConfig(rel))
                    {
                        var free = NextFreeName(nexo, rel, f);
                        if (free == null)
                        {
                            result.FilesSkipped++;
                            result.SkippedFiles.Add(rel);
                            continue; // an identical numbered copy already exists
                        }
                        var (newRel, newTarget) = free.Value;
                        File.Copy(f, newTarget, false);
                        result.FilesWritten++;
                        result.FilesRenamed++;
                        result.ProducedFiles.Add(newRel);
                        counting.Warn($"<gold>{rel}</gold> already exists, saved as <gold>{newRel}</gold>");
                        continue;
                    }
                    // pack assets are referenced by path; renaming would break models, so keep the existing file
                    result.FilesSkipped++;
                    result.SkippedFiles.Add(rel);
                    counting.Warn($"Skipping copying of <gold>{rel}</gold> as it already exists (assets are not renamed)...");
                    continue;
                }
                if (opts.Conflict == ConflictMode.Skip)
                {
                    result.FilesSkipped++;
                    result.SkippedFiles.Add(rel);
                    counting.Warn($"Skipping copying of <gold>{rel}</gold> as it already exists...");
                    continue;
                }
                result.FilesOverwritten++;
            }
            File.Copy(f, target, true);
            result.FilesWritten++;
            result.ProducedFiles.Add(rel);
        }

        if (opts.ZipOutput)
        {
            var zip = System.IO.Path.Combine(System.IO.Path.GetFullPath(outputDir), "Nexo.zip");
            FileUtil.Zip(nexo, zip);
            result.ZipPath = zip;
            counting.Success("Wrote " + zip);
        }
        result.Warnings = counting.Warnings;
        result.Errors = counting.Errors;
        result.Duration = DateTime.UtcNow - started;
        log.Progress(1, "done");
        counting.Success($"Done. Output: {nexo}");
        return result;
    }

    private static bool IsExcluded(string rel, HashSet<string>? excluded)
    {
        if (excluded == null || excluded.Count == 0) return false;
        foreach (var e in excluded)
            if (rel.Equals(e, StringComparison.OrdinalIgnoreCase) || rel.StartsWith(e.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    /// <summary>converter.yml is merged at YAML level so changedItemIds are never lost to the Skip policy.</summary>
    private static bool MergeConverterYml(string staging, string nexo, ILog log)
    {
        var src = System.IO.Path.Combine(staging, "converter.yml");
        var dst = System.IO.Path.Combine(nexo, "converter.yml");
        if (!File.Exists(src) || !File.Exists(dst)) return false;
        try
        {
            var s = YamlIO.Load(src);
            var d = YamlIO.Load(dst);
            var sIds = Nodes.Map(s, "itemsadderConverter", "changedItemIds");
            var dIds = Nodes.MapOrCreate(d, "itemsadderConverter", "changedItemIds");
            int added = 0;
            if (sIds != null) foreach (var kv in sIds) { if (!Equals(dIds[kv.Key], kv.Value)) added++; dIds[kv.Key] = kv.Value; }
            Nodes.MergeKeepExisting(d, s);
            YamlIO.Save(d, dst);
            File.Delete(src);
            if (added > 0) log.Info($"Merged {added} changed item id(s) into existing converter.yml");
            return true;
        }
        catch (Exception e) { log.Error("Failed to merge converter.yml", e); return false; }
    }

    private sealed class CountingLog : ILog
    {
        private readonly ILog _inner;
        public int Warnings, Errors;
        public CountingLog(ILog inner) => _inner = inner;
        public void Log(LogLevel level, string message)
        {
            if (level == LogLevel.Warn) Interlocked.Increment(ref Warnings);
            if (level == LogLevel.Error) Interlocked.Increment(ref Errors);
            _inner.Log(level, message);
        }
        public void Progress(double fraction, string stage) => _inner.Progress(fraction, stage);
    }

    /// <summary>Maps a converter's 0..1 progress into its slice of the whole run (merge = last 5%).</summary>
    private sealed class ScopedProgressLog : ILog
    {
        private readonly ILog _inner; private readonly int _index, _count;
        public ScopedProgressLog(ILog inner, int index, int count) { _inner = inner; _index = index; _count = count; }
        public void Log(LogLevel level, string message) => _inner.Log(level, message);
        public void Progress(double fraction, string stage) =>
            _inner.Progress(0.95 * (_index + Math.Clamp(fraction, 0, 1)) / _count, stage);
    }
}
