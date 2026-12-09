using System.Linq;
using Godot;
using QuemMuge.Server;
using QuemMuge.Shared;
using QuemMuge.Shared.Net;

namespace QuemMuge.Tests;

/// <summary>Regras das salas (sem rede): códigos, equipas, espécies, permissões, anfitrião.</summary>
public static class Phase3RoomTests
{
    private static (RoomManager mgr, Room room) NewRoom(bool custom = true, MatchSettings s = null, int players = 3)
    {
        var mgr = new RoomManager(seed: 5) { RequireRecordings = false };
        var (room, err) = mgr.Create(1, "Ana", (s ?? MatchSettings.Defaults()).ToJson(), custom);
        Assert.Equal(null, err);
        for (int id = 2; id <= players; id++) Assert.Equal(null, room.Join(id, $"J{id}"));
        return (mgr, room);
    }

    [Test]
    public static void Create_GeneratesCodeAndHost()
    {
        var (mgr, room) = NewRoom(players: 1);
        Assert.Equal(6, room.Code.Length);
        Assert.True(room.Code.All(c => RoomManager.CodeAlphabet.Contains(c)), "código só com caracteres claros");
        Assert.Equal(1, room.HostId);
        Assert.Equal(room, mgr.Find(room.Code.ToLowerInvariant()), "código não distingue maiúsculas");
        Assert.Equal("Já estás numa sala.", mgr.Create(1, "Ana", "", false).error);
        var (r2, _) = mgr.Create(2, "Bia", new MatchSettings { AccessCode = "quinta1" }.ToJson(), true);
        Assert.Equal("QUINTA1", r2.Code, "código escolhido pelo anfitrião");
        Assert.Equal("Esse código já está a ser usado noutra sala.", mgr.Create(3, "C", new MatchSettings { AccessCode = "QUINTA1" }.ToJson(), true).error);
    }

    [Test]
    public static void QuickMatch_IgnoresCustomSettings()
    {
        var s = new MatchSettings { InitialTimeSec = 100, RoomName = "Rápida", IsPublic = false };
        var (_, room) = NewRoom(custom: false, s: s, players: 1);
        Assert.Equal(420, room.Settings.InitialTimeSec, "partida rápida usa predefinições");
        Assert.Equal("Rápida", room.Name);
        Assert.False(room.IsPublic);
        Assert.Equal("Muda para partida personalizada para alterar as configurações.", room.UpdateSettings(1, s.ToJson()));
    }

    [Test]
    public static void Join_RespectsLimitsAndNames()
    {
        var (_, room) = NewRoom(s: new MatchSettings { MaxPlayers = 3 }, players: 3);
        Assert.Equal("A sala está cheia.", room.Join(4, "X"));
        var (_, r2) = NewRoom(players: 1);
        r2.Join(2, "Ana");
        Assert.Equal("Ana (2)", r2.Get(2).Info.Name, "nomes repetidos ficam distintos");
    }

    [Test]
    public static void Permissions_OnlyHostAdministers()
    {
        var (_, room) = NewRoom();
        string before = room.Settings.ToJson();
        const string notHost = "Só o anfitrião pode fazer isso.";
        Assert.Equal(notHost, room.SetTeam(2, 3, Team.Hunter));
        Assert.Equal(notHost, room.Kick(2, 3));
        Assert.Equal(notHost, room.TransferHost(2, 2));
        Assert.Equal(notHost, room.UpdateSettings(2, new MatchSettings { InitialTimeSec = 60 }.ToJson()));
        Assert.Equal(notHost, room.SetCustom(2, false));
        Assert.Equal(notHost, room.StartMatch(2, 1));
        Assert.Equal("Não estás nesta sala.", room.StartMatch(99, 1));
        Assert.Equal(before, room.Settings.ToJson(), "nada mudou");
        Assert.Equal(3, room.Members.Count);
        Assert.Equal(RoomPhase.Lobby, room.Phase);

        Assert.Equal(null, room.StartMatch(1, 7));
        Assert.Equal(notHost, room.EndMatch(2));
        Assert.Equal(null, room.EndMatch(1));
    }

    [Test]
    public static void Settings_SanitizedAndOnlyInLobby()
    {
        var (_, room) = NewRoom();
        Assert.Equal(null, room.UpdateSettings(1, "{\"initialTimeSec\": 99999, \"maxTimeSec\": 500, \"maxPlayers\": 2, \"roomName\": \"Prado\"}"));
        Assert.Equal(500, room.Settings.InitialTimeSec, "limitado ao máximo");
        Assert.Equal(3, room.Settings.MaxPlayers, "não expulsa ninguém ao baixar o máximo");
        Assert.Equal("Prado", room.Name);
        Assert.Equal(null, room.UpdateSettings(1, new MatchSettings { AccessCode = "abcd" }.ToJson()));
        Assert.Equal("ABCD", room.Code);
        Assert.Equal("Código inválido: usa 4 a 8 letras/números.", room.UpdateSettings(1, new MatchSettings { AccessCode = "A!" }.ToJson()));
        room.StartMatch(1, 3);
        Assert.Equal("As configurações só mudam no lobby (aplicam-se à partida seguinte).", room.UpdateSettings(1, MatchSettings.Defaults().ToJson()));
    }

    [Test]
    public static void Species_AreUniqueAndFiltered()
    {
        var (_, room) = NewRoom();
        Assert.Equal(null, room.PickSpecies(2, "lobo"));
        Assert.Equal("J2 já escolheu Lobo.", room.PickSpecies(3, "lobo"));
        Assert.Equal("Essa espécie não está disponível nesta sala.", room.PickSpecies(3, "dragao"));
        Assert.Equal(null, room.PickSpecies(3, "vaca"));
        Assert.Equal(null, room.PickSpecies(2, ""), "pode largar a espécie");
        Assert.Equal(null, room.PickSpecies(3, "lobo"), "fica livre para os outros");
        // O anfitrião restringe a lista: escolhas que deixam de ser permitidas são limpas.
        Assert.Equal(null, room.UpdateSettings(1, new MatchSettings { AvailableSpecies = new() { "vaca", "raposa" } }.ToJson()));
        Assert.Equal("", room.Get(3).Info.SpeciesId);
        Assert.Equal("Essa espécie não está disponível nesta sala.", room.PickSpecies(3, "lobo"));
    }

    [Test]
    public static void Start_AutoTeamsRotateHunterAndAssignSpecies()
    {
        var (_, room) = NewRoom(players: 4);
        room.PickSpecies(3, "lobo");
        Assert.Equal(null, room.StartMatch(1, 11));
        var hunters1 = room.Members.Where(m => m.Info.PlayingAs == Team.Hunter).Select(m => m.Id).ToList();
        Assert.Equal(1, hunters1.Count);
        var animals = room.Members.Where(m => m.Info.PlayingAs == Team.Animal).ToList();
        Assert.Equal(3, animals.Count);
        Assert.Equal(animals.Count, animals.Select(a => a.Info.SpeciesId).Distinct().Count(), "espécies únicas");
        Assert.True(animals.All(a => SpeciesCatalog.Exists(a.Info.SpeciesId)), "todos com espécie");
        if (!hunters1.Contains(3)) Assert.Equal("lobo", room.Get(3).Info.SpeciesId, "escolha respeitada");
        Assert.Equal(4, room.Simulation.Players.Count);
        room.EndMatch(1);
        room.StartMatch(1, 12);
        var hunters2 = room.Members.Where(m => m.Info.PlayingAs == Team.Hunter).Select(m => m.Id).ToList();
        Assert.False(hunters1.SequenceEqual(hunters2), "o papel de Caçador roda");
    }

    [Test]
    public static void Start_ManualTeamsValidated()
    {
        var (_, room) = NewRoom(s: new MatchSettings { AutoTeams = false }, players: 3);
        Assert.Equal("Equipas manuais: há jogadores sem equipa.", room.StartMatch(1, 1));
        room.SetTeam(1, 1, Team.Animal); room.SetTeam(1, 2, Team.Animal); room.SetTeam(1, 3, Team.Animal);
        Assert.Equal("Falta pelo menos um Caçador.", room.StartMatch(1, 1));
        room.SetTeam(1, 3, Team.Hunter);
        Assert.Equal(null, room.StartMatch(1, 1));
        Assert.Equal(Team.Hunter, room.Get(3).Info.PlayingAs);
        Assert.Equal("As equipas só mudam no lobby.", room.SetTeam(1, 3, Team.Animal));
    }

    [Test]
    public static void Start_ExcessAnimalsAndSpeciesLimits()
    {
        var (_, room) = NewRoom(s: new MatchSettings { MaxAnimals = 2 }, players: 5);
        Assert.Equal(null, room.StartMatch(1, 1));
        Assert.Equal(2, room.Members.Count(m => m.Info.PlayingAs == Team.Animal));
        Assert.Equal(2, room.Members.Count(m => m.Info.PlayingAs == Team.Spectator), "excedentes ficam espectadores");

        var (_, r2) = NewRoom(s: new MatchSettings { AvailableSpecies = new() { "lobo" } }, players: 3);
        Assert.Equal("Há 2 Animais mas só 1 espécies disponíveis.", r2.StartMatch(1, 1));
        var (_, r3) = NewRoom(players: 1);
        Assert.Equal("São precisos pelo menos 2 jogadores.", r3.StartMatch(1, 1));
    }

    [Test]
    public static void JoinInProgress_SpectatorOrRefused()
    {
        var (_, room) = NewRoom(players: 2);
        room.StartMatch(1, 1);
        Assert.Equal(null, room.Join(9, "Tardio"));
        Assert.Equal(Team.Spectator, room.Get(9).Info.PlayingAs, "entra como espectador");
        Assert.False(room.Simulation.Players.ContainsKey(9), "não joga esta ronda");
        Assert.False(room.ApplyInput(9, new PlayerInput { Seq = 1, Move = new Vector2(0, 1), Dt = 0.016f }), "espectador não se move");

        var (_, r2) = NewRoom(s: new MatchSettings { AllowJoinInProgress = false }, players: 2);
        r2.StartMatch(1, 1);
        Assert.Equal("A partida já começou e a sala não aceita entradas a meio.", r2.Join(9, "Tardio"));
    }

    [Test]
    public static void Kick_RemovesAndBans()
    {
        var (_, room) = NewRoom();
        Assert.Equal("Não te podes expulsar a ti próprio.", room.Kick(1, 1));
        Assert.Equal(null, room.Kick(1, 2));
        Assert.True(room.Get(2) == null);
        Assert.Equal("Foste expulso desta sala.", room.Join(2, "J2"));
    }

    [Test]
    public static void Host_TransfersOnLeaveDisconnectAndRequest()
    {
        var (_, room) = NewRoom();
        Assert.Equal(null, room.TransferHost(1, 3));
        Assert.Equal(3, room.HostId);
        room.Leave(3);
        Assert.Equal(1, room.HostId, "passa para quem está há mais tempo");
        room.MarkDisconnected(1, 10);
        Assert.Equal(2, room.HostId, "anfitrião desligado: a sala continua administrável");
        room.MarkReconnected(1);
        Assert.Equal(2, room.HostId, "ao voltar não recupera a liderança automaticamente");
        Assert.True(room.Get(1).Info.Connected);
    }

    [Test]
    public static void Reconnect_GraceThenRemovalAndClose()
    {
        var (_, room) = NewRoom(players: 2);
        room.StartMatch(1, 1);
        room.MarkDisconnected(2, 100);
        Assert.False(room.Update(100 + NetConfig.ReconnectGraceMatch - 1), "lugar guardado");
        Assert.True(room.Get(2) != null && room.Simulation.Players.ContainsKey(2), "continua na partida");
        room.MarkReconnected(2);
        Assert.False(room.Update(100 + NetConfig.ReconnectGraceMatch + 5));
        Assert.True(room.Get(2) != null, "voltou a tempo");

        room.MarkDisconnected(2, 200);
        room.Update(200 + NetConfig.ReconnectGraceMatch + 1);
        Assert.True(room.Get(2) == null, "removido depois do tempo de reconexão");
        Assert.False(room.Simulation.Players.ContainsKey(2));
        room.MarkDisconnected(1, 300);
        Assert.True(room.Update(300 + NetConfig.ReconnectGraceMatch + 1), "sala vazia fecha");
    }

    [Test]
    public static void Protocol_RoundTripAndRejectsGarbage()
    {
        var info = new RoomInfo { Code = "ABCD", Name = "Prado", IsPublic = true, Custom = true, SettingsJson = "{}", HostId = 2, Phase = RoomPhase.Playing, Seed = 9, MatchId = 3 };
        info.Members.Add(new MemberInfo { Id = 2, Name = "Ana", Team = Team.Hunter, SpeciesId = "lobo", Variant = 1, Connected = false, PlayingAs = Team.Animal });
        var r = new PacketReader(new PacketWriter(Msg.RoomState).Room(info).ToArray());
        Assert.Equal(Msg.RoomState, r.Type);
        var back = r.Room();
        Assert.Equal("Prado", back.Name);
        Assert.Equal(RoomPhase.Playing, back.Phase);
        Assert.Equal("lobo", back.Members[0].SpeciesId);
        Assert.False(back.Members[0].Connected);
        Assert.Equal(Team.Animal, back.Members[0].PlayingAs);

        var bad = new PacketReader(new PacketWriter(Msg.Inputs).Int(1_000_000).ToArray());
        Assert.Throws<System.IO.InvalidDataException>(() => bad.Count(8), "contagens absurdas são recusadas");
        Assert.Throws<System.IO.InvalidDataException>(() => new PacketReader(new byte[0]));
        var trunc = new PacketReader(new byte[] { (byte)Msg.Hello, 1 });
        Assert.Throws<System.IO.EndOfStreamException>(() => trunc.Int());
        Assert.Equal("Jogador", Names.CleanPlayerName("  \u0001 "));
        Assert.Equal(NetConfig.MaxNameLength, Names.CleanPlayerName(new string('a', 99)).Length);
    }
}
