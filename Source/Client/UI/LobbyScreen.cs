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
/// Lobby da sala: informação da sala, jogadores (equipa, espécie, ligação), escolha de
/// espécie (as já escolhidas ficam bloqueadas), configurações e controlos do anfitrião.
/// Os botões de anfitrião só aparecem a quem o é — mas o servidor verifica sempre.
/// </summary>
public partial class LobbyScreen : Control
{
    private readonly GameClient _client;
    private readonly VoiceChat _voice;
    private Button _recordBtn;
    private Button _listenBtn;
    private Label _recordInfo;
    private MicMeter _meter;
    private readonly Dictionary<int, Label> _talking = new();
    private Label _results;
    private Label _info;
    private VBoxContainer _members;
    private GridContainer _species;
    private SettingsForm _form;
    private Button _start;
    private Button _end;
    private CheckBox _customCheck;
    private Label _status;
    private Label _addresses;

    /// <summary>Texto extra com os endereços deste PC (só para quem aloja).</summary>
    public string HostAddresses { get; set; } = "";

    public event Action LeaveRequested;
    public event Action AudioSettingsRequested;

    public LobbyScreen(GameClient client, VoiceChat voice)
    {
        _client = client;
        _voice = voice;
    }

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        var bg = new ColorRect { Color = new Color(0.11f, 0.15f, 0.13f) };
        bg.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(bg);

        var margin = new MarginContainer();
        margin.SetAnchorsPreset(LayoutPreset.FullRect);
        foreach (var side in new[] { "left", "right", "top", "bottom" }) margin.AddThemeConstantOverride("margin_" + side, 20);
        AddChild(margin);
        var cols = new HBoxContainer();
        cols.AddThemeConstantOverride("separation", 20);
        margin.AddChild(cols);

        // Coluna esquerda: sala, jogadores, espécies, botões.
        var left = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        left.AddThemeConstantOverride("separation", 8);
        cols.AddChild(left);
        _info = new Label();
        _info.AddThemeFontSizeOverride("font_size", 20);
        left.AddChild(_info);
        _addresses = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _addresses.AddThemeColorOverride("font_color", new Color(0.75f, 0.85f, 1f));
        left.AddChild(_addresses);

        left.AddChild(Title("Jogadores"));
        _members = new VBoxContainer();
        left.AddChild(_members);

        left.AddChild(Title("A tua espécie (se fores Animal)"));
        _species = new GridContainer { Columns = 4 };
        left.AddChild(_species);

        // Som do animal: cada jogador grava o seu (os NPCs da sua espécie vão usá-lo).
        left.AddChild(Title("O teu som de animal"));
        var rec = new HBoxContainer();
        rec.AddThemeConstantOverride("separation", 10);
        _meter = new MicMeter { CustomMinimumSize = new Vector2(34, 150), Segments = 10 };
        rec.AddChild(_meter);
        var recCol = new VBoxContainer();
        var recButtons = new HBoxContainer();
        _recordBtn = new Button { Text = "Gravar (até 4 s)" };
        _recordBtn.Pressed += ToggleRecording;
        recButtons.AddChild(_recordBtn);
        _listenBtn = new Button { Text = "Ouvir o meu som" };
        _listenBtn.Pressed += () => RecordingLibrary.Play(_voice.Recordings.Get(_client.PlayerId), this, null, 1f);
        recButtons.AddChild(_listenBtn);
        var audioBtn = new Button { Text = "Definições de som" };
        audioBtn.Pressed += () => AudioSettingsRequested?.Invoke();
        recButtons.AddChild(audioBtn);
        recCol.AddChild(recButtons);
        _recordInfo = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(480, 0) };
        recCol.AddChild(_recordInfo);
        rec.AddChild(recCol);
        left.AddChild(rec);
        _voice.RecordingFinished += OnRecordingFinished;

        _status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _status.AddThemeColorOverride("font_color", new Color(1, 0.75f, 0.45f));
        left.AddChild(_status);

        _results = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, Visible = false };
        _results.AddThemeColorOverride("font_color", new Color(0.85f, 1f, 0.85f));
        left.AddChild(_results);

        var buttons = new HBoxContainer();
        _start = new Button { Text = "Iniciar partida" };
        _start.Pressed += () => _client.StartMatch();
        buttons.AddChild(_start);
        _end = new Button { Text = "Terminar partida" };
        _end.Pressed += () => _client.EndMatch();
        buttons.AddChild(_end);
        var leave = new Button { Text = "Sair da sala" };
        leave.Pressed += () => LeaveRequested?.Invoke();
        buttons.AddChild(leave);
        left.AddChild(buttons);

        // Coluna direita: configurações.
        var right = new VBoxContainer { CustomMinimumSize = new Vector2(620, 0) };
        cols.AddChild(right);
        var head = new HBoxContainer();
        head.AddChild(Title("Configurações da sala"));
        _customCheck = new CheckBox { Text = "Partida personalizada" };
        _customCheck.Toggled += v => { if (!_refreshing) _client.SetCustomMode(v); };
        head.AddChild(_customCheck);
        right.AddChild(head);
        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        right.AddChild(scroll);
        _form = new SettingsForm { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _form.Changed += s => _client.UpdateSettings(s);
        scroll.AddChild(_form);

        _client.RoomChanged += Refresh;
        _client.ErrorReceived += ShowError;
        _client.ReconnectStateChanged += Refresh;
        Refresh();
    }

    public override void _ExitTree()
    {
        _client.RoomChanged -= Refresh;
        _voice.RecordingFinished -= OnRecordingFinished;
        if (_voice.Recording) _voice.CancelRecording();
        _client.ErrorReceived -= ShowError;
        _client.ReconnectStateChanged -= Refresh;
    }

    private static Label Title(string t)
    {
        var l = new Label { Text = t };
        l.AddThemeFontSizeOverride("font_size", 18);
        l.AddThemeColorOverride("font_color", new Color(1, 0.85f, 0.45f));
        return l;
    }

    private void ShowError(string message) => _status.Text = message;

    private void ToggleRecording()
    {
        if (_voice.Recording) { _voice.StopRecording(_voice.RecordingThreshold); return; }
        _voice.StartRecording();
        _status.Text = "";
    }

    private const string Sending = "A enviar a gravação…";

    private void OnRecordingFinished(string error)
    {
        _status.Text = error ?? Sending;
    }

    public override void _Process(double delta)
    {
        if (_meter == null) return;
        _meter.Level = _voice.MeterLevel;
        _meter.Live = _voice.MicLive || _voice.Recording;
        var me = _client.Me;
        if (_voice.Recording)
        {
            _recordBtn.Text = $"Parar ({RecordingTools_MaxLeft():0.0} s)";
            _recordInfo.Text = "A gravar… faz o som do teu animal!";
        }
        else
        {
            _recordBtn.Text = me?.HasRecording == true ? "Gravar de novo" : "Gravar (até 4 s)";
            _recordInfo.Text = me?.HasRecording == true
                ? $"Som gravado: {me.RecordingSeconds:0.0} s. Nos desafios vais ter de fazer barulho pelo menos este tempo."
                : "Ainda não gravaste o teu som. É obrigatório para jogar como Animal (0,5 a 4 s).";
        }
        _recordBtn.Disabled = _client.Room?.Phase != RoomPhase.Lobby;
        if (_status.Text == Sending && me?.HasRecording == true && _voice.Recordings.Get(_client.PlayerId) != null) _status.Text = "Gravação guardada.";
        _listenBtn.Disabled = _voice.Recordings.Get(_client.PlayerId) == null;
        foreach (var (id, l) in _talking)
            if (GodotObject.IsInstanceValid(l)) l.Modulate = new Color(1, 1, 1, _voice.SpeakerLevel(id) > 0.01f || (id == _client.PlayerId && _voice.Transmitting) ? 1 : 0.12f);
    }

    private float RecordingTools_MaxLeft() => QuemMuge.Shared.Audio.RecordingTools.MaxSeconds - _voice.RecordingSeconds;

    private bool _refreshing;

    public void Refresh()
    {
        var room = _client.Room;
        if (room == null || _info == null) return;
        _refreshing = true;
        bool host = _client.IsHost;
        var settings = MatchSettings.FromJson(room.SettingsJson);
        string state = room.Phase == RoomPhase.Playing ? "partida a decorrer" : "no lobby";
        _info.Text = $"{room.Name}   ·   código {room.Code}   ·   {(room.IsPublic ? "pública" : "privada")}   ·   " +
                     $"{(room.Custom ? "personalizada" : "partida rápida")}   ·   {state}";
        _addresses.Text = (_client.Status == ClientStatus.Reconnecting ? "Ligação perdida — a tentar voltar a ligar…\n" : "") + HostAddresses;

        // Jogadores.
        foreach (Node n in _members.GetChildren()) { _members.RemoveChild(n); n.QueueFree(); }
        _talking.Clear();
        _voice.RecordingThreshold = settings.MinSoundIntensity;
        foreach (var m in room.Members)
        {
            var row = new HBoxContainer();
            var talk = new Label { Text = "●", Modulate = new Color(1, 1, 1, 0.12f), TooltipText = "A falar" };
            talk.AddThemeColorOverride("font_color", new Color(0.4f, 1f, 0.45f));
            _talking[m.Id] = talk;
            row.AddChild(talk);
            string crown = m.Id == room.HostId ? "★ " : "   ";
            string team = m.Team switch { Team.Hunter => "Caçador", Team.Animal => "Animal", Team.Spectator => "Espectador", _ => "Automática" };
            string playing = room.Phase == RoomPhase.Playing ? $" · nesta partida: {PlayingName(m.PlayingAs)}" : "";
            string species = SpeciesCatalog.Get(m.SpeciesId)?.Name ?? "—";
            var label = new Label
            {
                Text = $"{crown}{m.Name}{(m.Id == _client.PlayerId ? " (tu)" : "")}   equipa: {team}   espécie: {species}   " +
                       $"som: {(m.HasRecording ? $"{m.RecordingSeconds:0.0} s" : "por gravar")}{playing}{(m.Connected ? "" : "   [desligado]")}",
                CustomMinimumSize = new Vector2(560, 0),
            };
            if (!m.Connected) label.Modulate = new Color(1, 1, 1, 0.5f);
            row.AddChild(label);
            if (m.HasRecording && m.Id != _client.PlayerId)
            {
                int rid = m.Id;
                var play = new Button { Text = "Ouvir", TooltipText = "Ouvir o som gravado por este jogador" };
                play.Pressed += () => RecordingLibrary.Play(_voice.Recordings.Get(rid), this, null, 1f);
                row.AddChild(play);
            }
            if (host && room.Phase == RoomPhase.Lobby && !settings.AutoTeams)
            {
                var teamBtn = new OptionButton();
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
                var kick = new Button { Text = "Expulsar" };
                kick.Pressed += () => _client.Kick(id);
                row.AddChild(kick);
                if (m.Connected)
                {
                    var promote = new Button { Text = "Tornar anfitrião" };
                    promote.Pressed += () => _client.TransferHost(id);
                    row.AddChild(promote);
                }
            }
            _members.AddChild(row);
        }

        // Espécies.
        foreach (Node n in _species.GetChildren()) { _species.RemoveChild(n); n.QueueFree(); }
        var allowed = SpeciesCatalog.Allowed(settings).ToList();
        string mine = _client.Me?.SpeciesId ?? "";
        foreach (var s in allowed)
        {
            var owner = room.Members.FirstOrDefault(m => m.SpeciesId == s.Id);
            var b = new Button
            {
                Text = owner == null ? s.Name : owner.Id == _client.PlayerId ? $"✔ {s.Name}" : $"{s.Name} ({owner.Name})",
                Disabled = room.Phase != RoomPhase.Lobby || (owner != null && owner.Id != _client.PlayerId),
                CustomMinimumSize = new Vector2(150, 0),
            };
            string id = s.Id;
            b.Pressed += () => _client.PickSpecies(mine == id ? "" : id);
            _species.AddChild(b);
        }

        var res = _client.LastResult;
        _results.Visible = res != null && res.Final;
        if (_results.Visible)
            _results.Text = $"Resultados da última partida ({res.Rounds} ronda{(res.Rounds == 1 ? "" : "s")}) — última ronda: {QuemMuge.Client.Game.ResultsText.Title(res, res.Entries.Count(e => e.role == Team.Hunter))}\n" +
                            QuemMuge.Client.Game.ResultsText.Table(res);

        _form.Apply(settings, host && room.Custom && room.Phase == RoomPhase.Lobby);
        _customCheck.ButtonPressed = room.Custom;
        _customCheck.Disabled = !host || room.Phase != RoomPhase.Lobby;
        _start.Visible = host && room.Phase == RoomPhase.Lobby;
        _end.Visible = host && room.Phase == RoomPhase.Playing;
        _refreshing = false;
    }

    private static string PlayingName(Team t) => t switch { Team.Hunter => "Caçador", Team.Animal => "Animal", _ => "Espectador" };
}
