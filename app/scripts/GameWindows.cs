using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using L2Net;

// Windows of the HF client opened from the menu buttons: status, inventory, actions, skills, quests, clan, map, the
// system menu with mail, macros, settings, restart and exit.

public partial class GameView
{
    private readonly Dictionary<string, L2Window> _windows = new();
    private SystemMenu? _systemMenu;
    private double _windowRefresh;
    private static Dictionary<int, string>? _classNames, _questNames, _actionNames;
    private static Dictionary<int, string>? _actionCategories;

    private static readonly Dictionary<string, Vector2> WindowSizes = new()
    {
        ["Мои телепорты"] = new Vector2(440, 360),
        ["Подбор группы"] = new Vector2(520, 380),
        ["Статус"] = new(342, 540), ["Инвентарь"] = new(700, 420), ["Действия"] = new(330, 446), ["Умения"] = new(330, 560), ["Изучить умение"] = new(360, 470), ["Улучшение умения"] = new(470, 470),
        ["Квест"] = new(280, 340), ["Клан"] = new(440, 470), ["Карта"] = new(400, 430), ["Макрос"] = new(290, 300),
        ["Почтовый ящик"] = new(480, 400), ["Настройки"] = new(540, 380), ["Друзья"] = new(300, 360), ["Аугментация"] = new(340, 420), ["Авто-охота"] = new(360, 500),
    };

    private void OpenWindow(string name)
    {
        if (name == "Сообщество")
        {
            // a second press closes the open board, as the client's button does
            if (_windows.TryGetValue("Сообщество", out var board) && board.Visible) board.Visible = false;
            else Safe(() => _client!.OpenBoard());
            return;
        }
        if (name == "Меню")
        {
            _systemMenu ??= CreateSystemMenu();
            _systemMenu.Visible = !_systemMenu.Visible;
            return;
        }
        if (_systemMenu is not null) _systemMenu.Visible = false;
        if (!_windows.TryGetValue(name, out var w))
        {
            var size = WindowSizes.GetValueOrDefault(name, new Vector2(300, 300));
            // Windows open left of the menu column, as the client opens them next to its menu.
            w = new L2Window(name, size) { Position = new Vector2(Math.Max(390, CanvasW - 160 - size.X - _windows.Count(kv => kv.Value.Visible) * 24), 40) };
            w.Visible = false;
            _hudLayer.AddChild(w);
            _windows[name] = w;
        }
        if (w.Visible)
        {
            w.Visible = false;
            WindowSound(name, false);
            return;
        }
        WindowSound(name, true);
        if (name == "Инвентарь")
        {
            Safe(() => _client!.RequestItemList());   // as the server has the bag now (a sold item must not stay worn)
            RefreshSoon("Инвентарь");                 // ItemList arrives async — redraw once it lands
        }
        if (name == "Умения")
        {
            Safe(() => _client!.RequestSkillList());
            RefreshSoon("Умения");
        }
        if (name == "Почтовый ящик" && _mailTab != 2) { _mailTab = 0; Safe(() => AskInbox()); }
        Fill(name, w);
        w.Visible = true;
        _hudLayer.MoveChild(w, _hudLayer.GetChildCount() - 1);
    }

    /// <summary>Live windows are refreshed every second (not the ones with controls the user is operating).</summary>
    private void RefreshWindows(double delta)
    {
        _windowRefresh -= delta;
        if (_windowRefresh > 0) return;
        _windowRefresh = 1.0;
        foreach (var name in new[] { "Статус", "Квест" })
            if (_windows.TryGetValue(name, out var w) && w.Visible) Fill(name, w);
        // windows with lists to pick from and fields to type in: only when their data changed
        string clanSig, friendSig;
        lock (_world.Sync)
        {
            clanSig = _world.PledgeVersion + "|" + string.Concat(_world.PledgeMembers.Select(m => m.Online ? '1' : '0'))
                + string.Concat(_world.PledgeUnits.Values.SelectMany(u => u.Members).Select(m => m.Online ? '1' : '0'));
            friendSig = string.Join(",", _world.Friends.Select(f => f.Key + f.Value.Online));
        }
        double asked = Time.GetTicksMsec() / 1000.0;
        if (asked - _rosterAskedAt > 6 && _client is not null)
        {
            // who is online changes while the window is open (a character of mine entering in another window): ask again
            bool clanOpen = _windows.TryGetValue("Клан", out var cwo) && cwo.Visible && _world.PledgeName.Length > 0;
            bool friendsOpen = _windows.TryGetValue("Друзья", out var fwo) && fwo.Visible;
            if (clanOpen || friendsOpen)
            {
                _rosterAskedAt = asked;
                if (clanOpen) Safe(() => _client!.PledgeMemberList());
                if (friendsOpen) Safe(() => _client!.FriendList());
            }
        }
        if (clanSig != _clanSig && _windows.TryGetValue("Клан", out var cw) && cw.Visible) { _clanSig = clanSig; Fill("Клан", cw); }
        if (friendSig != _friendSig && _windows.TryGetValue("Друзья", out var fw) && fw.Visible) { _friendSig = friendSig; Fill("Друзья", fw); }
        // GF87: ItemList/SkillList often land after the window was already filled empty — redraw when counts change.
        string invSig, skillSig;
        lock (_world.Sync)
        {
            invSig = _world.Inventory.Count + "|" + _world.Inventory.Count(kv => kv.Value.Equipped) + "|" + _world.ItemRows.Count;
            skillSig = _world.Skills.Count + "|" + _world.PassiveSkills.Count;
        }
        if (invSig != _invSig) { _invSig = invSig; if (_windows.TryGetValue("Инвентарь", out var iw) && iw.Visible) Fill("Инвентарь", iw); }
        if (skillSig != _skillSig) { _skillSig = skillSig; if (_windows.TryGetValue("Умения", out var skw) && skw.Visible) Fill("Умения", skw); }
        // a trainer's list of skills to learn opens the skill window on its third tab, as the client's learn window
        int learnV;
        lock (_world.Sync) learnV = _world.Learn.Version;
        if (learnV != _learnShown)
        {
            _learnShown = learnV;
            _skillTab = 2;
            if (_windows.TryGetValue("Умения", out var sw) && sw.Visible) Fill("Умения", sw);
            else OpenWindow("Умения");
        }
        int learnTab;
        lock (_world.Sync) learnTab = _world.LearnTabVersion;
        if (learnTab != _learnTabShown)
        {
            _learnTabShown = learnTab;
            if (_windows.TryGetValue("Умения", out var lw) && lw.Visible) Fill("Умения", lw);   // the skill tab lists what I can learn
        }
        int enchInfo, enchDetail, enchResult;
        lock (_world.Sync) { enchInfo = _world.EnchantInfo.Version; enchDetail = _world.EnchantDetail.Version; enchResult = _world.EnchantResult.Version; }
        if (enchInfo != _enchantInfoShown || enchDetail != _enchantDetailShown)
        {
            _enchantInfoShown = enchInfo; _enchantDetailShown = enchDetail;
            if (_windows.TryGetValue("Улучшение умения", out var ew) && ew.Visible) Fill("Улучшение умения", ew);
        }
        if (enchResult != _enchantResultShown)
        {
            _enchantResultShown = enchResult;
            if (enchResult > 0) { ShowNotice(Lang.T(_world.EnchantResult.Ok ? "Заточка удалась." : "Заточка не удалась.")); PlayEnchantResult(_world.EnchantResult.Ok); }
            if (_enchantSkill != 0 && _world.Skills.TryGetValue(_enchantSkill, out var cur)) Safe(() => _client!.EnchantSkillInfo(_enchantSkill, cur));
        }
        int roomsV;
        lock (_world.Sync) roomsV = _world.PartyRoomsVersion;
        if (roomsV != _roomsShown && _windows.TryGetValue("Подбор группы", out var rw) && rw.Visible) { _roomsShown = roomsV; Fill("Подбор группы", rw); }
        int bmV;
        lock (_world.Sync) bmV = _world.BookmarkVersion;
        if (bmV != _bookmarksShown && _windows.TryGetValue("Мои телепорты", out var bw) && bw.Visible) { _bookmarksShown = bmV; Fill("Мои телепорты", bw); }
        int augV;
        lock (_world.Sync) augV = _world.Augment.Version;
        if (augV != _augShown && _windows.TryGetValue("Аугментация", out var aw) && aw.Visible) { _augShown = augV; Fill("Аугментация", aw); }
        if (_windows.TryGetValue("Карта", out var map) && map.Visible) map.Body.GetChildOrNull<Minimap>(0)?.QueueRedraw();
        WatchMail();
        // the mailbox follows the server's lists and letters (not while a letter is being written)
        int mv;
        lock (_world.Sync) mv = _world.MailVersion;
        if (mv != _mailShown && _mailTab != 2 && _windows.TryGetValue("Почтовый ящик", out var mail) && mail.Visible)
        {
            _mailShown = mv;
            Fill("Почтовый ящик", mail);
        }
        // the client's mail animations: an envelope flying away when sent, arriving when a letter comes
        int arrived, sent;
        lock (_world.Sync) (arrived, sent) = (_world.MailArrived, _world.MailSentNotice);
        if (arrived != _mailArrivedSeen)
        {
            if (_mailArrivedSeen >= 0)
            {
                FxPlayer.Spawn("s_u239_post_receive", _meNode, 1f, 0, false, 1.4f);
                ShowNotice(Lang.T("Пришло новое письмо."));
                // the inbox follows at once (the open mailbox shows the new letter)
                if (_mailTab is 0 or 1) { _mailTab = 0; Safe(() => AskInbox()); }
            }
            _mailArrivedSeen = arrived;
        }
        if (sent != _mailSentSeen)
        {
            if (_mailSentSeen >= 0) { FxPlayer.Spawn("s_u238_post_send", _meNode, 1f, 0, false, 1.4f); ShowNotice(Lang.T("Письмо отправлено.")); _mailText = ""; _mailSubject = ""; _mailItems.Clear(); _mailTab = 1; Safe(() => _client!.MailSentList()); }
            _mailSentSeen = sent;
        }
    }

    private int _mailArrivedSeen = -1, _mailSentSeen = -1;
    private string _clanSig = "", _friendSig = "", _invSig = "", _skillSig = "";

    /// <summary>The whole interface in the new language at once: client tables reloaded, names of NPC and items,
    /// windows and the HUD built again. NPC dialogs come from the server in the login language.</summary>
    private void ChangeLanguage()
    {
        GameSettings.Save();
        Main.ApplyLanguage();
        _world.RenameFromTables();
        _classNames = null; _actionCategories = null; _actionNames = null; _npcStrings = null; _sysStrings = null;
        _actionIconFiles = null; ResetSkillNames();
        foreach (var w in _windows.Values) w.QueueFree();
        _windows.Clear();
        _systemMenu?.QueueFree();
        _systemMenu = null;
        RebuildHud();
        OpenWindow("Настройки");
        // NPC dialogs come in the login language: offer a new login now
        var lw = new L2Window("Язык", new Vector2(300, 130)) { Position = new Vector2(CanvasW / 2 - 150, 170) };
        _hudLayer.AddChild(lw);
        lw.Body.AddChild(L2Ui.Label("Диалоги NPC сменят язык после перезахода. Перезайти сейчас?", L2Ui.Font).With(l => { l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(280, 0); }));
        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        lw.Body.AddChild(row);
        row.AddChild(L2Ui.Button("Перезайти", () => { lw.QueueFree(); RelogRequested?.Invoke(); }, 110));
        row.AddChild(L2Ui.Button("Позже", () => lw.QueueFree(), 90));
    }

    private void Fill(string name, L2Window w)
    {
        float scroll = (float)w.Scroll.ScrollVertical;
        w.Clear();
        lock (_world.Sync)
        {
            switch (name)
            {
                case "Статус": FillStatus(w); break;
                case "Инвентарь": FillInventory(w); break;
                case "Действия": FillActions(w); break;
                case "Умения": FillSkills(w); break;
                case "Изучить умение": FillLearnDialog(w); break;
                case "Улучшение умения": FillSkillEnchant(w); break;
                case "Квест": FillQuests(w); break;
                case "Клан": FillClan(w); break;
                case "Друзья": FillFriends(w); break;
                case "Аугментация": FillAugment(w); break;
                case "Карта": FillMap(w); break;
                case "Макрос": FillMacros(w); break;
                case "Почтовый ящик": FillMail(w); break;
                case "Настройки": FillSettings(w); break;
                case "Авто-охота": FillHunt(w); break;
                case "Мои телепорты": FillBookmarks(w); break;
                case "Подбор группы": FillPartyRooms(w); break;
            }
        }
        L2Ui.Translate(w.Body);
        w.Scroll.SetDeferred(ScrollContainer.PropertyName.ScrollVertical, scroll);
    }

    private long Info(string key) => _world.MeInfo.TryGetValue(key, out var v) ? L2Net.Protocol.AsLong(v) ?? 0 : 0;

    private static string ClassName(int id)
    {
        _classNames ??= LoadTable("classnames.tsv", 1);
        return _classNames.GetValueOrDefault(id, $"Класс {id}");
    }

    // ------------------------------------------------------------------ status
    /// <summary>Social ranks of the clan (UserInfo "Clan rank", the client's pledge class names).</summary>
    private static readonly string[] PledgeClasses =
    {
        "", "Бродяга", "Вассал", "Наследник", "Рыцарь", "Старейшина", "Барон", "Виконт", "Граф", "Маркиз", "Герцог",
        "Великий герцог", "Король", "Император",
    };

    /// <summary>The status window as the client's: name and class mark; clan, social status, level and class;
    /// HP / CP, MP / weight, experience / SP; battle, parameters, social, attack attribute and the six defence
    /// attributes.</summary>
    private void FillStatus(L2Window w)
    {
        var me = _world.Me;
        var top = new HBoxContainer();
        top.AddChild(L2Ui.Label(me.Name, L2Ui.TitleFont, L2Ui.Text).With(l => l.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill));
        // the three subclass slots of the GoD status window (ExSubjobInfo): a sub's class mark on its coloured
        // plate (green sub, blue dual), or the locked blank slot; then the current class mark
        var subs = _world.Subjobs.Where(sj => sj.Type != 0).OrderBy(sj => sj.Slot).ToList();
        for (int i = 0; i < 3; i++)
        {
            var slot = new Control { CustomMinimumSize = new Vector2(20, 27), MouseFilter = Control.MouseFilterEnum.Stop };
            Texture2D? Part(string name) => Assets.LoadTrimmed($"sys/L2UI_CT1/{name}.png");
            void Layer(Texture2D? t, float inset = 0)
            {
                var r = new TextureRect { Texture = t, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = Control.MouseFilterEnum.Ignore };
                r.SetAnchorsPreset(Control.LayoutPreset.FullRect);
                r.OffsetLeft = r.OffsetTop = inset; r.OffsetRight = r.OffsetBottom = -inset;
                slot.AddChild(r);
            }
            if (i < subs.Count)
            {
                var sj = subs[i];
                Layer(Part(sj.Type == 1 ? "PlayerStatusWnd_ClassBgDual_Small" : "PlayerStatusWnd_ClassBgSub_Small"), 1);
                Layer(ClassMark(sj.Class), 3);
                Layer(Part("PlayerStatusWnd_ClassFrameBtn"));
                slot.TooltipText = $"{ClassName(sj.Class)}, {Lang.T("Ур.")} {sj.Level}" + (sj.Class == _world.SubjobCurrent ? $" ({Lang.T("текущий")})" : "");
            }
            else
            {
                Layer(Part("PlayerStatusWnd_ClassSlotBlank"));
                slot.TooltipText = Lang.T("Саб-класс не взят");
            }
            top.AddChild(slot);
        }
        top.AddChild(new Control { CustomMinimumSize = new Vector2(4, 0) });
        top.AddChild(new TextureRect { Texture = ClassMarkBig((int)Info("Class")), CustomMinimumSize = new Vector2(26, 26), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered });
        top.AddChild(new Control { CustomMinimumSize = new Vector2(14, 0) });
        w.Body.AddChild(top);
        int rank = (int)Info("Clan rank");
        // two rows, a pair at each end: clan | status in the clan, level | class
        void Row(string leftName, string left, string right)
        {
            var row = new HBoxContainer();
            row.AddChild(L2Ui.Label(Lang.T(leftName), L2Ui.Font, L2Ui.Dim));
            row.AddChild(L2Ui.Label(left, L2Ui.Font, L2Ui.Text).With(l => l.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill));
            row.AddChild(L2Ui.Label(right, L2Ui.Font, L2Ui.Gold));
            row.AddChild(new Control { CustomMinimumSize = new Vector2(18, 0) });   // away from the window's edge
            w.Body.AddChild(row);
        }
        Row("Клан", _world.PledgeName.Length > 0 ? _world.PledgeName : Lang.T("Нет"), rank > 0 && rank < PledgeClasses.Length ? Lang.T(PledgeClasses[rank]) : "");
        Row("Ур.", $"{me.Level}", ClassName((int)Info("Class")));
        var gauges = new GridContainer { Columns = 4 };
        gauges.AddThemeConstantOverride("h_separation", 4);
        void G(string title, string kind, double v, double max, string? text = null, Texture2D? icon = null)
        {
            if (icon is not null) gauges.AddChild(new TextureRect { Texture = icon, CustomMinimumSize = new Vector2(24, 12), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered });
            else gauges.AddChild(L2Ui.Label(title, L2Ui.Small, L2Ui.Dim).With(l => l.CustomMinimumSize = new Vector2(24, 0)));
            // the numbers fit inside: a taller, wider bar and a smaller font
            var g = L2Ui.Gauge(kind, 118, 15);
            g.GetNode<Label>("Value").AddThemeFontSizeOverride("font_size", L2Ui.Small);
            L2Ui.SetGauge(g, v, max, text);
            gauges.AddChild(g);
        }
        double xp = _world.MeInfo.TryGetValue("XP percent", out var xpv) ? Convert.ToDouble(xpv) : 0;
        if (xp <= 1.0001) xp *= 100;
        long wv = Info("Weight"), wm = Math.Max(1, Info("Max weight"));
        G("HP", "hp", me.Hp, me.MaxHp);
        G("CP", "cp", me.Cp, me.MaxCp);
        G("MP", "mp", me.Mp, me.MaxMp);
        G("Вес", "exp", wv, wm, $"{wv * 100.0 / wm:0.00}%", Assets.LoadTrimmed("sys/L2UI/Weight.png"));
        G("Опыт", "exp", xp, 100, $"{xp:0.00}%");
        gauges.AddChild(L2Ui.Label("SP", L2Ui.Small, L2Ui.Dim));
        gauges.AddChild(L2Ui.Label($"{me.Sp}", L2Ui.Small, L2Ui.Text).With(l => l.HorizontalAlignment = HorizontalAlignment.Right));
        w.Body.AddChild(gauges);
        w.Body.AddChild(L2Ui.Header("Битва"));
        w.Body.AddChild(L2Ui.Pairs(new[]
        {
            ("Физ. Атк.", $"{Info("PAtk")}"), ("Маг. Атк.", $"{Info("MAtk")}"),
            ("Физ. Защ.", $"{Info("PDef")}"), ("Маг. Защ.", $"{Info("MDef")}"),
            ("Точность", $"{Info("Accuracy")}"), ("Уклонение", $"{Info("Evasion")}"),
            ("Крит. Атк.", $"{Info("Critical")}"), ("Скорость", $"{Info("Run speed")}"),
            ("Скор. Атк.", $"{Info("PAtk speed")}"), ("Скор. Маг.", $"{Info("Cast speed")}"),
        }));
        w.Body.AddChild(L2Ui.Header("Параметры"));
        w.Body.AddChild(L2Ui.Pairs(new[]
        {
            ("СИЛ", $"{Info("STR")}"), ("ЛВК", $"{Info("DEX")}"), ("ВЫН", $"{Info("CON")}"),
            ("ИНТ", $"{Info("INT")}"), ("МДР", $"{Info("WIT")}"), ("ДУХ", $"{Info("MEN")}"),
        }, 3));
        w.Body.AddChild(L2Ui.Header("Общение"));
        w.Body.AddChild(L2Ui.Pairs(new[]
        {
            ("Карма", $"{Info("Karma")}"), ("Слава", $"{Info("Fame")}"),
            ("PvP/PK", $"{Info("PvP count")} / {Info("PK count")}"), ("Рекомендации", $"{Info("Recommend have")} / {Info("Recommend have") + Info("Recommend left")}"),
        }));
        // attributes: the attack one (-2: none) and the six defences (fire, water, wind, earth, holy, dark)
        w.Body.AddChild(L2Ui.Header("Атака стихий"));
        long atk = (short)Info("Atk element");
        w.Body.AddChild(L2Ui.Pairs(new[]
        {
            ("Стихия", atk >= 0 && atk < Elements.Length ? Elements[(int)atk] : "Нет"), ("Атака стихией", $"{(atk >= 0 ? Info("Atk element power") : 0)}"),
        }));
        w.Body.AddChild(L2Ui.Header("Защита от стихий"));
        var defs = new long[6];
        if (_world.MeInfo.TryGetValue("Def elements", out var dv))
        {
            if (dv is System.Collections.IList dl) for (int i = 0; i < Math.Min(6, dl.Count); i++) defs[i] = L2Net.Protocol.AsLong(dl[i] is Dictionary<string, object> dd ? dd.GetValueOrDefault("Def elements") : dl[i]) ?? 0;
            else defs[0] = L2Net.Protocol.AsLong(dv) ?? 0;
        }
        w.Body.AddChild(L2Ui.Pairs(new[]
        {
            ("Огонь", $"{defs[0]}"), ("Вода", $"{defs[1]}"), ("Ветер", $"{defs[2]}"),
            ("Земля", $"{defs[3]}"), ("Святость", $"{defs[4]}"), ("Тьма", $"{defs[5]}"),
        }));
        // one size smaller everywhere: the whole status fits the window without scrolling
        void Smaller(Node n)
        {
            foreach (var c in n.GetChildren())
            {
                if (c is Label l && c.GetParent() is not ProgressBar) l.AddThemeFontSizeOverride("font_size", Math.Max(9, l.GetThemeFontSize("font_size") - 1));
                Smaller(c);
            }
        }
        Smaller(w.Body);
    }

    // ------------------------------------------------------------------ inventory
    // Paper doll as in the client: armor on the left, jewelry on the right, weapon and shield at the bottom.
    /// <summary>The bag shown in "auto order" (the button at the top right of the inventory).</summary>
    private bool _inventorySorted;

    private static readonly (long Mask, string Name)[] DollLeft =
    {
        (0x40, "Шлем"), (0x400 | 0x8000 | 0x20000, "Доспех"), (0x800, "Штаны"), (0x200, "Перчатки"), (0x1000, "Сапоги"),
        (0x1, "Белье"), (0x2000, "Плащ"), (0x10000000, "Пояс"), (0x80 | 0x4000, "Оружие"),
    };
    private static readonly (long Mask, string Name)[] DollRight =
    {
        (0x10000 | 0x40000 | 0x80000, "Аксессуар"), (0x6, "Серьга"), (0x6, "Серьга"), (0x8, "Ожерелье"), (0x30, "Кольцо"),
        (0x30, "Кольцо"), (0x200000, "Браслет"), (0x100, "Щит"),
    };

    /// <summary>Takes a worn item off by its slot mask. Two rings (or earrings) are told apart only by the slot, which the bag list does
    /// not give: when the item is still on after a moment, the other slot of the pair is tried.</summary>
    private void UnequipWorn(int oid, long mask, long other)
    {
        Safe(() => _client!.UnequipItem(mask));
        if (other == 0) return;
        GetTree().CreateTimer(0.8).Timeout += () =>
        {
            bool still;
            lock (_world.Sync) still = _world.Inventory.TryGetValue(oid, out var it) && it.Equipped;
            if (still) Safe(() => _client!.UnequipItem(other));
            RefreshSoon("Инвентарь");
        };
    }

    private void FillInventory(L2Window w)
    {
        if (System.Environment.GetEnvironmentVariable("L2_WATCH") is { } watch)
        {
            var lines = _world.ItemRows.Where(kv => _world.Inventory.TryGetValue(kv.Key, out var it) && it.Equipped)
                .Select(kv => $"{_world.Inventory[kv.Key].Item}\t{Names.Item(_world.Inventory[kv.Key].Item)}\t" + string.Join(" ", kv.Value.Select(f => $"{f.Key}={f.Value}")));
            System.IO.File.WriteAllLines(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(watch)!, "equipped.txt"), lines);
        }
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 4);
        w.Body.AddChild(row);
        var equipped = _world.ItemRows.Where(kv => _world.Inventory.TryGetValue(kv.Key, out var it) && it.Equipped).ToList();
        var used = new HashSet<int>();
        var pairSeen = new Dictionary<long, int>();
        VBoxContainer Column((long Mask, string Name)[] slots)
        {
            var col = new VBoxContainer();
            col.AddThemeConstantOverride("separation", 2);
            foreach (var (mask, slotName) in slots)
            {
                // two cells of one kind (rings 0x30, earrings 0x6): the first takes off the right one, the second the left one - the
                // server takes off the first it finds for a mask with both bits, so the second ring never came off
                long takeOff = mask;
                if (mask is 0x30 or 0x6)
                {
                    int seen = pairSeen.GetValueOrDefault(mask);
                    pairSeen[mask] = seen + 1;
                    long low = mask & -mask;
                    takeOff = seen == 0 ? low : mask & ~low;
                }
                var hit = equipped.FirstOrDefault(kv => !used.Contains(kv.Key) && ((L2Net.Protocol.AsLong(kv.Value.GetValueOrDefault("Body part")) ?? 0) & mask) != 0);
                DragSlot cell;
                if (hit.Value is not null)
                {
                    used.Add(hit.Key);
                    int oid = hit.Key, itemId = _world.Inventory[oid].Item;
                    long bodyPart = L2Net.Protocol.AsLong(hit.Value.GetValueOrDefault("Body part")) ?? 0;
                    // a click takes the item off, as in the client
                    // worn things go onto the shortcut bar too (weapon swap, as in the client)
                    cell = (DragSlot)L2Ui.Slot(ItemIcon(itemId), Enchant(oid), () => { UnequipWorn(oid, mask is 0x30 or 0x6 ? takeOff : bodyPart, mask is 0x30 or 0x6 ? mask & ~takeOff : 0); RefreshSoon("Инвентарь"); }, 36, ItemTooltip(oid),
                        new ShortcutDrag { Type = 1, Id = oid });
                }
                else cell = (DragSlot)L2Ui.Slot(null, "", null, 36, slotName);
                if (hit.Value is not null) WithGrade(cell, _world.Inventory[hit.Key].Item);
                // an item dragged from the bag onto the doll is put on (the server picks the slot)
                cell.Accepts = d => d.Type == 1 && d.FromSlot < 0;
                cell.Dropped = d => { Safe(() => _client!.UseItem(d.Id)); RefreshSoon("Инвентарь"); };
                col.AddChild(cell);
            }
            return col;
        }
        row.AddChild(Column(DollLeft));
        // the middle of the GoD paper doll: tattoos on top, the character, then the talisman bracelet and its six
        // talisman cells (as many open as the bracelet gives: UserInfo "Talisman slots")
        var middle = new VBoxContainer();
        middle.AddThemeConstantOverride("separation", 4);
        row.AddChild(middle);
        var tattoos = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        tattoos.AddThemeConstantOverride("separation", 2);
        middle.AddChild(tattoos);
        var (hennaSlots, hennas) = _world.Hennas;
        for (int i = 0; i < 3; i++)
        {
            if (i < hennas.Count && Henna(hennas[i]) is { } h)
                tattoos.AddChild(L2Ui.Slot(IconFile(h.Icon), "", null, 26, $"{h.Name}\n{h.Effect}"));
            else tattoos.AddChild(SmallSlot(i < Math.Max(3, hennaSlots) ? null : "Inventory_DF_TalismanSlot_Disable", Lang.T("Татуировка")));
        }
        middle.AddChild(Portrait(252));
        var talismans = new HBoxContainer();
        talismans.AddThemeConstantOverride("separation", 4);
        middle.AddChild(talismans);
        var bracelet = equipped.FirstOrDefault(kv => ((L2Net.Protocol.AsLong(kv.Value.GetValueOrDefault("Body part")) ?? 0) & 0x100000) != 0);
        if (bracelet.Value is not null)
        {
            int boid = bracelet.Key; long bpart = L2Net.Protocol.AsLong(bracelet.Value.GetValueOrDefault("Body part")) ?? 0;
            talismans.AddChild(L2Ui.Slot(ItemIcon(_world.Inventory[boid].Item), "", () => { Safe(() => _client!.UnequipItem(bpart)); RefreshSoon("Инвентарь"); }, 36, ItemTooltip(boid)));
        }
        else talismans.AddChild(L2Ui.Slot(null, "", null, 36, Lang.T("Нет браслета")));
        var talismanGrid = new GridContainer { Columns = 3 };
        talismanGrid.AddThemeConstantOverride("h_separation", 2);
        talismanGrid.AddThemeConstantOverride("v_separation", 2);
        talismans.AddChild(talismanGrid);
        var worn = equipped.Where(kv => ((L2Net.Protocol.AsLong(kv.Value.GetValueOrDefault("Body part")) ?? 0) & 0x400000) != 0).ToList();
        int open = bracelet.Value is null ? 0 : (int)Math.Clamp(Info("Talisman slots"), 0, 6);
        for (int i = 0; i < 6; i++)
        {
            if (i < worn.Count)
            {
                int toid = worn[i].Key;
                talismanGrid.AddChild(L2Ui.Slot(ItemIcon(_world.Inventory[toid].Item), "", () => { Safe(() => _client!.UnequipItem(0x400000)); RefreshSoon("Инвентарь"); }, 24, ItemTooltip(toid)));
            }
            else talismanGrid.AddChild(SmallSlot(i < open ? null : "Inventory_DF_TalismanSlot_Disable", Lang.T(i < open ? "Талисман" : "Нет браслета")));
        }
        row.AddChild(Column(DollRight));

        var right = new VBoxContainer();
        row.AddChild(right);
        // top right, as in the client: used / all inventory cells, and under it the "auto order" button
        // lower and left of the window's close cross (a finger aiming at the cross kept hitting it): the button before
        // the count and set lower in its row, the rows below stay where they were
        var count = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        count.AddThemeConstantOverride("separation", 6);
        var countLabel = L2Ui.Label($"({_world.Inventory.Count(kv => !kv.Value.Equipped)}/{Info("Inventory limit")})", L2Ui.Small, L2Ui.Text);
        var sort = new TextureButton
        {
            TextureNormal = Assets.LoadTexture("sys/L2UI_CT1/Inventory_DF_Btn_Align.png"), TexturePressed = Assets.LoadTexture("sys/L2UI_CT1/Inventory_DF_Btn_Align_Down.png"),
            TextureHover = Assets.LoadTexture("sys/L2UI_CT1/Inventory_DF_Btn_Align_Over.png"), IgnoreTextureSize = true,
            StretchMode = TextureButton.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = new Vector2(20, 20), TooltipText = Lang.T("Авто-порядок в инвентаре"),
        };
        sort.Pressed += () => { _inventorySorted = true; Fill("Инвентарь", w); };
        // as big as a tab and in the tabs' row (right of them, where the row is empty): easy for a finger
        var sortCell = new Control { CustomMinimumSize = new Vector2(28, 20) };
        sort.Position = new Vector2(0, 22);
        sort.Size = new Vector2(28, 28);
        sortCell.AddChild(sort);
        count.AddChild(sortCell);
        count.AddChild(countLabel);
        count.AddChild(new Control { CustomMinimumSize = new Vector2(14, 0) });
        right.AddChild(count);
        var tabs = new TabContainer { CustomMinimumSize = new Vector2(10 * 37 + 16, 290) };
        right.AddChild(tabs);
        foreach (var (title, quest) in new[] { ("По умолчанию", false), ("Квест", true) })
        {
            var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, ScrollDeadzone = 12 };
            tabs.AddChild(scroll);
            tabs.SetTabTitle(tabs.GetTabCount() - 1, Lang.T(title));
            var grid = new GridContainer { Columns = 10 };
            grid.AddThemeConstantOverride("h_separation", 1);
            grid.AddThemeConstantOverride("v_separation", 1);
            scroll.AddChild(grid);
            // adena first, as in the client
            var bag = _world.Inventory.Where(kv => !kv.Value.Equipped).OrderBy(kv => kv.Value.Item == 57 ? 0 : 1);
            // "auto order": by kind (weapons, armor, jewels, then the rest), then by item; else the server's order
            if (_inventorySorted)
                bag = bag.ThenBy(kv => _world.ItemRows.TryGetValue(kv.Key, out var ir) ? L2Net.Protocol.AsLong(ir.GetValueOrDefault("Type2")) ?? 9 : 9).ThenBy(kv => kv.Value.Item);
            foreach (var (oid, item) in bag)
            {
                bool isQuest = _world.ItemRows.TryGetValue(oid, out var r) && (L2Net.Protocol.AsLong(r.GetValueOrDefault("Type2")) ?? 0) == 3;
                if (isQuest != quest) continue;   // adena too: a cell of its own, it can be dragged and thrown down
                int itemOid = oid;
                string itemName = Names.Item(item.Item);
                string corner = item.Count > 1 ? Short(item.Count) : Enchant(oid);
                var slot = (DragSlot)L2Ui.Slot(ItemIcon(item.Item), corner, () =>
                {
                    Safe(() => _client!.UseItem(itemOid));
                    RefreshSoon("Инвентарь");
                }, 36, ItemTooltip(oid), new ShortcutDrag { Type = 1, Id = itemOid });
                // pulled out of the windows onto the world: thrown on the ground, if the item may be (Itemdata is_drop)
                if (CanDrop(item.Item))
                    slot.DraggedOut = at =>
                    {
                        if (OverWindow(at)) return;
                        AskItemCount(itemOid, "Выбросить", n => Safe(() =>
                        {
                            int x, y, z;
                            lock (_world.Sync) (x, y, z) = (_world.Me.X, _world.Me.Y, _world.Me.Z);
                            _client!.DropItem(itemOid, n, x, y, z);
                        }), "Сервер не дал выбросить предмет.");
                    };
                WithGrade(slot, item.Item);
                grid.AddChild(slot);
            }
        }
        long adena = _world.Inventory.Values.Where(i => i.Item == 57).Sum(i => i.Count);
        var bottom = new HBoxContainer();
        right.AddChild(bottom);
        bottom.AddChild(new TextureRect { Texture = ItemIcon(57), CustomMinimumSize = new Vector2(16, 16), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered });
        bottom.AddChild(L2Ui.Label($"{adena:N0}", L2Ui.Font, L2Ui.Text).With(l => l.CustomMinimumSize = new Vector2(90, 0)));
        var weight = L2Ui.Gauge("exp", 70, 12);
        long wv = Info("Weight"), wm = Math.Max(1, Info("Max weight"));
        L2Ui.SetWeightGauge(weight, wv, wm, $"{wv * 100.0 / wm:0}%");
        bottom.AddChild(weight);
        // the client's buttons at the bottom of the bag: Crystallize (dwarves only), Augmentation, the trash bin. An
        // item dragged onto the crystal or the bin asks first (and how many of a stack).
        right.AddChild(new Control { CustomMinimumSize = new Vector2(0, 4) });
        var tools = new HBoxContainer();
        tools.AddThemeConstantOverride("separation", 6);
        right.AddChild(tools);
        bool dwarf = _world.Me.Race == 4;
        if (dwarf)
            tools.AddChild(DropButton("sys/L2UI/Crystalize.png", "sys/L2UI/Crystalize_active.png", Lang.T("Кристаллизация"),
                oid => AskItemCount(oid, "Кристаллизовать", n => Safe(() => _client!.CrystallizeItem(oid, n)))));
        var aug = new TextureButton { TextureNormal = ItemIcon(8723) ?? Assets.LoadTrimmed("sys/GOD/augment.png"),   // the Life Stone of the augmentation
            IgnoreTextureSize = true, StretchMode = TextureButton.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = new Vector2(34, 34), TooltipText = Lang.T("Аугментация") };
        aug.Pressed += () => OpenWindow("Аугментация");
        tools.AddChild(aug);
        tools.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        tools.AddChild(DropButton("sys/L2UI_CH3/inventory_trash.png", "sys/L2UI_CH3/inventory_trash_over.png", Lang.T("Уничтожить предмет"),
            oid =>
            {
                // the server refuses to destroy what this character can crystallize (and says nothing): say it here
                if (CrystallizeInstead(oid)) { L2Ui.Info(_hudRoot, Lang.T("Нельзя уничтожить") + "\n" + Lang.T("Этот предмет можно только кристаллизовать.")); return; }
                AskItemCount(oid, "Уничтожить", n => Safe(() => _client!.DestroyItem(oid, n)), "Сервер не дал уничтожить предмет.");
            }));
    }

    private int _roomsShown = -1;
    private string _roomTitle = "";

    /// <summary>Party matching (action 11): the rooms of people looking for a party (title, leader, members, levels)
    /// to join, and making my own room.</summary>
    private void FillPartyRooms(L2Window w)
    {
        var rooms = _world.PartyRooms.ToList();
        var top = new HBoxContainer();
        top.AddChild(L2Ui.Label($"{Lang.T("Комнат")}: {rooms.Count}", L2Ui.Small, L2Ui.Dim).With(l => l.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill));
        top.AddChild(L2Ui.Button("Обновить", () => Safe(() => _client!.ListPartyRooms(1)), 100));
        w.Body.AddChild(top);
        if (rooms.Count == 0) w.Body.AddChild(L2Ui.Label(Lang.T("Сейчас никто не ищет группу."), L2Ui.Font, L2Ui.Text));
        foreach (var room in rooms)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 4);
            string text = $"{room.Title}  —  {room.Leader}  ({room.Members.Count}/{room.MaxMembers}, {Lang.T("ур.")} {room.MinLevel}-{room.MaxLevel})";
            row.AddChild(L2Ui.Label(text, L2Ui.Font, L2Ui.Text).With(l => { l.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; l.ClipText = true; l.CustomMinimumSize = new Vector2(200, 0); l.TooltipText = string.Join(", ", room.Members); }));
            int id = room.Id;
            row.AddChild(L2Ui.Button("Вступить", () => Safe(() => _client!.JoinPartyRoom(id)), 100));
            w.Body.AddChild(row);
        }
        w.Body.AddChild(L2Ui.Divider());
        var make = new HBoxContainer();
        make.AddThemeConstantOverride("separation", 4);
        var title = new LineEdit { Text = _roomTitle, PlaceholderText = Lang.T("Название комнаты"), CustomMinimumSize = new Vector2(180, 26), MaxLength = 30 };
        title.TextChanged += t => _roomTitle = t;
        make.AddChild(title);
        make.AddChild(L2Ui.Button("Создать комнату", () =>
        {
            string t = _roomTitle.Trim();
            if (t.Length == 0) { ShowNotice(Lang.T("Введите название комнаты.")); return; }
            int lv = _world.Me.Level;
            Safe(() => _client!.MakePartyRoom(0, 9, Math.Max(1, lv - 10), Math.Min(99, lv + 10), t));
        }, 150));
        w.Body.AddChild(make);
    }

    private int _bookmarksShown = -1;
    private string _bookmarkName = "";

    /// <summary>"My teleports" (action 64): the saved places with Teleport and Delete, and saving the place where I
    /// stand under a name; each teleport takes a My Teleport scroll (the server says so if there is none).</summary>
    private void FillBookmarks(L2Window w)
    {
        var list = _world.Bookmarks.ToList();
        w.Body.AddChild(L2Ui.Label($"{Lang.T("Места")}: {list.Count}/{_world.BookmarkSlots}", L2Ui.Small, L2Ui.Dim));
        foreach (var bm in list)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 4);
            string place = Minimap.TownAt(bm.X, bm.Y)?.Name ?? "";
            row.AddChild(L2Ui.Label(bm.Title + (place.Length > 0 ? $"  ({place})" : ""), L2Ui.Font, L2Ui.Text).With(l => { l.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; l.ClipText = true; l.CustomMinimumSize = new Vector2(150, 0); }));
            int slot = bm.Id;
            row.AddChild(L2Ui.Button("Телепорт", () => { Safe(() => _client!.BookmarkTeleport(slot)); w.Visible = false; }, 90));
            row.AddChild(L2Ui.Button("Удалить", () => Safe(() => _client!.BookmarkDelete(slot)), 80));
            w.Body.AddChild(row);
        }
        w.Body.AddChild(L2Ui.Divider());
        var save = new HBoxContainer();
        save.AddThemeConstantOverride("separation", 4);
        var name = new LineEdit { Text = _bookmarkName, PlaceholderText = Lang.T("Название места"), CustomMinimumSize = new Vector2(170, 26), MaxLength = 32 };
        name.TextChanged += t => _bookmarkName = t;
        save.AddChild(name);
        save.AddChild(L2Ui.Button("Сохранить место", () =>
        {
            string title = _bookmarkName.Trim();
            if (title.Length == 0) { ShowNotice(Lang.T("Введите название места.")); return; }
            _bookmarkName = "";
            Safe(() => _client!.BookmarkSave(title, 1, ""));
        }, 140));
        w.Body.AddChild(save);
    }

    private static Dictionary<int, int>? _crystalGrades;
    /// <summary>Crystal grade of gear (icons/itemgrades.tsv): 0 none, 1 D, 2 C, 3 B, 4 A, 5 S, 6 S80, 7 S84.</summary>
    private static int ItemGrade(int itemId)
    {
        if (_crystalGrades is null)
        {
            _crystalGrades = new();
            string path = Assets.PathOf("icons/itemgrades.tsv");
            if (System.IO.File.Exists(path))
                foreach (var line in System.IO.File.ReadLines(path))
                {
                    var p = line.Split('\t');
                    if (p.Length >= 3 && int.TryParse(p[0], out int id))
                        _crystalGrades[id] = p[2] switch { "d" => 1, "c" => 2, "b" => 3, "a" => 4, "s" => 5, "s80" => 6, "s84" => 7, _ => 0 };
                }
        }
        return _crystalGrades.GetValueOrDefault(itemId);
    }

    /// <summary>The server's rule (User::OnDestroyItemPacket): an item the character's Crystallize skill (248) reaches
    /// may not be destroyed, only crystallized.</summary>
    private bool CrystallizeInstead(int oid)
    {
        if (!_world.Inventory.TryGetValue(oid, out var it)) return false;
        int grade = ItemGrade(it.Item);
        int crystallize;
        lock (_world.Sync) crystallize = _world.Skills.GetValueOrDefault(248);
        return grade > 0 && crystallize >= grade;
    }

    private static HashSet<int>? _droppable;
    /// <summary>The item may be thrown on the ground (server Itemdata is_drop, icons/itemdrop.tsv).</summary>
    private static bool CanDrop(int itemId)
    {
        if (_droppable is null)
        {
            _droppable = new();
            string path = Assets.PathOf("icons/itemdrop.tsv");
            if (System.IO.File.Exists(path))
                foreach (var line in System.IO.File.ReadLines(path))
                    if (int.TryParse(line, out int id)) _droppable.Add(id);
        }
        return _droppable.Contains(itemId);
    }

    /// <summary>A bottom button of the bag that takes an item dragged onto it (the trash bin, the crystal).</summary>
    private Control DropButton(string icon, string lit, string tip, Action<int> dropped)
    {
        var cell = (DragSlot)L2Ui.Slot(Assets.LoadTrimmed(icon), "", null, 36, tip);
        cell.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
        cell.AddThemeStyleboxOverride("hover", new StyleBoxEmpty());
        cell.Accepts = d => d.Type == 1 && d.FromSlot < 0;
        cell.Dropped = d => dropped(d.Id);
        cell.MouseEntered += () => cell.Icon = Assets.LoadTrimmed(lit);
        cell.MouseExited += () => cell.Icon = Assets.LoadTrimmed(icon);
        return cell;
    }

    /// <summary>Asks before throwing away / crystallizing an item: its name, and how many when it is a stack.</summary>
    private void AskItemCount(int oid, string verb, Action<long> ok, string? refused = null)
    {
        if (!_world.Inventory.TryGetValue(oid, out var it)) return;
        var w = new L2Window(Lang.T(verb), new Vector2(280, it.Count > 1 ? 170 : 140)) { Position = new Vector2(CanvasW / 2 - 140, CanvasH / 2 - 90) };
        _hudLayer.AddChild(w);
        w.Body.AddChild(L2Ui.Label($"{Lang.T(verb)}: {Names.Item(it.Item)}{(Enchant(oid) is { Length: > 0 } e ? " " + e : "")}?", L2Ui.Font, L2Ui.Text).With(l => { l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(240, 0); }));
        LineEdit? count = null;
        if (it.Count > 1)
        {
            count = new LineEdit { Text = it.Count.ToString(), CustomMinimumSize = new Vector2(240, 28) };
            w.Body.AddChild(count);
        }
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 8);
        row.AddChild(L2Ui.Button("Да", () =>
        {
            long n = count is null ? 1 : Math.Clamp(long.TryParse(count.Text, out long v) ? v : 0, 0, it.Count);
            if (n > 0)
            {
                ok(n);
                // the server refuses some things silently (sealed items, a private store...): when nothing changed
                // after a moment, say so instead of leaving the item looking as if it were still to be done
                if (refused is not null)
                    GetTree().CreateTimer(2.5).Timeout += () =>
                    {
                        bool same;
                        lock (_world.Sync) same = _world.Inventory.TryGetValue(oid, out var now) && now.Count == it.Count;
                        if (same) L2Ui.Info(_hudRoot, Lang.T(refused));
                    };
            }
            w.QueueFree();
            RefreshSoon("Инвентарь");
        }, 110));
        row.AddChild(L2Ui.Button("Отмена", () => w.QueueFree(), 110));
        w.Body.AddChild(row);
    }

    /// <summary>An empty small cell of the paper doll (tattoo, talisman): the client's slot, or its "closed" texture.</summary>
    private static Control SmallSlot(string? closed, string tooltip) =>
        L2Ui.Slot(closed is null ? null : Assets.LoadTexture($"sys/L2UI_CT1/{closed}.png"), "", null, 24, tooltip);

    private static Dictionary<int, (string Name, string Icon, string Effect)>? _hennas;
    /// <summary>A tattoo of the client (GoD Hennagrp: name, icon, effect; tools/dat/export_hennas.py).</summary>
    private static (string Name, string Icon, string Effect)? Henna(int id)
    {
        if (_hennas is null)
        {
            _hennas = new();
            string path = Assets.Localized("icons/hennas.tsv");
            if (System.IO.File.Exists(path))
                foreach (var line in System.IO.File.ReadLines(path))
                {
                    var p = line.Split('	');
                    if (p.Length >= 4 && int.TryParse(p[0], out int hid)) _hennas[hid] = (p[1], p[2], p[3]);
                }
        }
        return _hennas.TryGetValue(id, out var h) ? h : null;
    }

    private string Enchant(int oid)
    {
        long e = _world.ItemRows.TryGetValue(oid, out var r) ? L2Net.Protocol.AsLong(r.GetValueOrDefault("Enchant")) ?? 0 : 0;
        return e > 0 ? $"+{e}" : "";
    }

    private static readonly string[] Elements = { "Огонь", "Вода", "Ветер", "Земля", "Святость", "Тьма" };

    /// <summary>Tooltip as in the client: name with enchant, augment, attack attribute and defence attributes.</summary>
    private string ItemTooltip(int oid)
    {
        if (!_world.Inventory.TryGetValue(oid, out var it)) return "";
        var sb = new System.Text.StringBuilder();
        string enchant = Enchant(oid);
        sb.Append(enchant.Length > 0 ? $"{enchant} {Names.Item(it.Item)}" : Names.Item(it.Item));
        if (it.Count > 1) sb.Append($" ({it.Count:N0})");
        // the item's base parameters (GoD ItemStatData)
        if (ItemStats().TryGetValue(it.Item, out var st))
        {
            int level = _world.ItemRows.TryGetValue(oid, out var er) ? (int)(L2Net.Protocol.AsLong(er.GetValueOrDefault("Enchant")) ?? 0) : 0;
            for (int i = 0; i < StatNames.Length && i < st.Length; i++)
                if (StatNames[i].Length > 0 && st[i] != 0)
                {
                    // the current value: the base plus the enchant bonus of this stat (pDef, mDef, pAtk, mAtk)
                    float bonus = i <= 3 ? EnchantBonus(it.Item, i, level) : 0;
                    float v = st[i] + bonus;
                    sb.Append($"\n{Lang.T(StatNames[i])}: {(v % 1 == 0 ? v.ToString("0") : v.ToString("0.##"))}" + (bonus > 0 ? $" (+{bonus:0})" : ""));
                }
        }
        if (enchant.Length > 0) sb.Append($"\n{Lang.T("Заточка")}: {enchant}");
        if (_world.ItemRows.TryGetValue(oid, out var r))
        {
            long L(string k) => L2Net.Protocol.AsLong(r.GetValueOrDefault(k)) ?? 0;
            long aug1 = L("Augment 1") & 0xFFFF, aug2 = L("Augment 2") & 0xFFFF;
            if (aug1 != 0 || aug2 != 0)
            {
                // the life stone's effects (GoD optiondata_client: the option ids of the augmentation)
                sb.Append($"\n{Lang.T("Аугментация")}:");
                foreach (var opt in new[] { aug1, aug2 })
                    if (opt != 0 && Options().TryGetValue((int)opt, out var lines))
                        foreach (var line in lines) sb.Append($"\n  {line}");
            }
            long atk = L("Attack element"), power = L("Attack power");
            if (atk is >= 0 and < 6 && power > 0) sb.Append($"\nАтака стихией: {Elements[atk]} {power}");
            if (r.GetValueOrDefault("Defence elements") is List<object> def)
                for (int i = 0; i < def.Count && i < 6; i++)
                {
                    long v = L2Net.Protocol.AsLong(def[i]) ?? 0;
                    if (v > 0) sb.Append($"\nЗащита от стихии: {Elements[i]} {v}");
                }
        }
        return sb.ToString();
    }

    /// <summary>ItemStatData columns shown in the tooltip, in the table's order (empty = not shown).</summary>
    private static readonly string[] StatNames =
        { "Физ. Защ.", "Маг. Защ.", "Физ. Атк.", "Маг. Атк.", "", "Скор. Атк.", "Точность", "", "Крит. Атк.", "", "Скорость", "Защ. Щитом", "Шанс Защ. Щитом", "Уклонение", "", "" };

    private static Dictionary<int, float[]>? _itemStats;
    private static Dictionary<int, float[]> ItemStats()
    {
        if (_itemStats is not null) return _itemStats;
        _itemStats = new();
        string path = Assets.PathOf("icons/itemstats.tsv");
        if (System.IO.File.Exists(path))
            foreach (var line in System.IO.File.ReadLines(path))
            {
                var p = line.Split('\t');
                if (p.Length < 2 || !int.TryParse(p[0], out int id)) continue;
                _itemStats[id] = p.Skip(1).Select(x => float.TryParse(x, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float f) ? f : 0).ToArray();
            }
        return _itemStats;
    }

    private static Dictionary<int, (string Type, string Grade, string Weapon, bool TwoHand, bool Magic)>? _grades;

    /// <summary>Enchant bonus of a base stat (0 pDef, 1 mDef, 2 pAtk, 3 mAtk) at an enchant level, as the server counts
    /// it: weapons pAtk per level by grade (bow / two-handed / one-handed: S 10/6/5, A 8/5/4, B-C 6/4/3, D-none 4/3/2),
    /// mAtk S 4, A-C 3, D 2; armor and jewels +1 pDef/mDef per level; above +3 every level counts double (armor x3).
    /// Grades from the server's Itemdata (icons/itemgrades.tsv, tools/dat/export_itemgrades.py).</summary>
    private static float EnchantBonus(int item, int stat, int level)
    {
        if (level <= 0) return 0;
        if (_grades is null)
        {
            _grades = new();
            string path = Assets.PathOf("icons/itemgrades.tsv");
            if (System.IO.File.Exists(path))
                foreach (var line in System.IO.File.ReadLines(path))
                {
                    var p = line.Split('\t');
                    if (p.Length >= 6 && int.TryParse(p[0], out int id)) _grades[id] = (p[1], p[2], p[3], p[4] == "1", p[5] == "1");
                }
        }
        if (!_grades.TryGetValue(item, out var g)) return 0;
        int low = Math.Min(level, 3), high = Math.Max(0, level - 3);
        if (g.Type != "weapon") return stat <= 1 ? low + high * 3 : 0;
        string grade = g.Grade.StartsWith("s") ? "s" : g.Grade;
        float per;
        if (stat == 2)
        {
            bool bow = g.Weapon is "bow" or "crossbow";
            per = grade switch
            {
                "s" => bow ? 10 : g.TwoHand ? 6 : 5,
                "a" => bow ? 8 : g.TwoHand ? 5 : 4,
                "b" or "c" => bow ? 6 : g.TwoHand ? 4 : 3,
                _ => bow ? 4 : g.TwoHand ? 3 : 2,
            };
        }
        else if (stat == 3) per = grade switch { "s" => 4, "a" or "b" or "c" => 3, _ => 2 };
        else return 0;
        return per * (low + high * 2);
    }

    private static Dictionary<int, string[]>? _options;
    private static Dictionary<int, string[]> Options()
    {
        if (_options is not null) return _options;
        _options = new();
        string path = Assets.Localized("icons/options.tsv");
        if (System.IO.File.Exists(path))
            foreach (var line in System.IO.File.ReadLines(path))
            {
                var p = line.Split('\t');
                if (p.Length >= 2 && int.TryParse(p[0], out int id)) _options[id] = p[1..];
            }
        return _options;
    }

    private void RefreshSoon(string window)
    {
        var t = GetTree().CreateTimer(0.4);
        t.Timeout += () => { if (_windows.TryGetValue(window, out var w) && w.Visible) Fill(window, w); };
    }

    /// <summary>The character in what it wears, between the two columns of the paper doll (as in the client).</summary>
    private Control Portrait(int height = 340)
    {
        var box = new SubViewportContainer { CustomMinimumSize = new Vector2(200, height), Stretch = true };
        var vp = new SubViewport { OwnWorld3D = true, TransparentBg = true, Size = new Vector2I(200, height), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        box.AddChild(vp);
        vp.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-30, 30, 0) });
        vp.AddChild(new WorldEnvironment { Environment = new Godot.Environment { AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Colors.White, AmbientLightEnergy = 0.6f, BackgroundMode = Godot.Environment.BGMode.ClearColor } });
        var cam = new Camera3D { Position = new Vector3(0, 1.5f, 9.5f), Fov = 30 };
        vp.AddChild(cam);
        cam.LookAt(new Vector3(0, 1.45f, 0));
        if (_meFile.Length > 0)
        {
            var worn = _world.Inventory.Values.Where(i => i.Equipped).Select(i => i.Item).ToList();
            string body = System.IO.Path.GetFileNameWithoutExtension(_meFile);
            NpcModels.GetFile(_meFile, scene =>
            {
                if (scene is null || !GodotObject.IsInstanceValid(vp)) return;
                var model = scene.Instantiate<Node3D>();
                model.Rotation = new Vector3(0, Mathf.Pi / 2, 0);   // face the camera
                vp.AddChild(model);
                PlayerLook.Apply(model, body, worn, MyLook(), MyWeaponEnchant());
                var anim = new ModelAnimator(model);
                anim.SetStance(PlayerLook.Stance(worn));
                anim.Update(false, false, false);
            });
        }
        return box;
    }

    private static string Short(long n) => n >= 1_000_000 ? $"{n / 1_000_000}м" : n >= 10_000 ? $"{n / 1000}к" : n.ToString();

    // ------------------------------------------------------------------ actions and skills
    private void FillActions(L2Window w)
    {
        _actionCategories ??= LoadTable("actions.tsv", 3);
        _actionNames ??= LoadTable("actions.tsv", 1);
        foreach (var (cat, title) in new[] { ("1", "Общий"), ("2", "Группа"), ("3", "Общение") })
        {
            w.Body.AddChild(L2Ui.Header(title));
            var grid = new GridContainer { Columns = 8 };   // all actions without scrolling: 8 per row
            grid.AddThemeConstantOverride("h_separation", 2);
            grid.AddThemeConstantOverride("v_separation", 2);
            w.Body.AddChild(grid);
            foreach (var (id, c) in _actionCategories.Where(kv => kv.Value == cat).OrderBy(kv => kv.Key))
            {
                int action = id;
                grid.AddChild(L2Ui.Slot(ActionIcon(id), "", () => DoAction(action), 36, _actionNames.GetValueOrDefault(id, ""), new ShortcutDrag { Type = 3, Id = id }));
            }
        }
    }

    private int _learnShown, _learnTabShown, _skillTab, _learnPick = -1;

    // ------------------------------------------------------------------ quests, clan, map, macros, mail
    private int _questOpen;

    /// <summary>Quests in progress as the client lists them; a tap opens the quest: its step, description, items to
    /// get, levels, start NPC (client QuestName tables of the chosen language) and the button that shows the
    /// destination on the map and the radar over my head.</summary>
    private static Dictionary<int, string>? _questTitles;

    private void FillQuests(L2Window w)
    {
        // as in the client: only quests it has a name for; the server's service quests (255 tutorial, 41 guide_mission
        // of the newbie guide) have none and stay hidden
        _questTitles ??= LoadTable("questnames.tsv", 1);
        var shown = _world.Quests.Where(qs => QuestData.Step(qs.Item1, qs.Item2)?.Name is { Length: > 0 } || _questTitles.ContainsKey(qs.Item1)).ToList();
        w.Body.AddChild(L2Ui.Label($"{Lang.T("Принятый квест")} ({shown.Count}/40)", L2Ui.Font, L2Ui.Gold));
        w.Body.AddChild(L2Ui.Divider());
        if (shown.Count == 0) w.Body.AddChild(L2Ui.Label("Нет принятых квестов.", L2Ui.Font, L2Ui.Dim));
        foreach (var (quest, state) in shown)
        {
            var step = QuestData.Step(quest, state);
            string title = step?.Name is { Length: > 0 } n ? n : _questTitles.GetValueOrDefault(quest, $"{Lang.T("Квест")} {quest}");
            bool open = _questOpen == quest;
            bool active = _activeQuest == quest;
            var head = new Button { Text = (open ? "▼ " : "► ") + title + (active ? "  ◆" : ""), Flat = true, Alignment = HorizontalAlignment.Left, CustomMinimumSize = new Vector2(250, 24) };
            head.AddThemeColorOverride("font_color", active ? L2Ui.Gold : L2Ui.Text);
            int q = quest;
            // opening a quest turns its radar on, folding it turns the radar off (as in the client)
            head.Pressed += () => { _questOpen = _questOpen == q ? 0 : q; _activeQuest = _questOpen; Fill("Квест", w); };   // the opened quest gets the radar, as in the client
            w.Body.AddChild(head);
            if (!open) continue;
            if (step is null)
            {
                // a quest the client's tables have no steps for (the server's own or a new one): say so, not an empty page
                w.Body.AddChild(L2Ui.Label(Lang.T("Описание этого квеста в клиенте отсутствует."), L2Ui.Small, L2Ui.Dim).With(l => { l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(250, 0); }));
                continue;
            }
            var box = new VBoxContainer();
            box.AddThemeConstantOverride("separation", 3);
            w.Body.AddChild(box);
            box.AddChild(L2Ui.Label(step.StepName, L2Ui.Font, L2Ui.Gold));
            box.AddChild(L2Ui.Label(step.Description, L2Ui.Small, L2Ui.Text).With(l => { l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(250, 0); }));
            if (step.Items.Count > 0)
            {
                box.AddChild(L2Ui.Label(Lang.T("Нужно добыть:"), L2Ui.Small, L2Ui.Gold));
                foreach (var (item, count) in step.Items)
                {
                    var row = new HBoxContainer();
                    row.AddChild(new TextureRect { Texture = ItemIcon(item), CustomMinimumSize = new Vector2(20, 20), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered });
                    long have = _world.Inventory.Values.Where(v => v.Item == item).Sum(v => v.Count);
                    row.AddChild(L2Ui.Label($" {L2Net.Names.Item(item)}  {have}{(count > 0 ? "/" + count : "")}", L2Ui.Small, L2Ui.Text));
                    box.AddChild(row);
                }
            }
            // what the quest requires and gives: the client's own tables (QuestName: restrictions, rewards)
            var info = QuestData.Step(quest, -1) ?? step;
            if (info.Restrictions.Length > 0) box.AddChild(L2Ui.Label($"{Lang.T("Требования")}: {info.Restrictions}", L2Ui.Small, L2Ui.Dim).With(l => { l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(250, 0); }));
            var rewards = info.Rewards.Count > 0 ? info.Rewards : step.Rewards;
            if (rewards.Count > 0)
            {
                box.AddChild(L2Ui.Label(Lang.T("Награда:"), L2Ui.Small, L2Ui.Gold));
                foreach (var (item, count) in rewards)
                {
                    var row = new HBoxContainer();
                    if (item == 15623 || item == 15624)   // the client's pseudo items for experience and skill points
                        row.AddChild(L2Ui.Label($" {Lang.T(item == 15623 ? "Опыт" : "Очки умений")}: {count:N0}", L2Ui.Small, L2Ui.Text));
                    else
                    {
                        row.AddChild(new TextureRect { Texture = ItemIcon(item), CustomMinimumSize = new Vector2(20, 20), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered });
                        row.AddChild(L2Ui.Label($" {L2Net.Names.Item(item)}  {count:N0}", L2Ui.Small, L2Ui.Text));
                    }
                    box.AddChild(row);
                }
            }
            box.AddChild(L2Ui.Label($"{Lang.T("Рекомендуемый уровень")}: {step.LevelMin}{(step.LevelMax > 0 ? " - " + step.LevelMax : "")}", L2Ui.Small, L2Ui.Dim));
            if (step.Npc > 0) box.AddChild(L2Ui.Label($"{Lang.T("Начальный NPC")}: {L2Net.Names.Npc(step.Npc + 1000000)}", L2Ui.Small, L2Ui.Dim));
            // the pointer button (smaller) and, next to it, giving the quest up
            var buttons = new HBoxContainer();
            buttons.AddThemeConstantOverride("separation", 6);
            buttons.AddChild(L2Ui.Button(active ? "Скрыть указатель" : "Показать на карте", () =>
            {
                _activeQuest = active ? 0 : q;
                if (!active) OpenQuestMap();
                Fill("Квест", w);
            }, 128).With(b => b.AddThemeFontSizeOverride("font_size", L2Ui.Small)));
            buttons.AddChild(L2Ui.Button("Удалить квест", () =>
            {
                if (_activeQuest == q) _activeQuest = 0;
                Safe(() => _client!.DestroyQuest(q));
                RefreshSoon("Квест");
            }, 110).With(b => b.AddThemeFontSizeOverride("font_size", L2Ui.Small)));
            box.AddChild(buttons);
            if (step.Items.Count > 0)
            {
                bool counterOn = _counterShown.Contains(q) && !_counterHidden.Contains(q);
                box.AddChild(L2Ui.Button(counterOn ? "Скрыть счетчик" : "Показать счетчик", () =>
                {
                    if (counterOn) { _counterShown.Remove(q); _counterHidden.Add(q); }
                    else { _counterShown.Add(q); _counterHidden.Remove(q); }
                    _counterSig = "";
                    Fill("Квест", w);
                }, 128).With(b => b.AddThemeFontSizeOverride("font_size", L2Ui.Small)));
            }
        }
    }

    /// <summary>The quest whose destination the radar and the map show (0: none).</summary>
    private int _activeQuest;

    /// <summary>Destination of the active quest's current step (its map pin, else the start NPC), L2 units.</summary>
    private (double X, double Y, double Z)? QuestTarget()
    {
        if (_activeQuest == 0) return null;
        int state = _world.Quests.FirstOrDefault(q => q.Quest == _activeQuest).State;
        if (!_world.Quests.Any(q => q.Quest == _activeQuest)) { _activeQuest = 0; return null; }
        var step = QuestData.Step(_activeQuest, state);
        if (step is null) return null;
        if (step.X != 0 || step.Y != 0) return (step.X, step.Y, step.Z);
        if (step.NpcX != 0 || step.NpcY != 0) return (step.NpcX, step.NpcY, step.NpcZ);
        return null;
    }

    /// <summary>The map window centred on the active quest's destination.</summary>
    private void OpenQuestMap()
    {
        if (!_windows.TryGetValue("Карта", out var mw) || !mw.Visible) OpenWindow("Карта");
        if (_bigMap is not null && QuestTarget() is { } t) { _bigMap.Center = (t.X, t.Y); _bigMap.QueueRedraw(); }
    }

    private string _clanSelected = "";
    private int _clanTab;          // 0 members, 1 ranks, 2 crest
    private int _clanUnit;         // unit shown on the members tab
    private int _clanGrade = 1;    // rank edited on the ranks tab

    private static readonly (int Unit, string Name)[] ClanUnits =
    {
        (0, "Основной клан"), (-1, "Академия"), (100, "Королевская стража 1"), (200, "Королевская стража 2"),
        (1001, "Орден рыцарей 1"), (1002, "Орден рыцарей 2"), (2001, "Орден рыцарей 3"), (2002, "Орден рыцарей 4"),
    };

    // clan privileges of a rank (bits of ManagePledgePower / RequestPledgePower)
    private static readonly (int Bit, string Name)[] ClanRights =
    {
        (2, "Приём в клан"), (4, "Титулы"), (8, "Склад клана"), (16, "Управление рангами"), (32, "Войны клана"),
        (64, "Исключение"), (128, "Герб"), (256, "Академия"), (512, "Слава отрядов"), (1024, "Дирижабль"),
        (2048, "КХ: двери"), (4096, "КХ: прочее"), (8192, "КХ: аукцион"), (16384, "КХ: изгнание"), (32768, "КХ: функции"),
        (65536, "Замок: двери"), (131072, "Замок: манор"), (262144, "Замок: осада"), (524288, "Замок: функции"),
        (1048576, "Замок: изгнание"), (2097152, "Замок: налоги"), (4194304, "Замок: наёмники"), (8388608, "Замок: настройка"),
    };

    /// <summary>The clan window as in the client: members by unit (main, academy, guards, knights) with the
    /// management of the selected member (rank, move, dismiss), the ranks with their privileges, the crests.</summary>
    private void FillClan(L2Window w)
    {
        if (_world.PledgeName.Length == 0)
        {
            w.Body.AddChild(L2Ui.Label("Вы не состоите в клане.", L2Ui.Font, L2Ui.Dim));
            w.Body.AddChild(L2Ui.Button("Обновить", () => Safe(() => _client!.PledgeMemberList()), 120));
            return;
        }
        w.Body.AddChild(L2Ui.Pairs(new[] { ("Клан", _world.PledgeName), ("Ур.", _world.PledgeLevel.ToString()), ("Глава", _world.PledgeLeader), ("", "") }));
        var tabs = new HBoxContainer();
        tabs.AddThemeConstantOverride("separation", 4);
        w.Body.AddChild(tabs);
        string[] names = { "Состав", "Ранги", "Герб" };
        for (int t = 0; t < names.Length; t++)
        {
            int k = t;
            var b = L2Ui.Button(names[t], () =>
            {
                _clanTab = k;
                if (k == 1) Safe(() => { _client!.PledgeGradeList(); _client!.PledgeGradePower(_clanGrade); });
                Fill("Клан", w);
            }, 110);
            if (_clanTab == t) b.Modulate = L2Ui.Gold;
            tabs.AddChild(b);
        }
        w.Body.AddChild(L2Ui.Divider());
        if (_clanTab == 1) { FillClanRanks(w); return; }
        if (_clanTab == 2) { FillClanCrest(w); return; }

        // members of the chosen unit
        var unitRow = new HBoxContainer();
        w.Body.AddChild(unitRow);
        var unitPick = new OptionButton { CustomMinimumSize = new Vector2(220, 24) };
        var units = ClanUnits.Where(u => u.Unit == 0 || _world.PledgeUnits.ContainsKey(u.Unit)).ToList();
        foreach (var u in units) unitPick.AddItem(_world.PledgeUnits.TryGetValue(u.Unit, out var ui) && ui.Name.Length > 0 && u.Unit != 0 ? $"{Lang.T(u.Name)}: {ui.Name}" : Lang.T(u.Name));
        unitPick.Selected = Math.Max(0, units.FindIndex(u => u.Unit == _clanUnit));
        unitPick.ItemSelected += idx => { _clanUnit = units[(int)idx].Unit; Fill("Клан", w); };
        unitRow.AddChild(unitPick);
        var members = _world.PledgeUnits.TryGetValue(_clanUnit, out var unit) ? unit.Members : _world.PledgeMembers;
        int online = members.Count(m => m.Online);
        unitRow.AddChild(L2Ui.Label($"  {online}/{members.Count}", L2Ui.Font, L2Ui.Gold));
        var grid = new GridContainer { Columns = 4 };
        grid.AddThemeConstantOverride("h_separation", 8);
        w.Body.AddChild(grid);
        foreach (var h in new[] { "Имя", "Ур.", "Класс", "Статус" }) grid.AddChild(L2Ui.Header(h));
        foreach (var m in members.OrderByDescending(m => m.Online).ThenByDescending(m => m.Level))
        {
            bool sel = m.Name == _clanSelected;
            var color = sel ? L2Ui.Gold : m.Online ? L2Ui.Text : L2Ui.Dim;
            string nm = m.Name;
            var name = new Button { Text = m.Name, Flat = true, Alignment = HorizontalAlignment.Left, CustomMinimumSize = new Vector2(120, 20) };
            name.AddThemeColorOverride("font_color", color);
            if (sel)
            {
                // the chosen member is marked with a background, not only a colour
                var mark = new StyleBoxFlat { BgColor = new Color(1f, 0.85f, 0.25f, 0.28f) };
                foreach (var state in new[] { "normal", "hover", "pressed", "focus" }) name.AddThemeStyleboxOverride(state, mark);
            }
            name.Pressed += () => { _clanSelected = nm; Fill("Клан", w); };
            grid.AddChild(name);
            grid.AddChild(L2Ui.Label(m.Level.ToString(), L2Ui.Font, color));
            grid.AddChild(L2Ui.Label(ClassName(m.Class), L2Ui.Small, color));
            grid.AddChild(L2Ui.Label(m.Online ? "в игре" : "нет", L2Ui.Small, m.Online ? new Color(0.5f, 1, 0.5f) : L2Ui.Dim));
        }
        w.Body.AddChild(L2Ui.Divider());
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 4);
        w.Body.AddChild(row);
        row.AddChild(L2Ui.Button("Пригласить", () =>
        {
            int target = _world.Me.Target;
            if (target == 0 || !_world.Objects.TryGetValue(target, out var t) || t.Kind != ObjectKind.Player) { ShowNotice(Lang.T("Выберите игрока, чтобы пригласить его в клан.")); return; }
            int u = _clanUnit;
            Safe(() => _client!.Send(new L2Net.PacketWriter(0x26).D(target).D(u).ToArray()));
        }, 90));
        row.AddChild(L2Ui.Button("Пати", () =>
        {
            if (_clanSelected.Length == 0) { ShowNotice(Lang.T("Выберите члена клана.")); return; }
            string who = _clanSelected;
            World.DebugLog?.Invoke($"party: invite sent to {who}");
            Safe(() => _client!.InviteParty(who));
            ShowNotice($"{Lang.T("Приглашение в группу")}: {who}");
        }, 56));
        row.AddChild(L2Ui.Button("Выгнать", () =>
        {
            if (_clanSelected.Length == 0) { ShowNotice(Lang.T("Выберите члена клана.")); return; }
            string who = _clanSelected;
            Safe(() => _client!.OustPledge(who));
        }, 76));
        row.AddChild(L2Ui.Button("Покинуть клан", () => Safe(() => _client!.LeavePledge()), 100));
        row.AddChild(L2Ui.Button("Обновить", () => Safe(() => _client!.PledgeMemberList()), 76));
        if (_clanSelected.Length == 0) return;
        // the selected member: rank and unit
        var manage = new HBoxContainer();
        manage.AddThemeConstantOverride("separation", 4);
        w.Body.AddChild(manage);
        manage.AddChild(L2Ui.Label(_clanSelected, L2Ui.Font, L2Ui.Gold).With(l => l.CustomMinimumSize = new Vector2(100, 0)));
        var rank = new OptionButton { CustomMinimumSize = new Vector2(90, 24) };
        rank.AddItem(Lang.T("Ранг..."));
        for (int r = 1; r <= 9; r++) rank.AddItem($"{Lang.T("Ранг")} {r}");
        string selName = _clanSelected;
        rank.ItemSelected += idx => { if (idx > 0) { int g = (int)idx; Safe(() => _client!.PledgeSetMemberGrade(selName, g)); } };
        manage.AddChild(rank);
        var move = new OptionButton { CustomMinimumSize = new Vector2(170, 24) };
        move.AddItem(Lang.T("Перевести в..."));
        foreach (var u in ClanUnits) move.AddItem(Lang.T(u.Name));
        move.ItemSelected += idx => { if (idx > 0) { int u = ClanUnits[(int)idx - 1].Unit; Safe(() => _client!.PledgeMoveMember(selName, u)); } };
        manage.AddChild(move);
        w.Body.AddChild(L2Ui.Label("Академию, стражу и ордена рыцарей создаёт Великий Мастер (NPC) — так требует сервер.", L2Ui.Small, L2Ui.Dim).With(l => { l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(390, 0); }));
    }

    /// <summary>Ranks 1-9: members per rank, the privileges of the chosen rank (checkboxes), saved to the server.</summary>
    private void FillClanRanks(L2Window w)
    {
        var row = new HBoxContainer();
        w.Body.AddChild(row);
        var pick = new OptionButton { CustomMinimumSize = new Vector2(160, 24) };
        for (int r = 1; r <= 9; r++) pick.AddItem($"{Lang.T("Ранг")} {r}  ({_world.PledgeGrades.GetValueOrDefault(r)})");
        pick.Selected = _clanGrade - 1;
        pick.ItemSelected += idx => { _clanGrade = (int)idx + 1; int g = _clanGrade; Safe(() => _client!.PledgeGradePower(g)); Fill("Клан", w); };
        row.AddChild(pick);
        int privileges = _world.PledgeGradePrivileges.GetValueOrDefault(_clanGrade);
        var grid = new GridContainer { Columns = 2 };
        w.Body.AddChild(grid);
        var boxes = new List<(CheckBox Box, int Bit)>();
        foreach (var (bit, name) in ClanRights)
        {
            var c = new CheckBox { Text = Lang.T(name), ButtonPressed = (privileges & bit) != 0 };
            grid.AddChild(c);
            boxes.Add((c, bit));
        }
        w.Body.AddChild(L2Ui.Button("Сохранить права", () =>
        {
            int value = boxes.Where(b => b.Box.ButtonPressed).Sum(b => b.Bit);
            int g = _clanGrade;
            Safe(() => { _client!.PledgeSetGradePower(g, value); _client!.PledgeGradePower(g); });
        }, 160));
    }

    /// <summary>Crests from a picture file: 16x12 for the clan, 8x12 for the alliance (the client's sizes).</summary>
    private void FillClanCrest(L2Window w)
    {
        w.Body.AddChild(L2Ui.Label("Выберите картинку: она будет уменьшена до размера герба (клан 16x12, альянс 8x12).", L2Ui.Small, L2Ui.Dim).With(l => { l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(390, 0); }));
        w.Body.AddChild(L2Ui.Button("Герб клана из файла", () => PickCrest(false), 200));
        w.Body.AddChild(L2Ui.Button("Герб альянса из файла", () => PickCrest(true), 200));
    }

    private void PickCrest(bool alliance)
    {
        var filters = new[] { "*.png, *.jpg, *.jpeg, *.bmp, *.webp ; " + Lang.T("Картинки") };
        DisplayServer.FileDialogShow(Lang.T(alliance ? "Герб альянса" : "Герб клана"), "", "", false, DisplayServer.FileDialogMode.OpenFile, filters,
            Callable.From((bool ok, string[] paths, long _) =>
            {
                if (!ok || paths.Length == 0) return;
                var dds = Crest.FromFile(paths[0], alliance ? 8 : 16, 12);
                if (dds is null) { ShowNotice(Lang.T("Не удалось прочитать картинку.")); return; }
                Safe(() => { if (alliance) _client!.SetAllyCrest(dds); else _client!.SetPledgeCrest(dds); });
                ShowNotice(Lang.T("Герб отправлен на сервер."));
            }));
    }

    private int _augItem, _augStone, _augGem, _augShown = -1;
    private bool _augRemove;

    /// <summary>The augmentation window: the weapon, a life stone, the gemstones the server asks for, then Augment;
    /// the second tab takes an augmentation off. Each step is confirmed by the server (ExPut...ForVariation).</summary>
    private void FillAugment(L2Window w)
    {
        var a = _world.Augment;
        var tabs = new HBoxContainer();
        tabs.AddThemeConstantOverride("separation", 4);
        w.Body.AddChild(tabs);
        var make = L2Ui.Button("Аугментация", () => { _augRemove = false; ResetAugment(); Fill("Аугментация", w); }, 120);
        var remove = L2Ui.Button("Снять", () => { _augRemove = true; ResetAugment(); Fill("Аугментация", w); }, 120);
        (_augRemove ? remove : make).Modulate = L2Ui.Gold;
        tabs.AddChild(make);
        tabs.AddChild(remove);
        w.Body.AddChild(L2Ui.Divider());
        // items of the inventory: weapons (Type2 0), life stones, the gemstones
        var rows = _world.ItemRows.Where(kv => _world.Inventory.ContainsKey(kv.Key)).ToList();
        long L(Dictionary<string, object> r, string k) => L2Net.Protocol.AsLong(r.GetValueOrDefault(k)) ?? 0;
        bool augmented(Dictionary<string, object> r) => L(r, "Augment 1") != 0 || L(r, "Augment 2") != 0;
        var weapons = rows.Where(kv => L(kv.Value, "Type2") == 0 && (_augRemove ? augmented(kv.Value) : !augmented(kv.Value))).ToList();
        var stones = rows.Where(kv => { string n = Names.Item(_world.Inventory[kv.Key].Item); return n.Contains("Камень Жизни", StringComparison.OrdinalIgnoreCase) || n.Contains("Life Stone", StringComparison.OrdinalIgnoreCase); }).ToList();
        void Pick(string title, List<KeyValuePair<int, Dictionary<string, object>>> list, int selected, Action<int> choose)
        {
            w.Body.AddChild(L2Ui.Label(title, L2Ui.Font, L2Ui.Gold));
            var grid = new GridContainer { Columns = 7 };
            w.Body.AddChild(grid);
            if (list.Count == 0) w.Body.AddChild(L2Ui.Label("Нет подходящих предметов.", L2Ui.Small, L2Ui.Dim));
            foreach (var (oid, _) in list)
            {
                int o = oid;
                var it = _world.Inventory[oid];
                var b = new TextureButton { TextureNormal = ItemIcon(it.Item), IgnoreTextureSize = true, StretchMode = TextureButton.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = new Vector2(36, 36), TooltipText = Names.Item(it.Item) };
                if (o == selected) b.Modulate = new Color(1.5f, 1.3f, 0.6f);
                b.Pressed += () => choose(o);
                grid.AddChild(b);
            }
            if (selected != 0 && _world.Inventory.TryGetValue(selected, out var sel)) w.Body.AddChild(L2Ui.Label(Names.Item(sel.Item), L2Ui.Small, L2Ui.Text));
        }
        if (_augRemove)
        {
            Pick("Предмет с аугментацией", weapons, _augItem, o => { _augItem = o; Safe(() => _client!.AugmentPutCancel(o)); Fill("Аугментация", w); });
            if (_augItem != 0 && a.CancelPrice > 0) w.Body.AddChild(L2Ui.Label($"{Lang.T("Стоимость")}: {a.CancelPrice:N0}", L2Ui.Small, L2Ui.Text));
            if (_augItem != 0)
            {
                int item = _augItem;
                w.Body.AddChild(L2Ui.Button("Снять аугментацию", () => Safe(() => _client!.AugmentCancel(item)), 180));
            }
        }
        else
        {
            Pick("Оружие", weapons, _augItem, o => { ResetAugment(); _augItem = o; Safe(() => _client!.AugmentPutItem(o)); Fill("Аугментация", w); });
            if (_augItem != 0 && a.ItemOk)
                Pick("Камень Жизни", stones, _augStone, o => { _augStone = o; _augGem = 0; int item = _augItem; Safe(() => _client!.AugmentPutStone(item, o)); Fill("Аугментация", w); });
            if (_augStone != 0 && a.GemItem != 0)
            {
                // the gemstones the life stone needs (the server tells which and how many)
                var gem = rows.FirstOrDefault(kv => _world.Inventory[kv.Key].Item == a.GemItem);
                long have = gem.Value is null ? 0 : _world.Inventory[gem.Key].Count;
                w.Body.AddChild(L2Ui.Label($"{Lang.T("Самоцветы")}: {Names.Item(a.GemItem)}  {have}/{a.GemCount}", L2Ui.Small, have >= a.GemCount ? L2Ui.Text : new Color(1, 0.5f, 0.4f)));
                if (gem.Value is not null && !a.GemsOk)
                {
                    int item = _augItem, stone = _augStone, g = gem.Key;
                    long count = a.GemCount;
                    _augGem = g;
                    w.Body.AddChild(L2Ui.Button("Вставить самоцветы", () => Safe(() => _client!.AugmentPutGems(item, stone, g, count)), 170));
                }
            }
            if (a.GemsOk && _augGem != 0)
            {
                int item = _augItem, stone = _augStone, g = _augGem;
                long count = a.GemCount;
                w.Body.AddChild(L2Ui.Button("Аугментировать", () => Safe(() => _client!.AugmentMake(item, stone, g, count)), 170));
            }
        }
        if (a.Result != 0)
            w.Body.AddChild(L2Ui.Label(a.Result switch { 1 => Lang.T("Аугментация прошла успешно."), 2 => Lang.T("Аугментация снята."), _ => Lang.T("Не получилось.") }, L2Ui.Font, a.Result > 0 ? L2Ui.Gold : new Color(1, 0.5f, 0.4f)));
    }

    private void ResetAugment()
    {
        _augItem = _augStone = _augGem = 0;
        lock (_world.Sync) _world.Augment = default;
    }

    private string _friendSelected = "";

    /// <summary>Friends: the list (tap selects), add by name or target, delete the selected one.</summary>
    private void FillFriends(L2Window w)
    {
        int on = _world.Friends.Values.Count(f => f.Online);
        w.Body.AddChild(L2Ui.Label($"{Lang.T("Друзья")} ({on}/{_world.Friends.Count})", L2Ui.Font, L2Ui.Gold));
        w.Body.AddChild(L2Ui.Divider());
        // my other windows: their characters are shown here as online (a window is not always in the server's friend list), and can be picked
        // for the Party button
        var own = OwnWindows?.Invoke() ?? new List<string>();
        if (own.Count > 0)
        {
            w.Body.AddChild(L2Ui.Header(Lang.T("Мои окна")));
            foreach (var ownName in own)
            {
                string ownN = ownName;
                bool osel = ownN == _friendSelected;
                var oline = new HBoxContainer();
                oline.AddThemeConstantOverride("separation", 6);
                var ob = new Button { Text = ownN, Flat = true, Alignment = HorizontalAlignment.Left, CustomMinimumSize = new Vector2(150, 22) };
                var oc = osel ? L2Ui.Gold : new Color(0.55f, 1f, 0.55f);
                foreach (var key in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_focus_color", "font_hover_pressed_color" }) ob.AddThemeColorOverride(key, oc);
                if (osel)
                {
                    var omark = new StyleBoxFlat { BgColor = new Color(1f, 0.85f, 0.25f, 0.28f) };
                    foreach (var state in new[] { "normal", "hover", "pressed", "focus" }) ob.AddThemeStyleboxOverride(state, omark);
                }
                ob.Pressed += () => { _friendSelected = ownN; Fill("Друзья", w); };
                oline.AddChild(ob);
                oline.AddChild(L2Ui.Label(Lang.T("в игре"), L2Ui.Small, new Color(0.45f, 1f, 0.45f)).With(l => l.CustomMinimumSize = new Vector2(70, 0)));
                w.Body.AddChild(oline);
            }
            w.Body.AddChild(L2Ui.Header(Lang.T("Друзья")));
        }
        if (_world.Friends.Count == 0) w.Body.AddChild(L2Ui.Label("Список друзей пуст.", L2Ui.Font, L2Ui.Dim));
        foreach (var (name, f) in _world.Friends.OrderByDescending(kv => kv.Value.Online))
        {
            string nm = name;
            bool sel = nm == _friendSelected;
            // a line per friend: the name (a button) and a status word; online in green, offline dim; the chosen one has a background
            var line = new HBoxContainer();
            line.AddThemeConstantOverride("separation", 6);
            var b = new Button { Text = name, Flat = true, Alignment = HorizontalAlignment.Left, CustomMinimumSize = new Vector2(150, 22) };
            var nameColor = sel ? L2Ui.Gold : f.Online ? new Color(0.55f, 1f, 0.55f) : L2Ui.Dim;
            foreach (var key in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_focus_color", "font_hover_pressed_color" }) b.AddThemeColorOverride(key, nameColor);
            if (sel)
            {
                var mark = new StyleBoxFlat { BgColor = new Color(1f, 0.85f, 0.25f, 0.28f) };
                foreach (var state in new[] { "normal", "hover", "pressed", "focus" }) b.AddThemeStyleboxOverride(state, mark);
            }
            b.Pressed += () => { _friendSelected = nm; Fill("Друзья", w); };
            line.AddChild(b);
            line.AddChild(L2Ui.Label(f.Online ? Lang.T("в игре") : Lang.T("не в сети"), L2Ui.Small, f.Online ? new Color(0.45f, 1f, 0.45f) : L2Ui.Dim).With(l => l.CustomMinimumSize = new Vector2(70, 0)));
            w.Body.AddChild(line);
        }
        w.Body.AddChild(L2Ui.Divider());
        var edit = new LineEdit { PlaceholderText = Lang.T("Имя персонажа"), CustomMinimumSize = new Vector2(190, 26), SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin };
        w.Body.AddChild(edit);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 4);
        w.Body.AddChild(row);
        row.AddChild(L2Ui.Button("Добавить", () =>
        {
            string name = edit.Text.Trim();
            if (name.Length == 0 && _world.Objects.TryGetValue(_world.Me.Target, out var t) && t.Kind == ObjectKind.Player) name = t.Name;
            if (name.Length == 0) { ShowNotice(Lang.T("Введите имя или выберите игрока.")); return; }
            Safe(() => _client!.InviteFriend(name));
        }, 64));
        row.AddChild(L2Ui.Button("Пати", () =>
        {
            if (_friendSelected.Length == 0) { ShowNotice(Lang.T("Выберите друга в списке.")); return; }
            string who = _friendSelected;
            World.DebugLog?.Invoke($"party: invite sent to {who}");
            Safe(() => _client!.InviteParty(who));
            ShowNotice($"{Lang.T("Приглашение в группу")}: {who}");
        }, 46));
        row.AddChild(L2Ui.Button("Удалить", () =>
        {
            if (_friendSelected.Length == 0) { ShowNotice(Lang.T("Выберите друга в списке.")); return; }
            string who = _friendSelected;
            _friendSelected = "";
            Safe(() => _client!.DeleteFriend(who));
        }, 64));
        row.AddChild(L2Ui.Button("Обновить", () => Safe(() => _client!.FriendList()), 90));
    }

    private double _rosterAskedAt;
    /// <summary>Set by Main: the characters of my other windows (names).</summary>
    public Func<List<string>>? OwnWindows;
    private Minimap? _bigMap;

    private void FillMap(L2Window w)
    {
        var map = new Minimap(_world) { CustomMinimumSize = new Vector2(372, 340), SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin, Units = float.TryParse(System.Environment.GetEnvironmentVariable("L2_MAPUNITS"), out var mu) ? mu : 9000, Heading = ViewYaw, Position2 = DrawnPosition, Pannable = true, MouseFilter = Control.MouseFilterEnum.Stop };
        _bigMap = map;
        w.Body.AddChild(map);
        var row = new HBoxContainer();
        w.Body.AddChild(row);
        row.AddChild(L2Ui.Button("Увеличить", () => { map.Units = Math.Max(4000, map.Units / 2); map.QueueRedraw(); }, 90));
        row.AddChild(L2Ui.Button("Уменьшить", () => { map.Units = Math.Min(128000, map.Units * 2); map.QueueRedraw(); }, 90));
        // the client's quest button: the map jumps to the active quest's destination (again: back to me)
        row.AddChild(L2Ui.Button("Квест", () =>
        {
            if (map.Center is null && QuestTarget() is { } t) map.Center = (t.X, t.Y);
            else map.Center = null;
            if (QuestTarget() is null) ShowNotice(Lang.T("Нет активного указателя квеста."));
            map.QueueRedraw();
        }, 70));
        string place = Minimap.TownAt(_world.Me.X, _world.Me.Y)?.Name ?? "";
        row.AddChild(L2Ui.Label($"  {place}  {_world.Me.X}, {_world.Me.Y}", L2Ui.Small, L2Ui.Dim).With(l => { l.ClipText = true; l.CustomMinimumSize = new Vector2(0, 0); l.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; }));
    }

    private void FillMacros(L2Window w)
    {
        w.Body.AddChild(L2Ui.Label($"Список макросов ({_world.Macros.Count}/48)", L2Ui.Font, L2Ui.Gold));
        var grid = new GridContainer { Columns = 6 };
        grid.AddThemeConstantOverride("h_separation", 2);
        w.Body.AddChild(grid);
        foreach (var (id, m) in _world.Macros.OrderBy(kv => kv.Key))
            grid.AddChild(L2Ui.Slot(null, m.Acronym, () => ShowNotice($"Макрос «{m.Name}»: выполнение макросов пока только в обычном клиенте."), 38, m.Name,
                new ShortcutDrag { Type = 4, Id = id }));
        w.Body.AddChild(L2Ui.Label("Макрос можно перетащить на панель ярлыков. Создание и правка — в обычном клиенте.", L2Ui.Small, L2Ui.Dim));
    }

    private int _mailTab;          // 0 received, 1 sent, 2 write, 3 a letter
    private int _mailShown = -1;
    private string _mailTo = "", _mailSubject = "", _mailText = "";

    /// <summary>The client's mailbox: received and sent letters, reading, a new letter to a name typed or picked from
    /// friends / the clan. Mail works in peace zones (the server answers outside them with a system message).</summary>
    private readonly Dictionary<int, long> _mailItems = new();   // attachments of the letter being written: object id, count
    private double _mailAskedAt = -1;
    private int _mailAskedVersion, _mailListsShown;

    /// <summary>Asks the server for the received letters and watches the answer (a missing or broken list is told).</summary>
    private void AskInbox()
    {
        _mailAskedAt = Time.GetTicksMsec() / 1000.0;
        lock (_world.Sync) _mailAskedVersion = _world.MailLists.Version;
        _client!.MailInbox();
    }

    /// <summary>Diagnostics of the mailbox: no list within 3 s, or a list that did not decode.</summary>
    private void WatchMail()
    {
        (string Text, int Version) lists;
        lock (_world.Sync) lists = _world.MailLists;
        if (lists.Version != _mailListsShown)
        {
            _mailListsShown = lists.Version;
            _mailAskedAt = -1;
            // a list that could not be read: one plain line, no technical details
            if (!lists.Text.EndsWith(" ok")) ShowNotice(Lang.T("Не удалось загрузить письма."));
        }
    }

    /// <summary>Letters marked with their check boxes (for "delete marked").</summary>
    private readonly HashSet<int> _mailMarked = new();
    private long _mailCod;

    private void FillMail(L2Window w)
    {
        var tabs = new HBoxContainer();
        tabs.AddThemeConstantOverride("separation", 4);
        w.Body.AddChild(tabs);
        string[] names = { "Входящие", "Отправленные", "Написать" };
        for (int i = 0; i < names.Length; i++)
        {
            int k = i;
            var b = L2Ui.Button(names[i], () =>
            {
                _mailTab = k;
                if (k == 0) Safe(() => AskInbox());
                if (k == 1) Safe(() => _client!.MailSentList());
                Fill("Почтовый ящик", w);
            }, 120);
            if (_mailTab == i || (_mailTab == 3 && i == (_world.MailOpen.Sent ? 1 : 0))) b.Modulate = L2Ui.Gold;
            tabs.AddChild(b);
        }
        w.Body.AddChild(L2Ui.Divider());
        if (_mailTab is 0 or 1)
        {
            var list = _mailTab == 0 ? _world.MailInbox : _world.MailSent;
            // one even row per letter: the other side (fixed width), the subject on one line, a clip for attachments
            var head = new HBoxContainer();
            head.AddThemeConstantOverride("separation", 4);
            // the "all" box: marks / unmarks every letter of the list
            var all = new CheckBox { ButtonPressed = list.Count > 0 && list.All(l => _mailMarked.Contains(l.Id)), FocusMode = Control.FocusModeEnum.None, TooltipText = Lang.T("Отметить все") };
            // ticks every row's box in place (rebuilding the window inside the box's own signal lost the list)
            var rowMarks = new List<CheckBox>();
            all.Toggled += on =>
            {
                if (on) foreach (var l in list) _mailMarked.Add(l.Id); else _mailMarked.Clear();
                foreach (var cb in rowMarks) cb.SetPressedNoSignal(on);
            };
            head.AddChild(all);
            head.AddChild(L2Ui.Header("Вид").With(h => h.CustomMinimumSize = new Vector2(36, 0)));
            head.AddChild(L2Ui.Header(_mailTab == 0 ? "Автор" : "Получатель").With(h => h.CustomMinimumSize = new Vector2(110, 0)));
            head.AddChild(L2Ui.Header("Тема").With(h => h.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill));
            head.AddChild(L2Ui.Header("Действие").With(h => h.CustomMinimumSize = new Vector2(52, 0)));
            w.Body.AddChild(head);
            // the letters scroll in their own field; the buttons stay below it
            var field = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, ScrollDeadzone = 12, CustomMinimumSize = new Vector2(0, 210), SizeFlagsVertical = Control.SizeFlags.ExpandFill };
            var rows = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            field.AddChild(rows);
            w.Body.AddChild(field);
            if (list.Count == 0) rows.AddChild(L2Ui.Label("Писем нет.", L2Ui.Font, L2Ui.Dim));
            foreach (var m in list)
            {
                var color = m.Unread ? L2Ui.Gold : L2Ui.Text;
                int id = m.Id;
                bool sent = _mailTab == 1;
                string OneLine(string t) => System.Text.RegularExpressions.Regex.Replace(t, @"\s+", " ").Trim();
                var rowBox = new HBoxContainer();
                rowBox.AddThemeConstantOverride("separation", 4);
                var mark = new CheckBox { ButtonPressed = _mailMarked.Contains(id), FocusMode = Control.FocusModeEnum.None };
                mark.Toggled += on => { if (on) _mailMarked.Add(id); else _mailMarked.Remove(id); };
                rowMarks.Add(mark);
                rowBox.AddChild(mark);
                var row = new Button { Flat = true, CustomMinimumSize = new Vector2(0, 24), FocusMode = Control.FocusModeEnum.None, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                var line = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
                line.SetAnchorsPreset(Control.LayoutPreset.FullRect);
                line.AddThemeConstantOverride("separation", 4);
                // the kind: a clip for attachments, a clip with a check for cash on delivery (the client's PostWnd icons)
                var info = _world.MailInfo.TryGetValue(id, out var mi) ? mi : (Days: 0, Trade: false);
                var kind = new TextureRect { CustomMinimumSize = new Vector2(36, 16), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                    Texture = m.Items ? L2Ui.Tex(info.Trade ? "postwnd_df_icon_safetytrade_accompany" : "postwnd_df_icon_accompany") : null, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
                line.AddChild(kind);
                line.AddChild(L2Ui.Label(m.Who.Trim().Length > 0 ? OneLine(m.Who) : Lang.T("Система"), L2Ui.Small, m.Who.Trim().Length > 0 ? color : L2Ui.Dim).With(l => { l.CustomMinimumSize = new Vector2(110, 0); l.ClipText = true; l.VerticalAlignment = VerticalAlignment.Center; }));
                line.AddChild(L2Ui.Label(m.Subject.Trim().Length > 0 ? OneLine(m.Subject) : "—", L2Ui.Small, color)
                    .With(l => { l.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; l.ClipText = true; l.VerticalAlignment = VerticalAlignment.Center; }));
                line.AddChild(L2Ui.Label(info.Days > 0 ? $"{info.Days} {Lang.T("дн.")}" : "—", L2Ui.Small, L2Ui.Dim).With(l => { l.CustomMinimumSize = new Vector2(52, 0); l.HorizontalAlignment = HorizontalAlignment.Right; l.VerticalAlignment = VerticalAlignment.Center; }));
                row.AddChild(line);
                row.Pressed += () =>
                {
                    _mailTab = 3;
                    L2Net.World.AttackLog?.Invoke($"{DateTime.Now:HH:mm:ss.fff} mail open request id={id} sent={sent}");
                    Safe(() => { if (sent) _client!.MailReadSent(id); else _client!.MailRead(id); });
                    Fill("Почтовый ящик", w);
                };
                rowBox.AddChild(row);
                rows.AddChild(rowBox);
            }
            var bottom = new HBoxContainer();
            bottom.AddThemeConstantOverride("separation", 6);
            w.Body.AddChild(bottom);
            bottom.AddChild(L2Ui.Button("Обновить", () => Safe(() => { if (_mailTab == 0) AskInbox(); else _client!.MailSentList(); }), 120));
            bottom.AddChild(L2Ui.Button("Удалить отмеченные", () =>
            {
                var ids = list.Where(l => _mailMarked.Contains(l.Id)).Select(l => l.Id).ToList();
                if (ids.Count == 0) { ShowNotice(Lang.T("Отметьте письма галочками.")); return; }
                bool sentList = _mailTab == 1;
                Safe(() =>
                {
                    if (sentList) { _client!.MailDeleteSent(ids); _client!.MailSentList(); }
                    else { _client!.MailDelete(ids); AskInbox(); }
                });
                _mailMarked.Clear();
            }, 170));
        }
        else if (_mailTab == 3)
        {
            var m = _world.MailOpen;
            var extra = _world.MailOpenExtra;
            w.Body.AddChild(L2Ui.Pairs(new[] { (m.Sent ? "Получатель" : "Автор", m.Who), ("Тип", Lang.T(extra.Trade ? "Почта с оплатой" : "Обычная почта")), ("Тема", m.Subject) }));
            w.Body.AddChild(L2Ui.Label("Содержание", L2Ui.Small, L2Ui.Dim));
            var textBox = new ScrollContainer { CustomMinimumSize = new Vector2(400, 90), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, ScrollDeadzone = 12 };
            var text = new Label { Text = m.Text, AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            text.AddThemeColorOverride("font_color", L2Ui.Text);
            text.AddThemeFontSizeOverride("font_size", L2Ui.Small);
            textBox.AddChild(text);
            w.Body.AddChild(textBox);
            // the attachments: eight slots, as the client's "Вложено в письмо"
            w.Body.AddChild(L2Ui.Label("Вложено в письмо", L2Ui.Small, L2Ui.Dim));
            var slots = new HBoxContainer();
            slots.AddThemeConstantOverride("separation", 2);
            for (int k = 0; k < 8; k++)
            {
                if (k < m.Items.Count)
                {
                    var (item, count) = m.Items[k];
                    slots.AddChild(L2Ui.Slot(ItemIcon(item), count > 1 ? Short(count) : "", null, 40, $"{L2Net.Names.Item(item)} x{count:N0}"));
                }
                else slots.AddChild(L2Ui.Slot(null, "", null, 40));
            }
            w.Body.AddChild(slots);
            // money of the letter: sent with it, or asked for it (cash on delivery: pay to get the attachments)
            var money = new HBoxContainer();
            money.AddChild(new TextureRect { Texture = ItemIcon(57), CustomMinimumSize = new Vector2(18, 18), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered });
            money.AddChild(L2Ui.Label($" {(extra.Trade ? Lang.T("Наложенный платёж") : Lang.T("Адена"))}: {extra.Money:N0}", L2Ui.Small, extra.Trade ? new Color(1f, 0.6f, 0.4f) : L2Ui.Gold));
            w.Body.AddChild(money);
            var buttons = new HBoxContainer();
            buttons.AddThemeConstantOverride("separation", 4);
            w.Body.AddChild(buttons);
            int id = m.Id;
            if (!m.Sent)
            {
                if (m.Items.Count > 0 || (extra.Money > 0 && !extra.Trade))
                    buttons.AddChild(L2Ui.Button(extra.Trade ? "Оплатить и получить" : "Получение", () =>
                    {
                        Safe(() => _client!.MailTakeItems(id));
                        // the letter and the list change after taking: ask both again
                        GetTree().CreateTimer(0.6).Timeout += () => Safe(() => { _client!.MailRead(id); AskInbox(); });
                        RefreshSoon("Инвентарь");
                    }, extra.Trade ? 150 : 90));
                if (extra.Trade && m.Items.Count > 0)
                    buttons.AddChild(L2Ui.Button("Возврат письма", () => { Safe(() => { _client!.MailReject(id); AskInbox(); }); _mailTab = 0; Fill("Почтовый ящик", w); }, 100));
                string who = m.Who, subject = m.Subject;
                buttons.AddChild(L2Ui.Button("Ответ", () =>
                {
                    _mailTo = who;
                    _mailSubject = subject.StartsWith("Re:") ? subject : "Re: " + subject;
                    _mailText = "";
                    _mailTab = 2;
                    Fill("Почтовый ящик", w);
                }, 90));
                buttons.AddChild(L2Ui.Button("Новый адресат", () =>
                {
                    _mailTo = ""; _mailSubject = subject; _mailText = m.Text; _mailTab = 2;
                    Fill("Почтовый ящик", w);
                }, 120));
                buttons.AddChild(L2Ui.Button("Удалить", () => { Safe(() => { _client!.MailDelete(id); AskInbox(); }); _mailTab = 0; Fill("Почтовый ящик", w); }, 90));
            }
            else
            {
                buttons.AddChild(L2Ui.Button("Отозвать", () => Safe(() => _client!.MailCancelSent(id)), 90));
                buttons.AddChild(L2Ui.Button("Удалить", () => { Safe(() => { _client!.MailDeleteSent(id); _client!.MailSentList(); }); _mailTab = 1; Fill("Почтовый ящик", w); }, 90));
            }
        }
        else
        {
            // a new letter: the recipient typed or picked from friends and the clan
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 4);
            w.Body.AddChild(row);
            row.AddChild(L2Ui.Label("Получатель", L2Ui.Font, L2Ui.Text).With(l => l.CustomMinimumSize = new Vector2(90, 0)));
            // the fields share the window's width; lists clip long names instead of widening the window
            var to = new LineEdit { Text = _mailTo, CustomMinimumSize = new Vector2(120, 28), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            to.TextChanged += t => _mailTo = t;
            row.AddChild(to);
            var pick = new OptionButton { CustomMinimumSize = new Vector2(120, 28), FitToLongestItem = false, ClipText = true };
            pick.AddItem(Lang.T("Выбрать..."));
            var who = new List<string> { "" };
            foreach (var f in _world.Friends.Keys) { pick.AddItem(Lang.T("Друг") + ": " + f); who.Add(f); }
            foreach (var c in _world.PledgeMembers.Select(m => m.Name).Where(n => n != _world.Me.Name)) { pick.AddItem(Lang.T("Клан") + ": " + c); who.Add(c); }
            pick.ItemSelected += i => { if (i > 0) { _mailTo = who[(int)i]; to.Text = _mailTo; } };
            row.AddChild(pick);
            var subjRow = new HBoxContainer();
            w.Body.AddChild(subjRow);
            subjRow.AddChild(L2Ui.Label("Тема", L2Ui.Font, L2Ui.Text).With(l => l.CustomMinimumSize = new Vector2(90, 0)));
            var subject = new LineEdit { Text = _mailSubject, CustomMinimumSize = new Vector2(120, 28), MaxLength = 128, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            subject.TextChanged += t => _mailSubject = t;
            subjRow.AddChild(subject);
            var body = new TextEdit { Text = _mailText, CustomMinimumSize = new Vector2(0, 120), WrapMode = TextEdit.LineWrappingMode.Boundary, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            body.TextChanged += () => _mailText = body.Text;
            w.Body.AddChild(body);
            // attachments: up to 8 items of the inventory (not worn, not quest items), the count for stacks
            w.Body.AddChild(L2Ui.Label($"{Lang.T("Вложение")} ({_mailItems.Count}/8)", L2Ui.Font, L2Ui.Gold));
            foreach (var (oid, count) in _mailItems.ToList())
            {
                if (!_world.Inventory.TryGetValue(oid, out var it)) { _mailItems.Remove(oid); continue; }
                var ar = new HBoxContainer();
                ar.AddChild(new TextureRect { Texture = ItemIcon(it.Item), CustomMinimumSize = new Vector2(24, 24), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered });
                ar.AddChild(L2Ui.Label($" {L2Net.Names.Item(it.Item)}{(count > 1 ? $" ×{count:N0}" : "")}", L2Ui.Small, L2Ui.Text).With(l => l.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill));
                int o = oid;
                ar.AddChild(L2Ui.Button("✕", () => { _mailItems.Remove(o); Fill("Почтовый ящик", w); }, 30));
                w.Body.AddChild(ar);
            }
            if (_mailItems.Count < 8)
            {
                var add = new OptionButton { CustomMinimumSize = new Vector2(150, 28), FitToLongestItem = false, ClipText = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                add.AddItem(Lang.T("Прикрепить предмет"));
                var choices = new List<int> { 0 };
                foreach (var (oid, it) in _world.Inventory.OrderBy(kv => L2Net.Names.Item(kv.Value.Item)))
                {
                    if (it.Equipped || _mailItems.ContainsKey(oid)) continue;
                    if (_world.ItemRows.TryGetValue(oid, out var r) && (L2Net.Protocol.AsLong(r.GetValueOrDefault("Type2")) ?? 0) == 3) continue;
                    add.AddItem($"{L2Net.Names.Item(it.Item)}{(it.Count > 1 ? $" ({it.Count:N0})" : "")}");
                    choices.Add(oid);
                }
                var countEdit = new LineEdit { PlaceholderText = Lang.T("Кол-во"), CustomMinimumSize = new Vector2(80, 28), VirtualKeyboardType = LineEdit.VirtualKeyboardTypeEnum.Number };
                add.ItemSelected += i =>
                {
                    if (i <= 0) return;
                    int oid = choices[(int)i];
                    long have = _world.Inventory.TryGetValue(oid, out var it) ? it.Count : 1;
                    long n = long.TryParse(countEdit.Text, out var c) && c > 0 ? Math.Min(c, have) : have;
                    _mailItems[oid] = n;
                    Fill("Почтовый ящик", w);
                };
                var addRow = new HBoxContainer();
                addRow.AddChild(add);
                addRow.AddChild(countEdit);
                w.Body.AddChild(addRow);
            }
            // cash on delivery (only with attachments): the receiver pays this much adena to take them
            if (_mailItems.Count > 0)
            {
                var codRow = new HBoxContainer();
                codRow.AddThemeConstantOverride("separation", 6);
                codRow.AddChild(L2Ui.Label(Lang.T("Наложенный платёж") + ":", L2Ui.Small, L2Ui.Text));
                var cod = new LineEdit { Text = _mailCod > 0 ? _mailCod.ToString() : "", PlaceholderText = "0", CustomMinimumSize = new Vector2(140, 26), VirtualKeyboardType = LineEdit.VirtualKeyboardTypeEnum.Number };
                cod.TextChanged += t => _mailCod = long.TryParse(t, out long v) && v > 0 ? v : 0;
                codRow.AddChild(cod);
                w.Body.AddChild(codRow);
            }
            var sendRow = new HBoxContainer();
            sendRow.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
            var send = L2Ui.Button("Отправить", () =>
            {
                if (_mailTo.Trim().Length == 0) { ShowNotice(Lang.T("Укажите получателя.")); return; }
                string t1 = _mailTo.Trim(), s1 = _mailSubject.Trim(), b1 = _mailText;
                var items = _mailItems.Select(kv => (kv.Key, kv.Value)).ToList();
                long cod = items.Count > 0 ? _mailCod : 0;
                Safe(() => _client!.MailSend(t1, s1, b1, items, cod));
                _mailCod = 0;
            }, 120);
            send.CustomMinimumSize = new Vector2(120, 48);   // a big target for a finger
            sendRow.AddChild(send);
            w.Body.AddChild(sendRow);
        }
    }

    // ------------------------------------------------------------------ settings
    /// <summary>Builds the options window again (after a quality profile changed the options it shows).</summary>
    private void RefillSettings()
    {
        if (_windows.TryGetValue("Настройки", out var w) && w.Visible) Fill("Настройки", w);
    }

    private void FillSettings(L2Window w)
    {
        var tabs = new TabContainer { CustomMinimumSize = new Vector2(0, 300) };
        w.Body.AddChild(tabs);

        VBoxContainer Tab(string title)
        {
            var box = new VBoxContainer();
            box.AddThemeConstantOverride("separation", 6);
            tabs.AddChild(box);
            tabs.SetTabTitle(tabs.GetTabCount() - 1, title);   // node names cannot hold "/"
            return box;
        }

        void Option(Container parent, string title, string[] items, int value, Action<int> set)
        {
            var row = new HBoxContainer();
            row.AddChild(L2Ui.Label(title, L2Ui.Font).With(l => l.CustomMinimumSize = new Vector2(170, 0)));
            var o = new OptionButton { CustomMinimumSize = new Vector2(150, 22) };
            foreach (var it in items) o.AddItem(Lang.T(it));
            o.Selected = value;
            o.ItemSelected += i => { set((int)i); GameSettings.Save(); ApplySettings(); };
            row.AddChild(o);
            parent.AddChild(row);
        }

        void Check(Container parent, string title, bool value, Action<bool> set)
        {
            var c = new CheckBox { Text = Lang.T(title), ButtonPressed = value };
            c.Toggled += on => { set(on); GameSettings.Save(); ApplySettings(); };
            parent.AddChild(c);
        }

        void Volume(Container parent, string title, float value, Action<float> set)
        {
            var row = new HBoxContainer();
            row.AddChild(L2Ui.Label(title, L2Ui.Font).With(l => l.CustomMinimumSize = new Vector2(170, 0)));
            var s = new HSlider { MinValue = 0, MaxValue = 1, Step = 0.05, Value = value, CustomMinimumSize = new Vector2(220, 20) };
            var pct = L2Ui.Label($"{value * 100:0}%", L2Ui.Small, L2Ui.Dim);
            s.ValueChanged += v => { set((float)v); pct.Text = $"{v * 100:0}%"; Audio.ApplySettings(); };
            s.DragEnded += _ => GameSettings.Save();
            row.AddChild(s);
            row.AddChild(pct);
            parent.AddChild(row);
        }

        void Slider(Container parent, string title, float value, float min, float max, Action<float> set)
        {
            var row = new HBoxContainer();
            row.AddChild(L2Ui.Label(title, L2Ui.Font).With(l => l.CustomMinimumSize = new Vector2(170, 0)));
            row.AddChild(L2Ui.Label("Мин.", L2Ui.Small, L2Ui.Dim));
            var s = new HSlider { MinValue = min, MaxValue = max, Step = 0.05, Value = value, CustomMinimumSize = new Vector2(180, 20) };
            s.DragEnded += _ => { set((float)s.Value); GameSettings.Save(); };
            row.AddChild(s);
            row.AddChild(L2Ui.Label("Макс.", L2Ui.Small, L2Ui.Dim));
            parent.AddChild(row);
        }

        var video = Tab("Видео");
        video.AddChild(L2Ui.Header("Качество графики"));
        var qualityRow = new HBoxContainer();
        qualityRow.AddChild(L2Ui.Label("Профиль", L2Ui.Font).With(l => l.CustomMinimumSize = new Vector2(170, 0)));
        var quality = new OptionButton { CustomMinimumSize = new Vector2(150, 22) };
        foreach (var it in new[] { "Низкое", "Среднее", "Высокое" }) quality.AddItem(Lang.T(it));
        quality.Selected = Math.Clamp(GameSettings.Quality, 0, 2);
        quality.ItemSelected += i =>
        {
            GameSettings.ApplyQuality((int)i);
            GameSettings.Save();
            ApplySettings();
            CallDeferred(MethodName.RefillSettings);   // the options below show the profile's values
        };
        qualityRow.AddChild(quality);
        video.AddChild(qualityRow);
        video.AddChild(L2Ui.Label("Низкое: ближние персонажи, без плащей, меньше эффектов, 30 кадров, 60 % разрешения. Низкое и Среднее подходят слабым телефонам.", L2Ui.Small, L2Ui.Dim).With(l => { l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(300, 0); }));
        video.AddChild(L2Ui.Header("Настройки радиуса обзора"));
        string[] ranges = { "Близко", "Средне", "Широко", "Очень широко" };
        Option(video, "Местность", ranges, GameSettings.TerrainRange, v => GameSettings.TerrainRange = v);
        Option(video, "Здания и объекты", ranges, GameSettings.ObjectRange, v => GameSettings.ObjectRange = v);
        Option(video, "Персонажи и NPC", new[] { "Близко (25 м)", "Средне (50 м)", "Далеко (80 м)", "Без ограничения" }, GameSettings.CreatureRange, v => GameSettings.CreatureRange = v);
        video.AddChild(L2Ui.Header("Настройки изображения"));
        Option(video, "Ограничение кадров", new[] { "30", "60", "Без ограничения" }, GameSettings.FpsLimit, v => GameSettings.FpsLimit = v);
        Option(video, "Разрешение 3D", new[] { "60 %", "75 %", "100 %" }, GameSettings.RenderScale, v => GameSettings.RenderScale = v);
        Check(video, "Тени", GameSettings.Shadows, v => GameSettings.Shadows = v);
        Option(video, "Детали эффектов", new[] { "Низко", "Средне", "Высоко" }, GameSettings.FxDetail, v => GameSettings.FxDetail = v);
        Check(video, "Скрыть плащи", GameSettings.HideCloaks, v => GameSettings.HideCloaks = v);
        Check(video, "Смена дня и ночи", GameSettings.DayNight, v => GameSettings.DayNight = v);
        Check(video, "Погода (туман, дымка)", GameSettings.Weather, v => GameSettings.Weather = v);

        var system = Tab("Звук/Система");
        system.AddChild(L2Ui.Header("Интерфейс"));
        Check(system, "Прозрачный интерфейс", GameSettings.TransparentUi, v => GameSettings.TransparentUi = v);
        system.AddChild(L2Ui.Header("Визуализация"));
        Check(system, "Скрыть вещи на земле", GameSettings.HideDrops, v => GameSettings.HideDrops = v);
        system.AddChild(L2Ui.Header("Звук"));
        // volumes act at once (the client's sound options): music, sounds, NPC voices, tutorial; the general mute
        Check(system, "Отключить звук", GameSettings.Mute, v => { GameSettings.Mute = v; Audio.ApplySettings(); });
        Volume(system, "Музыка", GameSettings.VolMusic, v => GameSettings.VolMusic = v);
        Volume(system, "Звуковые эффекты", GameSettings.VolSfx, v => GameSettings.VolSfx = v);
        Volume(system, "Голоса NPC", GameSettings.VolVoice, v => GameSettings.VolVoice = v);
        Volume(system, "Обучение (голос)", GameSettings.VolTutorial, v => GameSettings.VolTutorial = v);

        var game = Tab("Игра");
        game.AddChild(L2Ui.Header("Показать имя"));
        var names = new GridContainer { Columns = 2 };
        game.AddChild(names);
        Check(names, "Игрок", GameSettings.NameMe, v => GameSettings.NameMe = v);
        Check(names, "Монстры", GameSettings.NameMonsters, v => GameSettings.NameMonsters = v);
        Check(names, "Другие игроки", GameSettings.NamePlayers, v => GameSettings.NamePlayers = v);
        Check(names, "NPC", GameSettings.NameNpcs, v => GameSettings.NameNpcs = v);
        game.AddChild(L2Ui.Header("Панель умений"));
        Check(game, "Блокировка панели умений", GameSettings.LockBar, v => GameSettings.LockBar = v);
        game.AddChild(L2Ui.Header("Язык"));
        Option(game, "Язык", new[] { "Русский", "English" }, GameSettings.Language == "en" ? 1 : 0, v =>
        {
            GameSettings.Language = v == 1 ? "en" : "ru";
            CallDeferred(MethodName.ChangeLanguage);
        });
        game.AddChild(L2Ui.Label("Диалоги NPC сервер присылает на языке входа: они сменятся после перезахода.", L2Ui.Small, L2Ui.Dim).With(l => { l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(480, 0); }));

        var keys = Tab("Управление");
        keys.AddChild(L2Ui.Header("Сенсорное управление"));
        Slider(keys, "Размер джойстика", GameSettings.JoystickSize, 0.7f, 1.5f, v => GameSettings.JoystickSize = v);
        Slider(keys, "Скорость поворота камеры", GameSettings.CameraSpeed, 0.4f, 2.5f, v => GameSettings.CameraSpeed = v);
        keys.AddChild(L2Ui.Label("Размер джойстика применяется при следующем входе в игру.", L2Ui.Small, L2Ui.Dim));

        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        w.Body.AddChild(buttons);
        buttons.AddChild(L2Ui.Button("Принять", () => { GameSettings.Save(); ApplySettings(); w.Visible = false; }, 90));
        buttons.AddChild(L2Ui.Button("Отменить", () => { GameSettings.Load(); ApplySettings(); w.Visible = false; }, 90));
        buttons.AddChild(L2Ui.Button("Применить", () => { GameSettings.Save(); ApplySettings(); }, 90));
    }

    // ------------------------------------------------------------------ NPC dialog
    private int _dialogShown;

    /// <summary>Shows a new NpcHtmlMessage page: the client's HTML as rich text, links as bypass/link requests.</summary>
    private int _dialogNpcVoiced;

    private int _tutorialShown;

    /// <summary>A tutorial window of the server (TutorialShowHtml): the .premium menu and other voiced commands.</summary>
    private void UpdateTutorial()
    {
        (string Html, int Version) tutorial;
        lock (_world.Sync) tutorial = _world.Tutorial;
        if (tutorial.Version == _tutorialShown) return;
        _tutorialShown = tutorial.Version;
        if (!_windows.TryGetValue("Диалог", out var w))
        {
            w = new L2Window("Диалог", new Vector2(330, 400)) { Position = new Vector2(CanvasW / 2 - 165, 60) };
            _hudLayer.AddChild(w);
            _windows["Диалог"] = w;
        }
        w.Clear();
        string bb = HtmlToBbcode(tutorial.Html);
        if (bb.Length == 0) bb = Lang.T("Сервер прислал пустое окно.");
        FillHtml(w.Body, bb, 310, tutorial: true);
        w.Visible = true;
        _hudLayer.MoveChild(w, _hudLayer.GetChildCount() - 1);
    }

    private HashSet<int>? _questKnown;
    private readonly Dictionary<int, int> _questStates = new();
    // the small counter of quest items (the client's own): shown once such an item drops, grey when enough are gathered;
    // each quest's counter is switched off and on by a button in the opened quest
    private readonly HashSet<int> _counterHidden = new();
    // a quest's counter appears when one of its items DROPS in this session (the count rises above what it was), or by the button
    // in the opened quest; items already in the bag at login do not show it. The counts are only noted for the first seconds.
    private readonly HashSet<int> _counterShown = new();
    private readonly Dictionary<(int Quest, int Item), long> _counterBase = new();
    private double _counterReadyAt;
    private readonly Dictionary<(int Quest, int Item), double> _counterLowSince = new();
    private PanelContainer? _counter;
    private VBoxContainer? _counterBody;
    private string _counterSig = "";
    private double _counterAt, _itemsAskedAt;

    private void UpdateQuestCounter()
    {
        double now = Time.GetTicksMsec() / 1000.0;
        if (now - _counterAt < 0.5) return;
        _counterAt = now;
        var rows = new List<(string Quest, string Item, long Have, int Need)>();
        bool wantsItems;
        lock (_world.Sync) wantsItems = _world.Quests.Any(q => QuestData.Step(q.Quest, q.State) is { Items.Count: > 0 } && !_counterHidden.Contains(q.Quest));
        // the server sends quest items in a list of their own and not on every pickup: ask for the bag again every few seconds
        // while a quest wants items (and when the bag is opened), so the counter and the quest tab stay right
        if (wantsItems && now - _itemsAskedAt > 4) { _itemsAskedAt = now; Safe(() => _client!.RequestItemList()); }
        lock (_world.Sync)
            foreach (var (quest, state) in _world.Quests)
            {
                if (_counterHidden.Contains(quest) || QuestData.Step(quest, state) is not { Items.Count: > 0 } step) continue;
                var have = step.Items.Select(it => (Id: it.Item, Have: _world.Inventory.Values.Where(v => v.Item == it.Item).Sum(v => v.Count), Need: it.Count)).ToList();
                if (_counterReadyAt == 0 && _world.QuestsReceived) _counterReadyAt = now + 12;
                foreach (var h in have)
                {
                    var key = (quest, h.Id);
                    if (!_counterBase.TryGetValue(key, out long was)) { _counterBase[key] = h.Have; continue; }
                    if (h.Have < was)
                    {
                        // the bag is refreshed from two lists (items, then quest items): the count dips for a moment and comes back, which
                        // is not a drop. Only a low count that stays for 10 s (the item was handed in) lowers the noted count.
                        if (!_counterLowSince.TryGetValue(key, out double since)) _counterLowSince[key] = now;
                        else if (now - since > 10) { _counterBase[key] = h.Have; _counterLowSince.Remove(key); }
                        continue;
                    }
                    _counterLowSince.Remove(key);
                    if (h.Have > was && _counterReadyAt > 0 && now >= _counterReadyAt) _counterShown.Add(quest);   // an item dropped
                    _counterBase[key] = h.Have;
                }
                if (!_counterShown.Contains(quest)) continue;   // no drop yet and not asked for: no counter
                foreach (var h in have) rows.Add((step.Name, L2Net.Names.Item(h.Id), h.Have, h.Need));
            }
        string sig = string.Join("|", rows.Select(r => $"{r.Quest}/{r.Item}/{r.Have}/{r.Need}"));
        if (sig == _counterSig) return;
        _counterSig = sig;
        if (_counter is null)
        {
            _counter = new PanelContainer { Position = new Vector2(6, 176), MouseFilter = Control.MouseFilterEnum.Ignore };
            _counter.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.55f), ContentMarginLeft = 8, ContentMarginRight = 8, ContentMarginTop = 4, ContentMarginBottom = 4 });
            _counterBody = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            _counterBody.AddThemeConstantOverride("separation", 1);
            _counter.AddChild(_counterBody);
            _hudLayer.AddChild(_counter);
        }
        foreach (var c in _counterBody!.GetChildren()) { _counterBody.RemoveChild(c); c.QueueFree(); }
        _counter.Visible = rows.Count > 0;
        string last = "";
        foreach (var r in rows)
        {
            if (r.Quest != last) { last = r.Quest; _counterBody.AddChild(L2Ui.Label(r.Quest, L2Ui.Small, L2Ui.Gold)); }
            bool done = r.Need > 0 && r.Have >= r.Need;
            _counterBody.AddChild(L2Ui.Label($"  {r.Item}: {r.Have}{(r.Need > 0 ? "/" + r.Need : "")}", L2Ui.Small, done ? L2Ui.Dim : L2Ui.Text));
        }
    }

    private double _huntAskAt;
    private int _huntAsked;

    /// <summary>The monsters of the quest opened for the radar get an arrow over their heads (Creature.QuestTargets); folding the quest
    /// takes it off. The server is asked for the quest's monsters when the quest is opened and every few seconds after (kill counts).</summary>
    private void UpdateQuestArrows()
    {
        int quest = _activeQuest;
        double now = Time.GetTicksMsec() / 1000.0;
        if (quest == 0) { Creature.QuestTargets = null; _huntAsked = 0; return; }
        if (quest != _huntAsked || now - _huntAskAt > 8)
        {
            _huntAsked = quest; _huntAskAt = now;
            Safe(() => _client!.QuestNpcLog(quest));
        }
        HashSet<int>? set;
        lock (_world.Sync) set = _world.QuestHunts.GetValueOrDefault(quest);
        Creature.QuestTargets = set is { Count: > 0 } ? set : null;
    }

    /// <summary>A quest that appeared in my list (taken from an NPC): its page opens in the quest window with the pointer on, so the
    /// description, what to do and the reward are at hand at once.</summary>
    private void UpdateQuestWatch()
    {
        List<int> now;
        bool received;
        lock (_world.Sync) { now = _world.Quests.Select(q => q.Quest).ToList(); received = _world.QuestsReceived; }
        if (!received) return;
        if (_questKnown is null) { _questKnown = now.ToHashSet(); return; }
        // a quest moved to its next step: a notice with the new step (the opened quest's page changes by itself, the window refreshes)
        Dictionary<int, int> states;
        lock (_world.Sync) states = _world.Quests.GroupBy(q => q.Quest).ToDictionary(g => g.Key, g => g.First().State);
        foreach (var (quest, state) in states)
        {
            if (_questStates.TryGetValue(quest, out int before) && before != state && QuestData.Step(quest, state) is { StepName.Length: > 0 } st && st.Name.Length > 0)
            {
                ShowNotice($"{st.Name}: {st.StepName}");
                if (_windows.TryGetValue("Квест", out var qwin) && qwin.Visible) Fill("Квест", qwin);
            }
            _questStates[quest] = state;
        }
        var fresh = now.Where(q => !_questKnown.Contains(q) && (QuestData.Step(q, 0) is not null)).ToList();
        _questKnown = now.ToHashSet();
        if (fresh.Count == 0) return;
        _questOpen = _activeQuest = fresh[0];
        World.DebugLog?.Invoke($"quest taken: {fresh[0]}");
        if (_windows.TryGetValue("Квест", out var qw) && qw.Visible) Fill("Квест", qw);   // OpenWindow would close an open one
        else OpenWindow("Квест");
    }

    private void UpdateDialog()
    {
        UpdateTutorial();
        UpdateBagWatch();
        UpdateQuestWatch();
        UpdateQuestArrows();
        UpdateQuestCounter();
        (int Npc, string Html, int Version) dialog;
        lock (_world.Sync) dialog = _world.Dialog;
        if (dialog.Version == _dialogShown) return;
        _dialogShown = dialog.Version;
        if (!_windows.TryGetValue("Диалог", out var w))
        {
            w = new L2Window("Диалог", new Vector2(330, 400)) { Position = new Vector2(CanvasW / 2 - 165, 60) };
            _hudLayer.AddChild(w);
            _windows["Диалог"] = w;
        }
        // the NPC's greeting voice when its dialog opens (only once per opening, not on every page)
        if (!w.Visible || dialog.Npc != _dialogNpcVoiced)
        {
            _dialogNpcVoiced = dialog.Npc;
            int template = 0;
            lock (_world.Sync) if (_world.Objects.TryGetValue(dialog.Npc, out var no)) template = no.Template - 1000000;
            if (template > 0 && Audio.NpcGreeting(template) is { } greet && _nodes.TryGetValue(dialog.Npc, out var nn))
                Audio.Instance?.PlayAt(greet, nn.GlobalPosition, nn, Audio.Voice);
        }
        w.Clear();
        FillHtml(w.Body, HtmlToBbcode(dialog.Html), 310);
        w.Visible = true;
        _hudLayer.MoveChild(w, _hudLayer.GetChildCount() - 1);
    }

    /// <summary>Puts converted dialog HTML into a container: links become buttons of the client (one per link, as the
    /// gatekeeper list), the text between them rich text.</summary>
    private void FillHtml(Container body, string bb, float width, bool tutorial = false)
    {
        // L2 HTML <edit var="x"> / <multiedit>: values substitute $x in bypass (offline buffer, shops…).
        var edits = new Dictionary<string, LineEdit>(StringComparer.OrdinalIgnoreCase);
        string SubVars(string cmd)
        {
            foreach (var (name, edit) in edits)
            {
                string v = edit.Text.Trim();
                cmd = System.Text.RegularExpressions.Regex.Replace(cmd, @"\$" + System.Text.RegularExpressions.Regex.Escape(name) + @"\b", v, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            }
            return cmd;
        }
        void Go(string link)
        {
            // the client closes the window itself on its own "close" links ("link tutorial_close_0" of the Close window button
            // of the premium window and the tutorials): the link is still sent, the window goes
            string target = link.StartsWith("link:") ? link[5..] : "";
            if (target.StartsWith("tutorial_close", StringComparison.OrdinalIgnoreCase) || target.Equals("close", StringComparison.OrdinalIgnoreCase))
            {
                if (tutorial) Safe(() => _client!.TutorialLink(target)); else Safe(() => _client!.LinkHtml(target));
                if (_windows.TryGetValue("Диалог", out var dw)) dw.Visible = false;
                return;
            }
            if (tutorial)
            {
                if (link.StartsWith("bypass:")) Safe(() => _client!.TutorialPass(SubVars(link[7..])));
                else if (link.StartsWith("link:")) Safe(() => { _client!.TutorialLink(link[5..]); });
                return;
            }
            if (link.StartsWith("bypass:")) Safe(() => _client!.Bypass(SubVars(link[7..])));
            else if (link.StartsWith("link:")) Safe(() => _client!.LinkHtml(link[5..]));
        }
        // markers: \u0001 link \u0002 label \u0003  |  \u0006 varName \u0007  (edit field)
        var parts = System.Text.RegularExpressions.Regex.Split(bb, "(\u0001[^\u0002]*\u0002[^\u0003]*\u0003|\u0006[^\u0007]*\u0007)");
        foreach (var part in parts)
        {
            if (part.Length == 0) continue;
            if (part[0] == '\u0006')
            {
                string varName = part[1..^1].Trim();
                if (varName.Length == 0) continue;
                var edit = new LineEdit
                {
                    PlaceholderText = varName,
                    CustomMinimumSize = new Vector2(width - 10, 28),
                    SizeFlagsHorizontal = Control.SizeFlags.Fill,
                };
                edit.AddThemeFontSizeOverride("font_size", L2Ui.Font);
                body.AddChild(edit);
                edits[varName] = edit;
                continue;
            }
            if (part[0] == '\u0001')
            {
                int a = part.IndexOf('\u0002');
                string link = part[1..a], label = part[(a + 1)..^1].Trim();
                if (label.Length == 0) label = "…";
                var b = L2Ui.Button(label, () => Go(link), width - 10);
                b.CustomMinimumSize = new Vector2(width - 10, 26);
                b.Alignment = HorizontalAlignment.Left;
                b.ClipText = true;
                body.AddChild(b);
                continue;
            }
            string text = BalanceTags(part).Trim('\n', ' ');
            if (text.Length == 0) continue;
            var t = new RichTextLabel { BbcodeEnabled = true, FitContent = true, CustomMinimumSize = new Vector2(width, 0) };
            t.AddThemeColorOverride("default_color", L2Ui.Text);
            t.AddThemeFontSizeOverride("normal_font_size", L2Ui.Font);
            if (text.Contains('\u0004'))
            {
                // items of the dialog: the client's icon, then the item's name
                foreach (var seg in System.Text.RegularExpressions.Regex.Split(text, "(\u0004\\d+\u0005)"))
                {
                    if (seg.Length > 2 && seg[0] == '\u0004' && int.TryParse(seg[1..^1], out int item))
                    {
                        if (ItemIcon(item) is { } icon) t.AddImage(icon, 24, 24);
                        t.AppendText(" " + Names.Item(item));
                    }
                    else if (seg.Length > 0) t.AppendText(seg);
                }
            }
            else t.Text = text;
            body.AddChild(t);
        }
    }

    /// <summary>A piece between links may hold the closing tag of a block opened before the link ([/center],
    /// [/color]): drop closing tags without an opening one and close what stays open.</summary>
    private static string BalanceTags(string text)
    {
        var open = new Stack<string>();
        var sb = new System.Text.StringBuilder();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"\[(/?)(center|color|url)[^\]]*\]|[^\[]+|\["))
        {
            if (!m.Groups[2].Success) { sb.Append(m.Value); continue; }
            string tag = m.Groups[2].Value;
            if (m.Groups[1].Value == "/")
            {
                if (open.Count > 0 && open.Peek() == tag) { open.Pop(); sb.Append(m.Value); }
                continue;
            }
            open.Push(tag);
            sb.Append(m.Value);
        }
        while (open.Count > 0) sb.Append($"[/{open.Pop()}]");
        return sb.ToString();
    }

    /// <summary>Lineage 2 dialog HTML (font, a action="bypass -h ...", button, br, center, table) to BBCode.</summary>
    private static Dictionary<int, string>? _npcStrings, _sysStrings;

    /// <summary>Client strings of the dialog HTML: &lt;fstring&gt;id&lt;/fstring&gt; (NpcString) and &amp;$id; (SysString).</summary>
    private static string ClientStrings(string html)
    {
        _npcStrings ??= LoadTable("npcstrings.tsv", 1);
        _sysStrings ??= LoadTable("sysstrings.tsv", 1);
        html = System.Text.RegularExpressions.Regex.Replace(html, @"<fstring[^>]*>\s*(\d+)\s*</fstring>",
            m => _npcStrings.GetValueOrDefault(int.Parse(m.Groups[1].Value), m.Groups[1].Value), System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        html = System.Text.RegularExpressions.Regex.Replace(html, @"&\$(\d+);",
            m => _sysStrings.GetValueOrDefault(int.Parse(m.Groups[1].Value), ""));
        // &#<item id>; is an item of the client in dialog HTML (the drop list): its icon and name (FillHtml draws the
        // mark \u0004id\u0005); not a character code
        html = System.Text.RegularExpressions.Regex.Replace(html, @"&#(\d+);",
            m => int.TryParse(m.Groups[1].Value, out int id) && ItemIcon(id) is not null ? $"\u0004{id}\u0005" : m.Value);
        return html;
    }

    public static string HtmlToBbcode(string html)
    {
        var sb = new System.Text.StringBuilder();
        html = ClientStrings(html);
        string s = System.Text.RegularExpressions.Regex.Replace(html, @"\s+", " ");
        s = s.Replace("[", "[lb]");
        var rx = new System.Text.RegularExpressions.Regex(@"<(/?)(\w+)([^>]*)>");
        int pos = 0;
        var open = new Stack<string>();
        foreach (System.Text.RegularExpressions.Match m in rx.Matches(s))
        {
            if (m.Index < pos) continue;
            sb.Append(System.Net.WebUtility.HtmlDecode(s[pos..m.Index]));
            pos = m.Index + m.Length;
            bool close = m.Groups[1].Value == "/";
            string tag = m.Groups[2].Value.ToLowerInvariant(), attrs = m.Groups[3].Value;
            string Attr(string name)
            {
                var a = System.Text.RegularExpressions.Regex.Match(attrs, name + "\\s*=\\s*\"([^\"]*)\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!a.Success) a = System.Text.RegularExpressions.Regex.Match(attrs, name + @"\s*=\s*([^\s>]*)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                return a.Success ? a.Groups[1].Value.Trim() : "";
            }
            string Link(string action)
            {
                action = action.Trim();
                if (action.StartsWith("bypass", StringComparison.OrdinalIgnoreCase))
                    return "bypass:" + System.Text.RegularExpressions.Regex.Replace(action, @"^bypass\s+(-h\s+)?", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (action.StartsWith("link", StringComparison.OrdinalIgnoreCase)) return "link:" + action[4..].Trim();
                return "bypass:" + action;
            }
            switch (tag)
            {
                case "br" or "br1": sb.Append('\n'); break;
                case "tr" when !close: sb.Append('\n'); break;
                case "td" when !close: sb.Append("  "); break;
                case "center": sb.Append(close ? "[/center]" : "[center]"); break;
                case "font" when !close:
                    string color = Attr("color");
                    color = color.Equals("LEVEL", StringComparison.OrdinalIgnoreCase) ? "#e6c068" : color.StartsWith("#") ? color : "#" + color;
                    sb.Append($"[color={(color.Length == 7 ? color : "#e6c068")}]");
                    open.Push("[/color]");
                    break;
                case "font": if (open.Count > 0) sb.Append(open.Pop()); break;
                case "a" when !close: sb.Append($"\u0001{Link(Attr("action"))}\u0002"); break;
                case "a": sb.Append("\u0003"); break;
                case "button" when !close:
                {
                    // Offline buffer uses value="" + fore=icon.skillN (icon-only). Keep action; label from value or icon.
                    string value = Attr("value"), fore = Attr("fore"), back = Attr("back");
                    string label = value;
                    if (label.Length == 0)
                    {
                        string icon = fore.Length > 0 ? fore : back;
                        // icon.skill1234 → "1234" as hint; FillHtml can still show "…"
                        int dot = icon.LastIndexOf('.');
                        label = dot >= 0 && icon.Length > dot + 1 ? icon[(dot + 1)..] : (icon.Length > 0 ? icon : "…");
                    }
                    sb.Append($"\n\u0001{Link(Attr("action"))}\u0002{label}\u0003\n");
                    break;
                }
                case "edit" when !close:
                case "multiedit" when !close:
                {
                    string varName = Attr("var");
                    if (varName.Length > 0) sb.Append($"\u0006{varName}\u0007");
                    break;
                }
                case "title" when !close:
                    int end = s.IndexOf("</title>", pos, StringComparison.OrdinalIgnoreCase);
                    if (end > 0) pos = end;
                    break;
            }
        }
        if (pos < s.Length) sb.Append(System.Net.WebUtility.HtmlDecode(s[pos..]));
        while (open.Count > 0) sb.Append(open.Pop());
        return sb.ToString().Trim();
    }

    private int _boardShown;

    /// <summary>Community board pages (ShowBoard) in a large window; links go back to the server as bypasses.</summary>
    private void UpdateBoard()
    {
        (string Html, int Version) board;
        lock (_world.Sync) board = _world.Board;
        if (board.Version == _boardShown) return;
        _boardShown = board.Version;
        string[] buttons;
        lock (_world.Sync) buttons = _world.BoardButtons;
        if (board.Html.Length == 0)
        {
            if (_windows.TryGetValue("Сообщество", out var closed)) closed.Visible = false;
            return;
        }
        float bw = Math.Min(790, CanvasW - 20);
        if (!_windows.TryGetValue("Сообщество", out var w))
        {
            w = new L2Window("Сообщество", new Vector2(bw, Math.Min(560, CanvasH - 60))) { Position = new Vector2(CanvasW / 2 - bw / 2, 30) };
            _hudLayer.AddChild(w);
            _windows["Сообщество"] = w;
        }
        w.Clear();
        // the client's top buttons of the board
        var tabs = new HBoxContainer();
        tabs.AddThemeConstantOverride("separation", 2);
        string[] names = { "Главная", "Избранное", "Регион", "Клан", "Заметки", "Почта", "Друзья", "В избранное" };
        for (int i = 0; i < Math.Min(names.Length, buttons.Length); i++)
        {
            string cmd = buttons[i].StartsWith("bypass ") ? buttons[i][7..].Trim() : buttons[i].Trim();
            if (cmd.Length == 0) continue;
            var b = new Button { Text = names[i], CustomMinimumSize = new Vector2(0, 26) };
            b.Pressed += () => Safe(() => _client!.Bypass(cmd));
            tabs.AddChild(b);
        }
        w.Body.AddChild(tabs);
        FillHtml(w.Body, HtmlToBbcode(board.Html), bw - 20);
        w.Visible = true;
        _hudLayer.MoveChild(w, _hudLayer.GetChildCount() - 1);
    }

    // ------------------------------------------------------------------ system menu
    private SystemMenu CreateSystemMenu()
    {
        var items = new (string Icon, string Text, Action Press)[]
        {
            ("systemmenuwnd_df_post", "Почтовый ящик", () => OpenWindow("Почтовый ящик")),
            ("systemmenuwnd_df_board", "Сообщество", () => Safe(() => _client!.OpenBoard())),
            ("systemmenuwnd_df_macro", "Макрос", () => OpenWindow("Макрос")),
            ("systemmenuwnd_df_post", "Друзья", () => OpenWindow("Друзья")),
            ("systemmenuwnd_df_option", "Настройки", () => OpenWindow("Настройки")),
            ("systemmenuwnd_df_board", "Добавить окно", () => { if (_systemMenu is not null) _systemMenu.Visible = false; AddSessionRequested?.Invoke(); }),
            ("systemmenuwnd_df_restart", "Перезапуск", () => RestartRequested?.Invoke()),
            ("systemmenuwnd_df_exit", "Выход", () => LogoutRequested?.Invoke()),
        };
        var menu = new SystemMenu(items, () => { if (_systemMenu is not null) _systemMenu.Visible = false; })
        {
            Position = new Vector2(CanvasW - 4 - 196, 206), Visible = false,
        };
        _hudLayer.AddChild(menu);
        return menu;
    }
}

/// <summary>The client's system menu: a column of icon buttons above the menu buttons.</summary>
public partial class SystemMenu : Panel
{
    public SystemMenu((string Icon, string Text, Action Press)[] items, Action close)
    {
        Theme = L2Ui.Theme;
        Size = new Vector2(196, 30 + items.Length * 30);
        var title = L2Ui.Label("Меню", L2Ui.TitleFont, L2Ui.Text);
        title.Position = new Vector2(10, 5);
        AddChild(title);
        var x = new TextureButton
        {
            TextureNormal = L2Ui.Tex("frames_df_btn_close"), IgnoreTextureSize = true, StretchMode = TextureButton.StretchModeEnum.KeepAspectCentered,
            Position = new Vector2(Size.X - 24, 5), Size = new Vector2(18, 18),
        };
        x.Pressed += close;
        AddChild(x);
        var box = new VBoxContainer { Position = new Vector2(6, 26), Size = new Vector2(Size.X - 12, items.Length * 30) };
        box.AddThemeConstantOverride("separation", 2);
        AddChild(box);
        foreach (var (icon, text, press) in items)
        {
            // Icon and text as separate parts so the icon keeps the size of the text line (as in the client menu).
            var b = new Button { CustomMinimumSize = new Vector2(0, 28) };
            var line = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Position = new Vector2(4, 2) };
            line.AddChild(new TextureRect { Texture = L2Ui.Icon(icon), CustomMinimumSize = new Vector2(24, 24), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = MouseFilterEnum.Ignore });
            line.AddChild(L2Ui.Label(text, L2Ui.Font).With(l => { l.VerticalAlignment = VerticalAlignment.Center; l.CustomMinimumSize = new Vector2(0, 24); }));
            b.AddChild(line);
            b.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
            b.AddThemeStyleboxOverride("hover", L2Ui.Box("listctrl_df_highlight", 4, 4));
            b.AddThemeStyleboxOverride("pressed", L2Ui.Box("listctrl_df_highlight", 4, 4));
            b.Pressed += () => { close(); press(); };
            box.AddChild(b);
        }
    }
}
