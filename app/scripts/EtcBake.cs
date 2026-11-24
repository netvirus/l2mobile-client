using System;
using System.IO;
using Godot;

/// <summary>Offline conversion of the world textures to ETC2 (see Main: L2_ETCBAKE). File layout: int32 width, int32 height,
/// int32 Image.Format, int32 has mipmaps, then the image data (all mip levels).</summary>
public static class EtcBake
{
    public static void Run()
    {
        string src = Assets.PathOf("stex"), dst = Assets.PathOf("stex_etc");
        Directory.CreateDirectory(dst);
        int ok = 0, skip = 0, fail = 0;
        foreach (var file in Directory.GetFiles(src))
        {
            string name = Path.GetFileNameWithoutExtension(file);
            string ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext is not (".jpg" or ".png")) continue;
            string outPath = Path.Combine(dst, name + ".e2");
            if (File.Exists(outPath) && File.GetLastWriteTimeUtc(outPath) > File.GetLastWriteTimeUtc(file)) { skip++; continue; }
            var img = Image.LoadFromFile(file);
            if (img is null || img.GetWidth() < 16 || img.GetHeight() < 16) { fail++; continue; }
            if (img.IsCompressed()) img.Decompress();
            if (!img.HasMipmaps()) img.GenerateMipmaps();
            if (img.Compress(Image.CompressMode.Etc2, Image.CompressSource.Generic) != Error.Ok) { fail++; continue; }
            var data = img.GetData();
            using var f = File.Create(outPath);
            using var w = new BinaryWriter(f);
            w.Write(img.GetWidth()); w.Write(img.GetHeight()); w.Write((int)img.GetFormat()); w.Write(img.HasMipmaps() ? 1 : 0);
            w.Write(data);
            if (++ok % 1000 == 0) GD.Print($"etcbake: {ok}");
        }
        GD.Print($"etcbake done: {ok} written, {skip} up to date, {fail} failed");
    }
}
