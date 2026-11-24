using System;
using System.Collections.Generic;
using System.IO;
using Godot;

/// <summary>
/// The light over dropped gear (weapons, armor, jewels) until it is picked up, in the manner of loot beams of
/// action RPGs (Diablo): not tubes but camera-facing upright planes - a wide soft golden glow and a thin white-hot core
/// - with energy flowing up through the beam (scrolling noise), the top melting away in ragged wisps, a soft pool of
/// light on the ground (no ring) and quick streaks of light shooting up along the beam. Gear = an item of the
/// server's Itemdata of type weapon / armor / accessary (icons/itemgrades.tsv).
/// </summary>
public static class LootGlow
{
    private const string Common = @"
shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never, blend_add, shadows_disabled;
float hash(vec2 p) { return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453); }
float noise(vec2 p) {
    vec2 i = floor(p), f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    return mix(mix(hash(i), hash(i + vec2(1.0, 0.0)), u.x), mix(hash(i + vec2(0.0, 1.0)), hash(i + vec2(1.0, 1.0)), u.x), u.y);
}
float fbm(vec2 p) { float v = 0.0, a = 0.5; for (int i = 0; i < 4; i++) { v += a * noise(p); p *= 2.07; a *= 0.5; } return v; }
void billboard_y(inout mat4 mv, mat4 view, mat4 inv_view, mat4 model) {
    vec3 up = vec3(0.0, 1.0, 0.0);
    vec3 side = normalize(cross(up, inv_view[2].xyz));
    vec3 front = normalize(cross(side, up));
    mv = view * mat4(vec4(side * length(model[0].xyz), 0.0), vec4(up * length(model[1].xyz), 0.0), vec4(front, 0.0), model[3]);
}
";

    private const string BeamCode = Common + @"
uniform vec4 color : source_color = vec4(1.0, 0.72, 0.25, 1.0);
uniform float width_power = 2.0;    // how fast it falls off to the sides
uniform float strength = 1.0;
uniform float whiteness = 0.0;      // the core is white-hot
void vertex() { billboard_y(MODELVIEW_MATRIX, VIEW_MATRIX, INV_VIEW_MATRIX, MODEL_MATRIX); }
void fragment() {
    float x = abs(UV.x * 2.0 - 1.0);
    float y = 1.0 - UV.y;                                   // 0 ground .. 1 top
    float across = exp(-x * x * width_power * 4.0);          // soft gaussian across the beam
    // energy rising through the beam
    float flow = fbm(vec2(UV.x * 3.0, y * 2.5 - TIME * 0.9)) * 0.6 + fbm(vec2(UV.x * 7.0 + 5.0, y * 5.0 - TIME * 1.6)) * 0.4;
    // the top melts away in ragged wisps
    float edge = 0.55 + 0.35 * fbm(vec2(UV.x * 4.0, y * 2.0 - TIME * 0.6));
    float top = 1.0 - smoothstep(edge - 0.35, edge + 0.15, y);
    float foot = smoothstep(0.0, 0.04, y);
    float pulse = 0.88 + 0.12 * sin(TIME * 2.2);
    float a = strength * across * top * foot * (0.55 + 0.75 * flow) * pulse;
    vec3 c = mix(color.rgb, vec3(1.0, 0.98, 0.92), whiteness * across);
    ALBEDO = c * a * 1.5;
    ALPHA = clamp(a, 0.0, 1.0);
}";

    private const string PoolCode = Common + @"
uniform vec4 color : source_color = vec4(1.0, 0.72, 0.25, 1.0);
void fragment() {
    vec2 p = UV * 2.0 - 1.0;
    float r = length(p);
    // a soft pool of light on the ground, its rim breathing with noise
    float n = fbm(p * 3.0 + vec2(TIME * 0.25, -TIME * 0.2));
    float a = exp(-r * r * 3.2) * (0.6 + 0.5 * n) * (0.85 + 0.15 * sin(TIME * 2.2));
    ALBEDO = color.rgb * a * 1.2;
    ALPHA = clamp(a * 0.8, 0.0, 1.0);
}";

    private const string StreakCode = Common + @"
void vertex() { billboard_y(MODELVIEW_MATRIX, VIEW_MATRIX, INV_VIEW_MATRIX, MODEL_MATRIX); }
uniform vec4 tint : source_color = vec4(1.0, 0.9, 0.6, 1.0);
void fragment() {
    vec2 p = UV * 2.0 - 1.0;
    // a thin bright streak of light, tapering at both ends
    float a = exp(-p.x * p.x * 18.0) * (1.0 - p.y * p.y) * COLOR.a;
    ALBEDO = tint.rgb * a * 2.0;
    ALPHA = clamp(a, 0.0, 1.0);
}";

    private static Shader? _beam, _pool, _streak;
    private static Dictionary<int, string>? _types;

    /// <summary>Weapons, armor and jewels (server Itemdata types), the things worth a light on the ground.</summary>
    public static bool IsGear(int itemId)
    {
        if (_types is null)
        {
            _types = new();
            string path = Assets.PathOf("icons/itemgrades.tsv");
            if (File.Exists(path))
                foreach (var line in File.ReadLines(path))
                {
                    var p = line.Split('\t');
                    if (p.Length >= 2 && int.TryParse(p[0], out int id)) _types[id] = p[1];
                }
        }
        return _types.TryGetValue(itemId, out var t) && t is "weapon" or "armor" or "accessary";
    }

    /// <summary>The golden beam of dropped gear.</summary>
    public static readonly Color Gold = new(1f, 0.72f, 0.25f);
    /// <summary>The white beam over a dead character, to be seen from afar.</summary>
    public static readonly Color White = new(0.82f, 0.9f, 1f);

    public static Node3D Build() => Build(Gold);

    private static ShaderMaterial Tinted(Shader shader, string param, Color color)
    {
        var m = new ShaderMaterial { Shader = shader };
        m.SetShaderParameter(param, color);
        return m;
    }

    public static Node3D Build(Color color)
    {
        var root = new Node3D { Name = "LootGlow" };
        _beam ??= new Shader { Code = BeamCode };
        _pool ??= new Shader { Code = PoolCode };
        _streak ??= new Shader { Code = StreakCode };
        // the wide golden glow and the thin white-hot core of the beam
        foreach (var (width, height, falloff, strength, white) in new[] { (2.4f, 11f, 1.6f, 0.6f, 0f), (0.6f, 12.5f, 2.2f, 1.0f, 0.85f) })
        {
            var m = new ShaderMaterial { Shader = _beam };
            m.SetShaderParameter("width_power", falloff);
            m.SetShaderParameter("strength", strength);
            m.SetShaderParameter("whiteness", white);
            m.SetShaderParameter("color", color);
            root.AddChild(new MeshInstance3D
            {
                Mesh = new QuadMesh { Size = new Vector2(width, height) }, MaterialOverride = m,
                Position = Vector3.Up * (height / 2f), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            });
        }
        // the pool of light on the ground
        root.AddChild(new MeshInstance3D
        {
            Mesh = new PlaneMesh { Size = new Vector2(3.2f, 3.2f) }, MaterialOverride = Tinted(_pool, "color", color),
            Position = Vector3.Up * 0.04f, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        });
        // streaks of light shooting up along the beam
        var fade = new Gradient();
        fade.SetColor(0, new Color(1f, 1f, 1f, 0f));
        fade.AddPoint(0.2f, new Color(1f, 1f, 1f, 1f));
        fade.SetColor(fade.GetPointCount() - 1, new Color(1f, 1f, 1f, 0f));
        root.AddChild(new CpuParticles3D
        {
            Amount = 10, Lifetime = 2.0, Preprocess = 2.0, Mesh = new QuadMesh { Size = new Vector2(0.07f, 1.0f), Material = Tinted(_streak, "tint", color.Lerp(Colors.White, 0.4f)) },
            EmissionShape = CpuParticles3D.EmissionShapeEnum.Box, EmissionBoxExtents = new Vector3(0.3f, 0.3f, 0.3f), Position = Vector3.Up * 0.4f,
            Direction = Vector3.Up, Spread = 2f, Gravity = Vector3.Zero, InitialVelocityMin = 3.5f, InitialVelocityMax = 5.5f,
            ScaleAmountMin = 0.6f, ScaleAmountMax = 1.2f, ColorRamp = fade, LocalCoords = true,
        });
        return root;
    }
}
