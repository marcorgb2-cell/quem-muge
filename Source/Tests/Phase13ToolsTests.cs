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

/// <summary>Etapa 4 (v0.12): munições e recarga, cão de guarda e rasteira.</summary>
public static class Phase13ToolsTests
{
    /// <summary>Animal num DogAlert: tipo (1 byte) + cão (int) + Animal (int).</summary>
    private static int AlertAnimal(Outgoing o) => BitConverter.ToInt32(o.Packet.ToArray(), 5);
    private static Msg TypeOf(Outgoing o) => (Msg)o.Packet.ToArray()[0];

    private static Room Playing(int seed, Action<MatchSettings> tweak = null)
    {
        var mgr = new RoomManager(seed: 3) { RequireRecordings = false };
        var settings = MatchSettings.Defaults();
        tweak?.Invoke(settings);
        var (room, _) = mgr.Create(1, "Ana", settings.ToJson(), true);
        room.Join(2, "Bruno");
        room.Join(3, "Carla");
        room.PickSpecies(2, "lobo");
        room.PickSpecies(3, "vaca");
        Assert.Equal(null, room.StartMatch(1, seed));
        room.Update(0);
        foreach (var n in room.Match.Npcs) { n.State.Position = new Vector2(0, 66); n.State.Height = room.Simulation.Map.HeightAt(n.State.Position); }
        // Animais longe do Caçador (para o cão não os farejar sem querer).
        Place(room, 2, new Vector2(40, 20));
        Place(room, 3, new Vector2(-40, 20));
        return room;
    }

    private static void Place(Room room, int id, Vector2 p, float? yaw = null)
    {
        var pl = room.Simulation.Players[id];
        pl.State.Position = p;
        pl.State.Height = room.Simulation.Map.HeightAt(p);
        pl.State.Velocity = Vector2.Zero;
        if (yaw is float y) pl.State.Yaw = y;
    }

    private static double Run(Room room, double from, double seconds, double step = 0.05)
    {
        double t = from;
        for (; t < from + seconds; t += step) room.Update(t);
        return t;
    }

    // ---------- Munições ----------

    [Test]
    public static void Ammo_SixShotsThenEmptyReloadOnlyInCabinZone()
    {
        var room = Playing(5);
        var m = room.Match;
        var map = room.Simulation.Map;
        double now = 0.1;
        Place(room, 1, new Vector2(0, -10));
        for (int i = 0; i < 6; i++) { now += 1.0; room.Update(now); Assert.True(m.Shoot(1, now, 0f, 0f, now) != null, $"tiro {i + 1}"); }
        now += 1.0; room.Update(now);
        Assert.Equal(null, m.Shoot(1, now, 0f, 0f, now), "sem munições não dispara");
        Assert.Equal(6, m.ShotsFired);

        // Fora da cabana não recarrega.
        now = Run(room, now, 8);
        Assert.Equal(0, m.Kit(1).Ammo, "fora da zona não recarrega");
        // Na zona: recarrega em 5 s (não antes).
        Place(room, 1, map.Cabin.ReloadZone);
        now = Run(room, now, 4.0);
        Assert.Equal(0, m.Kit(1).Ammo, "ainda a recarregar");
        // Sai a meio: cancela.
        Place(room, 1, map.Cabin.Center + new Vector2(-1.5f, 0.5f));
        now = Run(room, now, 0.5);
        Place(room, 1, map.Cabin.ReloadZone);
        now = Run(room, now, 4.0);
        Assert.Equal(0, m.Kit(1).Ammo, "sair da zona recomeça a recarga");
        now = Run(room, now, 1.3);
        Assert.Equal(6, m.Kit(1).Ammo, "recarregado em 5 s");

        // Estado privado: só o Caçador o recebe.
        var status = m.Outbox.Where(o => TypeOf(o) == Msg.HunterStatus).ToList();
        Assert.True(status.Count > 0 && status.All(o => o.To == 1), "estado das munições só para o Caçador");
    }

    [Test]
    public static void Ammo_SettingsLimitsAndUnlimited()
    {
        var room = Playing(6, s => { s.AmmoEnabled = false; s.MagazineSize = 3; });
        double now = 0.1;
        for (int i = 0; i < 10; i++) { now += 1.0; room.Update(now); Assert.True(room.Match.Shoot(1, now, 0f, 0f, now) != null, "munições ilimitadas"); }
        var s2 = new MatchSettings { MagazineSize = 50, ReloadSec = 0 };
        s2.Sanitize();
        Assert.Equal(20, s2.MagazineSize);
        Assert.Equal(1, s2.ReloadSec);
        var room3 = Playing(7, s => s.MagazineSize = 2);
        now = 0.1;
        for (int i = 0; i < 2; i++) { now += 1.0; room3.Update(now); Assert.True(room3.Match.Shoot(1, now, 0f, 0f, now) != null); }
        now += 1.0; room3.Update(now);
        Assert.Equal(null, room3.Match.Shoot(1, now, 0f, 0f, now), "carregador de 2");
    }

    // ---------- Cão ----------

    [Test]
    public static void Dog_PlacedWithinRangeAlertsHuntersOnlyAndExpires()
    {
        var room = Playing(8);
        var m = room.Match;
        var map = room.Simulation.Map;
        var hp = new Vector2(10, -20);
        Place(room, 1, hp, 0f);
        double now = 1;
        room.Update(now);
        // Animal não tem cão; pedido longe é encurtado para 12 m.
        Assert.True(m.PlaceDog(2, new Vector3(0, 0, 0), now) != null, "Animal não põe cão");
        Assert.Equal(null, m.PlaceDog(1, new Vector3(hp.X, 0, hp.Y - 30), now));
        var dog = m.Dogs.Single();
        Assert.True(dog.Position.DistanceTo(hp) <= MatchRules.DogPlaceRange + 0.6f, $"no máximo a 12 m ({dog.Position.DistanceTo(hp):0.0})");
        Assert.True(m.PlaceDog(1, new Vector3(hp.X, 0, hp.Y), now) != null, "só um cão de cada vez");
        Assert.True(m.Outbox.Any(o => o.To == 0 && TypeOf(o) == Msg.DogPlaced), "todos veem o cão");

        // Animal entra no raio: ladra para todos; o alerta (quem foi) só vai para o Caçador e para esse Animal.
        m.Outbox.Clear();
        var near = map.ResolveCollisions(dog.Position + new Vector2(6, 0), 0.35f);
        Place(room, 2, near);
        now = Run(room, now, 0.2);
        Assert.Equal(1, m.DogAlerts, "farejou o Animal");
        Assert.True(m.Outbox.Any(o => o.To == 0 && TypeOf(o) == Msg.DogBark), "ladrar para todos");
        var alerts = m.Outbox.Where(o => TypeOf(o) == Msg.DogAlert).Select(o => o.To).OrderBy(x => x).ToList();
        Assert.Equal("1,2", string.Join(",", alerts), "alerta só ao Caçador e ao próprio Animal");
        Assert.Equal("0,2", string.Join(",", m.Outbox.Where(o => TypeOf(o) == Msg.DogAlert).OrderBy(o => o.To).Select(o => AlertAnimal(o))), "o Caçador não sabe qual Animal foi (0); o Animal recebe o seu id");
        // Não volta a avisar antes de 8 s; depois sim.
        now = Run(room, now, 6);
        Assert.Equal(1, m.DogAlerts, "sem repetir antes de 8 s");
        now = Run(room, now, 2.5);
        Assert.Equal(2, m.DogAlerts, "volta a avisar depois de 8 s");
        // NPCs não contam.
        Place(room, 2, new Vector2(40, 20));
        m.Npcs[0].State.Position = dog.Position + new Vector2(3, 0);
        int before = m.DogAlerts;
        now = Run(room, now, 10);
        Assert.Equal(before, m.DogAlerts, "NPCs não fazem o cão ladrar");

        // Dura 60 s; o cão seguinte só aos 90 s.
        m.Outbox.Clear();
        now = Run(room, now, 1 + MatchRules.DogLifetime + 0.3 - now, 0.25);
        Assert.Equal(0, m.Dogs.Count, "o cão vai-se embora aos 60 s");
        Assert.True(m.Outbox.Any(o => TypeOf(o) == Msg.DogGone));
        Assert.True(m.PlaceDog(1, new Vector3(hp.X, 0, hp.Y - 5), now) != null, "ainda a descansar");
        now = Run(room, now, 1 + MatchRules.DogCooldown + 0.3 - now, 0.25);
        Assert.Equal(null, m.PlaceDog(1, new Vector3(hp.X, 0, hp.Y - 5), now), "pronto outra vez aos 90 s");
    }

    // ---------- Rasteira ----------

    [Test]
    public static void Trip_OnlyFromBehindFreezesHunterAndCooldown()
    {
        var room = Playing(9);
        var m = room.Match;
        var hp = new Vector2(10, -20);
        Place(room, 1, hp, 0f); // a olhar para −Z
        double now = 1;
        room.Update(now);
        // À frente: recusado.
        Place(room, 2, hp + new Vector2(0, -1.5f));
        Assert.True(m.Trip(2, now)?.Contains("atrás") == true, "à frente não");
        // Longe: recusado.
        Place(room, 2, hp + new Vector2(0, 6f));
        Assert.True(m.Trip(2, now) != null, "longe não");
        // De lado (90°): fora da zona de 60°.
        Place(room, 2, hp + new Vector2(1.5f, 0));
        Assert.True(m.Trip(2, now) != null, "de lado não");
        // Por trás, a 1,5 m (e 50° para o lado): resulta.
        Place(room, 2, hp + new Vector2(MathF.Sin(0.87f), MathF.Cos(0.87f)) * 1.5f);
        m.Outbox.Clear();
        Assert.Equal(null, m.Trip(2, now), "por trás resulta");
        Assert.True(m.Outbox.Any(o => o.To == 0 && TypeOf(o) == Msg.Tripped), "todos veem a queda");
        Assert.True(m.IsStunned(1, now + 1) && m.IsStunned(1, now + MatchRules.TripStunSec - 0.05), "fica no chão");
        Assert.Near(4.9f, MatchRules.TripStunSec, 0.01f, "0,5 + 0,9 + 2,5 + 1");

        // Caído: não anda nem dispara.
        var pos = room.Simulation.Players[1].State.Position;
        uint seq = room.Simulation.Players[1].LastSeq;
        for (int i = 0; i < 60; i++)
        {
            now += 1 / 60.0; room.Update(now); room.Simulation.Tick(1 / 60f);
            room.ApplyInput(1, new PlayerInput { Seq = ++seq, Move = new Vector2(0, 1), Run = true, Dt = 1 / 60f });
        }
        Assert.Near(0f, room.Simulation.Players[1].State.Position.DistanceTo(pos), 1e-4f, "caído não anda");
        Assert.Equal(null, m.Shoot(1, now, 0, 0, now), "caído não dispara");
        // Outro Animal não o pode derrubar outra vez enquanto está no chão.
        Place(room, 3, hp + new Vector2(0, 1.6f));
        Assert.True(m.Trip(3, now) != null, "já está no chão");
        // Levanta-se: volta a andar e a disparar.
        now = Run(room, now, MatchRules.TripStunSec);
        Assert.True(!m.IsStunned(1, now));
        Assert.True(m.Shoot(1, now, 0, 0, now) != null, "volta a disparar");
        // Espera de 20 s para o mesmo Animal.
        Place(room, 2, hp + new Vector2(0, 1.5f));
        room.Simulation.Players[1].State.Yaw = 0f;
        Assert.True(m.Trip(2, now)?.Contains("pronta") == true, "rasteira a recarregar");
        now = Run(room, now, MatchRules.TripCooldown);
        Place(room, 2, hp + new Vector2(0, 1.5f));
        Place(room, 1, hp, 0f);
        Assert.Equal(null, m.Trip(2, now), "pronta outra vez aos 20 s");
    }

    [Test]
    public static void Trip_ActingAnimalAndHunterCannotTrip()
    {
        var room = Playing(10);
        var m = room.Match;
        Assert.True(m.Trip(1, 1)?.Contains("Animais") == true, "o Caçador não passa rasteiras");
        var sp = SpeciesCatalog.Get("lobo");
        int mission = m.Missions[2][0];
        var spot = Phase12MissionTests.SpotFor(MissionCatalog.Get(mission), room.Simulation.Map, sp.Radius, Vector2.Zero).Value;
        Place(room, 2, spot);
        room.StartMission(2, mission);
        Place(room, 1, spot + new Vector2(0, -1.2f), 0f);
        Assert.True(m.Trip(2, 1)?.Contains("missão") == true, "a meio de uma missão não");
    }

    // ---------- Rede ----------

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
    public static async Task Net_DogAndTripReachEveryoneStatusOnlyHunter()
    {
        var server = new GameServer { ServerName = "Teste" };
        Root.AddChild(server);
        Assert.Equal(null, server.Start(47880, discovery: false));
        var host = new GameClient();
        var b = new GameClient();
        Root.AddChild(host);
        Root.AddChild(b);
        try
        {
            host.Connect("127.0.0.1", server.Port, "Ana");
            b.Connect("127.0.0.1", server.Port, "Bruno");
            await Until(() => host.Status == ClientStatus.Online && b.Status == ClientStatus.Online, "ligados");
            host.CreateRoom(new MatchSettings { RoomName = "Cão" }, custom: true);
            await Until(() => host.Room != null, "sala");
            b.JoinRoom(host.Room.Code);
            await Until(() => host.Room.Members.Count == 2 && b.Room != null, "na sala");
            var rec = SyntheticSound.EncodeFrames(SyntheticSound.Moo(1f));
            host.UploadRecording(rec);
            b.UploadRecording(rec);
            await Until(() => host.Room.Members.All(m => m.HasRecording), "gravações");
            b.PickSpecies("lobo");
            await Until(() => host.Room.Members.Any(m => m.SpeciesId == "lobo"), "espécie");

            var dogs = new List<DogInfo>[] { new(), new() };
            var trips = new int[2];
            var alerts = new List<int>[] { new(), new() };
            host.DogPlaced += d => dogs[0].Add(d);
            b.DogPlaced += d => dogs[1].Add(d);
            host.Tripped += (h, a, s) => trips[0]++;
            b.Tripped += (h, a, s) => trips[1]++;
            host.DogAlerted += (d, a, s) => alerts[0].Add(a);
            b.DogAlerted += (d, a, s) => alerts[1].Add(a);

            host.StartMatch();
            await Until(() => host.HunterStatus != null, "estado do Caçador");
            Assert.Equal(6, host.HunterStatus.Ammo, "6 balas");
            Assert.True(host.HunterStatus.AmmoEnabled);
            Assert.Equal(null, b.HunterStatus, "o Animal não recebe o estado do Caçador");

            var room = server.Rooms.Find(host.Room.Code);
            var hp = new Vector2(10, -20);
            Place(room, host.PlayerId, hp, 0f);
            Place(room, b.PlayerId, new Vector2(40, 30));
            host.PlaceDog(new Vector3(hp.X, 0, hp.Y - 6));
            await Until(() => dogs[0].Count == 1 && dogs[1].Count == 1, "os dois veem o cão");
            await Until(() => host.HunterStatus.DogLeft > 0, "estado com o cão ativo");

            // O Animal aproxima-se do cão: o Caçador recebe o alerta sem saber quem (0); o Animal recebe o seu id.
            var dogPos = room.Match.Dogs[0].Position;
            Place(room, b.PlayerId, room.Simulation.Map.ResolveCollisions(dogPos + new Vector2(5, 0), 0.35f));
            await Until(() => alerts[0].Count == 1 && alerts[1].Count == 1, "alertas");
            Assert.Equal(0, alerts[0][0], "o Caçador não sabe qual Animal foi");
            Assert.Equal(b.PlayerId, alerts[1][0], "o Animal sabe que foi ele");

            // Rasteira por trás: os dois veem a queda.
            Place(room, b.PlayerId, hp + new Vector2(0, 1.4f));
            Place(room, host.PlayerId, hp, 0f);
            b.Trip();
            await Until(() => trips[0] == 1 && trips[1] == 1, "os dois veem a rasteira");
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
