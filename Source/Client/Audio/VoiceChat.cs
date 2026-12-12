using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using QuemMuge.Client.Net;
using QuemMuge.Shared.Audio;

namespace QuemMuge.Client.Audio;

/// <summary>
/// Voz do jogo, do lado do cliente: lê o microfone, decide quando transmitir (Sempre ligado,
/// Pressionar para falar, ou obrigatoriamente durante um desafio de som), grava o som do
/// animal, toca a voz dos outros (em 3D na partida) e guarda as gravações recebidas.
/// </summary>
public partial class VoiceChat : Node
{
    public GameClient Client { get; set; }
    public AudioPrefs Prefs { get; private set; } = new();
    public RecordingLibrary Recordings { get; } = new();

    /// <summary>Nível do microfone para o medidor (0–1, escala em dB, com queda suave).</summary>
    public float MeterLevel { get; private set; }
    /// <summary>RMS do último bloco (depois do ganho).</summary>
    public float LastRms { get; private set; }
    /// <summary>Está a enviar voz agora.</summary>
    public bool Transmitting { get; private set; }
    /// <summary>A tecla de falar está premida (ou o modo é Sempre ligado).</summary>
    public bool WantsToTalk { get; private set; }
    /// <summary>O microfone está "aberto" (tecla premida, Sempre ligado ou desafio em curso).</summary>
    public bool MicLive => WantsToTalk || Client?.Challenge != null;
    public IMicSource Mic { get; private set; }
    public string MicError { get; private set; }
    /// <summary>Ouvir o próprio microfone (teste nas definições).</summary>
    public bool Loopback { get; set; }
    /// <summary>Diz onde está cada jogador no mundo (para a voz 3D); null = sem posição (2D).</summary>
    public Func<int, Node3D> AnchorFor { get; set; }
    public float ProximityRadius { get; set; } = 25f;
    /// <summary>Microfone forçado (automação): "", "som", "silencio" ou "alternado".</summary>
    public static string ForcedSimulation { get; set; } = "";

    /// <summary>Estatísticas (diagnóstico e automação).</summary>
    public int PacketsSent { get; private set; }
    public int PacketsReceived { get; private set; }
    public HashSet<int> SpeakersHeard { get; } = new();

    public bool Recording => _recordFrames != null;
    public float RecordingSeconds => (_recordFrames?.Count ?? 0) * VoiceFormat.FrameSeconds;
    public event Action<string> RecordingFinished; // erro (pt-PT) ou null

    private readonly List<float> _incoming = new();
    private readonly float[] _frame = new float[VoiceFormat.FrameSamples];
    private readonly VoiceEncoder _encoder = new();
    private readonly VoiceEncoder _loopEncoder = new();
    private ushort _seq;
    private float _hangover;
    private List<float[]> _recordFrames;
    private readonly Dictionary<int, VoiceStream> _streams = new();
    private VoiceStream _loopStream;
    private ushort _loopSeq;
    private Node _voices2D;

    public const float GateHangoverSec = 0.35f;

    public override void _Ready()
    {
        AudioBuses.Ensure();
        _voices2D = new Node { Name = "Vozes2D" };
        AddChild(_voices2D);
        if (Client != null)
        {
            Client.VoiceReceived += OnVoice;
            Client.RecordingReceived += (id, _, frames) => Recordings.Add(id, frames);
            Client.RecordingRemoved += id => Recordings.Remove(id);
            Client.RoomLeft += _ => { Recordings.Clear(); ClearStreams(); };
        }
    }

    public void ApplyPrefs(AudioPrefs prefs)
    {
        Prefs = prefs;
        prefs.Sanitize();
        AudioBuses.ApplyVolumes(prefs);
        InputSetup.SetTalkKey((Key)prefs.TalkKey);
        // Só reinicia quando o microfone ESCOLHIDO muda (não em cada mexida de um slider). Comparar com
        // AudioServer.InputDevice reiniciava sem parar quando o escolhido não existe neste PC.
        if (Mic != null && Mic.IsReal && DeviceOrDefault(prefs.InputDevice) != _micChoice) RestartMic();
    }

    private string _micChoice = "";
    /// <summary>Microfones que o jogo não consegue usar neste PC (até serem escolhidos outra vez nas definições).</summary>
    private readonly HashSet<string> _badMics = new();

    /// <summary>Escolhido nas definições: volta a experimentar esse microfone, mesmo que antes tenha falhado.</summary>
    public void ForgetBadMic(string device) => _badMics.Remove(DeviceOrDefault(device));

    public static string MicName(string device) => device == "Default" ? "predefinido do Windows" : $"«{device}»";

    public static string ChannelsMessage(string device) =>
        $"O microfone {MicName(device)} não funciona no jogo: tem mais de 2 canais de som. Escolhe outro microfone " +
        "aqui, ou no Windows: Painel de controlo → Som → Gravação → esse microfone → Propriedades → Avançadas → " +
        "escolhe um formato de \"2 canais\" e volta a escolhê-lo aqui.";

    /// <summary>O motor não aceita este microfone: desliga-o já (senão o erro repete-se sem parar e o jogo bloqueia).</summary>
    private void BlockMic()
    {
        _badMics.Add(_micChoice);
        Mic?.Stop();
        Mic = new BlockedMicSource(_micChoice, ChannelsMessage(_micChoice));
        MicError = Mic.Start(this);
        _incoming.Clear();
        MeterLevel = 0;
        Transmitting = false;
        GD.PrintErr("[microfone] desligado: " + MicError);
    }

    private static string DeviceOrDefault(string d) => string.IsNullOrEmpty(d) ? "Default" : d;

    // ---------- Microfone ----------

    /// <summary>Liga o microfone (real, ou simulado se pedido na automação).</summary>
    public void EnsureMic()
    {
        if (Mic != null) return;
        if (ForcedSimulation != "")
        {
            var p = ForcedSimulation switch
            {
                "silencio" => SimulatedMicSource.Pattern.Silence,
                "alternado" => SimulatedMicSource.Pattern.Alternate,
                _ => SimulatedMicSource.Pattern.Sound,
            };
            Mic = new SimulatedMicSource(p);
        }
        else
        {
            _micChoice = DeviceOrDefault(Prefs.InputDevice);
            if (_badMics.Contains(_micChoice))
            {
                Mic = new BlockedMicSource(_micChoice, ChannelsMessage(_micChoice));
                MicError = Mic.Start(this);
                return;
            }
            MicGuard.TakeChannelErrors(); // esquece erros de um microfone anterior
            ulong t0 = Time.GetTicksMsec();
            var list = GodotMicSource.Devices();
            GD.Print($"[microfone] dispositivos ({Time.GetTicksMsec() - t0} ms): {string.Join(" | ", list)}");
            string dev = list.Contains(_micChoice) ? _micChoice : "Default";
            if (dev != _micChoice) GD.Print($"[microfone] '{_micChoice}' não existe neste PC; uso o predefinido do Windows.");
            if (AudioServer.InputDevice != dev)
            {
                t0 = Time.GetTicksMsec();
                GD.Print($"[microfone] a mudar para {dev}…");
                AudioServer.InputDevice = dev;
                GD.Print($"[microfone] mudado ({Time.GetTicksMsec() - t0} ms)");
            }
            Mic = new GodotMicSource();
        }
        ulong t1 = Time.GetTicksMsec();
        if (Mic.IsReal) GD.Print("[microfone] a ligar…");
        MicError = Mic.Start(this);
        if (Mic.IsReal) GD.Print($"[microfone] ligado: {AudioServer.InputDevice} ({Time.GetTicksMsec() - t1} ms)");
        if (MicError != null) GD.PrintErr("[voz] " + MicError);
        _incoming.Clear();
    }

    public void ReleaseMic()
    {
        Mic?.Stop();
        Mic = null;
        _incoming.Clear();
        MeterLevel = 0;
        Transmitting = false;
    }

    public void RestartMic()
    {
        bool had = Mic != null;
        ReleaseMic();
        if (had) EnsureMic();
    }

    // ---------- Gravação do som do animal ----------

    public void StartRecording()
    {
        EnsureMic();
        _recordFrames = new List<float[]>();
    }

    /// <summary>Termina a gravação, corta o silêncio, comprime e envia ao servidor.</summary>
    public void StopRecording(float threshold)
    {
        var frames = _recordFrames;
        _recordFrames = null;
        if (frames == null) return;
        var (first, last) = RecordingTools.SoundSpan(frames, threshold);
        string error = null;
        if (Mic is BlockedMicSource) error = MicError;
        else if (first < 0) error = "Não se ouviu nada. Fala mais alto ou aumenta o ganho do microfone nas definições.";
        else if (RecordingTools.DurationSeconds(last - first + 1) < RecordingTools.MinSeconds)
            error = $"Demasiado curto: o som tem de durar pelo menos {RecordingTools.MinSeconds:0.0} s.";
        else
        {
            var enc = new VoiceEncoder(); // codificador novo: a gravação é independente da voz
            var packets = frames.GetRange(first, last - first + 1).Select(f => enc.Encode(f)).ToList();
            Client?.UploadRecording(packets);
        }
        RecordingFinished?.Invoke(error);
    }

    public void CancelRecording() => _recordFrames = null;

    // ---------- Ciclo ----------

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        bool inRoom = Client != null && Client.Status == ClientStatus.Online && Client.Room != null;
        bool challenge = Client?.Challenge != null;
        WantsToTalk = Prefs.Mode == MicMode.AlwaysOn || Input.IsActionPressed(InputSetup.Talk);
        if (MicGuard.TakeChannelErrors() >= 3 && Mic is GodotMicSource) BlockMic(); // com o microfone mau são centenas por frame

        if (Mic != null)
        {
            Mic.Read(_incoming);
            int consumed = 0;
            bool sentAny = false;
            while (_incoming.Count - consumed >= VoiceFormat.FrameSamples)
            {
                for (int i = 0; i < VoiceFormat.FrameSamples; i++)
                    _frame[i] = Math.Clamp(_incoming[consumed + i] * Prefs.MicGain, -1f, 1f);
                consumed += VoiceFormat.FrameSamples;
                sentAny |= HandleFrame(inRoom, challenge);
            }
            if (consumed > 0) _incoming.RemoveRange(0, consumed);
            if (_incoming.Count > VoiceFormat.SampleRate) _incoming.Clear(); // atraso acumulado (ex.: janela parada)
            Transmitting = sentAny || (Transmitting && _hangover > 0);
            MeterLevel = Math.Max(AudioLevel.ToMeter(LastRms), MeterLevel - dt * 1.6f);
        }

        // Vozes recebidas.
        double now = Time.GetTicksMsec() / 1000.0;
        foreach (var s in _streams.Values.ToList())
        {
            if (now - s.LastPacketAt > 5) { s.Free(); _streams.Remove(s.SpeakerId); continue; }
            s.SetAnchor(AnchorFor?.Invoke(s.SpeakerId), _voices2D, ProximityRadius * 1.2f);
            s.Gain = Prefs.VolumeFor(Client?.Room?.Members.FirstOrDefault(m => m.Id == s.SpeakerId)?.Name);
            s.Pump();
        }
        if (_loopStream != null) { _loopStream.SetAnchor(null, _voices2D, 1); _loopStream.Pump(); }
    }

    /// <summary>Trata um bloco de 20 ms. Devolve true se foi enviado.</summary>
    private bool HandleFrame(bool inRoom, bool challenge)
    {
        LastRms = AudioLevel.Rms(_frame);
        _recordFrames?.Add((float[])_frame.Clone());
        if (_recordFrames != null && RecordingSeconds >= RecordingTools.MaxSeconds) StopRecording(RecordingThreshold);

        if (LastRms >= Prefs.NoiseGate) _hangover = GateHangoverSec;
        else _hangover = Math.Max(0, _hangover - VoiceFormat.FrameSeconds);

        // Durante um desafio o microfone abre sempre: Pressionar para falar não o evita.
        // (durante o desafio envia mesmo abaixo do corte de ruído: quem decide se chega é o servidor)
        bool open = (challenge || (WantsToTalk && _hangover > 0)) && _recordFrames == null;
        if (Loopback && _hangover > 0)
        {
            _loopStream ??= new VoiceStream(-1);
            _loopStream.Push(_loopSeq++, _loopEncoder.Encode(_frame), Time.GetTicksMsec() / 1000.0);
        }
        if (!open || !inRoom) return false;
        Client.SendVoice(_seq++, _encoder.Encode(_frame));
        PacketsSent++;
        return true;
    }

    /// <summary>Limiar para cortar o silêncio da gravação (o mesmo critério do servidor).</summary>
    public float RecordingThreshold { get; set; } = 0.03f;

    private void OnVoice(int speaker, ushort seq, byte[] packet)
    {
        PacketsReceived++;
        SpeakersHeard.Add(speaker);
        if (!_streams.TryGetValue(speaker, out var s)) _streams[speaker] = s = new VoiceStream(speaker);
        s.Push(seq, packet, Time.GetTicksMsec() / 1000.0);
    }

    /// <summary>Nível de voz de um jogador (para indicar quem está a falar).</summary>
    public float SpeakerLevel(int id) => _streams.TryGetValue(id, out var s) ? s.Level : 0;

    public void ClearStreams()
    {
        foreach (var s in _streams.Values) s.Free();
        _streams.Clear();
        _loopStream?.Free();
        _loopStream = null;
    }

    public void StopLoopback()
    {
        Loopback = false;
        _loopStream?.Free();
        _loopStream = null;
    }
}
