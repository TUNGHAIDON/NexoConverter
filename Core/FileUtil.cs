using System.IO.Compression;
using System.Text;

namespace NexoConverter.Core;

/// <summary>File helpers mirroring Nexo's FileUtilsKt (port of the Java app's core/FileUtil.java) plus zip.</summary>
public static class FileUtil
{
    public static readonly UTF8Encoding Utf8NoBom = new(false);

    private static bool IsYml(string p)
    {
        try { return p.EndsWith(".yml", StringComparison.Ordinal) && new FileInfo(p).Length > 0; }
        catch { return false; }
    }

    /// <summary>listYamlFiles(dir, deep): only ".yml" (not ".yaml") files with length &gt; 0; deep = bottom-up.</summary>
    public static List<string> ListYamlFiles(string dir, bool deep)
    {
        if (!Directory.Exists(dir)) return new();
        if (!deep) return Directory.GetFiles(dir).Where(IsYml).OrderBy(p => p, StringComparer.Ordinal).ToList();
        return Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Where(IsYml)
            .OrderByDescending(p => p.Count(c => c == Path.DirectorySeparatorChar))
            .ThenBy(p => p, StringComparer.Ordinal).ToList();
    }

    /// <summary>Direct children (files and dirs), sorted. Missing dir -> empty.</summary>
    public static List<string> List(string dir) =>
        Directory.Exists(dir) ? Directory.GetFileSystemEntries(dir).OrderBy(p => p, StringComparer.Ordinal).ToList() : new();

    /// <summary>All files below dir (recursive), sorted.</summary>
    public static List<string> WalkFiles(string dir) =>
        Directory.Exists(dir) ? Directory.GetFiles(dir, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal).ToList() : new();

    public static string ReadText(string f)
    {
        var t = File.ReadAllText(f, Encoding.UTF8);
        return t.Length > 0 && t[0] == '\uFEFF' ? t[1..] : t;
    }

    public static void WriteText(string f, string text)
    {
        var dir = Path.GetDirectoryName(f);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(f, text, Utf8NoBom);
    }

    /// <summary>replaceText(file, old1, new1, old2, new2, ...) — sequential plain replace.</summary>
    public static void ReplaceText(string f, params string[] pairs)
    {
        var t = ReadText(f);
        for (int i = 0; i + 1 < pairs.Length; i += 2) t = t.Replace(pairs[i], pairs[i + 1], StringComparison.Ordinal);
        WriteText(f, t);
    }

    public static bool IsEmptyDir(string dir) => !Directory.Exists(dir) || !Directory.EnumerateFileSystemEntries(dir).Any();

    public static void DeleteRecursively(string p)
    {
        if (File.Exists(p)) { File.SetAttributes(p, FileAttributes.Normal); File.Delete(p); return; }
        if (!Directory.Exists(p)) return;
        foreach (var f in Directory.GetFiles(p, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(p, true);
    }

    /// <summary>Moves src (file or dir) to dst, merging directories.</summary>
    public static void Move(string src, string dst, bool overwrite)
    {
        if (Directory.Exists(src))
        {
            Directory.CreateDirectory(dst);
            foreach (var c in List(src)) Move(c, Path.Combine(dst, Path.GetFileName(c)), overwrite);
            DeleteRecursively(src);
        }
        else if (File.Exists(src))
        {
            if (File.Exists(dst) && !overwrite) return;
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Move(src, dst, true);
        }
    }

    /// <summary>Kotlin copyTo: throws IOException if target exists and !overwrite.</summary>
    public static void CopyFile(string src, string dst, bool overwrite)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        if (!overwrite && File.Exists(dst)) throw new IOException("File already exists: " + dst);
        File.Copy(src, dst, overwrite);
    }

    /// <summary>
    /// Kotlin copyRecursively(overwrite=false) with SKIP on existing files. onSkip(srcFile) is called for each
    /// skipped file. If overwrite is true, existing files are replaced and onOverwrite(srcFile) is called instead.
    /// </summary>
    public static void CopyRecursively(string src, string dst, Action<string>? onSkip = null, bool overwrite = false,
        Action<string>? onOverwrite = null, Func<string, bool>? include = null, CancellationToken ct = default)
    {
        if (File.Exists(src))
        {
            CopyOne(src, dst, onSkip, overwrite, onOverwrite);
            return;
        }
        if (!Directory.Exists(src)) return;
        Directory.CreateDirectory(dst);
        foreach (var d in Directory.GetDirectories(src, "*", SearchOption.AllDirectories))
        {
            var rel = Rel(src, d);
            if (include != null && !include(rel)) continue;
            Directory.CreateDirectory(Path.Combine(dst, rel));
        }
        foreach (var f in WalkFiles(src))
        {
            ct.ThrowIfCancellationRequested();
            var rel = Rel(src, f);
            if (include != null && !include(rel)) continue;
            CopyOne(f, Path.Combine(dst, rel), onSkip, overwrite, onOverwrite);
        }
    }

    private static void CopyOne(string f, string t, Action<string>? onSkip, bool overwrite, Action<string>? onOverwrite)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(t)!);
        if (File.Exists(t))
        {
            if (!overwrite) { onSkip?.Invoke(f); return; }
            onOverwrite?.Invoke(f);
        }
        File.Copy(f, t, true);
    }

    /// <summary>Extracts a zip into dir (zip-slip safe).</summary>
    /// <param name="progress">Optional: fraction 0..1 of the entries extracted so far.</param>
    public static void Unzip(string zip, string dir, CancellationToken ct = default, Action<double>? progress = null)
    {
        var root = Path.GetFullPath(dir);
        Directory.CreateDirectory(root);
        using var archive = ZipFile.OpenRead(zip);
        int n = archive.Entries.Count, i = 0;
        foreach (var e in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Invoke((double)i++ / Math.Max(1, n));
            var target = Path.GetFullPath(Path.Combine(root, e.FullName.Replace('\\', '/')));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new IOException("Unsafe zip entry: " + e.FullName);
            if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\')) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            e.ExtractToFile(target, true);
        }
    }

    /// <summary>Zips the contents of dir into zipFile (entries relative to dir, forward slashes).</summary>
    /// <param name="include">Optional filter on the forward-slash relative path; null = every file.</param>
    public static void Zip(string dir, string zipFile, Func<string, bool>? include = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(zipFile))!);
        if (File.Exists(zipFile)) File.Delete(zipFile);
        using var archive = ZipFile.Open(zipFile, ZipArchiveMode.Create);
        foreach (var f in WalkFiles(dir))
        {
            var rel = Rel(dir, f);
            if (include != null && !include(rel)) continue;
            archive.CreateEntryFromFile(f, rel, CompressionLevel.Optimal);
        }
    }

    /// <summary>True if both files exist and have identical bytes.</summary>
    public static bool SameContent(string a, string b)
    {
        try
        {
            var fa = new FileInfo(a); var fb = new FileInfo(b);
            if (!fa.Exists || !fb.Exists || fa.Length != fb.Length) return false;
            return File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
        }
        catch { return false; }
    }

    /// <summary>Relative path with forward slashes.</summary>
    public static string Rel(string baseDir, string p) => Path.GetRelativePath(baseDir, p).Replace('\\', '/');
}
