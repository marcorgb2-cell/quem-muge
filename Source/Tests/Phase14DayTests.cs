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

/// <summary>Etapa 5 (v0.13): hora do dia, ciclo automático e sincronização.</summary>
public static class Phase14DayTests
{
    private static float Luma(Color c) => 0.2126f * c.R + 0.7152f * c.G + 0.0722f * c.B;

    [Test]
    public static void Presets_HaveTheRightLook()
    {
        var m = DayCycle.Evaluate(DayCycle.PresetHour(TimeOfDay.Manha));
        var n = DayCycle.Evaluate(DayCycle.PresetHour(TimeOfDay.MeioDia));
        var e = DayCycle.Evaluate(DayCycle.PresetHour(TimeOfDay.FimDeTarde));
        var x = DayCycle.Evaluate(DayCycle.PresetHour(TimeOfDay.Noite));
        Assert.Equal("Manhã", DayCycle.Name(m.Hour));
        Assert.Equal("Meio-dia", DayCycle.Name(n.Hour));
        Assert.Equal("Fim de tarde", DayCycle.Name(e.Hour));
        Assert.Equal("Noite", DayCycle.Name(x.Hour));
        // Meio-dia: sol mais alto e mais forte; fim de tarde: sol baixo (sombras longas) e luz quente.
        Assert.True(DayCycle.SunElevation(n.Hour) > 55 && DayCycle.SunElevation(e.Hour) < 20 && DayCycle.SunElevation(e.Hour) > 5, "altura do sol");
        Assert.True(n.LightEnergy > m.LightEnergy && m.LightEnergy > e.LightEnergy * 0.9f, "intensidade");
        Assert.True(e.LightColor.R - e.LightColor.B > 0.5f, "fim de tarde dourado");
        Assert.True(m.Mist > 0 && n.Mist == 0, "neblina só de manhã");
        // Noite: lua azulada, céu escuro com estrelas, menos visibilidade, mas nunca às escuras.
        Assert.True(x.IsMoon && x.LightColor.B > x.LightColor.R && x.Stars > 0.9f, "lua e estrelas");
        Assert.True(x.FogDensity > n.FogDensity * 2, "menos visibilidade de noite");
        Assert.True(x.LightEnergy >= 0.3f && x.AmbientEnergy * Luma(x.Ambient) * x.Exposure >= 0.25f, "mínimo de luz para jogar");
        Assert.True(!m.IsMoon && !n.IsMoon && !e.IsMoon && m.ToLight.Y > 0 && x.ToLight.Y > 0, "luz sempre de cima");
    }

    [Test]
    public static void Evaluate_SmoothAllDayWithoutJumps()
    {
        DayLight prev = DayCycle.Evaluate(0);
        for (float h = 0.02f; h <= 24.001f; h += 0.02f)
        {
            var d = DayCycle.Evaluate(h);
            Assert.True(float.IsFinite(d.LightEnergy) && d.ToLight.IsFinite() && Mathf.IsEqualApprox(d.ToLight.Length(), 1f, 1e-3f), $"válido às {h:0.00}h");
            Assert.True(MathF.Abs(d.LightEnergy - prev.LightEnergy) < 0.06f, $"sem saltos de luz às {h:0.00}h");
            Assert.True(MathF.Abs(d.FogDensity - prev.FogDensity) < 0.001f && MathF.Abs(d.Exposure - prev.Exposure) < 0.03f, $"nevoeiro/exposição às {h:0.00}h");
            // A direção só pode saltar (sol ↔ lua) quando a luz está apagada.
            if (d.ToLight.Dot(prev.ToLight) < 0.995f)
                Assert.True(d.LightEnergy < 0.05f || prev.LightEnergy < 0.05f, $"troca sol/lua com luz apagada às {h:0.00}h");
            Assert.True(d.AmbientEnergy * Luma(d.Ambient) * d.Exposure >= 0.25f, $"luz mínima às {h:0.00}h");
            prev = d;
        }
    }

    [Test]
    public static void Cycle_StartsMorningPassesAllPhasesAndLoops()
    {
        Assert.Near(7f, DayCycle.CycleHour(0, 20), 1e-4f, "começa às 7h");
        Assert.Near(7f, DayCycle.CycleHour(20 * 60, 20), 1e-3f, "volta ao início aos 20 min");
        var seen = new System.Collections.Generic.Dictionary<string, int>();
        float last = DayCycle.CycleHour(0, 20);
        int steps = 1200;
        for (int s = 1; s <= steps; s++)
        {
            float h = DayCycle.CycleHour(s, 20);
            float dh = DayCycle.Wrap24(h - last);
            Assert.True(dh > 0 && dh < 0.1f, $"avança sempre e devagar ({s} s: {last:0.00} → {h:0.00})");
            string name = DayCycle.Name(h);
            seen[name] = seen.GetValueOrDefault(name) + 1;
            last = h;
        }
        Assert.Equal(4, seen.Count, "passa por manhã, meio-dia, fim de tarde e noite");
        float nightShare = seen["Noite"] / (float)steps;
        Assert.True(nightShare > 0.2f && nightShare < 0.4f, $"a noite ocupa {nightShare:P0} do ciclo");
        Assert.Near(DayCycle.CycleHour(150, 10), DayCycle.CycleHour(300, 20), 1e-3f, "a duração escala o ciclo");
        Assert.Equal(DayCycle.NightHour, DayCycle.HourAt(TimeOfDay.Noite, 20, 999));
    }

    [Test]
    public static void Settings_DefaultsAndLimits()
    {
        var s = MatchSettings.Defaults();
        Assert.Equal(TimeOfDay.Ciclo, s.TimeOfDay);
        Assert.Equal(20, s.DayCycleMinutes);
        var bad = new MatchSettings { TimeOfDay = (TimeOfDay)42, DayCycleMinutes = 500 };
        bad.Sanitize();
        Assert.Equal(TimeOfDay.Ciclo, bad.TimeOfDay);
        Assert.Equal(60, bad.DayCycleMinutes);
        var json = new MatchSettings { TimeOfDay = TimeOfDay.Noite }.ToJson();
        Assert.Equal(TimeOfDay.Noite, MatchSettings.FromJson(json).TimeOfDay, "passa pela rede");
    }

    [Test]
    public static void Room_SendsDayTimeAndOnlyHostChooses()
    {
        var mgr = new RoomManager(seed: 3) { RequireRecordings = false };
        var settings = MatchSettings.Defaults();
        settings.TimeOfDay = TimeOfDay.FimDeTarde;
        var (room, _) = mgr.Create(1, "Ana", settings.ToJson(), true);
        room.Join(2, "Bruno");
        var other = MatchSettings.Defaults();
        other.TimeOfDay = TimeOfDay.Noite;
        Assert.True(room.UpdateSettings(2, other.ToJson()) != null, "só o anfitrião muda a hora");
        room.Update(10);
        Assert.Equal(null, room.StartMatch(1, 5));
        room.Update(10.05);
        var day = room.Outbox.Where(o => o.Packet.ToArray()[0] == (byte)Msg.DayTime).ToList();
        Assert.True(day.Any(o => o.To == 0), "hora enviada a todos no início");
        var r = new PacketReader(day[0].Packet.ToArray());
        Assert.Equal((byte)TimeOfDay.FimDeTarde, r.Byte());
        Assert.Equal(DayCycle.EveningHour, room.DayHour);
        Assert.True(room.UpdateSettings(1, other.ToJson()) != null, "durante a partida não muda");
    }

    [Test]
    public static void Room_CycleRunsAcrossRoundsAndResyncs()
    {
        var mgr = new RoomManager(seed: 3) { RequireRecordings = false };
        var settings = MatchSettings.Defaults();
        settings.DayCycleMinutes = 5;
        var (room, _) = mgr.Create(1, "Ana", settings.ToJson(), true);
        room.Join(2, "Bruno");
        room.Update(100);
        Assert.Equal(null, room.StartMatch(1, 5));
        Assert.Near(7f, room.DayHour, 0.01f, "o ciclo começa de manhã");
        room.Outbox.Clear();
        double t = 100;
        for (; t < 160; t += 0.5) room.Update(t);
        int syncs = room.Outbox.Count(o => o.To == 0 && o.Packet.ToArray()[0] == (byte)Msg.DayTime);
        Assert.True(syncs >= 4, $"reenviada a cada 15 s ({syncs})");
        Assert.Near(DayCycle.CycleHour(59.5, 5), room.DayHour, 0.01f, "segue o tempo da partida");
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
    public static async Task Net_EveryoneSeesTheSameHour()
    {
        var server = new GameServer { ServerName = "Teste" };
        Root.AddChild(server);
        Assert.Equal(null, server.Start(47890, discovery: false));
        var host = new GameClient();
        var b = new GameClient();
        Root.AddChild(host);
        Root.AddChild(b);
        try
        {
            host.Connect("127.0.0.1", server.Port, "Ana");
            b.Connect("127.0.0.1", server.Port, "Bruno");
            await Until(() => host.Status == ClientStatus.Online && b.Status == ClientStatus.Online, "ligados");
            host.CreateRoom(new MatchSettings { RoomName = "Hora", TimeOfDay = TimeOfDay.Ciclo, DayCycleMinutes = 5 }, custom: true);
            await Until(() => host.Room != null, "sala");
            b.JoinRoom(host.Room.Code);
            await Until(() => host.Room.Members.Count == 2 && b.Room != null, "na sala");
            var rec = SyntheticSound.EncodeFrames(SyntheticSound.Moo(1f));
            host.UploadRecording(rec);
            b.UploadRecording(rec);
            await Until(() => host.Room.Members.All(m => m.HasRecording), "gravações");
            host.StartMatch();
            await Until(() => host.HasDayTime && b.HasDayTime, "hora recebida");
            Assert.Equal(TimeOfDay.Ciclo, b.DayMode);
            Assert.Equal(5, b.DayMinutes);
            for (int i = 0; i < 30; i++) await Root.ToSignal(Root.GetTree(), SceneTree.SignalName.PhysicsFrame);
            var room = server.Rooms.Find(host.Room.Code);
            Assert.Near(room.DayHour, host.DayHour, 0.02f, "anfitrião igual ao servidor");
            Assert.Near(host.DayHour, b.DayHour, 0.02f, "os dois veem a mesma hora");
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
