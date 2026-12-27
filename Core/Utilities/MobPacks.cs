using System.Diagnostics;
using System.Text.RegularExpressions;

namespace NexoConverter.Core;

/// <summary>
/// Mob packs (MythicMobs + ModelEngine) as sold on MCModels, Patreon ...: every author lays them out differently
/// (MythicMobs/Mobs, MythicMobs/Packs/x, Packs/x, Models/, plugins/, a zip or .rar inside). They are sorted into one
/// plugins folder:
/// <list type="bullet">
/// <item>MythicMobs/Packs/&lt;pack&gt;/{Mobs,Skills,Items,DropTables,RandomSpawns}: one folder per pack, nothing mixed;</item>
/// <item>ModelEngine/blueprints/**.bbmodel: ModelEngine makes the models and textures, Nexo imports them by itself;</item>
/// <item>Nexo/pack/external_packs/&lt;pack&gt;: the pack's own sounds and item models, through the normal Nexo pipeline (pack fixes).</item>
/// </list>
/// </summary>
public static class MobPacks
{
    /// <summary>One pack found by <see cref="Scan"/>.</summary>
    public sealed class Pack
    {
        public required string Name { get; init; }
        public required IReadOnlyList<string> Mobs { get; init; }
        /// <summary>Blueprint ids (.bbmodel file names).</summary>
        public required IReadOnlyList<string> Models { get; init; }
        internal Found Files { get; init; } = new();
    }

    /// <summary>The packs of one input; keeps the unpacked archives until disposed.</summary>
    public sealed class ScanResult : IDisposable
    {
        public required string Temp { get; init; }
        public List<Pack> Packs { get; } = new();
        /// <summary>Names of the copies left out (the same pack as zip and folder, or for another item plugin).</summary>
        public List<string> Copies { get; } = new();
        public void Dispose() { try { FileUtil.DeleteRecursively(Temp); } catch { } }
    }

    public sealed record InstallResult(int Packs, int Models, int Mobs, int Copied, int Same, int Kept);

    private sealed class Plan
    {
        /// <summary>Folder with MythicMobs/, ModelEngine/ and Nexo/ ready to copy.</summary>
        public required string Dir { get; init; }
        /// <summary>Mob id → pack.</summary>
        public Dictionary<string, string> Mobs { get; } = new(StringComparer.Ordinal);
        /// <summary>Blueprint id (lower case file name) → pack.</summary>
        public Dictionary<string, string> Blueprints { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Folders and single files MythicMobs 5.14 reads in a pack (its ConfigFileType).</summary>
    private static readonly Dictionary<string, string> MythicDirs = new[] { "Mobs", "Skills", "Items", "DropTables", "RandomSpawns", "Spawners", "Schematics", "cutscenes", "Dialogs", "Menus", "Archetypes" }
        .ToDictionary(d => d, StringComparer.OrdinalIgnoreCase);
    private static readonly Regex MythicFile = new(@"^(placeholders|stats|lore-templates|font-images|worldgen|equipment-sets|tooltips|augments)\.yml$", RegexOptions.IgnoreCase);
    private static readonly string[] OtherItemPlugins = { "ItemsAdder", "Oraxen" };
    /// <summary>Folder names that say nothing about the pack: the parent's name is used instead.</summary>
    private static readonly Regex GenericName = new(@"^(plugins?|packs?|mythicmobs|modelengine|models?|files?|.*drag.*drop.*)$", RegexOptions.IgnoreCase);
    private const int MaxDepth = 6;

    /// <summary>Copies the chosen packs into the plugins folder <paramref name="plugins"/>. Files the user may have
    /// edited (.yml, .bbmodel, Nexo's own pack/assets) are never replaced when the target already has another version.</summary>
    public static async Task<InstallResult> InstallAsync(INexoTarget plugins, string nexoFolderName, ScanResult scan, IReadOnlyList<Pack> packs, ConvertOptions options, ILog log, CancellationToken ct)
    {
        var temp = Path.Combine(scan.Temp, "out-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var plan = Stage(packs, temp, options, log, ct);
            var files = ServerUpload.ListFiles(plan.Dir).Where(f => !f.Rel.Contains("/.nexoconverter/")).ToList();
            // MythicMobs reads both Packs/ and packs/; a pack already installed in packs/ (it has a packinfo.yml then) stays there
            var lower = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in files.Select(f => f.Rel.Split('/')).Where(s => s[0] == "MythicMobs").Select(s => s[2]).Distinct())
                if (await plugins.ReadTextAsync($"MythicMobs/packs/{p}/packinfo.yml", ct) != null) lower.Add(p);
            int put = 0, same = 0, kept = 0;
            for (int i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var (rel, local) = files[i];
                var parts = rel.Split('/');
                if (parts[0] == "MythicMobs" && lower.Contains(parts[2])) parts[1] = "packs";
                if (parts[0] == "Nexo") parts[0] = nexoFolderName;
                rel = string.Join('/', parts);
                log.Progress(0.3 + 0.7 * i / files.Count, rel);
                // shortcut: one read per file, slow over NixSCP with a whole folder of packs; read in parallel if that matters
                if ((Path.GetExtension(rel).ToLowerInvariant() is ".yml" or ".yaml" or ".bbmodel" || rel.EndsWith(".json") && rel.Contains("/pack/assets/"))
                    && await plugins.ReadTextAsync(rel, ct) is { } there)
                {
                    // packinfo.yml only describes the pack, and MythicMobs rewrites it
                    if (rel.EndsWith("/packinfo.yml") || there == await File.ReadAllTextAsync(local, ct)) { same++; continue; }
                    kept++;
                    log.Warn($"{rel}: already there with other content, kept (delete it first to install the pack's version)");
                    continue;
                }
                await plugins.PutFileAsync(rel, local, ct);
                put++;
            }
            log.Success($"{packs.Count} pack(s), {plan.Blueprints.Count} model(s), {plan.Mobs.Count} mob(s): {put} file(s) copied, {same} already there, {kept} kept");
            foreach (var g in plan.Mobs.GroupBy(m => m.Value))
                log.Info($"{g.Key}: /mm mobs spawn " + string.Join(" | ", g.Select(m => m.Key)));
            return new InstallResult(packs.Count, plan.Blueprints.Count, plan.Mobs.Count, put, same, kept);
        }
        finally { try { FileUtil.DeleteRecursively(temp); } catch { } }
    }

    /// <summary>Finds the packs of a folder or archive; none when it has no MythicMobs or ModelEngine files.</summary>
    public static ScanResult Scan(string input, ILog log, CancellationToken ct)
    {
        input = Path.GetFullPath(input);
        var result = new ScanResult { Temp = Path.Combine(Path.GetTempPath(), "nexoconv-mobs-" + Guid.NewGuid().ToString("N")[..10]) };
        try
        {
            var ctx = new Ctx { Temp = result.Temp, Log = log, Ct = ct };
            string root = input;
            if (File.Exists(input)) root = ctx.Extract(input) ?? throw new IOException("Could not open " + input);
            else if (!Directory.Exists(input)) throw new IOException("Input not found: " + input);

            var units = new List<(string Name, string Dir)>();
            FindUnits(root, CleanName(input), 0, units, ctx);
            // of two variants of a pack, the Nexo one first: the other is then left out as a copy
            units = units.OrderBy(u => OtherItemPlugins.Any(p => FindDir(u.Dir, p) != null) ? 1 : 0).ToList();
            HashSet<string> allMobs = new(StringComparer.Ordinal), allModels = new(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < units.Count; i++)
            {
                log.Progress(0.3 + 0.7 * i / units.Count, units[i].Name);
                var f = new Found();
                Collect(units[i].Dir, units[i].Dir, f, ctx);
                var pack = new Pack
                {
                    Name = SafeName(units[i].Name), Files = f,
                    Mobs = f.Mythic.SelectMany(m => SubDirs(m.Dir).Where(d => IsNamed(d, "Mobs")))
                        .SelectMany(d => FileUtil.WalkFiles(d).Where(IsYaml)).SelectMany(MobIds).Distinct().ToList(),
                    Models = f.Models.Select(m => Path.GetFileNameWithoutExtension(m.File)).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                };
                if (pack.Mobs.Count + pack.Models.Count > 0 && pack.Mobs.All(allMobs.Contains) && pack.Models.All(allModels.Contains))
                {
                    log.Info($"{pack.Name}: copy of a pack already found, left out");
                    result.Copies.Add(pack.Name);
                    continue;
                }
                allMobs.UnionWith(pack.Mobs); allModels.UnionWith(pack.Models);
                result.Packs.Add(pack);
            }
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    /// <summary>Sorts the packs into <paramref name="temp"/>/plugins.</summary>
    private static Plan Stage(IReadOnlyList<Pack> packs, string temp, ConvertOptions options, ILog log, CancellationToken ct)
    {
        var plan = new Plan { Dir = Path.Combine(temp, "plugins") };
        var nexoIn = Path.Combine(temp, "nexo-in", "Nexo");
        for (int i = 0; i < packs.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            log.Progress(0.3 * i / packs.Count, packs[i].Name);
            AddPack(packs[i], plan, nexoIn, log, ct);
        }
        // the packs' own assets and Nexo configs get the same fixes as any other pack
        if (Directory.Exists(nexoIn))
            ConversionRunner.Run(nexoIn, plan.Dir, new IConverter[] { new NexoPassthroughConverter() }, options, log, ct: ct);
        CheckModels(plan, log);
        CheckNumbers(plan, log);
        return plan;
    }

    private sealed class Ctx
    {
        public required string Temp;
        public required ILog Log;
        public CancellationToken Ct;
        private int _n;

        /// <summary>Unpacks a .zip, or a .rar / .7z with Windows' own tar.exe; null (with a warning) when that fails.</summary>
        public string? Extract(string file)
        {
            var dir = Path.Combine(Temp, "in", (++_n).ToString(), CleanName(file));
            Directory.CreateDirectory(dir);
            try
            {
                if (file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) { FileUtil.Unzip(file, dir, Ct); return dir; }
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "tar.exe"))
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
                foreach (var a in new[] { "-xf", file, "-C", dir }) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi)!;
                using var stop = Ct.Register(() => { try { p.Kill(true); } catch { } });
                var err = p.StandardError.ReadToEnd();
                p.WaitForExit();
                Ct.ThrowIfCancellationRequested();
                if (p.ExitCode == 0) return dir;
                throw new IOException(err.Trim());
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { Log.Warn($"{Path.GetFileName(file)}: could not be unpacked, unpack it yourself and pick the folder ({e.Message})"); return null; }
        }
    }

    private static bool IsArchive(string f) => Path.GetExtension(f).ToLowerInvariant() is ".zip" or ".rar" or ".7z";
    private static string CleanName(string path)
    {
        var n = Path.GetFileName(path.TrimEnd('\\', '/'));
        return (IsArchive(n) ? Path.GetFileNameWithoutExtension(n) : n).Trim();
    }
    private static string? FindDir(string dir, string name) =>
        Directory.EnumerateDirectories(dir, name, new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true }).FirstOrDefault();
    private static IEnumerable<string> SubDirs(string dir) => Directory.EnumerateDirectories(dir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase);
    private static bool IsNamed(string dir, string name) => Path.GetFileName(dir).Equals(name, StringComparison.OrdinalIgnoreCase);

    /// <summary>A folder with MythicMobs content folders holding .yml files. Items/ alone is also how Nexo and Oraxen look: it only counts inside MythicMobs/.</summary>
    private static bool IsMythicDir(string dir) =>
        SubDirs(dir).Any(d => MythicDirs.ContainsKey(Path.GetFileName(d))
                              && (IsNamed(d, "Mobs") || IsNamed(d, "Skills") || Regex.IsMatch(dir, @"[\\/]MythicMobs([\\/]Packs[\\/][^\\/]+)?$", RegexOptions.IgnoreCase))
                              && Directory.EnumerateFiles(d, "*.yml", SearchOption.AllDirectories).Any());

    private static bool IsUnit(string dir) =>
        IsMythicDir(dir) || Directory.EnumerateFiles(dir, "*.bbmodel").Any()
        || SubDirs(dir).Any(d => IsNamed(d, "MythicMobs") || IsNamed(d, "ModelEngine") || IsNamed(d, "blueprints")
                                 || IsNamed(d, "Packs") && SubDirs(d).Any(IsMythicDir)
                                 || (IsNamed(d, "plugins") || Regex.IsMatch(Path.GetFileName(d), "drag.*drop", RegexOptions.IgnoreCase)) && IsUnit(d));

    private static void FindUnits(string dir, string name, int depth, List<(string, string)> units, Ctx ctx)
    {
        ctx.Ct.ThrowIfCancellationRequested();
        if (IsUnit(dir)) { units.Add((name, dir)); return; }
        if (depth >= MaxDepth) return;
        foreach (var d in SubDirs(dir))
        {
            var n = Path.GetFileName(d);
            int before = units.Count;
            if (!n.Equals("assets", StringComparison.OrdinalIgnoreCase)) FindUnits(d, GenericName.IsMatch(n) ? name : n, depth + 1, units, ctx);
            if (depth == 0 && units.Count == before) ctx.Log.Info($"{n}: no MythicMobs or ModelEngine files, left out");
        }
        foreach (var f in Directory.EnumerateFiles(dir).Where(IsArchive).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            int before = units.Count;
            if (ctx.Extract(f) is { } x) FindUnits(x, CleanName(f), depth + 1, units, ctx);
            if (units.Count == before) ctx.Log.Info($"{Path.GetFileName(f)}: no MythicMobs or ModelEngine files, left out");
        }
    }

    /// <summary>What one pack holds, wherever its author put it.</summary>
    internal sealed class Found
    {
        public List<(string File, string Rel)> Models { get; } = new();
        /// <summary>Content folder → pack name (null: the unit's own name).</summary>
        public List<(string Dir, string? Pack)> Mythic { get; } = new();
        public List<string> Assets { get; } = new();
        public List<string> Nexo { get; } = new();
        public SortedSet<string> Other { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static void Collect(string dir, string unitDir, Found f, Ctx ctx, int depth = 0)
    {
        ctx.Ct.ThrowIfCancellationRequested();
        if (depth > MaxDepth + 2) return;
        foreach (var m in Directory.EnumerateFiles(dir, "*.bbmodel")) f.Models.Add((m, Path.GetFileName(m)));
        bool mythic = IsMythicDir(dir);
        if (mythic)
        {
            var n = Path.GetFileName(dir);
            f.Mythic.Add((dir, dir == unitDir || GenericName.IsMatch(n) ? null : n));
        }
        bool inPlugins = IsNamed(dir, "plugins");
        foreach (var d in SubDirs(dir))
        {
            var n = Path.GetFileName(d);
            if (mythic && (MythicDirs.ContainsKey(n) || IsNamed(d, "Assets"))) continue;
            if (IsNamed(d, "blueprints"))
            {
                foreach (var m in FileUtil.WalkFiles(d).Where(x => x.EndsWith(".bbmodel", StringComparison.OrdinalIgnoreCase))) f.Models.Add((m, FileUtil.Rel(d, m)));
                continue;
            }
            // what ModelEngine generated on the author's server: the user's own ModelEngine makes it again
            if (IsNamed(dir, "ModelEngine")) continue;
            if (IsNamed(d, "assets")) { f.Assets.Add(dir); continue; }
            if (IsNamed(d, "Nexo")) { f.Nexo.Add(d); continue; }
            if (OtherItemPlugins.Contains(n, StringComparer.OrdinalIgnoreCase) || IsNamed(d, "items_packs")
                || inPlugins && !IsNamed(d, "MythicMobs") && !IsNamed(d, "ModelEngine"))
            {
                f.Other.Add(IsNamed(d, "items_packs") ? "ItemsAdder" : n);
                if (IsNamed(d, "items_packs")) return;   // ItemsAdder's old data/ layout, its resource_pack included
                continue;
            }
            Collect(d, unitDir, f, ctx, depth + 1);
        }
        if (IsNamed(dir, "ModelEngine")) return;
        foreach (var a in Directory.EnumerateFiles(dir).Where(IsArchive).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            if (ctx.Extract(a) is { } x) Collect(x, x, f, ctx, depth + 1);
    }

    private static void AddPack(Pack p, Plan plan, string nexoIn, ILog log, CancellationToken ct)
    {
        var (name, f) = (p.Name, p.Files);
        foreach (var (file, rel) in f.Models)
        {
            var id = Path.GetFileNameWithoutExtension(file);
            // ModelEngine knows a model by its file name only: a second one would replace the first
            if (!plan.Blueprints.TryAdd(id, name))
            {
                if (!SameModel(plan, id, file)) log.Warn($"{name}: model {id} has the same name as one of {plan.Blueprints[id]}, left out (rename the file and its mid= in the mobs)");
                continue;
            }
            FileUtil.CopyFile(file, Path.Combine(plan.Dir, "ModelEngine", "blueprints", rel.Contains('/') ? rel : Path.Combine(name, rel)), true);
        }

        foreach (var (src, pack) in f.Mythic)
        {
            var target = Path.Combine(plan.Dir, "MythicMobs", "Packs", SafeName(pack ?? name));
            foreach (var d in SubDirs(src))
            {
                var n = Path.GetFileName(d);
                // canonical names: old MythicMobs versions on Linux only read "Mobs", not "mobs"
                if (MythicDirs.TryGetValue(n, out var canonical)) FileUtil.CopyRecursively(d, Path.Combine(target, canonical), ct: ct);
                else if (IsNamed(d, "Assets") && pack != null) FileUtil.CopyRecursively(d, Path.Combine(target, n), ct: ct);
                if (IsNamed(d, "RandomSpawns") && FileUtil.WalkFiles(d).Any(IsYaml))
                    log.Warn($"{pack ?? name}: has RandomSpawns, its mobs appear in the world by themselves (delete Packs/{SafeName(pack ?? name)}/RandomSpawns to stop that)");
            }
            foreach (var y in Directory.EnumerateFiles(src).Where(y => pack != null ? IsYaml(y) : MythicFile.IsMatch(Path.GetFileName(y)))) FileUtil.CopyFile(y, Path.Combine(target, Path.GetFileName(y)), true);
        }
        foreach (var dir in f.Mythic.Select(m => Path.Combine(plan.Dir, "MythicMobs", "Packs", SafeName(m.Pack ?? name))).Distinct().Where(Directory.Exists))
        {
            RenameMaterials(dir);
            // MythicMobs writes a missing packinfo.yml itself, but may not write into folders uploaded through SFTP (stack trace on every reload)
            var info = Path.Combine(dir, "packinfo.yml");
            if (!File.Exists(info)) File.WriteAllText(info, $"Name: '{Path.GetFileName(dir).Replace("'", "''")}'\nDescription: []\nAuthor: Unknown\nURL: Unknown\nVersion: 1.0.0\n");
        }
        foreach (var id in p.Mobs)
            if (!plan.Mobs.TryAdd(id, name)) log.Warn($"{name}: mob {id} is also in {plan.Mobs[id]}, MythicMobs keeps only one of them");

        foreach (var n in f.Nexo) FileUtil.CopyRecursively(n, nexoIn, ct: ct);
        AddAssets(name, f.Assets, nexoIn, log);
        foreach (var o in f.Other.Where(o => f.Nexo.Count == 0 || !OtherItemPlugins.Contains(o, StringComparer.OrdinalIgnoreCase)))
            log.Warn($"{name}: {o} files left out" + (OtherItemPlugins.Contains(o, StringComparer.OrdinalIgnoreCase) ? ", convert them on the Quick convert page" : ", copy them yourself if the server has " + o));
    }

    /// <summary>The pack's own assets (sounds, item models) as one external pack; of several versions of the same assets the biggest.</summary>
    private static void AddAssets(string name, List<string> packs, string nexoIn, ILog log)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int n = 0;
        foreach (var (dir, files) in packs.Select(p => (Dir: p, Files: OwnAssets(p))).OrderByDescending(p => p.Files.Count))
        {
            if (files.Count == 0) continue;
            if (files.Count(taken.Contains) * 2 > files.Count) { log.Info($"{name}: {Path.GetFileName(dir)} is another version of the same assets, left out"); continue; }
            taken.UnionWith(files);
            var target = Path.Combine(nexoIn, "pack", "external_packs", ResourcePackConverter.PackId(name) + (n++ == 0 ? "" : "_" + n));
            foreach (var rel in files.Concat(new[] { "pack.mcmeta", "pack.png" }).Where(r => File.Exists(Path.Combine(dir, r))))
                FileUtil.CopyFile(Path.Combine(dir, rel), Path.Combine(target, rel), true);
            // Minecraft 1.20.5 renamed scute, the overrides belong to the new item
            var old = Path.Combine(target, "assets", "minecraft", "models", "item", "scute.json");
            var renamed = Path.Combine(target, "assets", "minecraft", "models", "item", "turtle_scute.json");
            if (File.Exists(old) && !File.Exists(renamed))
            {
                File.WriteAllText(renamed, FileUtil.ReadText(old).Replace("item/scute\"", "item/turtle_scute\""));
                File.Delete(old);
            }
        }
    }

    /// <summary>SCUTE is TURTLE_SCUTE since Minecraft 1.20.5: MythicMobs drops the whole item over the old name.</summary>
    private static void RenameMaterials(string pack)
    {
        foreach (var f in FileUtil.WalkFiles(pack).Where(IsYaml))
        {
            var text = FileUtil.ReadText(f);
            var fixedText = Regex.Replace(text, @"^(\s*(?:Id|Material):\s*['""]?)(?:minecraft:)?scute(?=['""]?\s*(?:#|$))", "$1TURTLE_SCUTE", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            if (fixedText != text) File.WriteAllText(f, fixedText);
        }
    }

    /// <summary>Two packs using the same custom_model_data number on the same vanilla item: one shows the other's model.</summary>
    private static void CheckNumbers(Plan plan, ILog log)
    {
        var dir = Path.Combine(plan.Dir, "Nexo", "pack", "external_packs");
        if (!Directory.Exists(dir)) return;
        var owner = new Dictionary<(string Item, string Number), string>();
        foreach (var pack in SubDirs(dir))
        {
            var items = Path.Combine(pack, "assets", "minecraft", "models", "item");
            if (!Directory.Exists(items)) continue;
            foreach (var f in Directory.EnumerateFiles(items, "*.json").OrderBy(x => x, StringComparer.Ordinal))
            {
                var item = Path.GetFileNameWithoutExtension(f);
                foreach (var g in Regex.Matches(FileUtil.ReadText(f), @"""custom_model_data""\s*:\s*(\d+)").Select(m => m.Groups[1].Value).Distinct()
                             .Where(n => !owner.TryAdd((item, n), Path.GetFileName(pack))).GroupBy(n => owner[(item, n)]))
                    log.Warn($"{Path.GetFileName(pack)} and {g.Key} both use custom_model_data {string.Join(", ", g)} of {item}: one shows the other's model, change the numbers in one of the packs (its models/item/{item}.json and its MythicMobs files)");
            }
        }
    }

    /// <summary>Files under assets/ without ModelEngine's own output: an old copy of it would fight with the one Nexo imports.</summary>
    private static List<string> OwnAssets(string pack)
    {
        var all = FileUtil.WalkFiles(Path.Combine(pack, "assets")).Select(f => FileUtil.Rel(pack, f)).ToList();
        bool generated = all.Any(f => f.StartsWith("assets/modelengine/", StringComparison.OrdinalIgnoreCase));
        return all.Where(f => !f.StartsWith("assets/modelengine/", StringComparison.OrdinalIgnoreCase)
                              && !(generated && Regex.IsMatch(f, @"^assets/minecraft/(shaders|atlases|optifine)/|/models/item/leather_horse_armor\.json$", RegexOptions.IgnoreCase))).ToList();
    }

    /// <summary>Models named by the mobs' ModelEngine mechanics that no pack has.</summary>
    private static void CheckModels(Plan plan, ILog log)
    {
        var dir = Path.Combine(plan.Dir, "MythicMobs");
        if (!Directory.Exists(dir)) return;
        foreach (var f in FileUtil.WalkFiles(dir).Where(IsYaml))
        {
            var missing = ModelRefs(FileUtil.ReadText(f)).Where(id => !plan.Blueprints.ContainsKey(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (missing.Count > 0)
                log.Warn($"{Path.GetFileName(f)}: no .bbmodel in the pack for {string.Join(", ", missing.Take(4))}{(missing.Count > 4 ? $" and {missing.Count - 4} more" : "")} (invisible unless ModelEngine already has them)");
        }
    }

    /// <summary>mid= / m= of the ModelEngine mechanics (and n= of remapmodel), without comments and placeholders.</summary>
    public static IEnumerable<string> ModelRefs(string yaml)
    {
        var text = Regex.Replace(yaml, @"^\s*#.*$", "", RegexOptions.Multiline);
        foreach (Match m in Regex.Matches(text, @"(?<![\w:])(model|modelpart|remapmodel|partvisibility)\{([^{}]*)\}", RegexOptions.IgnoreCase))
        {
            var keys = m.Groups[1].Value.Equals("remapmodel", StringComparison.OrdinalIgnoreCase) ? "mid|m|model|modelid|n|newmodelid" : "mid|m|model|modelid";
            foreach (Match p in Regex.Matches(m.Groups[2].Value, @"(?:^|;)\s*(?:" + keys + @")\s*=\s*([\w\-]+)\s*(?=;|$)", RegexOptions.IgnoreCase))
                yield return p.Groups[1].Value;
        }
    }

    /// <summary>Top-level keys of a Mobs file (read as text: many packs have YAML only MythicMobs' own reader accepts).</summary>
    private static IEnumerable<string> MobIds(string file) =>
        Regex.Matches(FileUtil.ReadText(file), @"^['""]?([\w\-.]+)['""]?:[ \t]*(?:#.*)?\r?$", RegexOptions.Multiline).Select(m => m.Groups[1].Value);

    private static bool SameModel(Plan plan, string id, string file) =>
        Directory.EnumerateFiles(Path.Combine(plan.Dir, "ModelEngine", "blueprints"), id + ".bbmodel", SearchOption.AllDirectories).Any(f => FileUtil.SameContent(f, file));

    private static bool IsYaml(string f) => Path.GetExtension(f).ToLowerInvariant() is ".yml" or ".yaml";
    private static string SafeName(string n) => Regex.Replace(n, @"[<>:""/\\|?*\x00-\x1f]", "_").Trim().TrimEnd('.');
}
