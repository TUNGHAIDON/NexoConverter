using System.Windows.Media;
using System.Windows.Media.Imaging;
using NexoConverter.App.Services;
using NexoConverter.Core;

namespace NexoConverter.App.Controls;

/// <summary>
/// 16×16 pixel-art icons in a Minecraft-like style, drawn for this app (no game textures are used: those belong
/// to Mojang and cannot be redistributed). Each icon is a grid of palette letters; '.' is transparent.
/// Show them with RenderOptions.BitmapScalingMode="NearestNeighbor" so the pixels stay sharp.
/// </summary>
public static class PixelIcons
{
    private sealed record Def(string[] Rows, Dictionary<char, string> Palette);

    private static readonly Dictionary<string, ImageSource> Cache = new();

    /// <summary>The bundled item texture (<see cref="GameIcons"/>) when there is one, else the app's own pixel icon.</summary>
    public static ImageSource? Pick(string name) => GameIcons.Get(name) ?? Get(name);

    public static ImageSource? ForFeature(ConvertFeature f) => Pick(f switch
    {
        ConvertFeature.Settings => "settings",
        ConvertFeature.ResourcePack => "bundle",
        ConvertFeature.Furniture => "furniture",
        ConvertFeature.Items => "chest",
        ConvertFeature.PlainItems => "sword",
        ConvertFeature.Blocks => "block",
        ConvertFeature.Recipes => "crafting",
        ConvertFeature.PlayerArmor => "chestplate",
        ConvertFeature.MobArmor => "saddle",
        ConvertFeature.Elytras => "elytra",
        ConvertFeature.Glyphs => "glyph",
        ConvertFeature.Sounds => "note",
        ConvertFeature.Paintings => "painting",
        ConvertFeature.MusicDiscs => "disc",
        ConvertFeature.Dialogs => "book",
        _ => "block",
    });

    public static ImageSource? ForCategory(CategoryKind k) => Pick(k switch
    {
        CategoryKind.Items => "chest",
        CategoryKind.PlainItems => "sword",
        CategoryKind.Glyphs => "glyph",
        CategoryKind.Recipes => "crafting",
        CategoryKind.ResourcePack => "bundle",
        CategoryKind.Assets => "block",
        CategoryKind.Settings => "settings",
        CategoryKind.Armor => "chestplate",
        CategoryKind.Furniture => "furniture",
        _ => "chest",
    });

    public static IReadOnlyCollection<string> Names => Defs.Keys;

    public static ImageSource? Get(string name)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(name, out var img)) return img;
            if (!Defs.TryGetValue(name, out var def)) return null;
            img = Render(def);
            Cache[name] = img;
            return img;
        }
    }

    private static ImageSource Render(Def d)
    {
        const int N = 16;
        var px = new byte[N * N * 4];
        for (int y = 0; y < Math.Min(N, d.Rows.Length); y++)
        {
            var row = d.Rows[y];
            for (int x = 0; x < Math.Min(N, row.Length); x++)
            {
                if (!d.Palette.TryGetValue(row[x], out var hex)) continue;
                var c = (Color)ColorConverter.ConvertFromString(hex);
                int i = (y * N + x) * 4;
                px[i] = c.B; px[i + 1] = c.G; px[i + 2] = c.R; px[i + 3] = c.A;
            }
        }
        var bmp = BitmapSource.Create(N, N, 96, 96, PixelFormats.Bgra32, null, px, N * 4);
        bmp.Freeze();
        return bmp;
    }

    private static Dictionary<char, string> P(params (char, string)[] p) => p.ToDictionary(x => x.Item1, x => x.Item2);

    private static readonly Dictionary<string, Def> Defs = new()
    {
        ["sword"] = new(new[]
        {
            "................",
            ".............ww.",
            "............wWw.",
            "...........wWw..",
            "..........wWw...",
            ".........wWw....",
            "........wWw.....",
            "...gg..wWw......",
            "...gGgwWw.......",
            "....gGWw........",
            ".....gGg........",
            "....bbgGg.......",
            "...bbb.gg.......",
            "..bbb...........",
            ".kbb............",
            ".kk.............",
        }, P(('w', "#8C96A0"), ('W', "#E8EEF2"), ('g', "#8F6E12"), ('G', "#E0B43A"), ('b', "#7A5230"), ('k', "#3B2715"))),

        ["chestplate"] = new(new[]
        {
            "................",
            "..aaa......aaa..",
            ".aAAaa....aaAAa.",
            ".aAAAaaaaaaAAAa.",
            ".aAAAAAAAAAAAAa.",
            "..aAAAAAAAAAAa..",
            "...aAAAAAAAAa...",
            "...aAAAdAAAAa...",
            "...aAAAdAAAAa...",
            "...aAAAAAAAAa...",
            "...aAAAAAAAAa...",
            "...aAdAAAAdAa...",
            "...aAAAAAAAAa...",
            "...aaaaaaaaaa...",
            "................",
            "................",
        }, P(('a', "#4E5A66"), ('A', "#CFD8E0"), ('d', "#93A0AD"))),

        ["settings"] = new(new[]
        {
            "................",
            ".......oo.......",
            "...oo.oOOo.oo...",
            "...oOooOOooOo...",
            "....oOOOOOOo....",
            "..ooOOOiiOOOoo..",
            ".oOOOOi..iOOOOo.",
            "..oOOi....iOOo..",
            "..oOOi....iOOo..",
            ".oOOOOi..iOOOOo.",
            "..ooOOOiiOOOoo..",
            "....oOOOOOOo....",
            "...oOooOOooOo...",
            "...oo.oOOo.oo...",
            ".......oo.......",
            "................",
        }, P(('o', "#4B5563"), ('O', "#B4BCC6"), ('i', "#6B7280"))),

        ["block"] = new(new[]
        {
            "................",
            ".gggggggggggggg.",
            ".gGgggGggGgggGg.",
            ".gggGgggggGgggg.",
            ".dgdggdgdgdggdg.",
            ".dddgddddgddddd.",
            ".ddDddddDddddDd.",
            ".ddddddDddddddd.",
            ".dDdddddddDdddd.",
            ".ddddDddddddDdd.",
            ".dddddddDdddddd.",
            ".ddDddddddddDdd.",
            ".ddddddDddddddd.",
            ".dDddddddddDddd.",
            ".dddddddddddddd.",
            "................",
        }, P(('g', "#5FA83A"), ('G', "#3E7F28"), ('d', "#8B5A2B"), ('D', "#5E3B1A"))),

        ["crafting"] = new(new[]
        {
            "................",
            ".kkkkkkkkkkkkk..",
            ".kpppkpppkpppk..",
            ".kpppkpppkpppk..",
            ".kpppkpppkpppk..",
            ".kkkkkkkkkkkkk..",
            ".kpppkssskpppk..",
            ".kpppkssskpppk..",
            ".kpppkssskpppk..",
            ".kkkkkkkkkkkkk..",
            ".kpppkssskpppk..",
            ".kpppkssskpppk..",
            ".kpppkssskpppk..",
            ".kkkkkkkkkkkkk..",
            "................",
            "................",
        }, P(('k', "#5C3A1E"), ('p', "#C9A06E"), ('s', "#8B5A2B"))),

        ["saddle"] = new(new[]
        {
            "................",
            "................",
            "................",
            "....bbbbbbbb....",
            "..bbBBBBBBBBbb..",
            ".bBBBBBBBBBBBBb.",
            ".bBBbbbbbbbbBBb.",
            ".bBb........bBb.",
            "..b..........b..",
            "..k..........k..",
            "..k..........k..",
            ".kKk........kKk.",
            ".kkk........kkk.",
            "................",
            "................",
            "................",
        }, P(('b', "#5E3518"), ('B', "#A0643A"), ('k', "#4A4A4A"), ('K', "#B8B8B8"))),

        ["elytra"] = new(new[]
        {
            "................",
            "..eeee....eeee..",
            ".eEEEEe..eEEEEe.",
            ".eEEEEEeeEEEEEe.",
            ".eEEEEEEEEEEEEe.",
            ".eEEEfEEEEfEEEe.",
            "..eEEfEEEEfEEe..",
            "..eEEEfEEfEEEe..",
            "..eEEEfEEfEEEe..",
            "...eEEEffEEEe...",
            "...eEEE..EEEe...",
            "....eEE..EEe....",
            "....eEe..eEe....",
            ".....e....e.....",
            "................",
            "................",
        }, P(('e', "#4B4560"), ('E', "#A39BC8"), ('f', "#6E6790"))),

        ["glyph"] = new(new[]
        {
            "................",
            "....yyyyyyyy....",
            "...yYYYYYYYYy...",
            "..yYYYYYYYYYYy..",
            ".yYYYkkYYkkYYYy.",
            ".yYYYkkYYkkYYYy.",
            ".yYYYYYYYYYYYYy.",
            ".yYYYYYYYYYYYYy.",
            ".yYYkYYYYYYkYYy.",
            ".yYYYkYYYYkYYYy.",
            ".yYYYYkkkkYYYYy.",
            "..yYYYYYYYYYYy..",
            "...yYYYYYYYYy...",
            "....yyyyyyyy....",
            "................",
            "................",
        }, P(('y', "#A8740A"), ('Y', "#F5C542"), ('k', "#3B2A10"))),

        ["note"] = new(new[]
        {
            "................",
            ".........nnnn...",
            ".........nNNNn..",
            ".........n.NNNn.",
            ".........n...Nn.",
            ".........n....n.",
            ".........n......",
            ".........n......",
            ".........n......",
            ".....nnnnn......",
            "....nNNNNn......",
            "...nNNNNNn......",
            "...nNNNNNn......",
            "....nnnnn.......",
            "................",
            "................",
        }, P(('n', "#1F5F3A"), ('N', "#46B872"))),

        ["painting"] = new(new[]
        {
            "................",
            ".ffffffffffffff.",
            ".fssssssssssssf.",
            ".fssssssssuussf.",
            ".fssssssssuussf.",
            ".fssssssssssssf.",
            ".fsssshssssssssf",
            ".fssshhhssssssf.",
            ".fsshhhhhsssHsf.",
            ".fshhhhhhhsHHHf.",
            ".fhhhhhhhhHHHHf.",
            ".fhhhhhhhHHHHHf.",
            ".ffffffffffffff.",
            "................",
            "................",
            "................",
        }, P(('f', "#7A4E25"), ('s', "#86CDF2"), ('u', "#F7D046"), ('h', "#4FA33C"), ('H', "#2F7A28"))),

        ["disc"] = new(new[]
        {
            "................",
            ".....kkkkkk.....",
            "...kkKKKKKKkk...",
            "..kKKKKKKKKKKk..",
            "..kKKrrrrrrKKk..",
            ".kKKrRRRRRRrKKk.",
            ".kKKrRRkkRRrKKk.",
            ".kKKrRk..kRrKKk.",
            ".kKKrRk..kRrKKk.",
            ".kKKrRRkkRRrKKk.",
            ".kKKrRRRRRRrKKk.",
            "..kKKrrrrrrKKk..",
            "..kKKKKKKKKKKk..",
            "...kkKKKKKKkk...",
            ".....kkkkkk.....",
            "................",
        }, P(('k', "#151515"), ('K', "#3C3C3C"), ('r', "#9E2A1E"), ('R', "#E0513F"))),

        ["book"] = new(new[]
        {
            "................",
            "..bbbbbbbbbbb...",
            "..bBBBBBBBBBbw..",
            "..bBBBBBBBBBbww.",
            "..bBBgggggBBbww.",
            "..bBBBBBBBBBbww.",
            "..bBBgggggBBbww.",
            "..bBBBBBBBBBbww.",
            "..bBBBBBBBBBbww.",
            "..bBBBBBBBBBbww.",
            "..bBBBBBBBBBbww.",
            "..bBBBBBBBBBbww.",
            "..bbbbbbbbbbbww.",
            "...wwwwwwwwwwww.",
            "................",
            "................",
        }, P(('b', "#4A2511"), ('B', "#9B4422"), ('g', "#E2BC50"), ('w', "#EFE8D8"))),

        // a steaming cup, for the entries about .jar files
        ["java"] = new(new[]
        {
            "......r.........",
            ".......r..r.....",
            "......rr.r......",
            ".....rr..rr.....",
            ".....r....r.....",
            "......r..r......",
            "................",
            "..bbbbbbbbbbb...",
            "..bBBBBBBBBBbbb.",
            "..bBBBBBBBBBb.b.",
            "..bBBBBBBBBBb.b.",
            "..bBBBBBBBBBbbb.",
            "...bBBBBBBBb....",
            "....bbbbbbb.....",
            ".ssssssssssssss.",
            "...ssssssssss...",
        }, P(('r', "#E76F00"), ('b', "#2F5F85"), ('B', "#5382A1"), ('s', "#8FB4CC"))),

        ["chest"] = new(new[]
        {
            "................",
            "..cccccccccccc..",
            ".cCCCCCCCCCCCCc.",
            ".cCCCCCCCCCCCCc.",
            ".cCCCCCCCCCCCCc.",
            ".cccccciicccccc.",
            ".cCCCCCiiCCCCCc.",
            ".cCCCCCCCCCCCCc.",
            ".cCCCCCCCCCCCCc.",
            ".cCCCCCCCCCCCCc.",
            ".cCCCCCCCCCCCCc.",
            ".cCCCCCCCCCCCCc.",
            ".cccccccccccccc.",
            "................",
            "................",
            "................",
        }, P(('c', "#5C3A1E"), ('C', "#B07A3E"), ('i', "#C8CDD2"))),
    };
}

/// <summary>Icons of the sidebar, the convert tabs and the Utilities page cards (x:Static).</summary>
public static class UtilityIcons
{
    public static ImageSource? Bundle => PixelIcons.Pick("bundle");
    public static ImageSource? Link => PixelIcons.Pick("disc");
    public static ImageSource? Glyph => PixelIcons.Pick("glyph");
    public static ImageSource? Settings => PixelIcons.Pick("settings");
    public static ImageSource? Crafting => PixelIcons.Pick("crafting");
    public static ImageSource? Chest => PixelIcons.Pick("chest");
    public static ImageSource? Note => PixelIcons.Pick("note");
    public static ImageSource? Block => PixelIcons.Pick("block");
    public static ImageSource? Book => PixelIcons.Pick("book");
    public static ImageSource? Saddle => PixelIcons.Pick("saddle");
    public static ImageSource? Sword => PixelIcons.Pick("sword");
    public static ImageSource? Painting => PixelIcons.Pick("painting");
    public static ImageSource? Java => PixelIcons.Pick("java");
}
