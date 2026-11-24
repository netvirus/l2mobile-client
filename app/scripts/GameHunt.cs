using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using L2Net;

// Auto-hunt (the "Auto Play" of the modern clients): the character picks a monster near the place where it was switched on,
// attacks it (with the attack skills of the bar), picks up the drop, drinks a healing potion when hurt, takes the next monster
// and goes back to the spot when there is nothing left around. Buffs (UpdateAutoBuffs) work on their own and have priority.
// Switched by the "АВТО" ring button (long press: the settings window); a manual move (joystick, tap on the ground) ends it.

public partial class GameView
{
    private bool _hunt;
    private (double X, double Y, double Z) _huntAnchor;
    /// <summary>True when the straight line over the geodata cells from (x0, y0, z0) to (x1, y1, z1) is open: every step to the
    /// next cell is allowed by that cell's open directions (NSWE: east 1, west 2, south 4, north 8) and does not climb or drop
    /// more than a character can (Geo.Climb). Without geodata everything is open.</summary>
    private bool OpenLine(double x0, double y0, double z0, double x1, double y1, double z1)
    {
        if (_geo is null) return true;
        int gx = Geo.GridX(x0), gy = Geo.GridY(y0), tx = Geo.GridX(x1), ty = Geo.GridY(y1);
        int dx = tx - gx, dy = ty - gy, steps = Math.Max(Math.Abs(dx), Math.Abs(dy));
        if (steps == 0 || steps > 220) return true;
        var first = _geo.Layer(gx, gy, (int)z0);
        if (first is null) return true;
        int h = first.Value.Height, nswe = first.Value.Nswe;
        int cx = gx, cy = gy;
        for (int i = 1; i <= steps; i++)
        {
            int nx = gx + (int)Math.Round(dx * (double)i / steps), ny = gy + (int)Math.Round(dy * (double)i / steps);
            int sx = Math.Sign(nx - cx), sy = Math.Sign(ny - cy);
            if (sx > 0 && (nswe & 1) == 0 || sx < 0 && (nswe & 2) == 0 || sy > 0 && (nswe & 4) == 0 || sy < 0 && (nswe & 8) == 0) return false;
            var next = _geo.Layer(nx, ny, h);
            if (next is null) return true;
            if (Math.Abs(next.Value.Height - h) > Geo.Climb) return false;
            h = next.Value.Height; nswe = next.Value.Nswe; cx = nx; cy = ny;
        }
        return true;
    }

    private double _huntHintAt;
    private double _huntAt, _huntAttackAt, _huntSkillAt, _huntPickAt, _huntMoveAt, _huntPotionAt, _huntNoteAt;
    private int _huntTarget, _huntKills, _huntSkillIndex;
    private long _huntTargetHp;
    private double _huntMinDist, _huntStuckAt, _huntSideUntil, _huntStuckX, _huntStuckY;
    private int _huntSide = 1;
    private double _huntHpAt;
    private readonly Dictionary<int, double> _huntBlack = new();
    private readonly Dictionary<int, int> _huntPickTries = new();
    private Control? _huntGlow, _huntGlowBig;
    private Label? _huntLabel;

    public static readonly int[] HuntRanges = { 700, 1100, 1600, 2300 };

    // ------------------------------------------------------------------ follow a party member
    /// <summary>The party member that I run after (0: none). Switched on and off only by a long press on his box in the party list;
    /// death, casting, fights and other orders do not end it - the run goes on as soon as I can move again.</summary>
    private int _followId;
    private double _followAt, _followPauseUntil;

    /// <summary>The text over the head of a character of mine that follows someone ("Follow To You" for the one followed, "Follow To name"
    /// for the others), or null when he follows nobody. Known only inside this client: the windows of my characters.</summary>
    private string? FollowText(int oid)
    {
        if (FollowRegistry.TargetOf(oid) is not int target) return null;
        if (target == _world.Me.ObjectId) return "Follow To You";
        string name = _world.Objects.TryGetValue(target, out var o) ? o.Name : _world.Party.TryGetValue(target, out var m) ? m.Name : "";
        return name.Length > 0 ? $"Follow To {name}" : "Follow";
    }

    /// <summary>A long press on a member of the party list: follow him, or stop following him. The leader of the party does not follow.</summary>
    private void ToggleFollow(int oid)
    {
        if (_client is null) return;
        if (_followId == oid)
        {
            _followId = 0;
            FollowRegistry.Remove(_world.Me.ObjectId);
            ShowNotice(Lang.T("Следование выключено."));
            World.DebugLog?.Invoke("follow: off");
            return;
        }
        string who;
        lock (_world.Sync)
        {
            if (_world.PartyLeader == _world.Me.ObjectId) { ShowNotice(Lang.T("Лидер группы не следует за другими.")); return; }
            if (oid == _world.Me.ObjectId) return;
            who = _world.Party.TryGetValue(oid, out var m) ? m.Name : "";
        }
        if (_hunt) StopHunt("Авто-охота выключена: следование.");
        _followId = oid;
        _followAt = 0;
        FollowRegistry.Set(_world.Me.ObjectId, oid);
        ShowNotice($"{Lang.T("Следование за")}: {who}");
        World.DebugLog?.Invoke($"follow: on {who} {oid}");
    }

    /// <summary>The run after the followed member: a move order a little short of him when he is farther than ~2.6 m, asked again while he
    /// runs. Not while I am dead, sitting, trading, casting, or steering by hand (the stick, a tap on the ground: a pause of a few seconds).</summary>
    private void UpdateFollow(double delta)
    {
        if (_followId == 0 || _client is null) return;
        double now = Time.GetTicksMsec() / 1000.0;
        if (now - _followAt < 0.5 || now < _followPauseUntil || Casting) return;
        if (_joystickTouch != -1 && _joystickVector.Length() >= 0.2f) return;
        _followAt = now;
        double tx, ty, tz, mx, my, mz;
        bool moving;
        double destX, destY;
        lock (_world.Sync)
        {
            var me = _world.Me;
            if (me.Dead || me.Sitting || me.StoreType != 0) return;
            if (!_world.Objects.TryGetValue(_followId, out var o)) return;
            (tx, ty, tz) = World.Interpolate(o.X, o.Y, o.Z, o.DestX, o.DestY, o.DestZ, o.Moving, o.MoveStarted, o.RunSpeed);
            (mx, my, mz) = World.Interpolate(me.X, me.Y, me.Z, me.DestX, me.DestY, me.DestZ, me.Moving, me.MoveStarted, me.RunSpeed);
            moving = me.Moving; destX = me.DestX; destY = me.DestY;
        }
        double dx = tx - mx, dy = ty - my, dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist < 260) return;
        // a point short of him, on the line to him
        double k = (dist - 140) / dist;
        int gx = (int)(mx + dx * k), gy = (int)(my + dy * k), gz = ReachableZ(gx, gy, (int)mz, dist);
        // already running to about that place: leave it
        if (moving && (destX - gx) * (destX - gx) + (destY - gy) * (destY - gy) < 150.0 * 150.0) return;
        Safe(() => _client!.MoveTo(gx, gy, gz));
    }

    private void ToggleHunt()
    {
        if (_followId != 0) { ShowNotice(Lang.T("Сначала выключите следование (долгое нажатие на члена группы).")); return; }
        if (_hunt) { StopHunt("Авто-охота выключена."); return; }
        if (_client is null) return;
        lock (_world.Sync)
        {
            var me = _world.Me;
            if (me.Dead) { ShowNotice(Lang.T("Персонаж мёртв.")); return; }
            _huntAnchor = (me.X, me.Y, me.Z);
        }
        _hunt = true;
        _huntKills = 0; _huntTarget = 0; _huntAt = 0;
        _huntBlack.Clear(); _huntPickTries.Clear();
        if (_huntGlow is not null) _huntGlow.Visible = true;
        if (_huntGlowBig is not null) _huntGlowBig.Visible = true;
        ShowNotice(Lang.T("Авто-охота включена."));
        UpdateHuntLabel();
    }

    private void StopHunt(string why)
    {
        if (!_hunt) return;
        _hunt = false;
        if (_huntGlow is not null) _huntGlow.Visible = false;
        if (_huntGlowBig is not null) _huntGlowBig.Visible = false;
        UpdateHuntLabel();
        ShowNotice(Lang.T(why));
    }

    /// <summary>The player took over the control (joystick, a tap on the ground): the hunt ends.</summary>
    private void HuntManualMove()
    {
        _followPauseUntil = Time.GetTicksMsec() / 1000.0 + 2.5;   // steering by hand: the follow waits a moment, it is not ended
        if (_hunt) StopHunt("Авто-охота выключена: ручное управление.");
    }

    private void UpdateHuntLabel()
    {
        if (_huntLabel is not null) _huntLabel.Text = _hunt && _huntKills > 0 ? _huntKills.ToString() : "АВТО";
    }

    /// <summary>An enemy-targeted active skill: used in the hunt (the player can switch single skills off in the settings).</summary>
    private static bool IsHuntSkill(int skill)
    {
        var t = SkillType(skill);
        return t.Operate is "A1" or "A2" && t.Target is "enemy" or "enemy_only" && !IsBuff(skill);
    }

    private bool HuntSkillOn(int skill) => _barOwner.Length == 0 || !(GameSettings.HuntSkillsOff.TryGetValue(_barOwner, out var off) && off.Contains(skill));

    private static bool IsHealPotion(string name)
    {
        string n = name.ToLowerInvariant();
        return n.Contains("лечени") || n.Contains("healing") || n.Contains("heal ");
    }

    private void UpdateHunt(double delta)
    {
        if (!_hunt || _client is null) return;
        double now = Time.GetTicksMsec() / 1000.0;
        if (now - _huntAt < 0.4) return;
        _huntAt = now;
        if (Casting) return;
        // a buff just cast or on its way: the buffs go first
        if (_autoBuffCast.Count > 0 && now - _autoBuffCast.Values.Max() < 1.5) return;

        int meId, myTarget;
        double mx, my, mz;
        long hp, maxHp, mp, maxMp;
        WorldObject? tgt = null;
        List<WorldObject> mobs, items;
        int potionItem = 0;
        lock (_world.Sync)
        {
            var me = _world.Me;
            if (me.Dead) { StopHunt("Персонаж погиб: авто-охота выключена."); return; }
            if (me.Sitting || me.StoreType != 0) return;
            meId = me.ObjectId; myTarget = me.Target;
            (mx, my, mz) = World.Interpolate(me.X, me.Y, me.Z, me.DestX, me.DestY, me.DestZ, me.Moving, me.MoveStarted, me.RunSpeed);
            hp = me.Hp; maxHp = me.MaxHp; mp = me.Mp; maxMp = me.MaxMp;
            int range = HuntRanges[Math.Clamp(GameSettings.HuntRange, 0, HuntRanges.Length - 1)];
            double r2 = (double)range * range;
            var party = _world.Party.Keys.ToHashSet();
            bool Engaged(WorldObject o) =>   // fought by another player (not my party): leave it alone
                o.Target != 0 && o.Target != meId && !party.Contains(o.Target) && _world.Objects.TryGetValue(o.Target, out var t) && t.Kind == ObjectKind.Player;
            bool Valid(WorldObject o)
            {
                if (o.Kind != ObjectKind.Npc || !o.Attackable || o.Dead || (o.MaxHp > 0 && o.Hp <= 0)) return false;
                if (_huntBlack.TryGetValue(o.ObjectId, out double until) && until > now) return false;
                bool aggressor = o.Target == meId;
                if (!aggressor && GameSettings.HuntLevelDiff > 0 && o.Level > 0 && Math.Abs(o.Level - me.Level) > GameSettings.HuntLevelDiff) return false;
                if (!aggressor && (Dist2(o.X, o.Y, _huntAnchor.X, _huntAnchor.Y) > r2 || (GameSettings.HuntSkipEngaged && Engaged(o)))) return false;
                // not through walls: a monster the geodata says cannot be walked to in a straight line (a wall, a ledge, another floor)
                if (!aggressor && !OpenLine(mx, my, mz, o.X, o.Y, o.Z)) return false;
                return true;
            }
            mobs = _world.Objects.Values.Where(Valid).ToList();
            if (myTarget != 0 && _world.Objects.TryGetValue(myTarget, out var cur) && Valid(cur)) tgt = cur;
            items = GameSettings.HuntPickup
                ? _world.Objects.Values.Where(o => o.Kind == ObjectKind.Item && Dist2(o.X, o.Y, mx, my) < 650.0 * 650.0 && Dist2(o.X, o.Y, _huntAnchor.X, _huntAnchor.Y) < (r2 + 600.0 * 600.0)
                    && _huntPickTries.GetValueOrDefault(o.ObjectId) < 3).ToList()
                : new();
            if (GameSettings.HuntPotion > 0 && maxHp > 0 && hp * 100 < maxHp * GameSettings.HuntPotion && now - _huntPotionAt > 3)
                foreach (var sc in _world.Shortcuts.Values)
                    if (sc.Type == 1 && _world.Inventory.TryGetValue(sc.Id, out var it) && it.Count > 0 && IsHealPotion(Names.Item(it.Item))) { potionItem = sc.Id; break; }
        }
        if (potionItem != 0)
        {
            _huntPotionAt = now;
            World.DebugLog?.Invoke($"hunt: potion (hp {hp}/{maxHp})");
            Safe(() => _client!.UseItem(potionItem));
            return;
        }

        if (tgt is not null && tgt.Target != meId && (tgt.MaxHp == 0 || tgt.Hp >= tgt.MaxHp))
        {
            // still on the way to an untouched monster and another one attacks me: the aggressor first
            var attacker = mobs.Where(o => o.Target == meId && o.ObjectId != tgt.ObjectId).OrderBy(o => Dist2(o.X, o.Y, mx, my)).FirstOrDefault();
            if (attacker is not null)
            {
                World.DebugLog?.Invoke($"hunt: {attacker.Name} {attacker.ObjectId} attacks me, leaving {tgt.Name} {tgt.ObjectId}");
                _huntTarget = 0;
                int aid = attacker.ObjectId;
                Safe(() => _client!.Action(aid));
                return;
            }
        }
        if (tgt is not null)
        {
            // progress of the fight: a monster that loses no health for 10 s is left (stuck behind a wall, unreachable)
            if (tgt.ObjectId != _huntTarget) { _huntTarget = tgt.ObjectId; _huntTargetHp = tgt.Hp; _huntHpAt = now; _huntAttackAt = 0; _huntSkillAt = now; _huntMinDist = double.MaxValue; }
            else if (tgt.Hp < _huntTargetHp) { _huntTargetHp = tgt.Hp; _huntHpAt = now; }
            // still running to it: getting closer counts as progress, the timeout is only for a monster that cannot be reached
            double dist = Math.Sqrt(Dist2(tgt.X, tgt.Y, mx, my));
            if (dist < _huntMinDist - 40) { _huntMinDist = dist; _huntHpAt = now; }
            // stuck on the way (a rock, a tree, a wall): the place has not changed for 3 s, the monster is not hit and still far:
            // a step back and aside, the other way each time, then the way to the monster is asked again
            if (now < _huntSideUntil) return;
            if (Dist2(mx, my, _huntStuckX, _huntStuckY) > 60.0 * 60.0 || tgt.Hp < tgt.MaxHp || dist < 170) { _huntStuckX = mx; _huntStuckY = my; _huntStuckAt = now; }
            else if (now - _huntStuckAt > 3)
            {
                double ux = (tgt.X - mx) / Math.Max(dist, 1), uy = (tgt.Y - my) / Math.Max(dist, 1);
                int sx = (int)(mx - ux * 120 - uy * 350 * _huntSide), sy = (int)(my - uy * 120 + ux * 350 * _huntSide), sz = ReachableZ(sx, sy, (int)mz, 3000);
                World.DebugLog?.Invoke($"hunt: stuck on the way to {tgt.Name} {tgt.ObjectId} at {mx:0},{my:0}, stepping aside ({_huntSide})");
                _huntSide = -_huntSide;
                _huntStuckAt = now; _huntSideUntil = now + 1.8; _huntAttackAt = 0;
                Safe(() => _client!.MoveTo(sx, sy, sz));
                return;
            }
            // on the way to an untouched monster another one is much nearer: that one
            if (tgt.Target != meId && (tgt.MaxHp == 0 || tgt.Hp >= tgt.MaxHp) && dist > 250)
            {
                var nearer = mobs.Where(o => o.ObjectId != tgt.ObjectId && o.Target != meId).OrderBy(o => Dist2(o.X, o.Y, mx, my)).FirstOrDefault();
                if (nearer is not null && Math.Sqrt(Dist2(nearer.X, nearer.Y, mx, my)) < dist * 0.6 - 100)
                {
                    World.DebugLog?.Invoke($"hunt: {nearer.Name} {nearer.ObjectId} is much nearer, leaving {tgt.Name} {tgt.ObjectId}");
                    _huntTarget = 0;
                    int nid = nearer.ObjectId;
                    Safe(() => _client!.Action(nid));
                    return;
                }
            }
            if (now - _huntHpAt > 10)
            {
                _huntBlack[tgt.ObjectId] = now + 60;
                _huntTarget = 0;
                World.DebugLog?.Invoke($"hunt: {tgt.Name} {tgt.ObjectId} no damage for 10 s, left (me {mx:0},{my:0})");
                Safe(() => _client!.CancelTarget());
                return;
            }
            // attack skills of the bar one after another, between the plain hits
            if (GameSettings.HuntSkills && now - _huntSkillAt > 1.2 && (maxMp == 0 || mp * 100 >= maxMp * 12))
            {
                List<int> skills;
                lock (_world.Sync)
                    skills = _world.Shortcuts.Values.Where(sc => sc.Type == 2 && _world.Skills.ContainsKey(sc.Id) && IsHuntSkill(sc.Id) && HuntSkillOn(sc.Id)
                        && !(_world.SkillReady.TryGetValue(sc.Id, out var ready) && ready > DateTime.Now)).Select(sc => sc.Id).Distinct().ToList();
                if (skills.Count > 0)
                {
                    int skill = skills[_huntSkillIndex++ % skills.Count];
                    _huntSkillAt = now;
                    World.DebugLog?.Invoke($"hunt: skill {skill} on {tgt.Name}");
                    Safe(() => _client!.UseSkill(skill, false, false));
                    return;
                }
            }
            if (now - _huntAttackAt > 2.0)
            {
                _huntAttackAt = now;
                int id = tgt.ObjectId;
                World.DebugLog?.Invoke($"hunt: attack {tgt.Name} {id} hp {tgt.Hp}/{tgt.MaxHp}");
                Safe(() => _client!.Attack(id, false));
            }
            return;
        }

        // the monster was killed (it was ours a moment ago): counted
        if (_huntTarget != 0)
        {
            bool dead;
            lock (_world.Sync) dead = _world.Objects.TryGetValue(_huntTarget, out var old) ? old.Dead || (old.MaxHp > 0 && old.Hp <= 0) : true;
            if (dead) { _huntKills++; World.DebugLog?.Invoke($"hunt: killed ({_huntKills})"); UpdateHuntLabel(); }
            _huntTarget = 0;
            _huntPickAt = 0;
        }

        // those who attack me first, then the nearest in range; the drop is picked up between fights
        var aggr = mobs.Where(o => o.Target == meId).OrderBy(o => Dist2(o.X, o.Y, mx, my)).FirstOrDefault();
        if (aggr is null && items.Count > 0 && now - _huntPickAt > 1.0)
        {
            var item = items.OrderBy(o => Dist2(o.X, o.Y, mx, my)).First();
            _huntPickAt = now;
            _huntPickTries[item.ObjectId] = _huntPickTries.GetValueOrDefault(item.ObjectId) + 1;
            World.DebugLog?.Invoke($"hunt: pick up item {item.ObjectId}");
            Safe(() => _client!.Action(item.ObjectId));
            return;
        }
        if (aggr is null && items.Count > 0) return;
        var next = aggr ?? mobs.OrderBy(o => Dist2(o.X, o.Y, mx, my)).FirstOrDefault();
        if (next is not null)
        {
            _huntTarget = 0;
            int id = next.ObjectId;
            World.DebugLog?.Invoke($"hunt: target {next.Name} {id} lvl {next.Level}{(aggr is not null ? " (attacks me)" : "")}");
            Safe(() => _client!.Action(id));
            return;
        }
        // nothing around: back to the place where the hunt began
        if (GameSettings.HuntReturn && now - _huntMoveAt > 3 && Dist2(mx, my, _huntAnchor.X, _huntAnchor.Y) > 300.0 * 300.0)
        {
            _huntMoveAt = now;
            World.DebugLog?.Invoke("hunt: nothing around, back to the spot");
            int ax = (int)_huntAnchor.X, ay = (int)_huntAnchor.Y, az = ReachableZ(ax, ay, (int)mz, 3000);
            Safe(() => _client!.MoveTo(ax, ay, az));
        }
        // why nothing is attacked: monsters stand around, but out of the level difference or out of the radius of the settings
        if (now - _huntHintAt > 20)
        {
            _huntHintAt = now;
            int byLevel = 0, byRange = 0;
            lock (_world.Sync)
            {
                int myLevel = _world.Me.Level;
                double rr = HuntRanges[Math.Clamp(GameSettings.HuntRange, 0, HuntRanges.Length - 1)];
                foreach (var o in _world.Objects.Values)
                {
                    if (o.Kind != ObjectKind.Npc || !o.Attackable || o.Dead || (o.MaxHp > 0 && o.Hp <= 0)) continue;
                    if (Dist2(o.X, o.Y, mx, my) > 2500.0 * 2500.0) continue;
                    if (GameSettings.HuntLevelDiff > 0 && o.Level > 0 && Math.Abs(o.Level - myLevel) > GameSettings.HuntLevelDiff) byLevel++;
                    else if (Dist2(o.X, o.Y, _huntAnchor.X, _huntAnchor.Y) > rr * rr) byRange++;
                }
            }
            World.DebugLog?.Invoke($"hunt: nothing to attack: {byLevel} out of the level difference, {byRange} out of the radius");
            if (byLevel > 0) ShowNotice(Lang.T("Рядом есть монстры, но их уровень вне разницы уровней: измените её в настройках охоты."));
            else if (byRange > 0) ShowNotice(Lang.T("Рядом есть монстры вне радиуса охоты: увеличьте радиус в настройках."));
        }
        if (_huntBlack.Count > 40) foreach (var k in _huntBlack.Where(kv => kv.Value < now).Select(kv => kv.Key).ToList()) _huntBlack.Remove(k);
    }

    // ------------------------------------------------------------------ settings window
    private void FillHunt(L2Window w)
    {
        var body = w.Body;
        body.AddChild(L2Ui.Header("Авто-охота"));
        var start = L2Ui.Button(_hunt ? "Остановить" : "Начать охоту здесь", () => { ToggleHunt(); Fill("Авто-охота", w); }, 220);
        body.AddChild(start);
        body.AddChild(L2Ui.Label("Персонаж сам выбирает ближайшего монстра, атакует, добивает, подбирает добычу и берёт следующего. Баффы работают независимо. Ручное движение выключает охоту.", L2Ui.Small, L2Ui.Dim)
            .With(l => { l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(300, 0); }));

        void Option(string title, string[] items, int value, Action<int> set)
        {
            var row = new HBoxContainer();
            row.AddChild(L2Ui.Label(title, L2Ui.Font).With(l => l.CustomMinimumSize = new Vector2(140, 0)));
            var o = new OptionButton { CustomMinimumSize = new Vector2(150, 22) };
            foreach (var it in items) o.AddItem(Lang.T(it));
            o.Selected = value;
            o.ItemSelected += i => { set((int)i); GameSettings.Save(); };
            row.AddChild(o);
            body.AddChild(row);
        }
        void Check(string title, bool value, Action<bool> set)
        {
            var c = new CheckBox { Text = Lang.T(title), ButtonPressed = value };
            c.Toggled += on => { set(on); GameSettings.Save(); };
            body.AddChild(c);
        }

        Option("Радиус охоты", new[] { "Близко (7 м)", "Средне (11 м)", "Далеко (16 м)", "Очень далеко (23 м)" }, GameSettings.HuntRange, v => GameSettings.HuntRange = v);
        Option("Разница уровней", new[] { "Любая", "до 5", "до 10", "до 15", "до 20", "до 25" }, GameSettings.HuntLevelDiff / 5, v => GameSettings.HuntLevelDiff = v * 5);
        Option("Зелье лечения при HP", new[] { "Не пить", "ниже 30 %", "ниже 50 %", "ниже 70 %" }, GameSettings.HuntPotion switch { 30 => 1, 50 => 2, 70 => 3, _ => 0 }, v => GameSettings.HuntPotion = v * 20 + (v > 0 ? 10 : 0));
        Check("Не атаковать в чужом бою", GameSettings.HuntSkipEngaged, v => GameSettings.HuntSkipEngaged = v);
        Check("Подбирать добычу", GameSettings.HuntPickup, v => GameSettings.HuntPickup = v);
        Check("Возвращаться на место охоты", GameSettings.HuntReturn, v => GameSettings.HuntReturn = v);
        Check("Использовать умения с панели", GameSettings.HuntSkills, v => GameSettings.HuntSkills = v);
        Check("Авто-бафы во время боя", GameSettings.AutoBuffInCombat, v => GameSettings.AutoBuffInCombat = v);

        // the attack skills that are on the bar: which of them the hunt uses
        var onBar = _world.Shortcuts.Values.Where(sc => sc.Type == 2 && _world.Skills.ContainsKey(sc.Id) && IsHuntSkill(sc.Id)).Select(sc => sc.Id).Distinct().ToList();
        body.AddChild(L2Ui.Header("Умения для охоты (с панели)"));
        if (onBar.Count == 0) body.AddChild(L2Ui.Label("На панели нет атакующих умений: персонаж бьёт обычной атакой.", L2Ui.Small, L2Ui.Dim).With(l => { l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(300, 0); }));
        foreach (int skill in onBar)
        {
            int id = skill;
            var row = new HBoxContainer();
            row.AddChild(new TextureRect { Texture = SkillIcon(id), CustomMinimumSize = new Vector2(24, 24), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered });
            var c = new CheckBox { Text = SkillInfo(id, _world.Skills[id]).Name, ButtonPressed = HuntSkillOn(id) };
            c.Toggled += on =>
            {
                if (_barOwner.Length == 0) return;
                var off = new HashSet<int>(GameSettings.HuntSkillsOff.GetValueOrDefault(_barOwner) ?? Array.Empty<int>());
                if (on) off.Remove(id); else off.Add(id);
                GameSettings.HuntSkillsOff[_barOwner] = off.ToArray();
                GameSettings.Save();
            };
            row.AddChild(c);
            body.AddChild(row);
        }
    }
}

/// <summary>Who of my characters (the windows of this client) follows whom: follower object id -> followed object id. Shared by all
/// the windows, so any of them can write "Follow To ..." over the follower's head.</summary>
public static class FollowRegistry
{
    private static readonly System.Collections.Generic.Dictionary<int, int> Map = new();
    public static void Set(int follower, int target) { lock (Map) Map[follower] = target; }
    public static void Remove(int follower) { lock (Map) Map.Remove(follower); }
    public static int? TargetOf(int follower) { lock (Map) return Map.TryGetValue(follower, out var t) ? t : null; }
}
