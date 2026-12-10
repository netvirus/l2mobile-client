using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;

/// <summary>
/// Armor and weapons on a player model (tables and models from tools/dat/build_equipment.py): armor parts replace the
/// default parts of the body (u upper, l lower, g gloves, b boots; "ad" pieces are added), weapons hang on the hand bones.
/// </summary>
public static class PlayerLook
{
    private static Dictionary<(int Item, string Body), List<(string Kind, string File)>>? _armor;
    private static Dictionary<int, (string File, string Hand, string Stance)>? _weapons;
    private static Dictionary<(string Body, string Kind, int Style, int Color), string>? _hair;
    private static Dictionary<(int Item, string Body), string>? _acc, _cloak;
    /// <summary>Armorgrp body part of a head accessory: 10 hats and circlets, 25 masks, 26 ears and hairpins.</summary>
    private static readonly Dictionary<int, int> AccPart = new();

    /// <summary>Back hair the client puts under a head accessory (chargrp accessory hair modes): 0 the own hair,
    /// 8 / 9 the race's smooth back hair m008 / m009 without the front part.</summary>
    public static int HairUnder(int bodyPart)
    {
        if (System.Environment.GetEnvironmentVariable("L2_HATHAIR") is { } v && int.TryParse(v, out int forced)) return forced;
        return bodyPart == 10 ? 9 : 0;
    }

    /// <summary>Hair style, hair colour and face of a character (CharInfo / UserInfo).</summary>
    public readonly record struct Appearance(int HairStyle, int HairColor, int Face);

    private static void Load()
    {
        if (_armor is not null) return;
        _armor = new();
        _weapons = new();
        string a = Assets.PathOf("pc/armor.tsv"), w = Assets.PathOf("pc/weapons.tsv");
        if (File.Exists(a))
            foreach (var line in File.ReadLines(a))
            {
                var p = line.Split('\t');
                if (p.Length < 4 || !int.TryParse(p[0], out int item)) continue;
                var key = (item, p[1]);
                if (!_armor.TryGetValue(key, out var list)) _armor[key] = list = new();
                list.Add((p[2], p[3]));
            }
        // weapons.tsv: the server's; weapons_extra.tsv: the weapons of the character creation previews (R-grade)
        foreach (var wp in new[] { w, Assets.PathOf("pc/weapons_extra.tsv") })
            if (File.Exists(wp))
                foreach (var line in File.ReadLines(wp))
                {
                    var p = line.Split('\t');
                    if (p.Length >= 4 && int.TryParse(p[0], out int item)) _weapons[item] = (p[1], p[2], p[3]);
                }
        _hair = new();
        string h = Assets.PathOf("pc/hair.tsv");
        if (File.Exists(h))
            foreach (var line in File.ReadLines(h))
            {
                var p = line.Split('\t');
                if (p.Length >= 5 && int.TryParse(p[2], out int st) && int.TryParse(p[3], out int co))
                {
                    string kind = p[1] == "face" ? "f" : p[1] == "hat" ? "hat" : p[4].EndsWith("_ah.glb") ? "ah" : "bh";
                    _hair[(p[0], kind, st, co)] = p[4];
                }
            }
        _acc = new();
        _cloak = new();
        foreach (var (file, map) in new[] { ("pc/acc.tsv", _acc), ("pc/cloak.tsv", _cloak) })
        {
            string path = Assets.PathOf(file);
            if (!File.Exists(path)) continue;
            foreach (var line in File.ReadLines(path))
            {
                var p = line.Split('\t');
                if (p.Length >= 3 && int.TryParse(p[0], out int item)) map[(item, p[1])] = p[2];
                if (map == _acc && p.Length >= 4 && int.TryParse(p[0], out int ai) && int.TryParse(p[3], out int bp)) AccPart[ai] = bp;
            }
        }
    }

    /// <summary>Loads the hair and face parts of a body in the background (the character creation switches between them).</summary>
    public static void Preload(string body)
    {
        Load();
        foreach (var (key, file) in _hair!)
            if (key.Body == body && key.Kind is "ah" or "bh" or "f") NpcModels.GetFile("pc/parts/" + file, _ => { });
    }

    /// <summary>How many hair styles (or hair colours) the models of a body have (the character creation offers these).</summary>
    public static int HairCount(string body, bool colors)
    {
        Load();
        return _hair!.Keys.Where(k => k.Body == body && k.Kind is "ah" or "bh").Select(k => colors ? k.Color : k.Style).Distinct().Count();
    }

    /// <summary>Animation stance of the weapon in the items (1HS, 2HS, Bow, BowGun, Dual, Pole, Hand); Hand without one.</summary>
    public static string Stance(IEnumerable<int> items)
    {
        Load();
        foreach (int item in items)
            if (_weapons!.TryGetValue(item, out var w) && w.Hand != "shield") return w.Stance;
        return "Hand";
    }

    /// <summary>Dresses a body model ("MFighter"...) in the given worn item ids. Calling it again re-dresses it.</summary>
    public static void Apply(Node3D model, string body, IReadOnlyCollection<int> items) => Apply(model, body, items, null, 0);

    public static void Apply(Node3D model, string body, IReadOnlyCollection<int> items, Appearance? look, int enchant)
    {
        Load();
        var skeleton = NpcModels.FindAll<Skeleton3D>(model).FirstOrDefault();
        if (skeleton is null) return;
        // undo the previous dressing
        foreach (var n in NpcModels.FindAll<Node>(model).Where(n => n.HasMeta("equipment")).ToList()) n.QueueFree();
        var defaults = NpcModels.FindAll<MeshInstance3D>(model).Where(m => !m.HasMeta("equipment")).ToList();
        foreach (var m in defaults) m.Visible = true;

        var hide = new HashSet<string>();
        bool hideHair = false;
        int hairUnder = 0;
        foreach (int item in items.Where(i => i > 0).Distinct())
        {
            if (_armor!.TryGetValue((item, body), out var parts))
            {
                foreach (var (kind, file) in parts)
                {
                    if (kind is "u" or "l" or "g" or "b") hide.Add(kind);
                    AttachPart(skeleton, file, kind, defaults);
                }
            }
            if (_weapons!.TryGetValue(item, out var weapon))
            {
                if (weapon.Hand == "shield") AttachWeapon(skeleton, weapon.File, "Shield_L_Bone", 0);
                else
                {
                    if (weapon.Hand.Contains('r')) AttachWeapon(skeleton, weapon.File, "Weapon_R_Bone", enchant);
                    if (weapon.Hand.Contains('l')) AttachWeapon(skeleton, weapon.File, "Weapon_L_Bone", enchant);
                }
            }
            if (_acc!.TryGetValue((item, body), out var acc))
            {
                AttachStatic(skeleton, "pc/acc/" + acc, HeadBone(skeleton), AccessoryTransform(body), AccessoryTransform(body, CircletDrop));
                // the client changes the hair under a hat or a circlet (body part 10) to the race's smooth back
                // hair; other hats without such hair cover it
                int under = HairUnder(AccPart.GetValueOrDefault(item));
                if (under > 0) hairUnder = under;
                else if (!System.Text.RegularExpressions.Regex.IsMatch(acc, @"_a_[0-9a-f]{6}\.glb$")) hideHair = true;
            }
            if (!GameSettings.HideCloaks && _cloak!.TryGetValue((item, body), out var cloak)) AttachPart(skeleton, cloak, "cloak", defaults);
        }
        if (hairUnder > 0)
        {
            int color = look?.HairColor ?? 0;
            if (_hair!.TryGetValue((body, "hat", hairUnder, color), out var under) || _hair.TryGetValue((body, "hat", hairUnder, 0), out under))
            {
                hideHair = true;
                AttachPart(skeleton, under, "hat", defaults);
            }
        }
        if (hideHair)
            foreach (var d in defaults)
                if (d.Name.ToString() is "ah" or "bh") d.Visible = false;
        if (look is { } l)
        {
            // hair style and colour, face: replace the default parts of the body when the variant exists
            foreach (var (kind, style, color) in new[] { ("ah", l.HairStyle, l.HairColor), ("bh", l.HairStyle, l.HairColor), ("f", l.Face, 0) })
            {
                if (hideHair && kind != "f") continue;
                if (!_hair!.TryGetValue((body, kind, style, color), out var file)) continue;
                AttachPart(skeleton, file, kind, defaults);
            }
        }
    }

    private static void AttachPart(Skeleton3D skeleton, string file, string kind, List<MeshInstance3D> defaults)
    {
        NpcModels.GetFile("pc/parts/" + file, scene =>
        {
            if (scene is null || !GodotObject.IsInstanceValid(skeleton)) return;
            var inst = scene.Instantiate<Node3D>();
            foreach (var mi in NpcModels.FindAll<MeshInstance3D>(inst).ToList())
            {
                mi.GetParent().RemoveChild(mi);
                mi.SetMeta("equipment", true);
                mi.SetMeta("part", kind);   // u upper, l lower, g gloves, b boots, hat, ah/bh hair, f face
                skeleton.AddChild(mi);
                mi.Skeleton = mi.GetPathTo(skeleton);   // same bones in the same order as the body
                EnchantGlow.OnPartAttached(mi);   // a set glow already on this character covers the new armor part
                // the body's own bind matrices: the part's points are in the body's bind pose, and its exported binds
                // of the head differ (faces and hair ride the head bone)
                var bodySkin = defaults.Select(d => d.Skin).FirstOrDefault(sk => sk is not null);
                if (bodySkin is not null && mi.Skin is not null && bodySkin.GetBindCount() == mi.Skin.GetBindCount()) mi.Skin = bodySkin;
            }
            inst.QueueFree();
            // the default part goes only when the armor part is there
            if (kind is "u" or "l" or "g" or "b" or "ah" or "bh" or "f")
                foreach (var d in defaults) if (d.Name.ToString().Equals(kind, StringComparison.OrdinalIgnoreCase)) d.Visible = false;
        });
    }

    private static string HeadBoneOnly(Skeleton3D skeleton)
    {
        for (int i = 0; i < skeleton.GetBoneCount(); i++)
            if (skeleton.GetBoneName(i).Replace(' ', '_').Equals("Bip01_head", StringComparison.OrdinalIgnoreCase)) return skeleton.GetBoneName(i);
        return "Bip01_head";
    }

    private static string HeadBone(Skeleton3D skeleton)
    {
        string want = System.Environment.GetEnvironmentVariable("L2_ACCBONE") ?? "Bip01_HeadNub";
        for (int i = 0; i < skeleton.GetBoneCount(); i++)
            if (skeleton.GetBoneName(i).Replace(' ', '_').Equals(want, StringComparison.OrdinalIgnoreCase)) return skeleton.GetBoneName(i);
        for (int i = 0; i < skeleton.GetBoneCount(); i++)
            if (skeleton.GetBoneName(i).Equals("Bip01_head", StringComparison.OrdinalIgnoreCase) || skeleton.GetBoneName(i).Equals("Bip01 Head", StringComparison.OrdinalIgnoreCase))
                return skeleton.GetBoneName(i);
        return "Bip01_head";
    }

    /// <summary>Placement of a head accessory on the head bone (Hairaccessorylocgrp default: offset (3, 0, 1.75),
    /// rotator (16384, 32768, 0)); L2_ACCXF=x,y,z,pitch,yaw,roll overrides it for checks.</summary>
    // per body corrections of the head accessory placement on Bip01_HeadNub (Unreal units, rotator)
    private static readonly Dictionary<string, string> AccFix = new()
    {
        ["MDwarf"] = "2,0,0,-16384,0,4000", ["FDwarf"] = "2,0,0,-16384,0,4000",
    };

    private static Transform3D AccessoryTransform(string body = "", double drop = 0)
    {
        var v = (System.Environment.GetEnvironmentVariable("L2_ACCXF") ?? AccFix.GetValueOrDefault(body, "0,0,0,-16384,0,0")).Split(',').Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        v[0] += drop;
        return StaticObjects.MakeTransform(v[0], -v[1], v[2], (int)v[3], -(int)v[4], (int)v[5], 1, 1, 1);
    }

    /// <summary>Head accessories follow the top of the head (Bip01_HeadNub) but stay upright with the body, so they sit the
    /// same on every race whatever its head bone's tilt. L2_ACCXF=dx,dy,dz,pitch,yaw,roll tunes it for checks.</summary>
    private static void AttachHat(Skeleton3D skeleton, string file)
    {
        int bone = skeleton.FindBone(HeadBone(skeleton));
        if (bone < 0) return;
        var follow = new HeadFollower { Skeleton = skeleton, Bone = bone };
        follow.SetMeta("equipment", true);
        skeleton.AddChild(follow);
        var v = (System.Environment.GetEnvironmentVariable("L2_ACCXF") ?? "0,0,0,0,0,0").Split(',').Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        NpcModels.GetFile(file, scene =>
        {
            if (scene is null || !GodotObject.IsInstanceValid(follow)) return;
            var node = scene.Instantiate<Node3D>();
            node.Position = new Vector3(v[0], v[1], v[2]) / 16f;
            node.RotationDegrees = new Vector3(v[3], v[4], v[5]);
            follow.AddChild(node);
        });
    }

    /// <summary>A circlet or diadem (a flat ring) sits around the forehead, lower than a hat on the top of the head.</summary>
    private const double CircletDrop = -2.8;

    private static void AttachStatic(Skeleton3D skeleton, string file, string bone, Transform3D? local = null, Transform3D? flat = null)
    {
        if (skeleton.FindBone(bone) < 0) return;
        var attach = new BoneAttachment3D { BoneName = bone };
        attach.SetMeta("equipment", true);
        skeleton.AddChild(attach);
        NpcModels.GetFile(file, scene =>
        {
            if (scene is null || !GodotObject.IsInstanceValid(attach)) return;
            var node = scene.Instantiate<Node3D>();
            if (local is { } t) node.Transform = t;
            if (flat is { } ft)
            {
                var box = new Aabb();
                bool first = true;
                foreach (var mi in NpcModels.FindAll<MeshInstance3D>(node))
                {
                    var b = mi.GetAabb();
                    box = first ? b : box.Merge(b);
                    first = false;
                }
                var sz = box.Size;
                float lo = Math.Min(sz.X, Math.Min(sz.Y, sz.Z)), hi = Math.Max(sz.X, Math.Max(sz.Y, sz.Z));
                if (!first && hi > 0 && lo / hi < 0.6f) node.Transform = ft;
            }
            attach.AddChild(node);
        });
    }

    private static Shader? _bladeShader;

    /// <summary>The glow of an enchanted weapon as in the client: the blade glows like heated metal and pulses,
    /// the hilt does not.</summary>
    private static Shader BladeShader => _bladeShader ??= new Shader
    {
        Code = @"
shader_type spatial;
render_mode unshaded, blend_add, cull_disabled, depth_draw_never;
uniform vec4 glow : source_color;
uniform float from_v;
uniform float to_v;
uniform int axis = 0;
uniform float strength = 1.0;
varying float along;
void vertex() {
    // Polearms are long on Y; swords often on X/Z — pick the mesh's long axis in C#.
    along = axis == 1 ? VERTEX.y : (axis == 2 ? VERTEX.z : VERTEX.x);
}
void fragment() {
    float blade = smoothstep(from_v, to_v, along);
    float pulse = 0.7 + 0.3 * sin(TIME * 3.2 + along * 0.5);
    float rim = pow(clamp(1.0 - abs(dot(NORMAL, VIEW)), 0.0, 1.0), 1.2);
    float light = blade * pulse * strength * (0.65 + rim);
    ALBEDO = glow.rgb * light;
    ALPHA = clamp(glow.a * blade * (0.7 + rim * 0.3), 0.0, 0.95);
}",
    };

    /// <summary>Soft additive shell around the whole weapon so high enchants read even when tip-axis mapping misses.</summary>
    private static Shader ShellShader => _shellShader ??= new Shader
    {
        Code = @"
shader_type spatial;
render_mode unshaded, blend_add, cull_front, depth_draw_never, shadows_disabled;
uniform vec4 glow : source_color;
uniform float width = 0.02;
uniform float strength = 1.0;
void vertex() { VERTEX += NORMAL * width; }
void fragment() {
    float pulse = 0.75 + 0.25 * sin(TIME * 2.8);
    ALBEDO = glow.rgb * pulse * strength;
    ALPHA = clamp(glow.a * pulse * 0.55, 0.0, 0.85);
}",
    };
    private static Shader? _shellShader;

    /// <summary>Weapon enchant tint by level (crystal hues). Alpha high enough to read in world and inventory doll.</summary>
    private static readonly Color[] EnchantColors =
    {
        new(0.15f, 0.35f, 1.00f),   // +1 blue
        new(0.20f, 0.50f, 1.00f),
        new(0.25f, 0.70f, 1.00f),
        new(0.25f, 0.90f, 1.00f),   // +4 cyan
        new(0.20f, 1.00f, 0.70f),
        new(0.30f, 1.00f, 0.30f),   // +6 green
        new(0.70f, 1.00f, 0.20f),
        new(1.00f, 0.95f, 0.20f),   // +8 yellow
        new(1.00f, 0.65f, 0.15f),
        new(1.00f, 0.25f, 0.15f),   // +10 red
        new(1.00f, 0.15f, 0.40f),
        new(1.00f, 0.20f, 0.85f),   // +12 magenta
        new(0.75f, 0.25f, 1.00f),
        new(0.50f, 0.20f, 1.00f),
        new(1.00f, 1.00f, 1.00f),   // +15 white
        new(1.00f, 0.85f, 0.35f),   // +16+ gold
    };

    public static Color? EnchantColor(int enchant)
    {
        if (enchant <= 0) return null;
        var c = EnchantColors[Math.Min(enchant, EnchantColors.Length) - 1];
        c.A = Math.Clamp(0.7f + enchant * 0.015f, 0.7f, 0.95f);
        return c;
    }

    private static void AttachWeapon(Skeleton3D skeleton, string file, string bone, int enchant)
    {
        if (skeleton.FindBone(bone) < 0) return;
        var attach = new BoneAttachment3D { BoneName = bone };
        attach.SetMeta("equipment", true);
        skeleton.AddChild(attach);
        NpcModels.GetFile("pc/weapons/" + file, scene =>
        {
            if (scene is null || !GodotObject.IsInstanceValid(attach)) return;
            var weapon = scene.Instantiate<Node3D>();
            attach.AddChild(weapon);
            if (EnchantColor(enchant) is { } c)
                ApplyWeaponEnchantGlow(weapon, c, enchant);
        });
    }

    private static void ApplyWeaponEnchantGlow(Node3D weapon, Color c, int enchant)
    {
        float strength = Math.Clamp(1.05f + enchant * 0.055f, 1.05f, 2.2f);
        // Soft point light so the tint reads even if mesh overlays fail on some imports.
        weapon.AddChild(new OmniLight3D
        {
            LightColor = new Color(c.R, c.G, c.B),
            LightEnergy = Math.Clamp(0.35f + enchant * 0.04f, 0.35f, 1.1f),
            OmniRange = Math.Clamp(0.9f + enchant * 0.03f, 0.9f, 1.6f),
            ShadowEnabled = false,
            Position = new Vector3(0, 0.4f, 0),
        });
        foreach (var mi in NpcModels.FindAll<MeshInstance3D>(weapon))
        {
            if (mi.Mesh is null) continue;
            var box = mi.GetAabb();
            int axis = 0;
            float size = box.Size.X, from = box.Position.X;
            if (box.Size.Y >= size) { axis = 1; size = box.Size.Y; from = box.Position.Y; }
            if (box.Size.Z > size) { axis = 2; size = box.Size.Z; from = box.Position.Z; }
            if (size >= 0.01f)
            {
                var tip = new ShaderMaterial { Shader = BladeShader };
                tip.SetShaderParameter("glow", c);
                tip.SetShaderParameter("axis", axis);
                tip.SetShaderParameter("from_v", from + size * 0.35f);
                tip.SetShaderParameter("to_v", from + size * 0.99f);
                tip.SetShaderParameter("strength", strength);
                mi.MaterialOverlay = tip;
            }
            // Front-face-culled shell: visible aura around the whole weapon (poles included).
            var shellMat = new ShaderMaterial { Shader = ShellShader };
            shellMat.SetShaderParameter("glow", c);
            shellMat.SetShaderParameter("width", Math.Clamp(0.012f + enchant * 0.0012f, 0.012f, 0.035f));
            shellMat.SetShaderParameter("strength", Math.Clamp(0.7f + enchant * 0.04f, 0.7f, 1.5f));
            mi.AddChild(new MeshInstance3D
            {
                Mesh = mi.Mesh,
                MaterialOverride = shellMat,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            });
        }
    }
}


/// <summary>Follows a bone's position, keeps the skeleton's own orientation (upright).</summary>
public partial class HeadFollower : Node3D
{
    public Skeleton3D Skeleton = null!;
    public int Bone;

    public override void _Process(double delta)
    {
        if (!IsInstanceValid(Skeleton)) return;
        Position = Skeleton.GetBoneGlobalPose(Bone).Origin;
        Basis = Basis.Identity;
    }
}
