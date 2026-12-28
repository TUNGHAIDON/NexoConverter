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

/// <summary>How a plain resource pack (no plugin configs) is brought into Nexo.</summary>
public enum PlainPackMode
{
    /// <summary>Treated as an ItemsAdder namespace and converted like one: items/itemsadder/&lt;pack&gt;/ (one item per
    /// custom model, same material + custom_model_data) and pack/external_packs/ItemsAdder/assets.</summary>
    ItemsAdder,
    /// <summary>Copied unchanged (CMD overrides included) to pack/external_packs/&lt;pack&gt;; no Nexo items.</summary>
    External,
    /// <summary>Native Nexo layout: items/&lt;pack&gt;.yml (one item per custom model, same material + custom_model_data)
    /// and pack/assets.</summary>
    Nexo,
}

/// <summary>Where the custom sounds of converted packs end up.</summary>
public enum SoundFormat
{
    /// <summary>sounds.json and .ogg files stay in the pack folder they came with.</summary>
    ItemsAdder,
    /// <summary>Nexo's sounds.yml + pack/assets/&lt;ns&gt;/sounds (see <see cref="SoundsConverter"/>).</summary>
    Nexo,
}

/// <summary>User-selectable options (Nexo's converter.yml flags plus app extras).</summary>
public sealed class ConvertOptions
{
    /// <summary>converter.yml convertItems: the master switch of every item kind (item configs).</summary>
    public bool ConvertItems { get; set; } = true;
    /// <summary>Glyph / font_images configs. (Nexo always converts these; the app lets the user skip them.)</summary>
    public bool ConvertGlyphs { get; set; } = true;
    /// <summary>Recipe configs.</summary>
    public bool ConvertRecipes { get; set; } = true;
    /// <summary>converter.yml convertResourcePack.</summary>
    public bool ConvertResourcePack { get; set; } = true;
    /// <summary>Oraxen settings.yml / mechanics.yml / messages (Nexo "Plugin settings"). Off: left out of the output.</summary>
    public bool ConvertSettings { get; set; } = true;
    /// <summary>Items whose CustomArmor/equippable is for horses, wolves, llamas, nautilus, saddles/harnesses.</summary>
    public bool ConvertMobArmor { get; set; } = true;
    /// <summary>Elytra items (material ELYTRA, glider component, CustomArmor.elytra).</summary>
    public bool ConvertElytras { get; set; } = true;
    /// <summary>Wearable player armor (CustomArmor layers, equippable asset_id, armor materials, trims).</summary>
    public bool ConvertPlayerArmor { get; set; } = true;
    /// <summary>sounds.yml + sound files / sounds.json in the pack.</summary>
    public bool ConvertSounds { get; set; } = true;
    /// <summary>How sounds are written.</summary>
    public SoundFormat SoundFormat { get; set; } = SoundFormat.ItemsAdder;
    /// <summary>paintings.yml, painting_variant items, textures/painting.</summary>
    public bool ConvertPaintings { get; set; } = true;
    /// <summary>jukebox_playable items (music discs) and the jukebox_playable part of sounds.yml.</summary>
    public bool ConvertMusicDiscs { get; set; } = true;
    /// <summary>dialogs/ folder.</summary>
    public bool ConvertDialogs { get; set; } = true;
    /// <summary>Furniture (Mechanics.furniture, IA behaviours.furniture).</summary>
    public bool ConvertFurniture { get; set; } = true;
    /// <summary>Custom blocks (Mechanics.custom_block/noteblock..., IA behaviours.block).</summary>
    public bool ConvertBlocks { get; set; } = true;
    /// <summary>Items of no other kind: weapons, tools, food, cosmetics...</summary>
    public bool ConvertPlainItems { get; set; } = true;
    /// <summary>
    /// Plain resource packs (folders/zips without a plugin: CMD overrides, item definitions). Off: those roots are not
    /// converted. The pack assets of ItemsAdder/Oraxen items are not affected (see <see cref="ConvertResourcePack"/>).
    /// </summary>
    public bool ConvertPlainPacks { get; set; } = true;
    /// <summary>How plain resource packs are converted (see <see cref="PlainPackMode"/>).</summary>
    public PlainPackMode PlainPackMode { get; set; } = PlainPackMode.ItemsAdder;
    /// <summary>Folders of loose models and textures (no assets/): built into a Nexo or ItemsAdder pack while the input
    /// is opened (see <see cref="LoosePack"/>), or left out. Passed to <see cref="InputSession.Open"/>.</summary>
    public LoosePackMode LoosePackMode { get; set; } = LoosePackMode.Off;

    /// <summary>Reads / writes the flag of one content feature.</summary>
    public bool this[ConvertFeature f]
    {
        get => f switch
        {
            ConvertFeature.Settings => ConvertSettings,
            ConvertFeature.ResourcePack => ConvertPlainPacks,
            ConvertFeature.Furniture => ConvertFurniture,
            ConvertFeature.Blocks => ConvertBlocks,
            ConvertFeature.PlainItems => ConvertPlainItems,
            ConvertFeature.Items => ConvertItems,
            ConvertFeature.MobArmor => ConvertMobArmor,
            ConvertFeature.Elytras => ConvertElytras,
            ConvertFeature.PlayerArmor => ConvertPlayerArmor,
            ConvertFeature.Glyphs => ConvertGlyphs,
            ConvertFeature.Sounds => ConvertSounds,
            ConvertFeature.Paintings => ConvertPaintings,
            ConvertFeature.MusicDiscs => ConvertMusicDiscs,
            ConvertFeature.Dialogs => ConvertDialogs,
            ConvertFeature.Recipes => ConvertRecipes,
            _ => true,
        };
        set
        {
            switch (f)
            {
                case ConvertFeature.Settings: ConvertSettings = value; break;
                case ConvertFeature.ResourcePack: ConvertPlainPacks = value; break;
                case ConvertFeature.Furniture: ConvertFurniture = value; break;
                case ConvertFeature.Blocks: ConvertBlocks = value; break;
                case ConvertFeature.PlainItems: ConvertPlainItems = value; break;
                case ConvertFeature.Items: ConvertItems = value; break;
                case ConvertFeature.MobArmor: ConvertMobArmor = value; break;
                case ConvertFeature.Elytras: ConvertElytras = value; break;
                case ConvertFeature.PlayerArmor: ConvertPlayerArmor = value; break;
                case ConvertFeature.Glyphs: ConvertGlyphs = value; break;
                case ConvertFeature.Sounds: ConvertSounds = value; break;
                case ConvertFeature.Paintings: ConvertPaintings = value; break;
                case ConvertFeature.MusicDiscs: ConvertMusicDiscs = value; break;
                case ConvertFeature.Dialogs: ConvertDialogs = value; break;
                case ConvertFeature.Recipes: ConvertRecipes = value; break;
            }
        }
    }
    /// <summary>
    /// true: apply the intended behaviour where Nexo 1.19.1's converter has known bugs (plus app improvements
    /// such as hat handling). false: reproduce the plugin's literal output.
    /// </summary>
    public bool FixKnownBugs { get; set; } = true;
    /// <summary>Repair model JSON that Nexo's pack reader rejects (e.g. invalid "parent"). Needs FixKnownBugs? No — independent.</summary>
    public bool SanitizePack { get; set; } = true;
    /// <summary>Resize flat item textures whose sides are not powers of two (Nexo: "bad resolution-ratio"). On by default (user choice 21/12); only flat item textures Nexo would blur are touched.</summary>
    public bool PowerOfTwoTextures { get; set; } = true;
    /// <summary>Client jar of the server's Minecraft version (<see cref="MinecraftClientJar"/>): vanilla item definitions are copied from it, glyphs on vanilla textures it lacks are left out. Null = plain model definitions.</summary>
    public string? VanillaJar { get; set; }
    /// <summary>Also write Nexo.zip next to the output Nexo folder.</summary>
    public bool ZipOutput { get; set; }
    /// <summary>Also add the converted items to MMOItems/item/ next to the output Nexo folder (<see cref="MmoItemsStep"/>).</summary>
    public bool MmoItems { get; set; }
    public ConflictMode Conflict { get; set; } = ConflictMode.Skip;
    /// <summary>Fixup ids (see <see cref="Fixups.Catalog"/>) not to run even when their group is on.</summary>
    public HashSet<string> DisabledFixups { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Nexo version profile of the target server; when set, only the fixups it lists run. Null = all fixups.</summary>
    public NexoVersionProfile? Profile { get; set; }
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
