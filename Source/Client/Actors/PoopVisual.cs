using Godot;

namespace QuemMuge.Client.Actors;

/// <summary>Um coco no chão: três "rolos" castanhos empilhados e uma pontinha (só por diversão).</summary>
public partial class PoopVisual : Node3D
{
    public int PoopId { get; private set; }
    public int OwnerId { get; private set; }
    public double ExpiresAt { get; private set; }
    /// <summary>Segundos que um coco fica no chão.</summary>
    public const float Lifetime = 60f;

    private static StandardMaterial3D _mat;
    private float _grow;

    public static PoopVisual Create(int id, int owner, float size, double now)
    {
        var v = new PoopVisual { Name = $"Coco_{id}", PoopId = id, OwnerId = owner, ExpiresAt = now + Lifetime };
        _mat ??= new StandardMaterial3D { AlbedoColor = new Color(0.33f, 0.2f, 0.09f), Roughness = 0.35f, Metallic = 0.05f };
        float y = 0;
        float[] radii = { 1f, 0.78f, 0.55f };
        foreach (float r in radii)
        {
            float h = r * 0.62f;
            v.AddChild(new MeshInstance3D
            {
                Mesh = new SphereMesh { Radius = r * size, Height = h * size * 1.5f, RadialSegments = 14, Rings = 7 },
                MaterialOverride = _mat,
                Position = new Vector3(0, (y + h * 0.55f) * size, 0),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            });
            y += h * 0.95f;
        }
        v.AddChild(new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = 0.0f, BottomRadius = 0.28f * size, Height = 0.45f * size, RadialSegments = 10 },
            MaterialOverride = _mat,
            Position = new Vector3(0.03f * size, (y + 0.25f) * size, 0),
            RotationDegrees = new Vector3(0, 0, -18),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        });
        v.Scale = Vector3.One * 0.01f;
        return v;
    }

    public override void _Process(double delta)
    {
        // Aparece com um pequeno "salto" de tamanho.
        if (_grow >= 1f) return;
        _grow = Mathf.Min(1f, _grow + (float)delta * 6f);
        float k = 1f + Mathf.Sin(_grow * Mathf.Pi) * 0.25f;
        Scale = Vector3.One * Mathf.Max(0.01f, _grow * k);
    }
}