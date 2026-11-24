using System;
using Godot;

/// <summary>Clan and alliance crests as the client sends them: a DDS file with DXT1 data, 16x12 for the clan, 8x12
/// for the alliance (RequestSetPledgeCrest / RequestSetAllyCrest). Any picture is scaled to that size first.</summary>
public static class Crest
{
    public static byte[]? FromFile(string path, int width, int height)
    {
        var image = Image.LoadFromFile(path);
        if (image is null || image.IsEmpty()) return null;
        image.Convert(Image.Format.Rgba8);
        image.Resize(width, height, Image.Interpolation.Lanczos);
        return Dds(image);
    }

    private static byte[] Dds(Image image)
    {
        int w = image.GetWidth(), h = image.GetHeight();
        int bw = (w + 3) / 4, bh = (h + 3) / 4;
        var data = new byte[128 + bw * bh * 8];
        void U32(int o, uint v) => BitConverter.GetBytes(v).CopyTo(data, o);
        // "DDS " + DDS_HEADER (124 bytes): caps, height, width, linear size, pixel format DXT1
        U32(0, 0x20534444);
        U32(4, 124);
        U32(8, 0x1 | 0x2 | 0x4 | 0x1000 | 0x80000);   // caps, height, width, pixel format, linear size
        U32(12, (uint)h);
        U32(16, (uint)w);
        U32(20, (uint)(bw * bh * 8));
        U32(76, 32);                                   // pixel format size
        U32(80, 0x4);                                  // FOURCC
        U32(84, 0x31545844);                           // "DXT1"
        U32(108, 0x1000);                              // texture
        int o = 128;
        for (int by = 0; by < bh; by++)
            for (int bx = 0; bx < bw; bx++, o += 8)
                Block(image, bx * 4, by * 4, data, o);
        return data;
    }

    private static ushort To565(Color c) => (ushort)(((int)(c.R * 31 + 0.5f) << 11) | ((int)(c.G * 63 + 0.5f) << 5) | (int)(c.B * 31 + 0.5f));

    private static Color From565(ushort v) => new(((v >> 11) & 31) / 31f, ((v >> 5) & 63) / 63f, (v & 31) / 31f);

    /// <summary>One 4x4 DXT1 block: the darkest and brightest colours as end points, each pixel the nearest of the
    /// four interpolated colours.</summary>
    private static void Block(Image image, int x0, int y0, byte[] dst, int o)
    {
        var px = new Color[16];
        for (int i = 0; i < 16; i++)
        {
            int x = Math.Min(x0 + i % 4, image.GetWidth() - 1), y = Math.Min(y0 + i / 4, image.GetHeight() - 1);
            px[i] = image.GetPixel(x, y);
        }
        Color lo = px[0], hi = px[0];
        foreach (var c in px)
        {
            if (c.Luminance < lo.Luminance) lo = c;
            if (c.Luminance > hi.Luminance) hi = c;
        }
        ushort c0 = To565(hi), c1 = To565(lo);
        if (c0 < c1) (c0, c1) = (c1, c0);
        if (c0 == c1 && c0 < 0xFFFF) c0++;
        var a = From565(c0);
        var b = From565(c1);
        var palette = new[] { a, b, a.Lerp(b, 1 / 3f), a.Lerp(b, 2 / 3f) };
        uint bits = 0;
        for (int i = 0; i < 16; i++)
        {
            int best = 0;
            float bd = float.MaxValue;
            for (int k = 0; k < 4; k++)
            {
                var p = palette[k];
                float d = (p.R - px[i].R) * (p.R - px[i].R) + (p.G - px[i].G) * (p.G - px[i].G) + (p.B - px[i].B) * (p.B - px[i].B);
                if (d < bd) { bd = d; best = k; }
            }
            bits |= (uint)best << (2 * i);
        }
        BitConverter.GetBytes(c0).CopyTo(dst, o);
        BitConverter.GetBytes(c1).CopyTo(dst, o + 2);
        BitConverter.GetBytes(bits).CopyTo(dst, o + 4);
    }
}
