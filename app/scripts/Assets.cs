using System.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using Godot;

/// <summary>Files converted from the HF client on the PC (tools\dat): terrain, textures and models.</summary>
public static class Assets
{
    public static readonly string Root = OS.GetName() == "Android"
        ? AndroidRoot()
        : System.Environment.GetEnvironmentVariable("L2_ASSETS") is { Length: > 0 } custom   // another client's files: tools\pc.ps1 -Variant
            ? custom.Replace((char)92, '/') : "D:/L2-MOBILE-CLIENT/assets";

    /// <summary>The app's folder on the shared storage (adb push puts files there); the private one if it cannot be made.</summary>
    private static string AndroidRoot()
    {
        const string shared = "/storage/emulated/0/Android/data/org.l2mobile.client/files/assets";
        try
        {
            Directory.CreateDirectory(shared);
            string probe = shared + "/.probe";
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return shared;
        }
        catch (Exception e)
        {
            GD.PrintErr($"No access to {shared}: {e.Message}");
            return OS.GetUserDataDir() + "/assets";
        }
    }

    public static bool Present => Directory.Exists(Root);

    /// <summary>After a teleport far away: lets go of the pictures of the world left behind (terrain, objects, models), keeping
    /// the interface ones; a phone kills the game when the memory only grows from town to town.</summary>
    public static string MemoryReport() =>
        $"static {OS.GetStaticMemoryUsage() / 1048576} MB, gc {GC.GetTotalMemory(false) / 1048576} MB, tex {RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.TextureMemUsed) / 1048576} MB, " +
        $"buf {RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.BufferMemUsed) / 1048576} MB, images {Images.Count}, textures {Textures.Count}";

    /// <summary>The biggest textures held (by key group and by single texture), with their size in memory: what to cut when the phone runs out.</summary>
    public static string TopTextures()
    {
        var groups = new Dictionary<string, (long Bytes, int Count)>();
        var big = new List<(long Bytes, string Key, string Info)>();
        foreach (var (k, t) in Textures.ToList())
        {
            if (t is null) continue;
            var img = t.GetImage();
            long bytes = img is null ? 0 : img.GetData().Length;
            string g = k.Split('/')[0] + (k.StartsWith("sys/") ? "/" + k.Split('/')[1] : "");
            var (b, c) = groups.GetValueOrDefault(g);
            groups[g] = (b + bytes, c + 1);
            big.Add((bytes, k, img is null ? "?" : $"{img.GetWidth()}x{img.GetHeight()} {img.GetFormat()}"));
        }
        var fmts = new Dictionary<string, int>();
        foreach (var (k, t) in Textures.ToList())
            if (t is not null && k.StartsWith("stex/")) { string f = t.GetImage()?.GetFormat().ToString() ?? "?"; fmts[f] = fmts.GetValueOrDefault(f) + 1; }
        return "stex formats: " + string.Join(", ", fmts.Select(x => $"{x.Key} {x.Value}")) + " | textures by group: " + string.Join(", ", groups.OrderByDescending(x => x.Value.Bytes).Take(8).Select(x => $"{x.Key} {x.Value.Bytes / 1048576} MB/{x.Value.Count}"))
            + " | biggest: " + string.Join("; ", big.OrderByDescending(x => x.Bytes).Take(6).Select(x => $"{x.Key} {x.Info} {x.Bytes / 1048576} MB"));
    }

    public static void PurgeWorld()
    {
        static bool Keep(string k) => k.StartsWith("ui/") || k.StartsWith("icons/") || k.StartsWith("sys/") || k.StartsWith("pc/");
        lock (Images) foreach (var k in Images.Keys.Where(k => !Keep(k)).ToList()) Images.Remove(k);
        foreach (var k in Textures.Keys.Where(k => !Keep(k)).ToList()) Textures.Remove(k);
    }

    /// <summary>ETC2 textures for the world: on the phone always; on the PC only when asked (L2_ETC2=1) to look at the result.</summary>
    private static readonly bool UseEtc2 = OS.GetName() == "Android" || System.Environment.GetEnvironmentVariable("L2_ETC2") == "1";

    private static int _dbg, _etcOk, _etcFail;
    private static readonly Dictionary<string, Texture2D?> Textures = new();
    private static readonly Dictionary<string, Image?> Images = new();

    /// <summary>Language table: x.en.tsv next to x.tsv for English/Español UI (western client tables).</summary>
    public static string Localized(string rel)
    {
        // Both en and es use western (.en) tables; only a legacy "ru" cfg would keep Russian TSV.
        if (GameSettings.Language != "ru")
        {
            string en = PathOf(System.IO.Path.ChangeExtension(rel, ".en" + System.IO.Path.GetExtension(rel)));
            if (System.IO.File.Exists(en)) return en;
        }
        return PathOf(rel);
    }

    public static string PathOf(string relative) => Path.Combine(Root, relative).Replace('\\', '/');

    private static Image? LoadEtc(string relative)
    {
        string p = PathOf("stex_etc/" + System.IO.Path.GetFileNameWithoutExtension(relative) + ".e2");
        if (!File.Exists(p)) return null;
        try
        {
            using var f = File.OpenRead(p);
            using var r = new BinaryReader(f);
            int w = r.ReadInt32(), h = r.ReadInt32(), fmt = r.ReadInt32(), mips = r.ReadInt32();
            var data = r.ReadBytes((int)(f.Length - 16));
            return Image.CreateFromData(w, h, mips != 0, (Image.Format)fmt, data);
        }
        catch (Exception) { return null; }
    }

    public static Image? LoadImage(string relative)
    {
        lock (Images)
            if (Images.TryGetValue(relative, out var cached)) return cached;
        Image? image = null;
        string path = PathOf(relative);
        // World textures come ETC2-compressed (tools: L2_ETCBAKE, assets/stex_etc/<name>.e2) where the build cannot compress by itself:
        // on the phone, and on the PC when L2_ETC2=1; a quarter of the memory of the same picture in RGBA8
        if (UseEtc2 && relative.StartsWith("stex/") && LoadEtc(relative) is { } etc)
        {
            lock (Images) Images[relative] = etc;
            return etc;
        }
        if (File.Exists(path))
        {
            image = Image.LoadFromFile(path);
            if (image is not null && !image.HasMipmaps()) image.GenerateMipmaps();
        }
        lock (Images) Images[relative] = image;
        return image;
    }

    private static readonly Dictionary<string, Texture2D?> Trimmed = new();

    /// <summary>A texture cut to its painted part: client UI textures often sit in a corner of a larger canvas
    /// (the client draws them with a UV region), e.g. the 34x34 system menu icons on a 64x64 texture.</summary>
    public static Texture2D? LoadTrimmed(string relative)
    {
        if (Trimmed.TryGetValue(relative, out var cached)) return cached;
        var image = LoadImage(relative);
        Texture2D? result = null;
        if (image is not null)
        {
            var used = image.GetUsedRect();
            var full = LoadTexture(relative);
            result = used.Size == image.GetSize() || used.Size.X == 0 ? full : new AtlasTexture { Atlas = full, Region = used };
        }
        Trimmed[relative] = result;
        return result;
    }

    public static Texture2D? LoadTexture(string relative)
    {
        if (Textures.TryGetValue(relative, out var cached)) return cached;
        var image = LoadImage(relative);
        if (System.Environment.GetEnvironmentVariable("L2_ETC2DBG") is not null && relative.Contains("stex") && _dbg++ < 6) GD.Print($"TEX key={relative} etc2={UseEtc2} compressed={image?.IsCompressed()} {image?.GetWidth()}x{image?.GetHeight()}");
        Texture2D? texture = image is null ? null : ImageTexture.CreateFromImage(image);
        Textures[relative] = texture;
        // the picture itself is only kept where it is read again (the terrain blends its layers, the UI is cut): the texture holds the rest
        if (texture is not null && !(relative.StartsWith("ui/") || relative.StartsWith("terrain/") || relative.StartsWith("textures/")))
            lock (Images) Images.Remove(relative);
        return texture;
    }
}
