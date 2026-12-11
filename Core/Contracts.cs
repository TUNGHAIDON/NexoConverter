using System.Text.RegularExpressions;

namespace NexoConverter.Core;

public enum LogLevel { Info, Success, Warn, Error }

/// <summary>Logging sink used by converters. Messages may contain MiniMessage tags like &lt;gold&gt;; UIs strip them.</summary>
public interface ILog
{
    void Log(LogLevel level, string message);

    /// <summary>Optional progress report: fraction 0..1 of the current converter, plus a short stage label.</summary>
    void Progress(double fraction, string stage) { }

    static string StripTags(string? s) =>
        s == null ? "" : Regex.Replace(s, "</?(gold|red|green|yellow|aqua|gray|white|dark_[a-z]+|bold|italic|b|i)>", "");
}

public static class LogExtensions
{
    public static void Info(this ILog l, string m) => l.Log(LogLevel.Info, m);
    public static void Success(this ILog l, string m) => l.Log(LogLevel.Success, m);
    public static void Warn(this ILog l, string m) => l.Log(LogLevel.Warn, m);
    public static void Error(this ILog l, string m) => l.Log(LogLevel.Error, m);
    public static void Error(this ILog l, string m, Exception? e) =>
        l.Log(LogLevel.Error, e == null ? m : $"{m} ({e.GetType().Name}: {e.Message})");
}

public sealed class ConsoleLog : ILog
{
    public void Log(LogLevel level, string message)
    {
        var line = $"[{level.ToString().ToUpperInvariant()}] {ILog.StripTags(message)}";
        if (level is LogLevel.Warn or LogLevel.Error) Console.Error.WriteLine(line); else Console.WriteLine(line);
    }
}

/// <summary>What to do when a converted file already exists in the output Nexo folder.</summary>
/// <para>Rename: config YAML is saved as name_1.yml, name_2.yml ...; identical files are skipped; pack assets are kept.</para>
public enum ConflictMode { Skip, Overwrite, Rename }

/// <summary>User-selectable options (Nexo's converter.yml flags plus app extras).</summary>
public sealed class ConvertOptions
{
    /// <summary>converter.yml convertItems (item configs).</summary>
    public bool ConvertItems { get; set; } = true;
    /// <summary>Glyph / font_images configs. (Nexo always converts these; the app lets the user skip them.)</summary>
    public bool ConvertGlyphs { get; set; } = true;
    /// <summary>Recipe configs.</summary>
    public bool ConvertRecipes { get; set; } = true;
    /// <summary>converter.yml convertResourcePack.</summary>
    public bool ConvertResourcePack { get; set; } = true;
    /// <summary>Oraxen settings.yml / sound.yml / messages.</summary>
    public bool ConvertSettings { get; set; } = true;
    /// <summary>
    /// true: apply the intended behaviour where Nexo 1.19.1's converter has known bugs (plus app improvements
    /// such as hat handling). false: reproduce the plugin's literal output.
    /// </summary>
    public bool FixKnownBugs { get; set; } = true;
    /// <summary>Repair model JSON that Nexo's pack reader rejects (e.g. invalid "parent"). Needs FixKnownBugs? No — independent.</summary>
    public bool SanitizePack { get; set; } = true;
    /// <summary>Also write Nexo.zip next to the output Nexo folder.</summary>
    public bool ZipOutput { get; set; }
    public ConflictMode Conflict { get; set; } = ConflictMode.Skip;
    /// <summary>
    /// Paths (relative to a detected plugin root, forward slashes, e.g. "contents/my_pack" or "items/foo.yml")
    /// that are removed from the work copy before conversion. Key = plugin root full path.
    /// </summary>
    public Dictionary<string, HashSet<string>> Excluded { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// A source-plugin converter, mirroring Nexo's in-plugin converters but working on files only.
/// <para><paramref name="workDir"/> is a private writable COPY of the plugin folder (= plugins/Nexo/converter/&lt;Plugin&gt;);
/// the converter may modify/delete freely inside it.</para>
/// <para><paramref name="nexoFolder"/> is an EMPTY staging Nexo folder owned by this run. The runner later merges it
/// into the user's output with the chosen <see cref="ConflictMode"/>. Converters therefore just write/copy their
/// results into it (Nexo's "copyRecursively(overwrite=false)" step becomes a plain copy into staging).</para>
/// </summary>
public interface IConverter
{
    /// <summary>"Oraxen" or "ItemsAdder".</summary>
    string Name { get; }

    /// <summary>True if dir looks like the root of this plugin's data folder.</summary>
    bool Detect(string dir);

    void Convert(string workDir, string nexoFolder, ConvertOptions options, ILog log, CancellationToken ct);
}
