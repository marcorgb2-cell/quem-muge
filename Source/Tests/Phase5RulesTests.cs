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

/// <summary>Fase 5: NPCs, tiros, tempo, pontuação, vitória, rondas e Animal sem ligação.</summary>
public static class Phase5RulesTests
{
    /// <summary>Sala com 3 jogadores a jogar: 1 = Caçador, 2 e 3 = Animais (vaca e lobo).</summary>
    private static Room Playing(MatchSettings s = null, int seed = 11)
    {
        var mgr = new RoomManager(seed: 3) { RequireRecordings = false };
        var (room, _) = mgr.Create(1, "Ana", (s ?? MatchSettings.Defaults()).ToJson(), true);
        room.Join(2, "Bruno");
        room.Join(3, "Carla");
        room.PickSpecies(2, "vaca");
        room.PickSpecies(3, "lobo");
        Assert.Equal(null, room.StartMatch(1, seed));
        Assert.Equal(Team.Hunter, room.Get(1).Info.PlayingAs);
        room.Update(0);
        return room;
    }

    private static void Run(Room room, double from, double to, double step = 1.0 / 30)
    {
        for (double t = from; t <= to + 1e-9; t += step) room.Update(t);
    }

    /// <summary>Afasta todos os NPCs (para um tiro de teste não ser travado por outro animal).</summary>
    private static void ClearNpcs(Room room)
    {
        foreach (var n in room.Match.Npcs) { n.State.Position = new Vector2(0, 60); n.State.Height = room.Simulation.Map.HeightAt(n.State.Position); }
    }

    /// <summary>Coloca o Caçador a <paramref name="dist"/> m do alvo, com linha de tiro livre, e devolve a pontaria.</summary>
    private static (float yaw, float pitch) AimAt(Room room, Vector2 target, float targetHeight, float dist = 6f)
    {
        var map = room.Simulation.Map;
        var hunter = room.Simulation.Players[1];
        for (int k = 0; k < 32; k++)
        {
            float ang = k * MathF.Tau / 32;
            var hp = target + new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * dist;
            if (!map.IsFree(hp, 0.5f)) continue;
            var eye = new Vector3(hp.X, map.HeightAt(hp) + MoverParams.HunterEyeHeight, hp.Y);
            var aim = new Vector3(target.X, map.HeightAt(target) + targetHeight * 0.5f, target.Y);
            var d = aim - eye;
            float len = d.Length();
            var dir = d / len;
            bool blocked = map.Obstacles.Any(o => MatchRules.RayCylinder(eye, dir, o.Position, o.Radius, -100, 100, out float t) && t < len);
            for (float s = 0.5f; s < len && !blocked; s += 0.5f) { var q = eye + dir * s; blocked = q.Y < map.HeightAt(q.X, q.Z); }
            if (blocked) continue;
            hunter.State.Position = hp;
            hunter.State.Height = map.HeightAt(hp);
            float yaw = Movement.YawOf(new Vector2(d.X, d.Z).Normalized());
            float pitch = MathF.Atan2(d.Y, new Vector2(d.X, d.Z).Length());
            return (yaw, pitch);
        }
        throw new AssertionException("não encontrei uma posição de tiro livre");
    }

    // ---------- Geometria ----------

    [Test]
    public static void RayCylinder_Basics()
    {
        var o = new Vector3(0, 1, 0);
        Assert.True(MatchRules.RayCylinder(o, new Vector3(0, 0, -1), new Vector2(0, -10), 1f, 0, 2, out float d));
        Assert.Near(9f, d, 1e-3f, "entra no cilindro a 9 m");
        Assert.False(MatchRules.RayCylinder(o, new Vector3(0, 0, -1), new Vector2(3, -10), 1f, 0, 2, out _), "ao lado");
        Assert.False(MatchRules.RayCylinder(o, new Vector3(0, 0, 1), new Vector2(0, -10), 1f, 0, 2, out _), "para trás");
        var up = new Vector3(0, 0.5f, -1).Normalized();
        Assert.False(MatchRules.RayCylinder(o, up, new Vector2(0, -10), 1f, 0, 2, out _), "passa por cima");
        Assert.True(MatchRules.RayCylinder(new Vector3(0, 5, 0), new Vector3(0, -1, 0), new Vector2(0, 0), 1f, 0, 2, out d));
        Assert.Near(3f, d, 1e-3f, "de cima para baixo, bate no topo");
    }

    // ---------- NPCs ----------

    [Test]
    public static void Npcs_HerdsWanderAndStayValid()
    {
        var room = Playing();
        var m = room.Match;
        Assert.Equal(2 * room.Settings.NpcsPerSpecies, m.Npcs.Count, "uma manada por espécie em jogo");
        Assert.Equal("lobo,vaca", string.Join(",", m.Npcs.Select(n => n.SpeciesId).Distinct().OrderBy(x => x)));
        foreach (var sp in new[] { (2, "vaca"), (3, "lobo") })
        {
            var p = room.Simulation.Players[sp.Item1].State.Position;
            float nearest = m.Npcs.Where(n => n.SpeciesId == sp.Item2).Min(n => n.State.Position.DistanceTo(p));
            Assert.True(nearest < 12f, $"{sp.Item2}: o jogador nasce dentro da manada ({nearest:0.0} m)");
        }
        var start = m.Npcs.Select(n => n.State.Position).ToList();
        Run(room, 0, 30);
        float moved = m.Npcs.Select((n, i) => n.State.Position.DistanceTo(start[i])).Average();
        Assert.True(moved > 1.5f, $"os NPCs passeiam ({moved:0.0} m em média)");
        foreach (var n in m.Npcs)
        {
            Assert.True(n.State.Position.Length() <= WorldMap.PlayRadius + 0.01f, "dentro do mapa");
            var fixedPos = room.Simulation.Map.ResolveCollisions(n.State.Position, n.Params.Radius);
            Assert.True(fixedPos.DistanceTo(n.State.Position) < 0.05f, "não atravessam árvores/rochas");
            Assert.True(n.State.Speed <= room.Settings.AnimalSpeed + 0.01f, "mesma velocidade máxima que os jogadores");
        }
    }

    [Test]
    public static void Shot_NpcPenaltyFleeAndCooldown()
    {
        var room = Playing();
        var m = room.Match;
        ClearNpcs(room);
        var npc = m.Npcs[0];
        npc.State.Position = new Vector2(10, 10);
        npc.State.Position = room.Simulation.Map.ResolveCollisions(npc.State.Position, 1f);
        npc.State.Height = room.Simulation.Map.HeightAt(npc.State.Position);
        // Afasta também os Animais.
        foreach (var id in new[] { 2, 3 }) room.Simulation.Players[id].State.Position = new Vector2(-50, 0);
        Run(room, 0.1, 0.5);
        var (yaw, pitch) = AimAt(room, npc.State.Position, SpeciesCatalog.Get(npc.SpeciesId).Height);
        float before = m.TimeLeft;

        Assert.Equal(null, (object)room.Shoot(2, 0.5, yaw, pitch), "um Animal não dispara");
        var shot = room.Shoot(1, 0.5, yaw, pitch);
        Assert.True(shot != null && shot.Value.Kind == HitKind.Npc && shot.Value.TargetId == npc.Id, $"atinge o NPC ({shot?.Kind})");
        Assert.Near(before - room.Settings.NpcHitPenaltySec, m.TimeLeft, 0.01f, "−30 s");
        Assert.True(npc.Brain.Fleeing, "o NPC foge");
        Assert.True(m.Outbox.Any(o => o.To == 0 && o.Packet.ToArray()[0] == (byte)Msg.ShotFired), "todos veem o tiro");
        Assert.Equal(null, (object)room.Shoot(1, 0.5, yaw, pitch), "a recarregar");
        var hunterPos = room.Simulation.Players[1].State.Position;
        float d0 = npc.State.Position.DistanceTo(hunterPos);
        Run(room, 0.55, 2.5);
        Assert.True(npc.State.Position.DistanceTo(hunterPos) > d0 + 4f, "fugiu para longe do Caçador");
        Assert.True(npc.State.Speed > room.Settings.AnimalSpeed * 0.7f, "a correr");
        Run(room, 2.5, 2.5 + room.Settings.NpcFleeSec);
        Assert.False(npc.Brain.Fleeing, $"a fuga dura {room.Settings.NpcFleeSec} s");
        Assert.True(room.Shoot(1, 11, 0, 0) != null, "depois de recarregar pode disparar de novo");
    }

    [Test]
    public static void Shot_AnimalCaughtBonusAndHunterWins()
    {
        var s = MatchSettings.Defaults(); s.InitialTimeSec = 590; s.MaxTimeSec = 600;
        var room = Playing(s);
        var m = room.Match;
        ClearNpcs(room);
        room.Simulation.Players[3].State.Position = new Vector2(-40, -20);
        Run(room, 0.1, 0.4);
        var bruno = room.Simulation.Players[2];
        var (yaw, pitch) = AimAt(room, bruno.State.Position, SpeciesCatalog.Get("vaca").Height);
        Run(room, 0.45, 0.5);
        var shot = room.Shoot(1, 0.5, yaw, pitch);
        Assert.True(shot?.Kind == HitKind.Animal && shot.Value.TargetId == 2, $"atinge o Bruno ({shot?.Kind})");
        Assert.True(m.Caught.Contains(2) && !room.Simulation.Players.ContainsKey(2), "apanhado: sai do jogo");
        Assert.Equal(600f, m.TimeLeft, "+30 s mas nunca acima do máximo");
        Assert.Equal(Winner.None, m.Winner, "ainda falta a Carla");

        var carla = room.Simulation.Players[3];
        Run(room, 0.55, 1.6);
        (yaw, pitch) = AimAt(room, carla.State.Position, SpeciesCatalog.Get("lobo").Height);
        Run(room, 1.65, 1.7);
        shot = room.Shoot(1, 1.7, yaw, pitch);
        Assert.True(shot?.Kind == HitKind.Animal, $"atinge a Carla ({shot?.Kind})");
        Assert.Equal(Winner.Hunters, m.Winner, "todos apanhados: ganha o Caçador");
    }

    [Test]
    public static void Shot_LagCompensationUsesWhatTheHunterSaw()
    {
        foreach (bool rewind in new[] { false, true })
        {
            var room = Playing();
            ClearNpcs(room);
            room.Simulation.Players[3].State.Position = new Vector2(-40, -20);
            var bruno = room.Simulation.Players[2];
            var a = bruno.State.Position;
            Run(room, 0.0, 1.0, 0.05);
            var (yaw, pitch) = AimAt(room, a, SpeciesCatalog.Get("vaca").Height, 8f);
            Run(room, 1.05, 1.2, 0.05);
            // O Bruno mexe-se 3 m para o lado (o Caçador ainda o via no sítio antigo).
            var side = new Vector2(-MathF.Cos(yaw), MathF.Sin(yaw)) * 3f;
            bruno.State.Position = a + side;
            Run(room, 1.25, 1.4, 0.05);
            var shot = room.Shoot(1, rewind ? 1.15 : 1.4, yaw, pitch);
            if (rewind) Assert.True(shot?.Kind == HitKind.Animal, $"com compensação: acerta onde o via ({shot?.Kind})");
            else Assert.True(shot?.Kind != HitKind.Animal, "no instante atual já lá não está");
        }
        // Não volta atrás mais do que o limite.
        var r2 = Playing();
        Run(r2, 0, 2, 0.05);
        Assert.Equal(null, (object)r2.Match.PositionAt(2, 0.5), "histórico só guarda o último meio segundo");
    }

    // ---------- Tempo e pontuação ----------

    [Test]
    public static void Timer_RunsOutAnimalsWin()
    {
        var s = MatchSettings.Defaults(); s.InitialTimeSec = 30;
        var room = Playing(s);
        Run(room, 0, 29, 0.1);
        Assert.Equal(Winner.None, room.Match.Winner);
        Assert.Near(1f, room.Match.TimeLeft, 0.15f);
        Run(room, 29.1, 31, 0.1);
        Assert.Equal(Winner.Animals, room.Match.Winner, "tempo esgotado: ganham os Animais");
        Assert.True(room.Match.EndReason.Contains("tempo"));
    }

    [Test]
    public static void Scoring_LoudnessProximityAndCap()
    {
        var room = Playing();
        var m = room.Match;
        var sim = room.Simulation;
        sim.Players[1].State.Position = new Vector2(0, 0);
        sim.Players[2].State.Position = new Vector2(5, 0);   // perto
        sim.Players[3].State.Position = new Vector2(50, 0);  // longe
        float near = m.OnVoiceLevel(2, 0.2f, 1.0);
        Assert.True(near > 0, "Animal perto a fazer barulho pontua");
        Assert.Equal(0f, m.OnVoiceLevel(3, 0.2f, 1.0), "fora da distância de deteção: nada");
        Assert.Equal(0f, m.OnVoiceLevel(2, 0.01f, 1.0), "abaixo da intensidade mínima: nada");
        Assert.Equal(0f, m.OnVoiceLevel(1, 0.3f, 1.0), "o Caçador não pontua");
        float louder = m.OnVoiceLevel(2, 0.6f, 1.02);
        Assert.True(louder > near, "mais alto = mais pontos");
        sim.Players[2].State.Position = new Vector2(15, 0);
        Assert.True(m.OnVoiceLevel(2, 0.2f, 1.04) < near, "mais longe = menos pontos");

        // Teto por segundo, mesmo com pacotes a mais.
        sim.Players[2].State.Position = new Vector2(0.5f, 0);
        float sum = 0;
        for (int i = 0; i < 200; i++) sum += m.OnVoiceLevel(2, 1f, 3.0 + i * 0.001);
        Assert.True(sum <= MatchRules.PointsPerSecond + 1e-3f, $"teto de {MatchRules.PointsPerSecond}/s ({sum:0.00})");
        Assert.True(m.Scores[2] > 0);

        var s2 = MatchSettings.Defaults(); s2.Scoring = ScoringMode.SoProximidade;
        var r2 = Playing(s2);
        r2.Simulation.Players[1].State.Position = Vector2.Zero;
        r2.Simulation.Players[2].State.Position = new Vector2(5, 0);
        Assert.Near(r2.Match.OnVoiceLevel(2, 0.05f, 1), r2.Match.OnVoiceLevel(2, 0.8f, 1.5), 1e-4f, "modo só proximidade ignora o volume");
    }

    // ---------- Rondas ----------

    [Test]
    public static void Rounds_IntermissionRotationAndFinal()
    {
        var s = MatchSettings.Defaults(); s.Rounds = 2;
        var room = Playing(s);
        Assert.Equal(1, room.Round);
        Assert.True(room.Outbox.Any(o => o.Packet.ToArray()[0] == (byte)Msg.NpcCatalog), "lista de NPCs enviada a todos");
        room.Match.Scores[2] = 12.5f;
        int firstMatch = room.MatchId;
        room.Outbox.Clear();
        room.Match.ForceEnd(Winner.Animals, "teste");
        room.Update(10);
        Assert.True(room.IntermissionUntil != null, "intervalo com resultados");
        Assert.True(room.Outbox.Any(o => o.Packet.ToArray()[0] == (byte)Msg.RoundResult));
        Assert.Equal(12.5f, room.TotalScores[2], "pontos somados ao total");
        Assert.False(room.ApplyInput(2, new PlayerInput { Seq = 1, Move = Vector2.One, Dt = 0.016f }), "sem movimento no intervalo");
        room.Update(10 + Room.IntermissionSec + 0.1);
        Assert.Equal(2, room.Round, "ronda seguinte");
        Assert.True(room.MatchId > firstMatch, "nova ronda = novo mapa/estado");
        Assert.True(room.Get(1).Info.PlayingAs != Team.Hunter, "o Caçador rodou");
        Assert.Equal(12.5f, room.TotalScore(2), "o total continua");
        room.Match.ForceEnd(Winner.Hunters, "teste");
        room.Update(40);
        room.Update(40 + Room.IntermissionSec + 0.1);
        Assert.Equal(RoomPhase.Lobby, room.Phase, "fim da partida: volta ao lobby");
    }

    [Test]
    public static void Disconnected_AnimalIsDrivenByServer()
    {
        var room = Playing();
        var start = room.Simulation.Players[2].State.Position;
        room.MarkDisconnected(2, 0.5);
        Run(room, 0.5, 40, 0.05);
        Assert.True(room.Simulation.Players[2].State.Position.DistanceTo(start) > 1f, "anda sozinho como um NPC");
        Assert.Equal(Winner.None, room.Match.Winner, "continua em jogo");
        room.MarkReconnected(2);
        var p = room.Simulation.Players[2].State.Position;
        Run(room, 40.05, 45, 0.05);
        Assert.True(room.Simulation.Players[2].State.Position.DistanceTo(p) < 0.5f, "de volta: só o jogador o mexe");
    }

    // ---------- Rede real ----------

    private static Node Root => TestRunner.Current;
    private static async Task Frames(int n) { for (int i = 0; i < n; i++) await Root.ToSignal(Root.GetTree(), SceneTree.SignalName.PhysicsFrame); }
    private static async Task Until(Func<bool> cond, string what, int maxFrames = 600)
    {
        for (int i = 0; i < maxFrames; i++) { if (cond()) return; await Frames(1); }
        throw new AssertionException($"tempo esgotado à espera de: {what}");
    }

    [Test]
    public static async Task Net_NpcsShotsAndRoundResult()
    {
        var server = new GameServer { ServerName = "Teste" };
        Root.AddChild(server);
        Assert.Equal(null, server.Start(47854, discovery: false));
        var host = new GameClient(); var b = new GameClient();
        Root.AddChild(host); Root.AddChild(b);
        try
        {
            host.Connect("127.0.0.1", server.Port, "Ana");
            b.Connect("127.0.0.1", server.Port, "Bruno");
            await Until(() => host.Status == ClientStatus.Online && b.Status == ClientStatus.Online, "ligados");
            var s = MatchSettings.Defaults(); s.Rounds = 1; s.NpcsPerSpecies = 6;
            host.CreateRoom(s, true);
            await Until(() => host.Room != null, "sala");
            b.JoinRoom(host.Room.Code);
            await Until(() => host.Room.Members.Count == 2, "dois");
            var rec = SyntheticSound.EncodeFrames(SyntheticSound.Moo(1));
            host.UploadRecording(rec); b.UploadRecording(rec);
            await Until(() => host.Room.Members.All(m => m.HasRecording), "gravações");
            host.StartMatch();
            await Until(() => b.Room.Phase == RoomPhase.Playing, "partida");
            await Until(() => b.NpcCatalogMatch == b.Room.MatchId && b.NpcCatalog.Count == 6, "lista de NPCs");
            await Until(() => b.SnapshotNpcs.Count == 6 && host.MatchState?.MatchId == host.Room.MatchId, "NPCs nos estados e estado da partida");
            Assert.Near(420f, host.MatchState.TimeLeft, 2f);
            var room = server.Rooms.Find(host.Room.Code);
            var npcStatePos = room.Match.Npcs[2].State.Position;
            Assert.True(b.SnapshotNpcs[2].pos.DistanceTo(npcStatePos) < 2f, "posição do NPC chega aos clientes");

            var shots = new List<ShotInfo>();
            b.ShotFired += shots.Add;
            RoundResultInfo result = null;
            b.RoundEnded += r => result = r;

            // Tiro num NPC.
            int hunterId = room.Get(host.PlayerId).Info.PlayingAs == Team.Hunter ? host.PlayerId : b.PlayerId;
            Assert.Equal(host.PlayerId, hunterId, "o primeiro a entrar é o Caçador na 1.ª ronda");
            foreach (var n in room.Match.Npcs.Skip(1)) n.State.Position = new Vector2(0, 60);
            var target = room.Match.Npcs[0];
            target.Brain.Flee(Vector2.Zero, 0.01f); // fica parado no fim da "fuga"
            room.Simulation.Players[b.PlayerId].State.Position = new Vector2(-50, 0);
            await Frames(15);
            var (yaw, pitch) = AimAt(room, target.State.Position, SpeciesCatalog.Get(target.SpeciesId).Height);
            await Frames(10);
            host.Shoot((float)server.Now, yaw, pitch);
            await Until(() => shots.Count == 1, "todos veem o tiro");
            Assert.Equal(HitKind.Npc, shots[0].Kind);
            await Until(() => host.MatchState.TimeLeft < 395, "−30 s no relógio");

            // Tiro no Bruno: apanhado → ganha o Caçador → resultados.
            await Frames(70);
            var bp = room.Simulation.Players[b.PlayerId];
            (yaw, pitch) = AimAt(room, bp.State.Position, SpeciesCatalog.Get(bp.SpeciesId).Height);
            await Frames(10);
            host.Shoot((float)server.Now, yaw, pitch);
            await Until(() => shots.Count == 2, "segundo tiro");
            Assert.Equal(HitKind.Animal, shots[1].Kind);
            await Until(() => !b.IsAlive(b.PlayerId), "o Bruno sabe que foi apanhado");
            await Until(() => result != null, "resultados");
            Assert.Equal(Winner.Hunters, result.Winner);
            Assert.True(result.Final, "1 ronda: resultado final");
            // Estatísticas da ronda (fase 6: ecrã de resultados).
            Assert.Equal(2, result.Shots, "tiros");
            Assert.Equal(1, result.NpcHits, "NPCs atingidos");
            Assert.Equal(6, result.NpcCount, "NPCs em jogo");
            Assert.Equal(1, result.Caught.Count, "animais encontrados");
            Assert.Equal(b.PlayerId, result.Caught[0].id);
            Assert.Equal(host.PlayerId, result.Caught[0].by, "apanhado pelo Caçador");
            Assert.True(result.Caught[0].at > 0 && result.Caught[0].at <= result.Elapsed + 0.01f, "segundo em que foi apanhado");
            Assert.Near(0.5f, result.Accuracy, 1e-3f, "precisão: 1 animal em 2 tiros");
            Assert.True(result.Elapsed > 1f, "duração da ronda");
            Assert.Equal(b.Room.Members.First(m => m.Id == b.PlayerId).SpeciesId, result.Entries.First(e => e.id == b.PlayerId).species, "espécie para o retrato");
            await Until(() => b.Room.Phase == RoomPhase.Lobby, "de volta ao lobby", 60 * 14);
        }
        finally
        {
            host.Disconnect(); host.QueueFree(); b.Disconnect(); b.QueueFree();
            server.Stop(); server.QueueFree();
        }
    }
}
