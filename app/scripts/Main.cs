using System.Linq;
using System;
using System.Threading.Tasks;
using Godot;
using L2Net;

// Entry point: login screen -> character list -> game. Keeps the credentials in memory for the automatic
// reconnect (bus rides: the network drops often). The password is saved on the phone only when asked to.

public partial class Main : Node
{
    private const string SettingsPath = "user://settings.cfg";

    private CanvasLayer _ui = null!;
    private Control? _screen;
    private Label? _status;
    private GameView? _game;
    private GameClient? _client;

    // Several characters in one client (up to 3). _game, _client, _account, _password and _character always mirror the ACTIVE one,
    // so the existing flows (reconnect, restart, relog, logout) keep working on it; the others wait with their view out of the scene.
    private sealed class Session
    {
        public GameClient Client = null!;
        public GameView? View;
        public string Account = "", Password = "", Character = "";
        public bool Lost;
    }
    private readonly System.Collections.Generic.List<Session> _sessions = new();
    private Session? _current;
    private const int MaxSessions = 3;
    /// <summary>The login on screen is for one more window; the active one waits (Cancel returns to it).</summary>
    private bool _adding;

    private string _host = ProjectSettings.GetSetting("l2/server_host", "127.0.0.1").AsString();   // project.godot [l2] server_host; dedicated GF = 135.148.136.157
    private string _protocol = ProjectSettings.GetSetting("l2/protocol", "87").AsString();          // 87 = GF NetPro; 414 = GoD
    private string _account = "";
    private string _password = "";
    private string _character = "";
    private bool _remember;
    private bool _leaving;
    private int _reconnectAttempts;
    private const int ReconnectTries = 10;
    private const double ReconnectDelay = 5;
    private ScrollContainer? _scroll;
    /// <summary>Saved accounts: name -> (password if remembered, last character).</summary>
    private readonly System.Collections.Generic.SortedDictionary<string, (string Password, string Character)> _accounts = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The last session ended without leaving (the app was killed or crashed): enter again on start.</summary>
    private bool _wasInGame;
    /// <summary>Accounts with the character entered last, newest first: the saved-accounts list shows one line per pair, so two
    /// characters of one account are two lines and one login does not replace the other.</summary>
    private readonly System.Collections.Generic.List<(string Account, string Character)> _recent = new();
    private void NoteRecent(string account, string character)
    {
        if (account.Length == 0 || character.Length == 0) return;
        _recent.RemoveAll(r => string.Equals(r.Account, account, StringComparison.OrdinalIgnoreCase) && string.Equals(r.Character, character, StringComparison.OrdinalIgnoreCase));
        _recent.Insert(0, (account, character));
        if (_recent.Count > 12) _recent.RemoveRange(12, _recent.Count - 12);
    }

    /// <summary>A window that is really there: its view exists and its connection runs (a window whose connection was lost or that was
    /// left half way is a ghost: it is neither listed as one of my windows nor answered Yes for).</summary>
    private bool IsLive(Session s) => !s.Lost && s.Client.Running && s.View is { } v && IsInstanceValid(v);

    /// <summary>Windows that are gone (their view freed, their connection closed) leave the list.</summary>
    private void PruneGhosts()
    {
        _sessions.RemoveAll(s =>
        {
            bool ghost = s != _current && !s.Lost && (!s.Client.Running || s.View is null || !IsInstanceValid(s.View));
            if (ghost) FollowRegistry.Remove(s.Client.World.Me.ObjectId);
            return ghost;
        });
    }

    /// <summary>A character that a window of this client already plays: it cannot be entered a second time.</summary>
    private Session? SessionOf(string character)
    {
        PruneGhosts();
        return _sessions.Find(s => string.Equals(s.Character, character, StringComparison.OrdinalIgnoreCase));
    }

    public override void _Process(double delta)
    {
        // the characters out of the scene go on with their automation
        foreach (var s in _sessions)
            if (s != _current && !s.Lost && s.View is { } bg && IsInstanceValid(bg) && bg.Suspended) bg.BackgroundTick(delta);
        if (_scroll == null || !IsInstanceValid(_scroll)) return;
        // Desktop (Windows/ANGLE): VirtualKeyboardGetHeight() logs a WARNING+stack every frame and freezes the editor.
        // Only query the OS keyboard inset on mobile.
        if (OS.GetName() is not ("Android" or "iOS")) return;
        // Keyboard height comes in window pixels; the UI works in canvas units (stretch mode expand).
        int keyboard = DisplayServer.VirtualKeyboardGetHeight();
        float scale = GetViewport().GetVisibleRect().Size.Y / Math.Max(1, DisplayServer.WindowGetSize().Y);
        float bottom = -keyboard * scale;
        if (Math.Abs(_scroll.OffsetBottom - bottom) > 0.5f)
        {
            _scroll.OffsetBottom = bottom;
            if (GetViewport().GuiGetFocusOwner() is Control focus) _scroll.CallDeferred(ScrollContainer.MethodName.EnsureControlVisible, focus);
        }
    }

    public override void _Ready()
    {
        CrashReport.Install();
        // the game files come from the server (AssetSync, when l2/assets_url is set): bring the folder up to date first
        if (AssetSync.IfNeeded() is { } sync)
        {
            sync.Done += () => { sync.QueueFree(); Start(); };
            AddChild(sync);
            return;
        }
        Start();
    }

    private void Start()
    {
        // check of the report: L2_CRASHTEST=1 throws on a thread (the next start shows the report)
        if (System.Environment.GetEnvironmentVariable("L2_CRASHTEST") == "1") new System.Threading.Thread(() => throw new System.IO.IOException("Broken pipe (test)")).Start();
        if (System.Environment.GetEnvironmentVariable("L2_SERVER_HOST") is { Length: > 0 } envHost) _host = envHost;
        if (System.Environment.GetEnvironmentVariable("L2_PROTOCOL") is { Length: > 0 } envProto) _protocol = envProto;
        GameClient.ConfigureProtocol(_protocol);
        _ui = new CanvasLayer { Layer = 10 };
        AddChild(_ui);
        if (CrashReport.TakePending() is { } crash) CallDeferred(nameof(ShowCrash), crash);
        LoadSettings();
        GameSettings.Load();
        // Default UI language from project.godot [l2] language; saved game.cfg still wins once set.
        if (ProjectSettings.HasSetting("l2/language"))
        {
            string lang = ProjectSettings.GetSetting("l2/language", "es").AsString();
            if (lang == "ru") lang = "en"; // legacy Russian UI → English
            if (lang is "es" or "en") GameSettings.Language = lang;
        }
        // Sysmsg table before EnterWorld — welcome Say2 uses Message=id (#34) and needs FormatSystemMessage ready.
        GameView.EnsureSysMsgWiring();
        AddChild(new Audio { Name = "Audio" });   // music and sounds of the client, for every screen
        // Desktop check without a server: L2_REPLAY=<capture.bin> [L2_REPLAY_SKIP=n] [L2_SHOT=png, L2_QUIT=1].
        // Desktop model check: L2_MODEL=<file under assets> [L2_ANIM=prefix] L2_SHOT=png.
        // Tool: L2_ETCBAKE=1 converts every world texture (assets/stex) to ETC2 files (assets/stex_etc/<name>.e2: w, h, format, mips, data):
        // the phone's build cannot compress at run time, so it loads these (a quarter of the memory of RGBA8 in the video memory).
        if (System.Environment.GetEnvironmentVariable("L2_ETCBAKE") is { Length: > 0 })
        {
            EtcBake.Run();
            GetTree().Quit();
            return;
        }
        string? model = System.Environment.GetEnvironmentVariable("L2_MODEL");
        if (!string.IsNullOrEmpty(model))
        {
            ShowModel(model);
            return;
        }
        // desktop check of the character screens without a server: L2_LOBBY=create|hall [L2_RACE=n L2_JOB=n L2_SEX=n] L2_SHOT=png
        if (System.Environment.GetEnvironmentVariable("L2_LOBBY") is { Length: > 0 } lobby)
        {
            ShowLobbyCheck(lobby);
            return;
        }
        string? replay = System.Environment.GetEnvironmentVariable("L2_REPLAY");
        if (!string.IsNullOrEmpty(replay))
        {
            int.TryParse(System.Environment.GetEnvironmentVariable("L2_REPLAY_SKIP"), out int skip);
            _game = new GameView(new Replay(replay, skip), double.TryParse(System.Environment.GetEnvironmentVariable("L2_SHOTAT"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var shotAt) ? shotAt : 8);
            AddChild(_game);
            return;
        }
        ShowLogin("");
        if (_wasInGame && _remember && _password.Length > 0 && _character.Length > 0 && System.Environment.GetEnvironmentVariable("L2_SHOT") is null)
        {
            // the game was closed without leaving (crash, killed): enter the same character again
            _reconnectAttempts = 1;
            _status!.Text = $"Restoring login: {_character}...";
            Connect(selectCharacter: false);
        }
        // desktop check of the login screen: L2_SHOT=<png> with L2_QUIT=1
        if (System.Environment.GetEnvironmentVariable("L2_SHOT") is { } shot && System.Environment.GetEnvironmentVariable("L2_QUIT") == "1")
            GetTree().CreateTimer(2).Timeout += () => { GetViewport().GetTexture().GetImage().SavePng(shot); GetTree().Quit(); };
    }

    private void ShowCrash(string text) => CrashReport.Show(this, text);

    private void ShowLobbyCheck(string what)
    {
        int Env(string name) => int.TryParse(System.Environment.GetEnvironmentVariable(name), out int v) ? v : 0;
        if (what == "create")
        {
            var t = new System.Collections.Generic.List<ClassTemplate>();
            foreach (var (race, cls) in new[] { (0, 0), (0, 10), (1, 18), (1, 25), (2, 31), (2, 38), (3, 44), (3, 49), (4, 53), (5, 123), (5, 124) })
                t.Add(new ClassTemplate(race, cls, new[] { 99, 88, 40, 99, 55, 40, 99, 82, 40, 99, 39, 40, 99, 39, 40, 99, 38, 40 }));
            var create = new CharCreateScreen(t);
            SetLobby(create, create.Stage);
            create.Check(Env("L2_RACE"), Env("L2_JOB"), Env("L2_SEX"));
        }
        else
        {
            var slots = new System.Collections.Generic.List<CharacterSlot>();
            var rows = System.IO.File.ReadAllLines(Assets.PathOf("lobby/create.tsv")).Select(l => l.Split('	')).ToList();
            int count = Math.Max(1, Env("L2_COUNT") == 0 ? 5 : Env("L2_COUNT"));
            for (int i = 0; i < count; i++)
            {
                var r = rows[(i * 3 + 1) % rows.Count];
                var items = r.Skip(7).Take(6).Select(int.Parse).Where(v => v > 0).ToArray();
                slots.Add(new CharacterSlot(i, "Hero" + i, i, 20 + i, int.Parse(r[3]), int.Parse(r[2]), int.Parse(r[0]), 0, 0, 0, items));
            }
            if (System.Environment.GetEnvironmentVariable("L2_EMPTY") == "1") slots.Clear();
            var select = new CharSelectScreen(slots, 7);
            SetLobby(select, select.Stage);
        }
        GetTree().CreateTimer(7).Timeout += () =>
        {
            if (System.Environment.GetEnvironmentVariable("L2_SHOT") is { } shot) GetViewport().GetTexture().GetImage().SavePng(shot);
            if (System.Environment.GetEnvironmentVariable("L2_QUIT") != "0") GetTree().Quit();
        };
    }

    private void ShowModel(string file)
    {
        var root = new Node3D();
        AddChild(root);
        root.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-40, 30, 0) });
        root.AddChild(new WorldEnvironment { Environment = new Godot.Environment { BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color(0.4f, 0.5f, 0.6f), AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Colors.White, AmbientLightEnergy = 0.5f } });
        NpcModels.GetFile(file, scene =>
        {
            if (scene is null) { GD.Print("no model"); GetTree().Quit(); return; }
            var inst = scene.Instantiate<Node3D>();
            root.AddChild(inst);
            // L2_DRESS=item ids: armor and weapons on a player model
            var dress = System.Environment.GetEnvironmentVariable("L2_DRESS");
            if (!string.IsNullOrEmpty(dress))
            {
                var items = dress.Split(',').Select(int.Parse).ToList();
                var lk = (System.Environment.GetEnvironmentVariable("L2_LOOK") ?? "").Split(',');
                PlayerLook.Appearance? look = lk.Length == 3 ? new PlayerLook.Appearance(int.Parse(lk[0]), int.Parse(lk[1]), int.Parse(lk[2])) : null;
                PlayerLook.Apply(inst, System.IO.Path.GetFileNameWithoutExtension(file), items, look, 0);
            }
            // L2_FX=effect classes: client effects on the model (desktop check of the effect player)
            // L2_FXT=seconds: one play, shot that long after its start (the shot is taken 3 s after loading)
            float fxt = float.TryParse(System.Environment.GetEnvironmentVariable("L2_FXT"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ft) ? ft : -1;
            foreach (var fx in (System.Environment.GetEnvironmentVariable("L2_FX") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                float fxc = float.TryParse(System.Environment.GetEnvironmentVariable("L2_FXC"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var fc) ? fc : 1.5f;   // L2_FXC: the effect's height above the feet
                if (fxt < 0) { FxPlayer.Spawn(fx, inst, 1f, 0, loop: true, center: fxc); continue; }
                string f1 = fx;
                GetTree().CreateTimer(Math.Max(0.01, 3 - fxt)).Timeout += () => FxPlayer.Spawn(f1, inst, 1f, 0, false, fxc, 1.5f);
            }
            // L2_LOOKAT=x,y,z: the head turns toward that point (model space, the model faces -X here)
            if (System.Environment.GetEnvironmentVariable("L2_LOOKAT") is { } la)
            {
                var v = la.Split(',').Select(s => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                var body = new Node3D { Rotation = new Vector3(0, Mathf.Pi, 0) };
                root.AddChild(body);
                var look = HeadLook.Attach(inst, body);
                var point = new Vector3(v[0], v[1], v[2]);
                if (look is not null) look.Target = () => point;
                var mark = new MeshInstance3D { Mesh = new SphereMesh { Radius = 0.15f, Height = 0.3f }, Position = point };
                root.AddChild(mark);
            }
            var anim = System.Environment.GetEnvironmentVariable("L2_ANIM");
            foreach (var p in NpcModels.FindAll<AnimationPlayer>(inst))
            {
                GD.Print("animations: " + string.Join(", ", p.GetAnimationList()));
                foreach (var n in p.GetAnimationList()) if (anim != null && n.ToLowerInvariant().StartsWith(anim)) { p.Play(n); break; }
            }
            var aabb = new Aabb();
            bool first = true;
            foreach (var mi in NpcModels.FindAll<MeshInstance3D>(inst))
            {
                var b = mi.GlobalTransform * mi.GetAabb();
                aabb = first ? b : aabb.Merge(b);
                first = false;
            }
            GD.Print($"aabb {aabb}");
            float size = Math.Max(aabb.Size.Y, Math.Max(aabb.Size.X, aabb.Size.Z));
            var cam = new Camera3D { Current = true };
            root.AddChild(cam);
            var c = aabb.GetCenter();
            var head = new Vector3(c.X, aabb.End.Y - size * 0.07f, c.Z);
            string camdir = System.Environment.GetEnvironmentVariable("L2_CAMDIR") ?? "";
            if (camdir.StartsWith("h"))
            {
                // close-up of the head: hx / hz / h-x / h-z / htop
                float d = size * 0.32f;
                cam.Position = camdir switch
                {
                    "hx" => head + new Vector3(d, 0, 0),
                    "h-x" => head + new Vector3(-d, 0, 0),
                    "hz" => head + new Vector3(0, 0, d),
                    "h-z" => head + new Vector3(0, 0, -d),
                    _ => head + new Vector3(0.01f, d, 0),
                };
                cam.LookAt(head, camdir == "htop" ? Vector3.Forward : Vector3.Up);
                c = head;
            }
            else
            cam.Position = System.Environment.GetEnvironmentVariable("L2_CAMDIR") switch
            {
                "x" => c + new Vector3(size * 1.5f, 0, 0),
                "z" => c + new Vector3(0, 0, size * 1.5f),
                "top" => c + new Vector3(size * 0.3f, size * 1.4f, size * 0.3f),   // steeply from above, like the phone's camera looking down
                "-x" => c + new Vector3(-size * 1.5f, size * 0.2f, 0),
                _ => c + new Vector3(size * 0.9f, size * 0.3f, size * 1.2f),
            };
            if (!camdir.StartsWith("h")) cam.LookAt(c, Vector3.Up);
            GetTree().CreateTimer(3).Timeout += () =>
            {
                GetViewport().GetTexture().GetImage().SavePng(System.Environment.GetEnvironmentVariable("L2_SHOT") ?? "user://model.png");
                GetTree().Quit();
            };
        });
    }

    private void LoadSettings()
    {
        var cfg = new ConfigFile();
        if (cfg.Load(SettingsPath) != Error.Ok) return;
        // the client is made for one server: its address is fixed (not taken from the saved settings)
        _account = cfg.GetValue("login", "account", "").AsString();
        _remember = cfg.GetValue("login", "remember", false).AsBool();
        _password = _remember ? cfg.GetValue("login", "password", "").AsString() : "";
        _character = cfg.GetValue("login", "character", "").AsString();
        _wasInGame = cfg.GetValue("session", "in_game", false).AsBool();
        if (cfg.HasSection("accounts"))
            foreach (var k in cfg.GetSectionKeys("accounts"))
            {
                var v = cfg.GetValue("accounts", k).AsStringArray();
                _accounts[k] = (v.Length > 0 ? v[0] : "", v.Length > 1 ? v[1] : "");
            }
        if (_account.Length > 0 && !_accounts.ContainsKey(_account)) _accounts[_account] = (_password, _character);
        if (cfg.HasSection("recent"))
            foreach (var k in cfg.GetSectionKeys("recent"))
            {
                var v = cfg.GetValue("recent", k).AsStringArray();
                if (v.Length >= 2 && v[0].Length > 0 && v[1].Length > 0) _recent.Add((v[0], v[1]));
            }
        // the accounts of the older settings have their last character as one pair
        foreach (var (name, saved) in _accounts)
            if (saved.Character.Length > 0 && !_recent.Exists(r => string.Equals(r.Account, name, StringComparison.OrdinalIgnoreCase))) _recent.Add((name, saved.Character));
    }

    private void SaveSettings()
    {
        var cfg = new ConfigFile();
        cfg.SetValue("login", "host", _host);
        cfg.SetValue("login", "account", _account);
        cfg.SetValue("login", "remember", _remember);
        cfg.SetValue("login", "password", _remember ? _password : "");
        cfg.SetValue("login", "character", _character);
        cfg.SetValue("session", "in_game", _game is not null && !_leaving);
        if (_account.Length > 0) _accounts[_account] = (_remember ? _password : "", _character);
        foreach (var (k, v) in _accounts) cfg.SetValue("accounts", k, new[] { v.Password, v.Character });
        for (int i = 0; i < _recent.Count; i++) cfg.SetValue("recent", i.ToString(), new[] { _recent[i].Account, _recent[i].Character });
        cfg.Save(SettingsPath);
    }

    /// <summary>A screen of the client before the game: loading art (if assets are on the device), logo, centered login window.</summary>
    private VBoxContainer NewScreen(string title)
    {
        ClearLobby();
        _screen?.QueueFree();
        var root = new Control { Theme = L2Ui.Theme };
        root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _ui.AddChild(root);
        _screen = root;
        // Fallback atmosphere when assets were not pushed (APK is code-only).
        root.AddChild(new ColorRect { Color = new Color(0.07f, 0.08f, 0.12f) }.With(c => c.SetAnchorsPreset(Control.LayoutPreset.FullRect)));
        root.AddChild(new ColorRect { Color = new Color(0.12f, 0.14f, 0.22f, 0.85f) }.With(c =>
        {
            c.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            c.AnchorTop = 0.55f;
        }));
        // GoD loading art when present under files/assets (tools/push-assets.ps1)
        if (Assets.LoadTexture("sys/loading.jpg") is { } art)
        {
            var bg = new TextureRect
            {
                Texture = art,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            };
            bg.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            root.AddChild(bg);
        }
        string logoPath = GameSettings.Language != "ru" ? "sys/L2Font-e/start_logo-e.png" : "sys/L2Font-ru/start_logo-ru.png";
        if ((Assets.LoadTrimmed(logoPath) ?? Assets.LoadTrimmed("sys/L2Font-e/start_logo-e.png")) is { } logo)
            root.AddChild(new TextureRect
            {
                Texture = logo, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                AnchorLeft = 0.5f, AnchorRight = 0.5f, OffsetLeft = -120, OffsetRight = 120, OffsetTop = 24, OffsetBottom = 160,
                MouseFilter = Control.MouseFilterEnum.Ignore,
            });
        // The scroll area shrinks above the on-screen keyboard and follows the focused field.
        _scroll = new ScrollContainer { FollowFocus = true, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, ScrollDeadzone = 12 };
        _scroll.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        root.AddChild(_scroll);
        var column = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill, Alignment = BoxContainer.AlignmentMode.Center };
        _scroll.AddChild(column);
        var center = new CenterContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        column.AddChild(center);
        // the client's window: the head (Frame_DF_Hor_Large) closes the top of the background (Windows_DF_Large_Bg)
        var frame = new VBoxContainer { CustomMinimumSize = new Vector2(310, 0) };
        frame.AddThemeConstantOverride("separation", -32);   // the title sits inside the window's closed top
        center.AddChild(frame);
        var titleBar = new Control { CustomMinimumSize = new Vector2(0, 32), ZIndex = 1 };
        var head = L2Ui.Label(title, L2Ui.TitleFont + 2, L2Ui.Gold);
        head.HorizontalAlignment = HorizontalAlignment.Center;
        head.VerticalAlignment = VerticalAlignment.Center;
        head.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        head.OffsetTop = 3;
        titleBar.AddChild(head);
        frame.AddChild(titleBar);
        var window = new PanelContainer();
        var back = (StyleBox)L2Ui.Box("windows_df_large_bg", 16, 14).Duplicate();
        back.ContentMarginTop = 36;
        window.AddThemeStyleboxOverride("panel", back);
        frame.AddChild(window);
        column.AddChild(new Control { CustomMinimumSize = new Vector2(0, 40) });
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 6);
        window.AddChild(box);
        if (Assets.LoadTrimmed("sys/L2UI_CT1/HtmlWnd_DF_TitleDeco.png") is { } deco)
            box.AddChild(new TextureRect
            {
                Texture = deco, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                CustomMinimumSize = new Vector2(0, 14), MouseFilter = Control.MouseFilterEnum.Ignore,
            });
        return box;
    }

    private static LineEdit Field(Container parent, string caption, string value, bool secret = false)
    {
        parent.AddChild(L2Ui.Label(caption, L2Ui.Font, L2Ui.Text));
        var edit = new LineEdit { Text = value, Secret = secret, CustomMinimumSize = new Vector2(0, 30) };
        edit.AddThemeFontSizeOverride("font_size", 14);
        parent.AddChild(edit);
        return edit;
    }

    private void ShowLogin(string message)
    {
        // the client's login music (musicinfo 0: INTRO)
        if (Audio.Instance is { } au) { au.SetWorld(null); au.PlayMusic(0); }
        var box = NewScreen(Lang.T("Login"));
        LineEdit account = null!, password = null!;
        CheckBox remember = null!;
        Button login = null!;
        if (_accounts.Count > 0)
        {
            // saved accounts: one line per account and character; a tap fills the fields (and enters at once when the password is
            // remembered), the character is chosen in the list. A character that a window already plays is greyed out.
            box.AddChild(L2Ui.Label(Lang.T("Saved accounts"), L2Ui.Font, L2Ui.Gold));
            var lines = _recent.Where(r => _accounts.ContainsKey(r.Account)).ToList();
            foreach (var name in _accounts.Keys)
                if (!lines.Exists(r => string.Equals(r.Account, name, StringComparison.OrdinalIgnoreCase))) lines.Add((name, ""));
            foreach (var (name, character) in lines)
            {
                var row = new HBoxContainer();
                row.AddThemeConstantOverride("separation", 4);
                string n = name, ch = character;
                bool busy = ch.Length > 0 && SessionOf(ch) is not null;
                var pick = L2Ui.Button((ch.Length > 0 ? $"{n}  ({ch})" : n) + (busy ? "  - " + Lang.T("in game") : ""), () => { }, 230);
                pick.CustomMinimumSize = new Vector2(230, 30);
                pick.Disabled = busy;
                pick.Pressed += () =>
                {
                    account.Text = n;
                    password.Text = _accounts[n].Password;
                    _character = ch;   // preselected in the character list
                    remember.ButtonPressed = _accounts[n].Password.Length > 0;
                    if (password.Text.Length > 0) Submit(); else password.GrabFocus();
                };
                row.AddChild(pick);
                var del = L2Ui.Button("✕", () => { }, 36);
                del.CustomMinimumSize = new Vector2(36, 30);
                del.Pressed += () =>
                {
                    _recent.RemoveAll(r => string.Equals(r.Account, n, StringComparison.OrdinalIgnoreCase) && string.Equals(r.Character, ch, StringComparison.OrdinalIgnoreCase));
                    // the account itself goes when no character of it is left in the list
                    if (!_recent.Exists(r => string.Equals(r.Account, n, StringComparison.OrdinalIgnoreCase)))
                    {
                        _accounts.Remove(n);
                        if (string.Equals(_account, n, StringComparison.OrdinalIgnoreCase)) { _account = ""; _password = ""; }
                        var cfg = new ConfigFile();
                        if (cfg.Load(SettingsPath) == Error.Ok && cfg.HasSectionKey("accounts", n)) { cfg.EraseSectionKey("accounts", n); cfg.Save(SettingsPath); }
                    }
                    var rc = new ConfigFile();
                    if (rc.Load(SettingsPath) == Error.Ok && rc.HasSection("recent")) { rc.EraseSection("recent"); rc.Save(SettingsPath); }
                    SaveSettings();
                    ShowLogin("");
                };
                row.AddChild(del);
                box.AddChild(row);
            }
        }
        account = Field(box, Lang.T("Account"), _account);
        password = Field(box, Lang.T("Password"), _password, secret: true);
        remember = new CheckBox { Text = Lang.T("Remember password"), ButtonPressed = _remember };
        // the language of the client and of the server's texts (applied at login)
        var lang = new OptionButton();
        lang.AddItem("English");
        lang.AddItem("Español");
        lang.Selected = GameSettings.Language == "es" ? 1 : 0;
        lang.ItemSelected += i =>
        {
            GameSettings.Language = i == 1 ? "es" : "en";
            GameSettings.Save();
            ShowLogin("");
        };
        box.AddChild(lang);
        box.AddChild(remember);
        login = L2Ui.Button(Lang.T("Login"), () => { }, 0);
        login.CustomMinimumSize = new Vector2(0, 32);
        box.AddChild(login);
        _status = L2Ui.Label(message, L2Ui.Font, L2Ui.Text);
        _status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _status.CustomMinimumSize = new Vector2(270, 0);
        box.AddChild(_status);
        if (_adding)
        {
            var cancelAdd = L2Ui.Button(Lang.T("Cancel"), CancelAdd, 0);
            cancelAdd.CustomMinimumSize = new Vector2(0, 32);
            box.AddChild(cancelAdd);
        }
        void Submit()
        {
            _account = account.Text.Trim();
            _password = password.Text;
            _remember = remember.ButtonPressed;
            if (_account.Length == 0 || _password.Length == 0) { _status!.Text = Lang.T("Enter the account and the password."); return; }
            SaveSettings();
            login.Disabled = true;
            _status!.Text = Lang.T("Logging in...");
            Connect(selectCharacter: true);
        }
        login.Pressed += Submit;
        account.TextSubmitted += _ => password.GrabFocus();
        password.TextSubmitted += _ => Submit();
    }

    /// <summary>Login and the character list in a worker thread; then the list (or straight into the world on reconnect).</summary>
    private static string _namesLanguage = "";

    /// <summary>The chosen language for the server (its HTML, at login) and the client tables: NPC names of the
    /// client's NpcName-ru / NpcName-e (assets/icons/npcnames[.en].tsv), item names in English from ItemName-e
    /// (Russian item names are the built-in table).</summary>
    public static void ApplyLanguage()
    {
        L2Net.GameClient.Language = GameSettings.Language == "ru" ? 8 : 1;
        if (GameSettings.Language == _namesLanguage) return;
        _namesLanguage = GameSettings.Language;
        if (GameSettings.Language != "ru") L2Net.Names.UseNames(Assets.PathOf("icons/npcnames.en.tsv"), Assets.PathOf("icons/itemnames.en.tsv"));
        else L2Net.Names.UseNames(Assets.PathOf("icons/npcnames.tsv"), Assets.PathOf("icons/itemnames.tsv"));   // GoD ru tables
    }

    private void Connect(bool selectCharacter)
    {
        ApplyLanguage();
        GameClient.ConfigureProtocol(_protocol);
        string host = _host, account = _account, password = _password;
        Task.Run(() =>
        {
            try
            {
                LoginResult login;
                using (var lc = new LoginClient(host)) login = lc.Login(account, password, gameHost: host);
                // Always prefer the configured public host (ServerList often has 127.0.0.1 / LAN on dedicated).
                string gameHost = host;
                int gamePort = login.GamePort > 0 ? login.GamePort : 7777;
                var client = new GameClient(gameHost, gamePort, login, account);
                try { client.Connect(); }
                catch (RevisionRefused) when (!GameClient.IsGf87)
                {
                    // GoD only: server has no mobile kind 4140 → retry stock 414. GF87 must stay on revision 87.
                    client.Dispose();
                    GameClient.ClientRevision = GameClient.GodRevision;
                    client = new GameClient(gameHost, gamePort, login, account);
                    client.Connect();
                }
                Callable.From(() => OnConnected(client, selectCharacter)).CallDeferred();
            }
            catch (Exception e)
            {
                string text = e is LoginException or GameException ? e.Message : "network: " + e.Message;
                Callable.From(() => OnConnectFailed(text, selectCharacter)).CallDeferred();
            }
        });
    }

    private void OnConnectFailed(string error, bool selectCharacter)
    {
        if (!selectCharacter && _reconnectAttempts > 0 && _reconnectAttempts < ReconnectTries)
        {
            ScheduleReconnect(Lang.T("No connection: ") + error);
            return;
        }
        _reconnectAttempts = 0;
        ShowLogin(selectCharacter
            ? Lang.T("Login failed: ") + error
            : Lang.T("Could not reconnect") + $" ({ReconnectTries}): {error}");
    }

    private void OnConnected(GameClient client, bool selectCharacter)
    {
        _client = client;
        if (!selectCharacter)
        {
            var slot = client.Characters.Find(c => string.Equals(c.Name, _character, StringComparison.OrdinalIgnoreCase));
            if (slot is not null)
            {
                Enter(slot);
                return;
            }
        }
        ShowSelect(client, null);
    }

    // ------------------------------------------------------------------ the character screens (3D lobby)
    private Node3D? _stage;
    private Control? _lobby;

    private void ClearLobby()
    {
        _stage?.QueueFree();
        _stage = null;
        _lobby?.QueueFree();
        _lobby = null;
    }

    private void SetLobby(Control screen, Node3D stage)
    {
        _screen?.QueueFree();
        _screen = null;
        _scroll = null;
        ClearLobby();
        _lobby = screen;
        _stage = stage;
        AddChild(stage);
        _ui.AddChild(screen);
    }

    /// <summary>The selection hall: the characters of the account, Start / Create / Delete.</summary>
    private void ShowSelect(GameClient client, string? select, string? message = null)
    {
        var shown = client.Characters;
        if (_adding)
        {
            // a character cannot be in two windows: those already played are not offered
            shown = client.Characters.Where(c => SessionOf(c.Name) is null).ToList();
            if (shown.Count == 0)
            {
                client.Dispose();
                _client = null;
                ShowLogin(Lang.T("All characters of this account are already in game in other windows."));
                return;
            }
        }
        var screen = new CharSelectScreen(shown, client.MaxCharacters, select ?? _character);
        SetLobby(screen, screen.Stage);
        screen.Back += () =>
        {
            _client?.Dispose();
            _client = null;
            // a window left half way (restarted to the selection and not entered again) is gone
            if (_current is { } dead && (dead.View is null || !IsInstanceValid(dead.View))) { _sessions.Remove(dead); _current = null; }
            ClearLobby();
            ShowLogin("");
        };
        screen.EnterRequested += slot => { screen.Busy(Lang.T("Entering the world...")); Enter(slot); };
        screen.CreateRequested += () => OpenCreate(client, screen);
        screen.DeleteRequested += slot => ConfirmDelete(client, screen, slot);
        if (message is not null) screen.Busy(message, 2.5);
    }

    private void OpenCreate(GameClient client, CharSelectScreen from)
    {
        from.Busy(Lang.T("Loading..."));
        Task.Run(() =>
        {
            string? error = null;
            try { client.RequestTemplates(); }
            catch (Exception e) { error = e.Message; }
            Callable.From(() =>
            {
                if (error is not null) { from.Busy(Lang.T("The server did not answer: ") + error, 3); return; }
                ShowCreate(client);
            }).CallDeferred();
        });
    }

    private void ShowCreate(GameClient client)
    {
        var screen = new CharCreateScreen(client.Templates);
        SetLobby(screen, screen.Stage);
        screen.Back += () => ShowSelect(client, null);
        screen.CreateRequested += r =>
        {
            screen.SetBusy("Creating character...");
            Task.Run(() =>
            {
                int code = 0;
                string? error = null;
                try { code = client.CreateCharacter(r.Name, r.Race, r.Sex, r.Class, r.HairStyle, r.HairColor, r.Face, r.Template); }
                catch (Exception e) { error = e.Message; }
                Callable.From(() =>
                {
                    if (error is not null) { OnConnectFailed(error, true); return; }
                    if (code == 0) ShowSelect(client, r.Name);
                    else { screen.SetBusy(null); screen.Error(CharCreateScreen.ReasonText(code)); }
                }).CallDeferred();
            });
        };
    }

    private void ConfirmDelete(GameClient client, CharSelectScreen screen, CharacterSlot slot)
    {
        var dialog = new ConfirmationDialog { Title = Lang.T("Delete character"), DialogText = $"{Lang.T("Delete character")} {slot.Name}?", OkButtonText = Lang.T("Delete"), CancelButtonText = Lang.T("Cancel") };
        _ui.AddChild(dialog);
        dialog.Confirmed += () =>
        {
            screen.Busy(Lang.T("Deleting..."));
            Task.Run(() =>
            {
                bool ok = false;
                string? error = null;
                try { ok = client.DeleteCharacter(slot.Slot); }
                catch (Exception e) { error = e.Message; }
                Callable.From(() =>
                {
                    if (error is not null) { OnConnectFailed(error, true); return; }
                    ShowSelect(client, null, ok ? null : Lang.T("Could not delete the character."));
                }).CallDeferred();
            });
        };
        dialog.Canceled += () => dialog.QueueFree();
        dialog.Confirmed += () => dialog.QueueFree();
        dialog.PopupCentered(new Vector2I(380, 120));
    }

    private void Enter(CharacterSlot slot)
    {
        var client = _client!;
        if (_adding && SessionOf(slot.Name) is { } already)
        {
            client.Dispose();
            _client = null;
            ShowLogin(Lang.T("This character is already in game in another window."));
            return;
        }
        _character = slot.Name;
        NoteRecent(_account, slot.Name);
        SaveSettings();
        if (_status is not null && IsInstanceValid(_status)) _status.Text = Lang.T("Entering the world...");   // the screen may be gone (auto enter)
        Task.Run(() =>
        {
            try
            {
                client.EnterWorld(slot.Slot);
                Callable.From(() => StartGame(client)).CallDeferred();
            }
            catch (Exception e)
            {
                string text = e.Message;
                Callable.From(() => OnConnectFailed(text, false)).CallDeferred();
            }
        });
    }

    private void StartGame(GameClient client)
    {
        _screen?.QueueFree();
        _screen = null;
        ClearLobby();
        _reconnectAttempts = 0;
        _leaving = false;
        Session session;
        if (_adding)
        {
            // one more window: the active one is already out of the scene and stays as it is
            _adding = false;
            session = new Session();
            _sessions.Add(session);
        }
        else
        {
            // the first start, or the same window again (reconnect, relog, restart): its old view goes
            session = _current ?? new Session();
            if (!_sessions.Contains(session)) _sessions.Add(session);
            if (session.View is { } old && IsInstanceValid(old)) old.QueueFree();
            else _game?.QueueFree();
        }
        session.Client = client; session.Account = _account; session.Password = _password; session.Character = _character; session.Lost = false;
        _current = session;
        _client = client;
        _game = new GameView(client);
        session.View = _game;
        // my other windows are answered Yes at once (party, friend, trade, resurrection...)
        _game.IsOwnName = name => _sessions.Exists(o => o != session && IsLive(o) && string.Equals(o.Character, name, StringComparison.OrdinalIgnoreCase));
        _game.OwnWindows = () => { PruneGhosts(); return _sessions.Where(o => o != session && IsLive(o)).Select(o => o.Character).ToList(); };
        _game.IsOwnObject = oid => oid != 0 && _sessions.Exists(o => o != session && IsLive(o) && o.Client.World.Me.ObjectId == oid);
        _game.LogoutRequested += Logout;
        _game.RestartRequested += RestartToLobby;
        _game.RelogRequested += Relog;
        _game.AddSessionRequested += AddSession;
        _game.SwitchSessionRequested += SwitchBy;
        _game.SwitchToSessionRequested += index => { if (index >= 0 && index < _sessions.Count) SwitchTo(_sessions[index]); };
        AddChild(_game);
        RefreshSessionButtons();
        SaveSettings();   // in game: a crash or a kill makes the next start enter this character again
        client.Disconnected += reason => Callable.From(() => OnDisconnected(session, reason)).CallDeferred();
    }

    // ------------------------------------------------------------------ several windows
    private void RefreshSessionButtons()
    {
        PruneGhosts();
        var names = _sessions.Select(o => o.Character).ToList();
        for (int i = 0; i < _sessions.Count; i++)
            if (_sessions[i].View is { } v && IsInstanceValid(v)) v.SetSessions(names, i);
    }

    /// <summary>"Add window": the active character leaves the scene, a login for another account (or the same account's other character) shows.</summary>
    private void AddSession()
    {
        if (_current is null || _game is null) return;
        if (_sessions.Count >= MaxSessions) { _game.ShowNotice(Lang.T("At most 3 windows.")); return; }
        DetachCurrent();
        _adding = true;
        _game = null;
        _client = null;
        ShowLogin("");
    }

    /// <summary>The active window is taken out of the scene (its world freed), the connection and its automation stay.</summary>
    private void DetachCurrent()
    {
        if (_current?.View is { } v && IsInstanceValid(v) && v.GetParent() == this)
        {
            v.Suspend();
            RemoveChild(v);
        }
    }

    /// <summary>Cancel on the login of a new window: back to the active character.</summary>
    private void CancelAdd()
    {
        _adding = false;
        if (_current is not null) Activate(_current);
        else ShowLogin("");
    }

    private void SwitchBy(int step)
    {
        if (_sessions.Count < 2 || _current is null) return;
        int i = _sessions.IndexOf(_current);
        SwitchTo(_sessions[((i + step) % _sessions.Count + _sessions.Count) % _sessions.Count]);
    }

    private void SwitchTo(Session target)
    {
        if (target == _current) return;
        DetachCurrent();
        Activate(target);
    }

    /// <summary>Puts a session into the scene as the active one: the globals follow it, its world loads again.</summary>
    private void Activate(Session s)
    {
        _screen?.QueueFree();
        _screen = null;
        _scroll = null;
        ClearLobby();
        _current = s;
        _account = s.Account; _password = s.Password; _character = s.Character;
        _client = s.Client;
        if (s.Lost || s.View is null || !IsInstanceValid(s.View))
        {
            // the connection of that window was lost while it was away: the same login and character again
            s.Lost = false;
            _game = null;
            _reconnectAttempts = 1;
            ShowLogin(Lang.T("Entering the world..."));
            Connect(selectCharacter: false);
            return;
        }
        _game = s.View;
        AddChild(_game);
        _game.Resume();
        RefreshSessionButtons();
        SaveSettings();
    }

    private void OnDisconnected(Session session, string reason)
    {
        if (_leaving || !_sessions.Contains(session)) return;
        if (session != _current)
        {
            session.Lost = true;   // reconnected when the player switches to it
            return;
        }
        _game?.ShowNotice(Lang.T("Connection lost, reconnecting..."));
        ScheduleReconnect(reason);
    }

    private async void ScheduleReconnect(string reason)
    {
        _reconnectAttempts++;
        if (_game is null)
        {
            var box = NewScreen(Lang.T("Reconnecting"));
            string attempt = Lang.English
                ? $"Attempt {_reconnectAttempts} of {ReconnectTries}: {reason}"
                : $"{Lang.T("Attempt")} {_reconnectAttempts} {Lang.T("of")} {ReconnectTries}: {reason}";
            box.AddChild(L2Ui.Label(attempt, L2Ui.Font).With(l => { l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(270, 0); }));
            var cancel = L2Ui.Button(Lang.T("Cancel"), () => { }, 270);
            cancel.Pressed += () => { _reconnectAttempts = 1000; ShowLogin(""); };
            box.AddChild(cancel);
        }
        // Give AuthD time to erase the account map after Kick/broken pipe (PlayOk reason 1).
        double delay = _protocol is "87" or "gf87" ? Math.Max(ReconnectDelay, 8.0) : ReconnectDelay;
        await ToSignal(GetTree().CreateTimer(delay), SceneTreeTimer.SignalName.Timeout);
        if (_reconnectAttempts >= 1000 || _leaving) return;
        _game?.QueueFree();
        _game = null;
        Connect(selectCharacter: false);
    }

    /// <summary>"Restart": the server takes the character out of the world and sends the selection again.</summary>
    private void RestartToLobby()
    {
        var client = _client;
        if (client is null) { Logout(); return; }
        _leaving = true;
        client.ReturnedToLobby += () => Callable.From(() =>
        {
            _leaving = false;
            _game?.QueueFree();
            _game = null;
            OnConnected(client, true);
        }).CallDeferred();
        try { client.Restart(); }
        catch { Logout(); }
    }

    /// <summary>A new login with the same character (the language of the server's dialogs is set at login).</summary>
    private void Relog()
    {
        _leaving = true;
        var client = _client;
        _client = null;
        Task.Run(() => client?.Logout());
        _game?.QueueFree();
        _game = null;
        _leaving = false;
        _reconnectAttempts = 1;
        ShowLogin(Lang.T("Entering the world..."));
        Connect(selectCharacter: false);
    }

    private void Logout()
    {
        _leaving = true;
        var client = _client;
        _client = null;
        Task.Run(() => client?.Logout());
        _game?.QueueFree();
        _game = null;
        if (_current is not null) { FollowRegistry.Remove(_current.Client.World.Me.ObjectId); _sessions.Remove(_current); }
        _current = null;
        _leaving = false;
        if (_sessions.Count > 0)
        {
            // the other windows go on: the first of them becomes the active one
            Activate(_sessions[0]);
            return;
        }
        _leaving = true;
        SaveSettings();
        ShowLogin("");
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest || what == NotificationWMGoBackRequest)
        {
            _leaving = true;
            SaveSettings();
            foreach (var s in _sessions) s.Client.Logout();
            if (_sessions.Count == 0) _client?.Logout();
        }
    }
}

public static class Ui
{
    public static Label Label(string text, int size)
    {
        var label = new Label { Text = text, HorizontalAlignment = HorizontalAlignment.Center };
        label.AddThemeFontSizeOverride("font_size", size);
        return label;
    }

    public static Button Button(string text, int size = 26)
    {
        var button = new Button { Text = text, CustomMinimumSize = new Vector2(0, 64) };
        button.AddThemeFontSizeOverride("font_size", size);
        return button;
    }

    public static LineEdit Field(Container parent, string caption, string value, bool secret = false)
    {
        var label = new Label { Text = caption };
        label.AddThemeFontSizeOverride("font_size", 22);
        parent.AddChild(label);
        var edit = new LineEdit { Text = value, Secret = secret, CustomMinimumSize = new Vector2(0, 56) };
        edit.AddThemeFontSizeOverride("font_size", 24);
        parent.AddChild(edit);
        return edit;
    }

    public static ProgressBar Bar(Color color, float width)
    {
        var bar = new ProgressBar { CustomMinimumSize = new Vector2(width, 22), ShowPercentage = false, MaxValue = 1, Value = 1 };
        var fill = new StyleBoxFlat { BgColor = color };
        var back = new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.55f) };
        bar.AddThemeStyleboxOverride("fill", fill);
        bar.AddThemeStyleboxOverride("background", back);
        return bar;
    }
}
