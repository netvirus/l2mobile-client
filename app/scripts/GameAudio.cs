using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using L2Net;

/// <summary>
/// The game's sounds as the client plays them: music of the music area I am in, ambient sounds around me, the
/// server's PlaySound (quests, tutorial, events), skills (cast / shot / explosion and the caster's voice), attacks
/// (weapon or monster swing, the target's hit sound), deaths, the windows of the interface.
/// </summary>
public partial class GameView
{
    private double _audioTick;
    private int _musicArea = -1;
    private double _stepTimer;

    // body order of SkillSoundgrp's voices (sub, then throw)
    private static readonly string[] VoiceBodies =
    {
        "MFighter", "FFighter", "MDarkElf", "FDarkElf", "MDwarf", "FDwarf", "MElf", "FElf",
        "MMagic", "FMagic", "MOrc", "FOrc", "MShaman", "FShaman", "MKamael", "FKamael",
    };

    private void UpdateAudio(double delta)
    {
        var au = Audio.Instance;
        if (au is null) return;
        // the server's sounds: quest jingles, tutorial voices, NPC voices, events
        List<(string Name, int Type, int Source, int X, int Y, int Z)> sounds;
        lock (_world.Sync)
        {
            sounds = _world.Sounds.Count > 0 ? new(_world.Sounds) : new();
            _world.Sounds.Clear();
        }
        foreach (var (name, type, source, x, y, z) in sounds)
        {
            string lower = name.ToLowerInvariant();
            string bus = lower.Contains("tutorial") ? Audio.Tutorial : lower.Contains("voice") || lower.StartsWith("npcdialog") || lower.StartsWith("systemmsg") ? Audio.Voice : Audio.Sfx;
            if (type == 1) { au.Play(name, Audio.Music); continue; }   // a music cue of the server
            if (source != 0 && _nodes.TryGetValue(source, out var node)) au.PlayAt(name, node.GlobalPosition, node, bus);
            else if (x != 0 || y != 0) au.PlayAt(name, ToGodot(x, y, z), null, bus);
            else au.Play(name, bus);
        }
        // my steps (StepSound): run and walk, a bit quieter than the rest
        bool moving, running;
        lock (_world.Sync)
        {
            var me = _world.Me;
            moving = !World.Arrived(me.X, me.Y, me.DestX, me.DestY, me.Moving, me.MoveStarted, me.RunSpeed) && (me.DestX != me.X || me.DestY != me.Y);
            running = me.Running;
        }
        _stepTimer -= delta;
        if (moving && _stepTimer <= 0)
        {
            _stepTimer = running ? 0.34 : 0.5;
            au.Play($"stepsound.default_{(running ? "run" : "walk")}_0{1 + GD.Randi() % 3}", Audio.Sfx, -8);
        }
        _audioTick -= delta;
        if (_audioTick > 0) return;
        _audioTick = 1;
        double mx, my, mz;
        lock (_world.Sync) (mx, my, mz) = (_world.Me.X, _world.Me.Y, _world.Me.Z);
        // the music of the client's music area (MusicVolume) I stand in; outside every area the last one goes on
        int area = Audio.MusicAreaAt(mx, my, mz);
        if (area != 0 && area != _musicArea)
        {
            _musicArea = area;
            au.PlayMusic(area);
        }
        au.UpdateAmbient(mx, my, mz, (x, y, z) => OnDrawnFloor(ToGodot(x, y, z)));
    }

    /// <summary>The body name of a player (for the client's voice of a skill).</summary>
    private string BodyOf(int objectId)
    {
        lock (_world.Sync)
        {
            if (objectId == _world.Me.ObjectId)
                return System.IO.Path.GetFileNameWithoutExtension(NpcModels.PcFile((int)Info("Race"), (int)Info("Sex"), (int)Info("Class")));
            if (_world.Objects.TryGetValue(objectId, out var o) && o.Kind == ObjectKind.Player)
                return System.IO.Path.GetFileNameWithoutExtension(NpcModels.PcFile(o.Race, o.Sex, o.Template));
        }
        return "";
    }

    private Node3D? NodeOf(int objectId) => objectId == _world.Me.ObjectId ? _meNode : _nodes.TryGetValue(objectId, out var n) ? n : null;

    /// <summary>Sounds of one action (Attack / MagicSkillUse): the swing at the attacker, the hit at the target;
    /// a skill's cast sounds and the caster's voice now, its shot and explosion at the hit time.</summary>
    private void ActionSounds(int actor, int skill, int hitMs, int social, int target)
    {
        var au = Audio.Instance;
        if (au is null || social != 0) return;
        var caster = NodeOf(actor);
        var victim = NodeOf(target);
        if (caster is null) return;
        if (skill == 0)
        {
            // a melee or bow attack: the weapon (player) or the monster's own attack sound, then the target's hit
            string swing = "";
            int victimNpc = 0;
            lock (_world.Sync)
            {
                if (actor == _world.Me.ObjectId) swing = Audio.Pick(Audio.WeaponSounds(MyWeapon()));
                else if (_world.Objects.TryGetValue(actor, out var a))
                {
                    if (a.Kind == ObjectKind.Player && a.Paperdoll.Length > 2) swing = Audio.Pick(Audio.WeaponSounds(a.Paperdoll[2]));
                    else if (a.Kind == ObjectKind.Npc && Audio.NpcSounds(a.Template - 1000000) is { } ns) swing = Audio.Pick(ns.Atk);
                }
                if (_world.Objects.TryGetValue(target, out var t) && t.Kind == ObjectKind.Npc) victimNpc = t.Template - 1000000;
            }
            if (swing.Length == 0) swing = "itemsound.fist_" + (1 + GD.Randi() % 3);
            au.PlayAt(swing, caster.GlobalPosition, caster);
            if (victim is not null && victimNpc > 0 && Audio.NpcSounds(victimNpc) is { } vs && vs.Dmg.Length > 0)
            {
                var hit = Audio.Pick(vs.Dmg);
                var v = victim;
                GetTree().CreateTimer(0.35).Timeout += () => { if (IsInstanceValid(v)) au.PlayAt(hit, v.GlobalPosition, v); };
            }
            return;
        }
        if (Audio.SkillSounds(skill) is not { } s) return;
        foreach (var n in s.Cast.Where(n => !n.EndsWith("_shot"))) au.PlayAt(n, caster.GlobalPosition, caster);
        string body = BodyOf(actor);
        int bi = Array.IndexOf(VoiceBodies, body);
        if (bi >= 0 && bi < s.Bodies.Length && s.Bodies[bi].Length > 0) au.PlayAt(s.Bodies[bi], caster.GlobalPosition, caster);
        var later = s.Cast.Where(n => n.EndsWith("_shot")).Concat(s.Shot).Concat(s.Exp).ToList();
        if (later.Count == 0) return;
        var at = victim ?? caster;
        GetTree().CreateTimer(Math.Clamp(hitMs, 0, 6000) / 1000.0).Timeout += () =>
        {
            if (!IsInstanceValid(at)) return;
            foreach (var n in later) au.PlayAt(n, at.GlobalPosition, at);
        };
    }

    /// <summary>The item id of my right-hand weapon (for its swing sounds).</summary>
    private int MyWeapon()
    {
        foreach (var (oid, row) in _world.ItemRows)
            if (_world.Inventory.TryGetValue(oid, out var it) && it.Equipped && ((L2Net.Protocol.AsLong(row.GetValueOrDefault("Body part")) ?? 0) & (0x80 | 0x4000)) != 0)
                return it.Item;
        return 0;
    }

    /// <summary>The client's sounds of opening and closing windows (InterfaceSound).</summary>
    private static void WindowSound(string name, bool open)
    {
        string kind = name switch
        {
            "Статус" => "charstat", "Инвентарь" => "inventory", "Карта" => "map", "Меню" or "Настройки" => "system",
            _ => "",
        };
        Audio.Instance?.Play(kind.Length > 0 ? $"interfacesound.{kind}_{(open ? "open" : "close")}_01" : "interfacesound.click_01");
    }
}
