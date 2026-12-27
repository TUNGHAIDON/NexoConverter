using System.IO.Compression;
using NexoConverter.Core;
using Xunit;

namespace NexoConverter.Tests;

public class MobPackTests
{
    private static void Put(string root, string rel, string text)
    {
        var p = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
    }

    private static async Task<(string Out, ListLog Log)> Install(TempDir tmp, string input)
    {
        var log = new ListLog();
        var plugins = Path.Combine(tmp.Path, "plugins");
        using (var scan = MobPacks.Scan(input, log, default))
        {
            await MobPacks.InstallAsync(new LocalNexoTarget(plugins), "Nexo", scan, scan.Packs, new ConvertOptions(), log, default);
            scan.Dispose();
            Assert.False(Directory.Exists(scan.Temp));
        }
        return (plugins, log);
    }

    private static string[] Files(string dir) =>
        Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/')).OrderBy(f => f, StringComparer.Ordinal).ToArray();

    [Fact]
    public async Task Every_layout_lands_in_its_own_pack_folder()
    {
        using var tmp = new TempDir();
        var src = Path.Combine(tmp.Path, "in");
        Put(src, "Flat/MythicMobs/mobs/a.yml", "wolf_boss:\n  Type: WOLF\n");                    // lower case, base folders
        Put(src, "Flat/ModelEngine/blueprints/sub/wolf.bbmodel", "{1}");
        Put(src, "Flat/ModelEngine/resource pack/assets/modelengine/models/x.json", "{}");        // generated
        Put(src, "Ready/MythicMobs/Packs/Ice/Mobs/b.yml", "ice_golem:\n  Type: ZOMBIE\n");
        Put(src, "Ready/MythicMobs/Packs/Ice/packinfo.yml", "Name: Ice\n");
        Put(src, "Boss/Drag & drop/plugins/MythicMobs/Mobs/c.yml", "dragon:\n  Type: PIG\n");
        Put(src, "Boss/Models/dragon.bbmodel", "{2}");
        var (dir, log) = await Install(tmp, src);
        Assert.Equal(new[]
        {
            "ModelEngine/blueprints/Boss/dragon.bbmodel", "ModelEngine/blueprints/sub/wolf.bbmodel",
            "MythicMobs/Packs/Boss/Mobs/c.yml", "MythicMobs/Packs/Boss/packinfo.yml",
            "MythicMobs/Packs/Flat/Mobs/a.yml", "MythicMobs/Packs/Flat/packinfo.yml",
            "MythicMobs/Packs/Ice/Mobs/b.yml", "MythicMobs/Packs/Ice/packinfo.yml",
        }, Files(dir));
        Assert.Equal("Name: Ice\n", File.ReadAllText(Path.Combine(dir, "MythicMobs/Packs/Ice/packinfo.yml")));
        Assert.StartsWith("Name: 'Flat'\n", File.ReadAllText(Path.Combine(dir, "MythicMobs/Packs/Flat/packinfo.yml")));
        Assert.Contains(log.Lines, l => l.Message == "Flat: /mm mobs spawn wolf_boss");
    }

    [Fact]
    public async Task The_same_pack_as_zip_and_folder_is_taken_once_and_inner_archives_are_opened()
    {
        using var tmp = new TempDir();
        var src = Path.Combine(tmp.Path, "in");
        Put(src, "Fire/MythicMobs/Mobs/a.yml", "fire:\n  Type: PIG\n");
        Put(tmp.Path, "models/fire.bbmodel", "{}");
        ZipFile.CreateFromDirectory(Path.Combine(tmp.Path, "models"), Path.Combine(src, "Fire", "models.zip"));
        ZipFile.CreateFromDirectory(Path.Combine(src, "Fire"), Path.Combine(src, "Fire v1.zip"));
        var (dir, log) = await Install(tmp, src);
        Assert.Equal(new[] { "ModelEngine/blueprints/Fire/fire.bbmodel", "MythicMobs/Packs/Fire/Mobs/a.yml", "MythicMobs/Packs/Fire/packinfo.yml" }, Files(dir));
        Assert.Contains(log.Lines, l => l.Message.StartsWith("Fire v1: copy of a pack"));
    }

    [Fact]
    public async Task Own_assets_go_to_an_external_pack_without_what_modelengine_generated()
    {
        using var tmp = new TempDir();
        var src = Path.Combine(tmp.Path, "Dark");
        Put(src, "MythicMobs/Items/i.yml", "horn:\n  Id: scute\n  Model: 5\nscute_soup:\n  Id: STONE\n");
        Put(src, "MythicMobs/Mobs/m.yml", "boar:\n  Type: PIG\n");
        Put(src, "resourcepack/pack.mcmeta", "{\"pack\":{\"pack_format\":46,\"description\":\"\"}}");
        Put(src, "resourcepack/assets/dark/sounds.json", "{}");
        Put(src, "resourcepack/assets/modelengine/models/x.json", "{}");
        Put(src, "resourcepack/assets/minecraft/models/item/leather_horse_armor.json", "{}");
        Put(src, "resourcepack/assets/dark/models/horn.json", "{\"parent\":\"item/generated\"}");
        Put(src, "resourcepack/assets/minecraft/models/item/scute.json",
            "{\"parent\":\"item/generated\",\"textures\":{\"layer0\":\"item/scute\"},\"overrides\":[{\"predicate\":{\"custom_model_data\":5},\"model\":\"dark:horn\"}]}");
        var (dir, _) = await Install(tmp, src);
        var pack = Files(Path.Combine(dir, "Nexo", "pack", "external_packs", "dark"));
        Assert.Contains("assets/dark/sounds.json", pack);
        Assert.Contains("assets/minecraft/models/item/turtle_scute.json", pack);
        Assert.DoesNotContain(pack, f => f.Contains("modelengine") || f.Contains("leather_horse_armor") || f.EndsWith("/scute.json"));
        // Minecraft 1.20.5 renamed the material; other ids stay
        Assert.Equal("horn:\n  Id: TURTLE_SCUTE\n  Model: 5\nscute_soup:\n  Id: STONE\n", File.ReadAllText(Path.Combine(dir, "MythicMobs/Packs/Dark/Items/i.yml")));
        Assert.DoesNotContain(Files(dir), f => f.Contains(".nexoconverter"));
    }

    [Fact]
    public async Task Files_already_on_the_server_with_other_content_are_kept()
    {
        using var tmp = new TempDir();
        var src = Path.Combine(tmp.Path, "Wolf");
        Put(src, "MythicMobs/Mobs/a.yml", "wolf:\n  Health: 10\n");
        Put(src, "ModelEngine/blueprints/wolf.bbmodel", "new");
        // this server has the pack in lower-case packs/ already, with the user's own edit
        Put(tmp.Path, "plugins/MythicMobs/packs/Wolf/packinfo.yml", "Name: Wolf\n");
        Put(tmp.Path, "plugins/MythicMobs/packs/Wolf/Mobs/a.yml", "wolf:\n  Health: 500\n");
        Put(tmp.Path, "plugins/ModelEngine/blueprints/Wolf/wolf.bbmodel", "old");
        var (dir, log) = await Install(tmp, src);
        Assert.Contains("500", File.ReadAllText(Path.Combine(dir, "MythicMobs/packs/Wolf/Mobs/a.yml")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(dir, "ModelEngine/blueprints/Wolf/wolf.bbmodel")));
        Assert.Equal(2, log.Lines.Count(l => l.Level == LogLevel.Warn && l.Message.Contains("kept (delete it first")));
    }

    [Fact]
    public async Task Clashes_and_missing_models_are_reported()
    {
        using var tmp = new TempDir();
        var src = Path.Combine(tmp.Path, "in");
        foreach (var p in new[] { "A", "B" })
        {
            Put(src, p + "/MythicMobs/Mobs/m.yml", $"mob_{p}:\n  Type: PIG\n  Skills:\n  - model{{mid=ghost_{p}}} @self ~onSpawn\n  # - model{{mid=unused}}\n  - state{{mid=mob_{p};s=walk}}\n");
            Put(src, p + "/pack/assets/x/models/i.json", "{\"parent\":\"item/generated\"}");
            Put(src, p + "/pack/assets/minecraft/models/item/ink_sac.json", "{\"parent\":\"item/generated\",\"overrides\":[{\"predicate\":{\"custom_model_data\":7},\"model\":\"x:i\"}]}");
        }
        var (_, log) = await Install(tmp, src);
        Assert.Contains(log.Lines, l => l.Message.StartsWith("b and a both use custom_model_data 7 of ink_sac"));
        Assert.Contains(log.Lines, l => l.Message.Contains("no .bbmodel in the pack for ghost_A ("));
    }

    [Fact]
    public async Task Everything_mythicmobs_reads_is_taken()
    {
        using var tmp = new TempDir();
        Put(tmp.Path, "Boss/MythicMobs/mobs/a.yml", "a:\n  Type: PIG\n");
        Put(tmp.Path, "Boss/MythicMobs/archetypes/t.yml", "t: {}\n");
        Put(tmp.Path, "Boss/MythicMobs/stats.yml", "S: {}\n");
        Put(tmp.Path, "Boss/MythicMobs/config.yml", "x: 1\n");   // the author's own server settings
        var (plugins, _) = await Install(tmp, Path.Combine(tmp.Path, "Boss"));
        Assert.Equal(new[] { "MythicMobs/Packs/Boss/Archetypes/t.yml", "MythicMobs/Packs/Boss/Mobs/a.yml", "MythicMobs/Packs/Boss/packinfo.yml", "MythicMobs/Packs/Boss/stats.yml" }, Files(plugins));
    }

    [Fact]
    public async Task Only_the_chosen_packs_are_installed()
    {
        using var tmp = new TempDir();
        Put(tmp.Path, "in/items/a.yml", "a: 1\n");   // a Nexo/Oraxen folder is no mob pack
        using (var none = MobPacks.Scan(Path.Combine(tmp.Path, "in"), new ListLog(), default)) Assert.Empty(none.Packs);
        Put(tmp.Path, "in/A/MythicMobs/Mobs/a.yml", "a:\n  Type: PIG\n");
        Put(tmp.Path, "in/B/MythicMobs/Mobs/b.yml", "b:\n  Type: PIG\n");
        using var scan = MobPacks.Scan(Path.Combine(tmp.Path, "in"), new ListLog(), default);
        Assert.Equal(new[] { "A", "B" }, scan.Packs.Select(p => p.Name));
        var r = await MobPacks.InstallAsync(new LocalNexoTarget(Path.Combine(tmp.Path, "plugins")), "Nexo", scan, scan.Packs.Where(p => p.Name == "B").ToList(), new ConvertOptions(), new ListLog(), default);
        Assert.Equal(new MobPacks.InstallResult(1, 0, 1, 2, 0, 0), r);
        Assert.Equal(new[] { "MythicMobs/Packs/B/Mobs/b.yml", "MythicMobs/Packs/B/packinfo.yml" }, Files(Path.Combine(tmp.Path, "plugins")));
    }
}
