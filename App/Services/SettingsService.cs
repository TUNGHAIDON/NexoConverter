using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using NexoConverter.Core;

namespace NexoConverter.App.Services;

public sealed class DefaultOptions
{
    public bool FixKnownBugs { get; set; } = true;
    public bool SanitizePack { get; set; } = true;
    public bool ZipOutput { get; set; }
    public ConflictMode Conflict { get; set; } = ConflictMode.Skip;
}

public sealed class HistoryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime Time { get; set; } = DateTime.Now;
    public string Input { get; set; } = "";
    public string OutputDir { get; set; } = "";
    public string OutputNexo { get; set; } = "";
    public string? ZipPath { get; set; }
    public List<string> Plugins { get; set; } = new();
    public int FilesWritten { get; set; }
    public int FilesSkipped { get; set; }
    public int FilesOverwritten { get; set; }
    public int Warnings { get; set; }
    public int Errors { get; set; }
    public double DurationSeconds { get; set; }
    /// <summary>"ok", "cancelled" or "failed".</summary>
    public string Status { get; set; } = "ok";
    public string? FailureMessage { get; set; }
    /// <summary>Relative (to OutputNexo) paths of the files this run produced; used by the push page.</summary>
    public List<string> ProducedFiles { get; set; } = new();
}

public sealed class AppSettings
{
    public string Language { get; set; } = "vi";
    public string Theme { get; set; } = "light";
    public DefaultOptions Defaults { get; set; } = new();
    public string? LastInput { get; set; }
    public string? LastOutputDir { get; set; }
    public string NixScpPath { get; set; } = @"D:\NixSCP\nixscp.exe";
    public string RemoteBasePath { get; set; } = "/plugins/Nexo";
    public string? LastSite { get; set; }
    public bool MergeConverterYml { get; set; } = true;
    /// <summary>Imported Nexo plugin jar (copied into the settings folder); null = built-in Nexo 1.19.1 profile.</summary>
    public string? NexoJarPath { get; set; }
    /// <summary>Layout scale of the main window content (0.9 – 1.5).</summary>
    public double UiScale { get; set; } = 1.0;
    public bool AutoCheckUpdates { get; set; } = true;
    public bool AutoInstallUpdates { get; set; }
    public DateTime? LastUpdateCheck { get; set; }
    public List<HistoryEntry> History { get; set; } = new();
}

/// <summary>Loads/saves %APPDATA%\NexoConverter\settings.json (atomic write).</summary>
public static class SettingsService
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    private static readonly object Gate = new();

    public static string Dir { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NexoConverter");
    public static string FilePath => Path.Combine(Dir, "settings.json");

    public static AppSettings Current { get; private set; } = new();

    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath))
                Current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings();
        }
        catch { Current = new AppSettings(); }
    }

    public static void Save()
    {
        string text;
        lock (Gate) text = JsonSerializer.Serialize(Current, Json);
        Task.Run(() =>
        {
            lock (Gate)
            {
                try
                {
                    Directory.CreateDirectory(Dir);
                    var tmp = FilePath + ".tmp";
                    File.WriteAllText(tmp, text);
                    File.Move(tmp, FilePath, true);
                }
                catch { /* settings are best-effort */ }
            }
        });
    }

    public static void AddHistory(HistoryEntry e)
    {
        Current.History.Insert(0, e);
        // keep the produced-file lists only for the latest runs to keep the file small
        for (int i = 0; i < Current.History.Count; i++)
            if (i >= 10) Current.History[i].ProducedFiles.Clear();
        if (Current.History.Count > 200) Current.History.RemoveRange(200, Current.History.Count - 200);
        Save();
    }
}
