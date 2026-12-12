using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NexoConverter.Core;

/// <summary>HTTP downloads with SHA-256 verification (shared client, generic user agent).</summary>
internal static class Http
{
    public static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("NexoConverter/2 (+https://github.com/TUNGHAIDON/NexoConverter)");
        return c;
    }

    /// <summary>Downloads to <paramref name="dest"/> (via a .part file) and checks the SHA-256 when given.</summary>
    public static async Task DownloadAsync(string url, string dest, string? sha256, ILog log, string label, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        var part = dest + ".part";
        using (var resp = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? -1, done = 0;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(part);
            var buf = new byte[81920];
            int n, lastPct = -1;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                done += n;
                if (total > 0)
                {
                    int pct = (int)(done * 100 / total);
                    if (pct != lastPct) { lastPct = pct; log.Progress(done / (double)total, label); }
                }
            }
        }
        if (sha256 != null)
        {
            string actual;
            await using (var s = File.OpenRead(part)) actual = Convert.ToHexString(await SHA256.HashDataAsync(s, ct));
            if (!actual.Equals(sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(part);
                throw new InvalidDataException($"{label}: SHA-256 mismatch (expected {sha256}, got {actual})");
            }
        }
        if (File.Exists(dest)) File.Delete(dest);
        File.Move(part, dest);
    }
}

/// <summary>Finds a Java runtime of the required major version, or downloads Eclipse Temurin (Adoptium).</summary>
public static class JavaRuntime
{
    /// <summary>Major version of a java executable ("21.0.7" → 21), or 0 when it cannot run.</summary>
    public static int MajorVersion(string javaExe)
    {
        try
        {
            var psi = new ProcessStartInfo(javaExe, "-version")
            { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            using var p = Process.Start(psi)!;
            var text = p.StandardError.ReadToEnd() + p.StandardOutput.ReadToEnd();
            p.WaitForExit(15000);
            var m = Regex.Match(text, "version \"(\\d+)(?:\\.(\\d+))?");
            if (!m.Success) return 0;
            int major = int.Parse(m.Groups[1].Value);
            return major == 1 && m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : major;   // "1.8" style
        }
        catch { return 0; }
    }

    /// <summary>
    /// java.exe with at least <paramref name="major"/>: the app's own download first, then JAVA_HOME, then PATH.
    /// Null if none.
    /// </summary>
    public static string? Find(string referenceDir, int major)
    {
        foreach (var c in Candidates(referenceDir))
            if (File.Exists(c) && MajorVersion(c) >= major) return c;
        return null;
    }

    private static IEnumerable<string> Candidates(string referenceDir)
    {
        var jre = Path.Combine(referenceDir, "jre");
        if (Directory.Exists(jre))
            foreach (var d in Directory.EnumerateDirectories(jre).OrderByDescending(d => d, StringComparer.Ordinal))
                foreach (var java in Directory.EnumerateFiles(d, "java.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3 }))
                    yield return java;
        var home = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrEmpty(home)) yield return Path.Combine(home, "bin", "java.exe");
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            if (dir.Length > 0) yield return Path.Combine(dir.Trim('"'), "java.exe");
    }

    /// <summary>Approximate download size, for the confirmation shown before <see cref="DownloadAsync"/>.</summary>
    public const int DownloadSizeMb = 45;

    /// <summary>Downloads the latest Temurin JRE of <paramref name="major"/> (Windows x64) into referenceDir/jre and returns java.exe.</summary>
    public static async Task<string> DownloadAsync(string referenceDir, int major, ILog log, CancellationToken ct)
    {
        var api = $"https://api.adoptium.net/v3/assets/latest/{major}/hotspot?architecture=x64&image_type=jre&os=windows&vendor=eclipse";
        var arr = await Http.Client.GetFromJsonAsync<JsonArray>(api, ct) ?? throw new InvalidDataException("Adoptium: empty answer");
        var pkg = arr.Select(a => a?["binary"]?["package"]).FirstOrDefault(p => p?["link"]?.GetValue<string>().EndsWith(".zip") == true)
                  ?? throw new InvalidDataException($"Adoptium has no Windows x64 JRE {major} zip");
        var release = arr[0]?["release_name"]?.GetValue<string>() ?? $"jre-{major}";
        string url = pkg["link"]!.GetValue<string>(), sha = pkg["checksum"]!.GetValue<string>();
        log.Info($"Downloading Java {release} (Eclipse Temurin JRE) ...");
        var zip = Path.Combine(referenceDir, "downloads", Path.GetFileName(new Uri(url).LocalPath));
        await Http.DownloadAsync(url, zip, sha, log, "Java", ct);
        var dest = Path.Combine(referenceDir, "jre", release);
        if (Directory.Exists(dest)) Directory.Delete(dest, true);
        ZipFile.ExtractToDirectory(zip, dest);
        File.Delete(zip);
        var java = Directory.EnumerateFiles(dest, "java.exe", SearchOption.AllDirectories).FirstOrDefault()
                   ?? throw new InvalidDataException("The downloaded JRE has no java.exe");
        log.Success("Java ready: " + java);
        return java;
    }
}

/// <summary>Paper server jars from PaperMC's Fill API (v3), SHA-256 checked.</summary>
public static class PaperDownload
{
    public const int DownloadSizeMb = 55;

    /// <summary>Makes sure serverDir/paper.jar exists for <paramref name="version"/> (latest stable build).</summary>
    public static async Task EnsureAsync(string serverDir, string version, ILog log, CancellationToken ct)
    {
        var jar = Path.Combine(serverDir, "paper.jar");
        if (File.Exists(jar)) return;
        var build = await Http.Client.GetFromJsonAsync<JsonObject>(
            $"https://fill.papermc.io/v3/projects/paper/versions/{version}/builds/latest", ct)
            ?? throw new InvalidDataException("PaperMC: empty answer");
        var dl = build["downloads"]?["server:default"] ?? throw new InvalidDataException($"PaperMC has no server jar for {version}");
        log.Info($"Downloading Paper {version} build {build["id"]} ...");
        await Http.DownloadAsync(dl["url"]!.GetValue<string>(), jar, dl["checksums"]!["sha256"]!.GetValue<string>(), log, "Paper", ct);
    }
}
