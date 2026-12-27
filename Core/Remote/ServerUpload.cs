namespace NexoConverter.Core;

/// <summary>
/// Uploads a Nexo output folder through NixSCP: one file per call, converter.yml and sounds.yml merged with the server copy
/// (changedItemIds kept). Used by the push page and by <c>nexoconv push</c>.
/// </summary>
public static class ServerUpload
{
    public sealed record FileResult(string Rel, bool Ok, bool Merged, string? Message);

    /// <summary>
    /// A server path must be absolute and POSIX ("/plugins/Nexo"). Rejects Windows paths such as
    /// "C:/Program Files/Git/plugins/Nexo", which Git Bash makes out of "/plugins/Nexo" (MSYS path conversion):
    /// SFTP would create a "C:" folder on the server.
    /// </summary>
    public static string CheckRemotePath(string remote)
    {
        if (!remote.StartsWith('/') || remote.Contains(':') || remote.Contains('\\'))
            throw new ArgumentException($"Server path \"{remote}\" must look like /plugins/Nexo (from Git Bash set MSYS_NO_PATHCONV=1)");
        return remote;
    }

    /// <summary>Files to upload from a Nexo folder (relative path, local path), without the app's .nexoconverter metadata.</summary>
    public static List<(string Rel, string Local)> ListFiles(string nexoDir) =>
        FileUtil.WalkFiles(nexoDir).Select(f => (Rel: FileUtil.Rel(nexoDir, f), Local: f))
            .Where(x => !OutputManifest.IsAppMetadata(x.Rel))
            .OrderBy(x => x.Rel, StringComparer.Ordinal).ToList();

    internal static bool IsNotFound(string message) =>
        message.Contains("not found", StringComparison.OrdinalIgnoreCase) || message.Contains("no such file", StringComparison.OrdinalIgnoreCase)
        || message.Contains("does not exist", StringComparison.OrdinalIgnoreCase);

    /// <summary>Uploads one file to <paramref name="remoteBase"/>/<paramref name="rel"/>; converter.yml and sounds.yml are merged when <paramref name="mergeConverterYml"/>.</summary>
    public static async Task<FileResult> UploadFileAsync(NixScpClient client, string site, string local, string rel, string remoteBase,
        bool mergeConverterYml, CancellationToken ct)
    {
        // checked before joining: an empty base would become the server's root folder
        var remote = CheckRemotePath(remoteBase).TrimEnd('/') + "/" + rel;
        string? temp = null;
        bool merged = false;
        string? message = null;
        try
        {
            bool sounds = rel.Equals("sounds.yml", StringComparison.OrdinalIgnoreCase);
            if (mergeConverterYml && (sounds || rel.Equals("converter.yml", StringComparison.OrdinalIgnoreCase)))
            {
                var dl = Path.Combine(Path.GetTempPath(), "nexoconv-remote-" + Guid.NewGuid().ToString("N")[..8] + ".yml");
                var get = await client.GetAsync(site, remote, dl, ct);
                if (get.Ok && File.Exists(dl))
                {
                    var remoteText = FileUtil.ReadText(dl);
                    var (text, changed) = sounds ? SoundsConverter.Merge(remoteText, local) : ConverterYmlMerger.Merge(remoteText, local);
                    temp = dl;
                    File.WriteAllText(temp, text, FileUtil.Utf8NoBom);
                    local = temp;
                    merged = true;
                    message = $"+{changed} {(sounds ? "sounds" : "changedItemIds")}";
                }
                else
                {
                    try { File.Delete(dl); } catch { }
                    // only a missing file may be replaced: any other failure would wipe the server's changedItemIds / sounds
                    if (!IsNotFound(get.Message)) return new FileResult(rel, false, false, $"could not read the server {rel}: " + get.Message);
                }
            }
            var r = await client.PutAsync(site, local, remote, ct);
            return r.Ok ? new FileResult(rel, true, merged, message) : new FileResult(rel, false, false, r.Message);
        }
        catch (InvalidDataException e) { return new FileResult(rel, false, false, e.Message); }
        finally { if (temp != null) try { File.Delete(temp); } catch { } }
    }
}
