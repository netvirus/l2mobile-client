using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using L2Net;

// The HUD in the places of the HF client: status and effects top left, target top centre, minimap and the menu
// buttons top right, chat on the left, shortcut bar bottom centre; for the phone a joystick bottom left and the attack
// ring bottom right. HUD buttons are handled per touch in _Input (run with the joystick and press skills at once);
// windows (GameWindows.cs) are ordinary GUI.

public partial class GameView
{
    private sealed class Hotspot
    {
        public Control View = null!;
        public Action Press = null!;
        public bool OnRelease;          // shortcut cells: fire on release, so a drag does not use the skill
        public Vector2 Start;
        public ulong StartMs;
        public Action? LongPress;       // shortcut cells: a long press switches automatic shots
    }

    private readonly List<Hotspot> _hotspots = new();
    private readonly Dictionary<int, Hotspot?> _ownedTouches = new();
    private readonly HashSet<int> _uiTouches = new();
    private int _joystickTouch = -1;
    private Vector2 _joystickHome, _joystickCenter, _joystickVector;
    private double _joystickSent;
    private Control _joystickBase = null!, _joystickKnob = null!;
    private Control _hudRoot = null!;
    private CanvasLayer _hudLayer = null!;
    private int _shortcutPage;
    private readonly List<(Control Slot, TextureRect Icon, Label Count, ColorRect Cooldown)> _slots = new();
    private readonly List<Label> _pageLabels = new();
    private Control _chatBox = null!;
    private int _chatFilter;            // 0 all, 1 trade, 2 party, 3 clan, 4 alliance
    private readonly List<Button> _chatTabs = new();
    private Label _levelLabel = null!;
    private ProgressBar _exp = null!, _vp = null!;
    private Panel _status = null!;
    // my summon / pet: a smaller status window under mine (name, HP, MP) and its effects under it
    private Panel _petPanel = null!;
    private Label _petName = null!;
    private ProgressBar _petHp = null!, _petMp = null!;
    private HBoxContainer _petEffects = null!;
    private string _petEffectsShown = "";
    private TextureRect _classMark = null!, _premium = null!;
    private GridContainer _party = null!;
    private Control _effectsPanel = null!, _debuffsPanel = null!;
    private GridContainer _effects = null!, _debuffs = null!;
    /// <summary>Effect icons with their end, blinking in the last 10 seconds.</summary>
    private readonly List<(TextureRect Icon, DateTime Until)> _effectIcons = new();
    private Minimap _minimap = null!;
    private static Dictionary<int, string>? _itemIcons, _skillIcons, _actionIconFiles;

    private const float CanvasW = 1280, CanvasH = 576;

    /// <summary>The HUD built again (a language change): the old layer goes with its windows.</summary>
    private void RebuildHud()
    {
        _hotspots.Clear();
        _slots.Clear();
        _pageLabels.Clear();
        _partyHotspots.Clear();
        _questArrow = null;
        _questDistance = null;
        _shiftGlow = _ctrlGlow = null;
        _shiftArmed = _ctrlOn = false;
        _bigMap = null;
        _hudLayer.QueueFree();
        BuildHud();
        L2Ui.Translate(_hudLayer);
        _chatShown = 0;
    }

    private void BuildHud()
    {
        GameSettings.Load();
        _hudLayer = new CanvasLayer();
        AddChild(_hudLayer);
        _hudRoot = new Control { MouseFilter = Control.MouseFilterEnum.Ignore, Theme = L2Ui.Theme };
        _hudRoot.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _hudLayer.AddChild(_hudRoot);

        // Status window: top left (tap: target yourself).
        _status = new Panel { Position = new Vector2(6, 6), Size = new Vector2(262, 112), MouseFilter = Control.MouseFilterEnum.Ignore };
        _hudRoot.AddChild(_status);
        AddHotspot(_status, () => { int me; lock (_world.Sync) me = _world.Me.ObjectId; Safe(() => _client!.Action(me)); });
        _classMark = new TextureRect { Position = new Vector2(12, 10), Size = new Vector2(14, 14), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = Control.MouseFilterEnum.Ignore };
        _status.AddChild(_classMark);
        // the level inside the premium frame: both fill one box (29,8 26x18), the number centred in it both ways
        var levelBox = new Control { Position = new Vector2(29, 8), Size = new Vector2(26, 18), MouseFilter = Control.MouseFilterEnum.Ignore };
        _status.AddChild(levelBox);
        _premium = new TextureRect { Texture = Assets.LoadTrimmed("sys/L2UI_CT2/Premium_mark.png"), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore, TooltipText = Lang.T("Premium account") };
        _premium.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        levelBox.AddChild(_premium);
        _levelLabel = L2Ui.Label("", L2Ui.Small + 1, L2Ui.Gold, true);
        _levelLabel.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _levelLabel.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());   // no theme margins: truly centred
        _levelLabel.OffsetTop = -1;   // the digits' box sits a pixel low in the font
        _levelLabel.HorizontalAlignment = HorizontalAlignment.Center;
        _levelLabel.VerticalAlignment = VerticalAlignment.Center;
        levelBox.AddChild(_levelLabel);
        _nameLabel = L2Ui.Label("", L2Ui.Small + 1, L2Ui.Text, true);
        _nameLabel.Position = new Vector2(60, 8);
        _nameLabel.Size = new Vector2(190, 18);
        _nameLabel.VerticalAlignment = VerticalAlignment.Center;
        _status.AddChild(_nameLabel);
        float y = 30;
        foreach (var (kind, title) in new[] { ("cp", "CP"), ("hp", "HP"), ("mp", "MP"), ("vp", "VP") })
        {
            var caption = L2Ui.Label(title, L2Ui.Small, L2Ui.Dim);
            caption.Position = new Vector2(14, y);
            _status.AddChild(caption);
            var bar = L2Ui.Gauge(kind, 206, 14);
            bar.Position = new Vector2(42, y);
            _status.AddChild(bar);
            if (kind == "cp") _cp = bar; else if (kind == "hp") _hp = bar; else if (kind == "mp") _mp = bar; else _vp = bar;
            y += 19;
        }

        // Experience: a thin bar along the bottom edge of the screen, as in GoD.
        _exp = L2Ui.Gauge("exp", CanvasW, 14);
        _exp.Position = new Vector2(0, CanvasH - 14);
        _hudRoot.AddChild(_exp);

        // the window switch (several characters in one client): shown only with more than one
        // one button per window with the name of its character, one under another
        _sessionBox = new VBoxContainer { Position = new Vector2(274, 6), Visible = false };   // right of my status window, above the effects row
        _sessionBox.AddThemeConstantOverride("separation", 3);
        _hudRoot.AddChild(_sessionBox);
        // Buff / debuff trays: wrap every 12 icons, drag freely (saved like windows).
        _effectsPanel = MakeEffectTray("Effects", new Vector2(244, 94), out _effects);
        _hudRoot.AddChild(_effectsPanel);
        _debuffsPanel = MakeEffectTray("Debuffs", new Vector2(244, 150), out _debuffs);
        _hudRoot.AddChild(_debuffsPanel);

        // My summon / pet under my status window (shown while it is summoned); a tap targets it with a pulse.
        _petPanel = new Panel { Position = new Vector2(6, 122), Size = new Vector2(206, 62), MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
        _hudRoot.AddChild(_petPanel);
        _petName = L2Ui.Label("", L2Ui.Small + 1, L2Ui.Text, true);
        _petName.Position = new Vector2(12, 7);
        _petName.Size = new Vector2(184, 14);
        _petPanel.AddChild(_petName);
        float py = 24;
        foreach (var (kind, title) in new[] { ("hp", "HP"), ("mp", "MP") })
        {
            var caption = L2Ui.Label(title, L2Ui.Small - 1, L2Ui.Dim);
            caption.Position = new Vector2(12, py - 1);
            _petPanel.AddChild(caption);
            var bar = L2Ui.Gauge(kind, 160, 11);
            bar.Position = new Vector2(36, py);
            bar.GetNode<Label>("Value").AddThemeFontSizeOverride("font_size", L2Ui.Small - 1);
            _petPanel.AddChild(bar);
            if (kind == "hp") _petHp = bar; else _petMp = bar;
            py += 14;
        }
        AddHotspot(_petPanel, () =>
        {
            int pet;
            lock (_world.Sync) pet = _world.MyPet;
            if (pet == 0) return;
            PulseOver(_petPanel.GetGlobalRect(), new Color(1f, 1f, 1f));
            Safe(() => _client!.Action(pet));
        });
        _petEffects = new HBoxContainer { Position = new Vector2(218, 130),   // right of the pet window, clear of the joystick
             MouseFilter = Control.MouseFilterEnum.Ignore };
        _petEffects.AddThemeConstantOverride("separation", 2);
        _hudRoot.AddChild(_petEffects);

        // Target window: top centre.
        _targetPanel = new Panel { Visible = false, Position = new Vector2(CanvasW / 2 - 130, 6), Size = new Vector2(260, 50), MouseFilter = Control.MouseFilterEnum.Ignore };
        _hudRoot.AddChild(_targetPanel);
        _targetLabel = L2Ui.Label("", L2Ui.Font, L2Ui.Text, true);
        // a longer window: the name and level fit on one line, a thin HP bar under them
        _targetLabel.Position = new Vector2(24, 7);
        _targetLabel.Size = new Vector2(212, 16);
        _targetLabel.HorizontalAlignment = HorizontalAlignment.Center;
        _targetPanel.AddChild(_targetLabel);
        _targetHp = L2Ui.Gauge("hp", 236, 9);
        _targetHp.Position = new Vector2(12, 30);
        _targetHp.GetNode<Label>("Value").Visible = false;   // a thin bar: no numbers on it (HP of others is a share)
        _targetPanel.AddChild(_targetHp);
        // the client's close button drops the target; the flag opens the target's details
        var close = new TextureRect { Texture = L2Ui.Tex("frames_df_btn_close"), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, Position = new Vector2(236, 5), Size = new Vector2(20, 20), MouseFilter = Control.MouseFilterEnum.Ignore };
        _targetPanel.AddChild(close);
        AddHotspot(close, () => Safe(() => _client!.CancelTarget()));
        _targetMore = L2Ui.Label("▼", L2Ui.Small, L2Ui.Gold, true);
        _targetMore.Position = new Vector2(6, 6);
        _targetMore.Size = new Vector2(18, 18);
        _targetMore.MouseFilter = Control.MouseFilterEnum.Ignore;
        _targetPanel.AddChild(_targetMore);
        AddHotspot(_targetMore, () => _targetExpanded = !_targetExpanded);
        _targetInfo = L2Ui.Label("", L2Ui.Small, L2Ui.Text, true);
        _targetInfo.Position = new Vector2(12, 44);
        _targetInfo.Size = new Vector2(236, 50);
        _targetPanel.AddChild(_targetInfo);

        // Party members with their buffs: top right (where the client has the party window).
        _party = new GridContainer { Position = new Vector2(CanvasW - 144, 6), Columns = 1, MouseFilter = Control.MouseFilterEnum.Ignore };
        _party.AddThemeConstantOverride("h_separation", 4);
        _party.AddThemeConstantOverride("v_separation", 2);
        _hudRoot.AddChild(_party);
        _minimap = new Minimap(_world) { Visible = false, Heading = ViewYaw, Position2 = DrawnPosition };
        _hudRoot.AddChild(_minimap);
        _info = L2Ui.Label("", L2Ui.Small, L2Ui.Dim, true);
        _info.Position = new Vector2(CanvasW - 420, CanvasH - 120);
        _info.Size = new Vector2(196, 28);
        _info.HorizontalAlignment = HorizontalAlignment.Right;
        _info.Visible = false;
        _hudRoot.AddChild(_info);

        // Menu buttons as in the client (two rows of four): bottom right.
        // the client's menu buttons (L2UI_CT1 Icon_DF_MenuWnd_*: the icon with its own frame), two rows of four, and a
        // column with the community board and friends
        var menu = new (string Icon, string Window)[]
        {
            ("Icon_DF_MenuWnd_Character", "Status"), ("Icon_DF_MenuWnd_Inventory", "Inventory"), ("Icon_DF_MenuWnd_Action", "Actions"), ("Icon_DF_MenuWnd_Skill", "Skills"), ("SystemMenuWnd_df_Board", "Community"),
            ("Icon_DF_MenuWnd_Quest", "Quest"), ("Icon_DF_MenuWnd_Clan", "Clan"), ("Icon_DF_MenuWnd_Map", "Map"), ("SystemMenuWnd_df_Friend", "Friends"), ("Icon_DF_MenuWnd_SystemMenu", "Menu"),
        };
        for (int i = 0; i < menu.Length; i++)
        {
            var rect = new Rect2(CanvasW - 4 - (5 - i % 5) * 37, CanvasH - 20 - (2 - i / 5) * 37, 36, 36);
            string w = menu[i].Window;
            var tex = Assets.LoadTrimmed($"sys/L2UI_CT1/{menu[i].Icon}.png");
            AddHotspot(tex is not null ? MakeClientButton(tex, rect) : MakeIconTile(L2Ui.Icon("mainpartymatching_large"), rect), () => OpenWindow(w));
        }

        // Chat: left, with the client's tabs.
        _chatBox = new Panel { Position = new Vector2(6, CanvasH - 196 - 22), Size = new Vector2(372, 196), SelfModulate = new Color(1, 1, 1, 0.35f) };
        _hudRoot.AddChild(_chatBox);
        var tabs = new HBoxContainer { Position = new Vector2(6, 5) };
        tabs.AddThemeConstantOverride("separation", 2);
        _chatBox.AddChild(tabs);
        string[] tabNames = { "All", "+Trade", "#Party", "@Clan", "$Alliance", "System" };
        for (int i = 0; i < tabNames.Length; i++)
        {
            int filter = i;
            var b = new Button { Text = tabNames[i][0] is '+' or '#' or '@' or '$' ? tabNames[i][0] + Lang.T(tabNames[i][1..]) : Lang.T(tabNames[i]), ToggleMode = true, ButtonPressed = i == 0, CustomMinimumSize = new Vector2(0, 20), FocusMode = Control.FocusModeEnum.None };
            b.AddThemeFontSizeOverride("font_size", L2Ui.Small);
            b.AddThemeStyleboxOverride("normal", L2Ui.Box("tab_df_tab_unselected", 8, 6));
            b.AddThemeStyleboxOverride("hover", L2Ui.Box("tab_df_tab_unselected_over", 8, 6));
            b.AddThemeStyleboxOverride("pressed", L2Ui.Box("tab_df_tab_selected", 8, 6));
            b.AddThemeStyleboxOverride("hover_pressed", L2Ui.Box("tab_df_tab_selected", 8, 6));
            b.AddThemeColorOverride("font_pressed_color", L2Ui.Gold);
            b.AddThemeColorOverride("font_color", L2Ui.Dim);
            b.AddThemeColorOverride("font_hover_pressed_color", L2Ui.Gold);
            b.AddThemeColorOverride("font_hover_color", L2Ui.Dim);
            b.AddThemeColorOverride("font_focus_color", L2Ui.Dim);
            b.Pressed += () =>
            {
                _chatFilter = filter;
                World.DebugLog?.Invoke($"tab click: audio {(Audio.Instance is null ? "none" : "ok")} stream {(Audio.Instance?.Stream("interfacesound.click_01") is null ? "missing" : "ok")}"); Audio.Instance?.Play("interfacesound.click_01", Audio.Sfx, 6f);   // the client plain click
                foreach (var t in _chatTabs) t.SetPressedNoSignal(t == _chatTabs[filter]);
                _chat.Clear();
                _chatShown = 0;
                _chatInput.PlaceholderText = Lang.T("Message") + (filter == 0 ? "" : $": {Lang.T(tabNames[filter][1..])}");
            };
            tabs.AddChild(b);
            _chatTabs.Add(b);
        }
        _chat = new RichTextLabel
        {
            BbcodeEnabled = true, ScrollFollowing = true, Position = new Vector2(6, 28), Size = new Vector2(360, 130), MouseFilter = Control.MouseFilterEnum.Pass,
        };
        _chat.AddThemeFontSizeOverride("normal_font_size", L2Ui.Font);
        _chat.AddThemeColorOverride("font_outline_color", Colors.Black);
        _chat.AddThemeConstantOverride("outline_size", 3);
        _chatBox.AddChild(_chat);
        // the input line inside the chat window (the theme's margins made it taller than 22 px, out of the window),
        // pale and see-through like the chat itself
        _chatInput = new LineEdit { PlaceholderText = Lang.T("Message"), Position = new Vector2(6, 162), Size = new Vector2(312, 28), CustomMinimumSize = new Vector2(0, 28) };
        var inputBox = new StyleBoxFlat { BgColor = new Color(1, 1, 1, 0.07f), BorderColor = new Color(1, 1, 1, 0.18f), ContentMarginLeft = 6, ContentMarginRight = 6, ContentMarginTop = 2, ContentMarginBottom = 2 };
        inputBox.SetBorderWidthAll(1);
        inputBox.SetCornerRadiusAll(2);
        _chatInput.AddThemeStyleboxOverride("normal", inputBox);
        _chatInput.AddThemeStyleboxOverride("focus", inputBox);
        _chatInput.AddThemeFontSizeOverride("font_size", L2Ui.Font);
        _chatInput.AddThemeColorOverride("font_placeholder_color", new Color(1, 1, 1, 0.45f));
        _chatBox.AddChild(_chatInput);
        var send = L2Ui.Button("➤", SendChat);
        send.Position = new Vector2(322, 162);
        send.Size = new Vector2(44, 28);
        send.CustomMinimumSize = new Vector2(44, 28);
        _chatBox.AddChild(send);
        _chatInput.TextSubmitted += _ => SendChat();

        // Joystick: bottom left.
        float js = 104 * GameSettings.JoystickSize;   // smaller: the pet window above must stay clear
        _joystickHome = new Vector2(30 + js / 2, CanvasH - 196 - 32 - js / 2);
        // a plain round joystick: a faint ring and a solid knob (the radar-styled one was large and busy)
        _joystickBase = Circle(js, new Color(0f, 0f, 0f, 0.22f), new Color(1f, 1f, 1f, 0.35f), 2);
        _hudRoot.AddChild(_joystickBase);
        _joystickKnob = Circle(js * 0.4f, new Color(1f, 1f, 1f, 0.28f), new Color(1f, 1f, 1f, 0.55f), 2);
        _hudRoot.AddChild(_joystickKnob);
        ResetJoystick();

        // Shortcut bar: four independent rows of 12 cells as in the client; each row pages up and down with its own
        // arrows at its end (row r starts on page r).
        const float slot = 34, gap = 2;
        float barX = CanvasW / 2 - 6 * (slot + gap) + 40;
        float barY = CanvasH - BarRows * (slot + gap) - 18;
        for (int row = 0; row < BarRows; row++)
        {
            float y0 = barY + row * (slot + gap);
            // the client's shortcut row: the dark group box (L2UI_CT1.ShortcutWnd_DF_SlotGroupBox, its frame)
            var back = new Panel { Position = new Vector2(barX - 24, y0 - 2), Size = new Vector2(12 * (slot + gap) + 46, slot + 4), MouseFilter = Control.MouseFilterEnum.Ignore };
            back.AddThemeStyleboxOverride("panel", RowBox);
            _hudRoot.AddChild(back);
            var number = L2Ui.Label("", L2Ui.Small, L2Ui.Gold, true);
            number.Position = new Vector2(barX - 19, y0 + slot / 2 - 7);
            number.Size = new Vector2(14, 14);
            number.HorizontalAlignment = HorizontalAlignment.Center;
            _hudRoot.AddChild(number);
            _pageLabels.Add(number);
            for (int i = 0; i < 12; i++)
            {
                var rect = new Rect2(barX + i * (slot + gap), y0, slot, slot);
                int r = row, index = i;
                var view = new ShortcutSlot(() => BarSlot(r, index), DropOnSlot, ShortcutAt, DeleteShortcut) { Position = rect.Position, Size = rect.Size };
                view.AddThemeStyleboxOverride("panel", SlotBox);
                var icon = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = Control.MouseFilterEnum.Ignore };
                icon.SetAnchorsPreset(Control.LayoutPreset.FullRect);
                icon.OffsetLeft = icon.OffsetTop = 2;
                icon.OffsetRight = icon.OffsetBottom = -2;   // inside the slot's frame
                view.AddChild(icon);
                var cooldown = new ColorRect { Color = new Color(0, 0, 0, 0.6f), MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
                cooldown.SetAnchorsPreset(Control.LayoutPreset.FullRect);
                view.AddChild(cooldown);
                var count = L2Ui.Label("", L2Ui.Small, Colors.White, true);
                count.SetAnchorsPreset(Control.LayoutPreset.FullRect);
                count.HorizontalAlignment = HorizontalAlignment.Right;
                count.VerticalAlignment = VerticalAlignment.Bottom;
                count.OffsetRight = -2;
                view.AddChild(count);
                _hudRoot.AddChild(view);
                _hotspots.Add(new Hotspot { View = view, Press = () => UseShortcut(BarSlot(r, index)), OnRelease = true, LongPress = () => ToggleAutoShot(BarSlot(r, index)) });
                // shots on automatic use: the client's toggle animation over the cell (L2_SkillTime.ToggleEffectG001..013,
                // a gleam running across a framed cell; Interface.xdat), not a plain frame
                var auto = new TextureRect { Name = "Auto", MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale };
                auto.SetAnchorsPreset(Control.LayoutPreset.FullRect);
                view.AddChild(auto);
                _slots.Add((view, icon, count, cooldown));
            }
            float ax = barX + 12 * (slot + gap) + 2;
            int rr = row;
            // the client's page arrows of the vertical shortcut window (L2UI_CH3.shortcut_nextv / shortcut_prevv)
            AddHotspot(MakeTex("shortcut_nextv", new Rect2(ax + 1, y0, 16, 16)), () => TurnPage(rr, 9));
            AddHotspot(MakeTex("shortcut_prevv", new Rect2(ax + 1, y0 + slot - 16, 16, 16)), () => TurnPage(rr, 1));
        }

        // Attack ring and actions: bottom right.
        var attackCenter = new Vector2(CanvasW - 78, CanvasH - 170);
        // the big attack button: a tap attacks, a long press switches the auto-hunt (it glows green while it runs)
        var attackRing = MakeRing(ActionIcon(2), attackCenter, 52);
        _huntGlowBig = MakeGlow(attackRing, new Color(0.2f, 1f, 0.3f));
        _hotspots.Add(new Hotspot { View = attackRing, Press = Attack, OnRelease = true, LongPress = ToggleHunt });
        // the first round button adds a game window (another character in this client); the next target stays on the Tab key
        var arc = new[] { (AddWindowIcon(), (Action)(() => AddSessionRequested?.Invoke())), (ActionIcon(5), PickUp), (null, ToggleShift), (null, ToggleCtrl) };
        for (int i = 0; i < arc.Length; i++)
        {
            float angle = Mathf.DegToRad(150 + i * 32);
            var c = attackCenter + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * 90;
            var ring = MakeRing(arc[i].Item1, c, 25);
            AddHotspot(ring, arc[i].Item2);
            if (i >= 2)
            {
                // SHIFT (one tap: the next tap on a creature asks the server for its info / drop) and CTRL (held on:
                // force attack); a pressed key pulses, white for SHIFT, red for CTRL
                bool shift = i == 2;
                var label = L2Ui.Label(shift ? "SHIFT" : "CTRL", L2Ui.Small, L2Ui.Text, true);
                label.SetAnchorsPreset(Control.LayoutPreset.FullRect);
                label.HorizontalAlignment = HorizontalAlignment.Center;
                label.VerticalAlignment = VerticalAlignment.Center;
                ring.AddChild(label);
                var glow = MakeGlow(ring, shift ? new Color(1f, 1f, 1f) : new Color(1f, 0.15f, 0.1f));
                if (shift) _shiftGlow = glow; else _ctrlGlow = glow;
            }
        }

        // AUTO: auto-hunt (a tap switches it, a long press opens its settings; GameHunt.cs)
        {
            float angle = Mathf.DegToRad(150 + 4 * 32);
            var c = attackCenter + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * 90;
            var ring = MakeRing(null, c, 25);
            _huntLabel = L2Ui.Label("AUTO", L2Ui.Small, L2Ui.Text, true);
            _huntLabel.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            _huntLabel.HorizontalAlignment = HorizontalAlignment.Center;
            _huntLabel.VerticalAlignment = VerticalAlignment.Center;
            ring.AddChild(_huntLabel);
            _huntGlow = MakeGlow(ring, new Color(0.2f, 1f, 0.3f));
            _hotspots.Add(new Hotspot { View = ring, Press = () => OpenWindow("Auto-hunt"), OnRelease = true });
        }

        _notice = L2Ui.Label("", L2Ui.TitleFont, L2Ui.Gold, true);
        _notice.Position = new Vector2(CanvasW / 2 - 300, 70);
        _notice.Size = new Vector2(600, 40);
        _notice.HorizontalAlignment = HorizontalAlignment.Center;
        _notice.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _hudRoot.AddChild(_notice);

        BuildDeathWindow();
        ApplySettings();
        if (System.Environment.GetEnvironmentVariable("L2_HIDEUI") == "1") _hudLayer.Visible = false;   // desktop check
    }

    private void SendChat()
    {
        string text = _chatInput.Text.Trim();
        _chatInput.Text = "";
        _chatInput.ReleaseFocus();
        if (text.Length == 0) return;
        if (text.Equals("/loc", StringComparison.OrdinalIgnoreCase))
        {
            // local command (not sent): server coordinates and the drawn height, for reports about places in the world
            lock (_world.Sync)
            {
                var me = _world.Me;
                _world.Chat.Add(new ChatLine(DateTime.Now, -1, "", $"Loc: {me.X}, {me.Y}, {me.Z}  (drawn {_meNode.Position.Y / S:0})", null));
            }
            System.IO.File.AppendAllText(System.IO.Path.Combine(OS.GetUserDataDir(), "loc.log"), $"{DateTime.Now:HH:mm:ss} {_world.Me.X},{_world.Me.Y},{_world.Me.Z}\n");
            return;
        }
        // GM //commands → SendBypassBuildCmd 0x74 (same as PC client). Not Say2, not HTML Bypass 0x23.
        if (text.StartsWith("//"))
        {
            string cmd = text.Trim();
            if (cmd.Length <= 2) return;
            string payload = cmd[2..].Trim();
            System.Threading.Tasks.Task.Run(() =>
            {
                try { _client?.AdminBypass(cmd); }
                catch (Exception e) { CallDeferred(nameof(ShowChatSendError), e.Message); }
            });
            ShowNotice($"{Lang.T("Sent")} [0x74]: //{payload}");
            return;
        }
        // the client's prefixes pick the channel: "name text a private message, ! shout, # party, @ clan, + trade,
        // $ alliance, % hero; without one the message goes to the channel of the selected tab
        // (Say2: 0 all, 8 trade, 3 party, 4 clan, 9 alliance)
        if (text[0] == '"')
        {
            int space = text.IndexOf(' ');
            string to = space > 1 ? text[1..space] : "", body = space > 1 ? text[(space + 1)..].Trim() : "";
            if (to.Length > 0 && body.Length > 0)
            {
                string tTo = to, tBody = body;
                System.Threading.Tasks.Task.Run(() => { try { _client?.Tell(tTo, tBody); } catch (Exception e) { CallDeferred(nameof(ShowChatSendError), e.Message); } });
            }
            return;
        }
        int? prefixed = text[0] switch { '!' => 1, '#' => 3, '@' => 4, '+' => 8, '$' => 9, '%' => 17, _ => null };
        if (prefixed is { } type)
        {
            string body = text[1..].Trim();
            if (body.Length > 0)
            {
                string tBody = body; int tType = type;
                System.Threading.Tasks.Task.Run(() => { try { _client?.Say(tBody, tType); } catch (Exception e) { CallDeferred(nameof(ShowChatSendError), e.Message); } });
            }
            return;
        }
        int channel = _chatFilter switch { 1 => 8, 2 => 3, 3 => 4, 4 => 9, _ => 0 };
        // Off main thread: TcpClient.Write can block up to SendTimeout and freeze the whole UI.
        string sendText = text;
        int sendCh = channel;
        System.Threading.Tasks.Task.Run(() =>
        {
            try { _client?.Say(sendText, sendCh); }
            catch (Exception e) { CallDeferred(nameof(ShowChatSendError), e.Message); }
        });
    }

    private void ShowChatSendError(string message) => ShowNotice("Chat: " + message);

    /// <summary>Chat types shown on the selected tab (Say2: 0 all, 1 shout, 2 tell, 3 party, 4 clan, 8 trade, 9 alliance).</summary>
    private bool ChatVisible(int type) => type == 2 || _chatFilter switch   // a private message is seen on every tab
    {
        1 => type is 8 or 1,
        2 => type == 3,
        3 => type == 4,
        4 => type == 9,
        5 => type == -1,
        _ => true,
    };

    private static Dictionary<int, (string Text, string Color)>? _sysMsgs;
    private static Dictionary<int, string>? _sysMsgStrings;
    private static readonly string[] ElementNames = { "Fire", "Water", "Wind", "Earth", "Holy", "Dark" };

    /// <summary>Wire FormatSystemMessage before EnterWorld so welcome Say2 sysmsg ids resolve (not "#34").</summary>
    static GameView() => EnsureSysMsgWiring();

    /// <summary>Call from Main._Ready so the table is ready before EnterWorld packets arrive.</summary>
    public static void EnsureSysMsgWiring()
    {
        World.FormatSystemMessage = SystemMessageText;
        _ = SystemMessageText(34, new List<object>()); // force table load (welcome id)
    }

    /// <summary>A system message as the client shows it: the GoD SystemMsg text (icons/sysmsg.tsv,
    /// tools/dat/export_sysmsg.py) with $s1.. replaced by the parameters - names of items, skills, NPC.</summary>
    private static (string Text, string Color) SystemMessageText(int id, List<object> args)
    {
        if (_sysMsgs is null)
        {
            _sysMsgs = new();
            void LoadSys(string path)
            {
                if (!File.Exists(path)) return;
                foreach (var line in File.ReadLines(path))
                {
                    var p = line.Split('\t');
                    if (p.Length >= 3 && int.TryParse(p[0], out int mid)) _sysMsgs[mid] = (p[1].Replace("\\n", "\n"), "#" + p[2]);
                }
            }
            void LoadPacked(string resPath)
            {
                if (!Godot.FileAccess.FileExists(resPath)) return;
                using var fa = Godot.FileAccess.Open(resPath, Godot.FileAccess.ModeFlags.Read);
                if (fa is null) return;
                foreach (var line in fa.GetAsText().Split('\n'))
                {
                    var p = line.TrimEnd('\r').Split('\t');
                    if (p.Length >= 3 && int.TryParse(p[0], out int mid))
                        _sysMsgs[mid] = (p[1].Replace("\\n", "\n"), "#" + p[2]);
                }
            }
            // Prefer device assets (AssetSync / adb push). EN/ES UI must not fall back to a missing RU table.
            string path = Assets.Localized("icons/sysmsg.tsv");
            LoadSys(path);
            if (_sysMsgs.Count == 0 && GameSettings.Language != "ru")
            {
                // Bundled in APK via export include_filter=data/* (also works after adb push to assets/icons).
                string bundled = ProjectSettings.GlobalizePath("res://data/sysmsg.en.tsv");
                LoadSys(bundled);
                if (_sysMsgs.Count == 0) LoadPacked("res://data/sysmsg.en.tsv");
            }
            // Always merge packed EN when assets table is thin (partial push) and UI is western.
            if (GameSettings.Language != "ru" && _sysMsgs.Count < 100)
                LoadPacked("res://data/sysmsg.en.tsv");
            // One-shot breadcrumb: if #34 still shows, path/count tells us the table never loaded.
            World.DebugLog?.Invoke($"sysmsg table path={path} exists={File.Exists(path)} count={_sysMsgs.Count} assetsRoot={Assets.Root}");
        }
        string Arg(object a) => a switch
        {
            ValueTuple<string, object> { Item1: "item", Item2: int item } => Names.Item(item),
            ValueTuple<string, object> { Item1: "npc", Item2: int npc } => Names.Npc(npc),
            ValueTuple<string, object> { Item1: "skill", Item2: ValueTuple<int, int> sk } => SkillInfo(sk.Item1, sk.Item2).Name,
            ValueTuple<string, object> { Item1: "sysstring", Item2: int ss } => (_sysMsgStrings ??= LoadTable("sysstrings.tsv", 1)).GetValueOrDefault(ss, ss.ToString()),
            ValueTuple<string, object> { Item1: "element", Item2: int el } => el >= 0 && el < ElementNames.Length ? Lang.T(ElementNames[el]) : el.ToString(),
            ValueTuple<string, object> { Item2: var v } => v?.ToString() ?? "",
            ValueTuple<int, int, int> xyz => $"{xyz.Item1}, {xyz.Item2}, {xyz.Item3}",
            long n => n.ToString("N0"),
            int n => n.ToString("N0"),
            _ => a?.ToString() ?? "",
        };
        if (!_sysMsgs.TryGetValue(id, out var m)) return (string.Join(" ", args.Select(Arg)) is { Length: > 0 } t ? t : $"#{id}", "#b09b79");
        string text = m.Text;
        for (int i = args.Count; i >= 1; i--)
        {
            string v = Arg(args[i - 1]);
            text = text.Replace("$s" + i, v).Replace("$S" + i, v).Replace("$c" + i, v).Replace("$C" + i, v);
        }
        return (text, m.Color);
    }

    // ------------------------------------------------------------------ pieces
    public static Dictionary<int, string> LoadTable(string file, int column)
    {
        var map = new Dictionary<int, string>();
        string path = Assets.Localized("icons/" + file);
        if (File.Exists(path))
            foreach (var line in File.ReadLines(path))
            {
                var p = line.Split('\t');
                if (p.Length > column && int.TryParse(p[0], out int id)) map[id] = p[column];
            }
        return map;
    }

    private static Texture2D? IconFile(string icon) => Assets.LoadTexture("icons/" + icon.Split('.')[^1].ToLowerInvariant() + ".png");

    /// <summary>The colour of a monster's name by its level against mine (the client's "con" colours): blue far below, light
    /// blue below, green a little below, white the same, then light red, red and crimson for 7 and more levels above.</summary>
    public static Color ConColor(int monster, int mine)
    {
        if (monster <= 0 || mine <= 0) return Colors.White;
        int d = monster - mine;
        return d switch
        {
            <= -8 => new Color(0.35f, 0.5f, 1f),
            <= -5 => new Color(0.45f, 0.8f, 1f),
            <= -2 => new Color(0.4f, 0.9f, 0.4f),
            <= 1 => Colors.White,
            <= 4 => new Color(1f, 0.62f, 0.5f),
            <= 6 => new Color(1f, 0.28f, 0.25f),
            _ => new Color(0.78f, 0.05f, 0.2f),
        };
    }

    public static Texture2D? ItemIcon(int itemId)
    {
        _itemIcons ??= LoadTable("itemicons.tsv", 1);
        return _itemIcons.TryGetValue(itemId, out var f) ? IconFile(f) : null;
    }

    public static Texture2D? SkillIcon(int skillId)
    {
        _skillIcons ??= LoadTable("skillicons.tsv", 1);
        return _skillIcons.TryGetValue(skillId, out var f) ? IconFile(f) : null;
    }

    /// <summary>The "add a window" icon: two overlapping windows with a gold plus, drawn here (the client has none like it).</summary>
    private static Texture2D AddWindowIcon()
    {
        const int n = 64;
        var img = Image.CreateEmpty(n, n, false, Image.Format.Rgba8);
        var edge = new Color(0.82f, 0.86f, 0.95f);
        var back = new Color(0.30f, 0.34f, 0.44f);
        var front = new Color(0.12f, 0.14f, 0.20f);
        var gold = new Color(1f, 0.82f, 0.25f);
        void Frame(int x, int y, int w, int h, Color fill)
        {
            img.FillRect(new Rect2I(x, y, w, h), edge);
            img.FillRect(new Rect2I(x + 2, y + 2, w - 4, h - 4), fill);
            img.FillRect(new Rect2I(x + 2, y + 2, w - 4, 6), edge * 0.8f);   // the title bar
        }
        Frame(6, 6, 38, 30, back);
        Frame(20, 22, 38, 32, front);
        img.FillRect(new Rect2I(35, 32, 8, 20), gold);   // the plus
        img.FillRect(new Rect2I(29, 38, 20, 8), gold);
        return ImageTexture.CreateFromImage(img);
    }

    public static Texture2D? ActionIcon(int action)
    {
        _actionIconFiles ??= LoadTable("actions.tsv", 2);
        return _actionIconFiles.TryGetValue(action, out var f) ? IconFile(f) : null;
    }

    /// <summary>A gauge from the client's own Gauge_DF_* textures (fill and background centre pieces).</summary>
    private static ProgressBar SysGauge(string name, float width, float height)
    {
        var bar = new ProgressBar { CustomMinimumSize = new Vector2(width, height), Size = new Vector2(width, height), ShowPercentage = false, MaxValue = 1, Value = 1, MouseFilter = Control.MouseFilterEnum.Ignore };
        StyleBoxTexture Piece(string part)
        {
            string rel = Assets.PathOf($"sys/L2UI_CT1/{name}_{part}.png");
            string pkg = System.IO.File.Exists(rel) ? "L2UI_CT1" : "L2UI_CT2";
            var tex = Assets.LoadTrimmed($"sys/{pkg}/{name}_{part}.png");
            var box = new StyleBoxTexture { Texture = tex };
            box.ContentMarginLeft = box.ContentMarginRight = box.ContentMarginTop = box.ContentMarginBottom = 0;
            return box;
        }
        bar.AddThemeStyleboxOverride("fill", Piece("Center"));
        bar.AddThemeStyleboxOverride("background", Piece("bg_Center"));
        var text = L2Ui.Label("", L2Ui.Small - 1, Colors.White, true);
        text.Name = "Value";
        text.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.VerticalAlignment = VerticalAlignment.Center;
        bar.AddChild(text);
        return bar;
    }

    /// <summary>The big class mark (PlayerStatusWnd_ClassMark_N_Big, its painted part) for the status window.</summary>
    internal static Texture2D? ClassMarkBig(int classId) =>
        Assets.LoadTrimmed($"sys/L2UI_CT1/PlayerStatusWnd_ClassMark_{classId}_Big.png") ?? Assets.LoadTrimmed($"sys/L2UI_CT2/PlayerStatusWnd_ClassMark_{classId}_Big.png") ?? ClassMark(classId);

    private static Texture2D? ClassMark(int classId) =>
        L2Ui.Sys($"L2UI_CT1.PlayerStatusWnd_ClassMark_{classId}_Small") ?? L2Ui.Sys($"L2UI_CT2.PlayerStatusWnd_ClassMark_{classId}_Small");   // GoD first

    private static Dictionary<(int, int), (string Name, string Text)>? _skillNames;
    private static void ResetSkillNames() => _skillNames = null;

    /// <summary>Name and description of a skill level from the client (SkillName-ru.dat).</summary>
    public static (string Name, string Text) SkillInfo(int id, int level)
    {
        if (_skillNames is null)
        {
            _skillNames = new();
            string path = Assets.Localized("icons/skillnames.tsv");
            if (File.Exists(path))
                foreach (var line in File.ReadLines(path))
                {
                    var p = line.Split('\t');
                    if (p.Length >= 4 && int.TryParse(p[0], out int sid) && int.TryParse(p[1], out int lv)) _skillNames[(sid, lv)] = (p[2], p[3]);
                }
        }
        if (_skillNames.TryGetValue((id, level), out var v)) return v;
        return _skillNames.TryGetValue((id, 1), out v) ? v : ($"Skill {id}", "");
    }

    /// <summary>A client button texture drawn as it is (it carries its own frame).</summary>
    private Control MakeClientButton(Texture2D tex, Rect2 rect)
    {
        var t = new TextureRect { Texture = tex, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, Position = rect.Position, Size = rect.Size, MouseFilter = Control.MouseFilterEnum.Ignore };
        _hudRoot.AddChild(t);
        return t;
    }

    private Control MakeIconTile(Texture2D? icon, Rect2 rect)
    {
        var panel = new Panel { Position = rect.Position, Size = rect.Size, MouseFilter = Control.MouseFilterEnum.Ignore };
        panel.AddThemeStyleboxOverride("panel", L2Ui.Box("windows_df_small_bg", 4, 0, new Color(1, 1, 1, 0.85f)));
        var tex = new TextureRect { Texture = icon, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = Control.MouseFilterEnum.Ignore };
        tex.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        tex.OffsetLeft = tex.OffsetTop = 2;
        tex.OffsetRight = tex.OffsetBottom = -2;
        panel.AddChild(tex);
        var frame = new TextureRect { Texture = L2Ui.Icon("inventory_outline"), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = Control.MouseFilterEnum.Ignore };
        frame.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        panel.AddChild(frame);
        _hudRoot.AddChild(panel);
        return panel;
    }

    /// <summary>Draggable buff/debuff tray: 12 icons per row, position saved in GameSettings.Windows.</summary>
    private Control MakeEffectTray(string key, Vector2 fallback, out GridContainer grid)
    {
        var panel = new Panel
        {
            Position = GameSettings.Windows.TryGetValue(key, out var saved) ? saved : fallback,
            CustomMinimumSize = new Vector2(12 * 24 + 8, 28),
            Size = new Vector2(12 * 24 + 8, 56),
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
        grid = new GridContainer { Columns = 12, Position = new Vector2(2, 2), MouseFilter = Control.MouseFilterEnum.Ignore };
        grid.AddThemeConstantOverride("h_separation", 2);
        grid.AddThemeConstantOverride("v_separation", 2);
        panel.AddChild(grid);
        bool dragging = false;
        panel.GuiInput += e =>
        {
            if (e is InputEventScreenTouch t)
            {
                if (t.Pressed) { dragging = true; panel.AcceptEvent(); }
                else if (dragging)
                {
                    dragging = false;
                    GameSettings.Windows[key] = panel.Position;
                    GameSettings.MarkDirty();
                    panel.AcceptEvent();
                }
            }
            else if (e is InputEventScreenDrag d && dragging)
            {
                var vp = panel.GetViewportRect().Size;
                panel.Position = (panel.Position + d.Relative).Clamp(Vector2.Zero, (vp - panel.Size).Max(Vector2.Zero));
                panel.AcceptEvent();
            }
            else if (e is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left)
            {
                if (mb.Pressed) { dragging = true; panel.AcceptEvent(); }
                else if (dragging)
                {
                    dragging = false;
                    GameSettings.Windows[key] = panel.Position;
                    GameSettings.MarkDirty();
                    panel.AcceptEvent();
                }
            }
            else if (e is InputEventMouseMotion mm && dragging)
            {
                var vp = panel.GetViewportRect().Size;
                panel.Position = (panel.Position + mm.Relative).Clamp(Vector2.Zero, (vp - panel.Size).Max(Vector2.Zero));
                panel.AcceptEvent();
            }
        };
        return panel;
    }

    private Control MakeRing(Texture2D? icon, Vector2 center, float radius)
    {
        var root = new Control { Position = center - new Vector2(radius, radius), Size = new Vector2(radius * 2, radius * 2), MouseFilter = Control.MouseFilterEnum.Ignore };
        var ring = new TextureRect { Texture = L2Ui.Tex("radar_back"), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = Control.MouseFilterEnum.Ignore };
        ring.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        root.AddChild(ring);
        var inner = new TextureRect { Texture = icon, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = Control.MouseFilterEnum.Ignore };
        inner.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        float pad = radius * 0.42f;
        inner.OffsetLeft = inner.OffsetTop = pad;
        inner.OffsetRight = inner.OffsetBottom = -pad;
        root.AddChild(inner);
        _hudRoot.AddChild(root);
        return root;
    }

    private bool _shiftArmed, _ctrlOn;
    private Control? _shiftGlow, _ctrlGlow;

    /// <summary>A pulsing round glow around a ring button, hidden until the key is pressed.</summary>
    private static Control MakeGlow(Control ring, Color color)
    {
        var glow = new Panel { MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false, ShowBehindParent = true };
        glow.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        glow.OffsetLeft = glow.OffsetTop = -6;
        glow.OffsetRight = glow.OffsetBottom = 6;
        var box = new StyleBoxFlat { BgColor = new Color(color, 0.25f), BorderColor = color, ShadowColor = new Color(color, 0.8f), ShadowSize = 10 };
        box.SetBorderWidthAll(2);
        box.SetCornerRadiusAll(64);
        glow.AddThemeStyleboxOverride("panel", box);
        ring.AddChild(glow);
        var tw = glow.CreateTween().SetLoops();
        tw.TweenProperty(glow, "modulate:a", 0.3f, 0.45).SetTrans(Tween.TransitionType.Sine);
        tw.TweenProperty(glow, "modulate:a", 1f, 0.45).SetTrans(Tween.TransitionType.Sine);
        return glow;
    }

    private void ToggleShift()
    {
        _shiftArmed = !_shiftArmed;
        if (_shiftGlow is not null) _shiftGlow.Visible = _shiftArmed;
    }

    private void ToggleCtrl()
    {
        _ctrlOn = !_ctrlOn;
        if (_ctrlGlow is not null) _ctrlGlow.Visible = _ctrlOn;
    }

    /// <summary>SHIFT is pressed for one tap only.</summary>
    private bool TakeShift()
    {
        if (!_shiftArmed) return false;
        ToggleShift();
        return true;
    }

    /// <summary>The frame of the client's shortcut group box (its left cell and border, the dark middle stretched).</summary>
    private static StyleBox RowBox => _rowBox ??= Assets.LoadTexture("sys/L2UI_CT1/ShortcutWnd_DF_SlotGroupBox.png") is { } t
        ? new StyleBoxTexture { Texture = t, RegionRect = new Rect2(0, 2, 40, 44), TextureMarginLeft = 4, TextureMarginRight = 4, TextureMarginTop = 4, TextureMarginBottom = 4 }
        : new StyleBoxFlat { BgColor = new Color(0.1f, 0.1f, 0.1f, 0.8f) };
    private static StyleBox? _rowBox;

    /// <summary>A shortcut slot: L2UI_CT1.ItemWindow_DF_SlotBox_Default (36x36 of its 64x64 canvas).</summary>
    private static StyleBox SlotBox => _slotBox ??= Assets.LoadTexture("sys/L2UI_CT1/ItemWindow_DF_SlotBox_Default.png") is { } t
        ? new StyleBoxTexture { Texture = t, RegionRect = new Rect2(0, 0, 36, 36), TextureMarginLeft = 3, TextureMarginRight = 3, TextureMarginTop = 3, TextureMarginBottom = 3 }
        : new StyleBoxFlat { BgColor = new Color(0.1f, 0.1f, 0.1f, 0.8f) };
    private static StyleBox? _slotBox;

    private Control MakeTex(string name, Rect2 rect)
    {
        var t = new TextureRect { Texture = L2Ui.Tex(name), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, Position = rect.Position, Size = rect.Size, MouseFilter = Control.MouseFilterEnum.Ignore };
        _hudRoot.AddChild(t);
        return t;
    }

    private void AddHotspot(Control view, Action press) => _hotspots.Add(new Hotspot { View = view, Press = press });

    private void BuildDeathWindow()
    {
        var w = new L2Window("You died", new Vector2(220, 230)) { Visible = false, Position = new Vector2(CanvasW / 2 - 110, 110) };
        _hudLayer.AddChild(w);
        _deathPanel = w;
        foreach (var (code, text) in new[] { (0, "To Village"), (1, "To Clan Hall"), (2, "To Castle"), (3, "To Fortress"), (4, "To Headquarters"), (5, "Fixed") })
        {
            int point = code;
            var b = L2Ui.Button(text, () => Safe(() => _client!.RestartPoint(point)), 200);
            b.CustomMinimumSize = new Vector2(200, 28);
            w.Body.AddChild(b);
            _restartButtons[code] = b;
        }
    }

    private void ApplySettings()
    {
        _hudRoot.Modulate = new Color(1, 1, 1, GameSettings.TransparentUi ? 0.88f : 1f);
        Engine.MaxFps = GameSettings.FpsLimit switch { 0 => 30, 1 => 60, _ => 0 };
        GetViewport().Scaling3DScale = GameSettings.RenderScale switch { 0 => 0.6f, 1 => 0.75f, _ => 1f };
        foreach (var light in NpcModels.FindAll<DirectionalLight3D>(this)) light.ShadowEnabled = GameSettings.Shadows;
        _camera.Far = GameSettings.TerrainRadius[GameSettings.TerrainRange] * S + 50;
    }

    // ------------------------------------------------------------------ shortcuts
    private void UseShortcut(int slot)
    {
        L2Net.Shortcut? sc;
        lock (_world.Sync) _world.Shortcuts.TryGetValue(slot, out sc);
        if (sc is null) return;
        switch (sc.Type)
        {
            case 1:
                bool enchanting;
                lock (_world.Sync) enchanting = _world.ItemEnchantOpen;
                if (enchanting)
                {
                    int oid = sc.Id;
                    Safe(() => { _client!.PutEnchantTarget(oid); _client!.RequestEnchantItem(oid, 0); });
                    lock (_world.Sync) { _world.ItemEnchantTarget = oid; _world.ItemEnchantVersion++; }
                }
                else Safe(() => _client!.UseItem(sc.Id));
                break;
            case 2: Safe(() => _client!.UseSkill(sc.Id, _ctrlOn, TakeShift())); break;
            case 3: DoAction(sc.Id); break;
            case 4: RunMacro(sc.Id); break;
            default: ShowNotice(Lang.T("Unknown shortcut type.")); break;
        }
    }

    /// <summary>Run a server macro (skills, //admin chat lines, bar shortcuts). Delays are skipped on mobile.</summary>
    private void RunMacro(int macroId)
    {
        List<World.MacroCmd> cmds;
        string name;
        lock (_world.Sync)
        {
            if (!_world.Macros.TryGetValue(macroId, out var m))
            {
                ShowNotice(Lang.T("Macro not found."));
                return;
            }
            name = m.Name;
            cmds = m.Commands;
        }
        if (cmds.Count == 0)
        {
            // Fallback: macros named //hide … → BuildCmd 0x74.
            if (name.StartsWith("//")) { Safe(() => _client!.AdminBypass(name)); ShowNotice($"{Lang.T("Sent")} [0x74]: {name}"); return; }
            ShowNotice($"Macro «{name}»: {Lang.T("No commands in this macro.")}");
            return;
        }
        foreach (var c in cmds)
        {
            switch (c.Type)
            {
                case 1:
                    Safe(() => _client!.UseSkill(c.Id, _ctrlOn, TakeShift()));
                    break;
                case 3:
                {
                    string line = c.Text.Trim();
                    if (line.Length == 0) break;
                    if (line.StartsWith("//")) Safe(() => _client!.AdminBypass(line));
                    else if (line.StartsWith("bypass", StringComparison.OrdinalIgnoreCase))
                    {
                        string b = line["bypass".Length..].Trim();
                        Safe(() => _client!.Bypass(b));
                    }
                    else Safe(() => _client!.Say(line));
                    break;
                }
                case 4:
                    // Tab/Slot from MacroList (schema PlusOne): treat as page + index on the 12-slot pages.
                    UseShortcut(Math.Max(0, c.Id) * 12 + Math.Clamp(c.Aux, 0, 11));
                    break;
                case 6:
                    break; // delay ignored on mobile
            }
        }
    }

    /// <summary>Server slot of a bar cell: row r shows page (current + r).</summary>
    private const int BarRows = 4;
    private readonly int[] _rowPage = { 0, 1, 2, 3 };
    private int BarSlot(int row, int index) => _rowPage[row] * 12 + index;

    /// <summary>Pages a bar row and remembers the pages of this character for the next login.</summary>
    private void TurnPage(int row, int step)
    {
        if (GameSettings.LockBar) { ShowNotice(Lang.T("The shortcut bar is locked.")); return; }   // no page flips in a fight
        _rowPage[row] = (_rowPage[row] + step) % 10;
        if (_barOwner.Length > 0)
        {
            GameSettings.BarPages[_barOwner] = (int[])_rowPage.Clone();
            GameSettings.MarkDirty();
        }
    }

    private string _barOwner = "";
    private double _autoShotsAt = -1;
    private int _autoShotsPets = -1, _autoShotsTries;

    /// <summary>Auto shots survive a relogin: the shots the player switched on (GameSettings.AutoShots, changed only by
    /// the player's own toggles) are switched on again once the inventory is here, and again when a summon appears
    /// (pet / servitor shots need a summon; the server refuses them before it is called).</summary>
    private void UpdateAutoShots()
    {
        if (_barOwner.Length == 0 || _client is null) return;
        if (!GameSettings.AutoShots.TryGetValue(_barOwner, out var saved) || saved.Length == 0) return;
        double now = Time.GetTicksMsec() / 1000.0;
        List<int> send = new();
        lock (_world.Sync)
        {
            if (_world.Inventory.Count == 0) return;
            if (_autoShotsAt < 0) { _autoShotsAt = now; _autoShotsTries = 3; _autoShotsPets = _world.PetInfos; }
            if (_world.PetInfos != _autoShotsPets) { _autoShotsPets = _world.PetInfos; _autoShotsTries = 2; _autoShotsAt = now - 4; }
            if (_autoShotsTries <= 0 || now - _autoShotsAt < 4) return;
            _autoShotsAt = now;
            _autoShotsTries--;
            foreach (int id in saved)
                if (!_world.AutoShots.Contains(id) && _world.Inventory.Values.Any(i => i.Item == id && i.Count > 0)) send.Add(id);
        }
        foreach (int id in send) Safe(() => _client!.AutoShot(id, true));
    }

    /// <summary>The rows show the pages this character had last time.</summary>
    private void RestoreBar(string character)
    {
        _barOwner = character;
        _autoShotsAt = -1;   // the saved auto shots are switched on again once the inventory has come
        _autoShotsTries = 0;
        if (GameSettings.BarPages.TryGetValue(character, out var pages))
            for (int i = 0; i < Math.Min(pages.Length, _rowPage.Length); i++) _rowPage[i] = Math.Clamp(pages[i], 0, 9);
    }

    /// <summary>Something dragged from a window onto a bar cell: register it on the server (it answers with
    /// ShortCutRegister, which updates the bar). Kind: 1 item (id = object id), 2 skill, 3 action, 4 macro.</summary>
    private void DropOnSlot(int slot, ShortcutDrag drag)
    {
        if (drag.FromSlot == slot) return;
        L2Net.Shortcut? there;
        lock (_world.Sync)
        {
            _world.Shortcuts.TryGetValue(slot, out there);
            _world.Shortcuts[slot] = new L2Net.Shortcut(drag.Type, drag.Id, drag.Level);   // shown at once; the server confirms
        }
        Safe(() => _client!.RegisterShortcut(drag.Type, slot, drag.Id, drag.Level));
        if (drag.FromSlot < 0) return;
        if (there is not null)
        {
            // dragged from a cell onto a filled cell: the two swap places
            lock (_world.Sync) _world.Shortcuts[drag.FromSlot] = there;
            Safe(() => _client!.RegisterShortcut(there.Type, drag.FromSlot, there.Id, there.Level));
        }
        else DeleteShortcut(drag.FromSlot);   // moved from another cell
    }

    private void DeleteShortcut(int slot)
    {
        Safe(() => _client!.DeleteShortcut(slot));
        lock (_world.Sync) _world.Shortcuts.Remove(slot);
    }

    private (L2Net.Shortcut? Shortcut, Texture2D? Icon) ShortcutAt(int slot)
    {
        lock (_world.Sync)
        {
            if (!_world.Shortcuts.TryGetValue(slot, out var sc)) return (null, null);
            Texture2D? icon = sc.Type switch
            {
                1 => _world.Inventory.TryGetValue(sc.Id, out var it) ? ItemIcon(it.Item) : null,
                2 => SkillIcon(sc.Id),
                3 => ActionIcon(sc.Id),
                _ => null,
            };
            return (sc, icon);
        }
    }

    private static readonly Key[] RowKeys = { Key.Key1, Key.Key2, Key.Key3, Key.Key4, Key.Key5, Key.Key6, Key.Key7, Key.Key8, Key.Key9, Key.Key0, Key.Minus, Key.Equal };
    private static readonly Key[] FKeys = { Key.F1, Key.F2, Key.F3, Key.F4, Key.F5, Key.F6, Key.F7, Key.F8, Key.F9, Key.F10, Key.F11, Key.F12 };

    public override void _UnhandledKeyInput(InputEvent e)
    {
        if (e is not InputEventKey k || !k.Pressed || k.Echo) return;
        int f = Array.IndexOf(FKeys, k.Keycode), n = Array.IndexOf(RowKeys, k.Keycode);
        if (f >= 0) UseShortcut(BarSlot(0, f));
        else if (n >= 0) UseShortcut(BarSlot(k.ShiftPressed ? 1 : 0, n));
        else if (k.Keycode == Key.Tab) NextTarget();
        else if (k.Keycode == Key.Escape) Safe(() => _client!.CancelTarget());
        else if (k.Keycode == Key.Space) Attack();
        else if (k.Keycode == Key.F && !k.CtrlPressed) PickUp();
        else if (k.Keycode == Key.Alt) { }
        else if (k.AltPressed && k.Keycode == Key.B) Safe(() => _client!.OpenBoard());
        else if (k.AltPressed && k.Keycode == Key.T) OpenWindow("Status");
        else if (k.AltPressed && k.Keycode == Key.V || k.Keycode == Key.I && k.AltPressed) OpenWindow("Inventory");
        else if (k.AltPressed && k.Keycode == Key.K) OpenWindow("Skills");
        else if (k.AltPressed && k.Keycode == Key.C) OpenWindow("Actions");
        else if (k.AltPressed && k.Keycode == Key.U) OpenWindow("Quest");
        else if (k.AltPressed && k.Keycode == Key.N) OpenWindow("Clan");
        else if (k.AltPressed && k.Keycode == Key.M) OpenWindow("Map");
        else if (k.Keycode == Key.Enter) _chatInput.GrabFocus();
        else if (k.Keycode == Key.Pageup) TurnPage(0, 9);
        else if (k.Keycode == Key.Pagedown) TurnPage(0, 1);
        else return;
        GetViewport().SetInputAsHandled();
    }

    /// <summary>PC: W A S D run relative to the camera (like the joystick), Q/E turn the camera.</summary>
    private void UpdateKeyboard(double delta)
    {
        if (_chatInput.HasFocus() || _joystickTouch >= 0) return;
        var v = Vector2.Zero;
        if (Input.IsKeyPressed(Key.W)) v.Y -= 1;
        if (Input.IsKeyPressed(Key.S)) v.Y += 1;
        if (Input.IsKeyPressed(Key.A)) v.X -= 1;
        if (Input.IsKeyPressed(Key.D)) v.X += 1;
        if (Input.IsKeyPressed(Key.Q)) _yaw += (float)delta * 1.8f;
        if (Input.IsKeyPressed(Key.E)) _yaw -= (float)delta * 1.8f;
        bool wasMoving = _keyboardVector != Vector2.Zero;
        _keyboardVector = v == Vector2.Zero ? v : v.Normalized();
        if (_keyboardVector != Vector2.Zero)
        {
            _joystickVector = _keyboardVector;
            _joystickTouch = -2;          // the joystick code sends the move orders
            UpdateJoystick(delta);
            _joystickTouch = -1;
        }
        else if (wasMoving)
        {
            _joystickVector = Vector2.Zero;
            StopRunning();
        }
    }

    private Vector2 _keyboardVector;

    private static Dictionary<int, (string Operate, string Target, string Scope, string Object)>? _skillTypes;

    /// <summary>A skill's kind from the server's skilldata (icons/skilltypes.tsv, tools/dat/export_skilltypes.py).</summary>
    private static (string Operate, string Target, string Scope, string Object) SkillType(int skill)
    {
        if (_skillTypes is null)
        {
            _skillTypes = new();
            string path = Assets.PathOf("icons/skilltypes.tsv");
            if (File.Exists(path))
                foreach (var line in File.ReadLines(path))
                {
                    var p = line.Split('\t');
                    if (p.Length >= 4 && int.TryParse(p[0], out int id)) _skillTypes[id] = (p[1], p[2], p[3], p.Length > 4 ? p[4] : "");
                }
        }
        return _skillTypes.GetValueOrDefault(skill, ("", "", "", ""));
    }

    private static bool IsToggle(int skill) => SkillType(skill).Operate == "T";

    /// <summary>A buff that can be kept up automatically: an active friendly buff (Skillgrp buff, not a toggle), on
    /// myself, one target or the party / clan.</summary>
    private static bool IsAutoBuff(int skill)
    {
        var t = SkillType(skill);
        return t.Operate is "A1" or "A2" && IsBuff(skill) && t.Object != "not_friend" && t.Target is "self" or "target" or "none" or "summon" or "party";
    }

    private bool AutoBuffOn(int skill) => _barOwner.Length > 0 && GameSettings.AutoBuffs.TryGetValue(_barOwner, out var set) && set.Contains(skill);

    /// <summary>Long press on a buff skill on the bar: automatic re-buffing on or off (only skills, never macros).</summary>
    private void ToggleAutoBuff(int skill)
    {
        if (!IsAutoBuff(skill) || _barOwner.Length == 0) { Safe(() => _client!.UseSkill(skill, _ctrlOn, TakeShift())); return; }
        var set = new HashSet<int>(GameSettings.AutoBuffs.GetValueOrDefault(_barOwner) ?? Array.Empty<int>());
        bool on = set.Add(skill);
        if (!on) set.Remove(skill);
        GameSettings.AutoBuffs[_barOwner] = set.ToArray();
        GameSettings.MarkDirty();
        _autoBuffAt = 0;
        ShowNotice(Lang.T(on ? "Automatic buff on." : "Automatic buff off."));
    }

    /// <summary>Cast twice on this one and still not seen there (another effect id, refused): half a minute off.</summary>
    private bool Stuck(int skill, int target) =>
        _autoBuffTries.TryGetValue((skill, target), out var t) && t.Count >= 2 && Time.GetTicksMsec() / 1000.0 - t.First < 30;

    private double _autoBuffAt;
    private readonly Dictionary<int, double> _autoBuffCast = new();
    private readonly Dictionary<(int Skill, int Target), (int Count, double First)> _autoBuffTries = new();

    /// <summary>
    /// Automatic re-buffing of the buffs switched on for it (they must stay on the bar): a buff is cast again when it
    /// is not on me or ends in 5 s (taken off, dispelled, run out), and - party / clan buffs and buffs on a target - when
    /// a party member near me lacks it (one who joined, one who lost it); a buff on one target first takes that member
    /// as the target. One cast at a time, not while casting, sitting, dead, in a store or while it reloads.
    /// </summary>
    private void UpdateAutoBuffs()
    {
        double now = Time.GetTicksMsec() / 1000.0;
        if (now - _autoBuffAt < 0.7 || _barOwner.Length == 0 || _client is null) return;
        _autoBuffAt = now;
        if (!GameSettings.AutoBuffs.TryGetValue(_barOwner, out var auto) || auto.Length == 0) return;
        if (Casting) return;
        int castSkill = 0, castOn = 0;
        lock (_world.Sync)
        {
            var me = _world.Me;
            if (me.Dead || me.Sitting || me.StoreType != 0) return;
            if (!GameSettings.AutoBuffInCombat && _world.InCombat.Contains(me.ObjectId)) return;   // the player forbade re-buffing in a fight
            var onBar = _world.Shortcuts.Values.Where(sc => sc.Type == 2).Select(sc => sc.Id).ToHashSet();
            foreach (int skill in auto)
            {
                if (!onBar.Contains(skill) || !_world.Skills.ContainsKey(skill)) continue;
                if (_world.SkillReady.TryGetValue(skill, out var ready) && ready > DateTime.Now) continue;
                if (_autoBuffCast.TryGetValue(skill, out double last) && now - last < 3) continue;   // the server's answer is on its way
                // cast twice and still not seen on the one it is for (another effect id, refused): wait half a minute
                var type = SkillType(skill);
                bool Lacks(IEnumerable<(int Skill, int Level, DateTime Until)> effects) =>
                    !effects.Any(e => e.Skill == skill && (e.Until == DateTime.MaxValue || (e.Until - DateTime.Now).TotalSeconds > 5));
                if (type.Target == "summon")
                {
                    // a buff of my summon (the golem): its effects come as the party's (PartySpelled with its id)
                    int pet = _world.MyPet;
                    if (pet != 0 && _world.Objects.TryGetValue(pet, out var po) && !po.Dead && Lacks(_world.PartyEffects.GetValueOrDefault(pet) ?? new()))
                    { if (!Stuck(skill, pet)) { castSkill = skill; castOn = pet; break; } }
                    continue;
                }
                if (Lacks(_world.Effects) && !Stuck(skill, me.ObjectId)) { castSkill = skill; castOn = me.ObjectId; break; }
                if (type.Scope is "party" or "party_pledge" || type.Target == "target")
                {
                    foreach (var m in _world.Party.Values)
                    {
                        if (m.ObjectId == me.ObjectId || !_world.Objects.TryGetValue(m.ObjectId, out var mo) || mo.Dead) continue;
                        double dx = mo.X - me.X, dy = mo.Y - me.Y;
                        if (dx * dx + dy * dy > 900.0 * 900.0) continue;   // only those near me
                        if (Lacks(_world.PartyEffects.GetValueOrDefault(m.ObjectId) ?? new()) && !Stuck(skill, m.ObjectId)) { castSkill = skill; castOn = m.ObjectId; break; }
                    }
                    if (castSkill != 0) break;
                }
            }
        }
        // the tries are forgotten once the buff is up again (no cast needed for it this round)
        foreach (var k in _autoBuffTries.Keys.ToList())
            if (now - _autoBuffTries[k].First > 30) _autoBuffTries.Remove(k);
        if (castSkill == 0) return;
        _autoBuffCast[castSkill] = now;
        var t0 = _autoBuffTries.TryGetValue((castSkill, castOn), out var had) ? had : (Count: 0, First: now);
        _autoBuffTries[(castSkill, castOn)] = (t0.Count + 1, t0.Count == 0 ? now : t0.First);
        int skillId = castSkill, target = castOn;
        Safe(() =>
        {
            // a buff on one target: that member becomes the target first (myself for my own)
            if (SkillType(skillId).Target == "target" && target != _world.Me.Target) _client!.Action(target);
            _client!.UseSkill(skillId, false, false);
        });
    }

    /// <summary>Mana Drug (726) and Mana Potion (728): the client keeps them on automatic use itself (the server has no such switch).</summary>
    private static bool IsManaPotion(int item) => item is 726 or 728;

    private bool AutoPotionOn(int item) => IsManaPotion(item) && _barOwner.Length > 0 && GameSettings.AutoPotions.TryGetValue(_barOwner, out var set) && set.Contains(item);

    private void ToggleAutoPotion(int item)
    {
        if (_barOwner.Length == 0) return;
        var set = new HashSet<int>(GameSettings.AutoPotions.GetValueOrDefault(_barOwner) ?? Array.Empty<int>());
        bool on = set.Add(item);
        if (!on) set.Remove(item);
        GameSettings.AutoPotions[_barOwner] = set.ToArray();
        GameSettings.MarkDirty();
        ShowNotice(Lang.T(on ? "Auto use enabled." : "Auto use disabled."));
    }

    private double _autoPotionAt, _manaRegenUntil;
    private readonly Dictionary<int, long> _manaPotCount = new();

    /// <summary>A mana potion on automatic use is drunk when MP falls under 60% (not in a store, dead or sitting), one in 6 s.
    /// Also notes every mana potion drunk (the bag count drops): the regeneration icon is shown for 15 s after it.</summary>
    private void UpdateAutoPotions()
    {
        double now = Time.GetTicksMsec() / 1000.0;
        int drunk = 0, useObj = 0;
        lock (_world.Sync)
        {
            var me = _world.Me;
            foreach (var kv in _world.Inventory)
            {
                if (!IsManaPotion(kv.Value.Item)) continue;
                long had = _manaPotCount.GetValueOrDefault(kv.Key, kv.Value.Count);
                if (kv.Value.Count < had) drunk++;
                _manaPotCount[kv.Key] = kv.Value.Count;
                if (useObj == 0 && kv.Value.Count > 0 && AutoPotionOn(kv.Value.Item)) useObj = kv.Key;
            }
            if (drunk > 0) _manaRegenUntil = now + 15;
            if (me.Dead || me.Sitting || me.StoreType != 0 || me.MaxMp <= 0 || me.Mp * 100 >= me.MaxMp * 60) useObj = 0;
        }
        if (useObj == 0 || now - _autoPotionAt < 6 || now < _manaRegenUntil || _client is null) return;
        _autoPotionAt = now;
        int obj = useObj;
        Safe(() => _client!.UseItem(obj));
    }

    /// <summary>Icons of the effects the client knows by itself: the weight penalty (on the debuff row, as the client shows it
    /// from the carried weight) and the mana regeneration after a mana potion (the server sends no effect for it).</summary>
    private void AddClientEffects(DateTime now)
    {
        long wv = _world.MeInfo.TryGetValue("Weight", out var w1) ? L2Net.Protocol.AsLong(w1) ?? 0 : 0;
        long wm = _world.MeInfo.TryGetValue("Max weight", out var w2) ? L2Net.Protocol.AsLong(w2) ?? 0 : 0;
        int level = L2Ui.WeightLevel(wv, wm);
        if (level > 0)
        {
            var info = SkillInfo(4270, level);
            var t = new TextureRect { Texture = SkillIcon(4270), CustomMinimumSize = new Vector2(22, 22), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = Control.MouseFilterEnum.Pass, TooltipText = $"{info.Name} {Lang.T("Lv.")} {level}\n{info.Text}" };
            var frame = new Panel { MouseFilter = Control.MouseFilterEnum.Ignore };
            frame.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            var fb = new StyleBoxFlat { DrawCenter = false, BorderColor = new Color(1f, 0.25f, 0.2f) };
            fb.SetBorderWidthAll(1);
            frame.AddThemeStyleboxOverride("panel", fb);
            t.AddChild(frame);
            var l = L2Ui.Label(level.ToString(), 9, Colors.White, true);
            l.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            l.HorizontalAlignment = HorizontalAlignment.Right;
            l.VerticalAlignment = VerticalAlignment.Bottom;
            t.AddChild(l);
            _debuffs.AddChild(t);
        }
        double left = _manaRegenUntil - Time.GetTicksMsec() / 1000.0;
        bool mpFull;
        lock (_world.Sync) mpFull = _world.Me.MaxMp > 0 && _world.Me.Mp >= _world.Me.MaxMp;
        if (left > 0 && !mpFull)
        {
            var t = new TextureRect { Texture = ItemIcon(728), CustomMinimumSize = new Vector2(22, 22), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = Control.MouseFilterEnum.Pass, TooltipText = Lang.T("MP regeneration") };
            var l = L2Ui.Label($"{(int)left}", 9, Colors.White, true);
            l.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            l.HorizontalAlignment = HorizontalAlignment.Right;
            l.VerticalAlignment = VerticalAlignment.Bottom;
            t.AddChild(l);
            _effects.AddChild(t);
        }
    }

    /// <summary>Long press on a soulshot / spiritshot shortcut: automatic use on or off (as in the client).</summary>
    private void ToggleAutoShot(int slot)
    {
        int itemId;
        bool on;
        lock (_world.Sync)
        {
            if (_world.Shortcuts.TryGetValue(slot, out var sk) && sk.Type == 2) { ToggleAutoBuff(sk.Id); return; }
            if (!_world.Shortcuts.TryGetValue(slot, out var sc) || sc.Type != 1 || !_world.Inventory.TryGetValue(sc.Id, out var it)) { UseShortcut(slot); return; }
            if (IsManaPotion(it.Item)) { ToggleAutoPotion(it.Item); return; }
            string name = Names.Item(it.Item);
            if (!name.Contains("Charge") && !name.Contains("Shot", StringComparison.OrdinalIgnoreCase)) { UseShortcut(slot); return; }
            itemId = it.Item;
            on = !_world.AutoShots.Contains(itemId);
        }
        Safe(() => _client!.AutoShot(itemId, on));
        // remembered for the next login (only the player's own choice: a refused pet shot stays remembered)
        if (_barOwner.Length > 0)
        {
            var set = new HashSet<int>(GameSettings.AutoShots.GetValueOrDefault(_barOwner) ?? Array.Empty<int>());
            if (on) set.Add(itemId); else set.Remove(itemId);
            GameSettings.AutoShots[_barOwner] = set.ToArray();
            GameSettings.MarkDirty();
        }
        ShowNotice(on ? "Auto use enabled." : "Auto use disabled.");
    }

    private void DoAction(int action)
    {
        switch (action)
        {
            case 2: Attack(); break;
            case 4: NextTarget(); break;
            case 5: PickUp(); break;
            case 7: InviteTarget(); break;
            case 8: Safe(() => _client!.LeaveParty()); break;
            case 9: OustTarget(); break;
            case 3: TradeTarget(); break;
            case 6: AssistTarget(); break;
            // the client's own actions (not RequestActionUse): hand the party over, invite into the command channel
            case 50:
            {
                string name = TargetPlayerName();
                if (name.Length == 0) { ShowNotice(Lang.T("Select a party member.")); break; }
                Safe(() => _client!.HandOverPartyLeader(name));
                break;
            }
            case 56:
            {
                string name = TargetPlayerName();
                if (name.Length == 0) { ShowNotice(Lang.T("Select a party leader.")); break; }
                Safe(() => _client!.InviteCommandChannel(name));
                break;
            }
            case 11: OpenWindow("Party matching"); Safe(() => _client!.ListPartyRooms(1)); break;
            case 64: OpenWindow("My teleports"); Safe(() => _client!.BookmarkList()); break;
            // everything else is the server's (sit, run, stores, socials, pet and summon orders...): CTRL / SHIFT go along
            default: Safe(() => _client!.BasicAction(action, _ctrlOn, TakeShift())); break;
        }
    }

    /// <summary>Exchange (action 3): a trade request to the targeted player.</summary>
    private void TradeTarget()
    {
        int target;
        bool player;
        lock (_world.Sync)
        {
            target = _world.Me.Target;
            player = _world.Objects.TryGetValue(target, out var t) && t.Kind == ObjectKind.Player;
        }
        if (!player) { ShowNotice(Lang.T("Select a player to trade with.")); return; }
        Safe(() => _client!.RequestTrade(target));
    }

    /// <summary>Assist (action 6): the target of my target becomes mine, as the client does.</summary>
    private void AssistTarget()
    {
        int next;
        lock (_world.Sync) next = _world.Objects.TryGetValue(_world.Me.Target, out var t) ? t.Target : 0;
        if (next == 0) { ShowNotice(Lang.T("Your target has no target.")); return; }
        Safe(() => _client!.Action(next));
    }

    private string TargetPlayerName()
    {
        lock (_world.Sync)
            return _world.Objects.TryGetValue(_world.Me.Target, out var t) && t.Kind == ObjectKind.Player ? t.Name
                : _world.Party.TryGetValue(_world.Me.Target, out var m) ? m.Name : "";
    }

    private void InviteTarget()
    {
        string name = TargetPlayerName();
        if (name.Length == 0) { ShowNotice(Lang.T("Select a player to invite to the party.")); return; }
        Safe(() => _client!.InviteParty(name));
        ShowNotice($"{Lang.T("Invite sent")}: {name}");
    }

    private void OustTarget()
    {
        string name = TargetPlayerName();
        if (name.Length == 0) { ShowNotice(Lang.T("Select a party member.")); return; }
        Safe(() => _client!.OustParty(name));
    }

    private int _inviteShown;

    /// <summary>AskJoinParty: the client's question window with Accept / Decline.</summary>
    /// <summary>Set by Main: whether a character name / object id is another window of this client.</summary>
    public Func<string, bool>? IsOwnName;
    public Func<int, bool>? IsOwnObject;
    private int _confirmShown;

    /// <summary>Questions from my other windows (a party invitation, a friend request, a trade request, a resurrection or summon
    /// question) are answered Yes at once: no switching between the windows to accept. Runs for the window in the scene and for
    /// the ones out of it.</summary>
    private void AutoAnswerOwn()
    {
        if (_client is null) return;
        (string From, int Version) party;
        (string Kind, string From, int Version) invite;
        (int Message, string Text, int Requester, int TimeMs, int Version) confirm;
        lock (_world.Sync) { party = _world.PartyInvite; invite = _world.Invite; confirm = _world.Confirm; }
        if (party.Version != _inviteShown && IsOwnName?.Invoke(party.From) == true)
        {
            _inviteShown = party.Version;
            World.DebugLog?.Invoke($"auto answer: party invitation of {party.From}");
            Safe(() => _client!.AnswerParty(true));
        }
        if (invite.Version != _otherInviteShown && (invite.Kind == "friend" || invite.Kind == "trade") && IsOwnName?.Invoke(invite.From) == true)
        {
            _otherInviteShown = invite.Version;
            World.DebugLog?.Invoke($"auto answer: {invite.Kind} of {invite.From}");
            Safe(() => { if (invite.Kind == "friend") _client!.AnswerFriend(true); else _client!.AnswerTrade(true); });
        }
        if (confirm.Version != _confirmShown && IsOwnObject?.Invoke(confirm.Requester) == true)
        {
            _confirmShown = confirm.Version;
            World.DebugLog?.Invoke($"auto answer: confirm {confirm.Message} of {confirm.Requester}");
            Safe(() => _client!.AnswerConfirm(confirm.Message, true, confirm.Requester));
        }
    }

    /// <summary>A question of the server (ConfirmDlg: resurrection, summon, teleport...) from anyone else: Yes / No with the time left.</summary>
    private void UpdateConfirm()
    {
        (int Message, string Text, int Requester, int TimeMs, int Version) c;
        lock (_world.Sync) c = _world.Confirm;
        if (c.Version == _confirmShown) return;
        _confirmShown = c.Version;
        var w = new L2Window(Lang.T("Confirmation"), new Vector2(280, 130)) { Position = new Vector2(CanvasW / 2 - 140, 150) };
        _hudLayer.AddChild(w);
        w.Body.AddChild(L2Ui.Label(c.Text, L2Ui.Font).With(l => { l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(260, 0); }));
        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        w.Body.AddChild(row);
        void Answer(bool yes) { Safe(() => _client!.AnswerConfirm(c.Message, yes, c.Requester)); w.QueueFree(); }
        row.AddChild(L2Ui.Button(Lang.T("Accept"), () => Answer(true), 100));
        row.AddChild(L2Ui.Button(Lang.T("Decline"), () => Answer(false), 100));
        InviteTimer(w, () => Answer(false), c.TimeMs > 0 ? Math.Min(c.TimeMs / 1000.0, 60) : 15);
    }

    private void UpdatePartyInvite()
    {
        (string From, int Version) invite;
        lock (_world.Sync) invite = _world.PartyInvite;
        if (invite.Version == _inviteShown) return;
        _inviteShown = invite.Version;
        var w = new L2Window("Party", new Vector2(260, 132)) { Position = new Vector2(CanvasW / 2 - 130, 150) };
        _hudLayer.AddChild(w);
        // as in the client: the question waits 15 seconds, then counts as declined
        var timer = L2Ui.Gauge("hp", 240, 6);
        L2Ui.SetGauge(timer, 15, 15, "");
        double left = 15;
        bool answered = false;
        var tick = new Timer { WaitTime = 0.1, Autostart = true };
        tick.Timeout += () =>
        {
            left -= 0.1;
            L2Ui.SetGauge(timer, Math.Max(0, left), 15, "");
            if (left <= 0 && !answered) { answered = true; Safe(() => _client!.AnswerParty(false)); w.QueueFree(); }
        };
        w.AddChild(tick);
        w.Body.AddChild(L2Ui.Label($"{invite.From} {Lang.T("invites you to the party.")}", L2Ui.Font).With(l => { l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(240, 0); }));
        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        w.Body.AddChild(row);
        row.AddChild(L2Ui.Button(Lang.T("Accept"), () => { answered = true; Safe(() => _client!.AnswerParty(true)); w.QueueFree(); }, 100));
        row.AddChild(L2Ui.Button(Lang.T("Decline"), () => { answered = true; Safe(() => _client!.AnswerParty(false)); w.QueueFree(); }, 100));
        w.Body.AddChild(timer);
    }

    private int _otherInviteShown;

    /// <summary>A friend (FriendAddRequest) or clan (AskJoinPledge) invitation: Accept / Decline.</summary>
    private void UpdateOtherInvite()
    {
        (string Kind, string From, int Version) invite;
        lock (_world.Sync) invite = _world.Invite;
        if (invite.Version == _otherInviteShown) return;
        _otherInviteShown = invite.Version;
        if (invite.Kind.StartsWith("couple:"))
        {
            // a couple social asked of me: its name, accept or refuse (C_EX_ANSWER_COUPLE_ACTION)
            var parts = invite.Kind.Split(':');
            int act = int.Parse(parts[1]), asker = int.Parse(parts[2]);
            string actName = LoadTable("actions.tsv", 1).GetValueOrDefault(act, act.ToString());
            var cw = new L2Window(Lang.T("Actions"), new Vector2(260, 120)) { Position = new Vector2(CanvasW / 2 - 130, 170) };
            _hudLayer.AddChild(cw);
            cw.Body.AddChild(L2Ui.Label($"{invite.From} {Lang.T("offers")}: {actName}", L2Ui.Font).With(l => { l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(240, 0); }));
            var crow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
            cw.Body.AddChild(crow);
            crow.AddChild(L2Ui.Button(Lang.T("Accept"), () => { Safe(() => _client!.AnswerCouple(act, true, asker)); cw.QueueFree(); }, 100));
            crow.AddChild(L2Ui.Button(Lang.T("Decline"), () => { Safe(() => _client!.AnswerCouple(act, false, asker)); cw.QueueFree(); }, 100));
            InviteTimer(cw, () => Safe(() => _client!.AnswerCouple(act, false, asker)));
            return;
        }
        bool friend = invite.Kind == "friend", trade = invite.Kind == "trade";
        var w = new L2Window(friend ? "Friends" : trade ? "Trade" : "Clan", new Vector2(260, 120)) { Position = new Vector2(CanvasW / 2 - 130, 170) };
        _hudLayer.AddChild(w);
        string text = friend ? $"{invite.From} {Lang.T("offers friendship.")}" : trade ? $"{invite.From} {Lang.T("offers a trade.")}" : $"{Lang.T("Invitation to the clan")} {invite.From}.";
        w.Body.AddChild(L2Ui.Label(text, L2Ui.Font).With(l => { l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(240, 0); }));
        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        w.Body.AddChild(row);
        void Answer(bool yes)
        {
            Safe(() => { if (friend) _client!.AnswerFriend(yes); else if (trade) _client!.AnswerTrade(yes); else _client!.AnswerPledge(yes); });
            w.QueueFree();
        }
        row.AddChild(L2Ui.Button(Lang.T("Accept"), () => Answer(true), 100));
        row.AddChild(L2Ui.Button(Lang.T("Decline"), () => Answer(false), 100));
        InviteTimer(w, () => Answer(false));
    }

    /// <summary>The bar under a question window: the time left to answer (15 s), then it counts as declined and the window goes.</summary>
    private void InviteTimer(L2Window w, Action onTimeout, double seconds = 15)
    {
        var bar = L2Ui.Gauge("hp", 240, 6);
        L2Ui.SetGauge(bar, seconds, seconds, "");
        w.Body.AddChild(bar);
        double left = seconds;
        var tick = new Timer { WaitTime = 0.1, Autostart = true };
        tick.Timeout += () =>
        {
            if (!IsInstanceValid(w) || w.IsQueuedForDeletion()) { tick.QueueFree(); return; }
            left -= 0.1;
            L2Ui.SetGauge(bar, Math.Max(0, left), seconds, "");
            if (left <= 0) { tick.Stop(); onTimeout(); w.QueueFree(); }
        };
        w.AddChild(tick);
    }

    /// <summary>Called from _Process under the world lock.</summary>
    /// <summary>Where the camera looks (L2 yaw): the map triangle turns with the view, as in the client.</summary>
    /// <summary>Where I am drawn now (L2 x, y): the map follows my running, not the last point the server sent.</summary>
    private (double X, double Y)? DrawnPosition() =>
        IsInstanceValid(_meNode) ? (_meNode.GlobalPosition.X / S, _meNode.GlobalPosition.Z / S) : null;

    private float ViewYaw()
    {
        if (!IsInstanceValid(_camera)) return _meYaw;
        var d = -_camera.GlobalBasis.Z;
        return d.X * d.X + d.Z * d.Z < 1e-6f ? _meYaw : Mathf.Atan2(d.Z, d.X);
    }

    private Label _targetMore = null!, _targetInfo = null!;
    private bool _targetExpanded;

    /// <summary>The target window: name and level, a close button; HP only for what can be fought (a town NPC shows
    /// none); the flag opens the details (HP numbers, kind, level, title).</summary>
    private void UpdateTargetWindow(WorldObject t)
    {
        _targetLabel.Text = (string.IsNullOrEmpty(t.Name) ? $"NPC {t.Template}" : t.Name) + (t.Level > 0 ? $"  {Lang.T("Lv.")} {t.Level}" : "");
        bool fight = t.Kind == ObjectKind.Player || (t.Kind == ObjectKind.Npc && t.Attackable);
        _targetLabel.AddThemeColorOverride("font_color", t.Kind == ObjectKind.Npc && t.Attackable ? ConColor(t.Level, (int)_world.Me.Level) : L2Ui.Text);
        _targetHp.Visible = fight;
        _targetMore.Visible = fight;
        _targetInfo.Visible = fight && _targetExpanded;
        _targetMore.Text = _targetExpanded ? "▲" : "▼";
        if (fight) SetBar(_targetHp, t.Hp, t.MaxHp);
        if (_targetInfo.Visible)
        {
            string kind = t.Kind == ObjectKind.Player ? Lang.T("Me") : Lang.T("Monster");
            // the server sends other creatures' HP as a part of 10 000 000 (HF GetHPToShow): a percentage then
            string hp = t.MaxHp <= 0 ? "HP ?" : t.MaxHp == 10000000 ? $"HP {100.0 * t.Hp / t.MaxHp:0.#}%" : $"HP {t.Hp} / {t.MaxHp} ({100.0 * t.Hp / t.MaxHp:0}%)";
            _targetInfo.Text = kind + "\n" + hp + (t.Title.Length > 0 ? "\n<" + t.Title + ">" : "");
        }
        _targetPanel.Size = new Vector2(260, !fight ? 32 : _targetInfo.Visible ? 98 : 50);
    }

    private QuestRadar? _questArrow;
    private Label? _questDistance;

    /// <summary>The client's quest radar: an arrow over my head turning toward the active quest's destination, and
    /// its flag on the maps.</summary>
    private void UpdateQuestRadar(Me me)
    {
        var target = QuestTarget();
        var marks = target is { } t ? new List<(double, double, string)> { (t.X, t.Y, "") } : new List<(double, double, string)>();
        _minimap.Marks = marks;
        if (_bigMap is not null) _bigMap.Marks = marks;
        if (_questArrow is null)
        {
            _questArrow = new QuestRadar();
            _hudRoot.AddChild(_questArrow);
            _questDistance = L2Ui.Label("", L2Ui.Small, new Color(0.6f, 0.85f, 1f), true);
            _questDistance.HorizontalAlignment = HorizontalAlignment.Center;
            _questDistance.Size = new Vector2(80, 16);
            _hudRoot.AddChild(_questDistance);
        }
        bool show = target is not null && !_camera.IsPositionBehind(_meNode.GlobalPosition + Vector3.Up * 3.4f);
        _questArrow.Visible = _questDistance!.Visible = show;
        if (!show) return;
        var (tx, ty, tz) = target!.Value;
        double dist = Math.Sqrt((tx - me.X) * (tx - me.X) + (ty - me.Y) * (ty - me.Y));
        var head = _camera.UnprojectPosition(_meNode.GlobalPosition + Vector3.Up * 3.6f);
        // scale from the viewport to the HUD canvas
        var vp = GetViewport().GetVisibleRect().Size;
        head = head * new Vector2(CanvasW / vp.X, CanvasH / vp.Y);
        var dir = ToGodot((int)tx, (int)ty, (int)tz) - _meNode.GlobalPosition;
        var right = _camera.GlobalBasis.X;
        var fwd = -_camera.GlobalBasis.Z;
        fwd.Y = 0;
        fwd = fwd.LengthSquared() > 1e-6f ? fwd.Normalized() : Vector3.Forward;
        var screen = new Vector2(dir.Dot(right), -dir.Dot(fwd));
        _questArrow.Position = head - new Vector2(55, 70);
        _questArrow.Angle = screen.LengthSquared() > 1e-6f ? screen.Angle() : -Mathf.Pi / 2;
        _questDistance.Position = head - new Vector2(40, 84);
        _questDistance.Text = dist > 30 ? $"{dist:0}" : "";
    }

    /// <summary>The pet window follows my summon: shown while it exists (PetInfo, until PetDelete or it is gone).</summary>
    private static Texture2D?[]? _toggleFrames;

    /// <summary>The current frame of the client's toggle animation (13 frames, ~14 per second).</summary>
    private static Texture2D? ToggleFrame()
    {
        _toggleFrames ??= Enumerable.Range(1, 13).Select(i => Assets.LoadTexture($"sys/L2_SkillTime/ToggleEffectG{i:000}.png")).ToArray();
        return _toggleFrames[(int)(Time.GetTicksMsec() / 70) % _toggleFrames.Length];
    }

    private static Panel Circle(float size, Color fill, Color border, int width)
    {
        var p = new Panel { Size = new Vector2(size, size), MouseFilter = Control.MouseFilterEnum.Ignore };
        var box = new StyleBoxFlat { BgColor = fill, BorderColor = border, AntiAliasing = true };
        box.SetBorderWidthAll(width);
        box.SetCornerRadiusAll((int)(size / 2));
        p.AddThemeStyleboxOverride("panel", box);
        return p;
    }

    private void UpdatePetWindow()
    {
        int pet = _world.MyPet;
        bool shown = pet != 0 && _world.Objects.TryGetValue(pet, out var o);
        _petPanel.Visible = shown;
        _petEffects.Visible = shown;
        if (!shown) return;
        var p = _world.Objects[pet];
        _petName.Text = p.Name + (p.Level > 0 ? $"  ({p.Level})" : "") + (p.Dead ? "  †" : "");
        L2Ui.SetGauge(_petHp, p.Hp, Math.Max(1, p.MaxHp));
        L2Ui.SetGauge(_petMp, _world.PetMp.Mp, Math.Max(1, _world.PetMp.MaxMp));
        var effects = _world.PartyEffects.TryGetValue(pet, out var list) ? list : new();
        string key = string.Join(",", effects.Select(e => e.Item1));
        if (key == _petEffectsShown) return;
        _petEffectsShown = key;
        foreach (var c in _petEffects.GetChildren()) c.QueueFree();
        foreach (var e in effects.Take(10))
            _petEffects.AddChild(new TextureRect { Texture = SkillIcon(e.Item1), CustomMinimumSize = new Vector2(16, 16), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = Control.MouseFilterEnum.Ignore });
    }

    private void UpdateHud(Me me)
    {
        UpdateQuestRadar(me);
        _levelLabel.Text = me.Level.ToString();
        _nameLabel.Text = me.Name + (me.Dead ? "  (dead)" : "");
        L2Ui.SetGauge(_cp, me.Cp, me.MaxCp);
        L2Ui.SetGauge(_hp, me.Hp, me.MaxHp);
        L2Ui.SetGauge(_mp, me.Mp, me.MaxMp);
        double xp = _world.MeInfo.TryGetValue("XP percent", out var xpv) ? Convert.ToDouble(xpv) : 0;
        if (xp <= 1.0001) xp *= 100;
        L2Ui.SetGauge(_exp, xp, 100, $"{xp:0.00}%");
        L2Ui.SetGauge(_vp, _world.Vitality, 140000, $"{_world.Vitality}");
        _premium.Visible = _world.Premium;
        UpdatePetWindow();
        _classMark.Texture ??= ClassMark((int)(L2Net.Protocol.AsLong(_world.MeInfo.GetValueOrDefault("Class")) ?? 0));
        if (_barOwner.Length == 0 && _world.Me.Name.Length > 0) RestoreBar(_world.Me.Name);
        for (int r = 0; r < _pageLabels.Count; r++) _pageLabels[r].Text = (_rowPage[r] + 1).ToString();
        var now = DateTime.Now;
        for (int i = 0; i < _slots.Count; i++)
        {
            var (_, icon, count, cooldown) = _slots[i];
            _world.Shortcuts.TryGetValue(BarSlot(i / 12, i % 12), out var sc);
            Texture2D? tex = null;
            string text = "";
            bool cooling = false;
            if (sc?.Type == 1 && _world.Inventory.TryGetValue(sc.Id, out var item))
            {
                tex = ItemIcon(item.Item);
                if (item.Count > 1) text = item.Count.ToString();
            }
            else if (sc?.Type == 2)
            {
                tex = SkillIcon(sc.Id);
                cooling = _world.SkillReady.TryGetValue(sc.Id, out var ready) && ready > now;
                if (cooling) text = ((int)Math.Ceiling((ready - now).TotalSeconds)).ToString();
            }
            else if (sc?.Type == 3) tex = ActionIcon(sc.Id);
            else if (sc?.Type == 4) text = "M";
            icon.Texture = tex;
            count.Text = text;
            cooldown.Visible = cooling;
            if (_slots[i].Slot.GetNodeOrNull<TextureRect>("Auto") is { } autoFrame)
            {
                // the client's toggle animation: shots on automatic use, a toggle skill while it is on, a buff on
                // automatic re-buffing
                autoFrame.Visible = sc?.Type == 1 && _world.Inventory.TryGetValue(sc.Id, out var shotItem) && (_world.AutoShots.Contains(shotItem.Item) || AutoPotionOn(shotItem.Item))
                    || sc?.Type == 2 && (IsToggle(sc.Id) && _world.Effects.Any(e => e.Skill == sc.Id) || AutoBuffOn(sc.Id));
                if (autoFrame.Visible) autoFrame.Texture = ToggleFrame();
            }
        }
        // Effects (buffs) next to the status window, refreshed twice a second.
        if (Engine.GetFramesDrawn() % 30 == 0)
        {
            foreach (var c in _effects.GetChildren()) { _effects.RemoveChild(c); c.QueueFree(); }
            foreach (var c in _debuffs.GetChildren()) { _debuffs.RemoveChild(c); c.QueueFree(); }
            _effectIcons.Clear();
            AddClientEffects(now);
            foreach (var e in _world.Effects.Where(e => e.Until > now).Take(48))
            {
                bool debuff = IsDebuff(e.Skill);
                var row = debuff ? _debuffs : _effects;
                if (row.GetChildCount() >= 36) continue;
                var info = SkillInfo(e.Skill, e.Level);
                var t = new TextureRect { Texture = SkillIcon(e.Skill), CustomMinimumSize = new Vector2(22, 22), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = Control.MouseFilterEnum.Pass, TooltipText = $"{info.Name}\n{info.Text}" };
                double left = (e.Until - now).TotalSeconds;
                if (debuff)
                {
                    // a red frame tells a debuff at a glance
                    var frame = new Panel { MouseFilter = Control.MouseFilterEnum.Ignore };
                    frame.SetAnchorsPreset(Control.LayoutPreset.FullRect);
                    var fb = new StyleBoxFlat { DrawCenter = false, BorderColor = new Color(1f, 0.25f, 0.2f) };
                    fb.SetBorderWidthAll(1);
                    frame.AddThemeStyleboxOverride("panel", fb);
                    t.AddChild(frame);
                }
                if (left < 60 * 60 * 24) _effectIcons.Add((t, e.Until));
                if (left < 60 * 60 * 24)
                {
                    var l = L2Ui.Label(left >= 60 ? $"{(int)(left / 60)}m" : $"{(int)left}", 9, debuff ? new Color(1f, 0.85f, 0.8f) : Colors.White, true);
                    l.SetAnchorsPreset(Control.LayoutPreset.FullRect);
                    l.HorizontalAlignment = HorizontalAlignment.Right;
                    l.VerticalAlignment = VerticalAlignment.Bottom;
                    t.AddChild(l);
                }
                row.AddChild(t);
            }
            static void FitTray(Control panel, GridContainer grid)
            {
                int n = grid.GetChildCount();
                int rows = Math.Max(1, (n + 11) / 12);
                panel.Size = new Vector2(12 * 24 + 8, rows * 26 + 4);
            }
            FitTray(_effectsPanel, _effects);
            FitTray(_debuffsPanel, _debuffs);
        }
        // the last 10 seconds of an effect: the icon blinks (as the client fades it in and out)
        double secs = Time.GetTicksMsec() / 1000.0;
        foreach (var (icon, until) in _effectIcons)
        {
            if (!IsInstanceValid(icon)) continue;
            double left = (until - now).TotalSeconds;
            icon.Modulate = left <= 10 ? new Color(1, 1, 1, 0.3f + 0.7f * (float)Math.Abs(Math.Sin(secs * 4))) : Colors.White;
        }
        if (Engine.GetFramesDrawn() % 20 == 0) UpdateParty(now);
    }

    /// <summary>Party window: name and level, CP/HP/MP, buffs; a tap targets the member.</summary>
    /// <summary>What a member's effect row shows (a tap on it cycles): 0 buffs, 1 debuffs, 2 potions, herbs and
    /// premium effects.</summary>
    private readonly Dictionary<int, int> _partyEffectMode = new();
    private readonly List<(Control Row, int ObjectId)> _partyEffectRows = new();

    /// <summary>The party window: up to 9 members in two columns; each with level, name, class, the noble mark,
    /// thin CP / HP / MP bars with small numbers, vitality as a battery at the left, and an effect row.</summary>
    private void UpdateParty(DateTime now)
    {
        foreach (var c in _party.GetChildren()) { _party.RemoveChild(c); c.QueueFree(); }
        _partyHotspots.Clear();
        _partyEffectRows.Clear();
        var members = _world.Party.Values.ToList();
        // debug: L2_PARTY_FAKE=N repeats the members up to N to see a full party's layout
        if (int.TryParse(System.Environment.GetEnvironmentVariable("L2_PARTY_FAKE"), out int fake) && members.Count > 0)
            while (members.Count < fake) members.Add(members[members.Count % _world.Party.Count]);
        int count = members.Count;
        _party.Columns = count > 4 ? 2 : 1;
        _party.Position = new Vector2(CanvasW - (count > 4 ? 288 : 144), 6);
        var boxes = new List<Control>();
        foreach (var m in members)
        {
            // compact: 4 of them fit one column above the CTRL ring, two columns for a party of 9
            var box = new Panel { CustomMinimumSize = new Vector2(140, 60), MouseFilter = Control.MouseFilterEnum.Ignore };
            boxes.Add(box);
            // level and name lower in the window's corner; the party leader's star bigger and red after the name
            var nameRow = new HBoxContainer { Position = new Vector2(12, 6), MouseFilter = Control.MouseFilterEnum.Ignore };
            nameRow.AddThemeConstantOverride("separation", 4);
            var name = L2Ui.Label($"{m.Level} {m.Name}", 9, L2Ui.Text, true);   // no clipping: a clipped label in a row gets no width
            nameRow.AddChild(name);
            if (m.ObjectId == _world.PartyLeader)
                nameRow.AddChild(L2Ui.Label("★", 11, new Color(1f, 0.22f, 0.18f), true));
            box.AddChild(nameRow);
            if (_world.Objects.TryGetValue(m.ObjectId, out var mo) && mo.Noble && Assets.LoadTrimmed("sys/L2UI_CH3/myinfo_nobleicon.png") is { } noble)
                box.AddChild(new TextureRect { Texture = noble, Position = new Vector2(116, 8), Size = new Vector2(12, 10), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = Control.MouseFilterEnum.Ignore });
            // no class mark: the window stays narrow
            // vitality: a small battery left of the bars, as high as all of them
            float vp = Math.Clamp(m.Vitality / 140000f, 0, 1);   // GoD vitality: 0..140 000 (as the VP bar of the status)
            var battery = new Panel { Position = new Vector2(12, 21), Size = new Vector2(6, 18), MouseFilter = Control.MouseFilterEnum.Ignore, TooltipText = $"Vitality {m.Vitality}" };
            var bb = new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.5f), BorderColor = new Color(0.7f, 0.7f, 0.7f) };
            bb.SetBorderWidthAll(1);
            battery.AddThemeStyleboxOverride("panel", bb);
            box.AddChild(battery);
            var level = new ColorRect { Color = vp > 0.5f ? new Color(0.3f, 0.9f, 0.3f) : vp > 0.2f ? new Color(0.95f, 0.8f, 0.2f) : new Color(0.9f, 0.3f, 0.2f), MouseFilter = Control.MouseFilterEnum.Ignore };
            level.Position = new Vector2(1, 1 + 16 * (1 - vp));
            level.Size = new Vector2(4, 16 * vp);
            battery.AddChild(level);
            // the bars a little below the name, clear of the battery on the left and the frame on the right
            float y = 22;   // just below the name row
            foreach (var (kind, v, max) in new[] { ("cp", m.Cp, m.MaxCp), ("hp", m.Hp, m.MaxHp), ("mp", m.Mp, m.MaxMp) })
            {
                // thin bars without numbers; the class mark stands right of them
                var g = L2Ui.Gauge(kind, 108, 4);
                g.Position = new Vector2(21, y);
                L2Ui.SetGauge(g, v, max, "");
                box.AddChild(g);
                y += 6f;
            }
            // the effect row: buffs, debuffs, or potions / herbs / premium (a tap switches)
            int mode = _partyEffectMode.GetValueOrDefault(m.ObjectId);
            var row = new HBoxContainer { Position = new Vector2(11, y + 1), Size = new Vector2(118, 11), MouseFilter = Control.MouseFilterEnum.Ignore };
            row.AddThemeConstantOverride("separation", 1);
            box.AddChild(row);
            row.AddChild(L2Ui.Label(mode switch { 1 => "D", 2 => "P", _ => "B" }, 8, mode == 1 ? new Color(1, 0.4f, 0.3f) : mode == 2 ? new Color(0.5f, 0.8f, 1f) : L2Ui.Gold, true));
            if (_world.PartyEffects.TryGetValue(m.ObjectId, out var effects))
                foreach (var e in effects.Where(e => e.Until > now && EffectKind(e.Skill) == mode).Take(10))
                {
                    var info = SkillInfo(e.Skill, e.Level);
                    row.AddChild(new TextureRect { Texture = SkillIcon(e.Skill), CustomMinimumSize = new Vector2(10, 10), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = Control.MouseFilterEnum.Ignore, TooltipText = $"{info.Name}\n{info.Text}" });
                }
            _partyEffectRows.Add((row, m.ObjectId));
            _partyHotspots.Add((box, m.ObjectId));
            if (m.ObjectId == _followId)
            {
                // the member I follow: a green frame blinking like the auto-hunt's glow (the box is rebuilt often, so the blink follows the clock)
                var frame = new Panel { MouseFilter = Control.MouseFilterEnum.Ignore, Position = new Vector2(-3, -3), Size = new Vector2(146, 66) };
                var fbox = new StyleBoxFlat { BgColor = new Color(0.2f, 1f, 0.3f, 0.2f), BorderColor = new Color(0.3f, 1f, 0.35f), ShadowColor = new Color(0.3f, 1f, 0.35f, 0.8f), ShadowSize = 8 };
                fbox.SetBorderWidthAll(2);
                fbox.SetCornerRadiusAll(4);
                frame.AddThemeStyleboxOverride("panel", fbox);
                frame.Modulate = new Color(1, 1, 1, 0.35f + 0.65f * (float)Math.Abs(Math.Sin(Time.GetTicksMsec() / 1000.0 * 3.3)));
                box.AddChild(frame);
            }
        }
        // by columns, 4 in each: the first four in the right column at the screen's edge, the rest in the left one
        if (count <= 4) { foreach (var b in boxes) _party.AddChild(b); return; }
        for (int r = 0; r < 4; r++)
        {
            _party.AddChild(r + 4 < boxes.Count ? boxes[r + 4] : new Control { CustomMinimumSize = new Vector2(140, 60), MouseFilter = Control.MouseFilterEnum.Ignore });
            if (r < boxes.Count) _party.AddChild(boxes[r]);
        }
    }

    /// <summary>0 buff, 1 debuff (Skillgrp kind 3), 2 anything else (potions, herbs, premium and item effects).</summary>
    private static int EffectKind(int skill) => IsDebuff(skill) ? 1 : IsBuff(skill) ? 0 : 2;

    private readonly List<(Control Box, int ObjectId)> _partyHotspots = new();

    /// <summary>A glowing frame pulsing a few times over a tapped control, so the finger's tap is seen after it lifts.</summary>
    private void PulseOver(Rect2 rect, Color color)
    {
        var frame = new Panel { Position = rect.Position - _hudRoot.GetGlobalRect().Position - new Vector2(3, 3), Size = rect.Size + new Vector2(6, 6), MouseFilter = Control.MouseFilterEnum.Ignore, PivotOffset = (rect.Size + new Vector2(6, 6)) / 2 };
        var box = new StyleBoxFlat { BgColor = new Color(color, 0.18f), BorderColor = color, ShadowColor = new Color(color, 0.6f), ShadowSize = 8 };
        box.SetBorderWidthAll(2);
        box.SetCornerRadiusAll(4);
        frame.AddThemeStyleboxOverride("panel", box);
        _hudRoot.AddChild(frame);
        var tw = frame.CreateTween();
        for (int i = 0; i < 3; i++)
        {
            tw.TweenProperty(frame, "modulate:a", 0.25f, 0.18);
            tw.Parallel().TweenProperty(frame, "scale", Vector2.One * 1.04f, 0.18);
            tw.TweenProperty(frame, "modulate:a", 1f, 0.18);
            tw.Parallel().TweenProperty(frame, "scale", Vector2.One, 0.18);
        }
        tw.TweenProperty(frame, "modulate:a", 0f, 0.3);
        tw.TweenCallback(Callable.From(frame.QueueFree));
    }
    private int _partyTapOid;
    // a finger held on a member's box: after 0.6 s the follow of that member switches (the move or lift cancels it)
    private int _partyHoldOid, _partyHoldIndex = -1;
    private Vector2 _partyHoldPos;
    private double _partyHoldAt;

    private void UpdatePartyHold()
    {
        if (_partyHoldOid == 0 || Time.GetTicksMsec() / 1000.0 - _partyHoldAt < 0.6) return;
        int oid = _partyHoldOid;
        _partyHoldOid = 0;
        foreach (var (box, o) in _partyHotspots)
            if (o == oid && box.IsInsideTree()) { PulseOver(box.GetGlobalRect(), new Color(0.3f, 1f, 0.35f)); break; }
        ToggleFollow(oid);
        UpdateParty(DateTime.Now);
    }
    private double _partyTapAt;

    // ------------------------------------------------------------------ touches
    private bool OverWindow(Vector2 p)
    {
        foreach (var c in _hudLayer.GetChildren())
            if (c is Control w and (L2Window or SystemMenu) && w.Visible && w.GetGlobalRect().HasPoint(p)) return true;
        return _chatBox.GetGlobalRect().HasPoint(p) && !_chat.GetGlobalRect().HasPoint(p);
    }

    public override void _Input(InputEvent e)
    {
        if (_hudRoot is null) return;
        if (_partyHoldOid != 0)
        {
            if (e is InputEventScreenTouch { Pressed: false } lifted && lifted.Index == _partyHoldIndex) _partyHoldOid = 0;
            else if (e is InputEventScreenDrag moved && moved.Index == _partyHoldIndex && moved.Position.DistanceTo(_partyHoldPos) > 25) _partyHoldOid = 0;
        }
        if (e is InputEventScreenTouch touch)
        {
            if (touch.Pressed)
            {
                // a tap anywhere outside the text field being edited (mail, chat, any window) closes the keyboard
                if (GetViewport().GuiGetFocusOwner() is Control focused && (focused is LineEdit || focused is TextEdit)
                    && !focused.GetGlobalRect().HasPoint(touch.Position))
                {
                    focused.ReleaseFocus();
                    DisplayServer.VirtualKeyboardHide();
                }
                if (OverWindow(touch.Position))
                {
                    _uiTouches.Add(touch.Index);   // the GUI handles it; the world must not
                    return;
                }
                if (_chatInput.HasFocus()) _chatInput.ReleaseFocus();
                foreach (var (row, roid) in _partyEffectRows)
                {
                    // the whole lower strip of the member's box (below the MP bar) switches the effects shown
                    if (!row.IsInsideTree() || row.GetParent() is not Control rb) continue;
                    var br = rb.GetGlobalRect();
                    var zone = new Rect2(br.Position.X, row.GetGlobalRect().Position.Y - 3, br.Size.X, br.End.Y - row.GetGlobalRect().Position.Y + 5);
                    if (!zone.HasPoint(touch.Position)) continue;
                    _partyEffectMode[roid] = (_partyEffectMode.GetValueOrDefault(roid) + 1) % 3;
                    UpdateParty(DateTime.Now);
                    _uiTouches.Add(touch.Index);
                    GetViewport().SetInputAsHandled();
                    return;
                }
                foreach (var (box, oid) in _partyHotspots)
                {
                    if (!box.IsInsideTree() || !box.GetGlobalRect().HasPoint(touch.Position)) continue;
                    // a tap targets the member; a double tap runs to it (the second Action on the target), as the
                    // client's click / double click on the party window
                    double now = Time.GetTicksMsec() / 1000.0;
                    bool twice = oid == _partyTapOid && now - _partyTapAt < 0.45;
                    _partyTapOid = oid;
                    _partyTapAt = now;
                    int current;
                    lock (_world.Sync) current = _world.Me.Target;
                    PulseOver(box.GetGlobalRect(), twice ? new Color(1f, 0.85f, 0.3f) : new Color(1f, 1f, 1f));
                    _partyHoldOid = oid; _partyHoldIndex = touch.Index; _partyHoldPos = touch.Position; _partyHoldAt = now;
                    if (twice) Safe(() => { if (current != oid) _client!.Action(oid); _client!.Action(oid); });
                    else if (current != oid) Safe(() => _client!.Action(oid));
                    _uiTouches.Add(touch.Index);   // the release must not reach the world as a tap on the ground
                    GetViewport().SetInputAsHandled();
                    return;
                }
                foreach (var c in _effects.GetChildren())
                {
                    if (c is not TextureRect t || !t.GetGlobalRect().HasPoint(touch.Position)) continue;
                    ShowNotice(t.TooltipText.Replace("\n", ": "));
                    GetViewport().SetInputAsHandled();
                    return;
                }
                foreach (var h in _hotspots)
                {
                    if (!h.View.IsVisibleInTree() || !h.View.GetGlobalRect().Grow(3).HasPoint(touch.Position)) continue;
                    _ownedTouches[touch.Index] = h;
                    h.View.Modulate = new Color(1.4f, 1.3f, 1.1f);
                    h.Start = touch.Position;
                    h.StartMs = Time.GetTicksMsec();
                    if (!h.OnRelease) h.Press();
                    GetViewport().SetInputAsHandled();   // the GUI still gets the emulated mouse events for dragging
                    return;
                }
                float js = 130 * GameSettings.JoystickSize;
                if (_joystickTouch < 0 && touch.Position.X < 30 + js * 1.7f && touch.Position.Y > 100 && touch.Position.Y < CanvasH - 196 - 22)
                {
                    _joystickTouch = touch.Index;
                    _ownedTouches[touch.Index] = null;
                    _joystickCenter = touch.Position;
                    PlaceJoystick();
                    GetViewport().SetInputAsHandled();
                }
            }
            else
            {
                if (_uiTouches.Contains(touch.Index)) return;
                if (_ownedTouches.Remove(touch.Index, out var owner))
                {
                    if (owner is not null)
                    {
                        owner.View.Modulate = Colors.White;
                        bool still = owner.Start.DistanceTo(touch.Position) < 14 && !GetViewport().GuiIsDragging();
                        if (owner.OnRelease && still)
                        {
                            if (owner.LongPress is not null && Time.GetTicksMsec() - owner.StartMs > 600) owner.LongPress();
                            else owner.Press();
                        }
                    }
                    if (touch.Index == _joystickTouch)
                    {
                        ResetJoystick();
                        StopRunning();
                    }
                    GetViewport().SetInputAsHandled();
                }
            }
        }
        else if (e is InputEventScreenDrag drag)
        {
            if (_uiTouches.Contains(drag.Index) || !_ownedTouches.ContainsKey(drag.Index)) return;
            if (drag.Index == _joystickTouch)
            {
                float max = 50 * GameSettings.JoystickSize;
                var offset = (drag.Position - _joystickCenter).LimitLength(max);
                _joystickVector = offset / max;
                _joystickKnob.Position = _joystickCenter + offset - _joystickKnob.Size / 2;
            }
            GetViewport().SetInputAsHandled();
        }
    }

    private void ResetJoystick()
    {
        _joystickTouch = -1;
        _joystickVector = Vector2.Zero;
        _joystickCenter = _joystickHome;
        PlaceJoystick();
    }

    private void PlaceJoystick()
    {
        _joystickBase.Position = _joystickCenter - _joystickBase.Size / 2;
        _joystickKnob.Position = _joystickCenter - _joystickKnob.Size / 2;
    }

    /// <summary>Joystick: every 0.25 s a move order 400 units ahead in the stick direction (camera relative).</summary>
    private void UpdateJoystick(double delta)
    {
        if (_joystickTouch == -1 || _joystickVector.Length() < 0.2f) return;
        _joystickSent -= delta;
        if (_joystickSent > 0) return;
        _joystickSent = 0.25;
        var forward = new Vector2(-Mathf.Sin(_yaw), -Mathf.Cos(_yaw));
        var right = new Vector2(-forward.Y, forward.X);
        var dir = (forward * -_joystickVector.Y + right * _joystickVector.X).Normalized();
        int x, y, z;
        lock (_world.Sync)
        {
            var me = _world.Me;
            var (px, py, pz) = World.Interpolate(me.X, me.Y, me.Z, me.DestX, me.DestY, me.DestZ, me.Moving, me.MoveStarted, me.RunSpeed);
            x = (int)(px + dir.X * 400);
            y = (int)(py + dir.Y * 400);
            z = ReachableZ(x, y, (int)pz, 400);
        }
        if (Casting) return;   // no running off while my skill is being cast (a summon, a buff)
        HuntManualMove();
        Safe(() => _client!.MoveTo(x, y, z));
    }

    private void StopRunning()
    {
        int x, y, z;
        lock (_world.Sync)
        {
            var me = _world.Me;
            if (!me.Moving) return;
            var (px, py, pz) = World.Interpolate(me.X, me.Y, me.Z, me.DestX, me.DestY, me.DestZ, me.Moving, me.MoveStarted, me.RunSpeed);
            (x, y, z) = ((int)px, (int)py, (int)pz);
        }
        if (Casting) return;
        Safe(() => _client!.MoveTo(x, y, z));
    }
}

/// <summary>The minimap: map tiles of the zones around the character (assets/map), north up, creatures as dots, in the
/// client's radar ring.</summary>
public partial class Minimap : Control
{
    private readonly World _world;
    public float Units = 4000f;   // L2 units across the map area

    public Minimap(World world)
    {
        _world = world;
        MouseFilter = MouseFilterEnum.Ignore;
    }

    private sealed record TownMap(string Name, double X0, double Y0, double Scale, int W, int H, string Texture);
    private static List<TownMap>? _townMaps;

    /// <summary>The client's own map of the town or dungeon the point is in (ZoneName-ru.dat: origin, 20 units per
    /// pixel), the smallest one that contains it.</summary>
    public static (string Name, Texture2D Tex, double X0, double Y0, double Scale)? TownAt(double x, double y)
    {
        if (_townMaps is null)
        {
            _townMaps = new();
            string path = Assets.PathOf("icons/townmaps.tsv");
            if (System.IO.File.Exists(path))
                foreach (var line in System.IO.File.ReadLines(path))
                {
                    var p = line.Split('\t');
                    var inv = System.Globalization.CultureInfo.InvariantCulture;
                    if (p.Length == 7) _townMaps.Add(new TownMap(p[0], double.Parse(p[1], inv), double.Parse(p[2], inv), double.Parse(p[3], inv), int.Parse(p[4]), int.Parse(p[5]), p[6]));
                }
        }
        foreach (var m in _townMaps.OrderBy(m => m.Scale))
        {
            if (x < m.X0 || y < m.Y0 || x > m.X0 + m.W * m.Scale || y > m.Y0 + m.H * m.Scale) continue;
            if (Assets.LoadTexture(m.Texture) is { } tex) return (m.Name, tex, m.X0, m.Y0, m.Scale);
        }
        return null;
    }

    public string Place = "";
    private double _redrawAt;

    public override void _Process(double delta)
    {
        // the triangle turns with me: redraw ten times a second while shown
        _redrawAt -= delta;
        if (_redrawAt > 0 || !IsVisibleInTree()) return;
        _redrawAt = 0.1;
        QueueRedraw();
    }

    /// <summary>My heading (L2 yaw, radians), from the view.</summary>
    public Func<float> Heading = () => -Mathf.Pi / 2;
    /// <summary>My position as drawn (L2 x, y); null: the world's.</summary>
    public Func<(double X, double Y)?> Position2 = () => null;
    /// <summary>The point the map is centred on (the quest button); null: me.</summary>
    public (double X, double Y)? Center;
    /// <summary>Points marked on the map (quest destinations), L2 x, y.</summary>
    public List<(double X, double Y, string Name)> Marks = new();

    /// <summary>The big map can be pulled by a finger (or the mouse) to look around: the view centre moves, the quest button brings it back.</summary>
    public bool Pannable;

    public override void _GuiInput(InputEvent e)
    {
        if (!Pannable) return;
        if (e is InputEventMouseMotion mm && (mm.ButtonMask & MouseButtonMask.Left) != 0)
        {
            float scale = Size.X / Units;
            double cx, cy;
            if (Center is { } c) (cx, cy) = c;
            else { lock (_world.Sync) { cx = _world.Me.X; cy = _world.Me.Y; } if (Position2() is { } d) (cx, cy) = d; }
            Center = (cx - mm.Relative.X / scale, cy - mm.Relative.Y / scale);
            QueueRedraw();
            AcceptEvent();
        }
        else if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left }) AcceptEvent();
    }

    public override void _Draw()
    {
        // as the client's map: no creatures, only me as the golden triangle turned where I look
        double cx, cy;
        lock (_world.Sync)
        {
            cx = _world.Me.X;
            cy = _world.Me.Y;
        }
        if (Position2() is { } drawn) (cx, cy) = drawn;
        double mx0 = cx, my0 = cy;   // me
        if (Center is { } c0) (cx, cy) = c0;   // the view centre
        bool ring = Size.X < 300;
        var inner = ring ? new Rect2(Size * 0.15f, Size * 0.7f) : new Rect2(Vector2.Zero, Size);
        float scale = inner.Size.X / Units;
        DrawRect(inner, new Color(0.05f, 0.06f, 0.07f));
        double left = cx - Units / 2, top = cy - Units * inner.Size.Y / inner.Size.X / 2;
        double bottom = top + inner.Size.Y / scale;
        var town = TownAt(cx, cy);
        Place = town?.Name ?? "";
        // zoomed far out: the client's world map with the names of the towns, castles and hunting grounds (WorldMap1-9 of the client
        // stitched: assets/map/world_ru|en.jpg; one pixel is 201.2 world units, its corner is the world point -327680, -262144)
        if (Units >= 24000 && Assets.LoadTexture($"map/world_{(GameSettings.Language != "ru" ? "en" : "ru")}.jpg") is { } worldTex)
            town = (Place, worldTex, -327680.0, -262144.0, 201.2);
        if (town is { } t)
        {
            // the client's town map: its pixels are Scale world units
            float k = (float)(scale * t.Scale);
            var dst = new Rect2(inner.Position + new Vector2((float)((t.X0 - left) * scale), (float)((t.Y0 - top) * scale)), new Vector2(t.Tex.GetWidth() * k, t.Tex.GetHeight() * k));
            var clipped = dst.Intersection(inner);
            if (clipped.Size.X > 0 && clipped.Size.Y > 0)
                DrawTextureRectRegion(t.Tex, clipped, new Rect2((clipped.Position - dst.Position) / k, clipped.Size / k));
        }
        else
        for (int zx = ClientTerrain.ZoneX(left); zx <= ClientTerrain.ZoneX(left + Units); zx++)
        {
            for (int zy = ClientTerrain.ZoneY(top); zy <= ClientTerrain.ZoneY(bottom); zy++)
            {
                var tex = Assets.LoadTexture($"map/{zx}_{zy}.jpg");
                if (tex is null) continue;
                double x0 = (zx - 20) * 32768.0, y0 = (zy - 18) * 32768.0;
                var dst = new Rect2(inner.Position + new Vector2((float)((x0 - left) * scale), (float)((y0 - top) * scale)), new Vector2(32768 * scale, 32768 * scale));
                var clipped = dst.Intersection(inner);
                if (clipped.Size.X <= 0 || clipped.Size.Y <= 0) continue;
                float px = tex.GetWidth() / dst.Size.X;
                DrawTextureRectRegion(tex, clipped, new Rect2((clipped.Position - dst.Position) * px, clipped.Size * px));
            }
        }
        foreach (var (mx, my, mark) in Marks)
        {
            // quest destinations: the client's flag
            var p = inner.Position + new Vector2((float)((mx - left) * scale), (float)((my - top) * scale));
            if (!inner.HasPoint(p)) continue;
            if (Assets.LoadTrimmed("sys/L2UI/TargetPos.png") is { } flag) DrawTextureRect(flag, new Rect2(p - new Vector2(4, 30), new Vector2(26, 30)), false);
            else { DrawCircle(p, 7, new Color(1, 0.2f, 0.1f)); DrawCircle(p, 3, Colors.White); }
            // a pulsing ring around the point: easy to find on a big map
            float pulse = 10 + 6 * Mathf.Abs(Mathf.Sin(Time.GetTicksMsec() / 500f));
            DrawArc(p, pulse, 0, Mathf.Tau, 32, new Color(1, 0.3f, 0.1f, 0.8f), 2f, true);
        }
        var me = inner.Position + new Vector2((float)((mx0 - left) * scale), (float)((my0 - top) * scale));
        if (Assets.LoadTrimmed("sys/L2UI/MinimapPos.png") is { } arrow)
        {
            float size = ring ? 16 : 24;
            // the triangle points up; turn it to the heading (L2 yaw: atan2(dy, dx), y grows down the map)
            DrawSetTransform(me, Heading() + Mathf.Pi / 2, Vector2.One);
            DrawTextureRect(arrow, new Rect2(-size / 2, -size / 2, size, size), false);
            DrawSetTransform(Vector2.Zero, 0, Vector2.One);
        }
        if (ring && L2Ui.Tex("radar_back") is { } r) DrawTextureRect(r, new Rect2(Vector2.Zero, Size), false);
    }
}


/// <summary>What is dragged from a window onto the shortcut bar.</summary>
public sealed partial class ShortcutDrag : GodotObject
{
    public int Type, Id, Level;
    public int FromSlot = -1;     // dragged out of a bar cell
}

/// <summary>A cell of the shortcut bar that accepts drops from the windows (taps are handled by the HUD).</summary>
public partial class ShortcutSlot : Panel, IDropCell
{
    private readonly Func<int> _slot;
    private readonly Action<int, ShortcutDrag> _drop;
    private readonly Func<int, (L2Net.Shortcut? Shortcut, Texture2D? Icon)> _get;
    private readonly Action<int> _delete;
    private int _draggedSlot = -1;

    public ShortcutSlot(Func<int> slot, Action<int, ShortcutDrag> drop, Func<int, (L2Net.Shortcut?, Texture2D?)> get, Action<int> delete)
    {
        _slot = slot;
        _drop = drop;
        _get = get;
        _delete = delete;
        MouseFilter = MouseFilterEnum.Pass;
    }

    public override void _EnterTree() => FingerDrag.Cells.Add(this);
    public override void _ExitTree() => FingerDrag.Cells.Remove(this);
    public bool CanTake(ShortcutDrag d) => !GameSettings.LockBar;
    public void Take(ShortcutDrag d) => _drop(_slot(), d);

    /// <summary>A shortcut can be dragged out of its cell: onto another cell it moves, elsewhere it is removed.</summary>
    public override Variant _GetDragData(Vector2 atPosition)
    {
        if (GameSettings.LockBar) return default;   // locked: a finger cannot pull shortcuts off
        int slot = _slot();
        var (sc, icon) = _get(slot);
        if (sc is null) return default;
        var data = new ShortcutDrag { Type = sc.Type, Id = sc.Id, Level = sc.Level, FromSlot = slot };
        SetDragPreview(FingerDrag.Begin(icon, data));
        _draggedSlot = slot;
        return data;
    }

    public override void _Notification(int what)
    {
        if (what == NotificationDragEnd && _draggedSlot >= 0)
        {
            int from = _draggedSlot;
            _draggedSlot = -1;
            if (!FingerDrag.Finish()) _delete(from);
        }
    }
}

/// <summary>A window slot (skill, item, action, macro) that can be dragged onto the shortcut bar, and a drop target
/// (paper doll cells, the bag's bin and crystal) that takes what is dragged onto it.</summary>
public partial class DragSlot : Button, IDropCell
{
    /// <summary>Set while a long press showed the slot's info: the release does not press the slot.</summary>
    public bool InfoShown;
    private double _downAt = -1;

    /// <summary>A long press (or the right button) shows the slot's text in a popup over everything (L2Ui.Info);
    /// a tap anywhere closes it.</summary>
    public override void _GuiInput(InputEvent e)
    {
        if (e is InputEventMouseButton mb)
        {
            if (mb.ButtonIndex == MouseButton.Right && mb.Pressed && TooltipText.Length > 0) { L2Ui.Info(this, TooltipText); AcceptEvent(); return; }
            if (mb.ButtonIndex != MouseButton.Left) return;
            if (mb.Pressed) { _downAt = Time.GetTicksMsec() / 1000.0; InfoShown = false; }
            else _downAt = -1;
        }
        else if (e is InputEventMouseMotion mm && _downAt >= 0 && mm.Relative.Length() > 6) _downAt = -1;   // a drag
        // A finger pulled over a slot that cannot be dragged itself (shop and list cells) scrolls the list under it: the button takes
        // the touch for itself and the scroll container never saw the drag. The release then does not press the slot.
        if (Drag is null)
        {
            if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left } b)
            {
                if (b.Pressed) { _pulled = 0; _scrollFrom = null; }
                else if (_pulled > 10) { InfoShown = true; _pulled = 0; }
            }
            else if (e is InputEventMouseMotion m2 && (m2.ButtonMask & MouseButtonMask.Left) != 0)
            {
                _pulled += Math.Abs(m2.Relative.Y) + Math.Abs(m2.Relative.X);
                if (_pulled > 10)
                {
                    _scrollFrom ??= FindScroll();
                    if (_scrollFrom is { } sc) sc.ScrollVertical -= (int)m2.Relative.Y;
                    AcceptEvent();
                }
            }
        }
    }

    private float _pulled;
    private ScrollContainer? _scrollFrom;
    private ScrollContainer? FindScroll()
    {
        for (Node? n = GetParent(); n is not null; n = n.GetParent())
            if (n is ScrollContainer sc) return sc;
        return null;
    }

    public override void _Process(double delta)
    {
        if (_downAt < 0 || TooltipText.Length == 0 || Time.GetTicksMsec() / 1000.0 - _downAt < 0.5) return;
        _downAt = -1;
        InfoShown = true;
        L2Ui.Info(this, TooltipText);
    }

    public ShortcutDrag? Drag;
    /// <summary>Called when this slot's drag ended on nothing that takes it (an item pulled out onto the world), with
    /// the point of the dragged icon's corner.</summary>
    public Action<Vector2>? DraggedOut;
    private bool _dragging;
    public Func<ShortcutDrag, bool>? Accepts;
    public Action<ShortcutDrag>? Dropped;

    public override void _EnterTree() => FingerDrag.Cells.Add(this);
    public override void _ExitTree() => FingerDrag.Cells.Remove(this);
    public bool CanTake(ShortcutDrag d) => Accepts is not null && Accepts(d);
    public void Take(ShortcutDrag d) => Dropped?.Invoke(d);

    public override void _Notification(int what)
    {
        if (what == NotificationDragEnd && _dragging)
        {
            _dragging = false;
            Vector2 at = FingerDrag.Point;
            if (!FingerDrag.Finish()) DraggedOut?.Invoke(at);
        }
    }

    public override Variant _GetDragData(Vector2 atPosition)
    {
        if (Drag is null) return default;
        _dragging = true;
        SetDragPreview(FingerDrag.Begin(Icon, Drag));
        return Drag;
    }
}

/// <summary>A control that takes what the finger drags (FingerDrag finds it under the dragged icon's corner).</summary>
public interface IDropCell
{
    bool CanTake(ShortcutDrag d);
    void Take(ShortcutDrag d);
}

/// <summary>
/// Dragging with a finger: the dragged icon is shown large above the finger (a small one hides under it), and its
/// lower left corner - marked with a yellow dot - is the pointer, as a mouse cursor's tip: the cell under the corner
/// that takes the thing lights with a yellow frame, the dragged icon pulses in a big yellow frame, and lifting the
/// finger puts it there. Godot's own drop (under the finger) is not used: no control accepts it.
/// </summary>
public static class FingerDrag
{
    public const float Size = 72;
    public static readonly HashSet<Control> Cells = new();
    private static ShortcutDrag? _data;
    private static Control? _holder, _hot;
    private static Panel? _frame;
    private static Tween? _pulse;
    /// <summary>The pointer: the dragged icon's lower left corner (canvas coordinates).</summary>
    public static Vector2 Point { get; private set; }

    public static Control Begin(Texture2D? icon, ShortcutDrag data)
    {
        _data = data;
        _hot = null;
        var root = new FingerDragPreview();
        // centred over the finger, raised so the fingertip does not cover it
        _holder = new Control { Position = new Vector2(-Size / 2, -Size - 24), Size = new Vector2(Size, Size), MouseFilter = Control.MouseFilterEnum.Ignore };
        root.AddChild(_holder);
        _frame = new Panel { Position = new Vector2(-6, -6), Size = new Vector2(Size + 12, Size + 12), PivotOffset = new Vector2(Size / 2 + 6, Size / 2 + 6), Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore };
        var box = new StyleBoxFlat { BgColor = new Color(1, 0.85f, 0.2f, 0.2f), BorderColor = new Color(1f, 0.85f, 0.25f), ShadowColor = new Color(1f, 0.8f, 0.2f, 0.75f), ShadowSize = 12 };
        box.SetBorderWidthAll(4);
        box.SetCornerRadiusAll(6);
        _frame.AddThemeStyleboxOverride("panel", box);
        _holder.AddChild(_frame);
        _holder.AddChild(new TextureRect { Texture = icon, Size = new Vector2(Size, Size), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, Modulate = new Color(1, 1, 1, 0.92f), MouseFilter = Control.MouseFilterEnum.Ignore });
        // the pointer's tip: a yellow dot on the corner
        var dot = new Panel { Position = new Vector2(-5, Size - 5), Size = new Vector2(10, 10), MouseFilter = Control.MouseFilterEnum.Ignore };
        var db = new StyleBoxFlat { BgColor = new Color(1f, 0.85f, 0.2f), BorderColor = new Color(0.2f, 0.1f, 0f), ShadowColor = new Color(1f, 0.8f, 0.2f, 0.8f), ShadowSize = 4 };
        db.SetBorderWidthAll(1);
        db.SetCornerRadiusAll(5);
        dot.AddThemeStyleboxOverride("panel", db);
        _holder.AddChild(dot);
        return root;
    }

    /// <summary>Every frame of the drag: the cell under the corner, lit.</summary>
    public static void Update()
    {
        if (_holder is null || !GodotObject.IsInstanceValid(_holder) || _data is null) return;
        // the pointer: the icon's lower left corner, close above the finger (reaches the cells at the screen's bottom)
        var rect = _holder.GetGlobalRect();
        Point = new Vector2(rect.Position.X, rect.End.Y);
        Control? found = null;
        foreach (var c in Cells)
            if (GodotObject.IsInstanceValid(c) && c.IsVisibleInTree() && c.GetGlobalRect().HasPoint(Point) && ((IDropCell)c).CanTake(_data)) { found = c; break; }
        if (found == _hot) return;
        Light(_hot, false);
        _hot = found;
        Light(_hot, true);
        if (_frame is null || !GodotObject.IsInstanceValid(_frame)) return;
        _pulse?.Kill();
        _frame.Scale = Vector2.One;
        _frame.Visible = found is not null;
        if (found is null) return;
        _pulse = _frame.CreateTween().SetLoops();
        _pulse.TweenProperty(_frame, "scale", Vector2.One * 1.12f, 0.2);
        _pulse.TweenProperty(_frame, "scale", Vector2.One, 0.2);
    }

    /// <summary>The finger is lifted: true when a cell took the dragged thing.</summary>
    public static bool Finish()
    {
        var hot = _hot;
        var data = _data;
        Light(hot, false);
        _hot = null;
        _data = null;
        _pulse?.Kill();
        if (hot is null || data is null || !GodotObject.IsInstanceValid(hot)) return false;
        ((IDropCell)hot).Take(data);
        return true;
    }

    /// <summary>The yellow frame of the cell that will receive the dragged thing when the finger is lifted.</summary>
    private static void Light(Control? cell, bool on)
    {
        if (cell is null || !GodotObject.IsInstanceValid(cell)) return;
        cell.GetNodeOrNull("DropFrame")?.QueueFree();
        if (!on) return;
        var frame = new Panel { Name = "DropFrame", MouseFilter = Control.MouseFilterEnum.Ignore };
        var box = new StyleBoxFlat { BgColor = new Color(1, 0.85f, 0.2f, 0.25f), BorderColor = new Color(1f, 0.85f, 0.25f), ShadowColor = new Color(1f, 0.8f, 0.2f, 0.7f), ShadowSize = 8 };
        box.SetBorderWidthAll(3);
        frame.AddThemeStyleboxOverride("panel", box);
        frame.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        cell.AddChild(frame);
    }
}

/// <summary>The drag preview's root: follows the finger (Godot moves it) and updates the pointer every frame.</summary>
public partial class FingerDragPreview : Control
{
    public FingerDragPreview() => MouseFilter = MouseFilterEnum.Ignore;
    public override void _Process(double delta) => FingerDrag.Update();
}
