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
        if (ctx.OutputNexo.StartsWith(Path.GetFullPath(session.SourceDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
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
            FileUtil.CopyRecursively(root.Path, work, include: rel => !IsExcluded(rel, excluded));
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
        foreach (var f in FileUtil.WalkFiles(staging))
        {
            var rel = FileUtil.Rel(staging, f);
            var target = Path.Combine(nexo, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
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
                        File.Copy(f, newTarget, false);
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
                    Skipped(result, rel);
                    log.Warn($"Skipping copying of <gold>{rel}</gold> as it already exists...");
                    continue;
                }
                result.FilesOverwritten++;
            }
            File.Copy(f, target, true);
            Produced(result, rel, rel);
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

    /// <summary>converter.yml is merged at YAML level so changedItemIds are never lost to the Skip policy.</summary>
    private static bool MergeConverterYml(string staging, string nexo, ILog log)
    {
        var src = Path.Combine(staging, "converter.yml");
        var dst = Path.Combine(nexo, "converter.yml");
        if (!File.Exists(src) || !File.Exists(dst)) return false;
        try
        {
            var s = YamlIO.Load(src);
            var d = YamlIO.Load(dst);
            var sIds = Nodes.Map(s, "itemsadderConverter", "changedItemIds");
            var dIds = Nodes.MapOrCreate(d, "itemsadderConverter", "changedItemIds");
            int added = 0;
            if (sIds != null) foreach (var kv in sIds) { if (!Equals(dIds[kv.Key], kv.Value)) added++; dIds[kv.Key] = kv.Value; }
            Nodes.MergeKeepExisting(d, s);
            YamlIO.Save(d, dst);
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
        FileUtil.Zip(ctx.OutputNexo, zip, rel => !OutputManifest.IsAppMetadata(rel));
        ctx.Result.ZipPath = zip;
        ctx.Counting.Success("Wrote " + zip);
    }
}
