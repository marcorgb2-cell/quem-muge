using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using QuemMuge.Client.Actors;
using QuemMuge.Client.Cameras;
using QuemMuge.Client.Net;
using QuemMuge.Client.World;
using QuemMuge.Server;
using QuemMuge.Shared;

namespace QuemMuge.Client.Game;

/// <summary>
/// Modo de teste da fase 2: um mapa com servidor local, onde se escolhe ser Caçador ou um
/// Animal e se experimenta o movimento e as câmaras. Inclui um mostruário com uma figura
/// de cada espécie (parada) para ver os modelos. Na fase 3 o menu principal substitui
/// este modo; o mapa, o jogador e as câmaras são os mesmos.
///
/// Automação (capturas/testes): --qm-papel=cacador | animal:&lt;id&gt;,
/// --qm-mover=x,y [--qm-correr], --qm-cam=yaw,pitch, --qm-frames=N, --qm-screenshot=&lt;png&gt;.
/// </summary>
public partial class SandboxGame : Node3D
{
    public const int Seed = 20261209;
    public const int LocalId = 1;

    public LocalPlayer Player { get; private set; }
    public LocalSession Session { get; private set; }
    public WorldMap Map { get; private set; }

    private CameraRig _rig;
    private Node3D _showcase;
    private Control _picker;
    private Label _help;
    private readonly MatchSettings _settings = MatchSettings.Defaults();

    private Dictionary<string, string> _args;

    public override void _Ready()
    {
        _args = OS.GetCmdlineUserArgs().Where(a => a.StartsWith("--qm-"))
            .Select(a => a[5..].Split('=', 2))
            .ToDictionary(p => p[0], p => p.Length > 1 ? p[1] : "");

        InputSetup.Ensure();
        Map = new WorldMap(Seed);
        var mapRoot = MapBuilder.Build(Map);
        AddChild(mapRoot);
        _rig = new CameraRig { Name = "Camara" };
        AddChild(_rig);
        BuildUi();

        string role = _args.GetValueOrDefault("papel", "animal:lobo");
        StartAs(role);
        if (!_args.ContainsKey("papel") && !_args.ContainsKey("screenshot")) ShowPicker(true);
        else Input.MouseMode = Input.MouseModeEnum.Visible;

        if (_args.TryGetValue("mover", out var mv))
        {
            var xy = mv.Split(',').Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
            Player.ScriptedMove = new Vector2(xy[0], xy[1]);
            Player.ScriptedRun = _args.ContainsKey("correr");
        }
        if (_args.TryGetValue("cam", out var cam))
        {
            var yp = cam.Split(',').Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
            _rig.Yaw = yp[0];
            _rig.Pitch = yp[1];
        }
        if (_args.TryGetValue("vista", out var vista)) PlaceViewCamera(vista);
        // --qm-acao=<estilo>: todos os animais do mostruário fazem essa ação (capturas das animações).
        if (_args.TryGetValue("acao", out var acao) && Enum.TryParse<ActionStyle>(acao, true, out var style))
            foreach (var a in _showcase.GetChildren().OfType<AnimalVisual>()) a.StartAction(style, 9999f);
        // --qm-hora=<0–24> ou manha|meiodia|fimdetarde|noite: hora do dia fixa (capturas da iluminação).
        if (_args.TryGetValue("hora", out var hora) && mapRoot.GetNodeOrNull<World.DayLighting>("HoraDoDia") is World.DayLighting light)
        {
            float h = hora switch
            {
                "manha" => DayCycle.MorningHour, "meiodia" => DayCycle.NoonHour,
                "fimdetarde" => DayCycle.EveningHour, "noite" => DayCycle.NightHour,
                _ => float.Parse(hora, System.Globalization.CultureInfo.InvariantCulture),
            };
            light.HourSource = () => h;
        }
        if (_args.ContainsKey("porta-aberta"))
            foreach (var d in FindChildren("*", nameof(CabinDoor), true, false)) ((CabinDoor)d).ForceOpen = true;
        if (_args.TryGetValue("screenshot", out var shot)) _ = CaptureAndQuit(shot, int.Parse(_args.GetValueOrDefault("frames", "90")));
    }

    /// <summary>Recomeça o teste com outro papel: "cacador" ou "animal:&lt;espécie&gt;".</summary>
    public void StartAs(string role)
    {
        Player?.QueueFree();
        _showcase?.QueueFree();

        var sim = new GameSimulation(Seed, _settings);
        if (role.StartsWith("animal:"))
        {
            string id = role["animal:".Length..];
            if (!SpeciesCatalog.Exists(id)) id = "lobo";
            sim.AddPlayer(LocalId, Role.Animal, id);
        }
        else sim.AddPlayer(LocalId, Role.Hunter);

        Session = new LocalSession(sim, LocalId);
        Player = LocalPlayer.Create(Session, _rig);
        AddChild(Player);

        _showcase = BuildShowcase(sim.Players[LocalId].State);
        AddChild(_showcase);
        _help.Text = Player.Role == Role.Hunter
            ? "CAÇADOR (1.ª pessoa) — WASD mover · Shift correr · rato olhar · Tab mudar papel · Esc libertar rato"
            : $"ANIMAL: {Player.Species.Name} (3.ª pessoa) — WASD mover · Shift correr · rato rodar câmara · roda zoom · Tab mudar papel · Esc libertar rato";
    }

    /// <summary>Uma figura parada de cada espécie em semicírculo à frente do ponto de partida.</summary>
    private Node3D BuildShowcase(MoverState start)
    {
        var root = new Node3D { Name = "Mostruario" };
        var list = SpeciesCatalog.All.SelectMany(s => Enumerable.Range(0, s.Models.Length).Select(v => (s, v))).ToList();
        Vector2 fwd = Movement.Forward(start.Yaw);
        Vector2 center = start.Position + fwd * 9f;
        for (int i = 0; i < list.Count; i++)
        {
            var (s, v) = list[i];
            float a = (i - (list.Count - 1) / 2f) * 0.22f;
            Vector2 dir = Movement.WorldDirection(new Vector2(MathF.Sin(a), MathF.Cos(a)), start.Yaw);
            Vector2 p = Map.ResolveCollisions(start.Position + dir * 9f, s.Radius);
            var animal = AnimalVisual.Create(s, v);
            animal.Position = new Vector3(p.X, Map.HeightAt(p), p.Y);
            animal.Rotation = new Vector3(0, Movement.YawOf(start.Position - p), 0);
            root.AddChild(animal);
        }
        return root;
    }

    private void BuildUi()
    {
        var ui = new CanvasLayer { Name = "UI" };
        AddChild(ui);
        _help = new Label { Position = new Vector2(16, 12) };
        _help.AddThemeColorOverride("font_color", Colors.White);
        _help.AddThemeColorOverride("font_outline_color", Colors.Black);
        _help.AddThemeConstantOverride("outline_size", 6);
        ui.AddChild(_help);
        var tag = new Label { Text = "Modo de teste — fase 2 (servidor local)", Position = new Vector2(16, 38) };
        tag.AddThemeColorOverride("font_color", new Color(1, 0.9f, 0.5f));
        tag.AddThemeColorOverride("font_outline_color", Colors.Black);
        tag.AddThemeConstantOverride("outline_size", 6);
        ui.AddChild(tag);

        var panel = new PanelContainer { Name = "EscolherPapel" };
        panel.SetAnchorsPreset(Control.LayoutPreset.Center);
        var box = new VBoxContainer { CustomMinimumSize = new Vector2(320, 0) };
        panel.AddChild(box);
        box.AddChild(new Label { Text = "Escolhe o papel para testar", HorizontalAlignment = HorizontalAlignment.Center });
        var hunterBtn = new Button { Text = "Caçador (1.ª pessoa)" };
        hunterBtn.Pressed += () => { StartAs("cacador"); ShowPicker(false); };
        box.AddChild(hunterBtn);
        var grid = new GridContainer { Columns = 3 };
        box.AddChild(grid);
        foreach (var s in SpeciesCatalog.All)
        {
            var b = new Button { Text = s.Name, CustomMinimumSize = new Vector2(100, 0) };
            string id = s.Id;
            b.Pressed += () => { StartAs("animal:" + id); ShowPicker(false); };
            grid.AddChild(b);
        }
        ui.AddChild(panel);
        _picker = panel;
        _picker.Visible = false;
        // Centrar depois do primeiro layout.
        panel.Resized += () => panel.Position = (GetViewport().GetVisibleRect().Size - panel.Size) / 2;
    }

    private void ShowPicker(bool show)
    {
        _picker.Visible = show;
        Input.MouseMode = show ? Input.MouseModeEnum.Visible : Input.MouseModeEnum.Captured;
        if (show) _picker.Position = (GetViewport().GetVisibleRect().Size - _picker.Size) / 2;
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventKey k && k.Pressed && !k.Echo)
        {
            if (k.Keycode == Key.Escape) Input.MouseMode = Input.MouseModeEnum.Visible;
            else if (k.Keycode == Key.Tab) ShowPicker(!_picker.Visible);
        }
        else if (e is InputEventMouseButton b && b.Pressed && b.ButtonIndex == MouseButton.Left && !_picker.Visible)
            Input.MouseMode = Input.MouseModeEnum.Captured;
    }

    /// <summary>
    /// Capturas: câmara fixa "referência,dx,dy,dz,ax,ay,az" (posição e ponto para onde olha, relativos
    /// à referência). Referências: cabana (centro, chão), lago (lago grande, água), riacho (meio),
    /// o nome de um <see cref="FeatureKind"/> (o primeiro desse tipo) ou abs (coordenadas do mundo).
    /// </summary>
    private void PlaceViewCamera(string spec)
    {
        var parts = spec.Split(',');
        var v = parts.Skip(1).Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
        Vector3 origin = parts[0] switch
        {
            "cabana" => new Vector3(Map.Cabin.Center.X, Map.Cabin.Floor, Map.Cabin.Center.Y),
            "lago" => new Vector3(Map.Lakes[0].Center.X, Map.Lakes[0].WaterLevel, Map.Lakes[0].Center.Y),
            "riacho" => Ground(Map.Stream.Points[Map.Stream.Points.Count / 2]),
            "abs" => Vector3.Zero,
            _ => Ground(Map.Features.First(f => f.Kind.ToString() == parts[0]).Position),
        };
        var cam = new Camera3D { Name = "CamaraVista", Fov = 70 };
        AddChild(cam);
        cam.GlobalPosition = origin + new Vector3(v[0], v[1], v[2]);
        cam.LookAt(origin + new Vector3(v[3], v[4], v[5]));
        cam.Current = true;
        foreach (var n in FindChildren("*", "Label", true, false)) ((Label)n).Visible = false;
        GD.Print($"Vista {parts[0]} em {cam.GlobalPosition}");
    }

    private Vector3 Ground(Vector2 p) => new(p.X, Map.HeightAt(p), p.Y);

    private async Task CaptureAndQuit(string path, int frames)
    {
        for (int i = 0; i < frames; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        var img = GetViewport().GetTexture().GetImage();
        img?.SavePng(path);
        GD.Print($"Captura: {path} ({(img == null ? "falhou" : "ok")}); posição {Player.Mover.State.Position}; {Engine.GetFramesPerSecond():0} FPS");
        GetTree().Quit();
    }
}
