namespace NexoConverter.Core;

/// <summary>A detected plugin data folder inside the input.</summary>
public sealed record PluginRoot(string Path, IConverter Converter)
{
    public string Name => Converter.Name;
    /// <summary>The .zip this root was extracted from (dropped zip or a zip inside the dropped folder); null for plain folders.</summary>
    public string? Origin { get; init; }
}

/// <summary>A contents/ folder scanned on its own. <paramref name="PluginFolder"/>: the ItemsAdder folder holding it (null
/// if none or inside a zip); <paramref name="HasGlyphCache"/>: that folder has storage/font_images_unicode_cache.yml.</summary>
public sealed record ContentsOnlyInput(string Contents, string? PluginFolder, bool HasGlyphCache);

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
    /// <summary>Folders and nested zips the search had to leave out, with the reason.</summary>
    public IReadOnlyList<string> Unreadable { get; private init; } = Array.Empty<string>();
    /// <summary>ItemsAdder contents/ folders scanned without their plugin folder. The glyph characters ItemsAdder
    /// assigned are kept in ItemsAdder/storage next to it, so glyphs get new characters unless that folder is picked.</summary>
    public IReadOnlyList<ContentsOnlyInput> ContentsOnly { get; private set; } = Array.Empty<ContentsOnlyInput>();
    /// <summary>Folders of loose models and textures (no assets/ structure) found in the input, built or not.</summary>
    public IReadOnlyList<string> LooseModelDirs { get; private init; } = Array.Empty<string>();
    /// <summary>Packs built from <see cref="LooseModelDirs"/> (empty when <see cref="LoosePackMode.Off"/>).</summary>
    public IReadOnlyList<LoosePackInfo> LoosePacks { get; private init; } = Array.Empty<LoosePackInfo>();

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
        string preferSource = "ItemsAdder", CancellationToken ct = default, Action<double>? progress = null,
        LoosePackMode loose = LoosePackMode.Off)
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
                // extracting the dropped zip is most of the work of opening it: 0..90 %
                FileUtil.Unzip(input, src, ct, progress == null ? null : f => progress(f * 0.9));
                map[src] = (input, true);
            }
            else if (!Directory.Exists(input)) throw new IOException("Input not found: " + input);

            var list = converters.Where(c => onlyConverter == null || c.Name.Equals(onlyConverter, StringComparison.OrdinalIgnoreCase)).ToList();
            var roots = new List<PluginRoot>();
            var looseNs = new List<string>();
            var ia = list.FirstOrDefault(c => c.Name.Equals("ItemsAdder", StringComparison.OrdinalIgnoreCase));
            var looseModels = new List<string>();
            var unreadable = new List<string>();
            Search(src, 0, list, roots, ia != null ? looseNs : null,
                new SearchCtx { Unreadable = unreadable, Temp = temp, Origin = File.Exists(input) ? input : null, Ct = ct, Map = map, LooseModels = looseModels });
            ct.ThrowIfCancellationRequested();
            if (ia != null && looseNs.Count > 0)
                foreach (var synthetic in WrapLooseNamespaces(looseNs, roots, temp, map, ct))
                    roots.Add(new PluginRoot(synthetic, ia));
            ct.ThrowIfCancellationRequested();
            var built = BuildLoosePacks(looseModels, loose, list, roots, temp, map, ct);
            var skipped = RootDeduper.Deduplicate(roots, preferSource);
            var unsupported = roots.Count == 0 ? FindUnsupported(src) : new List<string>();
            if (roots.Count == 0 && looseModels.Count > 0) unsupported.Insert(0, "loose models (.json + .png, no assets/)");
            if (roots.Count == 0) unsupported.AddRange(unreadable);
            ct.ThrowIfCancellationRequested();
            progress?.Invoke(1);
            var session = new InputSession(input, src, roots, temp)
            { SkippedRoots = skipped, Unsupported = unsupported, _realMap = map, LooseModelDirs = looseModels, LoosePacks = built, Unreadable = unreadable };
            if (ia != null)
            {
                var contentsOnly = new List<ContentsOnlyInput>();
                foreach (var d in looseNs.Where(IsIaContentsDir))
                {
                    var (real, inZip, _) = session.ResolveReal(d);
                    var parent = inZip ? null : System.IO.Path.GetDirectoryName(real);
                    if (parent != null && !ia.Detect(parent)) parent = null;
                    bool cache = parent != null && File.Exists(System.IO.Path.Combine(parent, "storage", "font_images_unicode_cache.yml"));
                    contentsOnly.Add(new ContentsOnlyInput(real, parent, cache));
                }
                session.ContentsOnly = contentsOnly;
            }
            return session;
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
        public List<string>? LooseModels;
        public required List<string> Unreadable;
    }
    private const int MaxNestedZips = 60;
    private const long MaxNestedZipBytes = 2L << 30;

    private static void Search(string dir, int depth, List<IConverter> cands, List<PluginRoot> found, List<string>? looseNs, SearchCtx ctx)
    {
        ctx.Ct.ThrowIfCancellationRequested();
        foreach (var c in cands)
            if (c.Detect(dir)) { found.Add(new PluginRoot(dir, c) { Origin = ctx.Origin }); return; }
        // an ItemsAdder contents/ folder picked on its own (its plugin folder was not part of the input): keep it
        // whole, like ItemsAdder loads it, instead of guessing which subfolders are namespaces
        if (looseNs != null && IsIaContentsDir(dir)) { looseNs.Add(dir); return; }
        if (looseNs != null && IsIaNamespaceDir(dir)) { looseNs.Add(dir); return; }
        // Blockbench exports side by side (sword.json + sword.png); subfolders are searched on
        if (ctx.LooseModels != null && LoosePack.IsLooseModelDir(dir)) ctx.LooseModels.Add(dir);
        if (depth >= MaxSearchDepth) return;
        foreach (var child in FileUtil.List(dir))
        {
            if (Directory.Exists(child))
            {
                if (SkipDirs.Contains(System.IO.Path.GetFileName(child))) continue;
                try { Search(child, depth + 1, cands, found, looseNs, ctx); }
                catch (UnauthorizedAccessException e) { ctx.Unreadable.Add($"{child}: {e.Message}"); }
            }
            else if (child.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                var len = new FileInfo(child).Length;
                if (ctx.ZipCount >= MaxNestedZips || ctx.ZipBytes + len > MaxNestedZipBytes) continue;
                var target = System.IO.Path.Combine(ctx.Temp, "zips", (++ctx.ZipCount).ToString(), System.IO.Path.GetFileNameWithoutExtension(child));
                ctx.ZipBytes += len;
                try { FileUtil.Unzip(child, target, ctx.Ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception e) { ctx.Unreadable.Add($"{child}: {e.Message}"); continue; }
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

    /// <summary>A folder named "contents" holding at least one ItemsAdder namespace (IA config YAML somewhere in a subfolder).</summary>
    public static bool IsIaContentsDir(string dir)
    {
        if (!Directory.Exists(dir) || !System.IO.Path.GetFileName(dir).Equals("contents", StringComparison.OrdinalIgnoreCase)) return false;
        try { return Directory.EnumerateDirectories(dir).Any(d => IsIaNamespaceDir(d) || HasIaYaml(d)); }
        catch { return false; }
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
    /// Copies loose namespace folders into temp/loose/N/ItemsAdder/contents/&lt;name&gt; (one synthetic root per
    /// namespace, so duplicate detection works per pack) and a whole contents/ folder into
    /// temp/loose/N/ItemsAdder/contents, so the normal ItemsAdder converter can handle them. Namespaces already
    /// present inside a detected ItemsAdder root (or a whole contents/ folder) are skipped.
    /// </summary>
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
        // whole contents/ folders first, so a loose copy of one of their namespaces is skipped
        foreach (var ns in nsDirs.OrderBy(d => IsIaContentsDir(d) ? 0 : 1))
        {
            var name = System.IO.Path.GetFileName(ns);
            bool whole = IsIaContentsDir(ns);
            if (!whole && known.Contains(name)) continue;
            var root = System.IO.Path.Combine(temp, "loose", (++n).ToString(), "ItemsAdder");
            var copy = whole ? System.IO.Path.Combine(root, "contents") : System.IO.Path.Combine(root, "contents", name);
            FileUtil.CopyRecursively(ns, copy, ct: ct);
            map[copy] = (ns, false);
            map[root] = (System.IO.Path.GetDirectoryName(ns) ?? ns, false);
            if (whole) foreach (var d in Directory.EnumerateDirectories(ns)) known.Add(System.IO.Path.GetFileName(d));
            else known.Add(name);
            result.Add(root);
        }
        return result;
    }

    /// <summary>
    /// Builds a pack from each loose model folder into temp/loosepack/N: a "Nexo" folder (passthrough converter)
    /// or an ItemsAdder/contents/&lt;ns&gt; namespace (ItemsAdder converter), depending on <paramref name="mode"/>.
    /// </summary>
    private static List<LoosePackInfo> BuildLoosePacks(List<string> dirs, LoosePackMode mode, List<IConverter> converters,
        List<PluginRoot> roots, string temp, Dictionary<string, (string Real, bool InZip)> map, CancellationToken ct)
    {
        var built = new List<LoosePackInfo>();
        if (mode == LoosePackMode.Off || dirs.Count == 0) return built;
        IConverter? conv = mode == LoosePackMode.Nexo
            ? converters.FirstOrDefault(c => c is NexoPassthroughConverter)
            : converters.FirstOrDefault(c => c.Name.Equals("ItemsAdder", StringComparison.OrdinalIgnoreCase));
        if (conv == null) return built;
        int n = 0;
        foreach (var dir in dirs)
        {
            ct.ThrowIfCancellationRequested();
            var baseDir = System.IO.Path.Combine(temp, "loosepack", (++n).ToString());
            try
            {
                string root;
                LoosePackInfo info;
                if (mode == LoosePackMode.Nexo)
                {
                    root = System.IO.Path.Combine(baseDir, "Nexo");
                    info = LoosePack.Build(dir, root, mode, ct);
                }
                else
                {
                    root = System.IO.Path.Combine(baseDir, "ItemsAdder");
                    var tmpNs = System.IO.Path.Combine(root, "contents", "_building");
                    info = LoosePack.Build(dir, tmpNs, mode, ct);
                    var ns = System.IO.Path.Combine(root, "contents", info.Namespace);
                    Directory.Move(tmpNs, ns);
                    map[ns] = (dir, false);
                }
                map[root] = (dir, false);
                roots.Add(new PluginRoot(root, conv) { Origin = ResolveOrigin(dir, map) });
                built.Add(info with { Source = ResolveOrigin(dir, map) ?? dir });
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                built.Add(new LoosePackInfo(dir, "", mode, 0, 0, 0, Array.Empty<string>(), new[] { "Could not build a pack: " + e.Message }));
            }
        }
        return built;
    }

    /// <summary>The .zip a temp path was extracted from (null for real folders).</summary>
    private static string? ResolveOrigin(string path, Dictionary<string, (string Real, bool InZip)> map)
    {
        foreach (var kv in map.OrderByDescending(k => k.Key.Length))
            if (kv.Value.InZip && (path.Equals(kv.Key, StringComparison.OrdinalIgnoreCase)
                                   || path.StartsWith(kv.Key.TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                return kv.Value.Real;
        return null;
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
