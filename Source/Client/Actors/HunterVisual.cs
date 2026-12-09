using Godot;
using QuemMuge.Shared;

namespace QuemMuge.Client.Actors;

/// <summary>
/// Aspeto do Caçador visto pelos outros: figura simples feita de formas (corpo, cabeça,
/// chapéu de caçador e espingarda). Não há modelo humano nos packs aprovados; um modelo
/// melhor pode ser trocado aqui sem mexer no resto do jogo.
/// </summary>
public partial class HunterVisual : Node3D
{
    private Node3D _body;
    private float _walkPhase;

    public static HunterVisual Create()
    {
        var v = new HunterVisual { Name = "Cacador" };
        v._body = new Node3D { Name = "Corpo" };
        v.AddChild(v._body);

        var coat = Mat(new Color(0.42f, 0.33f, 0.20f));
        var pants = Mat(new Color(0.22f, 0.25f, 0.18f));
        var skin = Mat(new Color(0.93f, 0.76f, 0.62f));
        var hat = Mat(new Color(0.30f, 0.42f, 0.22f));
        var metal = Mat(new Color(0.15f, 0.15f, 0.16f));
        var wood = Mat(new Color(0.45f, 0.27f, 0.12f));

        Add(v._body, new CapsuleMesh { Radius = 0.13f, Height = 0.85f }, pants, new Vector3(-0.12f, 0.42f, 0));
        Add(v._body, new CapsuleMesh { Radius = 0.13f, Height = 0.85f }, pants, new Vector3(0.12f, 0.42f, 0));
        Add(v._body, new CapsuleMesh { Radius = 0.27f, Height = 0.8f }, coat, new Vector3(0, 1.15f, 0));
        Add(v._body, new SphereMesh { Radius = 0.16f, Height = 0.32f }, skin, new Vector3(0, 1.66f, 0));
        Add(v._body, new CylinderMesh { TopRadius = 0.3f, BottomRadius = 0.3f, Height = 0.03f }, hat, new Vector3(0, 1.76f, 0));
        Add(v._body, new CylinderMesh { TopRadius = 0.15f, BottomRadius = 0.17f, Height = 0.16f }, hat, new Vector3(0, 1.84f, 0));
        Add(v._body, new CapsuleMesh { Radius = 0.08f, Height = 0.7f }, coat, new Vector3(-0.32f, 1.15f, -0.1f), new Vector3(-30, 0, 0));
        Add(v._body, new CapsuleMesh { Radius = 0.08f, Height = 0.7f }, coat, new Vector3(0.32f, 1.15f, -0.1f), new Vector3(-30, 0, 0));
        // Espingarda segura à frente.
        Add(v._body, new BoxMesh { Size = new Vector3(0.06f, 0.08f, 0.45f) }, wood, new Vector3(0.12f, 1.12f, -0.30f));
        Add(v._body, new CylinderMesh { TopRadius = 0.022f, BottomRadius = 0.022f, Height = 0.6f }, metal, new Vector3(0.12f, 1.16f, -0.75f), new Vector3(90, 0, 0));
        return v;
    }

    /// <summary>Balanço simples ao andar (o corpo sobe e desce com o passo).</summary>
    public void UpdateLocomotion(float speed, float dt)
    {
        _walkPhase += speed * dt * 2.4f;
        _body.Position = new Vector3(0, speed > 0.1f ? Mathf.Abs(Mathf.Sin(_walkPhase)) * 0.05f : 0f, 0);
    }

    private static StandardMaterial3D Mat(Color c) => new() { AlbedoColor = c, Roughness = 0.85f };

    private static void Add(Node3D parent, Mesh mesh, Material mat, Vector3 pos, Vector3 rotDeg = default)
    {
        parent.AddChild(new MeshInstance3D { Mesh = mesh, MaterialOverride = mat, Position = pos, RotationDegrees = rotDeg });
    }

    public static float EyeHeight => MoverParams.HunterEyeHeight;
}
