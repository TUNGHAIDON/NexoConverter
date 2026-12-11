using NexoConverter.Core;
using NexoConverter.ItemsAdder;
using NexoConverter.Oraxen;

// nexoconv <input folder|zip> <output folder> [--mode auto|oraxen|itemsadder] [--no-items] [--no-glyphs]
//          [--no-recipes] [--no-pack] [--no-settings] [--literal] [--no-sanitize] [--zip] [--overwrite]
if (args.Length < 2 || args[0] is "--help" or "-h")
{
    Console.WriteLine("Usage: nexoconv <input folder|zip> <output folder> [--mode auto|oraxen|itemsadder] [--no-items] [--no-glyphs] [--no-recipes] [--no-pack] [--no-settings] [--literal] [--no-sanitize] [--zip] [--overwrite]");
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
        Console.WriteLine($"Nexo {j.Version} (api {j.ApiVersion}) converter {(j.ConverterUnchanged ? "UNCHANGED" : "CHANGED")} vs {NexoJarInfo.BaselineVersion}");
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
        case "--literal": o.FixKnownBugs = false; o.SanitizePack = false; break;
        case "--no-sanitize": o.SanitizePack = false; break;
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
