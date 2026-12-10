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

/// <summary>
/// v0.8.1 (pedidos do teste): NPCs fazem o som gravado de vez em quando, arbustos sólidos
/// e o som dos outros deixa de se poder ouvir no lobby.
/// </summary>
public static class Phase9FixesTests
{
    private const int BasePort = 47930;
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

    // ---------- Sons dos NPCs ----------

    [Test]
    public static void NpcCalls_ServerPicksAnNpcOfEachSpecies()
    {
        var mgr = new RoomManager(seed: 3) { RequireRecordings = false };
        var (room, _) = mgr.Create(1, "Ana", MatchSettings.Defaults().ToJson(), true);
        room.Join(2, "Bruno");
        room.Join(3, "Carla");
        room.SetTeam(1, 1, Team.Hunter);
        room.SetTeam(1, 2, Team.Animal);
        room.SetTeam(1, 3, Team.Animal);
        room.PickSpecies(2, "vaca");
        room.PickSpecies(3, "macaco");
        Assert.Equal(null, room.StartMatch(1, 4));
        var m = room.Match;
        var calls = new List<(double t, SimNpc npc)>();
        for (double t = 0; t <= 120; t += 0.1)
        {
            m.Outbox.Clear();
            room.Update(t);
            foreach (var o in m.Outbox)
            {
                var r = new PacketReader(o.Packet.ToArray());
                if (r.Type != Msg.NpcCall) continue;
                Assert.Equal(0, o.To, "todos ouvem o mesmo NPC");
                var npc = m.Npc(r.Int());
                Assert.True(npc != null, "é um NPC que existe");
                calls.Add((t, npc));
            }
        }
        foreach (var sp in new[] { "vaca", "macaco" })
        {
            var mine = calls.Where(c => c.npc.SpeciesId == sp).ToList();
            Assert.True(mine.Count >= 4, $"{sp}: {mine.Count} sons em 2 minutos");
            Assert.True(mine[0].t < 13, $"{sp}: o primeiro som chega cedo ({mine[0].t:0.0} s)");
            for (int i = 1; i < mine.Count; i++)
            {
                double gap = mine[i].t - mine[i - 1].t;
                Assert.True(gap >= MatchRules.NpcCallMin - 0.2 && gap <= MatchRules.NpcCallMax + 0.2, $"{sp}: intervalo {gap:0.0} s");
            }
            Assert.True(mine.Select(c => c.npc.Id).Distinct().Count() > 1, $"{sp}: NPCs diferentes da manada");
        }
        Assert.Equal(calls.Count, m.NpcCalls);
        // Ronda acabada: os NPCs calam-se.
        m.ForceEnd(Winner.Animals, "teste");
        m.Outbox.Clear();
        for (double t = 121; t < 160; t += 0.5) room.Update(t);
        Assert.False(m.Outbox.Any(o => o.Packet.ToArray()[0] == (byte)Msg.NpcCall), "sem sons depois do fim");
    }

    [Test]
    public static async Task Net_NpcCallReachesEveryone()
    {
        var server = new GameServer { ServerName = "Teste" };
        Root.AddChild(server);
        Assert.Equal(null, server.Start(BasePort, discovery: false));
        var clients = new GameClient[2];
        var got = new List<int>[2];
        try
        {
            for (int i = 0; i < 2; i++)
            {
                var c = new GameClient();
                Root.AddChild(c);
                int k = i;
                got[k] = new List<int>();
                c.NpcCalled += id => got[k].Add(id);
                c.Connect("127.0.0.1", server.Port, $"P{i + 1}");
                clients[i] = c;
            }
            await Until(() => clients.All(c => c.Status == ClientStatus.Online), "todos ligados", 1200);
            clients[0].CreateRoom(new MatchSettings { RoomName = "Sons" }, custom: true);
            await Until(() => clients[0].Room != null, "sala criada", 900);
            clients[1].JoinRoom(clients[0].Room.Code);
            await Until(() => clients.All(c => c.Room != null && c.Room.Members.Count == 2), "todos na sala", 1200);
            var rec = SyntheticSound.EncodeFrames(SyntheticSound.Moo(1f));
            foreach (var c in clients) c.UploadRecording(rec);
            await Until(() => clients.All(c => c.Room.Members.All(m => m.HasRecording)), "gravações feitas", 1200);
            clients[0].StartMatch();
            await Until(() => clients.All(c => c.Room.Phase == RoomPhase.Playing && c.MatchState?.Round == 1), "ronda 1", 900);
            // O primeiro som de cada manada chega entre 3 e 12 s.
            await Until(() => got.All(g => g.Count >= 1), "os dois ouvem um NPC", 60 * 16);
            Assert.Equal(got[0][0], got[1][0], "o mesmo NPC para os dois");
            Assert.True(got[0][0] >= NetConfig.NpcIdBase, "id de NPC");
        }
        finally
        {
            foreach (var c in clients.Where(c => c != null)) { c.Disconnect(); c.QueueFree(); }
            server.Stop();
            server.QueueFree();
        }
    }

    // ---------- Arbustos sólidos ----------

    [Test]
    public static void Bushes_AreSolid()
    {
        var map = new WorldMap(QuemMuge.Client.Game.SandboxGame.Seed);
        var bushes = map.Decor.Where(d => d.Kind == DecorKind.Bush && d.Position.Length() < WorldMap.PlayRadius - 3).ToList();
        Assert.True(bushes.Count > 30, $"arbustos na zona jogável ({bushes.Count})");
        Assert.True(map.Solids.Count >= map.Obstacles.Count + map.Decor.Count(d => d.Kind == DecorKind.Bush), "arbustos e obstáculos travam o movimento");
        foreach (var b in bushes)
        {
            float r = WorldMap.BushRadiusPerScale * b.Scale;
            Assert.False(map.IsFree(b.Position, 0.1f), "não há lugar livre no meio do arbusto");
            var pushed = map.ResolveCollisions(b.Position + new Vector2(0.05f, 0.02f), 0.2f);
            // Com uma árvore encostada pode ficar a roçar as folhas, mas nunca dentro do arbusto.
            Assert.True(pushed.DistanceTo(b.Position) >= r - 1e-3f,
                $"empurrado para fora (arbusto {b.Position}, r {r:0.00}, ficou a {pushed.DistanceTo(b.Position):0.00}; vizinhos: " +
                string.Join(" ", map.Solids.Where(s => s.Position.DistanceTo(b.Position) < 4).Select(s => $"{s.Position.DistanceTo(b.Position):0.0}/{s.Radius:0.0}")) + ")");
        }
        // A andar contra um arbusto: para à beira, como numa árvore. O mais pequeno dos animais também.
        var settings = MatchSettings.Defaults();
        var smallest = SpeciesCatalog.All.OrderBy(s => s.Radius).First();
        var p = MoverParams.For(Role.Animal, settings, smallest);
        var bush = bushes.First(b => map.IsFree(b.Position + new Vector2(0, 4f), p.Radius + 0.2f));
        float rb = WorldMap.BushRadiusPerScale * bush.Scale;
        var st = new MoverState { Position = bush.Position + new Vector2(0, 4f) };
        float yaw = Movement.YawOf(new Vector2(0, -1));
        for (int i = 0; i < 240; i++)
        {
            st = Movement.Step(st, new PlayerInput { Move = new Vector2(0, 1), ViewYaw = yaw, Run = true, Dt = 1f / 60f }, p, map);
            Assert.True(st.Position.DistanceTo(bush.Position) >= rb + p.Radius - 1e-3f, $"{smallest.Name} não entra no arbusto");
        }
        // Os tiros continuam a atravessar os arbustos (só as árvores e as rochas os travam).
        Assert.False(map.Obstacles.Any(o => o.Position == bush.Position), "arbusto não é obstáculo para os tiros");
    }

    [Test]
    public static void Protocol_Version6()
    {
        Assert.True(NetConfig.ProtocolVersion >= 6, "mensagem nova (NpcCall): a 0.8.0 não se junta à 0.8.1");
        var r = new PacketReader(new PacketWriter(Msg.NpcCall).Int(NetConfig.NpcIdBase + 3).ToArray());
        Assert.Equal(Msg.NpcCall, r.Type);
        Assert.Equal(NetConfig.NpcIdBase + 3, r.Int());
    }
}
