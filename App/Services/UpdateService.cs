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
    /// <summary>Asset chosen for the portable build (swap the exe instead of running the installer).</summary>
    public bool Portable { get; init; }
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

        var list = new List<ReleaseAsset>();
        if (r.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            foreach (var a in assets.EnumerateArray())
                list.Add(new ReleaseAsset(Str(a, "name") ?? "", Str(a, "browser_download_url") ?? "",
                    a.TryGetProperty("size", out var s) && s.TryGetInt64(out var l) ? l : 0));
        bool portable = SettingsService.IsPortable;
        var pick = PickAsset(list, portable);
        return new UpdateInfo
        {
            Version = ver, Tag = tag ?? "", HtmlUrl = Str(r, "html_url") ?? $"https://github.com/{Repo}/releases",
            Body = Str(r, "body"), AssetName = pick.Asset?.Name, AssetUrl = pick.Asset?.Url, AssetSize = pick.Asset?.Size ?? 0,
            ShaAssetUrl = pick.Sha?.Url, Portable = portable,
        };
    }

    public sealed record ReleaseAsset(string Name, string Url, long Size);

    /// <summary>
    /// Chooses the download for this build: installed → "NexoConverter-Setup-*.exe", portable →
    /// "NexoConverter-Portable-*.exe"; plus its checksum file ("&lt;asset&gt;.sha256" first, then one starting with the
    /// asset name, then a generic .sha256 that does not belong to the other kind of build).
    /// </summary>
    public static (ReleaseAsset? Asset, ReleaseAsset? Sha) PickAsset(IReadOnlyList<ReleaseAsset> assets, bool portable)
    {
        var rx = portable ? PortableRx() : SetupRx();
        var exe = assets.FirstOrDefault(a => rx.IsMatch(a.Name) && !string.IsNullOrEmpty(a.Url));
        if (exe == null) return (null, null);
        var shas = assets.Where(a => a.Name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(a.Url)).ToList();
        var sha = shas.FirstOrDefault(a => a.Name.Equals(exe.Name + ".sha256", StringComparison.OrdinalIgnoreCase))
                  ?? shas.FirstOrDefault(a => a.Name.StartsWith(Path.GetFileNameWithoutExtension(exe.Name), StringComparison.OrdinalIgnoreCase))
                  ?? shas.FirstOrDefault(a => !a.Name.StartsWith("NexoConverter-Setup-", StringComparison.OrdinalIgnoreCase)
                                              && !a.Name.StartsWith("NexoConverter-Portable-", StringComparison.OrdinalIgnoreCase));
        return (exe, sha);
    }

    /// <summary>Downloads the setup exe into %TEMP%\NexoConverter-update and verifies size (+ SHA-256 when published).</summary>
    public static async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress, CancellationToken ct = default)
    {
        if (info.AssetUrl == null || info.AssetName == null)
            throw new InvalidOperationException(Loc.F(info.Portable ? "Upd.NoPortableAsset" : "Upd.NoAsset", info.Tag));
        var dir = info.Portable ? PortableDownloadDir() : DownloadDir;
        Directory.CreateDirectory(dir);
        // portable: a temp name next to the running exe ("…exe.download"); the swap script renames it
        var dest = Path.Combine(dir, Path.GetFileName(info.AssetName) + (info.Portable ? ".download" : ""));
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
                expected = ShaFromBody(await http.GetStringAsync(info.ShaAssetUrl, ct), info.AssetName);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Log("sha256 asset download failed: " + e.Message);
                throw new InvalidDataException("SHA-256 could not be downloaded: " + e.Message, e);
            }
        }
        // a lone hash in the notes is the installer's: only trust it for the installer
        expected ??= ShaFromBody(info.Body, info.AssetName, allowLoneHash: !info.Portable);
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
    internal static string? ShaFromBody(string? body, string? assetName, bool allowLoneHash = true)
    {
        if (string.IsNullOrEmpty(body)) return null;
        if (assetName != null)
            foreach (var line in body.Split('\n'))
                if (line.Contains(assetName, StringComparison.OrdinalIgnoreCase) && Sha256Rx().Match(line) is { Success: true } m)
                    return m.Value;
        if (!allowLoneHash) return null;
        var all = Sha256Rx().Matches(body).Select(x => x.Value.ToUpperInvariant()).Distinct().ToList();
        return all.Count == 1 ? all[0] : null;
    }

    /// <summary>Starts the installer silently with relaunch; the caller shuts the app down.</summary>
    public static void StartInstaller(string setupPath)
    {
        Log("starting installer " + setupPath + " /S /UPDATE");
        Process.Start(new ProcessStartInfo(setupPath, "/S /UPDATE") { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(setupPath)! });
    }

    /// <summary>Portable downloads go next to the exe (same volume, so the swap is a rename); %TEMP% if that folder is read-only.</summary>
    private static string PortableDownloadDir()
    {
        var dir = Path.GetDirectoryName(SettingsService.ExePath);
        if (!string.IsNullOrEmpty(dir))
        {
            try
            {
                var probe = Path.Combine(dir, ".nexoconv-write-test");
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return dir;
            }
            catch { /* not writable */ }
        }
        return DownloadDir;
    }

    /// <summary>Final name of the new portable exe: the release asset's name, next to the current exe.</summary>
    public static string PortableTarget(string currentExe, string assetName) =>
        Path.Combine(Path.GetDirectoryName(currentExe)!, Path.GetFileName(assetName));

    /// <summary>
    /// .cmd that waits for <paramref name="pid"/> to exit, moves the verified download to <paramref name="target"/>,
    /// deletes the old exe (when its name differs) and starts the new one. If the move fails the old exe is started again.
    /// </summary>
    public static string BuildSwapScript(int pid, string downloaded, string target, string oldExe)
    {
        static string Q(string p) => "\"" + p.Replace("%", "%%") + "\"";
        bool sameName = string.Equals(Path.GetFullPath(target), Path.GetFullPath(oldExe), StringComparison.OrdinalIgnoreCase);
        var sb = new System.Text.StringBuilder();
        sb.Append("@echo off\r\n");
        sb.Append("chcp 65001 >NUL\r\n");
        sb.Append("setlocal\r\n");
        sb.Append("set /a n=0\r\n");
        sb.Append(":wait\r\n");
        sb.Append($"tasklist /FI \"PID eq {pid}\" /NH 2>NUL | find \" {pid} \" >NUL\r\n");
        sb.Append("if errorlevel 1 goto swap\r\n");
        sb.Append("set /a n+=1\r\n");
        sb.Append("if %n% GEQ 120 goto fail\r\n");
        sb.Append("ping -n 2 127.0.0.1 >NUL\r\n");
        sb.Append("goto wait\r\n");
        sb.Append(":swap\r\n");
        sb.Append("set /a n=0\r\n");
        sb.Append(":move\r\n");
        sb.Append($"move /Y {Q(downloaded)} {Q(target)} >NUL 2>&1\r\n");
        sb.Append("if not errorlevel 1 goto moved\r\n");
        sb.Append("set /a n+=1\r\n");
        sb.Append("if %n% GEQ 20 goto fail\r\n");
        sb.Append("ping -n 2 127.0.0.1 >NUL\r\n");
        sb.Append("goto move\r\n");
        sb.Append(":moved\r\n");
        if (!sameName)
        {
            sb.Append("set /a n=0\r\n");
            sb.Append(":del\r\n");
            sb.Append($"del /F /Q {Q(oldExe)} >NUL 2>&1\r\n");
            sb.Append($"if not exist {Q(oldExe)} goto start\r\n");
            sb.Append("set /a n+=1\r\n");
            sb.Append("if %n% GEQ 20 goto start\r\n");
            sb.Append("ping -n 2 127.0.0.1 >NUL\r\n");
            sb.Append("goto del\r\n");
        }
        sb.Append(":start\r\n");
        sb.Append($"start \"\" {Q(target)}\r\n");
        sb.Append("goto end\r\n");
        sb.Append(":fail\r\n");
        sb.Append($"if exist {Q(oldExe)} start \"\" {Q(oldExe)}\r\n");
        sb.Append(":end\r\n");
        sb.Append("(goto) 2>NUL & del \"%~f0\"\r\n");
        return sb.ToString();
    }

    /// <summary>Portable update: writes the swap script to %TEMP% and starts it hidden; the caller shuts the app down.</summary>
    public static void StartPortableSwap(string downloaded, UpdateInfo info)
    {
        var exe = SettingsService.ExePath;
        var target = PortableTarget(exe, info.AssetName!);
        var script = Path.Combine(Path.GetTempPath(), $"nexoconverter-update-{Environment.ProcessId}.cmd");
        File.WriteAllText(script, BuildSwapScript(Environment.ProcessId, downloaded, target, exe), new System.Text.UTF8Encoding(false));
        Log($"portable swap: {downloaded} -> {target} (old {exe}) via {script}");
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"\"{script}\"\"")
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetTempPath(),
        });
    }

    [GeneratedRegex(@"^NexoConverter-Portable-.*\.exe$", RegexOptions.IgnoreCase)]
    private static partial Regex PortableRx();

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
