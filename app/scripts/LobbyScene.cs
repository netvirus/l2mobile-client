using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Godot;

/// <summary>Shared parts of the character screens (selection hall and creation stage): pictures and character models.</summary>
public static class LobbyUi
{
    /// <summary>Light colour of each race's stage (human, elf, dark elf, orc, dwarf, kamael).</summary>
    public static readonly Color[] RaceColors =
    {
        new(0.28f, 0.50f, 1.00f), new(0.85f, 0.68f, 0.30f), new(0.62f, 0.30f, 0.95f),
        new(0.40f, 0.75f, 0.30f), new(0.95f, 0.65f, 0.20f), new(0.95f, 0.25f, 0.30f),
    };

    /// <summary>A picture of the creation window (assets/ui/create, tools/dat/export_create_ui.py).</summary>
    public static Texture2D? Pic(string name) => Assets.LoadTexture("ui/create/" + name + ".png");

    /// <summary>A picture of the lobby scenes (assets/lobby, tools/dat/build_lobby.py).</summary>
    public static Texture2D? Scene(string name) => Assets.LoadTexture("lobby/" + name + ".png");

    /// <summary>One cell of a strip of 52x65 thumbnails.</summary>
    public static Texture2D? Cell(string strip, int index, int width = 52, int height = 65)
    {
        var tex = Pic(strip);
        return tex is null ? null : new AtlasTexture { Atlas = tex, Region = new Rect2(index * width, 0, width, height) };
    }
}

/// <summary>A character of the lobby: the player body dressed from item ids, standing in the "wait" animation.</summary>
public partial class LobbyActor : Node3D
{
    private ModelAnimator? _animator;
    private Node3D? _model;
    private double _nextFlourish = 8;
    private int _generation;
    public float Height { get; private set; } = 3f;

    /// <summary>Raised on the main thread when the model is ready.</summary>
    public event Action? Loaded;

    /// <summary>Loads and dresses the model of a race / sex / class (the class tells fighter bodies from mystic ones).</summary>
    public void Dress(int race, int sex, int cls, IReadOnlyCollection<int> items, PlayerLook.Appearance look)
    {
        int generation = ++_generation;
        string file = NpcModels.PcFile(race, sex, cls);
        NpcModels.GetFile(file, scene =>
        {
            if (scene is null || generation != _generation || !IsInstanceValid(this)) return;
            _model?.QueueFree();
            _model = scene.Instantiate<Node3D>();
            _model.Rotation = new Vector3(0, Mathf.Pi / 2, 0);   // the models face -X: turn them toward +Z (the camera)
            AddChild(_model);
            PlayerLook.Apply(_model, Path.GetFileNameWithoutExtension(file), items, look, 0);
            _animator = new ModelAnimator(_model);
            _animator.SetStance(PlayerLook.Stance(items));
            var aabb = new Aabb();
            bool first = true;
            foreach (var mi in NpcModels.FindAll<MeshInstance3D>(_model))
            {
                var b = mi.GlobalTransform * mi.GetAabb();
                aabb = first ? b : aabb.Merge(b);
                first = false;
            }
            if (!first) Height = Math.Max(1f, aabb.Size.Y);
            Loaded?.Invoke();
        });
    }

    private string _dressed = "";
    public bool IsLoaded => _model is not null;

    /// <summary>Dress() unless the model already has exactly this look (a variant kept from before: shown at once).</summary>
    public void DressOnce(int race, int sex, int cls, IReadOnlyCollection<int> items, PlayerLook.Appearance look)
    {
        string key = $"{race}/{sex}/{cls}/{string.Join(',', items)}/{look.HairStyle}/{look.HairColor}/{look.Face}";
        if (key == _dressed) return;
        _dressed = key;
        Dress(race, sex, cls, items, look);
    }

    /// <summary>Plays a flourish (a social action of the body) once over the wait animation.</summary>
    public void Flourish(string prefix = "social_victory") => _animator?.PlayOnce(prefix);

    public override void _Process(double delta)
    {
        _animator?.Update(false, false, false);
        _nextFlourish -= delta;
        if (_nextFlourish <= 0)
        {
            _nextFlourish = 10 + GD.Randf() * 8;
            _animator?.PlayOnce(GD.Randf() < 0.5f ? "social_charming" : "social_victory");
        }
    }
}
