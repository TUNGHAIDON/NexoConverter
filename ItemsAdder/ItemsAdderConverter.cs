using NexoConverter.Core;

namespace NexoConverter.ItemsAdder;

/// <summary>
/// ItemsAdder -> Nexo converter, a file-only port of Nexo 1.19.1's ItemsAdderConverter (C# port of the Java app's
/// com.appconvert.itemsadder package). The actual work is done by <see cref="IaConversion"/>.
/// </summary>
public sealed class ItemsAdderConverter : IConverter
{
    public string Name => "ItemsAdder";

    /// <summary>
    /// An ItemsAdder data folder has contents/, the legacy data/items_packs/ or data/resource_pack/, or IA's
    /// storage/*_cache.yml files. Oraxen/Nexo folders (settings.yml, mechanics.yml, items/ + pack/) are rejected.
    /// </summary>
    public bool Detect(string dir)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
        if (File.Exists(Path.Combine(dir, "settings.yml")) || File.Exists(Path.Combine(dir, "mechanics.yml"))) return false;
        if (Directory.Exists(Path.Combine(dir, "items"))
            && (Directory.Exists(Path.Combine(dir, "pack")) || Directory.Exists(Path.Combine(dir, "glyphs"))))
            return false;
        string storage = Path.Combine(dir, "storage");
        bool iaStorage = File.Exists(Path.Combine(storage, "items_ids_cache.yml"))
                         || File.Exists(Path.Combine(storage, "font_images_unicode_cache.yml"))
                         || File.Exists(Path.Combine(storage, "real_blocks_note_ids_cache.yml"))
                         || File.Exists(Path.Combine(storage, "real_wire_ids_cache.yml"));
        return Directory.Exists(Path.Combine(dir, "contents"))
               || Directory.Exists(Path.Combine(dir, "data", "items_packs"))
               || Directory.Exists(Path.Combine(dir, "data", "resource_pack"))
               || iaStorage;
    }

    /// <summary>The config files <see cref="Convert"/> reads; the app scans the same ones.</summary>
    public static List<string> ConfigFiles(string iaFolder) => IaConversion.ConfigFiles(iaFolder);

    public void Convert(string workDir, string nexoFolder, ConvertOptions options, ILog log, CancellationToken ct)
        => new IaConversion(workDir, nexoFolder, options, log, ct).Run();
}
