using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using L2Net;

// The game screen: ground from the server geodata, capsules for creatures (models come with the asset converter),
// a camera around the character, touch controls and the HUD.
//
// Coordinates: Godot X = L2 x (east), Godot Z = L2 y (south), Godot Y = L2 z (up); one Godot unit = 16 L2 units
// (one geodata cell).

public partial class GameView : Node3D
{
    public const float S = 1f / 16f;
    private const int TerrainCells = 160;      // terrain window: 160 x 160 cells = 2560 x 2560 units
    private const int TerrainRebuild = 40;     // rebuild when the character moves this many cells from the centre

    public event Action? LogoutRequested;
    public event Action? RestartRequested;
    /// <summary>Log out and enter the same character again (a new login: the server's dialog language).</summary>
    public event Action? RelogRequested;

    private readonly GameClient? _client;
    private readonly Replay? _replay;
    private double _replayTime;
    private double _shotAt = -1;
    private readonly World _world;
    private readonly Geo? _geo;
    private readonly Dictionary<int, Creature> _nodes = new();

    private Camera3D _camera = null!;
    private Node3D _meNode = null!;
    private Label3D _meLabel = null!;
    private Label3D? _meFollowLabel;
    private bool _meModelRequested;
    private ModelAnimator? _meAnimator;
    private Node3D? _meModel;
    private string _meFile = "", _meDressed = "";
    private float _meYaw;
    private Godot.Environment _env = null!;
    private DirectionalLight3D _sun = null!;

    /// <summary>Day and night from the server's game time (ClientSetTime: a game day is 4 real hours), fog as weather;
    /// both can be switched off in the settings for weak phones.</summary>
    private void UpdateSky()
    {
        double minutes;
        lock (_world.Sync)
        {
            minutes = _world.GameMinutes;
            if (minutes >= 0) minutes = (minutes + (DateTime.UtcNow - _world.GameTimeAt).TotalMinutes * _world.GameTimeSpeed) % 1440;
        }
        float light = 1f;                              // 1 day .. 0 night
        if (GameSettings.DayNight && minutes >= 0)
        {
            double h = minutes / 60.0;
            light = h is >= 7 and < 18 ? 1f : h is >= 21 or < 4 ? 0f : h < 7 ? (float)((h - 4) / 3) : (float)((21 - h) / 3);
        }
        var dayBg = new Color(0.55f, 0.72f, 0.9f);
        var nightBg = new Color(0.04f, 0.06f, 0.14f);
        _env.BackgroundColor = nightBg.Lerp(dayBg, light);
        _env.AmbientLightColor = new Color(0.32f, 0.38f, 0.6f).Lerp(new Color(0.75f, 0.78f, 0.85f), light);
        _env.AmbientLightEnergy = Mathf.Lerp(0.35f, 0.45f, light);
        _sun.LightEnergy = Mathf.Lerp(0.18f, 1.1f, light);
        _sun.LightColor = new Color(0.55f, 0.62f, 0.95f).Lerp(Colors.White, light);
        _env.FogEnabled = GameSettings.Weather;
        _env.FogLightColor = nightBg.Lerp(new Color(0.62f, 0.75f, 0.9f), light);
        _env.FogDensity = 0.0012f;
    }
    private readonly float _ortho = float.TryParse(System.Environment.GetEnvironmentVariable("L2_ORTHO"), System.Globalization.CultureInfo.InvariantCulture, out var o) ? o : 0;
    private readonly string? _watchPath = InitWatch();

    private static string? InitWatch()
    {
        string? path = System.Environment.GetEnvironmentVariable("L2_WATCH");
        // Always log GF wire diagnostics on PC+Android (editor had no L2_WATCH → silent ItemList failures).
        string log = path is not null
            ? System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path)!, "packets.log")
            : ProjectSettings.GlobalizePath("user://packets.log");
        World.DebugLog = line => { try { System.IO.File.AppendAllText(log, DateTime.Now.ToString("HH:mm:ss ") + line + System.Environment.NewLine); } catch { } };
        if (path is not null)
        {
            string attacks = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path)!, "attacks.log");
            World.AttackLog = line => { try { System.IO.File.AppendAllText(attacks, line + System.Environment.NewLine); } catch { } };
        }
        return path;
    }
    private async void ActionTest(List<int> actions)
    {
        foreach (int a in actions)
        {
            bool store = a is 10 or 28 or 61 or 37 or 51;
            if (store) Safe(() => { _client!.StoreSellQuit(); _client!.StoreBuyQuit(); _client!.WorkshopQuit(); });
            await ToSignal(GetTree().CreateTimer(1.5), SceneTreeTimer.SignalName.Timeout);
            L2Net.World.TraceUntil = DateTime.Now.AddSeconds(4);
            L2Net.World.AttackLog?.Invoke($"=== action {a}");
            DoAction(a);
            await ToSignal(GetTree().CreateTimer(4), SceneTreeTimer.SignalName.Timeout);
            if (_watchPath is not null) GetViewport().GetTexture().GetImage().SavePng(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_watchPath)!, $"act{a}.png"));
            foreach (var w in _windows.Values) w.Visible = false;
            // leave a store set-up the action opened, so the next one starts clean
            if (store) Safe(() => { _client!.StoreSellQuit(); _client!.StoreBuyQuit(); _client!.WorkshopQuit(); });
            lock (_world.Sync) _world.Market.ManageMode = 0;
            await ToSignal(GetTree().CreateTimer(4), SceneTreeTimer.SignalName.Timeout);
        }
        GD.Print("actiontest: done");
    }

    private async void DragTest(Vector2 to, Vector2? start)
    {
        Vector2 from;
        if (start is { } st) from = st;
        else
        {
            OpenWindow("Inventory");
            await ToSignal(GetTree().CreateTimer(1.5), SceneTreeTimer.SignalName.Timeout);
            DragSlot? first = null;
            foreach (var slot in NpcModels.FindAll<DragSlot>(_hudLayer)) if (slot.Drag is { Type: 1 } && slot.GetParent() is GridContainer { Columns: 10 }) { first = slot; break; }
            if (first is null) { GD.Print("dragtest: no item"); return; }
            from = first.GetGlobalRect().GetCenter();
        }
        var vp = GetViewport();
        // canvas -> window coordinates (the canvas is stretched to the window)
        var xf = vp.GetFinalTransform();
        Vector2 W(Vector2 p) => xf * p;
        vp.PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = W(from), GlobalPosition = W(from), ButtonMask = MouseButtonMask.Left });
        for (int i = 1; i <= 20; i++)
        {
            var p = from.Lerp(to, i / 20f);
            vp.PushInput(new InputEventMouseMotion { Position = W(p), GlobalPosition = W(p), Relative = (to - from) / 20f, ButtonMask = MouseButtonMask.Left });
            await ToSignal(GetTree().CreateTimer(0.05), SceneTreeTimer.SignalName.Timeout);
        }
        await ToSignal(GetTree().CreateTimer(1), SceneTreeTimer.SignalName.Timeout);
        GD.Print($"dragtest: from {from} to {to} mouse {vp.GetMousePosition()} point {FingerDrag.Point} dragging {vp.GuiIsDragging()} xf {xf}");
        if (_watchPath is not null) vp.GetTexture().GetImage().SavePng(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_watchPath)!, "drag.png"));
        await ToSignal(GetTree().CreateTimer(5), SceneTreeTimer.SignalName.Timeout);
        vp.PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = W(to), GlobalPosition = W(to) });
        GD.Print($"dragtest: done, point {FingerDrag.Point}");
    }

    private Label3D? _meStoreLabel;
    private double _watchTimer;
    private MeshInstance3D _terrain = null!;
    private (double X, double Y) _lastWorldPos = (double.MinValue, 0);
    private ulong _purgeAt, _gcAt;
    private int _gcRounds;
    private ClientTerrain? _clientTerrain;
    private StaticObjects? _objects;
    private StaticBody3D _terrainBody = null!;
    private CollisionShape3D _terrainShape = null!;
    private MeshInstance3D _marker = null!;
    private (int Gx, int Gy) _terrainCenter = (int.MinValue, int.MinValue);
    private bool _terrainBuilding;

    private float _yaw = 0.6f, _pitch = GameSettings.CameraPitch, _distance = GameSettings.CameraDistance;
    private readonly Dictionary<int, Vector2> _touches = new();
    private Vector2 _tapStart;
    private bool _tapMoved;
    private float _pinchStart;

    // HUD
    private Label _nameLabel = null!, _targetLabel = null!, _notice = null!, _info = null!;
    private ProgressBar _hp = null!, _mp = null!, _cp = null!, _targetHp = null!;
    private Control _targetPanel = null!;
    private Control _deathPanel = null!;
    private readonly Dictionary<int, Button> _restartButtons = new();
    private RichTextLabel _chat = null!;
    private LineEdit _chatInput = null!;
    private int _chatShown, _bellUpTo;
    private bool _memNpcDone;
    private readonly List<PackedScene> _memNpcScenes = new();

    /// <summary>The bell of a private message (client sound ambsound.sv_bell_02); the log says what happened when it stays silent.</summary>
    private void PlayTellBell()
    {
        var audio = Audio.Instance;
        bool have = audio?.Stream("ambsound.sv_bell_02") is not null;
        World.DebugLog?.Invoke($"tell bell: audio {(audio is null ? "none" : "ok")}, stream {(have ? "ok" : "missing")}, mute {GameSettings.Mute}, sfx {GameSettings.VolSfx}");
        // loud on purpose (the bell file is quiet next to the game's own sounds), twice, with a short buzz as a second cue
        audio?.Play(have ? "ambsound.sv_bell_02" : "messengersound.newalert", Audio.Sfx, 9f);
        GetTree().CreateTimer(0.45).Timeout += () => audio?.Play(have ? "ambsound.sv_bell_02" : "messengersound.newalert", Audio.Sfx, 9f);
        if (OS.GetName() == "Android") Input.VibrateHandheld(120);
    }
    private double _noticeTime;

    public GameView(GameClient client) : this(client.World)
    {
        _client = client;
    }

    /// <summary>Plays a recorded capture instead of a server (desktop check); saves a screenshot after `shotAt` s.</summary>
    public GameView(Replay replay, double shotAt) : this(replay.World)
    {
        _replay = replay;
        _shotAt = shotAt;
    }

    private GameView(World world)
    {
        _world = world;
        string dir = OS.GetName() == "Android"
            ? "/storage/emulated/0/Android/data/org.l2mobile.client/files/geo"
            : System.Environment.GetEnvironmentVariable("L2_GEODATA") ?? "geodata";   // desktop: L2_GEODATA = the folder with the *_conv.dat files
        if (System.IO.Directory.Exists(dir)) _geo = new Geo(dir);
    }

    public override void _Ready()
    {
        BindCreatureStatics();
        Audio.Instance?.SetWorld(this);
        var env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = new Color(0.55f, 0.72f, 0.9f),
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color(0.75f, 0.78f, 0.85f),
            AmbientLightEnergy = 0.45f,
            FogEnabled = true,
            FogLightColor = new Color(0.62f, 0.75f, 0.9f),
            FogDensity = 0.0012f,
        };
        AddChild(new WorldEnvironment { Environment = env });
        _env = env;
        _sun = new DirectionalLight3D { RotationDegrees = new Vector3(-55, 35, 0), LightEnergy = 1.1f };
        AddChild(_sun);
        _camera = new Camera3D { Far = 600, Fov = 60, Current = true };
        AddChild(_camera);

        _terrain = new MeshInstance3D
        {
            MaterialOverride = new StandardMaterial3D { VertexColorUseAsAlbedo = true, Roughness = 1, CullMode = BaseMaterial3D.CullModeEnum.Disabled },
        };
        AddChild(_terrain);
        if (Assets.Present)
        {
            _clientTerrain = new ClientTerrain();
            AddChild(_clientTerrain);
            _objects = new StaticObjects();
            AddChild(_objects);
        }
        ShowLoading();   // the client's loading screen until the world around is loaded
        _terrainBody = new StaticBody3D { CollisionLayer = 2, CollisionMask = 0 };   // geodata: taps only
        _terrainShape = new CollisionShape3D();
        _terrainBody.AddChild(_terrainShape);
        AddChild(_terrainBody);

        _meNode = Creature.MakeBody(new Color(1, 1, 1), 0.7f, 2.9f);
        AddChild(_meNode);
        // my own name over my head, as over everyone (the "Player" name option)
        _meLabel = new Label3D
        {
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, FontSize = 22, PixelSize = 0.0008f, FixedSize = true,
            OutlineSize = 6, NoDepthTest = false, Position = Vector3.Up * 2.4f, Modulate = new Color(1f, 1f, 1f),
        };
        _meNode.AddChild(_meLabel);
        // Destination marker of the HF client: its click effect textures fx_m_t0150..0153 (ring, four arrows, glow),
        // additive, lying on the ground.
        StandardMaterial3D Fx(string tex, float alpha) => new()
        {
            AlbedoTexture = Assets.LoadTexture($"ui/{tex}.png"), BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha, AlbedoColor = new Color(1, 1, 1, alpha),
        };
        _marker = new MeshInstance3D { Mesh = new PlaneMesh { Size = new Vector2(2.2f, 2.2f) }, MaterialOverride = Fx("fx_m_t0151", 1f), Visible = false };
        _marker.AddChild(new MeshInstance3D { Mesh = new PlaneMesh { Size = new Vector2(1.5f, 1.5f) }, MaterialOverride = Fx("fx_m_t0152", 0.9f), Position = Vector3.Up * 0.01f });
        _marker.AddChild(new MeshInstance3D { Mesh = new PlaneMesh { Size = new Vector2(0.9f, 0.9f) }, MaterialOverride = Fx("fx_m_t0153", 0.9f), Position = Vector3.Up * 0.02f });
        AddChild(_marker);
        BuildHud();
        L2Ui.Translate(_hudLayer);
        // Desktop check: L2_LOOTGLOW=1 puts the dropped-gear light beside me.
        if (System.Environment.GetEnvironmentVariable("L2_LOOTGLOW") is "1" or "2")
            GetTree().CreateTimer(5).Timeout += () =>
            {
                var g = LootGlow.Build(System.Environment.GetEnvironmentVariable("L2_LOOTGLOW") == "2" ? LootGlow.White : LootGlow.Gold);
                AddChild(g);
                g.GlobalPosition = _meNode.GlobalPosition + new Vector3(2.5f, 0, 0);
            };
        // Desktop check: L2_OPEN=Status,Menu opens windows after a few seconds.
        var open = System.Environment.GetEnvironmentVariable("L2_OPEN");
        if (!string.IsNullOrEmpty(open))
            GetTree().CreateTimer(15).Timeout += () => { foreach (var n in open.Split(',')) if (!(_windows.TryGetValue(n, out var ow) && ow.Visible)) OpenWindow(n); };
        // Desktop check: L2_FAKENPC=templateId,x,y,z[,heading] puts an NPC there (the server's spawn point, to look at how it stands on the floor).
        if (System.Environment.GetEnvironmentVariable("L2_FAKENPC") is { Length: > 0 } fake)
        {
            var f = fake.Split(',').Select(int.Parse).ToArray();
            lock (_world.Sync)
                if (System.Environment.GetEnvironmentVariable("L2_FAKETARGET") == "1") _world.Me.Target = 900001;
            _world.Objects[900001] = new WorldObject { ObjectId = 900001, Kind = ObjectKind.Npc, Template = 1000000 + f[0], Name = L2Net.Names.Npc(1000000 + f[0]), X = f[1], Y = f[2], Z = f[3], Heading = f.Length > 4 ? f[4] : 0, CollisionHeight = 24, CollisionRadius = 8 };
        }
        // Desktop check: L2_TRADETEST=1 (or 2: my Accept pressed) shows the trade window with sample items after 10 s.
        if (System.Environment.GetEnvironmentVariable("L2_TRADETEST") is { Length: > 0 } tradeTest)
            GetTree().CreateTimer(10).Timeout += () => DebugTrade(tradeTest == "2");
        // Desktop check: L2_SHOPTEST=<tab 0..2> shows the NPC shop with sample rows after 10 s.
        if (System.Environment.GetEnvironmentVariable("L2_SHOPTEST") is { Length: > 0 } shopTest)
            GetTree().CreateTimer(10).Timeout += () =>
            {
                lock (_world.Sync)
                {
                    var mk = _world.Market;
                    mk.ShopBuy.Clear(); mk.ShopSell.Clear(); mk.ShopRefund.Clear();
                    int[] ids = { 4037, 57, 1060, 1061, 736, 1458, 1459, 17, 1835, 2509, 5575, 6577, 6578, 3031, 1864, 1865, 1866, 1867, 1868, 1869, 20, 30, 40, 50, 60 };
                    for (int i = 0; i < ids.Length; i++)
                    {
                        mk.ShopBuy.Add(new ShopRow(0, ids[i], -1, 0, i % 3 == 0 ? 5 : 0, 1000L * (i + 1) * (i + 1), 0));
                        mk.ShopSell.Add(new ShopRow(100 + i, ids[i], i % 2 == 0 ? 500 : 1, 0, 5, 300L * (i + 1), 0));
                    }
                    for (int i = 0; i < 3; i++) mk.ShopRefund.Add(new ShopRow(0, ids[i + 5], 2, 0, 5, 1000, i));
                    mk.ShopOpen = true; mk.ShopVersion++;
                }
                _shopTab = int.Parse(shopTest);
            };
        // Desktop check: L2_DRAGTEST=x,y opens the bag after 20 s and drags its first item to the point (canvas
        // coordinates of the finger), holds it there for 6 s (the watch shot shows the drag), then lifts.
        var dragTest = System.Environment.GetEnvironmentVariable("L2_DRAGTEST")?.Split(',');
        // L2_DRAGTEST=fx,fy,x,y drags from the point fx,fy instead (a shortcut off the bar)
        if (dragTest is { Length: 2 or 4 })
        {
            var n = dragTest.Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            GetTree().CreateTimer(20).Timeout += () => DragTest(new Vector2(n[^2], n[^1]), n.Length == 4 ? new Vector2(n[0], n[1]) : null);
        }
        // Desktop check: L2_ACTION=id runs a basic action (RequestActionUse) after 20 s.
        // L2_ACTION=a,b,c runs them one after another (8 s apart), each with a trace of the packets and a shot
        // (tools/umodel-test/act<N>.png)
        if (System.Environment.GetEnvironmentVariable("L2_ACTION") is { Length: > 0 } actionList)
            GetTree().CreateTimer(20).Timeout += () => ActionTest(actionList.Split(',').Select(int.Parse).ToList());
        // Desktop check: L2_TAP=x,y taps the screen (canvas coordinates) after a few seconds.
        var tap = System.Environment.GetEnvironmentVariable("L2_TAP")?.Split(',');
        if (tap is { Length: 2 })
            GetTree().CreateTimer(6).Timeout += () => Tap(new Vector2(float.Parse(tap[0]), float.Parse(tap[1])));
        // Desktop check: L2_CAM=distance,pitch,yaw.
        var cam = System.Environment.GetEnvironmentVariable("L2_CAM")?.Split(',');
        if (cam is { Length: 3 })
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            _distance = float.Parse(cam[0], inv); _pitch = float.Parse(cam[1], inv); _yaw = float.Parse(cam[2], inv);
        }
        // Desktop check: L2_FAKESESS=a,b,c shows the window buttons of several characters (the first one active).
        if (System.Environment.GetEnvironmentVariable("L2_FAKESESS") is { Length: > 0 } fakeSess) SetSessions(fakeSess.Split(',').ToList(), 0);
        // Informational only: without *_conv.dat the client walks on a flat plane (no heightmap). Not an error.
        if (_geo is null) ShowNotice(Lang.T("No heightmap on this device: movement uses a flat ground."));
    }

    // ------------------------------------------------------------------ several game windows (characters) in one client
    // Each character is a GameView with its own connection. One is in the scene (drawn); the others are kept out of it with their
    // 3D world let go of (Suspend), and only their automation runs (BackgroundTick: hunt, buffs, shots, potions). A switch frees
    // the old world and loads the new one as at entering the game (Resume).
    public event Action<int>? SwitchSessionRequested;
    /// <summary>A window button was pressed: the index of the window to show.</summary>
    public event Action<int>? SwitchToSessionRequested;
    public event Action? AddSessionRequested;
    public bool Suspended { get; private set; }
    private VBoxContainer? _sessionBox;
    private double _swipeStartX, _swipeStartY;
    private bool _swipeTracking;

    /// <summary>The window number on the HUD button (hidden with a single window).</summary>
    public void SetSessions(List<string> names, int index)
    {
        if (_sessionBox is null) return;
        foreach (var c in _sessionBox.GetChildren()) { _sessionBox.RemoveChild(c); c.QueueFree(); }
        _sessionBox.Visible = names.Count > 1;
        for (int i = 0; i < names.Count; i++)
        {
            int target = i;
            bool active = i == index;
            var b = new Button { Text = names[i], CustomMinimumSize = new Vector2(150, 26), FocusMode = Control.FocusModeEnum.None, ToggleMode = false };
            b.AddThemeFontSizeOverride("font_size", L2Ui.Font);
            if (active)
            {
                foreach (var key in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_focus_color", "font_hover_pressed_color" }) b.AddThemeColorOverride(key, L2Ui.Gold);
                var mark = new StyleBoxFlat { BgColor = new Color(0.35f, 0.27f, 0.08f, 0.9f), BorderColor = L2Ui.Gold };
                mark.SetBorderWidthAll(2);
                foreach (var state in new[] { "normal", "hover", "pressed", "focus" }) b.AddThemeStyleboxOverride(state, mark);
            }
            b.Pressed += () => { if (!active) SwitchToSessionRequested?.Invoke(target); };
            _sessionBox.AddChild(b);
        }
    }

    public void RequestAddSession() => AddSessionRequested?.Invoke();

    /// <summary>Parts of the view that point at this character (the statics of Creature capture its world and quests).</summary>
    private void BindCreatureStatics()
    {
        Creature.QuestStepCheck = npc =>
        {
            foreach (var (qid, qstate) in _world.Quests)
                if (QuestData.Step(qid, qstate) is { } st && (st.X != 0 || st.Y != 0) && st.Items.Count == 0
                    && Math.Abs(st.X - npc.X) < 260 && Math.Abs(st.Y - npc.Y) < 260) return true;
            return false;
        };
        Creature.QuestCheck = tpl => QuestData.HasQuestFor(tpl - 1000000, Creature.MyLevel, _world.QuestTaken);
        Creature.QuestTargets = null;
        Creature.FollowText = FollowText;
        L2Net.World.FormatSystemMessage = SystemMessageText;
    }

    /// <summary>Leaves the scene: the creatures, the terrain and the objects are freed (the heavy part), the character stays
    /// connected and its automation goes on through BackgroundTick. Call before removing the view from the tree.</summary>
    public void Suspend()
    {
        if (Suspended) return;
        Suspended = true;
        foreach (var n in _nodes.Values) if (IsInstanceValid(n)) n.QueueFree();
        _nodes.Clear();
        _clientTerrain?.QueueFree(); _clientTerrain = null;
        _objects?.QueueFree(); _objects = null;
        _terrain.Mesh = null;
        _terrainCenter = (int.MinValue, int.MinValue);
        _touches.Clear(); _uiTouches.Clear();
        _gcRounds = 0;
        Assets.PurgeWorld();
        NpcModels.Purge();
        FloorFix.Clear();
        StaticObjects.PurgeCaches();
        GC.Collect();
        World.DebugLog?.Invoke($"window suspended: {Assets.MemoryReport()}");
    }

    /// <summary>Back into the scene (after AddChild): the world around the character is loaded again, as at entering the game.</summary>
    public void Resume()
    {
        if (!Suspended) return;
        Suspended = false;
        MemoryGovernor.Burst();
        BindCreatureStatics();
        Audio.Instance?.SetWorld(this);
        if (Assets.Present)
        {
            _clientTerrain = new ClientTerrain();
            AddChild(_clientTerrain);
            _objects = new StaticObjects();
            AddChild(_objects);
        }
        _lastWorldPos = (double.MinValue, 0);
        ShowLoading();
        ApplySettings();
        World.DebugLog?.Invoke("window resumed");
    }

    /// <summary>What a character out of the scene still does: its automation (hunt, buffs, shots, potions); the lists the view
    /// would draw from are emptied so they do not grow.</summary>
    public void BackgroundTick(double delta)
    {
        lock (_world.Sync) { _world.Hits.Clear(); _world.Launched.Clear(); _world.Actions.Clear(); }
        AutoAnswerOwn();
        UpdateAutoShots();
        UpdateAutoBuffs();
        UpdateAutoPotions();
        UpdateHunt(delta);
        UpdateFollow(delta);
    }

    /// <summary>A two-finger swipe sideways (the fingers move together, not apart) switches the window: left - the next one.</summary>
    private void TrackSwipe(bool begin)
    {
        if (begin)
        {
            var p = _touches.Values.ToArray();
            _swipeStartX = (p[0].X + p[1].X) / 2; _swipeStartY = (p[0].Y + p[1].Y) / 2;
            _swipeTracking = true;
            return;
        }
        if (!_swipeTracking) return;
        _swipeTracking = false;
        if (_touches.Count < 2) return;
        var q = _touches.Values.ToArray();
        double dx = (q[0].X + q[1].X) / 2 - _swipeStartX, dy = (q[0].Y + q[1].Y) / 2 - _swipeStartY;
        if (Math.Abs(dx) > 160 && Math.Abs(dx) > 2.2 * Math.Abs(dy)) SwitchSessionRequested?.Invoke(dx < 0 ? 1 : -1);
    }

    public void ShowNotice(string text)
    {
        if (_notice is null) return;
        _notice.Text = text;
        _noticeTime = text.Length > 0 ? 6 : 0;
    }

    private void Safe(Action action)
    {
        if (_client is null) { ShowNotice(Lang.T("Replay: actions are not available.")); return; }
        try { action(); }
        catch (Exception e) { ShowNotice("Error: " + e.Message); }
    }

    // ------------------------------------------------------------------ actions
    private void Attack()
    {
        int target;
        lock (_world.Sync) target = _world.Me.Target;
        if (target == 0) { NextTarget(); return; }
        bool peaceful;
        lock (_world.Sync) peaceful = _world.Objects.TryGetValue(target, out var t) && t.Kind == ObjectKind.Npc && !t.Attackable;
        // the attack button does nothing on a peaceful NPC (as in the client); CTRL forces the attack
        if (peaceful && !_ctrlOn) return;
        Safe(() => _client!.Attack(target, _ctrlOn));
    }

    private void NextTarget()
    {
        WorldObject? best = null;
        lock (_world.Sync)
        {
            var me = _world.Me;
            best = _world.Objects.Values
                .Where(o => o.Kind == ObjectKind.Npc && o.Attackable && !o.Dead && o.ObjectId != me.Target)
                .OrderBy(o => Dist2(o.X, o.Y, me.X, me.Y))
                .FirstOrDefault(o => Dist2(o.X, o.Y, me.X, me.Y) < 2000.0 * 2000.0);
        }
        if (best is not null) Safe(() => _client!.Action(best.ObjectId));
        else ShowNotice(Lang.T("No targets nearby."));
    }

    private void PickUp()
    {
        WorldObject? item;
        lock (_world.Sync)
        {
            var me = _world.Me;
            item = _world.Objects.Values.Where(o => o.Kind == ObjectKind.Item)
                .OrderBy(o => Dist2(o.X, o.Y, me.X, me.Y)).FirstOrDefault(o => Dist2(o.X, o.Y, me.X, me.Y) < 600.0 * 600.0);
        }
        if (item is not null) Safe(() => _client!.Action(item.ObjectId));
        else ShowNotice(Lang.T("Nothing to pick up nearby."));
    }

    private static double Dist2(double x1, double y1, double x2, double y2) => (x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2);

    public static Vector3 ToGodot(double x, double y, double z) => new((float)(x * S), (float)(z * S), (float)(y * S));

    // ------------------------------------------------------------------ frame
    public override void _Process(double delta)
    {
        MemoryGovernor.Update();
        if (_replay is not null)
        {
            _replayTime += delta;
            _replay.Advance(_replayTime, 2.0);
            // Desktop check: L2_MEMNPC=n loads n different NPC models at once at 5 s (what a crowded town does at a teleport)
            if (System.Environment.GetEnvironmentVariable("L2_MEMNPC") is { Length: > 0 } mn && !_memNpcDone && _replayTime > 5)
            {
                _memNpcDone = true;
                var ids = System.IO.File.ReadLines(Assets.PathOf("npc/index.tsv")).Select(l => l.Split('	')[0]).Where(x => int.TryParse(x, out _)).Select(int.Parse).Where(i => i >= 30000 && i < 33000).Take(int.Parse(mn)).ToList();
                foreach (var id in ids) NpcModels.Get(id, scene => { if (scene is not null) _memNpcScenes.Add(scene); });
                GD.Print($"MEM npc models requested: {ids.Count}");
            }
            // Desktop check: L2_MEMLOG=1 prints the memory every second (a teleport's peak, what grows)
            if (System.Environment.GetEnvironmentVariable("L2_MEMLOG") is not null && (int)_replayTime != (int)(_replayTime - delta))
                GD.Print($"MEM t={_replayTime:0} rss {System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 / 1048576} MB, {Assets.MemoryReport()}, nodes {_nodes.Count}");
            // Desktop check: L2_TUTORIAL=<html file> shows it as the server's tutorial window (.premium...)
            if (System.Environment.GetEnvironmentVariable("L2_TUTORIAL") is { Length: > 0 } tut && _world.Tutorial.Version == 0)
                lock (_world.Sync) _world.Tutorial = (System.IO.File.ReadAllText(tut), 1);
            // Desktop check: L2_POS=x,y,z puts the recorded character there.
            var pos = System.Environment.GetEnvironmentVariable("L2_POS")?.Split(',');
            // L2_POS2=x,y,z,seconds: a "teleport" to there after that many seconds (checks what a long trip does to the world)
            if (System.Environment.GetEnvironmentVariable("L2_POS2")?.Split(',') is { Length: 4 } p2 && _replayTime > double.Parse(p2[3], System.Globalization.CultureInfo.InvariantCulture))
                pos = p2[..3];
            if (pos is { Length: 3 })
                lock (_world.Sync)
                {
                    var me = _world.Me;
                    me.X = me.DestX = int.Parse(pos[0]); me.Y = me.DestY = int.Parse(pos[1]); me.Z = me.DestZ = int.Parse(pos[2]);
                    me.Moving = false;
                }
            if (_shotAt > 0 && _replayTime > _shotAt)
            {
                _shotAt = -1;
                string path = System.Environment.GetEnvironmentVariable("L2_SHOT") ?? "user://shot.png";
                GetViewport().GetTexture().GetImage().SavePng(path);
                GD.Print("screenshot saved: " + path);
                if (System.Environment.GetEnvironmentVariable("L2_QUIT") == "1") GetTree().Quit();
            }
        }
        UpdateJoystick(delta);
        RefreshWindows(delta);
        UpdateAutoShots();
        UpdateAutoBuffs();
        UpdateAutoPotions();
        UpdateHunt(delta);
        UpdateFollow(delta);
        UpdatePartyHold();
        UpdateAudio(delta);
        Vector3 mePos;
        int target;
        lock (_world.Sync)
        {
            var me = _world.Me;
            var (x, y, z) = World.Interpolate(me.X, me.Y, me.Z, me.DestX, me.DestY, me.DestZ, me.Moving, me.MoveStarted, me.RunSpeed);
            mePos = ToGodot(x, y, GroundZ(x, y, z));
            target = me.Target;
            if (me.Moving && !World.Arrived(me.X, me.Y, me.DestX, me.DestY, me.Moving, me.MoveStarted, me.RunSpeed) && (me.DestX != me.X || me.DestY != me.Y)) _meYaw = (float)Math.Atan2(me.DestY - me.Y, me.DestX - me.X);
            if (!_meModelRequested && me.Name.Length > 0 && Assets.Present)
            {
                _meModelRequested = true;
                _meFile = NpcModels.PcFile(me.Race, me.Sex, me.Class);
                NpcModels.GetFile(_meFile, AttachMeModel);
            }
            if (_meModel is not null)
            {
                var worn = _world.Inventory.Values.Where(i => i.Equipped).Select(i => i.Item).OrderBy(i => i).ToList();
                var look = MyLook();
                int enchant = MyWeaponEnchant();
                int setStage = EnchantGlow.Stage(EnchantGlow.SetEnchant(MyWornParts()));
                // desktop check: L2_GLOW=4|6|8|10 shows that set enchant's glow on me
                if (int.TryParse(System.Environment.GetEnvironmentVariable("L2_GLOW"), out int forced)) setStage = EnchantGlow.Stage(forced);
                string dress = string.Join(",", worn) + $"|{look},{enchant},{setStage}";
                if (dress != _meDressed)
                {
                    _meDressed = dress;
                    PlayerLook.Apply(_meModel, System.IO.Path.GetFileNameWithoutExtension(_meFile), worn, look, enchant);
                    _meAnimator?.SetStance(PlayerLook.Stance(worn));
                    // the glow of an enchanted armor set (+4 / +6 / +10); again a moment later for parts loaded late
                    var model = _meModel;
                    EnchantGlow.Apply(model, setStage);
                    GetTree().CreateTimer(1.5).Timeout += () => EnchantGlow.Apply(model, setStage);
                }
            }
            // battle stance only against a monster, not when a player or an NPC is selected
            // the battle stance only in combat (the server's AutoAttackStart..Stop, with its exit timer), not for a target
            bool fighting = _world.InCombat.Contains(me.ObjectId);
            if (_meAnimator is not null) _meAnimator.Walking = !me.Running;
            _meAnimator?.Update(!World.Arrived(me.X, me.Y, me.DestX, me.DestY, me.Moving, me.MoveStarted, me.RunSpeed), me.Dead, fighting, me.Sitting);
            // my own visual states, as on others (UserInfo Abnormal, Special effect, Team, Cursed weapon)
            long MeL(string k) => L2Net.Protocol.AsLong(_world.MeInfo.GetValueOrDefault(k)) ?? 0;
            string meStates = $"{MeL("Abnormal")}|{MeL("Special effect")}|{MeL("Team")}|{MeL("Cursed weapon")}";
            if (meStates != _meStatesShown)
            {
                _meStatesShown = meStates;
                _meStates?.QueueFree();
                _meStates = AbnormalFx.Build(_meNode, 2.8f, MeL("Abnormal"), MeL("Special effect"), (int)MeL("Team"), 8190, (int)MeL("Cursed weapon"));
                if (_meModel is not null) foreach (var mi in NpcModels.FindAll<MeshInstance3D>(_meModel)) mi.Transparency = (MeL("Abnormal") & 0x100000) != 0 ? 0.6f : 0f;
            }
            bool meHero = _world.MeInfo.Where(kv => kv.Key.StartsWith("Hero")).Any(kv => (L2Net.Protocol.AsLong(kv.Value) ?? 0) != 0);
            if (meHero != _meHeroShown)
            {
                // my hero glow (e_u091_hero_a), as on other heroes
                _meHeroShown = meHero;
                _meHero?.QueueFree();
                _meHero = meHero ? FxPlayer.Spawn("e_u091_hero_a", _meNode, 1f, 0, loop: true, center: 1.4f) : null;
            }
            _nameLabel.Text = $"{me.Name}  lv. {me.Level}{(me.Dead ? "  (dead)" : "")}";
            _meLabel.Text = me.Name;
            _meLabel.Modulate = PvpColor(me.PvpFlag, me.Karma, me.BlinkSince);
            // right over my head, as over everyone: my collision height (UserInfo) like a creature's BodyHeight + 0.7
            double myHeight = L2Net.Protocol.AsLong(_world.MeInfo.GetValueOrDefault("Collision height")) is long chl ? chl : Convert.ToDouble(_world.MeInfo.GetValueOrDefault("Collision height") ?? 0.0);
            if (myHeight > 1) _meLabel.Position = Vector3.Up * (float)(Math.Clamp(myHeight * 2 * S, 0.6, 14) + 0.7);
            _meLabel.Visible = GameSettings.NameMe && me.Name.Length > 0;
            StoreSign.Show(_meNode, ref _meStoreLabel, me.StoreType, me.StoreMsg, _meLabel.Position.Y + 0.35f);
            // I follow someone: the green text over my own head, as the others see it
            string? myFollow = FollowText(me.ObjectId);
            if (myFollow is not null)
            {
                _meFollowLabel ??= Creature.MakeFollowLabel(_meNode);
                _meFollowLabel.Text = myFollow;
                _meFollowLabel.Position = Vector3.Up * (_meLabel.Position.Y + 0.55f);
            }
            if (_meFollowLabel is not null) _meFollowLabel.Visible = myFollow is not null;
            SetBar(_hp, me.Hp, me.MaxHp);
            SetBar(_mp, me.Mp, me.MaxMp);
            SetBar(_cp, me.Cp, me.MaxCp);
            UpdateHud(me);
            _deathPanel.Visible = me.Dead;
            // my own death: the same white beam over me
            if (me.Dead != (_meDeathBeam is not null))
            {
                _meDeathBeam?.QueueFree();
                _meDeathBeam = null;
                if (me.Dead) _meNode.AddChild(_meDeathBeam = LootGlow.Build(LootGlow.White));
            }
            if (me.Dead)
            {
                _restartButtons[0].Visible = me.CanVillage;
                _restartButtons[1].Visible = me.CanClanHall;
                _restartButtons[2].Visible = me.CanCastle;
                _restartButtons[3].Visible = me.CanFortress;
                _restartButtons[4].Visible = me.CanSiegeCamp;
                _restartButtons[5].Visible = me.CanFixed;
            }
            // A teleport far away: the old place is let go of FIRST (its caches, zones, models), and only then the new one starts to load,
            // so the two are never in memory together (the peak that got the game killed on the phone). The chunks of the old place
            // are dropped by Update right after, the freed nodes and wrappers are collected a moment later.
            if (_lastWorldPos.X != double.MinValue && Math.Abs(x - _lastWorldPos.X) + Math.Abs(y - _lastWorldPos.Y) > 12000)
            {
                MemoryGovernor.Burst();
                World.DebugLog?.Invoke($"teleport: {Assets.MemoryReport()}");
                _clientTerrain?.PurgeFar(x, y);
                _objects?.PurgeFar(x, y);
                Assets.PurgeWorld();
                FloorFix.Clear();
                NpcModels.Purge();
                _gcRounds = 4;
                _gcAt = Time.GetTicksMsec() + 300;
            }
            _lastWorldPos = (x, y);
            _clientTerrain?.Update(x, y);
            _objects?.Update(x, y);
            // the freed nodes let go of their pictures at the frame's end, the wrappers die with the collector: collect again, three times
            if (_gcRounds > 0 && Time.GetTicksMsec() >= _gcAt)
            {
                _gcRounds--;
                _gcAt = Time.GetTicksMsec() + 1500;
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                if (_gcRounds == 0) World.DebugLog?.Invoke($"collected: {Assets.MemoryReport()}");
            }
            if (_clientTerrain is not null) _terrain.Visible = !_clientTerrain.AnyLoaded;
            if (_terrainCenter.Gx == int.MinValue || Math.Abs(Geo.GridX(x) - _terrainCenter.Gx) > TerrainRebuild || Math.Abs(Geo.GridY(y) - _terrainCenter.Gy) > TerrainRebuild)
                RequestTerrain((int)x, (int)y, (int)z);

            foreach (var o in _world.Objects.Values)
            {
                bool created = false;
                if (!_nodes.TryGetValue(o.ObjectId, out var node))
                {
                    created = true;
                    node = new Creature(o);
                    var wo = o;
                    node.LookTarget = () => HeadPoint(wo.Target, wo.ObjectId);
                    _nodes[o.ObjectId] = node;
                    AddChild(node);
                }
                var (ox, oy, oz) = World.Interpolate(o.X, o.Y, o.Z, o.DestX, o.DestY, o.DestZ, o.Moving, o.MoveStarted, o.RunSpeed);
                double groundZ = GroundZ(ox, oy, oz);
                var at = OnDrawnFloor(ToGodot(ox, oy, groundZ));
                // The server's own height of a creature is authoritative: when the geodata cell under it only has a layer far ABOVE
                // (a statue, a table, a roof: Kalinta stood 430 units under such a cell) the drawn floor lands on that upper layer, in
                // the ceiling, and the creature vanishes. Then it stands where the server put it, on the floor just below.
                if (at.Y / S - oz > 100) { at = ToGodot(ox, oy, oz) + Vector3.Down * FloorDrop; _floorBranch = "server z (geodata above)"; }
                if (created && o.Kind == ObjectKind.Npc && Math.Abs(ox - x) < 3000 && Math.Abs(oy - y) < 3000)
                    World.DebugLog?.Invoke($"npc {o.Name} server {ox:0},{oy:0},{oz:0} geodata {groundZ:0} -> drawn {at.Y / S:0} via {_floorBranch}");
                node.Position = created ? at : Smooth(node.Position, at, delta);
                ApplyCreatureRange(node, o, ox, oy, x, y, target);
                Creature.MyLevel = (int)_world.Me.Level;
                node.Refresh(o, o.ObjectId == target);
            }
            foreach (int oid in _nodes.Keys.Where(k => !_world.Objects.ContainsKey(k)).ToList())
            {
                _nodes[oid].QueueFree();
                _nodes.Remove(oid);
            }

            _targetPanel.Visible = target != 0 && _world.Objects.ContainsKey(target);
            if (_targetPanel.Visible)
            {
                UpdateTargetWindow(_world.Objects[target]);
            }

            if (_chatShown < _world.ChatRemoved) _chatShown = _world.ChatRemoved;
            if (_bellUpTo < _world.ChatRemoved) _bellUpTo = _world.ChatRemoved;
            for (; _chatShown < _world.Chat.Count + _world.ChatRemoved; _chatShown++)
            {
                var line = _world.Chat[_chatShown - _world.ChatRemoved];
                // a private message to me: a short bell "dzink" (not for my own outgoing tell)
                // (only a new line: switching a chat tab redraws the old ones and must stay a plain click)
                if (_chatShown >= _bellUpTo && line.Type == 2 && !line.Sender.StartsWith("->") && !string.Equals(line.Sender, _world.Me.Name, StringComparison.OrdinalIgnoreCase)) PlayTellBell();
                if (!ChatVisible(line.Type)) continue;
                if (line.Type == -1)
                {
                    // a system message: smaller, no sender, in gold - all of them stand out from the talk
                    _chat.AppendText($"[font_size={L2Ui.Font - 2}][color=#f5c542]{Escape(line.Text)}[/color][/font_size]\n");
                    continue;
                }
                // tell pink, party green, trade brown, clan light blue, alliance teal, shout orange, all white
                string color = line.Type switch { 1 => "#ff9a4a", 2 => "#ff7cf5", 3 => "#3cff3c", 4 => "#7fc8ff", 8 => "#c8915a", 9 => "#6fe0d0", _ => "#ffffff" };
                _chat.AppendText($"[color={color}]{Escape(line.Sender)}: {Escape(line.Text)}[/color]\n");
            }
            _bellUpTo = _world.Chat.Count + _world.ChatRemoved;
            // no FPS or coordinates on the screen (noise on a small display)
        }
        var meDrawn = OnDrawnFloor(mePos);
        if (World.DebugLog is not null && Time.GetTicksMsec() > _meLogAt)
        {
            _meLogAt = Time.GetTicksMsec() + 2000;
            if (mePos.DistanceTo(_meLogPos) > 0.2f)
                World.DebugLog($"me server {_world.Me.X},{_world.Me.Y},{_world.Me.Z} dest {_world.Me.DestX},{_world.Me.DestY},{_world.Me.DestZ} moving {_world.Me.Moving} | geodata {mePos.Y / S:0} -> drawn {meDrawn.Y / S:0} via {_floorBranch}");
            _meLogPos = mePos;
        }
        mePos = Smooth(_meNode.Position, meDrawn, delta);
        _meNode.Position = mePos;
        _meNode.Rotation = new Vector3(0, -_meYaw, 0);
        _marker.Visible = _marker.Visible && mePos.DistanceTo(_marker.Position) > 0.8f;
        if (_marker.Visible)
        {
            float pulse = 1f + 0.12f * Mathf.Sin((float)Time.GetTicksMsec() / 180f);
            _marker.Scale = new Vector3(pulse, 1, pulse);
        }
        UpdateLoading(delta);
        UpdateDialog();
        UpdateBoard();
        int teleports;
        lock (_world.Sync) teleports = _world.Teleports;
        if (teleports != _teleportsSeen)
        {
            _teleportsSeen = teleports;
            ShowLoading();
            if (_windows.TryGetValue("Dialog", out var dialogWindow)) dialogWindow.Visible = false;   // as the client after a teleport
        }
        AutoAnswerOwn();
        UpdateConfirm();
        UpdatePartyInvite();
        UpdateOtherInvite();
        UpdateMarket();
        UpdateShop();
        UpdateMultiSell();
        UpdateItemEnchant();
        if (Engine.GetFramesDrawn() % 30 == 0) UpdateSky();
        PlayActions();
        UpdateKeyboard(delta);
        // PC: L2_WATCH=<png> saves the screen every 4 s, so the game can be looked at from outside.
        if (_watchPath is not null && (_watchTimer -= delta) <= 0)
        {
            _watchTimer = 4;
            GetViewport().GetTexture().GetImage().SavePng(_watchPath);
            // and the creatures around: template, name, distance, drawn size (finding a wrong model or scale)
            var me = _meNode.GlobalPosition;
            List<string> near;
            lock (_world.Sync)
                near = _nodes.Where(kv => IsInstanceValid(kv.Value) && _world.Objects.ContainsKey(kv.Key)).OrderBy(kv => kv.Value.GlobalPosition.DistanceTo(me)).Take(25)
                    .Select(kv => $"{_world.Objects[kv.Key].Template - 1000000}	{_world.Objects[kv.Key].Name}	{kv.Value.GlobalPosition.DistanceTo(me):0.0}	{_world.Objects[kv.Key].CollisionHeight:0.0}").ToList();
            System.IO.File.WriteAllLines(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_watchPath)!, "near.txt"), near);
        }

        if (Math.Abs(_distance - GameSettings.CameraDistance) > 0.01f || Math.Abs(_pitch - GameSettings.CameraPitch) > 0.005f)
        {
            // the zoom and angle the player left are kept for the next session
            GameSettings.CameraDistance = _distance;
            GameSettings.CameraPitch = _pitch;
            GameSettings.MarkDirty();
        }
        GameSettings.Flush();
        var offset = new Vector3(Mathf.Sin(_yaw) * Mathf.Cos(_pitch), Mathf.Sin(_pitch), Mathf.Cos(_yaw) * Mathf.Cos(_pitch)) * _distance;
        var focus = mePos + Vector3.Up * 1.5f;
        if (_ortho > 0)
        {
            // desktop check: straight down, orthographic, north (-L2 y = -Godot z) up
            _camera.Projection = Camera3D.ProjectionType.Orthogonal;
            _camera.Size = _ortho;
            _camera.Position = mePos + Vector3.Up * 300;
            _camera.LookAt(mePos, Vector3.Forward);
            return;
        }
        // Keep the camera in front of walls and floors (terrain, dungeon BSP): pull it in to the first hit.
        // Five rays (the middle one and four around the camera's lens): a wall beside the camera or a thin one the middle ray
        // slips past must not be cut through by the lens (the picture of the wall's inside) when the camera turns.
        var space = GetWorld3D().DirectSpaceState;
        var dir = offset.Normalized();
        var side = dir.Cross(Vector3.Up).Normalized();
        var up = side.Cross(dir).Normalized();
        float nearest = offset.Length();
        foreach (var shift in new[] { Vector3.Zero, side * 0.7f, -side * 0.7f, up * 0.5f, -up * 0.5f })
        {
            var hit = space.IntersectRay(PhysicsRayQueryParameters3D.Create(focus, focus + offset + shift, 9));
            if (hit.Count > 0) nearest = Math.Min(nearest, focus.DistanceTo(hit["position"].AsVector3()));
        }
        if (nearest < offset.Length()) offset = dir * Math.Max(1.2f, nearest - 0.9f);
        _camera.Position = focus + offset;
        _camera.LookAt(focus, Vector3.Up);

        if (_noticeTime > 0)
        {
            _noticeTime -= delta;
            if (_noticeTime <= 0) _notice.Text = "";
        }
    }

    private void AttachMeModel(PackedScene? scene)
    {
        if (scene is null) return;
        // hide the placeholder body only: the hero glow and state effects may already hang on me
        foreach (var child in _meNode.GetChildren())
            if (child is Node3D n && n is not FxRoot && n.Name != "abnormal") n.Visible = false;
        var model = scene.Instantiate<Node3D>();
        model.Rotation = new Vector3(0, Mathf.Pi, 0);
        _meNode.AddChild(model);
        _meModel = model;
        _meDressed = "";
        _meAnimator = new ModelAnimator(model);
        var look = HeadLook.Attach(model, _meNode);
        if (look is not null) look.Target = () => HeadPoint(_world.Me.Target, _world.Me.ObjectId);
    }

    /// <summary>Head height of a creature or me, for heads turning toward their targets.</summary>
    private Vector3? HeadPoint(int oid, int self)
    {
        if (oid == 0 || oid == self) return null;
        if (oid == _world.Me.ObjectId) return _meNode.GlobalPosition + Vector3.Up * 2.6f;
        if (_nodes.TryGetValue(oid, out var n) && IsInstanceValid(n)) return n.GlobalPosition + Vector3.Up * n.BodyHeight * 0.9f;
        return null;
    }

    /// <summary>Turns the caster toward its target for an attack or a skill, as the client does.</summary>
    private void FaceTarget(int actor, Node3D? caster, Node3D? target, double seconds)
    {
        if (caster is null || target is null || caster == target) return;
        var d = target.GlobalPosition - caster.GlobalPosition;
        if (d.X * d.X + d.Z * d.Z < 1e-4f) return;
        float yaw = Mathf.Atan2(d.Z, d.X);
        if (actor == _world.Me.ObjectId) _meYaw = yaw;
        else if (caster is Creature c) c.FaceYaw(yaw, Math.Max(seconds, 0.6) + 1.5);
    }

    /// <summary>The server places creatures by its geodata; draw them on the client's floor (terrain or level BSP)
    /// found just below or above that point, as the original client does.</summary>
    private Vector3 OnDrawnFloor(Vector3 p)
    {
        // The scanned table of drawn floors first (tools/dat/floor_scan.py): stairs, ramps and floors the terrain would hide.
        if (_geo is not null && FloorFix.Lookup(_geo, p.X / S, p.Z / S, (int)(p.Y / S)) is { } drawn)
        {
            _floorBranch = "table";
            return new Vector3(p.X, drawn * S, p.Z);
        }
        var space = GetWorld3D().DirectSpaceState;
        // low static meshes (stairs, floor slabs, layer 2): only the surface at most 8 Unreal units above the server's ground,
        // so plinths and ledges higher than that are not climbed
        var hit = space.IntersectRay(PhysicsRayQueryParameters3D.Create(p + Vector3.Up * 0.5f, p + Vector3.Down * 4f, 4));
        if (hit.Count > 0) { _floorBranch = "stairs"; return hit["position"].AsVector3(); }
        hit = space.IntersectRay(PhysicsRayQueryParameters3D.Create(p + Vector3.Up * 2.5f, p + Vector3.Down * 4f, 1));
        if (hit.Count > 0) { _floorBranch = "terrain/bsp ray"; return hit["position"].AsVector3(); }
        // The server's ground is up to 12 units (about 190 Unreal units) above the drawn terrain on open ground (the GoD
        // map and the server's geodata differ: the dark elf zone, mountain roads): such a creature hung in the air. On a
        // single-layer cell (no building floors over it) it is put on the drawn ground below it.
        if (_geo is not null && SingleLayer(p))
        {
            hit = space.IntersectRay(PhysicsRayQueryParameters3D.Create(p + Vector3.Up * 2.5f, p + Vector3.Down * 12f, 1));
            if (hit.Count > 0) { _floorBranch = "single-layer ray"; return hit["position"].AsVector3(); }
        }
        _floorBranch = "drop 32";
        // No drawn ground with a collision under it (floors of buildings are static meshes): the server's ground is a
        // constant 32 Unreal units (2 units) above the client's drawn floors - measured on the dark elf start building:
        // geodata -4224, floors -4256 / -4259 - so the creature stands that much lower, on the floor, not above it.
        return p + Vector3.Down * FloorDrop;
    }

    private string _floorBranch = "";
    private ulong _meLogAt;
    private Vector3 _meLogPos;
    private const float FloorDrop = 32f * S;

    private bool SingleLayer(Vector3 p)
    {
        int gx = Geo.GridX(p.X / S), gy = Geo.GridY(p.Z / S);
        return _geo!.Zone(gx, gy)?.LayerCount(gx, gy) == 1;
    }

    private static Dictionary<int, (int Magic, double Hit, string Ani, int Kind)>? _skillAnims;

    /// <summary>Skillgrp of the client (assets/icons/skillanims.tsv): magic, hit time, animation code, kind (2 buff,
    /// 3 debuff).</summary>
    private static void LoadSkillAnims()
    {
        if (_skillAnims is not null) return;
        _skillAnims = new();
        void Load(string path)
        {
            if (!System.IO.File.Exists(path)) return;
            foreach (var l in System.IO.File.ReadLines(path))
            {
                var p = l.Split('\t');
                if (p.Length >= 4 && int.TryParse(p[0], out int sid))
                    _skillAnims[sid] = (int.Parse(p[1]), double.Parse(p[3], System.Globalization.CultureInfo.InvariantCulture), p.Length > 4 ? p[4] : "", p.Length > 5 && int.TryParse(p[5], out int k) ? k : 0);
            }
        }
        Load(Assets.PathOf("icons/skillanims.tsv"));
        if (_skillAnims.Count == 0) Load(Assets.Localized("icons/skillanims.tsv"));
        World.DebugLog?.Invoke($"skillanims loaded={_skillAnims.Count}");
    }

    /// <summary>A harmful effect (the client's Skillgrp kind 3): shown on the debuff row.</summary>
    public static bool IsDebuff(int skill)
    {
        LoadSkillAnims();
        return _skillAnims!.TryGetValue(skill, out var a) && a.Kind == 3;
    }

    /// <summary>A buff (the client's Skillgrp kind 2).</summary>
    public static bool IsBuff(int skill)
    {
        LoadSkillAnims();
        return _skillAnims!.TryGetValue(skill, out var a) && a.Kind == 2;
    }
    private static Dictionary<long, string>? _mobSkillAnims;

    private static string? MobSkillAnim(int npc, int skill)
    {
        if (_mobSkillAnims is null)
        {
            _mobSkillAnims = new();
            string path = Assets.PathOf("npc/skillanims.tsv");
            if (System.IO.File.Exists(path))
                foreach (var l in System.IO.File.ReadLines(path))
                {
                    var p = l.Split('	');
                    if (p.Length >= 3 && int.TryParse(p[0], out int n) && int.TryParse(p[1], out int s)) _mobSkillAnims[(long)n << 32 | (uint)s] = p[2].ToLowerInvariant();
                }
        }
        return _mobSkillAnims.TryGetValue((long)npc << 32 | (uint)skill, out var a) ? a : null;
    }
    private static readonly Dictionary<int, string> SocialAnims = new()
    {
        [3] = "social_victory", [5] = "social_no", [6] = "social_yes", [7] = "social_nod", [8] = "social_unaware",
        [9] = "social_waiting", [10] = "social_laugh", [11] = "social_clap", [12] = "social_dance",
    };

    /// <summary>Attack, skill and social animations from the server events (Attack, MagicSkillUse, SocialAction).</summary>
    /// <summary>The drawn position follows the server's one smoothly (a new move, a correction or a creature running
    /// round us no longer jumps): it closes most of the gap within ~0.15 s; a big gap (teleport, appearing) jumps.</summary>
    private static Vector3 Smooth(Vector3 drawn, Vector3 target, double delta)
    {
        if (drawn.DistanceTo(target) > 25f || drawn == Vector3.Zero) return target;
        return drawn.Lerp(target, 1f - Mathf.Exp(-16f * (float)delta));
    }

    /// <summary>When each creature attacked last (seconds): the swing of the next hit fits the interval.</summary>
    private readonly Dictionary<int, double> _lastAttack = new();

    private static readonly Dictionary<int, bool> SummonSkills = new();
    private static readonly Dictionary<int, bool> ShotSkills = new();
    /// <summary>Skills of shot items (Soulshot / Spirit, of the beast too): known ids, else by the client's skill name.</summary>
    private static bool IsShotSkill(int skill)
    {
        if (SoulShots.Contains(skill) || SpiritShots.Contains(skill)) return true;
        if (ShotSkills.TryGetValue(skill, out bool known)) return known;
        string name = SkillInfo(skill, 1).Name;
        return ShotSkills[skill] = name.Contains("Soulshot") || name.Contains("Spiritshot") || name.Contains("Shot", StringComparison.OrdinalIgnoreCase);
    }
    private static bool IsSpiritShot(int skill) => SpiritShots.Contains(skill) || SkillInfo(skill, 1).Name.Contains("Spirit") || SkillInfo(skill, 1).Name.Contains("Spirit", StringComparison.OrdinalIgnoreCase);

    private static bool IsSummonSkill(int skill)
    {
        if (SummonSkills.TryGetValue(skill, out bool known)) return known;
        string name = SkillInfo(skill, 1).Name;
        return SummonSkills[skill] = name.StartsWith("Призыв") || name.StartsWith("Summon") || name.StartsWith("Challenge") || name.StartsWith("Summon");
    }

    private static Dictionary<(int, int), float>? _reuse;

    /// <summary>The cooldown on the shortcut bar after my skill: the server's value if it sent one (MagicSkillUse reuse
    /// delay, SkillCoolTime), else the client's own Skillgrp reuse of the skill's level (icons/skillreuse.tsv).</summary>
    private void StartCooldown(int skill)
    {
        lock (_world.Sync)
        {
            if (_world.SkillReady.TryGetValue(skill, out var ready) && ready > DateTime.Now.AddMilliseconds(300)) return;
            if (_reuse is null)
            {
                _reuse = new();
                string path = Assets.PathOf("icons/skillreuse.tsv");
                if (System.IO.File.Exists(path))
                    foreach (var line in System.IO.File.ReadLines(path))
                    {
                        var p = line.Split('	');
                        if (p.Length >= 3 && int.TryParse(p[0], out int id) && int.TryParse(p[1], out int lv)
                            && float.TryParse(p[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sec)) _reuse[(id, lv)] = sec;
                    }
            }
            int level = _world.Skills.TryGetValue(skill, out int l) ? l : 1;
            if (_reuse.TryGetValue((skill, level), out float reuse) || _reuse.TryGetValue((skill, 1), out reuse))
                _world.SkillReady[skill] = DateTime.Now.AddSeconds(reuse);
        }
    }

    private int _petSeen;
    private Node3D? _meDeathBeam;
    private double _castUntil;
    /// <summary>My skill is being cast (MagicSkillUse of mine, its hit time): no moving until it is done.</summary>
    private bool Casting => Time.GetTicksMsec() / 1000.0 < _castUntil;
    private double _summonCastUntil;

    private void PlayActions()
    {
        // my summon has just arrived after my summon skill: the client's summon effect on it (not when it was
        // already there at login or when a buff resends its info)
        int pet;
        lock (_world.Sync) pet = _world.MyPet;
        if (pet != _petSeen && (pet == 0 || _nodes.ContainsKey(pet)))
        {
            if (pet != 0 && Time.GetTicksMsec() / 1000.0 < _summonCastUntil) FxPlayer.Spawn("su_summon_a_ta", _nodes[pet], 1f, 0, false, 0.05f);
            _petSeen = pet;
        }
        List<(int Actor, int Skill, int HitMs, int Social, int Target)> events;
        List<(int Actor, int Skill, int[] Targets)>? launched = null;
        int me;
        lock (_world.Sync)
        {
            if (_world.Hits.Count > 0)
            {
                // the client's hit on the target as the swing lands: with a soulshot the same flash as on the player
                // when the shot fires (it_soul_shot_d_ca); without one the hit effect every NPC has in Npcgrp
                // (LineageEffect.p_u002_a: sparks, spark cone, a small wave)
                foreach (var (attacker, targetId, ss) in _world.Hits)
                {
                    Node3D? host = targetId == _world.Me.ObjectId ? _meNode : _nodes.TryGetValue(targetId, out var hn) ? hn : null;
                    if (host is null) continue;
                    double interval = _lastAttack.TryGetValue(attacker, out double prev) ? Time.GetTicksMsec() / 1000.0 - prev : 0.6;
                    double delay = Math.Clamp(interval * 0.45, 0.15, 0.45);
                    float mid = host is Creature hc ? hc.BodyHeight * 0.55f : 1.2f;
                    string effect = ss ? "ss_hit" : "p_u002_a";   // ss_hit: assets/fx/ss_hit.json, built from it_soul_shot_d_ca + d_smash_ss dust
                    // the soulshot flash grows with the creature, reaching past its outline
                    float size = ss ? Math.Clamp((host is Creature hs ? hs.BodyHeight : 2f) / 2.6f, 0.9f, 2.4f) : 1f;
                    GetTree().CreateTimer(delay).Timeout += () => { if (IsInstanceValid(host)) FxPlayer.Spawn(effect, host, size, 0, false, mid); };
                }
                _world.Hits.Clear();
            }
            if (_world.Launched.Count > 0)
            {
                launched = new(_world.Launched);
                _world.Launched.Clear();
            }
            if (_world.Actions.Count == 0) { if (launched is not null) PlayLaunched(launched, _world.Me.ObjectId); return; }
            events = new(_world.Actions);
            _world.Actions.Clear();
            me = _world.Me.ObjectId;
        }
        LoadSkillAnims();
        foreach (var (actor, skill, hitMs, social, targetId) in events)
        {
            if (skill > 0) _useTarget[(actor, skill)] = targetId;
            ActionSounds(actor, skill, hitMs, social, targetId);
            Node3D? caster = actor == me ? _meNode : _nodes.TryGetValue(actor, out var cn0) ? cn0 : null;
            Node3D? target = targetId == me ? _meNode : _nodes.TryGetValue(targetId, out var tn0) ? tn0 : null;
            if (social == 0) FaceTarget(actor, caster, target, hitMs / 1000.0);
            if (social == 2122 && caster is not null)   // level up
            {
                // the client's level up (LineageEffect.z_level_up) plays on the floor under the feet, not at the belt
                if (FxPlayer.Spawn("z_level_up", caster, 1f, 0, false, 0.05f) is FxRoot lvl) lvl.Follow = true;
                Audio.Instance?.PlayAt("skillsound.levelup", caster.GlobalPosition, caster);
                continue;
            }
            if (skill > 0 && IsShotSkill(skill))
            {
                // a shot fired (soul / spirit / the beast's shots of a summon): its flash on the one it powers - the
                // summon for beast shots (the master "casts" them on it with every hit) - and no body motion at all
                // (it is not an attack: the master stood swinging while the golem fought)
                var shotHost = target ?? caster;
                if (shotHost is not null)
                {
                    float sm = shotHost is Creature sc ? sc.BodyHeight * 0.5f : 1.5f;
                    FxPlayer.Spawn(IsSpiritShot(skill) ? "it_spirit_shot_d_ca" : "it_soul_shot_d_ca", shotHost, 1f, 0, false, sm);
                }
                continue;
            }
            if (skill > 0 && actor == me && hitMs > 0) _castUntil = Time.GetTicksMsec() / 1000.0 + Math.Min(hitMs, 20000) / 1000.0;
            if (skill > 0 && actor == me) StartCooldown(skill);
            if (skill > 0)
            {
                // the client's skill effects (LineageSkillEffect.u): on the caster at once, on the target at the hit
                var effects = FxPlayer.SkillEffects(skill);
                // summon skills have no effect of their own in the client tables: the general summon circle on the
                // caster for the cast (LineageEffect.su_summon_a_ca); the summoned one gets su_summon_a_ta on arrival
                if (IsSummonSkill(skill))
                {
                    if (effects.Count == 0) effects = new() { ("su_summon_a_ca", false, 1f, 0f) };
                    if (actor == me) _summonCastUntil = Time.GetTicksMsec() / 1000.0 + hitMs / 1000.0 + 5;
                }
                if (effects.Count == 0 && SoulShots.Contains(skill)) effects = new() { ("it_soul_shot_d_ca", false, 1f, 0f) };
                if (effects.Count == 0 && SpiritShots.Contains(skill)) effects = new() { ("it_spirit_shot_d_ca", false, 1f, 0f) };
                foreach (var (effect, onTarget, fxScale, offZ) in effects)
                {
                    var host = onTarget ? target ?? caster : caster;
                    if (host is null) continue;
                    float mid = host is Creature hc ? hc.BodyHeight * 0.5f : 1.5f;
                    // the circles of escape / teleport scrolls stand on the ground under the feet, as in the client
                    if (effect.StartsWith("it_scroll_of_escape") || effect.StartsWith("e_u100_teleport")) mid = 0.05f;
                    if (onTarget && hitMs > 0)
                    {
                        var t = GetTree().CreateTimer(Math.Min(hitMs, 6000) / 1000.0);
                        t.Timeout += () => FollowIfBuff(FxPlayer.Spawn(effect, host, fxScale, offZ, false, mid), skill);
                    }
                    else FollowIfBuff(FxPlayer.Spawn(effect, host, fxScale, offZ, false, mid, onTarget ? 0 : Math.Max(0.4f, hitMs / 1000f)), skill);
                }
                // a bleeding blow (Sting, Bleed): the blood burst on the target at the hit, then the bleeding cloud for the
                // 20 s of the wound (the server's Abnormal bleeding bit shows it too; this keeps it when that bit is not sent)
                if (BleedSkills.Contains(skill) && target is not null)
                {
                    var bleedHost = target;
                    var bt = GetTree().CreateTimer(Math.Min(Math.Max(hitMs, 100), 6000) / 1000.0);
                    bt.Timeout += () =>
                    {
                        if (!IsInstanceValid(bleedHost)) return;
                        float bm = bleedHost is Creature bc ? bc.BodyHeight * 0.5f : 1.5f;
                        FxPlayer.Spawn("z_bleed_hit", bleedHost, 1f, 0, false, bm);
                        if (bleedHost is Creature bc2) bc2.BleedUntil = Time.GetTicksMsec() + 20000;
                    };
                }
                if (SoulShots.Contains(skill) || SpiritShots.Contains(skill)) continue;
            }
            string prefix;
            double seconds = 0;
            if (social > 0)
            {
                if (!SocialAnims.TryGetValue(social, out prefix!)) continue;
            }
            else if (skill == 0)
            {
                prefix = "atk01";
                // a series of hits: each swing takes the time between this actor's attacks, so every hit has its
                // swing (a longer animation would swallow the next hit)
                double now = Time.GetTicksMsec() / 1000.0;
                if (_lastAttack.TryGetValue(actor, out double prev) && now - prev is > 0.2 and < 2.5) seconds = (now - prev) * 0.95;
                _lastAttack[actor] = now;
            }
            else
            {
                seconds = hitMs / 1000.0;
                _skillAnims.TryGetValue(skill, out var info);
                string aniCode = info.Ani ?? "";
                // Magic>0, or Skillgrp kind 1 (active magic) / 2 (buff): cast, not the weapon swing.
                // Without the table (missing assets), long hit times still cast so buffs/heals do not look like bow shots.
                bool magic = info.Magic > 0 || info.Kind is 1 or 2
                    || (aniCode.Length == 0 && hitMs >= 900 && FxPlayer.SkillEffects(skill).Count > 0);
                int npcTemplate;
                lock (_world.Sync) npcTemplate = _world.Objects.TryGetValue(actor, out var ao) && ao.Kind == ObjectKind.Npc ? ao.Template - 1000000 : 0;
                if (npcTemplate > 0)
                {
                    // monsters and NPC: the animation the client assigns to this NPC's skill (MobSkillAnimgrp)
                    string seq = MobSkillAnim(npcTemplate, skill) ?? (magic ? "magic" : "spatk01");
                    if (_nodes.TryGetValue(actor, out var nnode)) nnode.PlayAction(seq, seconds);
                    continue;
                }
                if (magic)
                {
                    // the client's cast: a loop for the cast time, then the release of the skill's animation code
                    // (Skillgrp ani_char: A no target / party buffs, E thrown missiles, others aimed at the target)
                    string loop = seconds < 1.2 ? "castshort" : seconds < 2.5 ? "castmid" : "castlong";
                    string release = aniCode.StartsWith("A", StringComparison.OrdinalIgnoreCase) ? "magicnotarget"
                        : aniCode.StartsWith("E", StringComparison.OrdinalIgnoreCase) ? "magicthrow" : "magicshot";
                    if (actor == me) _meAnimator?.PlayCast(loop, seconds, release);
                    else if (_nodes.TryGetValue(actor, out var cnode)) cnode.PlayCast(loop, seconds, release);
                    continue;
                }
                prefix = "spatk@" + aniCode;   // the animator turns the skill's letter into the weapon's clip
            }
            if (actor == me) _meAnimator?.PlayOnce(prefix, seconds);
            else if (_nodes.TryGetValue(actor, out var node)) node.PlayAction(prefix, seconds);
        }
        if (launched is not null) PlayLaunched(launched, me);
    }

    /// <summary>The skill's target as MagicSkillUse named it (its target effect is played at the hit time there).</summary>
    private readonly Dictionary<(int Actor, int Skill), int> _useTarget = new();

    /// <summary>A skill that took more than its one target (a party buff of an overlord / warcryer: the whole party; the
    /// clan buffs: party and clan members around): the skill's target effect on every one of them as it lands, as the
    /// client shows it. MagicSkillUse's own target already gets it at the hit time.</summary>
    private void PlayLaunched(List<(int Actor, int Skill, int[] Targets)> launched, int me)
    {
        foreach (var (actor, skill, targets) in launched)
        {
            if (targets.Length == 0 || IsShotSkill(skill)) continue;
            int main = _useTarget.TryGetValue((actor, skill), out int t) ? t : actor;
            var effects = FxPlayer.SkillEffects(skill).Where(e => e.OnTarget).ToList();
            if (effects.Count == 0) continue;
            foreach (int oid in targets)
            {
                if (oid == main) continue;
                Node3D? host = oid == me ? _meNode : _nodes.TryGetValue(oid, out var n) ? n : null;
                if (host is null) continue;
                float mid = host is Creature hc ? hc.BodyHeight * 0.5f : 1.5f;
                foreach (var (effect, _, fxScale, offZ) in effects) FollowIfBuff(FxPlayer.Spawn(effect, host, fxScale, offZ, false, mid), skill);
            }
        }
    }

    /// <summary>The effect of a buff (a dance, a song, a blessing) stays with the one it is on: its particles move with him instead of
    /// staying where they were born (the client's emitters are independent of the actor by default).</summary>
    private static void FollowIfBuff(Node3D? fx, int skill)
    {
        if (fx is FxRoot root && IsBuff(skill)) root.Follow = true;
    }

    /// <summary>Skills that leave a bleeding wound: Sting (223), Bleed (3005).</summary>
    private static readonly HashSet<int> BleedSkills = new() { 223, 3005 };

    /// <summary>Quality profiles: creatures farther than the chosen distance are not drawn and do not animate (their model, effects
    /// and animation cost nothing); the target, my summon, my party and whoever attacks me always stay. Players and NPC only: drops and
    /// everything else are cheap.</summary>
    private void ApplyCreatureRange(Creature node, WorldObject o, double ox, double oy, double mx, double my, int target)
    {
        if (o.Kind is not (ObjectKind.Npc or ObjectKind.Player) || o.ObjectId == _world.Me.ObjectId) return;
        float radius = GameSettings.CreatureRadius[Math.Clamp(GameSettings.CreatureRange, 0, GameSettings.CreatureRadius.Length - 1)];
        bool far = false;
        if (radius > 0)
        {
            double dx = ox - mx, dy = oy - my, limit = node.Visible ? radius * 1.1 : radius;   // a margin: no flicker on the border
            far = dx * dx + dy * dy > limit * limit
                && o.ObjectId != target && o.ObjectId != _world.MyPet && o.Target != _world.Me.ObjectId && !_world.Party.ContainsKey(o.ObjectId);
        }
        if (far == !node.Visible) return;
        node.Visible = !far;
        node.ProcessMode = far ? Node.ProcessModeEnum.Disabled : Node.ProcessModeEnum.Inherit;
    }

    private bool _meHeroShown;
    private string _meStatesShown = "";
    private Node3D? _meStates;
    private Node3D? _meHero;

    private PlayerLook.Appearance MyLook()
    {
        int V(string k) => (int)(L2Net.Protocol.AsLong(_world.MeInfo.GetValueOrDefault(k)) ?? 0);
        return new PlayerLook.Appearance(V("Hair style"), V("Hair color"), V("Face"));
    }

    private int MyWeaponEnchant()
    {
        foreach (var (oid, row) in _world.ItemRows)
            if (_world.Inventory.TryGetValue(oid, out var it) && it.Equipped && ((L2Net.Protocol.AsLong(row.GetValueOrDefault("Body part")) ?? 0) & (0x80 | 0x4000)) != 0)
                return (int)(L2Net.Protocol.AsLong(row.GetValueOrDefault("Enchant")) ?? 0);
        return 0;
    }

    /// <summary>Body part mask and enchant of everything I wear (for the armor set glow).</summary>
    private (long BodyPart, int Enchant)[] MyWornParts() =>
        _world.ItemRows.Where(kv => _world.Inventory.TryGetValue(kv.Key, out var it) && it.Equipped)
            .Select(kv => (L2Net.Protocol.AsLong(kv.Value.GetValueOrDefault("Body part")) ?? 0, (int)(L2Net.Protocol.AsLong(kv.Value.GetValueOrDefault("Enchant")) ?? 0)))
            .ToArray();

    private int _teleportsSeen;

    private static readonly HashSet<int> SoulShots = new() { 2039, 2150, 2151, 2152, 2153, 2154, 22036, 22037, 22038, 22039, 22040 };
    private static readonly HashSet<int> SpiritShots = new() { 2047, 2155, 2156, 2157, 2158, 2159, 2061, 2160, 2161, 2162, 2163, 2164, 22041, 22042, 22043, 22044, 22045 };

    /// <summary>A short burst at a creature: soulshot (gold) / spiritshot (blue) flare with the client's ring texture.</summary>
    private void Burst(Node3D at, Color color, float size, float height)
    {
        var tex = Assets.LoadTexture("ui/fx_m_t0152.png");
        var mat = new StandardMaterial3D
        {
            AlbedoTexture = tex, AlbedoColor = color, BlendMode = BaseMaterial3D.BlendModeEnum.Add, Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled, CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };
        var q = new MeshInstance3D { Mesh = new QuadMesh { Size = new Vector2(size, size) }, MaterialOverride = mat, Position = Vector3.Up * height };
        at.AddChild(q);
        var tw = q.CreateTween();
        tw.TweenProperty(q, "scale", Vector3.One * 2.2f, 0.45);
        tw.Parallel().TweenProperty(mat, "albedo_color:a", 0f, 0.45);
        tw.TweenCallback(Callable.From(q.QueueFree));
    }

    private static string Escape(string text) => text.Replace("[", "[lb]");

    private static void SetBar(ProgressBar bar, long value, long max)
    {
        bar.MaxValue = Math.Max(1, max);
        bar.Value = Math.Clamp(value, 0, Math.Max(1, max));
    }

    /// <summary>The colour of a player's name: karma (chaotic) red, the more karma the darker; a PvP flag pink; when the flag
    /// is about to end (state 2) it blinks between pink and white, faster and faster until it is white.</summary>
    public static Color PvpColor(int flag, int karma, DateTime blinkSince)
    {
        if (karma > 0)
        {
            float t = Mathf.Clamp(Mathf.Log(Math.Max(karma, 1)) / Mathf.Log(10f) / 5.5f, 0f, 1f);
            return new Color(1f, 0.35f, 0.3f).Lerp(new Color(0.6f, 0f, 0.1f), t);
        }
        var pink = new Color(1f, 0.5f, 0.8f);
        if (flag == 1) return pink;
        if (flag != 2) return Colors.White;
        double s = Math.Max(0, (DateTime.UtcNow - blinkSince).TotalSeconds);
        // the blink frequency grows from 1 to 8 Hz over 6 seconds: the phase is its integral
        double phase = s < 6 ? 1.0 * s + (8.0 - 1.0) * s * s / 12.0 : 1.0 * 6 + 7.0 * 3.0 + 8.0 * (s - 6);
        float k = 0.5f + 0.5f * Mathf.Sin((float)(phase * Math.Tau));
        return Colors.White.Lerp(pink, k);
    }

    /// <summary>Height to draw a creature at: geodata layer near its z (the server z is the feet height already).</summary>
    /// <summary>The height to send in a move order to (x, y), "distance" units from a character at height z (geodata layer reachable by walking).</summary>
    private int ReachableZ(double x, double y, int z, double distance) => _geo is null ? z : _geo.Reachable(x, y, z, distance);

    private double GroundZ(double x, double y, double z) => _geo is null ? z : _geo.Height(x, y, (int)z);

    // ------------------------------------------------------------------ terrain
    private void RequestTerrain(int x, int y, int z)
    {
        if (_terrainBuilding) return;
        _terrainBuilding = true;
        int cgx = Geo.GridX(x), cgy = Geo.GridY(y);
        _terrainCenter = (cgx, cgy);
        var geo = _geo;
        Task.Run(() =>
        {
            var data = TerrainData.Build(geo, cgx, cgy, z, TerrainCells);
            Callable.From(() => ApplyTerrain(data)).CallDeferred();
        });
    }

    private void ApplyTerrain(TerrainData data)
    {
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = data.Vertices;
        arrays[(int)Mesh.ArrayType.Normal] = data.Normals;
        arrays[(int)Mesh.ArrayType.Color] = data.Colors;
        arrays[(int)Mesh.ArrayType.Index] = data.Indices;
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        _terrain.Mesh = mesh;
        _terrainShape.Shape = data.Faces.Length > 0 ? new ConcavePolygonShape3D { Data = data.Faces, BackfaceCollision = true } : mesh.CreateTrimeshShape();
        _terrainBuilding = false;
    }

    // ------------------------------------------------------------------ input
    public override void _UnhandledInput(InputEvent e)
    {
        // Touches that started on a window belong to the GUI.
        if (e is InputEventScreenTouch ut && _uiTouches.Contains(ut.Index))
        {
            if (!ut.Pressed) _uiTouches.Remove(ut.Index);
            return;
        }
        if (e is InputEventScreenDrag ud && _uiTouches.Contains(ud.Index)) return;
        if (e is InputEventScreenTouch touch)
        {
            if (touch.Pressed)
            {
                _touches[touch.Index] = touch.Position;
                if (_touches.Count == 1)
                {
                    _tapStart = touch.Position;
                    _tapMoved = false;
                }
                else if (_touches.Count == 2)
                {
                    var p = _touches.Values.ToArray();
                    _pinchStart = p[0].DistanceTo(p[1]) / _distance;
                    _tapMoved = true;
                    TrackSwipe(true);
                }
            }
            else
            {
                if (_touches.Count == 2) TrackSwipe(false);
                _touches.Remove(touch.Index);
                if (_touches.Count == 0 && !_tapMoved) Tap(touch.Position);
            }
        }
        else if (e is InputEventScreenDrag drag)
        {
            _touches[drag.Index] = drag.Position;
            if (_touches.Count == 1)
            {
                if (drag.Position.DistanceTo(_tapStart) > 18) _tapMoved = true;
                if (_tapMoved)
                {
                    _yaw -= drag.Relative.X * 0.008f * GameSettings.CameraSpeed;
                    _pitch = Mathf.Clamp(_pitch + drag.Relative.Y * 0.006f * GameSettings.CameraSpeed, 0.12f, 1.45f);
                }
            }
            else if (_touches.Count == 2 && _pinchStart > 0)
            {
                var p = _touches.Values.ToArray();
                _distance = Mathf.Clamp(p[0].DistanceTo(p[1]) / _pinchStart, 6f, 90f);
            }
        }
        else if (e is InputEventMouseButton wheel && wheel.Pressed)
        {
            if (wheel.ButtonIndex == MouseButton.WheelUp) _distance = Mathf.Max(6f, _distance * 0.9f);
            if (wheel.ButtonIndex == MouseButton.WheelDown) _distance = Mathf.Min(90f, _distance * 1.1f);
        }
    }

    public override void _Notification(int what)
    {
        // leaving or going to the background (Android): save what is pending
        if (what is (int)NotificationWMCloseRequest or (int)NotificationApplicationPaused or (int)NotificationExitTree or (int)NotificationApplicationFocusOut)
            GameSettings.Flush(true);
    }

    private void Tap(Vector2 screen)
    {
        // A creature near the tap (screen distance), else the ground.
        Creature? best = null;
        float bestDistance = 70f * GetViewport().GetVisibleRect().Size.Y / 720f;
        foreach (var node in _nodes.Values)
        {
            var head = node.Position + Vector3.Up * node.BodyHeight * 0.5f;
            if (_camera.IsPositionBehind(head)) continue;
            float d = _camera.UnprojectPosition(head).DistanceTo(screen);
            if (d < bestDistance)
            {
                bestDistance = d;
                best = node;
            }
        }
        var myHead = _meNode.Position + Vector3.Up * 1.5f;
        if (!_camera.IsPositionBehind(myHead) && _camera.UnprojectPosition(myHead).DistanceTo(screen) < bestDistance)
        {
            int self;
            lock (_world.Sync) self = _world.Me.ObjectId;
            Safe(() => _client!.Action(self));
            return;
        }
        if (best is not null)
        {
            int oid = best.ObjectId;
            bool attackable, isTarget;
            lock (_world.Sync)
            {
                isTarget = _world.Me.Target == oid;
                attackable = _world.Objects.TryGetValue(oid, out var o) && (o.Attackable || o.Kind == ObjectKind.Player && o.Hostile) && !o.Dead;   // flagged and chaotic players too
            }
            if (TakeShift()) { Safe(() => _client!.Action(oid, shift: true)); return; }   // SHIFT: info / drop of the creature
            if (isTarget && (attackable || _ctrlOn)) Safe(() => _client!.Attack(oid, _ctrlOn));
            else Safe(() => _client!.Action(oid));
            return;
        }
        var from = _camera.ProjectRayOrigin(screen);
        var to = from + _camera.ProjectRayNormal(screen) * 500f;
        // The drawn floor first (terrain, dungeon BSP), the server geodata where nothing is drawn.
        // The nearer of the two: a floor of static meshes has no collision, so the ray goes through it down to the terrain far
        // below (the tap point slid along the ray, the marker sank) while the server's geodata plane lies right at the floor.
        var space = GetWorld3D().DirectSpaceState;
        var hit = space.IntersectRay(PhysicsRayQueryParameters3D.Create(from, to, 1));
        var geoHit = space.IntersectRay(PhysicsRayQueryParameters3D.Create(from, to, 2));
        bool fromGeo = false;
        if (hit.Count == 0 || geoHit.Count > 0 && from.DistanceTo(geoHit["position"].AsVector3()) < from.DistanceTo(hit["position"].AsVector3()) - 0.5f) { hit = geoHit; fromGeo = true; }
        if (hit.Count == 0) return;
        var point = hit["position"].AsVector3();
        if (Casting) return;   // my cast holds me in place until it is done
        // The marker lies where the creatures will stand: the server's ground of that spot (the geodata plane) brought to the
        // drawn floor by the same rule as them. A BSP plane under a floor of static meshes would hide it inside the floor.
        var served = GetWorld3D().DirectSpaceState.IntersectRay(PhysicsRayQueryParameters3D.Create(from, to, 2));
        _marker.Position = OnDrawnFloor(served.Count > 0 ? new Vector3(point.X, served["position"].AsVector3().Y, point.Z) : point) + Vector3.Up * 0.1f;
        _marker.Visible = true;
        // The height sent is the server's layer next to my own height, not the height of the surface the tap ray hit: inside
        // buildings that surface is the roof, and the server moved me up onto it or refused the doorway (Schuttgart temple).
        int tx = (int)(point.X / S), ty = (int)(point.Z / S), tz = (int)(point.Y / S);
        if (fromGeo) tz = (int)Math.Round(point.Y / S);   // the layer the ray met (the one the player sees: ramps, storeys)
        else if (_geo is not null)
        {
            int myZ;
            lock (_world.Sync) myZ = _world.Me.Z;
            double dd; lock (_world.Sync) dd = Math.Sqrt(Math.Pow(tx - _world.Me.X, 2) + Math.Pow(ty - _world.Me.Y, 2));
            tz = ReachableZ(tx, ty, myZ, dd);
        }
        {
            int myZl; double myXl, myYl; lock (_world.Sync) { myZl = _world.Me.Z; myXl = _world.Me.X; myYl = _world.Me.Y; }
            World.DebugLog?.Invoke($"tap -> {tx},{ty},{tz} via {(fromGeo ? "geodata plane" : "terrain/bsp")} (surface y {point.Y / S:0}); me {myXl:0},{myYl:0},{myZl}");
        }
        HuntManualMove();
        Safe(() => _client!.MoveTo(tx, ty, tz));
    }
}

/// <summary>A creature or an item: a capsule (box for items) with its name above.</summary>
public partial class Creature : Node3D
{
    private readonly Label3D _label;
    private readonly MeshInstance3D _ring;
    private readonly StandardMaterial3D _material;
    private readonly MeshInstance3D _body;
    private Node3D? _model;
    private float _drawScale = 1f;
    private Node3D? _deathBeam;
    private string _bodyName = "";
    private string _dressed = "";
    private ModelAnimator? _animator;
    private bool _dead;

    public static bool ShowNames = true;
    /// <summary>My level: the monsters' names are coloured by their level against it.</summary>
    public static int MyLevel;
    /// <summary>Has the NPC (template id) a quest for me: the glowing scroll over its head.</summary>
    public static Func<int, bool>? QuestCheck;
    /// <summary>The follow text of a creature (a character of my other window that follows someone), or null.</summary>
    public static Func<int, string?>? FollowText;
    private Label3D? _followLabel;

    /// <summary>The green "Follow To ..." text above a head.</summary>
    public static Label3D MakeFollowLabel(Node3D parent)
    {
        var l = new Label3D
        {
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, FontSize = 22, PixelSize = 0.0008f, FixedSize = true,
            OutlineSize = 6, NoDepthTest = false, Modulate = new Color(0.35f, 1f, 0.4f),
        };
        parent.AddChild(l);
        return l;
    }
    /// <summary>Is this peaceful NPC at the map pin of the current step of a quest I have taken (the one to go to and talk to next).</summary>
    public static Func<WorldObject, bool>? QuestStepCheck;
    private Node3D? _questFx;
    /// <summary>Npc ids of the monsters of the quest opened for the radar: each gets the client's pointer arrow over its head.</summary>
    public static HashSet<int>? QuestTargets;
    private Sprite3D? _huntArrow;
    private static Texture2D? _arrowTex;
    private double _questAt;
    private bool _questOn;
    public int ObjectId { get; }
    public float BodyHeight { get; private set; }

    public Creature(WorldObject o)
    {
        ObjectId = o.ObjectId;
        float radius = Math.Clamp((float)o.CollisionRadius * GameView.S, 0.3f, 6f);
        double colH = o.Kind == ObjectKind.Player && o.CollisionHeight < 16 ? 23 : o.CollisionHeight;
        BodyHeight = Math.Clamp((float)colH * 2f * GameView.S, 0.6f, 14f);
        var color = o.Kind switch
        {
            ObjectKind.Player => new Color(0.3f, 0.55f, 1f),
            ObjectKind.Item => new Color(1f, 0.85f, 0.2f),
            _ => o.Attackable ? new Color(0.85f, 0.25f, 0.2f) : new Color(0.3f, 0.8f, 0.35f),
        };
        _material = new StandardMaterial3D { AlbedoColor = color };
        _body = new MeshInstance3D
        {
            Mesh = o.Kind == ObjectKind.Item
                ? new BoxMesh { Size = new Vector3(0.6f, 0.6f, 0.6f) }
                : new CapsuleMesh { Radius = radius, Height = Math.Max(BodyHeight, radius * 2.01f) },
            MaterialOverride = _material,
            Position = Vector3.Up * (o.Kind == ObjectKind.Item ? 0.3f : BodyHeight / 2f),
        };
        AddChild(_body);
        if (o.Kind == ObjectKind.Item) BodyHeight = 0.6f;
        // dropped gear stands in a golden pillar of light with a ring and motes until it is picked up (LootGlow)
        if (o.Kind == ObjectKind.Item && LootGlow.IsGear(o.Template)) AddChild(LootGlow.Build());
        // the item's own model on the ground (GoD DropItems, weapons as themselves: assets/drops, build_drops.py)
        if (o.Kind == ObjectKind.Item && Assets.Present && DropModels.File(o.Template) is { } dropFile)
            NpcModels.GetFile(dropFile, AttachDrop);
        if (o.Kind == ObjectKind.Npc) _drawScale = NpcModels.DrawScale(o.Template - 1000000);
        if (o.Kind == ObjectKind.Npc && Assets.Present) NpcModels.Get(o.Template - 1000000, AttachModel);
        // portal keepers and teleport cubes have no mesh in the client: only a looping effect (LineageNPC.teleport_npc*: EmitterClass)
        if (o.Kind == ObjectKind.Npc && Assets.Present && FxNpcEffect(o.Template - 1000000) is { } npcFx && FxPlayer.Has(npcFx))
        {
            _body.Visible = false;
            FxPlayer.Spawn(npcFx, this, 1f, 0, loop: true, center: 0f);
        }
        if (o.Kind == ObjectKind.Player && Assets.Present)
        {
            string file = NpcModels.PcFile(o.Race, o.Sex, o.Template);
            _bodyName = System.IO.Path.GetFileNameWithoutExtension(file);
            NpcModels.GetFile(file, AttachModel);
        }
        _label = new Label3D
        {
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            FontSize = 22,
            PixelSize = 0.0008f,
            FixedSize = true,
            VisibilityRangeEnd = 50f,   // about 800 L2 units: names of the crowd far away only clutter the screen
            OutlineSize = 6,
            NoDepthTest = false,   // walls and hills hide names, as in the client
            Position = Vector3.Up * (BodyHeight + 0.7f),
        };
        AddChild(_label);
        // the title over the name (NPC: the client's table, light green; player: his title, light blue)
        _title = new Label3D
        {
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            FontSize = 22,
            PixelSize = 0.0008f,
            FixedSize = true,
            VisibilityRangeEnd = 50f,
            OutlineSize = 6,
            NoDepthTest = false,
            Position = _label.Position,
            Offset = new Vector2(0, 26),
            Visible = false,
        };
        AddChild(_title);
        // the selected creature's name gets round marks on both sides (client HeadDisplay_DF_Target_*: blue peaceful, red enemy, grey player)
        foreach (var side in new[] { -1, 1 })
        {
            var orb = new Sprite3D
            {
                Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
                PixelSize = 0.0018f,   // the round mark is a small part of its 32 px picture: twice the name's pixel and more
                FixedSize = true,   // like the name: the same size on the screen at any distance
                Shaded = false,
                DoubleSided = true,
                AlphaCut = SpriteBase3D.AlphaCutMode.Disabled,
                Transparent = true,
                NoDepthTest = false,
                Visible = false,
                Position = _label.Position,
            };
            AddChild(orb);
            if (side < 0) _orbL = orb; else _orbR = orb;
        }
        _ring = new MeshInstance3D
        {
            Mesh = new TorusMesh { InnerRadius = radius + 0.25f, OuterRadius = radius + 0.31f, Rings = 48, RingSegments = 6 },
            MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(1, 0.85f, 0.4f, 0.45f), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha },
            Position = Vector3.Up * 0.1f,
            Visible = false,
        };
        AddChild(_ring);
    }

    public void PlayAction(string prefix, double seconds) => _animator?.PlayOnce(prefix, seconds);
    public void PlayCast(string loop, double seconds, string release) => _animator?.PlayCast(loop, seconds, release);

    /// <summary>Where the head looks (its target), set by the view.</summary>
    public Func<Vector3?>? LookTarget;
    private double _faceUntil;
    private int _faceHeading = int.MinValue;
    private float _faceYaw;

    /// <summary>The turn toward the target stays until the creature moves or the server sends another heading.</summary>
    private bool FacingKept(int heading)
    {
        if (Time.GetTicksMsec() / 1000.0 < _faceUntil) { _faceHeading = heading; return true; }
        if (heading == _faceHeading) return true;
        _faceUntil = 0;
        return false;
    }

    /// <summary>Faces a direction (L2 yaw, radians) for a while: attacks and casts turn toward the target.</summary>
    public void FaceYaw(float yaw, double seconds)
    {
        _faceYaw = yaw;
        _faceUntil = Time.GetTicksMsec() / 1000.0 + seconds;
        _faceHeading = int.MinValue;
        Rotation = new Vector3(Rotation.X, -yaw, Rotation.Z);
    }

    private int _agathionShown;
    private Node3D? _agathion;
    private Node3D? _abnormal;

    /// <summary>Agathion floating at the shoulder (CharInfo Agathion: its NPC id).</summary>
    private void UpdateAgathion(int id)
    {
        if (id == _agathionShown) return;
        _agathionShown = id;
        _agathion?.QueueFree();
        _agathion = null;
        if (id <= 0) return;
        var holder = new Node3D { Position = new Vector3(-0.9f, 2.6f, 0.6f), Scale = Vector3.One * 0.8f };
        AddChild(holder);
        _agathion = holder;
        int npc = id > 1000000 ? id - 1000000 : id;
        NpcModels.Get(npc, scene =>
        {
            if (scene is null || !IsInstanceValid(holder)) return;
            var m = scene.Instantiate<Node3D>();
            m.Rotation = new Vector3(0, Mathf.Pi, 0);
            holder.AddChild(m);
            var a = new ModelAnimator(m);
            a.Update(false, false, false);
        });
        var bob = holder.CreateTween().SetLoops();
        bob.TweenProperty(holder, "position:y", 2.9f, 1.2).SetTrans(Tween.TransitionType.Sine);
        bob.TweenProperty(holder, "position:y", 2.6f, 1.2).SetTrans(Tween.TransitionType.Sine);
    }

    private bool _heroShown;
    private Node3D? _hero;

    /// <summary>The hero glow of the client (LineageEffect.e_u091_hero_a) around a hero, looping.</summary>
    public void UpdateHero(bool hero)
    {
        if (hero == _heroShown) return;
        _heroShown = hero;
        _hero?.QueueFree();
        _hero = hero ? FxPlayer.Spawn("e_u091_hero_a", this, 1f, 0, loop: true, center: BodyHeight * 0.5f) : null;
    }

    /// <summary>Visual abnormal effects of the CharInfo/NpcInfo bitmask: auras and signs over the head.</summary>
    private string _statesShown = "";

    /// <summary>Visual states of the creature with the client's own effects (AbnormalFx): Abnormal and Special masks,
    /// team circle, cursed weapon; stealth makes the model translucent.</summary>
    public ulong BleedUntil;

    public void UpdateStates(WorldObject o)
    {
        int cursedWeapon = o.Paperdoll.Length > 2 ? o.Paperdoll[2] : 0;   // right hand
        long abnormal = o.Abnormal | (BleedUntil > Time.GetTicksMsec() ? 1L : 0L);   // my bleeding blow keeps the wound on show
        string key = $"{abnormal}|{o.Special}|{o.Team}|{o.CursedLevel}|{cursedWeapon}";
        if (key == _statesShown) return;
        _statesShown = key;
        _abnormal?.QueueFree();
        _abnormal = null;
        if (_model is not null) foreach (var mi in NpcModels.FindAll<MeshInstance3D>(_model)) mi.Transparency = (o.Abnormal & 0x100000) != 0 ? 0.6f : 0f;   // stealth
        _abnormal = AbnormalFx.Build(this, BodyHeight, abnormal, o.Special, o.Team, cursedWeapon, o.CursedLevel);
    }

    /// <summary>A dropped item's model: lying on the ground (its lowest point at the feet), turned by its object id so
    /// a heap of drops does not line up, instead of the yellow box.</summary>
    private void AttachDrop(PackedScene? scene)
    {
        if (scene is null || !IsInstanceValid(this)) return;
        var model = scene.Instantiate<Node3D>();
        var holder = new Node3D { Rotation = new Vector3(0, (ObjectId % 360) * Mathf.Pi / 180f, 0) };
        holder.AddChild(model);
        AddChild(holder);
        Aabb? Box()
        {
            Aabb? box = null;
            foreach (var mi in NpcModels.FindAll<MeshInstance3D>(model))
            {
                var t = (holder.GlobalTransform.AffineInverse() * mi.GlobalTransform) * mi.GetAabb();
                box = box is { } bb ? bb.Merge(t) : t;
            }
            return box;
        }
        // a thing standing upright (a blade, a staff part) is laid down: things on the ground lie
        if (Box() is { } up && up.Size.Y > Math.Max(up.Size.X, up.Size.Z) * 1.2f) model.Rotation = new Vector3(0, 0, Mathf.Pi / 2);
        if (Box() is { } bx) model.Position -= new Vector3(bx.GetCenter().X, bx.Position.Y - 0.02f, bx.GetCenter().Z);
        _body.Visible = false;
    }

    private static Dictionary<int, string>? _fxNpcs;

    /// <summary>The effect of an NPC that is only an effect (assets/npc/fxnpc.tsv: npc id, effect class), else null.</summary>
    private static string? FxNpcEffect(int npc)
    {
        if (_fxNpcs is null)
        {
            _fxNpcs = new();
            string path = Assets.PathOf("npc/fxnpc.tsv");
            if (System.IO.File.Exists(path))
                foreach (var l in System.IO.File.ReadLines(path))
                {
                    var p = l.Split('	');
                    if (p.Length >= 2 && int.TryParse(p[0], out int id)) _fxNpcs[id] = p[1].Trim();
                }
        }
        return _fxNpcs.GetValueOrDefault(npc);
    }

    private void AttachModel(PackedScene? scene)
    {
        if (scene is null || !IsInstanceValid(this)) return;
        _model = scene.Instantiate<Node3D>();
        _model.Rotation = new Vector3(0, Mathf.Pi, 0);   // the models face -X after their RotOrigin; the creature faces +X
        _model.Scale *= _drawScale;   // the NPC class's DrawScale (giant_wild_hog 0.5 on a shared mesh)
        AddChild(_model);
        _animator = new ModelAnimator(_model);
        var look = HeadLook.Attach(_model, this);
        if (look is not null) look.Target = () => LookTarget?.Invoke();
        _body.Visible = false;
        if (_dead) RotationDegrees = new Vector3(0, RotationDegrees.Y, 0);
        // Place the nameplate above the real mesh top (collision height alone was wrong after bad float decode).
        float top = 0;
        foreach (var mi in NpcModels.FindAll<MeshInstance3D>(_model))
        {
            var aabb = mi.GetAabb();
            float y = mi.Position.Y + aabb.Position.Y + aabb.Size.Y;
            if (y > top) top = y;
        }
        if (top > 0.5f)
        {
            BodyHeight = Math.Max(BodyHeight, top);
            _label.Position = Vector3.Up * (BodyHeight + 0.35f);
            if (_title is not null) _title.Position = _label.Position;
        }
    }

    public static Node3D MakeBody(Color color, float radius, float height)
    {
        var node = new Node3D();
        node.AddChild(new MeshInstance3D
        {
            Mesh = new CapsuleMesh { Radius = radius, Height = height },
            MaterialOverride = new StandardMaterial3D { AlbedoColor = color },
            Position = Vector3.Up * height / 2f,
        });
        return node;
    }

    private Label3D? _storeLabel;
    private Sprite3D? _orbL, _orbR;
    private Label3D? _title;
    private string _orbName = "", _orbKind = "";

    private void UpdateTitle(WorldObject o, bool isTarget)
    {
        if (_title is null) return;
        string title = o.Title.Trim('<', '>', ' ');
        Color color = new(0.65f, 0.85f, 1f);                     // player titles: light blue
        if (o.Kind == ObjectKind.Npc)
        {
            color = new Color(0.61f, 0.91f, 0.66f);               // NPC titles of the client table: light green
            if (title.Length == 0 && NpcTitles.Get(o.Template - 1000000) is { } known) { title = known.Title; color = known.Color; }
        }
        else if (o.Kind == ObjectKind.Item) title = "";
        _title.Visible = _label.Visible && title.Length > 0;
        if (!_title.Visible) return;
        if (_title.Text != title) _title.Text = title;
        _title.Modulate = color;
        _title.VisibilityRangeEnd = isTarget ? 0f : 50f;
        // the title stands over the name's first line; under a store sign the name is the same
        _title.Offset = new Vector2(0, 26);
    }

    private void UpdateOrbs(WorldObject o, string name, bool isTarget)
    {
        if (_orbL is null || _orbR is null) return;
        bool on = isTarget && o.Kind != ObjectKind.Item && _label.Visible;
        _orbL.Visible = _orbR.Visible = on;
        if (!on) return;
        string kind = o.Kind == ObjectKind.Player ? "normal" : o.Attackable ? "attack" : "target";
        if (kind != _orbKind || name != _orbName)
        {
            _orbKind = kind;
            _orbName = name;
            var tex = L2Ui.Tex("headdisplay_df_target_" + kind);
            _orbL.Texture = _orbR.Texture = tex;
            if (System.Environment.GetEnvironmentVariable("L2_TRACE_ORBS") == "1") GD.Print($"orbs {kind} tex={(tex is null ? "null" : tex.GetSize().ToString())} vis={_orbL.Visible}");
            // beside the first line (the name); a title line under it shifts the name up by half a line
            string first = name.Split('\n')[0];
            float width = ThemeDB.FallbackFont.GetStringSize(first, HorizontalAlignment.Left, -1, _label.FontSize).X;
            float x = width / 2f + 14f, y = name.Contains('\n') ? _label.FontSize * 0.65f : 0f;
            // the offset is in the sprite's own pixels (0.0018), the text is measured in the name's (0.0008)
            float k = 0.0008f / 0.0018f;
            // measured on the screen: the pair sits a little left of the name's middle and above its line
            float half = width / 2f * k + 17f, shift = 6.5f, drop = -7f;
            _orbL.Offset = new Vector2(-half + shift, y * k + drop);
            _orbR.Offset = new Vector2(half + shift, y * k + drop);
        }
    }

    /// <summary>The client's quest marker (LineageEffect.z_quest_red_start: the glowing scroll with a red ribbon and rays) over a
    /// peaceful NPC that has a quest for me; checked twice a second. assets/fx/z_quest_mark.json is that effect with its colours put right.</summary>
    private void UpdateQuestMark(WorldObject o)
    {
        double now = Time.GetTicksMsec() / 1000.0;
        if (o.Kind == ObjectKind.Npc && !o.Attackable && now >= _questAt)
        {
            _questAt = now + 0.5;
            bool on = !o.Dead && ((QuestCheck is not null && QuestCheck(o.Template)) || (QuestStepCheck is not null && QuestStepCheck(o)));
            if (on != _questOn) World.DebugLog?.Invoke($"quest mark {(on ? "on" : "off")}: {o.Name} {o.Template - 1000000}");
            _questOn = on;
        }
        bool show = _questOn && o.Kind == ObjectKind.Npc;
        if (!show)
        {
            if (_questFx is not null && IsInstanceValid(_questFx)) _questFx.QueueFree();
            _questFx = null;
            return;
        }
        if (_questFx is null || !IsInstanceValid(_questFx))
        {
            float height = BodyHeight + (string.IsNullOrEmpty(o.Title) ? 1.5f : 1.9f);
            _questFx = FxPlayer.Spawn("z_quest_mark", this, 1f, 0, true, height);
        }
    }

    /// <summary>The arrow over a monster of the opened quest: the client's radar arrow turned point down, bobbing over the name.</summary>
    private void UpdateHuntArrow(WorldObject o)
    {
        bool on = QuestTargets is { } set && o.Kind == ObjectKind.Npc && o.Attackable && !o.Dead
            && (set.Contains(o.Template) || set.Contains(o.Template - 1000000));
        if (!on)
        {
            if (_huntArrow is not null) _huntArrow.Visible = false;
            return;
        }
        if (_huntArrow is null)
        {
            // only the arrow of the radar picture (its ring below is left out), whole file region 50,26 28x26
            if (_arrowTex is null && Assets.LoadTexture("sys/L2UI_CH3/radar_arrow.png") is { } full)
                _arrowTex = new AtlasTexture { Atlas = full, Region = new Rect2(50, 26, 28, 26) };
            if (_arrowTex is null) return;
            _huntArrow = new Sprite3D
            {
                Texture = _arrowTex, Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, PixelSize = 0.0022f, FixedSize = true,
                Shaded = false, DoubleSided = true, Transparent = true, NoDepthTest = false, FlipV = true, Modulate = new Color(1f, 0.75f, 0.3f),
                AlphaCut = SpriteBase3D.AlphaCutMode.Disabled, Position = _label.Position,
            };
            AddChild(_huntArrow);
        }
        _huntArrow.Visible = true;
        _huntArrow.Offset = new Vector2(0, (string.IsNullOrEmpty(o.Title) ? 52 : 78) + 6 * Mathf.Sin(Time.GetTicksMsec() / 1000f * 4f));
    }

    public void Refresh(WorldObject o, bool isTarget)
    {
        string name = o.Kind == ObjectKind.Item ? o.Name + (o.Count > 1 ? $" x{o.Count}" : "")
            : string.IsNullOrEmpty(o.Name) ? $"NPC {o.Template}" : o.Name;
        if (o.Kind == ObjectKind.Npc && o.Attackable && o.Level > 0) name += $" ({o.Level})";
        if (_label.Text != name) _label.Text = name;
        StoreSign.Show(this, ref _storeLabel, o.StoreType, o.StoreMsg, _label.Position.Y + (string.IsNullOrEmpty(o.Title) ? 0.35f : 0.6f));
        bool show = o.Kind switch
        {
            ObjectKind.Player => GameSettings.NamePlayers,
            ObjectKind.Item => !GameSettings.HideDrops,
            _ => o.Attackable ? GameSettings.NameMonsters : GameSettings.NameNpcs,
        };
        _label.Modulate = o.Kind == ObjectKind.Npc && o.Attackable ? GameView.ConColor(o.Level, MyLevel)
            : o.Kind == ObjectKind.Player ? GameView.PvpColor(o.PvpFlag, o.Karma, o.BlinkSince) : Colors.White;   // monsters by level, players by flag and karma
        _label.Visible = show || isTarget;
        UpdateTitle(o, isTarget);
        UpdateQuestMark(o);
        UpdateHuntArrow(o);
        if (o.Kind == ObjectKind.Item) Visible = !GameSettings.HideDrops;
        _label.VisibilityRangeEnd = isTarget ? 0f : 50f;
        if (o.Kind == ObjectKind.Player)
        {
            string? follow = FollowText?.Invoke(o.ObjectId);
            if (follow is not null)
            {
                _followLabel ??= MakeFollowLabel(this);
                _followLabel.Text = follow;
                _followLabel.Position = Vector3.Up * (_label.Position.Y + (string.IsNullOrEmpty(o.Title) ? 0.35f : 0.6f) + 0.3f);
            }
            if (_followLabel is not null) _followLabel.Visible = follow is not null;
        }
        _ring.Visible = isTarget;
        UpdateOrbs(o, name, isTarget);
        if (o.Dead != _dead)
        {
            _dead = o.Dead;
            // the client's death sound of the monster
            if (_dead && o.Kind == ObjectKind.Npc && Audio.NpcSounds(o.Template - 1000000) is { Death.Length: > 0 } ds)
                Audio.Instance?.PlayAt(Audio.Pick(ds.Death), GlobalPosition, this);
            _material.AlbedoColor = _dead ? new Color(0.25f, 0.25f, 0.25f) : _material.AlbedoColor;
            if (_model is null) RotationDegrees = _dead ? new Vector3(0, 0, 80) : Vector3.Zero;
            // a dead player stands in a white beam of light, seen from afar, until raised
            if (o.Kind == ObjectKind.Player)
            {
                _deathBeam?.QueueFree();
                _deathBeam = null;
                if (_dead) AddChild(_deathBeam = LootGlow.Build(LootGlow.White));
            }
        }
        if (o.Kind == ObjectKind.Player && o.Race is >= 0 and <= 5)
        {
            // CharInfo float-bug used to feed a wrong race/class once; reload the body when identity changes.
            string wantFile = NpcModels.PcFile(o.Race, o.Sex, o.Template);
            string wantBody = System.IO.Path.GetFileNameWithoutExtension(wantFile);
            if (wantBody.Length > 0 && wantBody != _bodyName)
            {
                // Swap body only when the new scene is ready so //hide off / CharInfo does not flash capsules.
                var old = _model;
                _animator = null;
                _dressed = "";
                _bodyName = wantBody;
                string loading = wantBody;
                NpcModels.GetFile(wantFile, scene =>
                {
                    if (!IsInstanceValid(this) || _bodyName != loading) { scene = null; return; }
                    if (old is not null && IsInstanceValid(old)) old.QueueFree();
                    if (_model == old) _model = null;
                    AttachModel(scene);
                });
            }
        }
        if (_model is not null && _bodyName.Length > 0)
        {
            int setStage = EnchantGlow.Stage(o.SetEnchant);
            string dress = string.Join(",", o.Paperdoll) + $"|{o.HairStyle},{o.HairColor},{o.Face},{o.WeaponEnchant},{setStage}";
            if (dress != _dressed)
            {
                _dressed = dress;
                PlayerLook.Apply(_model, _bodyName, o.Paperdoll, new PlayerLook.Appearance(o.HairStyle, o.HairColor, o.Face), o.WeaponEnchant);
                _animator?.SetStance(PlayerLook.Stance(o.Paperdoll));
                // the glow of another player's enchanted armor set (ExMobileSetEnchant), again for parts loaded late
                var model = _model;
                EnchantGlow.Apply(model, setStage);
                GetTree().CreateTimer(1.5).Timeout += () => { if (IsInstanceValid(model)) EnchantGlow.Apply(model, setStage); };
            }
        }
        if (_animator is not null) _animator.Walking = !o.Running;
        UpdateAgathion(o.Agathion);
        UpdateStates(o);
        UpdateHero(o.Hero);
        _animator?.Update(!World.Arrived(o.X, o.Y, o.DestX, o.DestY, o.Moving, o.MoveStarted, o.RunSpeed), o.Dead, o.Fighting, o.Sitting);
        if (o.Kind != ObjectKind.Item)
        {
            // while moving: face the destination (the server sends the heading only when standing)
            bool moving = !World.Arrived(o.X, o.Y, o.DestX, o.DestY, o.Moving, o.MoveStarted, o.RunSpeed) && (o.DestX != o.X || o.DestY != o.Y);
            if (moving) { _faceUntil = 0; Rotation = new Vector3(Rotation.X, -Mathf.Atan2(o.DestY - o.Y, o.DestX - o.X), Rotation.Z); }
            else if (_faceUntil > 0 && FacingKept(o.Heading)) Rotation = new Vector3(Rotation.X, -_faceYaw, Rotation.Z);
            else if (o.Heading != 0) Rotation = new Vector3(Rotation.X, -o.Heading / 65536f * Mathf.Tau, Rotation.Z);
        }
    }
}

/// <summary>Terrain mesh data around a centre cell, built off the main thread.</summary>
public sealed class TerrainData
{
    public Vector3[] Vertices = Array.Empty<Vector3>();
    public Vector3[] Normals = Array.Empty<Vector3>();
    public Color[] Colors = Array.Empty<Color>();
    public int[] Indices = Array.Empty<int>();
    /// <summary>Triangles (3 vertices each) of every layer of the geodata cells around the centre: the plane a tap hits. Floors
    /// above each other (temple storeys, ramps over a road, castle cellars) are all there: the ray from the camera meets the one
    /// the player sees, whatever height the player stood at when the plane was built.</summary>
    public Vector3[] Faces = Array.Empty<Vector3>();

    public static Vector3[] BuildFaces(Geo geo, int cgx, int cgy, int cells)
    {
        int n = cells + 1, half = cells / 2;
        var heights = new int[n * n][];
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++)
            {
                int gx = cgx - half + i, gy = cgy - half + j;
                var zone = geo.Zone(gx, gy);
                if (zone is null) { heights[i * n + j] = Array.Empty<int>(); continue; }
                int count = zone.LayerCount(gx, gy);
                var h = new int[count];
                for (int l = 0; l < count; l++) h[l] = zone.Layer(gx, gy, l).Height;
                heights[i * n + j] = h;
            }
        }
        static int Near(int[] list, int h)
        {
            int best = int.MinValue, bd = 81;
            foreach (int v in list) { int d = Math.Abs(v - h); if (d < bd) { bd = d; best = v; } }
            return best;
        }
        var faces = new List<Vector3>(cells * cells * 8);
        for (int i = 0; i < cells; i++)
        {
            for (int j = 0; j < cells; j++)
            {
                int gx = cgx - half + i, gy = cgy - half + j;
                foreach (int h00 in heights[i * n + j])
                {
                    int h10 = Near(heights[(i + 1) * n + j], h00), h01 = Near(heights[i * n + j + 1], h00), h11 = Near(heights[(i + 1) * n + j + 1], h00);
                    if (h10 == int.MinValue || h01 == int.MinValue || h11 == int.MinValue) continue;   // a step or a wall: no surface across it
                    var a = GameView.ToGodot(Geo.WorldX(gx), Geo.WorldY(gy), h00);
                    var b = GameView.ToGodot(Geo.WorldX(gx + 1), Geo.WorldY(gy), h10);
                    var c = GameView.ToGodot(Geo.WorldX(gx), Geo.WorldY(gy + 1), h01);
                    var d = GameView.ToGodot(Geo.WorldX(gx + 1), Geo.WorldY(gy + 1), h11);
                    faces.Add(a); faces.Add(b); faces.Add(c);
                    faces.Add(c); faces.Add(b); faces.Add(d);
                }
            }
        }
        return faces.ToArray();
    }

    public static TerrainData Build(Geo? geo, int cgx, int cgy, int z, int cells)
    {
        int n = cells + 1, half = cells / 2;
        var heights = new float[n * n];
        var open = new int[n * n];
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++)
            {
                int gx = cgx - half + i, gy = cgy - half + j;
                var layer = geo?.Layer(gx, gy, z);
                heights[i * n + j] = layer?.Height ?? z;
                open[i * n + j] = layer?.Nswe ?? 0xF;
            }
        }
        var data = new TerrainData
        {
            Vertices = new Vector3[n * n], Normals = new Vector3[n * n], Colors = new Color[n * n], Indices = new int[cells * cells * 6],
        };
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++)
            {
                int k = i * n + j;
                int gx = cgx - half + i, gy = cgy - half + j;
                data.Vertices[k] = GameView.ToGodot(Geo.WorldX(gx), Geo.WorldY(gy), heights[k]);
                float hl = heights[Math.Max(i - 1, 0) * n + j], hr = heights[Math.Min(i + 1, n - 1) * n + j];
                float hd = heights[i * n + Math.Max(j - 1, 0)], hu = heights[i * n + Math.Min(j + 1, n - 1)];
                data.Normals[k] = new Vector3((hl - hr) * GameView.S, 2f, (hd - hu) * GameView.S).Normalized();
                float slope = 1f - data.Normals[k].Y;
                var grass = new Color(0.36f, 0.55f, 0.25f).Lerp(new Color(0.55f, 0.5f, 0.38f), Math.Clamp(slope * 4f, 0, 1));
                if (open[k] != 0xF) grass = grass.Lerp(new Color(0.45f, 0.35f, 0.3f), 0.5f);
                bool checker = ((gx >> 3) + (gy >> 3)) % 2 == 0;
                data.Colors[k] = checker ? grass : grass.Darkened(0.06f);
            }
        }
        int t = 0;
        for (int i = 0; i < cells; i++)
        {
            for (int j = 0; j < cells; j++)
            {
                int a = i * n + j, b = (i + 1) * n + j, c = i * n + j + 1, d = (i + 1) * n + j + 1;
                data.Indices[t++] = a; data.Indices[t++] = b; data.Indices[t++] = c;
                data.Indices[t++] = c; data.Indices[t++] = b; data.Indices[t++] = d;
            }
        }
        if (geo is not null) data.Faces = BuildFaces(geo, cgx, cgy, cells);
        return data;
    }
}

/// <summary>The sign of a private store over the seller's head, as in the client: "&lt;Sell&gt;" (buy, package,
/// workshop) and the store's message under it, in the store colour.</summary>
public static class StoreSign
{
    public static void Show(Node3D owner, ref Label3D? label, int type, string msg, float height)
    {
        // 1 sell, 3 buy, 5 workshop, 8 package sale; 2 / 4 / 6 are the set-up of a store (no sign yet)
        if (type is not (1 or 3 or 5 or 8))
        {
            if (label is not null) label.Visible = false;
            return;
        }
        if (label is null)
        {
            label = new Label3D
            {
                Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, FontSize = 22, PixelSize = 0.0008f, FixedSize = true,
                OutlineSize = 8, OutlineModulate = new Color(0.08f, 0.02f, 0.1f), VisibilityRangeEnd = 60f,
                Modulate = new Color(1f, 0.55f, 1f), VerticalAlignment = VerticalAlignment.Bottom,
            };
            owner.AddChild(label);
        }
        string kind = type switch { 3 => "Buy", 5 => "Workshop", 8 => "Package sale", _ => "Sell" };
        string text = $"<{Lang.T(kind)}>" + (msg.Length > 0 ? "\n" + msg : "");
        if (label.Text != text) label.Text = text;
        label.Position = Vector3.Up * height;
        label.Visible = true;
    }
}


/// <summary>NPC titles of the client table (assets/icons/npctitles.tsv, tools/dat/export_names_dat.py): "Gatekeeper" over the
/// name, in the table's colour.</summary>
public static class NpcTitles
{
    private static Dictionary<int, (string Title, Color Color)>? _table;

    public static (string Title, Color Color)? Get(int npc)
    {
        if (_table is null)
        {
            _table = new();
            string path = Assets.PathOf(GameSettings.Language != "ru" ? "icons/npctitles.en.tsv" : "icons/npctitles.tsv");
            if (!System.IO.File.Exists(path)) path = Assets.PathOf("icons/npctitles.tsv");
            if (System.IO.File.Exists(path))
                foreach (var line in System.IO.File.ReadLines(path))
                {
                    var p = line.Split('\t');
                    if (p.Length >= 5 && int.TryParse(p[0], out int id) && int.TryParse(p[2], out int r) && int.TryParse(p[3], out int g) && int.TryParse(p[4], out int b))
                        _table[id] = (p[1], new Color(Math.Max(r, 96) / 255f, Math.Max(g, 96) / 255f, Math.Max(b, 96) / 255f));
                }
        }
        return _table.TryGetValue(npc, out var v) ? v : null;
    }
}
