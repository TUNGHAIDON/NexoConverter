using NexoConverter.Core;
using Xunit;

namespace NexoConverter.Tests;

/// <summary>ItemsAdder settings Nexo 1.19.1's own converter does not read: 4.0.9+/4.0.13+ syntax, templates, blocks, recipes.</summary>
public class IaModernTests
{
    private static (YMap Items, string Nexo, ListLog Log) Run(TempDir tmp, string yaml, ConvertOptions? opts = null, params (string Rel, string Text)[] files)
    {
        var ia = Path.Combine(tmp.Path, "in", "ItemsAdder", "contents", "my");
        foreach (var (rel, text) in files.Append(("configs/a.yml", "info:\n  namespace: my\n" + yaml)))
        {
            var f = Path.Combine(ia, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(f)!);
            File.WriteAllText(f, text);
        }
        var log = new ListLog();
        var r = Convert.Run(Path.Combine(tmp.Path, "in"), Path.Combine(tmp.Path, "out"), opts, log);
        var items = Path.Combine(r.OutputNexo, "items", "itemsadder", "my", "a.yml");
        return (File.Exists(items) ? YamlIO.Load(items) : new YMap(), r.OutputNexo, log);
    }

    [Fact]
    public void Modern_item_keys_are_read()
    {
        using var tmp = new TempDir();
        var (y, _, _) = Run(tmp, @"
items:
  blade:
    name: Blade
    material: minecraft:diamond_sword
    enchants:
    - DAMAGE_ALL:3
    - my_plugin:custom_enchant:6
    durability:
      max_durability: 200
    glint: false
    graphics:
      texture: item/blade
      oversized_in_gui: true
  bow:
    name: Bow
    material: bow
    graphics:
      models:
        normal: item/bow
        pulling_1: item/late
        pulling_0: item/early
  coin:
    name: Coin
    max_stack_size: 16
    item_model: my:coin
");
        Assert.Equal("Blade", Nodes.Str(Nodes.Get(y, "blade", "itemname")));
        Assert.Equal("DIAMOND_SWORD", Nodes.Str(Nodes.Get(y, "blade", "material")));
        Assert.Equal("my:item/blade", Nodes.Str(Nodes.Get(y, "blade", "Pack", "texture")));
        Assert.True(Nodes.GetBool(y, false, "blade", "Pack", "oversized_in_gui"));
        Assert.Equal(3, Nodes.GetInt(y, 0, "blade", "Enchantments", "sharpness"));
        Assert.Equal(6, Nodes.GetInt(y, 0, "blade", "Enchantments", "my_plugin:custom_enchant"));
        Assert.Equal(200, Nodes.GetInt(y, 0, "blade", "Components", "max_damage"));
        Assert.Equal(1, Nodes.GetInt(y, 0, "blade", "Components", "max_stack_size"));
        Assert.False(Nodes.GetBool(y, true, "blade", "Components", "enchantment_glint_override"));
        Assert.Equal("my:item/bow", Nodes.Str(Nodes.Get(y, "bow", "Pack", "model")));
        Assert.Equal(new[] { "my:item/early", "my:item/late" }, Nodes.StringList(y, "bow", "Pack", "pulling_models"));
        Assert.Equal("PAPER", Nodes.Str(Nodes.Get(y, "coin", "material")));
        Assert.Equal("my:coin", Nodes.Str(Nodes.Get(y, "coin", "Components", "item_model")));
        Assert.Equal(16, Nodes.GetInt(y, 0, "coin", "Components", "max_stack_size"));
    }

    [Fact]
    public void Variants_get_the_settings_of_their_template()
    {
        using var tmp = new TempDir();
        var (y, _, log) = Run(tmp, @"
items:
  red_chair:
    variant_of: chair_template
    name: Red Chair
    graphics:
      parent: furniture/chair
      textures:
        wool: minecraft:block/red_wool
        wood: block/plank
  lost:
    variant_of: nowhere
    name: Lost
", null, ("configs/b.yml", @"info:
  namespace: my
items:
  chair_template:
    template: true
    name: ''
    graphics:
      model: furniture/chair
    behaviours:
      furniture:
        entity: item_display
        solid: true
        placeable_on:
          floor: true
"), ("models/furniture/chair.json", "{\"textures\":{\"wool\":\"block/white_wool\"},\"elements\":[]}"));
        Assert.Equal(new[] { "red_chair", "lost" }, y.Keys);
        Assert.Equal("Red Chair", Nodes.Str(Nodes.Get(y, "red_chair", "itemname")));
        Assert.Null(Nodes.Get(y, "red_chair", "template"));
        Assert.True(Nodes.Has(y, "red_chair", "Mechanics", "furniture", "hitbox", "barriers"));
        Assert.Equal("my:furniture/chair", Nodes.Str(Nodes.Get(y, "red_chair", "Pack", "parent_model")));
        Assert.Equal("block/red_wool", Nodes.Str(Nodes.Get(y, "red_chair", "Pack", "textures", "wool")));
        Assert.Equal("my:block/plank", Nodes.Str(Nodes.Get(y, "red_chair", "Pack", "textures", "wood")));
        Assert.Contains(log.Lines, l => l.Level == LogLevel.Warn && l.Message.Contains("nowhere"));
    }

    [Fact]
    public void Equipment_with_a_namespace_finds_its_layers()
    {
        using var tmp = new TempDir();
        var (y, _, _) = Run(tmp, @"
items:
  ruby_chestplate:
    name: Ruby
    material: IRON_CHESTPLATE
    graphics:
      texture: item/ruby
    equipment:
      id: my:ruby
      slot_attribute_modifiers:
        armor: 5
", null, ("configs/b.yml", "info:\n  namespace: my\nequipments:\n  ruby:\n    type: armor\n    layer_1: armor/one\n    layer_2: armor/two\n"));
        Assert.Equal("IRON_CHESTPLATE", Nodes.Str(Nodes.Get(y, "ruby_chestplate", "material")));
        Assert.Equal("my:armor/one", Nodes.Str(Nodes.Get(y, "ruby_chestplate", "Pack", "CustomArmor", "layer1")));
        Assert.Equal("nexo:ruby", Nodes.Str(Nodes.Get(y, "ruby_chestplate", "Components", "equippable", "asset_id")));
        var attribute = (YMap)((List<object?>)Nodes.Get(y, "ruby_chestplate", "AttributeModifiers")!).Single()!;
        Assert.Equal("CHEST", Nodes.Str(attribute["slot"]));
    }

    [Fact]
    public void Blocks_without_a_cached_number_leave_it_to_nexo()
    {
        using var tmp = new TempDir();
        var (y, _, log) = Run(tmp, @"
items:
  ore:
    name: Ore
    graphics:
      texture: block/ore
    behaviours:
      block:
        no_explosion: true
        light_level: 7
        placed_model:
          type: REAL_NOTE
  glass:
    display_name: Glass
    resource:
      material: PAPER
      generate: false
      model_path: block/glass
    specific_properties:
      block:
        placed_model:
          type: REAL_TRANSPARENT
");
        var ore = Nodes.Map(y, "ore", "Mechanics", "custom_block");
        Assert.Equal("NOTEBLOCK", Nodes.Str(ore!["type"]));
        Assert.False(ore.ContainsKey("custom_variation"));
        Assert.True(Nodes.GetBool(ore, false, "blast_resistant"));
        var glass = Nodes.Map(y, "glass", "Mechanics", "custom_block");
        Assert.Equal("CHORUSBLOCK", Nodes.Str(glass!["type"]));
        Assert.Equal("my:block/glass", Nodes.Str(glass["model"]));
        Assert.DoesNotContain(log.Lines, l => l.Level == LogLevel.Error);
        Assert.Contains(log.Lines, l => l.Message.Contains("light of a block") && l.Message.Contains("my:ore"));
    }

    [Fact]
    public void Recipes_are_written_the_way_nexo_reads_them()
    {
        using var tmp = new TempDir();
        var (_, nexo, log) = Run(tmp, @"
items:
  ham:
    name: Ham
recipes:
  crafting_table:
    ham:
      pattern:
      - AXX
      pattern_2:
      - XB
      ingredients:
        A: STONE
        B: ham
      result:
        item: ham
        amount: 1
    Mixed Bag:
      shapeless: true
      ingredients:
        A: POTATO
        B: other:gone
      result:
        item: EMERALD
    off:
      enabled: false
      pattern:
      - A
      ingredients:
        A: STONE
      result:
        item: ham
  cooking:
    ham:
      ingredient:
        item: my:ham
      machines:
      - FURNACE
      - SMOKER
      exp: 1
      cook_time: 100
      result:
        item: COOKED_PORKCHOP
  smithing:
    ham_plus:
      base: ham
");
        YMap Load(string type) => YamlIO.Load(Path.Combine(nexo, "recipes", type + ".yml"));
        var shaped = Load("shaped");
        Assert.Equal(new[] { "ham", "ham_2" }, shaped.Keys);
        Assert.Equal(new[] { "A" }, Nodes.Map(shaped, "ham", "ingredients")!.Keys);
        Assert.Equal("ham", Nodes.Str(Nodes.Get(shaped, "ham_2", "ingredients", "B", "nexo_item")));
        Assert.Equal("POTATO", Nodes.Str(Nodes.Get(Load("shapeless"), "mixed_bag", "ingredients", "A", "minecraft_type")));
        Assert.All(Nodes.Map(Load("shapeless"), "mixed_bag", "ingredients")!, kv => Assert.Equal(1, Nodes.GetInt((YMap)kv.Value!, 0, "amount")));
        // nexo:ham is the crafting recipe already
        Assert.Equal("ham", Nodes.Str(Nodes.Get(Load("furnace"), "my_ham", "input", "nexo_item")));
        Assert.Equal(100, Nodes.GetInt(Load("smoking"), 0, "ham_smoking", "cookingTime"));
        Assert.Contains(log.Lines, l => l.Message.Contains("uses the item gone"));
        Assert.Contains(log.Lines, l => l.Message.Contains("recipe type smithing"));
    }

    [Fact]
    public void Fixed_glyph_characters_and_foreign_namespaces_are_kept()
    {
        using var tmp = new TempDir();
        var (y, nexo, _) = Run(tmp, @"
font_images:
  rank:
    path: font/rank
    symbol: 鄿
    y_position: 8
items:
  shield:
    display_name: Shield
    resource:
      material: SHIELD
      generate: false
      model_path: minecraft:custom/shield
");
        Assert.Equal("鄿", Nodes.Str(Nodes.Get(YamlIO.Load(Path.Combine(nexo, "glyphs", "itemsadder", "my", "a.yml")), "rank", "char")));
        Assert.Equal("custom/shield_blocking", Nodes.Str(Nodes.Get(y, "shield", "Pack", "blocking_model")));
    }

    [Fact]
    public void Leftover_text_after_a_model_is_removed()
    {
        using var tmp = new TempDir();
        var (_, nexo, _) = Run(tmp, "items:\n  a:\n    display_name: A\n    resource:\n      generate: false\n      model_path: item/a\n", null,
            ("models/item/a.json", "{\"parent\":\"item/generated\"}\n  {\"predicate\":{}},"), ("models/item/broken.json", "{\"parent\": oops"));
        string Text(string name) => File.ReadAllText(Directory.EnumerateFiles(nexo, name, SearchOption.AllDirectories).Single());
        Assert.Equal("{\"parent\":\"item/generated\"}", Text("a.json"));
        Assert.Equal("{\"parent\": oops", Text("broken.json"));   // not repairable: left as it is
    }
}
