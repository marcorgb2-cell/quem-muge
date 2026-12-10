using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using QuemMuge.Client.Audio;
using QuemMuge.Client.Net;
using QuemMuge.Shared;
using QuemMuge.Shared.Net;

namespace QuemMuge.Client.UI;

/// <summary>
/// Lobby da sala: informação da sala, jogadores (retrato, equipa, som gravado, ligação),
/// escolha de espécie (as já escolhidas ficam bloqueadas), gravação do som do animal com
/// teste do microfone, configurações e controlos do anfitrião, e os resultados da última
/// partida. Os botões de anfitrião só aparecem a quem o é — mas o servidor verifica sempre.
/// </summary>
public partial class LobbyScreen : Control
{
    private readonly GameClient _client;
    private readonly VoiceChat _voice;
    private Button _recordBtn;
    private Button _listenBtn;
    private Button _micTestBtn;
    private Label _recordInfo;
    private MicMeter _meter;
    private readonly Dictionary<int, Label> _talking = new();
    private Label _title;
    private Label _subtitle;
    private Label _addresses;
    private Label _playersTitle;
    private VBoxContainer _members;
    private GridContainer _species;
    private SettingsForm _form;
    private Button _start;
    private Button _end;
    private Button _lastResults;
    private Label _waiting;
    private CheckBox _customCheck;
    private Label _status;
    private CanvasLayer _resultsLayer;
    private bool _refreshing;

    /// <summary>Resultados finais já mostrados automaticamente (para não abrir duas vezes).</summary>
    private static RoundResultInfo _resultShown;

    /// <summary>Texto extra com os endereços deste PC (só para quem aloja).</summary>
    public string HostAddresses { get; set; } = "";

    public event Action LeaveRequested;
    public event Action<SettingsTab> SettingsRequested;

    public LobbyScreen(GameClient client, VoiceChat voice)
    {
        _client = client;
        _voice = voice;
    }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        if (!OS.GetCmdlineUserArgs().Contains("--qm-sem-fundo")) AddChild(new MenuBackdrop());

        var margin = new MarginContainer();
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        foreach (var side in new[] { "left", "right", "top", "bottom" }) margin.AddThemeConstantOverride("margin_" + side, 18);
        AddChild(margin);
        var page = new VBoxContainer();
        page.AddThemeConstantOverride("separation", 12);
        margin.AddChild(page);

        // ---- Barra de cima: sala ----
        var top = UiTheme.Card();
        var topRow = new HBoxContainer();
        topRow.AddThemeConstantOverride("separation", 14);
        var titles = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _title = UiTheme.Title("", 26);
        titles.AddChild(_title);
        _subtitle = new Label();
        titles.AddChild(_subtitle);
        _addresses = UiTheme.Hint("", 700);
        titles.AddChild(_addresses);
        topRow.AddChild(titles);
        var copy = new Button { Text = "Copiar código", TooltipText = "Copia o código da sala para enviares aos amigos", SizeFlagsVertical = SizeFlags.ShrinkCenter };
        copy.Pressed += () => { if (_client.Room != null) { DisplayServer.ClipboardSet(_client.Room.Code); _status.Text = $"Código {_client.Room.Code} copiado."; } };
        topRow.AddChild(copy);
        var settingsBtn = new Button { Text = "Definições", SizeFlagsVertical = SizeFlags.ShrinkCenter };
        settingsBtn.Pressed += () => SettingsRequested?.Invoke(SettingsTab.Som);
        topRow.AddChild(settingsBtn);
        var leave = new Button { Text = "Sair da sala", SizeFlagsVertical = SizeFlags.ShrinkCenter };
        leave.Pressed += () => LeaveRequested?.Invoke();
        topRow.AddChild(leave);
        top.AddChild(topRow);
        page.AddChild(top);

        var cols = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        cols.AddThemeConstantOverride("separation", 14);
        page.AddChild(cols);

        // ---- Coluna esquerda ----
        var leftScroll = new ScrollContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        cols.AddChild(leftScroll);
        var left = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        left.AddThemeConstantOverride("separation", 12);
        leftScroll.AddChild(left);

        var playersCard = Section(left, out _playersTitle, "Jogadores");
        _members = new VBoxContainer();
        _members.AddThemeConstantOverride("separation", 4);
        playersCard.AddChild(_members);

        var speciesCard = Section(left, out _, "A tua espécie (se fores Animal)");
        speciesCard.AddChild(UiTheme.Hint("Cada espécie só pode ser de um jogador. Os NPCs da tua espécie vão fazer o som que gravares."));
        _species = new GridContainer { Columns = 4 };
        _species.AddThemeConstantOverride("h_separation", 6);
        _species.AddThemeConstantOverride("v_separation", 6);
        speciesCard.AddChild(_species);

        // Som do animal + teste do microfone.
        var soundCard = Section(left, out _, "O teu som de animal e teste do microfone");
        var rec = new HBoxContainer();
        rec.AddThemeConstantOverride("separation", 12);
        _meter = new MicMeter { CustomMinimumSize = new Vector2(38, 150), Segments = 10 };
        rec.AddChild(_meter);
        var recCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        recCol.AddThemeConstantOverride("separation", 8);
        var recButtons = new HBoxContainer();
        recButtons.AddThemeConstantOverride("separation", 8);
        _recordBtn = new Button { Text = "Gravar (até 4 s)", CustomMinimumSize = new Vector2(180, 40) };
        _recordBtn.Pressed += ToggleRecording;
        recButtons.AddChild(_recordBtn);
        _listenBtn = new Button { Text = "Ouvir o meu som", CustomMinimumSize = new Vector2(0, 40) };
        _listenBtn.Pressed += () => RecordingLibrary.Play(_voice.Recordings.Get(_client.PlayerId), this, null, 1f);
        recButtons.AddChild(_listenBtn);
        _micTestBtn = new Button { Text = "Testar microfone", ToggleMode = true, CustomMinimumSize = new Vector2(0, 40), TooltipText = "Ouves-te a ti próprio para confirmar que o microfone funciona" };
        _micTestBtn.Toggled += on => { if (on) { _voice.EnsureMic(); _voice.Loopback = true; } else _voice.StopLoopback(); };
        recButtons.AddChild(_micTestBtn);
        recCol.AddChild(recButtons);
        _recordInfo = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(460, 0) };
        recCol.AddChild(_recordInfo);
        recCol.AddChild(UiTheme.Hint("Fala para o microfone: a barra deve subir. Se não mexer, escolhe outro microfone ou aumenta a sensibilidade em Definições."));
        rec.AddChild(recCol);
        soundCard.AddChild(rec);
        _voice.RecordingFinished += OnRecordingFinished;

        _status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _status.AddThemeColorOverride("font_color", new Color(1, 0.8f, 0.5f));
        _status.AddThemeColorOverride("font_outline_color", Colors.Black);
        _status.AddThemeConstantOverride("outline_size", 5);
        left.AddChild(_status);

        // ---- Coluna direita: configurações + iniciar ----
        var right = new VBoxContainer { CustomMinimumSize = new Vector2(640, 0) };
        right.AddThemeConstantOverride("separation", 12);
        cols.AddChild(right);
        var cfgCard = UiTheme.Card();
        cfgCard.SizeFlagsVertical = SizeFlags.ExpandFill;
        var cfg = new VBoxContainer();
        cfgCard.AddChild(cfg);
        var head = new HBoxContainer();
        head.AddChild(UiTheme.Title("Configurações da sala", 20));
        head.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _customCheck = new CheckBox { Text = "Partida personalizada" };
        _customCheck.Toggled += v => { if (!_refreshing) _client.SetCustomMode(v); };
        head.AddChild(_customCheck);
        cfg.AddChild(head);
        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        cfg.AddChild(scroll);
        _form = new SettingsForm { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _form.Changed += s => _client.UpdateSettings(s);
        scroll.AddChild(_form);
        right.AddChild(cfgCard);

        var actions = UiTheme.Card();
        var actRow = new HBoxContainer();
        actRow.AddThemeConstantOverride("separation", 10);
        _start = new Button { Text = "Iniciar partida", CustomMinimumSize = new Vector2(240, 48) };
        _start.AddThemeFontSizeOverride("font_size", 22);
        _start.Pressed += () => _client.StartMatch();
        actRow.AddChild(_start);
        _end = new Button { Text = "Terminar partida", CustomMinimumSize = new Vector2(200, 48) };
        _end.Pressed += () => _client.EndMatch();
        actRow.AddChild(_end);
        _waiting = new Label { SizeFlagsHorizontal = SizeFlags.ExpandFill, AutowrapMode = TextServer.AutowrapMode.WordSmart, VerticalAlignment = VerticalAlignment.Center };
        actRow.AddChild(_waiting);
        _lastResults = new Button { Text = "Resultados da última partida", Visible = false };
        _lastResults.Pressed += () => ShowResults(_client.LastResult);
        actRow.AddChild(_lastResults);
        actions.AddChild(actRow);
        right.AddChild(actions);

        _client.RoomChanged += Refresh;
        _client.ErrorReceived += ShowError;
        _client.ReconnectStateChanged += Refresh;
        Refresh();

        // Acabou uma partida: mostra logo os resultados finais.
        var res = _client.LastResult;
        if (res != null && res.Final && !ReferenceEquals(res, _resultShown))
        {
            _resultShown = res;
            ShowResults(res);
        }
    }

    public override void _ExitTree()
    {
        _client.RoomChanged -= Refresh;
        _voice.RecordingFinished -= OnRecordingFinished;
        if (_voice.Recording) _voice.CancelRecording();
        _voice.StopLoopback();
        _client.ErrorReceived -= ShowError;
        _client.ReconnectStateChanged -= Refresh;
    }

    private static VBoxContainer Section(Container parent, out Label title, string text)
    {
        var card = UiTheme.Card();
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 8);
        title = UiTheme.Title(text, 19);
        box.AddChild(title);
        card.AddChild(box);
        parent.AddChild(card);
        return box;
    }

    private void ShowError(string message) => _status.Text = message;

    /// <summary>Janela com os resultados (equipa vencedora, pontos, animais encontrados, estatísticas).</summary>
    public void ShowResults(RoundResultInfo res)
    {
        if (res == null) return;
        if (_resultsLayer != null && IsInstanceValid(_resultsLayer)) _resultsLayer.QueueFree();
        _resultsLayer = new CanvasLayer { Layer = 10 };
        var dim = new ColorRect { Color = new Color(0, 0, 0, 0.55f) };
        dim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _resultsLayer.AddChild(dim);
        var center = new CenterContainer();
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _resultsLayer.AddChild(center);
        var panel = new PanelContainer { CustomMinimumSize = new Vector2(1080, 0) };
        panel.AddThemeStyleboxOverride("panel", UiTheme.Box(new Color(0.06f, 0.08f, 0.07f, 0.97f), UiTheme.Gold, 12, 22));
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 14);
        var settings = _client.Room != null ? MatchSettings.FromJson(_client.Room.SettingsJson) : MatchSettings.Defaults();
        box.AddChild(new ResultsView(res, _client.PlayerId, settings.NpcHitPenaltySec));
        var close = new Button { Text = "Fechar", CustomMinimumSize = new Vector2(160, 40), SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
        var layer = _resultsLayer;
        close.Pressed += () => layer.QueueFree();
        box.AddChild(close);
        panel.AddChild(box);
        center.AddChild(panel);
        AddChild(_resultsLayer);
    }

    private void ToggleRecording()
    {
        if (_voice.Recording) { _voice.StopRecording(_voice.RecordingThreshold); return; }
        _micTestBtn.ButtonPressed = false;
        _voice.StartRecording();
        _status.Text = "";
    }

    private const string Sending = "A enviar a gravação…";

    private void OnRecordingFinished(string error) => _status.Text = error ?? Sending;

    public override void _Process(double delta)
    {
        if (_meter == null) return;
        _meter.Level = _voice.MeterLevel;
        _meter.Live = _voice.MicLive || _voice.Recording || _micTestBtn.ButtonPressed;
        var me = _client.Me;
        if (_voice.Recording)
        {
            _recordBtn.Text = $"Parar ({QuemMuge.Shared.Audio.RecordingTools.MaxSeconds - _voice.RecordingSeconds:0.0} s)";
            _recordInfo.Text = "A gravar… faz o som do teu animal!";
        }
        else
        {
            _recordBtn.Text = me?.HasRecording == true ? "Gravar de novo" : "Gravar (até 4 s)";
            _recordInfo.Text = me?.HasRecording == true
                ? $"Som gravado: {me.RecordingSeconds:0.0} s. Nos desafios vais ter de fazer barulho pelo menos este tempo."
                : "Ainda não gravaste o teu som. É obrigatório para jogar (0,5 a 4 s).";
        }
        _recordBtn.Disabled = _client.Room?.Phase != RoomPhase.Lobby;
        if (_status.Text == Sending && me?.HasRecording == true && _voice.Recordings.Get(_client.PlayerId) != null) _status.Text = "Gravação guardada.";
        _listenBtn.Disabled = _voice.Recordings.Get(_client.PlayerId) == null;
        foreach (var (id, l) in _talking)
            if (GodotObject.IsInstanceValid(l)) l.Modulate = new Color(1, 1, 1, _voice.SpeakerLevel(id) > 0.01f || (id == _client.PlayerId && _voice.Transmitting) ? 1 : 0.12f);
    }

    public void Refresh()
    {
        var room = _client.Room;
        if (room == null || _title == null) return;
        _refreshing = true;
        bool host = _client.IsHost;
        var settings = MatchSettings.FromJson(room.SettingsJson);
        _title.Text = room.Name;
        _subtitle.Text = $"Código {room.Code}   ·   {(room.IsPublic ? "pública" : "privada")}   ·   " +
                         $"{(room.Custom ? "personalizada" : "partida rápida")}   ·   {(room.Phase == RoomPhase.Playing ? "partida a decorrer" : "no lobby")}";
        _addresses.Text = (_client.Status == ClientStatus.Reconnecting ? "Ligação perdida — a tentar voltar a ligar…\n" : "") + HostAddresses;
        _playersTitle.Text = $"Jogadores ({room.Members.Count}/{settings.MaxPlayers})";

        // Jogadores.
        foreach (Node n in _members.GetChildren()) { _members.RemoveChild(n); n.QueueFree(); }
        _talking.Clear();
        _voice.RecordingThreshold = settings.MinSoundIntensity;
        foreach (var m in room.Members) _members.AddChild(MemberRow(m, room, settings, host));

        // Espécies.
        foreach (Node n in _species.GetChildren()) { _species.RemoveChild(n); n.QueueFree(); }
        string mine = _client.Me?.SpeciesId ?? "";
        foreach (var s in SpeciesCatalog.Allowed(settings))
        {
            var owner = room.Members.FirstOrDefault(m => m.SpeciesId == s.Id);
            var b = new Button
            {
                Text = owner == null ? s.Name : owner.Id == _client.PlayerId ? $"{s.Name} ✔" : $"{s.Name}\n({owner.Name})",
                Icon = SpeciesIcons.ForSpecies(s.Id),
                ExpandIcon = true,
                Disabled = room.Phase != RoomPhase.Lobby || (owner != null && owner.Id != _client.PlayerId),
                CustomMinimumSize = new Vector2(168, 52),
                Alignment = HorizontalAlignment.Left,
                ToggleMode = true,
                ButtonPressed = owner?.Id == _client.PlayerId,
            };
            string id = s.Id;
            b.Pressed += () => _client.PickSpecies(mine == id ? "" : id);
            _species.AddChild(b);
        }

        _form.Apply(settings, host && room.Custom && room.Phase == RoomPhase.Lobby);
        _customCheck.ButtonPressed = room.Custom;
        _customCheck.Disabled = !host || room.Phase != RoomPhase.Lobby;
        _start.Visible = host && room.Phase == RoomPhase.Lobby;
        _end.Visible = host && room.Phase == RoomPhase.Playing;
        int missing = room.Members.Count(m => !m.HasRecording && m.Connected);
        _waiting.Text = room.Phase == RoomPhase.Playing ? "Partida a decorrer: vais entrar como espectador na próxima ronda."
            : host ? (missing > 0 ? $"Falta(m) {missing} jogador(es) gravar o som." : "Tudo pronto!")
            : "À espera que o anfitrião inicie a partida…";
        _lastResults.Visible = _client.LastResult?.Final == true;
        _refreshing = false;
    }

    private Control MemberRow(MemberInfo m, RoomInfo room, MatchSettings settings, bool host)
    {
        var card = new PanelContainer();
        card.AddThemeStyleboxOverride("panel", UiTheme.Box(m.Id == _client.PlayerId ? new Color(0.2f, 0.28f, 0.18f, 0.9f) : new Color(0.12f, 0.15f, 0.12f, 0.85f), new Color(1, 1, 1, 0.06f), 6, 4));
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 8);
        card.AddChild(row);
        var talk = new Label { Text = "●", Modulate = new Color(1, 1, 1, 0.12f), TooltipText = "A falar", VerticalAlignment = VerticalAlignment.Center };
        talk.AddThemeColorOverride("font_color", new Color(0.4f, 1f, 0.45f));
        _talking[m.Id] = talk;
        row.AddChild(talk);
        row.AddChild(SpeciesIcons.Rect(SpeciesIcons.ForSpecies(m.SpeciesId), 40));
        var info = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        info.AddThemeConstantOverride("separation", 0);
        var line = new HBoxContainer();
        line.AddThemeConstantOverride("separation", 6);
        line.AddChild(new Label { Text = m.Name + (m.Id == _client.PlayerId ? " (tu)" : "") });
        if (m.Id == room.HostId) line.AddChild(UiTheme.Badge("anfitrião", UiTheme.Gold));
        var team = room.Phase == RoomPhase.Playing ? m.PlayingAs : m.Team;
        if (team == Team.Hunter) line.AddChild(UiTheme.Badge("Caçador", UiTheme.HunterColor));
        else if (team == Team.Animal) line.AddChild(UiTheme.Badge("Animal", UiTheme.AnimalColor));
        else if (team == Team.Spectator) line.AddChild(UiTheme.Badge("Espectador", UiTheme.Muted));
        if (!m.Connected) line.AddChild(UiTheme.Badge("sem ligação", UiTheme.Danger));
        info.AddChild(line);
        string species = SpeciesCatalog.Get(m.SpeciesId)?.Name ?? "sem espécie";
        info.AddChild(UiTheme.Hint($"{species}   ·   som: {(m.HasRecording ? $"{m.RecordingSeconds:0.0} s" : "por gravar")}" +
                                   (settings.AutoTeams && room.Phase == RoomPhase.Lobby ? "   ·   equipa automática" : "")));
        row.AddChild(info);
        if (!m.Connected) card.Modulate = new Color(1, 1, 1, 0.55f);

        if (m.HasRecording && m.Id != _client.PlayerId)
        {
            int rid = m.Id;
            var play = new Button { Text = "Ouvir", TooltipText = "Ouvir o som gravado por este jogador", SizeFlagsVertical = SizeFlags.ShrinkCenter };
            play.Pressed += () => RecordingLibrary.Play(_voice.Recordings.Get(rid), this, null, 1f);
            row.AddChild(play);
        }
        if (m.Id != _client.PlayerId)
        {
            float vol = _voice.Prefs.VolumeFor(m.Name);
            var volBtn = new Button { Text = vol <= 0 ? "Silenciado" : MathF.Abs(vol - 1f) > 0.001f ? $"Volume {vol * 100:0}%" : "Volume", SizeFlagsVertical = SizeFlags.ShrinkCenter, TooltipText = "Volume da voz deste jogador (só para ti)" };
            volBtn.Pressed += () => SettingsRequested?.Invoke(SettingsTab.Jogadores);
            row.AddChild(volBtn);
        }
        if (host && room.Phase == RoomPhase.Lobby && !settings.AutoTeams)
        {
            var teamBtn = new OptionButton { SizeFlagsVertical = SizeFlags.ShrinkCenter };
            foreach (var (t, n) in new[] { (Team.Auto, "—"), (Team.Hunter, "Caçador"), (Team.Animal, "Animal"), (Team.Spectator, "Espectador") })
                teamBtn.AddItem(n, (int)t);
            teamBtn.Select(teamBtn.GetItemIndex((int)m.Team));
            int id = m.Id;
            teamBtn.ItemSelected += i => _client.SetTeam(id, (Team)teamBtn.GetItemId((int)i));
            row.AddChild(teamBtn);
        }
        if (host && m.Id != _client.PlayerId)
        {
            int id = m.Id;
            var kick = new Button { Text = "Expulsar", SizeFlagsVertical = SizeFlags.ShrinkCenter };
            kick.Pressed += () => _client.Kick(id);
            row.AddChild(kick);
            if (m.Connected)
            {
                var promote = new Button { Text = "Tornar anfitrião", SizeFlagsVertical = SizeFlags.ShrinkCenter };
                promote.Pressed += () => _client.TransferHost(id);
                row.AddChild(promote);
            }
        }
        return card;
    }
}
