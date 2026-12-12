using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using QuemMuge.Server;
using QuemMuge.Shared;
using QuemMuge.Shared.Net;

namespace QuemMuge.Tests;

/// <summary>v0.8.2/0.9.0: os Animais nunca ficam presos no início da ronda; Lirili Larila.</summary>
public static class Phase10SpawnTests
{
    /// <summary>Tenta sair do sítio a andar em 16 direções; devolve a maior distância conseguida.</summary>
    private static float Escape(WorldMap map, MoverState s0, MoverParams p)
    {
        float best = 0;
        for (int d = 0; d < 16; d++)
        {
            float a = d * MathF.Tau / 16;
            var dir = new Vector2(MathF.Cos(a), MathF.Sin(a));
            var s = s0;
            for (int i = 0; i < 180; i++)
                s = Movement.Step(s, new PlayerInput { Move = new Vector2(0, 1), ViewYaw = Movement.YawOf(-dir), Run = true, Dt = 1f / 60f }, p, map);
            best = MathF.Max(best, s.Position.DistanceTo(s0.Position));
        }
        return best;
    }

    /// <summary>
    /// O erro encontrado: no início da ronda 2 ainda chegam inputs da ronda 1 (números altos); a
    /// simulação nova guardava esse número e ignorava os inputs novos, que recomeçavam no 1.
    /// </summary>
    [Test]
    public static void Round2_StaleInputsDoNotFreezeTheAnimal()
    {
        var mgr = new RoomManager(seed: 3) { RequireRecordings = false };
        var (room, _) = mgr.Create(1, "Ana", MatchSettings.Defaults().ToJson(), true);
        room.Join(2, "Bruno");
        room.SetTeam(1, 1, Team.Hunter);
        room.SetTeam(1, 2, Team.Animal);
        room.PickSpecies(2, "vaca");
        float oldGap = Room.IntermissionSec;
        Room.IntermissionSec = 1f;
        try
        {
            Assert.Equal(null, room.StartMatch(1, 4));
            double now = 0;
            room.Update(now);
            uint seq = 1;
            for (; seq < 5000; seq++) room.ApplyInput(2, new PlayerInput { Seq = seq, Dt = 1f / 60f });
            room.Match.ForceEnd(Winner.Animals, "teste");
            room.Update(now += 0.1);
            room.Update(now += 2);
            Assert.Equal(2, room.Round, "ronda 2");
            // O animal da ronda 1 ainda envia (o cliente ainda não sabe da ronda nova)…
            room.ApplyInput(2, new PlayerInput { Seq = seq + 1, Dt = 1f / 60f });
            var start = room.Simulation.Players[2].State.Position;
            // …e o jogo antigo (ou um reaberto) recomeça a contar do 1.
            for (uint s = 1; s <= 120; s++)
            {
                room.Simulation.Tick(1f / 60f); // o servidor dá tempo de simulação (anti-batota)
                room.ApplyInput(2, new PlayerInput { Seq = s, Move = new Vector2(0, 1), Run = true, Dt = 1f / 60f });
                room.Update(now += 1f / 60f);
            }
            float moved = room.Simulation.Players[2].State.Position.DistanceTo(start);
            Assert.True(moved > 2f, $"o animal mexe-se no início da ronda 2 ({moved:0.0} m)");
            // Inputs repetidos ou um pouco atrasados continuam a ser ignorados.
            Assert.False(room.Simulation.ApplyInput(2, new PlayerInput { Seq = 100, Dt = 1f / 60f }), "atrasado: ignorado");
        }
        finally { Room.IntermissionSec = oldGap; }
    }

    [Test]
    public static void Lirili_IsAPlayableSpecies()
    {
        var s = SpeciesCatalog.Get("lirili");
        Assert.True(s != null, "Lirili Larila no catálogo");
        Assert.Equal("Lirili Larila", s.Name);
        var v = QuemMuge.Client.Actors.AnimalVisual.Create(s);
        var sk = v.FindChildren("*", "Skeleton3D", true, false).OfType<Skeleton3D>().First();
        foreach (var bone in QuemMuge.Client.Actors.LiriliAnimations.UsedBones()) Assert.True(sk.FindBone(bone) >= 0, $"osso {bone}");
        var mi = sk.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>().First();
        int tris = mi.Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Index].AsInt32Array().Length / 3;
        Assert.True(tris > 2000 && tris < 9000, $"malha leve ({tris} triângulos)");
        Assert.True(mi.Skin != null && mi.Skin.GetBindCount() == sk.GetBoneCount(), "pesos ligados ao esqueleto");
        var aabb = mi.GetAabb();
        Assert.Near(s.Height, aabb.Size.Y * s.Scale, 0.05f, "altura no jogo");
        Assert.True(aabb.Position.Y > -0.02f && aabb.Position.Y < 0.02f, "assente no chão");
        var player = v.FindChildren("*", "AnimationPlayer", true, false).OfType<AnimationPlayer>().First();
        foreach (var a in new[] { "Idle", "Walk", "Gallop", "Eating", "Idle_HitReact1", "Death" }) Assert.True(player.HasAnimation(a), "animação " + a);
        var walk = player.GetAnimation("Walk");
        int track = walk.FindTrack(new NodePath(player.GetNode(player.RootNode).GetPathTo(sk) + ":LegF"), Animation.TrackType.Rotation3D);
        Assert.True(walk.RotationTrackInterpolate(track, 0.25).AngleTo(walk.RotationTrackInterpolate(track, 0.75)) > Mathf.DegToRad(20), "as pernas balançam");
        v.Free();
    }

    [Test]
    public static void PredictedMover_SequenceNeverRestarts()
    {
        var map = new WorldMap(5);
        var p = MoverParams.For(Role.Hunter, MatchSettings.Defaults());
        var a = new QuemMuge.Client.Net.PredictedMover(map, p, default);
        uint last = 0;
        for (int i = 0; i < 10; i++) last = a.Predict(new PlayerInput { Dt = 1f / 60f }).Seq;
        var b = new QuemMuge.Client.Net.PredictedMover(map, p, default); // ronda seguinte
        Assert.True(b.Predict(new PlayerInput { Dt = 1f / 60f }).Seq > last, "a ronda nova continua a contagem");
    }

    [Test]
    public static void Spawn_AnimalsNeverStuck()
    {
        var species = SpeciesCatalog.All.Select(s => s.Id).ToArray();
        int stuck = 0, total = 0;
        var report = new List<string>();
        for (int seed = 1; seed <= 40; seed++)
        {
            var mgr = new RoomManager(seed: seed) { RequireRecordings = false };
            var (room, _) = mgr.Create(1, "H", MatchSettings.Defaults().ToJson(), true);
            for (int i = 0; i < 9; i++) room.Join(2 + i, "A" + i);
            room.SetTeam(1, 1, Team.Hunter);
            for (int i = 0; i < 9; i++) { room.SetTeam(1, 2 + i, Team.Animal); room.PickSpecies(2 + i, species[(seed + i) % species.Length]); }
            Assert.Equal(null, room.StartMatch(1, seed * 7919));
            room.Update(0);
            var map = room.Simulation.Map;
            map.HunterDoorLocked = false; // aqui só interessa o sítio onde nascem (a porta trancada tem teste próprio)
            foreach (var pl in room.Simulation.Players.Values)
            {
                total++;
                float e = Escape(map, pl.State, pl.Params);
                if (e < 4f) { stuck++; report.Add($"seed {seed} {pl.SpeciesId ?? "caçador"} em {pl.State.Position} só andou {e:0.0} m"); }
            }
        }
        Assert.True(stuck == 0, $"{stuck}/{total} presos: " + string.Join("; ", report.Take(8)));
    }
}
