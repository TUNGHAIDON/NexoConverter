using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace NexoConverter.Core;

/// <summary>One NixSCP site from <c>nixscp --list --json</c> (fields: approval, host, kind, name, permissions, port, user).</summary>
public sealed record NixSite(string Name, string Host, string Permissions, string Kind = "", int Port = 0, string User = "", string Approval = "")
{
    public string Display => string.IsNullOrEmpty(Host) || Name.Contains(Host, StringComparison.OrdinalIgnoreCase) ? Name : $"{Name}  ·  {Host}";
    /// <summary>The app's ComboBox template shows the selected item through ToString().</summary>
    public override string ToString() => Display;
}

public sealed record ProcResult(int ExitCode, string StdOut, string StdErr)
{
    public bool Ok => ExitCode == 0;
    public string Message => string.IsNullOrWhiteSpace(StdErr) ? StdOut.Trim() : StdErr.Trim();
}

/// <summary>
/// Thin wrapper over the NixSCP agent CLI. Credentials stay inside NixSCP: this class only passes site names and
/// file paths, never reads NixSCP's configuration. Each call moves one file; remote commands (--cmd) are not used
/// because SFTP-only servers refuse them.
/// </summary>
public sealed class NixScpClient
{
    public const string DefaultExe = @"D:\NixSCP\nixscp.exe";
    /// <summary>Server log, relative to the SFTP root of a Minecraft host.</summary>
    public const string DefaultLogPath = "/logs/latest.log";

    public string ExePath { get; }
    public NixScpClient(string exePath) => ExePath = exePath;

    public async Task<ProcResult> RunAsync(CancellationToken ct, params string[] args)
    {
        if (!File.Exists(ExePath)) throw new FileNotFoundException("nixscp.exe not found", ExePath);
        var psi = new ProcessStartInfo(ExePath)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = new Process { StartInfo = psi };
        p.Start();
        p.StandardInput.Close();
        var so = p.StandardOutput.ReadToEndAsync(ct);
        var se = p.StandardError.ReadToEndAsync(ct);
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
        return new ProcResult(p.ExitCode, await so, await se);
    }

    public async Task<List<NixSite>> ListSitesAsync(CancellationToken ct)
    {
        var r = await RunAsync(ct, "--list", "--json");
        if (!r.Ok) throw new InvalidOperationException(r.Message);
        return ParseSites(r.StdOut);
    }

    public Task<ProcResult> PutAsync(string site, string local, string remote, CancellationToken ct) =>
        RunAsync(ct, "--put", site, local, remote);

    public Task<ProcResult> GetAsync(string site, string remote, string local, CancellationToken ct) =>
        RunAsync(ct, "--get", site, remote, local);

    /// <summary>Downloads the server log (<paramref name="remote"/>, default <see cref="DefaultLogPath"/>) to <paramref name="local"/>.</summary>
    public async Task FetchLogAsync(string site, string local, CancellationToken ct, string remote = DefaultLogPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(local))!);
        ServerUpload.CheckRemotePath(remote);
        // download next to it first: a failed fetch keeps the last good copy
        var part = local + ".part";
        if (File.Exists(part)) File.Delete(part);
        var r = await GetAsync(site, remote, part, ct);
        if (!r.Ok || !File.Exists(part))
            throw new InvalidOperationException(r.Message.Length > 0 ? r.Message : $"nixscp --get {remote} failed ({r.ExitCode})");
        File.Move(part, local, true);
    }

    /// <summary>
    /// Parses <c>--list --json</c>: an array of site objects (approval, host, kind, name, permissions, port, user).
    /// Also accepts an object wrapping that array and plain site-name strings; permissions may be a list, an object
    /// of flags or a string.
    /// </summary>
    public static List<NixSite> ParseSites(string json)
    {
        var list = new List<NixSite>();
        using var doc = JsonDocument.Parse(json);
        JsonElement arr = doc.RootElement;
        if (arr.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in arr.EnumerateObject())
                if (prop.Value.ValueKind == JsonValueKind.Array) { arr = prop.Value; break; }
        }
        if (arr.ValueKind != JsonValueKind.Array) return list;
        foreach (var s in arr.EnumerateArray())
        {
            if (s.ValueKind == JsonValueKind.String) { list.Add(new NixSite(s.GetString()!, "", "")); continue; }
            if (s.ValueKind != JsonValueKind.Object) continue;
            string name = Str(s, "name") ?? "?";
            string perms = "";
            if (s.TryGetProperty("permissions", out var p))
                perms = p.ValueKind switch
                {
                    JsonValueKind.Array => string.Join(", ", p.EnumerateArray().Select(x => x.ToString())),
                    JsonValueKind.Object => string.Join(", ", p.EnumerateObject().Where(x => x.Value.ValueKind != JsonValueKind.False).Select(x => x.Value.ValueKind == JsonValueKind.True ? x.Name : $"{x.Name}={x.Value}")),
                    JsonValueKind.Null => "",
                    _ => p.ToString(),
                };
            int port = s.TryGetProperty("port", out var pv) && pv.ValueKind == JsonValueKind.Number && pv.TryGetInt32(out var n) ? n
                : int.TryParse(Str(s, "port"), out var n2) ? n2 : 0;
            list.Add(new NixSite(name, Str(s, "host") ?? "", perms, Str(s, "kind") ?? "", port, Str(s, "user") ?? "",
                s.TryGetProperty("approval", out var ap) && ap.ValueKind != JsonValueKind.Null ? ap.ToString() : ""));
        }
        return list;
    }

    private static string? Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
