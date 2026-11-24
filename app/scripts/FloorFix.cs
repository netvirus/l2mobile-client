using System;
using System.Collections.Generic;
using System.IO;
using L2Net;

/// <summary>Corrections of the drawn floor height where it differs from the server's geodata (stairs, ramps, platforms, floors the
/// terrain would hide): assets/floors/XX_YY.bin from tools/dat/floor_scan.py. Key = (layer &lt;&lt; 22) | (cell y &lt;&lt; 11) | cell x of the
/// zone-local geodata cell (16 units); value = the drawn floor height in world units.</summary>
public static class FloorFix
{
    private sealed class Table
    {
        public int[] Keys = Array.Empty<int>();
        public short[] Heights = Array.Empty<short>();
        public DateTime Stamp;       // the file's write time when it was read
        public long CheckedAt;       // Environment.TickCount64 of the last look at the file
    }

    private static readonly Dictionary<(int, int), Table?> Tables = new();

    public static void Clear() { lock (Tables) Tables.Clear(); }

    /// <summary>The drawn floor height of the geodata cell under (x, y) for a character at height z, or null.</summary>
    public static int? Lookup(Geo geo, double x, double y, int z)
    {
        int gx = Geo.GridX(x), gy = Geo.GridY(y);
        var key2 = ((gx >> 11) + 10, (gy >> 11) + 10);
        Table? table;
        lock (Tables)
        {
            if (!Tables.TryGetValue(key2, out table) || table is not null && Environment.TickCount64 - table.CheckedAt > 20000)
            {
                // a table pushed to the phone while the app runs is picked up within 20 s (the cache lived until a restart)
                if (table is not null)
                {
                    table.CheckedAt = Environment.TickCount64;
                    if (File.GetLastWriteTimeUtc(Assets.PathOf($"floors/{key2.Item1}_{key2.Item2}.bin")) != table.Stamp) table = Read(key2.Item1, key2.Item2);
                }
                else table = Read(key2.Item1, key2.Item2);
                Tables[key2] = table;
            }
        }
        if (table is null) return null;
        int layer = geo.LayerIndex(gx, gy, z);
        int key = (layer << 22) | ((gy & 2047) << 11) | (gx & 2047);
        int i = Array.BinarySearch(table.Keys, key);
        return i >= 0 ? table.Heights[i] : null;
    }

    private static Table? Read(int zx, int zy)
    {
        string path = Assets.PathOf($"floors/{zx}_{zy}.bin");
        if (!File.Exists(path)) return null;
        var bytes = File.ReadAllBytes(path);
        int n = BitConverter.ToInt32(bytes, 0);
        var t = new Table { Keys = new int[n], Heights = new short[n], Stamp = File.GetLastWriteTimeUtc(path), CheckedAt = Environment.TickCount64 };
        Buffer.BlockCopy(bytes, 4, t.Keys, 0, n * 4);
        Buffer.BlockCopy(bytes, 4 + n * 4, t.Heights, 0, n * 2);
        return t;
    }
}
