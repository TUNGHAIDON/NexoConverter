using System.Text.Json.Nodes;
using NexoConverter.Core;
using Xunit;

namespace NexoConverter.Tests;

public class SoundTests
{
    /// <summary>An ItemsAdder pack with a sounds.json, a "sounds:" config and a sound file nothing names.</summary>
    private static string Pack(string root)
    {
        var ia = Path.Combine(root, "in", "ItemsAdder", "contents", "boss");
        void Write(string rel, string text)
        {
            var p = Path.Combine(ia, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, text);
        }
        Write("configs/s.yml", "info:\n  namespace: boss\nsounds:\n  song:\n    path: music/song\n    settings:\n      stream: true\n      volume: 0.5\n");
        Write("resourcepack/assets/boss/sounds.json",
            """{"hit":{"category":"master","subtitle":"Ouch","sounds":["boss:hit_1",{"name":"boss:hit_2"}]},"echo":{"sounds":[{"name":"boss:hit","type":"event"}]}}""");
        foreach (var s in new[] { "hit_1", "hit_2", "music/song", "extra/roar" }) Write($"resourcepack/assets/boss/sounds/{s}.ogg", s);
        Write("resourcepack/assets/mixed/sounds.json", """{"a":{"sounds":[{"name":"boss:hit_1","volume":0.2},"boss:hit_2"]}}""");
        return Path.Combine(root, "in");
    }

    private static Dictionary<string, YMap> Sounds(string nexo) =>
        Nodes.List(YamlIO.Load(Path.Combine(nexo, "sounds.yml")), "sounds")!.Cast<YMap>().ToDictionary(e => Nodes.GetString(e, null, "id")!);

    [Fact]
    public void Nexo_format_writes_sounds_yml_and_moves_the_files()
    {
        using var tmp = new TempDir();
        var r = Convert.Run(Pack(tmp.Path), Path.Combine(tmp.Path, "out"), new ConvertOptions { SoundFormat = SoundFormat.Nexo });
        var s = Sounds(r.OutputNexo);
        Assert.Equal(new[] { "boss:echo", "boss:extra.roar", "boss:hit", "boss:song" }, s.Keys.Order());
        Assert.Equal(new[] { "boss:hit_1.ogg", "boss:hit_2.ogg" }, Nodes.StringList(s["boss:hit"], "sounds"));
        Assert.Equal("Ouch", Nodes.GetString(s["boss:hit"], null, "subtitle"));
        Assert.Equal("boss:hit", Nodes.GetString(s["boss:echo"], null, "reference_id"));
        Assert.Equal("boss:music/song.ogg", Nodes.GetString(s["boss:song"], null, "sound"));
        Assert.True(Nodes.GetBool(s["boss:song"], false, "stream"));
        Assert.Equal(0.5, Nodes.GetDouble(s["boss:song"], 1, "volume"));
        Assert.True(File.Exists(Path.Combine(r.OutputNexo, "pack/assets/boss/sounds/music/song.ogg")));
        var ia = Path.Combine(r.OutputNexo, "pack/external_packs/ItemsAdder/assets");
        Assert.False(File.Exists(Path.Combine(ia, "boss/sounds.json")));
        // different volumes per file do not fit sounds.yml: that sounds.json stays
        Assert.True(File.Exists(Path.Combine(ia, "mixed/sounds.json")));
    }

    [Fact]
    public void Default_format_keeps_sounds_json_and_adds_configured_sounds()
    {
        using var tmp = new TempDir();
        var r = Convert.Run(Pack(tmp.Path), Path.Combine(tmp.Path, "out"));
        Assert.False(File.Exists(Path.Combine(r.OutputNexo, "sounds.yml")));
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(r.OutputNexo, "pack/external_packs/ItemsAdder/assets/boss/sounds.json")))!;
        Assert.Equal("boss:music/song", json["song"]!["sounds"]![0]!["name"]!.GetValue<string>());
        Assert.NotNull(json["hit"]);
    }

    [Fact]
    public void Switching_the_format_replaces_the_old_files_and_keeps_own_sounds()
    {
        using var tmp = new TempDir();
        var input = Pack(tmp.Path);
        var output = Path.Combine(tmp.Path, "out");
        var nexo = Convert.Run(input, output).OutputNexo;
        File.WriteAllText(Path.Combine(nexo, "sounds.yml"), "settings:\n  generate_sounds: true\nsounds:\n- id: my:own\n  sound: my:own.ogg\n");
        Convert.Run(input, output, new ConvertOptions { SoundFormat = SoundFormat.Nexo });
        Assert.Contains("my:own", Sounds(nexo).Keys);
        Assert.Contains("boss:hit", Sounds(nexo).Keys);
        Assert.False(File.Exists(Path.Combine(nexo, "pack/external_packs/ItemsAdder/assets/boss/sounds.json")));
        Assert.False(File.Exists(Path.Combine(nexo, "pack/external_packs/ItemsAdder/assets/boss/sounds/hit_1.ogg")));
    }

    [Theory]
    [InlineData("sounds: []\n", 1)]
    [InlineData("settings: {}\n", 1)]
    [InlineData("sounds:\n- id: a:b\n  sound: mine.ogg\n", 0)]
    public void Merge_adds_only_missing_ids(string existing, int added)
    {
        using var tmp = new TempDir();
        var f = Path.Combine(tmp.Path, "s.yml");
        File.WriteAllText(f, "sounds:\n- id: a:b\n  sound: a:b.ogg\n");
        var (text, n) = SoundsConverter.Merge(existing, f);
        Assert.Equal(added, n);
        Assert.Contains(added == 0 ? "mine.ogg" : "a:b.ogg", text);
    }
}

public class UpdateOldOutputTests
{
    private const string Rel = "items/itemsadder/ns/i.yml", Def = "pack/assets/minecraft/items/paper.json";

    /// <summary>Output of an older version: Pack.custom_model_data in the items and a vanilla definition for it.</summary>
    private static (string In, string Out, string Nexo) OldOutput(TempDir tmp)
    {
        var cfg = Path.Combine(tmp.Path, "in", "ItemsAdder", "contents", "ns", "configs");
        Directory.CreateDirectory(cfg);
        File.WriteAllText(Path.Combine(cfg, "i.yml"), "info:\n  namespace: ns\nitems:\n  icon:\n    resource:\n      material: PAPER\n      generate: false\n      model_id: 10\n      model_path: icon\n");
        string input = Path.Combine(tmp.Path, "in"), output = Path.Combine(tmp.Path, "out");
        var nexo = Convert.Run(input, output).OutputNexo;
        Put(nexo, Rel, "icon:\n  material: PAPER\n  Pack:\n    model: ns:icon\n    custom_model_data: 10\n");
        Put(nexo, Def, "{\"model\":{\"type\":\"minecraft:model\",\"model\":\"minecraft:item/paper\"}}");
        var m = JsonNode.Parse(File.ReadAllText(OutputManifest.PathIn(nexo)))!;
        m["files"]![Rel]!["sha256"] = Sha(nexo, Rel);
        m["files"]![Def] = new JsonObject { ["sha256"] = Sha(nexo, Def), ["source"] = "app", ["fixes"] = new JsonArray("item.vanilla-definitions") };
        File.WriteAllText(OutputManifest.PathIn(nexo), m.ToJsonString());
        return (input, output, nexo);
    }
    private static void Put(string nexo, string rel, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(nexo, rel))!);
        File.WriteAllText(Path.Combine(nexo, rel), text);
    }
    private static string Sha(string nexo, string rel) => System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(nexo, rel))));

    [Fact]
    public void Skip_updates_unedited_files_and_drops_the_old_vanilla_definitions()
    {
        using var tmp = new TempDir();
        var (input, output, nexo) = OldOutput(tmp);
        Convert.Run(input, output);
        Assert.Null(Nodes.Get(YamlIO.Load(Path.Combine(nexo, Rel)), "icon", "Pack", "custom_model_data"));
        Assert.False(Directory.Exists(Path.Combine(nexo, "pack/assets/minecraft")));
    }

    [Fact]
    public void Files_of_another_source_are_brought_up_to_date_too()
    {
        using var tmp = new TempDir();
        var (_, output, nexo) = OldOutput(tmp);
        Convert.Run(TestPaths.Fixture("oraxen"), output);
        var y = YamlIO.Load(Path.Combine(nexo, Rel));
        Assert.Null(Nodes.Get(y, "icon", "Pack", "custom_model_data"));
        Assert.Equal("10", Nodes.Str(((List<object?>)Nodes.Get(y, "icon", "Components", "custom_model_data", "floats")!)[0]));
        Assert.False(File.Exists(Path.Combine(nexo, Def)));
        Assert.Contains("ItemsAdder", OutputManifest.Load(nexo)!.Files[Rel].SourcePath);
    }

    [Fact]
    public void Edited_files_stay_and_keep_the_definition_they_need()
    {
        using var tmp = new TempDir();
        var (input, output, nexo) = OldOutput(tmp);
        File.AppendAllText(Path.Combine(nexo, Rel), "# mine\n");
        Convert.Run(input, output);
        Assert.EndsWith("# mine\n", File.ReadAllText(Path.Combine(nexo, Rel)));
        Assert.True(File.Exists(Path.Combine(nexo, Def)));
    }

    [Fact]
    public void Cleaning_an_output_takes_only_unedited_app_files()
    {
        using var tmp = new TempDir();
        var (_, _, nexo) = OldOutput(tmp);
        File.AppendAllText(Path.Combine(nexo, Rel), "# mine\n");
        Put(nexo, "items/own.yml", "a: {}\n");
        var trash = OutputCleaner.MoveOut(nexo)!;
        Assert.Equal(new[] { Rel, "items/own.yml" }, Tree.Hashes(nexo, includeAppMetadata: true).Keys);
        Assert.True(File.Exists(Path.Combine(trash, Def)));
        Assert.Null(OutputCleaner.MoveOut(nexo));
    }
}

public class FixListTests
{
    [Fact]
    public void Every_fix_has_a_text_in_both_languages()
    {
        Assert.All(Fixups.Catalog().Select(f => f.Id).Concat(DiagText.ConverterFixes), id =>
        {
            Assert.True(DiagText.Has("fix." + id), id);
            Assert.Contains(DiagText.FixCategory(id), DiagText.FixCategories);
        });
        Assert.All(DiagText.FixCategories, c => Assert.True(DiagText.Has("fixcat." + c), c));
        Assert.All(PackSanitizer.AutoFixIds, id => Assert.Contains(id, Fixups.Catalog().Select(f => f.Id)));
    }
}
