// Packs a game files folder into paks for the APK and checks a built APK against the folder.
//   pack   <assets dir> <out dir> <version> [quality=6]   -> <out>/hfpack/hf_NN.pak + manifest.txt
//   verify <apk> <assets dir>                             -> every file in the APK's paks equals the folder's
// Pak "L2HP2": the magic, then one Brotli stream (16 MB window: similar models packed next to each other share
// data) of records [u16 path length, utf-8 path, u8 0, u64 size, u64 size, data], ended by a zero path length.
// Read by app/scripts/AssetUnpack.cs.
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

const long PakInput = 768L << 20;   // raw bytes per pak: each pak stays far below 2 GB after compression

if (args.Length >= 4 && args[0] == "pack") return Pack(args[1], args[2], args[3], args.Length > 4 ? int.Parse(args[4]) : 6);
if (args.Length == 3 && args[0] == "verify") return Verify(args[1], args[2]);
Console.Error.WriteLine("usage: pack <assets> <out> <version> [quality] | verify <apk> <assets>");
return 2;

static string[] Files(string src) => Directory.GetFiles(src, "*", SearchOption.AllDirectories)
    .Select(f => Path.GetRelativePath(src, f).Replace(Path.DirectorySeparatorChar, '/')).OrderBy(f => f, StringComparer.Ordinal).ToArray();

static int Pack(string src, string outDir, string version, int quality)
{
    string dest = Path.Combine(outDir, "hfpack");
    Directory.CreateDirectory(dest);
    var files = Files(src);
    var paks = new List<string>();
    long total = 0, inPak = 0;
    FileStream? pak = null; Stream? br = null; BinaryWriter? w = null;
    void Close() { if (w is null) return; w.Write((ushort)0); w.Flush(); br!.Dispose(); pak!.Dispose(); w = null; }
    var started = DateTime.Now;
    foreach (var rel in files)
    {
        var data = File.ReadAllBytes(Path.Combine(src, rel));
        if (w is null || inPak + data.Length > PakInput && inPak > 0)
        {
            Close();
            string name = $"hf_{paks.Count:D2}.pak";
            paks.Add(name);
            pak = new FileStream(Path.Combine(dest, name), FileMode.Create);
            pak.Write("L2HP2"u8);
            br = BrotliOut.Make(pak, quality);
            w = new BinaryWriter(br, Encoding.UTF8, true);
            inPak = 0;
        }
        var path = Encoding.UTF8.GetBytes(rel);
        w!.Write((ushort)path.Length); w.Write(path); w.Write((byte)0); w.Write((ulong)data.Length); w.Write((ulong)data.Length);
        w.Write(data);
        inPak += data.Length; total += data.Length;
    }
    Close();
    File.WriteAllText(Path.Combine(dest, "manifest.txt"), $"{version} {total} {files.Length}\n" + string.Concat(paks.Select(p => p + "\n")));
    long packed = paks.Sum(p => new FileInfo(Path.Combine(dest, p)).Length);
    Console.WriteLine($"{files.Length} files, {total >> 20} MB -> {paks.Count} paks {packed >> 20} MB in {(DateTime.Now - started).TotalSeconds:F0} s");
    return 0;
}

static int Verify(string apk, string src)
{
    using var zip = ZipFile.OpenRead(apk);
    var manifest = new StreamReader(zip.GetEntry("assets/hfpack/manifest.txt")!.Open()).ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    Console.WriteLine("manifest: " + manifest[0]);
    var seen = new HashSet<string>(); int ok = 0, bad = 0;
    foreach (var name in manifest.Skip(1))
    {
        var e = zip.GetEntry("assets/hfpack/" + name)!;
        using var s = e.Open();
        var magic = new byte[5]; s.ReadExactly(magic);
        if (Encoding.ASCII.GetString(magic) != "L2HP2") throw new Exception("bad magic " + name);
        using var br = new BrotliStream(s, CompressionMode.Decompress);
        using var r = new BinaryReader(br, Encoding.UTF8);
        int n0 = 0;
        while (true)
        {
            int n = r.ReadUInt16(); if (n == 0) break;
            string rel = Encoding.UTF8.GetString(r.ReadBytes(n));
            r.ReadByte(); long size = (long)r.ReadUInt64(); r.ReadUInt64();
            var data = r.ReadBytes(checked((int)size));
            var file = Path.Combine(src, rel);
            if (File.Exists(file) && data.Length == size && SHA1.HashData(data).AsSpan().SequenceEqual(SHA1.HashData(File.ReadAllBytes(file)))) ok++;
            else { bad++; Console.WriteLine("DIFF " + rel); }
            seen.Add(rel); n0++;
        }
        Console.WriteLine($"{name}: {e.Length} bytes, {n0} files ok");
    }
    var all = Files(src);
    int missing = all.Count(f => !seen.Contains(f));
    Console.WriteLine($"files ok {ok}, bad {bad}, source files {all.Length}, missing {missing}");
    return bad == 0 && missing == 0 ? 0 : 1;
}

/// <summary>A write stream that Brotli-compresses with a chosen quality and window (BrotliStream has neither).</summary>
sealed class BrotliOut : Stream
{
    private readonly Stream _inner; private BrotliEncoder _enc; private readonly byte[] _buf = new byte[1 << 20];
    private BrotliOut(Stream inner, int quality) { _inner = inner; _enc = new BrotliEncoder(quality, 24); }
    public static BrotliOut Make(Stream inner, int quality) => new(inner, quality);
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> data)
    {
        while (true)
        {
            var st = _enc.Compress(data, _buf, out int read, out int written, false);
            _inner.Write(_buf, 0, written); data = data[read..];
            if (st == System.Buffers.OperationStatus.DestinationTooSmall) continue;
            if (data.IsEmpty) break;
        }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            while (true)
            {
                var st = _enc.Compress(ReadOnlySpan<byte>.Empty, _buf, out _, out int written, true);
                _inner.Write(_buf, 0, written);
                if (st == System.Buffers.OperationStatus.Done) break;
            }
            _enc.Dispose();
        }
        base.Dispose(disposing);
    }
    public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => _inner.Flush();
    public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
    public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
    public override void SetLength(long v) => throw new NotSupportedException();
}
