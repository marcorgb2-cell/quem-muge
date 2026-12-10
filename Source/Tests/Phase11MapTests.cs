using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using QuemMuge.Client.Net;
using QuemMuge.Client.World;
using QuemMuge.Server;
using QuemMuge.Shared;
using QuemMuge.Shared.Net;

namespace QuemMuge.Tests;

/// <summary>Etapa 2 (v0.10): cabana do Caçador, paredes, água e elementos naturais do mapa.</summary>
public static class Phase11MapTests
{
    private static PlayerInput Walk(float yaw, float dt = 1f / 60f, bool run = true) =>
        new() { Move = new Vector2(0, 1), ViewYaw = yaw, Run = run, Dt = dt };

    private static MoverState WalkFor(WorldMap map, MoverState s, MoverParams p, float yaw, float seconds, float dt = 1f / 60f)
    {
        for (float t = 0; t < seconds; t += dt) s = Movement.Step(s, Walk(yaw, dt), p, map);
        return s;
    }

    // ---------- Cabana ----------

    [Test]
    public static void Cabin_FixedPlaceFlatFloorAndWalls()
    {
        for (int seed = 1; seed <= 10; seed++)
        {
            var m = new WorldMap(seed);
            var c = m.Cabin;
            Assert.True(c.Center == Cabin.FixedCenter, "sítio fixo");
            for (int i = 0; i < 24; i++)
            {
                var p = c.Center + new Vector2(MathF.Cos(i), MathF.Sin(i)) * (i % 7);
                Assert.Near(c.Floor, m.HeightAt(p), 1e-4f, "chão plano à volta da cabana");
            }
            Assert.Equal(6, m.Walls.Count(w => w.A.DistanceTo(c.Center) < 5f && w.B.DistanceTo(c.Center) < 5f), "6 paredes (com a porta)");
            Assert.Equal(1, m.Walls.Count(w => w.HunterDoor), "uma porta");
            Assert.True(m.ShotBlockers.Count >= 8, "paredes, telhado e chaminé travam tiros");
            Assert.True(c.Contains(c.ReloadZone, -Cabin.ReloadRadius * 0.5f), "zona de recarga dentro da cabana");
            Assert.False(m.Obstacles.Any(o => o.Position.DistanceTo(c.Center) < Cabin.BlendRadius), "sem árvores no terreiro");
            Assert.False(m.Decor.Any(d => d.Position.DistanceTo(c.Center) < 8f), "sem erva dentro da cabana");
        }
    }

    [Test]
    public static void Cabin_DoorLetsOnlyHuntersIn()
    {
        var map = new WorldMap(SandboxSeed);
        var c = map.Cabin;
        var settings = MatchSettings.Defaults();
        var start = new MoverState { Position = c.DoorCenter + new Vector2(0, 4f) };
        // Caçador entra pela porta (anda para −Z, yaw 0).
        var h = WalkFor(map, start, MoverParams.For(Role.Hunter, settings), 0f, 3f);
        Assert.True(c.Contains(h.Position, -0.3f), $"o Caçador entrou ({h.Position - c.Center})");
        // Animais (pequeno e grande) ficam à porta.
        foreach (var id in new[] { "raposa", "lobo", "vaca" })
        {
            var p = MoverParams.For(Role.Animal, settings, SpeciesCatalog.Get(id));
            var a = WalkFor(map, start, p, 0f, 4f);
            Assert.False(c.Contains(a.Position, -p.Radius), $"{id} não entra ({a.Position - c.Center})");
            Assert.True(a.Position.Y > c.DoorCenter.Y, $"{id} fica do lado de fora");
        }
        // E o Caçador volta a sair.
        var o = WalkFor(map, h, MoverParams.For(Role.Hunter, settings), MathF.PI, 3f);
        Assert.True(o.Position.Y > c.DoorCenter.Y + 1f, "o Caçador sai pela porta");
    }

    [Test]
    public static void Cabin_WallsAreNeverCrossed()
    {
        var map = new WorldMap(SandboxSeed);
        var c = map.Cabin;
        var settings = MatchSettings.Defaults();
        var roles = new[] { MoverParams.For(Role.Hunter, settings), MoverParams.For(Role.Animal, settings, SpeciesCatalog.Get("raposa")) };
        int tested = 0;
        foreach (var p in roles)
            for (int k = 0; k < 24; k++)
            {
                // De fora para o centro (menos pela frente, onde está a porta), com passos grandes (dt = 0,1 s).
                float a = k * MathF.Tau / 24f;
                var dir = new Vector2(MathF.Cos(a), MathF.Sin(a));
                if (dir.Y > 0.35f) continue;
                var s = new MoverState { Position = c.Center + dir * 6f };
                float yaw = Movement.YawOf(-dir);
                for (int i = 0; i < 60; i++)
                {
                    s = Movement.Step(s, Walk(yaw, 0.1f), p, map);
                    Assert.False(c.Contains(s.Position, -0.05f), $"{p.Role} atravessou a parede (ângulo {a:0.00}, {s.Position - c.Center})");
                }
                tested++;
            }
        // De dentro para fora: só se sai pela porta.
        var hunter = roles[0];
        for (int k = 0; k < 24; k++)
        {
            float a = k * MathF.Tau / 24f;
            var dir = new Vector2(MathF.Cos(a), MathF.Sin(a));
            if (dir.Y > 0.35f) continue;
            var s = new MoverState { Position = c.Center + new Vector2(0, 0.6f) };
            for (int i = 0; i < 40; i++) s = Movement.Step(s, Walk(Movement.YawOf(dir), 0.1f), hunter, map);
            Assert.True(c.Contains(s.Position, 0.1f), $"ficou dentro (ângulo {a:0.00}, {s.Position - c.Center})");
            tested++;
        }
        Assert.True(tested > 30, "testou muitas direções");
    }

    [Test]
    public static void Prediction_MatchesServerAroundTheCabin()
    {
        foreach (var (role, species) in new[] { (Role.Hunter, (string)null), (Role.Animal, "lobo") })
        {
            var sim = new GameSimulation(SandboxSeed, MatchSettings.Defaults());
            var p = sim.AddPlayer(1, role, species);
            if (role == Role.Animal) p.State.Position = sim.Map.Cabin.DoorCenter + new Vector2(2.5f, 3f);
            var mover = new PredictedMover(sim.Map, p.Params, p.State);
            float maxErr = 0;
            for (int i = 0; i < 600; i++)
            {
                // Sai pela porta, curva, encosta-se às paredes e anda à volta.
                float yaw = i < 150 ? MathF.PI : i < 300 ? MathF.PI / 2f : i < 450 ? 0f : -MathF.PI / 2f;
                sim.Tick(1f / 60f);
                var sent = mover.Predict(Walk(yaw));
                sim.ApplyInput(1, sent);
                maxErr = MathF.Max(maxErr, mover.State.Position.DistanceTo(p.State.Position));
            }
            Assert.True(maxErr < 1e-4f, $"{role}: previsão igual ao servidor (erro {maxErr})");
        }
    }

    [Test]
    public static void Spawns_HuntersInCabinAnimalsFarAndDry()
    {
        var species = SpeciesCatalog.All.Select(s => s.Id).ToArray();
        for (int seed = 1; seed <= 25; seed++)
        {
            var sim = new GameSimulation(seed, MatchSettings.Defaults());
            var map = sim.Map;
            for (int i = 0; i < 3; i++)
            {
                var h = sim.AddPlayer(100 + i, Role.Hunter);
                Assert.True(map.Cabin.Contains(h.State.Position, -0.4f), "o Caçador nasce dentro da cabana");
                Assert.True(map.IsFree(h.State.Position, h.Params.Radius, hunter: true), "num sítio livre");
                Assert.Near(Cabin.HunterSpawnYaw, h.State.Yaw, 1e-5f, "virado para a porta");
            }
            for (int i = 0; i < 10; i++)
            {
                var a = sim.AddPlayer(i + 1, Role.Animal, species[(seed + i) % species.Length]);
                Assert.True(a.State.Position.DistanceTo(map.Cabin.Center) >= WorldMap.AnimalSpawnCabinDistance, "Animal longe da cabana");
                Assert.False(map.InWater(a.State.Position, 0.5f), "Animal não nasce na água");
            }
        }
        // O primeiro Caçador sai a direito pela porta.
        var s0 = new GameSimulation(SandboxSeed, MatchSettings.Defaults());
        var first = s0.AddPlayer(1, Role.Hunter);
        var after = WalkFor(s0.Map, first.State, first.Params, first.State.Yaw, 3f);
        Assert.True(after.Position.Y > s0.Map.Cabin.DoorCenter.Y + 2f, "sai da cabana a andar em frente");
    }

    // ---------- Tiros ----------

    private static Room Playing(int seed)
    {
        var mgr = new RoomManager(seed: 3) { RequireRecordings = false };
        var (room, _) = mgr.Create(1, "Ana", MatchSettings.Defaults().ToJson(), true);
        room.Join(2, "Bruno");
        room.PickSpecies(2, "vaca");
        Assert.Equal(null, room.StartMatch(1, seed));
        room.Update(0);
        foreach (var n in room.Match.Npcs) { n.State.Position = new Vector2(0, 60); n.State.Height = room.Simulation.Map.HeightAt(n.State.Position); }
        return room;
    }

    private static (float yaw, float pitch) Aim(Room room, Vector2 from, Vector2 target, float targetHeight)
    {
        var map = room.Simulation.Map;
        var eye = new Vector3(from.X, map.HeightAt(from) + MoverParams.HunterEyeHeight, from.Y);
        var aim = new Vector3(target.X, map.HeightAt(target) + targetHeight * 0.5f, target.Y);
        var d = aim - eye;
        return (Movement.YawOf(new Vector2(d.X, d.Z).Normalized()), MathF.Atan2(d.Y, new Vector2(d.X, d.Z).Length()));
    }

    [Test]
    public static void Shots_StopAtCabinWallsButPassTheDoorway()
    {
        var room = Playing(5);
        var map = room.Simulation.Map;
        var c = map.Cabin;
        var hunter = room.Simulation.Players[1];
        var cow = room.Simulation.Players[2];
        float cowH = SpeciesCatalog.Get("vaca").Height;
        cow.State.Position = c.Center + new Vector2(0, 8.5f);
        cow.State.Height = map.HeightAt(cow.State.Position);

        // Atrás da cabana: a bala bate na parede.
        hunter.State.Position = c.Center + new Vector2(0.3f, -7f);
        hunter.State.Height = map.HeightAt(hunter.State.Position);
        for (double t = 0.05; t <= 0.5; t += 0.05) room.Update(t);
        var (yaw, pitch) = Aim(room, hunter.State.Position, cow.State.Position, cowH);
        var shot = room.Shoot(1, 0.5, yaw, pitch);
        Assert.True(shot != null && shot.Value.Kind == HitKind.World, $"a parede trava o tiro ({shot?.Kind})");
        Assert.True(shot.Value.To.Z < c.Center.Y, "pára na parede do fundo");

        // Lá dentro, a disparar pela porta aberta: acerta.
        hunter.State.Position = c.Center + new Vector2(0f, 0.4f);
        hunter.State.Height = map.HeightAt(hunter.State.Position);
        for (double t = 0.55; t <= 1.6; t += 0.05) room.Update(t);
        (yaw, pitch) = Aim(room, hunter.State.Position, cow.State.Position, cowH);
        shot = room.Shoot(1, 1.6, yaw, pitch);
        Assert.True(shot != null && shot.Value.Kind == HitKind.Animal, $"pela porta passa ({shot?.Kind})");
    }

    [Test]
    public static void RayBox_Basics()
    {
        var b = new ShotBlocker(-1, 1, -1, 1, 0, 2);
        Assert.True(WorldMap.RayBox(new Vector3(-5, 1, 0), Vector3.Right, b, out float d));
        Assert.Near(4f, d, 1e-4f, "entra a 4 m");
        Assert.False(WorldMap.RayBox(new Vector3(-5, 3, 0), Vector3.Right, b, out _), "passa por cima");
        Assert.False(WorldMap.RayBox(new Vector3(-5, 1, 0), Vector3.Left, b, out _), "para trás");
        Assert.True(WorldMap.RayBox(new Vector3(0, 1, 0), Vector3.Right, b, out d) && d == 0f, "começa lá dentro");
    }

    // ---------- Água ----------

    [Test]
    public static void Water_LakesHaveWalkableShoreAndDeepMiddle()
    {
        for (int seed = 1; seed <= 15; seed++)
        {
            var map = new WorldMap(seed);
            Assert.True(map.Lakes.Count >= 1 && map.Stream != null, $"semente {seed}: lago e riacho");
            foreach (var lake in map.Lakes)
            {
                Assert.True(map.HeightAt(lake.Center) < lake.WaterLevel - 1f, "o centro é fundo");
                for (int i = 0; i < 12; i++)
                {
                    var dir = new Vector2(MathF.Cos(i * 0.5236f), MathF.Sin(i * 0.5236f));
                    var q = lake.Center + dir * (lake.Radius + Lake.ShoreBlend + 0.5f);
                    if (map.Stream.DistanceTo(q) < WaterStream.HalfWidth + WaterStream.BankBlend) continue; // onde o riacho entra no lago
                    Assert.True(map.HeightAt(q) >= lake.WaterLevel - 0.06f,
                        $"semente {seed}: a margem fica acima da água ({map.HeightAt(q) - lake.WaterLevel:0.00} m em {q})");
                }
                Assert.False(map.IsFree(lake.Center, 0.3f), "o meio do lago não está livre");
            }
            // Um animal anda até ao meio do lago: fica na parte pouco funda.
            var big = map.Lakes[0];
            var p = MoverParams.For(Role.Animal, MatchSettings.Defaults(), SpeciesCatalog.Get("cavalo"));
            for (int k = 0; k < 8; k++)
            {
                var dir = new Vector2(MathF.Cos(k * 0.785f), MathF.Sin(k * 0.785f));
                var s = new MoverState { Position = big.Center + dir * (big.Radius + 4f) };
                if (!map.IsFree(s.Position, p.Radius)) continue;
                s = WalkFor(map, s, p, Movement.YawOf(-dir), 4f);
                float d = s.Position.DistanceTo(big.Center);
                Assert.True(d >= big.DeepRadius + p.Radius - 1e-3f, $"não entra na parte funda ({d:0.00})");
            }
            // O riacho atravessa-se a pé.
            var mid = map.Stream.Points[map.Stream.Points.Count / 2];
            var across = (map.Stream.Points[map.Stream.Points.Count / 2 + 1] - mid).Normalized().Orthogonal();
            var fox = MoverParams.For(Role.Animal, MatchSettings.Defaults(), SpeciesCatalog.Get("raposa"));
            var a = new MoverState { Position = mid - across * 4f };
            if (map.IsFree(a.Position, fox.Radius) && map.IsFree(mid + across * 4f, fox.Radius))
            {
                a = WalkFor(map, a, fox, Movement.YawOf(across), 2.5f);
                Assert.True((a.Position - mid).Dot(across) > 2f, $"semente {seed}: atravessou o riacho");
            }
        }
    }

    // ---------- Elementos naturais ----------

    private const int SandboxSeed = QuemMuge.Client.Game.SandboxGame.Seed;

    [Test]
    public static void Features_EveryKindOnEveryMap()
    {
        var missing = new List<string>();
        for (int seed = 1; seed <= 30; seed++)
        {
            var map = new WorldMap(seed);
            foreach (FeatureKind k in Enum.GetValues(typeof(FeatureKind)))
                if (!map.Features.Any(f => f.Kind == k)) missing.Add($"{seed}:{k}");
            for (int i = 0; i < map.Features.Count; i++)
            {
                var f = map.Features[i];
                Assert.Equal(i, f.Id, "número = posição na lista");
                Assert.False(map.InWater(f.Position, 0f), $"{f.Kind} fora de água");
                Assert.True(f.Position.DistanceTo(map.Cabin.Center) > Cabin.BlendRadius, $"{f.Kind} longe da cabana");
                Assert.True(f.Position.Length() < WorldMap.PlayRadius - 2f, $"{f.Kind} dentro do mapa");
            }
            Assert.True(map.Features.Count >= 45, $"semente {seed}: {map.Features.Count} elementos");
            Assert.True(map.Obstacles.Any(o => o.Kind == ObstacleKind.Twisted), "bosque de árvores torcidas");
            Assert.True(map.Decor.Any(d => d.Kind == DecorKind.Reed), "juncos na água");
        }
        Assert.True(missing.Count == 0, "faltam: " + string.Join(" ", missing.Take(20)));
    }

    [Test]
    public static void Features_SolidOnesBlockMovement()
    {
        var map = new WorldMap(SandboxSeed);
        foreach (var f in map.Features.Where(f => f.Kind is FeatureKind.Stump or FeatureKind.BerryBush or FeatureKind.SaltLick))
            Assert.False(map.IsFree(f.Position, 0.1f), $"{f.Kind} é sólido");
        var log = map.Features.First(f => f.Kind == FeatureKind.FallenLog);
        Assert.False(map.IsFree(log.Position, 0.1f), "tronco caído é sólido");
        foreach (var f in map.Features.Where(f => f.Kind is FeatureKind.MudPit or FeatureKind.DustPatch or FeatureKind.RestSpot or FeatureKind.TallGrassMeadow))
            Assert.True(map.IsFree(f.Position, 0.5f), $"{f.Kind}: dá para entrar");
    }

    [Test]
    public static void Visual_CabinWaterAndFeaturesAreBuilt()
    {
        var map = new WorldMap(SandboxSeed);
        var root = MapBuilder.Build(map, withEnvironment: false);
        var cabin = root.GetNode<Node3D>("Cabana");
        Assert.True(cabin.GetNode("Porta") is CabinDoor, "porta que abre");
        Assert.True(cabin.GetNode("ZonaRecarga") is MeshInstance3D, "zona de recarga marcada");
        Assert.True(((MeshInstance3D)cabin.GetNode("Estrutura")).Mesh.GetSurfaceCount() >= 8, "cabana com vários materiais");
        Assert.Near(map.Cabin.Floor, cabin.Position.Y, 1e-4f, "assente no chão");
        var water = root.GetNode<Node3D>("Agua");
        Assert.Equal(map.Lakes.Count, water.GetChildren().Count(n => n.Name.ToString().StartsWith("Lago")), "um disco de água por lago");
        Assert.True(water.GetNode("Riacho") is MeshInstance3D, "riacho");
        var elems = root.GetNode<Node3D>("Elementos");
        Assert.True(elems.GetNode("ArbustosBagas") is MultiMeshInstance3D mm && mm.Multimesh.InstanceCount == map.Features.Count(f => f.Kind == FeatureKind.BerryBush), "arbustos com bagas");
        Assert.True(elems.GetNode("Manchas").GetChildCount() == 3, "lama, terra seca e musgo");
        root.Free();
    }
}
