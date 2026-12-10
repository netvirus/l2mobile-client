using System;
using Godot;

/// <summary>
/// The client's loading screen (L2Font-ru.loading02-ru, "Loading textures...") over the world while the
/// terrain and the objects around are loading: at entering the world and after every teleport.
/// </summary>
public partial class GameView
{
    private CanvasLayer? _loading;
    private ProgressBar? _loadingBar;
    private double _loadingTime, _loadingIdle;

    private Control? _loadingRoot;
    private ColorRect? _loadingDim;
    private TextureRect? _loadingImage;

    private void ShowLoading()
    {
        if (_loading is null)
        {
            _loading = new CanvasLayer { Layer = 50 };
            AddChild(_loading);
            // Ignore: streaming after teleport/hide-off must not eat clicks / GM commands.
            _loadingRoot = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
            _loadingRoot.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            _loading.AddChild(_loadingRoot);
            _loadingDim = new ColorRect { Color = Colors.Black, AnchorRight = 1, AnchorBottom = 1, MouseFilter = Control.MouseFilterEnum.Ignore };
            _loadingRoot.AddChild(_loadingDim);
            _loadingImage = new TextureRect
            {
                Texture = Assets.LoadTrimmed("sys/loading.jpg"), AnchorRight = 1, AnchorBottom = 1,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            _loadingRoot.AddChild(_loadingImage);
            var text = L2Ui.Label(Lang.T("Loading textures..."), 16, L2Ui.Text, true);
            text.AnchorLeft = 0; text.AnchorRight = 1; text.AnchorTop = 1; text.AnchorBottom = 1;
            text.OffsetTop = -64; text.OffsetBottom = -40;
            text.HorizontalAlignment = HorizontalAlignment.Center;
            text.MouseFilter = Control.MouseFilterEnum.Ignore;
            _loadingRoot.AddChild(text);
            _loadingBar = new ProgressBar { AnchorLeft = 0.3f, AnchorRight = 0.7f, AnchorTop = 1, AnchorBottom = 1, OffsetTop = -36, OffsetBottom = -26, ShowPercentage = false, MaxValue = 100, MouseFilter = Control.MouseFilterEnum.Ignore };
            var fill = new StyleBoxFlat { BgColor = new Color(0.85f, 0.7f, 0.35f) };
            var back = new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.6f), BorderColor = new Color(0.5f, 0.45f, 0.35f) };
            back.SetBorderWidthAll(1);
            _loadingBar.AddThemeStyleboxOverride("fill", fill);
            _loadingBar.AddThemeStyleboxOverride("background", back);
            _loadingRoot.AddChild(_loadingBar);
        }
        _loading.Visible = true;
        _loadingTime = 0;
        _loadingIdle = 0;
        if (_loadingDim is not null) { _loadingDim.Color = Colors.Black; _loadingDim.Visible = true; }
        if (_loadingImage is not null) { _loadingImage.Modulate = Colors.White; _loadingImage.Visible = true; }
        if (_loadingBar is not null) _loadingBar.Value = 0;
    }

    private void UpdateLoading(double delta)
    {
        if (_loading is null || !_loading.Visible) return;
        _loadingTime += delta;
        // Terrain/object zone indexes only — background GLB/texture streaming must not hold this screen.
        bool busy = (_clientTerrain?.Busy ?? false) || (_objects?.Busy ?? false);
        _loadingIdle = busy ? 0 : _loadingIdle + delta;
        if (_loadingBar is not null)
            _loadingBar.Value = Math.Min(busy ? 90 : 100, _loadingBar.Value + delta * (busy ? 25 : 120));
        // After ~1.5s drop the full-screen art so hide-off / travel stays usable; bar can remain briefly.
        if (_loadingTime > 1.5)
        {
            float a = Math.Clamp(1.0f - (float)((_loadingTime - 1.5) / 1.2), 0f, 1f);
            if (_loadingDim is not null) { _loadingDim.Color = new Color(0, 0, 0, a * 0.85f); if (a <= 0.02f) _loadingDim.Visible = false; }
            if (_loadingImage is not null) { _loadingImage.Modulate = new Color(1, 1, 1, a); if (a <= 0.02f) _loadingImage.Visible = false; }
        }
        // Gone when zones idle briefly, or hard-cap (was 25s and MeshWaiting could pin it for the whole trip).
        if (_loadingTime > 0.8 && _loadingIdle > 0.35 || _loadingTime > 8) _loading.Visible = false;
    }
}
