namespace NexoConverter.Core;

/// <summary>Adds the converted items to MMOItems/item/ next to the output Nexo folder (<see cref="MmoItems"/>).</summary>
public sealed class MmoItemsStep : IPipelineStep
{
    public string Id => "mmoitems";

    public void Run(ConversionContext ctx)
    {
        if (!ctx.Options.MmoItems) return;
        var log = ctx.Counting;
        var r = MmoItems.ReadNexo(Path.Combine(ctx.Staging, "items"), log);
        try { MmoItems.InstallAsync(new LocalNexoTarget(ctx.OutputDir), r.Items, null, log, ctx.Ct).GetAwaiter().GetResult(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Error("MMOItems: " + e.Message); }
        log.Info($"MMOItems: left out {r.LeftOut} (furniture, blocks, discs, paintings)");
        if (r.WithStats > 0) log.Warn($"MMOItems: {r.WithStats} item(s) have attributes (damage, armor ...) that are not carried over, set them as MMOItems stats");
    }
}
