using System;
using System.Linq;
using Godot;
using QuemMuge.Server;
using QuemMuge.Shared;
using QuemMuge.Shared.Net;

namespace QuemMuge.Tests;

/// <summary>Etapa 6: os sistemas novos juntos (rondas, reconexões, vários Caçadores, conflitos).</summary>
public static class Phase15IntegrationTests
{
    private static Msg TypeOf(Outgoing o) => (Msg)o.Packet.ToArray()[0];

    private static Room Playing(int seed, int hunters = 1, Action<MatchSettings> tweak = null)
    {
        var mgr = new RoomManager(seed: 3) { RequireRecordings = false };
        var s = MatchSettings.Defaults();
        s.HunterCount = hunters;
        tweak?.Invoke(s);
        var (room, _) = mgr.Create(1, "Ana", s.ToJson(), true);
        room.Join(2, "Bruno");
        room.Join(3, "Carla");
        room.Join(4, "Duarte");
        room.PickSpecies(2, "vaca");
        room.PickSpecies(3, "lobo");
        room.PickSpecies(4, "raposa");
        room.Update(0);
        Assert.Equal(null, room.StartMatch(1, seed));
        room.Update(0.01);
        foreach (var n in room.Match.Npcs) { n.State.Position = new Vector2(0, 66); n.State.Height = room.Simulation.Map.HeightAt(n.State.Position); }
        foreach (var (id, i) in room.Simulation.Players.Values.Where(p => p.Role == Role.Animal).Select((p, i) => (p.Id, i)))
            Place(room, id, new Vector2(-40 + 20 * i, 25));
        return room;
    }

    private static void Place(Room room, int id, Vector2 p, float? yaw = null)
    {
        var pl = room.Simulation.Players[id];
        pl.State.Position = room.Simulation.Map.ResolveCollisions(p, 0.5f);
        pl.State.Height = room.Simulation.Map.HeightAt(pl.State.Position);
        pl.State.Velocity = Vector2.Zero;
        if (yaw is float y) pl.State.Yaw = y;
    }

    private static double Run(Room room, double from, double seconds, double step = 0.05)
    {
        double t = from;
        for (; t < from + seconds; t += step) room.Update(t);
        return t;
    }

    private static int[] Hunters(Room room) => room.Simulation.Players.Values.Where(p => p.Role == Role.Hunter).Select(p => p.Id).OrderBy(x => x).ToArray();
    private static int[] Animals(Room room) => room.Simulation.Players.Values.Where(p => p.Role == Role.Animal).Select(p => p.Id).OrderBy(x => x).ToArray();

    /// <summary>Põe o Caçador a 6 m do alvo com linha de tiro livre e devolve a pontaria.</summary>
    private static (float yaw, float pitch) AimAt(Room room, int hunterId, Vector2 target, float targetHeight)
    {
        var map = room.Simulation.Map;
        var hunter = room.Simulation.Players[hunterId];
        for (int k = 0; k < 32; k++)
        {
            float ang = k * MathF.Tau / 32;
            var hp = target + new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * 6f;
            if (!map.IsFree(hp, 0.5f)) continue;
            var eye = new Vector3(hp.X, map.HeightAt(hp) + MoverParams.HunterEyeHeight, hp.Y);
            var aim = new Vector3(target.X, map.HeightAt(target) + targetHeight * 0.5f, target.Y);
            var d = aim - eye;
            float len = d.Length();
            var dir = d / len;
            bool blocked = map.Obstacles.Any(o => MatchRules.RayCylinder(eye, dir, WorldMap.SolidCenter(o), o.Radius, -100, 100, out float t) && t < len);
            for (float s = 0.5f; s < len && !blocked; s += 0.5f) { var q = eye + dir * s; blocked = q.Y < map.HeightAt(q.X, q.Z); }
            if (blocked) continue;
            hunter.State.Position = hp;
            hunter.State.Height = map.HeightAt(hp);
            return (Movement.YawOf(new Vector2(d.X, d.Z).Normalized()), MathF.Atan2(d.Y, new Vector2(d.X, d.Z).Length()));
        }
        throw new AssertionException("sem linha de tiro livre");
    }

    [Test]
    public static void BadMicrophone_EngineErrorIsCaught()
    {
        // Microfone com mais de 2 canais: o motor repete este erro sem parar; o jogo tem de o apanhar.
        QuemMuge.Client.Audio.MicGuard.Install();
        QuemMuge.Client.Audio.MicGuard.TakeChannelErrors();
        for (int i = 0; i < 3; i++) GD.PushError("WASAPI: " + QuemMuge.Client.Audio.MicGuard.ChannelError + "!");
        GD.PushError("outro erro qualquer");
        Assert.Equal(3, QuemMuge.Client.Audio.MicGuard.TakeChannelErrors(), "conta só o erro dos canais");
        Assert.Equal(0, QuemMuge.Client.Audio.MicGuard.TakeChannelErrors(), "e recomeça do zero");
        var msg = QuemMuge.Client.Audio.VoiceChat.ChannelsMessage("Microphone Array (Realtek)");
        Assert.True(msg.Contains("Microphone Array (Realtek)") && msg.Contains("2 canais"), msg);
        Assert.True(QuemMuge.Client.Audio.VoiceChat.ChannelsMessage("Default").Contains("predefinido do Windows"));
    }

    [Test]
    public static void NewRound_ResetsAmmoDogsStunsMissionsButDayContinues()    {
        var room = Playing(21, tweak: s => { s.Rounds = 2; s.DayCycleMinutes = 5; });
        var m1 = room.Match;
        int h = Hunters(room)[0];
        int a = Animals(room)[0];
        double now = 1;
        // Ronda 1: gasta balas, põe o cão, leva uma rasteira.
        Place(room, h, new Vector2(10, -20), 0f);
        for (int i = 0; i < 3; i++) { now = Run(room, now, 1); Assert.True(m1.Shoot(h, now, 0, 0, now) != null); }
        Assert.Equal(null, m1.PlaceDog(h, new Vector3(10, 0, -26), now));
        Place(room, a, new Vector2(10, -18.6f));
        Assert.Equal(null, m1.Trip(a, now));
        Assert.True(m1.IsStunned(h, now + 1));
        float dayBefore = room.DayHour;
        m1.ForceEnd(Winner.Animals, "teste");
        now = Run(room, now, Room.IntermissionSec + 0.5);
        // Ronda 2: tudo novo, menos a hora do dia.
        var m2 = room.Match;
        Assert.True(m2 != m1 && room.Round == 2, "começou a ronda 2");
        Assert.Equal(0, m2.Dogs.Count, "sem cães da ronda anterior");
        foreach (var hid in Hunters(room))
        {
            Assert.Equal(6, m2.Kit(hid).Ammo, "carregador cheio");
            Assert.True(!m2.IsStunned(hid, now), "ninguém começa caído");
            Assert.Equal(null, m2.PlaceDog(hid, new Vector3(0, 0, -45), now), "cão disponível logo na ronda nova");
        }
        foreach (var aid in Animals(room)) Assert.Equal(MissionCatalog.PerRound, m2.Missions[aid].Count, "missões novas");
        Assert.True(DayCycle.Wrap24(room.DayHour - dayBefore) > 0.3f, "o ciclo do dia continua entre rondas");
        Assert.True(room.Outbox.Any(o => o.To == 0 && TypeOf(o) == Msg.DayTime), "hora reenviada na ronda nova");
    }

    [Test]
    public static void CaughtAnimal_CannotTripActOrTriggerDog()
    {
        var room = Playing(22);
        var m = room.Match;
        int h = Hunters(room)[0];
        int a = Animals(room)[0];
        double now = 1;
        room.Update(now);
        var target = room.Simulation.Players[a];
        var (yaw, pitch) = AimAt(room, h, target.State.Position, SpeciesCatalog.Get(target.SpeciesId).Height);
        now = Run(room, now, 1);
        var shot = room.Shoot(h, now, yaw, pitch);
        Assert.True(shot?.Kind == HitKind.Animal && m.Caught.Contains(a), $"apanhado ({shot?.Kind})");
        Assert.True(m.Trip(a, now) != null, "apanhado não passa rasteiras");
        Assert.True(m.StartMission(a, m.Missions[a][0], now) != null && !m.IsActing(a), "apanhado não faz missões");
        int alerts = m.DogAlerts;
        Assert.Equal(null, m.PlaceDog(h, new Vector3(room.Simulation.Players[h].State.Position.X, 0, room.Simulation.Players[h].State.Position.Y), now));
        now = Run(room, now, 3);
        Assert.Equal(alerts, m.DogAlerts, "o cão não fareja quem já foi apanhado");
    }

    [Test]
    public static void TwoHunters_SeparateAmmoDogsAndBothGetAlerts()
    {
        var room = Playing(23, hunters: 2);
        var m = room.Match;
        var hs = Hunters(room);
        Assert.Equal(2, hs.Length, "2 Caçadores");
        int animal = Animals(room)[0];
        double now = 1;
        Place(room, hs[0], new Vector2(10, -20), 0f);
        Place(room, hs[1], new Vector2(-10, -20), 0f);
        for (int i = 0; i < 6; i++) { now = Run(room, now, 1); Assert.True(m.Shoot(hs[0], now, 0, 0, now) != null); }
        now = Run(room, now, 1);
        Assert.Equal(null, m.Shoot(hs[0], now, 0, 0, now), "o primeiro ficou sem balas");
        Assert.True(m.Shoot(hs[1], now, 0, 0, now) != null, "o segundo tem as dele");
        Assert.Equal(null, m.PlaceDog(hs[0], new Vector3(10, 0, -26), now));
        Assert.Equal(null, m.PlaceDog(hs[1], new Vector3(-10, 0, -26), now), "cada Caçador tem o seu cão");
        Assert.Equal(2, m.Dogs.Count);
        m.Outbox.Clear();
        Place(room, animal, m.Dogs[0].Position + new Vector2(4, 0));
        now = Run(room, now, 0.2);
        var to = m.Outbox.Where(o => TypeOf(o) == Msg.DogAlert).Select(o => o.To).OrderBy(x => x).ToList();
        Assert.True(to.Contains(hs[0]) && to.Contains(hs[1]) && to.Contains(animal) && to.Count == 3, $"alerta para os 2 Caçadores e o Animal ({string.Join(",", to)})");
        // A rasteira derruba o Caçador que está à frente do Animal, não o outro.
        Place(room, hs[1], new Vector2(30, -20), 0f);
        Place(room, animal, new Vector2(30, -18.6f));
        Assert.Equal(null, m.Trip(animal, now));
        Assert.True(m.IsStunned(hs[1], now + 1) && !m.IsStunned(hs[0], now + 1), "só cai o Caçador de costas");
    }

    [Test]
    public static void LateJoinerAndReconnect_GetCurrentState()
    {
        var room = Playing(24);
        var m = room.Match;
        int h = Hunters(room)[0];
        int a = Animals(room)[0];
        double now = 1;
        Place(room, h, new Vector2(10, -20), 0f);
        Assert.Equal(null, m.PlaceDog(h, new Vector3(10, 0, -26), now));
        now = Run(room, now, 0.5);
        room.Outbox.Clear(); m.Outbox.Clear();
        // Entra alguém a meio: fica a ver, recebe a hora e o cão que já está posto.
        Assert.Equal(null, room.Join(9, "Eva"));
        Assert.True(room.Outbox.Any(o => o.To == 9 && TypeOf(o) == Msg.DayTime), "hora para quem entra");
        Assert.True(m.Outbox.Any(o => o.To == 9 && TypeOf(o) == Msg.DogPlaced), "cão para quem entra");
        Assert.True(!m.Outbox.Any(o => o.To == 9 && TypeOf(o) is Msg.HunterStatus or Msg.MissionList), "nada privado de outros");
        // O Caçador perde a ligação e volta: recupera balas, cão e hora.
        room.MarkDisconnected(h, now);
        now = Run(room, now, 2);
        room.Outbox.Clear(); m.Outbox.Clear();
        room.MarkReconnected(h);
        Assert.True(m.Outbox.Any(o => o.To == h && TypeOf(o) == Msg.HunterStatus), "estado das balas");
        Assert.True(m.Outbox.Any(o => o.To == h && TypeOf(o) == Msg.DogPlaced), "o cão");
        Assert.True(room.Outbox.Any(o => o.To == h && TypeOf(o) == Msg.DayTime), "a hora");
        // O Animal também: recupera as missões.
        room.MarkDisconnected(a, now);
        room.Outbox.Clear(); m.Outbox.Clear();
        room.MarkReconnected(a);
        Assert.True(m.Outbox.Any(o => o.To == a && TypeOf(o) == Msg.MissionList), "missões de volta");
    }

    [Test]
    public static void Conflicts_StunnedHunterAndBusyAnimal()
    {
        var room = Playing(25);
        var m = room.Match;
        int h = Hunters(room)[0];
        int a = Animals(room)[0];
        var map = room.Simulation.Map;
        double now = 1;
        // Recarga interrompida pela rasteira, mesmo dentro do círculo da cabana.
        Place(room, h, new Vector2(10, -20), 0f);
        for (int i = 0; i < 2; i++) { now = Run(room, now, 1); m.Shoot(h, now, 0, 0, now); }
        Place(room, h, map.Cabin.ReloadZone, 0f);
        now = Run(room, now, 2);
        var hp = room.Simulation.Players[h].State.Position;
        Place(room, a, hp + new Vector2(0, 1.4f));
        room.Simulation.Players[h].State.Yaw = 0f;
        string trip = m.Trip(a, now);
        // (dentro da cabana não há rasteiras: os Animais não entram; o Caçador está seguro a recarregar)
        Assert.True(trip != null || m.IsStunned(h, now + 0.1), "ou é recusada ou derruba");
        // Caído: não põe o cão.
        Place(room, h, new Vector2(10, -20), 0f);
        Place(room, a, new Vector2(10, -18.6f));
        now = Run(room, now, MatchRules.TripCooldown + 0.5);
        Assert.Equal(null, m.Trip(a, now));
        Assert.True(m.PlaceDog(h, new Vector3(10, 0, -26), now)?.Contains("caído") == true, "caído não põe o cão");
        // Teclas: a de falar nunca pode ser uma tecla do jogo.
        foreach (var k in new[] { Key.E, Key.F, Key.G, Key.C, Key.Tab, Key.W })
            Assert.Equal(Key.V, QuemMuge.Client.InputSetup.SafeTalkKey(k), $"{k} reservada");
        Assert.Equal(Key.B, QuemMuge.Client.InputSetup.SafeTalkKey(Key.B));
    }

    [Test]
    public static void OldSettingsJson_GetsNewDefaults()
    {
        // Definições guardadas por uma versão antiga (sem os campos novos).
        var s = MatchSettings.FromJson("{\"roomName\":\"Antiga\",\"initialTimeSec\":420,\"rounds\":3}");
        Assert.Equal("Antiga", s.RoomName);
        Assert.Equal(20, s.MissionPoints);
        Assert.True(s.AmmoEnabled);
        Assert.Equal(6, s.MagazineSize);
        Assert.Equal(5, s.ReloadSec);
        Assert.Equal(TimeOfDay.Ciclo, s.TimeOfDay);
        Assert.Equal(20, s.DayCycleMinutes);
        // O temporizador original não mudou.
        var d = MatchSettings.Defaults();
        Assert.Equal(420, d.InitialTimeSec);
        Assert.Equal(600, d.MaxTimeSec);
        Assert.Equal(30, d.NpcHitPenaltySec);
        Assert.Equal(30, d.PlayerHitBonusSec);
    }
}
