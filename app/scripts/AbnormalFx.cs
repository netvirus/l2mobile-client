using System.Collections.Generic;
using Godot;

/// <summary>
/// Visual states of a creature as the client shows them (effect classes named in Engine.dll, LineageEffect.u):
/// the Abnormal bitmask (AbnormalVisualEffect), the Special bitmask, the team circle and the cursed weapon aura.
/// Each effect loops while its state lasts. Effects drawn on the head (head planes, head textures) sit over the head,
/// the others around the body.
/// </summary>
public static class AbnormalFx
{
    // Abnormal (CharInfo / NpcInfo / UserInfo "Abnormal"): bit -> effect; order of the client's AbnormalVisualEffect
    private static readonly (long Bit, string Effect)[] Abnormal =
    {
        (0x00000001, "z_bleed"),                   // bleeding (a red cloud with swelling bubbles; the client's a_u001_a is a faint purple wisp)
        (0x00000002, "a_u000_a"),                   // poison
        (0x00000004, "a_u012_abno_burn"),           // burning
        (0x00000008, "a_u009_abno_ice"),            // water / ice damage
        (0x00000010, "a_u010_abno_wind"),           // wind
        (0x00000020, "a_u008_a"),                   // earth
        (0x00000040, "a_u002_a"),                   // stun
        (0x00000080, "a_u004_a"),                   // sleep
        (0x00000100, "a_u005_a"),                   // silence
        (0x00000200, "a_u006_a"),                   // root
        (0x00000400, "a_u013_abno_paralysis"),      // paralysis
        (0x00000800, "a_u014_abno_stone"),          // petrification
        (0x00001000, "a_u011_dot_mp"),              // mana burn
        (0x00004000, "a_u007_a"),                   // fire area
        (0x00020000, "a_u018_abno_hold_s"),         // floating root
        (0x00040000, "a_u018_abno_hold"),           // dance root
        (0x00080000, "a_u002_a"),                   // ghost stun
        (0x00200000, "a_u014_abno_stone"),          // seizure
        (0x00400000, "a_u014_abno_stone"),
        (0x00800000, "m_u020_long_ta"),             // magic square
        (0x01000000, "a_u032_ave_freezing"),        // freezing
        (0x08000000, "mo_ultimate_defence_ca"),     // ultimate defence
        (0x10000000, "e_u847_abno_herb"),           // vitality up
        (0x20000000, "a_u019_abno_target"),         // real target
        (0x40000000, "a_u021_abno_death"),          // death mark
        (0x80000000, "a_u020_abno_horror"),         // fear
    };

    // Special ("Special effect")
    private static readonly (long Bit, string Effect)[] Special =
    {
        (0x0001, "m_u202_abno_invincibility"),      // invincible
        (0x0002, "a_u017_abno_spdn"),               // air stun
        (0x0004, "a_u017_abno_spdn"),               // air root
        (0x0100, "a_u023_ave_stigma"),              // stigma of Shilen
        (0x0400, "a_u032_ave_freezing"),            // freezing
    };

    /// <summary>Effects of the states under `host` (height: the creature's height); null when none is shown.</summary>
    public static Node3D? Build(Node3D host, float height, long abnormal, long special, int team, int cursedWeapon, int cursedLevel)
    {
        var root = new Node3D { Name = "abnormal" };
        host.AddChild(root);
        var shown = new HashSet<string>();
        void Add(string effect)
        {
            if (!shown.Add(effect) || !FxPlayer.Has(effect)) return;
            FxPlayer.Spawn(effect, root, 1f, 0, loop: true, center: Place(effect, height));
        }
        foreach (var (bit, effect) in Abnormal) if ((abnormal & bit) != 0) Add(effect);
        foreach (var (bit, effect) in Special) if ((special & bit) != 0) Add(effect);
        // team circles of events and duels: blue 1, red 2 (e_u520 identifiers)
        if (team == 1) Add("e_u520_identifier_b");
        else if (team == 2) Add("e_u520_identifier_r");
        // cursed weapons: Zariche (8190) and Akamanah (8689) glow by stage
        if (cursedLevel > 0)
        {
            string stage = cursedLevel <= 3 ? "a" : cursedLevel <= 7 ? "b" : "c";
            if (cursedWeapon == 8689) { Add("e_u540_aka_" + stage); Add("e_u540_manaf_" + stage); }
            else Add("it_zariche_sword_" + stage);
        }
        if (root.GetChildCount() == 0)
        {
            root.QueueFree();
            return null;
        }
        return root;
    }

    // where the client shows a state: signs over the head, rings under the feet, the rest around the body
    private static readonly HashSet<string> Head = new()
    {
        "a_u002_a", "a_u004_a", "a_u005_a", "a_u019_abno_target", "a_u021_abno_death", "a_u020_abno_horror",
    };
    private static readonly HashSet<string> Feet = new()
    {
        "a_u006_a", "a_u013_abno_paralysis", "a_u014_abno_stone", "a_u012_abno_burn", "a_u018_abno_hold",
        "a_u018_abno_hold_s", "e_u520_identifier_b", "e_u520_identifier_r", "a_u017_abno_spdn",
    };

    private static float Place(string effect, float height) =>
        Head.Contains(effect) ? height + 0.2f : Feet.Contains(effect) ? 0.05f : height * 0.5f;
}
