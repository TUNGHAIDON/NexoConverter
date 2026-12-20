using System.Buffers.Binary;
using System.IO.Compression;

namespace NexoConverter.Core;

/// <summary>
/// Minimal PNG reader/writer for the texture fixups: non-interlaced, every color type, bit depths 1–16
/// (16-bit keeps the high byte). Pixels are RGBA, 4 bytes each, row by row.
/// </summary>
public static class Png
{
    private static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };

    public sealed record Image(int Width, int Height, byte[] Rgba);

    /// <summary>Width and height from the IHDR chunk, or null when the file is no PNG.</summary>
    public static (int W, int H)? Size(string path)
    {
        Span<byte> b = stackalloc byte[24];
        using var fs = File.OpenRead(path);
        if (fs.Read(b) < 24 || !b[..8].SequenceEqual(Signature)) return null;
        return (BinaryPrimitives.ReadInt32BigEndian(b[16..]), BinaryPrimitives.ReadInt32BigEndian(b[20..]));
    }

    /// <summary>Decodes a PNG; null for interlaced or malformed files (callers then leave the file alone).</summary>
    public static Image? Decode(byte[] data)
    {
        if (data.Length < 33 || !data.AsSpan(0, 8).SequenceEqual(Signature)) return null;
        int w = 0, h = 0, depth = 0, type = 0;
        byte[]? palette = null, trns = null;
        var idat = new MemoryStream();
        for (int p = 8; p + 12 <= data.Length;)
        {
            int len = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(p));
            if (len < 0 || p + 12 + len > data.Length) return null;
            var kind = System.Text.Encoding.ASCII.GetString(data, p + 4, 4);
            var body = data.AsSpan(p + 8, len);
            switch (kind)
            {
                case "IHDR":
                    w = BinaryPrimitives.ReadInt32BigEndian(body); h = BinaryPrimitives.ReadInt32BigEndian(body[4..]);
                    depth = body[8]; type = body[9];
                    if (body[12] != 0) return null; // interlaced
                    break;
                case "PLTE": palette = body.ToArray(); break;
                case "tRNS": trns = body.ToArray(); break;
                case "IDAT": idat.Write(body); break;
            }
            if (kind == "IEND") break;
            p += 12 + len;
        }
        int channels = type switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
        if (w <= 0 || h <= 0 || channels == 0 || (long)w * h > 64L * 1024 * 1024 || type == 3 && palette == null) return null;

        int bitsPerPixel = channels * depth, bpp = Math.Max(1, bitsPerPixel / 8), stride = (w * bitsPerPixel + 7) / 8;
        var raw = new byte[(stride + 1) * h];
        idat.Position = 0;
        using (var z = new ZLibStream(idat, CompressionMode.Decompress))
        {
            int read = 0, n;
            while (read < raw.Length && (n = z.Read(raw, read, raw.Length - read)) > 0) read += n;
            if (read < raw.Length) return null;
        }
        // unfilter in place
        var prev = new byte[stride];
        for (int y = 0; y < h; y++)
        {
            int o = y * (stride + 1);
            byte f = raw[o];
            var line = raw.AsSpan(o + 1, stride);
            for (int i = 0; i < stride; i++)
            {
                int a = i >= bpp ? line[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
                line[i] = (byte)(line[i] + f switch
                {
                    0 => 0, 1 => a, 2 => b, 3 => (a + b) / 2,
                    4 => Paeth(a, b, c),
                    _ => 0,
                });
            }
            if (f > 4) return null;
            line.CopyTo(prev);
        }

        var rgba = new byte[w * h * 4];
        int maxV = (1 << Math.Min(depth, 8)) - 1;
        for (int y = 0; y < h; y++)
        {
            int lo = y * (stride + 1) + 1;
            for (int x = 0; x < w; x++)
            {
                int d = (y * w + x) * 4;
                int Sample(int ch)
                {
                    if (depth == 16) return raw[lo + (x * channels + ch) * 2];
                    if (depth == 8) return raw[lo + x * channels + ch];
                    int bit = (x * channels + ch) * depth;
                    return (raw[lo + (bit >> 3)] >> (8 - depth - (bit & 7))) & maxV;
                }
                switch (type)
                {
                    case 0:
                    {
                        int g = Sample(0), v = depth < 8 ? g * 255 / maxV : g;
                        bool clear = trns is { Length: >= 2 } && (depth == 16 ? raw[lo + x * 2] == trns[0] && raw[lo + x * 2 + 1] == trns[1] : g == trns[1]);
                        rgba[d] = rgba[d + 1] = rgba[d + 2] = (byte)v; rgba[d + 3] = clear ? (byte)0 : (byte)255;
                        break;
                    }
                    case 2:
                        rgba[d] = (byte)Sample(0); rgba[d + 1] = (byte)Sample(1); rgba[d + 2] = (byte)Sample(2); rgba[d + 3] = 255;
                        break;
                    case 3:
                    {
                        int i = Sample(0);
                        if (i * 3 + 2 >= palette!.Length) return null;
                        rgba[d] = palette[i * 3]; rgba[d + 1] = palette[i * 3 + 1]; rgba[d + 2] = palette[i * 3 + 2];
                        rgba[d + 3] = trns != null && i < trns.Length ? trns[i] : (byte)255;
                        break;
                    }
                    case 4:
                        rgba[d] = rgba[d + 1] = rgba[d + 2] = (byte)Sample(0); rgba[d + 3] = (byte)Sample(1);
                        break;
                    case 6:
                        rgba[d] = (byte)Sample(0); rgba[d + 1] = (byte)Sample(1); rgba[d + 2] = (byte)Sample(2); rgba[d + 3] = (byte)Sample(3);
                        break;
                }
            }
        }
        return new Image(w, h, rgba);
    }

    /// <summary>RGBA 8-bit PNG, every row with the Sub filter (good enough for pixel art).</summary>
    public static byte[] Encode(Image img)
    {
        int stride = img.Width * 4;
        var raw = new byte[(stride + 1) * img.Height];
        for (int y = 0; y < img.Height; y++)
        {
            int o = y * (stride + 1);
            raw[o] = 1;
            for (int i = 0; i < stride; i++)
            {
                byte v = img.Rgba[y * stride + i];
                raw[o + 1 + i] = (byte)(v - (i >= 4 ? img.Rgba[y * stride + i - 4] : 0));
            }
        }
        var zs = new MemoryStream();
        using (var z = new ZLibStream(zs, CompressionLevel.SmallestSize, leaveOpen: true)) z.Write(raw);

        var ms = new MemoryStream();
        ms.Write(Signature);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, img.Width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), img.Height);
        ihdr[8] = 8; ihdr[9] = 6;
        Chunk(ms, "IHDR", ihdr);
        Chunk(ms, "IDAT", zs.ToArray());
        Chunk(ms, "IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

    /// <summary>Nearest-neighbour resize (keeps pixel art crisp).</summary>
    public static Image Resize(Image src, int w, int h)
    {
        var dst = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            int sy = (int)((long)y * src.Height / h);
            for (int x = 0; x < w; x++)
            {
                int sx = (int)((long)x * src.Width / w);
                Buffer.BlockCopy(src.Rgba, (sy * src.Width + sx) * 4, dst, (y * w + x) * 4, 4);
            }
        }
        return new Image(w, h, dst);
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static void Chunk(Stream s, string kind, byte[] body)
    {
        Span<byte> n = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(n, body.Length);
        s.Write(n);
        var head = System.Text.Encoding.ASCII.GetBytes(kind);
        s.Write(head);
        s.Write(body);
        BinaryPrimitives.WriteUInt32BigEndian(n, Crc(head, body));
        s.Write(n);
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    private static uint Crc(byte[] a, byte[] b)
    {
        uint c = 0xFFFFFFFFu;
        foreach (var x in a) c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
        foreach (var x in b) c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }
}
