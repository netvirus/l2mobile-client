using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Godot;
using L2Net;

/// <summary>
/// The skill windows as the GoD client has them: Умения (active and passive skills in folding sections, the "learn"
/// tab with the list of what I can learn), "Изучить умение" (description, conditions, Изучить / Отмена) and
/// "Улучшение умения" (the skill enchant: the skill, the type of the improvement, the cost, the blessed improvement).
/// The server pushes the list of learnable skills itself (FE F9); the enchant goes through the D0 0E / 46 / 0F packets.
/// </summary>
public partial class GameView
{
    private readonly Dictionary<string, bool> _skillFold = new();
    private int _enchantSkill, _enchantRoute, _enchantInfoShown, _enchantDetailShown, _enchantResultShown;
    private bool _enchantBlessed;
    private int _learnDialogSkill, _learnDialogLevel;
    private static Dictionary<(int, int), double>? _skillReuse;

    // ------------------------------------------------------------------ data
    private static double ReuseOf(int skill, int level)
    {
        if (_skillReuse is null)
        {
            _skillReuse = new();
            string path = Assets.PathOf("icons/skillreuse.tsv");
            if (System.IO.File.Exists(path))
                foreach (var line in System.IO.File.ReadLines(path))
                {
                    var p = line.Split('\t');
                    if (p.Length >= 3 && int.TryParse(p[0], out int s) && int.TryParse(p[1], out int l) && double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double sec))
                        _skillReuse[(s, l)] = sec;
                }
        }
        return _skillReuse.TryGetValue((skill, level), out var v) ? v : -1;
    }

    private static bool IsItemSkill(int id) => id is >= 3000 and < 5000 or >= 20000;
    private static readonly Regex EquipSkill = new(@"Владение|Броня|Броней|Оружи|Щит|Мастерство|Мастер", RegexOptions.IgnoreCase);

    /// <summary>The section of the active tab (a guess from the skill's kind: the client keeps its own list).</summary>
    private static string ActiveSection(int id)
    {
        LoadSkillAnims();
        if (IsToggle(id)) return "Переключающиеся умения";
        if (IsItemSkill(id)) return "Предметные умения";
        return _skillAnims!.TryGetValue(id, out var a) && a.Magic == 1 ? "Магические умения" : "Физические умения";
    }

    private static string PassiveSection(int id)
    {
        if (id is >= 1901 and <= 1926 or 58 or 294) return "Расовые умения";
        if (IsItemSkill(id)) return "Предметные умения";
        return EquipSkill.IsMatch(SkillInfo(id, 1).Name) ? "Умения экипировки" : "Способности";
    }

    // ------------------------------------------------------------------ the skills window
    private Control Section(string key, string title, Control content, Action redo)
    {
        var box = new VBoxContainer();
        bool folded = _skillFold.GetValueOrDefault(key);
        var head = new Button { Text = (folded ? "[+]  " : "[-]  ") + Lang.T(title), Flat = true, Alignment = HorizontalAlignment.Left, FocusMode = Control.FocusModeEnum.None };
        head.AddThemeColorOverride("font_color", L2Ui.Gold);
        head.AddThemeFontSizeOverride("font_size", L2Ui.Font);
        head.Pressed += () => { _skillFold[key] = !folded; redo(); };
        box.AddChild(head);
        if (!folded) box.AddChild(content);
        return box;
    }

    private bool EnchantWindowOpen => _windows.TryGetValue("Улучшение умения", out var ew) && ew.Visible;

    private void FillSkills(L2Window w)
    {
        var tabs = new TabContainer { CustomMinimumSize = new Vector2(0, 490) };
        w.Body.AddChild(tabs);
        void Redo() => Fill("Умения", w);
        foreach (var (title, passive) in new[] { ("Активные", false), ("Пассивные", true) })
        {
            var scroll = new ScrollContainer { Name = title, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, ScrollDeadzone = 12 };
            tabs.AddChild(scroll);
            var list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            scroll.AddChild(list);
            var groups = _world.Skills.Where(kv => _world.PassiveSkills.Contains(kv.Key) == passive).OrderBy(kv => kv.Key)
                .GroupBy(kv => passive ? PassiveSection(kv.Key) : ActiveSection(kv.Key)).ToList();
            string[] order = passive
                ? new[] { "Умения экипировки", "Способности", "Расовые умения", "Предметные умения" }
                : new[] { "Физические умения", "Магические умения", "Предметные умения", "Переключающиеся умения" };
            foreach (string name in order)
            {
                var group = groups.FirstOrDefault(g => g.Key == name);
                if (group is null) continue;
                var grid = new GridContainer { Columns = 7 };
                grid.AddThemeConstantOverride("h_separation", 2);
                grid.AddThemeConstantOverride("v_separation", 2);
                foreach (var (id, level) in group)
                {
                    int skill = id, lv = level;
                    // with the enchant window open a tap chooses the skill to improve, otherwise it uses an active skill
                    Action? press = () =>
                    {
                        if (EnchantWindowOpen) PickEnchantSkill(skill);
                        else if (!passive) Safe(() => _client!.UseSkill(skill));
                    };
                    grid.AddChild(L2Ui.Slot(SkillIcon(id), level.ToString(), press, 36, SkillInfo(id, level).Name,
                        passive ? null : new ShortcutDrag { Type = 2, Id = id, Level = level }));
                }
                list.AddChild(Section((passive ? "p/" : "a/") + name, name, grid, Redo));
            }
        }
        FillLearnTab(tabs, w);
        tabs.CurrentTab = Math.Clamp(_skillTab, 0, tabs.GetTabCount() - 1);
        tabs.TabChanged += t => _skillTab = (int)t;   // subscribed after the build: adding tabs must not reset the remembered one
    }

    // ------------------------------------------------------------------ the learn tab
    private void FillLearnTab(TabContainer tabs, L2Window w)
    {
        var box = new VBoxContainer { Name = "Изучить умение" };
        tabs.AddChild(box);
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, ScrollDeadzone = 12, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        box.AddChild(scroll);
        var list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        scroll.AddChild(list);
        var learn = _world.Learn;
        long mySp = _world.Me.Sp;
        void Redo() => Fill("Умения", w);
        if (learn.Rows.Count == 0)
            list.AddChild(L2Ui.Label(Lang.T("Нет умений, которые можно изучить сейчас."), L2Ui.Small, L2Ui.Dim)
                .With(l => { l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(260, 0); }));
        foreach (var (key, title, upgrade) in new[] { ("new", "Новоизучаемое умение", false), ("up", "Умение, с повышающимся уровнем", true) })
        {
            var rows = learn.Rows.Where(r => _world.Skills.ContainsKey(r.Skill) == upgrade).ToList();
            if (rows.Count == 0) continue;
            var content = new VBoxContainer();
            foreach (var (skill, level, _, sp, items) in rows) content.AddChild(LearnRow(skill, level, sp, mySp));
            list.AddChild(Section("l/" + key, title, content, Redo));
        }
        box.AddChild(L2Ui.Label(Lang.T("При нажатии открывается окно изучения умений."), L2Ui.Small, L2Ui.Dim));
    }

    private Control LearnRow(int skill, int level, long sp, long mySp)
    {
        var info = SkillInfo(skill, level);
        var frame = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Stop, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, TooltipText = info.Text };
        frame.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new Color(1, 1, 1, 0.04f), ContentMarginLeft = 4, ContentMarginRight = 4, ContentMarginTop = 2, ContentMarginBottom = 2 });
        frame.GuiInput += e =>
        {
            if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) OpenLearnDialog(skill, level);
        };
        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 6);
        row.AddChild(new TextureRect { Texture = SkillIcon(skill), CustomMinimumSize = new Vector2(32, 32), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = Control.MouseFilterEnum.Ignore });
        var text = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        text.AddThemeConstantOverride("separation", 0);
        text.AddChild(L2Ui.Label(info.Name, L2Ui.Font, L2Ui.Text));
        string reuse = ReuseOf(skill, level) is var r && r >= 0 ? $"   {r:0.#} {Lang.T("сек.")}" : "";
        text.AddChild(L2Ui.Label($"{Lang.T("Ур.")} {level % 100}{reuse}", L2Ui.Small, L2Ui.Dim));
        row.AddChild(text);
        row.AddChild(L2Ui.Label($"{sp:N0} SP", L2Ui.Small, sp > mySp ? new Color(1f, 0.35f, 0.3f) : L2Ui.Text));
        frame.AddChild(row);
        return frame;
    }

    /// <summary>Opens (or updates) the "Изучить умение" window for a skill.</summary>
    private void OpenLearnDialog(int skill, int level)
    {
        _learnDialogSkill = skill;
        _learnDialogLevel = level;
        Safe(() => _client!.AcquireSkillInfo(skill, level, 0));
        if (_windows.TryGetValue("Изучить умение", out var w) && w.Visible) Fill("Изучить умение", w);
        else OpenWindow("Изучить умение");
    }

    private void FillLearnDialog(L2Window w)
    {
        int skill = _learnDialogSkill, level = _learnDialogLevel;
        var row = _world.Learn.Rows.FirstOrDefault(r => r.Skill == skill && r.Level == level);
        if (row.Skill == 0) { w.Body.AddChild(L2Ui.Label(Lang.T("Нет умений, которые можно изучить сейчас."), L2Ui.Small, L2Ui.Dim)); return; }
        _world.LearnExtra.TryGetValue((skill, level), out var extra);
        var info = SkillInfo(skill, level);
        long sp = row.Sp, mySp = _world.Me.Sp;
        w.Body.AddChild(L2Ui.Label("Описание", L2Ui.Font, L2Ui.Gold));
        var head = new HBoxContainer();
        head.AddThemeConstantOverride("separation", 8);
        head.AddChild(L2Ui.Slot(SkillIcon(skill), "", null, 40, ""));
        var title = new VBoxContainer();
        title.AddChild(L2Ui.Label(info.Name, L2Ui.Font, L2Ui.Text));
        string reuse = ReuseOf(skill, level) is var r && r >= 0 ? $"   {r:0.#} {Lang.T("сек.")}" : "";
        title.AddChild(L2Ui.Label($"{Lang.T("Ур.")} {level % 100}{reuse}", L2Ui.Small, L2Ui.Dim));
        head.AddChild(title);
        w.Body.AddChild(head);
        w.Body.AddChild(L2Ui.Label(info.Text, L2Ui.Small, L2Ui.Text).With(l => { l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(300, 0); }));
        w.Body.AddChild(L2Ui.Divider());
        w.Body.AddChild(L2Ui.Label("Условия изучения", L2Ui.Font, L2Ui.Gold));
        int myLevel = (int)_world.Me.Level;
        var items = extra.Items ?? new();
        var conditions = new List<(string, string)>
        {
            (Lang.T("Уровень персонажа"), extra.MinLevel > 0 ? extra.MinLevel.ToString() : "-"),
            (Lang.T("Расход SP"), sp.ToString("N0")),
            (Lang.T("Необходимый предмет"), items.Count == 0 ? Lang.T("Нет") : string.Join(", ", items.Select(i => $"{Names.Item(i.Item)} x{i.Count}"))),
        };
        w.Body.AddChild(L2Ui.Pairs(conditions, 1));
        w.Body.AddChild(L2Ui.Divider());
        w.Body.AddChild(L2Ui.Label("Умение, которое будет удалено", L2Ui.Font, L2Ui.Gold));
        w.Body.AddChild(L2Ui.Label(Lang.T("(При изучении этого умения, нижние умения будут удалены.)"), L2Ui.Small, L2Ui.Dim)
            .With(l => { l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(300, 0); }));
        var replaced = extra.Replaced ?? new();
        w.Body.AddChild(L2Ui.Label(replaced.Count == 0 ? Lang.T("Нет умений, которые будут удалены") : string.Join(", ", replaced.Select(x => $"{SkillInfo(x.Skill, x.Level).Name} {Lang.T("ур.")} {x.Level % 100}")), L2Ui.Small, L2Ui.Text));
        w.Body.AddChild(L2Ui.Pairs(new[] { ("SP", $"{mySp:N0}") }, 1));
        var buttons = new HBoxContainer();
        buttons.AddThemeConstantOverride("separation", 8);
        bool enough = sp <= mySp && (extra.MinLevel <= 0 || myLevel >= extra.MinLevel);
        var learn = L2Ui.Button("Изучить", () =>
        {
            Safe(() => _client!.AcquireSkill(skill, level, 0));
            Audio.Instance?.Play("skill_get");
            w.Visible = false;
        }, 84);
        learn.Disabled = !enough;
        buttons.AddChild(learn);
        buttons.AddChild(L2Ui.Button("Отмена", () => w.Visible = false, 84));
        w.Body.AddChild(buttons);
        if (!enough) w.Body.AddChild(L2Ui.Label(Lang.T(sp > mySp ? "Недостаточно SP." : "Недостаточный уровень."), L2Ui.Small, new Color(1f, 0.35f, 0.3f)));
    }

    // ------------------------------------------------------------------ the skill enchant window
    /// <summary>Chooses the skill to improve (a tap on it in the skills window while this window is open).</summary>
    private void PickEnchantSkill(int skill)
    {
        if (!_world.Skills.TryGetValue(skill, out int level)) return;
        _enchantSkill = skill;
        _enchantRoute = 0;
        Safe(() => _client!.EnchantSkillInfo(skill, level));
        if (_windows.TryGetValue("Улучшение умения", out var w)) Fill("Улучшение умения", w);
    }

    private static Texture2D? EnchantIcon(string word, int route)
    {
        string name = word.ToLowerInvariant() switch
        {
            "время" or "длительность" => "Time",
            "шанс" => "chance",
            "расход" or "стоимость" => "cost",
            "восстановление" => "recovery",
            _ => $"Power0{Math.Clamp(route, 1, 6)}",
        };
        return Assets.LoadTexture($"sys/L2UI_CT1/SkillWnd_DF_Icon_Enchant_{name}.png");
    }

    private void FillSkillEnchant(L2Window w)
    {
        long mySp = _world.Me.Sp;
        long adena = _world.Inventory.Values.Where(i => i.Item == 57).Select(i => i.Count).FirstOrDefault();
        var info = _world.EnchantInfo;
        bool known = _enchantSkill != 0 && info.Skill == _enchantSkill;
        bool can = known && info.HasNext && info.Routes.Count > 0;
        string hint = _enchantSkill == 0
            ? "Производится улучшение умения.\nСначала выберите умение, которое хотите улучшить, в окне умений."
            : !known ? "Загрузка..." : !can ? (info.Enchanted ? "Умение улучшено до предела." : "Это умение улучшить нельзя.")
            : "Чтобы улучшить умение, нажмите на кнопку «Улучшить».";
        w.Body.AddChild(L2Ui.Label(Lang.T(hint), L2Ui.Small, L2Ui.Text).With(l => { l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(420, 34); }));
        // the skill before and after
        var pair = new HBoxContainer();
        pair.AddThemeConstantOverride("separation", 10);
        var before = new VBoxContainer { CustomMinimumSize = new Vector2(200, 0) };
        before.AddChild(L2Ui.Label("Умение до улучшения", L2Ui.Small, L2Ui.Gold));
        var bRow = new HBoxContainer();
        bRow.AddThemeConstantOverride("separation", 6);
        bRow.AddChild(L2Ui.Slot(_enchantSkill != 0 ? SkillIcon(_enchantSkill) : null, "", null, 40, ""));
        if (_enchantSkill != 0)
        {
            var t = new VBoxContainer();
            t.AddChild(L2Ui.Label(SkillInfo(_enchantSkill, info.Level).Name, L2Ui.Small, L2Ui.Text));
            t.AddChild(L2Ui.Label($"{Lang.T("Ур.")} {info.Level % 100}", L2Ui.Small, L2Ui.Dim));
            bRow.AddChild(t);
        }
        before.AddChild(bRow);
        pair.AddChild(before);
        pair.AddChild(L2Ui.Label("→", L2Ui.Font, L2Ui.Gold));
        var after = new VBoxContainer { CustomMinimumSize = new Vector2(180, 0) };
        after.AddChild(L2Ui.Label("Умение после улучшения", L2Ui.Small, L2Ui.Gold));
        var aRow = new HBoxContainer();
        aRow.AddThemeConstantOverride("separation", 6);
        aRow.AddChild(L2Ui.Slot(_enchantRoute != 0 ? SkillIcon(_enchantSkill) : null, _enchantRoute != 0 ? $"+{_enchantRoute % 100}" : "", null, 40, ""));
        after.AddChild(aRow);
        pair.AddChild(after);
        w.Body.AddChild(pair);
        // the types of improvement: the first steps of the routes; empty (locked) cells when the skill cannot be improved
        w.Body.AddChild(L2Ui.Label("Тип улучшения", L2Ui.Small, L2Ui.Gold));
        var grid = new GridContainer { Columns = 10 };
        grid.AddThemeConstantOverride("h_separation", 2);
        grid.AddThemeConstantOverride("v_separation", 2);
        for (int i = 0; i < 20; i++)
        {
            if (can && i < info.Routes.Count)
            {
                int step = info.Routes[i];
                var text = SkillInfo(info.Skill, step).Text;
                var m = Regex.Match(text, @"\+\d+\s+(\S+)");
                var slot = L2Ui.Slot(EnchantIcon(m.Success ? m.Groups[1].Value : "", step / 100), $"+{step % 100}", () =>
                {
                    _enchantRoute = step;
                    Safe(() => _client!.EnchantSkillDetail(info.Skill, step, _enchantBlessed ? 1 : 0));
                    Fill("Улучшение умения", w);
                }, 40, m.Success ? m.Groups[1].Value : "");
                if (step == _enchantRoute) slot.Modulate = new Color(0.6f, 1f, 1f);
                grid.AddChild(slot);
            }
            else grid.AddChild(L2Ui.Slot(null, "", null, 40, ""));
        }
        w.Body.AddChild(grid);
        // what it needs
        w.Body.AddChild(L2Ui.Label("Требуется для улучшения", L2Ui.Small, L2Ui.Gold));
        var need = new HBoxContainer();
        need.AddThemeConstantOverride("separation", 4);
        var d = _world.EnchantDetail;
        bool detail = can && _enchantRoute != 0 && d.Skill == info.Skill && d.Level == _enchantRoute;
        if (detail)
            foreach (var (item, count) in d.Items) need.AddChild(L2Ui.Slot(ItemIcon(item), count > 1 ? Short(count) : "", null, 40, $"{Names.Item(item)} x{count:N0}"));
        else need.AddChild(L2Ui.Slot(null, "", null, 40, ""));
        var blessed = new CheckBox { Text = Lang.T("Благое улучшение"), ButtonPressed = _enchantBlessed, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill | Control.SizeFlags.ShrinkEnd };
        blessed.Toggled += on =>
        {
            _enchantBlessed = on;
            if (can && _enchantRoute != 0) Safe(() => _client!.EnchantSkillDetail(info.Skill, _enchantRoute, on ? 1 : 0));
        };
        need.AddChild(blessed);
        w.Body.AddChild(need);
        w.Body.AddChild(L2Ui.Pairs(new[] { ("SP", $"{mySp:N0}"), (Lang.T("Аден"), adena.ToString("N0")) }, 2));
        if (detail) w.Body.AddChild(L2Ui.Pairs(new[] { (Lang.T("Расход SP"), d.Sp.ToString("N0")), (Lang.T("Шанс"), $"{d.Chance}%") }, 2));
        var buttons = new HBoxContainer();
        buttons.AddThemeConstantOverride("separation", 8);
        buttons.AddChild(L2Ui.Button("Помощь", () => ShowNotice(Lang.T("Выберите умение в окне умений, затем тип улучшения.")), 84));
        var go = L2Ui.Button("Улучшить", () => Safe(() => _client!.EnchantSkill(info.Skill, _enchantRoute, _enchantBlessed)), 84);
        go.Disabled = !detail || d.Sp > mySp;
        buttons.AddChild(go);
        buttons.AddChild(L2Ui.Button("Закрыть", () => w.Visible = false, 84));
        w.Body.AddChild(buttons);
    }

    /// <summary>The result of an attempt: the client's animation over the improved skill (stars on success, a puff of dust on
    /// failure) and its sound.</summary>
    private void PlayEnchantResult(bool ok)
    {
        Audio.Instance?.Play(ok ? "enchant_success" : "enchant_fail");
        if (!_windows.TryGetValue("Улучшение умения", out var w) || !w.Visible) return;
        string kind = ok ? "Success" : "Failed";
        int frames = ok ? 28 : 38;
        var rect = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, MouseFilter = Control.MouseFilterEnum.Ignore };
        rect.Size = new Vector2(150, 150);
        rect.Position = new Vector2(w.Size.X - 215, 40);
        w.AddChild(rect);
        var tween = CreateTween();
        tween.TweenMethod(Callable.From<int>(i => rect.Texture = Assets.LoadTexture($"sys/L2UI_CT1/ItemEnchant_DF_Effect_{kind}_{Math.Clamp(i, 1, frames):D2}.png")), 1, frames, frames / 24.0);
        tween.TweenCallback(Callable.From(rect.QueueFree));
    }
}
