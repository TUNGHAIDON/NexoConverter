using NexoConverter.Core;
using Xunit;

namespace NexoConverter.Tests;

public class YamlIOTests
{
    [Theory]
    [InlineData("a: 1\nb: text\n")]
    [InlineData("list:\n- one\n- two\n")]
    [InlineData("nested:\n  key: value\n  number: 1.5\n  flag: true\n")]
    [InlineData("quoted: '&cRed: text'\n")]
    public void Dump_of_parse_is_stable(string yaml)
    {
        var once = YamlIO.Dump(YamlIO.Parse(yaml));
        var twice = YamlIO.Dump(YamlIO.Parse(once));
        Assert.Equal(once, twice);
    }

    [Fact]
    public void Parse_keeps_key_order()
    {
        var m = YamlIO.Parse("z: 1\na: 2\nm: 3\n");
        Assert.Equal(new[] { "z", "a", "m" }, m.Keys.ToArray());
    }
}

public class ConflictModeTests
{
    private static string Ia => TestPaths.Fixture("itemsadder");

    [Fact]
    public void Skip_keeps_existing_files_untouched()
    {
        using var tmp = new TempDir();
        Convert.Run(Ia, tmp.Path);
        var before = Tree.Hashes(Path.Combine(tmp.Path, "Nexo"));
        var r = Convert.Run(Ia, tmp.Path, new ConvertOptions { Conflict = ConflictMode.Skip });
        Assert.Equal(0, r.Errors);
        Assert.True(r.FilesSkipped > 0);
        Assert.Equal(before, Tree.Hashes(Path.Combine(tmp.Path, "Nexo")));
    }

    [Fact]
    public void Overwrite_rewrites_with_same_content()
    {
        using var tmp = new TempDir();
        Convert.Run(Ia, tmp.Path);
        var before = Tree.Hashes(Path.Combine(tmp.Path, "Nexo"));
        var r = Convert.Run(Ia, tmp.Path, new ConvertOptions { Conflict = ConflictMode.Overwrite });
        Assert.Equal(0, r.Errors);
        Assert.Equal(before, Tree.Hashes(Path.Combine(tmp.Path, "Nexo")));
    }

    [Fact]
    public void Rename_skips_identical_files_and_never_creates_numbered_copies()
    {
        using var tmp = new TempDir();
        Convert.Run(Ia, tmp.Path);
        var before = Tree.Hashes(Path.Combine(tmp.Path, "Nexo"));
        var r = Convert.Run(Ia, tmp.Path, new ConvertOptions { Conflict = ConflictMode.Rename });
        Assert.Equal(0, r.FilesRenamed);
        Assert.Equal(before.Keys, Tree.Hashes(Path.Combine(tmp.Path, "Nexo")).Keys);
    }

    [Fact]
    public void Rename_saves_a_changed_config_as_numbered_copy()
    {
        using var tmp = new TempDir();
        Convert.Run(Ia, tmp.Path);
        var nexo = Path.Combine(tmp.Path, "Nexo");
        var itemFile = Directory.EnumerateFiles(Path.Combine(nexo, "items"), "*.yml", SearchOption.AllDirectories).First();
        File.AppendAllText(itemFile, "# edited by hand\n");
        var r = Convert.Run(Ia, tmp.Path, new ConvertOptions { Conflict = ConflictMode.Rename });
        Assert.True(r.FilesRenamed >= 1);
        var stem = Path.GetFileNameWithoutExtension(itemFile);
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(itemFile)!, stem + "_1.yml")));
    }
}

public class DetectionTests
{
    [Theory]
    [InlineData("itemsadder", "ItemsAdder")]
    [InlineData("oraxen", "Oraxen")]
    [InlineData("resourcepack", "ResourcePack")]
    public void Each_fixture_is_detected_as_one_root_of_the_right_kind(string fixture, string converter)
    {
        using var s = InputSession.Open(TestPaths.Fixture(fixture), Convert.AllConverters());
        var root = Assert.Single(s.Roots);
        Assert.Equal(converter, root.Converter.Name);
    }
}
