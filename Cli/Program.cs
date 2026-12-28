using NexoConverter.Core;
using NexoConverter.ItemsAdder;
using NexoConverter.Oraxen;

// nexoconv <input folder|zip> <output folder> [options] — see Usage below
// nexoconv --reference <input> --jar <nexo.jar> --accept-eula [--work <dir>] [--download-java]
//   converts every ItemsAdder/Oraxen root with the app (--literal) and with Nexo's own converter on a local
//   test server, then compares the outputs. Exit 0 = no real differences, 4 = differences.
// an option that takes a value must not be the last argument (args[++i] would crash)
string[] valueOptions = { "--jar", "--server-jar", "--work", "--nexo", "--site", "--nixscp", "--remote", "--save", "--mode", "--loose", "--plain-pack", "--sounds", "--skip-fix", "--prefer", "--lang" };
if (args.Length > 0 && valueOptions.Contains(args[^1])) { Console.Error.WriteLine("Missing value for " + args[^1]); return 2; }

if (args.Length >= 1 && args[0] == "--reference")
{
    string? input = args.Length > 1 ? args[1] : null, jarPath = null;
    string work = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexoConverter", "reference");
    bool eula = false, dlJava = false;
    for (int i = 2; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--jar": jarPath = args[++i]; break;
            case "--work": work = args[++i]; break;
            case "--accept-eula": eula = true; break;
            case "--download-java": dlJava = true; break;
            default: Console.Error.WriteLine("Unknown option " + args[i]); return 2;
        }
    }
    if (input == null || jarPath == null) { Console.Error.WriteLine("Usage: nexoconv --reference <input> --jar <nexo.jar> --accept-eula [--work <dir>] [--download-java]"); return 2; }
    if (!eula)
    {
        Console.Error.WriteLine("The reference check runs a Minecraft test server: pass --accept-eula to accept the Minecraft EULA (" + NexoReferenceServer.EulaUrl + ").");
        return 2;
    }
    try
    {
        var rep = await ReferenceCheck.RunAsync(new ReferenceCheck.Options
        {
            Input = input, NexoJar = jarPath, ReferenceDir = work, EulaAccepted = true, AllowJavaDownload = dlJava,
        }, new IConverter[] { new NexoPassthroughConverter(), new OraxenConverter(), new ItemsAdderConverter(), new ResourcePackConverter(new ItemsAdderConverter()) },
           new ConsoleLog(), CancellationToken.None);
        foreach (var s in rep.SkippedRoots) Console.WriteLine("skipped  " + s);
        foreach (var r in rep.Roots)
        {
            Console.WriteLine($"{r.Plugin}: same={r.Same} known={r.Known} problems={r.Problems}  ({r.SourcePath})");
            foreach (var d in r.Diffs.Where(d => d.Kind != ReferenceDiffKind.Same))
                Console.WriteLine($"  {d.Kind,-13} {d.Path}{(d.Reason.Length > 0 ? "  [" + d.Reason + "]" : "")}");
            Console.WriteLine($"  app: {r.AppOutput}\n  nexo: {r.ReferenceOutput}");
        }
        Console.WriteLine($"reference problems={rep.Problems}");
        return rep.Problems > 0 ? 4 : 0;
    }
    catch (Exception e) { Console.Error.WriteLine("[ERROR] " + e.Message); return 1; }
}
// nexoconv check <Nexo folder> [--lang vi|en] : the pack checker. Exit 0 = no errors, 5 = errors.
if (args.Length >= 1 && args[0] == "check")
{
    if (args.Length < 2) { Console.Error.WriteLine("Usage: nexoconv check <Nexo folder> [--lang vi|en]"); return 2; }
    var lang = Cli.Lang(args);
    if (!Directory.Exists(args[1])) { Console.Error.WriteLine("[ERROR] Folder not found: " + args[1]); return 1; }
    var rep = PackValidator.Validate(args[1], CancellationToken.None);
    foreach (var i in rep.Issues)
        Console.WriteLine($"{i.Severity.ToString().ToUpperInvariant(),-7} {i.Code,-22} {i.RelPath}\n        {i.Message(lang)}{(i.Fixable ? "  [auto-fix]" : "")}");
    int err = rep.Issues.Count(i => i.Severity == IssueSeverity.Error), warn = rep.Issues.Count(i => i.Severity == IssueSeverity.Warning);
    Console.WriteLine($"models={rep.ModelsChecked} itemFiles={rep.ItemConfigsChecked} packs={rep.PackCount} errors={err} warnings={warn} info={rep.Issues.Count - err - warn}");
    return err > 0 ? 5 : 0;
}
// nexoconv client-check <pack.zip> --server-jar <server.jar> [--lang vi|en]
// nexoconv client-check --site <NixSCP site> --server-jar <server.jar> [--nixscp <exe>] [--remote /plugins/Nexo/pack/pack.zip]
//   checks the pack Nexo built against the client of the server jar's Minecraft version (downloaded from Mojang once).
//   Exit 0 = no errors, 5 = errors.
if (args.Length >= 1 && args[0] == "client-check")
{
    string? zip = null, jar = null, site = null;
    string exe = NixScpClient.DefaultExe, remote = "/plugins/Nexo/pack/pack.zip";
    for (int i = 1; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--server-jar": jar = args[++i]; break;
            case "--site": site = args[++i]; break;
            case "--nixscp": exe = args[++i]; break;
            case "--remote": remote = args[++i]; break;
            case "--lang": i++; break;
            default:
                if (args[i].StartsWith("--") || zip != null) { Console.Error.WriteLine("Unknown option " + args[i]); return 2; }
                zip = args[i]; break;
        }
    }
    var lang = Cli.Lang(args);
    try
    {
        if (site != null)
        {
            zip = Path.Combine(Path.GetTempPath(), "nexoconv-pack.zip");
            await new NixScpClient(exe).FetchLogAsync(site, zip, CancellationToken.None, remote);
            Console.WriteLine($"fetched {remote} -> {zip}");
        }
        if (zip == null || jar == null) { Console.Error.WriteLine("Usage: nexoconv client-check <pack.zip> --server-jar <server.jar>  |  nexoconv client-check --site <name> --server-jar <server.jar>"); return 2; }
        jar = await MinecraftClientJar.EnsureAsync(jar, Cli.ClientJarCache, new ConsoleLog(), CancellationToken.None);
        Console.WriteLine("client: " + jar);
        var rep = ClientPackCheck.Check(zip, jar);
        foreach (var i in rep.Issues)
            Console.WriteLine($"{i.Severity.ToString().ToUpperInvariant(),-7} {i.Code,-27} {i.RelPath}\n        {i.Message(lang)}");
        int err = rep.Issues.Count(i => i.Severity == IssueSeverity.Error);
        Console.WriteLine($"models={rep.ModelsChecked} itemDefinitions={rep.ItemConfigsChecked} errors={err} warnings={rep.Issues.Count - err}");
        return err > 0 ? 5 : 0;
    }
    catch (Exception e) { Console.Error.WriteLine("[ERROR] " + e.Message); return 1; }
}
// nexoconv log <latest.log> [--nexo <Nexo folder>] [--all] [--lang vi|en]
// nexoconv log --site <NixSCP site> [--nixscp <exe>] [--remote /logs/latest.log] [--save <file>] [--nexo <folder>]
//   reads Nexo's problems since the last enable / reload and sorts them with the output manifest.
//   Exit 0 = no problem from files the app made, 5 = some.
if (args.Length >= 1 && args[0] == "log")
{
    string? file = null, nexo = null, site = null, save = null;
    string exe = NixScpClient.DefaultExe, remote = NixScpClient.DefaultLogPath;
    bool all = false;
    for (int i = 1; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--nexo": nexo = args[++i]; break;
            case "--site": site = args[++i]; break;
            case "--nixscp": exe = args[++i]; break;
            case "--remote": remote = args[++i]; break;
            case "--save": save = args[++i]; break;
            case "--all": all = true; break;
            case "--lang": i++; break;
            default:
                if (args[i].StartsWith("--") || file != null) { Console.Error.WriteLine("Unknown option " + args[i]); return 2; }
                file = args[i]; break;
        }
    }
    var lang = Cli.Lang(args);
    try
    {
        if (site != null)
        {
            file = save ?? Path.Combine(Path.GetTempPath(), "nexoconv-latest.log");
            await new NixScpClient(exe).FetchLogAsync(site, file, CancellationToken.None, remote);
            Console.WriteLine($"fetched {remote} -> {file}");
        }
        if (file == null) { Console.Error.WriteLine("Usage: nexoconv log <latest.log> [--nexo <Nexo folder>] [--all]  |  nexoconv log --site <name> --nexo <folder>"); return 2; }
        var rep = LogAnalyzer.AnalyzeFile(file, new LogAnalyzer.Options { NexoDir = nexo, WholeLog = all });
        Console.WriteLine($"lines {rep.StartLine}-{rep.TotalLines}{(rep.StartText != null ? "  from: " + rep.StartText : "")}");
        if (!rep.HasManifest) Console.WriteLine(nexo == null ? "(no --nexo folder: every problem is listed as not from the app)" : "(no manifest in " + nexo + ")");
        foreach (var g in rep.Entries.GroupBy(e => e.Origin))
        {
            Console.WriteLine($"== {DiagText.Get(lang, "log.origin." + g.Key.ToString().ToLowerInvariant())} ({g.Count()})");
            foreach (var e in g)
            {
                Console.WriteLine($"  L{e.Line,-6} {e.Severity.ToString().ToUpperInvariant(),-7} {e.Text(lang)}{(e.Count > 1 ? $"  (x{e.Count})" : "")}");
                if (e.File != null) Console.WriteLine($"          file: {e.File}");
                if (e.Hint(lang) is { } h) Console.WriteLine($"          -> {h}");
            }
        }
        int n = rep.AppProblems.Count();
        Console.WriteLine($"app problems={n} ignored={rep.Ignored.Count()}");
        return n > 0 ? 5 : 0;
    }
    catch (Exception e) { Console.Error.WriteLine("[ERROR] " + e.Message); return 1; }
}
// nexoconv push <Nexo folder> --site <NixSCP site> [--remote /plugins/Nexo] [--nixscp <exe>] [--no-merge] [--only-manifest]
//   uploads every file (or only the manifest's files) one by one, converter.yml merged with the server copy.
//   Exit 0 = all uploaded, 6 = some failed.
if (args.Length >= 1 && args[0] == "push")
{
    string? dir = args.Length > 1 && !args[1].StartsWith("--") ? args[1] : null, site = null;
    string exe = NixScpClient.DefaultExe, remoteBase = "/plugins/Nexo";
    bool merge = true, onlyManifest = false;
    for (int i = dir == null ? 1 : 2; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--site": site = args[++i]; break;
            case "--remote": remoteBase = args[++i]; break;
            case "--nixscp": exe = args[++i]; break;
            case "--no-merge": merge = false; break;
            case "--only-manifest": onlyManifest = true; break;
            default: Console.Error.WriteLine("Unknown option " + args[i]); return 2;
        }
    }
    if (dir == null || site == null) { Console.Error.WriteLine("Usage: nexoconv push <Nexo folder> --site <NixSCP site> [--remote /plugins/Nexo] [--no-merge] [--only-manifest]"); return 2; }
    if (!Directory.Exists(dir)) { Console.Error.WriteLine("[ERROR] Folder not found: " + dir); return 1; }
    try { ServerUpload.CheckRemotePath(remoteBase); } catch (ArgumentException e) { Console.Error.WriteLine("[ERROR] " + e.Message); return 2; }
    var files = ServerUpload.ListFiles(dir);
    if (onlyManifest)
    {
        var m = OutputManifest.Load(dir);
        if (m == null) { Console.Error.WriteLine("[ERROR] No manifest in " + dir); return 1; }
        files = files.Where(f => m.Files.ContainsKey(f.Rel)).ToList();
    }
    var client = new NixScpClient(exe);
    var gate = new SemaphoreSlim(3);
    int done = 0, failed = 0;
    var results = await Task.WhenAll(files.Select(async f =>
    {
        await gate.WaitAsync();
        try
        {
            ServerUpload.FileResult r;
            try { r = await ServerUpload.UploadFileAsync(client, site, f.Local, f.Rel, remoteBase, merge, CancellationToken.None); }
            catch (Exception e) { r = new ServerUpload.FileResult(f.Rel, false, false, e.Message); }
            int n = Interlocked.Increment(ref done);
            if (!r.Ok) { Interlocked.Increment(ref failed); Console.WriteLine($"FAILED {f.Rel}: {r.Message}"); }
            else if (r.Merged) Console.WriteLine($"merged {f.Rel} ({r.Message})");
            if (n % 50 == 0) Console.WriteLine($"  {n}/{files.Count}");
            return r;
        }
        finally { gate.Release(); }
    }));
    Console.WriteLine($"uploaded={results.Count(r => r.Ok)} failed={failed} to {site}:{remoteBase}");
    return failed > 0 ? 6 : 0;
}
// nexoconv --list-fixes : every fix id the app can apply (for --skip-fix)
if (args.Length >= 1 && args[0] == "--list-fixes")
{
    foreach (var (id, group, desc) in Fixups.Catalog())
        Console.WriteLine($"{id,-24} [{(group == FixupGroup.Items ? "fix" : "sanitize")}] {desc}");
    return 0;
}
if (args.Length < 2 || args[0] is "--help" or "-h")
{
    Console.WriteLine("""
        Usage: nexoconv <input folder|zip> <output folder> [options]
          --mode auto|oraxen|itemsadder|nexo|resourcepack   only use this converter (default auto)
          --prefer ItemsAdder|Oraxen|Nexo                    which copy wins when a pack exists twice
        Content (all on by default; each flag leaves that feature out of the output):
          --no-settings      plugin settings (settings.yml, mechanics.yml, messages/)
          --no-pack          resource pack (pack/)
          --no-items         every item (items/) and the recipes that use them
          --no-plain-items   items of no other kind (weapons, tools, food, cosmetics)
          --no-furniture     furniture items
          --no-blocks        custom block items
          --no-mob-armor     custom mob armor items (horse/wolf/llama/nautilus armor, saddles, harness)
          --no-elytra        custom elytra items (ELYTRA material, glider, CustomArmor.elytra)
          --no-player-armor  custom player armor items (CustomArmor layers, equippable asset_id, armor materials)
          --no-glyphs        glyphs (glyphs/)
          --no-sounds        sounds (sounds.yml, pack sounds/ + sounds.json; implies --no-music-discs)
          --no-paintings     custom paintings (paintings.yml, painting_variant items, textures/painting)
          --no-music-discs   custom music discs (jukebox_playable items and sounds.yml entries)
          --no-dialogs       dialogs (dialogs/)
          --no-recipes       recipes (recipes/)
          --sounds ia|nexo   custom sounds: keep sounds.json (default) or write Nexo's sounds.yml + pack/assets/<ns>/sounds
          --plain-pack ia|nexo|external   plain resource packs: as an ItemsAdder namespace (default), Nexo items or a third-party pack
          --loose off|nexo|ia        folders of loose model .json + .png (no assets/): leave out (default) or build a pack
                                     in the Nexo layout or as an ItemsAdder namespace
        Fixes & output:
          --literal          reproduce Nexo's converter output exactly (no bug fixes, no sanitize)
          --no-fix           do not fix known Nexo converter bugs
          --no-sanitize      do not repair model JSON
          --no-pow2-textures keep flat item textures whose sides are not powers of two (default: resized, Nexo "bad resolution-ratio")
          --server-jar <jar> server jar players join: vanilla item definitions copied from the client of its version
          --skip-fix <id>    leave out one fix (repeatable); nexoconv --list-fixes shows the ids
          --zip              also write Nexo.zip
          --mmoitems         also add the items to <output>/MMOItems/item (existing entries are kept)
          --overwrite | --rename   when a file already exists (default: skip)
        Other: nexoconv --jar-info <nexo.jar> | nexoconv --list-fixes
               nexoconv check <Nexo folder>                     (pack checker)
               nexoconv client-check <pack.zip> --server-jar <server.jar>   (pack.zip against the client of the server's version)
               nexoconv log <latest.log> --nexo <Nexo folder>   (server log: problems from the app's files)
               nexoconv log --site <NixSCP site> --nexo <Nexo folder>   (fetch /logs/latest.log first)
               nexoconv push <Nexo folder> --site <NixSCP site> [--remote /plugins/Nexo]   (upload, converter.yml merged)
               nexoconv --reference <input> --jar <nexo.jar> --accept-eula   (compare with Nexo's own converter)
        """);
    return args.Length < 2 ? 1 : 0;
}
// nexoconv --jar-info <nexo.jar>            : version + converter changes vs 1.19.1
// nexoconv --jar-baseline <nexo.jar> <out>  : writes the converter fingerprint file (Core/nexo-1.19.1-converter.txt)
if (args[0] is "--jar-info" or "--jar-baseline")
{
    try
    {
        var j = NexoJarInfo.Read(args[1]);
        if (args[0] == "--jar-baseline") { File.WriteAllText(args[2], j.ToBaselineText()); Console.WriteLine($"{j.ConverterStrings.Count} strings, {j.ConverterClasses.Count} classes"); return 0; }
        var (prof, match) = NexoProfiles.Match(j);
        Console.WriteLine($"Nexo {j.Version} (api {j.ApiVersion}) converter {(j.ConverterUnchanged ? "UNCHANGED" : "CHANGED")} vs {NexoJarInfo.BaselineVersion}");
        Console.WriteLine($"  fingerprint sha256 {j.FingerprintSha256} ({j.ConverterClasses.Count} classes)");
        Console.WriteLine($"  profile: {prof} ({match})");
        foreach (var c in j.AddedClasses) Console.WriteLine("  + class " + c);
        foreach (var c in j.RemovedClasses) Console.WriteLine("  - class " + c);
        foreach (var s in j.AddedStrings) Console.WriteLine("  + \"" + NexoJarInfo.Escape(s) + "\"");
        foreach (var s in j.RemovedStrings) Console.WriteLine("  - \"" + NexoJarInfo.Escape(s) + "\"");
        foreach (var s in j.ConverterYmlChanges) Console.WriteLine("  converter.yml " + s);
        return 0;
    }
    catch (Exception e) { Console.Error.WriteLine("[ERROR] " + e.Message); return 1; }
}
var o = new ConvertOptions();
string? only = null;
string prefer = "ItemsAdder";
string? serverJar = null;
for (int i = 2; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--mode": var m = args[++i].ToLowerInvariant(); only = m == "auto" ? null : m; break;
        case "--no-items": o.ConvertItems = false; break;
        case "--no-plain-items": o.ConvertPlainItems = false; break;
        case "--no-furniture": o.ConvertFurniture = false; break;
        case "--no-blocks": o.ConvertBlocks = false; break;
        case "--no-glyphs": o.ConvertGlyphs = false; break;
        case "--no-recipes": o.ConvertRecipes = false; break;
        case "--no-pack": o.ConvertResourcePack = false; break;
        case "--no-settings": o.ConvertSettings = false; break;
        case "--no-mob-armor": o.ConvertMobArmor = false; break;
        case "--no-elytra": case "--no-elytras": o.ConvertElytras = false; break;
        case "--no-player-armor": case "--no-armor": o.ConvertPlayerArmor = false; break;
        case "--no-sounds": o.ConvertSounds = false; break;
        case "--no-paintings": o.ConvertPaintings = false; break;
        case "--no-music-discs": case "--no-discs": o.ConvertMusicDiscs = false; break;
        case "--no-dialogs": o.ConvertDialogs = false; break;
        case "--loose":
            LoosePackMode? lm = args[++i].ToLowerInvariant() switch { "off" => LoosePackMode.Off, "nexo" => LoosePackMode.Nexo, "ia" or "itemsadder" => LoosePackMode.ItemsAdder, _ => null };
            if (lm == null) { Console.Error.WriteLine("--loose: off, nexo or ia"); return 2; }
            o.LoosePackMode = lm.Value; break;
        case "--sounds":
            SoundFormat? sf = args[++i].ToLowerInvariant() switch { "ia" or "itemsadder" => SoundFormat.ItemsAdder, "nexo" => SoundFormat.Nexo, _ => null };
            if (sf == null) { Console.Error.WriteLine("--sounds: ia or nexo"); return 2; }
            o.SoundFormat = sf.Value; break;
        case "--plain-pack":
            PlainPackMode? pm = args[++i].ToLowerInvariant() switch { "ia" or "itemsadder" => PlainPackMode.ItemsAdder, "nexo" => PlainPackMode.Nexo, "external" or "third-party" => PlainPackMode.External, _ => null };
            if (pm == null) { Console.Error.WriteLine("--plain-pack: ia, nexo or external"); return 2; }
            o.PlainPackMode = pm.Value; break;
        case "--no-fix": o.FixKnownBugs = false; break;
        case "--literal": o.FixKnownBugs = false; o.SanitizePack = false; break;
        case "--no-sanitize": o.SanitizePack = false; break;
        case "--pow2-textures": o.PowerOfTwoTextures = true; break;   // the default; kept for old scripts
        case "--no-pow2-textures": o.PowerOfTwoTextures = false; break;
        case "--server-jar": serverJar = args[++i]; break;
        case "--skip-fix": o.DisabledFixups.Add(args[++i]); break;
        case "--zip": o.ZipOutput = true; break;
        case "--mmoitems": o.MmoItems = true; break;
        case "--overwrite": o.Conflict = ConflictMode.Overwrite; break;
        case "--rename": o.Conflict = ConflictMode.Rename; break;
        case "--prefer": prefer = args[++i]; break;
        default: Console.Error.WriteLine("Unknown option " + args[i]); return 2;
    }
}
IConverter[] converters = { new NexoPassthroughConverter(), new OraxenConverter(), new ItemsAdderConverter(), new ResourcePackConverter(new ItemsAdderConverter()) };
try
{
    using var session = InputSession.Open(args[0], converters, only, prefer, loose: o.LoosePackMode);
    if (serverJar != null) o.VanillaJar = await MinecraftClientJar.EnsureAsync(serverJar, Cli.ClientJarCache, new ConsoleLog(), CancellationToken.None);
    var r = ConversionRunner.Run(session, session.Roots, args[1], o, new ConsoleLog());
    Console.WriteLine($"written={r.FilesWritten} skipped={r.FilesSkipped} overwritten={r.FilesOverwritten} renamed={r.FilesRenamed} warnings={r.Warnings} errors={r.Errors}");
    return r.Errors > 0 ? 3 : 0;
}
catch (Exception e)
{
    Console.Error.WriteLine("[ERROR] " + e.Message);
    return 1;
}

static class Cli
{
    /// <summary>Client jars per Minecraft version, shared with the app (non-portable install).</summary>
    public static string ClientJarCache => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexoConverter", "reference", "minecraft");
    /// <summary>--lang vi|en (default vi, like the app); also switches the console to UTF-8 for Vietnamese text.</summary>
    public static string Lang(string[] args)
    {
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { }
        int i = Array.IndexOf(args, "--lang");
        return i >= 0 && i + 1 < args.Length && args[i + 1] == "en" ? "en" : "vi";
    }
}
