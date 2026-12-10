using System;
using System.Collections.Generic;
using Godot;

namespace QuemMuge.Client.Actors;

/// <summary>
/// Base das animações feitas por código (macaco, Lirili Larila): uma pose é uma lista de rotações
/// dos ossos, dadas nos eixos do modelo (X = lado esquerdo, Y = cima, Z = frente), aplicadas a partir
/// da pose de repouso, mais um deslocamento da anca. As poses são amostradas em chaves.
/// </summary>
public static class ProceduralAnimation
{
    public sealed class Pose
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

    public static float S(float p, float k = 1, float off = 0) => MathF.Sin(MathF.Tau * (p * k + off));
    public static float C(float p, float k = 1, float off = 0) => MathF.Cos(MathF.Tau * (p * k + off));

    /// <summary>Um conjunto de animações para <see cref="Install"/> (nomes iguais aos dos outros animais).</summary>
    public readonly record struct Clip(string Name, float Length, bool Loop, Func<float, Pose> Pose, int Keys);

    /// <summary>Junta as animações ao AnimationPlayer do modelo.</summary>
    public static void Install(AnimationPlayer player, Skeleton3D skeleton, string hipBone, IEnumerable<Clip> clips)
    {
        var lib = player.HasAnimationLibrary("") ? player.GetAnimationLibrary("") : null;
        if (lib == null) { lib = new AnimationLibrary(); player.AddAnimationLibrary("", lib); }
        string path = player.GetNode(player.RootNode).GetPathTo(skeleton).ToString();
        foreach (var c in clips)
        {
            if (lib.HasAnimation(c.Name)) lib.RemoveAnimation(c.Name);
            lib.AddAnimation(c.Name, Build(skeleton, path, hipBone, c));
        }
    }

    private static Animation Build(Skeleton3D sk, string path, string hipBone, Clip c)
    {
        var anim = new Animation { Length = c.Length, LoopMode = c.Loop ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None };
        int n = sk.GetBoneCount();
        var tracks = new int[n];
        for (int b = 0; b < n; b++)
        {
            tracks[b] = anim.AddTrack(Animation.TrackType.Rotation3D);
            anim.TrackSetPath(tracks[b], $"{path}:{sk.GetBoneName(b)}");
        }
        int hip = sk.FindBone(hipBone);
        int hipTrack = anim.AddTrack(Animation.TrackType.Position3D);
        anim.TrackSetPath(hipTrack, $"{path}:{hipBone}");
        var hipParent = sk.GetBoneParent(hip) >= 0 ? sk.GetBoneGlobalRest(sk.GetBoneParent(hip)).Basis.Orthonormalized() : Basis.Identity;

        int last = c.Loop ? c.Keys - 1 : c.Keys; // em ciclo o último ponto é o primeiro
        for (int k = 0; k <= last; k++)
        {
            float p = k / (float)c.Keys;
            float t = Math.Min(c.Length, p * c.Length);
            var pose = c.Pose(Math.Min(p, 1f));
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
}
