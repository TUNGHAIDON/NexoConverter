using Xunit;
using NexoConverter.Core;

namespace NexoConverter.Tests;

/// <summary>Folders of loose Blockbench exports (model .json + .png side by side, no assets/).</summary>
public class LoosePackTests
{
    /// <summary>A PNG signature + IHDR with the given size (the builder only reads the header).</summary>
    private static byte[] Png(int w, int h)
    {
        var b = new byte[33];
        new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }.CopyTo(b, 0);
        b[16] = (byte)(w >> 24); b[17] = (byte)(w >> 16); b[18] = (byte)(w >> 8); b[19] = (byte)w;
        b[20] = (byte)(h >> 24); b[21] = (byte)(h >> 16); b[22] = (byte)(h >> 8); b[23] = (byte)h;
        return b;
    }

    private static string Model(string tex, string? parent = null) =>
        "{\"credit\":\"x\"," + (parent != null ? $"\"parent\":\"{parent}\"," : "")
        + $"\"textures\":{{\"1\":\"set:{tex}\"}},\"elements\":[{{\"from\":[0,0,0],\"to\":[1,1,1],\"faces\":{{\"north\":{{\"uv\":[0,0,1,1],\"texture\":\"#1\"}}}}}}]}}";

    /// <summary>sword, bow (+3 pulling states), a 3D helmet with an unknown parent, armor icons and 2:1 layers.</summary>
    private static string MakeSet(string root)
    {
        var d = Path.Combine(root, "my_set");
        Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, "x_sword.json"), Model("x_sword"));
        File.WriteAllBytes(Path.Combine(d, "x_sword.png"), Png(16, 16));
        File.WriteAllText(Path.Combine(d, "x_bow.json"), Model("x_bow"));
        for (int i = 0; i < 3; i++) File.WriteAllText(Path.Combine(d, $"x_bow_{i}.json"), Model("x_bow"));
        File.WriteAllBytes(Path.Combine(d, "x_bow.png"), Png(32, 32));
        File.WriteAllText(Path.Combine(d, "x_helmet.json"), Model("x_helmet", "somepack"));
        File.WriteAllBytes(Path.Combine(d, "x_helmet.png"), Png(32, 32));
        File.WriteAllBytes(Path.Combine(d, "x_chestplate_icon.png"), Png(16, 16));
        File.WriteAllBytes(Path.Combine(d, "x_chestplate.png"), Png(128, 64));
        File.WriteAllBytes(Path.Combine(d, "x_leggings.png"), Png(128, 64));
        return d;
    }

    [Fact]
    public void A_loose_folder_is_only_reported_when_the_option_is_off()
    {
        using var t = new TempDir();
        var d = MakeSet(t.Path);
        Assert.True(LoosePack.IsLooseModelDir(d));
        using var s = InputSession.Open(d, Convert.AllConverters());
        Assert.Empty(s.Roots);
        Assert.Single(s.LooseModelDirs);
        Assert.Empty(s.LoosePacks);
    }

    [Fact]
    public void Nexo_mode_builds_items_and_a_standard_pack_layout()
    {
        using var t = new TempDir();
        var d = MakeSet(t.Path);
        var outDir = Path.Combine(t.Path, "out");
        using (var s = InputSession.Open(d, Convert.AllConverters(), loose: LoosePackMode.Nexo))
        {
            Assert.Equal("Nexo", Assert.Single(s.Roots).Name);
            var r = ConversionRunner.Run(s, s.Roots, outDir, new ConvertOptions { LoosePackMode = LoosePackMode.Nexo }, new ListLog());
            Assert.Equal(0, r.Errors);
        }
        var nexo = Path.Combine(outDir, "Nexo");
        var assets = Path.Combine(nexo, "pack", "assets", "set");
        Assert.True(File.Exists(Path.Combine(assets, "models", "item", "x_bow_2.json")));
        Assert.True(File.Exists(Path.Combine(assets, "textures", "item", "x_sword.png")));
        Assert.True(File.Exists(Path.Combine(assets, "textures", "armor", "x_layer_1.png")));
        Assert.True(File.Exists(Path.Combine(assets, "textures", "armor", "x_layer_2.png")));

        // texture paths rewritten, unknown parent removed
        var helmet = File.ReadAllText(Path.Combine(assets, "models", "item", "x_helmet.json"));
        Assert.Contains("\"set:item/x_helmet\"", helmet);
        Assert.DoesNotContain("somepack", helmet);

        var items = YamlIO.Load(Path.Combine(nexo, "items", "set.yml"));
        Assert.Equal("DIAMOND_SWORD", Nodes.GetString(items, null, "x_sword", "material"));
        Assert.Equal("BOW", Nodes.GetString(items, null, "x_bow", "material"));
        Assert.Equal(3, Nodes.StringList(items, "x_bow", "Pack", "pulling_models").Count);
        Assert.False(items.ContainsKey("x_bow_0"));
        // 3D helmet: worn as a hat, renamed so Nexo does not take it for custom armor
        Assert.Equal("HEAD", Nodes.GetString(items, null, "x_hat", "Components", "equippable", "slot"));
        Assert.Equal("set:item/x_helmet", Nodes.GetString(items, null, "x_hat", "Pack", "model"));
        // armor piece from the icon + 2:1 layers
        Assert.Equal("CHAINMAIL_CHESTPLATE", Nodes.GetString(items, null, "x_chestplate", "material"));
        Assert.Equal("set:armor/x_layer_1", Nodes.GetString(items, null, "x_chestplate", "Pack", "CustomArmor", "layer1"));
        Assert.Equal("nexo:x", Nodes.GetString(items, null, "x_chestplate", "Components", "equippable", "asset_id"));
    }

    [Fact]
    public void ItemsAdder_mode_converts_like_an_ItemsAdder_namespace()
    {
        using var t = new TempDir();
        var d = MakeSet(t.Path);
        var outDir = Path.Combine(t.Path, "out");
        using (var s = InputSession.Open(d, Convert.AllConverters(), loose: LoosePackMode.ItemsAdder))
        {
            Assert.Equal("ItemsAdder", Assert.Single(s.Roots).Name);
            var r = ConversionRunner.Run(s, s.Roots, outDir, new ConvertOptions(), new ListLog());
            Assert.Equal(0, r.Errors);
        }
        var nexo = Path.Combine(outDir, "Nexo");
        Assert.True(File.Exists(Path.Combine(nexo, "pack", "external_packs", "ItemsAdder", "assets", "set", "models", "item", "x_sword.json")));
        var file = Assert.Single(Directory.GetFiles(Path.Combine(nexo, "items", "itemsadder", "set"), "*.yml"));
        var items = YamlIO.Load(file);
        Assert.Equal("set:item/x_sword", Nodes.GetString(items, null, "x_sword", "Pack", "model"));
        Assert.Equal(3, Nodes.StringList(items, "x_bow", "Pack", "pulling_models").Count);
        Assert.Equal("set:armor/x_layer_2", Nodes.GetString(items, null, "x_chestplate", "Pack", "CustomArmor", "layer2"));
        Assert.Equal("HEAD", Nodes.GetString(items, null, "x_hat", "Components", "equippable", "slot"));
    }
}
