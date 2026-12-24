using NexoConverter.Core;
using Xunit;

namespace NexoConverter.Tests;

public class YamlIOTests
{
    [Theory]
    [InlineData("a: &x [*x]\n")]
    [InlineData("? &x [*x]\n: 1\n")]
    public void SelfReferencingAlias_Throws_InsteadOfCrashing(string yaml) =>
        Assert.Throws<InsufficientExecutionStackException>(() => YamlIO.Parse(yaml));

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

    [Fact]
    public void A_contents_folder_picked_on_its_own_is_one_ItemsAdder_root_with_every_namespace()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "nexoconv-test-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var plugin = Path.Combine(tmp, "ItemsAdder");
            var contents = Path.Combine(plugin, "contents");
            FileUtil.CopyRecursively(Path.Combine(TestPaths.Fixture("itemsadder"), "ItemsAdder", "contents"), contents);
            // layouts real packs use that are not "configs/ + resourcepack/": yaml in an oddly named folder,
            // assets/ directly in the namespace folder
            var odd = Path.Combine(contents, "park_plus", "items_packs");
            Directory.CreateDirectory(odd);
            File.WriteAllText(Path.Combine(odd, "park.yml"), "info:\n  namespace: park_plus\nitems:\n  bench:\n    resource:\n      material: PAPER\n");
            Directory.CreateDirectory(Path.Combine(contents, "park_plus", "resource_pack", "assets", "park_plus", "models"));
            int expected = Directory.GetDirectories(contents).Length;

            using var s = InputSession.Open(contents, Convert.AllConverters());
            var root = Assert.Single(s.Roots);
            Assert.Equal("ItemsAdder", root.Converter.Name);
            Assert.Equal(expected, Directory.GetDirectories(Path.Combine(root.Path, "contents")).Length);

            // the app's notice: contents/ picked without its ItemsAdder folder (which has no glyph cache yet)
            var c = Assert.Single(s.ContentsOnly);
            Assert.Equal(plugin, c.PluginFolder);
            Assert.False(c.HasGlyphCache);
            Directory.CreateDirectory(Path.Combine(plugin, "storage"));
            File.WriteAllText(Path.Combine(plugin, "storage", "font_images_unicode_cache.yml"), "x: 1\n");
            using var s2 = InputSession.Open(contents, Convert.AllConverters());
            Assert.True(Assert.Single(s2.ContentsOnly).HasGlyphCache);
            // the whole ItemsAdder folder: no notice
            using var whole = InputSession.Open(plugin, Convert.AllConverters());
            Assert.Empty(whole.ContentsOnly);
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }
}

public class PackJsonTests
{
    [Fact]
    public void Duplicate_keys_keep_the_last_value_and_never_throw_later()
    {
        // vanilla-style model with a repeated key (seen in a real pack's enchanting_table.json)
        var node = PackJson.Parse("{ \"gui_light\": \"side\", /* c */ \"parent\": \"block/x\", \"gui_light\": \"front\", }");
        var o = Assert.IsType<System.Text.Json.Nodes.JsonObject>(node);
        Assert.Equal("front", (string?)o["gui_light"]);
        Assert.Equal(2, o.Count);
        Assert.Equal("{\"gui_light\":\"front\",\"parent\":\"block/x\"}", o.ToJsonString());
    }
}

public class OpenProgressTests
{
    [Fact]
    public void Opening_a_zip_reports_rising_progress_up_to_one()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nexoconv-test-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(dir);
            var zip = Path.Combine(dir, "pack.zip");
            System.IO.Compression.ZipFile.CreateFromDirectory(TestPaths.Fixture("oraxen"), zip);
            var seen = new List<double>();
            using (var s = InputSession.Open(zip, Convert.AllConverters(), progress: seen.Add))
                Assert.NotEmpty(s.Roots);
            Assert.NotEmpty(seen);
            Assert.Equal(1, seen[^1]);
            for (int i = 1; i < seen.Count; i++) Assert.True(seen[i] >= seen[i - 1]);
            Assert.All(seen, v => Assert.InRange(v, 0, 1));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
