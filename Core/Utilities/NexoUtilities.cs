using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NexoConverter.Core;

/// <summary>Where a utility installs to: a local Nexo folder or plugins/Nexo on the server (through NixSCP).</summary>
public interface INexoTarget
{
    string Describe { get; }
    /// <summary>Text of a file relative to the Nexo folder, or null when it does not exist.</summary>
    Task<string?> ReadTextAsync(string rel, CancellationToken ct);
    Task WriteTextAsync(string rel, string text, CancellationToken ct);
    Task PutFileAsync(string rel, string localFile, CancellationToken ct);
}

public sealed class LocalNexoTarget : INexoTarget
{
    public string Dir { get; }
    public LocalNexoTarget(string dir) => Dir = dir;
    public string Describe => Dir;
    private string P(string rel) => Path.Combine(Dir, rel.Replace('/', Path.DirectorySeparatorChar));
    public async Task<string?> ReadTextAsync(string rel, CancellationToken ct) => File.Exists(P(rel)) ? await File.ReadAllTextAsync(P(rel), ct) : null;
    public async Task WriteTextAsync(string rel, string text, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(P(rel))!);
        // a crash or full disk while writing must not leave half of the user's file
        var tmp = P(rel) + ".tmp";
        await File.WriteAllTextAsync(tmp, text, new UTF8Encoding(false), ct);
        File.Move(tmp, P(rel), true);
    }
    public Task PutFileAsync(string rel, string localFile, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(P(rel))!);
        File.Copy(localFile, P(rel), true);
        return Task.CompletedTask;
    }
}

public sealed class ServerNexoTarget : INexoTarget
{
    private readonly NixScpClient _nix;
    private readonly string _site, _remote, _temp;
    public ServerNexoTarget(NixScpClient nix, string site, string remoteNexo, string tempDir)
    {
        ServerUpload.CheckRemotePath(remoteNexo);
        _nix = nix; _site = site; _remote = remoteNexo.TrimEnd('/'); _temp = tempDir;
        Directory.CreateDirectory(_temp);
    }
    public string Describe => $"{_site}:{_remote}";
    private string R(string rel) => _remote + "/" + rel.TrimStart('/');

    public async Task<string?> ReadTextAsync(string rel, CancellationToken ct)
    {
        var local = Path.Combine(_temp, Guid.NewGuid().ToString("N") + ".txt");
        var r = await _nix.GetAsync(_site, R(rel), local, ct);
        // only a missing file is "none": any other failure must not let a caller replace the server's file
        if (!r.Ok && ServerUpload.IsNotFound(r.Message)) return null;
        if (!r.Ok || !File.Exists(local)) throw new InvalidOperationException($"nixscp --get {R(rel)}: {r.Message}");
        try { return await File.ReadAllTextAsync(local, ct); } finally { File.Delete(local); }
    }
    public async Task WriteTextAsync(string rel, string text, CancellationToken ct)
    {
        var local = Path.Combine(_temp, Guid.NewGuid().ToString("N") + ".txt");
        await File.WriteAllTextAsync(local, text, new UTF8Encoding(false), ct);
        try { await PutFileAsync(rel, local, ct); } finally { File.Delete(local); }
    }
    public async Task PutFileAsync(string rel, string localFile, CancellationToken ct)
    {
        var r = await _nix.PutAsync(_site, localFile, R(rel), ct);
        if (!r.Ok) throw new InvalidOperationException($"nixscp --put {R(rel)}: {r.Message}");
    }
}

/// <summary>
/// Extras of docs.nexomc.com: PackSquash (smaller pack), LobFile (pack hosting) and Text Effects by Akis (core-shader
/// text effects). Each edits only the keys it needs in settings.yml (a copy of the old file is kept first).
/// </summary>
public static class NexoUtilities
{
    public const string SettingsFile = "settings.yml";
    public const string PackSquashDir = "pack/packsquash";
    public const string ExternalPacks = "pack/external_packs";
    public const string TextEffectsFile = "Text Effects by Akis.zip";

    public enum PackSquashPlatform { LinuxX64, LinuxArm64, Windows }

    /// <summary>Nexo 1.19.1's settings.yml (from a server, secrets blanked): used when the target has none yet.</summary>
    public static string DefaultSettings
    {
        get
        {
            var asm = typeof(NexoUtilities).Assembly;
            var name = asm.GetManifestResourceNames().First(n => n.EndsWith("default-settings.yml"));
            using var r = new StreamReader(asm.GetManifestResourceStream(name)!, Encoding.UTF8);
            return r.ReadToEnd();
        }
    }

    /// <summary>Current state read from settings.yml (null values = key missing or no settings.yml).</summary>
    public sealed record State(bool HasSettings, bool PackSquashOn, string? ServerType);

    public static async Task<State> ReadStateAsync(INexoTarget t, CancellationToken ct)
    {
        var s = await t.ReadTextAsync(SettingsFile, ct);
        if (s == null) return new State(false, false, null);
        return new State(true,
            string.Equals(YamlPatch.Get(s, "Pack", "generation", "packsquash", "enabled"), "true", StringComparison.OrdinalIgnoreCase),
            YamlPatch.Get(s, "Pack", "server", "type"));
    }

    private static async Task<string> LoadSettingsAsync(INexoTarget t, string backupDir, ILog log, CancellationToken ct)
    {
        var s = await t.ReadTextAsync(SettingsFile, ct);
        if (s == null)
        {
            log.Info("settings.yml not found in " + t.Describe + ": created from Nexo's default settings.yml");
            return DefaultSettings;
        }
        Directory.CreateDirectory(backupDir);
        var bak = Path.Combine(backupDir, $"settings-{DateTime.Now:yyyyMMdd-HHmmss}.yml");
        await File.WriteAllTextAsync(bak, s, ct);
        log.Info("Backup of settings.yml: " + bak);
        return s;
    }

    // ------------------------------------------------------------------ PackSquash
    private static string AssetName(PackSquashPlatform p) => p switch
    {
        PackSquashPlatform.LinuxArm64 => "packsquash-aarch64-unknown-linux-musl.zip",
        PackSquashPlatform.Windows => "packsquash.exe-x86_64-pc-windows-gnu.zip",
        _ => "packsquash-x86_64-unknown-linux-musl.zip",
    };

    /// <summary>
    /// Downloads the latest PackSquash CLI from GitHub (SHA-256 checked against the release's digest), puts it with a
    /// packsquash.toml into pack/packsquash and switches Pack.generation.packsquash on.
    /// </summary>
    public static async Task InstallPackSquashAsync(INexoTarget t, PackSquashPlatform platform, string workDir, ILog log, CancellationToken ct)
    {
        var settings = await LoadSettingsAsync(t, Path.Combine(workDir, "backup"), log, ct);
        log.Info("Looking up the latest PackSquash release…");
        var rel = JsonNode.Parse(await Http.Client.GetStringAsync("https://api.github.com/repos/ComunidadAylas/PackSquash/releases/latest", ct))!;
        var name = AssetName(platform);
        var asset = rel["assets"]!.AsArray().FirstOrDefault(a => (string?)a!["name"] == name)
                    ?? throw new InvalidOperationException($"PackSquash {rel["tag_name"]}: {name} not found");
        var sha = ((string?)asset["digest"])?.Replace("sha256:", "", StringComparison.OrdinalIgnoreCase);
        var zip = Path.Combine(workDir, "packsquash", name);
        await Http.DownloadAsync((string)asset["browser_download_url"]!, zip, sha, log, "PackSquash " + rel["tag_name"], ct);
        log.Info(sha != null ? "SHA-256 checked" : "The release has no digest: SHA-256 not checked");

        string exeName = platform == PackSquashPlatform.Windows ? "packsquash.exe" : "packsquash";
        var exe = Path.Combine(workDir, "packsquash", exeName);
        using (var z = ZipFile.OpenRead(zip))
        {
            var e = z.Entries.FirstOrDefault(x => x.Name.Equals(exeName, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException("The PackSquash zip has no " + exeName);
            e.ExtractToFile(exe, true);
        }
        await t.PutFileAsync($"{PackSquashDir}/{exeName}", exe, ct);
        log.Success($"{PackSquashDir}/{exeName}");
        var toml = await t.ReadTextAsync($"{PackSquashDir}/packsquash.toml", ct);
        var wanted = toml == null ? DefaultPackSquashToml : RepairPackSquashToml(toml);
        if (toml == wanted) log.Info("packsquash.toml already exists: kept");
        else
        {
            if (toml != null)
            {
                var bak = Path.Combine(workDir, "backup", $"packsquash-{DateTime.Now:yyyyMMdd-HHmmss}.toml");
                Directory.CreateDirectory(Path.GetDirectoryName(bak)!);
                await File.WriteAllTextAsync(bak, toml, ct);
                log.Info("Backup of packsquash.toml: " + bak);
            }
            await t.WriteTextAsync($"{PackSquashDir}/packsquash.toml", wanted, ct);
            log.Success($"{PackSquashDir}/packsquash.toml" + (toml == null ? "" : ": overlay folders kept, texture limit 8192"));
            // Nexo reuses a compressed pack, even one from a failed run, until the pack itself changes
            if (toml != null) log.Warn($"Delete {PackSquashDir}/.cache on the server once, or Nexo keeps sending the pack made with the old options");
        }

        settings = YamlPatch.Set(settings, "true", "Pack", "generation", "packsquash", "enabled");
        settings = YamlPatch.Set(settings, $"plugins/Nexo/{PackSquashDir}/{exeName}", "Pack", "generation", "packsquash", "executable_path");
        settings = YamlPatch.Set(settings, $"plugins/Nexo/{PackSquashDir}/packsquash.toml", "Pack", "generation", "packsquash", "settings_path");
        await t.WriteTextAsync(SettingsFile, settings, ct);
        log.Success("settings.yml: Pack.generation.packsquash.enabled = true");
    }

    /// <summary>Turns PackSquash off again (the files stay).</summary>
    public static async Task DisablePackSquashAsync(INexoTarget t, string workDir, ILog log, CancellationToken ct)
    {
        var settings = await LoadSettingsAsync(t, Path.Combine(workDir, "backup"), log, ct);
        await t.WriteTextAsync(SettingsFile, YamlPatch.Set(settings, "false", "Pack", "generation", "packsquash", "enabled"), ct);
        log.Success("settings.yml: Pack.generation.packsquash.enabled = false");
    }

    // ------------------------------------------------------------------ LobFile
    /// <summary>Pack.server.type = LOBFILE with the user's API key.</summary>
    public static async Task ApplyLobFileAsync(INexoTarget t, string apiKey, string workDir, ILog log, CancellationToken ct)
    {
        apiKey = apiKey.Trim();
        if (apiKey.Length == 0) throw new ArgumentException("API key is empty");
        var settings = await LoadSettingsAsync(t, Path.Combine(workDir, "backup"), log, ct);
        settings = YamlPatch.Set(settings, "LOBFILE", "Pack", "server", "type");
        settings = YamlPatch.Set(settings, apiKey, "Pack", "server", "lobfile", "api_key");
        await t.WriteTextAsync(SettingsFile, settings, ct);
        log.Success("settings.yml: Pack.server.type = LOBFILE, lobfile.api_key set");
    }

    // ------------------------------------------------------------------ Text Effects by Akis
    /// <summary>The effects file inside the pack (README "Changing effects": one TEXT_EFFECT line per text colour).</summary>
    public const string TextEffectsConfigEntry = "assets/minecraft/shaders/include/text_effects_config.glsl";

    /// <summary>
    /// Downloads the latest Text Effects by Akis from Modrinth (SHA-512 checked) into pack/external_packs. With
    /// <paramref name="config"/> (TEXT_EFFECT lines) the pack's text_effects_config.glsl is replaced by it first.
    /// </summary>
    public static async Task InstallTextEffectsAsync(INexoTarget t, string? config, string workDir, ILog log, CancellationToken ct)
    {
        if (config != null)
        {
            var problems = ParseTextEffects(config).Where(r => r.Error != null).Select(r => r.Error!).ToList();
            if (problems.Count > 0) throw new InvalidDataException("Text Effects config: " + string.Join("; ", problems));
        }
        log.Info("Looking up Text Effects by Akis on Modrinth…");
        var versions = JsonNode.Parse(await Http.Client.GetStringAsync("https://api.modrinth.com/v2/project/text-effects-by-akis/version", ct))!.AsArray();
        var v = versions.FirstOrDefault() ?? throw new InvalidOperationException("No version on Modrinth");
        var file = v["files"]!.AsArray().FirstOrDefault(f => (bool?)f!["primary"] == true) ?? v["files"]!.AsArray().First()!;
        var local = Path.Combine(workDir, "text-effects", TextEffectsFile);
        await Http.DownloadAsync((string)file["url"]!, local, null, log, "Text Effects " + v["version_number"], ct);
        var want = (string?)file["hashes"]?["sha512"];
        if (want != null)
        {
            string got;
            await using (var s = File.OpenRead(local)) got = Convert.ToHexString(await SHA512.HashDataAsync(s, ct));
            if (!got.Equals(want, StringComparison.OrdinalIgnoreCase)) { File.Delete(local); throw new InvalidDataException("Text Effects: SHA-512 mismatch"); }
            log.Info("SHA-512 checked");
        }
        if (config != null && !SameLines(config, DefaultTextEffectsConfig))
        {
            WriteTextEffectsConfig(local, config);
            log.Info($"{TextEffectsConfigEntry}: {ParseTextEffects(config).Count} custom effect(s)");
        }
        await t.PutFileAsync($"{ExternalPacks}/{TextEffectsFile}", local, ct);
        log.Success($"{ExternalPacks}/{TextEffectsFile} ({v["version_number"]})");
        await FreeTextShadersAsync(t, workDir, log, ct);
    }

    /// <summary>
    /// Nexo 1.19.1 writes its GIF text shaders into its own overlays, which come last, even when there is no GIF glyph:
    /// they replace those of Text Effects and no effect shows. Glyphs.generate_gif_shaders = false stops that.
    /// </summary>
    public static async Task FreeTextShadersAsync(INexoTarget t, string workDir, ILog log, CancellationToken ct)
    {
        string[] key = { "Glyphs", "generate_gif_shaders" };
        var current = await t.ReadTextAsync(SettingsFile, ct);
        if (current == null)
        {
            log.Warn("settings.yml not found in " + t.Describe + ": set Glyphs.generate_gif_shaders to false on the server, or no effect shows");
            return;
        }
        if (string.Equals(YamlPatch.Get(current, key), "false", StringComparison.OrdinalIgnoreCase)) return;
        var settings = await LoadSettingsAsync(t, Path.Combine(workDir, "backup"), log, ct);
        await t.WriteTextAsync(SettingsFile, YamlPatch.Set(settings, "false", key), ct);
        log.Success("settings.yml: Glyphs.generate_gif_shaders = false (Nexo keeps the old shaders in memory until the server restarts)");
        log.Warn("Nexo's GIF glyphs that use a shader no longer animate: they and Text Effects replace the same text shaders");
    }

    /// <summary>Replaces text_effects_config.glsl in the pack zip with the given TEXT_EFFECT lines.</summary>
    public static void WriteTextEffectsConfig(string zip, string config)
    {
        using var z = ZipFile.Open(zip, ZipArchiveMode.Update);
        z.GetEntry(TextEffectsConfigEntry)?.Delete();
        using var w = new StreamWriter(z.CreateEntry(TextEffectsConfigEntry).Open(), new UTF8Encoding(false));
        w.Write("void textEffectsConfig() {\n");
        foreach (var l in Lines(config)) w.Write("    " + l + "\n");
        w.Write("}\n");
    }

    /// <summary>The pack's own effects (Text Effects by Akis 2.0): MiniMessage &lt;#E6FFFE&gt;text uses the first line.</summary>
    public const string DefaultTextEffectsConfig = """
        TEXT_EFFECT(0x4E5C24) { recolor(0xFFFFFF); noShadow(); }
        TEXT_EFFECT(0xE6FFFE) { rainbow(); }
        TEXT_EFFECT(0xE6FFFA) { wave(); }
        TEXT_EFFECT(0xE6FBFE) { rainbow(); wave(); }
        TEXT_EFFECT(0xE6FBFA) { jump(); }
        TEXT_EFFECT(0xE6F7FE) { rainbow(); jump(); }
        TEXT_EFFECT(0xE6F7FA) { blink(); }
        TEXT_EFFECT(0xE6F3FE) { outline(0x000000); }
        TEXT_EFFECT(0xE6F3FA) { rainbow(); outline(0x000000); }
        TEXT_EFFECT(0xE6EFFE) { gradient(0xFF9CF5, 0x5B3FC4); }
        TEXT_EFFECT(0xE6EFFA) { bands(0xFF9CF5, 0xC87BFF, 0x8257F5); outline(0x000000); extrude(2, 0x4A35A0); shine(); }
        TEXT_EFFECT(0xE6EBFE) { bands(0xFFF29C, 0xFFBE82, 0xF57A58); outline(0x000000); extrude(2, 0x8F2F2A); shine(); }
        TEXT_EFFECT(0xE6EBFA) { flow(0xFF5FD2, 0x5FD2FF); }
        TEXT_EFFECT(0xE6E7FE) { recolor(0xFFFFFF); glow(0xB45CFF); }
        TEXT_EFFECT(0xE6E7FA) { recolor(0xFFD84A); shine(); sparkle(); }
        TEXT_EFFECT(0xE6E3FE) { recolor(0xFF4A4A); shake(); }
        TEXT_EFFECT(0xE6E3FA) { recolor(0x7CFF6B); glitch(); }
        TEXT_EFFECT(0xE6DFFE) { recolor(0x6BD5FF); sway(); }
        TEXT_EFFECT(0xE6DFFA) { recolor(0xFF7AA8); pulse(); }
        TEXT_EFFECT(0xE6DBFE) { recolor(0xFFFFFF); shadowColor(0xB0306A); }
        TEXT_EFFECT(0xE6DBFA) { recolor(0xFFFFFF); chromatic(); }
        TEXT_EFFECT(0xE6D7FE) { recolor(0xB6FF5C); bounce(); }
        """;

    /// <summary>Effect functions of the pack (README tables).</summary>
    public static readonly HashSet<string> TextEffectFunctions = new(StringComparer.Ordinal)
    {
        "recolor", "rainbow", "gradient", "bands", "flow", "shine", "sparkle", "chromatic", "pulse", "blink",
        "wave", "jump", "sway", "bounce", "shake", "glitch", "outline", "extrude", "glow", "shadowColor", "noShadow",
    };

    /// <summary>One TEXT_EFFECT line: Hex is "#RRGGBB" (the text colour that triggers it), Calls the effect functions.</summary>
    public sealed record TextEffectRule(int Line, string Hex, string Calls, string? Error);

    private static readonly Regex RuleRx = new(@"^TEXT_EFFECT\(0x([0-9A-Fa-f]{6})\)\s*\{\s*(.*?)\s*\}$");
    private static readonly Regex CallRx = new(@"^([A-Za-z]+)\(\s*([^()]*)\)$");

    private static IEnumerable<string> Lines(string config) =>
        config.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("//"));
    private static bool SameLines(string a, string b) => Lines(a).SequenceEqual(Lines(b));

    /// <summary>
    /// Checks the TEXT_EFFECT lines: syntax, known functions, duplicate colours and colours so close (1–3 per channel)
    /// that the pack mixes up their shadows (README: a shadow is the colour divided by 4).
    /// </summary>
    public static List<TextEffectRule> ParseTextEffects(string config)
    {
        var rules = new List<TextEffectRule>();
        var seen = new List<(int Rgb, string Hex)>();
        int n = 0;
        foreach (var raw in config.Split('\n'))
        {
            n++;
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("//")) continue;
            var m = RuleRx.Match(line);
            if (!m.Success) { rules.Add(new(n, "", line, $"line {n}: expected TEXT_EFFECT(0xRRGGBB) {{ effect(); }}")); continue; }
            string hex = "#" + m.Groups[1].Value.ToUpperInvariant(), body = m.Groups[2].Value;
            string? error = null;
            var calls = body.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            foreach (var c in calls)
            {
                var cm = CallRx.Match(c);
                if (!cm.Success) { error = $"line {n}: \"{c}\" is not an effect call"; break; }
                if (!TextEffectFunctions.Contains(cm.Groups[1].Value)) { error = $"line {n}: unknown effect {cm.Groups[1].Value}()"; break; }
            }
            if (error == null && calls.Length == 0) error = $"line {n}: no effect";
            if (error == null && !body.TrimEnd().EndsWith(';')) error = $"line {n}: every effect ends with ;";
            int rgb = System.Convert.ToInt32(m.Groups[1].Value, 16);
            foreach (var (o, oh) in seen)
            {
                if (error != null) break;
                if (o == rgb) error = $"line {n}: {hex} is used twice";
                else if (Math.Abs((o >> 16) - (rgb >> 16)) <= 3 && Math.Abs(((o >> 8) & 255) - ((rgb >> 8) & 255)) <= 3 && Math.Abs((o & 255) - (rgb & 255)) <= 3)
                    error = $"line {n}: {hex} is too close to {oh} (shadows get mixed up)";
            }
            seen.Add((rgb, hex));
            rules.Add(new(n, hex, string.Join(" ", calls.Select(c => c + ";")), error));
        }
        return rules;
    }

    /// <summary>PackSquash 0.4 skips every file of an overlay folder (nexo_1_21_5/assets/…: armour, text shaders) unless told to keep it.</summary>
    private const string KeepOverlays = """

        # overlay folders (nexo_1_21_5/assets/...: armour, text shaders): PackSquash drops them without this
        ['*/assets/**']
        force_include = true

        """;

    /// <summary>
    /// Brings a packsquash.toml already on the server up to date: earlier versions of this app (and the Nexo docs) stop
    /// at textures over 2048 px, which cancels the whole run, and lose the overlay folders. Everything else is kept.
    /// </summary>
    public static string RepairPackSquashToml(string toml)
    {
        toml = Regex.Replace(toml, @"(?m)^(\s*maximum_width_and_height\s*=\s*)2048\b", "${1}8192");
        toml = toml.Replace("'**/*.{fsh,vsh}'", "'**/*.{fsh,vsh,glsl}'");
        return toml.Contains("'*/assets/**'") ? toml : toml.TrimEnd() + "\n" + KeepOverlays;
    }

    /// <summary>packsquash.toml as suggested by the Nexo docs (Nexo fills pack_directory / output_file_path).</summary>
    public const string DefaultPackSquashToml = """
        # PackSquash options for Nexo (https://docs.nexomc.com/configuration/resourcepack#packsquash-integration)
        # pack_directory & output_file_path are set by Nexo
        pack_directory = ''
        output_file_path = ''

        recompress_compressed_files = true
        zip_compression_iterations = 5
        automatic_minecraft_quirks_detection = true
        allow_mods = ['OptiFine']
        skip_pack_icon = false
        validate_pack_metadata_file = false
        ignore_system_and_hidden_files = true
        zip_spec_conformance_level = 'pedantic'
        never_store_squash_times = true
        spooling_buffers_size = 4096

        # keep .ogg as they are
        ['**/*?.ogg']
        transcode_ogg = false

        ['**/*.png']
        image_data_compression_iterations = 15
        color_quantization_target = 'auto'
        maximum_width_and_height = 8192
        skip_alpha_optimizations = true

        # core shaders (e.g. Text Effects by Akis) are kept as they are
        ['**/*.{fsh,vsh,glsl}']
        shader_source_transformation_strategy = 'keep_as_is'

        ['**/*.properties']
        minify_properties = false

        ['**/textures/models/armor/*?.png']
        image_data_compression_iterations = 0
        skip_alpha_optimizations = true
        color_quantization_target = 'none'

        """ + KeepOverlays;
}
