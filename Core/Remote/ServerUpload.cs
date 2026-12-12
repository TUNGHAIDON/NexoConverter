namespace NexoConverter.Core;

/// <summary>
/// Uploads a Nexo output folder through NixSCP: one file per call, converter.yml merged with the server copy
/// (changedItemIds kept). Used by the push page and by <c>nexoconv push</c>.
/// </summary>
public static class ServerUpload
{
    public sealed record FileResult(string Rel, bool Ok, bool Merged, string? Message);

    /// <summary>Files to upload from a Nexo folder (relative path, local path), without the app's .nexoconverter metadata.</summary>
    public static List<(string Rel, string Local)> ListFiles(string nexoDir) =>
        FileUtil.WalkFiles(nexoDir).Select(f => (Rel: FileUtil.Rel(nexoDir, f), Local: f))
            .Where(x => !OutputManifest.IsAppMetadata(x.Rel))
            .OrderBy(x => x.Rel, StringComparer.Ordinal).ToList();

    /// <summary>Uploads one file to <paramref name="remoteBase"/>/<paramref name="rel"/>; converter.yml is merged when <paramref name="mergeConverterYml"/>.</summary>
    public static async Task<FileResult> UploadFileAsync(NixScpClient client, string site, string local, string rel, string remoteBase,
        bool mergeConverterYml, CancellationToken ct)
    {
        var remote = remoteBase.TrimEnd('/') + "/" + rel;
        string? temp = null;
        bool merged = false;
        string? message = null;
        try
        {
            if (mergeConverterYml && rel.Equals("converter.yml", StringComparison.OrdinalIgnoreCase))
            {
                var dl = Path.Combine(Path.GetTempPath(), "nexoconv-remote-" + Guid.NewGuid().ToString("N")[..8] + ".yml");
                var get = await client.GetAsync(site, remote, dl, ct);
                if (get.Ok && File.Exists(dl))
                {
                    var remoteText = FileUtil.ReadText(dl);
                    var (text, changed) = ConverterYmlMerger.Merge(remoteText, local);
                    temp = dl;
                    File.WriteAllText(temp, text, FileUtil.Utf8NoBom);
                    local = temp;
                    merged = true;
                    message = $"+{changed} changedItemIds";
                }
                else try { File.Delete(dl); } catch { }
            }
            var r = await client.PutAsync(site, local, remote, ct);
            return r.Ok ? new FileResult(rel, true, merged, message) : new FileResult(rel, false, false, r.Message);
        }
        finally { if (temp != null) try { File.Delete(temp); } catch { } }
    }
}
