using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Godot;
using L2Net;

/// <summary>
/// The character selection screen of the GoD client: the hall of Lobby01.unr, the chosen character of the account
/// standing close in a column of light, dressed in what he wears, with his name, class, HP / MP / VP / Exp / SP and
/// arrows to the next character; Start, Create, Delete and the login window below. The caller adds Stage to the scene.
/// </summary>
public sealed partial class CharSelectScreen : Control
{
    public event Action<CharacterSlot>? EnterRequested;
    public event Action? CreateRequested;
    public event Action<CharacterSlot>? DeleteRequested;
    public event Action? Back;

    public Node3D Stage { get; } = new();

    private readonly IReadOnlyList<CharacterSlot> _slots;
    private readonly int _max;
    private readonly Dictionary<int, LobbyActor> _actors = new();
    private Camera3D _camera = null!;
    private int _selected = -1;
    private Control _start = null!, _delete = null!, _create = null!, _panel = null!;
    private Label _name = null!, _class = null!, _sp = null!, _rep = null!;
    private ProgressBar _hp = null!, _mp = null!, _vp = null!, _exp = null!;
    private static Dictionary<int, string>? _classNames;
    private float _yaw, _yawTarget;

    // the hall's centre (the fountain) in Unreal units: the stage is built around it
    private const double CenterX = 150886, CenterY = -238455, CenterZ = -12724;
    // where the chosen character stands (Godot units from the fountain: the client's start point)
    private static readonly Vector3 Spot = new(0, 0, -52);

    public CharacterSlot? Selected => _selected >= 0 && _selected < _slots.Count ? _slots[_selected] : null;

    public CharSelectScreen(IReadOnlyList<CharacterSlot> slots, int maxCharacters, string? select = null)
    {
        _slots = slots;
        _max = maxCharacters;
        SetAnchorsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
        BuildStage();
        BuildWindow();
        int pick = select is null ? -1 : slots.ToList().FindIndex(s => string.Equals(s.Name, select, StringComparison.OrdinalIgnoreCase));
        Choose(pick >= 0 ? pick : slots.Count > 0 ? 0 : -1);
    }

    // ------------------------------------------------------------------ 3D
    private void BuildStage()
    {
        Stage.AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color(0.04f, 0.06f, 0.09f),
                AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = new Color(0.45f, 0.58f, 0.66f), AmbientLightEnergy = 0.42f,
                FogEnabled = true, FogLightColor = new Color(0.06f, 0.1f, 0.14f), FogDensity = 0.003f,
            },
        });
        Stage.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-35, 160, 0), LightEnergy = 0.55f, LightColor = new Color(0.8f, 0.92f, 1f) });
        // the hall: the placements of Lobby01 around the fountain (tools/dat/build_lobby.py)
        var hall = new Node3D { Position = -GameView.ToGodot(CenterX, CenterY, CenterZ) };
        Stage.AddChild(hall);
        string path = Assets.PathOf("lobby/hall.tsv");
        if (File.Exists(path))
        {
            var inv = CultureInfo.InvariantCulture;
            foreach (var line in File.ReadLines(path))
            {
                var p = line.Split('\t');
                if (p.Length < 10) continue;
                StaticObjects.Place(hall, p[0], StaticObjects.MakeTransform(double.Parse(p[1], inv), double.Parse(p[2], inv), double.Parse(p[3], inv),
                    int.Parse(p[4], inv), int.Parse(p[5], inv), int.Parse(p[6], inv), float.Parse(p[7], inv), float.Parse(p[8], inv), float.Parse(p[9], inv)));
            }
        }
        // the hall's light effects (glowing statues, the mist and the eye of the fountain) and its strongest lights
        string fxPath = Assets.PathOf("lobby/hall_fx.tsv");
        if (File.Exists(fxPath))
        {
            var inv = CultureInfo.InvariantCulture;
            foreach (var line in File.ReadLines(fxPath))
            {
                var q = line.Split('	');
                if (q.Length < 6 || double.Parse(q[4], inv) < 5) continue;
                float size = (float)double.Parse(q[4], inv) * GameView.S, opacity = (float)double.Parse(q[5], inv);
                var mat = new StandardMaterial3D
                {
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = BaseMaterial3D.BlendModeEnum.Add,
                    BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled, AlbedoTexture = Assets.LoadTexture("lobby/fx/" + q[3]), AlbedoColor = new Color(1, 1, 1) * Mathf.Min(1f, opacity * 2.2f),
                    CullMode = BaseMaterial3D.CullModeEnum.Disabled, DisableReceiveShadows = true,
                };
                hall.AddChild(new MeshInstance3D { Mesh = new QuadMesh { Size = new Vector2(size, size) }, MaterialOverride = mat, Position = GameView.ToGodot(double.Parse(q[0], inv), double.Parse(q[1], inv), double.Parse(q[2], inv)) });
            }
        }
        string lightPath = Assets.PathOf("lobby/hall_lights.tsv");
        if (File.Exists(lightPath))
        {
            var inv = CultureInfo.InvariantCulture;
            foreach (var line in File.ReadLines(lightPath))
            {
                var q = line.Split('	');
                if (q.Length < 7) continue;
                // Unreal light: hue / saturation 0..255, brightness 0..255 (or more), radius in 25 unit steps
                var color = Color.FromHsv(float.Parse(q[3], inv) / 255f, float.Parse(q[4], inv) / 255f, 1f);
                hall.AddChild(new OmniLight3D
                {
                    Position = GameView.ToGodot(double.Parse(q[0], inv), double.Parse(q[1], inv), double.Parse(q[2], inv)), LightColor = color,
                    LightEnergy = Mathf.Clamp(float.Parse(q[5], inv) / 160f, 0.4f, 3f), OmniRange = Mathf.Clamp(float.Parse(q[6], inv) * 25 * GameView.S, 8, 60),
                });
            }
        }
        // a column of light and a ring under the character
        StandardMaterial3D Additive(Texture2D? tex, Color color) => new()
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            AlbedoTexture = tex, AlbedoColor = color, CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };
        var beamTex = new GradientTexture2D
        {
            Gradient = new Gradient { Colors = new[] { new Color(0, 0, 0, 1), new Color(1, 1, 1, 1), new Color(0, 0, 0, 1) }, Offsets = new[] { 0f, 0.5f, 1f } },
            FillFrom = new Vector2(0, 0), FillTo = new Vector2(1, 0), Width = 128, Height = 4,
        };
        Stage.AddChild(new MeshInstance3D { Mesh = new QuadMesh { Size = new Vector2(7, 40) }, Position = Spot + new Vector3(0, 18, 1.5f), MaterialOverride = Additive(beamTex, new Color(0.35f, 0.8f, 0.95f) * 0.5f) });
        Stage.AddChild(new MeshInstance3D { Mesh = new QuadMesh { Size = new Vector2(7f, 7f) }, Position = Spot + new Vector3(0, 0.05f, 0), RotationDegrees = new Vector3(-90, 0, 0), MaterialOverride = Additive(LobbyUi.Scene("ring"), new Color(0.5f, 0.85f, 1f) * 0.55f) });
        Stage.AddChild(new OmniLight3D { Position = Spot + new Vector3(0, 6, -3), OmniRange = 18, LightEnergy = 1.6f, LightColor = new Color(0.6f, 0.9f, 1f) });
        _camera = new Camera3D { Fov = 34, Current = true, Far = 400, Position = new Vector3(0, 1.7f, -59.5f) };
        Stage.AddChild(_camera);
        _camera.LookAtFromPosition(_camera.Position, new Vector3(0, 1.15f, -52), Vector3.Up);
        // desktop check: L2_HALLCAM=x,y,z,tx,ty,tz
        if (System.Environment.GetEnvironmentVariable("L2_HALLCAM") is { } hc)
        {
            var v = hc.Split(',').Select(t => float.Parse(t, CultureInfo.InvariantCulture)).ToArray();
            _camera.Position = new Vector3(v[0], v[1], v[2]);
            _camera.LookAtFromPosition(_camera.Position, new Vector3(v[3], v[4], v[5]), Vector3.Up);
        }
    }

    private LobbyActor ActorOf(int index)
    {
        if (_actors.TryGetValue(index, out var a)) return a;
        var s = _slots[index];
        a = new LobbyActor { Position = Spot, Visible = false };
        Stage.AddChild(a);
        a.Dress(s.Race, s.Sex, s.Class, s.Items ?? Array.Empty<int>(), new PlayerLook.Appearance(s.HairStyle, s.HairColor, s.Face));
        _actors[index] = a;
        return a;
    }

    public override void _Process(double delta)
    {
        _yaw = Mathf.LerpAngle(_yaw, _yawTarget, 1 - Mathf.Exp(-8f * (float)delta));
        if (_selected >= 0 && _actors.TryGetValue(_selected, out var a)) a.Rotation = new Vector3(0, Mathf.Pi + _yaw, 0);   // faces the camera
    }

    // ------------------------------------------------------------------ window
    private static ProgressBar Bar(Color fill)
    {
        var bar = new ProgressBar { ShowPercentage = false, MaxValue = 1, Value = 1, CustomMinimumSize = new Vector2(190, 15), MouseFilter = MouseFilterEnum.Ignore };
        bar.AddThemeStyleboxOverride("fill", new StyleBoxFlat { BgColor = fill });
        bar.AddThemeStyleboxOverride("background", new StyleBoxFlat { BgColor = new Color(0.05f, 0.06f, 0.08f, 0.85f), BorderColor = new Color(1, 1, 1, 0.18f), BorderWidthTop = 1, BorderWidthBottom = 1, BorderWidthLeft = 1, BorderWidthRight = 1 });
        var l = L2Ui.Label("", 12, Colors.White, true);
        l.Name = "text";
        l.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());   // no theme margins: truly centred
        l.OffsetTop = -1;
        l.SetAnchorsPreset(LayoutPreset.FullRect);
        l.HorizontalAlignment = HorizontalAlignment.Center;
        l.VerticalAlignment = VerticalAlignment.Center;
        bar.AddChild(l);
        return bar;
    }

    private static void SetBar(ProgressBar bar, double value, double max, string? text = null)
    {
        bar.Value = max > 0 ? Math.Clamp(value / max, 0, 1) : 0;
        bar.GetNode<Label>("text").Text = text ?? (max > 0 ? $"{value:0}/{max:0}" : "");
    }

    private void BuildWindow()
    {
        var title = L2Ui.Label(Lang.T("Select Character"), 30, Colors.White, true);
        title.Position = new Vector2(18, 14);
        AddChild(title);
        if (_slots.Count == 0)
        {
            var hello = new RichTextLabel { BbcodeEnabled = true, FitContent = true, ScrollActive = false, MouseFilter = MouseFilterEnum.Ignore };
            hello.AnchorLeft = hello.AnchorRight = 0.5f; hello.AnchorTop = 0.44f;
            hello.OffsetLeft = -300; hello.OffsetRight = 300;
            hello.AddThemeFontSizeOverride("normal_font_size", 17);
            hello.AddThemeColorOverride("default_color", Colors.White);
            hello.AddThemeColorOverride("font_outline_color", Colors.Black);
            hello.AddThemeConstantOverride("outline_size", 6);
            hello.Text = "[center]" + Lang.T("Welcome to [color=#FFDF4C]Lineage II[/color].\nTap [color=#FFDF4C]Create[/color] at the bottom to make a character.") + "[/center]";
            AddChild(hello);
        }
        // the character's card, as in the client: name, level and class, bars, SP and reputation
        var panel = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Visible = _slots.Count > 0 };
        _panel = panel;
        panel.AnchorLeft = panel.AnchorRight = 0.5f; panel.AnchorTop = panel.AnchorBottom = 1;
        panel.OffsetLeft = -140; panel.OffsetRight = 140; panel.OffsetTop = -236; panel.OffsetBottom = -80;   // the card ends well above the Start button (its content is taller than the box, and a box grows downward)
        panel.AddThemeConstantOverride("separation", 1);
        AddChild(panel);
        _name = L2Ui.Label("", 22, L2Ui.Gold, true);
        _name.HorizontalAlignment = HorizontalAlignment.Center;
        panel.AddChild(_name);
        _class = L2Ui.Label("", 14, Colors.White, true);
        _class.HorizontalAlignment = HorizontalAlignment.Center;
        panel.AddChild(_class);
        _hp = Bar(new Color(0.78f, 0.12f, 0.12f)); _mp = Bar(new Color(0.15f, 0.35f, 0.85f)); _vp = Bar(new Color(0.45f, 0.72f, 0.12f)); _exp = Bar(new Color(0.5f, 0.52f, 0.68f));
        foreach (var (caption, bar) in new[] { ("HP", _hp), ("MP", _mp), ("VP", _vp), ("Exp", _exp) })
        {
            var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
            row.AddThemeConstantOverride("separation", 6);
            var l = L2Ui.Label(caption, 12, Colors.White, true);
            l.CustomMinimumSize = new Vector2(34, 0);
            l.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
            l.VerticalAlignment = VerticalAlignment.Center;
            l.HorizontalAlignment = HorizontalAlignment.Right;
            row.AddChild(l);
            row.AddChild(bar);
            panel.AddChild(row);
        }
        var foot = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.Center };
        foot.AddThemeConstantOverride("separation", 10);
        _sp = L2Ui.Label("", 12, Colors.White, true);
        _rep = L2Ui.Label("", 12, Colors.White, true);
        foot.AddChild(L2Ui.Label("SP", 12, Colors.White, true)); foot.AddChild(_sp);
        // GF CharSelectInfo has Karma, not Fame/CP — show Karma; CP is only available in-game (UserInfo).
        foot.AddChild(L2Ui.Label("Karma", 12, Colors.White, true)); foot.AddChild(_rep);
        panel.AddChild(foot);
        // arrows to the neighbouring characters
        Arrow("‹", -1, 0);
        Arrow("›", 1, 1);
        // buttons
        var bottom = new Control { MouseFilter = MouseFilterEnum.Pass };
        bottom.AnchorLeft = 0; bottom.AnchorRight = 1; bottom.AnchorTop = bottom.AnchorBottom = 1;
        bottom.OffsetTop = -56; bottom.OffsetBottom = -6;
        AddChild(bottom);
        var login = CharCreateScreen.ImageButton(new Vector2(128, 32), 1057, 1061, 1064, "Login Window", () => Back?.Invoke());
        login.Position = new Vector2(12, 8); login.Size = new Vector2(150, 34);
        bottom.AddChild(login);
        _start = CharCreateScreen.ImageButton(new Vector2(128, 46), 897, 902, 904, "Start Game", () => { if (Selected is { } s) EnterRequested?.Invoke(s); });
        _start.AnchorLeft = _start.AnchorRight = 0.5f; _start.OffsetLeft = -110; _start.OffsetRight = 110; _start.OffsetTop = 0; _start.OffsetBottom = 46;
        bottom.AddChild(_start);
        _delete = CharCreateScreen.ImageButton(new Vector2(128, 32), 1057, 1061, 1064, "Delete", () => { if (Selected is { } s) DeleteRequested?.Invoke(s); });
        _delete.AnchorLeft = _delete.AnchorRight = 1; _delete.OffsetLeft = -140; _delete.OffsetRight = -12; _delete.OffsetTop = 8; _delete.OffsetBottom = 42;
        bottom.AddChild(_delete);
        _create = CharCreateScreen.ImageButton(new Vector2(128, 32), 1057, 1061, 1064, "Create", () => { if (_slots.Count < _max) CreateRequested?.Invoke(); });
        _create.AnchorLeft = _create.AnchorRight = 1; _create.OffsetLeft = -290; _create.OffsetRight = -152; _create.OffsetTop = 8; _create.OffsetBottom = 42;
        _create.Modulate = _slots.Count < _max ? Colors.White : new Color(1, 1, 1, 0.4f);
        bottom.AddChild(_create);
        // a swipe over the hall changes the character too
        var swipe = new Control { MouseFilter = MouseFilterEnum.Stop };
        swipe.SetAnchorsPreset(LayoutPreset.FullRect);
        Vector2 down = default;
        swipe.GuiInput += e =>
        {
            if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left } b)
            {
                if (b.Pressed) down = b.Position;
                else if (Math.Abs(b.Position.X - down.X) > 60) Step(b.Position.X < down.X ? 1 : -1);
            }
        };
        AddChild(swipe);
        MoveChild(swipe, 0);
    }

    private void Arrow(string glyph, int step, int side)
    {
        var b = new Button { Text = glyph, Flat = true, FocusMode = FocusModeEnum.None, Visible = _slots.Count > 1 };
        b.AddThemeFontSizeOverride("font_size", 64);
        b.AddThemeColorOverride("font_color", L2Ui.Gold);
        b.AddThemeColorOverride("font_hover_color", Colors.White);
        b.AnchorLeft = b.AnchorRight = 0.5f; b.AnchorTop = b.AnchorBottom = 1;
        float x = side == 0 ? -190 : 150;
        b.OffsetLeft = x; b.OffsetRight = x + 40; b.OffsetTop = -150; b.OffsetBottom = -70;
        b.Pressed += () => Step(step);
        AddChild(b);
    }

    private void Step(int step)
    {
        if (_slots.Count < 2) return;
        Choose((_selected + step + _slots.Count) % _slots.Count);
    }

    private void Choose(int index)
    {
        _selected = index;
        foreach (var (i, a) in _actors) a.Visible = i == index;
        var s = Selected;
        if (s is not null)
        {
            var actor = ActorOf(index);
            actor.Visible = true;
            _yaw = _yawTarget = 0;
            actor.Flourish();
            _classNames ??= GameView.LoadTable("classnames.tsv", 1);
            _name.Text = s.Name;
            _class.Text = $"Lv.{s.Level} {_classNames.GetValueOrDefault(s.Class, "")}";
            SetBar(_hp, s.Hp, s.MaxHp);
            SetBar(_mp, s.Mp, s.MaxMp);
            SetBar(_vp, Math.Min(s.Vitality, 140000), 140000, s.Vitality.ToString("N0", CultureInfo.InvariantCulture));
            SetBar(_exp, s.ExpPercent, 100, $"{s.ExpPercent:0.00}%");
            _sp.Text = s.Sp.ToString("N0", CultureInfo.InvariantCulture);
            _rep.Text = s.Karma.ToString();
        }
        _panel.Visible = s is not null;
        _start.Modulate = s is null ? new Color(1, 1, 1, 0.4f) : Colors.White;
        _delete.Modulate = s is null ? new Color(1, 1, 1, 0.4f) : Colors.White;
    }

    private Label? _busy;

    /// <summary>A message over the screen (entering, deleting...); `seconds` > 0 hides it again.</summary>
    public void Busy(string? message, double seconds = 0)
    {
        if (_busy is null)
        {
            _busy = L2Ui.Label("", 22, Colors.White, true);
            _busy.SetAnchorsPreset(LayoutPreset.FullRect);
            _busy.HorizontalAlignment = HorizontalAlignment.Center;
            _busy.VerticalAlignment = VerticalAlignment.Center;
            AddChild(_busy);
        }
        _busy.Text = message ?? "";
        _busy.Visible = message is not null;
        if (message is not null && seconds > 0)
            GetTree().CreateTimer(seconds).Timeout += () => { if (IsInstanceValid(_busy)) _busy.Visible = false; };
    }
}
