using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using NexoConverter.Core;

namespace NexoConverter.App.Services;

public sealed class DefaultOptions
{
    public bool FixKnownBugs { get; set; } = true;
    public bool SanitizePack { get; set; } = true;
    public bool PowerOfTwoTextures { get; set; } = true;
    public bool ZipOutput { get; set; }
    /// <summary>Also add the converted items to MMOItems/item next to the output Nexo folder.</summary>
    public bool MmoItems { get; set; }
    public ConflictMode Conflict { get; set; } = ConflictMode.Skip;
    public PlainPackMode PlainPack { get; set; } = PlainPackMode.ItemsAdder;
    public SoundFormat SoundFormat { get; set; } = SoundFormat.ItemsAdder;
    /// <summary>Folders of loose models + textures: left out, or built as a Nexo / ItemsAdder pack.</summary>
    public LoosePackMode LoosePack { get; set; } = LoosePackMode.Off;
    /// <summary>Content features switched off (ConvertFeature names); empty = everything is converted.</summary>
    public List<string> DisabledFeatures { get; set; } = new();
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
    /// <summary>Pack checks › Server log: server log path for nixscp --get.</summary>
    public string ServerLogPath { get; set; } = NexoConverter.Core.NixScpClient.DefaultLogPath;
    /// <summary>Pack checks › Server log: last analysed log file.</summary>
    public string? LastServerLog { get; set; }
    public string? LastSite { get; set; }
    /// <summary>Utilities: local Nexo folder (null = last output\Nexo).</summary>
    public string? UtilityNexoFolder { get; set; }
    /// <summary>Utilities › Text Effects: TEXT_EFFECT lines written into the pack (null = the pack's own).</summary>
    public string? TextEffectsConfig { get; set; }
    /// <summary>Utilities: which PackSquash build the server needs.</summary>
    public NexoConverter.Core.NexoUtilities.PackSquashPlatform PackSquashPlatform { get; set; }
    public bool MergeConverterYml { get; set; } = true;
    /// <summary>Imported Nexo plugin jar (copied into the settings folder); null = built-in Nexo 1.19.1 profile.</summary>
    public string? NexoJarPath { get; set; }
    /// <summary>Server jar (vanilla/Paper/Leaf) players join: its Minecraft version picks the client jar for checks and vanilla item definitions.</summary>
    public string? ServerJarPath { get; set; }
    /// <summary>Settings › reference check: input folder / zip.</summary>
    public string? ReferenceInput { get; set; }
    /// <summary>The user ticked "I accept the Minecraft EULA" for the reference check's local test server.</summary>
    public bool ReferenceEulaAccepted { get; set; }
    /// <summary>Layout scale of the main window content (0.9 – 1.5).</summary>
    public double UiScale { get; set; } = 1.0;
    public bool AutoCheckUpdates { get; set; } = true;
    public bool AutoInstallUpdates { get; set; }
    public DateTime? LastUpdateCheck { get; set; }
    /// <summary>Quick convert: the scan result section is collapsed.</summary>
    public bool ScanCollapsed { get; set; }
    /// <summary>Quick convert: category groups shown expanded (CategoryKind names).</summary>
    public List<string> ExpandedGroups { get; set; } = new();
    /// <summary>Utilities: sections the user opened (true) or closed (false); a missing one keeps its default.</summary>
    public Dictionary<string, bool> UtilitySections { get; set; } = new();
    public List<HistoryEntry> History { get; set; } = new();
}

/// <summary>
/// Loads/saves settings.json (atomic write) in %APPDATA%\NexoConverter, or in "&lt;exe dir&gt;\NexoConverter-Data" when
/// the app runs portable (see <see cref="IsPortable"/>).
/// </summary>
public static class SettingsService
{
    public const string PortableDataDir = "NexoConverter-Data";
    public const string PortableMarker = "portable.txt";

    /// <summary>Set by <see cref="InitPortable"/> at startup.</summary>
    public static bool IsPortable { get; private set; }

    /// <summary>
    /// Portable when the exe name contains "Portable" (NexoConverter-Portable-1.3.0.exe) or a portable.txt sits next to it.
    /// </summary>
    public static bool DetectPortable(string exePath)
    {
        if (string.IsNullOrEmpty(exePath)) return false;
        if (Path.GetFileNameWithoutExtension(exePath).Contains("Portable", StringComparison.OrdinalIgnoreCase)) return true;
        var dir = Path.GetDirectoryName(exePath);
        return dir != null && File.Exists(Path.Combine(dir, PortableMarker));
    }

    /// <summary>Path of the running exe (the single-file bundle, not a temp extraction).</summary>
    public static string ExePath => Environment.ProcessPath ?? System.Reflection.Assembly.GetEntryAssembly()?.Location ?? "";

    /// <summary>Switches <see cref="Dir"/> to &lt;exe dir&gt;\NexoConverter-Data when portable. Call before <see cref="Load"/>.</summary>
    public static void InitPortable(bool redirectDir = true)
    {
        IsPortable = DetectPortable(ExePath);
        if (IsPortable && redirectDir)
            Dir = Path.Combine(Path.GetDirectoryName(ExePath)!, PortableDataDir);
    }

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
        catch
        {
            Current = new AppSettings();
            // the next save replaces the unreadable file: keep it, it holds the history and paths
            try { File.Copy(FilePath, FilePath + ".bad", true); } catch { }
        }
    }

    private static Task _lastSave = Task.CompletedTask;
    /// <summary>Waits for a save still being written (app exit).</summary>
    public static void Flush() => _lastSave.Wait(2000);

    private static long _saved, _written;
    public static void Save()
    {
        string text; long seq;
        lock (Gate) { text = JsonSerializer.Serialize(Current, Json); seq = ++_saved; }
        _lastSave = Task.Run(() =>
        {
            lock (Gate)
            {
                if (seq <= _written) return;   // a newer save already ran: never write older text over it
                _written = seq;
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
