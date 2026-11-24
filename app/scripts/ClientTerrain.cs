using System.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;

/// <summary>
/// Terrain of the HF client maps (converted by tools\dat\extract_terrain.py): height map 256x256 per 32768-unit zone,
/// up to 8 texture layers blended by masks. Loaded in chunks around the character.
/// </summary>
public partial class ClientTerrain : Node3D
{
    private const int ZoneSize = 32768;
    private const int ChunkQuads = 32;                 // 8 x 8 chunks per zone, 4096 units each
    private const int ChunkUnits = ChunkQuads * 128;
    private static float LoadRadius => GameSettings.TerrainRadius[MemoryGovernor.Level switch   // L2 units around the character, nearer when memory is short
    {
        MemoryGovernor.Pressure.Critical => 0,
        MemoryGovernor.Pressure.Tight => Math.Min(GameSettings.TerrainRange, 1),
        _ => GameSettings.TerrainRange,
    }];
    private static float DropRadius => LoadRadius + 3000f;

    private const string ShaderCode = @"
shader_type spatial;
render_mode diffuse_lambert, specular_disabled, cull_disabled;
uniform sampler2DArray layers : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D mask0 : filter_linear, repeat_disable;
uniform sampler2D mask1 : filter_linear, repeat_disable;
uniform vec4 tile0 = vec4(16.0);
uniform vec4 tile1 = vec4(16.0);
uniform int count = 1;
varying vec2 wpos;
void vertex() {
    wpos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xz;
}
void fragment() {
    vec4 m0 = texture(mask0, UV);
    vec4 m1 = texture(mask1, UV);
    float w[8] = float[8](m0.r, m0.g, m0.b, m0.a, m1.r, m1.g, m1.b, m1.a);
    float t[8] = float[8](tile0.x, tile0.y, tile0.z, tile0.w, tile1.x, tile1.y, tile1.z, tile1.w);
    vec3 col = texture(layers, vec3(wpos / t[0], 0.0)).rgb;
    for (int i = 1; i < count; i++) {
        if (w[i] > 0.003) col = mix(col, texture(layers, vec3(wpos / t[i], float(i))).rgb, w[i]);
    }
    ALBEDO = col;
    ROUGHNESS = 1.0;
}";

    private static Shader? _shader;
    private readonly Dictionary<(int, int), Zone?> _zones = new();
    private readonly Dictionary<(int, int, int, int), MeshInstance3D?> _chunks = new();
    private readonly HashSet<(int, int)> _loadingZones = new();

    private sealed class Zone
    {
        public int X, Y;
        public ushort[] Height = Array.Empty<ushort>();
        public byte[]? Vis;   // terrain/XX_YY/vis.bin: bit (j * 256 + i) = 0 where the quad is cut out (under buildings, temples, tunnels)
        public float LocZ, ScaleZ;
        public ShaderMaterial? Material;
        public LayerInfo[] Layers = Array.Empty<LayerInfo>();
        public string Dir = "";
    }

    private sealed record LayerInfo(string Texture, float UScale);

    public static int ZoneX(double x) => (int)Math.Floor(x / ZoneSize) + 20;
    public static int ZoneY(double y) => (int)Math.Floor(y / ZoneSize) + 18;

    /// <summary>Client terrain height at a point, or null when that zone is not loaded.</summary>
    public float? HeightAt(double x, double y)
    {
        if (!_zones.TryGetValue((ZoneX(x), ZoneY(y)), out var z) || z is null) return null;
        double lx = (x - (z.X - 20) * (double)ZoneSize) / 128.0, ly = (y - (z.Y - 18) * (double)ZoneSize) / 128.0;
        int i = Math.Clamp((int)lx, 0, 254), j = Math.Clamp((int)ly, 0, 254);
        float fx = (float)Math.Clamp(lx - i, 0, 1), fy = (float)Math.Clamp(ly - j, 0, 1);
        float h00 = H(z, i, j), h10 = H(z, i + 1, j), h01 = H(z, i, j + 1), h11 = H(z, i + 1, j + 1);
        return Mathf.Lerp(Mathf.Lerp(h00, h10, fx), Mathf.Lerp(h01, h11, fx), fy);
    }

    private static float H(Zone z, int i, int j)
    {
        i = Math.Clamp(i, 0, 255);
        j = Math.Clamp(j, 0, 255);
        return (z.Height[j * 256 + i] - 32768f) * z.ScaleZ / 256f + z.LocZ;
    }

    /// <summary>Loads chunks near (x, y) and frees far ones; call every frame (cheap when nothing changes).</summary>
    public void Update(double x, double y)
    {
        for (double cx = x - LoadRadius; cx <= x + LoadRadius + ChunkUnits; cx += ChunkUnits)
        {
            for (double cy = y - LoadRadius; cy <= y + LoadRadius + ChunkUnits; cy += ChunkUnits)
            {
                int zx = ZoneX(cx), zy = ZoneY(cy);
                int ci = (int)Math.Floor((cx - (zx - 20) * (double)ZoneSize) / ChunkUnits);
                int cj = (int)Math.Floor((cy - (zy - 18) * (double)ZoneSize) / ChunkUnits);
                double ccx = (zx - 20) * (double)ZoneSize + (ci + 0.5) * ChunkUnits;
                double ccy = (zy - 18) * (double)ZoneSize + (cj + 0.5) * ChunkUnits;
                if ((ccx - x) * (ccx - x) + (ccy - y) * (ccy - y) > LoadRadius * LoadRadius) continue;
                var key = (zx, zy, ci, cj);
                if (_chunks.ContainsKey(key)) continue;
                if (!_zones.TryGetValue((zx, zy), out var zone))
                {
                    RequestZone(zx, zy);
                    continue;
                }
                _chunks[key] = zone is null ? null : BuildChunk(zone, ci, cj);
            }
        }
        var drop = new List<(int, int, int, int)>();
        foreach (var (key, node) in _chunks)
        {
            double ccx = (key.Item1 - 20) * (double)ZoneSize + (key.Item3 + 0.5) * ChunkUnits;
            double ccy = (key.Item2 - 18) * (double)ZoneSize + (key.Item4 + 0.5) * ChunkUnits;
            if ((ccx - x) * (ccx - x) + (ccy - y) * (ccy - y) > DropRadius * DropRadius) drop.Add(key);
        }
        foreach (var key in drop)
        {
            _chunks[key]?.QueueFree();
            _chunks.Remove(key);
        }
    }

    /// <summary>Drops the height data of the zones away from (x, y) (after a teleport).</summary>
    public void PurgeFar(double x, double y)
    {
        int cx = ZoneX(x), cy = ZoneY(y);
        foreach (var k in _zones.Keys.Where(k => Math.Abs(k.Item1 - cx) > 1 || Math.Abs(k.Item2 - cy) > 1).ToList()) _zones.Remove(k);
    }

    public bool AnyLoaded => _chunks.Count > 0;
    /// <summary>Zones still being read (the loading screen waits for them).</summary>
    public bool Busy => _loadingZones.Count > 0;

    private void RequestZone(int zx, int zy)
    {
        if (!_loadingZones.Add((zx, zy))) return;
        LoadQueue.Enqueue(() =>
        {
            Zone? zone = null;
            try { zone = ReadZone(zx, zy); }
            catch (Exception e) { GD.PrintErr($"terrain {zx}_{zy}: {e.Message}"); }
            Callable.From(() =>
            {
                if (zone is not null) zone.Material = MakeMaterial(zone);
                _zones[(zx, zy)] = zone;
                _loadingZones.Remove((zx, zy));
            }).CallDeferred();
        });
    }

    private static Zone? ReadZone(int zx, int zy)
    {
        string dir = Assets.PathOf($"terrain/{zx}_{zy}");
        string meta = Path.Combine(dir, "terrain.json");
        if (!File.Exists(meta)) return null;
        using var doc = JsonDocument.Parse(File.ReadAllText(meta));
        var root = doc.RootElement;
        var zone = new Zone { X = zx, Y = zy, Dir = dir };
        zone.LocZ = (float)root.GetProperty("location")[2].GetDouble();
        zone.ScaleZ = (float)root.GetProperty("scale")[2].GetDouble();
        var bytes = File.ReadAllBytes(Path.Combine(dir, "height.r16"));
        zone.Height = new ushort[bytes.Length / 2];
        Buffer.BlockCopy(bytes, 0, zone.Height, 0, zone.Height.Length * 2);
        string visPath = Path.Combine(dir, "vis.bin");
        if (File.Exists(visPath)) zone.Vis = File.ReadAllBytes(visPath);
        var layers = new List<LayerInfo>();
        foreach (var l in root.GetProperty("layers").EnumerateArray())
        {
            string tex = l.GetProperty("texture").ValueKind == JsonValueKind.String ? l.GetProperty("texture").GetString()! : "";
            layers.Add(new LayerInfo(tex, (float)l.GetProperty("uscale").GetDouble()));
        }
        zone.Layers = layers.ToArray();
        // Warm the image cache off the main thread.
        foreach (var l in zone.Layers) if (l.Texture.Length > 0) Assets.LoadImage(l.Texture);
        Assets.LoadImage($"terrain/{zx}_{zy}/masks0.png");
        Assets.LoadImage($"terrain/{zx}_{zy}/masks1.png");
        return zone;
    }

    private static ShaderMaterial MakeMaterial(Zone zone)
    {
        _shader ??= new Shader { Code = ShaderCode };
        var images = new Godot.Collections.Array<Image>();
        var tiles = new float[8];
        const int size = 256;
        for (int i = 0; i < zone.Layers.Length && i < 8; i++)
        {
            var src = zone.Layers[i].Texture.Length > 0 ? Assets.LoadImage(zone.Layers[i].Texture) : null;
            Image img;
            if (src is null)
            {
                img = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
                img.Fill(new Color(0.4f, 0.45f, 0.3f));
            }
            else
            {
                img = (Image)src.Duplicate();
                if (img.IsCompressed()) img.Decompress();
                img.ClearMipmaps();
                img.Convert(Image.Format.Rgba8);
                if (img.GetWidth() != size || img.GetHeight() != size) img.Resize(size, size, Image.Interpolation.Bilinear);
            }
            img.GenerateMipmaps();
            images.Add(img);
            int texSize = src?.GetWidth() ?? size;
            tiles[i] = texSize * Math.Max(zone.Layers[i].UScale, 0.05f) * GameView.S;
        }
        if (images.Count == 0)
        {
            var img = Image.CreateEmpty(size, size, true, Image.Format.Rgba8);
            img.Fill(new Color(0.4f, 0.45f, 0.3f));
            images.Add(img);
        }
        var array = new Texture2DArray();
        array.CreateFromImages(images);
        var mat = new ShaderMaterial { Shader = _shader };
        mat.SetShaderParameter("layers", array);
        mat.SetShaderParameter("mask0", Assets.LoadTexture($"terrain/{zone.X}_{zone.Y}/masks0.png"));
        mat.SetShaderParameter("mask1", Assets.LoadTexture($"terrain/{zone.X}_{zone.Y}/masks1.png"));
        mat.SetShaderParameter("tile0", new Vector4(tiles[0], tiles[1], tiles[2], tiles[3]));
        mat.SetShaderParameter("tile1", new Vector4(tiles[4], tiles[5], tiles[6], tiles[7]));
        mat.SetShaderParameter("count", images.Count);
        return mat;
    }

    private MeshInstance3D BuildChunk(Zone zone, int ci, int cj)
    {
        int n = ChunkQuads + 1;
        var verts = new Vector3[n * n];
        var normals = new Vector3[n * n];
        var uvs = new Vector2[n * n];
        var idx = new int[ChunkQuads * ChunkQuads * 6];
        double x0 = (zone.X - 20) * (double)ZoneSize, y0 = (zone.Y - 18) * (double)ZoneSize;
        for (int a = 0; a < n; a++)
        {
            for (int b = 0; b < n; b++)
            {
                int i = ci * ChunkQuads + a, j = cj * ChunkQuads + b;
                int k = b * n + a;
                verts[k] = GameView.ToGodot(x0 + i * 128.0, y0 + j * 128.0, H(zone, i, j));
                float dx = H(zone, i - 1, j) - H(zone, i + 1, j), dy = H(zone, i, j - 1) - H(zone, i, j + 1);
                normals[k] = new Vector3(dx, 256f, dy).Normalized();
                uvs[k] = new Vector2(i / 256f, j / 256f);
            }
        }
        int t = 0;
        for (int b = 0; b < ChunkQuads; b++)
        {
            for (int a = 0; a < ChunkQuads; a++)
            {
                if (zone.Vis is { Length: 8192 } vis)
                {
                    int quad = (cj * ChunkQuads + b) * 256 + ci * ChunkQuads + a;
                    if (((vis[quad >> 3] >> (quad & 7)) & 1) == 0) continue;   // a hole of the terrain (a building stands there)
                }
                int p = b * n + a, q = p + 1, r = p + n, s = r + 1;
                idx[t++] = p; idx[t++] = q; idx[t++] = r;
                idx[t++] = q; idx[t++] = s; idx[t++] = r;
            }
        }
        if (t == 0)   // the whole chunk is a hole
        {
            var empty = new MeshInstance3D();
            AddChild(empty);
            return empty;
        }
        if (t < idx.Length) Array.Resize(ref idx, t);
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.TexUV] = uvs;
        arrays[(int)Mesh.ArrayType.Index] = idx;
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        var node = new MeshInstance3D { Mesh = mesh, MaterialOverride = zone.Material };
        var body = new StaticBody3D();                 // drawn ground: creatures stand on it, the camera stops at it
        body.AddChild(new CollisionShape3D { Shape = mesh.CreateTrimeshShape() });
        node.AddChild(body);
        AddChild(node);
        return node;
    }
}
