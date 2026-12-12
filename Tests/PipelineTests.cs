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
        Assert.Equal(new[] { "prepare", "convert", "filter", "fixups", "sanitize", "merge", "manifest", "zip" }, ids);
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
