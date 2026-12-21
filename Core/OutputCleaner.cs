namespace NexoConverter.Core;

/// <summary>Finds what the app wrote into an output Nexo folder, so cleaning never takes the user's own files.</summary>
public static class OutputCleaner
{
    /// <summary>Files listed in the folder's manifest that nobody edited since; empty when the folder has no manifest.</summary>
    public static List<string> AppFiles(string nexoDir) =>
        OutputManifest.Load(nexoDir)?.Files.Values.Where(e => OutputManifest.IsUnchanged(nexoDir, e)).Select(e => e.Path).ToList() ?? new();

    /// <summary>
    /// Moves the app's files (and its manifest) out of the output into a new folder next to it and returns that folder,
    /// ready for the recycle bin; edited and foreign files stay. Null when there was nothing to move.
    /// </summary>
    public static string? MoveOut(string nexoDir)
    {
        var files = AppFiles(nexoDir);
        if (files.Count == 0) return null;
        nexoDir = Path.GetFullPath(nexoDir).TrimEnd('\\', '/');
        var trash = nexoDir + " (cleaned " + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ")";
        foreach (var rel in files.Append(OutputManifest.RelPath))
        {
            var target = Path.Combine(trash, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(Path.Combine(nexoDir, rel), target);
        }
        RemoveEmptyDirs(nexoDir);
        return trash;
    }

    private static void RemoveEmptyDirs(string dir)
    {
        foreach (var d in Directory.GetDirectories(dir)) RemoveEmptyDirs(d);
        if (FileUtil.IsEmptyDir(dir)) Directory.Delete(dir);
    }
}
