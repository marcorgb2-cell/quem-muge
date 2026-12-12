using System;
using System.Linq;
using Godot;
using QuemMuge.Server;
using QuemMuge.Shared;
using QuemMuge.Shared.Net;

namespace QuemMuge.Tests;

/// <summary>v0.14: Caçador trancado na cabana, NPCs a correr e a fazer missões, colisões das rochas e arbustos.</summary>
public static class Phase16ChangesTests
{
    private static Msg TypeOf(Outgoing o) => (Msg)o.Packet.ToArray()[0];
    private static int IdOf(Outgoing o) => BitConverter.ToInt32(o.Packet.ToArray(), 1);

    private static Room Playing(int seed)
    {
        var mgr = new RoomManager(seed: seed) { RequireRecordings = false };
        var (room, _) = mgr.Create(1, "Ana", MatchSettings.Defaults().ToJson(), true);
        room.Join(2, "Bruno");
        room.Join(3, "Carla");
        room.Join(4, "Duarte");
        room.PickSpecies(2, "vaca");
        room.PickSpecies(3, "lobo");
        room.PickSpecies(4, "raposa");
        room.Update(0);
        Assert.Equal(null, room.StartMatch(1, seed * 31));
        return room;
    }

    private static double Run(Room room, double from, double seconds, double step = 0.05)
    {
        double t = from;
        for (; t < from + seconds; t += step) room.Update(t);
        return t;
    }

    [Test]
    public static void Hunter_LockedInCabinFor8Seconds()
    {
        var room = Playing(5);
        var m = room.Match;
        var map = room.Simulation.Map;
        var hunter = room.Simulation.Players.Values.First(p => p.Role == Role.Hunter);
        Assert.True(map.Cabin.Contains(hunter.State.Position, 0f), "o Caçador nasce dentro da cabana");
        double now = Run(room, 0.01, 0.5);
        Assert.True(map.HunterDoorLocked && m.DoorLockLeft > 7f, $"trancado no início ({m.DoorLockLeft:0.0} s)");

        // A andar para a porta durante 3 s: não sai.
        var st = new MoverState { Position = map.Cabin.DoorCenter - new Vector2(0, 1.2f) };
        float yaw = Movement.YawOf(new Vector2(0, 1));
        for (int i = 0; i < 180; i++)
            st = Movement.Step(st, new PlayerInput { Move = new Vector2(0, 1), ViewYaw = yaw, Run = true, Dt = 1f / 60f }, hunter.Params, map);
        Assert.True(map.Cabin.Contains(st.Position, 0f), $"não sai com a porta trancada ({st.Position})");

        now = Run(room, now, 8);
        Assert.False(map.HunterDoorLocked, "a porta abre aos 8 s");
        Assert.Equal(0f, m.DoorLockLeft);
        for (int i = 0; i < 180; i++)
            st = Movement.Step(st, new PlayerInput { Move = new Vector2(0, 1), ViewYaw = yaw, Run = true, Dt = 1f / 60f }, hunter.Params, map);
        Assert.False(map.Cabin.Contains(st.Position, 0f), $"depois sai ({st.Position})");

        // Os Animais nunca entram, mesmo com a porta aberta.
        var animal = room.Simulation.Players.Values.First(p => p.Role == Role.Animal);
        var a = new MoverState { Position = map.Cabin.DoorCenter + new Vector2(0, 1.5f) };
        float inYaw = Movement.YawOf(new Vector2(0, -1));
        for (int i = 0; i < 180; i++)
            a = Movement.Step(a, new PlayerInput { Move = new Vector2(0, 1), ViewYaw = inYaw, Dt = 1f / 60f }, animal.Params, map);
        Assert.False(map.Cabin.Contains(a.Position, 0f), "Animal não entra");

        // Ronda nova: volta a trancar.
        m.ForceEnd(Winner.Animals, "teste");
        Assert.False(map.HunterDoorLocked, "fim da ronda destranca");
    }

    [Test]
    public static void Npcs_RunSometimesAndDoMissions()
    {
        var room = Playing(9);
        var m = room.Match;
        m.SetTimeLeft(10_000);
        double now = 0.01;
        int runningSeen = 0, actingChecks = 0;
        for (int step = 0; step < 240 * 20; step++, now += 0.05)
        {
            room.Update(now);
            foreach (var n in m.Npcs)
            {
                if (n.Brain.Running && n.Brain.Current == NpcBrain.Mode.Walk && n.State.Speed > n.Params.RunSpeed * MoverParams.WalkFraction + 0.3f) runningSeen++;
                if (n.Brain.Current == NpcBrain.Mode.Acting) { actingChecks++; Assert.True(n.State.Speed < 0.05f, "parado durante a missão"); }
            }
        }
        var starts = m.Outbox.Where(o => TypeOf(o) == Msg.ActionStart).Select(IdOf).ToList();
        var npcStarts = starts.Where(id => id >= NetConfig.NpcIdBase).ToList();
        var ends = m.Outbox.Where(o => TypeOf(o) == Msg.ActionEnd).Select(IdOf).Where(id => id >= NetConfig.NpcIdBase).ToList();
        Assert.True(runningSeen > 0, "algum NPC correu sem ser atingido");
        Assert.True(m.NpcActionsStarted >= 3 && npcStarts.Count == m.NpcActionsStarted, $"NPCs fizeram missões ({m.NpcActionsStarted} em 4 min; {m.Npcs.Count} NPCs)");
        Assert.True(actingChecks > 0, "esteve parado a fazer a ação");
        Assert.True(ends.Count >= npcStarts.Count - m.Npcs.Count, "cada ação acaba e todos são avisados");
        Assert.Equal(0, m.MissionsCompleted, "missões dos NPCs não dão pontos a ninguém");
        Assert.True(m.Scores.Values.All(v => v == 0), "nenhum jogador ganhou pontos com isso");

        // Atingido a meio de uma missão: larga-a e foge (todos são avisados).
        var acting = m.Npcs.FirstOrDefault(n => n.Brain.Current == NpcBrain.Mode.Acting);
        for (int k = 0; acting == null && k < 4000; k++, now += 0.05) { room.Update(now); acting = m.Npcs.FirstOrDefault(n => n.Brain.Current == NpcBrain.Mode.Acting); }
        Assert.True(acting != null, "encontrei um NPC a fazer uma missão");
        m.Outbox.Clear();
        acting.Brain.Flee(acting.State.Position + new Vector2(5, 0), 3f);
        room.Update(now += 0.05);
        var end = m.Outbox.First(o => TypeOf(o) == Msg.ActionEnd && IdOf(o) == acting.Id);
        Assert.False(end.Packet.ToArray()[5] != 0, "ação interrompida (não cumprida)");
    }

    [Test]
    public static void Rocks_CollideWhereTheyAreDrawn()
    {
        var map = new WorldMap(QuemMuge.Client.Game.SandboxGame.Seed);
        var rocks = map.Obstacles.Where(o => o.Kind == ObstacleKind.Rock).ToList();
        Assert.True(rocks.Count > 10, $"rochas no mapa ({rocks.Count})");
        foreach (var r in rocks)
        {
            var c = WorldMap.SolidCenter(r);
            Assert.Near(WorldMap.RockRadius(r.Variant, r.Scale), r.Radius, 1e-4f, "raio do tamanho do modelo");
            Assert.True(r.Radius >= 1.35f * r.Scale, $"rocha não é mais pequena do que o desenho ({r.Radius:0.00} para escala {r.Scale:0.00})");
            Assert.True(map.Solids.Any(s => s.Position.DistanceTo(c) < 1e-3f && Math.Abs(s.Radius - Math.Min(r.Radius, 4f)) < 1e-3f), "sólido no centro do desenho");
            Assert.False(map.IsFree(c, 0.1f), "não há lugar livre dentro da rocha");
        }
        // A 3.ª rocha está desenhada 0,85 m (× escala) para um lado: a colisão vai com ela, rodada.
        var r3 = rocks.First(o => o.Variant == 2);
        float off = WorldMap.SolidCenter(r3).DistanceTo(r3.Position);
        Assert.Near(new Vector2(-0.11f, 0.85f).Length() * r3.Scale, off, 1e-3f, "centro deslocado como o desenho");
        // Rodar 90°: (x, z) → (z, −x), igual ao Basis(Vector3.Up, yaw) do desenho.
        var rot = WorldMap.SolidCenter(ObstacleKind.Rock, 2, Vector2.Zero, MathF.PI / 2, 1f);
        Assert.Near(0.85f, rot.X, 1e-3f); Assert.Near(0.11f, rot.Y, 1e-3f);

        // A andar contra a rocha: para à beira do desenho.
        var p = MoverParams.For(Role.Hunter, MatchSettings.Defaults());
        var rock = rocks.First(o => map.IsFree(WorldMap.SolidCenter(o) + new Vector2(0, o.Radius + 3f), p.Radius + 0.2f));
        var rc = WorldMap.SolidCenter(rock);
        var st = new MoverState { Position = rc + new Vector2(0, rock.Radius + 3f) };
        float yaw = Movement.YawOf(new Vector2(0, -1));
        for (int i = 0; i < 240; i++)
        {
            st = Movement.Step(st, new PlayerInput { Move = new Vector2(0, 1), ViewYaw = yaw, Run = true, Dt = 1f / 60f }, p, map);
            Assert.True(st.Position.DistanceTo(rc) >= rock.Radius + p.Radius - 1e-3f, "não entra na rocha");
        }
    }

    [Test]
    public static void Bushes_LeaveRoomToPassBetween()
    {
        // Só o miolo do arbusto é sólido: dois arbustos médios (escala 1,25) com 2,2 m entre centros
        // deixam passar um lobo (raio 0,35); antes (0,7 × escala) não passava nem uma raposa.
        float gap = 2.2f - 2 * WorldMap.BushRadiusPerScale * 1.25f;
        Assert.True(gap >= 2 * SpeciesCatalog.Get("lobo").Radius, $"lobo passa ({gap:0.00} m)");
        Assert.True(2.2f - 2 * 0.7f * 1.25f < 2 * SpeciesCatalog.Get("raposa").Radius, "antes não passava");
        Assert.True(WorldMap.BushRadiusPerScale >= 0.4f, "continua sólido (ninguém fica dentro do arbusto)");
    }
}
