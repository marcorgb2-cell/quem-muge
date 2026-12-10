using System;
using Godot;
using QuemMuge.Client.Actors;
using QuemMuge.Client.Cameras;
using QuemMuge.Client.Net;
using QuemMuge.Server;
using QuemMuge.Shared;

namespace QuemMuge.Client.Game;

/// <summary>
/// O jogador controlado neste PC: lê o teclado/rato, prevê o movimento, envia o input à
/// sessão (servidor), corrige com o estado do servidor e atualiza o aspeto e a câmara.
/// </summary>
public partial class LocalPlayer : Node3D
{
    public Role Role { get; private set; }
    public SpeciesInfo Species { get; private set; }
    public PredictedMover Mover { get; private set; }
    public CameraRig Rig { get; private set; }
    public int Variant { get; private set; }
    /// <summary>O aspeto visível (o animal, ou o próprio nó para o Caçador).</summary>
    public Node3D Visual => this;
    private float _recoil;
    private OmniLight3D _flash;

    private IPlayerSession _session;
    private AnimalVisual _animal;
    private HunterVisual _hunter;
    private Node3D _fpGun;
    private Vector3 _visualOffset;

    /// <summary>Input simulado (automação/testes); quando definido, substitui o teclado.</summary>
    public Vector2? ScriptedMove { get; set; }
    public bool ScriptedRun { get; set; }
    /// <summary>Quando false (menu aberto, por exemplo) o teclado não move o jogador.</summary>
    public bool InputEnabled { get; set; } = true;
    /// <summary>A meio de uma mini-missão: o animal não anda (o servidor também o mantém parado).</summary>
    public bool Frozen { get; set; }
    public AnimalVisual AnimalBody => _animal;
    /// <summary>Caçador caído (rasteira): não anda nem dispara até esta hora (relógio local).</summary>
    public double StunnedUntil { get; private set; }
    private double _fallStart = double.NaN;
    public bool Stunned => Time.GetTicksMsec() / 1000.0 < StunnedUntil;

    /// <summary>Rasteira: a câmara vai ao chão, fica lá e volta a subir; o jogador não se mexe.</summary>
    public void StartFall(float seconds)
    {
        _fallStart = Time.GetTicksMsec() / 1000.0;
        StunnedUntil = _fallStart + seconds;
    }

    private void UpdateFall()
    {
        if (double.IsNaN(_fallStart)) return;
        float t = (float)(Time.GetTicksMsec() / 1000.0 - _fallStart);
        const float hit = MatchRules.TripHitSec, fall = MatchRules.TripFallSec, lie = MatchRules.TripLieSec, up = MatchRules.TripGetUpSec;
        float k;
        if (t < hit) k = 0.08f * MathF.Sin(t / hit * MathF.PI);
        else if (t < hit + fall) { float x = (t - hit) / fall; k = x * x; }
        else if (t < hit + fall + lie) k = 1f;
        else if (t < hit + fall + lie + up) { float x = (t - hit - fall - lie) / up; k = 1f - x * x * (3 - 2 * x); }
        else { k = 0; _fallStart = double.NaN; }
        Rig.Fall = k;
        if (_fpGun != null) _fpGun.Visible = k < 0.35f;
    }

    public static LocalPlayer Create(IPlayerSession session, CameraRig rig)
    {
        var lp = new LocalPlayer { Name = "JogadorLocal", _session = session, Rig = rig, Role = session.Role };
        lp.Species = session.Species;
        lp.Variant = session.Variant;
        lp.Mover = new PredictedMover(session.Map, session.Params, session.Initial);
        if (lp.Role == Role.Animal)
        {
            lp._animal = AnimalVisual.Create(lp.Species, session.Variant);
            lp.AddChild(lp._animal);
        }
        else
        {
            lp._hunter = HunterVisual.Create();
            lp._hunter.Visible = false; // em 1.ª pessoa não vemos o próprio corpo
            lp.AddChild(lp._hunter);
        }
        return lp;
    }

    public override void _Ready()
    {
        Rig.GroundHeight = Mover.Map.HeightAt;
        Rig.Yaw = Mover.State.Yaw;
        if (Role == Role.Hunter)
        {
            Rig.SetFirstPerson();
            _fpGun = BuildFirstPersonGun();
            Rig.Camera.AddChild(_fpGun);
            _flash = new OmniLight3D { LightColor = new Color(1f, 0.8f, 0.45f), LightEnergy = 0f, OmniRange = 3f, Position = new Vector3(0, 0.03f, -0.8f) };
            _fpGun.AddChild(_flash);
        }
        else Rig.SetThirdPerson(Species.Height);
        SyncVisual(0f);
    }

    public override void _PhysicsProcess(double delta)
    {
        float dt = (float)delta;
        bool frozen = Frozen || Stunned;
        bool moveOk = InputEnabled && !frozen;
        var input = new PlayerInput
        {
            Move = frozen ? Vector2.Zero : ScriptedMove ?? (moveOk && Input.MouseMode == Input.MouseModeEnum.Captured ? InputSetup.MoveVector() : Vector2.Zero),
            Run = !frozen && (ScriptedMove != null ? ScriptedRun : moveOk && Input.IsActionPressed(InputSetup.Run)),
            ViewYaw = Rig.Yaw,
            ViewPitch = Role == Role.Hunter ? Rig.Pitch : 0f,
            Dt = dt,
        };
        input = Mover.Predict(input);
        _session.Tick(dt);
        _session.SendInput(input);
        if (_session.TryTakeAuthoritative(out var state, out uint ack))
        {
            var before = Mover.State.Position3;
            Mover.Reconcile(state, ack);
            // Correções pequenas são suavizadas visualmente; grandes (teleporte) aplicam-se logo.
            var jump = before - Mover.State.Position3;
            _visualOffset = jump.Length() < 2f ? _visualOffset + jump : Vector3.Zero;
        }
    }

    public override void _Process(double delta)
    {
        UpdateFall();
        SyncVisual((float)delta);
    }

    private void SyncVisual(float dt)
    {
        var s = Mover.State;
        _visualOffset *= MathF.Exp(-12f * dt);
        GlobalPosition = s.Position3 + _visualOffset;
        Rotation = new Vector3(0, s.Yaw, 0);
        _animal?.UpdateLocomotion(s.Speed, Mover.Params.RunSpeed);
        _hunter?.UpdateLocomotion(s.Speed, Mover.Params.RunSpeed);
        Rig.Follow(s.Position3, dt);
        if (_fpGun != null)
        {
            // Pequeno balanço da arma ao andar.
            float t = Time.GetTicksMsec() / 1000f;
            float bob = s.Speed > 0.1f ? Mathf.Sin(t * s.Speed * 2.2f) * 0.012f : 0f;
            // Recuo ao disparar: a arma salta para trás e para cima e volta ao sítio.
            _recoil = Mathf.Max(0, _recoil - dt * 4.5f);
            float k = _recoil * _recoil;
            _fpGun.Position = new Vector3(0.22f, -0.22f + bob + k * 0.012f, -0.45f + k * 0.07f);
            _fpGun.Rotation = new Vector3(k * 0.07f, 0, 0);
            _flash.LightEnergy = _recoil > 0.8f ? 1.5f : 0f;
            _muzzle.Visible = _recoil > 0.9f;
        }
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (!InputEnabled) return;
        if (e is InputEventMouseMotion m && Input.MouseMode == Input.MouseModeEnum.Captured)
            Rig.ApplyMouse(m.Relative);
        else if (e is InputEventMouseButton b && b.Pressed)
        {
            if (b.ButtonIndex == MouseButton.WheelUp) Rig.Zoom(-0.1f);
            else if (b.ButtonIndex == MouseButton.WheelDown) Rig.Zoom(0.1f);
        }
    }

    /// <summary>Efeito de disparo na arma em 1.ª pessoa (recuo e clarão).</summary>
    public void Recoil() => _recoil = 1f;

    private MeshInstance3D _muzzle;

    private Node3D BuildFirstPersonGun()
    {
        var gun = new Node3D { Name = "ArmaPrimeiraPessoa" };
        var flashMat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color(1f, 0.85f, 0.45f, 0.9f),
        };
        _muzzle = new MeshInstance3D { Mesh = new SphereMesh { Radius = 0.022f, Height = 0.06f, Material = flashMat }, Position = new Vector3(0, 0.03f, -0.77f), Visible = false, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        gun.AddChild(_muzzle);
        var wood = new StandardMaterial3D { AlbedoColor = new Color(0.45f, 0.27f, 0.12f) };
        var metal = new StandardMaterial3D { AlbedoColor = new Color(0.15f, 0.15f, 0.16f), Metallic = 0.6f, Roughness = 0.4f };
        gun.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.07f, 0.09f, 0.5f) }, MaterialOverride = wood, Position = new Vector3(0, 0, 0.05f), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        gun.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.02f, BottomRadius = 0.02f, Height = 0.6f }, MaterialOverride = metal, Position = new Vector3(0, 0.03f, -0.45f), RotationDegrees = new Vector3(90, 0, 0), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        return gun;
    }
}
