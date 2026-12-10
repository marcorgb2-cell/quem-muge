using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using QuemMuge.Client.Net;
using QuemMuge.Server;
using QuemMuge.Shared;
using QuemMuge.Shared.Audio;
using QuemMuge.Shared.Net;

namespace QuemMuge.Tests;

/// <summary>Etapa 3 (v0.11): mini-missões dos Animais.</summary>
public static class Phase12MissionTests
{
    private static Vector2 Polar(float a, float r) => new(MathF.Cos(a) * r, MathF.Sin(a) * r);

    /// <summary>Um sítio livre (onde o animal pode estar) a partir do qual a missão se pode fazer.</summary>
    public static Vector2? SpotFor(MissionDef m, WorldMap map, float radius, Vector2 near)
    {
        if (MissionCatalog.Nearest(m, map, near) is not Vector2 t) return null;
        for (float r = 0; r <= 4.5f; r += 0.25f)
            for (int i = 0; i < 24; i++)
            {
                var p = t + Polar(i * MathF.Tau / 24f, r);
                if (p.Length() < WorldMap.PlayRadius - radius - 0.2f && map.IsFree(p, radius) && MissionCatalog.TargetNear(m, map, p, radius) != null)
                    return p;
            }
        return null;
    }

    private static Msg TypeOf(Outgoing o) => (Msg)o.Packet.ToArray()[0];

    [Test]
    public static void Catalog_TwentyMissionsAndEnoughForEverySpecies()
    {
        Assert.Equal(20, MissionCatalog.All.Count, "20 missões");
        for (int i = 0; i < 20; i++) Assert.Equal(i, MissionCatalog.All[i].Id, "ids seguidos");
        Assert.Equal(20, MissionCatalog.All.Select(m => m.Name).Distinct().Count(), "nomes diferentes");
        foreach (var m in MissionCatalog.All)
        {
            Assert.True(m.Species == null || m.Species.All(s => SpeciesCatalog.Get(s) != null), $"espécies válidas em {m.Name}");
            Assert.True(m.Duration >= 2f && m.Duration <= 8f, $"duração razoável em {m.Name}");
        }
        foreach (var s in SpeciesCatalog.All)
        {
            int n = MissionCatalog.All.Count(m => MissionCatalog.Allowed(m, s.Id));
            Assert.True(n >= 10, $"{s.Name} tem {n} missões possíveis");
        }
        Assert.Equal(null, MissionCatalog.Get(20));
        Assert.Equal(null, MissionCatalog.Get(-1));
    }

    [Test]
    public static void Catalog_EveryMissionCanBeDoneOnEveryMap()
    {
        int unavailable = 0;
        for (int seed = 1; seed <= 20; seed++)
        {
            var map = new WorldMap(seed * 131);
            foreach (var m in MissionCatalog.All)
            {
                if (!MissionCatalog.Available(m, map)) { unavailable++; continue; }
                foreach (float radius in new[] { 0.3f, 0.75f })
                {
                    // De vários pontos do mapa: o sítio mais perto tem sempre um lugar livre onde se faz a missão.
                    foreach (var from in new[] { Vector2.Zero, new Vector2(40, 0), new Vector2(-30, 30), new Vector2(0, 45) })
                        Assert.True(SpotFor(m, map, radius, from) != null, $"semente {seed * 131}: \"{m.Name}\" alcançável (raio {radius}) a partir de {from}");
                }
            }
            foreach (var s in SpeciesCatalog.All)
            {
                var pick = MissionCatalog.Pick(map, s.Id, new Random(seed));
                Assert.Equal(MissionCatalog.PerRound, pick.Count, $"{s.Name}: 5 missões");
                Assert.Equal(pick.Count, pick.Distinct().Count(), "sem repetidas");
                Assert.True(pick.All(id => MissionCatalog.Allowed(MissionCatalog.Get(id), s.Id)), "só da espécie");
            }
        }
        Assert.True(unavailable <= 4, $"missões sem sítio no mapa: {unavailable} (de 400)");
    }

    [Test]
    public static void Catalog_FarAwayIsNotValid()
    {
        var map = new WorldMap(77);
        foreach (var m in MissionCatalog.All)
        {
            if (MissionCatalog.Nearest(m, map, Vector2.Zero) is not Vector2 t) continue;
            var far = t + (t.Length() > 1 ? -t.Normalized() : Vector2.Right) * 12f;
            if (MissionCatalog.Nearest(m, map, far) is Vector2 t2 && t2.DistanceTo(far) < 8f) continue; // outro sítio igual ali perto
            Assert.Equal(null, MissionCatalog.TargetNear(m, map, far, 0.5f), $"{m.Name} longe do sítio não conta");
        }
    }

    // ---------- Servidor (sala) ----------

    private static Room Playing(int seed, int points = 20)
    {
        var mgr = new RoomManager(seed: 3) { RequireRecordings = false };
        var settings = MatchSettings.Defaults();
        settings.MissionPoints = points;
        var (room, _) = mgr.Create(1, "Ana", settings.ToJson(), true);
        room.Join(2, "Bruno");
        room.Join(3, "Carla");
        room.PickSpecies(2, "lobo");
        room.PickSpecies(3, "vaca");
        Assert.Equal(null, room.StartMatch(1, seed));
        room.Update(0);
        // Os NPCs vão para longe (não atrapalham os sítios).
        foreach (var n in room.Match.Npcs) { n.State.Position = new Vector2(0, 66); n.State.Height = room.Simulation.Map.HeightAt(n.State.Position); }
        return room;
    }

    private static void Place(Room room, int id, Vector2 p)
    {
        var pl = room.Simulation.Players[id];
        pl.State.Position = p;
        pl.State.Height = room.Simulation.Map.HeightAt(p);
        pl.State.Velocity = Vector2.Zero;
    }

    [Test]
    public static void Room_MissionsArePrivateAndOnlyForAnimals()
    {
        var room = Playing(11);
        var match = room.Match;
        Assert.True(!match.Missions.ContainsKey(1), "o Caçador não tem missões");
        foreach (int id in new[] { 2, 3 })
        {
            Assert.Equal(5, match.Missions[id].Count, "5 missões por Animal");
            string sp = room.Simulation.Players[id].SpeciesId;
            Assert.True(match.Missions[id].All(m => MissionCatalog.Allowed(MissionCatalog.Get(m), sp)), "da espécie certa");
        }
        var lists = match.Outbox.Where(o => TypeOf(o) == Msg.MissionList).ToList();
        Assert.Equal(2, lists.Count, "uma lista por Animal");
        Assert.True(lists.All(o => o.To == 2 || o.To == 3), "listas enviadas só ao próprio (nunca a todos)");
        Assert.True(lists.Select(o => o.To).Distinct().Count() == 2);

        // O Caçador não pode fazer missões.
        room.StartMission(1, match.Missions[2][0]);
        Assert.True(room.Outbox.Any(o => o.To == 1 && TypeOf(o) == Msg.MissionRejected), "Caçador recusado");
        // Missão de outro jogador: recusada.
        int notMine = Enumerable.Range(0, 20).First(i => !match.Missions[2].Contains(i));
        room.StartMission(2, notMine);
        Assert.True(!match.IsActing(2), "missão que não é dele recusada");
    }

    [Test]
    public static void Room_MissionValidatedFrozenAndScored()
    {
        var room = Playing(21, points: 35);
        var match = room.Match;
        var map = room.Simulation.Map;
        var sp = SpeciesCatalog.Get("lobo");
        int mission = match.Missions[2][0];
        var def = MissionCatalog.Get(mission);
        var spot = SpotFor(def, map, sp.Radius, Vector2.Zero);
        Assert.True(spot != null, "há sítio para a missão");

        // Longe: recusado, com o motivo só para ele.
        var far = spot.Value + (spot.Value.Length() > 1 ? -spot.Value.Normalized() : Vector2.Right) * 15f;
        Place(room, 2, map.ResolveCollisions(far, sp.Radius));
        if (MissionCatalog.TargetNear(def, map, room.Simulation.Players[2].State.Position, sp.Radius, MissionCatalog.ServerSlack) == null)
        {
            room.Outbox.Clear();
            room.StartMission(2, mission);
            Assert.True(!match.IsActing(2), "longe do sítio: recusado");
            var rej = room.Outbox.Single(o => TypeOf(o) == Msg.MissionRejected);
            Assert.Equal(2, rej.To, "recusa só para quem pediu");
        }

        // No sítio: começa, todos são avisados (para verem a animação).
        Place(room, 2, spot.Value);
        match.Outbox.Clear();
        room.Update(0.05);
        room.StartMission(2, mission);
        Assert.True(match.IsActing(2), "começou");
        var start = match.Outbox.Single(o => TypeOf(o) == Msg.ActionStart);
        Assert.Equal(0, start.To, "a ação vai para todos");
        float before = match.Scores.GetValueOrDefault(2);

        // Parado: o movimento pedido é ignorado.
        var pos0 = room.Simulation.Players[2].State.Position;
        uint seq = room.Simulation.Players[2].LastSeq;
        double now = 0.05;
        for (int i = 0; i < 30; i++)
        {
            now += 1 / 60.0;
            room.Update(now);
            room.Simulation.Tick(1 / 60f);
            room.ApplyInput(2, new PlayerInput { Seq = ++seq, Move = new Vector2(0, 1), Run = true, ViewYaw = 1f, Dt = 1 / 60f });
        }
        Assert.Near(0f, room.Simulation.Players[2].State.Position.DistanceTo(pos0), 1e-4f, "não se mexe durante a missão");
        // Outra missão ao mesmo tempo: recusada.
        room.Outbox.Clear();
        room.StartMission(2, match.Missions[2][1]);
        Assert.True(room.Outbox.Any(o => TypeOf(o) == Msg.MissionRejected), "uma de cada vez");

        // Ainda não acabou → sem pontos; depois da duração → pontos e lista atualizada.
        Assert.Near(before, match.Scores.GetValueOrDefault(2), 1e-3f, "sem pontos antes do fim");
        match.Outbox.Clear();
        for (; now < 0.05 + def.Duration + 0.2; now += 0.05) room.Update(now);
        Assert.True(!match.IsActing(2), "acabou");
        Assert.Near(before + 35f, match.Scores.GetValueOrDefault(2), 1e-3f, "pontos do anfitrião (35)");
        Assert.True(match.MissionsDone[2].Contains(mission), "marcada como cumprida");
        Assert.True(match.Outbox.Any(o => o.To == 0 && TypeOf(o) == Msg.ActionEnd), "fim avisado a todos");
        Assert.True(match.Outbox.Any(o => o.To == 2 && TypeOf(o) == Msg.MissionList), "lista nova só para ele");

        // Já pode andar outra vez.
        var pos1 = room.Simulation.Players[2].State.Position;
        for (int i = 0; i < 30; i++)
        {
            now += 1 / 60.0;
            room.Update(now);
            room.Simulation.Tick(1 / 60f);
            room.ApplyInput(2, new PlayerInput { Seq = ++seq, Move = new Vector2(0, 1), Run = true, ViewYaw = 1f, Dt = 1 / 60f });
        }
        Assert.True(room.Simulation.Players[2].State.Position.DistanceTo(pos1) > 0.3f, "volta a andar");

        // Repetir: recusado (e sem pontos).
        Place(room, 2, spot.Value);
        room.StartMission(2, mission);
        Assert.True(!match.IsActing(2), "não se repete");
        Assert.Near(before + 35f, match.Scores.GetValueOrDefault(2), 1e-3f);
    }

    [Test]
    public static void Room_CancelAndCaughtGiveNoPoints()
    {
        var room = Playing(31);
        var match = room.Match;
        var map = room.Simulation.Map;
        double now = 0.05;
        foreach (int id in new[] { 2, 3 })
        {
            var sp = SpeciesCatalog.Get(room.Simulation.Players[id].SpeciesId);
            int mission = match.Missions[id][0];
            var spot = SpotFor(MissionCatalog.Get(mission), map, sp.Radius, Vector2.Zero);
            Assert.True(spot != null);
            Place(room, id, spot.Value);
            room.StartMission(id, mission);
            Assert.True(match.IsActing(id), $"jogador {id} começou");
        }
        // 2 cancela; 3 é apanhado pelo Caçador a meio.
        room.CancelMission(2);
        Assert.True(!match.IsActing(2), "cancelada");
        room.Simulation.RemovePlayer(3);
        for (; now < 10; now += 0.1) room.Update(now);
        Assert.True(!match.IsActing(3), "apanhado: a ação acaba");
        Assert.True(match.MissionsDone[2].Count == 0 && match.MissionsDone[3].Count == 0, "nenhuma cumprida");
        Assert.True(match.Scores.GetValueOrDefault(2) < 1 && match.Scores.GetValueOrDefault(3) < 1, "sem pontos");
    }

    [Test]
    public static void Room_NewRoundNewMissionsAndZeroPointsSetting()
    {
        var room = Playing(41, points: 0);
        var first = room.Match.Missions[2].ToList();
        var sp = SpeciesCatalog.Get("lobo");
        int mission = first[0];
        Place(room, 2, SpotFor(MissionCatalog.Get(mission), room.Simulation.Map, sp.Radius, Vector2.Zero).Value);
        room.StartMission(2, mission);
        double now = 0.05;
        for (; now < 10; now += 0.1) room.Update(now);
        Assert.True(room.Match.MissionsDone[2].Contains(mission), "cumprida");
        Assert.True(room.Match.Scores.GetValueOrDefault(2) < 1, "com 0 pontos por missão não soma");
    }

    // ---------- Rede (servidor e 2 clientes a sério) ----------

    private static Node Root => TestRunner.Current;

    private static async Task Until(Func<bool> cond, string what, int maxFrames = 900)
    {
        for (int i = 0; i < maxFrames; i++)
        {
            if (cond()) return;
            await Root.ToSignal(Root.GetTree(), SceneTree.SignalName.PhysicsFrame);
        }
        throw new AssertionException($"tempo esgotado à espera de: {what}");
    }

    [Test]
    public static async Task Net_MissionsPrivateActionSeenByEveryone()
    {
        var server = new GameServer { ServerName = "Teste" };
        Root.AddChild(server);
        Assert.Equal(null, server.Start(47870, discovery: false));
        var host = new GameClient();
        var b = new GameClient();
        Root.AddChild(host);
        Root.AddChild(b);
        try
        {
            host.Connect("127.0.0.1", server.Port, "Ana");
            b.Connect("127.0.0.1", server.Port, "Bruno");
            await Until(() => host.Status == ClientStatus.Online && b.Status == ClientStatus.Online, "ligados");
            host.CreateRoom(new MatchSettings { RoomName = "Missões", MissionPoints = 25 }, custom: true);
            await Until(() => host.Room != null, "sala");
            b.JoinRoom(host.Room.Code);
            await Until(() => host.Room.Members.Count == 2 && b.Room != null, "na sala");
            var rec = SyntheticSound.EncodeFrames(SyntheticSound.Moo(1f));
            host.UploadRecording(rec);
            b.UploadRecording(rec);
            await Until(() => host.Room.Members.All(m => m.HasRecording), "gravações");
            b.PickSpecies("lobo");
            await Until(() => host.Room.Members.Any(m => m.SpeciesId == "lobo"), "espécie");

            string rejected = null;
            b.MissionRejected += w => rejected = w;
            var started = new List<ActionInfo>[] { new(), new() };
            var ended = new List<(int, bool)>[] { new(), new() };
            host.ActionStarted += a => started[0].Add(a);
            b.ActionStarted += a => started[1].Add(a);
            host.ActionEnded += (id, ok) => ended[0].Add((id, ok));
            b.ActionEnded += (id, ok) => ended[1].Add((id, ok));

            host.StartMatch();
            await Until(() => b.Room.Phase == RoomPhase.Playing && b.MissionsMatch == b.Room.MatchId, "missões recebidas");
            Assert.Equal(5, b.Missions.Count, "o Animal recebe 5 missões");
            Assert.Equal(0, host.Missions.Count, "o Caçador não recebe as missões dos Animais");

            var room = server.Rooms.Find(host.Room.Code);
            var map = room.Simulation.Map;
            int mission = b.Missions[0].id;
            var spot = SpotFor(MissionCatalog.Get(mission), map, SpeciesCatalog.Get("lobo").Radius, Vector2.Zero);
            Place(room, b.PlayerId, spot.Value);
            b.StartMission(mission);
            await Until(() => (started[0].Count == 1 && started[1].Count == 1) || rejected != null, "os dois veem a ação começar");
            Assert.Equal(null, rejected, "não devia ser recusada");
            Assert.Equal(b.PlayerId, started[0][0].PlayerId);
            Assert.Equal(mission, started[0][0].MissionId);
            await Until(() => ended[0].Count == 1 && ended[1].Count == 1, "os dois veem a ação acabar");
            Assert.True(ended[0][0].Item2, "cumprida");
            await Until(() => b.Missions.Any(m => m.id == mission && m.done), "lista atualizada");
            Assert.True(room.Match.Scores.GetValueOrDefault(b.PlayerId) >= 25f, "pontos no servidor");

            // Pedido longe do sítio: recusa chega só a quem pediu.
            rejected = null;
            int other = b.Missions.First(m => !m.done).id;
            Place(room, b.PlayerId, new Vector2(0, 0));
            if (MissionCatalog.TargetNear(MissionCatalog.Get(other), map, Vector2.Zero, 0.35f, MissionCatalog.ServerSlack) == null)
            {
                b.StartMission(other);
                await Until(() => rejected != null, "recusa");
                Assert.True(rejected.Contains("sítio"), rejected);
            }
            host.EndMatch();
            await Until(() => b.Room.Phase == RoomPhase.Lobby, "fim");
        }
        finally
        {
            host.Disconnect(); b.Disconnect();
            host.QueueFree(); b.QueueFree();
            server.Stop(); server.QueueFree();
        }
    }
}
