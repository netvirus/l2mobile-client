using System;
using System.Collections.Generic;
using Godot;

/// <summary>Look of the HF client interface built from its own textures (L2UI_CT1): windows, buttons, tabs, check
/// boxes, combo boxes, sliders. Font sizes are kept small as in the original client.</summary>
public static class L2Ui
{
    public const int Font = 12, Small = 10, TitleFont = 13;
    public static readonly Color Text = new(0.86f, 0.83f, 0.74f);
    public static readonly Color Gold = new(0.93f, 0.78f, 0.45f);
    public static readonly Color Dim = new(0.62f, 0.6f, 0.55f);

    private static Theme? _theme;

    public static Texture2D? Tex(string name) => Assets.LoadTexture("ui/" + name + ".png");
    public static Texture2D? Icon(string name) => Assets.LoadTrimmed("ui/" + name + ".png");

    /// <summary>Any interface or effect texture of the HF client by its client name, e.g. "L2UI_CT1.Button_DF"
    /// or "LineageEffectsTextures.fx_m_t0151" (assets/sys, exported by tools/dat/export_sys.sh).</summary>
    public static Texture2D? Sys(string clientName)
    {
        int dot = clientName.IndexOf('.');
        if (dot < 0) return null;
        string package = clientName[..dot], name = clientName[(clientName.LastIndexOf('.') + 1)..];
        return Assets.LoadTexture($"sys/{package}/{name}.png");
    }

    /// <summary>The client's window head (L2UI_CT1.Frame_DF_Hor_Small Left|Tile|Right, 8x16 each): the slim bar with
    /// golden corner caps that closes the top of a window whose background (Windows_DF_Large_Bg) is open at the top.
    /// Spans the parent's width (anchors), <paramref name="height"/> px high; children go over it.</summary>
    public static Control TitleFrame(int height)
    {
        var head = new Control { AnchorRight = 1, OffsetBottom = height, MouseFilter = Control.MouseFilterEnum.Ignore };
        var strip = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        strip.AddThemeConstantOverride("separation", 0);
        strip.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        float cap = MathF.Round(8 * height / 16f);
        void Piece(string name, bool fill) => strip.AddChild(new TextureRect
        {
            Texture = Sys("L2UI_CT1." + name), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
            CustomMinimumSize = new Vector2(fill ? 0 : cap, height), MouseFilter = Control.MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = fill ? Control.SizeFlags.ExpandFill : Control.SizeFlags.ShrinkBegin,
        });
        Piece("Frame_DF_Hor_Small_Left", false);
        Piece("Frame_DF_Hor_Small_Tile", true);
        Piece("Frame_DF_Hor_Small_Right", false);
        head.AddChild(strip);
        return head;
    }

    public static StyleBox Box(string name, int margin, int content = 4, Color? modulate = null)
    {
        var tex = Tex(name);
        if (tex is null) return new StyleBoxFlat { BgColor = new Color(0.08f, 0.08f, 0.1f, 0.9f) };
        var box = new StyleBoxTexture { Texture = tex, ModulateColor = modulate ?? Colors.White };
        // client UI textures are painted in a part of their canvas (Button_DF: 29x26 of 32x32): use that part only
        if (Assets.LoadImage("ui/" + name + ".png") is { } image)
        {
            var used = image.GetUsedRect();
            if (used.Size.X > 0 && used.Size != image.GetSize()) box.RegionRect = new Rect2(used.Position, used.Size);
        }
        box.TextureMarginLeft = box.TextureMarginRight = box.TextureMarginTop = box.TextureMarginBottom = margin;
        box.ContentMarginLeft = box.ContentMarginRight = content;
        box.ContentMarginTop = box.ContentMarginBottom = Math.Max(1, content - 2);
        return box;
    }

    public static Theme Theme
    {
        get
        {
            if (_theme is not null) return _theme;
            var t = new Theme { DefaultFontSize = Font };
            var empty = new StyleBoxEmpty();
            foreach (var type in new[] { "Button", "OptionButton" })
            {
                t.SetStylebox("normal", type, Box("button_df", 6, 6));
                t.SetStylebox("hover", type, Box("button_df_over", 6, 6));
                t.SetStylebox("pressed", type, Box("button_df_down", 6, 6));
                t.SetStylebox("disabled", type, Box("button_df_disable", 6, 6));
                t.SetStylebox("focus", type, empty);
                t.SetColor("font_color", type, Text);
                t.SetColor("font_hover_color", type, Gold);
                t.SetColor("font_pressed_color", type, Gold);
                t.SetFontSize("font_size", type, Font);
            }
            t.SetStylebox("normal", "OptionButton", Box("editbox_df_bg", 4, 6));
            t.SetStylebox("hover", "OptionButton", Box("editbox_df_bg", 4, 6));
            t.SetStylebox("pressed", "OptionButton", Box("editbox_df_bg", 4, 6));
            if (Tex("combobox_df_btn") is { } arrow) t.SetIcon("arrow", "OptionButton", arrow);
            t.SetStylebox("panel", "PopupMenu", Box("combobox_df_dropmenu_bg", 3, 4));
            t.SetColor("font_color", "PopupMenu", Text);
            t.SetFontSize("font_size", "PopupMenu", Font);
            foreach (var type in new[] { "CheckBox" })
            {
                foreach (var st in new[] { "normal", "hover", "pressed", "focus", "hover_pressed" }) t.SetStylebox(st, type, empty);
                if (Tex("checkbox_checked") is { } on) t.SetIcon("checked", type, on);
                if (Tex("checkbox") is { } off) t.SetIcon("unchecked", type, off);
                t.SetColor("font_color", type, Text);
                t.SetColor("font_hover_color", type, Gold);
                t.SetColor("font_pressed_color", type, Text);
                t.SetColor("font_hover_pressed_color", type, Gold);
                t.SetFontSize("font_size", type, Font);
            }
            t.SetStylebox("tab_selected", "TabContainer", Box("tab_df_tab_selected", 8, 8));
            t.SetStylebox("tab_unselected", "TabContainer", Box("tab_df_tab_unselected", 8, 8));
            t.SetStylebox("tab_hovered", "TabContainer", Box("tab_df_tab_unselected_over", 8, 8));
            t.SetStylebox("panel", "TabContainer", Box("groupbox_df", 3, 6));
            t.SetColor("font_selected_color", "TabContainer", Gold);
            t.SetColor("font_unselected_color", "TabContainer", Dim);
            t.SetColor("font_hovered_color", "TabContainer", Text);
            t.SetFontSize("font_size", "TabContainer", Font);
            t.SetStylebox("normal", "LineEdit", Box("editbox_df_bg", 4, 5));
            t.SetStylebox("focus", "LineEdit", Box("editbox_df_bg", 4, 5));
            t.SetColor("font_color", "LineEdit", Text);
            t.SetFontSize("font_size", "LineEdit", Font);
            t.SetStylebox("slider", "HSlider", Box("slider_back", 4, 2));
            if (Tex("slider_cursor") is { } grab) t.SetIcon("grabber", "HSlider", grab);
            if (Tex("slider_cursor_down") is { } grab2) t.SetIcon("grabber_highlight", "HSlider", grab2);
            t.SetStylebox("grabber_area", "HSlider", empty);
            t.SetStylebox("grabber_area_highlight", "HSlider", empty);
            t.SetStylebox("panel", "Panel", Box("windows_df_large_bg", 16, 8));
            t.SetColor("font_color", "Label", Text);
            t.SetFontSize("font_size", "Label", Font);
            t.SetColor("default_color", "RichTextLabel", Text);
            t.SetFontSize("normal_font_size", "RichTextLabel", Font);
            t.SetStylebox("panel", "PanelContainer", Box("groupbox_df", 3, 6));
            _theme = t;
            return t;
        }
    }

    public static Label Label(string text, int size = Font, Color? color = null, bool outline = false)
    {
        var l = new Label { Text = Lang.T(text), MouseFilter = Control.MouseFilterEnum.Ignore };
        l.AddThemeFontSizeOverride("font_size", size);
        if (color is Color c) l.AddThemeColorOverride("font_color", c);
        if (outline)
        {
            l.AddThemeColorOverride("font_outline_color", Colors.Black);
            l.AddThemeConstantOverride("outline_size", 4);
        }
        return l;
    }

    /// <summary>The chosen language over a built window: tab titles, buttons, labels and placeholders that the
    /// dictionary knows (Lang.T leaves the rest as is).</summary>
    public static void Translate(Node root)
    {
        if (GameSettings.Language != "en") return;
        foreach (var n in root.FindChildren("*", "", true, false))
        {
            switch (n)
            {
                case TabContainer t:
                    for (int i = 0; i < t.GetTabCount(); i++) t.SetTabTitle(i, Lang.T(t.GetTabTitle(i)));
                    break;
                case Button b when b.Text.Length > 0: b.Text = Lang.T(b.Text); break;
                case Label l when l.Text.Length > 0: l.Text = Lang.T(l.Text); break;
                case LineEdit e when e.PlaceholderText.Length > 0: e.PlaceholderText = Lang.T(e.PlaceholderText); break;
            }
        }
    }

    public static Button Button(string text, Action press, float width = 0)
    {
        var b = new Button { Text = Lang.T(text), CustomMinimumSize = new Vector2(width, 24) };
        b.Pressed += press;
        return b;
    }

    /// <summary>A gauge of the client: fill and background textures, value text over it.</summary>
    public static ProgressBar Gauge(string kind, float width, float height = 12)
    {
        var bar = new ProgressBar { CustomMinimumSize = new Vector2(width, height), ShowPercentage = false, MaxValue = 1, Value = 1, MouseFilter = Control.MouseFilterEnum.Ignore };
        string fill = kind == "exp" ? "gauge_df_exp" : $"gauge_df_large_{kind}";
        bar.AddThemeStyleboxOverride("fill", Box($"{fill}_center", 0, 0));
        bar.AddThemeStyleboxOverride("background", Box($"{fill}_bg_center", 0, 0));
        var text = Label("", Small, Colors.White, true);
        text.Name = "Value";
        text.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.VerticalAlignment = VerticalAlignment.Center;
        bar.AddChild(text);
        return bar;
    }

    public static void SetGauge(ProgressBar bar, double value, double max, string? text = null)
    {
        bar.MaxValue = Math.Max(1, max);
        bar.Value = Math.Clamp(value, 0, Math.Max(1, max));
        bar.GetNode<Label>("Value").Text = text ?? $"{value:0}/{max:0}";
    }

    /// <summary>The weight penalty level of the carried weight, as the server counts it (HFFormulas kWeightPenaltyParts): 0 below 50%,
    /// 1 from 50%, 2 from 66.6%, 3 from 80%, 4 from 100%.</summary>
    public static int WeightLevel(double weight, double max)
    {
        if (max <= 0) return 0;
        double p = weight / max;
        return p >= 1.0 ? 4 : p >= 0.8 ? 3 : p >= 0.666 ? 2 : p >= 0.5 ? 1 : 0;
    }

    /// <summary>The weight gauge: the client's five colours (Gauge_DF_Large_Weight 1-5) turn from gold to red with the penalty level.</summary>
    public static void SetWeightGauge(ProgressBar bar, double value, double max, string text)
    {
        int n = WeightLevel(value, max) + 1;
        var fill = Assets.LoadTrimmed($"sys/L2UI_CT1/Gauge_DF_Large_Weight_Center{n}.png");
        var back = Assets.LoadTrimmed($"sys/L2UI_CT1/Gauge_DF_Large_Weight_bg_Center{n}.png");
        if (fill is not null) bar.AddThemeStyleboxOverride("fill", new StyleBoxTexture { Texture = fill });
        if (back is not null) bar.AddThemeStyleboxOverride("background", new StyleBoxTexture { Texture = back });
        SetGauge(bar, value, max, text);
    }

    /// <summary>An item or skill slot: icon in the client's slot frame, a number in the corner.</summary>
    public static Control Slot(Texture2D? icon, string corner, Action? press, float size = 36, string tooltip = "", ShortcutDrag? drag = null)
    {
        var b = new DragSlot { CustomMinimumSize = new Vector2(size, size), Icon = icon, ExpandIcon = true, TooltipText = tooltip, FocusMode = Control.FocusModeEnum.None, Drag = drag };
        b.AddThemeStyleboxOverride("normal", Box("inventory_outline", 6, 3));
        b.AddThemeStyleboxOverride("hover", Box("inventory_outline", 6, 3));
        b.AddThemeStyleboxOverride("pressed", Box("shortcutwnd_df_select", 6, 3));
        b.AddThemeStyleboxOverride("disabled", Box("inventory_outline", 6, 3));
        b.AddThemeConstantOverride("icon_max_width", (int)size - 6);
        if (corner.Length > 0)
        {
            var l = Label(corner, Small, Colors.White, true);
            l.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            l.HorizontalAlignment = HorizontalAlignment.Right;
            l.VerticalAlignment = VerticalAlignment.Bottom;
            l.OffsetRight = -2;
            b.AddChild(l);
        }
        if (press is not null) b.Pressed += () => { if (!b.InfoShown) press(); b.InfoShown = false; };
        return b;
    }

    /// <summary>The client's tooltip as a popup over every window, next to <paramref name="near"/>: the first line in
    /// gold, the rest plain; any tap closes it.</summary>
    public static void Info(Control near, string text)
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        var layer = new CanvasLayer { Layer = 120 };
        tree.Root.AddChild(layer);
        var shade = new Control { MouseFilter = Control.MouseFilterEnum.Stop };
        shade.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        shade.GuiInput += e =>
        {
            if (e is InputEventMouseButton { Pressed: true } or InputEventScreenTouch { Pressed: true }) layer.QueueFree();
        };
        layer.AddChild(shade);
        var panel = new PanelContainer { Theme = Theme };
        panel.AddThemeStyleboxOverride("panel", Box("windows_df_tooltipbg", 4, 8));
        var box = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        box.AddThemeConstantOverride("separation", 2);
        panel.AddChild(box);
        var lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var l = Label(lines[i], i == 0 ? Font + 1 : Small + 1, i == 0 ? Gold : lines[i].StartsWith("  ") ? new Color(0.55f, 0.8f, 1f) : Text);
            l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            l.CustomMinimumSize = new Vector2(260, 0);
            box.AddChild(l);
        }
        shade.AddChild(panel);
        // beside the slot, kept on the screen
        panel.ResetSize();
        var screen = near.GetViewportRect().Size;
        var at = near.GetGlobalRect().Position + new Vector2(near.Size.X + 6, 0);
        Callable.From(() =>
        {
            var size = panel.Size;
            if (at.X + size.X > screen.X) at.X = near.GetGlobalRect().Position.X - size.X - 6;
            panel.Position = new Vector2(Math.Clamp(at.X, 4, Math.Max(4, screen.X - size.X - 4)), Math.Clamp(at.Y, 4, Math.Max(4, screen.Y - size.Y - 4)));
        }).CallDeferred();
    }

    public static Control Divider()
    {
        var r = new TextureRect { Texture = Tex("divider_df"), StretchMode = TextureRect.StretchModeEnum.Scale, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, CustomMinimumSize = new Vector2(0, 4) };
        return r;
    }

    /// <summary>Section header of the client's group boxes ("Битва", "Параметры").</summary>
    public static Control Header(string text)
    {
        var p = new PanelContainer();
        p.AddThemeStyleboxOverride("panel", Box("listctrl_df_title", 4, 6));
        p.AddChild(Label(text, Font, Gold));
        return p;
    }

    /// <summary>Two columns of "name value" pairs, as in the status window.</summary>
    public static GridContainer Pairs(IEnumerable<(string Name, string Value)> rows, int columns = 2)
    {
        var g = new GridContainer { Columns = columns * 2 };
        g.AddThemeConstantOverride("h_separation", 6);
        g.AddThemeConstantOverride("v_separation", 1);
        foreach (var (name, value) in rows)
        {
            g.AddChild(Label(name, Font, Dim));
            var v = Label(value, Font, Text);
            v.CustomMinimumSize = new Vector2(columns > 2 ? 30 : 46, 0);
            g.AddChild(v);
        }
        return g;
    }
}

/// <summary>A window of the HF client: title, close button, dragged by its title.</summary>
public partial class L2Window : Panel
{
    public readonly VBoxContainer Body;
    public readonly ScrollContainer Scroll;
    private readonly Label _title;
    private bool _dragging;

    private readonly string _key;

    public L2Window(string title, Vector2 size)
    {
        _key = title;
        Theme = L2Ui.Theme;
        Size = size;
        // the title in the middle of the window's top, whatever the window's width (anchors), centred both ways
        _title = L2Ui.Label(title, L2Ui.Font, L2Ui.Gold);
        _title.AnchorLeft = 0; _title.AnchorRight = 1;
        _title.OffsetLeft = 30; _title.OffsetRight = -30; _title.OffsetTop = 5; _title.OffsetBottom = 27;
        _title.HorizontalAlignment = HorizontalAlignment.Center;
        _title.VerticalAlignment = VerticalAlignment.Center;
        AddChild(_title);
        var close = new TextureButton
        {
            TextureNormal = L2Ui.Tex("frames_df_btn_close"), TexturePressed = L2Ui.Tex("frames_df_btn_close_down"),
            IgnoreTextureSize = true, StretchMode = TextureButton.StretchModeEnum.KeepAspectCentered,
            Position = new Vector2(size.X - 30, 3), Size = new Vector2(26, 26),
        };
        close.Pressed += () => Visible = false;
        AddChild(close);
        Scroll = new ScrollContainer { Position = new Vector2(14, 30), Size = size - new Vector2(26, 40),   // clear of the frame on both sides
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, ScrollDeadzone = 12 };
        AddChild(Scroll);
        Body = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        Body.AddThemeConstantOverride("separation", 4);
        Scroll.AddChild(Body);
    }

    public string Title { set => _title.Text = Lang.T(value); }

    public void Clear()
    {
        foreach (var c in Body.GetChildren()) { Body.RemoveChild(c); c.QueueFree(); }
    }

    /// <summary>A moved window opens where it was left (GameSettings.Windows).</summary>
    /// <summary>A finger drag that starts on a text (rich text label) must scroll the window: such a label takes the touch for itself
    /// (to select text), so every one inside the window lets it pass up to the scroll container.</summary>
    private void TextPasses(Node n)
    {
        if (n is RichTextLabel r && Scroll.IsAncestorOf(r)) r.MouseFilter = MouseFilterEnum.Pass;
    }

    public override void _EnterTree() => GetTree().NodeAdded += TextPasses;
    public override void _ExitTree() => GetTree().NodeAdded -= TextPasses;

    public override void _Ready()
    {
        if (GameSettings.Windows.TryGetValue(_key, out var at))
            Position = at.Clamp(Vector2.Zero, (GetViewportRect().Size - Size).Max(Vector2.Zero));
    }

    public override void _GuiInput(InputEvent e)
    {
        if (e is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left)
        {
            if (_dragging && !mb.Pressed)
            {
                GameSettings.Windows[_key] = Position;
                GameSettings.MarkDirty();
            }
            _dragging = mb.Pressed && mb.Position.Y < 28;
        }
        else if (e is InputEventMouseMotion mm && _dragging)
        {
            var vp = GetViewportRect().Size;
            Position = (Position + mm.Relative).Clamp(Vector2.Zero, vp - Size);
        }
    }
}

public static class NodeExtensions
{
    /// <summary>Configures a node inline: new Label().With(l => ...).</summary>
    public static T With<T>(this T node, System.Action<T> setup) where T : Node
    {
        setup(node);
        return node;
    }
}
