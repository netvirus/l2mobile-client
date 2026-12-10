using System.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Godot;

/// <summary>
/// Buildings, walls, trees and rocks of the client maps: placements from assets/objects/XX_YY.tsv, meshes from
/// assets/static/*.glb, shared textures from assets/stex. One MultiMesh per mesh and map chunk.
/// </summary>
public partial class StaticObjects : Node3D
{
    private const int ZoneSize = 32768;
    private const int ChunkUnits = 4096;
    /// <summary>How far objects are loaded: the chosen range, one or three steps nearer while the memory is tight or critical (MemoryGovernor).</summary>
    private static float LoadRadius => GameSettings.ObjectRadius[MemoryGovernor.Level switch
    {
        MemoryGovernor.Pressure.Critical => 0,
        MemoryGovernor.Pressure.Tight => Math.Min(GameSettings.ObjectRange, 1),
        _ => GameSettings.ObjectRange,
    }];
    private static float DropRadius => LoadRadius + 3000f;
    private static float VisibleRange => (LoadRadius - 1000f) * GameView.S;

    private sealed record Placement(string Mesh, Transform3D Transform);
    private static readonly bool NoBsp = System.Environment.GetEnvironmentVariable("L2_NOBSP") == "1";
    private static readonly bool NoMeshes = System.Environment.GetEnvironmentVariable("L2_NOMESH") == "1";

    private readonly Dictionary<(int, int), List<Placement>[]?> _zones = new();   // 8 x 8 chunk lists per zone
    private readonly HashSet<(int, int)> _loadingZones = new();
    private readonly Dictionary<(int, int, int), Node3D> _chunks = new();
    private readonly HashSet<(int, int, int)> _building = new();

    private static readonly Dictionary<string, Mesh?> Meshes = new();
    private static readonly Dictionary<string, List<Action<Mesh?>>> MeshWaiting = new();
    private static readonly Dictionary<string, Material> Materials = new();
    private static readonly Dictionary<string, Shape3D> BspShapes = new();
    private static readonly Dictionary<string, Shape3D?> CamShapes = new();
    private static readonly Dictionary<string, Shape3D?> FloorShapes = new();
    // Buildings and walls get a collision on layer 4 (value 8) only for the camera ray, near the player: the camera stops at
    // walls as in the client. Pending groups are (chunk node, mesh file, transforms); built when the player comes close.
    private readonly List<(Node3D Node, string File, List<Transform3D> Transforms)> _camPending = new();
    private const float CameraRadius = 3500f;

    /// <summary>Zone indexes still loading. Do NOT include MeshWaiting: after travel/hide-off hundreds of
    /// static GLBs stream in the background and would pin "Loading textures..." (and block input) forever.</summary>
    public bool Busy => _loadingZones.Count > 0;

    public void Update(double x, double y)
    {
        for (double cx = x - LoadRadius; cx <= x + LoadRadius + ChunkUnits; cx += ChunkUnits)
        {
            for (double cy = y - LoadRadius; cy <= y + LoadRadius + ChunkUnits; cy += ChunkUnits)
            {
                int zx = ClientTerrain.ZoneX(cx), zy = ClientTerrain.ZoneY(cy);
                double x0 = (zx - 20) * (double)ZoneSize, y0 = (zy - 18) * (double)ZoneSize;
                int ci = Math.Clamp((int)Math.Floor((cx - x0) / ChunkUnits), 0, 7), cj = Math.Clamp((int)Math.Floor((cy - y0) / ChunkUnits), 0, 7);
                double ccx = x0 + (ci + 0.5) * ChunkUnits, ccy = y0 + (cj + 0.5) * ChunkUnits;
                if ((ccx - x) * (ccx - x) + (ccy - y) * (ccy - y) > LoadRadius * LoadRadius) continue;
                var key = (zx * 100 + zy, ci, cj);
                if (_chunks.ContainsKey(key) || _building.Contains(key)) continue;
                if (!_zones.TryGetValue((zx, zy), out var zone))
                {
                    RequestZone(zx, zy);
                    continue;
                }
                BuildChunk(key, zone?[cj * 8 + ci]);
            }
        }
        var drop = new List<(int, int, int)>();
        foreach (var key in _chunks.Keys)
        {
            int zx = key.Item1 / 100, zy = key.Item1 % 100;
            double ccx = (zx - 20) * (double)ZoneSize + (key.Item2 + 0.5) * ChunkUnits;
            double ccy = (zy - 18) * (double)ZoneSize + (key.Item3 + 0.5) * ChunkUnits;
            if ((ccx - x) * (ccx - x) + (ccy - y) * (ccy - y) > DropRadius * DropRadius) drop.Add(key);
        }
        foreach (var key in drop)
        {
            _chunks[key].QueueFree();
            _chunks.Remove(key);
        }
        if (Engine.GetFramesDrawn() % 10 == 0) BuildCameraBodies(x, y);
    }

    private void BuildCameraBodies(double x, double y)
    {
        int made = 0;
        for (int i = _camPending.Count - 1; i >= 0 && made < 6; i--)
        {
            var (node, file, transforms) = _camPending[i];
            if (!IsInstanceValid(node)) { _camPending.RemoveAt(i); continue; }
            if (!Meshes.TryGetValue(file, out var loaded) || loaded is null) { GetMesh(file, _ => { }); continue; }   // loading or purged: load it again and wait
            var o = transforms[0].Origin;
            double dx = o.X - x * GameView.S, dz = o.Z - y * GameView.S;
            if (dx * dx + dz * dz > CameraRadius * GameView.S * (CameraRadius * GameView.S)) continue;
            _camPending.RemoveAt(i);
            var shape = CameraShape(file);
            made++;
            foreach (var t in transforms)
            {
                if (shape is not null)
                {
                    var body = new StaticBody3D { Transform = t, CollisionLayer = 8, CollisionMask = 0 };
                    body.AddChild(new CollisionShape3D { Shape = shape });
                    node.AddChild(body);
                }
            }
        }
    }

    /// <summary>Only the up-facing triangles of the solid surfaces of a mesh (floors, steps, tops of walls) as a collision shape.</summary>
    private static Shape3D? FloorShape(string file)
    {
        if (FloorShapes.TryGetValue(file, out var cached)) return cached;
        Shape3D? shape = null;
        if (Meshes.TryGetValue(file, out var mesh) && mesh is not null)
        {
            var faces = new List<Vector3>();
            for (int s = 0; s < mesh.GetSurfaceCount(); s++)
            {
                if (mesh.SurfaceGetMaterial(s) is not BaseMaterial3D { Transparency: BaseMaterial3D.TransparencyEnum.Disabled }) continue;
                var arrays = mesh.SurfaceGetArrays(s);
                var verts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var index = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
                int count = index.Length > 0 ? index.Length : verts.Length;
                for (int k = 0; k + 2 < count; k += 3)
                {
                    var a = verts[index.Length > 0 ? index[k] : k];
                    var b = verts[index.Length > 0 ? index[k + 1] : k + 1];
                    var c = verts[index.Length > 0 ? index[k + 2] : k + 2];
                    var n = (b - a).Cross(c - a);
                    float len = n.Length();
                    if (len < 1e-6f) continue;
                    // the glb winding faces up for floors; take both windings by the sign of the normal's height
                    if (Math.Abs(n.Y) / len < 0.7f) continue;
                    if (n.Y > 0) { faces.Add(a); faces.Add(b); faces.Add(c); }
                    else { faces.Add(a); faces.Add(c); faces.Add(b); }
                }
            }
            if (faces.Count >= 6) shape = new ConcavePolygonShape3D { Data = faces.ToArray() };
        }
        FloorShapes[file] = shape;
        return shape;
    }

    /// <summary>The solid (not alpha-cut) surfaces of a mesh as a collision shape, or null for small or see-through meshes.</summary>
    private static Shape3D? CameraShape(string file)
    {
        if (CamShapes.TryGetValue(file, out var cached)) return cached;
        Shape3D? shape = null;
        if (Meshes.TryGetValue(file, out var mesh) && mesh is not null)
        {
            var faces = new List<Vector3>();
            for (int s = 0; s < mesh.GetSurfaceCount(); s++)
            {
                if (mesh.SurfaceGetMaterial(s) is not BaseMaterial3D { Transparency: BaseMaterial3D.TransparencyEnum.Disabled }) continue;
                var arrays = mesh.SurfaceGetArrays(s);
                var verts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var index = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
                if (index.Length == 0) faces.AddRange(verts);
                else foreach (int k in index) faces.Add(verts[k]);
            }
            if (faces.Count >= 12) shape = new ConcavePolygonShape3D { Data = faces.ToArray(), BackfaceCollision = true };
        }
        CamShapes[file] = shape;
        return shape;
    }

    /// <summary>After a teleport: the placements of far zones and the shared meshes, materials and collision shapes go; the
    /// ones still on screen are loaded again when needed.</summary>
    /// <summary>Under critical memory: the caches of meshes, materials and shapes go (what is on screen keeps its own references).</summary>
    public static void PurgeCaches()
    {
        Meshes.Clear(); Materials.Clear(); BspShapes.Clear(); CamShapes.Clear(); FloorShapes.Clear();
    }

    public void PurgeFar(double x, double y)
    {
        int cx = ClientTerrain.ZoneX(x), cy = ClientTerrain.ZoneY(y);
        foreach (var k in _zones.Keys.Where(k => Math.Abs(k.Item1 - cx) > 1 || Math.Abs(k.Item2 - cy) > 1).ToList()) _zones.Remove(k);
        Meshes.Clear(); Materials.Clear(); BspShapes.Clear(); CamShapes.Clear(); FloorShapes.Clear();
        // the walls waiting for their camera collision stay (the new place's own are among them), only the far ones go
        _camPending.RemoveAll(c => !IsInstanceValid(c.Node) || c.Transforms.Count == 0
            || Math.Abs(c.Transforms[0].Origin.X / GameView.S - x) > 9000 || Math.Abs(c.Transforms[0].Origin.Z / GameView.S - y) > 9000);
    }

    private void RequestZone(int zx, int zy)
    {
        if (!_loadingZones.Add((zx, zy))) return;
        LoadQueue.Enqueue(() =>
        {
            List<Placement>[]? chunks = null;
            try { chunks = ReadZone(zx, zy); }
            catch (Exception e) { GD.PrintErr($"objects {zx}_{zy}: {e.Message}"); }
            Callable.From(() =>
            {
                _zones[(zx, zy)] = chunks;
                _loadingZones.Remove((zx, zy));
            }).CallDeferred();
        });
    }

    private static List<Placement>[]? ReadZone(int zx, int zy)
    {
        string path = Assets.PathOf($"objects/{zx}_{zy}.tsv");
        if (!File.Exists(path)) return null;
        var chunks = new List<Placement>[64];
        for (int i = 0; i < 64; i++) chunks[i] = new List<Placement>();
        double x0 = (zx - 20) * (double)ZoneSize, y0 = (zy - 18) * (double)ZoneSize;
        var inv = CultureInfo.InvariantCulture;
        foreach (var line in File.ReadLines(path))
        {
            var p = line.Split('\t');
            if (p.Length < 10) continue;
            string mesh = p[0];
            int dot = mesh.IndexOf('.'), last = mesh.LastIndexOf('.');
            string file = $"static/{mesh[..dot]}/{mesh[(last + 1)..]}.glb";
            bool bsp = file.StartsWith("static/bsp_");
            if (bsp && NoBsp || !bsp && NoMeshes) continue;   // desktop checks
            double x = double.Parse(p[1], inv), y = double.Parse(p[2], inv), z = double.Parse(p[3], inv);
            int pitch = int.Parse(p[4], inv), yaw = int.Parse(p[5], inv), roll = int.Parse(p[6], inv);
            float sx = float.Parse(p[7], inv), sy = float.Parse(p[8], inv), sz = float.Parse(p[9], inv);
            int ci = Math.Clamp((int)((x - x0) / ChunkUnits), 0, 7), cj = Math.Clamp((int)((y - y0) / ChunkUnits), 0, 7);
            chunks[cj * 8 + ci].Add(new Placement(file, MakeTransform(x, y, z, pitch, yaw, roll, sx, sy, sz)));
        }
        return chunks;
    }

    /// <summary>Unreal placement (rotator in 65536ths of a turn, scale per axis) to a Godot transform.</summary>
    public static Transform3D MakeTransform(double x, double y, double z, int pitch, int yaw, int roll, float sx, float sy, float sz)
    {
        double p = pitch * Math.Tau / 65536, w = yaw * Math.Tau / 65536, r = roll * Math.Tau / 65536;
        double sp = Math.Sin(p), cp = Math.Cos(p), sw = Math.Sin(w), cw = Math.Cos(w), sr = Math.Sin(r), cr = Math.Cos(r);
        // Unreal FRotationMatrix rows = local axes in world space.
        var ax = new Vector3((float)(cp * cw), (float)(cp * sw), (float)sp);
        var ay = new Vector3((float)(sr * sp * cw - cr * sw), (float)(sr * sp * sw + cr * cw), (float)(-sr * cp));
        var az = new Vector3((float)(-(cr * sp * cw + sr * sw)), (float)(cw * sr - cr * sp * sw), (float)(cr * cp));
        static Vector3 M(Vector3 v) => new(v.X, v.Z, v.Y);  // Unreal (x, y, z) -> Godot (x, z, y)
        // Godot local axes: X = Unreal X, Y = Unreal Z, Z = Unreal Y.
        var basis = new Basis(M(ax * sx), M(az * sz), M(ay * sy));
        return new Transform3D(basis, GameView.ToGodot(x, y, z));
    }

    /// <summary>A static mesh of a placement line (assets/objects tsv, "Package.Name" first column) put into a scene
    /// outside the world (the lobby): the mesh loads in the background and is added to the parent when ready.</summary>
    public static void Place(Node3D parent, string mesh, Transform3D transform)
    {
        int dot = mesh.IndexOf('.'), last = mesh.LastIndexOf('.');
        string file = $"static/{mesh[..dot]}/{mesh[(last + 1)..]}.glb";
        GetMesh(file, m =>
        {
            if (m is null || !GodotObject.IsInstanceValid(parent)) return;
            parent.AddChild(new MeshInstance3D { Mesh = m, Transform = transform });
        });
    }

    private void BuildChunk((int, int, int) key, List<Placement>? placements)
    {
        var node = new Node3D();
        AddChild(node);
        _chunks[key] = node;
        if (placements is null || placements.Count == 0) return;
        var byMesh = new Dictionary<string, List<Transform3D>>();
        foreach (var pl in placements)
        {
            if (!byMesh.TryGetValue(pl.Mesh, out var list)) byMesh[pl.Mesh] = list = new List<Transform3D>();
            list.Add(pl.Transform);
        }
        foreach (var (file, transforms) in byMesh)
        {
            GetMesh(file, mesh =>
            {
                if (mesh is null || !IsInstanceValid(node)) return;
                var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = mesh, InstanceCount = transforms.Count };
                for (int i = 0; i < transforms.Count; i++) mm.SetInstanceTransform(i, transforms[i]);
                node.AddChild(new MultiMeshInstance3D { Multimesh = mm, VisibilityRangeEnd = VisibleRange, VisibilityRangeEndMargin = 20f });
                // Level BSP (floors and walls of dungeons) also collides: camera and taps on the floor.
                if (file.StartsWith("static/bsp_"))
                {
                    var shape = BspShapes.TryGetValue(file, out var cached) ? cached : BspShapes[file] = mesh.CreateTrimeshShape();
                    foreach (var t in transforms)
                    {
                        var body = new StaticBody3D { Transform = t };
                        body.AddChild(new CollisionShape3D { Shape = shape });
                        node.AddChild(body);
                    }
                }
                else
                {
                    // Low wide meshes (stairs, floor slabs of towns) get a collision on layer 2, used only to put creatures
                    // on the drawn floor (GameView.OnDrawnFloor); without it they sink into the stairs down to the terrain.
                    var box = mesh.GetAabb();
                    string lower = file.ToLowerInvariant();
                    if ((lower.Contains("stair") || lower.Contains("step")) && box.Size.Y <= 80f && Math.Max(box.Size.X, box.Size.Z) >= 3f)
                    {
                        var shape = BspShapes.TryGetValue(file, out var cached) ? cached : BspShapes[file] = mesh.CreateTrimeshShape();
                        foreach (var t in transforms)
                        {
                            var body = new StaticBody3D { Transform = t, CollisionLayer = 4, CollisionMask = 0 };   // layer 3 (2 is the geodata plane of taps)
                            body.AddChild(new CollisionShape3D { Shape = shape });
                            node.AddChild(body);
                        }
                    }
                    if (box.Size.Y > 1.5f && Math.Max(box.Size.X, box.Size.Z) >= 3f || Math.Max(box.Size.X, box.Size.Z) >= 8f)
                        _camPending.Add((node, file, transforms));
                }
            });
        }
    }

    private static void GetMesh(string file, Action<Mesh?> done)
    {
        if (Meshes.TryGetValue(file, out var mesh)) { done(mesh); return; }
        if (MeshWaiting.TryGetValue(file, out var list)) { list.Add(done); return; }
        MeshWaiting[file] = new List<Action<Mesh?>> { done };
        string path = Assets.PathOf(file);
        LoadQueue.Enqueue(() =>
        {
            GltfState? state = null;
            try { state = Parse(path); }
            catch (Exception e) { GD.PrintErr($"static {file}: {e.Message}"); }
            Callable.From(() =>
            {
                // Building the ArrayMesh must happen on the main thread.
                ArrayMesh? loaded = null;
                var materials = new List<string>();
                try { if (state is not null) loaded = Build(state, materials); }
                catch (Exception e) { GD.PrintErr($"static {file}: {e.Message}"); }
                if (loaded is not null)
                {
                    for (int s = 0; s < loaded.GetSurfaceCount() && s < materials.Count; s++)
                        loaded.SurfaceSetMaterial(s, MaterialFor(materials[s]));
                }
                Meshes[file] = loaded;
                if (MeshWaiting.Remove(file, out var callbacks)) foreach (var cb in callbacks) cb(loaded);
            }).CallDeferred();
        });
    }

    private static GltfState? Parse(string path)
    {
        if (!File.Exists(path)) return null;
        var doc = new GltfDocument();
        var state = new GltfState();
        return doc.AppendFromFile(path, state) == Error.Ok ? state : null;
    }

    private static ArrayMesh? Build(GltfState state, List<string> materials)
    {
        foreach (var gm in state.GetMeshes())
        {
            var mesh = gm.Mesh.GetMesh();
            for (int s = 0; s < mesh.GetSurfaceCount(); s++)
                materials.Add(mesh.SurfaceGetMaterial(s)?.ResourceName ?? "none");
            return mesh;
        }
        return null;
    }

    private const string EffectShader = @"
shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never, blend_add;
uniform sampler2D tex : source_color, filter_linear_mipmap;
uniform float frames = 1.0;
uniform float fps = 15.0;
void fragment() {
    float f = floor(mod(TIME * fps, frames));
    vec4 c = texture(tex, vec2((UV.x + f) / frames, UV.y));
    ALBEDO = c.rgb;
}";
    private static Shader? _effectShader;

    private static HashSet<string>? _opaque;

    /// <summary>Textures UE2 draws opaque although their png has alpha (no bMasked / bAlphaTexture, no opacity):
    /// assets/stex/opaque.txt from tools/dat/fix_opaque.py. Their alpha is a specular mask, not holes.</summary>
    private static HashSet<string> Opaque()
    {
        if (_opaque is not null) return _opaque;
        _opaque = new();
        string path = Assets.PathOf("stex/opaque.txt");
        if (File.Exists(path)) foreach (var l in File.ReadLines(path)) if (l.Length > 0) _opaque.Add(l.Trim());
        return _opaque;
    }

    /// <summary>Material by the glb material name: "stex/x.jpg", plus ";add" (additive), ";alpha" (blended), ";f16" (frames).</summary>
    private static Material MaterialFor(string name)
    {
        if (Materials.TryGetValue(name, out var cached)) return cached;
        var parts = name.Split(';');
        string texture = parts[0];
        bool add = Array.IndexOf(parts, "add") > 0, blend = Array.IndexOf(parts, "alpha") > 0;
        int frames = 1;
        foreach (var p in parts) if (p.Length > 1 && p[0] == 'f' && int.TryParse(p[1..], out int n)) frames = n;
        var tex = texture is "none" or "hide" ? null : Assets.LoadTexture(texture);
        Material result;
        if (texture == "hide")
        {
            result = new StandardMaterial3D { Transparency = BaseMaterial3D.TransparencyEnum.Alpha, AlbedoColor = new Color(0, 0, 0, 0) };
        }
        else if (add)
        {
            _effectShader ??= new Shader { Code = EffectShader };
            var m = new ShaderMaterial { Shader = _effectShader };
            m.SetShaderParameter("tex", tex);
            m.SetShaderParameter("frames", (float)frames);
            result = m;
        }
        else
        {
            var mat = new StandardMaterial3D { Roughness = 1, MetallicSpecular = 0.1f, CullMode = BaseMaterial3D.CullModeEnum.Disabled };
            if (tex is null) mat.AlbedoColor = new Color(0.6f, 0.6f, 0.6f);
            else mat.AlbedoTexture = tex;
            if (blend) mat.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
            else if (texture.EndsWith(".png") && !Opaque().Contains(System.IO.Path.GetFileName(texture)))
            {
                mat.Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor;
                mat.AlphaScissorThreshold = 0.5f;
            }
            result = mat;
        }
        Materials[name] = result;
        return result;
    }
}
