using System;
using Godot;
using QuemMuge.Shared;

namespace QuemMuge.Client.Actors;

/// <summary>
/// Cão de guarda do Caçador: o Husky com colete e coleira vermelhos (para não se confundir com um
/// Animal) e um círculo vermelho no chão que mostra até onde fareja. Todos o veem.
/// </summary>
public partial class DogVisual : Node3D
{
    public int DogId { get; private set; }
    public int OwnerId { get; private set; }
    public AnimalVisual Body { get; private set; }
    private double _barkUntil;

    public static readonly Color Red = new(0.85f, 0.08f, 0.06f);

    public static DogVisual Create(int id, int owner, Func<float, float, float> ground, Vector3 pos, float yaw, float radius)
    {
        var d = new DogVisual { Name = $"Cao_{id}", DogId = id, OwnerId = owner };
        d.Body = AnimalVisual.Create(SpeciesCatalog.Get("husky"));
        d.Body.Rotation = new Vector3(0, yaw, 0);
        d.AddChild(d.Body);
        var cloth = new StandardMaterial3D { AlbedoColor = Red, Roughness = 0.85f };
        var strap = new StandardMaterial3D { AlbedoColor = new Color(0.12f, 0.1f, 0.1f), Roughness = 0.6f };
        // Colete (no tronco) e coleira (no pescoço); medidos no Husky (altura 0,85 m, frente = −Z).
        var gear = new Node3D { Name = "Colete" };
        d.Body.AddChild(gear);
        gear.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.3f, 0.2f, 0.42f) }, MaterialOverride = cloth, Position = new Vector3(0, 0.6f, 0.02f) });
        gear.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.31f, 0.06f, 0.1f) }, MaterialOverride = strap, Position = new Vector3(0, 0.6f, 0.02f) });
        gear.AddChild(new MeshInstance3D
        {
            Mesh = new TorusMesh { InnerRadius = 0.085f, OuterRadius = 0.12f, Rings = 16, RingSegments = 8 },
            MaterialOverride = cloth, Position = new Vector3(0, 0.66f, -0.3f), RotationDegrees = new Vector3(65, 0, 0),
        });
        d.AddChild(Ring(ground, pos, radius));
        d.Position = pos;
        return d;
    }

    /// <summary>Anel vermelho que segue o terreno (raio de deteção).</summary>
    private static MeshInstance3D Ring(Func<float, float, float> ground, Vector3 center, float radius)
    {
        const int seg = 120;
        const float w = 0.14f;
        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        for (int i = 0; i < seg; i++)
        {
            float a0 = i * MathF.Tau / seg, a1 = (i + 1) * MathF.Tau / seg;
            Vector3 P(float a, float r)
            {
                float x = center.X + MathF.Cos(a) * r, z = center.Z + MathF.Sin(a) * r;
                return new Vector3(x - center.X, ground(x, z) + 0.07f - center.Y, z - center.Z);
            }
            Vector3 a = P(a0, radius - w), b = P(a0, radius + w), c = P(a1, radius - w), e = P(a1, radius + w);
            st.AddVertex(a); st.AddVertex(c); st.AddVertex(b);
            st.AddVertex(b); st.AddVertex(c); st.AddVertex(e);
        }
        var mat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color(Red, 0.6f),
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };
        return new MeshInstance3D { Name = "Raio", Mesh = st.Commit(), MaterialOverride = mat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
    }

    /// <summary>Ladra (animação de ataque e o som).</summary>
    public void Bark()
    {
        Body.StartAction(ActionStyle.Claw, 0.9f);
        _barkUntil = Time.GetTicksMsec() / 1000.0 + 0.9;
        Audio.SoundFx.PlayAt(this, Audio.SoundFx.Bark, GlobalPosition + Vector3.Up * 0.6f, 2f, 90f);
    }

    public override void _Process(double delta)
    {
        if (_barkUntil > 0 && Time.GetTicksMsec() / 1000.0 >= _barkUntil) { _barkUntil = 0; Body.StopAction(); }
    }
}
