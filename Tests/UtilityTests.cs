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
    public async Task LobFile_creates_settings_from_the_default_when_missing()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nexoconv-lob-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            await NexoUtilities.ApplyLobFileAsync(new LocalNexoTarget(dir), "key123", Path.Combine(dir, "work"), new ListLog(), CancellationToken.None);
            var s = File.ReadAllText(Path.Combine(dir, NexoUtilities.SettingsFile));
            Assert.Equal("LOBFILE", YamlPatch.Get(s, "Pack", "server", "type"));
            Assert.Equal("key123", YamlPatch.Get(s, "Pack", "server", "lobfile", "api_key"));
            Assert.Equal("english", YamlPatch.Get(s, "Plugin", "language"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Server_read_error_is_not_treated_as_a_missing_settings_file()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nexoconv-nix-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            // fake nixscp: every call is logged; --get fails like a dropped connection
            var calls = Path.Combine(dir, "calls.txt");
            var exe = Path.Combine(dir, "nixscp.cmd");
            File.WriteAllText(exe, $"@echo %1>>\"{calls}\"\r\n@echo connection reset by peer 1>&2\r\n@exit /b 1\r\n");
            var t = new ServerNexoTarget(new NixScpClient(exe), "site", "/plugins/Nexo", Path.Combine(dir, "tmp"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                NexoUtilities.ApplyLobFileAsync(t, "key123", Path.Combine(dir, "work"), new ListLog(), CancellationToken.None));
            Assert.DoesNotContain("--put", File.ReadAllText(calls));
        }
        finally { Directory.Delete(dir, true); }
    }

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

    [Theory]
    // the structure decides first, whatever the material
    [InlineData("material: PAPER\nMechanics:\n  furniture:\n    barrier: true", ItemTraits.Furniture)]
    [InlineData("material: LEATHER_BOOTS\nMechanics:\n  furniture:\n    barrier: true", ItemTraits.Furniture)]
    [InlineData("resource:\n  material: PAPER\nbehaviours:\n  furniture:\n    entity: item_display", ItemTraits.Furniture)]
    [InlineData("material: PAPER\nMechanics:\n  custom_block:\n    type: NOTEBLOCK", ItemTraits.Block)]
    [InlineData("resource:\n  material: PAPER\nspecific_properties:\n  block:\n    placed_model: {}", ItemTraits.Block)]
    [InlineData("material: PAPER\nComponents:\n  equippable:\n    slot: HEAD", ItemTraits.PlayerArmor)]
    [InlineData("resource:\n  material: PAPER\nbehaviours:\n  hat: true", ItemTraits.PlayerArmor)]
    // then armor materials; anything left is a plain item
    [InlineData("material: CHAINMAIL_HELMET", ItemTraits.PlayerArmor)]
    [InlineData("material: PAPER", ItemTraits.Plain)]
    [InlineData("material: LEATHER_HORSE_ARMOR", ItemTraits.Plain)]
    [InlineData("material: DIAMOND_SWORD", ItemTraits.Plain)]
    [InlineData("material: minecraft:diamond_helmet", ItemTraits.PlayerArmor)]
    public void Every_item_has_one_kind(string yaml, ItemTraits kind) =>
        Assert.Equal(kind, FeatureFilter.Classify("some_id", YamlIO.Parse(yaml + "\n")));

    [Fact]
    public void Plain_items_off_keeps_the_other_kinds_and_their_templates()
    {
        using var t = new TempDir();
        var items = Path.Combine(t.Path, "items");
        Directory.CreateDirectory(items);
        File.WriteAllText(Path.Combine(items, "a.yml"),
            "base:\n  material: PAPER\nchair:\n  template: base\n  Mechanics:\n    furniture:\n      barrier: true\n" +
            "red_chair:\n  template: chair\nboots:\n  material: LEATHER_BOOTS\nsword:\n  material: DIAMOND_SWORD\n");
        FeatureFilter.Apply(t.Path, new ConvertOptions { ConvertPlainItems = false }, new ConsoleLog());
        Assert.Equal(new[] { "base", "chair", "red_chair", "boots" }, YamlIO.Load(Path.Combine(items, "a.yml")).Keys);
    }

    [Theory]
    // own armor material, but the template's structure makes it furniture
    [InlineData("base:\n  material: PAPER\n  Mechanics:\n    furniture: {}\nx:\n  template: base\n  material: LEATHER_HELMET\n", ItemTraits.Furniture)]
    [InlineData("base:\n  material: PAPER\n  Mechanics:\n    furniture: {}\nlook:\n  material: STICK\nx:\n  template: [base, look]\n", ItemTraits.Furniture)]
    // own values win over the template's, a later template over an earlier one
    [InlineData("base:\n  material: IRON_HELMET\nx:\n  template: base\n  material: STICK\n", ItemTraits.Plain)]
    [InlineData("a:\n  material: STICK\nb:\n  material: IRON_HELMET\nx:\n  template: [a, b]\n", ItemTraits.PlayerArmor)]
    [InlineData("x:\n  template: y\ny:\n  template: x\n  material: IRON_HELMET\n", ItemTraits.PlayerArmor)]   // cycle
    public void Kind_includes_what_templates_add(string yaml, ItemTraits kind) =>
        Assert.Equal(kind, FeatureFilter.ClassifyAll(Nodes.ChildMaps(YamlIO.Parse(yaml)))["x"]);

    [Fact]
    public void Templates_may_come_from_other_files_but_own_ids_win()
    {
        static IEnumerable<KeyValuePair<string, YMap>> Items(string yaml) => Nodes.ChildMaps(YamlIO.Parse(yaml));
        var others = Items("base:\n  Mechanics:\n    furniture: {}\nhat:\n  material: IRON_HELMET\n").ToDictionary(kv => kv.Key, kv => kv.Value);
        var kinds = FeatureFilter.ClassifyAll(Items("sofa:\n  template: base\nhat:\n  material: STICK\nx:\n  template: hat\n"), others);
        Assert.Equal(new[] { ("sofa", ItemTraits.Furniture), ("hat", ItemTraits.Plain), ("x", ItemTraits.Plain) }, kinds.Select(k => (k.Key, k.Value)));
    }

    [Theory]
    [InlineData(ConvertFeature.Furniture, "look,sword")]
    [InlineData(ConvertFeature.PlainItems, "base,look,sofa,chair")]   // look: a template of a kept item
    public void Switches_follow_templates(ConvertFeature off, string kept)
    {
        using var t = new TempDir();
        var items = Path.Combine(t.Path, "items");
        Directory.CreateDirectory(items);
        File.WriteAllText(Path.Combine(items, "a.yml"),
            "base:\n  material: PAPER\n  Mechanics:\n    furniture:\n      barrier: true\nlook:\n  material: STICK\n" +
            "sofa:\n  template: [base, look]\nchair:\n  template: base\n  material: LEATHER_HELMET\nsword:\n  material: DIAMOND_SWORD\n");
        FeatureFilter.Apply(t.Path, new ConvertOptions { [off] = false }, new ConsoleLog());
        Assert.Equal(kept.Split(','), YamlIO.Load(Path.Combine(items, "a.yml")).Keys);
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
    public void Itemsadder_config_files_are_found_in_any_folder_of_a_pack()
    {
        using var t = new TempDir();
        var rels = new[] { "contents/a/configs/x.yml", "contents/b/config/heads/x.yml", "contents/c/items_packs/x.yml", "contents/d/x.yml", "data/items_packs/e/x.yml" };
        foreach (var rel in rels.Append("contents/a/configs/readme.txt").Append("storage/items_ids_cache.yml"))
        {
            var f = Path.Combine(t.Path, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(f)!);
            File.WriteAllText(f, "a: 1\n");
        }
        Assert.Equal(rels, NexoConverter.ItemsAdder.ItemsAdderConverter.ConfigFiles(t.Path).Select(f => FileUtil.Rel(t.Path, f)));
    }

    [Theory]
    [InlineData("itemsadder")]
    [InlineData("oraxen")]
    public void Items_off_keeps_glyphs(string fixture)
    {
        using var on = new TempDir();
        using var off = new TempDir();
        Convert.Run(TestPaths.Fixture(fixture), on.Path);
        Convert.Run(TestPaths.Fixture(fixture), off.Path, new ConvertOptions { ConvertItems = false });
        string Glyphs(TempDir t) => string.Join("\n", Directory.GetFiles(Path.Combine(t.Path, "Nexo", "glyphs"), "*", SearchOption.AllDirectories).Order().Select(File.ReadAllText));
        Assert.Equal(Glyphs(on), Glyphs(off));
        Assert.False(Directory.Exists(Path.Combine(off.Path, "Nexo", "items")));
        Assert.False(Directory.Exists(Path.Combine(off.Path, "Nexo", "recipes")));
    }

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

    [Fact]
    public void Plain_pack_as_itemsadder_goes_through_the_ia_layout()
    {
        using var t = new TempDir();
        Convert.Run(TestPaths.Fixture("resourcepack"), t.Path);
        var nexo = Path.Combine(t.Path, "Nexo");
        var items = File.ReadAllText(Path.Combine(nexo, "items", "itemsadder", "frostpack", "frostpack.yml"));
        // the number stays on the item only (Components): Nexo does not rewrite vanilla diamond_sword
        Assert.Matches(@"custom_model_data:\s+floats:\s+- 1001", items);
        Assert.DoesNotContain("  custom_model_data: 1001", items);
        Assert.True(File.Exists(Path.Combine(nexo, "pack", "external_packs", "ItemsAdder", "assets", "frost", "models", "item", "frost_sword.json")));
        // the CMD override is regenerated by Nexo for the item, so it is not copied
        Assert.False(File.Exists(Path.Combine(nexo, "pack", "external_packs", "ItemsAdder", "assets", "minecraft", "models", "item", "diamond_sword.json")));
        Assert.False(Directory.Exists(Path.Combine(nexo, "items", "resourcepack")));
    }

    [Fact]
    public void Plain_pack_as_nexo_writes_native_items_and_pack_assets()
    {
        using var t = new TempDir();
        Convert.Run(TestPaths.Fixture("resourcepack"), t.Path, new ConvertOptions { PlainPackMode = PlainPackMode.Nexo });
        var nexo = Path.Combine(t.Path, "Nexo");
        var items = File.ReadAllText(Path.Combine(nexo, "items", "frostpack.yml"));
        // the number stays on the item only (Components): Nexo does not rewrite vanilla diamond_sword
        Assert.Matches(@"custom_model_data:\s+floats:\s+- 1001", items);
        Assert.DoesNotContain("  custom_model_data: 1001", items);
        Assert.Contains("model: frost:item/frost_sword", items);
        Assert.True(File.Exists(Path.Combine(nexo, "pack", "assets", "frost", "textures", "item", "frost_sword.png")));
        Assert.False(File.Exists(Path.Combine(nexo, "pack", "assets", "minecraft", "models", "item", "diamond_sword.json")));
        Assert.False(Directory.Exists(Path.Combine(nexo, "items", "itemsadder")));
    }

    [Fact]
    public void Plain_pack_as_third_party_is_copied_unchanged_without_items()
    {
        using var t = new TempDir();
        Convert.Run(TestPaths.Fixture("resourcepack"), t.Path, new ConvertOptions { PlainPackMode = PlainPackMode.External });
        var nexo = Path.Combine(t.Path, "Nexo");
        var ext = Path.Combine(nexo, "pack", "external_packs", "frostpack");
        Assert.True(File.Exists(Path.Combine(ext, "pack.mcmeta")));
        Assert.True(File.Exists(Path.Combine(ext, "assets", "minecraft", "models", "item", "diamond_sword.json")));
        Assert.False(Directory.Exists(Path.Combine(nexo, "items")));
    }
}

public class PackJsonMergeTests
{
    [Fact]
    public void Font_providers_and_atlas_sources_are_appended_once()
    {
        using var t = new TempDir();
        var a = Path.Combine(t.Path, "a", "assets", "minecraft", "font", "default.json");
        var b = Path.Combine(t.Path, "b", "assets", "minecraft", "font", "default.json");
        Directory.CreateDirectory(Path.GetDirectoryName(a)!); Directory.CreateDirectory(Path.GetDirectoryName(b)!);
        File.WriteAllText(a, """{"providers":[{"type":"bitmap","file":"x:a.png","chars":[""]}]}""");
        File.WriteAllText(b, """{"providers":[{"type":"bitmap","file":"x:a.png","chars":[""]},{"type":"bitmap","file":"y:b.png","chars":[""]}]}""");
        Assert.True(PackJsonMerge.CanMerge("pack/external_packs/ItemsAdder/assets/minecraft/font/default.json"));
        Assert.Equal(1, PackJsonMerge.Merge(a, b));
        Assert.Contains("y:b.png", File.ReadAllText(a));
        Assert.Equal(0, PackJsonMerge.Merge(a, b));
        Assert.False(PackJsonMerge.CanMerge("pack/assets/x/models/item/a.json"));
    }
}

public class TextEffectsConfigTests
{
    [Fact]
    public void Default_config_is_valid_and_has_the_pack_effects()
    {
        var rules = NexoUtilities.ParseTextEffects(NexoUtilities.DefaultTextEffectsConfig);
        Assert.Equal(22, rules.Count);
        Assert.All(rules, r => Assert.Null(r.Error));
        Assert.Contains(rules, r => r.Hex == "#E6FFFE" && r.Calls == "rainbow();");
    }

    [Theory]
    [InlineData("TEXT_EFFECT(0xFF00AA) { rainbow(); spin(); }", "unknown effect spin()")]
    [InlineData("TEXT_EFFECT(0xFF00AA) { rainbow() }", "ends with ;")]
    [InlineData("TEXT_EFFECT(FF00AA) { rainbow(); }", "expected TEXT_EFFECT")]
    [InlineData("TEXT_EFFECT(0xFF00AA) { rainbow(); }\nTEXT_EFFECT(0xFF00AA) { wave(); }", "used twice")]
    [InlineData("TEXT_EFFECT(0xFF00AA) { rainbow(); }\nTEXT_EFFECT(0xFE02A8) { wave(); }", "too close")]
    public void Bad_lines_are_reported(string config, string error)
    {
        Assert.Contains(NexoUtilities.ParseTextEffects(config), r => r.Error?.Contains(error) == true);
    }

    [Fact]
    public void Custom_config_replaces_the_file_in_the_pack_zip()
    {
        using var t = new TempDir();
        var zip = Path.Combine(t.Path, "te.zip");
        using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        using (var w = new StreamWriter(z.CreateEntry(NexoUtilities.TextEffectsConfigEntry).Open())) w.Write("void textEffectsConfig() {}");
        NexoUtilities.WriteTextEffectsConfig(zip, "TEXT_EFFECT(0xFF00AA) { rainbow(); wave(); }\n// note\n");
        using var r = System.IO.Compression.ZipFile.OpenRead(zip);
        Assert.Single(r.Entries);
        var text = new StreamReader(r.Entries[0].Open()).ReadToEnd();
        Assert.Equal("void textEffectsConfig() {\n    TEXT_EFFECT(0xFF00AA) { rainbow(); wave(); }\n}\n", text);
    }
}

public class UnsafePathTests
{
    [Theory]
    [InlineData("../../escaped")]
    [InlineData("C:/escaped")]
    public void Itemsadder_namespace_cannot_leave_the_output_folder(string ns)
    {
        using var t = new TempDir();
        var cfg = Path.Combine(t.Path, "in", "ItemsAdder", "contents", "bad", "configs", "items.yml");
        Directory.CreateDirectory(Path.GetDirectoryName(cfg)!);
        File.WriteAllText(cfg, $"info:\n  namespace: \"{ns}\"\nitems:\n  ruby:\n    resource:\n      material: PAPER\n");
        var log = new ListLog();
        Convert.Run(Path.Combine(t.Path, "in"), Path.Combine(t.Path, "out"), log: log);
        Assert.Contains(log.Lines, l => l.Message.Contains("Invalid namespace"));
        Assert.DoesNotContain(Directory.GetFiles(t.Path, "items.yml", SearchOption.AllDirectories), f => !f.StartsWith(Path.Combine(t.Path, "in")));
    }

    [Fact]
    public void Zip_entry_into_a_sibling_folder_is_refused()
    {
        using var t = new TempDir();
        var zip = Path.Combine(t.Path, "a.zip");
        using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            z.CreateEntry("../input2/x.yml");
        Assert.Throws<IOException>(() => FileUtil.Unzip(zip, Path.Combine(t.Path, "input")));
        Assert.False(Directory.Exists(Path.Combine(t.Path, "input2")));
    }
    [Fact]
    public void An_old_packsquash_toml_is_repaired_once_and_keeps_the_users_values()
    {
        var old = "pack_directory = 'x'\nzip_compression_iterations = 9\n['**/*.png']\nmaximum_width_and_height = 2048\n['**/*.{fsh,vsh}']\nshader_source_transformation_strategy = 'keep_as_is'\n";
        var s = NexoUtilities.RepairPackSquashToml(old).Replace("\r\n", "\n");
        Assert.Contains("zip_compression_iterations = 9\n", s);
        Assert.Contains("maximum_width_and_height = 8192\n", s);
        Assert.Contains("['**/*.{fsh,vsh,glsl}']\n", s);
        Assert.EndsWith("['*/assets/**']\nforce_include = true\n", s);
        Assert.Equal(s, NexoUtilities.RepairPackSquashToml(s));
        Assert.Equal(NexoUtilities.DefaultPackSquashToml, NexoUtilities.RepairPackSquashToml(NexoUtilities.DefaultPackSquashToml));
        Assert.Contains("maximum_width_and_height = 4096", NexoUtilities.RepairPackSquashToml("maximum_width_and_height = 4096"));
    }
    [Fact]
    public async Task Text_effects_switch_off_the_gif_shaders_that_would_replace_theirs()
    {
        var dir = Directory.CreateTempSubdirectory("nxte").FullName;
        try
        {
            var t = new LocalNexoTarget(Path.Combine(dir, "Nexo"));
            await NexoUtilities.FreeTextShadersAsync(t, dir, new ListLog(), default);
            Assert.Null(await t.ReadTextAsync("settings.yml", default));   // never made up from the defaults
            await t.WriteTextAsync("settings.yml", "Glyphs:\n  generate_gif_shaders: true # x\n  shift_font: a\n", default);
            await NexoUtilities.FreeTextShadersAsync(t, dir, new ListLog(), default);
            var s = (await t.ReadTextAsync("settings.yml", default))!;
            Assert.Equal("false", YamlPatch.Get(s, "Glyphs", "generate_gif_shaders"));
            Assert.Contains("shift_font: a", s);
            Assert.Single(Directory.GetFiles(Path.Combine(dir, "backup")));
        }
        finally { Directory.Delete(dir, true); }
    }
}
