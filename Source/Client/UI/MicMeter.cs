using Godot;

namespace QuemMuge.Client.UI;

/// <summary>
/// Medidor do microfone: segmentos verticais que acendem de baixo para cima, de amarelo para
/// laranja e vermelho, com um ícone de microfone por baixo. O ícone fica riscado quando o
/// microfone não está a transmitir (ex.: Pressionar para falar sem a tecla premida).
/// </summary>
public partial class MicMeter : Control
{
    /// <summary>0–1.</summary>
    public float Level { get; set; }
    public bool Live { get; set; } = true;
    /// <summary>Marca opcional (0–1) para o nível mínimo que conta para os desafios.</summary>
    public float Threshold { get; set; } = -1;
    public int Segments { get; set; } = 14;

    private static readonly Color Yellow = new(1f, 0.86f, 0.18f);
    private static readonly Color Orange = new(1f, 0.55f, 0.1f);
    private static readonly Color Red = new(0.95f, 0.16f, 0.12f);
    private static readonly Color Off = new(0.1f, 0.1f, 0.1f, 0.55f);

    public MicMeter()
    {
        CustomMinimumSize = new Vector2(46, 230);
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public override void _Process(double delta) => QueueRedraw();

    /// <summary>Cor do segmento <paramref name="i"/> (0 = em baixo).</summary>
    public static Color SegmentColor(int i, int count)
    {
        float t = count <= 1 ? 0 : i / (float)(count - 1);
        return t < 0.5f ? Yellow.Lerp(Orange, t / 0.5f) : Orange.Lerp(Red, (t - 0.5f) / 0.5f);
    }

    public override void _Draw()
    {
        var size = Size;
        float iconH = 44;
        float barTop = 4, barBottom = size.Y - iconH - 6;
        float w = size.X - 12;
        float gap = 3;
        float segH = (barBottom - barTop - gap * (Segments - 1)) / Segments;
        int lit = Mathf.RoundToInt(Mathf.Clamp(Level, 0, 1) * Segments);

        // Fundo.
        DrawRect(new Rect2(0, 0, size.X, size.Y), new Color(0, 0, 0, 0.35f));
        for (int i = 0; i < Segments; i++)
        {
            float y = barBottom - (i + 1) * segH - i * gap;
            var c = i < lit ? SegmentColor(i, Segments) : Off;
            if (i < lit && !Live) c = c.Darkened(0.55f);
            DrawRect(new Rect2(6, y, w, segH), c);
        }
        if (Threshold >= 0)
        {
            float ty = barBottom - Threshold * (barBottom - barTop);
            DrawLine(new Vector2(2, ty), new Vector2(size.X - 2, ty), new Color(1, 1, 1, 0.8f), 2);
        }

        // Ícone do microfone.
        var col = Live ? new Color(1, 1, 1) : new Color(0.6f, 0.6f, 0.6f);
        float cx = size.X / 2, top = size.Y - iconH + 2;
        var capsule = new Rect2(cx - 7, top, 14, 22);
        DrawRect(new Rect2(capsule.Position + new Vector2(0, 7), new Vector2(14, 8)), col);
        DrawCircle(new Vector2(cx, top + 7), 7, col);
        DrawCircle(new Vector2(cx, top + 15), 7, col);
        DrawArc(new Vector2(cx, top + 13), 11, 0, Mathf.Pi, 16, col, 2.5f);
        DrawLine(new Vector2(cx, top + 24), new Vector2(cx, top + 32), col, 2.5f);
        DrawLine(new Vector2(cx - 8, top + 33), new Vector2(cx + 8, top + 33), col, 2.5f);
        if (!Live) DrawLine(new Vector2(cx - 14, top + 32), new Vector2(cx + 14, top - 2), new Color(0.95f, 0.2f, 0.15f), 3);
    }
}
