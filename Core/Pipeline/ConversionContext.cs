namespace NexoConverter.Core;

public sealed class RunResult
{
    public string OutputNexo { get; init; } = "";
    public string? ZipPath { get; set; }
    public int FilesWritten { get; set; }
    public int FilesSkipped { get; set; }
    public int FilesOverwritten { get; set; }
    /// <summary>Files saved under a numbered name (ConflictMode.Rename).</summary>
    public int FilesRenamed { get; set; }
    public int Warnings { get; set; }
    public int Errors { get; set; }
    public List<string> SkippedFiles { get; } = new();
    /// <summary>Relative paths (forward slashes, relative to the Nexo folder) of every file this run produced.</summary>
    public List<string> ProducedFiles { get; } = new();
    /// <summary>For each produced file (output-relative path): the staging-relative path it came from (differs when renamed).</summary>
    public Dictionary<string, string> ProducedFrom { get; } = new(StringComparer.Ordinal);
    /// <summary>Every change the fixups made (paths relative to the staged Nexo folder, i.e. before any rename).</summary>
    public List<FixRecord> Fixes { get; } = new();
    public TimeSpan Duration { get; set; }
}

/// <summary>Everything one conversion run shares between its pipeline steps. No global state.</summary>
public sealed class ConversionContext
{
    public required InputSession Session { get; init; }
    public required IReadOnlyList<PluginRoot> Roots { get; init; }
    public required ConvertOptions Options { get; init; }
    /// <summary>The caller's log (used for overall progress).</summary>
    public required ILog Log { get; init; }
    /// <summary>Log that counts warnings / errors for <see cref="RunResult"/>; steps write here.</summary>
    public required ILog Counting { get; init; }
    public CancellationToken Ct { get; init; }

    /// <summary>The user's chosen output folder (Nexo/ and Nexo.zip go inside).</summary>
    public required string OutputDir { get; init; }
    /// <summary>OutputDir/Nexo: the folder the run merges into.</summary>
    public required string OutputNexo { get; init; }
    /// <summary>Empty temp Nexo folder the converters write into; merged into <see cref="OutputNexo"/> at the end.</summary>
    public string Staging { get; set; } = "";

    public required RunResult Result { get; init; }

    /// <summary>Staging-relative path (forward slashes) → index in <see cref="Roots"/> of the root whose converter wrote it first.</summary>
    public Dictionary<string, int> StagedBy { get; } = new(StringComparer.Ordinal);
    /// <summary>Paths this run no longer writes because the content moved (sounds): an earlier run's copy is removed.</summary>
    public HashSet<string> Replaced { get; } = new(StringComparer.Ordinal);
    /// <summary>Resource pack names already used in this run (duplicates get _2, _3 ...).</summary>
    public HashSet<string> UsedPackNames { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>One stage of a conversion run.</summary>
public interface IPipelineStep
{
    /// <summary>Stable id (for logs and tests), e.g. "convert", "merge".</summary>
    string Id { get; }
    void Run(ConversionContext ctx);
}

internal sealed class CountingLog : ILog
{
    private readonly ILog _inner;
    public int Warnings, Errors;
    public CountingLog(ILog inner) => _inner = inner;
    public void Log(LogLevel level, string message)
    {
        if (level == LogLevel.Warn) Interlocked.Increment(ref Warnings);
        if (level == LogLevel.Error) Interlocked.Increment(ref Errors);
        _inner.Log(level, message);
    }
    public void Progress(double fraction, string stage) => _inner.Progress(fraction, stage);
}

/// <summary>Maps a converter's 0..1 progress into its slice of the whole run (merge = last 5%).</summary>
internal sealed class ScopedProgressLog : ILog
{
    private readonly ILog _inner; private readonly int _index, _count;
    public ScopedProgressLog(ILog inner, int index, int count) { _inner = inner; _index = index; _count = count; }
    public void Log(LogLevel level, string message) => _inner.Log(level, message);
    public void Progress(double fraction, string stage) =>
        _inner.Progress(0.95 * (_index + Math.Clamp(fraction, 0, 1)) / _count, stage);
}
