using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NexoConverter.App.Services;

/// <summary>
/// Item icons shipped with the app (Assets/Icons/*.png, 16×16 redrawn item textures). Names match
/// <see cref="Controls.PixelIcons"/>; a name without a PNG falls back to the app's own pixel icon.
/// </summary>
public static class GameIcons
{
    private static readonly string[] Names =
    {
        "sword", "chestplate", "saddle", "elytra", "block", "crafting", "settings", "glyph", "note",
        "painting", "disc", "book", "chest", "bundle", "furniture",
    };

    private static readonly object Gate = new();
    private static Dictionary<string, ImageSource>? _icons;

    public static ImageSource? Get(string name)
    {
        lock (Gate)
        {
            _icons ??= LoadAll();
            return _icons.TryGetValue(name, out var img) ? img : null;
        }
    }

    private static Dictionary<string, ImageSource> LoadAll()
    {
        var d = new Dictionary<string, ImageSource>();
        foreach (var n in Names)
            if (Load(n) is { } img) d[n] = img;
        return d;
    }

    /// <summary>Decodes one icon; animated strips (16×64…) keep their first square frame.</summary>
    private static ImageSource? Load(string name)
    {
        try
        {
            var info = Application.GetResourceStream(new Uri($"pack://application:,,,/Assets/Icons/{name}.png"));
            if (info == null) return null;
            using var s = info.Stream;
            var dec = new PngBitmapDecoder(s, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            BitmapSource bmp = dec.Frames[0];
            if (bmp.PixelHeight > bmp.PixelWidth) bmp = new CroppedBitmap(bmp, new Int32Rect(0, 0, bmp.PixelWidth, bmp.PixelWidth));
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }
}
