using System.Text.RegularExpressions;
using NexoConverter.Core;
using Xunit;

namespace NexoConverter.Tests;

/// <summary>Pack checker rules, server log analysis and the NixSCP site list.</summary>
public class DiagnosticsTests : IDisposable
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

    // ---------------------------------------------------------------------------------------------- texts

    [Fact]
    public void Every_rule_and_log_pattern_has_both_languages()
    {
        var codes = ValidationRules.All.Select(r => r.Code).ToList();
        Assert.Equal(codes.Count, codes.Distinct().Count());
        var fixIds = Fixups.Catalog().Select(c => c.Id).ToHashSet();
        foreach (var r in ValidationRules.All)
        {
            Assert.True(DiagText.Has(r.Code), r.Code);
            Assert.NotEqual(DiagText.Get("vi", r.Code), DiagText.Get("en", r.Code));
            if (r.FixupId != null) Assert.Contains(r.FixupId, fixIds);
        }
        foreach (var prof in NexoProfiles.All)
            foreach (var p in prof.Log.Patterns.Where(p => p.Severity != "skip"))
            {
                Assert.True(DiagText.Has("log." + p.Id), p.Id);
                _ = new Regex(p.Regex);
                Assert.All(p.Args, a => Assert.Contains("(?<" + a + ">", p.Regex));
                if (p.Fixup != null) Assert.Contains(p.Fixup, fixIds);
            }
    }

    // ---------------------------------------------------------------------------------------------- validator

    [Fact]
    public void Validator_reports_rule_codes_and_bilingual_messages()
    {
        Write("pack/assets/demo/models/item/a.json", """{"parent":"Item/Handheld","textures":{"layer0":"demo:item/missing"},"elements":[{"from":[0,0,0]}]}""");
        Write("pack/assets/demo/models/item/b.json", """{"textures":{"layer0":"demo:item/b"}}""");
        Write("pack/assets/demo/textures/item/b.png", "png");
        Write("pack/assets/demo/models/item/broken.json", "{ nope");
        Write("items/one.yml", "sword:\n  material: STONE\n  Pack:\n    model: demo:item/b\n");
        Write("items/two.yml", "sword:\n  material: STONE\n  Pack:\n    model: demo:item/nothere\n");

        var rep = PackValidator.Validate(Root, CancellationToken.None);
        var codes = rep.Issues.Select(i => i.Code).ToHashSet();
        Assert.Contains("model.parent-invalid", codes);
        Assert.Contains("model.texture-missing", codes);
        Assert.Contains("model.empty-elements", codes);
        Assert.Contains("json.invalid", codes);
        Assert.Contains("item.duplicate-id", codes);
        Assert.Contains("item.model-missing", codes);
        Assert.DoesNotContain("model.unreferenced", rep.Issues.Where(i => i.RelPath.EndsWith("b.json")).Select(i => i.Code));

        var dup = rep.Issues.Single(i => i.Code == "item.duplicate-id");
        Assert.Equal(IssueSeverity.Error, dup.Severity);
        Assert.Equal("sword: duplicate item id (also in items/one.yml); Nexo loads only one of them", dup.Message("en"));
        Assert.StartsWith("sword: id item bị trùng", dup.Message("vi"));
        Assert.True(rep.Issues.Single(i => i.Code == "model.empty-elements").Fixable);
        // errors first
        Assert.Equal(rep.Issues.OrderBy(i => i.Severity).Select(i => i.Severity), rep.Issues.Select(i => i.Severity));
    }

    // ---------------------------------------------------------------------------------------------- log analyzer

    /// <summary>A Nexo folder whose manifest says the app made demo_set's sword model and items/demo.yml.</summary>
    private string MakeOutput()
    {
        var nexo = Path.Combine(Root, "Nexo");
        Write("Nexo/pack/external_packs/ItemsAdder/assets/demo_set/models/sword.json", "{}");
        Write("Nexo/items/demo.yml", "demo_chestplate:\n  material: STONE\n");
        Write("Nexo/" + OutputManifest.RelPath, """
            {
              "format": 1, "generator": "test", "updated": "2026-12-12T00:00:00Z",
              "files": {
                "items/demo.yml": { "sha256": "", "source": "ItemsAdder", "run": "", "ids": ["demo_chestplate", "demo_boots"] },
                "pack/external_packs/ItemsAdder/assets/demo_set/models/sword.json": { "sha256": "", "source": "ItemsAdder", "run": "" }
              }
            }
            """);
        return nexo;
    }

    private static readonly string[] SampleLog =
    {
        "[20:00:00] [Server thread/INFO]: [Nexo] Enabling Nexo v1.19.1",
        "[20:00:01] [Server thread/INFO]: Nexo | Model demo_set:sword is trying to use texture demo_set:before_reload.png, but it does not exist within Nexo's ResourcePacks",
        "[20:10:00] [Server thread/INFO]: Player issued server command: /nexo reload all",
        "[20:10:01] [Worker/INFO]: Nexo | Importing external-pack ItemsAdder...",
        "[20:10:01] [Worker/INFO]: Nexo | Item demo_chestplate does not have an equippable-component set.",
        "[20:10:01] [Worker/INFO]: Nexo | Configured Components.equippable.model to nexo:demo for demo_chestplate",
        "[20:10:01] [Worker/INFO]: Nexo | Item demo_boots does not have an equippable-component configured properly.",
        "[20:10:01] [Worker/INFO]: Nexo | Custom Armor will not work unless an equippable-component is set.",
        "[20:10:01] [Worker/INFO]: Nexo | Validating ResourcePack files...",
        "[20:10:01] [Worker/INFO]: Nexo | Model demo_set:sword is trying to use texture demo_set:blade.png, but it does not exist within Nexo's ResourcePacks",
        "[20:10:01] [Worker/INFO]: Nexo | Model demo_set:sword is trying to use texture demo_set:blade.png, but it does not exist within Nexo's ResourcePacks",
        "[20:10:01] [Worker/INFO]: Nexo | Model demo_set:old_armor is trying to use texture demo_set:old_layer_1.png, but it does not exist within Nexo's ResourcePacks",
        "[20:10:01] [Worker/INFO]: Nexo | Model someone_else:hat is trying to use texture someone_else:hat.png, but it does not exist within Nexo's ResourcePacks",
        "[20:10:01] [Worker/INFO]: Nexo | Atlas minecraft:blocks is trying to use texture minecraft:block/missingno.png, but it does not exist within Nexo's ResourcePacks",
        "[20:10:02] [Server thread/ERROR]: Error loading plugins\\Nexo\\items\\demo.yml",
        "java.lang.IllegalStateException: bad value",
        "\tat com.nexomc.nexo.items.ItemParser.parse(ItemParser.kt:42)",
        "[20:10:03] [Server thread/INFO]: Nexo | Papers block-updates.disable-noteblock-updates is not enabled.",
    };

    [Fact]
    public void Log_is_cut_at_the_last_reload_and_sorted_by_manifest()
    {
        var rep = LogAnalyzer.Analyze(SampleLog, new LogAnalyzer.Options { NexoDir = MakeOutput() });
        Assert.True(rep.HasManifest);
        Assert.Equal(3, rep.StartLine);
        Assert.DoesNotContain(rep.Entries, e => e.Message.Contains("before_reload"));

        var sword = rep.Entries.Single(e => e.Args.Contains("demo_set:blade"));
        Assert.Equal(LogOrigin.App, sword.Origin);
        Assert.Equal(IssueSeverity.Error, sword.Severity);
        Assert.Equal(2, sword.Count);
        Assert.Equal("pack/external_packs/ItemsAdder/assets/demo_set/models/sword.json", sword.File);
        Assert.NotNull(sword.LocalPath);
        Assert.Equal("log.hint.fixup", sword.HintKey);

        var old = rep.Entries.Single(e => e.Args.Contains("demo_set:old_armor"));
        Assert.Equal(LogOrigin.Stale, old.Origin);
        Assert.Equal("pack/external_packs/ItemsAdder/assets/demo_set/models/old_armor.json", old.File);
        Assert.Contains("old_armor.json", old.Hint("en"));

        Assert.Equal(LogOrigin.Other, rep.Entries.Single(e => e.Args.Contains("someone_else:hat")).Origin);
        var atlas = rep.Entries.Single(e => e.PatternId == "atlas-missing-texture");
        Assert.Equal(LogOrigin.Other, atlas.Origin);
        Assert.False(atlas.IsProblem);

        var auto = rep.Entries.Single(e => e.PatternId == "item-no-equippable");
        Assert.Equal(LogOrigin.App, auto.Origin);
        Assert.Equal(IssueSeverity.Info, auto.Severity);
        Assert.False(auto.IsProblem);
        var boots = rep.Entries.Single(e => e.PatternId == "item-equippable-invalid");
        Assert.Equal(LogOrigin.App, boots.Origin);
        Assert.Equal("items/demo.yml", boots.File);

        var generic = rep.Entries.Single(e => e.PatternId == "generic");
        Assert.Equal(LogOrigin.App, generic.Origin);
        Assert.Equal("items/demo.yml", generic.File);
        Assert.Equal(2, generic.Stack.Count);

        Assert.DoesNotContain(rep.Entries, e => e.Message.Contains("Custom Armor will not work") || e.Message.Contains("block-updates"));
        Assert.Equal(4, rep.AppProblems.Count()); // sword, old_armor, demo_boots, demo.yml
        // app first, then stale, then ignored
        Assert.Equal(rep.Entries.OrderBy(e => e.Origin).Select(e => e.Origin), rep.Entries.Select(e => e.Origin));
    }

    [Fact]
    public void Log_starts_at_the_first_line_of_a_reload_all_burst()
    {
        var lines = new[]
        {
            "[00:38:58] [Worker/INFO]: Nexo | Model demo_set:sword is trying to use texture demo_set:old.png, but it does not exist within Nexo's ResourcePacks",
            "[00:39:09] [Worker/INFO]: Nexo | ResourcePack uploaded: https://example.invalid/x.zip",
            "[00:40:34] [Server thread/INFO]: Someone left the game",
            "[21:12:02] [Server thread/INFO]: Nexo | Successfully reloaded dialogs",
            "[21:12:03] [Server thread/INFO]: Nexo | Item demo_boots does not have an equippable-component configured properly.",
            "[21:12:03] [Server thread/INFO]: Nexo | Successfully reloaded items",
            "[21:12:04] [Server thread/INFO]: Nexo | Successfully reloaded recipes",
            "[21:12:06] [Worker/INFO]: Nexo | Atlas minecraft:blocks is trying to use texture minecraft:block/missingno.png, but it does not exist within Nexo's ResourcePacks",
        };
        var rep = LogAnalyzer.Analyze(lines, new LogAnalyzer.Options { NexoDir = MakeOutput() });
        Assert.Equal(4, rep.StartLine);
        Assert.Equal("Successfully reloaded dialogs", rep.StartText);
        Assert.Contains(rep.Entries, e => e.PatternId == "item-equippable-invalid");
        Assert.DoesNotContain(rep.Entries, e => e.Args.Contains("demo_set:old"));
    }

    [Fact]
    public void Log_without_manifest_or_anchor_reads_everything_as_not_from_the_app()
    {
        var lines = SampleLog.Skip(3).ToArray(); // no enable / reload line
        var rep = LogAnalyzer.Analyze(lines);
        Assert.False(rep.HasManifest);
        Assert.Equal(1, rep.StartLine);
        Assert.All(rep.Entries, e => Assert.Equal(LogOrigin.Other, e.Origin));
        Assert.Empty(rep.AppProblems);
    }

    [Fact]
    public void Log_reads_console_format_and_whole_log_option()
    {
        var lines = new[]
        {
            "[04:22:11 INFO]: Nexo | Model demo_set:sword is trying to use texture demo_set:x.png, but it does not exist within Nexo's ResourcePacks",
            "[04:22:12 INFO]: [Nexo] Enabling Nexo v1.19.1",
            "[04:22:13 WARN]: Nexo | Failed to deserialize items/demo.yml",
        };
        var nexo = MakeOutput();
        var cut = LogAnalyzer.Analyze(lines, new LogAnalyzer.Options { NexoDir = nexo });
        var e = Assert.Single(cut.Entries);
        Assert.Equal("failed-deserialize", e.PatternId);
        Assert.Equal("04:22:13", e.Time);
        Assert.Equal(LogOrigin.App, e.Origin);
        Assert.Equal("Nexo failed to read: items/demo.yml", e.Text("en"));

        var all = LogAnalyzer.Analyze(lines, new LogAnalyzer.Options { NexoDir = nexo, WholeLog = true });
        Assert.Equal(2, all.Entries.Count);
    }

    // ---------------------------------------------------------------------------------------------- upload

    [Fact]
    public void ConverterYml_merge_keeps_server_comments_and_adds_ids()
    {
        Write("converter.yml", "itemsadderConverter:\n  changedItemIds:\n    a: b\n    c: d\n");
        var local = Path.Combine(Root, "converter.yml");
        var (text, n) = ConverterYmlMerger.Merge("# remote comment\nitemsadderConverter:\n  # keep me\n  changedItemIds: {}\n  other: true\n", local);
        Assert.Equal(2, n);
        Assert.Contains("# remote comment", text);
        Assert.Contains("# keep me", text);
        var ids = Nodes.Map(YamlIO.Parse(text), "itemsadderConverter", "changedItemIds")!;
        Assert.Equal("b", Nodes.Str(ids["a"]));
        Assert.Equal("d", Nodes.Str(ids["c"]));
        var (same, n2) = ConverterYmlMerger.Merge(text, local);
        Assert.Equal(0, n2);
        Assert.Equal(text, same);
    }

    [Fact]
    public void ConverterYml_merge_keeps_existing_values()
    {
        Write("converter.yml", "itemsadderConverter:\n  changedItemIds:\n    a: new\n    c: d\n");
        var local = Path.Combine(Root, "converter.yml");
        var (text, n) = ConverterYmlMerger.Merge("# mine\nitemsadderConverter:\n  changedItemIds:\n    a: old\n", local);
        Assert.Equal(1, n);
        Assert.StartsWith("# mine\n", text);
        var ids = Nodes.Map(YamlIO.Parse(text), "itemsadderConverter", "changedItemIds")!;
        Assert.Equal("old", Nodes.Str(ids["a"]));
        Assert.Equal("d", Nodes.Str(ids["c"]));
    }

    [Fact]
    public void Upload_list_leaves_out_app_metadata()
    {
        var nexo = MakeOutput();
        var files = ServerUpload.ListFiles(nexo).Select(f => f.Rel).ToList();
        Assert.Contains("items/demo.yml", files);
        Assert.DoesNotContain(files, f => f.StartsWith(OutputManifest.Folder));
    }

    [Theory]
    [InlineData("C:/Program Files/Git/plugins/Nexo")]
    [InlineData("plugins/Nexo")]
    [InlineData("\\plugins\\Nexo")]
    public void Upload_rejects_non_posix_server_paths(string remote) =>
        Assert.Throws<ArgumentException>(() => ServerUpload.CheckRemotePath(remote));

    [Fact]
    public Task Upload_rejects_an_empty_server_folder() =>
        Assert.ThrowsAsync<ArgumentException>(() => ServerUpload.UploadFileAsync(new NixScpClient("missing.exe"), "site", "x.yml", "items/x.yml", "", false, default));

    // ---------------------------------------------------------------------------------------------- NixSCP

    [Fact]
    public void NixScp_site_list_uses_the_real_schema()
    {
        var sites = NixScpClient.ParseSites("""
            [{"approval":"ask","host":"mc.example.net","kind":"sftp","name":"srv1","permissions":["get","put"],"port":2022,"user":"u.1"},
             {"approval":null,"host":"h2","kind":"sftp","name":"srv2","permissions":{"get":true,"put":false,"cmd":true},"port":"22","user":"x"}]
            """);
        Assert.Equal(2, sites.Count);
        Assert.Equal(new NixSite("srv1", "mc.example.net", "get, put", "sftp", 2022, "u.1", "ask"), sites[0]);
        Assert.Equal("get, cmd", sites[1].Permissions);
        Assert.Equal(22, sites[1].Port);
        Assert.Equal("", sites[1].Approval);
    }

    // ------------------------------------------------------------------------------------- client check

    [Fact]
    public void Client_check_finds_what_the_client_lacks()
    {
        string Zip(string name, params (string Path, string Text)[] files)
        {
            var p = Path.Combine(Root, name);
            using var z = System.IO.Compression.ZipFile.Open(p, System.IO.Compression.ZipArchiveMode.Create);
            foreach (var (path, text) in files)
                using (var w = new StreamWriter(z.CreateEntry(path).Open())) w.Write(text);
            return p;
        }
        var jar = Zip("client.jar",
            ("assets/minecraft/models/item/iron_sword.json", "{}"),
            ("assets/minecraft/textures/item/apple.png", "png"),
            ("assets/minecraft/items/shield.json", "{\"model\":{\"type\":\"minecraft:special\",\"base\":\"minecraft:item/iron_sword\",\"transformation\":{\"scale\":[1,-1,-1]}}}"));
        var pack = Zip("pack.zip",
            ("pack.mcmeta", "{\"pack\":{},\"overlays\":{\"entries\":[{\"formats\":[1,99],\"directory\":\"ov\"}]}}"),
            ("ov/assets/x/models/in_overlay.json", "{}"),
            ("assets/minecraft/items/iron_sword.json", "{\"model\":{\"type\":\"range_dispatch\",\"entries\":[{\"model\":{\"type\":\"model\",\"model\":\"x:in_overlay\"}}],\"fallback\":{\"type\":\"model\",\"model\":\"iron_sword\"}}}"),
            ("assets/minecraft/items/shield.json", "{\"model\":{\"type\":\"special\",\"base\":\"item/iron_sword\"}}"),
            ("assets/x/models/a.json", "{\"parent\":\"pixelmonpack\",\"textures\":{\"0\":\"x:gone\",\"1\":\"#0\",\"2\":\"item/apple\"}}"),
            ("assets/x/font/f.json", "{\"providers\":[{\"type\":\"bitmap\",\"file\":\"item/filled_map_markings.png\",\"chars\":[\"a\"]},{\"type\":\"bitmap\",\"file\":\"item/apple.png\",\"chars\":[\"b\"]}]}"));
        var rep = ClientPackCheck.Check(pack, jar);
        string[] Codes(string code) => rep.Issues.Where(i => i.Code == code).Select(i => string.Join(" ", i.Args)).ToArray();
        Assert.Equal(new[] { "iron_sword", "pixelmonpack" }, Codes("client.model-missing").OrderBy(s => s).ToArray());
        Assert.Equal(new[] { "0 x:gone" }, Codes("client.texture-missing"));
        Assert.Equal(new[] { "item/filled_map_markings.png" }, Codes("client.font-texture-missing"));
        Assert.Equal(new[] { "transformation, scale" }, Codes("client.item-fields-lost"));
    }
}
