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
    }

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
        Simulation?.RemovePlayer(id);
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
        if (Get(HostId) == null || Get(HostId).DisconnectedAt != null) HostId = id;
        Touch();
    }

    /// <summary>Remove quem passou do tempo de reconexão. Devolve true se a sala deve fechar.</summary>
    public bool Update(double now)
    {
        Audio.Update(now);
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

    public string StartMatch(int actorId, int seed)
    {
        if (RequireHost(actorId) is string e) return e;
        if (Phase != RoomPhase.Lobby) return "A partida já está a decorrer.";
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
            var missing = Audio.MissingRecordings(animals);
            if (missing.Count > 0) return "Falta gravar o som do animal: " + string.Join(", ", missing) + ".";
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
        Phase = RoomPhase.Playing;
        Touch();
        return null;
    }

    public string EndMatch(int actorId)
    {
        if (RequireHost(actorId) is string e) return e;
        if (Phase != RoomPhase.Playing) return "Não há partida a decorrer.";
        Phase = RoomPhase.Lobby;
        Simulation = null;
        foreach (var m in _members) m.Info.PlayingAs = Team.Auto;
        Touch();
        return null;
    }

    public bool ApplyInput(int id, PlayerInput input) =>
        Phase == RoomPhase.Playing && Simulation != null && Get(id)?.DisconnectedAt == null && Simulation.ApplyInput(id, input);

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
