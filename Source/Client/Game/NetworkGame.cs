using System.Collections.Generic;
using System.Linq;
using Godot;
using QuemMuge.Client.Cameras;
using QuemMuge.Client.Net;
using QuemMuge.Client.World;
using QuemMuge.Shared;
using QuemMuge.Shared.Net;

namespace QuemMuge.Client.Game;

/// <summary>
/// A partida em rede vista neste PC: mapa (da semente da sala), o jogador local com
/// previsão, os outros jogadores interpolados e, para espectadores, a câmara de
/// espectador (sempre em 3.ª pessoa, mesmo a seguir o Caçador).
/// </summary>
public partial class NetworkGame : Node3D
{
    public GameClient Client { get; }
    public LocalPlayer Player { get; private set; }
    public WorldMap Map { get; private set; }
    public IReadOnlyDictionary<int, RemoteActor> Remotes => _remotes;
    public bool IsSpectator => Client.Me?.PlayingAs == Team.Spectator;
    /// <summary>Jogador que o espectador está a ver.</summary>
    public int SpectatingId { get; private set; }

    /// <summary>Pedido para voltar ao lobby/menu (tratado pela App).</summary>
    public event System.Action LeaveRequested;

    private readonly Dictionary<int, RemoteActor> _remotes = new();
    private MatchSettings _settings;
    private CameraRig _rig;
    private Label _hud;
    private Label _overlay;
    private Control _menu;
    private Button _endButton;
    private float _latestServerTime;
    private double _latestReceivedAt;

    public NetworkGame(GameClient client) => Client = client;

    public override void _Ready()
    {
        Name = "Partida";
        var room = Client.Room;
        _settings = MatchSettings.FromJson(room.SettingsJson);
        Map = new WorldMap(room.Seed);
        AddChild(MapBuilder.Build(Map));
        _rig = new CameraRig { Name = "Camara" };
        AddChild(_rig);
        _rig.GroundHeight = Map.HeightAt;
        BuildUi();
        Client.SnapshotReceived += OnSnapshot;
        Client.ReconnectStateChanged += UpdateOverlay;
        if (IsSpectator) _rig.SetThirdPerson(1.5f);
        Input.MouseMode = Input.MouseModeEnum.Captured;
    }

    public override void _ExitTree()
    {
        Client.SnapshotReceived -= OnSnapshot;
        Client.ReconnectStateChanged -= UpdateOverlay;
        Input.MouseMode = Input.MouseModeEnum.Visible;
    }

    private MemberInfo Member(int id) => Client.Room?.Members.FirstOrDefault(m => m.Id == id);

    private void OnSnapshot()
    {
        _latestServerTime = Client.SnapshotTime;
        _latestReceivedAt = Time.GetTicksMsec() / 1000.0;
        foreach (var (id, state) in Client.SnapshotActors)
        {
            if (id == Client.PlayerId && !IsSpectator)
            {
                if (Player == null) CreateLocalPlayer(state);
                continue;
            }
            if (!_remotes.TryGetValue(id, out var actor))
            {
                var m = Member(id);
                if (m == null) continue;
                var role = m.PlayingAs == Team.Hunter ? Role.Hunter : Role.Animal;
                var species = SpeciesCatalog.Get(m.SpeciesId);
                actor = RemoteActor.Create(id, role, species, m.Variant);
                actor.RunSpeed = role == Role.Hunter ? _settings.HunterSpeed : _settings.AnimalSpeed;
                _remotes[id] = actor;
                AddChild(actor);
            }
            actor.Push(Client.SnapshotTime, state);
        }
        foreach (int gone in _remotes.Keys.Where(k => !Client.SnapshotActors.ContainsKey(k)).ToList())
        {
            _remotes[gone].QueueFree();
            _remotes.Remove(gone);
        }
        if (IsSpectator && (SpectatingId == 0 || !_remotes.ContainsKey(SpectatingId))) CycleSpectator(1);
    }

    private void CreateLocalPlayer(MoverState state)
    {
        var me = Client.Me;
        var role = me.PlayingAs == Team.Hunter ? Role.Hunter : Role.Animal;
        var session = new NetSession(Client, Map, _settings, role, SpeciesCatalog.Get(me.SpeciesId), me.Variant, state);
        Player = LocalPlayer.Create(session, _rig);
        AddChild(Player);
        UpdateHud();
    }

    /// <summary>Espectador: muda para o jogador seguinte/anterior.</summary>
    public void CycleSpectator(int dir)
    {
        var ids = _remotes.Keys.OrderBy(k => k).ToList();
        if (ids.Count == 0) { SpectatingId = 0; return; }
        int i = ids.IndexOf(SpectatingId);
        i = i < 0 ? 0 : ((i + dir) % ids.Count + ids.Count) % ids.Count;
        SpectatingId = ids[i];
        _rig.SetThirdPerson(_remotes[SpectatingId].Height);
        UpdateHud();
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        float serverNow = _latestServerTime + (float)(Time.GetTicksMsec() / 1000.0 - _latestReceivedAt);
        foreach (var a in _remotes.Values) a.Render(serverNow, dt);
        if (IsSpectator && _remotes.TryGetValue(SpectatingId, out var target))
            _rig.Follow(target.GlobalPosition, dt);
    }

    // ---------- Interface ----------

    private void BuildUi()
    {
        var ui = new CanvasLayer { Name = "UI" };
        AddChild(ui);
        _hud = OutlinedLabel(new Vector2(16, 12));
        ui.AddChild(_hud);
        _overlay = OutlinedLabel(new Vector2(16, 60));
        _overlay.AddThemeColorOverride("font_color", new Color(1, 0.6f, 0.4f));
        ui.AddChild(_overlay);

        var panel = new PanelContainer { Visible = false };
        var box = new VBoxContainer { CustomMinimumSize = new Vector2(260, 0) };
        panel.AddChild(box);
        box.AddChild(new Label { Text = "Menu", HorizontalAlignment = HorizontalAlignment.Center });
        var resume = new Button { Text = "Continuar" };
        resume.Pressed += () => ShowMenu(false);
        box.AddChild(resume);
        var end = _endButton = new Button { Text = "Terminar partida (anfitrião)" };
        end.Pressed += () => { Client.EndMatch(); ShowMenu(false); };
        box.AddChild(end);
        var leave = new Button { Text = "Sair da sala" };
        leave.Pressed += () => LeaveRequested?.Invoke();
        box.AddChild(leave);
        ui.AddChild(panel);
        _menu = panel;
        UpdateHud();
        UpdateOverlay();
    }

    private static Label OutlinedLabel(Vector2 pos)
    {
        var l = new Label { Position = pos };
        l.AddThemeColorOverride("font_color", Colors.White);
        l.AddThemeColorOverride("font_outline_color", Colors.Black);
        l.AddThemeConstantOverride("outline_size", 6);
        return l;
    }

    private void UpdateHud()
    {
        if (_hud == null || Client.Room == null) return;
        var me = Client.Me;
        string role = me?.PlayingAs switch
        {
            Team.Hunter => "Caçador",
            Team.Animal => $"Animal: {SpeciesCatalog.Get(me.SpeciesId)?.Name}",
            _ => "Espectador",
        };
        string spect = IsSpectator && SpectatingId != 0 ? $" · a ver {Member(SpectatingId)?.Name} (Q/E muda)" : "";
        _hud.Text = $"Sala {Client.Room.Code} · {role}{spect} · Esc menu";
    }

    private void UpdateOverlay()
    {
        if (_overlay == null) return;
        _overlay.Text = Client.Status == ClientStatus.Reconnecting ? "Ligação perdida — a tentar voltar a ligar…" : "";
    }

    private void ShowMenu(bool show)
    {
        _menu.Visible = show;
        _menu.Position = (GetViewport().GetVisibleRect().Size - _menu.GetCombinedMinimumSize()) / 2;
        _endButton.Visible = Client.IsHost;
        Input.MouseMode = show ? Input.MouseModeEnum.Visible : Input.MouseModeEnum.Captured;
        if (Player != null) Player.InputEnabled = !show;
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventKey k && k.Pressed && !k.Echo)
        {
            if (k.Keycode == Key.Escape) ShowMenu(!_menu.Visible);
            else if (IsSpectator && k.Keycode == Key.E) CycleSpectator(1);
            else if (IsSpectator && k.Keycode == Key.Q) CycleSpectator(-1);
        }
        else if (e is InputEventMouseButton b && b.Pressed && b.ButtonIndex == MouseButton.Left && !_menu.Visible)
            Input.MouseMode = Input.MouseModeEnum.Captured;
        else if (IsSpectator && e is InputEventMouseMotion m && Input.MouseMode == Input.MouseModeEnum.Captured)
            _rig.ApplyMouse(m.Relative);
    }
}
