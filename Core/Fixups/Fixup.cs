namespace NexoConverter.Core;

/// <summary>Which switch turns a group of fixups on: items = "Fix known Nexo converter bugs", pack = "Sanitize model JSON".</summary>
public enum FixupGroup { Items, Pack }

/// <summary>One change a fixup made: the fixup id, the file (relative to <see cref="FixupContext.Root"/>, forward slashes) and the log message.</summary>
public sealed record FixRecord(string FixId, string Path, string Message);

/// <summary>
/// A repair that is not part of Nexo's converter, applied to the staged output after the converters ran.
/// Each fixup has a stable id (used by --skip-fix, the manifest and reports) and never runs for literal output.
/// </summary>
public interface IFixup
{
    string Id { get; }
    FixupGroup Group { get; }
    /// <summary>One line in English, for reports and the CLI's --list-fixes.</summary>
    string Description { get; }
    void Apply(FixupContext ctx);
}

/// <summary>State shared by the fixups of one pass.</summary>
public sealed class FixupContext
{
    /// <summary>The (staging) Nexo folder; record paths are relative to it.</summary>
    public required string Root { get; init; }
    /// <summary>The resource pack folder to repair: Root/pack in a conversion, any pack folder for the pack checker.</summary>
    public required string PackDir { get; init; }
    /// <summary>The user's output Nexo folder (files of earlier runs count for duplicate ids / model references); null if none.</summary>
    public string? OutputNexo { get; init; }
    public required ConvertOptions Options { get; init; }
    public required ILog Log { get; init; }
    public CancellationToken Ct { get; init; }

    public List<FixRecord> Records { get; } = new();

    /// <summary>Logs the message exactly as before the refactor and records which fixup changed which file.</summary>
    public void Fixed(string fixId, string file, LogLevel level, string message)
    {
        Log.Log(level, message);
        var rel = System.IO.Path.IsPathRooted(file) ? FileUtil.Rel(Root, file) : file.Replace('\\', '/');
        lock (Records) Records.Add(new FixRecord(fixId, rel, ILog.StripTags(message)));
    }

    /// <summary>Switched off by the user (--skip-fix) or not listed in the target Nexo version's profile.</summary>
    public bool IsDisabled(string fixId) =>
        Options.DisabledFixups.Contains(fixId)
        || Options.Profile != null && !Options.Profile.Fixups.Contains(fixId, StringComparer.OrdinalIgnoreCase);
}

/// <summary>All fixups in the order they run.</summary>
public static class Fixups
{
    public static IReadOnlyList<IFixup> All { get; } = new IFixup[]
    {
        new DuplicateItemIdsFixup(),
        new StateTextureModelsFixup(),
        new FurnitureBarriersFixup(),
        new ArmorEquippableFixup(),
        new CmdComponentFixup(),
        new VanillaItemDefinitionsFixup(),
        new OverlayNamesFixup(),
        new PackJsonFixup(),
        new UnusedBrokenModelsFixup(),
        new NexoGlyphCharsFixup(),
        new VanillaGlyphFontFixup(),
        new PowerOfTwoTexturesFixup(),
    };

    /// <summary>Every fixup id with its description, including the per-file model/font fixes run by <see cref="PackJsonFixup"/>.</summary>
    public static IEnumerable<(string Id, FixupGroup Group, string Description)> Catalog()
    {
        foreach (var f in All)
        {
            if (f is PackJsonFixup)
            {
                yield return (PackJsonFixup.TrailingTextId, FixupGroup.Pack, "Remove leftover text after the end of a model or font JSON (Nexo cannot read the file)");
                foreach (var j in PackJsonFixes.All) yield return (j.Id, FixupGroup.Pack, j.Description);
            }
            else yield return (f.Id, f.Group, f.Description);
        }
    }

    public static bool GroupEnabled(FixupGroup g, ConvertOptions o) => g switch
    {
        FixupGroup.Items => o.FixKnownBugs && o.ConvertItems,
        FixupGroup.Pack => o.SanitizePack && o.ConvertResourcePack,
        _ => false,
    };

    /// <summary>Runs the fixups of one group (skipping disabled ids). A failing fixup is logged and the others still run.</summary>
    public static void Run(FixupGroup group, FixupContext ctx)
    {
        bool on = GroupEnabled(group, ctx.Options);
        foreach (var f in All.Where(f => f.Group == group))
        {
            ctx.Ct.ThrowIfCancellationRequested();
            // its own switch (ConvertOptions.PowerOfTwoTextures): runs even with model cleanup off
            if (f is PowerOfTwoTexturesFixup ? !ctx.Options.ConvertResourcePack : !on) continue;
            // pack.json is only a container: its model/font fixes are checked one by one
            if (f is not PackJsonFixup && ctx.IsDisabled(f.Id)) continue;
            f.Apply(ctx);
        }
    }
}
