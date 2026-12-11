namespace NexoConverter.Core;

/// <summary>
/// A pack that already ships Nexo configs (a folder named "Nexo" with items/, glyphs/, pack/ ...). Nothing needs
/// converting: the files are copied into the output as they are, so they can be merged with converted packs.
/// Must be checked before the Oraxen converter, whose layout is the same.
/// </summary>
public sealed class NexoPassthroughConverter : IConverter
{
    public string Name => "Nexo";

    private static readonly string[] Parts = { "items", "glyphs", "recipes", "pack", "sounds.yml", "sound.yml" };

    public bool Detect(string dir)
    {
        if (!Directory.Exists(dir) || !Path.GetFileName(dir.TrimEnd('\\', '/')).Equals("Nexo", StringComparison.OrdinalIgnoreCase))
            return false;
        if (Directory.Exists(Path.Combine(dir, "contents"))) return false;
        return Directory.Exists(Path.Combine(dir, "items")) || Directory.Exists(Path.Combine(dir, "pack"))
               || Directory.Exists(Path.Combine(dir, "glyphs"));
    }

    public void Convert(string workDir, string nexoFolder, ConvertOptions options, ILog log, CancellationToken ct)
    {
        log.Info("Pack already uses the Nexo format, copying it unchanged...");
        foreach (var part in Parts)
        {
            ct.ThrowIfCancellationRequested();
            if (part == "items" && !options.ConvertItems) continue;
            if (part == "glyphs" && !options.ConvertGlyphs) continue;
            if (part == "recipes" && !options.ConvertRecipes) continue;
            if (part == "pack" && !options.ConvertResourcePack) continue;
            var src = Path.Combine(workDir, part);
            bool configDir = part is "items" or "glyphs" or "recipes";
            if (File.Exists(src) || Directory.Exists(src))
                FileUtil.CopyRecursively(src, Path.Combine(nexoFolder, part), overwrite: true,
                    include: rel => !configDir || Directory.Exists(Path.Combine(src, rel))
                                    || rel.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase));
        }
        log.Progress(1.0, "done");
    }
}
