using System.Text;
using NexoConverter.Core;

namespace NexoConverter.Oraxen;

/// <summary>
/// Standalone port of Nexo 1.19.1's <c>com.nexomc.nexo.converter.OraxenConverter#convert()</c>
/// (port of the Java app's oraxen/OraxenConverter.java).
/// <para><c>workDir</c> plays the role of <c>plugins/Nexo/converter/Oraxen</c>, <c>nexoFolder</c> of <c>plugins/Nexo</c>
/// (here an empty staging folder that the runner merges into the real output).</para>
/// <para>Settings: with FixKnownBugs, processSettings is applied to the Oraxen work copy (so the converted settings.yml /
/// sounds.yml end up in the output); in literal mode it is applied to nexoFolder like the plugin does, which only edits
/// files already existing there (none in a staging folder). The custom-armor type starts as COMPONENT and is only changed
/// by CustomArmor.type of the processed settings.yml; TRIMS enables the material rewrite.</para>
/// <para>App extras over the Java version: ConvertGlyphs=false drops glyph configs, ConvertRecipes=false drops recipe
/// configs (neither converted nor copied); cancellation and progress reporting.</para>
/// </summary>
public sealed class OraxenConverter : IConverter
{
    public string Name => "Oraxen";

    public bool Detect(string dir)
    {
        if (!Directory.Exists(dir)) return false;
        bool items = Directory.Exists(Path.Combine(dir, "items"));
        bool pack = Directory.Exists(Path.Combine(dir, "pack"));
        bool settings = File.Exists(Path.Combine(dir, "settings.yml"));
        bool glyphs = Directory.Exists(Path.Combine(dir, "glyphs"));
        bool mechanics = File.Exists(Path.Combine(dir, "mechanics.yml"));
        if (Directory.Exists(Path.Combine(dir, "contents"))) return false; // ItemsAdder layout
        return (items && (pack || settings || glyphs)) || (settings && mechanics && (pack || glyphs));
    }

    public void Convert(string workDir, string nexoFolder, ConvertOptions options, ILog log, CancellationToken ct)
        => new Run(workDir, nexoFolder, options, log, ct).Convert();

    /// <summary>Per-conversion state (the plugin keeps customArmorType in a static field).</summary>
    private sealed class Run
    {
        private static readonly UTF8Encoding StrictUtf8 = new(false, true);

        private readonly string _oraxen, _nexo;
        private readonly ConvertOptions _opt;
        private readonly ILog _log;
        private readonly CancellationToken _ct;
        private string _customArmorType = "COMPONENT";

        public Run(string oraxen, string nexo, ConvertOptions opt, ILog log, CancellationToken ct)
        {
            _oraxen = oraxen; _nexo = nexo; _opt = opt; _log = log; _ct = ct;
        }

        private string Display(string p) => "Oraxen/" + FileUtil.Rel(_oraxen, p);

        private void Progress(double f, string stage) => _log.Progress(f, stage);

        public void Convert()
        {
            if (!Directory.Exists(_oraxen) || FileUtil.IsEmptyDir(_oraxen)) return;
            _log.Info("Starting conversion of Oraxen-setup...");

            // (1) messages
            Progress(0.02, "messages");
            foreach (var f in FileUtil.ListYamlFiles(Path.Combine(_oraxen, "messages"), false))
            {
                _ct.ThrowIfCancellationRequested();
                try
                {
                    if (_opt.FixKnownBugs)
                        ReplaceTextStrict(f, "<gradient:#9055FF:#13E2DA>", "<gradient:#46C392:#7FC794>",
                            "/oraxen", "/nexo", "Oraxen", "Nexo", "/o", "/nexo", "oraxen", "nexo");
                    else
                        ReplaceTextStrict(f, "<gradient:#9055FF:#13E2DA>", "<gradient:#46C392:#7FC794>",
                            "Oraxen", "Nexo", "/o", "/nexo", "oraxen", "nexo");
                }
                catch (Exception e)
                {
                    _log.Error("Failed to convert message file " + Display(f), e);
                }
            }

            // (2) settings
            _ct.ThrowIfCancellationRequested();
            if (_opt.ConvertSettings)
            {
                Progress(0.05, "settings");
                ProcessSettings(_opt.FixKnownBugs ? _oraxen : _nexo);
            }
            else if (_opt.ConvertSounds)
            {
                // app extra: "Plugin settings" off must not take sounds.yml with it
                ProcessSounds(_opt.FixKnownBugs ? _oraxen : _nexo);
            }

            // (3) unconditional deletes in both folders
            foreach (var name in new[] { "sound.yml", "hud.yml", "gestures", "font.yml" })
            {
                DeleteQuietly(Path.Combine(_oraxen, name));
                DeleteQuietly(Path.Combine(_nexo, name));
            }

            // (4) items + recipes (top-level only)
            var recipesDir = Path.Combine(_oraxen, "recipes");
            if (_opt.ConvertItems)
            {
                var items = new OraxenItems(_log, _opt.FixKnownBugs, _customArmorType);
                var itemFiles = FileUtil.ListYamlFiles(Path.Combine(_oraxen, "items"), false);
                for (int i = 0; i < itemFiles.Count; i++)
                {
                    _ct.ThrowIfCancellationRequested();
                    var f = itemFiles[i];
                    var name = Path.GetFileName(f);
                    Progress(0.08 + 0.52 * i / itemFiles.Count, $"items {i + 1}/{itemFiles.Count}");
                    items.ProcessItemConfigs(f);
                    _log.Success("Finished converting item-config " + name);
                    var dest = Path.Combine(Path.GetDirectoryName(f)!, "oraxen_items", name);
                    try
                    {
                        if (File.Exists(dest) || Directory.Exists(dest))
                        {
                            _log.Error("Could not move " + Display(f) + " to items/oraxen_items/: target already exists");
                        }
                        else
                        {
                            FileUtil.CopyFile(f, dest, false);
                            File.Delete(f);
                        }
                    }
                    catch (Exception e)
                    {
                        _log.Error("Could not move " + Display(f) + " to items/oraxen_items/", e);
                    }
                }
                if (_opt.ConvertRecipes)
                {
                    Progress(0.6, "recipes");
                    foreach (var f in FileUtil.ListYamlFiles(recipesDir, false))
                    {
                        _ct.ThrowIfCancellationRequested();
                        try
                        {
                            if (ReadTextStrict(f).Length == 0) continue;
                        }
                        catch (Exception) { continue; }
                        items.ProcessRecipes(f);
                        _log.Success("Finished converting recipe-config " + Path.GetFileName(f));
                    }
                }
            }
            if (!_opt.ConvertRecipes) DeleteQuietly(recipesDir);

            // (5) glyphs (always in Nexo, recursive; skippable in the app)
            var glyphsDir = Path.Combine(_oraxen, "glyphs");
            if (_opt.ConvertGlyphs)
            {
                Progress(0.7, "glyphs");
                foreach (var f in FileUtil.ListYamlFiles(glyphsDir, true))
                {
                    _ct.ThrowIfCancellationRequested();
                    try
                    {
                        ProcessGlyph(f);
                    }
                    catch (Exception e)
                    {
                        _log.Error("Failed to relocate glyph-config " + Display(f), e);
                    }
                }
            }
            else DeleteQuietly(glyphsDir);

            // (6) resource pack
            _ct.ThrowIfCancellationRequested();
            if (_opt.ConvertResourcePack)
            {
                Progress(0.75, "pack");
                var pack = Path.Combine(_oraxen, "pack");
                ProcessPackFolder(pack);
                DeleteQuietly(Path.Combine(pack, "pack.mcmeta"));
                DeleteQuietly(Path.Combine(pack, "pack.png"));
                _log.Success("Finished converting Resourcepack folders");
            }

            // (7) copy into the (empty) staging Nexo folder; the runner merges it with the user's conflict policy
            _ct.ThrowIfCancellationRequested();
            Progress(0.9, "copy");
            Directory.CreateDirectory(_nexo);
            FileUtil.CopyRecursively(_oraxen, _nexo, overwrite: true);
            DeleteQuietly(_oraxen);
            Progress(1.0, "done");
            _log.Success("Finished conversion of Oraxen- to Nexo-setup!.");
        }

        private void DeleteQuietly(string p)
        {
            try { FileUtil.DeleteRecursively(p); }
            catch (Exception e) { _log.Warn("Could not delete " + p + ": " + e.Message); }
        }

        /// <summary>Java Files.readString: fails on malformed UTF-8 instead of substituting.</summary>
        private static string ReadTextStrict(string f)
        {
            var t = StrictUtf8.GetString(File.ReadAllBytes(f));
            return t.Length > 0 && t[0] == '﻿' ? t[1..] : t;
        }

        private static void ReplaceTextStrict(string f, params string[] pairs)
        {
            var t = ReadTextStrict(f);
            for (int i = 0; i + 1 < pairs.Length; i += 2) t = t.Replace(pairs[i], pairs[i + 1], StringComparison.Ordinal);
            FileUtil.WriteText(f, t);
        }

        // ------------------------------------------------------------------ §1 step 5 glyphs

        private void ProcessGlyph(string f)
        {
            var name = Path.GetFileName(f);
            var dest = Path.Combine(Path.GetDirectoryName(f)!, "oraxen_glyphs", name);
            switch (name)
            {
                case "required.yml":
                case "shifts.yml":
                    _log.Warn("Skipped " + Display(f) + " due to Nexo providing this");
                    if (File.Exists(dest)) File.Delete(dest);
                    break;
                case "interface.yml":
                    try
                    {
                        var y = YamlIO.Load(f);
                        y.Remove("menu_items");
                        YamlIO.Save(y, f);
                    }
                    catch (Exception e)
                    {
                        // Bukkit would load an empty config and wipe the file; keep it unchanged instead.
                        _log.Error("Failed to load " + name + " for parsing...", e);
                    }
                    CopyGlyph(f, dest);
                    break;
                default:
                    CopyGlyph(f, dest);
                    break;
            }
            if (File.Exists(f)) File.Delete(f);
        }

        private void CopyGlyph(string f, string dest)
        {
            if (File.Exists(dest) || Directory.Exists(dest))
            {
                _log.Error("Could not relocate " + Display(f) + ": " + Display(dest) + " already exists");
                return;
            }
            FileUtil.CopyFile(f, dest, false);
        }

        // ------------------------------------------------------------------ §5 pack

        private void ProcessPackFolder(string pack)
        {
            if (!Directory.Exists(pack)) return;
            try
            {
                var mc = Path.Combine(pack, "external_packs", "Oraxen", "assets", "minecraft");
                foreach (var p in WalkBottomUp(Path.Combine(pack, "textures", "required")))
                {
                    if (Path.GetFileName(p) == "menu_items.png")
                    {
                        if (File.Exists(p)) File.Delete(p);
                        else if (Directory.Exists(p)) Directory.Delete(p); // Files.deleteIfExists on a dir (fails if non-empty)
                        break;
                    }
                }
                foreach (var p in WalkBottomUp(Path.Combine(pack, "textures", "models", "armor")))
                {
                    if (Path.GetFileName(p).StartsWith("chainmail_", StringComparison.Ordinal)) continue;
                    if (Directory.Exists(p)) { if (FileUtil.IsEmptyDir(p)) Directory.Delete(p); }
                    else if (File.Exists(p)) File.Delete(p);
                }
                foreach (var name in new[] { "models", "textures", "sounds", "font", "lang" })
                {
                    _ct.ThrowIfCancellationRequested();
                    FileUtil.CopyRecursively(Path.Combine(pack, name), Path.Combine(mc, name));
                    FileUtil.DeleteRecursively(Path.Combine(pack, name));
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                _log.Warn(e.Message);
            }
        }

        /// <summary>Kotlin walkBottomUp: deepest entries first (then by path), directory itself last.</summary>
        private static List<string> WalkBottomUp(string dir)
        {
            var outp = new List<string>();
            if (File.Exists(dir)) { outp.Add(dir); return outp; }
            if (!Directory.Exists(dir)) return outp;
            outp.Add(dir);
            outp.AddRange(Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories));
            return outp.OrderByDescending(p => p.Count(c => c == Path.DirectorySeparatorChar))
                .ThenBy(p => p, StringComparer.Ordinal).ToList();
        }

        // ------------------------------------------------------------------ §2 settings

        private void ProcessSettings(string folder)
        {
            var settingsFile = Path.Combine(folder, "settings.yml");
            if (File.Exists(settingsFile))
            {
                YMap? root = null;
                try
                {
                    root = YamlIO.Load(settingsFile);
                }
                catch (Exception e)
                {
                    _log.Error("Failed to load settings.yml for parsing...", e);
                }
                if (root != null)
                {
                    try
                    {
                        root.Remove("CustomBlocks");
                        Nodes.Rename(root, "ConfigsTools", "ConfigTools");
                        var errorItem = OraxenItems.AsMap(Nodes.Get(root, "ConfigTools", "error_item"));
                        if (errorItem != null) Nodes.Rename(errorItem, "injectID", "injectId");
                        Nodes.Set(root, "atlas.nexomc.com", "Pack", "server", "polymath", "server");
                        Nodes.Set(root, "nexomc", "Pack", "server", "polymath", "secret");
                        var typeRaw = Nodes.Get(root, "CustomArmor", "type");
                        if (OraxenItems.Str(typeRaw) == "SHADER")
                        {
                            Nodes.Set(root, _customArmorType, "CustomArmor", "type");
                        }
                        else
                        {
                            var t = OraxenItems.Str(typeRaw);
                            _customArmorType = CustomArmorFromString(t ?? _customArmorType);
                        }
                        root.Remove("oraxen_inventory");
                        var pack = OraxenItems.AsMap(root["Pack"]);
                        if (pack != null)
                        {
                            pack.Remove("upload"); pack.Remove("receive"); pack.Remove("import"); pack.Remove("generation");
                        }
                        var prompt = Nodes.Get(root, "Pack", "dispatch", "prompt");
                        if (prompt != null)
                        {
                            var ps = OraxenItems.Str(prompt);
                            Nodes.Set(root, ps?.Replace("Oraxen", "Nexo", StringComparison.Ordinal), "Pack", "dispatch", "prompt");
                        }
                        YamlIO.Save(root, settingsFile);
                    }
                    catch (Exception e)
                    {
                        _log.Error("Failed to convert settings.yml", e);
                    }
                }
            }
            ProcessSounds(folder);
        }

        /// <summary>sound.yml -> sounds.yml (part of §2 settings).</summary>
        private void ProcessSounds(string folder)
        {
            var sound = Path.Combine(folder, "sound.yml");
            var sounds = Path.Combine(folder, "sounds.yml");
            if ((File.Exists(sound) || Directory.Exists(sound)) && !File.Exists(sounds) && !Directory.Exists(sounds))
            {
                try
                {
                    if (File.Exists(sound)) File.Move(sound, sounds);
                    else Directory.Move(sound, sounds);
                }
                catch (Exception) { /* File.renameTo fails silently */ }
            }
            if (File.Exists(sounds))
            {
                YMap? s = null;
                try
                {
                    s = YamlIO.Load(sounds);
                }
                catch (Exception e)
                {
                    _log.Error("Failed to load sounds.yml for parsing...", e);
                }
                if (s != null)
                {
                    try
                    {
                        var st = OraxenItems.AsMap(s["settings"]);
                        if (st != null) Nodes.Rename(st, "automatically_generate", "generate_sounds");
                        var soundMap = OraxenItems.AsMap(s["sounds"]);
                        if (soundMap != null)
                        {
                            foreach (var k in soundMap.Keys.ToList())
                            {
                                var n = k;
                                if (n.StartsWith("block.", StringComparison.Ordinal)) n = n["block.".Length..];
                                if (n.StartsWith("required.", StringComparison.Ordinal)) n = n["required.".Length..];
                                if (n.StartsWith("stone", StringComparison.Ordinal) || n.StartsWith("wood", StringComparison.Ordinal))
                                    soundMap.Remove(k);
                            }
                        }
                        YamlIO.Save(s, sounds);
                    }
                    catch (Exception e)
                    {
                        _log.Error("Failed to convert sounds.yml", e);
                    }
                }
            }
        }

        /// <summary>CustomArmorType.fromString for a target server &gt;= 1.21.2 (COMPONENT and TRIMS both supported).</summary>
        private string CustomArmorFromString(string t)
        {
            var up = t.ToUpperInvariant();
            if (up is "NONE" or "TRIMS" or "COMPONENT") return up;
            _log.Error("Invalid custom armor type: " + t);
            _log.Error("Defaulting to NONE.");
            return "NONE";
        }
    }
}
