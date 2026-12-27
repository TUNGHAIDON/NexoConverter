using System.Text.Json.Nodes;
using NexoConverter.Core;
using Xunit;

namespace NexoConverter.Tests;

/// <summary>Each fixup on a tiny hand-made Nexo folder.</summary>
public class FixupTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private string Root => _tmp.Path;
    public void Dispose() => _tmp.Dispose();

    private void Write(string rel, string text)
    {
        var p = Path.Combine(Root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
    }
    private void Png(string rel) => Write(rel, "png");
    private string Read(string rel) => File.ReadAllText(Path.Combine(Root, rel));
    private JsonObject Json(string rel) => (JsonObject)JsonNode.Parse(Read(rel))!;

    private FixupContext Ctx(ConvertOptions? o = null, string? output = null) => new()
    {
        Root = Root, PackDir = Path.Combine(Root, "pack"), OutputNexo = output, Options = o ?? new ConvertOptions(), Log = new ListLog(),
    };

    private static FixupContext Apply(IFixup f, FixupContext ctx) { f.Apply(ctx); return ctx; }

    // ---------------------------------------------------------------------------------------------- catalog

    [Fact]
    public void Catalog_ids_are_unique_and_namespaced()
    {
        var ids = Fixups.Catalog().Select(c => c.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.All(ids, id => Assert.Matches(@"^(item|pack|model|font|sounds|atlas|texture)\.[a-z-]+$", id));
        Assert.Contains("model.empty-elements", ids);
        Assert.DoesNotContain("pack.json", ids); // container only, its fixes are listed instead
    }

    [Fact]
    public void Literal_options_run_no_fixup()
    {
        Write("items/a.yml", "x:\n  material: PAPER\n");
        Write("items/b.yml", "x:\n  material: PAPER\n");
        var ctx = Ctx(Convert.Literal());
        Fixups.Run(FixupGroup.Items, ctx);
        Fixups.Run(FixupGroup.Pack, ctx);
        Assert.Empty(ctx.Records);
    }

    [Fact]
    public void Disabled_fixup_is_skipped()
    {
        Write("items/a.yml", "x:\n  material: PAPER\n");
        Write("items/b.yml", "x:\n  material: PAPER\n");
        var o = new ConvertOptions();
        o.DisabledFixups.Add("item.duplicate-ids");
        var ctx = Ctx(o);
        Fixups.Run(FixupGroup.Items, ctx);
        Assert.Empty(ctx.Records);
        Assert.StartsWith("x:", Read("items/b.yml"));
    }

    // ------------------------------------------------------------------------------------------------ items

    [Fact]
    public void Duplicate_ids_rename_the_later_itemsadder_item_and_map_it()
    {
        Write("items/itemsadder/alpha/items.yml", "sword:\n  material: IRON_SWORD\n");
        Write("items/itemsadder/beta/items.yml", "sword:\n  material: GOLDEN_SWORD\n");
        var ctx = Apply(new DuplicateItemIdsFixup(), Ctx());
        Assert.StartsWith("beta_sword:", Read("items/itemsadder/beta/items.yml"));
        Assert.StartsWith("sword:", Read("items/itemsadder/alpha/items.yml"));
        Assert.Contains("beta:sword: beta_sword", Read("converter.yml"));
        Assert.Contains(ctx.Records, r => r.FixId == "item.duplicate-ids" && r.Path == "items/itemsadder/beta/items.yml");
        Assert.Contains(ctx.Records, r => r.Path == "converter.yml");
    }

    [Fact]
    public void Converted_items_with_a_Nexo_default_id_are_renamed()
    {
        Write("items/itemsadder/xmas/xmas.yml", "sofa:\n  material: COAL\n");
        Write("items/nexo_defaults/nexo_furniture.yml", "sofa:\n  material: PAPER\n");   // a Nexo folder passed through
        Apply(new DuplicateItemIdsFixup(), Ctx());
        Assert.StartsWith("xmas_sofa:", Read("items/itemsadder/xmas/xmas.yml"));
        Assert.StartsWith("sofa:", Read("items/nexo_defaults/nexo_furniture.yml"));
        Assert.Contains("xmas:sofa: xmas_sofa", Read("converter.yml"));
    }

    [Fact]
    public void Duplicate_ids_also_count_files_already_in_the_output()
    {
        using var output = new TempDir();
        Directory.CreateDirectory(Path.Combine(output.Path, "items"));
        File.WriteAllText(Path.Combine(output.Path, "items", "old.yml"), "gem:\n  material: EMERALD\n");
        Write("items/new.yml", "gem:\n  material: DIAMOND\n");
        Apply(new DuplicateItemIdsFixup(), Ctx(output: output.Path));
        Assert.StartsWith("gem_2:", Read("items/new.yml"));
    }

    [Fact]
    public void Armor_equippable_is_added_for_custom_armor()
    {
        Write("items/armor.yml", "ruby_helmet:\n  material: CHAINMAIL_HELMET\n  Pack:\n    CustomArmor:\n      layer1: a\n      layer2: b\n");
        var ctx = Apply(new ArmorEquippableFixup(), Ctx());
        var y = YamlIO.Load(Path.Combine(Root, "items/armor.yml"));
        Assert.Equal("HEAD", Nodes.GetString(y, null, "ruby_helmet", "Components", "equippable", "slot"));
        Assert.Equal("nexo:ruby", Nodes.GetString(y, null, "ruby_helmet", "Components", "equippable", "asset_id"));
        Assert.Single(ctx.Records);
    }

    [Fact]
    public void Custom_model_data_moves_to_the_components()
    {
        Write("items/a.yml",
            "s:\n  material: SHIELD\n  Pack:\n    model: x:s\n    custom_model_data: 5\n    blocking_model: x:sb\n" +
            "w:\n  material: IRON_SWORD\n  Pack:\n    custom_model_data: 6\n");
        var ctx = Ctx();
        Fixups.Run(FixupGroup.Items, ctx);
        var y = YamlIO.Load(Path.Combine(Root, "items/a.yml"));
        Assert.False(Nodes.Has(y, "s", "Pack", "custom_model_data"));
        Assert.False(Nodes.Has(y, "w", "Pack", "custom_model_data"));
        Assert.Equal("x:sb", Nodes.GetString(y, null, "s", "Pack", "blocking_model"));
        Assert.Equal("6", Nodes.Str(Nodes.List(y, "w", "Components", "custom_model_data", "floats")![0]));
        Assert.False(Directory.Exists(Path.Combine(Root, "pack/assets/minecraft/items")));
    }

    [Fact]
    public void Vanilla_item_definitions_are_written_next_to_third_party_overrides()
    {
        void Override(string m) => Write($"pack/external_packs/X/assets/minecraft/models/item/{m}.json", "{\"parent\":\"item/generated\",\"overrides\":[{\"predicate\":{\"custom_model_data\":1},\"model\":\"item/stick\"}]}");
        // nothing left once the broken override is gone
        Write("pack/external_packs/X/assets/minecraft/models/item/shield.json", "{\"overrides\":[{\"predicate\":{\"blocking\":1},\"model\":\"item/shield_blocking\"},{\"predicate\":{\"custom_model_data\":1},\"model\":\"x/none\"}]}");
        foreach (var m in new[] { "sugar", "potion", "bone", "sea_lantern", "oak_fence", "player_head" }) Override(m);
        Write("pack/external_packs/Y/assets/minecraft/items/bone.json", "{}");      // already shipped
        var ctx = Apply(new VanillaItemDefinitionsFixup(), Ctx());
        const string dir = "pack/external_packs/X/assets/minecraft/items/";
        Assert.Equal("minecraft:item/sugar", Json(dir + "sugar.json")["model"]!["model"]!.GetValue<string>());
        Assert.Equal("minecraft:potion", Json(dir + "potion.json")["model"]!["tints"]![0]!["type"]!.GetValue<string>());
        Assert.Equal("minecraft:block/sea_lantern", Json(dir + "sea_lantern.json")["model"]!["model"]!.GetValue<string>());
        Assert.Equal("minecraft:block/oak_fence_inventory", Json(dir + "oak_fence.json")["model"]!["model"]!.GetValue<string>());
        Assert.False(File.Exists(Path.Combine(Root, dir + "bone.json")));
        Assert.False(File.Exists(Path.Combine(Root, dir + "player_head.json")));
        Assert.False(File.Exists(Path.Combine(Root, dir + "shield.json")));
        Assert.False(Directory.Exists(Path.Combine(Root, "pack/assets/minecraft")));
        Assert.Equal(4, ctx.Records.Count);
    }

    [Fact]
    public void Vanilla_item_definitions_are_copied_from_the_server_version_client_jar()
    {
        const string bow = "{\"model\":{\"type\":\"minecraft:condition\",\"property\":\"minecraft:using_item\"}}";
        var jar = Path.Combine(Root, "1.21.11-client.jar");
        using (var z = System.IO.Compression.ZipFile.Open(jar, System.IO.Compression.ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("assets/minecraft/items/bow.json").Open())) w.Write(bow);
            using (var w = new StreamWriter(z.CreateEntry("version.json").Open())) w.Write("{\"id\":\"1.21.11\"}");
        }
        Assert.Equal("1.21.11", MinecraftClientJar.Version(jar));
        Write("pack/external_packs/X/assets/minecraft/models/item/bow.json", "{\"overrides\":[{\"predicate\":{\"custom_model_data\":1},\"model\":\"item/stick\"}]}");
        Apply(new VanillaItemDefinitionsFixup(), Ctx(new ConvertOptions { VanillaJar = jar }));
        Assert.Equal(bow, Read("pack/external_packs/X/assets/minecraft/items/bow.json"));
    }

    [Fact]
    public void Armor_equippable_is_not_added_on_a_trims_server()
    {
        Write("settings.yml", "CustomArmor:\n  type: TRIMS\n");
        Write("items/armor.yml", "ruby_helmet:\n  material: CHAINMAIL_HELMET\n  Pack:\n    CustomArmor:\n      layer1: a\n");
        var ctx = Apply(new ArmorEquippableFixup(), Ctx());
        Assert.Empty(ctx.Records);
        Assert.DoesNotContain("equippable", Read("items/armor.yml"));
    }

    // ------------------------------------------------------------------------------------------------- pack

    [Fact]
    public void Overlay_with_invalid_name_is_renamed_on_disk_and_in_mcmeta()
    {
        Write("pack/external_packs/Anim/pack.mcmeta", """{"pack":{"pack_format":34},"overlays":{"entries":[{"formats":[34,40],"directory":"_1.21_Lang"}]}}""");
        Write("pack/external_packs/Anim/_1.21_Lang/assets/minecraft/lang/en_us.json", "{}");
        var ctx = Apply(new OverlayNamesFixup(), Ctx());
        Assert.True(Directory.Exists(Path.Combine(Root, "pack/external_packs/Anim/_1_21_lang")));
        Assert.Contains("\"directory\": \"_1_21_lang\"", Read("pack/external_packs/Anim/pack.mcmeta"));
        Assert.Equal("pack/external_packs/Anim/pack.mcmeta", Assert.Single(ctx.Records).Path);
    }

    [Fact]
    public void Overlay_entry_outside_the_pack_never_moves_a_folder()
    {
        Write("victim/keep.txt", "x");
        Write("pack/external_packs/Anim/pack.mcmeta", """{"pack":{"pack_format":34},"overlays":{"entries":[{"formats":[34,40],"directory":"../../../victim"}]}}""");
        Apply(new OverlayNamesFixup(), Ctx());
        Assert.True(File.Exists(Path.Combine(Root, "victim/keep.txt")));
    }

    private FixupContext RunJson(params string[] onlyIds)
    {
        var o = new ConvertOptions();
        foreach (var f in PackJsonFixes.All.Where(f => onlyIds.Length > 0 && !onlyIds.Contains(f.Id))) o.DisabledFixups.Add(f.Id);
        return Apply(new PackJsonFixup(), Ctx(o));
    }

    [Fact]
    public void Glyphs_on_vanilla_textures_get_their_own_font()
    {
        Write("glyphs/itemsadder/emo/emojis.yml",
            "apple:\n  texture: minecraft:item/apple\n  char: a\n" +
            "own:\n  texture: minecraft:item/own\n  char: b\n" +
            "pack:\n  texture: emo:gui/x\n  char: c\n" +
            "set:\n  texture: minecraft:item/bread\n  font: emo:custom\n  char: d\n");
        Png("pack/assets/minecraft/textures/item/own.png");
        var ctx = Apply(new VanillaGlyphFontFixup(), Ctx());
        var y = YamlIO.Load(Path.Combine(Root, "glyphs/itemsadder/emo/emojis.yml"));
        Assert.Equal("nexo:vanilla_glyphs/item/apple", Nodes.GetString(y, null, "apple", "font"));
        Assert.Null(Nodes.GetString(y, null, "own", "font"));       // shipped in the pack
        Assert.Null(Nodes.GetString(y, null, "pack", "font"));      // not vanilla
        Assert.Equal("emo:custom", Nodes.GetString(y, null, "set", "font"));
        Assert.Single(ctx.Records);
    }

    [Theory]
    [InlineData(false, "apple,map,gui")]   // no jar: only the textures known to be gone
    [InlineData(true, "apple,gui")]   // gui/... may come from another pack on the server
    public void Glyphs_on_textures_minecraft_no_longer_has_are_left_out(bool withJar, string kept)
    {
        Write("glyphs/a.yml",
            "apple:\n  texture: minecraft:item/apple\n  char: a\n" +
            "egg:\n  texture: minecraft:item/spawn_egg\n  char: b\n" +
            "map:\n  texture: item/some_map.png\n  char: c\n" +
            "gui:\n  texture: minecraft:gui/other_pack\n  char: e\n");
        Write("glyphs/eggs.yml", "egg2:\n  texture: minecraft:item/spawn_egg_overlay\n  char: d\n");
        var o = new ConvertOptions();
        if (withJar)
        {
            o.VanillaJar = Path.Combine(Root, "client.jar");
            using var z = System.IO.Compression.ZipFile.Open(o.VanillaJar, System.IO.Compression.ZipArchiveMode.Create);
            z.CreateEntry("assets/minecraft/textures/item/apple.png");
        }
        var ctx = Apply(new VanillaGlyphFontFixup(), Ctx(o));
        Assert.Equal(kept.Split(','), YamlIO.Load(Path.Combine(Root, "glyphs/a.yml")).Keys);
        Assert.False(File.Exists(Path.Combine(Root, "glyphs/eggs.yml")));
        Assert.Equal(5, ctx.Records.Count);
    }

    [Fact]
    public void Glyph_using_a_char_of_nexo_glyphs_gets_a_free_one()
    {
        Write("glyphs/nexo_defaults/interface.yml", "menu_items:\n  texture: required/ui/menu_items\n  char: \"\\uE001\"\n");
        Write("glyphs/itemsadder/emo/a.yml",
            "x:\n  texture: emo:x\n  char: \"\\uA410\"\n" +   // Nexo's auto char for menu_items
            "y:\n  texture: emo:y\n  char: \"\\uE001\"\n" +   // menu_items in this folder
            "z:\n  texture: emo:z\n  char: \"\\uE000\"\n");   // fine, and taken
        var ctx = Apply(new NexoGlyphCharsFixup(), Ctx());
        var y = YamlIO.Load(Path.Combine(Root, "glyphs/itemsadder/emo/a.yml"));
        var x = Nodes.GetString(y, null, "x", "char")!; var yc = Nodes.GetString(y, null, "y", "char")!;
        Assert.All(new[] { x, yc }, c => Assert.InRange(c[0], '\uE000', '\uF8FF'));
        Assert.DoesNotContain(x, new[] { "\uE000", "\uE001", yc });
        Assert.DoesNotContain(yc, new[] { "\uE000", "\uE001" });
        Assert.Equal("\uE000", Nodes.GetString(y, null, "z", "char"));
        Assert.Equal(2, ctx.Records.Count);
        Assert.Equal("\uE001", Nodes.GetString(YamlIO.Load(Path.Combine(Root, "glyphs/nexo_defaults/interface.yml")), null, "menu_items", "char"));

        // converting again gives the same char, also when the earlier result is still in the output folder
        Write("glyphs/earlier/a.yml", $"x:\n  texture: emo:x\n  char: \"{x}\"\n");
        Write("glyphs/itemsadder/emo/a.yml", "x:\n  texture: emo:x\n  char: \"\\uA410\"\n");
        Apply(new NexoGlyphCharsFixup(), Ctx());
        Assert.Equal(x, Nodes.GetString(YamlIO.Load(Path.Combine(Root, "glyphs/itemsadder/emo/a.yml")), null, "x", "char"));
    }

    [Fact]
    public void Missing_parent_is_removed_when_the_model_has_elements()
    {
        Write("pack/assets/x/models/a.json", "{\"parent\":\"pixelmonpack\",\"elements\":[{\"from\":[0,0,0],\"to\":[1,1,1],\"faces\":{}}]}");
        Write("pack/assets/x/models/b.json", "{\"parent\":\"item/handheld\",\"elements\":[]}");
        Fixups.Run(FixupGroup.Pack, Ctx());
        Assert.Null(Json("pack/assets/x/models/a.json")["parent"]);
        Assert.Equal("item/handheld", Json("pack/assets/x/models/b.json")["parent"]!.GetValue<string>());
    }

    [Fact]
    public void Override_refs_get_their_namespace_or_are_removed()
    {
        Write("pack/assets/shaman/models/shaman_model/icon.json", "{}");
        Write("pack/assets/shaman/models/item/coal.json",
            "{\"parent\":\"item/generated\",\"overrides\":[{\"predicate\":{\"custom_model_data\":1},\"model\":\"shaman_model/icon\"}]}");
        Write("pack/assets/minecraft/models/item/potion.json",
            "{\"parent\":\"item/generated\",\"overrides\":[" +
            "{\"predicate\":{\"custom_model_data\":1},\"model\":\"shaman_model/icon\"}," +
            "{\"predicate\":{\"custom_model_data\":2},\"model\":\"cosmetics:body/none\"}," +
            "{\"predicate\":{\"blocking\":1,\"custom_model_data\":2},\"model\":\"cosmetics:body/none\"}," +
            "{\"predicate\":{\"custom_model_data\":3},\"model\":\"item/potion\"}]}");
        const string blocking = "{\"predicate\":{\"blocking\":1},\"model\":\"item/shield_blocking\"}";
        Write("pack/assets/minecraft/models/item/shield.json", "{\"overrides\":[" + blocking + ",{\"predicate\":{\"custom_model_data\":1},\"model\":\"x/none\"}]}");
        Write("pack/external_packs/Y/assets/minecraft/models/item/shield.json", "{\"overrides\":[" + blocking + "]}");
        var ctx = Ctx();
        Fixups.Run(FixupGroup.Pack, ctx);
        Assert.Null(Json("pack/assets/minecraft/models/item/shield.json")["overrides"]);                    // nothing of the pack's own left
        Assert.NotNull(Json("pack/external_packs/Y/assets/minecraft/models/item/shield.json")["overrides"]); // not ours to change
        Assert.Null(Json("pack/assets/shaman/models/item/coal.json")["overrides"]);
        var ov = Json("pack/assets/minecraft/models/item/potion.json")["overrides"]!.AsArray();
        Assert.Equal(2, ov.Count);
        Assert.Equal("shaman:shaman_model/icon", ov[0]!["model"]!.GetValue<string>());
        Assert.Equal("item/potion", ov[1]!["model"]!.GetValue<string>());
    }

    [Fact]
    public void Sound_name_with_the_namespace_twice_keeps_one()
    {
        Write("pack/assets/s/sounds.json", """{"a":{"sounds":["x:x:boom",{"name":"x:ok/y"}]}}""");
        var ctx = RunJson("sounds.double-namespace");
        var sounds = Json("pack/assets/s/sounds.json")["a"]!["sounds"]!;
        Assert.Equal("x:boom", sounds[0]!.GetValue<string>());
        Assert.Equal("x:ok/y", sounds[1]!["name"]!.GetValue<string>());
        Assert.Single(ctx.Records);
    }

    [Fact]
    public void Atlas_source_without_texture_is_removed()
    {
        Png("pack/assets/ok/textures/a.png");
        Write("pack/assets/minecraft/atlases/blocks.json",
            """{"sources":[{"type":"single","resource":"gone:b"},{"type":"single","resource":"ok:a"},{"type":"single","resource":"minecraft:c"}]}""");
        RunJson("atlas.missing-sources");
        var s = Json("pack/assets/minecraft/atlases/blocks.json")["sources"]!.AsArray();
        Assert.Equal(new[] { "ok:a", "minecraft:c" }, s.Select(x => x!["resource"]!.GetValue<string>()));
    }

    [Fact]
    public void Bare_texture_name_uses_the_same_file_of_the_model()
    {
        Png("pack/assets/minecraft/textures/tree/path.png");
        Write("pack/assets/ns/models/a.json", """{"textures":{"0":"tree/path","particle":"path"}}""");
        RunJson("model.missing-textures");
        Assert.Equal("tree/path", Json("pack/assets/ns/models/a.json")["textures"]!["particle"]!.GetValue<string>());
    }

    [Fact]
    public void Invalid_parent_is_removed_when_the_model_has_elements()
    {
        Write("pack/assets/ns/models/a.json", """{"parent":"Pixelmonpack","elements":[{"from":[0,0,0],"to":[1,1,1],"faces":{}}]}""");
        var ctx = RunJson("model.invalid-parent");
        Assert.False(Json("pack/assets/ns/models/a.json").ContainsKey("parent"));
        Assert.Equal("model.invalid-parent", Assert.Single(ctx.Records).FixId);
    }

    [Fact]
    public void Upper_case_parent_is_lower_cased()
    {
        Write("pack/assets/ns/models/a.json", """{"parent":"Item/Handheld","textures":{"layer0":"minecraft:item/stick"}}""");
        RunJson("model.invalid-parent");
        Assert.Equal("item/handheld", Json("pack/assets/ns/models/a.json")["parent"]!.GetValue<string>());
    }

    [Fact]
    public void Empty_elements_are_removed()
    {
        Write("pack/assets/ns/models/bone.json", """{"textures":{"0":"minecraft:block/stone"},"elements":[{}]}""");
        Write("pack/assets/ns/models/ok.json", """{"elements":[{"from":[0,0,0],"to":[1,1,1],"faces":{"up":{"texture":"#0"}}},{}]}""");
        var ctx = RunJson("model.empty-elements");
        Assert.False(Json("pack/assets/ns/models/bone.json").ContainsKey("elements"));
        Assert.Single(Json("pack/assets/ns/models/ok.json")["elements"]!.AsArray());
        Assert.Equal(2, ctx.Records.Count);
    }

    [Fact]
    public void Model_texture_without_namespace_is_pointed_to_the_owner_namespace()
    {
        Png("pack/assets/blood/textures/purplestar/dagger.png");
        Write("pack/assets/blood/models/dagger.json", """{"textures":{"layer0":"purplestar/dagger"}}""");
        var ctx = RunJson("model.missing-textures");
        Assert.Equal("blood:purplestar/dagger", Json("pack/assets/blood/models/dagger.json")["textures"]!["layer0"]!.GetValue<string>());
        Assert.Equal("pack/assets/blood/models/dagger.json", Assert.Single(ctx.Records).Path);
    }

    [Fact]
    public void Existing_texture_is_left_alone()
    {
        Png("pack/assets/ns/textures/item/a.png");
        const string json = """{"textures":{"layer0":"ns:item/a"}}""";
        Write("pack/assets/ns/models/a.json", json);
        var ctx = RunJson();
        Assert.Empty(ctx.Records);
        Assert.Equal(json, Read("pack/assets/ns/models/a.json"));
    }

    [Fact]
    public void Font_file_without_namespace_is_pointed_to_the_owner_namespace()
    {
        Png("pack/assets/glyphs/textures/icons/heart.png");
        Write("pack/assets/glyphs/font/default.json", """{"providers":[{"type":"bitmap","file":"icons/heart.png","ascent":8,"height":8,"chars":["a"]}]}""");
        var ctx = RunJson("font.missing-textures");
        Assert.Equal("glyphs:icons/heart.png", Json("pack/assets/glyphs/font/default.json")["providers"]![0]!["file"]!.GetValue<string>());
        Assert.Equal("font.missing-textures", Assert.Single(ctx.Records).FixId);
    }

    [Fact]
    public void Unused_model_with_missing_texture_is_deleted_but_used_one_is_kept()
    {
        Write("pack/assets/ns/models/preview.json", """{"textures":{"0":"ns:item/nowhere"}}""");
        Write("pack/assets/ns/models/used.json", """{"textures":{"0":"ns:item/nowhere"}}""");
        Write("items/a.yml", "thing:\n  material: PAPER\n  Pack:\n    model: ns:used\n");
        var ctx = Apply(new UnusedBrokenModelsFixup(), Ctx());
        Assert.False(File.Exists(Path.Combine(Root, "pack/assets/ns/models/preview.json")));
        Assert.True(File.Exists(Path.Combine(Root, "pack/assets/ns/models/used.json")));
        Assert.Equal("pack/assets/ns/models/preview.json", Assert.Single(ctx.Records).Path);
    }

    [Fact]
    public void Sanitize_facade_used_by_the_pack_checker_still_repairs_a_pack_folder()
    {
        Write("pack/assets/ns/models/bone.json", """{"elements":[{}]}""");
        Assert.Equal(1, PackSanitizer.Sanitize(Path.Combine(Root, "pack"), new ListLog()));
        Assert.False(Json("pack/assets/ns/models/bone.json").ContainsKey("elements"));
    }
}

public class FixReportTests
{
    [Fact]
    public void Run_result_and_manifest_carry_the_fixes()
    {
        using var tmp = new TempDir();
        var r = Convert.Run(TestPaths.Fixture("itemsadder"), tmp.Path);
        Assert.Contains(r.Fixes, f => f.FixId == "item.armor-equippable" && f.Path == "items/itemsadder/testpack/items.yml");
        Assert.Contains(r.Fixes, f => f.FixId == "model.empty-elements");
        Assert.Contains(r.Fixes, f => f.FixId == "model.unused-broken");
        var m = OutputManifest.Load(r.OutputNexo)!;
        Assert.Contains("item.armor-equippable", m.Files["items/itemsadder/testpack/items.yml"].Fixes);
        Assert.Equal(new[] { "model.empty-elements", "model.missing-textures" },
            m.Files["pack/external_packs/ItemsAdder/assets/testpack/models/item/ruby_sword.json"].Fixes.OrderBy(x => x));
    }

    [Fact]
    public void Literal_run_has_no_fixes()
    {
        using var tmp = new TempDir();
        var r = Convert.Run(TestPaths.Fixture("itemsadder"), tmp.Path, Convert.Literal());
        Assert.Empty(r.Fixes);
    }
}

public class IaGenerateTests
{
    [Fact]
    public void Generate_true_with_model_path_uses_the_texture()
    {
        using var input = new TempDir();
        using var output = new TempDir();
        var c = Path.Combine(input.Path, "ItemsAdder", "contents", "dq");
        Directory.CreateDirectory(Path.Combine(c, "configs"));
        File.WriteAllText(Path.Combine(c, "configs", "dq.yml"),
            "info:\n  namespace: dq\nitems:\n  badge:\n    resource:\n      material: SUGAR\n      generate: true\n      model_path: legend_badge\n      textures:\n      - legend_badge.png\n");
        var tex = Path.Combine(c, "resourcepack", "assets", "dq", "textures");
        Directory.CreateDirectory(tex);
        File.WriteAllBytes(Path.Combine(tex, "legend_badge.png"), new byte[] { 0x89, 0x50, 0x4E, 0x47 });

        Convert.Run(Path.Combine(input.Path, "ItemsAdder"), output.Path);
        var yml = File.ReadAllText(Directory.GetFiles(Path.Combine(output.Path, "Nexo", "items"), "dq.yml", SearchOption.AllDirectories).Single());
        Assert.Contains("texture: dq:legend_badge", yml);
        Assert.DoesNotContain("model: dq:legend_badge", yml);
    }

    [Fact]
    public void Bow_states_follow_the_texture_not_the_item_id()
    {
        using var input = new TempDir();
        using var output = new TempDir();
        var c = Path.Combine(input.Path, "ItemsAdder", "contents", "dq");
        Directory.CreateDirectory(Path.Combine(c, "configs"));
        File.WriteAllText(Path.Combine(c, "configs", "dq.yml"),
            "info:\n  namespace: dq\nitems:\n  bow1:\n    resource:\n      material: BOW\n      generate: true\n      textures:\n      - bow/cat\n");
        Convert.Run(Path.Combine(input.Path, "ItemsAdder"), output.Path);
        var yml = File.ReadAllText(Directory.GetFiles(Path.Combine(output.Path, "Nexo", "items"), "dq.yml", SearchOption.AllDirectories).Single());
        Assert.Contains("- dq:bow/cat_0", yml);
        Assert.DoesNotContain("dq:bow1_0", yml);
    }
}

public class PowerOfTwoTextureTests : IDisposable
{
    private readonly TempDir _tmp = new();
    public void Dispose() => _tmp.Dispose();

    private string P(string rel) { var p = Path.Combine(_tmp.Path, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); return p; }

    private static Png.Image Checker(int w, int h)
    {
        var px = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++) { px[i * 4] = (byte)(i * 7); px[i * 4 + 1] = (byte)(i % w); px[i * 4 + 2] = 200; px[i * 4 + 3] = (byte)(i % 3 == 0 ? 0 : 255); }
        return new Png.Image(w, h, px);
    }

    [Fact]
    public void Png_round_trips()
    {
        var img = Checker(20, 12);
        var back = Png.Decode(Png.Encode(img))!;
        Assert.Equal((20, 12), (back.Width, back.Height));
        Assert.Equal(img.Rgba, back.Rgba);
    }

    [Theory]
    [InlineData(20, 128)]
    [InlineData(48, 256)]
    [InlineData(100, 256)]
    [InlineData(300, 512)]
    public void Target_is_a_power_of_two_at_least_four_times_larger(int side, int target) =>
        Assert.Equal(target, PowerOfTwoTexturesFixup.Target(side));

    [Fact]
    public void Only_flat_textures_are_resized_and_only_with_the_option()
    {
        var bytes = Png.Encode(Checker(20, 20));
        foreach (var t in new[] { "flat", "cfg", "uv", "anim", "item/x", "glyph", "gui" })
            File.WriteAllBytes(P($"pack/assets/ns/textures/{t}.png"), bytes);
        File.WriteAllText(P("pack/assets/ns/textures/anim.png.mcmeta"), "{}");
        File.WriteAllText(P("pack/assets/ns/models/m.json"), """{"textures":{"0":"ns:uv"},"elements":[]}""");
        File.WriteAllText(P("pack/assets/ns/models/f.json"),
            """{"parent":"minecraft:item/generated","textures":{"layer0":"ns:flat","layer1":"ns:anim","layer2":"ns:item/x","layer3":"ns:glyph"}}""");
        File.WriteAllText(P("items/a.yml"), "a:\n  Pack:\n    texture: ns:cfg\n");
        File.WriteAllText(P("glyphs/g.yml"), "g:\n  texture: ns:glyph.png\n");
        File.WriteAllText(P("pack/assets/ns/font/default.json"), """{"providers":[{"type":"bitmap","file":"ns:glyph.png","chars":["a"]}]}""");
        FixupContext Ctx(bool on) => new() { Root = _tmp.Path, PackDir = Path.Combine(_tmp.Path, "pack"), Options = new ConvertOptions { PowerOfTwoTextures = on }, Log = new ListLog() };

        new PowerOfTwoTexturesFixup().Apply(Ctx(false));
        Assert.Equal((20, 20), Png.Size(P("pack/assets/ns/textures/flat.png")));

        var ctx = Ctx(true);
        new PowerOfTwoTexturesFixup().Apply(ctx);
        Assert.Equal((128, 128), Png.Size(P("pack/assets/ns/textures/flat.png")));
        Assert.Equal((128, 128), Png.Size(P("pack/assets/ns/textures/cfg.png")));
        // 3D model, animated, items atlas, glyph (also used flat), unreferenced GUI image
        foreach (var t in new[] { "uv", "anim", "item/x", "glyph", "gui" })
            Assert.Equal((20, 20), Png.Size(P($"pack/assets/ns/textures/{t}.png")));
        Assert.Equal(2, ctx.Records.Count);
        // nearest-neighbour: the top-left source pixel fills the top-left 6x6 block
        var img = Png.Decode(File.ReadAllBytes(P("pack/assets/ns/textures/flat.png")))!;
        Assert.Equal(img.Rgba.AsSpan(0, 4).ToArray(), img.Rgba.AsSpan((5 * 128 + 5) * 4, 4).ToArray());
    }
}
