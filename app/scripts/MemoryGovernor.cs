using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using L2Net;

/// <summary>
/// The one place that knows how much memory the game uses and how much the phone has left, and the rules every loader follows.
/// A phone kills the game without a word (lmkd) once it holds ~2 GB, and a trip to a crowded town used to load everything at once
/// (hundreds of models, meshes and textures in parallel) on top of the world just left. Now:
///  - Level (Normal / Tight / Critical) comes from the process's real memory (anonymous + swapped, /proc/self/status) and from what
///    the system has free (MemAvailable); the streamers (objects, terrain) shrink their radius when it is not Normal;
///  - LoadQueue: every heavy background load goes through it with a bounded number of loads at a time (fewer when memory is tight);
///  - the log carries a memory timeline (every second, every quarter of a second after a teleport or under pressure).
/// </summary>
public static class MemoryGovernor
{
    public enum Pressure { Normal, Tight, Critical }

    private static readonly bool Android = OS.GetName() == "Android";
    private static Pressure _level = Pressure.Normal;
    private static ulong _checkedAt, _loggedAt, _burstUntil, _dumpedAt;
    public static long AnonMb, SwapMb, RssMb, AvailMb = long.MaxValue, TotalMb;

    /// <summary>Normal when the governor has not been updated for a while (the game was left: the lobby loads at full speed).</summary>
    public static Pressure Level => Time.GetTicksMsec() - _checkedAt > 3000 ? Pressure.Normal : _level;

    private static void Log(string text) => World.DebugLog?.Invoke(text);

    /// <summary>Own memory above which the streamers shrink, and above which they shrink to the least (own anonymous + swapped, MB).</summary>
    /// (After the ETC2 textures the whole footprint of a town is ~1.3 GB, mostly swapped out: the old 1000 / 1300 MB kept the game in
    /// Critical all the time, with the world shrunk to its minimum: floors and walls missing. The phone killed the game at ~2 GB.)
    public const long TightOwnMb = 1700, CriticalOwnMb = 2000;
    /// <summary>The system's free memory below which the same happens (MB).</summary>
    /// A phone with 3.6 GB normally has 400-600 MB free, so the free thresholds are well under that.
    public const long TightFreeMb = 300, CriticalFreeMb = 170;

    /// <summary>After a teleport the timeline is written often for a while: the peak is what kills the game.</summary>
    public static void Burst(double seconds = 25) => _burstUntil = Time.GetTicksMsec() + (ulong)(seconds * 1000);

    /// <summary>Called every frame; reads the memory twice a second (a quarter of a second in a burst).</summary>
    public static void Update()
    {
        ulong now = Time.GetTicksMsec();
        bool burst = now < _burstUntil;
        if (now - _checkedAt < (burst || _level != Pressure.Normal ? 250UL : 500UL)) return;
        _checkedAt = now;
        Read();
        long own = AnonMb + SwapMb;
        var next = own >= CriticalOwnMb || AvailMb <= CriticalFreeMb ? Pressure.Critical
            : own >= TightOwnMb || AvailMb <= TightFreeMb ? Pressure.Tight : Pressure.Normal;
        // back down only with some room (not flickering at a threshold)
        if (next < _level && (own > (_level == Pressure.Critical ? CriticalOwnMb : TightOwnMb) - 150 || AvailMb < (_level == Pressure.Critical ? CriticalFreeMb : TightFreeMb) + 80))
            next = _level;
        if (next != _level)
        {
            _level = next;
            Log($"memory: {_level} (own {own} MB = anon {AnonMb} + swap {SwapMb}, free {AvailMb} MB of {TotalMb})");
            if (_level == Pressure.Critical) Relieve();
        }
        if (now - _dumpedAt >= 60000UL) { _dumpedAt = now; try { Log(Assets.TopTextures()); } catch (Exception e) { Log("textures dump failed: " + e.Message); } }
        if (now - _loggedAt >= (burst ? 250UL : _level != Pressure.Normal ? 2000UL : 5000UL))
        {
            _loggedAt = now;
            Log($"mem: rss {RssMb} anon {AnonMb} swap {SwapMb} free {AvailMb} | {Assets.MemoryReport()} | queue {LoadQueue.Pending}+{LoadQueue.Running} {_level}");
        }
    }

    /// <summary>Critical: let go of every cache that is only a convenience (decoded pictures, model and mesh caches), collect.</summary>
    private static void Relieve()
    {
        Assets.PurgeWorld();
        NpcModels.Purge();
        StaticObjects.PurgeCaches();
        GC.Collect();
    }

    private static void Read()
    {
        if (!Android)
        {
            RssMb = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 / 1048576;
            AnonMb = RssMb; SwapMb = 0; AvailMb = long.MaxValue;
            return;
        }
        try
        {
            foreach (var line in File.ReadLines("/proc/self/status"))
            {
                if (line.StartsWith("VmRSS:")) RssMb = Kb(line) / 1024;
                else if (line.StartsWith("RssAnon:")) AnonMb = Kb(line) / 1024;
                else if (line.StartsWith("VmSwap:")) SwapMb = Kb(line) / 1024;
            }
            foreach (var line in File.ReadLines("/proc/meminfo"))
            {
                if (line.StartsWith("MemAvailable:")) AvailMb = Kb(line) / 1024;
                else if (line.StartsWith("MemTotal:")) TotalMb = Kb(line) / 1024;
            }
        }
        catch (Exception) { /* no /proc: the level stays */ }
    }

    private static long Kb(string line)
    {
        int i = line.IndexOf(':') + 1;
        while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
        int j = i;
        while (j < line.Length && char.IsDigit(line[j])) j++;
        return long.TryParse(line.AsSpan(i, j - i), out long v) ? v : 0;
    }
}

/// <summary>
/// Heavy background loads (reading and parsing models, meshes, map zones) run through here, a few at a time: each one holds the
/// whole parsed file in memory until it is built, so dozens at once were the peak that got the game killed on a trip to a town.
/// Starts by itself (no pump to forget): a load is begun when it is queued and when another ends.
/// </summary>
public static class LoadQueue
{
    private static readonly Queue<Action> Jobs = new();
    private static int _running;

    public static int Pending { get { lock (Jobs) return Jobs.Count; } }
    public static int Running => Volatile.Read(ref _running);

    private static int Limit => MemoryGovernor.Level switch
    {
        MemoryGovernor.Pressure.Normal => OS.GetName() == "Android" ? 3 : 4,
        _ => 1,
    };

    public static void Enqueue(Action job)
    {
        lock (Jobs) Jobs.Enqueue(job);
        Start();
    }

    private static void Start()
    {
        while (true)
        {
            Action? job;
            lock (Jobs)
            {
                if (Volatile.Read(ref _running) >= Limit || !Jobs.TryDequeue(out job)) return;
                Interlocked.Increment(ref _running);
            }
            Task.Run(() =>
            {
                try { job(); }
                catch (Exception e) { GD.PrintErr($"load: {e.Message}"); }
                finally
                {
                    Interlocked.Decrement(ref _running);
                    Start();
                }
            });
        }
    }
}
