using System;
using System.Collections.Generic;
using System.Linq;
using QuemMuge.Shared;
using QuemMuge.Shared.Audio;
using QuemMuge.Shared.Net;

namespace QuemMuge.Server;

/// <summary>Gravação do som do animal de um jogador (só em memória; apagada quando sai).</summary>
public sealed class StoredRecording
{
    public List<byte[]> Frames { get; init; }
    public float Seconds { get; init; }
}

/// <summary>Desafio de som em curso para um Animal.</summary>
public sealed class Challenge
{
    public int Id;
    public float Required;
    public double Deadline;
    public float Progress;
    public float LastSentProgress;
}

/// <summary>Mensagem a enviar: para um jogador (id) ou para todos os membros ligados da sala (0).</summary>
public readonly record struct Outgoing(int To, PacketWriter Packet, bool Reliable);

/// <summary>
/// Áudio de uma sala, com autoridade do servidor: gravações, encaminhamento da voz por
/// proximidade, medição do volume real (o servidor descodifica a voz, por isso um cliente
/// alterado não consegue mentir sobre o volume) e desafios de som.
/// </summary>
public sealed class RoomAudio
{
    private readonly Room _room;
    private readonly Dictionary<int, StoredRecording> _recordings = new();
    private readonly Dictionary<int, VoiceDecoder> _decoders = new();
    private readonly Dictionary<int, int> _spectating = new();
    private readonly Dictionary<int, Challenge> _challenges = new();
    private readonly Dictionary<int, double> _highlightUntil = new();
    private double _nextChallengeAt = double.MaxValue;
    private int _challengeCounter;
    private string _lastHighlightKey = "";
    private int _matchSeen;
    private bool _wasPlaying;
    private readonly Dictionary<int, (int count, double windowStart)> _voiceRate = new();

    /// <summary>Máximo de blocos de voz por segundo e por jogador (50 normais + folga para rajadas).</summary>
    public const int MaxVoicePacketsPerSecond = 75;

    public List<Outgoing> Outbox { get; } = new();
    public IReadOnlyDictionary<int, StoredRecording> Recordings => _recordings;
    public IReadOnlyDictionary<int, Challenge> Challenges => _challenges;
    /// <summary>Último nível de voz (RMS) medido de cada jogador e quando.</summary>
    public Dictionary<int, (float rms, double at)> LastLevel { get; } = new();
    /// <summary>Cada bloco de voz medido (para a pontuação).</summary>
    public event Action<int, float, double> LevelMeasured;

    public RoomAudio(Room room) => _room = room;

    /// <summary>Limiar para recortar o silêncio das gravações.</summary>
    private float Threshold => _room.Settings.MinSoundIntensity;

    // ---------- Gravações ----------

    public string Upload(int playerId, List<byte[]> frames)
    {
        if (_room.Get(playerId) == null) return "Não estás nesta sala.";
        if (frames == null || frames.Count == 0) return "Gravação vazia.";
        if (frames.Count > RecordingTools.MaxFrames) return $"A gravação pode ter no máximo {RecordingTools.MaxSeconds:0} s.";
        // O servidor mede a duração real: descodifica e corta o silêncio do início e do fim.
        var dec = new VoiceDecoder();
        var pcm = new List<float[]>(frames.Count);
        foreach (var f in frames)
        {
            var p = dec.Decode(f);
            if (p == null) return "Gravação inválida.";
            pcm.Add(p);
        }
        var (first, last) = RecordingTools.SoundSpan(pcm, Threshold);
        if (first < 0) return "A gravação está em silêncio. Fala mais alto ou aumenta a sensibilidade do microfone.";
        int count = last - first + 1;
        float seconds = RecordingTools.DurationSeconds(count);
        if (seconds < RecordingTools.MinSeconds) return $"A gravação é demasiado curta (mínimo {RecordingTools.MinSeconds:0.0} s de som).";
        var rec = new StoredRecording { Frames = frames.GetRange(first, count), Seconds = seconds };
        _recordings[playerId] = rec;
        Outbox.Add(new Outgoing(0, RecordingPacket(playerId, rec), true));
        return null;
    }

    private static PacketWriter RecordingPacket(int playerId, StoredRecording rec) =>
        new PacketWriter(Msg.Recording).Int(playerId).Float(rec.Seconds).Frames(rec.Frames);

    /// <summary>Quem entra recebe as gravações que já existem.</summary>
    public void OnJoined(int playerId)
    {
        foreach (var (id, rec) in _recordings) Outbox.Add(new Outgoing(playerId, RecordingPacket(id, rec), true));
    }

    public void OnLeft(int playerId)
    {
        _decoders.Remove(playerId);
        _voiceRate.Remove(playerId);
        _spectating.Remove(playerId);
        _challenges.Remove(playerId);
        _highlightUntil.Remove(playerId);
        LastLevel.Remove(playerId);
        if (_recordings.Remove(playerId)) // apagada: deixa de ser precisa
            Outbox.Add(new Outgoing(0, new PacketWriter(Msg.RecordingRemoved).Int(playerId), true));
    }

    /// <summary>Animais desta lista sem gravação (para impedir o início da partida).</summary>
    public List<string> MissingRecordings(IEnumerable<RoomMember> animals) =>
        animals.Where(a => !_recordings.ContainsKey(a.Id)).Select(a => a.Info.Name).ToList();

    // ---------- Voz ----------

    public void SetSpectateTarget(int playerId, int targetId) => _spectating[playerId] = targetId;

    /// <summary>
    /// Recebe um bloco de voz: mede o volume, conta para o desafio e encaminha só a quem está
    /// dentro do raio de proximidade. Devolve o RMS medido (−1 se o pacote foi rejeitado).
    /// </summary>
    public float OnVoice(int speakerId, ushort seq, byte[] packet, double now)
    {
        var speaker = _room.Get(speakerId);
        if (speaker == null || speaker.DisconnectedAt != null) return -1;
        // Limite contra inundação (um cliente alterado não consegue sobrecarregar o servidor).
        var (cnt, start) = _voiceRate.GetValueOrDefault(speakerId, (0, now));
        if (now - start >= 1.0) { cnt = 0; start = now; }
        if (++cnt > MaxVoicePacketsPerSecond) { _voiceRate[speakerId] = (cnt, start); return -1; }
        _voiceRate[speakerId] = (cnt, start);
        if (!_decoders.TryGetValue(speakerId, out var dec)) _decoders[speakerId] = dec = new VoiceDecoder();
        var pcm = dec.Decode(packet);
        if (pcm == null) return -1;
        float rms = AudioLevel.Rms(pcm);
        LastLevel[speakerId] = (rms, now);
        LevelMeasured?.Invoke(speakerId, rms, now);

        if (_challenges.TryGetValue(speakerId, out var ch) && rms >= Threshold)
        {
            ch.Progress += VoiceFormat.FrameSeconds;
            if (ch.Progress >= ch.Required) FinishChallenge(speakerId, ch, success: true, now);
            else if (ch.Progress - ch.LastSentProgress >= 0.2f)
            {
                ch.LastSentProgress = ch.Progress;
                Outbox.Add(new Outgoing(speakerId, new PacketWriter(Msg.ChallengeProgress).Int(ch.Id).Float(ch.Progress), false));
            }
        }

        var relay = new PacketWriter(Msg.VoiceRelay).Int(speakerId).UShort(seq).Bytes(packet);
        foreach (int listener in Listeners(speakerId))
            Outbox.Add(new Outgoing(listener, relay, false));
        return rms;
    }

    /// <summary>Quem pode ouvir este jogador agora (o servidor decide; longe = não recebe nada).</summary>
    public List<int> Listeners(int speakerId)
    {
        var others = _room.Members.Where(m => m.Id != speakerId && m.DisconnectedAt == null).ToList();
        if (_room.Phase != RoomPhase.Playing || _room.Simulation == null)
            return others.Select(m => m.Id).ToList(); // lobby: todos se ouvem

        var sim = _room.Simulation;
        bool speakerPlays = sim.Players.TryGetValue(speakerId, out var sp);
        float radius = _room.Settings.ProximityRadius;
        var result = new List<int>();
        foreach (var m in others)
        {
            bool listenerPlays = sim.Players.ContainsKey(m.Id);
            if (!speakerPlays)
            {
                // Espectadores só falam com espectadores (não ajudam os vivos).
                if (!listenerPlays) result.Add(m.Id);
                continue;
            }
            var pos = ListeningPosition(m.Id);
            if (pos != null && pos.Value.DistanceTo(sp.State.Position3) <= radius) result.Add(m.Id);
        }
        return result;
    }

    private Godot.Vector3? ListeningPosition(int memberId)
    {
        var sim = _room.Simulation;
        if (sim.Players.TryGetValue(memberId, out var p)) return p.State.Position3;
        if (_spectating.TryGetValue(memberId, out int t) && sim.Players.TryGetValue(t, out var tp)) return tp.State.Position3;
        return null;
    }

    // ---------- Desafios de som ----------

    /// <summary>Desafios desta ronda por jogador: cumpridos e falhados.</summary>
    public Dictionary<int, (int ok, int failed)> ChallengeStats { get; } = new();

    public void OnMatchStarted(double now)
    {
        _challenges.Clear();
        ChallengeStats.Clear();
        _highlightUntil.Clear();
        _nextChallengeAt = now + _room.Settings.ChallengeIntervalSec;
        _lastHighlightKey = "";
    }

    public void OnMatchEnded()
    {
        foreach (var (id, ch) in _challenges)
            Outbox.Add(new Outgoing(id, new PacketWriter(Msg.ChallengeEnd).Int(ch.Id).Bool(true), true));
        _challenges.Clear();
        _highlightUntil.Clear();
        _nextChallengeAt = double.MaxValue;
        SendHighlights(0, force: true);
    }

    /// <summary>Força um desafio já (testes / ferramentas). Devolve quantos Animais o receberam.</summary>
    public int StartChallengeNow(double now)
    {
        SyncPhase(now);
        _nextChallengeAt = now;
        int before = _challenges.Count;
        Update(now);
        return _challenges.Count - before;
    }

    /// <summary>Deteta o início e o fim das partidas.</summary>
    private void SyncPhase(double now)
    {
        bool playing = _room.Phase == RoomPhase.Playing && _room.Simulation != null;
        if (playing && _room.MatchId != _matchSeen) { _matchSeen = _room.MatchId; OnMatchStarted(now); }
        if (!playing && _wasPlaying) OnMatchEnded();
        _wasPlaying = playing;
    }

    public void Update(double now)
    {
        SyncPhase(now);
        if (_room.Phase != RoomPhase.Playing || _room.Simulation == null) return;
        var settings = _room.Settings;

        if (now >= _nextChallengeAt)
        {
            _nextChallengeAt = now + settings.ChallengeIntervalSec;
            foreach (var m in _room.Members.Where(m => m.Info.PlayingAs == Team.Animal && m.DisconnectedAt == null && _room.Simulation.Players.ContainsKey(m.Id)))
            {
                if (_challenges.ContainsKey(m.Id)) continue;
                float duration = _recordings.TryGetValue(m.Id, out var rec) ? rec.Seconds : 2f;
                // Nunca pede mais do que cabe na janela de resposta.
                float required = MathF.Min(duration, MathF.Max(0.5f, settings.ChallengeResponseSec - 1f));
                var ch = new Challenge { Id = ++_challengeCounter, Required = required, Deadline = now + settings.ChallengeResponseSec };
                _challenges[m.Id] = ch;
                Outbox.Add(new Outgoing(m.Id, new PacketWriter(Msg.ChallengeStart).Int(ch.Id).Float(required).Float(settings.ChallengeResponseSec), true));
            }
        }

        foreach (var (id, ch) in _challenges.ToList())
        {
            var m = _room.Get(id);
            if (m == null || !_room.Simulation.Players.ContainsKey(id)) { _challenges.Remove(id); continue; }
            // Desligado: fica isento (decisão aprovada) — o desafio é cancelado sem castigo.
            if (m.DisconnectedAt != null) { _challenges.Remove(id); continue; }
            if (now >= ch.Deadline) FinishChallenge(id, ch, success: false, now);
        }
        SendHighlights(now, force: false);
    }

    private void FinishChallenge(int playerId, Challenge ch, bool success, double now)
    {
        _challenges.Remove(playerId);
        var st = ChallengeStats.GetValueOrDefault(playerId);
        ChallengeStats[playerId] = success ? (st.ok + 1, st.failed) : (st.ok, st.failed + 1);
        Outbox.Add(new Outgoing(playerId, new PacketWriter(Msg.ChallengeEnd).Int(ch.Id).Bool(success), true));
        if (!success) _highlightUntil[playerId] = now + _room.Settings.FailHighlightSec;
    }

    public bool IsHighlighted(int playerId, double now) => _highlightUntil.TryGetValue(playerId, out var t) && now < t;

    /// <summary>Envia aos Caçadores (e só a eles) quem está destacado e por quanto tempo.</summary>
    private void SendHighlights(double now, bool force)
    {
        foreach (var id in _highlightUntil.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToList()) _highlightUntil.Remove(id);
        string key = string.Join(",", _highlightUntil.Keys.OrderBy(k => k));
        if (!force && key == _lastHighlightKey) return;
        _lastHighlightKey = key;
        var w = new PacketWriter(Msg.Highlights).Int(_highlightUntil.Count);
        foreach (var (id, until) in _highlightUntil) w.Int(id).Float((float)(until - now));
        foreach (var hunter in _room.Members.Where(m => m.Info.PlayingAs == Team.Hunter && m.DisconnectedAt == null))
            Outbox.Add(new Outgoing(hunter.Id, w, true));
    }
}
