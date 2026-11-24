using Godot;

/// <summary>The quest radar over my head: a big glowing ring with the client's radar arrow running along it toward
/// the quest destination (Angle: screen angle, 0 = right).</summary>
public partial class QuestRadar : Control
{
    public float Angle;
    private readonly Texture2D? _arrow = Assets.LoadTrimmed("sys/L2UI_CH3/radar_arrow.png");
    private float _pulse;

    public QuestRadar()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        Size = new Vector2(110, 70);
    }

    public override void _Process(double delta)
    {
        _pulse += (float)delta;
        if (Visible) QueueRedraw();
    }

    public override void _Draw()
    {
        // a flat ring (ellipse) seen from above the head
        var c = Size / 2;
        float rx = 46, ry = 22;
        float glow = 0.55f + 0.25f * Mathf.Sin(_pulse * 3);
        DrawSetTransform(c, 0, new Vector2(1, ry / rx));
        DrawArc(Vector2.Zero, rx, 0, Mathf.Tau, 64, new Color(0.3f, 0.7f, 1f, 0.25f * glow), 7, true);
        DrawArc(Vector2.Zero, rx, 0, Mathf.Tau, 64, new Color(0.55f, 0.85f, 1f, 0.9f * glow), 2, true);
        DrawSetTransform(Vector2.Zero, 0, Vector2.One);
        if (_arrow is null) return;
        // the arrow on the ring, pointing outward toward the destination
        var at = c + new Vector2(Mathf.Cos(Angle) * rx, Mathf.Sin(Angle) * ry);
        DrawSetTransform(at, Angle + Mathf.Pi / 2, Vector2.One);
        DrawTextureRect(_arrow, new Rect2(-11, -22, 22, 40), false);
        DrawSetTransform(Vector2.Zero, 0, Vector2.One);
    }
}
