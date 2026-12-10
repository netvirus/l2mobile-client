using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Godot;
using L2Net;

/// <summary>A picture button of the creation window: a background (and a glyph over it) in two states.</summary>
public sealed partial class PicButton : Control
{
    private readonly TextureRect _bg = new() { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = MouseFilterEnum.Ignore };
    private readonly TextureRect _fg = new() { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = MouseFilterEnum.Ignore };
    public Texture2D? BgUp, BgSel, BgOver, FgUp, FgSel;
    private bool _selected, _hover, _enabled = true;
    public event Action? Pressed;

    public PicButton(Vector2 size)
    {
        Size = size;
        CustomMinimumSize = size;
        _bg.Size = size;
        _fg.Size = size;
        AddChild(_bg);
        AddChild(_fg);
        MouseEntered += () => { _hover = true; Refresh(); };
        MouseExited += () => { _hover = false; Refresh(); };
    }

    public bool Selected { get => _selected; set { _selected = value; Refresh(); } }
    public bool Enabled { get => _enabled; set { _enabled = value; MouseFilter = value ? MouseFilterEnum.Stop : MouseFilterEnum.Ignore; Refresh(); } }

    public void Refresh()
    {
        _bg.Texture = _selected ? BgSel ?? BgUp : _hover && BgOver is not null ? BgOver : BgUp;
        _fg.Texture = _selected ? FgSel ?? FgUp : FgUp;
        Modulate = _enabled ? Colors.White : new Color(1, 1, 1, 0.35f);
    }

    public override void _GuiInput(InputEvent e)
    {
        if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } && _enabled)
        {
            Pressed?.Invoke();
            AcceptEvent();
        }
    }
}

/// <summary>
/// The character creation screen of the GoD client: the stage of the race in 3D (emblem, light and the preview
/// outfit of the class from system/Charcreategrp.dat) and the window (race, class, sex, face, hair style, hair colour,
/// name) cut from its Scaleform file (tools/dat/export_create_ui.py). The caller adds Stage to the scene.
/// </summary>
public sealed partial class CharCreateScreen : Control
{
    public sealed record Request(string Name, int Race, int Sex, int Class, int HairStyle, int HairColor, int Face, ClassTemplate Template);

    public event Action? Back;
    public event Action<Request>? CreateRequested;

    /// <summary>The 3D stage: add it to the scene tree next to the UI.</summary>
    public Node3D Stage { get; } = new();

    private const float K = 0.8f;
    private static readonly string[] RaceCodes = { "Hu", "El", "Da", "Or", "Dw", "Ka" };
    private static readonly int[] RaceNames = { 2705, 171, 172, 173, 174, 1544 };
    private static readonly int[] FighterClass = { 0, 18, 31, 44, 53, 123 };
    private static readonly int[] MysticClass = { 10, 25, 38, 49, -1, -1 };
    // racial skills: basic features, and those after the awakening (skill ids of the client)
    private static readonly int[][] BasicSkills = { Array.Empty<int>(), new[] { 58 }, new[] { 294 }, Array.Empty<int>(), Array.Empty<int>(), Array.Empty<int>() };
    private static readonly int[][] AwakenSkills =
    {
        new[] { 1901, 1902, 1903, 1904 }, new[] { 1905, 1906, 1907, 1908 }, new[] { 1909, 1910, 1911, 1912, 1913 },
        new[] { 1914, 1915, 1916, 1917 }, new[] { 1919, 1920, 1921, 1922 }, new[] { 1923, 1924, 1925, 1926 },
    };

    private static Dictionary<(int Race, int Job, int Sex), int[]>? _outfits;
    private static Dictionary<(string Kind, string Key), int>? _strips;

    private readonly IReadOnlyList<ClassTemplate> _templates;
    private int _race, _job, _sex, _face, _hair, _color;
    private bool _zoomed;

    // 3D
    // one model per race / class / sex, all dressed in advance: switching only shows the right one
    private readonly Dictionary<(int, int, int), LobbyActor> _actors = new();
    private LobbyActor _actor = new();
    private Camera3D _camera = null!;
    private MeshInstance3D _emblem = null!, _ring = null!, _glow = null!, _beam = null!;
    private OmniLight3D _rim = null!;
    private float _yaw = 0.35f, _yawTarget = 0.35f, _spin;
    private Vector3 _camPos, _camLook;

    // window
    private readonly PicButton[] _raceButtons = new PicButton[6];
    private readonly PicButton[] _jobButtons = new PicButton[2];
    private readonly PicButton[] _sexButtons = new PicButton[2];
    private Control _right = null!, _left = null!, _faceBox = null!, _hairBox = null!, _colorBox = null!;
    private Label _faceLabel = null!, _hairLabel = null!, _colorLabel = null!;
    private PicButton[] _faceButtons = Array.Empty<PicButton>(), _hairButtons = Array.Empty<PicButton>(), _colorButtons = Array.Empty<PicButton>();
    private LineEdit _name = null!;
    private Label _status = null!;
    private TextureRect _createBg = null!;
    private Label _busy = null!;
    private ColorRect _fade = null!;
    private double _fadeUntil;

    public CharCreateScreen(IReadOnlyList<ClassTemplate> templates)
    {
        _templates = templates;
        LoadTables();
        SetAnchorsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
        BuildStage();
        BuildWindow();
        Select(race: 0, job: 0, sex: 0, first: true);
    }

    public override void _Ready() => Preload();

    /// <summary>Desktop check: shows a race, job and sex.</summary>
    public void Check(int race, int job, int sex) => Select(race, JobAvailable(race, job) ? job : 0, sex);

    // ------------------------------------------------------------------ data
    private static void LoadTables()
    {
        if (_outfits is null)
        {
            _outfits = new();
            string path = Assets.PathOf("lobby/create.tsv");
            if (File.Exists(path))
                foreach (var line in File.ReadLines(path))
                {
                    var p = line.Split('\t');
                    if (p.Length < 13) continue;
                    var key = (int.Parse(p[0]), int.Parse(p[1]), int.Parse(p[2]));
                    _outfits[key] = p.Skip(7).Take(6).Select(int.Parse).ToArray();
                }
        }
        if (_strips is null)
        {
            _strips = new();
            string path = Assets.PathOf("ui/create/strips.tsv");
            if (File.Exists(path))
                foreach (var line in File.ReadLines(path))
                {
                    var p = line.Split('\t');
                    if (p.Length >= 3) _strips[(p[0], p[1])] = int.Parse(p[2]);
                }
        }
    }

    private int ClassOf(int race, int job, int sex) => race == 5 ? (sex == 0 ? 123 : 124) : job == 0 ? FighterClass[race] : MysticClass[race];

    private ClassTemplate? TemplateOf(int race, int job, int sex)
    {
        int cls = ClassOf(race, job, sex);
        return _templates.FirstOrDefault(t => t.Class == cls);
    }

    private bool JobAvailable(int race, int job) => (job == 0 || race < 4) && TemplateOf(race, job, 0) is not null;

    /// <summary>The strip key of the GFx symbols: race, job (W fighter, M mystic), sex (M, F).</summary>
    private string StripKey(int race, int job, int sex) => RaceCodes[race] + (job == 0 ? "W" : "M") + (sex == 0 ? "M" : "F");

    private static string BodyOf(int race, int job, int sex) =>
        (sex == 0 ? "M" : "F") + race switch { 1 => "Elf", 2 => "DarkElf", 3 => job == 1 ? "Shaman" : "Orc", 4 => "Dwarf", 5 => "Kamael", _ => job == 1 ? "Magic" : "Fighter" };

    /// <summary>Hair styles / colours that exist both in the window's pictures and in the models.</summary>
    private int HairStyles(int race, int job, int sex)
    {
        int shown = _strips!.GetValueOrDefault(("hair", StripKey(race, job, sex)), 0);
        return Math.Min(shown, PlayerLook.HairCount(BodyOf(race, job, sex), colors: false));
    }

    private int HairColors(int race, int job, int sex)
    {
        int shown = _strips!.GetValueOrDefault(("color", StripKey(race, job, sex)), 0);
        return Math.Min(shown, PlayerLook.HairCount(BodyOf(race, job, sex), colors: true));
    }

    // ------------------------------------------------------------------ 3D stage
    private void BuildStage()
    {
        Stage.AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color(0.01f, 0.012f, 0.02f),
                AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = new Color(0.55f, 0.6f, 0.75f), AmbientLightEnergy = 0.55f,
            },
        });
        Stage.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-28, 28, 0), LightEnergy = 1.25f, LightColor = new Color(1f, 0.96f, 0.9f) });
        _rim = new OmniLight3D { Position = new Vector3(-3.5f, 4.5f, -3f), OmniRange = 16, LightEnergy = 2.2f };
        Stage.AddChild(_rim);
        Stage.AddChild(new OmniLight3D { Position = new Vector3(3.5f, 2.5f, -3f), OmniRange = 12, LightEnergy = 1.0f, LightColor = new Color(0.8f, 0.85f, 1f) });
        // floor: dark, a little glossy
        Stage.AddChild(new MeshInstance3D
        {
            Mesh = new PlaneMesh { Size = new Vector2(60, 60) },
            MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.03f, 0.035f, 0.05f), Roughness = 0.8f, Metallic = 0f, MetallicSpecular = 0.15f },
        });
        _glow = Decal(Assets.Present ? LobbyUi.Scene("glow") : null, new Vector2(18, 18), true);
        _ring = Decal(LobbyUi.Scene("ring"), new Vector2(6.5f, 6.5f), true);
        _emblem = Decal(LobbyUi.Scene("sign_0"), new Vector2(9, 9), false);
        _emblem.Position = new Vector3(0, 4.2f, -6f);
        _beam = Decal(RadialGradient(), new Vector2(22, 16), false);
        _beam.Position = new Vector3(0, 5f, -7f);
        _glow.Position = new Vector3(0, 0.01f, 0);
        _ring.Position = new Vector3(0, 0.03f, 0);
        _camera = new Camera3D { Fov = 28, Current = true, Far = 200 };
        Stage.AddChild(_camera);
        _camera.Position = _camPos = new Vector3(0, 1.2f, 9);
        _camLook = new Vector3(0, 1.3f, 0);
    }

    private static GradientTexture2D RadialGradient() => new()
    {
        Gradient = new Gradient { Colors = new[] { new Color(1, 1, 1, 1), new Color(0, 0, 0, 1) }, Offsets = new[] { 0f, 1f } },
        Fill = GradientTexture2D.FillEnum.Radial, FillFrom = new Vector2(0.5f, 0.5f), FillTo = new Vector2(1f, 0.5f), Width = 256, Height = 256,
    };

    /// <summary>A quad drawn additively (light on black): standing (facing +Z) or lying on the floor.</summary>
    private MeshInstance3D Decal(Texture2D? tex, Vector2 size, bool flat)
    {
        var mat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add, AlbedoTexture = tex, CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            NoDepthTest = false, DisableReceiveShadows = true,
        };
        var mi = new MeshInstance3D { Mesh = new QuadMesh { Size = size }, MaterialOverride = mat };
        if (flat) mi.RotationDegrees = new Vector3(-90, 0, 0);
        Stage.AddChild(mi);
        return mi;
    }

    private static void Tint(MeshInstance3D mi, Color c) => ((StandardMaterial3D)mi.MaterialOverride).AlbedoColor = c;

    private void StageRace()
    {
        var c = LobbyUi.RaceColors[_race];
        ((StandardMaterial3D)_emblem.MaterialOverride).AlbedoTexture = LobbyUi.Scene($"sign_{_race}");
        Tint(_emblem, new Color(1, 1, 1) * 0.85f);
        Tint(_ring, c.Lerp(Colors.White, 0.35f) * 0.7f);
        Tint(_glow, c * 0.45f);
        Tint(_beam, c * 0.42f);
        _rim.LightColor = c;
    }

    /// <summary>The camera frames the character from his height: all of him, or the upper body (zoom).</summary>
    private void FrameCamera()
    {
        float h = Math.Max(1.2f, _actor.Height);
        if (!_zoomed)
        {
            float d = h * 3.5f;
            _camPos = new Vector3(0, d * 0.1f + h * 0.12f, d);
            _camLook = new Vector3(0, d * 0.1f, 0);
        }
        else
        {
            float d = h * 1.45f;
            _camPos = new Vector3(0, h * 0.78f, d);
            _camLook = new Vector3(0, h * 0.7f, 0);
        }
    }

    public override void _Process(double delta)
    {
        float t = 1 - Mathf.Exp(-6f * (float)delta);
        _yawTarget += _spin * (float)delta;
        _yaw = Mathf.LerpAngle(_yaw, _yawTarget, t);
        _actor.Rotation = new Vector3(0, _yaw, 0);
        _camera.Position = _camera.Position.Lerp(_camPos, t);
        _currentLook = _currentLook.Lerp(_camLook, t);
        _camera.LookAt(_currentLook, Vector3.Up);
        if (_fade.Visible)
        {
            double left = _fadeUntil - Time.GetTicksMsec() / 1000.0;
            _fade.Color = new Color(0, 0, 0, Mathf.Clamp((float)(left / 0.35), 0, 1));
            if (left <= 0) _fade.Visible = false;
        }
    }

    private Vector3 _currentLook = new(0, 1.3f, 0);

    // ------------------------------------------------------------------ the window
    private PicButton Tile(Vector2 pos, Control parent)
    {
        var b = new PicButton(new Vector2(52, 65)) { Position = pos };
        parent.AddChild(b);
        return b;
    }

    private Label RowLabel(Control parent, string text, float y)
    {
        var l = L2Ui.Label(text, 17, L2Ui.Gold, true);
        l.HorizontalAlignment = HorizontalAlignment.Right;
        l.Position = new Vector2(0, y - 26);
        l.Size = new Vector2(363, 22);
        parent.AddChild(l);
        return l;
    }

    private void BuildWindow()
    {
        // title
        var title = L2Ui.Label(Lang.T("Create"), 30, Colors.White, true);
        title.Position = new Vector2(18, 14);
        AddChild(title);

        // right panel in the client's design units (375 wide, rows of 102), scaled to the screen
        _right = new Control { MouseFilter = MouseFilterEnum.Pass };
        _right.AnchorLeft = _right.AnchorRight = 1;
        _right.OffsetLeft = -375; _right.OffsetRight = 0; _right.OffsetTop = 34; _right.OffsetBottom = 34 + 620;
        _right.PivotOffset = new Vector2(375, 0);
        _right.Scale = new Vector2(K, K);
        AddChild(_right);
        var band = new GradientTexture2D
        {
            Gradient = new Gradient { Colors = new[] { new Color(0, 0, 0, 0), new Color(0.02f, 0.04f, 0.07f, 0.78f) }, Offsets = new[] { 0f, 0.5f } },
            FillFrom = new Vector2(0, 0), FillTo = new Vector2(1, 0), Width = 128, Height = 4,
        };
        for (int r = 0; r < 6; r++)
        {
            _right.AddChild(new TextureRect { Texture = band, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, Position = new Vector2(0, r * 102 - 34 + 2), Size = new Vector2(375, 100), MouseFilter = MouseFilterEnum.Ignore });
            _right.AddChild(new ColorRect { Color = new Color(1, 1, 1, 0.10f), Position = new Vector2(60, r * 102 + 66), Size = new Vector2(315, 1), MouseFilter = MouseFilterEnum.Ignore });
        }
        const float Y0 = 23;
        RowLabel(_right, Lang.T("Race"), Y0);
        RowLabel(_right, "Class", Y0 + 102);
        RowLabel(_right, "Sex", Y0 + 204);
        _faceLabel = RowLabel(_right, "Face", Y0 + 306);
        _hairLabel = RowLabel(_right, Lang.T("Hairstyle"), Y0 + 408);
        _colorLabel = RowLabel(_right, "Hair color", Y0 + 510);
        for (int i = 0; i < 6; i++)
        {
            int race = i;
            var b = Tile(new Vector2(71 + 48 * i, Y0), _right);
            b.BgUp = LobbyUi.Pic($"race{i}_up"); b.BgSel = LobbyUi.Pic($"race{i}_sel"); b.BgOver = LobbyUi.Pic($"race{i}_over");
            b.Pressed += () => Select(race: race, job: JobAvailable(race, _job) ? _job : 0, sex: _sex);
            _raceButtons[i] = b;
        }
        var tileUp = LobbyUi.Pic("sub_1"); var tileSel = LobbyUi.Pic("sub_991");
        (int Up, int Sel)[] jobGlyphs = { (1008, 1012), (1001, 1005) };
        for (int i = 0; i < 2; i++)
        {
            int job = i;
            var b = Tile(new Vector2(263 + 48 * i, Y0 + 102), _right);
            b.BgUp = tileUp; b.BgSel = tileSel; b.FgUp = LobbyUi.Pic($"sub_{jobGlyphs[i].Up}"); b.FgSel = LobbyUi.Pic($"sub_{jobGlyphs[i].Sel}");
            b.Pressed += () => Select(race: _race, job: job, sex: _sex);
            _jobButtons[i] = b;
        }
        (int Up, int Sel)[] sexGlyphs = { (994, 998), (986, 990) };
        for (int i = 0; i < 2; i++)
        {
            int sex = i;
            var b = Tile(new Vector2(263 + 48 * i, Y0 + 204), _right);
            b.BgUp = tileUp; b.BgSel = tileSel; b.FgUp = LobbyUi.Pic($"sub_{sexGlyphs[i].Up}"); b.FgSel = LobbyUi.Pic($"sub_{sexGlyphs[i].Sel}");
            b.Pressed += () => Select(race: _race, job: _job, sex: sex);
            _sexButtons[i] = b;
        }
        _faceBox = new Control { Position = new Vector2(0, Y0 + 306), MouseFilter = MouseFilterEnum.Pass };
        _hairBox = new Control { Position = new Vector2(0, Y0 + 408), MouseFilter = MouseFilterEnum.Pass };
        _colorBox = new Control { Position = new Vector2(0, Y0 + 510), MouseFilter = MouseFilterEnum.Pass };
        _right.AddChild(_faceBox); _right.AddChild(_hairBox); _right.AddChild(_colorBox);

        _left = new Control { MouseFilter = MouseFilterEnum.Pass, Position = new Vector2(10, 70), Size = new Vector2(330, 480), Scale = new Vector2(K, K) };
        AddChild(_left);

        BuildBottom();
        _busy = L2Ui.Label("", 20, Colors.White, true);
        _busy.SetAnchorsPreset(LayoutPreset.FullRect);
        _busy.HorizontalAlignment = HorizontalAlignment.Center;
        _busy.VerticalAlignment = VerticalAlignment.Center;
        _busy.Visible = false;
        AddChild(_busy);
        _fade = new ColorRect { Color = Colors.Black, MouseFilter = MouseFilterEnum.Ignore, Visible = false };
        _fade.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(_fade);
        // drag over the stage turns the character
        var drag = new Control { MouseFilter = MouseFilterEnum.Stop };
        drag.SetAnchorsPreset(LayoutPreset.FullRect);
        drag.GuiInput += e =>
        {
            if (e is InputEventMouseMotion { ButtonMask: MouseButtonMask.Left } m) _yawTarget += m.Relative.X * 0.012f;
        };
        AddChild(drag);
        MoveChild(drag, 0);
    }

    private void BuildBottom()
    {
        var box = new Control { MouseFilter = MouseFilterEnum.Pass };
        box.AnchorLeft = box.AnchorRight = 0.5f; box.AnchorTop = box.AnchorBottom = 1;
        box.OffsetLeft = -150; box.OffsetRight = 150; box.OffsetTop = -178; box.OffsetBottom = -6;
        AddChild(box);
        var nameLabel = L2Ui.Label(Lang.T("Character name"), 17, L2Ui.Gold, true);
        nameLabel.HorizontalAlignment = HorizontalAlignment.Center;
        nameLabel.Position = new Vector2(0, 0); nameLabel.Size = new Vector2(300, 22);
        box.AddChild(nameLabel);
        _name = new LineEdit { PlaceholderText = "", MaxLength = 16, Position = new Vector2(30, 24), Size = new Vector2(190, 30), Alignment = HorizontalAlignment.Center };
        _name.AddThemeFontSizeOverride("font_size", 16);
        if (LobbyUi.Pic("sub_977") is { } n1)
            _name.AddThemeStyleboxOverride("normal", new StyleBoxTexture { Texture = n1, TextureMarginLeft = 14, TextureMarginRight = 14, TextureMarginTop = 8, TextureMarginBottom = 8 });
        if (LobbyUi.Pic("sub_981") is { } n2)
            _name.AddThemeStyleboxOverride("focus", new StyleBoxTexture { Texture = n2, TextureMarginLeft = 14, TextureMarginRight = 14, TextureMarginTop = 8, TextureMarginBottom = 8 });
        _name.TextChanged += _ => ValidateName(showEmpty: false);
        box.AddChild(_name);
        var accept = ImageButton(new Vector2(46, 19), 936, 939, 941, "Check", () => ValidateName(showEmpty: true));
        accept.Position = new Vector2(226, 30);
        accept.Size = new Vector2(52, 24);
        box.AddChild(accept);
        _status = L2Ui.Label("", 13, new Color(1, 0.55f, 0.45f), true);
        _status.HorizontalAlignment = HorizontalAlignment.Center;
        _status.Position = new Vector2(-40, 56); _status.Size = new Vector2(380, 18);
        box.AddChild(_status);
        // rotate left / right, zoom
        var left = ImageButton(new Vector2(35, 33), 949, 951, 953, "", () => { _yawTarget -= 0.6f; });
        left.Position = new Vector2(82, 78);
        var zoom = ImageButton(new Vector2(35, 33), 963, 965, 967, "", () => { _zoomed = !_zoomed; FrameCamera(); });
        zoom.Position = new Vector2(132, 78);
        var right = ImageButton(new Vector2(35, 33), 956, 958, 960, "", () => { _yawTarget += 0.6f; });
        right.Position = new Vector2(183, 78);
        box.AddChild(left); box.AddChild(zoom); box.AddChild(right);
        // create / exit
        var create = ImageButton(new Vector2(128, 46), 897, 902, 904, "Finish", () => OnCreate());
        create.Position = new Vector2(10, 118);
        create.Size = new Vector2(280, 46);
        box.AddChild(create);
        _createBg = create.GetChild<TextureRect>(0);
        var exit = ImageButton(new Vector2(128, 32), 1057, 1061, 1064, "Exit", () => Back?.Invoke());
        exit.AnchorTop = exit.AnchorBottom = 1;
        exit.OffsetLeft = 12; exit.OffsetRight = 132; exit.OffsetTop = -44; exit.OffsetBottom = -12;
        AddChild(exit);
    }

    /// <summary>A button of the client's pictures (up / over / down) with a caption.</summary>
    internal static Control ImageButton(Vector2 size, int up, int over, int down, string text, Action press)
    {
        var root = new Control { Size = size, CustomMinimumSize = size, MouseFilter = MouseFilterEnum.Stop };
        var img = new TextureRect { Texture = LobbyUi.Pic($"sub_{up}"), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = MouseFilterEnum.Ignore };
        img.SetAnchorsPreset(LayoutPreset.FullRect);
        root.AddChild(img);
        var label = L2Ui.Label(text, 15, Colors.White, true);
        label.SetAnchorsPreset(LayoutPreset.FullRect);
        // the art sits off-centre in its canvas (transparent margins): the text is centred on the painted part
        if (img.Texture?.GetImage() is { } art && art.GetUsedRect() is { Size.X: > 0 } used && used.Size != art.GetSize())
        {
            float w = art.GetWidth(), h = art.GetHeight();
            label.AnchorLeft = used.Position.X / w; label.AnchorRight = (used.Position.X + used.Size.X) / w;
            label.AnchorTop = used.Position.Y / h; label.AnchorBottom = (used.Position.Y + used.Size.Y) / h;
            label.OffsetLeft = label.OffsetRight = label.OffsetTop = label.OffsetBottom = 0;
        }
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.VerticalAlignment = VerticalAlignment.Center;
        root.AddChild(label);
        root.MouseEntered += () => img.Texture = LobbyUi.Pic($"sub_{over}");
        root.MouseExited += () => img.Texture = LobbyUi.Pic($"sub_{up}");
        root.GuiInput += e =>
        {
            if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left } b)
            {
                img.Texture = LobbyUi.Pic($"sub_{(b.Pressed ? down : over)}");
                if (b.Pressed) press();
            }
        };
        return root;
    }

    // ------------------------------------------------------------------ choices
    private void Select(int race, int job, int sex, bool first = false)
    {
        bool raceChanged = race != _race || first;
        _race = race; _job = job; _sex = sex;
        if (raceChanged) { _face = _hair = _color = 0; }
        else if (job != _lastJob || sex != _lastSex) { _face = _hair = _color = 0; }
        _lastJob = job; _lastSex = sex;
        for (int i = 0; i < 6; i++) _raceButtons[i].Selected = i == race;
        for (int i = 0; i < 2; i++)
        {
            _jobButtons[i].Selected = i == job;
            _jobButtons[i].Enabled = JobAvailable(race, i);
            _sexButtons[i].Selected = i == sex;
        }
        if (raceChanged && !first) { _fade.Visible = true; _fadeUntil = Time.GetTicksMsec() / 1000.0 + 0.35; }
        if (raceChanged) { StageRace(); _yawTarget = _yaw = 0.35f; }
        RebuildLooks();
        BuildInfo();
        Dress(flourish: !first);
    }

    private int _lastJob = -1, _lastSex = -1;

    private void RebuildLooks()
    {
        string key = StripKey(_race, _job, _sex);
        int styles = HairStyles(_race, _job, _sex), colors = HairColors(_race, _job, _sex);
        (_faceButtons, _) = Strip(_faceBox, "face", key, 3, _face, i => { _face = i; Appearance(); });
        (_hairButtons, _) = Strip(_hairBox, "hair", key, styles, _hair, i => { _hair = i; Appearance(); });
        (_colorButtons, _) = Strip(_colorBox, "color", key, colors, _color, i => { _color = i; Appearance(); });
        _hairLabel.Visible = styles > 0;
        _colorLabel.Visible = colors > 0;
        if (styles == 0) _hair = 0;
        if (colors == 0) _color = 0;
    }

    private (PicButton[], int) Strip(Control box, string kind, string key, int count, int selected, Action<int> pick)
    {
        foreach (var c in box.GetChildren()) c.QueueFree();
        var list = new PicButton[count];
        string upName = $"{kind}_{key}_up", selName = $"{kind}_{key}_sel", overName = $"{kind}_{key}_over";
        for (int i = 0; i < count; i++)
        {
            int index = i;
            var b = Tile(new Vector2(311 - 48 * (count - 1 - i), 0), box);
            b.BgUp = LobbyUi.Cell(upName, i); b.BgSel = LobbyUi.Cell(selName, i); b.BgOver = LobbyUi.Cell(overName, i);
            b.Selected = i == selected;
            b.Pressed += () =>
            {
                pick(index);
                for (int k = 0; k < count; k++) list[k].Selected = k == index;
            };
            list[i] = b;
        }
        return (list, count);
    }

    private void Appearance()
    {
        Dress(flourish: false);
    }

    private void Dress(bool flourish)
    {
        var actor = ActorFor(_race, _job, _sex);
        if (!ReferenceEquals(actor, _actor))
        {
            _actor.Visible = false;
            _actor = actor;
            actor.Visible = true;
        }
        actor.Rotation = new Vector3(0, _yaw, 0);
        actor.Visible = true;
        // a model kept from before is shown at once; the look is changed only when it differs
        actor.DressOnce(_race, _sex, ClassOf(_race, _job, _sex), OutfitOf(_race, _job, _sex), new PlayerLook.Appearance(_hair, _color, _face));
        if (flourish) { if (actor.IsLoaded) actor.Flourish(); else actor.Loaded += OnceFlourish; }
        FrameCamera();
        UpdateCreate();
    }

    private void OnceFlourish()
    {
        _actor.Loaded -= OnceFlourish;
        _actor.Flourish();
    }

    private int[] OutfitOf(int race, int job, int sex) => _outfits!.TryGetValue((race, job, sex), out var outfit) ? outfit : Array.Empty<int>();

    private LobbyActor ActorFor(int race, int job, int sex)
    {
        if (_actors.TryGetValue((race, job, sex), out var a)) return a;
        a = new LobbyActor { Visible = false };
        a.Loaded += FrameCameraIfCurrent;
        Stage.AddChild(a);
        _actors[(race, job, sex)] = a;
        return a;
    }

    private void FrameCameraIfCurrent() => FrameCamera();

    /// <summary>Dresses the other variants in the background (one in a moment), so that choosing them is instant.</summary>
    private void Preload()
    {
        var todo = new Queue<(int, int, int)>(_outfits!.Keys.OrderBy(k => k.Item1 == _race ? 0 : 1));
        void Next()
        {
            if (!IsInstanceValid(this) || todo.Count == 0) return;
            var (race, job, sex) = todo.Dequeue();
            PlayerLook.Preload(BodyOf(race, job, sex));
            if (!_actors.ContainsKey((race, job, sex)))
                ActorFor(race, job, sex).DressOnce(race, sex, ClassOf(race, job, sex), OutfitOf(race, job, sex), new PlayerLook.Appearance(0, 0, 0));
            GetTree().CreateTimer(0.35).Timeout += Next;
        }
        GetTree().CreateTimer(1.0).Timeout += Next;
    }

    // ------------------------------------------------------------------ left panel: the race
    private static TextureRect Img(Texture2D? tex, Vector2 size)
    {
        // ExpandMode first: a set size would be raised to the texture's own size otherwise
        return new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, Texture = tex, CustomMinimumSize = size, MouseFilter = MouseFilterEnum.Ignore };
    }

    private void BuildInfo()
    {
        foreach (var c in _left.GetChildren()) c.QueueFree();
        var names = GameView.LoadTable("sysstrings.tsv", 1);
        var skillNames = GameView.LoadTable("skillnames.tsv", 2);
        var panel = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore };
        panel.Position = new Vector2(0, 0);
        panel.Size = new Vector2(330, 10);
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.02f, 0.04f, 0.07f, 0.62f), BorderColor = new Color(1, 1, 1, 0.12f), BorderWidthTop = 1, BorderWidthBottom = 1,
            CornerRadiusTopRight = 6, CornerRadiusBottomRight = 6, ContentMarginLeft = 12, ContentMarginRight = 10, ContentMarginTop = 6, ContentMarginBottom = 10,
        });
        _left.AddChild(panel);
        var box = new VBoxContainer { CustomMinimumSize = new Vector2(300, 0), MouseFilter = MouseFilterEnum.Ignore };
        box.AddThemeConstantOverride("separation", 5);
        panel.AddChild(box);
        // race logo and name
        var head = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        head.AddThemeConstantOverride("separation", 6);
        head.AddChild(Img(LobbyUi.Pic($"sub_{1082 + 2 * _race}"), new Vector2(64, 44)));
        var raceName = L2Ui.Label(names.GetValueOrDefault(RaceNames[_race], ""), 30, LobbyUi.RaceColors[_race].Lerp(Colors.White, 0.35f), true);
        raceName.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        head.AddChild(raceName);
        box.AddChild(head);
        var desc = new RichTextLabel { BbcodeEnabled = true, FitContent = true, ScrollActive = false, CustomMinimumSize = new Vector2(300, 0), MouseFilter = MouseFilterEnum.Ignore };
        desc.AddThemeFontSizeOverride("normal_font_size", 13);
        desc.AddThemeColorOverride("default_color", new Color(0.82f, 0.84f, 0.9f));
        desc.Text = Regex.Replace(names.GetValueOrDefault(2706 + _race, ""), @"<font color='?(#\w+)'?>(.*?)</font>", "[color=$1]$2[/color]");
        box.AddChild(desc);
        box.AddChild(Header(names.GetValueOrDefault(2712, "")));
        box.AddChild(Sub(names.GetValueOrDefault(2713, "")));
        if (BasicSkills[_race].Length == 0) box.AddChild(SkillRow(null, Lang.T("None")));
        else foreach (int s in BasicSkills[_race]) box.AddChild(SkillRow(s, skillNames.GetValueOrDefault(s, "")));
        box.AddChild(Sub(names.GetValueOrDefault(2714, "")));
        var grid = new GridContainer { Columns = 2, MouseFilter = MouseFilterEnum.Ignore };
        grid.AddThemeConstantOverride("h_separation", 8);
        grid.AddThemeConstantOverride("v_separation", 3);
        foreach (int s in AwakenSkills[_race]) grid.AddChild(SkillRow(s, skillNames.GetValueOrDefault(s, "")));
        box.AddChild(grid);
        box.AddChild(Header(names.GetValueOrDefault(_job == 0 ? 2715 : 2716, "")));
        var t = TemplateOf(_race, _job, _sex);
        if (t is not null)
        {
            var stats = new GridContainer { Columns = 4, MouseFilter = MouseFilterEnum.Ignore };
            stats.AddThemeConstantOverride("h_separation", 14);
            string[] stat = { "STR", "DEX", "CON", "INT", "WIT", "MEN" };
            int[] order = { 0, 3, 1, 4, 2, 5 };   // as the client: STR INT / DEX WIT / CON MEN
            foreach (int s in order)
            {
                var l = L2Ui.Label(stat[s], 14, new Color(0.7f, 0.75f, 0.85f)); l.CustomMinimumSize = new Vector2(44, 0);
                stats.AddChild(l);
                var v = L2Ui.Label(t.Recommended(s).ToString(), 14, L2Ui.Gold); v.CustomMinimumSize = new Vector2(40, 0);
                stats.AddChild(v);
            }
            box.AddChild(stats);
        }
    }

    private static Control Header(string text)
    {
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 6);
        row.AddChild(Img(LobbyUi.Pic("sub_1097"), new Vector2(18, 16)));
        row.AddChild(L2Ui.Label(text, 16, new Color(0.95f, 0.93f, 0.85f), true));
        return row;
    }

    private static Control Sub(string text) => L2Ui.Label(text, 13, new Color(0.8f, 0.82f, 0.9f));

    private static Control SkillRow(int? skill, string text)
    {
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(140, 24) };
        row.AddThemeConstantOverride("separation", 6);
        if (skill is int id && (GameView.SkillIcon(id) ?? Assets.LoadTexture($"icons/skill{id:D4}.png")) is { } icon) row.AddChild(Img(icon, new Vector2(24, 24)));
        else row.AddChild(Img(null, new Vector2(skill is null ? 8 : 24, 24)));
        var l = L2Ui.Label(text, 13, new Color(0.9f, 0.9f, 0.95f));
        l.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        l.CustomMinimumSize = new Vector2(100, 0);
        l.ClipText = true;
        l.TooltipText = text;
        row.AddChild(l);
        return row;
    }

    // ------------------------------------------------------------------ the name
    /// <summary>What the server accepts (CheckCharacterName for the Russian client): Latin letters, digits and
    /// Cyrillic letters (А-я, no Ё), 1 to 16 of them, not Latin and Cyrillic together.</summary>
    public static string? NameError(string name)
    {
        if (name.Length == 0) return "Enter a character name.";
        if (name.Length > 16) return "At most 16 characters.";
        bool latin = false, cyrillic = false;
        foreach (char ch in name)
        {
            if (ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z') latin = true;
            else if (ch is >= 'А' and <= 'я') cyrillic = true;
            else if (ch is not (>= '0' and <= '9')) return "Only letters and digits are allowed.";
        }
        if (latin && cyrillic) return "Do not mix Cyrillic and Latin letters.";
        return null;
    }

    private bool ValidateName(bool showEmpty)
    {
        string name = _name.Text.Trim();
        string? error = NameError(name);
        _status.Text = error is not null && (showEmpty || name.Length > 0) ? Lang.T(error) : "";
        _status.AddThemeColorOverride("font_color", new Color(1, 0.55f, 0.45f));
        UpdateCreate();
        return error is null;
    }

    private void UpdateCreate()
    {
        if (_createBg is null) return;
        bool ok = NameError(_name.Text.Trim()) is null && TemplateOf(_race, _job, _sex) is not null && !_busy.Visible;
        _createBg.GetParent<Control>().Modulate = ok ? Colors.White : new Color(1, 1, 1, 0.45f);
    }

    private void OnCreate()
    {
        if (_busy.Visible) return;
        string name = _name.Text.Trim();
        if (!ValidateName(showEmpty: true)) return;
        var template = TemplateOf(_race, _job, _sex);
        if (template is null) { Error("This character is unavailable."); return; }
        CreateRequested?.Invoke(new Request(name, _race, _sex, template.Class, _hair, _color, _face, template));
    }

    // ------------------------------------------------------------------ the answer of the server
    public void SetBusy(string? message)
    {
        _busy.Visible = message is not null;
        _busy.Text = Lang.T(message ?? "");
        UpdateCreate();
    }

    public void Error(string text)
    {
        _status.Text = Lang.T(text);
        _status.AddThemeColorOverride("font_color", new Color(1, 0.55f, 0.45f));
    }

    /// <summary>The server's reason of a refused creation.</summary>
    public static string ReasonText(int reason) => reason switch
    {
        1 => "Too many characters on the account.",
        2 => "That name is taken. Choose another.",
        3 => "The name is too long.",
        4 => "Invalid character name.",
        5 => "Character creation is closed right now.",
        7 => "Do not mix Cyrillic and Latin letters.",
        8 => "No free character slots.",
        _ => "Could not create the character.",
    };
}
