using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Godot;

/// <summary>
/// Plays the HF client's particle effects (LineageEffect.u Emitter classes converted by tools/dat/export_fx.py into
/// assets/fx/<class>.json) with the Unreal 2 emitter rules: spawn rates, start location shapes (box, sphere, polar),
/// velocity from start position, acceleration, velocity loss, revolution, spin, size / colour scales with repeats,
/// fade in / out, sub-images, sprite facing (UseDirectionAs), mesh particles, beams; draw styles as blend modes.
/// Simulation is in the emitter's Unreal units; rendering converts to Godot (x, z, y) / 16.
/// </summary>
public static class FxPlayer
{
    public const float S = 1f / 16f;
    private static readonly Dictionary<string, JsonElement?> Defs = new();
    private static readonly Dictionary<string, Mesh?> Meshes = new();
    private static readonly Dictionary<string, Shader> Shaders = new();
    private static Dictionary<int, List<(string Effect, bool OnTarget, float Scale, float OffsetZ)>>? _skills;

    public static bool Has(string cls) => Load(cls) is not null;

    private static JsonElement? Load(string cls)
    {
        if (Defs.TryGetValue(cls, out var d)) return d;
        string path = Assets.PathOf($"fx/{cls}.json");
        JsonElement? def = null;
        if (File.Exists(path))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            def = doc.RootElement.Clone();
        }
        Defs[cls] = def;
        return def;
    }

    /// <summary>Effects of a skill (LineageSkillEffect.u): the caster's and the target's.</summary>
    public static List<(string Effect, bool OnTarget, float Scale, float OffsetZ)> SkillEffects(int skill)
    {
        if (_skills is null)
        {
            _skills = new();
            string path = Assets.PathOf("fx/skills.tsv");
            if (File.Exists(path))
                foreach (var line in File.ReadLines(path))
                {
                    var p = line.Split('\t');
                    if (p.Length < 5 || !int.TryParse(p[0], out int id)) continue;
                    if (!_skills.TryGetValue(id, out var list)) _skills[id] = list = new();
                    list.Add((p[1], p[2] == "target", Fx.F(p[3], 1), Fx.F(p[4], 0)));
                }
        }
        return _skills.TryGetValue(skill, out var l) ? l : new();
    }

    /// <summary>
    /// Starts an effect under `parent` at `center` (height of the creature's middle: an Unreal actor's location is the
    /// centre of its collision cylinder). `loop`: emitters that respawn keep running (states). Otherwise respawning
    /// emitters run for `duration` seconds (the cast) or one particle lifetime, and the effect frees itself.
    /// </summary>
    public static Node3D? Spawn(string cls, Node3D parent, float scale = 1f, float offsetZ = 0, bool loop = false, float center = 1.5f, float duration = 0)
    {
        if (Load(cls) is not { } def || !GodotObject.IsInstanceValid(parent)) return null;
        var root = new FxRoot { Name = "fx_" + cls, Position = Vector3.Up * (center + offsetZ * S), Scale = Vector3.One * Math.Max(0.05f, scale) };
        parent.AddChild(root);
        foreach (var em in def.GetProperty("emitters").EnumerateArray())
            // a RibbonEmitter is a weapon trail (needs the weapon bone): played as a sprite it was a screen-wide smear of fire
            if (!Fx.B(em, "Disabled", false) && Fx.Str(em, "Type") != "RibbonEmitter") root.Emitters.Add(new FxEmitter(root, em, loop, duration));
        foreach (var e in root.Emitters) e.Build();
        return root;
    }

    internal static Shader ShaderFor(string blend)
    {
        // v2: L2 particle textures often keep opaque alpha with black = empty; old ALPHA=col.a showed square PNGs.
        string key = blend + "|v2";
        if (Shaders.TryGetValue(key, out var s)) return s;
        string mode = blend switch { "mix" => "blend_mix", "mul" => "blend_mul", "sub" => "blend_sub", _ => "blend_add" };
        s = new Shader
        {
            Code = "shader_type spatial;\nrender_mode unshaded, cull_disabled, depth_draw_never, " + mode + ";\n" +
                   "uniform sampler2D tex : source_color, filter_linear_mipmap;\n" +
                   "uniform vec2 frames = vec2(1.0);\nuniform bool tex_alpha = false;\nvarying vec4 col;\n" +
                   "void vertex() {\n  col = COLOR;\n  float f = INSTANCE_CUSTOM.x;\n" +
                   "  UV = (UV + vec2(mod(f, frames.x), floor(f / frames.x))) / frames;\n}\n" +
                   "void fragment() {\n  vec4 t = texture(tex, UV);\n" +
                   (blend == "mul"
                       ? "  ALBEDO = mix(vec3(1.0), t.rgb * col.rgb, col.a);\n  ALPHA = 1.0;\n"
                       : "  float lum = max(max(t.r, t.g), t.b);\n" +
                         "  float coverage = tex_alpha ? t.a : 1.0;\n" +
                         // Opaque-alpha + black background (common after DAT→PNG): fall back to luminance so quads vanish.
                         "  if (tex_alpha && t.a > 0.98) coverage *= smoothstep(0.0, 0.1, lum);\n" +
                         "  else if (!tex_alpha) coverage *= smoothstep(0.0, 0.06, lum);\n" +
                         "  ALBEDO = t.rgb * col.rgb;\n" +
                         "  ALPHA = clamp(col.a * coverage, 0.0, 1.0);\n" +
                         "  if (ALPHA < 0.02) discard;\n") +
                   "}\n",
        };
        Shaders[key] = s;
        return s;
    }

    internal static ShaderMaterial Material(string blend, Texture2D? tex, int hu = 1, int hv = 1, bool texAlpha = false)
    {
        var m = new ShaderMaterial { Shader = ShaderFor(blend) };
        m.SetShaderParameter("tex", tex);
        m.SetShaderParameter("frames", new Vector2(hu, hv));
        // mix (AlphaBlend) and explicit alpha meshes read the alpha channel; add/sub still black-key via luminance.
        m.SetShaderParameter("tex_alpha", texAlpha || blend == "mix");
        return m;
    }

    private static readonly Dictionary<string, Mesh[]?> VertMeshes = new();

    /// <summary>The frames of a vertex-animated effect mesh as meshes in Godot units (Unreal units / 16).</summary>
    internal static Mesh[]? LoadVertMesh(string name, string blend)
    {
        if (VertMeshes.TryGetValue(name, out var cached)) return cached;
        Mesh[]? result = null;
        string path = Assets.PathOf($"fx/vm/{name}.json");
        if (File.Exists(path))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            var tex = Assets.LoadTexture(root.GetProperty("texture").ValueKind == JsonValueKind.String ? root.GetProperty("texture").GetString()! : "");
            var mat = Material(blend, tex, 1, 1, false);
            var tris = root.GetProperty("tris");
            var uvs = root.GetProperty("uvs");
            var frames = new List<Mesh>();
            foreach (var frame in root.GetProperty("frames").EnumerateArray())
            {
                var pts = new List<Vector3>();
                foreach (var p in frame.EnumerateArray()) pts.Add(Fx.U(new Vector3((float)p[0].GetDouble(), (float)p[1].GetDouble(), (float)p[2].GetDouble())));
                var st = new SurfaceTool();
                st.Begin(Mesh.PrimitiveType.Triangles);
                for (int i = 0; i < tris.GetArrayLength(); i++)
                    for (int k = 0; k < 3; k++)
                    {
                        st.SetUV(new Vector2((float)uvs[i][k * 2].GetDouble(), (float)uvs[i][k * 2 + 1].GetDouble()));
                        st.AddVertex(pts[tris[i][k].GetInt32()]);
                    }
                st.SetMaterial(mat);
                frames.Add(st.Commit());
            }
            result = frames.ToArray();
        }
        VertMeshes[name] = result;
        return result;
    }

    /// <summary>An effect mesh (assets/static glb) with its own textures; blend of the mesh material or `blend`.</summary>
    internal static Mesh? LoadMesh(string file, string blend, bool meshBlend)
    {
        if (file.Length == 0) return null;
        if (!Meshes.TryGetValue(file, out var mesh))
        {
            mesh = null;
            string path = Assets.PathOf(file);
            if (File.Exists(path))
            {
                var doc = new GltfDocument();
                var state = new GltfState();
                if (doc.AppendFromFile(path, state) == Error.Ok)
                    foreach (var gm in state.GetMeshes()) { mesh = gm.Mesh.GetMesh(); break; }
            }
            Meshes[file] = mesh;
        }
        if (mesh is null) return null;
        var copy = (Mesh)mesh.Duplicate();
        for (int s = 0; s < copy.GetSurfaceCount(); s++)
        {
            var flags = (mesh.SurfaceGetMaterial(s)?.ResourceName ?? "").Split(';');
            string b = blend;
            if (meshBlend) b = Array.IndexOf(flags, "add") > 0 ? "add" : Array.IndexOf(flags, "alpha") > 0 ? "mix" : blend;
            var tex = Assets.LoadTexture(flags[0]);
            if (tex is null) return null;   // a material the client lacks too (white_Protect01: etc.strengthen_ba): not a white shell
            copy.SurfaceSetMaterial(s, Material(b, tex, 1, 1, Array.IndexOf(flags, "alpha") > 0));
        }
        return copy;
    }
}

/// <summary>The effect actor: emitters, freed when all of them are done.</summary>
public partial class FxRoot : Node3D
{
    internal readonly List<FxEmitter> Emitters = new();
    /// <summary>The particles move with the owner (a level up must follow the player who runs on) instead of staying where they were born.</summary>
    internal bool Follow;

    public override void _Process(double delta)
    {
        float dt = (float)Math.Min(delta, 0.1);
        bool alive = false;
        foreach (var e in Emitters) alive |= e.Tick(dt);
        if (!alive) QueueFree();
    }
}

/// <summary>One Unreal emitter: particle simulation (Unreal units, emitter space) and its renderer.</summary>
internal sealed class FxEmitter
{
    private struct P
    {
        public bool Alive;
        public float Time, Life;
        public Vector3 Loc, Vel, Size, Spin, SpinRate, Rev, RevCenter, ColorMul;
        public Transform3D Space;      // the emitter's world transform at spawn (independent particles stay in place)
        public Vector3 End;            // beams
        public int Frame0;
    }

    private readonly FxRoot _root;
    private readonly JsonElement _e;
    private readonly bool _loop;
    private readonly string _type;
    private readonly int _max;
    private readonly P[] _p;
    private float _delay, _frac, _spawnTime;
    private int _spawned;
    private readonly float _duration;
    private MultiMeshInstance3D? _mmi;
    private ImmediateMesh? _beamMesh;
    private ShaderMaterial? _beamMat;

    private readonly (float, float) _lifeR, _sphereR, _radialR, _beamDist;
    private readonly float _ipps, _pps, _opacity, _fadeIn, _fadeOut, _colorRep, _sizeRep, _velRep, _revRep;
    private readonly bool _respawn, _auto, _uniform, _useSize, _useColor, _spin, _fadeInOn, _fadeOutOn, _useRev,
        _independent, _alphaColor, _particleColor, _useVelScale, _useRevScale, _randomSub;
    private readonly (Vector3 Min, Vector3 Max) _locR, _velR, _sizeR, _spinR, _spinRateR, _mulR, _lossR, _polarR, _revR, _revCenterR, _maxVel;
    private readonly Vector3 _offset, _acc, _spinDir, _projNormal, _rotOffset;
    private readonly int _shape, _dirFrom, _useDirAs, _hu, _hv, _sub0, _sub1, _otherLoc, _otherVel, _endBy, _useRotFrom, _draw;
    private readonly List<(float T, Color C)> _colors = new();
    private readonly List<(float T, float V)> _sizes = new(), _velScale = new(), _revScale = new();
    private readonly List<(Vector3 Min, Vector3 Max)> _ends = new();

    public FxEmitter(FxRoot root, JsonElement e, bool loop, float duration)
    {
        _root = root;
        _e = e;
        _loop = loop;
        _duration = duration;
        _type = Fx.Str(e, "Type");
        _max = Math.Clamp((int)Math.Round(Fx.I(e, "MaxParticles", 10) * GameSettings.FxFactor), 1, 300);   // fewer particles on the lower profiles
        _p = new P[_max];
        _lifeR = Fx.R(e, "LifetimeRange", 4, 4);
        _ipps = Fx.F(e, "InitialParticlesPerSecond", 0);
        _pps = Fx.F(e, "ParticlesPerSecond", 0);
        _respawn = Fx.B(e, "RespawnDeadParticles", true);
        _auto = Fx.B(e, "AutomaticInitialSpawning", true);
        var dr = Fx.R(e, "InitialDelayRange", 0, 0);
        _delay = dr.Item1 + (dr.Item2 - dr.Item1) * GD.Randf();
        _offset = Fx.V(e, "StartLocationOffset");
        _locR = Fx.RV(e, "StartLocationRange");
        _shape = Fx.I(e, "StartLocationShape", 0);
        _sphereR = Fx.R(e, "SphereRadiusRange", 0, 0);
        _polarR = Fx.RV(e, "StartLocationPolarRange");
        _velR = Fx.RV(e, "StartVelocityRange");
        _radialR = Fx.R(e, "StartVelocityRadialRange", 0, 0);
        _dirFrom = Fx.I(e, "GetVelocityDirectionFrom", 0);
        _acc = Fx.V(e, "Acceleration");
        _lossR = Fx.RV(e, "VelocityLossRange");
        _maxVel = Fx.RV(e, "MaxAbsVelocity", 10000);
        _sizeR = Fx.RV(e, "StartSizeRange", IsMesh ? 1 : 100);   // a mesh emitter without a size is the mesh itself (scale 1), a sprite one is 100 units
        _uniform = Fx.B(e, "UniformSize", false);
        _useSize = Fx.B(e, "UseSizeScale", false);
        _sizeRep = Fx.F(e, "SizeScaleRepeats", 0);
        Fx.Curve(e, "SizeScale", "RelativeSize", _sizes);
        _useVelScale = Fx.B(e, "UseVelocityScale", false);
        _velRep = Fx.F(e, "VelocityScaleRepeats", 0);
        if (e.TryGetProperty("VelocityScale", out var vs) && vs.ValueKind == JsonValueKind.Array)
            foreach (var k in vs.EnumerateArray())
            {
                var v = Fx.V(k, "RelativeVelocity", 1);
                _velScale.Add((Fx.F(k, "RelativeTime", 0), (v.X + v.Y + v.Z) / 3));
            }
        _useRev = Fx.B(e, "UseRevolution", false);
        _revR = Fx.RV(e, "RevolutionsPerSecondRange");
        _revCenterR = Fx.RV(e, "RevolutionCenterOffsetRange");
        _useRevScale = Fx.B(e, "UseRevolutionScale", false);
        _revRep = Fx.F(e, "RevolutionScaleRepeats", 0);
        if (e.TryGetProperty("RevolutionScale", out var rs) && rs.ValueKind == JsonValueKind.Array)
            foreach (var k in rs.EnumerateArray())
            {
                var v = Fx.V(k, "RelativeRevolution", 1);
                _revScale.Add((Fx.F(k, "RelativeTime", 0), (v.X + v.Y + v.Z) / 3));
            }
        _spin = Fx.B(e, "SpinParticles", false);
        _spinR = Fx.RV(e, "StartSpinRange");
        _spinRateR = Fx.RV(e, "SpinsPerSecondRange");
        _spinDir = Fx.V(e, "SpinCCWorCW", 0.5f);
        _useColor = Fx.B(e, "UseColorScale", false);
        _colorRep = Fx.F(e, "ColorScaleRepeats", 0);
        if (e.TryGetProperty("ColorScale", out var cs) && cs.ValueKind == JsonValueKind.Array)
            foreach (var k in cs.EnumerateArray())
                if (k.TryGetProperty("Color", out var c) && c.ValueKind == JsonValueKind.Array && c.GetArrayLength() >= 4)
                    _colors.Add((Fx.F(k, "RelativeTime", 0), new Color(c[0].GetInt32() / 255f, c[1].GetInt32() / 255f, c[2].GetInt32() / 255f, c[3].GetInt32() / 255f)));
        _mulR = Fx.RV(e, "ColorMultiplierRange", 1);
        _opacity = Fx.F(e, "Opacity", 1);
        _fadeInOn = Fx.B(e, "FadeIn", false);
        _fadeOutOn = Fx.B(e, "FadeOut", false);
        _fadeIn = Fx.F(e, "FadeInEndTime", 0);
        _fadeOut = Fx.F(e, "FadeOutStartTime", 0);
        _independent = Fx.I(e, "CoordinateSystem", 0) != 1;
        _useDirAs = Fx.I(e, "UseDirectionAs", 0);
        var pn = Fx.V(e, "ProjectionNormal", 0);
        _projNormal = pn.LengthSquared() > 1e-6f ? pn.Normalized() : new Vector3(0, 0, 1);
        if (e.TryGetProperty("QuadOffset", out var qo) && qo.ValueKind == JsonValueKind.Array && qo.GetArrayLength() >= 2)
            _quadOff = new Vector2(qo[0].GetSingle(), qo[1].GetSingle());
        _hu = Math.Max(1, Fx.I(e, "TextureUSubdivisions", 1));
        _hv = Math.Max(1, Fx.I(e, "TextureVSubdivisions", 1));
        _sub0 = Fx.I(e, "SubdivisionStart", 0);
        _sub1 = Fx.I(e, "SubdivisionEnd", 0);
        if (_sub1 <= _sub0) _sub1 = _hu * _hv;
        _randomSub = Fx.B(e, "UseRandomSubdivision", false);
        _otherLoc = Fx.I(e, "AddLocationFromOtherEmitter", -1);
        _otherVel = Fx.I(e, "AddVelocityFromOtherEmitter", -1);
        _draw = Fx.I(e, "DrawStyle", 3);
        _alphaColor = _draw is 1 or 4;
        _particleColor = !IsMesh || Fx.B(e, "UseParticleColor", false) || !Fx.B(e, "UseMeshBlendMode", true);
        _useRotFrom = Fx.I(e, "UseRotationFrom", 0);
        _rotOffset = Fx.Rot(e, "RotationOffset");
        _endBy = Fx.I(e, "DetermineEndPointBy", 0);
        _beamDist = Fx.R(e, "BeamDistanceRange", 0, 0);
        if (e.TryGetProperty("BeamEndPoints", out var be) && be.ValueKind == JsonValueKind.Array)
            foreach (var k in be.EnumerateArray()) _ends.Add(Fx.RV(k, "offset"));
    }

    private Mesh[]? _frames;
    /// <summary>"QuadOffset" [x, y] of the effect file (optional, in halves of the particle's size on the screen): moves the picture
    /// off its particle; set by hand for the mobile quest marker so its glow sits on the scroll.</summary>
    private Vector2 _quadOff;
    private bool IsMesh => _type is "MeshEmitter" or "VertMeshEmitter";

    // EParticleDrawStyle: 0 Regular, 1 AlphaBlend, 2 Modulated, 3 Translucent, 4 AlphaModulate, 5 Darken, 6 Brighten
    private string Blend => _draw switch { 0 or 1 or 4 => "mix", 2 => "mul", 5 => "sub", _ => "add" };

    public void Build()
    {
        var tex = Assets.LoadTexture(Fx.Str(_e, "TextureFile"));
        if (_type == "BeamEmitter")
        {
            if (tex is null) return;
            _beamMesh = new ImmediateMesh();
            _beamMat = FxPlayer.Material(Blend, tex);
            _root.AddChild(new MeshInstance3D { Mesh = _beamMesh, TopLevel = true, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
            return;
        }
        Mesh? mesh = null;
        if (_type == "MeshEmitter")
            mesh = FxPlayer.LoadMesh(Fx.Str(_e, "MeshFile"), Blend, Fx.B(_e, "UseMeshBlendMode", true));
        else if (_type == "VertMeshEmitter")
        {
            // a vertex-animated mesh (assets/fx/vm, tools/dat/export_vertmesh.py): one mesh per frame
            _frames = FxPlayer.LoadVertMesh(Fx.Str(_e, "VertexMesh").Split('.')[^1].ToLowerInvariant(), Blend);
            mesh = _frames is { Length: > 0 } ? _frames[0] : null;
        }
        else if (tex is not null)
            mesh = new QuadMesh { Size = new Vector2(2, 2), Material = FxPlayer.Material(Blend, tex, _hu, _hv) };
        if (mesh is null) return;
        var mm = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseColors = true, UseCustomData = true,
            Mesh = mesh, InstanceCount = _max, VisibleInstanceCount = 0,
        };
        _mmi = new MultiMeshInstance3D { Multimesh = mm, TopLevel = true, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        _mmi.CustomAabb = new Aabb(new Vector3(-1e4f, -1e4f, -1e4f), new Vector3(2e4f, 2e4f, 2e4f));
        _root.AddChild(_mmi);
    }

    // ------------------------------------------------------------------ simulation
    /// <summary>Advances the emitter; false when it has nothing more to show.</summary>
    public bool Tick(float dt)
    {
        if (_mmi is null && _beamMesh is null) return false;
        if (_delay > 0)
        {
            _delay -= dt;
            return true;
        }
        _spawnTime += dt;
        Spawn(dt);
        int alive = 0;
        for (int i = 0; i < _max; i++)
        {
            ref var p = ref _p[i];
            if (!p.Alive) continue;
            p.Time += dt;
            if (p.Time >= p.Life)
            {
                p.Alive = false;
                continue;
            }
            alive++;
            float rt = p.Time / p.Life;
            p.Vel += _acc * dt;
            if (_lossR.Max != Vector3.Zero || _lossR.Min != Vector3.Zero)
                p.Vel -= p.Vel * ((_lossR.Min + _lossR.Max) * 0.5f) * dt;
            p.Vel = p.Vel.Clamp(-_maxVel.Max, _maxVel.Max);
            float vscale = _useVelScale ? Fx.At(_velScale, rt, _velRep, 1) : 1;
            p.Loc += p.Vel * vscale * dt;
            if (_useRev)
            {
                float rscale = _useRevScale ? Fx.At(_revScale, rt, _revRep, 1) : 1;
                var r = p.Rev * (Mathf.Tau * dt * rscale);
                p.Loc = p.RevCenter + Fx.RotU(p.Loc - p.RevCenter, r.Y, r.Z, r.X);
            }
            if (_spin) p.Spin += p.SpinRate * dt;
        }
        bool spawning = SpawnOpen();
        if (_beamMesh is not null) RenderBeams();
        else Render();
        return alive > 0 || spawning;
    }

    private float LifeMax => Math.Max(0.05f, _lifeR.Item2);

    private bool SpawnOpen()
    {
        if (_loop) return true;   // a state effect repeats while the state lasts (the client respawns the effect)
        if (!_respawn) return _spawned < _max;
        return _spawnTime < (_duration > 0 ? _duration : LifeMax);
    }

    private void Spawn(float dt)
    {
        if (!SpawnOpen()) return;
        bool initial = _spawned < _max;
        float rate = initial && _ipps > 0 ? _ipps : _pps > 0 ? _pps : _max / LifeMax;
        _frac += rate * dt;
        while (_frac >= 1)
        {
            _frac -= 1;
            if (!_respawn && !_loop && _spawned >= _max) { _frac = 0; break; }
            int slot = Array.FindIndex(_p, q => !q.Alive);
            if (slot < 0) { _frac = 0; break; }
            SpawnOne(slot);
            _spawned++;
        }
    }

    private static float Rnd(float a, float b) => a + (b - a) * GD.Randf();
    private static Vector3 Rnd((Vector3 Min, Vector3 Max) r) => new(Rnd(r.Min.X, r.Max.X), Rnd(r.Min.Y, r.Max.Y), Rnd(r.Min.Z, r.Max.Z));

    private void SpawnOne(int i)
    {
        var p = new P { Alive = true, Time = 0, Life = Math.Max(0.02f, Rnd(_lifeR.Item1, _lifeR.Item2)) };
        var loc = _offset;
        switch (_shape)
        {
            case 1:   // sphere
                loc += RandomDir() * Rnd(_sphereR.Item1, _sphereR.Item2) + Rnd(_locR);
                break;
            case 2:   // polar: X azimuth, Y polar angle (degrees), Z radius
                var pr = Rnd(_polarR);
                float th = Mathf.DegToRad(pr.X), ph = Mathf.DegToRad(pr.Y);
                loc += new Vector3(Mathf.Sin(ph) * Mathf.Cos(th), Mathf.Sin(ph) * Mathf.Sin(th), Mathf.Cos(ph)) * pr.Z;
                break;
            default:  // box
                loc += Rnd(_locR);
                break;
        }
        var vel = Rnd(_velR);
        switch (_dirFrom)
        {
            case 1: vel = loc.Normalized() * vel; break;            // StartPositionAndOwner (component-wise)
            case 2: vel = -loc.Normalized() * vel; break;           // OwnerAndStartPosition
            case 3: vel += loc.Normalized() * Rnd(_radialR.Item1, _radialR.Item2); break;   // AddRadial
        }
        if (_otherLoc >= 0 && _otherLoc < _root.Emitters.Count && _root.Emitters[_otherLoc].AnyParticle(i) is { } o)
            loc += o.Loc;
        if (_otherVel >= 0 && _otherVel < _root.Emitters.Count && _root.Emitters[_otherVel].AnyParticle(i) is { } ov)
            vel += ov.Vel;
        p.Loc = loc;
        p.Vel = vel;
        var size = Rnd(_sizeR);
        p.Size = _uniform ? new Vector3(size.X, size.X, size.X) : size;
        if (_spin)
        {
            p.Spin = Rnd(_spinR);
            var rate = Rnd(_spinRateR);
            if (GD.Randf() > _spinDir.X) rate.X = -rate.X;
            if (GD.Randf() > _spinDir.Y) rate.Y = -rate.Y;
            if (GD.Randf() > _spinDir.Z) rate.Z = -rate.Z;
            p.SpinRate = rate;
        }
        if (_useRev)
        {
            p.Rev = Rnd(_revR);
            p.RevCenter = Rnd(_revCenterR);
        }
        p.ColorMul = Rnd(_mulR);
        int total = _hu * _hv;
        p.Frame0 = Math.Clamp(_randomSub ? (int)Rnd(_sub0, _sub1) : _sub0, 0, total - 1);
        p.Space = _root.GlobalTransform;
        if (_type == "BeamEmitter")
        {
            switch (_endBy)
            {
                case 1:   // distance along the velocity
                    p.End = loc + (vel.LengthSquared() > 1e-6f ? vel.Normalized() : new Vector3(0, 0, 1)) * Rnd(_beamDist.Item1, _beamDist.Item2);
                    break;
                case 2:   // offset from the start
                case 5:   // offset from the owner
                    var off = _ends.Count > 0 ? Rnd(_ends[(int)(GD.Randf() * _ends.Count) % _ends.Count]) : Vector3.Zero;
                    p.End = _endBy == 5 ? off : loc + off;
                    break;
                default:
                    p.End = loc + vel;
                    break;
            }
            p.Vel = Vector3.Zero;
        }
        _p[i] = p;
    }

    private P? AnyParticle(int i)
    {
        if (_p[i % _max].Alive) return _p[i % _max];
        foreach (var q in _p) if (q.Alive) return q;
        return null;
    }

    private static Vector3 RandomDir()
    {
        Vector3 v;
        do v = new Vector3(GD.Randf() * 2 - 1, GD.Randf() * 2 - 1, GD.Randf() * 2 - 1); while (v.LengthSquared() > 1 || v.LengthSquared() < 1e-4f);
        return v.Normalized();
    }

    // ------------------------------------------------------------------ rendering
    private Color ColorOf(in P p, float rt)
    {
        Color c = _useColor && _colors.Count > 0 ? Fx.ColorAt(_colors, rt, _colorRep) : Colors.White;
        c = _particleColor ? new Color(c.R * p.ColorMul.X, c.G * p.ColorMul.Y, c.B * p.ColorMul.Z, _alphaColor ? c.A : 1) : Colors.White;
        float a = c.A * _opacity;
        if (_fadeOutOn && p.Time > _fadeOut && p.Life > _fadeOut) a *= Math.Clamp(1 - (p.Time - _fadeOut) / (p.Life - _fadeOut), 0, 1);
        if (_fadeInOn && _fadeIn > 0 && p.Time < _fadeIn) a *= Math.Clamp(p.Time / _fadeIn, 0, 1);
        c.A = a;
        return c;
    }

    private Transform3D SpaceOf(in P p) => _independent && !_root.Follow ? p.Space : _root.GlobalTransform;

    private void Render()
    {
        var cam = _root.GetViewport()?.GetCamera3D();
        var mm = _mmi!.Multimesh;
        int n = 0, total = _hu * _hv;
        for (int i = 0; i < _max; i++)
        {
            ref var p = ref _p[i];
            if (!p.Alive) continue;
            float rt = p.Time / p.Life;
            var space = SpaceOf(p);
            float sscale = space.Basis.Scale.X;
            var pos = space * Fx.U(p.Loc);
            float k = _useSize ? Fx.At(_sizes, rt, _sizeRep, 1) : 1;
            Basis basis;
            if (IsMesh)
            {
                // a mesh particle's size is the mesh's scale per axis; spin in turns: X yaw, Y pitch, Z roll
                var spin = _spin ? p.Spin * Mathf.Tau : Vector3.Zero;
                var off = _useRotFrom == 2 ? _rotOffset : Vector3.Zero;
                basis = space.Basis.Orthonormalized() * Fx.UBasis(spin.Y + off.X, spin.X + off.Y, spin.Z + off.Z);
                var sz = p.Size * k * sscale;
                basis *= Basis.FromScale(new Vector3(sz.X, sz.Z, sz.Y));
            }
            else
            {
                // a sprite's size is its half width in Unreal units
                float hw = p.Size.X * k * FxPlayer.S * sscale, hh = (_uniform ? p.Size.X : p.Size.Y) * k * FxPlayer.S * sscale;
                Vector3 right, up, normal;
                var toCam = cam is null ? Vector3.Back : (cam.GlobalPosition - pos).Normalized();
                var vdir = space.Basis * Fx.U(p.Vel);
                vdir = vdir.LengthSquared() > 1e-10f ? vdir.Normalized() : Vector3.Up;
                var pnorm = (space.Basis * Fx.U(_projNormal)).Normalized();
                switch (_useDirAs)
                {
                    case 1: up = vdir; right = up.Cross(toCam).Normalized(); normal = right.Cross(up); break;
                    case 2: right = vdir; up = toCam.Cross(right).Normalized(); normal = right.Cross(up); break;
                    case 3: normal = vdir; right = (Math.Abs(normal.Y) > 0.99f ? Vector3.Right : Vector3.Up.Cross(normal)).Normalized(); up = normal.Cross(right); break;
                    case 4: normal = pnorm; right = (Math.Abs(normal.Y) > 0.99f ? Vector3.Right : Vector3.Up.Cross(normal)).Normalized(); up = normal.Cross(right); break;
                    case 5: normal = pnorm; up = (vdir - normal * vdir.Dot(normal)).Normalized(); right = up.Cross(normal); break;
                    case 6: normal = pnorm; right = (vdir - normal * vdir.Dot(normal)).Normalized(); up = normal.Cross(right); break;
                    default:
                        right = cam?.GlobalBasis.X ?? Vector3.Right;
                        up = cam?.GlobalBasis.Y ?? Vector3.Up;
                        normal = cam?.GlobalBasis.Z ?? Vector3.Back;
                        break;
                }
                if (_spin && _useDirAs is 0 or 3 or 4)
                {
                    float a = p.Spin.X * Mathf.Tau, ca = Mathf.Cos(a), sa = Mathf.Sin(a);
                    (right, up) = (right * ca + up * sa, up * ca - right * sa);
                }
                basis = new Basis(right * hw, up * hh, normal);
                pos += (cam?.GlobalBasis.X ?? Vector3.Right) * (_quadOff.X * hw) + (cam?.GlobalBasis.Y ?? Vector3.Up) * (_quadOff.Y * hh);   // on the screen, not turned with the spin
            }
            mm.SetInstanceTransform(n, new Transform3D(basis, pos));
            mm.SetInstanceColor(n, ColorOf(p, rt));
            int frame = p.Frame0;
            if (!_randomSub && total > 1) frame = Math.Clamp(_sub0 + (int)(rt * (_sub1 - _sub0)), 0, total - 1);
            mm.SetInstanceCustomData(n, new Color(frame, 0, 0, 0));
            n++;
        }
        mm.VisibleInstanceCount = n;
        if (_frames is { Length: > 1 } && n > 0)
        {
            // the vertex animation at 12 frames a second over the first particle's life
            float t = 0;
            foreach (var q in _p) if (q.Alive) { t = q.Time; break; }
            var frame = _frames[(int)(t * 12) % _frames.Length];
            if (mm.Mesh != frame) mm.Mesh = frame;
        }
    }

    private void RenderBeams()
    {
        var cam = _root.GetViewport()?.GetCamera3D();
        var im = _beamMesh!;
        im.ClearSurfaces();
        bool any = false;
        for (int i = 0; i < _max; i++)
        {
            ref var p = ref _p[i];
            if (!p.Alive) continue;
            float rt = p.Time / p.Life;
            var space = SpaceOf(p);
            var a = space * Fx.U(p.Loc);
            var b = space * Fx.U(p.End);
            var dir = b - a;
            if (dir.LengthSquared() < 1e-8f) continue;
            float k = _useSize ? Fx.At(_sizes, rt, _sizeRep, 1) : 1;
            float w = p.Size.X * k * FxPlayer.S * space.Basis.Scale.X;
            var toCam = cam is null ? Vector3.Back : (cam.GlobalPosition - (a + b) * 0.5f).Normalized();
            var side = dir.Cross(toCam).Normalized() * w;
            var c = ColorOf(p, rt);
            if (!any) { im.SurfaceBegin(Mesh.PrimitiveType.Triangles, _beamMat); any = true; }
            void Vtx(Vector3 v, float u, float t) { im.SurfaceSetColor(c); im.SurfaceSetUV(new Vector2(u, t)); im.SurfaceAddVertex(v); }
            Vtx(a - side, 0, 1); Vtx(a + side, 0, 0); Vtx(b + side, 1, 0);
            Vtx(a - side, 0, 1); Vtx(b + side, 1, 0); Vtx(b - side, 1, 1);
        }
        if (any) im.SurfaceEnd();
    }
}

/// <summary>Helpers: JSON reading of the exported properties and Unreal to Godot conversion.</summary>
internal static class Fx
{
    /// <summary>Unreal (x, y, z) units -> Godot (x, z, y) / 16.</summary>
    public static Vector3 U(Vector3 v) => new(v.X * FxPlayer.S, v.Z * FxPlayer.S, v.Y * FxPlayer.S);

    /// <summary>Rotates an Unreal vector by pitch (around Y), yaw (around Z), roll (around X), radians.</summary>
    public static Vector3 RotU(Vector3 v, float pitch, float yaw, float roll)
    {
        if (roll != 0) { float c = Mathf.Cos(roll), s = Mathf.Sin(roll); v = new Vector3(v.X, v.Y * c - v.Z * s, v.Y * s + v.Z * c); }
        if (pitch != 0) { float c = Mathf.Cos(pitch), s = Mathf.Sin(pitch); v = new Vector3(v.X * c - v.Z * s, v.Y, v.X * s + v.Z * c); }
        if (yaw != 0) { float c = Mathf.Cos(yaw), s = Mathf.Sin(yaw); v = new Vector3(v.X * c - v.Y * s, v.X * s + v.Y * c, v.Z); }
        return v;
    }

    /// <summary>Godot basis of an Unreal rotation (radians).</summary>
    public static Basis UBasis(float pitch, float yaw, float roll)
    {
        if (pitch == 0 && yaw == 0 && roll == 0) return Basis.Identity;
        Vector3 Col(Vector3 g) { var r = RotU(new Vector3(g.X, g.Z, g.Y), pitch, yaw, roll); return new Vector3(r.X, r.Z, r.Y); }
        return new Basis(Col(Vector3.Right), Col(Vector3.Up), Col(Vector3.Back));
    }

    public static float At(List<(float T, float V)> keys, float rt, float repeats, float d)
    {
        if (keys.Count == 0) return d;
        float t = rt * (repeats + 1);
        if (repeats > 0) t -= Mathf.Floor(t);
        if (t <= keys[0].T) return keys[0].V;
        for (int i = 1; i < keys.Count; i++)
            if (t <= keys[i].T)
                return Mathf.Lerp(keys[i - 1].V, keys[i].V, (t - keys[i - 1].T) / Math.Max(1e-4f, keys[i].T - keys[i - 1].T));
        return keys[^1].V;
    }

    public static Color ColorAt(List<(float T, Color C)> keys, float rt, float repeats)
    {
        float t = rt * (repeats + 1);
        if (repeats > 0) t -= Mathf.Floor(t);
        if (t <= keys[0].T) return keys[0].C;
        for (int i = 1; i < keys.Count; i++)
            if (t <= keys[i].T)
                return keys[i - 1].C.Lerp(keys[i].C, (t - keys[i - 1].T) / Math.Max(1e-4f, keys[i].T - keys[i - 1].T));
        return keys[^1].C;
    }

    public static void Curve(JsonElement e, string key, string value, List<(float T, float V)> into)
    {
        if (!e.TryGetProperty(key, out var a) || a.ValueKind != JsonValueKind.Array) return;
        foreach (var k in a.EnumerateArray()) into.Add((F(k, "RelativeTime", 0), F(k, value, 1)));
    }

    public static float F(string s, float d) => float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : d;
    public static string Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    public static int I(JsonElement e, string k, int d)
    {
        if (!e.TryGetProperty(k, out var v)) return d;
        return v.ValueKind switch { JsonValueKind.Number => (int)v.GetDouble(), JsonValueKind.True => 1, JsonValueKind.False => 0, _ => d };
    }

    public static float F(JsonElement e, string k, float d) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? (float)v.GetDouble() : d;

    public static bool B(JsonElement e, string k, bool d)
    {
        if (!e.TryGetProperty(k, out var v)) return d;
        return v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, JsonValueKind.Number => v.GetDouble() != 0, _ => d };
    }

    public static Vector3 V(JsonElement e, string k, float d = 0)
    {
        if (!e.TryGetProperty(k, out var v)) return Vector3.One * d;
        if (v.ValueKind == JsonValueKind.Array && v.GetArrayLength() == 3) return new Vector3((float)v[0].GetDouble(), (float)v[1].GetDouble(), (float)v[2].GetDouble());
        if (v.ValueKind == JsonValueKind.Object) return new Vector3(F(v, "X", d), F(v, "Y", d), F(v, "Z", d));
        return Vector3.One * d;
    }

    /// <summary>An Unreal rotator property (pitch, yaw, roll in 65536ths of a turn) as radians.</summary>
    public static Vector3 Rot(JsonElement e, string k)
    {
        if (!e.TryGetProperty(k, out var v)) return Vector3.Zero;
        Vector3 r = v.ValueKind == JsonValueKind.Array && v.GetArrayLength() == 3
            ? new Vector3((float)v[0].GetDouble(), (float)v[1].GetDouble(), (float)v[2].GetDouble())
            : v.ValueKind == JsonValueKind.Object ? new Vector3(F(v, "Pitch", 0), F(v, "Yaw", 0), F(v, "Roll", 0)) : Vector3.Zero;
        return r * (Mathf.Tau / 65536f);
    }

    public static (float, float) R(JsonElement e, string k, float dmin, float dmax)
    {
        if (!e.TryGetProperty(k, out var v) || v.ValueKind != JsonValueKind.Object) return (dmin, dmax);
        return (F(v, "Min", 0), F(v, "Max", 0));
    }

    public static (Vector3 Min, Vector3 Max) RV(JsonElement e, string k, float d = 0)
    {
        if (!e.TryGetProperty(k, out var v) || v.ValueKind != JsonValueKind.Object) return (Vector3.One * d, Vector3.One * d);
        (float, float) Rr(string a) => v.TryGetProperty(a, out var r) && r.ValueKind == JsonValueKind.Object ? (F(r, "Min", 0), F(r, "Max", 0)) : (d, d);
        var (x0, x1) = Rr("X"); var (y0, y1) = Rr("Y"); var (z0, z1) = Rr("Z");
        return (new Vector3(x0, y0, z0), new Vector3(x1, y1, z1));
    }
}
