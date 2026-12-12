using NexoConverter.Core;
using Xunit;

namespace NexoConverter.Tests;

public class UtilityTests
{
    private const string Settings = """
        # Nexo settings
        Plugin:
          language: english
        Pack:
          generation:
            # comment kept
            compression: BEST_COMPRESSION
            packsquash:
              enabled: false
              executable_path: plugins/Nexo/pack/packsquash/packsquash
          server:
            type: SELFHOST
            selfhost:
              port: 8082
        Misc:
          x: 1

        """;

    [Fact]
    public void Get_reads_nested_scalars()
    {
        Assert.Equal("false", YamlPatch.Get(Settings, "Pack", "generation", "packsquash", "enabled"));
        Assert.Equal("SELFHOST", YamlPatch.Get(Settings, "Pack", "server", "type"));
        Assert.Null(YamlPatch.Get(Settings, "Pack", "server", "lobfile", "api_key"));
        Assert.Null(YamlPatch.Get(Settings, "Misc", "type"));
    }

    [Fact]
    public void Set_replaces_in_place_and_keeps_the_rest()
    {
        var s = YamlPatch.Set(Settings, "true", "Pack", "generation", "packsquash", "enabled");
        Assert.Equal("true", YamlPatch.Get(s, "Pack", "generation", "packsquash", "enabled"));
        Assert.Contains("# comment kept", s);
        Assert.Equal(Settings.Split('\n').Length, s.Split('\n').Length);
    }

    [Fact]
    public void Set_adds_missing_keys_inside_their_parent_block()
    {
        var s = YamlPatch.Set(Settings, "LOBFILE", "Pack", "server", "type");
        s = YamlPatch.Set(s, "abc-123", "Pack", "server", "lobfile", "api_key");
        s = YamlPatch.Set(s, "plugins/Nexo/pack/packsquash/packsquash.toml", "Pack", "generation", "packsquash", "settings_path");
        Assert.Equal("LOBFILE", YamlPatch.Get(s, "Pack", "server", "type"));
        Assert.Equal("abc-123", YamlPatch.Get(s, "Pack", "server", "lobfile", "api_key"));
        Assert.Equal("8082", YamlPatch.Get(s, "Pack", "server", "selfhost", "port"));
        Assert.Contains("\n    lobfile:\n      api_key: abc-123\nMisc:", s.Replace("\r\n", "\n"));
        Assert.Contains("      settings_path: plugins/Nexo/pack/packsquash/packsquash.toml\n  server:", s.Replace("\r\n", "\n"));
        Assert.Equal("1", YamlPatch.Get(s, "Misc", "x"));
    }

    [Fact]
    public void Set_creates_top_level_section_and_quotes_odd_values()
    {
        var s = YamlPatch.Set("a: 1\n", "x y", "New", "key");
        Assert.Equal("a: 1\nNew:\n  key: 'x y'\n", s);
        Assert.Equal("x y", YamlPatch.Get(s, "New", "key"));
    }

    [Fact]
    public void Furniture_is_classified_for_nexo_and_itemsadder_items()
    {
        var nexo = YamlIO.Parse("chair:\n  material: PAPER\n  Mechanics:\n    furniture:\n      barrier: true\n");
        var ia = YamlIO.Parse("table:\n  behaviours:\n    furniture:\n      entity: item_display\n");
        var sword = YamlIO.Parse("sword:\n  material: DIAMOND_SWORD\n");
        Assert.True(FeatureFilter.Classify("chair", Nodes.Map(nexo, "chair")!).HasFlag(ItemTraits.Furniture));
        Assert.True(FeatureFilter.Classify("table", Nodes.Map(ia, "table")!).HasFlag(ItemTraits.Furniture));
        Assert.False(FeatureFilter.Classify("sword", Nodes.Map(sword, "sword")!).HasFlag(ItemTraits.Furniture));
    }

    [Fact]
    public void Furniture_off_removes_only_furniture_items()
    {
        var dir = Directory.CreateTempSubdirectory("nc-furn").FullName;
        try
        {
            var items = Path.Combine(dir, "items");
            Directory.CreateDirectory(items);
            File.WriteAllText(Path.Combine(items, "a.yml"),
                "chair:\n  material: PAPER\n  Mechanics:\n    furniture:\n      barrier: true\nsword:\n  material: DIAMOND_SWORD\n");
            FeatureFilter.Apply(dir, new ConvertOptions { ConvertFurniture = false }, new ConsoleLog());
            var y = YamlIO.Load(Path.Combine(items, "a.yml"));
            Assert.False(y.ContainsKey("chair"));
            Assert.True(y.ContainsKey("sword"));
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class ContentFilterTests
{
    [Fact]
    public void Plain_packs_off_keeps_itemsadder_models_and_textures()
    {
        using var t = new TempDir();
        var o = new ConvertOptions { ConvertPlainPacks = false };
        Convert.Run(TestPaths.Fixture("itemsadder"), t.Path, o);
        var pack = Path.Combine(t.Path, "Nexo", "pack");
        Assert.True(Directory.Exists(pack), "pack/ must still be written for ItemsAdder items");
        Assert.NotEmpty(Directory.GetFiles(pack, "*.png", SearchOption.AllDirectories));
    }

    [Fact]
    public void Plain_packs_off_skips_plain_resource_packs()
    {
        using var on = new TempDir();
        using var off = new TempDir();
        Convert.Run(TestPaths.Fixture("resourcepack"), on.Path);
        var r = Convert.Run(TestPaths.Fixture("resourcepack"), off.Path, new ConvertOptions { ConvertPlainPacks = false });
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(on.Path, "Nexo"), "*", SearchOption.AllDirectories));
        Assert.Equal(0, r.FilesWritten);
    }
}
