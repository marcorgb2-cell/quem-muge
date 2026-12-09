using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using QuemMuge.Client.Net;
using QuemMuge.Server;
using QuemMuge.Shared;
using QuemMuge.Shared.Audio;
using QuemMuge.Shared.Net;

namespace QuemMuge.Tests;

/// <summary>
/// Testes com rede real (ENet sobre UDP, no próprio PC): um servidor e vários clientes no
/// mesmo processo, a trocar pacotes como na internet.
/// </summary>
public static class Phase3NetworkTests
{
    private const int TestPort = 47850;

    private static Node Root => TestRunner.Current;

    private static async Task Frames(int n)
    {
        for (int i = 0; i < n; i++) await Root.ToSignal(Root.GetTree(), SceneTree.SignalName.PhysicsFrame);
    }

    /// <summary>Espera (em frames de física) até a condição ser verdadeira.</summary>
    private static async Task Until(Func<bool> cond, string what, int maxFrames = 600)
    {
        for (int i = 0; i < maxFrames; i++)
        {
            if (cond()) return;
            await Frames(1);
        }
        throw new AssertionException($"tempo esgotado à espera de: {what}");
    }

    private sealed class Rig : IDisposable
    {
        public GameServer Server;
        public GameClient[] Clients;
        public string LastError = "";

        public void Dispose()
        {
            foreach (var c in Clients) { c.Disconnect(); c.QueueFree(); }
            Server.Stop();
            Server.QueueFree();
        }
    }

    private static async Task<Rig> Setup(int clients, int port)
    {
        var rig = new Rig { Server = new GameServer { ServerName = "Teste" } };
        Root.AddChild(rig.Server);
        Assert.Equal(null, rig.Server.Start(port, discovery: false));
        rig.Clients = new GameClient[clients];
        for (int i = 0; i < clients; i++)
        {
            var c = new GameClient();
            Root.AddChild(c);
            c.ErrorReceived += e => rig.LastError = e;
            c.Connect("127.0.0.1", rig.Server.Port, $"P{i + 1}");
            rig.Clients[i] = c;
        }
        await Until(() => rig.Clients.All(c => c.Status == ClientStatus.Online), "todos ligados");
        return rig;
    }

    private static async Task<string> CreateAndJoinAll(Rig rig)
    {
        var host = rig.Clients[0];
        host.CreateRoom(new MatchSettings { RoomName = "Prado" }, custom: true);
        await Until(() => host.Room != null, "sala criada");
        string code = host.Room.Code;
        foreach (var c in rig.Clients.Skip(1)) c.JoinRoom(code.ToLowerInvariant());
        await Until(() => rig.Clients.All(c => c.Room != null && c.Room.Members.Count == rig.Clients.Length), "todos na sala");
        // Cada um grava o som do animal (obrigatório para iniciar desde a fase 4).
        var rec = SyntheticSound.EncodeFrames(SyntheticSound.Moo(1f));
        foreach (var c in rig.Clients) c.UploadRecording(rec);
        await Until(() => rig.Clients.All(c => c.Room.Members.All(m => m.HasRecording)), "gravações feitas");
        return code;
    }

    [Test]
    public static async Task Net_RoomsCodesPermissionsAndMatch()
    {
        using var rig = await Setup(3, TestPort);
        var (host, b, c) = (rig.Clients[0], rig.Clients[1], rig.Clients[2]);
        Assert.True(host.PlayerId != b.PlayerId && b.PlayerId != c.PlayerId, "ids diferentes");

        // Código errado.
        b.JoinRoom("ZZZZZZ");
        await Until(() => rig.LastError.Contains("ZZZZZZ"), "erro de código");

        string code = await CreateAndJoinAll(rig);
        Assert.True(host.IsHost && !b.IsHost);
        Assert.Equal("Prado", c.Room.Name);

        // Pedidos de quem não é anfitrião: recusados pelo servidor.
        rig.LastError = "";
        b.StartMatch();
        await Until(() => rig.LastError == "Só o anfitrião pode fazer isso.", "recusa de iniciar");
        rig.LastError = "";
        b.UpdateSettings(new MatchSettings { InitialTimeSec = 60 });
        await Until(() => rig.LastError == "Só o anfitrião pode fazer isso.", "recusa de configurar");
        Assert.Equal(420, MatchSettings.FromJson(c.Room.SettingsJson).InitialTimeSec);

        // Espécies únicas sincronizadas.
        b.PickSpecies("lobo");
        await Until(() => c.Room.Members.Any(m => m.Id == b.PlayerId && m.SpeciesId == "lobo"), "espécie sincronizada");
        rig.LastError = "";
        c.PickSpecies("lobo");
        await Until(() => rig.LastError.Contains("já escolheu"), "espécie ocupada");

        // Configurações do anfitrião chegam a todos já corrigidas.
        host.UpdateSettings(new MatchSettings { RoomName = "Prado", InitialTimeSec = 5000, MaxTimeSec = 300, HunterSpeed = 7 });
        await Until(() => MatchSettings.FromJson(c.Room.SettingsJson).HunterSpeed == 7, "configurações sincronizadas");
        Assert.Equal(300, MatchSettings.FromJson(c.Room.SettingsJson).InitialTimeSec);

        // Partida: snapshots chegam e o movimento passa pelo servidor.
        host.StartMatch();
        await Until(() => rig.Clients.All(x => x.Room.Phase == RoomPhase.Playing), "partida iniciada");
        await Until(() => rig.Clients.All(x => x.SnapshotActors.Count == 3), "snapshots com 3 jogadores");
        var room = rig.Server.Rooms.Find(code);
        var mover = b;
        var start = room.Simulation.Players[mover.PlayerId].State.Position;
        float yaw = room.Simulation.Players[mover.PlayerId].State.Yaw;
        for (uint seq = 1; seq <= 60; seq++)
        {
            mover.SendInput(new PlayerInput { Seq = seq, Move = new Vector2(0, 1), Run = true, ViewYaw = yaw, Dt = 1f / 60f });
            await Frames(1);
        }
        await Frames(10);
        float moved = room.Simulation.Players[mover.PlayerId].State.Position.DistanceTo(start);
        Assert.True(moved > 1f, $"o servidor moveu o jogador ({moved:0.00} m)");
        await Until(() => c.SnapshotActors[mover.PlayerId].Position.DistanceTo(room.Simulation.Players[mover.PlayerId].State.Position) < 0.01f,
            "os outros clientes veem a posição nova");
        Assert.True(mover.SnapshotAck >= 55, $"servidor confirmou os inputs (ack {mover.SnapshotAck})");

        // Terminar partida volta ao lobby.
        rig.LastError = "";
        host.EndMatch();
        await Until(() => rig.Clients.All(x => x.Room.Phase == RoomPhase.Lobby), "de volta ao lobby");
        await Frames(5);
        Assert.Equal("", rig.LastError, "ações bem-sucedidas não devolvem erros");
    }

    [Test]
    public static async Task Net_KickHostLeaveAndReconnect()
    {
        using var rig = await Setup(3, TestPort + 1);
        var (host, b, c) = (rig.Clients[0], rig.Clients[1], rig.Clients[2]);
        await CreateAndJoinAll(rig);

        // Expulsar.
        string leftReason = null;
        c.RoomLeft += r => leftReason = r;
        host.Kick(c.PlayerId);
        rig.LastError = "";
        await Until(() => leftReason != null, "expulso recebe aviso");
        Assert.Equal("", rig.LastError, "uma ação bem-sucedida não devolve erro");
        Assert.True(c.Room == null);
        await Until(() => host.Room.Members.Count == 2, "lista atualizada");

        // Reconexão a meio da partida: mesmo id e mesmo lugar.
        host.StartMatch();
        await Until(() => b.Room?.Phase == RoomPhase.Playing, "partida");
        int bid = b.PlayerId;
        b.SimulateConnectionLoss();
        Assert.Equal(ClientStatus.Reconnecting, b.Status);
        await Until(() => host.Room.Members.Any(m => m.Id == bid && !m.Connected), "servidor marca desligado");
        await Until(() => b.Status == ClientStatus.Online && b.Room != null, "voltou a ligar", 900);
        Assert.Equal(bid, b.PlayerId, "mesmo jogador");
        Assert.Equal(RoomPhase.Playing, b.Room.Phase);
        await Until(() => host.Room.Members.All(m => m.Connected), "servidor marca ligado de novo");
        await Until(() => b.SnapshotActors.ContainsKey(bid), "volta a receber o seu estado");

        // O anfitrião sai: a liderança passa para quem fica.
        host.LeaveRoom();
        await Until(() => b.Room != null && b.Room.HostId == bid, "novo anfitrião", 300);
        Assert.True(b.IsHost);
    }

    [Test]
    public static async Task Net_JoinInProgressAndDiscovery()
    {
        using var rig = await Setup(2, TestPort + 2);
        await CreateAndJoinAll(rig);
        rig.Clients[0].StartMatch();
        await Until(() => rig.Clients[1].Room?.Phase == RoomPhase.Playing, "partida");

        var late = new GameClient();
        Root.AddChild(late);
        late.Connect("127.0.0.1", rig.Server.Port, "Tardio");
        await Until(() => late.Status == ClientStatus.Online, "ligado");
        late.JoinRoom(rig.Clients[0].Room.Code);
        await Until(() => late.Room != null, "entrou");
        Assert.Equal(Team.Spectator, late.Me.PlayingAs, "espectador até à próxima ronda");
        await Until(() => late.SnapshotActors.Count == 2, "espectador recebe as posições dos jogadores");
        late.Disconnect();
        late.QueueFree();

        // Descoberta na rede: um pedido ao próprio PC encontra a sala (pública) e a privada pelo código.
        var disco = new LanDiscovery(rig.Server);
        disco.Start(NetConfig.DiscoveryPort + 40);
        using var browser = new LanBrowser();
        browser.Query("", NetConfig.DiscoveryPort + 40);
        for (int i = 0; i < 60 && browser.Found.Count == 0; i++) { disco.Poll(); browser.Poll(); await Frames(1); }
        Assert.Equal(1, browser.Found.Count, "sala pública aparece na lista");
        Assert.True(browser.Found.First().Room.Playing, "com o estado (a jogar)");

        // Torna-se privada (só no lobby): deixa de aparecer na lista, mas o código encontra-a.
        rig.Clients[0].EndMatch();
        await Until(() => rig.Clients[0].Room.Phase == RoomPhase.Lobby, "lobby");
        rig.Clients[0].UpdateSettings(new MatchSettings { IsPublic = false, RoomName = "Secreta" });
        await Until(() => !rig.Clients[0].Room.IsPublic, "privada");
        browser.Query("", NetConfig.DiscoveryPort + 40);
        for (int i = 0; i < 30; i++) { disco.Poll(); browser.Poll(); await Frames(1); }
        Assert.Equal(0, browser.Found.Count, "sala privada não aparece na lista");
        browser.Query(rig.Clients[0].Room.Code, NetConfig.DiscoveryPort + 40);
        for (int i = 0; i < 60 && browser.Found.Count == 0; i++) { disco.Poll(); browser.Poll(); await Frames(1); }
        var found = browser.FindCode(rig.Clients[0].Room.Code);
        Assert.True(found != null, "privada encontrada pelo código");
        Assert.Equal(rig.Server.Port, found.Port);
        Assert.Equal("Secreta", found.Room.Name);
        disco.Stop();
    }
}
