using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;
using Godot;

/// <summary>
/// The full build carries the game files inside the APK (assets/hfpack/*.pak, see tools\pack_hf.py). On the first
/// start, or when the folder holds another set, they are unpacked into <see cref="Assets.Root"/> with a progress
/// screen; after that the game reads the folder as usual. The set's version is written last
/// (Root/.bundle_version), so an interrupted unpack starts over on the next launch.
/// Pak format: "L2HP1", then records [u16 path length, utf-8 path, u8 method (0 stored, 1 raw deflate),
/// u64 size, u64 stored size, data], ended by a zero path length. "L2HP2" (tools\packer): the magic, then those records
/// (all stored) in one Brotli stream.
/// </summary>
public partial class AssetUnpack : CanvasLayer
{
    private const string PackDir = "res://hfpack";
    private const string VersionFile = ".bundle_version";

    public event Action? Done;

    private readonly string _version;
    private readonly long _total;
    private readonly string[] _paks;
    private long _written;
    private volatile string? _error;
    private volatile bool _finished;
    private Label _label = null!;
    private ProgressBar _bar = null!;

    private AssetUnpack(string version, long total, string[] paks)
    {
        _version = version;
        _total = Math.Max(1, total);
        _paks = paks;
        Layer = 100;
    }

    /// <summary>The unpack screen when the APK has a set of game files that is not in the folder yet, else null.</summary>
    public static AssetUnpack? IfNeeded()
    {
        string manifest = PackDir + "/manifest.txt";
        if (OS.GetName() != "Android") return null;   // the PC build reads D:/L2-MOBILE-CLIENT/assets directly
        if (!Godot.FileAccess.FileExists(manifest)) return null;
        var lines = Godot.FileAccess.GetFileAsString(manifest).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length < 2) return null;
        // first line: <version> <total bytes> <files>; then the pak names
        var head = lines[0].Split(' ');
        string version = head[0];
        long total = head.Length > 1 && long.TryParse(head[1], out var t) ? t : 0;
        try
        {
            string marker = Path.Combine(Assets.Root, VersionFile);
            if (System.IO.File.Exists(marker) && System.IO.File.ReadAllText(marker).Trim() == version) return null;
        }
        catch (Exception) { }
        return new AssetUnpack(version, total, lines[1..]);
    }

    public override void _Ready()
    {
        var root = new Control { MouseFilter = Control.MouseFilterEnum.Stop };
        root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(root);
        root.AddChild(new ColorRect { Color = new Color(0.05f, 0.05f, 0.07f), AnchorRight = 1, AnchorBottom = 1 });
        _label = new Label
        {
            AnchorLeft = 0.1f, AnchorRight = 0.9f, AnchorTop = 0.5f, AnchorBottom = 0.5f, OffsetTop = -70, OffsetBottom = -10,
            HorizontalAlignment = HorizontalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Text = "Первый запуск: распаковка игровых файлов...",
        };
        _label.AddThemeFontSizeOverride("font_size", 22);
        root.AddChild(_label);
        _bar = new ProgressBar { AnchorLeft = 0.2f, AnchorRight = 0.8f, AnchorTop = 0.5f, AnchorBottom = 0.5f, OffsetTop = 10, OffsetBottom = 40, MaxValue = 100 };
        root.AddChild(_bar);
        Task.Run(Unpack);
    }

    public override void _Process(double delta)
    {
        if (_error is { } error)
        {
            _label.Text = "Не удалось распаковать игровые файлы:\n" + error + "\nОсвободите место и перезапустите игру.";
            SetProcess(false);
            return;
        }
        long written = System.Threading.Interlocked.Read(ref _written);
        _bar.Value = 100.0 * written / _total;
        _label.Text = $"Первый запуск: распаковка игровых файлов...\n{written / 1048576:N0} из {_total / 1048576:N0} МБ";
        if (_finished)
        {
            SetProcess(false);
            Done?.Invoke();
        }
    }

    private void Unpack()
    {
        try
        {
            string root = Assets.Root;
            try
            {
                long free = new DriveInfo(root).AvailableFreeSpace;
                if (free > 0 && free < _total + (200L << 20))
                    throw new IOException($"нужно {_total / 1048576:N0} МБ свободного места, есть {free / 1048576:N0} МБ");
            }
            catch (IOException) { throw; }
            catch (Exception) { }   // no free space info: try anyway
            // another set's files must not mix in (as tools\install-hf.ps1 empties the folder)
            if (Directory.Exists(root)) Directory.Delete(root, true);
            Directory.CreateDirectory(root);
            var buffer = new byte[1 << 20];
            foreach (string pak in _paks)
            {
                using var file = Godot.FileAccess.Open(PackDir + "/" + pak, Godot.FileAccess.ModeFlags.Read)
                    ?? throw new IOException("нет " + pak + " в APK: " + Godot.FileAccess.GetOpenError());
                using var raw = new GodotStream(file);
                var magic = new byte[5];
                raw.ReadExactly(magic);
                // L2HP1: records as they are; L2HP2: the records in one Brotli stream (tools\packer)
                using Stream input = Encoding.ASCII.GetString(magic) switch
                {
                    "L2HP1" => raw,
                    "L2HP2" => new BrotliStream(raw, CompressionMode.Decompress, leaveOpen: true),
                    _ => throw new IOException("испорчен " + pak),
                };
                using var reader = new BinaryReader(input, Encoding.UTF8, leaveOpen: true);
                while (true)
                {
                    int pathLength = reader.ReadUInt16();
                    if (pathLength == 0) break;
                    string rel = Encoding.UTF8.GetString(reader.ReadBytes(pathLength));
                    int method = reader.ReadByte();
                    long size = (long)reader.ReadUInt64();
                    long stored = (long)reader.ReadUInt64();
                    string path = Path.Combine(root, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using (var output = new FileStream(path, FileMode.Create, System.IO.FileAccess.Write, FileShare.None, 1 << 16))
                    {
                        var part = new SubStream(input, stored);
                        Stream source = method == 1 ? new DeflateStream(part, CompressionMode.Decompress, leaveOpen: true) : part;
                        long left = size;
                        while (left > 0)
                        {
                            int n = source.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                            if (n <= 0) throw new IOException("обрыв файла " + rel);
                            output.Write(buffer, 0, n);
                            left -= n;
                        }
                        part.SkipRest();
                    }
                    System.Threading.Interlocked.Add(ref _written, size);
                }
            }
            System.IO.File.WriteAllText(Path.Combine(root, VersionFile), _version);
            _finished = true;
        }
        catch (Exception e)
        {
            GD.PrintErr("Asset unpack failed: " + e);
            _error = e.Message;
        }
    }

    /// <summary>A Godot file (an asset in the APK on Android) as a forward-only .NET stream.</summary>
    private sealed class GodotStream(Godot.FileAccess file) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => (long)file.GetLength();
        public override long Position { get => (long)file.GetPosition(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count == 0) return 0;
            byte[] data = file.GetBuffer(count);
            Array.Copy(data, 0, buffer, offset, data.Length);
            return data.Length;
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>The next <c>length</c> bytes of a stream.</summary>
    private sealed class SubStream(Stream inner, long length) : Stream
    {
        private long _left = length;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => length - _left; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_left <= 0) return 0;
            int n = inner.Read(buffer, offset, (int)Math.Min(count, _left));
            if (n <= 0) throw new EndOfStreamException();
            _left -= n;
            return n;
        }
        public void SkipRest()
        {
            var skip = new byte[1 << 16];
            while (_left > 0) Read(skip, 0, skip.Length);
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
