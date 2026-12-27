namespace NexoConverter.Core;

/// <summary>Checks the input/output before anything is written; reports roots dropped by the deduper.</summary>
public sealed class PrepareStep : IPipelineStep
{
    public string Id => "prepare";
    public void Run(ConversionContext ctx)
    {
        var session = ctx.Session;
        if (ctx.Roots.Count == 0)
            throw new IOException("No Oraxen/ItemsAdder data folder found in " + session.Input
                                  + (session.Unsupported.Count > 0 ? " (found only: " + string.Join(", ", session.Unsupported) + " - not supported)" : ""));
        foreach (var p in session.LoosePacks)
        {
            if (p.Items > 0 || p.Models > 0)
                ctx.Counting.Info($"Built a {p.Mode} pack \"{p.Namespace}\" from loose files in {p.Source}: {p.Items} item(s), {p.Models} model(s), {p.Textures} texture(s)");
            foreach (var n in p.Notes) ctx.Counting.Info($"Loose pack {p.Namespace}: {n}");
            foreach (var w in p.Warnings) ctx.Counting.Warn($"Loose pack {p.Namespace}: {w}");
        }
        foreach (var s in session.SkippedRoots)
            ctx.Counting.Warn($"Skipped {s.Root.Name} at {s.Root.Path}: {s.Reason}");
        foreach (var u in session.Unreadable)
            ctx.Counting.Warn("Could not read " + u);
        // the trailing separator on both sides also catches output == input
        if ((ctx.OutputNexo + Path.DirectorySeparatorChar).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(session.SourceDir)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The output folder must not be inside the input folder");
        ctx.Staging = session.NewTempDir("staging");
    }
}

/// <summary>Copies each root to a private work folder and runs its converter into staging.</summary>
public sealed class ConvertRootsStep : IPipelineStep
{
    public string Id => "convert";
    public void Run(ConversionContext ctx)
    {
        var roots = ctx.Roots;
        for (int i = 0; i < roots.Count; i++)
        {
            ctx.Ct.ThrowIfCancellationRequested();
            var root = roots[i];
            var c = root.Converter;
            if (c is ResourcePackConverter && !ctx.Options.ConvertPlainPacks)
            {
                ctx.Counting.Info($"Feature filter: left out plain resource pack {root.Path}");
                continue;
            }
            ctx.Counting.Info($"== {c.Name} detected at: {root.Path}");
            string work = Path.Combine(ctx.Session.NewTempDir("work" + i), c.Name);
            ctx.Options.Excluded.TryGetValue(Path.GetFullPath(root.Path), out var excluded);
            FileUtil.CopyRecursively(root.Path, work, include: rel => !IsExcluded(rel, excluded), ct: ctx.Ct);
            if (c is ResourcePackConverter)
            {
                Directory.CreateDirectory(work);
                var name = ConversionRunner.PackDisplayId(ctx.Session, root);
                for (int n = 2; !ctx.UsedPackNames.Add(name); n++) name = ConversionRunner.PackDisplayId(ctx.Session, root) + "_" + n;
                File.WriteAllText(Path.Combine(work, ResourcePackConverter.NameFile), name);
                if (excluded != null && excluded.Contains(ResourcePackConverter.ItemsMarker))
                    File.WriteAllText(Path.Combine(work, ResourcePackConverter.NoItemsFile), "");
            }
            var scoped = new ScopedProgressLog(ctx.Counting, i, roots.Count);
            try
            {
                c.Convert(work, ctx.Staging, ctx.Options, scoped, ctx.Ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                ctx.Counting.Error($"{c.Name} conversion failed", e);
            }
            // remember which root produced each staged file (first writer wins), for the manifest
            foreach (var f in FileUtil.WalkFiles(ctx.Staging))
                ctx.StagedBy.TryAdd(FileUtil.Rel(ctx.Staging, f), i);
        }
    }

    private static bool IsExcluded(string rel, HashSet<string>? excluded)
    {
        if (excluded == null || excluded.Count == 0) return false;
        foreach (var e in excluded)
            if (rel.Equals(e, StringComparison.OrdinalIgnoreCase) || rel.StartsWith(e.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }
}

/// <summary>Removes features the user switched off (elytras, sounds ...): no-op when everything is on.</summary>
public sealed class FeatureFilterStep : IPipelineStep
{
    public string Id => "filter";
    public void Run(ConversionContext ctx)
    {
        ctx.Ct.ThrowIfCancellationRequested();
        FeatureFilter.Apply(ctx.Staging, ctx.Options, ctx.Counting, ctx.Ct);
    }
}

/// <summary>Runs the fixups of one group on staging and adds what they changed to <see cref="RunResult.Fixes"/>.</summary>
public abstract class FixupGroupStep : IPipelineStep
{
    public abstract string Id { get; }
    protected abstract FixupGroup Group { get; }
    public void Run(ConversionContext ctx)
    {
        var fx = new FixupContext
        {
            Root = ctx.Staging, PackDir = Path.Combine(ctx.Staging, "pack"), OutputNexo = ctx.OutputNexo,
            Options = ctx.Options, Log = ctx.Counting, Ct = ctx.Ct,
        };
        Fixups.Run(Group, fx);
        ctx.Result.Fixes.AddRange(fx.Records);
    }
}

/// <summary>Fix mode only: duplicate item ids across files, CustomArmor items without an equippable component.</summary>
public sealed class ItemFixupsStep : FixupGroupStep
{
    public override string Id => "fixups";
    protected override FixupGroup Group => FixupGroup.Items;
}

/// <summary>Repairs model JSON that Nexo rejects and drops unused models with missing textures.</summary>
public sealed class SanitizeStep : FixupGroupStep
{
    public override string Id => "sanitize";
    protected override FixupGroup Group => FixupGroup.Pack;
}

/// <summary>Turns sounds.json into Nexo's sounds.yml when <see cref="ConvertOptions.SoundFormat"/> asks for it.</summary>
public sealed class SoundsStep : IPipelineStep
{
    public string Id => "sounds";
    public void Run(ConversionContext ctx)
    {
        if (ctx.Options.SoundFormat != SoundFormat.Nexo || !ctx.Options.ConvertSounds || !ctx.Options.ConvertResourcePack) return;
        foreach (var (from, to) in SoundsConverter.Run(ctx.Staging, ctx.Counting))
        {
            ctx.Replaced.Add(from);
            if (to != null && ctx.StagedBy.TryGetValue(from, out var root)) ctx.StagedBy.TryAdd(to, root);
        }
    }
}

/// <summary>Merges staging into the output Nexo folder following <see cref="ConvertOptions.Conflict"/>.</summary>
public sealed class MergeStep : IPipelineStep
{
    public string Id => "merge";
    public void Run(ConversionContext ctx)
    {
        var result = ctx.Result;
        var log = ctx.Counting;
        string staging = ctx.Staging, nexo = ctx.OutputNexo;
        ctx.Log.Progress(0.97, "merge");
        Directory.CreateDirectory(nexo);
        // a merged converter.yml is still part of this run's output (the push page must upload/merge it)
        if (MergeConverterYml(staging, nexo, log)) Produced(result, "converter.yml", "converter.yml");
        if (ctx.Options.Conflict != ConflictMode.Overwrite && MergeSoundsYml(staging, nexo, log)) Produced(result, "sounds.yml", "sounds.yml");
        var manifest = OutputManifest.Load(nexo);
        int updated = 0;
        foreach (var f in FileUtil.WalkFiles(staging))
        {
            var rel = FileUtil.Rel(staging, f);
            var target = Path.Combine(nexo, rel);
            if (File.Exists(target))
            {
                if (ctx.Options.Conflict == ConflictMode.Rename)
                {
                    if (FileUtil.SameContent(f, target))
                    {
                        Skipped(result, rel);
                        continue; // identical file already there: nothing to rename
                    }
                    if (ConversionRunner.IsRenamableConfig(rel))
                    {
                        var free = ConversionRunner.NextFreeName(nexo, rel, f);
                        if (free == null)
                        {
                            Skipped(result, rel);
                            continue; // an identical numbered copy already exists
                        }
                        var (newRel, newTarget) = free.Value;
                        if (!TryCopy(f, newTarget, newRel, log)) continue;
                        result.FilesRenamed++;
                        Produced(result, newRel, rel);
                        log.Warn($"<gold>{rel}</gold> already exists, saved as <gold>{newRel}</gold>");
                        continue;
                    }
                    // pack assets are referenced by path; renaming would break models, so keep the existing file
                    Skipped(result, rel);
                    log.Warn($"Skipping copying of <gold>{rel}</gold> as it already exists (assets are not renamed)...");
                    continue;
                }
                if (ctx.Options.Conflict == ConflictMode.Skip)
                {
                    if (FileUtil.SameContent(f, target))
                    {
                        Skipped(result, rel);
                        continue;
                    }
                    // the app's own file from an earlier run on the same source, not edited since: bring it up to date,
                    // or the output would keep what an older app version got wrong
                    if (manifest != null && manifest.Files.TryGetValue(rel, out var own)
                        && own.SourcePath == OutputManifest.SourceOf(ctx, rel).Path && OutputManifest.IsUnchanged(nexo, own))
                    {
                        if (!TryCopy(f, target, rel, log)) continue;
                        result.FilesOverwritten++;
                        updated++;
                        Produced(result, rel, rel);
                        continue;
                    }
                    Skipped(result, rel);
                    log.Warn($"Skipping copying of <gold>{rel}</gold> as it already exists...");
                    continue;
                }
            }
            bool existed = File.Exists(target);
            if (!TryCopy(f, target, rel, log)) continue;
            if (existed) result.FilesOverwritten++;
            Produced(result, rel, rel);
        }
        if (manifest != null && Fixups.GroupEnabled(FixupGroup.Items, ctx.Options) && !ctx.Options.DisabledFixups.Contains("item.cmd-component"))
            foreach (var rel in CmdComponentFixup.UpdateOld(nexo, manifest, result.ProducedFiles.ToHashSet(StringComparer.Ordinal)))
            {
                updated++;
                result.FilesOverwritten++;
                result.FilesWritten++;
                result.ProducedFiles.Add(rel);
            }
        if (updated > 0) log.Info($"Updated {updated} file(s) that an earlier run wrote and nobody edited");
        if (manifest == null) return;
        var produced = result.ProducedFiles.ToHashSet(StringComparer.Ordinal);
        var gone = VanillaItemDefinitionsFixup.RemoveOld(nexo, manifest, produced);
        foreach (var rel in ctx.Replaced)
            if (!produced.Contains(rel) && manifest.Files.TryGetValue(rel, out var e) && OutputManifest.IsUnchanged(nexo, e))
            {
                OutputManifest.DeleteFile(nexo, rel);
                gone.Add(rel);
            }
        if (gone.Count > 0)
            log.Warn($"Removed {gone.Count} file(s) of an earlier run that are no longer needed; delete them on the server too: {string.Join(", ", gone.Take(60))}{(gone.Count > 60 ? " ..." : "")}");
    }

    /// <summary>One file that is open in another program must not stop the rest; a full disk (error 112) must.</summary>
    private static bool TryCopy(string from, string to, string rel, ILog log)
    {
        try { FileUtil.CopyFile(from, to, true); return true; }
        catch (Exception e) when (e is UnauthorizedAccessException || (e is IOException && (e.HResult & 0xFFFF) != 112))
        {
            log.Error($"Could not write {rel}: {e.Message}");
            return false;
        }
    }

    private static void Produced(RunResult r, string rel, string stagedRel)
    {
        r.FilesWritten++;
        r.ProducedFiles.Add(rel);
        r.ProducedFrom[rel] = stagedRel;
    }

    private static void Skipped(RunResult r, string rel)
    {
        r.FilesSkipped++;
        r.SkippedFiles.Add(rel);
    }

    /// <summary>Nexo reads one sounds.yml: sounds of other packs already in the output stay, new ids are added.</summary>
    private static bool MergeSoundsYml(string staging, string nexo, ILog log)
    {
        string src = Path.Combine(staging, "sounds.yml"), dst = Path.Combine(nexo, "sounds.yml");
        if (!File.Exists(src) || !File.Exists(dst)) return false;
        try
        {
            var (text, added) = SoundsConverter.Merge(FileUtil.ReadText(dst), src);
            if (added > 0)
            {
                File.WriteAllText(dst, text, FileUtil.Utf8NoBom);
                log.Info($"Added {added} sound(s) to the existing sounds.yml");
            }
        }
        catch (Exception e) { log.Error("Failed to merge sounds.yml", e); }
        File.Delete(src);
        return true;
    }

    /// <summary>converter.yml is merged at YAML level so changedItemIds are never lost to the Skip policy.</summary>
    private static bool MergeConverterYml(string staging, string nexo, ILog log)
    {
        var src = Path.Combine(staging, "converter.yml");
        var dst = Path.Combine(nexo, "converter.yml");
        if (!File.Exists(src) || !File.Exists(dst)) return false;
        try
        {
            var old = FileUtil.ReadText(dst);
            var (text, added) = ConverterYmlMerger.Merge(old, src);
            if (text != old) File.WriteAllText(dst, text, FileUtil.Utf8NoBom);
            File.Delete(src);
            if (added > 0) log.Info($"Merged {added} changed item id(s) into existing converter.yml");
            return true;
        }
        catch (Exception e) { log.Error("Failed to merge converter.yml", e); return false; }
    }
}

/// <summary>Records what this run produced in Nexo/.nexoconverter/manifest.json (merged with earlier runs).</summary>
public sealed class ManifestStep : IPipelineStep
{
    public string Id => "manifest";
    public void Run(ConversionContext ctx)
    {
        try { OutputManifest.Update(ctx); }
        catch (Exception e) { ctx.Counting.Warn($"Could not write {OutputManifest.RelPath}: {e.Message}"); }
    }
}

/// <summary>Optional Nexo.zip next to the output Nexo folder (app metadata left out).</summary>
public sealed class ZipStep : IPipelineStep
{
    public string Id => "zip";
    public void Run(ConversionContext ctx)
    {
        if (!ctx.Options.ZipOutput) return;
        var zip = Path.Combine(ctx.OutputDir, "Nexo.zip");
        try { FileUtil.Zip(ctx.OutputNexo, zip, rel => !OutputManifest.IsAppMetadata(rel)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // the Nexo folder is complete at this point
            ctx.Counting.Error($"Could not write {zip}: {e.Message}");
            return;
        }
        ctx.Result.ZipPath = zip;
        ctx.Counting.Success("Wrote " + zip);
    }
}
