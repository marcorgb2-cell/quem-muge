using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using QuemMuge.Client.Audio;
using QuemMuge.Client.Net;
using QuemMuge.Client.UI;
using QuemMuge.Server;
using QuemMuge.Shared;
using QuemMuge.Shared.Audio;
using QuemMuge.Shared.Net;

namespace QuemMuge.Tests;

/// <summary>Fase 4: codec, gravações, voz por proximidade, desafios de som e peças do cliente.</summary>
public static class Phase4AudioTests
{
    private static List<byte[]> Moo(float seconds, float silenceAround = 0) =>
        SyntheticSound.EncodeFrames(SyntheticSound.Concat(
            SyntheticSound.Silence(silenceAround), SyntheticSound.Moo(seconds), SyntheticSound.Silence(silenceAround)));

    /// <summary>Sala com 3 jogadores (1 = anfitrião) e gravações opcionais.</summary>
    private static Room NewRoom(bool record = true, MatchSettings s = null)
    {
        var mgr = new RoomManager(seed: 9);
        var (room, _) = mgr.Create(1, "Ana", (s ?? MatchSettings.Defaults()).ToJson(), true);
        room.Join(2, "Bruno");
        room.Join(3, "Carla");
        if (record)
            for (int id = 1; id <= 3; id++) Assert.Equal(null, room.UploadRecording(id, Moo(1.0f + id * 0.2f)));
        room.Audio.Outbox.Clear();
        return room;
    }

    private static void Place(Room room, int id, float x, float z)
    {
        var p = room.Simulation.Players[id];
        p.State.Position = new Vector2(x, z);
        p.State.Height = 0;
    }

    private static string L(IEnumerable<int> ids) => string.Join(",", ids.OrderBy(x => x));

    // ---------- Codec e níveis ----------

    [Test]
    public static void Codec_RoundTripKeepsLoudnessAndSilence()
    {
        var samples = SyntheticSound.Moo(1f);
        var enc = new VoiceEncoder();
        var dec = new VoiceDecoder();
        float inRms = 0, outRms = 0; int n = 0; int bytes = 0;
        foreach (var f in RecordingTools.ToFrames(samples))
        {
            var pkt = enc.Encode(f);
            bytes += pkt.Length;
            var back = dec.Decode(pkt);
            Assert.True(back != null && back.Length == VoiceFormat.FrameSamples, "bloco descodificado");
            inRms += AudioLevel.Rms(f); outRms += AudioLevel.Rms(back); n++;
        }
        Assert.Near(inRms / n, outRms / n, inRms / n * 0.3f, "volume preservado (±30%)");
        Assert.True(bytes / n < 120, $"comprimido (~{bytes / n} bytes por 20 ms)");
        var silent = new VoiceDecoder().Decode(new VoiceEncoder().Encode(new float[VoiceFormat.FrameSamples]));
        Assert.True(AudioLevel.Rms(silent) < 0.01f, "silêncio continua silêncio");
    }

    [Test]
    public static void Codec_RejectsGarbageWithoutCrashing()
    {
        var dec = new VoiceDecoder();
        var rng = new Random(3);
        for (int i = 0; i < 200; i++)
        {
            var b = new byte[rng.Next(1, 300)];
            rng.NextBytes(b);
            var r = dec.Decode(b); // pode descodificar ruído ou devolver null, mas nunca rebenta
            Assert.True(r == null || r.Length == VoiceFormat.FrameSamples);
        }
        Assert.Equal(null, dec.Decode(new byte[VoiceFormat.MaxPacketBytes + 1]), "pacote grande demais");
        Assert.Equal(null, dec.Decode(Array.Empty<byte>()));
        Assert.Throws<ArgumentException>(() => new VoiceEncoder().Encode(new float[100]));
    }

    [Test]
    public static void AudioLevel_MeterScale()
    {
        Assert.Equal(0f, AudioLevel.ToMeter(0));
        Assert.Near(1f, AudioLevel.ToMeter(1f), 1e-4f);
        Assert.True(AudioLevel.ToMeter(0.01f) < AudioLevel.ToMeter(0.1f), "mais alto = mais segmentos");
        Assert.Near(0.5f, AudioLevel.ToMeter(0.001f * 31.62f), 0.01f, "−30 dB a meio");
        Assert.Near(0.5f, AudioLevel.Rms(new[] { 0.5f, -0.5f }), 1e-5f);
    }

    // ---------- Gravações ----------

    [Test]
    public static void Recording_ServerValidatesTrimsAndDeletes()
    {
        var room = NewRoom(record: false);
        Assert.Equal("A gravação está em silêncio. Fala mais alto ou aumenta a sensibilidade do microfone.",
            room.UploadRecording(2, SyntheticSound.EncodeFrames(SyntheticSound.Silence(1))));
        Assert.True(room.UploadRecording(2, Moo(0.3f))?.Contains("curta") == true, "curta demais");
        Assert.True(room.UploadRecording(2, SyntheticSound.EncodeFrames(SyntheticSound.Moo(4.5f)))?.Contains("máximo") == true, "longa demais");
        Assert.Equal("Gravação vazia.", room.UploadRecording(2, new List<byte[]>()));
        Assert.Equal("Não estás nesta sala.", room.UploadRecording(99, Moo(1)));

        // Silêncio à volta é cortado: conta só o som.
        Assert.Equal(null, room.UploadRecording(2, Moo(1.5f, silenceAround: 0.8f)));
        var rec = room.Audio.Recordings[2];
        Assert.Near(1.5f, rec.Seconds, 0.15f, "duração medida pelo servidor");
        Assert.True(room.Get(2).Info.HasRecording);
        Assert.Near(rec.Seconds, room.Get(2).Info.RecordingSeconds, 1e-4f);
        Assert.True(room.Audio.Outbox.Any(o => o.To == 0), "gravação enviada a todos");

        // Quem entra depois recebe as gravações existentes.
        room.Audio.Outbox.Clear();
        room.Join(4, "Duarte");
        Assert.True(room.Audio.Outbox.Any(o => o.To == 4), "novo membro recebe gravações");

        // Sair apaga a gravação e avisa os outros.
        room.Audio.Outbox.Clear();
        room.Leave(2);
        Assert.False(room.Audio.Recordings.ContainsKey(2), "gravação apagada");
        Assert.Equal(1, room.Audio.Outbox.Count);
        Assert.Equal((byte)Msg.RecordingRemoved, room.Audio.Outbox[0].Packet.ToArray()[0]);

        // Só no lobby.
        room.UploadRecording(1, Moo(1)); room.UploadRecording(3, Moo(1)); room.UploadRecording(4, Moo(1));
        Assert.Equal(null, room.StartMatch(1, 5));
        Assert.Equal("Só podes gravar o som no lobby.", room.UploadRecording(3, Moo(1)));
    }

    [Test]
    public static void StartMatch_RequiresRecordings()
    {
        // Equipas automáticas: o Caçador roda, por isso todos têm de gravar.
        var room = NewRoom(record: false);
        room.UploadRecording(2, Moo(1)); room.UploadRecording(3, Moo(1));
        string err = room.StartMatch(1, 5);
        Assert.Equal("Falta gravar o som do animal: Ana.", err);
        room.UploadRecording(1, Moo(1));
        Assert.Equal(null, room.StartMatch(1, 5));
        room.EndMatch(1);

        // Equipas manuais: só os Animais precisam.
        var s = MatchSettings.Defaults(); s.AutoTeams = false;
        var r2 = NewRoom(record: false, s: s);
        r2.SetTeam(1, 1, Team.Hunter); r2.SetTeam(1, 2, Team.Animal); r2.SetTeam(1, 3, Team.Animal);
        Assert.True(r2.StartMatch(1, 5)?.StartsWith("Falta gravar o som do animal: Bruno, Carla") == true);
        r2.UploadRecording(2, Moo(1)); r2.UploadRecording(3, Moo(1));
        Assert.Equal(null, r2.StartMatch(1, 5), "o Caçador não precisa de gravar");
    }

    // ---------- Voz por proximidade ----------

    [Test]
    public static void Voice_ProximityDecidedByServer()
    {
        var room = NewRoom();
        Assert.Equal("2,3", L(room.Audio.Listeners(1)), "no lobby todos se ouvem");

        var s = MatchSettings.Defaults();
        room.StartMatch(1, 5);
        room.Join(4, "Espectador");
        float r = room.Settings.ProximityRadius;
        Place(room, 1, 0, 0);
        Place(room, 2, r * 0.5f, 0);  // perto
        Place(room, 3, r * 2.5f, 0);  // longe
        Assert.Equal("2", L(room.Audio.Listeners(1)), "só quem está perto ouve o Caçador");
        Assert.Equal("1", L(room.Audio.Listeners(2)));
        Assert.Equal(0, room.Audio.Listeners(3).Count, "longe de todos: ninguém ouve");

        // Espectador ouve à volta de quem está a seguir; não fala com os vivos.
        room.Audio.SetSpectateTarget(4, 3);
        Assert.True(room.Audio.Listeners(3).Contains(4), "espectador a seguir a Carla ouve-a");
        Assert.False(room.Audio.Listeners(1).Contains(4), "mas não ouve o Caçador que está longe da Carla");
        room.Audio.SetSpectateTarget(4, 1);
        Assert.True(room.Audio.Listeners(1).Contains(4));
        Assert.Equal(0, room.Audio.Listeners(4).Count, "espectador não fala com os vivos");
    }

    [Test]
    public static void Voice_ServerMeasuresAndLimits()
    {
        var room = NewRoom();
        var enc = new VoiceEncoder();
        var loud = RecordingTools.ToFrames(SyntheticSound.Moo(0.5f))[10];
        float rms = room.Audio.OnVoice(2, 0, enc.Encode(loud), 1.0);
        Assert.True(rms > 0.05f, $"o servidor mede o volume real ({rms:0.000})");
        Assert.Near(rms, room.Audio.LastLevel[2].rms, 1e-6f);
        Assert.Equal(-1f, room.Audio.OnVoice(2, 1, new byte[VoiceFormat.MaxPacketBytes + 5], 1.0), "pacote inválido rejeitado");
        Assert.Equal(-1f, room.Audio.OnVoice(99, 1, enc.Encode(loud), 1.0), "quem não está na sala");
        int accepted = 0;
        for (int i = 0; i < 200; i++) if (room.Audio.OnVoice(3, (ushort)i, enc.Encode(loud), 2.0) >= 0) accepted++;
        Assert.Equal(RoomAudio.MaxVoicePacketsPerSecond, accepted, "limite de pacotes por segundo");
        Assert.True(room.Audio.OnVoice(3, 500, enc.Encode(loud), 3.1) >= 0, "no segundo seguinte volta a aceitar");
    }

    // ---------- Desafios ----------

    private static void SendSound(Room room, int id, float seconds, double now, bool loud = true)
    {
        var enc = new VoiceEncoder();
        var frames = RecordingTools.ToFrames(loud ? SyntheticSound.Moo(seconds + 0.2f) : SyntheticSound.Silence(seconds));
        ushort seq = 0;
        // Salta o início com fade-in do som sintético.
        foreach (var f in frames.Skip(loud ? 5 : 0).Take((int)(seconds / VoiceFormat.FrameSeconds)))
            room.Audio.OnVoice(id, seq++, enc.Encode(f), now += 0.02);
    }

    [Test]
    public static void Challenge_SucceedFailHighlightAndExempt()
    {
        var s = MatchSettings.Defaults();
        s.ChallengeResponseSec = 10;
        s.FailHighlightSec = 7;
        var room = NewRoom(s: s);
        room.StartMatch(1, 5); // 1 = Caçador; 2 e 3 = Animais
        room.Update(0);
        room.Audio.Outbox.Clear();

        Assert.Equal(2, room.Audio.StartChallengeNow(10), "um desafio por Animal (o Caçador não)");
        Assert.False(room.Audio.Challenges.ContainsKey(1));
        float need = room.Audio.Challenges[2].Required;
        Assert.Near(room.Audio.Recordings[2].Seconds, need, 1e-4f, "duração = a da gravação");
        Assert.True(room.Audio.Outbox.All(o => o.To is 2 or 3), "aviso só para os Animais");

        // Bruno faz barulho que chegue (aos bocados); Carla fica calada.
        SendSound(room, 2, need * 0.5f + 0.1f, 11);
        SendSound(room, 2, 0.6f, 12, loud: false);
        Assert.True(room.Audio.Challenges.ContainsKey(2), "ainda não chega");
        SendSound(room, 2, need * 0.5f + 0.1f, 13);
        Assert.False(room.Audio.Challenges.ContainsKey(2), "Bruno cumpriu");
        Assert.True(room.Audio.Outbox.Any(o => o.To == 2 && o.Packet.ToArray()[0] == (byte)Msg.ChallengeEnd));

        room.Audio.Outbox.Clear();
        room.Update(19.9);
        Assert.True(room.Audio.Challenges.ContainsKey(3), "ainda dentro do tempo");
        room.Update(20.1);
        Assert.False(room.Audio.Challenges.ContainsKey(3));
        Assert.True(room.Audio.IsHighlighted(3, 21), "Carla falhou: destacada");
        Assert.False(room.Audio.IsHighlighted(2, 21), "Bruno não");
        var hl = room.Audio.Outbox.Where(o => o.Packet.ToArray()[0] == (byte)Msg.Highlights).ToList();
        Assert.True(hl.Count > 0 && hl.All(o => o.To == 1), "destaques só para o Caçador");
        room.Update(27.2);
        Assert.False(room.Audio.IsHighlighted(3, 27.2), "o destaque acaba (7 s)");

        // Animal desligado fica isento.
        room.Audio.StartChallengeNow(40);
        room.MarkDisconnected(3, 40.5);
        room.Update(41);
        Assert.False(room.Audio.Challenges.ContainsKey(3), "desafio cancelado para quem caiu");
        room.Update(60);
        Assert.False(room.Audio.IsHighlighted(3, 60), "sem castigo");

        // Desafios periódicos: o seguinte vem após o intervalo configurado.
        room.MarkReconnected(3);
        room.Audio.Outbox.Clear();
        room.Update(40 + room.Settings.ChallengeIntervalSec + 0.1);
        Assert.True(room.Audio.Challenges.Count == 2, "novo desafio periódico");

        // Fim da partida cancela tudo.
        room.EndMatch(1);
        room.Update(200);
        Assert.Equal(0, room.Audio.Challenges.Count);
    }

    // ---------- Cliente ----------

    [Test]
    public static void JitterBuffer_ReordersConcealsAndResyncs()
    {
        var j = new JitterBuffer();
        byte[] P(int i) => new[] { (byte)i };
        j.Push(100, P(0));
        j.Push(102, P(2));
        Assert.Equal(JitterBuffer.Step.Wait, j.Next(out _), "espera antes de começar");
        j.Push(101, P(1)); // fora de ordem
        Assert.Equal(JitterBuffer.Step.Play, j.Next(out var a)); Assert.Equal(0, (int)a[0]);
        Assert.Equal(JitterBuffer.Step.Play, j.Next(out var b)); Assert.Equal(1, (int)b[0]);
        Assert.Equal(JitterBuffer.Step.Play, j.Next(out var c)); Assert.Equal(2, (int)c[0]);
        j.Push(105, P(5)); // 103 e 104 perdidos
        Assert.Equal(JitterBuffer.Step.Conceal, j.Next(out _));
        Assert.Equal(JitterBuffer.Step.Conceal, j.Next(out _));
        Assert.Equal(JitterBuffer.Step.Play, j.Next(out var d)); Assert.Equal(5, (int)d[0]);
        Assert.Equal(JitterBuffer.Step.Wait, j.Next(out _), "parou de falar");
        j.Push(104, P(4));
        Assert.Equal(0, j.Buffered, "bloco atrasado é ignorado");
        for (int i = 0; i < 60; i++) j.Push((ushort)(200 + i), P(i));
        Assert.True(j.Buffered <= JitterBuffer.MaxBuffered, "não acumula atraso");
        // Sequência dá a volta (ushort).
        var w = new JitterBuffer();
        for (int i = 0; i < 4; i++) w.Push((ushort)(65534 + i), P(i));
        for (int i = 0; i < 4; i++) { Assert.Equal(JitterBuffer.Step.Play, w.Next(out var x)); Assert.Equal(i, (int)x[0]); }
    }

    [Test]
    public static void MicMeter_ColorsAndPrefs()
    {
        var bottom = MicMeter.SegmentColor(0, 14);
        var mid = MicMeter.SegmentColor(7, 14);
        var top = MicMeter.SegmentColor(13, 14);
        Assert.True(bottom.R > 0.9f && bottom.G > 0.8f && bottom.B < 0.3f, "em baixo amarelo");
        Assert.True(mid.R > 0.9f && mid.G is > 0.45f and < 0.7f, "a meio laranja");
        Assert.True(top.R > 0.9f && top.G < 0.25f, "em cima vermelho");

        var p = new AudioPrefs { MicGain = 100, NoiseGate = -1, VoiceVolume = float.NaN, Mode = (MicMode)9, TalkKey = 0, InputDevice = null };
        p.Sanitize();
        Assert.Equal(8f, p.MicGain);
        Assert.Equal(0f, p.NoiseGate);
        Assert.Equal(1f, p.VoiceVolume);
        Assert.Equal(MicMode.AlwaysOn, p.Mode, "predefinição: Sempre ligado");
        Assert.Equal((long)Key.V, p.TalkKey, "tecla predefinida V");
        Assert.Equal("", p.InputDevice);
    }

    [Test]
    public static void RecordingLibrary_WavAndSpecies()
    {
        var lib = new RecordingLibrary();
        lib.Add(7, Moo(1));
        var e = lib.Get(7);
        Assert.Near(1f, e.Seconds, 0.05f);
        Assert.Equal(e.Samples.Length * 2, e.Stream.Data.Length, "16 bits por amostra");
        Assert.Equal(VoiceFormat.SampleRate, e.Stream.MixRate);
        var room = new RoomInfo { Members = { new MemberInfo { Id = 7, SpeciesId = "vaca" }, new MemberInfo { Id = 8, SpeciesId = "lobo" } } };
        Assert.Equal(e, lib.ForSpecies(room, "vaca"), "NPCs da vaca usam a gravação de quem é vaca");
        Assert.Equal(null, lib.ForSpecies(room, "lobo"), "sem gravação");
        lib.Remove(7);
        Assert.Equal(null, lib.Get(7));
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
    public static async Task Net_RecordingsVoiceAndChallenge()
    {
        var server = new GameServer { ServerName = "Teste" };
        Root.AddChild(server);
        Assert.Equal(null, server.Start(47853, discovery: false));
        var clients = new GameClient[3];
        var recs = new Dictionary<int, HashSet<int>>();
        var voices = new Dictionary<int, int>();
        string lastError = "";
        try
        {
            for (int i = 0; i < 3; i++)
            {
                var c = clients[i] = new GameClient();
                Root.AddChild(c);
                int idx = i;
                recs[idx] = new HashSet<int>();
                voices[idx] = 0;
                c.RecordingReceived += (id, sec, frames) => recs[idx].Add(id);
                c.RecordingRemoved += id => recs[idx].Remove(id);
                c.VoiceReceived += (_, _, _) => voices[idx]++;
                c.ErrorReceived += e => lastError = e;
                c.Connect("127.0.0.1", server.Port, $"V{i}");
            }
            await Until(() => clients.All(c => c.Status == ClientStatus.Online), "ligados");
            var (host, b, c2) = (clients[0], clients[1], clients[2]);
            var s = MatchSettings.Defaults(); s.RoomName = "Som"; s.ChallengeResponseSec = 6;
            host.CreateRoom(s, true);
            await Until(() => host.Room != null, "sala");
            b.JoinRoom(host.Room.Code); c2.JoinRoom(host.Room.Code);
            await Until(() => clients.All(x => x.Room?.Members.Count == 3), "todos na sala");

            // Gravações: falta gravar → não começa; depois de gravarem, todos recebem as 3.
            host.StartMatch();
            await Until(() => lastError.StartsWith("Falta gravar"), "início recusado sem gravações");
            foreach (var x in clients) x.UploadRecording(Moo(1.2f));
            await Until(() => recs.Values.All(r => r.Count == 3), "todos recebem as gravações");
            await Until(() => host.Room.Members.All(m => m.HasRecording), "estado das gravações sincronizado");

            // Voz no lobby: todos ouvem.
            var enc = new VoiceEncoder();
            var loud = RecordingTools.ToFrames(SyntheticSound.Moo(3f));
            for (int i = 0; i < 10; i++) { b.SendVoice((ushort)i, enc.Encode(loud[10 + i])); await Frames(1); }
            await Until(() => voices[0] >= 8 && voices[2] >= 8, "voz do lobby chega aos outros");
            Assert.Equal(0, voices[1], "não recebe a própria voz");

            // Partida: proximidade.
            host.StartMatch();
            await Until(() => clients.All(x => x.Room.Phase == RoomPhase.Playing), "partida");
            var room = server.Rooms.Find(host.Room.Code);
            float r = room.Settings.ProximityRadius;
            Place(room, host.PlayerId, 0, 0);
            Place(room, b.PlayerId, r * 0.3f, 0);
            Place(room, c2.PlayerId, -r * 2f, 0);
            voices[0] = voices[2] = 0;
            for (int i = 0; i < 10; i++) { b.SendVoice((ushort)(100 + i), enc.Encode(loud[20 + i])); await Frames(1); }
            await Until(() => voices[0] >= 8, "o Caçador perto ouve");
            await Frames(10);
            Assert.Equal(0, voices[2], "quem está longe não recebe nada");

            // Desafio: o Animal faz barulho e cumpre; o outro não e fica destacado para o Caçador.
            bool? bResult = null, cResult = null;
            b.ChallengeFinished += ok => bResult = ok;
            c2.ChallengeFinished += ok => cResult = ok;
            Assert.Equal(2, room.Audio.StartChallengeNow(server.Now));
            await Until(() => b.Challenge != null && c2.Challenge != null, "aviso de desafio");
            Assert.True(host.Challenge == null, "o Caçador não recebe desafios");
            int frames = (int)(b.Challenge.Required / VoiceFormat.FrameSeconds) + 15;
            for (int i = 0; i < frames; i++) { b.SendVoice((ushort)(200 + i), enc.Encode(loud[5 + i % 120])); await Frames(1); }
            await Until(() => bResult != null, "resultado do Bruno");
            Assert.True(bResult == true, "cumpriu o desafio");
            await Until(() => cResult != null, "resultado da Carla", 900);
            Assert.True(cResult == false, "falhou (calada)");
            await Until(() => host.IsHighlighted(c2.PlayerId), "Caçador vê o destaque");
            Assert.False(host.IsHighlighted(b.PlayerId));
            Assert.Equal(0, b.Highlights.Count, "Animais não recebem destaques");

            // Sair apaga a gravação nos outros.
            c2.LeaveRoom();
            await Until(() => !recs[0].Contains(c2.PlayerId), "gravação apagada ao sair");
        }
        finally
        {
            foreach (var c in clients) { c?.Disconnect(); c?.QueueFree(); }
            server.Stop();
            server.QueueFree();
        }
    }
}
