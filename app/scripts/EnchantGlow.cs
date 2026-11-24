using System;
using System.Linq;
using Godot;

/// <summary>
/// The glow of an enchanted armor set: a clear, shimmering outline around the body of the character, by the set's
/// lowest enchant: +4 green, +6 red, +8 purple, +10 gold. Drawn as a material overlay (the mesh pushed out along its
/// normals, back faces only, additive) on the skinned meshes of the model; a bright band runs up the body.
/// </summary>
public static class EnchantGlow
{
    private const string Code = @"
shader_type spatial;
render_mode unshaded, cull_front, depth_draw_never, blend_add, shadows_disabled;
uniform vec4 color : source_color = vec4(1.0);
uniform float width = 0.04;
uniform float shimmer = 0.5;
varying float height;
void vertex() {
    height = VERTEX.y;
    VERTEX += NORMAL * width;
}
void fragment() {
    // a pulse of the whole outline and a bright band running up the body: the shimmer
    float pulse = 0.75 + 0.25 * sin(TIME * 3.0);
    float band = smoothstep(0.85, 1.0, sin(TIME * 2.2 - height * 2.5));
    float s = mix(1.0, pulse, shimmer) + band * shimmer * 1.2;
    ALBEDO = color.rgb * s * 1.6;
    ALPHA = clamp(color.a * s, 0.0, 1.0);
}";
    private static Shader? _shader;
    private static readonly ShaderMaterial?[] Materials = new ShaderMaterial?[4];

    /// <summary>The glow stage of a set enchant: 0 none, 1 (+4), 2 (+6), 3 (+8), 4 (+10).</summary>
    public static int Stage(int enchant) => enchant >= 10 ? 4 : enchant >= 8 ? 3 : enchant >= 6 ? 2 : enchant >= 4 ? 1 : 0;

    /// <summary>The enchant of a worn set when all its parts (chest, legs unless full armor, gloves, boots; helmet
    /// when worn; not the shield) carry the same one; 0 when they differ or one is missing. `parts`: body part mask and enchant of each worn item.</summary>
    public static int SetEnchant((long BodyPart, int Enchant)[] parts)
    {
        int? Of(long mask) => parts.Where(p => (p.BodyPart & mask) != 0).Select(p => (int?)p.Enchant).FirstOrDefault();
        var chest = Of(0x400 | 0x8000);
        bool full = parts.Any(p => (p.BodyPart & 0x8000) != 0);
        var legs = full ? chest : Of(0x800);
        var gloves = Of(0x200);
        var boots = Of(0x1000);
        if (chest is null || legs is null || gloves is null || boots is null) return 0;
        // the set glows only when ALL its worn parts carry the same enchant (the shield does not count)
        int e = chest.Value;
        if (legs.Value != e || gloves.Value != e || boots.Value != e) return 0;
        if (Of(0x40) is { } helmet && helmet != e) return 0;
        return e;
    }

    private static ShaderMaterial? Material(int stage)
    {
        if (stage <= 0) return null;
        stage = Math.Min(stage, 4);
        if (Materials[stage - 1] is { } m) return m;
        _shader ??= new Shader { Code = Code };
        m = new ShaderMaterial { Shader = _shader };
        var (color, width, shimmer) = stage switch
        {
            // a thin shimmering film over the armor (half the first width; more see-through)
            1 => (new Color(0.25f, 1f, 0.35f, 0.6f), 0.009f, 0.55f),     // +4 green
            2 => (new Color(1f, 0.18f, 0.12f, 0.65f), 0.010f, 0.65f),    // +6 red
            3 => (new Color(0.72f, 0.3f, 1f, 0.7f), 0.011f, 0.75f),      // +8 purple
            _ => (new Color(1f, 0.8f, 0.25f, 0.75f), 0.012f, 0.85f),     // +10 gold
        };
        m.SetShaderParameter("color", color);
        m.SetShaderParameter("width", width);
        m.SetShaderParameter("shimmer", shimmer);
        return Materials[stage - 1] = m;
    }

    /// <summary>Armor parts that glow: upper, lower, gloves, boots, helmet (not the face, hair, body or weapon).</summary>
    private static bool IsArmor(MeshInstance3D mi) =>
        mi.HasMeta("part") && mi.GetMeta("part").AsString() is "u" or "l" or "g" or "b" or "hat";

    /// <summary>Puts (or takes off) the glow on the armor parts of `model`; remembered on the model for parts that
    /// are attached later.</summary>
    public static void Apply(Node? model, int stage)
    {
        if (model is null || !GodotObject.IsInstanceValid(model)) return;
        model.SetMeta("glow", stage);
        var m = Material(stage);
        // only the armor parts: the weapon's enchant glow lives in the weapon's own overlay
        foreach (var mi in NpcModels.FindAll<MeshInstance3D>(model))
            if (IsArmor(mi)) mi.MaterialOverlay = m;
    }

    /// <summary>A part was attached to a model: give it the model's glow if it is armor.</summary>
    public static void OnPartAttached(MeshInstance3D mi)
    {
        if (!IsArmor(mi)) return;
        for (Node? n = mi.GetParent(); n is not null; n = n.GetParent())
            if (n.HasMeta("glow")) { mi.MaterialOverlay = Material(n.GetMeta("glow").AsInt32()); return; }
    }
}
