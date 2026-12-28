using System.IO.Compression;
using NexoConverter.Core;
using Xunit;

namespace NexoConverter.Tests;

public class PipelineTests
{
    [Fact]
    public void Default_pipeline_has_the_planned_order()
    {
        var ids = ConversionPipeline.Default().Steps.Select(s => s.Id);
        Assert.Equal(new[] { "prepare", "convert", "filter", "fixups", "sanitize", "sounds", "merge", "manifest", "mmoitems", "zip" }, ids);
    }

    [Fact]
    public void Custom_step_list_runs_in_order()
    {
        var seen = new List<string>();
        var p = new ConversionPipeline(new IPipelineStep[] { new PrepareStep(), new Probe("a", seen), new Probe("b", seen) });
        using var tmp = new TempDir();
        using var s = InputSession.Open(TestPaths.Fixture("oraxen"), Convert.AllConverters());
        p.Run(s, s.Roots, tmp.Path, new ConvertOptions(), new ListLog());
        Assert.Equal(new[] { "a", "b" }, seen);
    }

    private sealed class Probe(string id, List<string> seen) : IPipelineStep
    {
        public string Id => id;
        public void Run(ConversionContext ctx) => seen.Add(id);
    }

    [Fact]
    public void Output_inside_input_is_refused()
    {
        using var tmp = new TempDir();
        Tree.ReplaceWith(Path.Combine(tmp.Path, "in"), TestPaths.Fixture("oraxen"));
        var ex = Assert.Throws<IOException>(() => Convert.Run(Path.Combine(tmp.Path, "in"), Path.Combine(tmp.Path, "in", "out")));
        Assert.Contains("must not be inside", ex.Message);
    }

    [Fact]
    public void Output_that_is_the_input_is_refused()
    {
        using var tmp = new TempDir();
        Tree.ReplaceWith(Path.Combine(tmp.Path, "Nexo"), TestPaths.Fixture("oraxen"));
        var ex = Assert.Throws<IOException>(() => Convert.Run(Path.Combine(tmp.Path, "Nexo"), tmp.Path));
        Assert.Contains("must not be inside", ex.Message);
    }

    [Fact]
    public void Read_only_input_can_be_converted_again_into_the_same_output()
    {
        using var tmp = new TempDir();
        string input = Path.Combine(tmp.Path, "in"), output = Path.Combine(tmp.Path, "out");
        Tree.ReplaceWith(input, TestPaths.Fixture("itemsadder"));
        foreach (var f in FileUtil.WalkFiles(input)) File.SetAttributes(f, FileAttributes.ReadOnly);
        try
        {
            var opts = new ConvertOptions { Conflict = ConflictMode.Overwrite };
            Convert.Run(input, output, opts);
            var r = Convert.Run(input, output, opts);
            Assert.Equal(0, r.Errors);
            Assert.DoesNotContain(FileUtil.WalkFiles(r.OutputNexo), f => File.GetAttributes(f).HasFlag(FileAttributes.ReadOnly));
        }
        finally { FileUtil.DeleteRecursively(input); }
    }

    [Fact]
    public void Files_open_in_another_program_are_reported_and_the_rest_is_written()
    {
        using var tmp = new TempDir();
        var opts = new ConvertOptions { Conflict = ConflictMode.Overwrite, ZipOutput = true };
        var first = Convert.Run(TestPaths.Fixture("itemsadder"), tmp.Path, opts);
        var zip = File.ReadAllBytes(first.ZipPath!);
        var locked = Path.Combine(first.OutputNexo, "items", "itemsadder", "testpack", "items.yml");
        RunResult r;
        using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (File.Open(first.ZipPath!, FileMode.Open, FileAccess.Read, FileShare.Read))
            r = Convert.Run(TestPaths.Fixture("itemsadder"), tmp.Path, opts);
        Assert.Equal(2, r.Errors);
        Assert.Null(r.ZipPath);
        Assert.Equal(first.FilesWritten - 1, r.FilesWritten);
        Assert.Equal(zip, File.ReadAllBytes(first.ZipPath!));
        Assert.False(File.Exists(first.ZipPath + ".tmp"));
    }

    [Fact]
    public void A_broken_nested_zip_is_reported()
    {
        using var tmp = new TempDir();
        Tree.ReplaceWith(Path.Combine(tmp.Path, "Oraxen"), TestPaths.Fixture("oraxen"));
        File.WriteAllText(Path.Combine(tmp.Path, "broken.zip"), "not a zip");
        using var s = InputSession.Open(tmp.Path, Convert.AllConverters());
        Assert.Contains("broken.zip", Assert.Single(s.Unreadable));
        Assert.NotEmpty(s.Roots);
    }

    [Fact]
    public void Zip_leaves_out_app_metadata()
    {
        using var tmp = new TempDir();
        var r = Convert.Run(TestPaths.Fixture("itemsadder"), tmp.Path, new ConvertOptions { ZipOutput = true });
        Assert.NotNull(r.ZipPath);
        using var z = ZipFile.OpenRead(r.ZipPath!);
        Assert.DoesNotContain(z.Entries, e => e.FullName.StartsWith(".nexoconverter"));
        Assert.Equal(Tree.Hashes(r.OutputNexo).Count, z.Entries.Count);
    }
}

public class ManifestTests
{
    [Fact]
    public void Manifest_lists_every_produced_file_with_hash_and_source()
    {
        using var tmp = new TempDir();
        var r = Convert.Run(TestPaths.Fixture("itemsadder"), tmp.Path);
        var m = OutputManifest.Load(r.OutputNexo);
        Assert.NotNull(m);
        var onDisk = Tree.Hashes(r.OutputNexo);
        Assert.Equal(onDisk.Keys, m!.Files.Keys);
        foreach (var (rel, hash) in onDisk)
        {
            Assert.Equal(hash, m.Files[rel].Sha256);
            Assert.False(string.IsNullOrEmpty(m.Files[rel].Source));
        }
        Assert.Equal("ItemsAdder", m.Files["items/itemsadder/testpack/items.yml"].Source);
        Assert.EndsWith("ItemsAdder", m.Files["items/itemsadder/testpack/items.yml"].SourcePath);
        Assert.StartsWith("Nexo Converter", m.Generator);
    }

    [Fact]
    public void Manifest_records_item_and_glyph_ids()
    {
        using var tmp = new TempDir();
        var r = Convert.Run(TestPaths.Fixture("itemsadder"), tmp.Path);
        var m = OutputManifest.Load(r.OutputNexo)!;
        Assert.Equal(new[] { "ruby_sword", "ruby_helmet", "ruby_chestplate", "ruby_crown" }, m.Files["items/itemsadder/testpack/items.yml"].Ids);
        Assert.Equal(new[] { "heart" }, m.Files["glyphs/itemsadder/testpack/font.yml"].Ids);
        Assert.Empty(m.Files["pack/external_packs/ItemsAdder/assets/testpack/textures/item/ruby_sword.png"].Ids);
    }

    [Fact]
    public void Manifest_accumulates_runs_into_the_same_folder()
    {
        using var tmp = new TempDir();
        Convert.Run(TestPaths.Fixture("itemsadder"), tmp.Path);
        var r = Convert.Run(TestPaths.Fixture("oraxen"), tmp.Path);
        var m = OutputManifest.Load(r.OutputNexo)!;
        Assert.Contains(m.Files.Values, e => e.Source == "ItemsAdder");
        Assert.Contains(m.Files.Values, e => e.Source == "Oraxen");
        Assert.Equal(Tree.Hashes(r.OutputNexo).Keys, m.Files.Keys);
    }

    [Fact]
    public void Manifest_drops_files_deleted_from_the_output()
    {
        using var tmp = new TempDir();
        var r = Convert.Run(TestPaths.Fixture("itemsadder"), tmp.Path);
        File.Delete(Path.Combine(r.OutputNexo, "recipes", "shaped.yml"));
        Convert.Run(TestPaths.Fixture("oraxen"), tmp.Path);
        var m = OutputManifest.Load(r.OutputNexo)!;
        Assert.DoesNotContain("recipes/shaped.yml", m.Files.Keys);
    }

    [Fact]
    public void Renamed_file_keeps_its_source()
    {
        using var tmp = new TempDir();
        var r = Convert.Run(TestPaths.Fixture("itemsadder"), tmp.Path);
        File.AppendAllText(Path.Combine(r.OutputNexo, "recipes", "shaped.yml"), "# edited\n");
        Convert.Run(TestPaths.Fixture("itemsadder"), tmp.Path, new ConvertOptions { Conflict = ConflictMode.Rename });
        var m = OutputManifest.Load(r.OutputNexo)!;
        Assert.Equal("ItemsAdder", m.Files["recipes/shaped_1.yml"].Source);
    }

    [Fact]
    public void Missing_or_broken_manifest_loads_as_null()
    {
        using var tmp = new TempDir();
        Assert.Null(OutputManifest.Load(tmp.Path));
        Directory.CreateDirectory(Path.Combine(tmp.Path, OutputManifest.Folder));
        File.WriteAllText(OutputManifest.PathIn(tmp.Path), "{ not json");
        Assert.Null(OutputManifest.Load(tmp.Path));
    }
}

public class IaFurnitureTests
{
    [Fact]
    public void Solid_furniture_without_hitbox_gets_ItemsAdders_1x1x1_barrier()
    {
        using var tmp = new TempDir();
        var cfg = Path.Combine(tmp.Path, "in", "ItemsAdder", "contents", "fp", "configs");
        Directory.CreateDirectory(cfg);
        File.WriteAllText(Path.Combine(cfg, "f.yml"),
            "info:\n  namespace: fp\nitems:\n  sofa_left:\n    resource:\n      material: PAPER\n      generate: false\n      model_path: sofa_left\n" +
            "    behaviours:\n      furniture:\n        solid: true\n      furniture_sit:\n        sit_height: 0.6\n" +
            "  lamp:\n    resource:\n      material: PAPER\n      generate: false\n      model_path: lamp\n" +
            "    behaviours:\n      furniture:\n        solid: true\n        light_level: 15\n        hitbox:\n          height: 2\n" +
            "  lantern:\n    resource:\n      material: PAPER\n      generate: false\n      model_path: lantern\n" +
            "    behaviours:\n      furniture:\n        solid: true\n        light_level: 12\n");
        var r = Convert.Run(Path.Combine(tmp.Path, "in"), Path.Combine(tmp.Path, "out"));
        var y = YamlIO.Load(Path.Combine(r.OutputNexo, "items", "itemsadder", "fp", "f.yml"));
        var barriers = Assert.IsType<List<object?>>(Nodes.Get(y, "sofa_left", "Mechanics", "furniture", "hitbox", "barriers"));
        Assert.Equal("0,0,0", Nodes.Str(Assert.Single(barriers)));
        Assert.NotNull(Nodes.Get(y, "sofa_left", "Mechanics", "furniture", "seats"));
        // whole-number positions (Nexo reads them with toIntOrNull) and lights outside the barriers
        Assert.Equal(new[] { "0,0,0", "0,1,0" }, ((List<object?>)Nodes.Get(y, "lamp", "Mechanics", "furniture", "hitbox", "barriers")!).Select(Nodes.Str));
        Assert.Equal("0,2,0 15", Nodes.Str(((List<object?>)Nodes.Get(y, "lamp", "Mechanics", "furniture", "lights")!)[0]));
        Assert.Equal("0,1,0 12", Nodes.Str(((List<object?>)Nodes.Get(y, "lantern", "Mechanics", "furniture", "lights")!)[0]));
    }
}

public class FurnitureBarrierTests
{
    /// <summary>Converts one ItemsAdder furniture whose model has the given elements and the usual item frame display.</summary>
    private static YMap Furniture(string behaviour, string elements, string display = "{\"fixed\":{\"rotation\":[-90,0,0],\"translation\":[0,0,-16],\"scale\":[2,2,2]}}")
    {
        using var tmp = new TempDir();
        var ia = Path.Combine(tmp.Path, "in", "ItemsAdder", "contents", "ws");
        Directory.CreateDirectory(Path.Combine(ia, "configs"));
        File.WriteAllText(Path.Combine(ia, "configs", "f.yml"),
            "info:\n  namespace: ws\nitems:\n  thing:\n    resource:\n      material: PAPER\n      generate: false\n      model_path: thing\n" +
            "    behaviours:\n      furniture:\n" + behaviour);
        var models = Path.Combine(ia, "resourcepack", "assets", "ws", "models");
        Directory.CreateDirectory(models);
        File.WriteAllText(Path.Combine(models, "thing.json"),
            "{\"elements\":[" + elements + "],\"display\":" + display + "}");
        var r = Convert.Run(Path.Combine(tmp.Path, "in"), Path.Combine(tmp.Path, "out"));
        return Nodes.Map(YamlIO.Load(Path.Combine(r.OutputNexo, "items", "itemsadder", "ws", "f.yml")), "thing", "Mechanics", "furniture")!;
    }

    private static string Box(string from, string to) => $"{{\"from\":[{from}],\"to\":[{to}],\"faces\":{{}}}}";
    private static string[] Barriers(YMap f) => Nodes.StringList(f, "hitbox", "barriers").ToArray();
    private const string Frame = "        entity: item_frame\n", Floor = "        placeable_on:\n          floor: true\n          walls: false\n          ceiling: false\n";

    [Fact]
    public void Floor_furniture_that_is_not_solid_gets_barriers_and_rotates()
    {
        // workshop_six desk: two blocks wide towards the model's -x, which Nexo shows on barrier +x
        var f = Furniture(Frame + "        solid: false\n" + Floor, Box("-16,0,-1.5", "16,16,16.5"));
        Assert.Equal(new[] { "0,0,0", "1,0,0" }, Barriers(f));
        Assert.Null(Nodes.Get(f, "hitbox", "interactions"));
        Assert.True(Nodes.GetBool(f, false, "rotatable", "rotatable"));
        Assert.True(Nodes.GetBool(f, false, "rotatable", "on_sneak"));
        Assert.Equal("VERY_STRICT", Nodes.GetString(f, null, "restricted_rotation"));
    }

    [Fact]
    public void Barriers_lie_under_the_model_and_leave_open_parts_free()
    {
        var sofa = Furniture(Frame + "        solid: true\n        light_level: 5\n        hitbox:\n          width: 3\n          height: 1\n          length: 1\n" + Floor, Box("-16,0,-1", "32,18,17"));
        Assert.Equal(new[] { "-1,0,0", "0,0,0", "1,0,0" }, Barriers(sofa));
        Assert.Equal("0,1,0 5", Nodes.StringList(sofa, "lights").Single());
        // a post with an arm to the model's -z: nothing below the arm
        var lamp = Furniture(Frame + "        solid: true\n" + Floor, Box("6,0,6", "10,32,10") + "," + Box("6,28,-16", "10,30,6"));
        Assert.Equal(new[] { "0,0,0", "0,1,-1", "0,1,0" }, Barriers(lamp));
    }

    [Fact]
    public void Legacy_item_display_stands_upright_on_the_floor()
    {
        var f = Furniture("        entity: item_display\n        solid: false\n        display_transformation:\n          adjust_legacy_model: item_frame\n" + Floor, Box("0,0,0", "16,32,16"));
        Assert.Null(Nodes.Get(f, "properties", "right_rotation"));   // Nexo already turns it with limited_placing
        Assert.Equal(new[] { "0,0,0", "0,1,0" }, Barriers(f));
    }

    /// <summary>ItemsAdder 4.0.8 places armor stands with the player's yaw, Nexo 1.19.1 with the opposite one; item frames agree.</summary>
    [Theory]
    [InlineData("", "0,1,0,0")]
    [InlineData("        entity: armor_stand\n", "0,1,0,0")]
    [InlineData("        entity: armor_stand\n        opposite_direction: true\n", null)]
    [InlineData(Frame, null)]
    [InlineData(Frame + "        opposite_direction: true\n", "0,0,1,0")]
    public void Furniture_faces_the_same_way_as_in_ItemsAdder(string entity, string? turn)
    {
        const string display = "{\"head\":{\"translation\":[0,-30.25,0],\"scale\":[1.6,1.6,1.6]},\"fixed\":{\"rotation\":[-90,0,0],\"translation\":[0,0,-16],\"scale\":[2,2,2]}}";
        foreach (var placing in new[] { Floor, "" })
        {
            // two blocks wide towards the model's -x: the barriers turn with the model
            var f = Furniture(entity + "        solid: true\n" + placing, Box("-16,0,0", "16,16,16"), display);
            Assert.Equal(turn, Nodes.GetString(f, null, "properties", "right_rotation"));
            Assert.Equal(turn == null ? new[] { "0,0,0", "1,0,0" } : new[] { "-1,0,0", "0,0,0" }, Barriers(f));
        }
    }

    [Fact]
    public void A_translation_turns_along_with_the_model()
    {
        var f = Furniture("        entity: item_display\n        solid: false\n        display_transformation:\n          transform: head\n          translation:\n            x: 0.25\n            y: 1\n            z: -0.5\n" + Floor, Box("0,0,0", "16,16,16"));
        Assert.Equal("-0.25,1,0.5", Nodes.GetString(f, null, "properties", "translation"));
    }

    [Fact]
    public void Armor_stand_furniture_stands_on_the_floor_at_its_real_size()
    {
        // playbox_cherryblossomfurniture kotatsu: head display made for an armor stand (1.6 x 0.625 = full size)
        var f = Furniture("        entity: armor_stand\n        solid: true\n" + Floor, Box("-8,0,-8", "24,10,24"),
            "{\"head\":{\"translation\":[0,-30.25,0],\"scale\":[1.6,1.6,1.6]}}");
        Assert.Equal("0.625,0.625,0.625", Nodes.GetString(f, null, "properties", "scale"));
        Assert.Equal("0,1.1885,0", Nodes.GetString(f, null, "properties", "translation"));
        Assert.Equal(9, Barriers(f).Length);   // two blocks wide around the middle of one: half of each neighbour
        var chair = Furniture("        entity: armor_stand\n        solid: true\n" + Floor, Box("1,0,1", "15,24,15"),
            "{\"head\":{\"translation\":[0,-30.25,0],\"scale\":[1.6,1.6,1.6]}}");
        Assert.Equal(new[] { "0,0,0", "0,1,0" }, Barriers(chair));
        // no entity: ItemsAdder's default is the armor stand
        Assert.Equal("HEAD", Nodes.GetString(Furniture("        solid: true\n" + Floor, Box("0,0,0", "16,16,16")), null, "properties", "display_transform"));
    }

    [Fact]
    public void Furniture_without_placeable_on_gets_the_side_its_model_is_made_for()
    {
        var stand = Furniture("        entity: armor_stand\n        solid: true\n", Box("0,0,0", "16,16,16"));
        Assert.True(Nodes.GetBool(stand, false, "limited_placing", "floor"));
        Assert.True(Nodes.GetBool(stand, false, "rotatable", "rotatable"));
        var pot = Furniture(Frame + "        solid: true\n", Box("2,0,2", "14,31,14"));
        Assert.True(Nodes.GetBool(pot, false, "limited_placing", "floor"));
        Assert.Equal(new[] { "0,0,0", "0,1,0" }, Barriers(pot));
        var picture = Furniture(Frame + "        solid: false\n", Box("-15,1,13.75", "16,32,18"), "{\"fixed\":{\"translation\":[0,0,-20],\"scale\":[2,2,2]}}");
        Assert.True(Nodes.GetBool(picture, false, "limited_placing", "wall"));
        Assert.False(Nodes.GetBool(picture, true, "limited_placing", "floor"));
    }

    [Fact]
    public void Wall_furniture_keeps_its_hitbox()
    {
        var f = Furniture(Frame + "        solid: false\n        placeable_on:\n          floor: false\n          walls: true\n", Box("0,0,0", "16,16,2"));
        Assert.Empty(Barriers(f));
        Assert.NotNull(Nodes.Get(f, "hitbox", "interactions"));
        Assert.Null(f["rotatable"]);
    }
}

public class OraxenFurnitureTests
{
    [Fact]
    public void Oraxen_floor_furniture_gets_missing_barriers_and_keeps_its_own()
    {
        using var tmp = new TempDir();
        var root = Path.Combine(tmp.Path, "in", "Oraxen");
        Directory.CreateDirectory(Path.Combine(root, "items"));
        Directory.CreateDirectory(Path.Combine(root, "pack", "models"));
        File.WriteAllText(Path.Combine(root, "settings.yml"), "Plugin:\n  language: english\n");
        File.WriteAllText(Path.Combine(root, "pack", "models", "shelf.json"), "{\"elements\":[{\"from\":[0,0,0],\"to\":[16,32,16],\"faces\":{}}]}");
        const string pack = "  Pack:\n    generate_model: false\n    model: shelf\n";
        File.WriteAllText(Path.Combine(root, "items", "f.yml"),
            "shelf:\n  material: PAPER\n" + pack + "  Mechanics:\n    furniture:\n      limited_placing:\n        floor: true\n" +
            "own:\n  material: PAPER\n" + pack + "  Mechanics:\n    furniture:\n      limited_placing:\n        floor: true\n      barriers:\n      - {x: 1, y: 0, z: 0}\n");
        var r = Convert.Run(root, Path.Combine(tmp.Path, "out"));
        var y = YamlIO.Load(Directory.EnumerateFiles(Path.Combine(r.OutputNexo, "items"), "f.yml", SearchOption.AllDirectories).Single());
        Assert.Equal(new[] { "0,0,0", "0,1,0" }, Nodes.StringList(y, "shelf", "Mechanics", "furniture", "hitbox", "barriers"));
        Assert.Equal(new[] { "1,0,0" }, Nodes.StringList(y, "own", "Mechanics", "furniture", "hitbox", "barriers"));
        foreach (var id in new[] { "shelf", "own" }) Assert.True(Nodes.GetBool(y, false, id, "Mechanics", "furniture", "rotatable", "on_sneak"));
    }

    [Fact]
    public void Oraxen_lights_go_above_the_barriers_in_fix_mode()
    {
        using var tmp = new TempDir();
        var root = Path.Combine(tmp.Path, "in", "Oraxen");
        Directory.CreateDirectory(Path.Combine(root, "items"));
        File.WriteAllText(Path.Combine(root, "settings.yml"), "Plugin:\n  language: english\n");
        File.WriteAllText(Path.Combine(root, "items", "f.yml"),
            "lamp:\n  material: PAPER\n  Mechanics:\n    furniture:\n      light: 15\n      barriers:\n      - {x: 0, y: 0, z: 0}\n      - {x: 0, y: 1, z: 0}\n      - {x: 1, y: 0, z: 0}\n");
        var r = Convert.Run(root, Path.Combine(tmp.Path, "out"));
        var f = Directory.EnumerateFiles(Path.Combine(r.OutputNexo, "items"), "f.yml", SearchOption.AllDirectories).Single();
        var lights = ((List<object?>)Nodes.Get(YamlIO.Load(f), "lamp", "Mechanics", "furniture", "lights")!).Select(Nodes.Str);
        Assert.Equal(new[] { "0,2,0 15", "1,1,0 15" }, lights);
    }
}

public class VanillaUntouchedTests
{
    [Fact]
    public void Converted_items_leave_vanilla_items_alone()
    {
        using var tmp = new TempDir();
        var ia = Path.Combine(tmp.Path, "in", "ItemsAdder", "contents", "gui");
        Directory.CreateDirectory(Path.Combine(ia, "configs"));
        File.WriteAllText(Path.Combine(ia, "configs", "i.yml"),
            "info:\n  namespace: gui\nitems:\n  icon:\n    resource:\n      material: PAPER\n      generate: true\n      model_id: 10\n      textures:\n      - item/icon\n" +
            "  sword:\n    resource:\n      material: IRON_SWORD\n      generate: true\n      textures:\n      - item/sword\n");
        var tex = Path.Combine(ia, "resourcepack", "assets", "gui", "textures", "item");
        Directory.CreateDirectory(tex);
        File.WriteAllBytes(Path.Combine(tex, "icon.png"), Png16());
        File.WriteAllBytes(Path.Combine(tex, "sword.png"), Png16());
        // a cosmetics pack's custom_model_data overrides on the vanilla potion model
        var potion = Path.Combine(ia, "resourcepack", "assets", "minecraft", "models", "item");
        Directory.CreateDirectory(potion);
        File.WriteAllText(Path.Combine(potion, "potion.json"),
            "{\"parent\":\"item/generated\",\"textures\":{\"layer0\":\"item/potion\"},\"overrides\":[{\"predicate\":{\"custom_model_data\":5},\"model\":\"gui:item/icon\"}]}");
        var r = Convert.Run(Path.Combine(tmp.Path, "in"), Path.Combine(tmp.Path, "out"));
        var y = YamlIO.Load(Directory.EnumerateFiles(Path.Combine(r.OutputNexo, "items"), "i.yml", SearchOption.AllDirectories).Single());
        // the author's number stays on the item (other plugins), but not in Pack: Nexo leaves vanilla paper alone
        Assert.Equal("10", Nodes.Str(((List<object?>)Nodes.Get(y, "icon", "Components", "custom_model_data", "floats")!)[0]));
        Assert.Null(Nodes.Get(y, "icon", "Pack", "custom_model_data"));
        Assert.Null(Nodes.Get(y, "sword", "Pack", "custom_model_data"));                       // ItemsAdder's own number: dropped
        var pack = Path.Combine(r.OutputNexo, "pack");
        Assert.DoesNotContain("overrides", File.ReadAllText(Directory.EnumerateFiles(pack, "potion.json", SearchOption.AllDirectories).Single()));
        Assert.False(File.Exists(Path.Combine(pack, "assets", "minecraft", "items", "potion.json")));
        Assert.False(File.Exists(Path.Combine(pack, "assets", "minecraft", "items", "iron_sword.json")));
        Assert.False(Directory.Exists(Path.Combine(pack, "assets", "minecraft", "items")));
    }

    private static byte[] Png16() => System.Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAYAAAAf8/9hAAAAEklEQVR4nGNgGAWjYBSMAggAAAQQAAGFP6pyAAAAAElFTkSuQmCC");
}

public class StateModelTests
{
    [Fact]
    public void Bow_pulling_textures_get_models_for_nexos_item_model()
    {
        using var tmp = new TempDir();
        var ia = Path.Combine(tmp.Path, "in", "ItemsAdder", "contents", "b");
        Directory.CreateDirectory(Path.Combine(ia, "configs"));
        File.WriteAllText(Path.Combine(ia, "configs", "i.yml"),
            "info:\n  namespace: b\nitems:\n  longbow:\n    resource:\n      material: BOW\n      generate: true\n      textures:\n      - item/longbow\n");
        var tex = Path.Combine(ia, "resourcepack", "assets", "b", "textures", "item");
        Directory.CreateDirectory(tex);
        foreach (var n in new[] { "longbow", "longbow_0", "longbow_1", "longbow_2" })
            File.WriteAllBytes(Path.Combine(tex, n + ".png"), System.Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAYAAAAf8/9hAAAAEklEQVR4nGNgGAWjYBSMAggAAAQQAAGFP6pyAAAAAElFTkSuQmCC"));
        var r = Convert.Run(Path.Combine(tmp.Path, "in"), Path.Combine(tmp.Path, "out"));
        var y = YamlIO.Load(Directory.EnumerateFiles(Path.Combine(r.OutputNexo, "items"), "i.yml", SearchOption.AllDirectories).Single());
        Assert.Null(Nodes.Get(y, "longbow", "Pack", "pulling_textures"));
        var models = Nodes.StringList((YMap)Nodes.Get(y, "longbow", "Pack")!, "pulling_models");
        Assert.Equal(new[] { "b:item/longbow_0", "b:item/longbow_1", "b:item/longbow_2" }, models);
        var m = Directory.EnumerateFiles(Path.Combine(r.OutputNexo, "pack"), "longbow_1.json", SearchOption.AllDirectories).Single();
        Assert.Contains("\"parent\":\"minecraft:item/bow\"", File.ReadAllText(m));
        Assert.Contains("\"layer0\":\"b:item/longbow_1\"", File.ReadAllText(m));
    }
}

public class MmoItemsTests
{
    [Fact]
    public void Converted_items_are_appended_to_MMOItems_without_touching_existing_entries()
    {
        using var tmp = new TempDir();
        var items = Directory.CreateDirectory(Path.Combine(tmp.Path, "in", "Nexo", "items")).FullName;
        File.WriteAllText(Path.Combine(items, "a.yml"), """
            fire_sword:
              itemname: Fire Sword
              material: IRON_SWORD
              lore: [Hot, '<red>Very']
              Enchantments: { 'minecraft:sharpness': 3 }
              Pack: { model: my:fire_sword }
              Components: { max_damage: 200 }
            old_sword:
              material: IRON_SWORD
              Pack: { model: my:old }
            ice-hat:
              material: PAPER
              color: '#0A141E'
              Pack: { model: my:hat }
              Components: { equippable: { slot: HEAD, asset_id: 'nexo:ice' } }
            chair:
              material: PAPER
              Mechanics: { furniture: { barrier: true } }
            """);
        var outDir = Path.Combine(tmp.Path, "out");
        var sword = Path.Combine(outDir, "MMOItems", "item", "sword.yml");
        Directory.CreateDirectory(Path.GetDirectoryName(sword)!);
        const string mine = "# my stats\nOLD_SWORD:\n  base:\n    attack-damage: 7.0";
        File.WriteAllText(sword, mine);

        var log = new ListLog();
        for (int run = 0; run < 2; run++)   // the second run adds nothing
            Convert.Run(Path.Combine(tmp.Path, "in"), outDir, new ConvertOptions { MmoItems = true }, log);

        Assert.StartsWith(mine + "\n", File.ReadAllText(sword));
        var y = YamlIO.Load(sword);
        Assert.Equal(new[] { "OLD_SWORD", "FIRE_SWORD" }, y.Keys);
        var b = Nodes.Map(y, "FIRE_SWORD", "base")!;
        Assert.Equal("nexo:fire_sword", b["model"]);
        Assert.Equal("&fFire Sword", b["name"]);
        Assert.Equal(new[] { "&7Hot", "<red>Very" }, Nodes.StringList(b, "lore"));
        Assert.Equal(3, Nodes.GetInt(b, 0, "enchants", "sharpness"));
        Assert.Equal(200, Nodes.GetInt(b, 0, "max-item-damage"));

        var hat = Nodes.Map(YamlIO.Load(Path.Combine(outDir, "MMOItems", "item", "armor.yml")), "ICE_HAT", "base")!;
        Assert.Equal("nexo:ice-hat", hat["model"]);
        Assert.Equal("HEAD", hat["equippable-slot"]);
        Assert.Equal("nexo:ice", hat["equippable-model"]);
        Assert.Equal("10 20 30", hat["dye-color"]);
        Assert.False(File.Exists(Path.Combine(outDir, "MMOItems", "item", "miscellaneous.yml")));   // the chair stays Nexo only
        Assert.DoesNotContain(log.Lines, l => l.Level == LogLevel.Error);
    }

    [Theory]
    [InlineData("fire_sword", "IRON_SWORD", "sword")]
    [InlineData("thewild_greatsword", "IRON_SWORD", "greatsword")]
    [InlineData("blood_dagger", "IRON_SWORD", "dagger")]
    [InlineData("set_spear_stone", "STONE_SWORD", "spear")]
    [InlineData("staff3", "STICK", "staff")]
    [InlineData("gold-ring_2", "PAPER", "ring")]
    [InlineData("mmoinventory_ring", "DIAMOND_HOE", "ring")]
    [InlineData("fire_sword_ring", "PAPER", "ring")]
    [InlineData("spring_hat", "PAPER", "miscellaneous")]
    [InlineData("ring_box", "PAPER", "miscellaneous")]
    [InlineData("hammer_drill", "IRON_PICKAXE", "tool")]
    [InlineData("silver_hoe", "IRON_HOE", "tool")]
    [InlineData("dagger_boots", "IRON_BOOTS", "armor")]
    [InlineData("great_bow", "BOW", "greatbow")]
    [InlineData("iron_pike", "IRON_SPEAR", "spear")]
    public void Items_are_sorted_into_MMOItems_types(string id, string material, string type)
    {
        using var tmp = new TempDir();
        File.WriteAllText(Path.Combine(tmp.Path, "a.yml"), $"{id}:\n  material: {material}\n  Pack: {{ model: my:a }}\n");
        Assert.Equal(type, MmoItems.ReadNexo(tmp.Path, new ListLog()).Items.Single().Type);
    }

    [Fact]
    public async Task An_id_of_another_type_is_kept_and_changed_files_are_backed_up()
    {
        using var tmp = new TempDir();
        var dir = Directory.CreateDirectory(Path.Combine(tmp.Path, "MMOItems", "item")).FullName;
        File.WriteAllText(Path.Combine(dir, "tool.yml"), "GOLD_RING:\n  base:\n    material: PAPER\n");
        File.WriteAllText(Path.Combine(dir, "sword.yml"), "MINE:\n  base:\n    material: IRON_SWORD\n");
        var backup = Path.Combine(tmp.Path, "backup");
        var items = new[] { new MmoItems.Item("GOLD_RING", "ring", new YMap()), new MmoItems.Item("FIRE", "sword", new YMap { ["material"] = "IRON_SWORD" }) };
        var r = await MmoItems.InstallAsync(new LocalNexoTarget(tmp.Path), items, backup, new ListLog(), default);
        Assert.Equal(new MmoItems.InstallResult(1, 1), r);
        Assert.False(File.Exists(Path.Combine(dir, "ring.yml")));
        Assert.Equal(new[] { "MINE", "FIRE" }, YamlIO.Load(Path.Combine(dir, "sword.yml")).Keys);
        Assert.Equal(new[] { "MINE" }, YamlIO.Load(Path.Combine(backup, "sword.yml")).Keys);

        // a file that cannot be read: nothing is written at all
        File.WriteAllText(Path.Combine(dir, "whip.yml"), "a: [");
        await Assert.ThrowsAsync<IOException>(() => MmoItems.InstallAsync(new LocalNexoTarget(tmp.Path), new[] { new MmoItems.Item("NEW", "axe", new YMap()) }, null, new ListLog(), default));
        Assert.False(File.Exists(Path.Combine(dir, "axe.yml")));
    }
}
