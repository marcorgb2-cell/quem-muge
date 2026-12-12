using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using QuemMuge.Client.Actors;
using QuemMuge.Client.Net;
using QuemMuge.Client.UI;
using QuemMuge.Shared;
using QuemMuge.Shared.Net;

namespace QuemMuge.Client.Game;

/// <summary>
/// Mini-missões no ecrã: lista privada (Tab), indicação "E — …" quando o animal está no sítio certo,
/// barra da ação em curso, e as animações/efeitos das ações de todos os Animais.
/// </summary>
public partial class NetworkGame
{
    private Label _missionTracker;
    private PanelContainer _missionPanel;
    private VBoxContainer _missionList;
    private Label _missionPrompt;
    private PanelContainer _actionPanel;
    private Label _actionLabel;
    private ProgressBar _actionBar;
    private int _promptMission = -1;
    private double _promptCheckAt;
    private double _requestUntil;
    private ActionInfo? _myAction;
    private double _myActionStart;
    private HashSet<int> _knownDone = new();
    private int _knownMissionsMatch = -1;
    private readonly Dictionary<int, Node3D> _actionFx = new();

    /// <summary>Automação/testes: missões cumpridas neste cliente e ações vistas de outros.</summary>
    public int MissionsCompletedHere { get; private set; }
    public int ActionsSeen { get; private set; }
    /// <summary>Ações de NPCs vistas (disfarce: os NPCs também fazem missões).</summary>
    public int NpcActionsSeen { get; private set; }
    /// <summary>Uma ação de um Animal começou a ser mostrada (automação: capturas).</summary>
    public event Action<ActionInfo> ActionShown;

    private bool MissionsActive => IsAnimal && !IsSpectator && Player != null && !InIntermission
                                   && Client.MissionsMatch == Client.Room?.MatchId;

    private void HookMissions(bool on)
    {
        if (on)
        {
            // A lista chega muitas vezes antes de este ecrã existir: parte do que já se sabe.
            if (Client.MissionsMatch == Client.Room?.MatchId)
            {
                _knownMissionsMatch = Client.MissionsMatch;
                _knownDone = Client.Missions.Where(m => m.done).Select(m => m.id).ToHashSet();
            }
            Client.MissionsChanged += OnMissionsChanged;
            Client.ActionStarted += OnActionStarted;
            Client.ActionEnded += OnActionEnded;
            Client.MissionRejected += OnMissionRejected;
        }
        else
        {
            Client.MissionsChanged -= OnMissionsChanged;
            Client.ActionStarted -= OnActionStarted;
            Client.ActionEnded -= OnActionEnded;
            Client.MissionRejected -= OnMissionRejected;
        }
    }

    private void BuildMissionsUi(CanvasLayer ui)
    {
        _missionTracker = OutlinedLabel(new Vector2(16, 36));
        _missionTracker.AddThemeColorOverride("font_color", new Color(1f, 0.9f, 0.55f));
        ui.AddChild(_missionTracker);

        _missionPanel = new PanelContainer { Visible = false };
        _missionPanel.AddThemeStyleboxOverride("panel", UiTheme.Box(new Color(0.05f, 0.07f, 0.06f, 0.9f), UiTheme.Gold, 10, 16));
        Place(_missionPanel, Control.LayoutPreset.CenterLeft, 24, -170, 560, 170);
        _missionList = new VBoxContainer();
        _missionList.AddThemeConstantOverride("separation", 6);
        _missionPanel.AddChild(_missionList);
        ui.AddChild(_missionPanel);

        _missionPrompt = OutlinedLabel(Vector2.Zero);
        _missionPrompt.AddThemeFontSizeOverride("font_size", 22);
        _missionPrompt.AddThemeColorOverride("font_color", new Color(1f, 0.92f, 0.5f));
        _missionPrompt.HorizontalAlignment = HorizontalAlignment.Center;
        Place(_missionPrompt, Control.LayoutPreset.Center, -400, 70, 400, 104);
        _missionPrompt.Visible = false;
        ui.AddChild(_missionPrompt);

        _actionPanel = new PanelContainer { Visible = false };
        _actionPanel.AddThemeStyleboxOverride("panel", UiTheme.Box(new Color(0.05f, 0.08f, 0.05f, 0.85f), new Color(0.6f, 0.9f, 0.5f, 0.6f), 8, 10));
        Place(_actionPanel, Control.LayoutPreset.Center, -230, 64, 230, 128);
        var box = new VBoxContainer();
        _actionLabel = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        _actionLabel.AddThemeFontSizeOverride("font_size", 18);
        box.AddChild(_actionLabel);
        _actionBar = new ProgressBar { CustomMinimumSize = new Vector2(0, 16), ShowPercentage = false };
        box.AddChild(_actionBar);
        _actionPanel.AddChild(box);
        ui.AddChild(_actionPanel);
    }

    // ---------- Pedidos ----------

    /// <summary>Tecla E: começa a missão indicada ou cancela a que está a decorrer.</summary>
    public bool Interact()
    {
        if (!MissionsActive || _menu.Visible) return false;
        if (_myAction != null) { Client.CancelMission(); return true; }
        if (Client.Now < _requestUntil) return false;
        UpdatePrompt(force: true);
        if (_promptMission < 0)
        {
            var pending = Client.Missions.Where(m => !m.done).ToList();
            if (pending.Count > 0) ShowToast("Aqui não há nenhuma das tuas missões (Tab para ver onde).", new Color(1f, 0.85f, 0.6f), 2.5f);
            return false;
        }
        Client.StartMission(_promptMission);
        _requestUntil = Client.Now + 1.0;
        Player.Frozen = true; // resposta imediata; o servidor confirma (ou recusa) a seguir
        return true;
    }

    /// <summary>Que missão pendente se pode fazer aqui (a mesma regra que o servidor usa).</summary>
    public int MissionHere()
    {
        if (!MissionsActive) return -1;
        var pos = Player.Mover.State.Position;
        foreach (var (id, done) in Client.Missions)
        {
            if (done) continue;
            var m = MissionCatalog.Get(id);
            if (m != null && MissionCatalog.TargetNear(m, Map, pos, Player.Species.Radius) != null) return id;
        }
        return -1;
    }

    private void UpdatePrompt(bool force = false)
    {
        if (!force && Client.Now < _promptCheckAt) return;
        _promptCheckAt = Client.Now + 0.2;
        _promptMission = _myAction == null ? MissionHere() : -1;
    }

    // ---------- Mensagens do servidor ----------

    private void OnMissionsChanged()
    {
        if (Client.MissionsMatch != Client.Room?.MatchId) return;
        var done = Client.Missions.Where(m => m.done).Select(m => m.id).ToHashSet();
        if (_knownMissionsMatch == Client.MissionsMatch)
            foreach (int id in done.Where(d => !_knownDone.Contains(d)))
            {
                MissionsCompletedHere++;
                string pts = _settings.MissionPoints > 0 ? $"  +{_settings.MissionPoints} pontos" : "";
                ShowToast($"Missão cumprida: {MissionCatalog.Get(id)?.Name}!{pts}", new Color(0.55f, 1f, 0.5f), 3.5f);
                GD.Print($"[missao] cumprida {id} ({done.Count}/{Client.Missions.Count})");
            }
        else GD.Print($"[missao] recebidas: {string.Join(", ", Client.Missions.Select(m => m.id))}");
        _knownDone = done;
        _knownMissionsMatch = Client.MissionsMatch;
        _promptCheckAt = 0;
    }

    private void OnMissionRejected(string why)
    {
        _requestUntil = 0;
        if (Player != null && _myAction == null) Player.Frozen = false;
        ShowToast(why, new Color(1f, 0.6f, 0.4f), 3f);
        GD.Print($"[missao] recusada: {why}");
    }

    /// <summary>Quem está a fazer a ação: o jogador local, outro jogador ou um NPC (os NPCs também fazem missões).</summary>
    private RemoteActor ActorOf(int id) => _remotes.GetValueOrDefault(id) ?? _npcs.GetValueOrDefault(id);

    private AnimalVisual BodyOf(int playerId) =>
        playerId == Client.PlayerId ? Player?.AnimalBody : ActorOf(playerId)?.AnimalBody;

    private void OnActionStarted(ActionInfo a)
    {
        var m = MissionCatalog.Get(a.MissionId);
        if (m == null) return;
        if (a.PlayerId == Client.PlayerId)
        {
            _myAction = a;
            _myActionStart = Client.Now;
            _requestUntil = 0;
            if (Player != null) Player.Frozen = true;
            GD.Print($"[missao] a fazer {a.MissionId} ({a.Duration:0.0} s)");
        }
        else if (a.PlayerId >= NetConfig.NpcIdBase) { NpcActionsSeen++; GD.Print($"[npc] #{a.PlayerId - NetConfig.NpcIdBase} {m.Doing}"); }
        else ActionsSeen++;
        if (a.PlayerId < NetConfig.NpcIdBase) ActionShown?.Invoke(a);
        BodyOf(a.PlayerId)?.StartAction(m.Style, a.Duration);
        StartActionFx(a, m);
    }

    private void OnActionEnded(int playerId, bool completed)
    {
        BodyOf(playerId)?.StopAction();
        if (_actionFx.Remove(playerId, out var fx) && GodotObject.IsInstanceValid(fx)) fx.QueueFree();
        if (playerId != Client.PlayerId) return;
        _myAction = null;
        if (Player != null) Player.Frozen = false;
        if (!completed) ShowToast("Missão interrompida.", new Color(1f, 0.8f, 0.5f), 2f);
        _promptCheckAt = 0;
    }

    // ---------- Ecrã ----------

    private void UpdateMissionsUi()
    {
        if (_missionTracker == null) return;
        bool active = MissionsActive;
        if (!active && Player != null && _myAction != null) { _myAction = null; Player.Frozen = false; }
        if (Player != null && _myAction == null && _requestUntil > 0 && Client.Now > _requestUntil) { _requestUntil = 0; Player.Frozen = false; }

        int total = Client.Missions.Count, done = Client.Missions.Count(m => m.done);
        _missionTracker.Visible = active && total > 0;
        _missionTracker.Text = done == total ? $"Missões: {done}/{total} — todas cumpridas!" : $"Missões: {done}/{total}  (Tab para ver)";

        UpdatePrompt();
        var pm = active && _myAction == null ? MissionCatalog.Get(_promptMission) : null;
        _missionPrompt.Visible = pm != null && !_menu.Visible;
        if (pm != null) _missionPrompt.Text = $"E — {pm.Name}";

        _actionPanel.Visible = active && _myAction != null;
        if (_myAction is ActionInfo a)
        {
            var m = MissionCatalog.Get(a.MissionId);
            float k = (float)Math.Clamp((Client.Now - _myActionStart) / a.Duration, 0, 1);
            _actionLabel.Text = $"{m?.Doing}…   (E cancela)";
            _actionBar.Value = k * 100;
        }

        bool show = active && Input.IsActionPressed(InputSetup.Missions) && !_menu.Visible || ForceMissionPanel && active;
        if (show && (!_missionPanel.Visible || Client.Now >= _missionPanelRefresh)) RefreshMissionPanel();
        _missionPanel.Visible = show;
    }

    /// <summary>Automação (capturas): mostra o painel das missões sem premir Tab.</summary>
    public bool ForceMissionPanel { get; set; }
    private double _missionPanelRefresh;

    private void RefreshMissionPanel()
    {
        _missionPanelRefresh = Client.Now + 0.25;
        foreach (Node c in _missionList.GetChildren()) { _missionList.RemoveChild(c); c.QueueFree(); }
        _missionList.AddChild(UiTheme.Title("As tuas missões (só tu as vês)", 19));
        var pos = Player.Mover.State.Position;
        foreach (var (id, done) in Client.Missions)
        {
            var m = MissionCatalog.Get(id);
            if (m == null) continue;
            var row = new VBoxContainer();
            row.AddThemeConstantOverride("separation", 0);
            var name = new Label { Text = (done ? "✔  " : "•  ") + m.Name };
            name.AddThemeFontSizeOverride("font_size", 17);
            name.AddThemeColorOverride("font_color", done ? new Color(0.55f, 0.95f, 0.5f) : Colors.White);
            row.AddChild(name);
            string where = done ? "cumprida" : $"{m.Where} · {Direction(pos, MissionCatalog.Nearest(m, Map, pos))}";
            var hint = UiTheme.Hint("     " + where);
            row.AddChild(hint);
            if (done) row.Modulate = new Color(1, 1, 1, 0.7f);
            _missionList.AddChild(row);
        }
        _missionList.AddChild(UiTheme.Hint(_settings.MissionPoints > 0
            ? $"Cada missão: +{_settings.MissionPoints} pontos. Vai ao sítio certo e carrega em E (ficas parado; cuidado com o Caçador!)."
            : "Vai ao sítio certo e carrega em E (ficas parado; cuidado com o Caçador!)."));
    }

    /// <summary>"a 34 m, à frente e à direita" (em relação para onde a câmara olha).</summary>
    private string Direction(Vector2 from, Vector2? to)
    {
        if (to is not Vector2 t) return "não há neste mapa";
        var d = t - from;
        float dist = d.Length();
        if (dist < 2f) return "estás lá!";
        float diff = Mathf.Wrap(Movement.YawOf(d / dist) - _rig.Yaw, -MathF.PI, MathF.PI); // + = esquerda
        float deg = Mathf.RadToDeg(diff);
        string dir = Math.Abs(deg) < 25 ? "em frente" : Math.Abs(deg) > 155 ? "atrás de ti"
            : deg > 0 ? (deg < 70 ? "à frente, à esquerda" : deg < 110 ? "à esquerda" : "atrás, à esquerda")
            : (deg > -70 ? "à frente, à direita" : deg > -110 ? "à direita" : "atrás, à direita");
        return $"a {dist:0} m, {dir}";
    }

    // ---------- Efeitos das ações (visíveis para todos) ----------

    private void StartActionFx(ActionInfo a, MissionDef m)
    {
        if (_actionFx.Remove(a.PlayerId, out var old) && GodotObject.IsInstanceValid(old)) old.QueueFree();
        Node3D body = a.PlayerId == Client.PlayerId ? Player : ActorOf(a.PlayerId);
        if (body == null) return;
        var sp = (body as LocalPlayer)?.Species ?? (body as RemoteActor)?.Species;
        float h = sp?.Height ?? 1f;
        Vector3 front = body.GlobalPosition + new Vector3(-MathF.Sin(a.Yaw), 0, -MathF.Cos(a.Yaw)) * (sp?.Radius ?? 0.4f) * 1.6f;
        Node3D fx = m.Style switch
        {
            ActionStyle.Dig => Dust(front, new Color(0.42f, 0.3f, 0.18f), a.Duration, 5f, 0.07f),
            ActionStyle.Roll when m.Feature == FeatureKind.MudPit => Dust(body.GlobalPosition, new Color(0.3f, 0.2f, 0.1f), a.Duration, 7f, 0.08f),
            ActionStyle.Roll => Dust(body.GlobalPosition, new Color(0.78f, 0.68f, 0.5f), a.Duration, 9f, 0.16f),
            ActionStyle.Wade or ActionStyle.Fish or ActionStyle.Drink =>
                Dust(m.Style == ActionStyle.Drink ? front : body.GlobalPosition + Vector3.Up * 0.05f, new Color(0.85f, 0.93f, 1f, 0.9f), a.Duration, m.Style == ActionStyle.Drink ? 3f : 8f, 0.06f),
            ActionStyle.Scratch => Dust(body.GlobalPosition + Vector3.Up * h * 1.8f, new Color(0.35f, 0.6f, 0.2f), a.Duration, 3f, 0.09f, falling: true),
            ActionStyle.Kick => FallingBranch(a.Target, a.Duration),
            _ => null,
        };
        if (fx != null) _actionFx[a.PlayerId] = fx;
    }

    /// <summary>Partículas contínuas durante a ação (terra, lama, pó, salpicos ou folhas).</summary>
    private Node3D Dust(Vector3 at, Color color, float duration, float rate, float size, bool falling = false)
    {
        var mat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            VertexColorUseAsAlbedo = true,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
        };
        var fade = new Gradient();
        fade.SetColor(0, Colors.White);
        fade.SetColor(1, new Color(1, 1, 1, 0));
        var p = new CpuParticles3D
        {
            Amount = Math.Max(4, (int)(rate * 1.2f)),
            Lifetime = falling ? 1.6f : 0.9f,
            Mesh = new QuadMesh { Size = Vector2.One * size, Material = mat },
            Direction = falling ? Vector3.Down : Vector3.Up,
            Spread = falling ? 30f : 50f,
            InitialVelocityMin = falling ? 0.2f : 0.8f,
            InitialVelocityMax = falling ? 0.6f : 2.2f,
            Gravity = new Vector3(0, falling ? -1.2f : -5f, 0),
            EmissionShape = CpuParticles3D.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = falling ? 0.8f : 0.35f,
            ScaleAmountMin = 0.6f,
            ScaleAmountMax = 1.4f,
            Color = color,
            ColorRamp = fade,
        };
        AddChild(p);
        p.GlobalPosition = at;
        p.Emitting = true;
        GetTree().CreateTimer(duration).Timeout += () => { if (GodotObject.IsInstanceValid(p)) p.Emitting = false; };
        GetTree().CreateTimer(duration + 2.0).Timeout += () => { if (GodotObject.IsInstanceValid(p)) p.QueueFree(); };
        return p;
    }

    /// <summary>Derrubar um ramo seco: a meio da ação um ramo cai da árvore.</summary>
    private Node3D FallingBranch(Vector3 tree, float duration)
    {
        var root = new Node3D { Name = "RamoSeco" };
        AddChild(root);
        root.GlobalPosition = tree + Vector3.Up * 2.6f;
        var mat = new StandardMaterial3D { AlbedoColor = new Color(0.36f, 0.27f, 0.2f), Roughness = 1f };
        var branch = new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = 0.035f, BottomRadius = 0.06f, Height = 1.3f, Material = mat, RadialSegments = 6 },
            Position = new Vector3(0.6f, 0, 0),
            RotationDegrees = new Vector3(0, 0, 70),
        };
        root.AddChild(branch);
        var tw = root.CreateTween();
        tw.TweenInterval(duration * 0.55);
        tw.TweenProperty(root, "global_position:y", tree.Y + 0.08f, 0.55).SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.In);
        tw.Parallel().TweenProperty(branch, "rotation_degrees:z", 92f, 0.55);
        tw.TweenInterval(4.0);
        tw.TweenCallback(Callable.From(root.QueueFree));
        return null; // fica no chão uns segundos mesmo depois da ação
    }
}
