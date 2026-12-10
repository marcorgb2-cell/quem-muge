using System;
using System.Linq;
using Godot;
using QuemMuge.Shared;

namespace QuemMuge.Client.Actors;

/// <summary>
/// Aspeto do Caçador visto pelos outros: o "Adventurer" da Quaternius (Ultimate Modular Men,
/// CC0), com animações de parado com arma, andar, correr e disparar. A espingarda é feita de
/// formas simples e fica presa ao pulso direito (o pack não traz armas).
/// </summary>
public partial class HunterVisual : Node3D
{
    public const string ModelPath = "res://Assets/Characters/Adventurer.glb";
    public const float Height = 1.85f;
    private const float ModelHeight = 1.83f;
    private const string Prefix = "CharacterArmature|";
    public const string IdleAnim = Prefix + "Idle_Gun";
    public const string WalkAnim = Prefix + "Walk";
    public const string RunAnim = Prefix + "Run_Shoot";
    public const string ShootAnim = Prefix + "Idle_Gun_Shoot";
    private const string AimPose = Prefix + "Idle_Gun_Pointing";
    public const string HitAnim = Prefix + "HitRecieve";
    public const string FallAnim = Prefix + "Death";
    /// <summary>Velocidades (m/s) a que andar e correr parecem naturais neste modelo.</summary>
    private const float WalkNatural = 1.45f, RunNatural = 4.2f;

    private Node3D _model;
    private AnimationPlayer _player;
    private Skeleton3D _skeleton;
    private Node3D _rifle;
    private double _shootUntil;
    public string CurrentAnimation => _player?.CurrentAnimation ?? "";
    /// <summary>A espingarda (presa ao pulso direito).</summary>
    public Node3D Rifle => _rifle;

    public static HunterVisual Create()
    {
        var v = new HunterVisual { Name = "Cacador" }.Build();
        v.AddToGroup(QuemMuge.Client.World.CabinDoor.HunterGroup); // a porta da cabana abre-se para ele
        return v;
    }

    /// <summary>Carrega o modelo (público para as ferramentas de captura em GDScript).</summary>
    public HunterVisual Build()
    {
        var v = this;
        v._model = GD.Load<PackedScene>(ModelPath).Instantiate<Node3D>();
        v._model.Scale = Vector3.One * (Height / ModelHeight);
        // O modelo olha para +Z; no Godot a frente é −Z.
        v._model.RotationDegrees = new Vector3(0, 180, 0);
        v.AddChild(v._model);
        v._player = v._model.FindChildren("*", "AnimationPlayer", true, false).OfType<AnimationPlayer>().First();
        v._skeleton = v._model.FindChildren("*", "Skeleton3D", true, false).OfType<Skeleton3D>().First();
        foreach (var a in new[] { IdleAnim, WalkAnim, RunAnim })
            v._player.GetAnimation(a).LoopMode = Animation.LoopModeEnum.Linear;
        foreach (var mi in v._model.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>())
            mi.CustomAabb = new Aabb(-Vector3.One * 0.025f, Vector3.One * 0.05f); // malhas em escala 1/100: caixa de ±2,5 m para não serem cortadas ao animar
        return v;
    }

    public override void _Ready()
    {
        if (_rifle == null) AttachRifle();
        _player.Play(IdleAnim);
    }

    /// <summary>
    /// Prende a espingarda ao pulso direito. A posição na mão é calculada na pose "a apontar":
    /// nessa pose o cano fica para a frente, à altura da mão; nas outras poses segue o pulso.
    /// </summary>
    private void AttachRifle()
    {
        int wrist = _skeleton.FindBone("Wrist.R");
        _player.Play(AimPose);
        _player.Seek(0.3, true);
        // Do esqueleto até à raiz do modelo (o glTF tem um nó com escala 100 e rotação).
        Transform3D s = Transform3D.Identity;
        for (Node n = _skeleton; n != null && n != _model; n = n.GetParent()) if (n is Node3D q) s = q.Transform * s;
        var hand = s * _skeleton.GetBoneGlobalPose(wrist);
        // Cano para a frente (+Z do modelo), ligeiramente acima e à frente da mão.
        var desired = new Transform3D(new Basis(Vector3.Up, Mathf.Pi), hand.Origin + new Vector3(0, 0.04f, 0.06f));
        var attach = new BoneAttachment3D { Name = "MaoDireita", BoneName = "Wrist.R" };
        _skeleton.AddChild(attach);
        _rifle = new Node3D { Name = "Espingarda", Transform = hand.AffineInverse() * desired };
        attach.AddChild(_rifle);
        var wood = new StandardMaterial3D { AlbedoColor = new Color(0.45f, 0.27f, 0.12f), Roughness = 0.8f };
        var metal = new StandardMaterial3D { AlbedoColor = new Color(0.15f, 0.15f, 0.16f), Metallic = 0.6f, Roughness = 0.4f };
        // Coronha atrás da mão, cano à frente (frente da arma = −Z do nó da arma).
        _rifle.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.05f, 0.08f, 0.42f) }, MaterialOverride = wood, Position = new Vector3(0, -0.01f, 0.12f) });
        _rifle.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.018f, BottomRadius = 0.018f, Height = 0.55f }, MaterialOverride = metal, Position = new Vector3(0, 0.02f, -0.33f), RotationDegrees = new Vector3(90, 0, 0) });
    }

    /// <summary>Escolhe a animação pela velocidade (m/s) e acerta o ritmo das pernas.</summary>
    public void UpdateLocomotion(float speed, float runSpeed)
    {
        if (_player == null) return;
        double now = Time.GetTicksMsec() / 1000.0;
        if (now < _shootUntil || Tripping) return;
        string anim; float scale;
        if (speed < 0.15f) { anim = IdleAnim; scale = 1f; }
        else if (speed < runSpeed * AnimalVisual.GallopThreshold) { anim = WalkAnim; scale = Math.Clamp(speed / WalkNatural, 0.5f, 2.2f); }
        else { anim = RunAnim; scale = Math.Clamp(speed / RunNatural, 0.6f, 1.8f); }
        _player.SpeedScale = scale;
        if (_player.CurrentAnimation != anim) _player.Play(anim, 0.2);
    }

    /// <summary>Animação de disparo (visto pelos outros jogadores).</summary>
    public void Shoot()
    {
        if (_player == null) return;
        _player.SpeedScale = 1f;
        _player.Play(ShootAnim, 0.05);
        _player.Seek(0, true);
        _shootUntil = Time.GetTicksMsec() / 1000.0 + _player.GetAnimation(ShootAnim).Length;
    }

    public static float EyeHeight => MoverParams.HunterEyeHeight;

    // ---------- Rasteira: atingido → cai → fica deitado → levanta-se ----------

    private double _tripStart = double.NaN;
    private int _tripPhase = -1;
    public bool Tripping => !double.IsNaN(_tripStart);
    /// <summary>Fase atual da queda (0 atingido, 1 a cair, 2 deitado, 3 a levantar-se; −1 de pé).</summary>
    public int TripPhase => _tripPhase;

    public void PlayTrip()
    {
        if (_player == null) return;
        _tripStart = Time.GetTicksMsec() / 1000.0;
        _tripPhase = -1;
    }

    public override void _Process(double delta)
    {
        if (!Tripping || _player == null) return;
        float t = (float)(Time.GetTicksMsec() / 1000.0 - _tripStart);
        const float hit = QuemMuge.Server.MatchRules.TripHitSec, fall = QuemMuge.Server.MatchRules.TripFallSec;
        const float lie = QuemMuge.Server.MatchRules.TripLieSec, up = QuemMuge.Server.MatchRules.TripGetUpSec;
        int phase = t < hit ? 0 : t < hit + fall ? 1 : t < hit + fall + lie ? 2 : t < hit + fall + lie + up ? 3 : 4;
        if (phase == _tripPhase) return;
        _tripPhase = phase;
        var fallAnim = _player.GetAnimation(FallAnim);
        fallAnim.LoopMode = Animation.LoopModeEnum.None;
        switch (phase)
        {
            case 0:
                _player.SpeedScale = 1f;
                _player.Play(HitAnim, 0.05);
                break;
            case 1:
                _player.SpeedScale = (float)(fallAnim.Length / fall);
                _player.Play(FallAnim, 0.1);
                break;
            case 2:
                // Fica deitado: a animação de cair parou na última pose.
                _player.Pause();
                _player.Seek(fallAnim.Length, true);
                break;
            case 3:
                // Levantar-se: a queda ao contrário, em 1 s.
                _player.SpeedScale = (float)(fallAnim.Length / up);
                _player.PlayBackwards(FallAnim, 0);
                break;
            default:
                _tripStart = double.NaN;
                _tripPhase = -1;
                _player.SpeedScale = 1f;
                _player.Play(IdleAnim, 0.25);
                break;
        }
    }
}
