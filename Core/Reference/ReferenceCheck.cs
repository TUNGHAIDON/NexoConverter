namespace NexoConverter.Core;

/// <summary>Result of comparing one ItemsAdder/Oraxen root of the input with Nexo's own converter.</summary>
public sealed record ReferenceRootResult(string Plugin, string SourcePath, string AppOutput, string ReferenceOutput,
    string ServerLog, IReadOnlyList<ReferenceDiff> Diffs)
{
    public int Same => Diffs.Count(d => d.Kind == ReferenceDiffKind.Same);
    public int Known => Diffs.Count(d => d.Kind == ReferenceDiffKind.Known);
    public int Problems => Diffs.Count(d => d.IsProblem);
}

public sealed class ReferenceReport
{
    public required string NexoVersion { get; init; }
    public required NexoVersionProfile Profile { get; init; }
    public required ProfileMatch ProfileMatch { get; init; }
    public List<ReferenceRootResult> Roots { get; } = new();
    /// <summary>Roots Nexo has no converter for (resource packs, Nexo folders), with the reason.</summary>
    public List<string> SkippedRoots { get; } = new();
    public int Problems => Roots.Sum(r => r.Problems);
}

/// <summary>
/// The reference check: converts every ItemsAdder / Oraxen root of an input twice, with the app (--literal) and with
/// Nexo's own converter on a local test server, and compares the results file by file.
/// </summary>
public static class ReferenceCheck
{
    public sealed class Options
    {
        /// <summary>Input folder or .zip (same as a conversion).</summary>
        public required string Input { get; init; }
        public required string NexoJar { get; init; }
        /// <summary>Downloads (JRE, Paper), test servers and the last check's outputs live here.</summary>
        public required string ReferenceDir { get; init; }
        /// <summary>The user accepted the Minecraft EULA for the test server.</summary>
        public required bool EulaAccepted { get; init; }
        /// <summary>java.exe to use; null = <see cref="JavaRuntime.Find"/>.</summary>
        public string? JavaExe { get; init; }
        /// <summary>Download a JRE when no suitable Java is found (the caller asked the user first).</summary>
        public bool AllowJavaDownload { get; init; }
    }

    public static async Task<ReferenceReport> RunAsync(Options o, IEnumerable<IConverter> converters, ILog log, CancellationToken ct)
    {
        if (!o.EulaAccepted) throw new InvalidOperationException("The Minecraft EULA has not been accepted (" + NexoReferenceServer.EulaUrl + ")");
        var jar = NexoJarInfo.Read(o.NexoJar);
        var (profile, match) = NexoProfiles.Match(jar);
        var report = new ReferenceReport { NexoVersion = jar.Version, Profile = profile, ProfileMatch = match };
        log.Info($"Reference check with Nexo {jar.Version} ({profile}, {match})");

        int major = profile.Reference.JavaMajor;
        var java = o.JavaExe ?? JavaRuntime.Find(o.ReferenceDir, major);
        if (java == null)
        {
            if (!o.AllowJavaDownload) throw new InvalidOperationException($"Java {major}+ not found");
            java = await JavaRuntime.DownloadAsync(o.ReferenceDir, major, log, ct);
        }
        var serverDir = Path.Combine(o.ReferenceDir, "paper-" + profile.Reference.PaperVersion);
        await PaperDownload.EnsureAsync(serverDir, profile.Reference.PaperVersion, log, ct);
        var server = new NexoReferenceServer { ServerDir = serverDir, JavaExe = java, NexoJar = o.NexoJar, EulaAccepted = true };

        var runs = Path.Combine(o.ReferenceDir, "last-check");
        if (Directory.Exists(runs)) FileUtil.DeleteRecursively(runs);
        using var session = InputSession.Open(o.Input, converters, ct: ct);
        int i = 0;
        foreach (var root in session.Roots)
        {
            ct.ThrowIfCancellationRequested();
            if (root.Name is not ("ItemsAdder" or "Oraxen"))
            {
                report.SkippedRoots.Add($"{root.Name} at {root.Path}: Nexo has no converter for it");
                continue;
            }
            var dir = Path.Combine(runs, $"{++i}-{root.Name}");
            log.Info($"== {root.Name} at {root.Path}");
            var appOut = Path.Combine(dir, "app");
            var r = ConversionRunner.Run(session, new[] { root }, appOut,
                new ConvertOptions { FixKnownBugs = false, SanitizePack = false }, new QuietLog(log), ct);
            var refOut = Path.Combine(dir, "nexo");
            var res = await server.RunAsync(root.Name, root.Path, refOut, log, ct);
            var diffs = ReferenceComparer.Compare(r.OutputNexo, res.OutputNexo, res.LogText, profile);
            var rr = new ReferenceRootResult(root.Name, session.ResolveReal(root.Path).Path, r.OutputNexo, res.OutputNexo, res.LogFile, diffs);
            report.Roots.Add(rr);
            (rr.Problems == 0 ? (Action<string>)log.Success : log.Warn)(
                $"{root.Name}: {rr.Same} identical, {rr.Known} known differences, {rr.Problems} real differences");
        }
        return report;
    }

    /// <summary>Forwards only warnings/errors of the app conversion (its info lines would drown the check's own).</summary>
    private sealed class QuietLog(ILog inner) : ILog
    {
        public void Log(LogLevel level, string message) { if (level >= LogLevel.Warn) inner.Log(level, message); }
    }
}
