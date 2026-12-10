using System;
using System.Collections.Generic;
using Godot;
using static QuemMuge.Client.Actors.ProceduralAnimation;

namespace QuemMuge.Client.Actors;

/// <summary>
/// Animações do Lirili Larila (elefante-cato de sandálias, de pé em duas pernas), feitas por código.
/// O modelo vem de um ficheiro de impressão 3D, sem esqueleto: o esqueleto e os pesos são gerados por
/// Tools/Lirili/build_lirili.gd. Na pose de repouso está a meio de um passo (perna da frente à frente),
/// por isso cada perna balança à volta da sua própria posição e os pés compensam para as sandálias
/// ficarem rentes ao chão.
/// </summary>
public static class LiriliAnimations
{
    private const string Root = "Root", Hips = "Hips", LegB = "LegB", FootB = "FootB", LegF = "LegF", FootF = "FootF";
    private const string Spine = "Spine", Head = "Head", Trunk1 = "Trunk1", Trunk2 = "Trunk2";

    private static void Trunk(Pose pose, float amp, float p, float speed = 1, float lift = 0)
    {
        pose.Yaw(Trunk1, amp * S(p, speed)).Pitch(Trunk1, -lift);
        pose.Yaw(Trunk2, amp * 1.4f * S(p, speed, -0.12f)).Pitch(Trunk2, -lift * 1.3f);
    }

    private static Pose Step(float p, float legAmp, float bob, float lean)
    {
        var pose = new Pose();
        float s = S(p), c = C(p);
        // A perna da frente vai para trás enquanto a de trás vem à frente (e vice-versa).
        pose.Pitch(LegF, legAmp * s).Pitch(FootF, -legAmp * s);
        pose.Pitch(LegB, -legAmp * s).Pitch(FootB, legAmp * s);
        pose.Hip = new Vector3(0, bob * MathF.Abs(c) - bob * 0.5f, 0);
        pose.Roll(Spine, 4 * s).Pitch(Spine, lean).Yaw(Head, -4 * s);
        return pose;
    }

    private static Pose Idle(float p)
    {
        var pose = new Pose();
        pose.Pitch(Spine, 1.5f * S(p)).Pitch(Head, -1.5f * S(p)).Yaw(Head, 8 * S(p, 1, 0.3f));
        pose.Hip = new Vector3(0, 0.01f * S(p, 2), 0);
        Trunk(pose, 10, p);
        return pose;
    }

    private static Pose Walk(float p)
    {
        var pose = Step(p, 16, 0.05f, 3);
        Trunk(pose, 14, p, 1, 5);
        return pose;
    }

    private static Pose Run(float p)
    {
        var pose = Step(p, 28, 0.12f, 10);
        Trunk(pose, 10, p, 1, 25); // tromba levantada a correr
        pose.Pitch(Head, -6);
        return pose;
    }

    private static Pose Eat(float p)
    {
        var pose = new Pose();
        float k = 0.5f + 0.5f * S(p, 2);
        // Baixa a cabeça e leva a tromba ao chão, ritmado.
        pose.Pitch(Spine, 14).Pitch(Head, 18 + 4 * k);
        pose.Pitch(Trunk1, 20 + 10 * k).Pitch(Trunk2, 25 + 15 * k).Yaw(Trunk2, 8 * S(p));
        pose.Hip = new Vector3(0, -0.04f, 0);
        return pose;
    }

    private static Pose HitReact(float p)
    {
        var pose = new Pose();
        float b = MathF.Sin(MathF.PI * p); // salta e volta
        pose.Pitch(Spine, -14 * b).Pitch(Head, -16 * b).Yaw(Head, 12 * MathF.Sin(MathF.Tau * 2 * p) * b);
        pose.Pitch(Trunk1, -40 * b).Pitch(Trunk2, -35 * b); // tromba no ar, assustado
        pose.Hip = new Vector3(0, 0.1f * b, 0);
        return pose;
    }

    private static Pose Death(float p)
    {
        var pose = new Pose();
        float e = Math.Min(1f, p * 1.25f);
        e = e * e * (3 - 2 * e); // começa devagar, cai depressa
        pose.Roll(Root, 84 * e);
        pose.Pitch(LegF, -15 * e).Pitch(LegB, 12 * e).Pitch(Head, 12 * e);
        pose.Pitch(Trunk1, 25 * e).Pitch(Trunk2, 35 * e);
        return pose;
    }

    /// <summary>Junta as animações ao AnimationPlayer do modelo (nomes iguais aos dos outros animais).</summary>
    public static void Install(AnimationPlayer player, Skeleton3D skeleton) =>
        ProceduralAnimation.Install(player, skeleton, Hips, new Clip[]
        {
            new("Idle", 3f, true, Idle, 24),
            new("Walk", 1f, true, Walk, 24),
            new("Gallop", 0.6f, true, Run, 20),
            new("Eating", 2f, true, Eat, 24),
            new("Idle_HitReact1", 0.6f, false, HitReact, 12),
            new("Death", 1f, false, Death, 16),
        });

    /// <summary>Ossos usados (os testes confirmam que existem no modelo).</summary>
    public static IEnumerable<string> UsedBones() => new[] { Root, Hips, LegB, FootB, LegF, FootF, Spine, Head, Trunk1, Trunk2 };
}
