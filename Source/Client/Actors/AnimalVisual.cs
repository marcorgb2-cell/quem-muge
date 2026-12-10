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
    /// <summary>Nó entre o animal e o modelo: as ações inclinam/baixam o corpo aqui.</summary>
    private Node3D _pose;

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
        v._pose = new Node3D { Name = "Pose" };
        v.AddChild(v._pose);
        v._pose.AddChild(v._model);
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
        if (Action != null) return; // a meio de uma mini-missão: a ação manda na animação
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

/// <summary>Ações das mini-missões: a animação do modelo mais uma pose por código (igual em todos os PCs).</summary>
public partial class AnimalVisual
{
    public ActionStyle? Action { get; private set; }
    private double _actStart;
    private float _actDuration;

    private static double Now => Time.GetTicksMsec() / 1000.0;

    /// <summary>Animações a tentar para cada ação (a primeira que o modelo tiver) e o ritmo.</summary>
    private static (string[] clips, float speed) ClipFor(ActionStyle s) => s switch
    {
        ActionStyle.Eat or ActionStyle.Drink => (new[] { "Eating" }, 1f),
        ActionStyle.Wade => (new[] { "Idle_2", "Idle" }, 1f),
        ActionStyle.Headbutt => (new[] { "Attack_Headbutt", "Attack", "Eating" }, 1f),
        ActionStyle.Sleep => (new[] { "Idle_Headlow", "Idle_2_HeadLow", "Idle" }, 0.45f),
        ActionStyle.Dig => (new[] { "Eating" }, 2.2f),
        ActionStyle.Sniff => (new[] { "Idle_Headlow", "Idle_2_HeadLow", "Eating" }, 0.7f),
        ActionStyle.Howl or ActionStyle.Watch => (new[] { "Idle_2", "Idle" }, 0.8f),
        ActionStyle.Hop => (new[] { "Gallop_Jump", "Jump_toIdle", "Jump_ToIdle", "Gallop" }, 1.1f),
        ActionStyle.Claw => (new[] { "Attack", "Attack_Kick", "Eating" }, 1f),
        ActionStyle.Fish => (new[] { "Attack", "Attack_Headbutt", "Eating" }, 0.9f),
        ActionStyle.Kick => (new[] { "Attack_Kick", "Attack", "Eating" }, 1f),
        _ => (new[] { "Idle" }, 1f),
    };

    /// <summary>Começa uma ação (fica até <see cref="StopAction"/>, com um limite de segurança).</summary>
    public void StartAction(ActionStyle style, float duration)
    {
        Action = style;
        _actStart = Now;
        _actDuration = Math.Max(0.1f, duration);
        if (_player == null) return;
        var (clips, speed) = ClipFor(style);
        string name = clips.Select(Resolve).FirstOrDefault(n => n != null);
        if (name == null) return;
        _player.GetAnimation(name).LoopMode = Animation.LoopModeEnum.Linear;
        _player.SpeedScale = speed;
        _player.Play(name, 0.25);
    }

    public void StopAction()
    {
        if (Action == null) return;
        Action = null;
        _pose.Transform = Transform3D.Identity;
        Play(AnimalAnim.Idle, 1f, 0.25f);
    }

    public override void _Process(double delta)
    {
        if (Action is not ActionStyle s) return;
        float t = (float)(Now - _actStart);
        if (t > _actDuration + 1.5f) { StopAction(); return; } // segurança: o fim não chegou
        float dur = _actDuration;
        float e = Math.Clamp(Math.Min(t / 0.35f, (dur - t) / 0.35f), 0f, 1f);
        float h = Species.Height;
        Vector3 pos = Vector3.Zero, rot = Vector3.Zero;
        switch (s)
        {
            case ActionStyle.Drink: rot.X = -0.08f * e; break;
            case ActionStyle.Wade: pos.Y = -0.22f * h * e; rot.Z = MathF.Sin(t * 2.5f) * 0.05f * e; break;
            case ActionStyle.Scratch:
                rot.Z = MathF.Sin(t * 9f) * 0.13f * e;
                pos.X = MathF.Sin(t * 9f) * 0.05f * h * e;
                break;
            case ActionStyle.Headbutt: rot.Y = MathF.Sin(t * 6f) * 0.15f * e; break;
            case ActionStyle.Sleep: pos.Y = -0.33f * h * e; rot.Z = 0.22f * e; break;
            case ActionStyle.Mark: rot.Z = 0.28f * e; pos.Y = 0.03f * h * e; break;
            case ActionStyle.Dig:
                rot.X = -0.14f * e;
                pos.X = MathF.Sin(t * 14f) * 0.025f * h * e;
                break;
            case ActionStyle.Sniff: rot.X = -0.08f * e; rot.Y = MathF.Sin(t * 3f) * 0.12f * e; break;
            case ActionStyle.Roll:
                pos.Y = -0.28f * h * e;
                rot.Z = MathF.Sin(t * 3.2f) * 1.25f * e;
                break;
            case ActionStyle.Howl: rot.X = 0.42f * e; pos.Y = 0.05f * h * e; break;
            case ActionStyle.Hop: pos.Y = MathF.Abs(MathF.Sin(t * MathF.PI / 0.7f)) * 0.35f * h * (t < dur ? 1f : 0f); break;
            case ActionStyle.Fish: rot.X = -0.1f * e; break;
            case ActionStyle.Watch: rot.Y = MathF.Sin(t * 0.9f) * 0.7f * e; break;
        }
        _pose.Position = pos;
        _pose.Rotation = rot;
    }
}
