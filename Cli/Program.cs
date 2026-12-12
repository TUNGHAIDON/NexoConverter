using NexoConverter.Core;
using NexoConverter.ItemsAdder;
using NexoConverter.Oraxen;

// nexoconv <input folder|zip> <output folder> [options] — see Usage below
// nexoconv --reference <input> --jar <nexo.jar> --accept-eula [--work <dir>] [--download-java]
//   converts every ItemsAdder/Oraxen root with the app (--literal) and with Nexo's own converter on a local
//   test server, then compares the outputs. Exit 0 = no real differences, 4 = differences.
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
        }, new IConverter[] { new NexoPassthroughConverter(), new OraxenConverter(), new ItemsAdderConverter(), new ResourcePackConverter() },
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
          --no-items         items (items/)
          --no-mob-armor     custom mob armor items (horse/wolf/llama/nautilus armor, saddles, harness)
          --no-elytra        custom elytra items (ELYTRA material, glider, CustomArmor.elytra)
          --no-player-armor  custom player armor items (CustomArmor layers, equippable asset_id, armor materials)
          --no-glyphs        glyphs (glyphs/)
          --no-sounds        sounds (sounds.yml, pack sounds/ + sounds.json; implies --no-music-discs)
          --no-paintings     custom paintings (paintings.yml, painting_variant items, textures/painting)
          --no-music-discs   custom music discs (jukebox_playable items and sounds.yml entries)
          --no-dialogs       dialogs (dialogs/)
          --no-recipes       recipes (recipes/)
        Fixes & output:
          --literal          reproduce Nexo's converter output exactly (no bug fixes, no sanitize)
          --no-fix           do not fix known Nexo converter bugs
          --no-sanitize      do not repair model JSON
          --skip-fix <id>    leave out one fix (repeatable); nexoconv --list-fixes shows the ids
          --zip              also write Nexo.zip
          --overwrite | --rename   when a file already exists (default: skip)
        Other: nexoconv --jar-info <nexo.jar> | nexoconv --list-fixes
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
for (int i = 2; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--mode": var m = args[++i].ToLowerInvariant(); only = m == "auto" ? null : m; break;
        case "--no-items": o.ConvertItems = false; break;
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
        case "--no-fix": o.FixKnownBugs = false; break;
        case "--literal": o.FixKnownBugs = false; o.SanitizePack = false; break;
        case "--no-sanitize": o.SanitizePack = false; break;
        case "--skip-fix": o.DisabledFixups.Add(args[++i]); break;
        case "--zip": o.ZipOutput = true; break;
        case "--overwrite": o.Conflict = ConflictMode.Overwrite; break;
        case "--rename": o.Conflict = ConflictMode.Rename; break;
        case "--prefer": prefer = args[++i]; break;
        default: Console.Error.WriteLine("Unknown option " + args[i]); return 2;
    }
}
IConverter[] converters = { new NexoPassthroughConverter(), new OraxenConverter(), new ItemsAdderConverter(), new ResourcePackConverter() };
try
{
    using var session = InputSession.Open(args[0], converters, only, prefer);
    var r = ConversionRunner.Run(session, session.Roots, args[1], o, new ConsoleLog());
    Console.WriteLine($"written={r.FilesWritten} skipped={r.FilesSkipped} overwritten={r.FilesOverwritten} renamed={r.FilesRenamed} warnings={r.Warnings} errors={r.Errors}");
    return r.Errors > 0 ? 3 : 0;
}
catch (Exception e)
{
    Console.Error.WriteLine("[ERROR] " + e.Message);
    return 1;
}
