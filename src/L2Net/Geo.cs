using System.Buffers.Binary;

namespace L2Net;

// Geodata of the server (GeoData/NN_NN_conv.dat, the HF/L2OFF format), port of L2Bot/l2bot/geo.py.
//   header 18 bytes; then 256 x 256 sectors (sectorX outer, sectorY inner), each:
//     i16 0  -> flat: i16 height, i16 unused (all directions open)
//     i16 64 -> complex: 64 x i16 cell (index cellX * 8 + cellY)
//     i16 n  -> multilevel: for cellX, for cellY: i16 layers, layers x i16 cell (highest layer first)
//   cell: height = (cell & 0xfff0 as int16) / 2, low bits = open directions: 1 east (+x), 2 west, 4 south (+y), 8 north.
// World to geo: grid x = (x + 0x50000) >> 4, zone = (grid >> 11) + 10; y with 0x40000. One cell is 16 x 16 units.

public sealed class GeoZone
{
    // Per sector: kind 0 flat (height in Flat), 1 complex (64 cells at Offset), 2 multilevel (64 offsets at Offset).
    private readonly byte[] _kind = new byte[65536];
    private readonly short[] _flat = new short[65536];
    private readonly int[] _offset = new int[65536];
    private readonly ushort[] _cells;
    private readonly int[] _layerStart; // multilevel: start index in _cells of each cell's layer list (count first)

    public GeoZone(byte[] data)
    {
        var cells = new List<ushort>(data.Length / 2);
        var layerStart = new List<int>();
        int pos = 18;
        for (int index = 0; index < 65536; index++)
        {
            short count = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(pos));
            pos += 2;
            if (count == 0)
            {
                _kind[index] = 0;
                _flat[index] = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(pos));
                pos += 4;
            }
            else if (count == 64)
            {
                _kind[index] = 1;
                _offset[index] = cells.Count;
                for (int i = 0; i < 64; i++) cells.Add(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos + i * 2)));
                pos += 128;
            }
            else
            {
                _kind[index] = 2;
                _offset[index] = layerStart.Count;
                for (int i = 0; i < 64; i++)
                {
                    short layers = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(pos));
                    pos += 2;
                    layerStart.Add(cells.Count);
                    cells.Add((ushort)layers);
                    for (int l = 0; l < layers; l++) cells.Add(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos + l * 2)));
                    pos += 2 * layers;
                }
            }
        }
        _cells = cells.ToArray();
        _layerStart = layerStart.ToArray();
    }

    public static int Height(ushort cell) => (short)(cell & 0xFFF0) / 2;

    /// <summary>Number of layers of the cell (gx, gy in zone-local or global cells; only the low 11 bits are used).</summary>
    public int LayerCount(int gx, int gy)
    {
        int sector = ((gx >> 3) & 0xFF) * 256 + ((gy >> 3) & 0xFF);
        return _kind[sector] == 2 ? _cells[_layerStart[_offset[sector] + (gx & 7) * 8 + (gy & 7)]] : 1;
    }

    /// <summary>(height, open directions) of layer `layer` (0 = highest).</summary>
    public (int Height, int Nswe) Layer(int gx, int gy, int layer)
    {
        int sector = ((gx >> 3) & 0xFF) * 256 + ((gy >> 3) & 0xFF);
        int cell = (gx & 7) * 8 + (gy & 7);
        switch (_kind[sector])
        {
            case 0:
                return (_flat[sector], 0xF);
            case 1:
            {
                ushort c = _cells[_offset[sector] + cell];
                return (Height(c), c & 0xF);
            }
            default:
            {
                int start = _layerStart[_offset[sector] + cell];
                int count = _cells[start];
                ushort c = _cells[start + 1 + Math.Clamp(layer, 0, Math.Max(0, count - 1))];
                return (Height(c), c & 0xF);
            }
        }
    }
}

public sealed class Geo
{
    public const int Climb = 48;
    private readonly string _directory;
    private readonly Dictionary<(int, int), GeoZone?> _cache = new();
    private readonly LinkedList<(int, int)> _order = new();
    private readonly int _cacheSize;

    public Geo(string directory, int cacheSize = 6)
    {
        _directory = directory;
        _cacheSize = cacheSize;
    }

    public string Directory => _directory;

    public static int GridX(double x) => ((int)Math.Floor(x) + 0x50000) >> 4;
    public static int GridY(double y) => ((int)Math.Floor(y) + 0x40000) >> 4;
    public static int WorldX(int gx) => (gx << 4) - 0x50000 + 8;
    public static int WorldY(int gy) => (gy << 4) - 0x40000 + 8;
    public static (int X, int Y) ZoneOf(double x, double y) => ((GridX(x) >> 11) + 10, (GridY(y) >> 11) + 10);

    public GeoZone? Zone(int gx, int gy)
    {
        var key = ((gx >> 11) + 10, (gy >> 11) + 10);
        lock (_cache)
        {
            if (_cache.TryGetValue(key, out var zone))
            {
                _order.Remove(key);
                _order.AddLast(key);
                return zone;
            }
            string path = Path.Combine(_directory, $"{key.Item1}_{key.Item2}_conv.dat");
            zone = File.Exists(path) ? new GeoZone(File.ReadAllBytes(path)) : null;
            _cache[key] = zone;
            _order.AddLast(key);
            while (_order.Count > _cacheSize)
            {
                _cache.Remove(_order.First!.Value);
                _order.RemoveFirst();
            }
            return zone;
        }
    }

    /// <summary>(height, open directions) of the layer a character standing near height z uses, or null without geodata.</summary>
    public (int Height, int Nswe)? Layer(int gx, int gy, int z)
    {
        var zone = Zone(gx, gy);
        if (zone is null) return null;
        int count = zone.LayerCount(gx, gy);
        if (count <= 1) return zone.Layer(gx, gy, 0);
        for (int i = 0; i < count; i++)
        {
            var layer = zone.Layer(gx, gy, i);
            if (layer.Height <= z + Climb) return layer;
        }
        return zone.Layer(gx, gy, count - 1);
    }

    /// <summary>Index of the layer a character standing near height z uses (0 = the highest), as in Layer().</summary>
    public int LayerIndex(int gx, int gy, int z)
    {
        var zone = Zone(gx, gy);
        if (zone is null) return 0;
        int count = zone.LayerCount(gx, gy);
        if (count <= 1) return 0;
        for (int i = 0; i < count; i++)
            if (zone.Layer(gx, gy, i).Height <= z + Climb) return i;
        return count - 1;
    }

    /// <summary>The height of the geodata layer at (x, y) that a character standing at height z can reach by walking there
    /// ("distance" units away): the layer nearest to z within the climb of that walk (a ramp rises a third of its length, stairs
    /// more), not the highest one under z + 48 - on a ramp that picked the ground far below. z itself when no layer is near.</summary>
    public int Reachable(double x, double y, int z, double distance)
    {
        int gx = GridX(x), gy = GridY(y);
        var zone = Zone(gx, gy);
        if (zone is null) return z;
        int count = zone.LayerCount(gx, gy);
        double tolerance = Math.Max(Climb, distance * 0.8);
        int best = z;
        double bestDistance = double.MaxValue;
        for (int i = 0; i < count; i++)
        {
            int h = zone.Layer(gx, gy, i).Height;
            double d = Math.Abs(h - z);
            if (d <= tolerance && d < bestDistance) { bestDistance = d; best = h; }
        }
        return best;
    }

    public int Height(double x, double y, int z) => Layer(GridX(x), GridY(y), z)?.Height ?? z;
}
