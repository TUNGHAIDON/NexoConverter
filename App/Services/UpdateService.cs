using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NexoConverter.App.Services;

public sealed class UpdateInfo
{
    public Version Version { get; init; } = new(0, 0, 0);
    public string Tag { get; init; } = "";
    public string HtmlUrl { get; init; } = "";
    public string? Body { get; init; }
    public string? AssetName { get; init; }
    public string? AssetUrl { get; init; }
    public long AssetSize { get; init; }
    public string? ShaAssetUrl { get; init; }
    public string VersionText => $"{Version.Major}.{Version.Minor}.{Math.Max(0, Version.Build)}";
}

/// <summary>
/// Checks GitHub Releases for a newer version, downloads + verifies the setup exe and hands over to the installer
/// (contract: "/S" silent, "/UPDATE" relaunch the app afterwards; the installer closes a running instance).
/// </summary>
public static partial class UpdateService
{
    public const string Repo = "TungHaiDon/NexoConverter";

    public static string DownloadDir => Path.Combine(Path.GetTempPath(), "NexoConverter-update");
    private static string LogFile => Path.Combine(DownloadDir, "update.log");

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        var c = new HttpClient { Timeout = timeout };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("NexoConverter-Updater");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    public static void Log(string msg)
    {
        try
        {
            Directory.CreateDirectory(DownloadDir);
            File.AppendAllText(LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}{Environment.NewLine}");
        }
        catch { /* best effort */ }
    }

    /// <summary>Parses "v1.2.0" / "1.2.0" / "1.2" into a Version (null when not a version).</summary>
    public static Version? ParseVersion(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var m = VersionRx().Match(tag.Trim());
        if (!m.Success) return null;
        int Part(int g) => m.Groups[g].Success ? int.Parse(m.Groups[g].Value) : 0;
        return new Version(Part(1), Part(2), Part(3));
    }

    public static bool IsNewer(UpdateInfo info, string currentVersion) =>
        ParseVersion(currentVersion) is { } cur && info.Version > cur;

    /// <summary>Fetches the latest (non-draft, non-prerelease) release. Throws on network/HTTP errors.</summary>
    public static async Task<UpdateInfo?> GetLatestAsync(CancellationToken ct = default)
    {
        using var http = CreateClient(TimeSpan.FromSeconds(10));
        using var resp = await http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest", ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // no releases yet
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var r = doc.RootElement;
        if (Bool(r, "draft") || Bool(r, "prerelease")) return null;
        var tag = Str(r, "tag_name");
        var ver = ParseVersion(tag);
        if (ver == null) return null;

        string? assetName = null, assetUrl = null, shaUrl = null; long size = 0;
        if (r.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assets.EnumerateArray())
            {
                var name = Str(a, "name") ?? "";
                if (SetupRx().IsMatch(name) && assetUrl == null)
                {
                    assetName = name; assetUrl = Str(a, "browser_download_url");
                    size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var l) ? l : 0;
                }
            }
            if (assetName != null)
                foreach (var a in assets.EnumerateArray())
                {
                    var name = Str(a, "name") ?? "";
                    if (name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase) &&
                        (name.StartsWith(assetName, StringComparison.OrdinalIgnoreCase) || shaUrl == null))
                        shaUrl = Str(a, "browser_download_url");
                }
        }
        return new UpdateInfo
        {
            Version = ver, Tag = tag ?? "", HtmlUrl = Str(r, "html_url") ?? $"https://github.com/{Repo}/releases",
            Body = Str(r, "body"), AssetName = assetName, AssetUrl = assetUrl, AssetSize = size, ShaAssetUrl = shaUrl,
        };
    }

    /// <summary>Downloads the setup exe into %TEMP%\NexoConverter-update and verifies size (+ SHA-256 when published).</summary>
    public static async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress, CancellationToken ct = default)
    {
        if (info.AssetUrl == null || info.AssetName == null) throw new InvalidOperationException(Loc.F("Upd.NoAsset", info.Tag));
        Directory.CreateDirectory(DownloadDir);
        var dest = Path.Combine(DownloadDir, Path.GetFileName(info.AssetName));
        var part = dest + ".part";

        // already downloaded and valid (e.g. auto-download earlier in this session)
        if (File.Exists(dest) && info.AssetSize > 0 && new FileInfo(dest).Length == info.AssetSize)
        {
            try { await VerifyShaAsync(info, dest, ct); progress?.Report(1); return dest; }
            catch { File.Delete(dest); }
        }

        using var http = CreateClient(TimeSpan.FromMinutes(30));
        using (var resp = await http.GetAsync(info.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? info.AssetSize;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
            var buf = new byte[81920]; long done = 0; int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await fs.WriteAsync(buf.AsMemory(0, n), ct);
                done += n;
                if (total > 0) progress?.Report((double)done / total);
            }
        }

        long len = new FileInfo(part).Length;
        if (info.AssetSize > 0 && len != info.AssetSize)
        {
            File.Delete(part);
            throw new InvalidDataException($"size {len} ≠ {info.AssetSize}");
        }
        await VerifyShaAsync(info, part, ct);
        File.Move(part, dest, true);
        Log($"downloaded {info.AssetName} ({len} bytes); Authenticode: {SignatureStatus(dest)}");
        progress?.Report(1);
        return dest;
    }

    private static async Task VerifyShaAsync(UpdateInfo info, string file, CancellationToken ct)
    {
        string? expected = null;
        if (info.ShaAssetUrl != null)
        {
            try
            {
                using var http = CreateClient(TimeSpan.FromSeconds(15));
                expected = Sha256Rx().Match(await http.GetStringAsync(info.ShaAssetUrl, ct)) is { Success: true } m ? m.Value : null;
            }
            catch (Exception e) { Log("sha256 asset download failed: " + e.Message); }
        }
        expected ??= ShaFromBody(info.Body, info.AssetName);
        if (expected == null) { Log("no SHA-256 published; size check only"); return; }

        string actual;
        await using (var fs = File.OpenRead(file))
            actual = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(file);
            throw new InvalidDataException("SHA-256 mismatch");
        }
        Log("SHA-256 verified " + actual);
    }

    /// <summary>A SHA-256 in the release notes: the one on a line naming the asset, else the only one present.</summary>
    internal static string? ShaFromBody(string? body, string? assetName)
    {
        if (string.IsNullOrEmpty(body)) return null;
        if (assetName != null)
            foreach (var line in body.Split('\n'))
                if (line.Contains(assetName, StringComparison.OrdinalIgnoreCase) && Sha256Rx().Match(line) is { Success: true } m)
                    return m.Value;
        var all = Sha256Rx().Matches(body).Select(x => x.Value.ToUpperInvariant()).Distinct().ToList();
        return all.Count == 1 ? all[0] : null;
    }

    /// <summary>Starts the installer silently with relaunch; the caller shuts the app down.</summary>
    public static void StartInstaller(string setupPath)
    {
        Log("starting installer " + setupPath + " /S /UPDATE");
        Process.Start(new ProcessStartInfo(setupPath, "/S /UPDATE") { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(setupPath)! });
    }

    private static bool Bool(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.True;
    private static string? Str(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    [GeneratedRegex(@"^[vV]?(\d+)(?:\.(\d+))?(?:\.(\d+))?")] private static partial Regex VersionRx();
    [GeneratedRegex(@"^NexoConverter-Setup-.*\.exe$", RegexOptions.IgnoreCase)] private static partial Regex SetupRx();
    [GeneratedRegex(@"(?<![0-9A-Fa-f])[0-9A-Fa-f]{64}(?![0-9A-Fa-f])")] private static partial Regex Sha256Rx();

    // ------------------------------------------------------------------ Authenticode (informational only)
    /// <summary>"signed", "unsigned" or "invalid (0x…)" — unsigned builds are allowed, this is only logged.</summary>
    public static string SignatureStatus(string file)
    {
        try
        {
            var fileInfo = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = file };
            IntPtr pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            IntPtr pData = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_DATA>());
            try
            {
                Marshal.StructureToPtr(fileInfo, pFile, false);
                var data = new WINTRUST_DATA
                {
                    cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(), dwUIChoice = 2 /*NONE*/, fdwRevocationChecks = 0,
                    dwUnionChoice = 1 /*FILE*/, pFile = pFile, dwStateAction = 1 /*VERIFY*/, dwProvFlags = 0x1000 /*CACHE_ONLY_URL_RETRIEVAL*/,
                };
                Marshal.StructureToPtr(data, pData, false);
                var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
                int hr = WinVerifyTrust(IntPtr.Zero, action, pData);
                data = Marshal.PtrToStructure<WINTRUST_DATA>(pData);
                data.dwStateAction = 2; // CLOSE
                Marshal.StructureToPtr(data, pData, false);
                WinVerifyTrust(IntPtr.Zero, action, pData);
                Marshal.DestroyStructure<WINTRUST_FILE_INFO>(pFile);
                return hr switch
                {
                    0 => "signed",
                    unchecked((int)0x800B0100) => "unsigned", // TRUST_E_NOSIGNATURE
                    _ => $"invalid (0x{hr:X8})",
                };
            }
            finally { Marshal.FreeHGlobal(pFile); Marshal.FreeHGlobal(pData); }
        }
        catch (Exception e) { return "unknown (" + e.Message + ")"; }
    }

    [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid pgActionID, IntPtr pWVTData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }
}
