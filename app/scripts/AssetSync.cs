using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using HttpClient = System.Net.Http.HttpClient;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Godot;

/// <summary>
/// Keeps <see cref="Assets.Root"/> equal to the set of game files on the server, so the APK carries only the code.
/// At every start, before anything reads the folder: downloads &lt;url&gt;/manifest.gz (tools\assetsync\make_manifest.py),
/// checks each listed file by size (and by SHA-1 when it is new or changed), downloads the missing and different
/// ones from &lt;url&gt;/files/&lt;path&gt; with a progress screen and removes the files the set no longer has.
/// Manifest: first line "L2AM1 &lt;set version&gt; &lt;total bytes&gt; &lt;files&gt;", then "&lt;sha1&gt;\t&lt;size&gt;\t&lt;path&gt;" lines.
/// Local state in Root: .assetsync.idx (sha1, size, mtime, path of every checked file; appended while downloading,
/// so an interrupted sync goes on where it stopped) and .assetsync.ok (the manifest's hash after a complete sync).
/// Without the server the game starts with the files it has when a sync was ever complete.
/// URL: L2_ASSET_URL, else user://settings.cfg [assets] url, else project setting l2/assets_url; empty = off.
/// Off on the PC unless L2_ASSET_URL is set (then L2_ASSETS names the folder to fill).
/// UI strings use English keys; runtime language is Español or Русский.
/// </summary>
public partial class AssetSync : CanvasLayer
{
    private const string IndexFile = ".assetsync.idx";
    private const string OkFile = ".assetsync.ok";
    private const int Workers = 6;

    public event Action? Done;

    private readonly string _url;
    private readonly string _root = Assets.Root;
    private readonly CancellationTokenSource _stop = new();

    // shown by _Process, written by the sync thread
    private volatile string _stage = "Checking game files...";
    private volatile string? _error;
    private volatile bool _finished, _canPlayOffline;
    private long _done, _total = 1, _filesDone, _filesTotal;
    private readonly System.Diagnostics.Stopwatch _clock = new();

    private Label _label = null!;
    private ProgressBar _bar = null!;
    private HBoxContainer _buttons = null!;

    private AssetSync(string url)
    {
        _url = url.TrimEnd('/');
        Layer = 100;
    }

    /// <summary>The sync screen when a server is set, else null (the game reads the folder as it is).</summary>
    public static AssetSync? IfNeeded()
    {
        string? env = System.Environment.GetEnvironmentVariable("L2_ASSET_URL");
        if (OS.GetName() != "Android" && string.IsNullOrEmpty(env)) return null;
        string url = env ?? "";
        if (url.Length == 0)
        {
            var cfg = new ConfigFile();
            if (cfg.Load("user://settings.cfg") == Error.Ok) url = cfg.GetValue("assets", "url", "").AsString();
        }
        if (url.Length == 0) url = ProjectSettings.GetSetting("l2/assets_url", "").AsString();
        return url.Length == 0 ? null : new AssetSync(url);
    }

    public override void _Ready()
    {
        var root = new Control { MouseFilter = Control.MouseFilterEnum.Stop };
        root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(root);
        root.AddChild(new ColorRect { Color = new Color(0.05f, 0.05f, 0.07f), AnchorRight = 1, AnchorBottom = 1 });
        _label = new Label
        {
            AnchorLeft = 0.08f, AnchorRight = 0.92f, AnchorTop = 0.5f, AnchorBottom = 0.5f, OffsetTop = -110, OffsetBottom = -10,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        _label.AddThemeFontSizeOverride("font_size", 22);
        root.AddChild(_label);
        _bar = new ProgressBar { AnchorLeft = 0.15f, AnchorRight = 0.85f, AnchorTop = 0.5f, AnchorBottom = 0.5f, OffsetTop = 10, OffsetBottom = 42, MaxValue = 100 };
        root.AddChild(_bar);
        _buttons = new HBoxContainer { AnchorLeft = 0.2f, AnchorRight = 0.8f, AnchorTop = 0.5f, AnchorBottom = 0.5f, OffsetTop = 70, OffsetBottom = 130, Alignment = BoxContainer.AlignmentMode.Center, Visible = false };
        _buttons.AddThemeConstantOverride("separation", 30);
        root.AddChild(_buttons);
        AddButton("Retry", Restart);
        AddButton("Play without update", () => Finish(), offline: true);
        Restart();
    }

    private void AddButton(string text, Action onPress, bool offline = false)
    {
        var b = new Button { Text = text, CustomMinimumSize = new Vector2(260, 56), Name = offline ? "Offline" : "Retry" };
        b.AddThemeFontSizeOverride("font_size", 22);
        b.Pressed += onPress;
        _buttons.AddChild(b);
    }

    private void Restart()
    {
        _error = null;
        _buttons.Visible = false;
        _bar.Visible = true;
        SetProcess(true);
        Task.Run(Sync);
    }

    private void Finish()
    {
        SetProcess(false);
        _stop.Cancel();
        Done?.Invoke();
    }

    public override void _Process(double delta)
    {
        if (_error is { } error)
        {
            _label.Text = error;
            _bar.Visible = false;
            _buttons.Visible = true;
            _buttons.GetNode<Button>("Offline").Visible = _canPlayOffline;
            SetProcess(false);
            return;
        }
        long done = Interlocked.Read(ref _done), total = Math.Max(1, Interlocked.Read(ref _total));
        _bar.Value = 100.0 * done / total;
        string text = _stage;
        if (_filesTotal > 0)
        {
            double seconds = Math.Max(0.5, _clock.Elapsed.TotalSeconds);
            double speed = done / seconds;
            text += $"\n{done / 1048576.0:N0} of {total / 1048576.0:N0} MB, files {Interlocked.Read(ref _filesDone):N0} of {_filesTotal:N0}";
            if (_clock.IsRunning && speed > 1) text += $"\n{speed / 1048576:N1} MB/s, ~{TimeSpan.FromSeconds((total - done) / speed):hh\\:mm\\:ss} left";
        }
        _label.Text = text;
        if (_finished) Finish();
    }

    private sealed record Entry(string Sha1, long Size, string Path);
    private sealed record Known(string Sha1, long Size, long Mtime);

    private void Sync()
    {
        try
        {
            _filesTotal = 0;
            Directory.CreateDirectory(_root);
            string okPath = System.IO.Path.Combine(_root, OkFile);
            _canPlayOffline = File.Exists(okPath);
            using var http = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = Workers, AutomaticDecompression = System.Net.DecompressionMethods.GZip })
            { Timeout = TimeSpan.FromMinutes(30) };

            // files may come gzip-encoded (the server keeps compressible ones as <path>.gz): unpacked here, so size and
            // SHA-1 are checked on the real file; manifest.gz is served without Content-Encoding and stays packed
            // 1. the server's list
            _stage = "Checking for game file updates...";
            byte[] packed;
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                cts.CancelAfter(TimeSpan.FromSeconds(60));
                packed = http.GetByteArrayAsync(_url + "/manifest.gz", cts.Token).GetAwaiter().GetResult();
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException)
            {
                GD.PrintErr("Asset sync: no manifest: " + e.Message);
                if (_canPlayOffline && File.Exists(okPath)) { _finished = true; return; }   // no network: play with what is there
                throw new IOException("Cannot reach the game file server (" + e.Message + ").\nCheck your connection and try again.");
            }
            string manifestHash = Convert.ToHexString(SHA1.HashData(packed));
            string text;
            using (var gz = new GZipStream(new MemoryStream(packed), CompressionMode.Decompress))
            using (var reader = new StreamReader(gz, Encoding.UTF8)) text = reader.ReadToEnd();
            var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var head = lines[0].Trim().Split(' ');
            if (head[0] != "L2AM1") throw new IOException("Unknown file list format on the server: " + head[0]);
            string setVersion = head.Length > 1 ? head[1] : "?";
            var entries = new List<Entry>(lines.Length);
            for (int i = 1; i < lines.Length; i++)
            {
                var p = lines[i].TrimEnd('\r').Split('\t');
                if (p.Length < 3) continue;
                string rel = p[2];
                if (rel.Contains("..") || rel.StartsWith('/') || rel.StartsWith('.')) continue;   // never outside the folder
                entries.Add(new Entry(p[0].ToLowerInvariant(), long.Parse(p[1]), rel));
            }
            bool sameSet = File.Exists(okPath) && File.ReadAllText(okPath).Trim() == manifestHash;

            // 2. what is here: the index of checked files, then a size/time check of each listed file
            var index = ReadIndex();
            var need = new List<Entry>();
            var hashQueue = new List<Entry>();
            _stage = $"Checking game files ({setVersion})...";
            Interlocked.Exchange(ref _total, entries.Count);
            Interlocked.Exchange(ref _done, 0);
            foreach (var e in entries)
            {
                var fi = new FileInfo(System.IO.Path.Combine(_root, e.Path));
                if (!fi.Exists) need.Add(e);
                else if (fi.Length != e.Size) need.Add(e);
                else if (index.TryGetValue(e.Path, out var k) && k.Sha1 == e.Sha1 && k.Size == e.Size && k.Mtime == fi.LastWriteTimeUtc.Ticks) { }
                else hashQueue.Add(e);   // here with the right size but not checked (old unpack, changed file): hash it
                Interlocked.Increment(ref _done);
                _stop.Token.ThrowIfCancellationRequested();
            }

            // 3. files with the right size but unknown content: compare their hash
            var fresh = new ConcurrentDictionary<string, Known>();
            if (hashQueue.Count > 0)
            {
                _stage = "Verifying file contents...";
                Interlocked.Exchange(ref _total, Math.Max(1, hashQueue.Sum(e => e.Size)));
                Interlocked.Exchange(ref _done, 0);
                var bad = new ConcurrentBag<Entry>();
                Parallel.ForEach(hashQueue, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = _stop.Token }, e =>
                {
                    string path = System.IO.Path.Combine(_root, e.Path);
                    string sha;
                    using (var f = File.OpenRead(path)) sha = Convert.ToHexString(SHA1.HashData(f)).ToLowerInvariant();
                    if (sha == e.Sha1) fresh[e.Path] = new Known(sha, e.Size, File.GetLastWriteTimeUtc(path).Ticks);
                    else bad.Add(e);
                    Interlocked.Add(ref _done, e.Size);
                });
                need.AddRange(bad);
            }

            // 4. downloads
            if (need.Count > 0)
            {
                long bytes = need.Sum(e => e.Size);
                CheckSpace(bytes);
                _stage = sameSet || index.Count > 0 || fresh.Count > 0
                    ? $"Updating game files ({setVersion})..."
                    : $"First launch: downloading game files ({setVersion})...";
                Interlocked.Exchange(ref _total, Math.Max(1, bytes));
                Interlocked.Exchange(ref _done, 0);
                _filesTotal = need.Count;
                _filesDone = 0;
                if (File.Exists(okPath)) File.Delete(okPath);   // incomplete until the end
                _clock.Restart();
                using var log = new StreamWriter(new FileStream(System.IO.Path.Combine(_root, IndexFile), FileMode.Append, System.IO.FileAccess.Write, FileShare.Read), new UTF8Encoding(false));
                foreach (var (path, k) in fresh) lock (log) log.Write($"{k.Sha1}\t{k.Size}\t{k.Mtime}\t{path}\n");
                var queue = new ConcurrentQueue<Entry>(need.OrderBy(e => e.Path, StringComparer.Ordinal));
                var failed = new ConcurrentBag<string>();
                var tasks = Enumerable.Range(0, Workers).Select(_ => Task.Run(async () =>
                {
                    var buffer = new byte[1 << 16];
                    while (queue.TryDequeue(out var e))
                    {
                        _stop.Token.ThrowIfCancellationRequested();
                        var k = await Download(http, e, buffer);
                        if (k is null) { failed.Add(e.Path); continue; }
                        lock (log) { log.Write($"{k.Sha1}\t{k.Size}\t{k.Mtime}\t{e.Path}\n"); log.Flush(); }
                        fresh[e.Path] = k;
                        Interlocked.Increment(ref _filesDone);
                    }
                })).ToArray();
                Task.WaitAll(tasks);
                _clock.Stop();
                if (!failed.IsEmpty)
                    throw new IOException($"Failed to download {failed.Count:N0} file(s), e.g. {failed.First()}.\nCheck your connection and retry: already downloaded files are kept.");
            }

            // 5. the set is complete: drop the files it no longer has, write a clean index and the mark
            if (!sameSet || need.Count > 0)
            {
                _stage = "Finishing...";
                var listed = new HashSet<string>(entries.Select(e => e.Path), StringComparer.Ordinal);
                foreach (string file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                {
                    string rel = System.IO.Path.GetRelativePath(_root, file).Replace('\\', '/');
                    if (rel.StartsWith('.') || listed.Contains(rel)) continue;
                    try { File.Delete(file); } catch (Exception ex) { GD.PrintErr($"Asset sync: cannot delete {rel}: {ex.Message}"); }
                }
                var sb = new StringBuilder();
                foreach (var e in entries)
                {
                    if (fresh.TryGetValue(e.Path, out var k) || (index.TryGetValue(e.Path, out k) && k.Sha1 == e.Sha1))
                        sb.Append(k.Sha1).Append('\t').Append(k.Size).Append('\t').Append(k.Mtime).Append('\t').Append(e.Path).Append('\n');
                }
                string idx = System.IO.Path.Combine(_root, IndexFile);
                File.WriteAllText(idx + ".new", sb.ToString(), new UTF8Encoding(false));
                File.Move(idx + ".new", idx, true);
            }
            File.WriteAllText(okPath, manifestHash);
            GD.Print($"Asset sync: set {setVersion}, {entries.Count} files, downloaded {need.Count}, hashed {hashQueue.Count}");
            _finished = true;
        }
        catch (Exception) when (_stop.IsCancellationRequested) { }   // the player chose to play without the update
        catch (Exception e)
        {
            if (e is AggregateException { InnerException: { } inner }) e = inner;
            GD.PrintErr("Asset sync failed: " + e);
            _error = e is IOException ? e.Message : "Game file update error:\n" + e.Message;
        }
    }

    /// <summary>One file into &lt;path&gt;.part, checked by size and SHA-1, then moved into place; five tries.</summary>
    private async Task<Known?> Download(HttpClient http, Entry e, byte[] buffer)
    {
        string path = System.IO.Path.Combine(_root, e.Path);
        string part = path + ".part";
        string url = _url + "/files/" + string.Join('/', e.Path.Split('/').Select(Uri.EscapeDataString));
        for (int attempt = 1; attempt <= 5; attempt++)
        {
            long counted = 0;
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, _stop.Token);
                response.EnsureSuccessStatusCode();
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
                await using (var input = await response.Content.ReadAsStreamAsync(_stop.Token))
                await using (var output = new FileStream(part, FileMode.Create, System.IO.FileAccess.Write, FileShare.None, 1 << 16))
                {
                    int n;
                    while ((n = await input.ReadAsync(buffer, _stop.Token)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, n), _stop.Token);
                        hash.AppendData(buffer, 0, n);
                        counted += n;
                        Interlocked.Add(ref _done, n);
                    }
                }
                string sha = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                if (counted != e.Size || sha != e.Sha1) throw new IOException($"{e.Path}: size {counted}/{e.Size} or hash differs");
                File.Move(part, path, true);
                return new Known(sha, e.Size, File.GetLastWriteTimeUtc(path).Ticks);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                Interlocked.Add(ref _done, -counted);
                GD.PrintErr($"Asset sync: {e.Path} try {attempt}: {ex.Message}{(ex.InnerException is { } inner ? " (" + inner.Message + ")" : "")}");
                try { File.Delete(part); } catch (Exception) { }
                if (attempt < 5) await Task.Delay(1000 * attempt, _stop.Token);
            }
        }
        return null;
    }

    private Dictionary<string, Known> ReadIndex()
    {
        var index = new Dictionary<string, Known>(StringComparer.Ordinal);
        string idx = System.IO.Path.Combine(_root, IndexFile);
        if (!File.Exists(idx)) return index;
        foreach (string line in File.ReadLines(idx))
        {
            var p = line.Split('\t');
            if (p.Length < 4 || !long.TryParse(p[1], out long size) || !long.TryParse(p[2], out long mtime)) continue;   // a cut last line
            index[p[3]] = new Known(p[0], size, mtime);   // later lines win
        }
        return index;
    }

    private void CheckSpace(long bytes)
    {
        long free;
        try { free = new DriveInfo(_root).AvailableFreeSpace; }
        catch (Exception) { return; }   // no free space info: try anyway
        if (free > 0 && free < bytes + (300L << 20))
            throw new IOException($"Not enough space: need {bytes / 1048576:N0} MB, free {free / 1048576:N0} MB.\nFree up space and try again.");
    }
}
