using System;
using System.Collections.Generic;
using System.Linq;
using QuemMuge.Shared;
using QuemMuge.Shared.Net;

namespace QuemMuge.Server;

/// <summary>Membro de uma sala do ponto de vista do servidor.</summary>
public sealed class RoomMember
{
    public MemberInfo Info { get; } = new();
    public int Id => Info.Id;
    public long JoinOrder { get; init; }
    /// <summary>Hora (segundos do servidor) em que perdeu a ligação; null se ligado.</summary>
    public double? DisconnectedAt { get; set; }
}

/// <summary>
/// Uma sala e as suas regras, sem depender da rede (testável diretamente). Todas as ações
/// verificam aqui as permissões: só o anfitrião administra, e só no momento certo.
/// Os métodos devolvem null em caso de sucesso ou a mensagem de erro (pt-PT) a mostrar.
/// </summary>
public sealed class Room
{
    public string Code { get; private set; }
    public string Name => Settings.RoomName;
    public bool IsPublic => Settings.IsPublic;
    public MatchSettings Settings { get; private set; }
    public bool Custom { get; private set; }
    public int HostId { get; private set; }
    public RoomPhase Phase { get; private set; } = RoomPhase.Lobby;
    public int Seed { get; private set; }
    public int MatchId { get; private set; }
    public GameSimulation Simulation { get; private set; }
    public IReadOnlyList<RoomMember> Members => _members;
    /// <summary>Gravações, voz por proximidade e desafios de som desta sala.</summary>
    public RoomAudio Audio { get; }
    /// <summary>Regras da ronda em curso (NPCs, tiros, tempo, pontos); null no lobby.</summary>
    public MatchRules Match { get; private set; }
    public int Round { get; private set; }
    /// <summary>Pontos acumulados nas rondas já terminadas desta partida.</summary>
    public Dictionary<int, float> TotalScores { get; } = new();
    /// <summary>Durante o intervalo entre rondas: hora (relógio do servidor) em que acaba.</summary>
    public double? IntermissionUntil { get; private set; }
    /// <summary>Duração dos resultados entre rondas (os testes encurtam-na).</summary>
    public static float IntermissionSec { get; set; } = 10f;
    /// <summary>Mensagens das regras (tiros, resultados, lista de NPCs) a enviar.</summary>
    public List<Outgoing> Outbox { get; } = new();
    /// <summary>Exige que todos os Animais tenham gravado o som antes de começar (desligado só em testes de regras).</summary>
    public bool RequireRecordings { get; set; } = true;

    /// <summary>Muda sempre que algo visível da sala muda (o servidor reenvia o estado).</summary>
    public int Version { get; private set; }

    private readonly List<RoomMember> _members = new();
    private readonly HashSet<int> _banned = new();
    private readonly RoomManager _manager;
    private long _joinCounter;
    private int _hunterRotation;

    internal Room(RoomManager manager, string code, MatchSettings settings, bool custom)
    {
        _manager = manager;
        Code = code;
        Settings = settings;
        Settings.AccessCode = code;
        Custom = custom;
        Audio = new RoomAudio(this);
        Audio.LevelMeasured += (id, rms, now) => Match?.OnVoiceLevel(id, rms, now);
    }

    private double _now;
    private Random _roundRng = new();

    public RoomMember Get(int id) => _members.FirstOrDefault(m => m.Id == id);
    public bool IsHost(int id) => HostId == id;
    public int ConnectedCount => _members.Count(m => m.DisconnectedAt == null);

    private void Touch() => Version++;

    // ---------- Entrar / sair ----------

    public string Join(int id, string name)
    {
        if (Get(id) != null) return null; // já cá está
        if (_banned.Contains(id)) return "Foste expulso desta sala.";
        if (_members.Count >= Settings.MaxPlayers) return "A sala está cheia.";
        if (Phase == RoomPhase.Playing && !Settings.AllowJoinInProgress) return "A partida já começou e a sala não aceita entradas a meio.";
        var m = new RoomMember { JoinOrder = ++_joinCounter };
        m.Info.Id = id;
        m.Info.Name = UniqueName(Names.CleanPlayerName(name), id);
        m.Info.Team = Team.Auto;
        // Quem entra a meio fica espectador até à ronda seguinte (decisão aprovada).
        m.Info.PlayingAs = Phase == RoomPhase.Playing ? Team.Spectator : Team.Auto;
        _members.Add(m);
        if (_members.Count == 1) HostId = id;
        Audio.OnJoined(id);
        SendNpcCatalog(id);
        if (Phase == RoomPhase.Playing && IntermissionUntil == null) Match?.SendDogsTo(id, _now);
        Touch();
        return null;
    }

    private string UniqueName(string name, int id)
    {
        string n = name;
        for (int k = 2; _members.Any(o => o.Id != id && o.Info.Name.Equals(n, StringComparison.OrdinalIgnoreCase)); k++)
            n = $"{name} ({k})";
        return n;
    }

    /// <summary>Saída voluntária (ou fim do tempo de reconexão).</summary>
    public void Leave(int id)
    {
        var m = Get(id);
        if (m == null) return;
        _members.Remove(m);
        bool wasAnimal = Simulation != null && Simulation.Players.TryGetValue(id, out var sp) && sp.Role == Role.Animal;
        Simulation?.RemovePlayer(id);
        Match?.OnPlayerRemoved(id, wasAnimal);
        Audio.OnLeft(id); // a gravação é apagada
        if (HostId == id) PickNewHost();
        Touch();
    }

    public void MarkDisconnected(int id, double now)
    {
        var m = Get(id);
        if (m == null || m.DisconnectedAt != null) return;
        m.DisconnectedAt = now;
        m.Info.Connected = false;
        if (HostId == id) PickNewHost(); // a sala continua administrável
        Touch();
    }

    public void MarkReconnected(int id)
    {
        var m = Get(id);
        if (m == null || m.DisconnectedAt == null) return;
        m.DisconnectedAt = null;
        m.Info.Connected = true;
        SendNpcCatalog(id);
        if (Phase == RoomPhase.Playing && IntermissionUntil == null) { Match?.SendMissions(id); Match?.SendHunterToolsTo(id, _now); }
        // Quem volta durante os resultados (ou depois do fim) também os vê.
        if (LastResult != null && (IntermissionUntil != null || Phase == RoomPhase.Lobby))
            Outbox.Add(new Outgoing(id, LastResult, true));
        if (Get(HostId) == null || Get(HostId).DisconnectedAt != null) HostId = id;
        Touch();
    }

    /// <summary>Remove quem passou do tempo de reconexão. Devolve true se a sala deve fechar.</summary>
    public bool Update(double now)
    {
        _now = now;
        Audio.Update(now);
        if (Phase == RoomPhase.Playing && now >= _nextDaySync) { _nextDaySync = now + 15; SendDayTime(0); }
        UpdateRounds(now);
        float grace = Phase == RoomPhase.Playing ? NetConfig.ReconnectGraceMatch : NetConfig.ReconnectGraceLobby;
        foreach (var m in _members.Where(m => m.DisconnectedAt != null && now - m.DisconnectedAt >= grace).ToList())
            Leave(m.Id);
        return _members.Count == 0;
    }

    /// <summary>Liderança passa para quem está há mais tempo na sala e continua ligado.</summary>
    private void PickNewHost()
    {
        var next = _members.Where(m => m.DisconnectedAt == null && m.Id != HostId).OrderBy(m => m.JoinOrder).FirstOrDefault()
                   ?? _members.Where(m => m.DisconnectedAt == null).OrderBy(m => m.JoinOrder).FirstOrDefault();
        if (next != null) HostId = next.Id;
        else if (_members.Count > 0 && Get(HostId) == null) HostId = _members.OrderBy(m => m.JoinOrder).First().Id;
    }

    // ---------- Escolhas dos jogadores ----------

    public string PickSpecies(int id, string speciesId)
    {
        var m = Get(id);
        if (m == null) return "Não estás nesta sala.";
        if (Phase != RoomPhase.Lobby) return "Só se escolhe a espécie no lobby.";
        if (string.IsNullOrEmpty(speciesId)) { m.Info.SpeciesId = ""; Touch(); return null; }
        var s = SpeciesCatalog.Get(speciesId);
        if (s == null || !SpeciesCatalog.Allowed(Settings).Contains(s)) return "Essa espécie não está disponível nesta sala.";
        var owner = _members.FirstOrDefault(o => o.Id != id && o.Info.SpeciesId == s.Id);
        if (owner != null) return $"{owner.Info.Name} já escolheu {s.Name}.";
        m.Info.SpeciesId = s.Id;
        m.Info.Variant = s.Models.Length > 1 ? (int)((uint)id % (uint)s.Models.Length) : 0;
        Touch();
        return null;
    }

    /// <summary>Guarda a gravação do som do animal (só no lobby). O servidor valida e mede a duração.</summary>
    public string UploadRecording(int id, List<byte[]> frames)
    {
        var m = Get(id);
        if (m == null) return "Não estás nesta sala.";
        if (Phase != RoomPhase.Lobby) return "Só podes gravar o som no lobby.";
        if (Audio.Upload(id, frames) is string e) return e;
        m.Info.HasRecording = true;
        m.Info.RecordingSeconds = Audio.Recordings[id].Seconds;
        Touch();
        return null;
    }

    // ---------- Ações do anfitrião (verificadas aqui, nunca só na interface) ----------

    private string RequireHost(int actorId) =>
        Get(actorId) == null ? "Não estás nesta sala." : actorId != HostId ? "Só o anfitrião pode fazer isso." : null;

    public string SetTeam(int actorId, int targetId, Team team)
    {
        if (RequireHost(actorId) is string e) return e;
        if (Phase != RoomPhase.Lobby) return "As equipas só mudam no lobby.";
        var t = Get(targetId);
        if (t == null) return "Jogador não encontrado.";
        if (!Enum.IsDefined(team)) return "Equipa inválida.";
        t.Info.Team = team;
        Touch();
        return null;
    }

    public string Kick(int actorId, int targetId)
    {
        if (RequireHost(actorId) is string e) return e;
        if (actorId == targetId) return "Não te podes expulsar a ti próprio.";
        if (Get(targetId) == null) return "Jogador não encontrado.";
        _banned.Add(targetId);
        Leave(targetId);
        return null;
    }

    public string TransferHost(int actorId, int targetId)
    {
        if (RequireHost(actorId) is string e) return e;
        var t = Get(targetId);
        if (t == null || t.DisconnectedAt != null) return "Esse jogador não está ligado.";
        HostId = targetId;
        Touch();
        return null;
    }

    public string SetCustom(int actorId, bool custom)
    {
        if (RequireHost(actorId) is string e) return e;
        if (Phase != RoomPhase.Lobby) return "Só no lobby.";
        Custom = custom;
        if (!custom)
        {
            // Partida rápida = predefinições; mantém só os dados da sala.
            var keep = Settings;
            Settings = MatchSettings.Defaults();
            Settings.RoomName = keep.RoomName;
            Settings.IsPublic = keep.IsPublic;
            Settings.AccessCode = Code;
            ClearInvalidSpecies();
        }
        Touch();
        return null;
    }

    public string UpdateSettings(int actorId, string json)
    {
        if (RequireHost(actorId) is string e) return e;
        if (Phase != RoomPhase.Lobby) return "As configurações só mudam no lobby (aplicam-se à partida seguinte).";
        if (!Custom) return "Muda para partida personalizada para alterar as configurações.";
        var s = MatchSettings.FromJson(json);
        if (s.MaxPlayers < _members.Count) s.MaxPlayers = _members.Count;
        s.Sanitize();
        string wantedCode = string.IsNullOrEmpty(s.AccessCode) ? Code : s.AccessCode;
        if (wantedCode != Code)
        {
            if (!RoomManager.IsValidCode(wantedCode)) return "Código inválido: usa 4 a 8 letras/números.";
            if (!_manager.Rename(this, wantedCode)) return "Esse código já está a ser usado noutra sala.";
            Code = wantedCode;
        }
        s.AccessCode = Code;
        Settings = s;
        ClearInvalidSpecies();
        Touch();
        return null;
    }

    private void ClearInvalidSpecies()
    {
        var allowed = SpeciesCatalog.Allowed(Settings).Select(x => x.Id).ToHashSet();
        foreach (var m in _members)
            if (m.Info.SpeciesId != "" && !allowed.Contains(m.Info.SpeciesId)) m.Info.SpeciesId = "";
    }

    // ---------- Partida ----------

    /// <summary>O anfitrião inicia a partida (todas as rondas).</summary>
    public string StartMatch(int actorId, int seed)
    {
        if (RequireHost(actorId) is string e) return e;
        if (Phase != RoomPhase.Lobby) return "A partida já está a decorrer.";
        var participants = _members.Where(m => m.DisconnectedAt == null && m.Info.Team != Team.Spectator).ToList();
        if (participants.Count < 2) return "São precisos pelo menos 2 jogadores.";
        if (RequireRecordings && Settings.AutoTeams)
        {
            // Equipas automáticas: o Caçador roda a cada ronda, por isso todos podem vir a ser Animal.
            var missing = participants.Where(m => !Audio.Recordings.ContainsKey(m.Id)).Select(m => m.Info.Name).ToList();
            if (missing.Count > 0) return "Falta gravar o som do animal: " + string.Join(", ", missing) + ".";
        }
        Round = 0;
        TotalScores.Clear();
        _dayMode = Settings.TimeOfDay;
        _dayMinutes = Settings.DayCycleMinutes;
        _dayStart = _now;
        _nextDaySync = 0;
        LastResult = null;
        _roundRng = new Random(seed);
        return BeginRound(seed, strict: true);
    }

    /// <summary>
    /// Começa uma ronda: equipas (o Caçador roda), espécies, mapa novo e NPCs. Com <paramref name="strict"/>
    /// devolve erros; entre rondas, quem não pode jogar como Animal (sem gravação) fica a ver.
    /// </summary>
    private string BeginRound(int seed, bool strict)
    {
        var players = _members.Where(m => m.DisconnectedAt == null && m.Info.Team != Team.Spectator).OrderBy(m => m.JoinOrder).ToList();
        if (players.Count < 2) return "São precisos pelo menos 2 jogadores.";

        // Equipas.
        var hunters = new List<RoomMember>();
        var animals = new List<RoomMember>();
        if (Settings.AutoTeams)
        {
            // Automático: o papel de Caçador roda entre os jogadores (decisão aprovada).
            int hc = Math.Min(Settings.HunterCount, players.Count - 1);
            for (int i = 0; i < hc; i++) hunters.Add(players[(_hunterRotation + i) % players.Count]);
            animals.AddRange(players.Where(p => !hunters.Contains(p)));
        }
        else
        {
            if (players.Any(p => p.Info.Team == Team.Auto)) return "Equipas manuais: há jogadores sem equipa.";
            hunters.AddRange(players.Where(p => p.Info.Team == Team.Hunter));
            animals.AddRange(players.Where(p => p.Info.Team == Team.Animal));
            if (hunters.Count == 0) return "Falta pelo menos um Caçador.";
            if (hunters.Count > Settings.HunterCount) return $"Há {hunters.Count} Caçadores; o máximo é {Settings.HunterCount}.";
        }
        if (animals.Count == 0) return "Falta pelo menos um Animal.";
        var spectators = new List<RoomMember>();
        if (animals.Count > Settings.MaxAnimals)
        {
            if (!Settings.AutoTeams) return $"Há {animals.Count} Animais; o máximo é {Settings.MaxAnimals}.";
            spectators.AddRange(animals.Skip(Settings.MaxAnimals));
            animals = animals.Take(Settings.MaxAnimals).ToList();
        }

        if (RequireRecordings)
        {
            if (strict)
            {
                var missing = Audio.MissingRecordings(animals);
                if (missing.Count > 0) return "Falta gravar o som do animal: " + string.Join(", ", missing) + ".";
            }
            else
            {
                spectators.AddRange(animals.Where(a => !Audio.Recordings.ContainsKey(a.Id)));
                animals.RemoveAll(a => !Audio.Recordings.ContainsKey(a.Id));
                if (animals.Count == 0) return "Não há Animais com som gravado para a ronda seguinte.";
            }
        }

        // Espécies: únicas; quem não escolheu recebe uma livre.
        var allowed = SpeciesCatalog.Allowed(Settings).ToList();
        if (allowed.Count < animals.Count) return $"Há {animals.Count} Animais mas só {allowed.Count} espécies disponíveis.";
        var taken = new HashSet<string>();
        foreach (var a in animals)
            if (allowed.Any(s => s.Id == a.Info.SpeciesId) && taken.Add(a.Info.SpeciesId)) { }
            else a.Info.SpeciesId = "";
        var rng = new Random(seed);
        foreach (var a in animals.Where(a => a.Info.SpeciesId == ""))
        {
            var free = allowed.Where(s => !taken.Contains(s.Id)).ToList();
            var pick = free[rng.Next(free.Count)];
            a.Info.SpeciesId = pick.Id;
            a.Info.Variant = rng.Next(pick.Models.Length);
            taken.Add(pick.Id);
        }

        Seed = seed;
        MatchId++;
        _hunterRotation += Math.Max(1, hunters.Count);
        Simulation = new GameSimulation(seed, Settings.Clone());
        foreach (var m in _members) m.Info.PlayingAs = Team.Spectator;
        foreach (var h in hunters) { h.Info.PlayingAs = Team.Hunter; Simulation.AddPlayer(h.Id, Role.Hunter); }
        foreach (var a in animals) { a.Info.PlayingAs = Team.Animal; Simulation.AddPlayer(a.Id, Role.Animal, a.Info.SpeciesId, a.Info.Variant); }
        Match = new MatchRules(Simulation, seed, id => Get(id)?.DisconnectedAt != null) { MatchId = MatchId };
        Match.AssignMissions(seed);
        Round++;
        IntermissionUntil = null;
        Phase = RoomPhase.Playing;
        SendNpcCatalog(0);
        Touch();
        return null;
    }

    /// <summary>Lista dos NPCs (espécie/variante) para um jogador (ou 0 = todos).</summary>
    // ---------- Hora do dia ----------

    private TimeOfDay _dayMode = TimeOfDay.MeioDia;
    private int _dayMinutes = 20;
    private double _dayStart, _nextDaySync;
    public TimeOfDay DayMode => _dayMode;
    /// <summary>Segundos de ciclo desde o início da partida (continua nos intervalos entre rondas).</summary>
    public double DayElapsed => Math.Max(0, _now - _dayStart);
    public float DayHour => DayCycle.HourAt(_dayMode, _dayMinutes, DayElapsed);

    /// <summary>Envia a hora do dia (0 = todos). Cada jogador avança-a sozinho; reenviada a cada 15 s.</summary>
    private void SendDayTime(int to)
    {
        if (Phase != RoomPhase.Playing) return;
        Outbox.Add(new Outgoing(to, new PacketWriter(Msg.DayTime).Byte((byte)_dayMode).Byte((byte)_dayMinutes).Float((float)DayElapsed), true));
    }

    private void SendNpcCatalog(int to)
    {
        SendDayTime(to);
        if (Match == null || Phase != RoomPhase.Playing) return;
        var w = new PacketWriter(Msg.NpcCatalog).Int(MatchId).Int(Match.Npcs.Count);
        foreach (var n in Match.Npcs) w.Str(n.SpeciesId).Byte((byte)n.Variant);
        Outbox.Add(new Outgoing(to, w, true));
    }

    /// <summary>Pontos de um jogador: rondas anteriores + ronda atual.</summary>
    public float TotalScore(int id) => TotalScores.GetValueOrDefault(id) + (IntermissionUntil == null ? Match?.Scores.GetValueOrDefault(id) ?? 0 : 0);

    private void UpdateRounds(double now)
    {
        if (Phase != RoomPhase.Playing || Match == null) return;
        if (IntermissionUntil == null)
        {
            Match.Update(now);
            if (Match.Winner == Winner.None) return;
            // Ronda terminou: soma os pontos e mostra os resultados.
            foreach (var (id, pts) in Match.Scores) TotalScores[id] = TotalScores.GetValueOrDefault(id) + pts;
            bool final = Round >= Settings.Rounds;
            LastResult = ResultPacket(final);
            Outbox.Add(new Outgoing(0, LastResult, true));
            IntermissionUntil = now + IntermissionSec;
            Touch();
            return;
        }
        if (now < IntermissionUntil) return;
        if (Round >= Settings.Rounds) { FinishMatch(); return; }
        string err = BeginRound(_roundRng.Next(1, int.MaxValue), strict: false);
        if (err != null)
        {
            Outbox.Add(new Outgoing(0, new PacketWriter(Msg.Error).Str("A partida terminou: " + err), true));
            FinishMatch();
        }
    }

    /// <summary>Últimos resultados enviados (para quem volta a ligar-se).</summary>
    public PacketWriter LastResult { get; private set; }

    private PacketWriter ResultPacket(bool final)
    {
        var w = new PacketWriter(Msg.RoundResult).Bool(final).Int(Round).Int(Settings.Rounds)
            .Byte((byte)Match.Winner).Str(Match.EndReason);
        var shown = _members.Where(m => m.Info.PlayingAs is Team.Animal or Team.Hunter || TotalScores.ContainsKey(m.Id)).ToList();
        w.Int(shown.Count);
        foreach (var m in shown)
        {
            var ch = Audio.ChallengeStats.GetValueOrDefault(m.Id);
            w.Int(m.Id).Str(m.Info.Name).Byte((byte)m.Info.PlayingAs).Bool(Match.IsAliveAnimal(m.Id))
             .Float(Match.Scores.GetValueOrDefault(m.Id)).Float(TotalScores.GetValueOrDefault(m.Id))
             .Str(m.Info.SpeciesId ?? "").Byte((byte)Math.Min(255, ch.ok)).Byte((byte)Math.Min(255, ch.failed));
        }
        // Estatísticas da ronda.
        w.Float(Match.Elapsed).Float(Math.Max(0, Match.TimeLeft)).Int(Match.ShotsFired).Int(Match.NpcHits).Int(Match.Npcs.Count);
        w.Int(Match.CaughtLog.Count);
        foreach (var (id, by, at) in Match.CaughtLog) w.Int(id).Int(by).Float(at);
        return w;
    }

    private void FinishMatch()
    {
        Phase = RoomPhase.Lobby;
        Simulation = null;
        Match = null;
        IntermissionUntil = null;
        foreach (var m in _members) m.Info.PlayingAs = Team.Auto;
        Touch();
    }

    public string EndMatch(int actorId)
    {
        if (RequireHost(actorId) is string e) return e;
        if (Phase != RoomPhase.Playing) return "Não há partida a decorrer.";
        FinishMatch();
        return null;
    }

    public bool ApplyInput(int id, PlayerInput input)
    {
        if (Phase != RoomPhase.Playing || Simulation == null || IntermissionUntil != null || Get(id)?.DisconnectedAt != null) return false;
        // Durante uma mini-missão o animal não se mexe (o servidor ignora o movimento pedido).
        if (Match?.IsFrozen(id, _now) == true) { input.Move = Godot.Vector2.Zero; input.Run = false; }
        return Simulation.ApplyInput(id, input);
    }

    private bool InLiveRound(int id) => Phase == RoomPhase.Playing && IntermissionUntil == null && Match != null && Get(id)?.DisconnectedAt == null;

    /// <summary>Animal pede para começar uma mini-missão; a recusa (motivo) vai só para ele.</summary>
    public void StartMission(int id, int missionId)
    {
        if (!InLiveRound(id)) return;
        string why = Match.StartMission(id, missionId, _now);
        if (why != null) Outbox.Add(new Outgoing(id, new PacketWriter(Msg.MissionRejected).Str(why), true));
    }

    public void CancelMission(int id) { if (InLiveRound(id)) Match.CancelMission(id); }

    /// <summary>Caçador põe o cão de guarda (G).</summary>
    public void PlaceDog(int id, Godot.Vector3 target) => Reply(id, InLiveRound(id) ? Match.PlaceDog(id, target, _now) : null);

    /// <summary>Animal passa uma rasteira (F).</summary>
    public void Trip(int id) => Reply(id, InLiveRound(id) ? Match.Trip(id, _now) : null);

    private void Reply(int id, string why)
    {
        if (why != null) Outbox.Add(new Outgoing(id, new PacketWriter(Msg.MissionRejected).Str(why), true));
    }

    /// <summary>Disparo de um Caçador (o servidor decide o que foi atingido).</summary>
    public ShotResult? Shoot(int id, double viewTime, float yaw, float pitch) =>
        Phase == RoomPhase.Playing && IntermissionUntil == null && Get(id)?.DisconnectedAt == null ? Match?.Shoot(id, viewTime, yaw, pitch, _now) : null;

    public Godot.Vector3? Poop(int id) =>
        Phase == RoomPhase.Playing && IntermissionUntil == null && Get(id)?.DisconnectedAt == null ? Match?.Poop(id, _now) : null;

    public RoomInfo ToInfo() => new()
    {
        Code = Code, Name = Name, IsPublic = IsPublic, Custom = Custom, SettingsJson = Settings.ToJson(),
        HostId = HostId, Phase = Phase, Seed = Seed, MatchId = MatchId,
        Members = _members.OrderBy(m => m.JoinOrder).Select(m => m.Info).ToList(),
    };

    public RoomSummary ToSummary() => new()
    {
        Code = Code, Name = Name, Players = _members.Count, MaxPlayers = Settings.MaxPlayers,
        Playing = Phase == RoomPhase.Playing, IsPublic = IsPublic,
    };
}
