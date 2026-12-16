namespace NexoConverter.Core;

/// <summary>Entry point kept for the CLI and the app: runs <see cref="ConversionPipeline.Default"/>.</summary>
public static class ConversionRunner
{
    /// <summary>Convenience: open, convert all detected roots, dispose.</summary>
    public static RunResult Run(string input, string outputDir, IEnumerable<IConverter> converters, ConvertOptions opts,
        ILog log, string? onlyConverter = null, CancellationToken ct = default)
    {
        using var session = InputSession.Open(input, converters, onlyConverter, ct: ct, loose: opts.LoosePackMode);
        return Run(session, session.Roots, outputDir, opts, log, ct);
    }

    public static RunResult Run(InputSession session, IEnumerable<PluginRoot> roots, string outputDir, ConvertOptions opts,
        ILog log, CancellationToken ct = default) =>
        ConversionPipeline.Default().Run(session, roots, outputDir, opts, log, ct);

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
}
