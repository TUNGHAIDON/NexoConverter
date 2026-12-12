using NexoConverter.Core;
using Xunit;

namespace NexoConverter.Tests;

/// <summary>
/// Converts each sample pack in Fixtures/ and compares the whole output tree, byte for byte, with Golden/.
/// Golden/ was recorded from v1.3.1: during the v2 refactor these tests prove the output did not change.
/// To accept an intended change, run once with UPDATE_GOLDEN=1 and review the diff in git.
/// </summary>
public class GoldenTests
{
    public static TheoryData<string, string> Cases() => new()
    {
        { "itemsadder", "default" }, { "itemsadder", "literal" },
        { "oraxen", "default" }, { "oraxen", "literal" },
        { "resourcepack", "default" }, { "resourcepack", "literal" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Output_matches_golden(string fixture, string mode)
    {
        using var tmp = new TempDir();
        var opts = mode == "literal" ? Convert.Literal() : new ConvertOptions();
        var log = new ListLog();
        var r = Convert.Run(TestPaths.Fixture(fixture), tmp.Path, opts, log);

        Assert.True(r.Errors == 0, "errors: " + string.Join("\n", log.Lines.Where(l => l.Level == LogLevel.Error).Select(l => l.Message)));
        Assert.True(r.FilesWritten > 0, "nothing written");

        var actual = Path.Combine(tmp.Path, "Nexo");
        var golden = TestPaths.Golden($"{fixture}-{mode}");
        if (TestPaths.UpdateGolden) { Tree.ReplaceWith(golden, actual); return; }

        Assert.True(Directory.Exists(golden), $"no golden output at {golden}; run with UPDATE_GOLDEN=1");
        var diffs = Tree.Diff(golden, actual);
        Assert.True(diffs.Count == 0, "output differs from golden:\n" + string.Join("\n", diffs));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Conversion_is_deterministic(string fixture, string mode)
    {
        using var a = new TempDir();
        using var b = new TempDir();
        var opts = () => mode == "literal" ? Convert.Literal() : new ConvertOptions();
        Convert.Run(TestPaths.Fixture(fixture), a.Path, opts());
        Convert.Run(TestPaths.Fixture(fixture), b.Path, opts());
        Assert.Empty(Tree.Diff(Path.Combine(a.Path, "Nexo"), Path.Combine(b.Path, "Nexo")));
    }

    [Fact]
    public void ProducedFiles_lists_every_written_file()
    {
        using var tmp = new TempDir();
        var r = Convert.Run(TestPaths.Fixture("itemsadder"), tmp.Path);
        var onDisk = Tree.Hashes(Path.Combine(tmp.Path, "Nexo")).Keys.ToHashSet();
        Assert.Equal(onDisk.OrderBy(x => x), r.ProducedFiles.Distinct().OrderBy(x => x));
    }
}
