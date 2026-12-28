namespace NexoConverter.Core;

/// <summary>
/// A conversion run as an ordered list of steps:
/// prepare → convert (work copy → converter → staging) → filter → fixups → sanitize → sounds → merge → manifest → mmoitems → zip.
/// </summary>
public sealed class ConversionPipeline
{
    public IReadOnlyList<IPipelineStep> Steps { get; }

    public ConversionPipeline(IEnumerable<IPipelineStep> steps) => Steps = steps.ToList();

    public static ConversionPipeline Default() => new(new IPipelineStep[]
    {
        new PrepareStep(), new ConvertRootsStep(), new FeatureFilterStep(), new ItemFixupsStep(), new SanitizeStep(), new SoundsStep(),
        new MergeStep(), new ManifestStep(), new MmoItemsStep(), new ZipStep(),
    });

    public RunResult Run(InputSession session, IEnumerable<PluginRoot> roots, string outputDir, ConvertOptions opts,
        ILog log, CancellationToken ct = default)
    {
        var started = DateTime.UtcNow;
        var counting = new CountingLog(log);
        var output = Path.GetFullPath(outputDir);
        var nexo = Path.Combine(output, "Nexo");
        var ctx = new ConversionContext
        {
            Session = session, Roots = roots.ToList(), Options = opts, Log = log, Counting = counting, Ct = ct,
            OutputDir = output, OutputNexo = nexo, Result = new RunResult { OutputNexo = nexo },
        };
        // steps check the token themselves: once merging into the output has started it is not interrupted
        foreach (var step in Steps)
            step.Run(ctx);
        var result = ctx.Result;
        result.Warnings = counting.Warnings;
        result.Errors = counting.Errors;
        result.Duration = DateTime.UtcNow - started;
        log.Progress(1, "done");
        counting.Success($"Done. Output: {nexo}");
        return result;
    }
}
