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

    private LocalSession _session;
    private AnimalVisual _animal;
    private HunterVisual _hunter;
    private Node3D _fpGun;

    /// <summary>Input simulado (automação/testes); quando definido, substitui o teclado.</summary>
    public Vector2? ScriptedMove { get; set; }
    public bool ScriptedRun { get; set; }

    public static LocalPlayer Create(LocalSession session, CameraRig rig)
    {
        var sp = session.Simulation.Players[session.LocalPlayerId];
        var lp = new LocalPlayer { Name = "JogadorLocal", _session = session, Rig = rig, Role = sp.Role };
        lp.Species = SpeciesCatalog.Get(sp.SpeciesId);
        lp.Mover = new PredictedMover(session.Simulation.Map, sp.Params, sp.State);
        if (lp.Role == Role.Animal)
        {
            lp._animal = AnimalVisual.Create(lp.Species, sp.Variant);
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
        }
        else Rig.SetThirdPerson(Species.Height);
        SyncVisual(0f);
    }

    public override void _PhysicsProcess(double delta)
    {
        float dt = (float)delta;
        var input = new PlayerInput
        {
            Move = ScriptedMove ?? (Input.MouseMode == Input.MouseModeEnum.Captured ? InputSetup.MoveVector() : Vector2.Zero),
            Run = ScriptedMove != null ? ScriptedRun : Input.IsActionPressed(InputSetup.Run),
            ViewYaw = Rig.Yaw,
            ViewPitch = Role == Role.Hunter ? Rig.Pitch : 0f,
            Dt = dt,
        };
        input = Mover.Predict(input);
        _session.Tick(dt);
        _session.SendInput(input);
        var (state, ack) = _session.LocalSnapshot();
        Mover.Reconcile(state, ack);
    }

    public override void _Process(double delta) => SyncVisual((float)delta);

    private void SyncVisual(float dt)
    {
        var s = Mover.State;
        GlobalPosition = s.Position3;
        Rotation = new Vector3(0, s.Yaw, 0);
        _animal?.UpdateLocomotion(s.Speed, Mover.Params.RunSpeed);
        _hunter?.UpdateLocomotion(s.Speed, dt);
        Rig.Follow(s.Position3, dt);
        if (_fpGun != null)
        {
            // Pequeno balanço da arma ao andar.
            float t = Time.GetTicksMsec() / 1000f;
            float bob = s.Speed > 0.1f ? Mathf.Sin(t * s.Speed * 2.2f) * 0.012f : 0f;
            _fpGun.Position = new Vector3(0.22f, -0.22f + bob, -0.45f);
        }
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventMouseMotion m && Input.MouseMode == Input.MouseModeEnum.Captured)
            Rig.ApplyMouse(m.Relative);
        else if (e is InputEventMouseButton b && b.Pressed)
        {
            if (b.ButtonIndex == MouseButton.WheelUp) Rig.Zoom(-0.1f);
            else if (b.ButtonIndex == MouseButton.WheelDown) Rig.Zoom(0.1f);
        }
    }

    private static Node3D BuildFirstPersonGun()
    {
        var gun = new Node3D { Name = "ArmaPrimeiraPessoa" };
        var wood = new StandardMaterial3D { AlbedoColor = new Color(0.45f, 0.27f, 0.12f) };
        var metal = new StandardMaterial3D { AlbedoColor = new Color(0.15f, 0.15f, 0.16f), Metallic = 0.6f, Roughness = 0.4f };
        gun.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.07f, 0.09f, 0.5f) }, MaterialOverride = wood, Position = new Vector3(0, 0, 0.05f), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        gun.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.02f, BottomRadius = 0.02f, Height = 0.6f }, MaterialOverride = metal, Position = new Vector3(0, 0.03f, -0.45f), RotationDegrees = new Vector3(90, 0, 0), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        return gun;
    }
}
