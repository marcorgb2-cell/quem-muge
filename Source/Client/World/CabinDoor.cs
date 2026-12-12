using System;
using Godot;

namespace QuemMuge.Client.World;

/// <summary>
/// Porta da cabana: abre-se sozinha (para dentro) quando um Caçador se aproxima e fecha-se
/// quando ele se afasta. Só visual: a regra de quem passa está em <see cref="QuemMuge.Shared.WorldMap"/>.
/// O nó é a dobradiça; o centro da porta está a <see cref="HalfWidth"/> para a direita.
/// </summary>
public partial class CabinDoor : Node3D
{
    /// <summary>Grupo dos nós que representam Caçadores (o local e os remotos).</summary>
    public const string HunterGroup = "cacadores";
    /// <summary>Grupo das portas (para as encontrar: FindChildren não reconhece classes C#).</summary>
    public const string DoorGroup = "portas_cabana";
    public const float OpenDistance = 2.8f;
    public const float OpenAngle = 100f;
    public float HalfWidth { get; set; } = 0.6f;
    public float Angle { get; private set; }
    /// <summary>Automação/capturas: força a porta aberta.</summary>
    public bool ForceOpen { get; set; }
    /// <summary>Trancada (início da ronda): não abre, nem para os Caçadores.</summary>
    public bool Locked { get; set; }

    public CabinDoor() => AddToGroup(DoorGroup);

    public override void _Process(double delta)
    {
        var parent = GetParent<Node3D>();
        Vector3 center = parent.ToGlobal(Position + new Vector3(HalfWidth, 0, 0));
        bool near = ForceOpen;
        foreach (Node n in GetTree().GetNodesInGroup(HunterGroup))
        {
            if (n is not Node3D h) continue;
            Vector3 d = h.GlobalPosition - center;
            if (d.X * d.X + d.Z * d.Z < OpenDistance * OpenDistance && MathF.Abs(d.Y) < 3f) { near = true; break; }
        }
        if (Locked) near = false;
        Angle = Mathf.MoveToward(Angle, near ? OpenAngle : 0f, (float)delta * 240f);
        RotationDegrees = new Vector3(0, Angle, 0);
    }
}
