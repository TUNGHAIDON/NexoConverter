using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NexoConverter.Core;

namespace NexoConverter.App.Services;

public sealed record NixSite(string Name, string Host, string Permissions)
{
    public string Display => string.IsNullOrEmpty(Host) ? Name : $"{Name}  ·  {Host}";
}

public sealed record ProcResult(int ExitCode, string StdOut, string StdErr)
{
    public bool Ok => ExitCode == 0;
    public string Message => string.IsNullOrWhiteSpace(StdErr) ? StdOut.Trim() : StdErr.Trim();
}

/// <summary>
/// Thin wrapper over the NixSCP agent CLI. Credentials stay inside NixSCP: this class only passes site names and
/// file paths, never reads NixSCP's configuration.
/// </summary>
public sealed class NixScpClient
{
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

    /// <summary>Tolerant parser: accepts an array of sites or an object holding one; permission shape may vary.</summary>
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
            string name = Str(s, "name") ?? Str(s, "site") ?? Str(s, "title") ?? "?";
            string host = Str(s, "host") ?? Str(s, "hostname") ?? "";
            string perms = "";
            foreach (var key in new[] { "permissions", "permission", "allowed", "access" })
            {
                if (!s.TryGetProperty(key, out var p)) continue;
                perms = p.ValueKind switch
                {
                    JsonValueKind.Array => string.Join(", ", p.EnumerateArray().Select(x => x.ToString())),
                    JsonValueKind.Object => string.Join(", ", p.EnumerateObject().Where(x => x.Value.ValueKind != JsonValueKind.False).Select(x => x.Value.ValueKind == JsonValueKind.True ? x.Name : $"{x.Name}={x.Value}")),
                    _ => p.ToString(),
                };
                break;
            }
            list.Add(new NixSite(name, host, perms));
        }
        return list;
    }

    private static string? Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>Merges itemsadderConverter.changedItemIds of a local converter.yml into a remote copy, keeping comments when possible.</summary>
public static class ConverterYmlMerger
{
    /// <returns>Merged text and how many ids were added/changed.</returns>
    public static (string Text, int Changed) Merge(string remoteText, string localPath)
    {
        var local = YamlIO.Load(localPath);
        var localIds = Nodes.Map(local, "itemsadderConverter", "changedItemIds");
        if (localIds == null || localIds.Count == 0) return (remoteText, 0);

        YMap remote;
        try { remote = YamlIO.Parse(remoteText); }
        catch { return (FileUtil.ReadText(localPath), localIds.Count); }
        var remoteIds = Nodes.Map(remote, "itemsadderConverter", "changedItemIds");

        var toAdd = new List<KeyValuePair<string, object?>>();
        bool needsRewrite = false;
        foreach (var kv in localIds)
        {
            if (remoteIds != null && remoteIds.TryGetValue(kv.Key, out var existing))
            {
                if (!Equals(Nodes.Str(existing), Nodes.Str(kv.Value))) needsRewrite = true; // changed value -> fallback
            }
            else toAdd.Add(kv);
        }
        if (toAdd.Count == 0 && !needsRewrite) return (remoteText, 0);

        if (!needsRewrite)
        {
            var text = TryTextInsert(remoteText, toAdd);
            if (text != null)
            {
                try
                {
                    // verify the edit parses and contains every id
                    var check = Nodes.Map(YamlIO.Parse(text), "itemsadderConverter", "changedItemIds");
                    if (check != null && toAdd.All(kv => check.ContainsKey(kv.Key))) return (text, toAdd.Count);
                }
                catch { }
            }
        }

        // fallback: structured merge (comments of the remote file are lost)
        var ids = Nodes.MapOrCreate(remote, "itemsadderConverter", "changedItemIds");
        int changed = 0;
        foreach (var kv in localIds) { if (!Equals(Nodes.Str(ids[kv.Key]), Nodes.Str(kv.Value))) changed++; ids[kv.Key] = kv.Value; }
        return (YamlIO.Dump(remote), changed);
    }

    private static string? TryTextInsert(string text, List<KeyValuePair<string, object?>> add)
    {
        var nl = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        int sec = lines.FindIndex(l => Regex.IsMatch(l, @"^itemsadderConverter:\s*(#.*)?$"));
        if (sec < 0) return null;
        for (int i = sec + 1; i < lines.Count; i++)
        {
            var l = lines[i];
            if (l.Length > 0 && !char.IsWhiteSpace(l[0]) && !l.TrimStart().StartsWith('#')) break; // left the section
            var m = Regex.Match(l, @"^(\s+)changedItemIds:\s*(\{\s*\})?\s*(#.*)?$");
            if (!m.Success) continue;
            string indent = m.Groups[1].Value;
            string child = indent + "  ";
            // detect the indentation of existing children
            if (!m.Groups[2].Success && i + 1 < lines.Count)
            {
                var cm = Regex.Match(lines[i + 1], @"^(\s+)\S");
                if (cm.Success && cm.Groups[1].Value.Length > indent.Length) child = cm.Groups[1].Value;
            }
            var newLines = add.Select(kv => $"{child}{YamlIO.Scalar(kv.Key)}: {YamlIO.Scalar(Nodes.Str(kv.Value) ?? "")}").ToList();
            if (m.Groups[2].Success) lines[i] = indent + "changedItemIds:" + (m.Groups[3].Success ? " " + m.Groups[3].Value : "");
            lines.InsertRange(i + 1, newLines);
            return string.Join(nl, lines);
        }
        return null;
    }
}
