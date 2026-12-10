using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Godot;

/// <summary>
/// Sounds and music of the HF client (tools/dat/export_audio.py: assets/sound/&lt;package&gt;/&lt;name&gt;.ogg,
/// assets/music/*.ogg and the tables in assets/sound). Buses: Music, Sfx, Voice (NPC voices), Tutorial, under Master;
/// their volumes and the mute come from GameSettings. A sound is named as the client names it: "Package.Name"
/// (groups dropped), or a bare name looked up in every package.
/// </summary>
public partial class Audio : Node
{
    public static Audio? Instance { get; private set; }
    public const string Music = "Music", Sfx = "Sfx", Voice = "Voice", Tutorial = "Tutorial";

    private readonly Dictionary<string, AudioStream?> _streams = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string>? _byName;
    private readonly List<AudioStreamPlayer> _players2d = new();
    private AudioStreamPlayer _music = null!, _musicOld = null!;
    private Node3D? _world;

    public override void _Ready()
    {
        Instance = this;
        foreach (var bus in new[] { Music, Sfx, Voice, Tutorial })
            if (AudioServer.GetBusIndex(bus) < 0)
            {
                AudioServer.AddBus();
                int i = AudioServer.BusCount - 1;
                AudioServer.SetBusName(i, bus);
                AudioServer.SetBusSend(i, "Master");
            }
        _music = new AudioStreamPlayer { Bus = Music };
        _musicOld = new AudioStreamPlayer { Bus = Music };
        AddChild(_music);
        AddChild(_musicOld);
        _music.Finished += NextTrack;
        ApplySettings();
    }

    /// <summary>Volumes of the settings (0..1) and the general mute.</summary>
    public static void ApplySettings()
    {
        void Set(string bus, float v)
        {
            int i = AudioServer.GetBusIndex(bus);
            if (i < 0) return;
            AudioServer.SetBusVolumeDb(i, Mathf.LinearToDb(Math.Max(0.0001f, v)));
            AudioServer.SetBusMute(i, v <= 0.001f);
        }
        Set(Music, GameSettings.VolMusic);
        Set(Sfx, GameSettings.VolSfx);
        Set(Voice, GameSettings.VolVoice);
        Set(Tutorial, GameSettings.VolTutorial);
        AudioServer.SetBusMute(0, GameSettings.Mute);
    }

    // ------------------------------------------------------------------ streams
    /// <summary>The stream of a client sound name ("ItemSound.quest_accept", "skillsound4.fatal_strike_cast",
    /// "tutorial_voice_001a"); null when it was not converted.</summary>
    public AudioStream? Stream(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (_streams.TryGetValue(name, out var s)) return s;
        string? path = null;
        var parts = name.Split('.');
        if (parts.Length >= 2)
        {
            string p = Assets.PathOf($"sound/{parts[0].ToLowerInvariant()}/{parts[^1].ToLowerInvariant()}.ogg");
            if (File.Exists(p)) path = p;
        }
        if (path is null)
        {
            Index();
            // voices exist per language (tutorial_voice_001a-ru / -e): the chosen one first
            string lang = GameSettings.Language != "ru" ? "-e" : "-ru";
            if (!_byName!.TryGetValue(parts[^1] + lang, out path) && !_byName.TryGetValue(parts[^1], out path))
                _byName.TryGetValue(parts[^1] + (lang == "-e" ? "-ru" : "-e"), out path);
        }
        s = path is null ? null : AudioStreamOggVorbis.LoadFromFile(path);
        _streams[name] = s;
        return s;
    }

    private void Index()
    {
        if (_byName is not null) return;
        _byName = new(StringComparer.OrdinalIgnoreCase);
        string root = Assets.PathOf("sound");
        if (!Directory.Exists(root)) return;
        foreach (var dir in Directory.GetDirectories(root))
            foreach (var f in Directory.GetFiles(dir, "*.ogg"))
                _byName.TryAdd(Path.GetFileNameWithoutExtension(f), f);
    }

    // ------------------------------------------------------------------ playing
    /// <summary>A sound without a place (interface, my own voice, quest jingles).</summary>
    public void Play(string name, string bus = Sfx, float volumeDb = 0)
    {
        var stream = Stream(name);
        if (stream is null) return;
        var p = _players2d.FirstOrDefault(x => !x.Playing && x.Bus == bus);
        if (p is null)
        {
            if (_players2d.Count >= 24) return;
            p = new AudioStreamPlayer { Bus = bus };
            AddChild(p);
            _players2d.Add(p);
        }
        p.Stream = stream;
        p.VolumeDb = volumeDb;
        p.Play();
    }

    /// <summary>A sound at a place of the world (Godot position) or following a node.</summary>
    public void PlayAt(string name, Vector3 at, Node3D? follow = null, string bus = Sfx, float unitSize = 12)
    {
        var stream = Stream(name);
        if (stream is null || _world is null || !IsInstanceValid(_world)) return;
        var p = new AudioStreamPlayer3D { Stream = stream, Bus = bus, UnitSize = unitSize, MaxDistance = 120 };
        if (follow is not null && IsInstanceValid(follow)) follow.AddChild(p);
        else
        {
            _world.AddChild(p);
            p.GlobalPosition = at;
        }
        p.Finished += p.QueueFree;
        p.Play();
    }

    /// <summary>One of the names, at random (the client varies hit and swing sounds).</summary>
    public static string Pick(IReadOnlyList<string> names) => names.Count == 0 ? "" : names[(int)(GD.Randi() % (uint)names.Count)];

    // ------------------------------------------------------------------ music
    private List<string> _tracks = new();
    private int _track;
    private string _area = "";

    /// <summary>Plays the client's music of a music id (musicinfo: the area's tracks one after another).</summary>
    public void PlayMusic(int id)
    {
        string key = id.ToString(CultureInfo.InvariantCulture);
        if (key == _area) return;
        _area = key;
        _tracks = MusicInfo().GetValueOrDefault(id) ?? new List<string>();
        _track = 0;
        StartTrack();
    }

    public void StopMusic()
    {
        _area = "";
        _tracks.Clear();
        Fade(_music, null);
    }

    private void StartTrack()
    {
        if (_tracks.Count == 0) { Fade(_music, null); return; }
        string path = Assets.PathOf($"music/{_tracks[_track % _tracks.Count]}.ogg");
        var stream = File.Exists(path) ? AudioStreamOggVorbis.LoadFromFile(path) : null;
        Fade(_music, stream);
    }

    private void NextTrack()
    {
        if (_tracks.Count == 0) return;
        _track = (_track + 1) % _tracks.Count;
        StartTrack();
    }

    /// <summary>The old track fades out on the second player while the new one fades in.</summary>
    private void Fade(AudioStreamPlayer player, AudioStream? next)
    {
        (_musicOld.Stream, _musicOld.VolumeDb) = (player.Stream, player.VolumeDb);
        if (player.Playing)
        {
            _musicOld.Play(player.GetPlaybackPosition());
            var t = CreateTween();
            t.TweenProperty(_musicOld, "volume_db", -40f, 1.5);
            t.TweenCallback(Callable.From(_musicOld.Stop));
        }
        player.Stop();
        player.Stream = next;
        if (next is null) return;
        player.VolumeDb = -30;
        player.Play();
        CreateTween().TweenProperty(player, "volume_db", 0f, 1.5);
    }

    private static Dictionary<int, List<string>>? _musicInfo;

    private static Dictionary<int, List<string>> MusicInfo()
    {
        if (_musicInfo is not null) return _musicInfo;
        _musicInfo = new();
        string path = Assets.PathOf("sound/musicinfo.tsv");
        if (File.Exists(path))
            foreach (var line in File.ReadLines(path))
            {
                var p = line.Split('\t');
                if (p.Length >= 2 && int.TryParse(p[0], out int id)) _musicInfo[id] = p[1].Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
            }
        return _musicInfo;
    }

    private static List<(int Id, double X0, double Y0, double Z0, double X1, double Y1, double Z1)>? _areas;

    /// <summary>The music area at an L2 point: the smallest MusicVolume box of the client's maps containing it.</summary>
    public static int MusicAreaAt(double x, double y, double z)
    {
        if (_areas is null)
        {
            _areas = new();
            string path = Assets.PathOf("sound/musicareas.tsv");
            if (File.Exists(path))
                foreach (var line in File.ReadLines(path))
                {
                    var p = line.Split('\t');
                    if (p.Length < 7 || !int.TryParse(p[0], out int id)) continue;
                    double D(int i) => double.Parse(p[i], CultureInfo.InvariantCulture);
                    _areas.Add((id, D(1), D(2), D(3), D(4), D(5), D(6)));
                }
        }
        int best = 0;
        double bestVolume = double.MaxValue;
        foreach (var a in _areas)
        {
            if (x < a.X0 || x > a.X1 || y < a.Y0 || y > a.Y1 || z < a.Z0 - 300 || z > a.Z1 + 300) continue;
            double v = (a.X1 - a.X0) * (a.Y1 - a.Y0);
            if (v < bestVolume) { bestVolume = v; best = a.Id; }
        }
        return best;
    }

    // ------------------------------------------------------------------ world
    /// <summary>The 3D scene sounds are placed in (the game view), null outside the game.</summary>
    public void SetWorld(Node3D? world)
    {
        _world = world;
        foreach (var a in _ambient.Values) if (IsInstanceValid(a)) a.QueueFree();
        _ambient.Clear();
        _ambientMaps.Clear();
    }

    private readonly Dictionary<long, AudioStreamPlayer3D> _ambient = new();
    private readonly Dictionary<string, List<(double X, double Y, double Z, string Sound, float Radius, int Volume, int Type, int Random)>> _ambientMaps = new();

    /// <summary>The client's ambient sounds (AmbientSoundObject) around an L2 point: the nearest ones play.</summary>
    public void UpdateAmbient(double x, double y, double z, Func<double, double, double, Vector3> toGodot)
    {
        if (_world is null) return;
        int zx = (int)Math.Floor(x / 32768) + 20, zy = (int)Math.Floor(y / 32768) + 18;
        var near = new List<(long Key, (double X, double Y, double Z, string Sound, float Radius, int Volume, int Type, int Random) A, double D)>();
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            {
                var list = AmbientOf($"{zx + dx}_{zy + dy}");
                for (int i = 0; i < list.Count; i++)
                {
                    var a = list[i];
                    double d = Math.Sqrt((a.X - x) * (a.X - x) + (a.Y - y) * (a.Y - y));
                    double reach = Math.Max(400, a.Radius * 25);
                    if (d < reach) near.Add((((long)((zx + dx) * 100 + zy + dy) << 24) | (long)i, a, d));
                }
            }
        var keep = near.OrderBy(n => n.D).Take(12).ToList();
        var keys = keep.Select(k => k.Key).ToHashSet();
        foreach (var k in _ambient.Keys.Where(k => !keys.Contains(k)).ToList())
        {
            if (IsInstanceValid(_ambient[k])) _ambient[k].QueueFree();
            _ambient.Remove(k);
        }
        foreach (var (key, a, _) in keep)
        {
            if (_ambient.ContainsKey(key)) continue;
            var stream = Stream(a.Sound);
            if (stream is null) continue;
            if (stream is AudioStreamOggVorbis ogg) ogg.Loop = a.Random == 0;
            var p = new AudioStreamPlayer3D
            {
                Stream = stream, Bus = Sfx, UnitSize = Math.Max(4, a.Radius / 4), MaxDistance = Math.Max(30, a.Radius * 25 / 16f),
                VolumeDb = Mathf.LinearToDb(Math.Clamp(a.Volume / 255f, 0.05f, 1f)) - 4,
            };
            _world.AddChild(p);
            p.GlobalPosition = toGodot(a.X, a.Y, a.Z);
            if (a.Random > 0)
            {
                // random ambient sounds (birds, insects) come back after a while
                var timer = new Timer { WaitTime = 2 + GD.Randf() * Math.Max(4, a.Random / 4f), Autostart = true };
                timer.Timeout += () => { if (IsInstanceValid(p) && !p.Playing) p.Play(); timer.WaitTime = 2 + GD.Randf() * Math.Max(4, a.Random / 4f); };
                p.AddChild(timer);
            }
            else p.Play();
            _ambient[key] = p;
        }
    }

    private List<(double X, double Y, double Z, string Sound, float Radius, int Volume, int Type, int Random)> AmbientOf(string map)
    {
        if (_ambientMaps.TryGetValue(map, out var list)) return list;
        list = new();
        string path = Assets.PathOf($"sound/ambient/{map}.tsv");
        if (File.Exists(path))
            foreach (var line in File.ReadLines(path))
            {
                var p = line.Split('\t');
                if (p.Length < 8) continue;
                double D(int i) => double.Parse(p[i], CultureInfo.InvariantCulture);
                list.Add((D(0), D(1), D(2), p[3], (float)D(4), (int)D(5), (int)D(6), (int)D(7)));
            }
        _ambientMaps[map] = list;
        return list;
    }

    // ------------------------------------------------------------------ tables of the game
    private static Dictionary<int, (string[] Cast, string[] Shot, string[] Exp, string[] Bodies)>? _skills;
    private static Dictionary<int, (string[] Dmg, string[] Atk, string[] Def, string[] Death)>? _npcs;
    private static Dictionary<int, string[]>? _weapons;
    private static readonly Dictionary<int, string[]> _greetings = new();

    /// <summary>A greeting voice of the NPC (Npcgrp's Npcdialog sounds) in the chosen language, or null: the client
    /// says one when the NPC's dialog opens. Only some NPCs of HF have them.</summary>
    public static string? NpcGreeting(int npc)
    {
        NpcSounds(npc);
        if (!_greetings.TryGetValue(npc, out var g) || g.Length == 0) return null;
        string name = g[(int)(GD.Randi() % (uint)g.Length)];
        // "npcdialog2.human_f_normal_greeting_07" -> the package of the language (npcdialog2_ru; npcdialog1_e in English;
        // the sound index finds the name in any package when a language lacks it)
        int dot = name.IndexOf('.');
        string pkg = dot > 0 ? name[..dot] : "npcdialog";
        string lang = GameSettings.Language != "ru" && pkg == "npcdialog1" ? "e" : "ru";
        return $"{pkg}_{lang}.{name[(dot + 1)..]}";
    }

    private static string[] Split(string s) => s.Split(',', StringSplitOptions.RemoveEmptyEntries);

    public static (string[] Cast, string[] Shot, string[] Exp, string[] Bodies)? SkillSounds(int skill)
    {
        if (_skills is null)
        {
            _skills = new();
            string path = Assets.PathOf("sound/skills.tsv");
            if (File.Exists(path))
                foreach (var line in File.ReadLines(path))
                {
                    var p = line.Split('\t');
                    if (p.Length >= 4 && int.TryParse(p[0], out int id)) _skills[id] = (Split(p[1]), Split(p[2]), Split(p[3]), p.Skip(4).ToArray());
                }
        }
        return _skills.TryGetValue(skill, out var v) ? v : null;
    }

    public static (string[] Dmg, string[] Atk, string[] Def, string[] Death)? NpcSounds(int npc)
    {
        if (_npcs is null)
        {
            _npcs = new();
            string path = Assets.PathOf("sound/npc.tsv");
            if (File.Exists(path))
                foreach (var line in File.ReadLines(path))
                {
                    var p = line.Split('\t');
                    if (p.Length >= 5 && int.TryParse(p[0], out int id))
                    {
                        _npcs[id] = (Split(p[1]), Split(p[2]), Split(p[3]), Split(p[4]));
                        if (p.Length >= 6 && p[5].Length > 0) _greetings[id] = Split(p[5]);
                    }
                }
        }
        return _npcs.TryGetValue(npc, out var v) ? v : null;
    }

    public static string[] WeaponSounds(int item)
    {
        if (_weapons is null)
        {
            _weapons = new();
            string path = Assets.PathOf("sound/weapons.tsv");
            if (File.Exists(path))
                foreach (var line in File.ReadLines(path))
                {
                    var p = line.Split('\t');
                    if (p.Length >= 2 && int.TryParse(p[0], out int id)) _weapons[id] = Split(p[1]).Where(n => !n.Contains("itemequip")).ToArray();
                }
        }
        return _weapons.TryGetValue(item, out var v) ? v : Array.Empty<string>();
    }
}
