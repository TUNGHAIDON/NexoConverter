using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using NexoConverter.Core;
using NexoConverter.ItemsAdder;
using NexoConverter.Oraxen;

namespace NexoConverter.Tests;

/// <summary>Locations inside the source tree (fixtures are read in place, never copied to bin/).</summary>
public static class TestPaths
{
    public static string TestsDir([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;
    public static string Fixture(string name) => Path.Combine(TestsDir(), "Fixtures", name, "input");
    public static string Golden(string name) => Path.Combine(TestsDir(), "Golden", name);

    /// <summary>Set UPDATE_GOLDEN=1 to rewrite Golden/ from the current converter output instead of comparing.</summary>
    public static bool UpdateGolden => Environment.GetEnvironmentVariable("UPDATE_GOLDEN") == "1";
}

/// <summary>A temp folder deleted on dispose.</summary>
public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nexoconv-test-" + Guid.NewGuid().ToString("N")[..10]);
    public TempDir() => Directory.CreateDirectory(Path);
    public void Dispose() { try { Directory.Delete(Path, true); } catch { } }
}

/// <summary>Collects log lines so tests can assert on warnings/errors.</summary>
public sealed class ListLog : ILog
{
    public List<(LogLevel Level, string Message)> Lines { get; } = new();
    public void Log(LogLevel level, string message) { lock (Lines) Lines.Add((level, ILog.StripTags(message))); }
}

public static class Convert
{
    /// <summary>Same converter list and order as the CLI and the app.</summary>
    public static IConverter[] AllConverters() =>
        new IConverter[] { new NexoPassthroughConverter(), new OraxenConverter(), new ItemsAdderConverter(), new ResourcePackConverter(new ItemsAdderConverter()) };

    public static RunResult Run(string input, string output, ConvertOptions? opts = null, ILog? log = null)
    {
        using var session = InputSession.Open(input, AllConverters());
        return ConversionRunner.Run(session, session.Roots, output, opts ?? new ConvertOptions(), log ?? new ListLog());
    }

    /// <summary>Options of the CLI's --literal: Nexo's converter output, no fixes, no sanitize.</summary>
    public static ConvertOptions Literal() => new() { FixKnownBugs = false, SanitizePack = false };
}

public static class Tree
{
    /// <summary>Relative path (forward slashes) → SHA-256 of every file under dir, without the app's .nexoconverter/ metadata.</summary>
    public static SortedDictionary<string, string> Hashes(string dir, bool includeAppMetadata = false)
    {
        var map = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (!Directory.Exists(dir)) return map;
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(dir, f).Replace('\\', '/');
            if (!includeAppMetadata && OutputManifest.IsAppMetadata(rel)) continue;
            map[rel] = System.Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)));
        }
        return map;
    }

    /// <summary>Human-readable differences between two folders; empty when identical byte for byte.</summary>
    public static List<string> Diff(string expectedDir, string actualDir)
    {
        var e = Hashes(expectedDir);
        var a = Hashes(actualDir);
        var diffs = new List<string>();
        foreach (var k in e.Keys.Except(a.Keys)) diffs.Add("missing  " + k);
        foreach (var k in a.Keys.Except(e.Keys)) diffs.Add("extra    " + k);
        foreach (var k in e.Keys.Intersect(a.Keys))
            if (e[k] != a[k]) diffs.Add("changed  " + k);
        return diffs;
    }

    public static void ReplaceWith(string target, string source)
    {
        if (Directory.Exists(target)) Directory.Delete(target, true);
        foreach (var f in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            if (OutputManifest.IsAppMetadata(Path.GetRelativePath(source, f))) continue;
            var dest = Path.Combine(target, Path.GetRelativePath(source, f));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(f, dest);
        }
    }
}
