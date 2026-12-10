using System;
using System.Linq;
using Godot;
using QuemMuge.Shared;

namespace QuemMuge.Client.Actors;

/// <summary>Estado de animação escolhido a partir da velocidade (igual para jogadores e NPCs).</summary>
public enum AnimalAnim { Idle, Walk, Gallop, Eating, HitReact, Death }

/// <summary>
/// Aspeto de um animal: carrega o modelo da espécie, aplica a escala e orientação certas e
/// escolhe a animação (parado / andar / galope) conforme a velocidade, ajustando o ritmo
/// das patas à velocidade real para não "patinar".
/// </summary>
public partial class AnimalVisual : Node3D
{
    public SpeciesInfo Species { get; private set; }
    public AnimalAnim Current { get; private set; } = AnimalAnim.Idle;

    private AnimationPlayer _player;
    private Node3D _model;

    /// <summary>
    /// Velocidade (em altura de animal por segundo) a que cada animação parece natural,
    /// medida a olho com os modelos da Quaternius. Multiplica pela altura da espécie.
    /// </summary>
    private const float WalkStridePerHeight = 0.95f;
    private const float GallopStridePerHeight = 3.1f;

    /// <summary>Acima desta fração da velocidade a correr, o animal galopa.</summary>
    public const float GallopThreshold = 0.62f;

    public static AnimalVisual Create(SpeciesInfo species, int variant = 0)
    {
        var v = new AnimalVisual { Name = "Animal_" + species.Id, Species = species };
        v._model = GD.Load<PackedScene>(SpeciesCatalog.ModelPath(species, variant)).Instantiate<Node3D>();
        v._model.Scale = Vector3.One * species.Scale;
        // Os modelos olham para +Z; no Godot a frente é −Z.
        v._model.RotationDegrees = new Vector3(0, 180, 0);
        v.AddChild(v._model);
        v._player = v._model.FindChildren("*", "AnimationPlayer", true, false).OfType<AnimationPlayer>().FirstOrDefault();
        if (species.ProceduralAnimations && v._player != null)
        {
            var sk = v._model.FindChildren("*", "Skeleton3D", true, false).OfType<Skeleton3D>().First();
            if (species.Id == "lirili") LiriliAnimations.Install(v._player, sk);
            else MonkeyAnimations.Install(v._player, sk);
        }
        if (species.ModelBox is { } box)
        {
            // A caixa "em repouso" de uma malha FBX com esqueleto não corresponde ao modelo: usa a medida.
            var aabb = new Aabb(new Vector3(box.x, box.y, box.z), new Vector3(box.sx, box.sy, box.sz));
            foreach (var mi in v._model.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>())
                if (mi.Mesh is ArrayMesh am) am.CustomAabb = aabb;
        }
        if (v._player != null)
        {
            foreach (var name in new[] { "Idle", "Walk", "Gallop", "Eating" })
            {
                string real = v.Resolve(name);
                if (real != null) v._player.GetAnimation(real).LoopMode = Animation.LoopModeEnum.Linear;
            }
            v.Play(AnimalAnim.Idle, 1f, 0f);
        }
        return v;
    }

    /// <summary>Para ferramentas em GDScript (capturas): cria o aspeto de uma espécie pelo id.</summary>
    public static AnimalVisual CreateById(string speciesId, int variant) => Create(SpeciesCatalog.Get(speciesId), variant);

    /// <summary>Nome real da animação no modelo (os packs variam: Idle_HitReact1, Jump_toIdle…).</summary>
    public string Resolve(string wanted)
    {
        if (_player == null) return null;
        var list = _player.GetAnimationList();
        return list.FirstOrDefault(a => a == wanted)
            ?? list.FirstOrDefault(a => a.Equals(wanted, StringComparison.OrdinalIgnoreCase));
    }

    public bool HasAnimation(AnimalAnim a) => Resolve(AnimName(a)) != null;

    private static string AnimName(AnimalAnim a) => a switch
    {
        AnimalAnim.HitReact => "Idle_HitReact1",
        _ => a.ToString(),
    };

    /// <summary>Escolhe a animação para uma velocidade horizontal (m/s), dada a velocidade máxima a correr.</summary>
    public static AnimalAnim ChooseLocomotion(float speed, float runSpeed)
    {
        if (speed < 0.15f) return AnimalAnim.Idle;
        return speed >= runSpeed * GallopThreshold ? AnimalAnim.Gallop : AnimalAnim.Walk;
    }

    /// <summary>Ritmo da animação para a velocidade atual (patas acompanham o chão).</summary>
    public float PlaybackSpeed(AnimalAnim anim, float speed)
    {
        float h = Species.Height;
        return anim switch
        {
            AnimalAnim.Walk => Math.Clamp(speed / (WalkStridePerHeight * h), 0.5f, 2.5f),
            AnimalAnim.Gallop => Math.Clamp(speed / (GallopStridePerHeight * h), 0.6f, 2.2f),
            _ => 1f,
        };
    }

    /// <summary>Atualiza a animação a partir do movimento (chamado em cada frame).</summary>
    public void UpdateLocomotion(float speed, float runSpeed)
    {
        var anim = ChooseLocomotion(speed, runSpeed);
        Play(anim, PlaybackSpeed(anim, speed));
    }

    /// <summary>Toca uma animação uma só vez e fica na última pose (ex.: cair).</summary>
    public void PlayOnce(AnimalAnim anim, float blend = 0.1f)
    {
        string name = Resolve(AnimName(anim));
        if (_player == null || name == null) return;
        _player.GetAnimation(name).LoopMode = Animation.LoopModeEnum.None;
        _player.SpeedScale = 1f;
        Current = anim;
        _player.Play(name, blend);
    }

    public void Play(AnimalAnim anim, float speedScale = 1f, float blend = 0.2f)
    {
        if (_player == null) return;
        string name = Resolve(AnimName(anim));
        if (name == null) return;
        _player.SpeedScale = speedScale;
        if (Current == anim && _player.IsPlaying() && _player.CurrentAnimation == name) return;
        Current = anim;
        _player.Play(name, blend);
    }
}
