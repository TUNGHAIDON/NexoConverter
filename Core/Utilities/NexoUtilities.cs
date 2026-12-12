using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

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
        await File.WriteAllTextAsync(P(rel), text, new UTF8Encoding(false), ct);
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
        if (!r.Ok || !File.Exists(local)) return null;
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
        var s = await t.ReadTextAsync(SettingsFile, ct)
                ?? throw new FileNotFoundException("settings.yml not found in " + t.Describe + " (start the server once with Nexo, or pick the server's Nexo folder)");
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
        if (await t.ReadTextAsync($"{PackSquashDir}/packsquash.toml", ct) == null)
        {
            await t.WriteTextAsync($"{PackSquashDir}/packsquash.toml", DefaultPackSquashToml, ct);
            log.Success($"{PackSquashDir}/packsquash.toml");
        }
        else log.Info("packsquash.toml already exists: kept");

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
    /// <summary>Downloads the latest Text Effects by Akis from Modrinth (SHA-512 checked) into pack/external_packs.</summary>
    public static async Task InstallTextEffectsAsync(INexoTarget t, string workDir, ILog log, CancellationToken ct)
    {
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
        await t.PutFileAsync($"{ExternalPacks}/{TextEffectsFile}", local, ct);
        log.Success($"{ExternalPacks}/{TextEffectsFile} ({v["version_number"]})");
    }

    /// <summary>Colour codes of the effects (MiniMessage: &lt;#E6FFFE&gt;text).</summary>
    public static readonly (string Hex, string Name)[] TextEffects =
    {
        ("#E6FFFE", "Rainbow"), ("#E6FFFA", "Wave"), ("#E6E7FE", "Glow"), ("#E6E3FE", "Shake"), ("#E6D7FE", "Bounce"),
    };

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
        maximum_width_and_height = 2048
        skip_alpha_optimizations = true

        # core shaders (e.g. Text Effects by Akis) are kept as they are
        ['**/*.{fsh,vsh}']
        shader_source_transformation_strategy = 'keep_as_is'

        ['**/*.properties']
        minify_properties = false

        ['**/textures/models/armor/*?.png']
        image_data_compression_iterations = 0
        skip_alpha_optimizations = true
        color_quantization_target = 'none'

        """;
}
