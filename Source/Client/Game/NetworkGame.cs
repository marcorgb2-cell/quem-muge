using System.Collections.Generic;
using System.Linq;
using Godot;
using QuemMuge.Client.Audio;
using QuemMuge.Client.Cameras;
using QuemMuge.Client.UI;
using QuemMuge.Client.Net;
using QuemMuge.Client.World;
using QuemMuge.Shared;
using QuemMuge.Shared.Net;

namespace QuemMuge.Client.Game;

/// <summary>
/// A partida em rede vista neste PC: mapa (da semente da sala), o jogador local com
/// previsão, os outros jogadores e os NPCs interpolados e, para espectadores, a câmara de
/// espectador (sempre em 3.ª pessoa, mesmo a seguir o Caçador). As regras estão em NetworkGameRules.cs.
/// </summary>
public partial class NetworkGame : Node3D
{
    public GameClient Client { get; }
    public LocalPlayer Player { get; private set; }
    public WorldMap Map { get; private set; }
    public IReadOnlyDictionary<int, RemoteActor> Remotes => _remotes;
    /// <summary>Espectador: entrou a meio, ficou de fora, ou é um Animal que foi apanhado.</summary>
    public bool IsSpectator => Client.Me?.PlayingAs == Team.Spectator || (Client.Me?.PlayingAs == Team.Animal && !Client.IsAlive(Client.PlayerId));
    /// <summary>Jogador que o espectador está a ver.</summary>
    public int SpectatingId { get; private set; }

    /// <summary>Pedido para voltar ao lobby/menu (tratado pela App).</summary>
    public event System.Action LeaveRequested;
    public event System.Action<UI.SettingsTab> SettingsRequested;
    public VoiceChat Voice { get; }

    private readonly Dictionary<int, RemoteActor> _remotes = new();
    private MatchSettings _settings;
    private CameraRig _rig;
    private Label _hud;
    private Label _overlay;
    private Control _menu;
    private Button _endButton;
    private AudioListener3D _listener;
    private MicMeter _meter;
    private Label _micLabel;
    private PanelContainer _challengePanel;
    private Label _challengeLabel;
    private ProgressBar _challengeBar;
    private Label _toast;
    private double _toastUntil;
    private PanelContainer _help;
    private Label _helpText;
    private double _helpUntil;
    private float _latestServerTime;
    private double _latestReceivedAt;

    public NetworkGame(GameClient client, VoiceChat voice)
    {
        Client = client;
        Voice = voice;
    }

    public override void _Ready()
    {
        Name = "Partida";
        var room = Client.Room;
        _settings = MatchSettings.FromJson(room.SettingsJson);
        Map = new WorldMap(room.Seed);
        var mapRoot = MapBuilder.Build(Map);
        AddChild(mapRoot);
        // Hora do dia: a mesma para todos (vem do servidor e avança sozinha).
        if (mapRoot.GetNodeOrNull<World.DayLighting>("HoraDoDia") is World.DayLighting day)
            Lighting = day;
        if (Lighting != null)
            Lighting.HourSource = () => Client.HasDayTime ? Client.DayHour : DayCycle.NoonHour;
        _rig = new CameraRig { Name = "Camara" };
        AddChild(_rig);
        _rig.GroundHeight = Map.HeightAt;
        BuildUi();
        Client.SnapshotReceived += OnSnapshot;
        Client.ReconnectStateChanged += UpdateOverlay;
        Client.ChallengeFinished += OnChallengeFinished;
        Client.ChallengeChanged += OnChallengeChanged;
        Client.HighlightsChanged += OnHighlightsChanged;
        Client.ShotFired += OnShot;
        Client.PoopDropped += OnPoop;
        Client.NpcCalled += OnNpcCall;
        Client.RoundEnded += OnRoundEnded;
        HookMissions(true);
        HookTools(true);
        if (IsSpectator) _rig.SetThirdPerson(1.5f);

        // Voz: cada jogador fala da sua posição; o "ouvido" está no próprio jogador.
        _listener = new AudioListener3D { Name = "Ouvido" };
        AddChild(_listener);
        _listener.MakeCurrent();
        Voice.ProximityRadius = _settings.ProximityRadius;
        Voice.RecordingThreshold = _settings.MinSoundIntensity;
        Voice.AnchorFor = id => _remotes.GetValueOrDefault(id);
        Voice.EnsureMic();
        Input.MouseMode = Input.MouseModeEnum.Captured;
    }

    public override void _ExitTree()
    {
        Client.SnapshotReceived -= OnSnapshot;
        Client.ReconnectStateChanged -= UpdateOverlay;
        Client.ChallengeFinished -= OnChallengeFinished;
        Client.ChallengeChanged -= OnChallengeChanged;
        Client.HighlightsChanged -= OnHighlightsChanged;
        Client.ShotFired -= OnShot;
        Client.RoundEnded -= OnRoundEnded;
        Client.PoopDropped -= OnPoop;
        Client.NpcCalled -= OnNpcCall;
        HookMissions(false);
        HookTools(false);
        Voice.AnchorFor = null;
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
        UpdateNpcs();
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
        Client.SetSpectateTarget(SpectatingId); // o espectador ouve à volta de quem está a ver
        _rig.SetThirdPerson(_remotes[SpectatingId].Height);
        UpdateHud();
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        ExpirePoops();
        float serverNow = _latestServerTime + (float)(Time.GetTicksMsec() / 1000.0 - _latestReceivedAt);
        foreach (var a in _remotes.Values) a.Render(serverNow, dt);
        foreach (var a in _npcs.Values) a.Render(serverNow, dt);
        CheckDeath();
        if (IsSpectator && _remotes.TryGetValue(SpectatingId, out var target))
            _rig.Follow(target.GlobalPosition, dt);

        // Ouvido no jogador (ou em quem o espectador segue), virado para onde a câmara olha.
        Node3D ear = IsSpectator ? _remotes.GetValueOrDefault(SpectatingId) : Player;
        var cam = GetViewport().GetCamera3D();
        if (ear != null && cam != null)
            _listener.GlobalTransform = new Transform3D(cam.GlobalBasis, ear.GlobalPosition + Vector3.Up * 1.2f);

        UpdateAudioUi();
        UpdateRulesUi();
        UpdateMissionsUi();
        UpdateToolsUi();
    }

    // ---------- Som: medidor, desafios, destaques ----------

    private bool IsAnimal => Client.Me?.PlayingAs == Team.Animal;

    private void UpdateAudioUi()
    {
        if (_meter == null) return;
        _meter.Visible = IsAnimal && !IsSpectator;
        _meter.Level = Voice.MeterLevel;
        _meter.Live = Voice.MicLive;
        string mode = Voice.Prefs.Mode == MicMode.AlwaysOn ? "Microfone: sempre ligado" : $"Microfone: mantém {InputSetup.KeyName((Key)Voice.Prefs.TalkKey)} para falar";
        _micLabel.Text = Voice.Mic == null ? "Microfone desligado" : Voice.Mic is BlockedMicSource ? "Microfone não suportado — escolhe outro nas Definições (Esc)" : Voice.MicError ?? (Voice.Transmitting ? mode + " · a transmitir" : mode);

        var ch = Client.Challenge;
        _challengePanel.Visible = ch != null;
        if (ch != null)
        {
            double left = System.Math.Max(0, ch.Deadline - Client.Now);
            _challengeLabel.Text = $"DESAFIO DE SOM!  Faz barulho durante {ch.Required:0.0} s (pode ser aos bocados)  ·  {left:0} s";
            _challengeBar.Value = ch.Required <= 0 ? 0 : ch.Progress / ch.Required * 100;
        }
        _toast.Visible = Time.GetTicksMsec() / 1000.0 < _toastUntil && !InIntermission;
        _help.Visible = Time.GetTicksMsec() / 1000.0 < _helpUntil;
        if (_help.Visible)
            _helpText.Text = ControlsHelp.Text(IsSpectator ? "espectador" : Client.Me?.PlayingAs == Team.Hunter ? "cacador" : "animal") + "\nF1 — mostrar/esconder esta ajuda";
        foreach (var (id, a) in _remotes) a.SetHighlighted(Client.IsHighlighted(id));
    }

    private void ShowToast(string text, Color color, float seconds = 4)
    {
        _toast.Text = text;
        _toast.AddThemeColorOverride("font_color", color);
        _toastUntil = Time.GetTicksMsec() / 1000.0 + seconds;
    }

    private void OnChallengeChanged() { }

    private void OnChallengeFinished(bool ok)
    {
        if (ok) ShowToast("Desafio cumprido!", new Color(0.5f, 1f, 0.5f));
        else ShowToast($"Falhaste o desafio de som: o Caçador vê-te durante {_settings.FailHighlightSec:0} s!", new Color(1f, 0.45f, 0.35f), 6);
    }

    private void OnHighlightsChanged()
    {
        if (Client.Me?.PlayingAs == Team.Hunter && Client.Highlights.Count > 0)
            ShowToast("Um animal falhou o desafio de som: procura o feixe vermelho!", new Color(1f, 0.6f, 0.3f));
    }

    // ---------- Interface ----------

    private void BuildUi()
    {
        var ui = new CanvasLayer { Name = "UI" };
        AddChild(ui);
        BuildRulesUi(ui);
        BuildMissionsUi(ui);
        BuildToolsUi(ui);
        _hud = OutlinedLabel(new Vector2(16, 12));
        ui.AddChild(_hud);
        _overlay = OutlinedLabel(new Vector2(16, 84));
        _overlay.AddThemeColorOverride("font_color", new Color(1, 0.6f, 0.4f));
        ui.AddChild(_overlay);

        var panel = new PanelContainer { Visible = false };
        panel.AddThemeStyleboxOverride("panel", UiTheme.Box(new Color(0.06f, 0.08f, 0.07f, 0.95f), UiTheme.Gold, 10, 16));
        var box = new VBoxContainer { CustomMinimumSize = new Vector2(300, 0) };
        box.AddThemeConstantOverride("separation", 8);
        panel.AddChild(box);
        var menuTitle = UiTheme.Title("Menu", 24);
        menuTitle.HorizontalAlignment = HorizontalAlignment.Center;
        box.AddChild(menuTitle);
        var resume = new Button { Text = "Continuar" };
        resume.Pressed += () => ShowMenu(false);
        box.AddChild(resume);
        var end = _endButton = new Button { Text = "Terminar partida (anfitrião)" };
        end.Pressed += () => { Client.EndMatch(); ShowMenu(false); };
        box.AddChild(end);
        var help = new Button { Text = "Controlos (F1)" };
        help.Pressed += () => { ShowMenu(false); ToggleHelp(true); };
        box.AddChild(help);
        var audio = new Button { Text = "Definições" };
        audio.Pressed += () => { ShowMenu(false); Input.MouseMode = Input.MouseModeEnum.Visible; SettingsRequested?.Invoke(UI.SettingsTab.Som); };
        box.AddChild(audio);
        var leave = new Button { Text = "Sair da sala" };
        leave.Pressed += () => LeaveRequested?.Invoke();
        box.AddChild(leave);
        ui.AddChild(panel);
        _menu = panel;

        // Medidor do microfone (Animais), canto inferior esquerdo.
        _meter = new MicMeter { Visible = false };
        Place(_meter, Control.LayoutPreset.BottomLeft, 18, -18 - _meter.CustomMinimumSize.Y, 18 + _meter.CustomMinimumSize.X, -18);
        _meter.Threshold = QuemMuge.Shared.Audio.AudioLevel.ToMeter(_settings.MinSoundIntensity);
        ui.AddChild(_meter);
        _micLabel = OutlinedLabel(Vector2.Zero);
        Place(_micLabel, Control.LayoutPreset.BottomLeft, 74, -44, 700, -18);
        ui.AddChild(_micLabel);

        // Desafio de som (topo, ao centro).
        _challengePanel = new PanelContainer { Visible = false };
        var csb = new StyleBoxFlat { BgColor = new Color(0.45f, 0.08f, 0.05f, 0.88f) };
        csb.SetCornerRadiusAll(8);
        csb.SetContentMarginAll(12);
        _challengePanel.AddThemeStyleboxOverride("panel", csb);
        Place(_challengePanel, Control.LayoutPreset.CenterTop, -340, 84, 340, 154);
        var cbox = new VBoxContainer();
        _challengeLabel = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        _challengeLabel.AddThemeFontSizeOverride("font_size", 20);
        cbox.AddChild(_challengeLabel);
        _challengeBar = new ProgressBar { CustomMinimumSize = new Vector2(0, 22), ShowPercentage = false };
        cbox.AddChild(_challengeBar);
        _challengePanel.AddChild(cbox);
        ui.AddChild(_challengePanel);

        _toast = OutlinedLabel(Vector2.Zero);
        _toast.AddThemeFontSizeOverride("font_size", 22);
        Place(_toast, Control.LayoutPreset.CenterTop, -400, 170, 400, 210);
        _toast.HorizontalAlignment = HorizontalAlignment.Center;
        _toast.Visible = false;
        ui.AddChild(_toast);

        // Ajuda dos controlos: aparece no início de cada ronda e com F1.
        _help = new PanelContainer();
        _help.AddThemeStyleboxOverride("panel", UiTheme.Box(new Color(0, 0, 0, 0.6f), new Color(1, 1, 1, 0.1f), 8, 10));
        Place(_help, Control.LayoutPreset.CenterBottom, -330, -150, 330, -24);
        _help.GrowVertical = Control.GrowDirection.Begin;
        _helpText = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        _help.AddChild(_helpText);
        ui.AddChild(_help);
        _helpUntil = Time.GetTicksMsec() / 1000.0 + 10;
        UpdateHud();
        UpdateOverlay();
    }

    /// <summary>Âncora + margens (em píxeis, relativas à âncora).</summary>
    private static void Place(Control c, Control.LayoutPreset preset, float left, float top, float right, float bottom)
    {
        c.SetAnchorsPreset(preset);
        c.OffsetLeft = left; c.OffsetTop = top; c.OffsetRight = right; c.OffsetBottom = bottom;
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
        _hud.Text = $"Sala {Client.Room.Code} · {role}{spect} · Esc menu · F1 controlos";
    }

    private void UpdateOverlay()
    {
        if (_overlay == null) return;
        _overlay.Text = Client.Status == ClientStatus.Reconnecting ? "Ligação perdida — a tentar voltar a ligar…" : "";
    }

    private void ToggleHelp(bool show) => _helpUntil = show ? double.MaxValue : 0;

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
            else if (k.Keycode == Key.F1) ToggleHelp(!_help.Visible);
            else if (IsSpectator && k.Keycode == Key.E) CycleSpectator(1);
            else if (IsSpectator && k.Keycode == Key.Q) CycleSpectator(-1);
            else if (e.IsActionPressed(InputSetup.Poop)) TryPoop();
            else if (e.IsActionPressed(InputSetup.Interact)) Interact();
            else if (e.IsActionPressed(InputSetup.Dog)) PlaceDog();
            else if (e.IsActionPressed(InputSetup.Trip)) TryTrip();
        }
        else if (e is InputEventMouseButton b && b.Pressed && b.ButtonIndex == MouseButton.Left && !_menu.Visible)
        {
            if (Input.MouseMode == Input.MouseModeEnum.Captured) TryShoot();
            else Input.MouseMode = Input.MouseModeEnum.Captured;
        }
        else if (IsSpectator && e is InputEventMouseMotion m && Input.MouseMode == Input.MouseModeEnum.Captured)
            _rig.ApplyMouse(m.Relative);
    }
}
