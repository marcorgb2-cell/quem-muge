using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using QuemMuge.Client;
using QuemMuge.Client.Audio;
using QuemMuge.Client.Net;
using QuemMuge.Server;
using QuemMuge.Shared;
using QuemMuge.Shared.Audio;
using QuemMuge.Shared.Net;

namespace QuemMuge.Tests;

/// <summary>
/// Fase 7: testes finais de estabilidade. Rede real (ENet) com muitos jogadores e com uma ligação
/// má imitada (<see cref="LagProxy"/>: atraso, variação, perda e cortes), todas as condições de
/// vitória, reconexões, permissões do anfitrião e os dois modos de microfone.
/// </summary>
public static class Phase7StabilityTests
{
    private const int BasePort = 47870;
    private const string OnlyHost = "Só o anfitrião pode fazer isso.";

    private static Node Root => TestRunner.Current;

    private static async Task Frames(int n)
    {
        for (int i = 0; i < n; i++) await Root.ToSignal(Root.GetTree(), SceneTree.SignalName.PhysicsFrame);
    }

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
        public readonly Dictionary<GameClient, string> Errors = new();
        public readonly List<LagProxy> Proxies = new();
        public string Code;
        public Room Room => Server.Rooms.Find(Code);

        public string ErrorOf(GameClient c) => Errors.GetValueOrDefault(c, "");
        public void ClearErrors() => Errors.Clear();

        public void Dispose()
        {
            foreach (var c in Clients) { c.Disconnect(); c.QueueFree(); }
            foreach (var p in Proxies) p.Dispose();
            Server.Stop();
            Server.QueueFree();
            Room.IntermissionSec = 10f;
        }
    }

    /// <summary>
    /// Servidor + <paramref name="clients"/> clientes. Os clientes cujo índice está em
    /// <paramref name="viaProxy"/> ligam-se através de um proxy próprio (ligação má).
    /// </summary>
    private static async Task<Rig> Setup(int clients, int port, Func<int, LagProxy> proxyFor = null)
    {
        var rig = new Rig { Server = new GameServer { ServerName = "Teste" } };
        Root.AddChild(rig.Server);
        Assert.Equal(null, rig.Server.Start(port, discovery: false));
        rig.Clients = new GameClient[clients];
        for (int i = 0; i < clients; i++)
        {
            var c = new GameClient();
            Root.AddChild(c);
            c.ErrorReceived += e => rig.Errors[c] = e;
            var proxy = proxyFor?.Invoke(i);
            if (proxy != null && !rig.Proxies.Contains(proxy)) rig.Proxies.Add(proxy);
            c.Connect("127.0.0.1", proxy?.Port ?? rig.Server.Port, $"P{i + 1}");
            rig.Clients[i] = c;
        }
        await Until(() => rig.Clients.All(c => c.Status == ClientStatus.Online), "todos ligados", 1200);
        return rig;
    }

    private static async Task CreateRoom(Rig rig, MatchSettings s)
    {
        var host = rig.Clients[0];
        host.CreateRoom(s, custom: true);
        await Until(() => host.Room != null, "sala criada", 900);
        rig.Code = host.Room.Code;
        foreach (var c in rig.Clients.Skip(1)) c.JoinRoom(rig.Code);
        await Until(() => rig.Clients.All(c => c.Room != null && c.Room.Members.Count == rig.Clients.Length), "todos na sala", 1200);
        var rec = SyntheticSound.EncodeFrames(SyntheticSound.Moo(1f));
        foreach (var c in rig.Clients) c.UploadRecording(rec);
        await Until(() => rig.Clients.All(c => c.Room.Members.All(m => m.HasRecording)), "gravações feitas", 1200);
    }

    private static GameClient ClientPlaying(Rig rig, Team team) =>
        rig.Clients.FirstOrDefault(c => c.Room != null && c.Me?.PlayingAs == team);

    // ---------- Condições de vitória ----------

    [Test]
    public static void Win_ReasonsWhenPlayersLeave()
    {
        Room Playing()
        {
            var mgr = new RoomManager(seed: 5) { RequireRecordings = false };
            var (room, _) = mgr.Create(1, "Ana", MatchSettings.Defaults().ToJson(), true);
            room.Join(2, "Bruno");
            room.Join(3, "Carla");
            Assert.Equal(null, room.StartMatch(1, 21));
            room.Update(0);
            return room;
        }
        int Hunter(Room r) => r.Members.First(m => m.Info.PlayingAs == Team.Hunter).Id;
        int[] Animals(Room r) => r.Members.Where(m => m.Info.PlayingAs == Team.Animal).Select(m => m.Id).ToArray();

        // Todos os Animais saem: o Caçador ganha, mas o motivo diz que saíram (não que foram apanhados).
        var a = Playing();
        foreach (var id in Animals(a)) a.Leave(id);
        Assert.Equal(Winner.Hunters, a.Match.Winner);
        Assert.Equal("Os Animais saíram da partida.", a.Match.EndReason);

        // O Caçador sai: ganham os Animais.
        var b = Playing();
        b.Leave(Hunter(b));
        Assert.Equal(Winner.Animals, b.Match.Winner);
        Assert.Equal("O Caçador saiu da partida.", b.Match.EndReason);

        // O tempo acaba: ganham os Animais.
        var c = Playing();
        c.Match.SetTimeLeft(0.05f);
        c.Update(0.1);
        Assert.Equal(Winner.Animals, c.Match.Winner);
        Assert.True(c.Match.EndReason.StartsWith("O tempo acabou"), c.Match.EndReason);

        // Um Animal desligado (ainda dentro do tempo de reconexão) continua em jogo: não acaba a ronda.
        var d = Playing();
        foreach (var id in Animals(d)) d.MarkDisconnected(id, 0.2);
        d.Update(0.3);
        Assert.Equal(Winner.None, d.Match.Winner, "Animais desligados continuam (controlados pelo servidor)");
        d.Update(0.3 + NetConfig.ReconnectGraceMatch);
        Assert.Equal(Winner.Hunters, d.Match.Winner, "passado o tempo de reconexão saem de vez");
    }

    [Test]
    public static void Reconnect_DuringResultsReceivesThem()
    {
        var mgr = new RoomManager(seed: 6) { RequireRecordings = false };
        var (room, _) = mgr.Create(1, "Ana", MatchSettings.Defaults().ToJson(), true);
        room.Join(2, "Bruno");
        room.Join(3, "Carla");
        Assert.Equal(null, room.StartMatch(1, 33));
        room.Update(0);
        room.MarkDisconnected(3, 0.1);
        room.Match.SetTimeLeft(0.01f);
        room.Update(0.2);
        Assert.True(room.IntermissionUntil != null && room.LastResult != null, "resultados da ronda");
        room.Outbox.Clear();
        room.MarkReconnected(3);
        Assert.True(room.Outbox.Any(o => o.To == 3 && o.Packet == room.LastResult), "quem volta recebe os resultados");
    }

    [Test]
    public static async Task Net_AllWinConditionsReachEveryone()
    {
        Room.IntermissionSec = 1.5f;
        using var rig = await Setup(3, BasePort);
        await CreateRoom(rig, new MatchSettings { RoomName = "Vitórias", Rounds = 3 });
        rig.Clients[0].StartMatch();
        await Until(() => rig.Clients.All(c => c.Room.Phase == RoomPhase.Playing && c.MatchState?.Round == 1), "ronda 1");

        // Ronda 1: o tempo acaba → Animais.
        rig.Room.Match.SetTimeLeft(0.2f);
        await Until(() => rig.Clients.All(c => c.LastResult?.Round == 1), "resultados da ronda 1 em todos");
        foreach (var c in rig.Clients)
        {
            Assert.Equal(Winner.Animals, c.LastResult.Winner);
            Assert.True(c.LastResult.Reason.StartsWith("O tempo acabou"), c.LastResult.Reason);
        }

        // Ronda 2: o Caçador sai da sala → Animais.
        await Until(() => rig.Clients.All(c => c.MatchState?.Round == 2 && !c.MatchState.InIntermission), "ronda 2", 900);
        var hunter = ClientPlaying(rig, Team.Hunter);
        hunter.LeaveRoom();
        var rest = rig.Clients.Where(c => c != hunter).ToArray();
        await Until(() => rest.All(c => c.LastResult?.Round == 2), "resultados da ronda 2");
        foreach (var c in rest)
        {
            Assert.Equal(Winner.Animals, c.LastResult.Winner);
            Assert.Equal("O Caçador saiu da partida.", c.LastResult.Reason);
        }

        // Ronda 3 (com os 2 que ficaram): o Animal sai → Caçador, e é a classificação final.
        await Until(() => rest.All(c => c.MatchState?.Round == 3 && !c.MatchState.InIntermission), "ronda 3", 900);
        var animal = rest.First(c => c.Me.PlayingAs == Team.Animal);
        var last = rest.First(c => c != animal);
        Assert.Equal(Team.Hunter, last.Me.PlayingAs, "o Caçador rodou");
        animal.LeaveRoom();
        await Until(() => last.LastResult?.Round == 3, "resultados finais");
        Assert.True(last.LastResult.Final, "é a classificação final");
        Assert.Equal(Winner.Hunters, last.LastResult.Winner);
        Assert.Equal("Os Animais saíram da partida.", last.LastResult.Reason);
        await Until(() => last.Room.Phase == RoomPhase.Lobby, "volta ao lobby", 300);
    }

    [Test]
    public static void Graphics_FirstRunQualityFollowsGpu()
    {
        Assert.Equal(GraphicsQuality.Baixa, GraphicsPrefs.SuggestedQuality(RenderingDevice.DeviceType.IntegratedGpu), "placa integrada");
        Assert.Equal(GraphicsQuality.Baixa, GraphicsPrefs.SuggestedQuality(RenderingDevice.DeviceType.Cpu));
        Assert.Equal(GraphicsQuality.Alta, GraphicsPrefs.SuggestedQuality(RenderingDevice.DeviceType.DiscreteGpu), "placa dedicada");
    }

    [Test]
    public static void Graphics_AntiAliasingApplied()
    {
        var vp = TestRunner.Current.GetTree().Root;
        var before = GraphicsPrefs.Current;
        try
        {
            Assert.Equal(AntiAliasMode.Smaa, new GraphicsPrefs().AntiAliasing, "predefinição");
            new GraphicsPrefs { Quality = GraphicsQuality.Alta, AntiAliasing = AntiAliasMode.Smaa }.Apply(vp);
            Assert.Equal(Viewport.Msaa.Msaa4X, vp.Msaa3D);
            Assert.Equal(Viewport.ScreenSpaceAAEnum.Smaa, vp.ScreenSpaceAA);
            Assert.False(vp.UseTaa);
            new GraphicsPrefs { Quality = GraphicsQuality.Baixa, AntiAliasing = AntiAliasMode.Taa }.Apply(vp);
            Assert.Equal(Viewport.Msaa.Disabled, vp.Msaa3D);
            Assert.True(vp.UseTaa);
            var bad = new GraphicsPrefs { AntiAliasing = (AntiAliasMode)42 };
            bad.Sanitize();
            Assert.Equal(AntiAliasMode.Smaa, bad.AntiAliasing, "valor inválido corrigido");
        }
        finally { before.Apply(vp); vp.UseTaa = false; vp.ScreenSpaceAA = Viewport.ScreenSpaceAAEnum.Disabled; vp.Msaa3D = Viewport.Msaa.Disabled; }
    }

    [Test]
    public static void Textures_HaveMipmapsAndSmoothFoliage()
    {
        // Sem mipmaps a relva e as folhas cintilam ao longe.
        foreach (var f in System.IO.Directory.GetFiles(ProjectSettings.GlobalizePath("res://Assets"), "*.png.import", System.IO.SearchOption.AllDirectories))
            Assert.True(System.IO.File.ReadAllText(f).Contains("mipmaps/generate=true"), System.IO.Path.GetFileName(f) + " sem mipmaps");
        var mesh = QuemMuge.Client.World.MapBuilder.LoadMergedMesh("CommonTree_1");
        bool leaves = false;
        for (int s = 0; s < mesh.GetSurfaceCount(); s++)
            if (mesh.SurfaceGetMaterial(s) is BaseMaterial3D m && m.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor)
            {
                leaves = true;
                Assert.Equal(BaseMaterial3D.AlphaAntiAliasing.AlphaToCoverageAndToOne, m.AlphaAntialiasingMode, "folhas suavizadas");
                Assert.Equal(BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic, m.TextureFilter);
            }
        Assert.True(leaves, "a árvore tem folhas recortadas");
    }

    // ---------- Reconexões ----------

    [Test]
    public static async Task Net_ReconnectKeepsRoleSpeciesAndControl()
    {
        Room.IntermissionSec = 2f;
        using var rig = await Setup(3, BasePort + 1);
        await CreateRoom(rig, new MatchSettings { RoomName = "Volta", Rounds = 2 });
        rig.Clients[0].StartMatch();
        await Until(() => rig.Clients.All(c => c.Room.Phase == RoomPhase.Playing && c.SnapshotActors.Count == 3), "partida");

        // Um Animal perde a ligação a meio da ronda.
        var animal = ClientPlaying(rig, Team.Animal);
        int id = animal.PlayerId;
        string species = animal.Me.SpeciesId;
        animal.SimulateConnectionLoss();
        var other = rig.Clients.First(c => c != animal);
        await Until(() => other.Room.Members.Any(m => m.Id == id && !m.Connected), "os outros veem-no sem ligação");
        Assert.True(rig.Room.Simulation.Players.ContainsKey(id), "continua no mundo (controlado pelo servidor)");

        await Until(() => animal.Status == ClientStatus.Online && animal.Room != null, "voltou", 900);
        Assert.Equal(id, animal.PlayerId, "mesmo jogador");
        Assert.Equal(Team.Animal, animal.Me.PlayingAs, "mesma equipa");
        Assert.Equal(species, animal.Me.SpeciesId, "mesma espécie");
        Assert.True(animal.IsAlive(id), "continua vivo");
        await Until(() => animal.SnapshotActors.ContainsKey(id) && animal.NpcCatalogMatch == animal.Room.MatchId, "recebe estado e NPCs");

        // Volta a controlar o animal: os inputs seguintes (sequência continua) são aceites.
        var sim = rig.Room.Simulation.Players[id];
        var start = sim.State.Position;
        uint seq = sim.LastSeq + 1;
        for (int i = 0; i < 60; i++)
        {
            animal.SendInput(new PlayerInput { Seq = seq++, Move = new Vector2(0, 1), Run = true, ViewYaw = sim.State.Yaw, Dt = 1f / 60f });
            await Frames(1);
        }
        await Frames(10);
        Assert.True(sim.State.Position.DistanceTo(start) > 1f, "o servidor aceita os inputs depois de voltar");

        // O Caçador perde a ligação e volta: continua a poder disparar.
        var hunter = ClientPlaying(rig, Team.Hunter);
        hunter.SimulateConnectionLoss();
        await Until(() => hunter.Status == ClientStatus.Online && hunter.Room != null, "Caçador voltou", 900);
        int before = rig.Room.Match.ShotsFired;
        hunter.Shoot(hunter.SnapshotTime, 0, -0.2f);
        await Until(() => rig.Room.Match.ShotsFired == before + 1, "disparo aceite depois de voltar");
    }

    [Test]
    public static async Task Net_CableCutThenBackThroughBadNetwork()
    {
        // O cliente 2 liga-se por uma ligação má; depois "desliga-se o cabo" (nada passa) e volta.
        var proxy = new LagProxy("127.0.0.1", BasePort + 2) { LatencyMs = 120, JitterMs = 20, Loss = 0.03f };
        using var rig = await Setup(3, BasePort + 2, i => i == 1 ? proxy : null);
        await CreateRoom(rig, new MatchSettings { RoomName = "Cabo" });
        rig.Clients[0].StartMatch();
        await Until(() => rig.Clients.All(c => c.Room.Phase == RoomPhase.Playing && c.SnapshotActors.Count == 3), "partida", 900);

        var cut = rig.Clients[1];
        int id = cut.PlayerId;
        var role = cut.Me.PlayingAs;
        proxy.Blackhole = true;
        // Sem nada a passar, o servidor e o cliente dão a ligação como perdida (tempo limite do ENet).
        // Limite do ENet: até 10 s; margem larga porque, com todos os testes a correr, as imagens podem atrasar.
        await Until(() => rig.Room.Get(id).DisconnectedAt != null, "servidor deteta o corte", 60 * 20);
        await Until(() => cut.Status == ClientStatus.Reconnecting, "cliente deteta o corte", 60 * 14);
        Assert.Equal(RoomPhase.Playing, rig.Room.Phase, "a partida continua para os outros");
        proxy.Blackhole = false;
        await Until(() => cut.Status == ClientStatus.Online && cut.Room != null, "volta a ligar sozinho", 60 * 15);
        Assert.Equal(id, cut.PlayerId);
        Assert.Equal(role, cut.Me.PlayingAs, "mesmo papel");
        await Until(() => rig.Room.Get(id).DisconnectedAt == null, "servidor marca ligado");
        int snaps = cut.SnapshotsReceived;
        await Frames(60);
        Assert.True(cut.SnapshotsReceived - snaps >= 12, $"volta a receber o jogo ({cut.SnapshotsReceived - snaps} estados/s)");
    }

    // ---------- Permissões do anfitrião ----------

    [Test]
    public static async Task Net_HostPermissionsEveryAction()
    {
        using var rig = await Setup(3, BasePort + 3);
        await CreateRoom(rig, new MatchSettings { RoomName = "Regras" });
        var (host, b, c) = (rig.Clients[0], rig.Clients[1], rig.Clients[2]);

        async Task Refused(GameClient who, Action act, string expected, string what)
        {
            rig.ClearErrors();
            act();
            await Until(() => rig.ErrorOf(who) != "", what);
            Assert.Equal(expected, rig.ErrorOf(who), what);
        }

        // Quem não é anfitrião não pode administrar nada.
        await Refused(b, () => b.Kick(c.PlayerId), OnlyHost, "expulsar");
        await Refused(b, () => b.TransferHost(b.PlayerId), OnlyHost, "passar liderança");
        await Refused(b, () => b.SetTeam(c.PlayerId, Team.Hunter), OnlyHost, "mudar equipas");
        await Refused(b, () => b.SetCustomMode(false), OnlyHost, "modo da partida");
        await Refused(b, () => b.UpdateSettings(new MatchSettings { RoomName = "X" }), OnlyHost, "configurações");
        await Refused(b, () => b.StartMatch(), OnlyHost, "iniciar");
        await Refused(b, () => b.EndMatch(), OnlyHost, "terminar");
        Assert.Equal(3, host.Room.Members.Count, "ninguém foi expulso");

        // O anfitrião passa a liderança: o antigo perde as permissões, o novo ganha-as.
        host.TransferHost(b.PlayerId);
        await Until(() => rig.Clients.All(x => x.Room.HostId == b.PlayerId), "nova liderança em todos");
        await Refused(host, () => host.StartMatch(), OnlyHost, "o antigo anfitrião já não inicia");

        // Equipas manuais definidas pelo novo anfitrião são respeitadas.
        b.UpdateSettings(new MatchSettings { RoomName = "Regras", AutoTeams = false });
        await Until(() => !MatchSettings.FromJson(c.Room.SettingsJson).AutoTeams, "equipas manuais");
        b.SetTeam(c.PlayerId, Team.Hunter);
        b.SetTeam(host.PlayerId, Team.Animal);
        b.SetTeam(b.PlayerId, Team.Animal);
        await Until(() => c.Room.Members.All(m => m.Team != Team.Auto), "equipas escolhidas");
        b.StartMatch();
        await Until(() => rig.Clients.All(x => x.Room.Phase == RoomPhase.Playing), "partida");
        Assert.Equal(Team.Hunter, c.Me.PlayingAs, "Caçador escolhido pelo anfitrião");
        Assert.Equal(Team.Animal, host.Me.PlayingAs);

        // A meio da partida: configurações e equipas bloqueadas até para o anfitrião.
        await Refused(b, () => b.UpdateSettings(new MatchSettings { RoomName = "Y" }),
            "As configurações só mudam no lobby (aplicam-se à partida seguinte).", "configurar a meio");
        await Refused(b, () => b.SetTeam(host.PlayerId, Team.Hunter), "As equipas só mudam no lobby.", "equipas a meio");

        // Expulsar a meio da partida: sai do jogo e não pode voltar a entrar.
        string left = null;
        host.RoomLeft += r => left = r;
        b.Kick(host.PlayerId);
        await Until(() => left != null, "o expulso é avisado");
        Assert.False(rig.Room.Simulation.Players.ContainsKey(host.PlayerId), "saiu do mundo do jogo");
        await Refused(host, () => host.JoinRoom(rig.Code), "Foste expulso desta sala.", "expulso não volta");

        // Terminar a partida (anfitrião) volta ao lobby.
        b.EndMatch();
        await Until(() => b.Room.Phase == RoomPhase.Lobby && c.Room.Phase == RoomPhase.Lobby, "lobby");
    }

    // ---------- Modos de microfone ----------

    [Test]
    public static async Task Mic_AlwaysOnAndPushToTalk()
    {
        using var rig = await Setup(2, BasePort + 4);
        await CreateRoom(rig, new MatchSettings { RoomName = "Microfone" });
        var (a, b) = (rig.Clients[0], rig.Clients[1]);
        InputSetup.Ensure();
        int heard = 0;
        b.VoiceReceived += (speaker, _, _) => { if (speaker == a.PlayerId) heard++; };

        VoiceChat Make(string sim, MicMode mode)
        {
            VoiceChat.ForcedSimulation = sim;
            var v = new VoiceChat { Client = a };
            Root.AddChild(v);
            v.ApplyPrefs(new AudioPrefs { Mode = mode });
            v.EnsureMic();
            return v;
        }
        async Task<int> Sent(VoiceChat v, int frames) { int s = v.PacketsSent; await Frames(frames); return v.PacketsSent - s; }

        try
        {
            // Sempre ligado: com som transmite; em silêncio o corte de ruído não deixa passar nada.
            var on = Make("som", MicMode.AlwaysOn);
            await Frames(10);
            Assert.True(await Sent(on, 30) > 10, "sempre ligado com som: transmite");
            await Until(() => heard > 10, "o outro jogador ouve");
            on.QueueFree();
            var quiet = Make("silencio", MicMode.AlwaysOn);
            await Frames(10);
            Assert.Equal(0, await Sent(quiet, 30), "silêncio: nada é enviado");
            quiet.QueueFree();

            // Pressionar para falar: só com a tecla carregada.
            var ptt = Make("som", MicMode.PushToTalk);
            await Frames(10);
            Assert.Equal(0, await Sent(ptt, 30), "sem tecla: não transmite");
            Input.ActionPress(InputSetup.Talk);
            await Frames(3);
            Assert.True(await Sent(ptt, 30) > 10, "com a tecla: transmite");
            Assert.True(ptt.Transmitting && ptt.MicLive, "indicador a transmitir");
            Input.ActionRelease(InputSetup.Talk);
            await Frames(3);
            Assert.Equal(0, await Sent(ptt, 30), "largou a tecla: pára");
            Assert.False(ptt.MicLive);
            ptt.QueueFree();
        }
        finally
        {
            Input.ActionRelease(InputSetup.Talk);
            VoiceChat.ForcedSimulation = "";
        }
    }

    // ---------- Muitos jogadores numa ligação má ----------

    [Test]
    public static async Task Net_TenPlayersOnBadNetwork()
    {
        Room.IntermissionSec = 1.5f;
        const int N = 10;
        var proxy = new LagProxy("127.0.0.1", BasePort + 5, seed: 7) { LatencyMs = 150, JitterMs = 30, Loss = 0.05f };
        using var rig = await Setup(N, BasePort + 5, _ => proxy);
        await CreateRoom(rig, new MatchSettings { RoomName = "Cheia", MaxPlayers = 10, MaxAnimals = 9, Rounds = 2 });
        Assert.Equal(10, rig.Room.Members.Count);

        // Voz no lobby (todos se ouvem): perda de 5 % em cada sentido, mas quase tudo chega.
        var speaker = rig.Clients[1];
        var heardBy = rig.Clients.ToDictionary(c => c, _ => 0);
        foreach (var c in rig.Clients) c.VoiceReceived += (sid, _, _) => { if (sid == speaker.PlayerId) heardBy[c]++; };
        var voice = SyntheticSound.EncodeFrames(SyntheticSound.Moo(2f));
        // 50 blocos/s, como o jogo (um bloco de 20 ms por cada 20 ms).
        for (int f = 0, i = 0; i < 100; f++) { if (f % 6 != 5) { speaker.SendVoice((ushort)i, voice[i % voice.Count]); i++; } await Frames(1); }
        await Frames(40);
        GD.Print("[fase7] voz recebida: " + string.Join(" ", rig.Clients.Select(c => heardBy[c])) + $" perdidos no proxy {proxy.PacketsDropped}");
        foreach (var c in rig.Clients.Where(c => c != speaker))
            Assert.True(heardBy[c] >= 75, $"{c.PlayerName} recebeu {heardBy[c]}/100 blocos de voz");

        rig.Clients[0].StartMatch();
        await Until(() => rig.Clients.All(c => c.Room.Phase == RoomPhase.Playing && c.SnapshotActors.Count == N), "partida com 10", 900);
        var room = rig.Room;
        Assert.Equal(1, room.Members.Count(m => m.Info.PlayingAs == Team.Hunter));
        Assert.Equal(9, room.Members.Count(m => m.Info.PlayingAs == Team.Animal));
        rig.Server.ResetTickStats();

        // Cada jogador mexe-se com previsão + reconciliação, como no jogo.
        var movers = rig.Clients.ToDictionary(c => c, c =>
        {
            var sp = room.Simulation.Players[c.PlayerId];
            return new PredictedMover(room.Simulation.Map, sp.Params, sp.State);
        });
        var seen = rig.Clients.ToDictionary(c => c, c => c.SnapshotsReceived);
        var gap = rig.Clients.ToDictionary(c => c, _ => 0);
        var maxGap = rig.Clients.ToDictionary(c => c, _ => 0);
        var firstSnaps = rig.Clients.ToDictionary(c => c, c => c.SnapshotsReceived);
        var rng = new Random(3);
        var dirs = rig.Clients.ToDictionary(c => c, _ => Vector2.Zero);
        var hunter = ClientPlaying(rig, Team.Hunter);
        int shots = 0, shotsBefore = room.Match.ShotsFired;
        long bytesBefore = proxy.BytesToClients;
        float maxLateCorrection = 0;
        const int playFrames = 60 * 8;
        for (int f = 0; f < playFrames; f++)
        {
            foreach (var c in rig.Clients)
            {
                if (f % 60 == 0) dirs[c] = rng.Next(4) == 0 ? Vector2.Zero : new Vector2((float)rng.NextDouble() * 2 - 1, 1).Normalized();
                var m = movers[c];
                var input = m.Predict(new PlayerInput { Move = dirs[c], Run = f % 120 < 60, ViewYaw = m.State.Yaw + (float)(rng.NextDouble() - 0.5) * 0.05f, Dt = 1f / 60f });
                c.SendInput(input);
                if (c.SnapshotsReceived != seen[c])
                {
                    seen[c] = c.SnapshotsReceived;
                    maxGap[c] = Math.Max(maxGap[c], gap[c]);
                    gap[c] = 0;
                    if (c.SnapshotActors.TryGetValue(c.PlayerId, out var st))
                    {
                        m.Reconcile(st, c.SnapshotAck);
                        if (f > 120) maxLateCorrection = Math.Max(maxLateCorrection, m.LastCorrection);
                    }
                }
                else gap[c]++;
            }
            if (f % 90 == 20) // (a arma recarrega em 0,9 s)
            {
                hunter.Shoot(hunter.SnapshotTime, (float)(rng.NextDouble() * Math.Tau), -0.1f);
                shots++;
            }
            await Frames(1);
        }
        float seconds = playFrames / 60f;
        double kbPerClient = (proxy.BytesToClients - bytesBefore) / 1024.0 / seconds / N;
        GD.Print($"[fase7] 10 jogadores, 150 ms ±30, 5 % perda: {kbPerClient:0.0} KB/s por jogador, " +
                 $"passo do servidor {rig.Server.AvgTickMs:0.00} ms (máx. {rig.Server.MaxTickMs:0.0}), " +
                 $"maior falha de estados {maxGap.Values.Max()} imagens, maior correção {maxLateCorrection:0.000} m, " +
                 $"{room.Match.Npcs.Count} NPCs, {proxy.PacketsDropped} pacotes perdidos");

        foreach (var c in rig.Clients)
        {
            float rate = (c.SnapshotsReceived - firstSnaps[c]) / seconds;
            Assert.True(rate >= 15, $"{c.PlayerName}: {rate:0.0} estados/s (esperado ~20)");
            Assert.True(maxGap[c] <= 30, $"{c.PlayerName}: {maxGap[c]} imagens sem estado");
        }
        Assert.True(maxLateCorrection < 0.5f, $"previsão estável (maior correção {maxLateCorrection:0.000} m)");
        Assert.True(kbPerClient < 60, $"tráfego por jogador {kbPerClient:0.0} KB/s");
        Assert.True(rig.Server.AvgTickMs < 5, $"servidor leve ({rig.Server.AvgTickMs:0.00} ms por passo)");

        // Todos param (o jogo continua a enviar inputs parados): a previsão converge para o servidor.
        for (int f = 0; f < 60; f++)
        {
            foreach (var c in rig.Clients)
            {
                c.SendInput(movers[c].Predict(new PlayerInput { ViewYaw = movers[c].State.Yaw, Dt = 1f / 60f }));
                if (c.SnapshotActors.TryGetValue(c.PlayerId, out var st)) movers[c].Reconcile(st, c.SnapshotAck);
            }
            await Frames(1);
        }
        await Frames(30);
        // (um Animal atingido pelos tiros ao acaso sai do mundo: esses não contam)
        foreach (var c in rig.Clients.Where(c => room.Simulation.Players.ContainsKey(c.PlayerId)))
        {
            movers[c].Reconcile(c.SnapshotActors[c.PlayerId], c.SnapshotAck);
            float diff = movers[c].State.Position.DistanceTo(room.Simulation.Players[c.PlayerId].State.Position);
            Assert.True(diff < 0.02f, $"{c.PlayerName}: cliente e servidor diferem {diff:0.000} m");
            // (só os últimos podem ficar por confirmar, se o último pacote se perdeu)
            Assert.True(movers[c].PendingCount <= 4, $"{c.PlayerName}: {movers[c].PendingCount} inputs por confirmar");
        }
        await Until(() => room.Match.ShotsFired - shotsBefore == shots, $"todos os {shots} disparos chegaram (fiáveis)");

        // Fim das rondas: todos recebem os resultados e voltam juntos ao lobby.
        room.Match.SetTimeLeft(0.1f);
        await Until(() => rig.Clients.All(c => c.LastResult?.Round == 1), "resultados da ronda 1 em todos", 900);
        await Until(() => rig.Clients.All(c => c.MatchState?.Round == 2 && c.SnapshotMatch == c.Room.MatchId), "ronda 2 em todos", 900);
        rig.Room.Match.SetTimeLeft(0.1f);
        await Until(() => rig.Clients.All(c => c.LastResult?.Final == true && c.Room.Phase == RoomPhase.Lobby), "classificação final em todos", 1200);
        foreach (var c in rig.Clients)
        {
            Assert.Equal(10, c.LastResult.Entries.Count, $"{c.PlayerName}: todos na classificação");
            Assert.Equal(rig.Clients[0].Room.HostId, c.Room.HostId, "mesmo anfitrião em todos");
            Assert.Equal(10, c.Room.Members.Count);
        }
    }
}
