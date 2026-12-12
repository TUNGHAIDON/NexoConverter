using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NexoConverter.App.Services;

/// <summary>
/// Item icons read at run time from the Minecraft client jar installed on this computer (Prism Launcher, the
/// official launcher's .minecraft, or a jar the user picks). Nothing from the game is shipped with the app: the
/// textures stay in the user's own jar and are only held in memory. Without a jar the app falls back to its own
/// pixel icons (<see cref="Controls.PixelIcons"/>).
/// </summary>
public static partial class GameIcons
{
    /// <summary>Icon name (as in PixelIcons) → texture inside the client jar.</summary>
    private static readonly Dictionary<string, string> Textures = new()
    {
        ["sword"] = "item/diamond_sword",
        ["chestplate"] = "item/iron_chestplate",
        ["saddle"] = "item/saddle",
        ["elytra"] = "item/elytra",
        ["block"] = "block/grass_block_side",
        ["crafting"] = "block/crafting_table_front",
        ["settings"] = "block/command_block_front",
        ["glyph"] = "item/name_tag",
        ["note"] = "block/note_block",
        ["painting"] = "item/painting",
        ["disc"] = "item/music_disc_cat",
        ["book"] = "item/writable_book",
        ["chest"] = "block/barrel_side",
    };

    private static readonly object Gate = new();
    private static Dictionary<string, ImageSource>? _icons;
    private static string? _jar;

    /// <summary>Raised after the source changed (setting toggled, another jar picked): views re-read their icons.</summary>
    public static event Action? Changed;

    /// <summary>The jar the icons come from, or null (off, or no Minecraft found).</summary>
    public static string? ActiveJar { get { Ensure(); return _jar; } }

    public static ImageSource? Get(string name)
    {
        Ensure();
        lock (Gate) return _icons != null && _icons.TryGetValue(name, out var img) ? img : null;
    }

    /// <summary>Re-reads the jar from the current settings and notifies the views.</summary>
    public static void Reload()
    {
        lock (Gate) { _icons = null; _jar = null; }
        Ensure();
        Changed?.Invoke();
    }

    private static void Ensure()
    {
        lock (Gate)
        {
            if (_icons != null) return;
            _icons = new Dictionary<string, ImageSource>();
            var s = SettingsService.Current;
            if (!s.UseGameIcons) return;
            var jar = ResolveJar(s.MinecraftJarPath) ?? FindClientJars().FirstOrDefault()?.Path;
            if (jar == null) return;
            try
            {
                using var zip = ZipFile.OpenRead(jar);
                foreach (var (name, tex) in Textures)
                    if (zip.GetEntry($"assets/minecraft/textures/{tex}.png") is { } e && Load(e) is { } img)
                        _icons[name] = img;
                if (_icons.Count > 0) _jar = jar;
            }
            catch { _icons.Clear(); }
        }
    }

    /// <summary>Decodes one texture; animated strips (16×64…) keep their first square frame.</summary>
    private static ImageSource? Load(ZipArchiveEntry e)
    {
        try
        {
            using var ms = new MemoryStream();
            using (var s = e.Open()) s.CopyTo(ms);
            ms.Position = 0;
            var dec = new PngBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            BitmapSource bmp = dec.Frames[0];
            if (bmp.PixelHeight > bmp.PixelWidth) bmp = new CroppedBitmap(bmp, new Int32Rect(0, 0, bmp.PixelWidth, bmp.PixelWidth));
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }


    /// <summary>
    /// A path chosen by the user: a client jar, or a Prism Launcher / MultiMC instance folder (its mmc-pack.json
    /// names the Minecraft version; the jar is in the launcher's shared libraries folder). Null when nothing fits.
    /// </summary>
    public static string? ResolveJar(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (File.Exists(path)) return path;
        if (!Directory.Exists(path)) return null;
        var pack = Path.Combine(path, "mmc-pack.json");
        if (!File.Exists(pack)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(pack));
            var mc = doc.RootElement.GetProperty("components").EnumerateArray()
                .FirstOrDefault(c => c.TryGetProperty("uid", out var u) && u.GetString() == "net.minecraft");
            if (mc.ValueKind == System.Text.Json.JsonValueKind.Undefined || !mc.TryGetProperty("version", out var vv)) return null;
            var v = vv.GetString();
            // <launcher>/instances/<name> → <launcher>/libraries/com/mojang/minecraft/<v>/minecraft-<v>-client.jar
            var launcher = Directory.GetParent(path)?.Parent?.FullName;
            if (launcher == null || v == null) return null;
            var jar = Path.Combine(launcher, "libraries", "com", "mojang", "minecraft", v, $"minecraft-{v}-client.jar");
            return File.Exists(jar) ? jar : null;
        }
        catch { return null; }
    }
    public sealed record ClientJar(string Path, string Version, string Launcher);

    /// <summary>
    /// Minecraft client jars on this computer, newest version first: Prism Launcher / MultiMC libraries
    /// (…/libraries/com/mojang/minecraft/&lt;ver&gt;/minecraft-&lt;ver&gt;-client.jar) and the official launcher
    /// (.minecraft/versions/&lt;ver&gt;/&lt;ver&gt;.jar, vanilla release folders only).
    /// </summary>
    public static List<ClientJar> FindClientJars()
    {
        var list = new List<ClientJar>();
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach (var (root, launcher) in new[] { (Path.Combine(appData, "PrismLauncher"), "Prism Launcher"), (Path.Combine(appData, "MultiMC"), "MultiMC") })
        {
            var libs = Path.Combine(root, "libraries", "com", "mojang", "minecraft");
            if (!Directory.Exists(libs)) continue;
            foreach (var d in SafeDirs(libs))
            {
                var v = Path.GetFileName(d);
                var jar = Path.Combine(d, $"minecraft-{v}-client.jar");
                if (File.Exists(jar)) list.Add(new ClientJar(jar, v, launcher));
            }
        }
        var versions = Path.Combine(appData, ".minecraft", "versions");
        foreach (var d in SafeDirs(versions))
        {
            var v = Path.GetFileName(d);
            if (!ReleaseRx().IsMatch(v)) continue; // skip modded profiles (fabric-loader-…, forge…)
            var jar = Path.Combine(d, v + ".jar");
            if (File.Exists(jar)) list.Add(new ClientJar(jar, v, "Minecraft Launcher"));
        }
        return list.OrderByDescending(j => Ver(j.Version)).ToList();
    }

    private static Version Ver(string v)
    {
        var p = v.Split('.', '-').Take(3).Select(x => int.TryParse(x, out var n) ? n : 0).ToList();
        while (p.Count < 3) p.Add(0);
        return new Version(p[0], p[1], p[2]);
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.GetDirectories(dir) : Array.Empty<string>(); }
        catch { return Array.Empty<string>(); }
    }

    [GeneratedRegex(@"^\d+(\.\d+){1,2}$")] private static partial Regex ReleaseRx();
}
