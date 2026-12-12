using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using QuemMuge.Client.Actors;
using QuemMuge.Client.Cameras;
using QuemMuge.Client.Net;
using QuemMuge.Client.World;
using QuemMuge.Server;
using QuemMuge.Shared;

namespace QuemMuge.Tests;

public static class Phase2Tests
{
    private static PlayerInput In(Vector2 move, float yaw = 0f, bool run = true, float dt = 1f / 60f) =>
        new() { Move = move, ViewYaw = yaw, Run = run, Dt = dt };

    // ---------- Catálogo e modelos ----------

    [Test]
    public static void Species_AllModelsLoadWithLocomotionAnimations()
    {
        Assert.Equal(13, SpeciesCatalog.All.Count, "13 espécies (com o macaco e o Lirili Larila)");
        Assert.Equal(SpeciesCatalog.All.Count, SpeciesCatalog.All.Select(s => s.Id).Distinct().Count(), "ids únicos");
        foreach (var s in SpeciesCatalog.All)
            for (int v = 0; v < s.Models.Length; v++)
            {
                var a = AnimalVisual.Create(s, v);
                foreach (var anim in new[] { AnimalAnim.Idle, AnimalAnim.Walk, AnimalAnim.Gallop, AnimalAnim.Eating, AnimalAnim.HitReact, AnimalAnim.Death })
                    Assert.True(a.HasAnimation(anim), $"{s.Id}: falta a animação {anim}");
                a.Free();
            }
    }

    [Test]
    public static void Species_ScaledToRealisticHeights()
    {
        foreach (var s in SpeciesCatalog.All)
        {
            var a = AnimalVisual.Create(s);
            Aabb box = default; bool first = true;
            foreach (var mi in a.FindChildren("*", "MeshInstance3D", true, false).Cast<MeshInstance3D>())
            {
                Transform3D t = Transform3D.Identity;
                for (Node n = mi; n != null && n != a; n = n.GetParent()) if (n is Node3D q) t = q.Transform * t;
                // Malhas FBX com esqueleto: a caixa "em repouso" do ficheiro não serve; calcula a pose real.
                var b = s.ModelBox != null ? SkinnedRestBox(mi, a) : t * mi.GetAabb();
                box = first ? b : box.Merge(b); first = false;
            }
            Assert.Near(s.Height, box.Size.Y, 0.08f, $"{s.Id}: altura");
            Assert.True(box.Position.Y > -0.1f, $"{s.Id}: patas no chão");
            a.Free();
        }
    }

    /// <summary>
    /// Caixa da malha na pose de repouso do esqueleto, calculada no CPU como a placa gráfica faz:
    /// cada vértice = Σ peso × (pose do osso × pose de ligação) × vértice. Resultado nas coordenadas de <paramref name="root"/>.
    /// </summary>
    public static Aabb SkinnedRestBox(MeshInstance3D mi, Node3D root)
    {
        var sk = mi.GetNode<Skeleton3D>(mi.Skeleton);
        Transform3D toRoot = Transform3D.Identity;
        for (Node n = sk; n != null && n != root; n = n.GetParent()) if (n is Node3D q) toRoot = q.Transform * toRoot;
        var skin = mi.Skin;
        var mats = new Transform3D[skin.GetBindCount()];
        for (int b = 0; b < mats.Length; b++)
        {
            int bone = skin.GetBindBone(b);
            if (bone < 0) bone = sk.FindBone(skin.GetBindName(b));
            mats[b] = sk.GetBoneGlobalRest(bone) * skin.GetBindPose(b);
        }
        Aabb? box = null;
        for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
        {
            var arr = mi.Mesh.SurfaceGetArrays(s);
            var verts = (Vector3[])arr[(int)Mesh.ArrayType.Vertex];
            var bones = (int[])arr[(int)Mesh.ArrayType.Bones];
            var weights = (float[])arr[(int)Mesh.ArrayType.Weights];
            int per = bones.Length / verts.Length;
            for (int i = 0; i < verts.Length; i++)
            {
                Vector3 p = Vector3.Zero;
                for (int k = 0; k < per; k++) p += weights[i * per + k] * (mats[bones[i * per + k]] * verts[i]);
                p = toRoot * p;
                box = box == null ? new Aabb(p, Vector3.Zero) : box.Value.Expand(p);
            }
        }
        return box ?? default;
    }

    [Test]
    public static void Species_AllowedFollowsRoomSettings()
    {
        var s = new MatchSettings { AvailableSpecies = new() { "lobo", "vaca" } };
        Assert.Equal("vaca,lobo", string.Join(",", SpeciesCatalog.Allowed(s).Select(x => x.Id)));
        Assert.Equal(13, SpeciesCatalog.Allowed(MatchSettings.Defaults()).Count());
    }

    [Test]
    public static void Animation_ChosenFromSpeed()
    {
        Assert.Equal(AnimalAnim.Idle, AnimalVisual.ChooseLocomotion(0f, 5f));
        Assert.Equal(AnimalAnim.Walk, AnimalVisual.ChooseLocomotion(5f * MoverParams.WalkFraction, 5f));
        Assert.Equal(AnimalAnim.Gallop, AnimalVisual.ChooseLocomotion(5f, 5f));
        var lobo = AnimalVisual.Create(SpeciesCatalog.Get("lobo"));
        var cavalo = AnimalVisual.Create(SpeciesCatalog.Get("cavalo"));
        Assert.True(lobo.PlaybackSpeed(AnimalAnim.Gallop, 5f) > cavalo.PlaybackSpeed(AnimalAnim.Gallop, 5f),
            "animal mais pequeno mexe as patas mais depressa à mesma velocidade");
        lobo.Free(); cavalo.Free();
    }

    // ---------- Mapa ----------

    [Test]
    public static void Map_IsDeterministic()
    {
        var a = new WorldMap(42);
        var b = new WorldMap(42);
        var c = new WorldMap(43);
        Assert.Equal(a.Obstacles.Count, b.Obstacles.Count);
        Assert.True(a.Obstacles.SequenceEqual(b.Obstacles), "mesma semente = mesmos obstáculos");
        Assert.True(a.Decor.SequenceEqual(b.Decor), "mesma semente = mesma decoração");
        Assert.Near(a.HeightAt(12.3f, -7.1f), b.HeightAt(12.3f, -7.1f), 0f);
        Assert.False(a.Obstacles.SequenceEqual(c.Obstacles), "outra semente = outro mapa");
    }

    [Test]
    public static void Map_HasContentAndSafeSpawns()
    {
        var m = new WorldMap(SandboxGameSeed);
        Assert.True(m.Obstacles.Count(o => o.Position.Length() < WorldMap.PlayRadius) > 40, "árvores/rochas na zona jogável");
        Assert.True(m.Decor.Count > 3000, "decoração suficiente");
        for (int i = 0; i < 16; i++)
        {
            var p = m.SpawnPoint(i);
            Assert.True(m.IsFree(p, 1.0f), $"spawn {i} livre");
            Assert.True(p.Length() < WorldMap.PlayRadius - 5f, $"spawn {i} dentro do mapa");
        }
        for (float x = -80; x <= 80; x += 7.3f)
            for (float z = -80; z <= 80; z += 6.1f)
                Assert.True(float.IsFinite(m.HeightAt(x, z)), "altura finita");
    }

    private const int SandboxGameSeed = QuemMuge.Client.Game.SandboxGame.Seed;

    [Test]
    public static void Map_VisualBuildsFromAllNatureModels()
    {
        foreach (string path in MapBuilder.AllModelPaths())
            Assert.True(ResourceLoader.Exists(path), $"modelo em falta: {path}");
        var m = new WorldMap(SandboxGameSeed);
        var root = MapBuilder.Build(m, withEnvironment: false);
        // Só a vegetação, as árvores e as rochas (a cabana, a água e os elementos novos são nós próprios).
        var mms = root.GetChildren().OfType<MultiMeshInstance3D>().ToList();
        Assert.Equal(m.Obstacles.Count + m.Decor.Count, mms.Sum(x => x.Multimesh.InstanceCount), "todas as instâncias desenhadas");
        Assert.True(mms.All(x => x.Multimesh.Mesh.GetSurfaceCount() > 0), "malhas não vazias");
        root.Free();
    }

    // ---------- Movimento ----------

    [Test]
    public static void Movement_ReachesConfiguredSpeedsOnly()
    {
        var map = new WorldMap(SandboxGameSeed);
        var settings = new MatchSettings { AnimalSpeed = 6f, HunterSpeed = 4f };
        foreach (var (role, speed) in new[] { (Role.Animal, 6f), (Role.Hunter, 4f) })
        {
            var p = MoverParams.For(role, settings, SpeciesCatalog.Get("lobo"));
            var s = new MoverState { Position = map.SpawnPoint(0) };
            float yaw = Movement.YawOf(-s.Position); // para o centro
            s.Yaw = yaw;
            float maxSpeed = 0;
            for (int i = 0; i < 90; i++)
            {
                s = Movement.Step(s, In(new Vector2(0, 1), yaw), p, map);
                maxSpeed = MathF.Max(maxSpeed, s.Speed);
            }
            Assert.True(maxSpeed <= speed + 1e-3f, $"{role}: nunca passa da velocidade configurada ({maxSpeed})");
            Assert.True(maxSpeed > speed * 0.9f, $"{role}: atinge a velocidade a correr ({maxSpeed})");
        }
    }

    [Test]
    public static void Movement_AnimalsTurnInsteadOfStrafing()
    {
        var map = new WorldMap(SandboxGameSeed);
        var p = MoverParams.For(Role.Animal, MatchSettings.Defaults(), SpeciesCatalog.Get("vaca"));
        var s = new MoverState { Position = Vector2.Zero, Yaw = 0f };
        // Pedido: andar para a direita. O animal tem de rodar primeiro (não desliza de lado).
        var first = Movement.Step(s, In(new Vector2(1, 0)), p, map);
        Assert.True(first.Speed < 0.05f, "no primeiro instante quase não anda de lado");
        for (int i = 0; i < 60; i++) s = Movement.Step(s, In(new Vector2(1, 0)), p, map);
        Assert.Near(-MathF.PI / 2, s.Yaw, 0.05f, "acaba virado para a direita");
        Assert.True(s.Velocity.X > 1f, "e a andar para a direita");

        var hunter = MoverParams.For(Role.Hunter, MatchSettings.Defaults());
        var h = Movement.Step(new MoverState(), In(new Vector2(1, 0)), hunter, map);
        Assert.True(h.Velocity.X > 0.1f, $"o Caçador pode andar de lado (vel {h.Velocity})");
        Assert.Near(0f, h.Yaw, 1e-5f, "sem rodar o corpo");
    }

    [Test]
    public static void Movement_BlockedByObstaclesAndMapEdge()
    {
        var map = new WorldMap(SandboxGameSeed);
        var p = MoverParams.For(Role.Hunter, MatchSettings.Defaults());
        var tree = map.Obstacles.First(o => o.Position.Length() < 50f);
        var s = new MoverState { Position = tree.Position + new Vector2(0, 4f) };
        float yaw = Movement.YawOf(new Vector2(0, -1));
        for (int i = 0; i < 180; i++)
        {
            s = Movement.Step(s, In(new Vector2(0, 1), yaw), p, map);
            Assert.True(s.Position.DistanceTo(WorldMap.SolidCenter(tree)) >= tree.Radius + p.Radius - 1e-3f, "não entra na árvore");
        }
        var e = new MoverState { Position = new Vector2(0, WorldMap.PlayRadius - 3f) };
        for (int i = 0; i < 300; i++) e = Movement.Step(e, In(new Vector2(0, 1), MathF.PI), p, map);
        Assert.True(e.Position.Length() <= WorldMap.PlayRadius - p.Radius + 1e-3f, "não sai do mapa");
        Assert.Near(map.HeightAt(e.Position), e.Height, 1e-4f, "fica sempre colado ao terreno");
    }

    // ---------- Servidor com autoridade ----------

    [Test]
    public static void Server_RejectsCheatingInputs()
    {
        var sim = new GameSimulation(SandboxGameSeed, MatchSettings.Defaults());
        var p = sim.AddPlayer(1, Role.Animal, "lobo");
        var start = p.State.Position;

        // Vetor enorme, NaN e passos de tempo gigantes: tudo limitado.
        sim.Tick(1f / 60f);
        Assert.True(sim.ApplyInput(1, new PlayerInput { Seq = 1, Move = new Vector2(500, 500), Run = true, Dt = 5f, ViewYaw = float.NaN }));
        Assert.True(p.State.Position.DistanceTo(start) < sim.Settings.AnimalSpeed * GameSimulation.MaxTimeBudget + 0.01f, "dt limitado");

        // Repetir/voltar atrás na sequência é ignorado.
        Assert.False(sim.ApplyInput(1, new PlayerInput { Seq = 1, Move = new Vector2(0, 1), Dt = 0.016f }), "sequência repetida");
        Assert.False(sim.ApplyInput(99, new PlayerInput { Seq = 5 }), "jogador inexistente");

        // "Speed hack": enviar muitos inputs sem passar tempo real não dá mais movimento.
        var sim2 = new GameSimulation(SandboxGameSeed, MatchSettings.Defaults());
        var q = sim2.AddPlayer(1, Role.Hunter);
        var q0 = q.State.Position;
        for (uint i = 1; i <= 600; i++)
            sim2.ApplyInput(1, new PlayerInput { Seq = i, Move = new Vector2(0, 1), Run = true, Dt = 0.1f, ViewYaw = q.State.Yaw });
        float moved = q.State.Position.DistanceTo(q0);
        Assert.True(moved <= sim2.Settings.HunterSpeed * GameSimulation.MaxTimeBudget + 0.01f, $"anda no máximo o tempo permitido ({moved:0.00} m)");
    }

    [Test]
    public static void Server_SpawnsAndValidatesSpecies()
    {
        var sim = new GameSimulation(SandboxGameSeed, MatchSettings.Defaults());
        Assert.True(Assert.Throws<ArgumentException>(() => sim.AddPlayer(1, Role.Animal, "dragao")) != null);
        var a = sim.AddPlayer(1, Role.Animal, "vaca");
        var b = sim.AddPlayer(2, Role.Hunter);
        Assert.True(a.State.Position.DistanceTo(b.State.Position) > 3f, "pontos de partida diferentes");
        Assert.Throws<InvalidOperationException>(() => sim.AddPlayer(1, Role.Hunter), "id repetido");
    }

    [Test]
    public static void Prediction_MatchesServerAndReconciles()
    {
        var sim = new GameSimulation(SandboxGameSeed, MatchSettings.Defaults());
        var sp = sim.AddPlayer(1, Role.Animal, "raposa");
        var client = new PredictedMover(sim.Map, sp.Params, sp.State);
        var queue = new System.Collections.Generic.Queue<PlayerInput>();
        var rnd = new Random(7);
        for (int frame = 0; frame < 300; frame++)
        {
            var input = client.Predict(In(new Vector2((float)rnd.NextDouble() * 2 - 1, 1), frame * 0.01f, frame % 50 < 30));
            queue.Enqueue(input);
            sim.Tick(1f / 60f);
            // Latência simulada: o servidor recebe com 6 frames de atraso.
            if (queue.Count > 6)
            {
                sim.ApplyInput(1, queue.Dequeue());
                client.Reconcile(sp.State, sp.LastSeq);
                Assert.True(client.LastCorrection < 1e-3f, $"previsão certa (correção {client.LastCorrection})");
            }
        }
        while (queue.Count > 0) sim.ApplyInput(1, queue.Dequeue());
        client.Reconcile(sp.State, sp.LastSeq);
        Assert.Equal(0, client.PendingCount);
        Assert.Near(sp.State.Position3, client.State.Position3, 1e-4f, "cliente acaba igual ao servidor");

        // Se o servidor discordar (ex.: foi empurrado), o cliente corrige para o estado do servidor.
        var forced = sp.State;
        forced.Position += new Vector2(2, 0);
        client.Reconcile(forced, sp.LastSeq);
        Assert.Near(forced.Position3, client.State.Position3, 1e-4f);
    }

    // ---------- Câmaras ----------

    [Test]
    public static void Camera_ThirdPersonStaysAboveGroundBehindTarget()
    {
        var map = new WorldMap(SandboxGameSeed);
        var pivot = new Vector3(0, map.HeightAt(0, 0) + 1f, 0);
        var pos = CameraMath.OrbitPosition(pivot, 0f, 0.3f, 6f, map.HeightAt);
        Assert.True(pos.Z > pivot.Z, "yaw 0 olha para −Z, por isso a câmara fica atrás (+Z)");
        Assert.Near(6f, pos.DistanceTo(pivot), 0.01f);
        foreach (float pitch in new[] { -1f, -0.35f, 0f, 1.25f, 2f })
            for (float yaw = -3f; yaw < 3f; yaw += 0.5f)
            {
                var p = CameraMath.OrbitPosition(pivot, yaw, pitch, 7f, map.HeightAt);
                Assert.True(p.Y >= map.HeightAt(p.X, p.Z) + CameraMath.GroundClearance - 1e-3f, "nunca dentro do chão");
            }
        var (dSmall, _) = CameraMath.OrbitFor(0.75f);
        var (dBig, _) = CameraMath.OrbitFor(2.0f);
        Assert.True(dBig > dSmall, "câmara mais afastada para animais maiores");
    }

    [Test]
    public static async Task Camera_RigModesInScene()
    {
        var rig = new CameraRig();
        TestRunner.Current.AddChild(rig);
        await TestRunner.Current.ToSignal(TestRunner.Current.GetTree(), SceneTree.SignalName.ProcessFrame);
        rig.SetFirstPerson();
        rig.ApplyMouse(new Vector2(0, -100000));
        Assert.Near(CameraMath.MaxFirstPersonPitch, rig.Pitch, 1e-4f, "olhar para cima limitado");
        rig.Follow(new Vector3(3, 1, 4), 0.016f);
        Assert.Near(new Vector3(3, 1 + MoverParams.HunterEyeHeight, 4), rig.GlobalPosition, 1e-4f, "1.ª pessoa à altura dos olhos");

        rig.SetThirdPerson(1.5f);
        rig.Yaw = 0; rig.Pitch = 0.3f;
        rig.Follow(new Vector3(0, 0, 0), 0.016f);
        var toPivot = (new Vector3(0, rig.PivotHeight, 0) - rig.GlobalPosition).Normalized();
        Assert.Near(toPivot, -rig.GlobalBasis.Z, 1e-3f, "3.ª pessoa olha para o animal");
        rig.QueueFree();
    }

    [Test]
    public static async Task Sandbox_PlaysInHeadlessScene()
    {
        var game = new QuemMuge.Client.Game.SandboxGame();
        TestRunner.Current.AddChild(game);
        await TestRunner.Current.ToSignal(TestRunner.Current.GetTree(), SceneTree.SignalName.ProcessFrame);
        foreach (string role in new[] { "animal:vaca", "cacador", "animal:raposa" })
        {
            game.StartAs(role);
            var start = game.Player.Mover.State.Position;
            game.Player.ScriptedMove = new Vector2(0, 1);
            game.Player.ScriptedRun = true;
            for (int i = 0; i < 40; i++)
                await TestRunner.Current.ToSignal(TestRunner.Current.GetTree(), SceneTree.SignalName.PhysicsFrame);
            float moved = game.Player.Mover.State.Position.DistanceTo(start);
            Assert.True(moved > 0.5f, $"{role}: anda no jogo ({moved:0.00} m)");
            var server = game.Session.Simulation.Players[QuemMuge.Client.Game.SandboxGame.LocalId].State;
            Assert.True(server.Position.DistanceTo(game.Player.Mover.State.Position) < 0.01f, $"{role}: cliente e servidor de acordo");
        }
        game.QueueFree();
    }
}
