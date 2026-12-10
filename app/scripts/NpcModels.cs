using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Godot;

/// <summary>NPC models converted from the HF client (assets/npc/*.glb, index.tsv: npc id -> file), loaded on demand.</summary>
public static class NpcModels
{
    private static Dictionary<int, float>? _scales;

    /// <summary>The NPC class's DrawScale from the client (assets/npc/scale.tsv, tools/dat/export_npcscale.py), 1 if none.</summary>
    public static float DrawScale(int npcId)
    {
        if (_scales is null)
        {
            _scales = new();
            string path = Assets.PathOf("npc/scale.tsv");
            if (System.IO.File.Exists(path))
                foreach (var line in System.IO.File.ReadLines(path))
                {
                    var p = line.Split('\t');
                    if (p.Length >= 2 && int.TryParse(p[0], out int id) && float.TryParse(p[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sc)) _scales[id] = sc;
                }
        }
        return _scales.TryGetValue(npcId, out float v) ? v : 1f;
    }

    private static Dictionary<int, string>? _index;
    private static readonly Dictionary<string, PackedScene?> Scenes = new();
    private static readonly Dictionary<string, List<Action<PackedScene?>>> Waiting = new();
    /// <summary>After a teleport: the models of the creatures of the old place go (loaded again when they are seen).</summary>
    public static void Purge() => Scenes.Clear();

    private static Dictionary<int, string> Index
    {
        get
        {
            if (_index is not null) return _index;
            _index = new Dictionary<int, string>();
            string path = Assets.PathOf("npc/index.tsv");
            if (File.Exists(path))
            {
                foreach (var line in File.ReadLines(path))
                {
                    var parts = line.Split('\t');
                    if (parts.Length == 2 && int.TryParse(parts[0], out int id)) _index[id] = parts[1];
                }
            }
            return _index;
        }
    }

    public static bool Has(int npcId) => Index.ContainsKey(npcId);

    /// <summary>Calls `done` on the main thread with the model scene (null when there is none or it failed).</summary>
    public static void Get(int npcId, Action<PackedScene?> done)
    {
        if (!Index.TryGetValue(npcId, out var file)) { done(null); return; }
        GetFile("npc/" + file, done);
    }

    private static readonly HashSet<int> MysticClasses = new() { 10, 11, 12, 13, 14, 15, 16, 17, 94, 95, 96, 97, 98, 49, 50, 51, 52, 115, 116 };

    /// <summary>Player model file by race (0 human, 1 elf, 2 dark elf, 3 orc, 4 dwarf, 5 kamael), sex and class.</summary>
    public static string PcFile(int race, int sex, int classId)
    {
        bool mystic = MysticClasses.Contains(classId);
        string body = race switch
        {
            1 => "Elf", 2 => "DarkElf", 3 => mystic ? "Shaman" : "Orc", 4 => "Dwarf", 5 => "Kamael",
            _ => mystic ? "Magic" : "Fighter",
        };
        return $"pc/{(sex == 1 ? "F" : "M")}{body}.glb";
    }

    public static void GetFile(string file, Action<PackedScene?> done)
    {
        if (Scenes.TryGetValue(file, out var scene)) { done(scene); return; }
        if (Waiting.TryGetValue(file, out var list)) { list.Add(done); return; }
        Waiting[file] = new List<Action<PackedScene?>> { done };
        string path = Assets.PathOf(file);
        LoadQueue.Enqueue(() =>
        {
            // Parsing the file is safe off the main thread; building and packing the scene is not (crashes).
            (GltfDocument, GltfState)? parsed = null;
            try { parsed = Parse(path); }
            catch (Exception e) { GD.PrintErr($"model {file}: {e.Message}"); }
            Callable.From(() =>
            {
                PackedScene? packed = null;
                try { if (parsed is { } p) packed = Build(p.Item1, p.Item2); }
                catch (Exception e) { GD.PrintErr($"model {file}: {e.Message}"); }
                Scenes[file] = packed;
                if (Waiting.Remove(file, out var callbacks)) foreach (var cb in callbacks) cb(packed);
            }).CallDeferred();
        });
    }

    private static (GltfDocument, GltfState)? Parse(string path)
    {
        var doc = new GltfDocument();
        var state = new GltfState();
        return doc.AppendFromFile(path, state) == Error.Ok ? (doc, state) : null;
    }

    private static PackedScene? Build(GltfDocument doc, GltfState state)
    {
        var root = doc.GenerateScene(state);
        if (root is null) return null;
        foreach (var player in FindAll<AnimationPlayer>(root))
        {
            foreach (var name in player.GetAnimationList())
            {
                string lower = name.ToLowerInvariant();
                // states loop; actions (attacks, skills, casts, social, death, sit down, stand up) play once
                if (lower.StartsWith("wait") || lower.StartsWith("run") || lower.StartsWith("walk") || lower.StartsWith("atkwait")
                    || lower.StartsWith("deathwait") || lower.StartsWith("sitwait") || lower.StartsWith("dash") || lower.StartsWith("spwait")
                    || lower.StartsWith("swim"))
                    player.GetAnimation(name).LoopMode = Animation.LoopModeEnum.Linear;
            }
        }
        SetOwner(root, root);
        var packed = new PackedScene();
        packed.Pack(root);
        root.Free();
        return packed;
    }

    private static void SetOwner(Node node, Node owner)
    {
        foreach (var child in node.GetChildren())
        {
            child.Owner = owner;
            SetOwner(child, owner);
        }
    }

    public static IEnumerable<T> FindAll<T>(Node node) where T : Node
    {
        if (node is T t) yield return t;
        foreach (var child in node.GetChildren())
            foreach (var found in FindAll<T>(child)) yield return found;
    }
}

/// <summary>Plays the animation that matches a creature's state on a model instance.</summary>
public sealed class ModelAnimator
{
    private readonly AnimationPlayer? _player;
    private readonly Dictionary<string, string> _names = new();
    private string _current = "";
    /// <summary>Weapon stance of player animations (Wait_1HS_MFighter...): 1HS, 2HS, Bow, Dual, Pole, Hand.</summary>
    public string Stance { get; private set; } = "Hand";

    public void SetStance(string stance)
    {
        if (stance == Stance) return;
        Stance = stance;
        _current = "";   // play the animation of the new stance
    }

    public ModelAnimator(Node model)
    {
        foreach (var p in NpcModels.FindAll<AnimationPlayer>(model)) { _player = p; break; }
        if (_player is null) return;
        foreach (var name in _player.GetAnimationList())
        {
            string key = name.ToLowerInvariant();
            if (!_names.ContainsKey(key)) _names[key] = name;
        }
    }

    private double _oneShotUntil;

    /// <summary>Plays an action animation once (attack, skill, social) over the state animation; `seconds` is how
    /// long it lasts at least (skill hit time).</summary>
    public void PlayOnce(string prefix, double seconds = 0)
    {
        _queue.Clear();
        // a player's skill swing: the special attack of the weapon in the hand; with none for this weapon (Find would take the
        // first weapon's clip, e.g. the 4 s bow draw, which a 1 s skill cuts off and leaves frozen mid-pose) the plain swing is played
        // the client's skill animation is a letter (Skillgrp ani_char: S Power Strike, V Sting...): the letter's number in the
        // alphabet is the special attack's number (V = 22: SpAtk22_<weapon>); a weapon without that clip swings plainly
        if (prefix.StartsWith("spatk@"))
        {
            string ani = prefix[6..];
            prefix = "spatk01";
            char letter = ani.Length >= 1 ? char.ToUpperInvariant(ani[0]) : '\0';
            if (letter is >= 'A' and <= 'Z')
            {
                int n = letter - 'A' + 1;
                foreach (var c in new[] { $"spatk{n:00}", $"spatk{n:000}" })
                    if (HasStanceClip(c)) { prefix = c; break; }
            }
        }
        if (prefix == "spatk01" && !_names.ContainsKey(prefix) && !HasStanceClip(prefix)) prefix = "atk01";
        Step(prefix, seconds, false);
    }

    /// <summary>A magic cast as the client plays it: the cast animation looping for the cast time, then the release
    /// (MagicShot / MagicThrow / MagicNoTarget).</summary>
    public void PlayCast(string loop, double seconds, string release)
    {
        _queue.Clear();
        if (!Step(loop, seconds, true)) { Step(release, 0, false); return; }
        _queue.Enqueue(release);
    }

    private readonly Queue<string> _queue = new();
    private bool _looping;
    private string _loopName = "";

    private bool Step(string prefix, double seconds, bool loop)
    {
        if (_player is null) return false;
        string? name = Find(prefix);
        if (name is null) return false;
        var anim = _player.GetAnimation(name);
        double length = anim?.Length ?? 1;
        float speed = !loop && seconds > 0.05 && length > 0 ? (float)Math.Clamp(length / seconds, 0.4, 3.0) : 1f;
        // the same one-shot again (the next hit of a series): Play would only continue it, so start it over
        bool again = !loop && _player.IsPlaying() && _player.CurrentAnimation == name;
        _player.Play(name, again ? 0 : 0.1, speed);
        if (again) _player.Seek(0, true);
        _current = prefix;
        _looping = loop;
        _loopName = name;
        _oneShotUntil = Time.GetTicksMsec() / 1000.0 + (seconds > 0.05 ? seconds : length);
        return true;
    }

    public bool Walking;

    public void Update(bool moving, bool dead, bool fighting, bool sitting = false)
    {
        if (_player is null) return;
        // Leaving sit/death (hide-off CharInfo fix, revive, stand-up): drop a stuck one-shot so walk/wait can resume.
        bool posed = _current is "death" or "deathwait" or "sit" or "sitwait";
        if (posed && !dead && !(sitting && !moving))
        {
            _oneShotUntil = 0;
            _queue.Clear();
            _looping = false;
            _current = "";
        }
        if (dead || moving) _queue.Clear();
        if (Time.GetTicksMsec() / 1000.0 < _oneShotUntil && !dead && !moving)
        {
            if (_looping && !_player.IsPlaying()) _player.Play(_loopName, 0.05);   // the cast loops until the hit time
            return;   // let the action finish
        }
        _looping = false;
        while (_queue.Count > 0 && !dead && !moving)
            if (Step(_queue.Dequeue(), 0, false)) return;
        string want;
        if (dead) want = _current == "death" && !_player.IsPlaying() || _current == "deathwait" ? "deathwait" : "death";
        // Moving wins over sit: a bad Standing byte used to keep sitwait while the pawn slid.
        else if (sitting && !moving) want = _current == "sit" && !_player.IsPlaying() || _current == "sitwait" ? "sitwait" : "sit";
        else want = moving ? (Walking ? "walk" : "run") : fighting ? "atkwait" : "wait";
        string? name = Find(want) ?? (want == "atkwait" ? Find("wait") : null) ?? (want == "run" ? Find("walk") : null)
            ?? (want == "deathwait" ? Find("death") : null) ?? (want == "sitwait" ? Find("sit") : null);
        if (want == _current)
        {
            // Inventory doll / idle clips that are not flagged loop: restart when they stop.
            if (!_player.IsPlaying() && name is not null && want is "wait" or "atkwait" or "sitwait" or "deathwait")
                _player.Play(name, 0.05);
            return;
        }
        if (name is null)
        {
            _current = want;
            return;
        }
        _current = want;
        _player.Play(name, 0.15);
    }

    private bool HasStanceClip(string prefix)
    {
        string head = prefix + "_" + Stance.ToLowerInvariant() + "_";
        foreach (var key in _names.Keys) if (key.StartsWith(head)) return true;
        return false;
    }

    private string? Find(string prefix)
    {
        if (_names.TryGetValue(prefix, out var exact)) return exact;
        string? any = null;
        foreach (var (key, name) in _names)
        {
            if (!key.StartsWith(prefix)) continue;
            // Players: animations per weapon type (Wait_Hand_MFighter, Wait_1HS_...): the current stance, else unarmed.
            if (key.StartsWith(prefix + "_" + Stance.ToLowerInvariant() + "_")) return name;
            if (key.StartsWith(prefix + "_hand")) any = name;
            if (key.Length > prefix.Length && char.IsLetter(key[prefix.Length])) continue;  // "wait" must not match "waitshield"
            if (key.Length > prefix.Length + 2 && key.Substring(prefix.Length, 3) == "_a_") continue;   // CastShort_A_: the variant
            any ??= name;
        }
        // the stance match wins over the first fallback found
        foreach (var (key, name) in _names)
        {
            if (key.StartsWith(prefix + "_" + Stance.ToLowerInvariant() + "_")) return name;
        }
        return any;
    }
}

/// <summary>Models of items on the ground (assets/drops/index.tsv: item id -> glb under drops/, or pc/weapons/...).</summary>
public static class DropModels
{
    private static Dictionary<int, string>? _index;

    public static string? File(int itemId)
    {
        if (_index is null)
        {
            _index = new();
            string path = Assets.PathOf("drops/index.tsv");
            if (System.IO.File.Exists(path))
                foreach (var line in System.IO.File.ReadLines(path))
                {
                    var p = line.Split('\t');
                    if (p.Length >= 2 && int.TryParse(p[0], out int id)) _index[id] = p[1].StartsWith("pc/") ? p[1] : "drops/" + p[1];
                }
        }
        return _index.TryGetValue(itemId, out var f) ? f : null;
    }
}
