using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace QuemMuge.Client.Actors;

/// <summary>
/// Animações do macaco, feitas por código. O modelo (OpenGameArt, tomk, CC0) só traz uma
/// animação (um salto), por isso as de parado, andar, correr, comer, susto e cair são geradas
/// aqui: cada pose é uma lista de rotações dos ossos, dadas nos eixos do modelo
/// (X = lado esquerdo do macaco, Y = cima, Z = frente), aplicadas a partir da pose de repouso.
/// </summary>
public static class MonkeyAnimations
{
    /// <summary>Uma pose: rotação de cada osso (eixos do modelo) e deslocamento da anca.</summary>
    private sealed class Pose
    {
        public readonly Dictionary<string, Quaternion> Rot = new();
        public Vector3 Hip;

        public Pose R(string bone, Vector3 axis, float degrees)
        {
            var q = new Quaternion(axis.Normalized(), Mathf.DegToRad(degrees));
            Rot[bone] = Rot.TryGetValue(bone, out var old) ? q * old : q;
            return this;
        }

        /// <summary>Inclinar para a frente (+) ou para trás (−) à volta do eixo X.</summary>
        public Pose Pitch(string bone, float deg) => R(bone, Vector3.Right, deg);
        public Pose Roll(string bone, float deg) => R(bone, Vector3.Back, deg);
        public Pose Yaw(string bone, float deg) => R(bone, Vector3.Up, deg);
    }

    private const string Root = "b_Root", Hip = "b_Hip";
    private const string LThigh = "b_Left_Leg01", LShin = "b_Left_Leg02", LFoot = "b_Left_Foot01";
    private const string RThigh = "b_Right_Leg01", RShin = "b_Right_Leg02", RFoot = "b_Right_Foot01";
    private const string LArm = "b_Left_UpperArm", LFore = "b_Left_ForeArm", RArm = "b_Right_UpperArm", RFore = "b_Right_ForeArm";
    private const string Spine = "b_Spine02", Chest = "b_Spine03", Neck = "b_Neck", Head = "b_Head";
    private static readonly string[] Tail = { "b_Tail01", "b_Tail02", "b_Tail03", "b_Tail04", "b_Tail05", "b_Tail06", "b_Tail07" };

    /// <summary>Braços em baixo (o modelo vem com os braços abertos) — base de todas as poses.</summary>
    private static Pose Base() => new Pose().Roll(LArm, -38).Roll(RArm, 38).Pitch(LFore, -15).Pitch(RFore, -15);

    private static float S(float p, float k = 1, float off = 0) => MathF.Sin(MathF.Tau * (p * k + off));
    private static float C(float p, float k = 1, float off = 0) => MathF.Cos(MathF.Tau * (p * k + off));

    private static void TailSway(Pose pose, float amp, float p, float speed = 1)
    {
        for (int i = 0; i < Tail.Length; i++) pose.Yaw(Tail[i], amp * S(p, speed, -i * 0.08f)).Pitch(Tail[i], 4);
    }

    private static Pose Idle(float p)
    {
        var pose = Base();
        pose.Pitch(Spine, 2 + 2 * S(p)).Pitch(Head, -2 * S(p)).Yaw(Head, 12 * S(p, 1, 0.3f));
        pose.Roll(LArm, -3 * S(p)).Roll(RArm, 3 * S(p));
        TailSway(pose, 9, p);
        return pose;
    }

    private static Pose Walk(float p)
    {
        var pose = Base();
        float s = S(p), c = C(p);
        pose.Pitch(LThigh, -26 * s).Pitch(RThigh, 26 * s);
        pose.Pitch(LShin, 8 + 30 * MathF.Max(0, c)).Pitch(RShin, 8 + 30 * MathF.Max(0, -c));
        pose.Pitch(LFoot, -12 * MathF.Max(0, c)).Pitch(RFoot, -12 * MathF.Max(0, -c));
        pose.Pitch(LArm, 22 * s).Pitch(RArm, -22 * s);
        pose.Pitch(Spine, 6).Yaw(Spine, 6 * s).Yaw(Head, -5 * s);
        pose.Hip = new Vector3(0, -0.12f + 0.14f * MathF.Abs(c), 0);
        TailSway(pose, 14, p);
        return pose;
    }

    private static Pose Run(float p)
    {
        var pose = Base();
        float s = S(p), c = C(p);
        pose.Pitch(LThigh, -48 * s).Pitch(RThigh, 48 * s);
        pose.Pitch(LShin, 20 + 55 * MathF.Max(0, c)).Pitch(RShin, 20 + 55 * MathF.Max(0, -c));
        pose.Pitch(LFoot, -20 * MathF.Max(0, c)).Pitch(RFoot, -20 * MathF.Max(0, -c));
        pose.Pitch(LArm, 40 * s).Pitch(RArm, -40 * s).Pitch(LFore, -45).Pitch(RFore, -45);
        pose.Pitch(Spine, 16).Pitch(Chest, 6).Pitch(Head, -14).Yaw(Spine, 8 * s);
        pose.Hip = new Vector3(0, -0.32f + 0.3f * MathF.Abs(c), 0);
        TailSway(pose, 10, p, 2);
        for (int i = 0; i < Tail.Length; i++) pose.Pitch(Tail[i], -6); // cauda levantada a correr
        return pose;
    }

    private static Pose Eat(float p)
    {
        var pose = Base();
        // Agachado: coxas para a frente, joelhos dobrados, pés no chão.
        pose.Pitch(LThigh, -60).Pitch(RThigh, -60).Pitch(LShin, 100).Pitch(RShin, 100).Pitch(LFoot, -40).Pitch(RFoot, -40);
        pose.Hip = new Vector3(0, -0.5f, 0);
        pose.Pitch(Spine, 18).Pitch(Head, 8 + 4 * S(p, 2));
        // Leva a mão direita à boca, ritmado.
        float k = 0.5f + 0.5f * S(p, 2);
        pose.Pitch(RArm, -55 - 25 * k).Pitch(RFore, -70 - 25 * k).Roll(RArm, -25);
        pose.Pitch(LArm, -35).Pitch(LFore, -40);
        TailSway(pose, 8, p);
        return pose;
    }

    private static Pose HitReact(float p)
    {
        var pose = Base();
        float b = MathF.Sin(MathF.PI * p); // sobe e volta
        pose.Pitch(Spine, -16 * b).Pitch(Head, -18 * b);
        pose.Roll(LArm, 45 * b).Roll(RArm, -45 * b).Pitch(LFore, -40 * b).Pitch(RFore, -40 * b);
        pose.Pitch(LShin, 15 * b).Pitch(RShin, 15 * b);
        pose.Hip = new Vector3(0, -0.08f * b, 0);
        TailSway(pose, 20 * b, p, 3);
        return pose;
    }

    private static Pose Death(float p)
    {
        var pose = Base();
        float e = Math.Min(1f, p * 1.25f);
        e = e * e * (3 - 2 * e); // começa devagar, cai depressa
        pose.Roll(Root, 86 * e);
        pose.Pitch(LShin, 25 * e).Pitch(RShin, 10 * e).Roll(LArm, -20 * e).Pitch(Head, 15 * e);
        TailSway(pose, 0, p);
        return pose;
    }

    /// <summary>Junta as animações ao AnimationPlayer do modelo (nomes iguais aos dos outros animais).</summary>
    public static void Install(AnimationPlayer player, Skeleton3D skeleton)
    {
        var lib = player.HasAnimationLibrary("") ? player.GetAnimationLibrary("") : null;
        if (lib == null) { lib = new AnimationLibrary(); player.AddAnimationLibrary("", lib); }
        string path = player.GetNode(player.RootNode).GetPathTo(skeleton).ToString();
        void Add(string name, float length, bool loop, Func<float, Pose> f, int keys)
        {
            if (lib.HasAnimation(name)) lib.RemoveAnimation(name);
            lib.AddAnimation(name, Build(skeleton, path, length, loop, f, keys));
        }
        Add("Idle", 3f, true, Idle, 24);
        Add("Walk", 1f, true, Walk, 24);
        Add("Gallop", 0.55f, true, Run, 20);
        Add("Eating", 2f, true, Eat, 24);
        Add("Idle_HitReact1", 0.6f, false, HitReact, 12);
        Add("Death", 1f, false, Death, 16);
    }

    private static Animation Build(Skeleton3D sk, string path, float length, bool loop, Func<float, Pose> f, int keys)
    {
        var anim = new Animation { Length = length, LoopMode = loop ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None };
        int n = sk.GetBoneCount();
        var tracks = new int[n];
        for (int b = 0; b < n; b++)
        {
            tracks[b] = anim.AddTrack(Animation.TrackType.Rotation3D);
            anim.TrackSetPath(tracks[b], $"{path}:{sk.GetBoneName(b)}");
        }
        int hip = sk.FindBone(Hip);
        int hipTrack = anim.AddTrack(Animation.TrackType.Position3D);
        anim.TrackSetPath(hipTrack, $"{path}:{Hip}");
        var hipParent = sk.GetBoneParent(hip) >= 0 ? sk.GetBoneGlobalRest(sk.GetBoneParent(hip)).Basis.Orthonormalized() : Basis.Identity;

        int last = loop ? keys - 1 : keys; // em ciclo o último ponto é o primeiro
        for (int k = 0; k <= last; k++)
        {
            float p = k / (float)keys;
            float t = Math.Min(length, p * length);
            var pose = f(Math.Min(p, 1f));
            for (int b = 0; b < n; b++)
            {
                var rest = sk.GetBoneRest(b).Basis.GetRotationQuaternion();
                var q = rest;
                if (pose.Rot.TryGetValue(sk.GetBoneName(b), out var model))
                {
                    // Rotação nos eixos do modelo → rotação local do osso: G⁻¹·R·G (G = pose global em repouso).
                    var g = sk.GetBoneGlobalRest(b).Basis.Orthonormalized().GetRotationQuaternion();
                    q = rest * (g.Inverse() * model * g);
                }
                anim.RotationTrackInsertKey(tracks[b], t, q.Normalized());
            }
            anim.PositionTrackInsertKey(hipTrack, t, sk.GetBoneRest(hip).Origin + hipParent.Inverse() * pose.Hip);
        }
        return anim;
    }

    /// <summary>Ossos usados (os testes confirmam que existem no modelo).</summary>
    public static IEnumerable<string> UsedBones() =>
        new[] { Root, Hip, LThigh, LShin, LFoot, RThigh, RShin, RFoot, LArm, LFore, RArm, RFore, Spine, Chest, Neck, Head }.Concat(Tail);
}
