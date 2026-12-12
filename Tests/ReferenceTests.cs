using NexoConverter.Core;
using Xunit;

namespace NexoConverter.Tests;

public class ProfileTests
{
    [Fact]
    public void Built_in_profile_is_1_19_1_and_lists_every_fixup()
    {
        var p = NexoProfiles.BuiltIn;
        Assert.Equal("1.19.1", p.NexoVersion);
        Assert.Matches("^[0-9a-f]{64}$", p.ConverterFingerprintSha256);
        Assert.Equal(Fixups.Catalog().Select(c => c.Id).OrderBy(x => x), p.Fixups.OrderBy(x => x));
        Assert.All(p.KnownDifferences, id => Assert.Contains(id, ReferenceComparer.KnownDifferenceIds));
        Assert.False(string.IsNullOrEmpty(p.Reference.PaperVersion));
    }

    [Theory]
    [InlineData("1.19.1", 1, 19, 1)]
    [InlineData("1.20", 1, 20, 0)]
    [InlineData("1.20.0-SNAPSHOT", 1, 20, 0)]
    [InlineData("2.0.1+build.5", 2, 0, 1)]
    public void Versions_parse(string s, int a, int b, int c) => Assert.Equal(new Version(a, b, c), NexoProfiles.ParseVersion(s));

    [Fact]
    public void Unknown_fingerprint_falls_back_to_the_nearest_older_profile()
    {
        var fake = new NexoJarInfo { Version = "9.9.9", ConverterClasses = new() { "Other.class" } };
        var (p, m) = NexoProfiles.Match(fake);
        Assert.Equal(ProfileMatch.Nearest, m);
        Assert.Equal(NexoProfiles.All[^1], p);
        Assert.False(fake.ConverterUnchanged);
    }

    [Fact]
    public void Profile_limits_the_fixups_that_run()
    {
        using var tmp = new TempDir();
        var profile = new NexoVersionProfile { NexoVersion = "0.0.1", Fixups = new() { "model.empty-elements" } };
        var r = Convert.Run(TestPaths.Fixture("itemsadder"), tmp.Path, new ConvertOptions { Profile = profile });
        Assert.NotEmpty(r.Fixes);
        Assert.All(r.Fixes, f => Assert.Equal("model.empty-elements", f.FixId));
    }
}

public class ReferenceComparerTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private string App => Path.Combine(_tmp.Path, "app");
    private string Ref => Path.Combine(_tmp.Path, "ref");
    public void Dispose() => _tmp.Dispose();

    private static void Put(string root, string rel, string text)
    {
        var p = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
    }

    private List<ReferenceDiff> Compare(string log = "") => ReferenceComparer.Compare(App, Ref, log, NexoProfiles.BuiltIn);
    private ReferenceDiff Of(List<ReferenceDiff> d, string rel) => d.Single(x => x.Path == rel);

    [Fact]
    public void Identical_files_are_same_and_app_metadata_is_ignored()
    {
        Put(App, "items/a.yml", "x: 1\n");
        Put(Ref, "items/a.yml", "x: 1\n");
        Put(App, ".nexoconverter/manifest.json", "{}");
        var d = Compare();
        Assert.Equal(ReferenceDiffKind.Same, Assert.Single(d).Kind);
    }

    [Fact]
    public void Converter_yml_merged_into_defaults_is_known()
    {
        Put(App, "converter.yml", "itemsadderConverter:\n  changedItemIds:\n    ns:a: b\n");
        Put(Ref, "converter.yml", "oraxenConverter:\n  convertItems: true\nitemsadderConverter:\n  # comment\n  changedItemIds:\n    ns:a: b\n");
        Assert.Equal(new ReferenceDiff("converter.yml", ReferenceDiffKind.Known, "converter-yml-merged"), Of(Compare(), "converter.yml"));
    }

    [Fact]
    public void Converter_yml_with_other_ids_is_a_real_difference()
    {
        Put(App, "converter.yml", "itemsadderConverter:\n  changedItemIds:\n    ns:a: b\n");
        Put(Ref, "converter.yml", "itemsadderConverter:\n  changedItemIds:\n    ns:a: c\n");
        Assert.Equal(ReferenceDiffKind.Different, Of(Compare(), "converter.yml").Kind);
    }

    [Fact]
    public void Nexo_own_files_only_on_the_server_are_known_but_converter_output_is_not()
    {
        Put(Ref, "sounds.yml", "sounds: []\n");
        Put(Ref, "items/oraxen_items/extra.yml", "x: 1\n");
        var d = Compare();
        Assert.Equal(ReferenceDiffKind.Known, Of(d, "sounds.yml").Kind);
        Assert.Equal(ReferenceDiffKind.OnlyReference, Of(d, "items/oraxen_items/extra.yml").Kind);
    }

    [Fact]
    public void File_nexo_skipped_because_it_exists_is_known()
    {
        Put(App, "settings.yml", "debug: true\n");
        Put(Ref, "settings.yml", "Plugin:\n  language: english\n");
        Put(App, "mechanics.yml", "a: 1\n");
        var log = @"[20:29:47] [Server thread/INFO]: Nexo | Skipping copying of plugins\Nexo\converter\Oraxen\settings.yml as it already exists...";
        var d = Compare(log);
        Assert.Equal("skipped-existing", Of(d, "settings.yml").Reason);
        Assert.Equal(ReferenceDiffKind.OnlyApp, Of(d, "mechanics.yml").Kind);
    }

    [Fact]
    public void Load_time_item_rewrite_is_known_but_a_changed_value_is_not()
    {
        Put(App, "items/a.yml", "sword:\n  material: IRON_SWORD\n  Pack:\n    textures:\n    - ns/sword\n    - ns/sword\n    model: ns:sword\n");
        Put(Ref, "items/a.yml", "sword:\n  material: IRON_SWORD\n  Pack:\n    model: ns:sword\n    texture: ns/sword\n");
        Put(App, "items/b.yml", "axe:\n  material: IRON_AXE\n");
        Put(Ref, "items/b.yml", "axe:\n  material: GOLDEN_AXE\n");
        var d = Compare();
        Assert.Equal("load-time-item-rewrite", Of(d, "items/a.yml").Reason);
        Assert.Equal(ReferenceDiffKind.Different, Of(d, "items/b.yml").Kind);
    }

    [Fact]
    public void Known_differences_not_in_the_profile_are_problems()
    {
        Put(Ref, "sounds.yml", "sounds: []\n");
        var strict = new NexoVersionProfile { NexoVersion = "x" };
        Assert.True(ReferenceComparer.Compare(App, Ref, "", strict).Single().IsProblem);
    }

    [Fact]
    public void Server_caches_are_not_converter_output()
    {
        Assert.True(NexoReferenceServer.IsServerCache("pack/.deobfCachedPacks/x.zip"));
        Assert.True(NexoReferenceServer.IsServerCache("converter/ItemsAdder/contents/a.yml"));
        Assert.False(NexoReferenceServer.IsServerCache("pack/external_packs/ItemsAdder/pack.mcmeta"));
    }

    [Fact]
    public async Task Reference_check_refuses_without_eula()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => ReferenceCheck.RunAsync(new ReferenceCheck.Options
        {
            Input = TestPaths.Fixture("itemsadder"), NexoJar = "none.jar", ReferenceDir = _tmp.Path, EulaAccepted = false,
        }, Convert.AllConverters(), new ListLog(), CancellationToken.None));
        Assert.Contains("EULA", ex.Message);
        Assert.False(File.Exists(Path.Combine(_tmp.Path, "eula.txt")));
    }
}
