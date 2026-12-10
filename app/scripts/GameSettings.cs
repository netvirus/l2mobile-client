using Godot;

/// <summary>Options of the settings window, kept in user://game.cfg.</summary>
public static class GameSettings
{
    private const string Path = "user://game.cfg";

    // Video
    public static int TerrainRange = OS.GetName() == "Android" ? 1 : 2;        // 0 close .. 3 very far
    public static int ObjectRange = 2;
    public static bool Shadows;
    public static bool DayNight = true, Weather = true;
    public static int FpsLimit = 1;            // 0 = 30, 1 = 60, 2 = uncapped
    public static int RenderScale = 2;         // 0 = 60 %, 1 = 75 %, 2 = 100 %
    // Quality profile: 0 low, 1 medium, 2 high. Picking one sets the options below and the ones above; each stays adjustable.
    public static int Quality = 2;
    /// <summary>How far other creatures are drawn: 0 close (25 m), 1 medium (50 m), 2 far (80 m), 3 without limit.</summary>
    public static int CreatureRange = 3;
    public static readonly float[] CreatureRadius = { 2500, 5000, 8000, 0 };
    /// <summary>Cloaks of players are not drawn (fewer meshes and textures); applies to models built from now on.</summary>
    public static bool HideCloaks;
    /// <summary>Effect detail: 0 low (a third of the particles), 1 medium (60 %), 2 full.</summary>
    public static int FxDetail = 2;
    public static float FxFactor => FxDetail switch { 0 => 0.34f, 1 => 0.6f, _ => 1f };

    /// <summary>Sets every quality option for a profile (the player may change any of them afterwards).</summary>
    public static void ApplyQuality(int quality)
    {
        Quality = quality;
        switch (quality)
        {
            case 0:   // low: a weak phone
                TerrainRange = 0; ObjectRange = 0; FpsLimit = 0; RenderScale = 0; Shadows = false; Weather = false;
                CreatureRange = 0; HideCloaks = true; FxDetail = 0;
                break;
            case 1:   // medium
                TerrainRange = 1; ObjectRange = 1; FpsLimit = 1; RenderScale = 1; Shadows = false; Weather = true;
                CreatureRange = 1; HideCloaks = false; FxDetail = 1;
                break;
            default:  // high: as before the profiles
                TerrainRange = OS.GetName() == "Android" ? 1 : 2; ObjectRange = 2; FpsLimit = 1; RenderScale = 2; Shadows = false; Weather = true;
                CreatureRange = 3; HideCloaks = false; FxDetail = 2;
                break;
        }
    }
    // Sound/System
    public static bool TransparentUi = true;
    public static bool HideDrops;
    // Game
    public static bool NameMe = true, NameMonsters = true, NameNpcs = true, NamePlayers = true;
    // Controls
    public static float JoystickSize = 1f;
    public static float CameraSpeed = 1f;
    public static bool LockBar;
    // Sound: music / SFX / NPC voice / tutorial volume (0..1) and master mute
    public static float VolMusic = 0.7f, VolSfx = 0.8f, VolVoice = 0.8f, VolTutorial = 0.8f;
    public static bool Mute;
    // Remembered between sessions: camera, shortcut bar pages per character, window positions
    public static float CameraDistance = 28f, CameraPitch = 0.75f;
    public static readonly System.Collections.Generic.Dictionary<string, int[]> BarPages = new();
    public static readonly System.Collections.Generic.Dictionary<string, Vector2> Windows = new();
    /// <summary>Shots on automatic use per character (item ids): switched on again at the next login.</summary>
    public static readonly System.Collections.Generic.Dictionary<string, int[]> AutoShots = new();
    /// <summary>Buff skills on automatic re-buffing, per character (a long press on the skill on the bar).</summary>
    public static readonly System.Collections.Generic.Dictionary<string, int[]> AutoBuffs = new();
    /// <summary>Items kept on automatic use by the client itself (mana potions), per character.</summary>
    public static readonly System.Collections.Generic.Dictionary<string, int[]> AutoPotions = new();
    /// <summary>Automatic re-buffing also works while I am in a fight (off: only out of combat).</summary>
    public static bool AutoBuffInCombat = true;
    public static string Language = "es";
    // Auto-hunt
    public static int HuntRange = 1, HuntLevelDiff = 10, HuntPotion = 50;
    public static bool HuntPickup = true, HuntReturn = true, HuntSkills = true, HuntSkipEngaged;
    /// <summary>Attack skills the player switched off for the hunt, per character.</summary>
    public static readonly System.Collections.Generic.Dictionary<string, int[]> HuntSkillsOff = new();
    private static bool _dirty;
    private static double _dirtyAt;

    /// <summary>Marks a change to save soon (camera zoom, window moves happen often).</summary>
    public static void MarkDirty()
    {
        _dirty = true;
        _dirtyAt = Time.GetTicksMsec() / 1000.0;
    }

    /// <summary>Saves a pending change a second after the last one; `force` (leaving, pause) saves now.</summary>
    public static void Flush(bool force = false)
    {
        if (!_dirty || (!force && Time.GetTicksMsec() / 1000.0 - _dirtyAt < 1.0)) return;
        _dirty = false;
        Save();
    }

    public static readonly float[] TerrainRadius = { 6000, 9000, 13000, 18000 };
    public static readonly float[] ObjectRadius = { 5000, 8000, 11000, 15000 };

    public static void Load()
    {
        var c = new ConfigFile();
        if (c.Load(Path) != Error.Ok) return;
        TerrainRange = c.GetValue("video", "terrain", TerrainRange).AsInt32();
        ObjectRange = c.GetValue("video", "objects", ObjectRange).AsInt32();
        Shadows = c.GetValue("video", "shadows", Shadows).AsBool();
        DayNight = c.GetValue("video", "daynight", DayNight).AsBool();
        Weather = c.GetValue("video", "weather", Weather).AsBool();
        FpsLimit = c.GetValue("video", "fps", FpsLimit).AsInt32();
        RenderScale = c.GetValue("video", "scale", RenderScale).AsInt32();
        Quality = c.GetValue("video", "quality", Quality).AsInt32();
        CreatureRange = System.Math.Clamp(c.GetValue("video", "creatures", CreatureRange).AsInt32(), 0, 3);
        HideCloaks = c.GetValue("video", "hide_cloaks", HideCloaks).AsBool();
        FxDetail = System.Math.Clamp(c.GetValue("video", "fx", FxDetail).AsInt32(), 0, 2);
        TransparentUi = c.GetValue("system", "transparent", TransparentUi).AsBool();
        HideDrops = c.GetValue("system", "hide_drops", HideDrops).AsBool();
        NameMe = c.GetValue("game", "name_me", NameMe).AsBool();
        NameMonsters = c.GetValue("game", "name_monsters", NameMonsters).AsBool();
        NameNpcs = c.GetValue("game", "name_npcs", NameNpcs).AsBool();
        NamePlayers = c.GetValue("game", "name_players", NamePlayers).AsBool();
        JoystickSize = (float)c.GetValue("keys", "joystick", JoystickSize).AsDouble();
        CameraSpeed = (float)c.GetValue("keys", "camera", CameraSpeed).AsDouble();
        LockBar = c.GetValue("game", "lock_bar", LockBar).AsBool();
        VolMusic = (float)c.GetValue("sound", "music", VolMusic).AsDouble();
        VolSfx = (float)c.GetValue("sound", "sfx", VolSfx).AsDouble();
        VolVoice = (float)c.GetValue("sound", "voice", VolVoice).AsDouble();
        VolTutorial = (float)c.GetValue("sound", "tutorial", VolTutorial).AsDouble();
        Mute = c.GetValue("sound", "mute", Mute).AsBool();
        Language = c.GetValue("game", "language", Language).AsString();
        if (Language == "ru") Language = "en"; // legacy Russian UI → English
        CameraDistance = (float)c.GetValue("camera", "distance", CameraDistance).AsDouble();
        CameraPitch = (float)c.GetValue("camera", "pitch", CameraPitch).AsDouble();
        if (c.HasSection("bar"))
            foreach (var k in c.GetSectionKeys("bar")) BarPages[k] = c.GetValue("bar", k).AsInt32Array();
        if (c.HasSection("windows"))
            foreach (var k in c.GetSectionKeys("windows")) Windows[k] = c.GetValue("windows", k).AsVector2();
        if (c.HasSection("autoshots"))
            foreach (var k in c.GetSectionKeys("autoshots")) AutoShots[k] = c.GetValue("autoshots", k).AsInt32Array();
            if (c.HasSection("autobuffs")) foreach (var k in c.GetSectionKeys("autobuffs")) AutoBuffs[k] = c.GetValue("autobuffs", k).AsInt32Array();
        if (c.HasSection("autopotions")) foreach (var k in c.GetSectionKeys("autopotions")) AutoPotions[k] = c.GetValue("autopotions", k).AsInt32Array();
        AutoBuffInCombat = c.GetValue("hunt", "buff_in_combat", AutoBuffInCombat).AsBool();
        HuntRange = c.GetValue("hunt", "range", HuntRange).AsInt32();
        HuntLevelDiff = c.GetValue("hunt", "level_diff", HuntLevelDiff).AsInt32();
        HuntPotion = c.GetValue("hunt", "potion", HuntPotion).AsInt32();
        HuntPickup = c.GetValue("hunt", "pickup", HuntPickup).AsBool();
        HuntReturn = c.GetValue("hunt", "return", HuntReturn).AsBool();
        HuntSkills = c.GetValue("hunt", "skills", HuntSkills).AsBool();
        HuntSkipEngaged = c.GetValue("hunt", "skip_engaged", HuntSkipEngaged).AsBool();
        if (c.HasSection("huntoff")) foreach (var k in c.GetSectionKeys("huntoff")) HuntSkillsOff[k] = c.GetValue("huntoff", k).AsInt32Array();
    }

    public static void Save()
    {
        var c = new ConfigFile();
        c.SetValue("video", "terrain", TerrainRange);
        c.SetValue("video", "objects", ObjectRange);
        c.SetValue("video", "shadows", Shadows);
        c.SetValue("video", "daynight", DayNight);
        c.SetValue("video", "weather", Weather);
        c.SetValue("video", "fps", FpsLimit);
        c.SetValue("video", "scale", RenderScale);
        c.SetValue("video", "quality", Quality);
        c.SetValue("video", "creatures", CreatureRange);
        c.SetValue("video", "hide_cloaks", HideCloaks);
        c.SetValue("video", "fx", FxDetail);
        c.SetValue("system", "transparent", TransparentUi);
        c.SetValue("system", "hide_drops", HideDrops);
        c.SetValue("game", "name_me", NameMe);
        c.SetValue("game", "name_monsters", NameMonsters);
        c.SetValue("game", "name_npcs", NameNpcs);
        c.SetValue("game", "name_players", NamePlayers);
        c.SetValue("keys", "joystick", JoystickSize);
        c.SetValue("keys", "camera", CameraSpeed);
        c.SetValue("game", "lock_bar", LockBar);
        c.SetValue("sound", "music", VolMusic);
        c.SetValue("sound", "sfx", VolSfx);
        c.SetValue("sound", "voice", VolVoice);
        c.SetValue("sound", "tutorial", VolTutorial);
        c.SetValue("sound", "mute", Mute);
        c.SetValue("game", "language", Language);
        c.SetValue("camera", "distance", CameraDistance);
        c.SetValue("camera", "pitch", CameraPitch);
        foreach (var (k, v) in BarPages) c.SetValue("bar", k, v);
        foreach (var (k, v) in Windows) c.SetValue("windows", k, v);
        foreach (var (k, v) in AutoShots) c.SetValue("autoshots", k, v);
        foreach (var (k, v) in AutoBuffs) c.SetValue("autobuffs", k, v);
        foreach (var (k, v) in AutoPotions) c.SetValue("autopotions", k, v);
        c.SetValue("hunt", "buff_in_combat", AutoBuffInCombat);
        c.SetValue("hunt", "range", HuntRange);
        c.SetValue("hunt", "level_diff", HuntLevelDiff);
        c.SetValue("hunt", "potion", HuntPotion);
        c.SetValue("hunt", "pickup", HuntPickup);
        c.SetValue("hunt", "return", HuntReturn);
        c.SetValue("hunt", "skills", HuntSkills);
        c.SetValue("hunt", "skip_engaged", HuntSkipEngaged);
        foreach (var (k, v) in HuntSkillsOff) c.SetValue("huntoff", k, v);
        c.Save(Path);
    }
}
