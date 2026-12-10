using System;
using System.Collections.Generic;
using Godot;
using QuemMuge.Shared.Audio;

namespace QuemMuge.Client.Audio;

/// <summary>
/// Ordena os blocos de voz de uma pessoa pela sequência e decide o que tocar a seguir:
/// espera ~60 ms antes de começar (absorve variações da rede), disfarça pacotes perdidos e
/// volta a esperar se a voz parar. Sem dependências do Godot (testável diretamente).
/// </summary>
public sealed class JitterBuffer
{
    public const int StartFrames = 3;
    public const int MaxBuffered = 25;     // 0,5 s; mais do que isto descarta o atraso
    public const int MaxConcealed = 5;

    private readonly SortedDictionary<int, byte[]> _frames = new();
    private ushort _next;
    private bool _playing;
    private bool _hasBase;
    private int _concealed;

    public int Buffered => _frames.Count;
    public bool Playing => _playing;

    private int Rel(ushort seq) => (short)(seq - _next);

    public void Push(ushort seq, byte[] packet)
    {
        if (!_hasBase) { _next = seq; _hasBase = true; }
        int rel = Rel(seq);
        if (rel < 0) return; // atrasado demais: já passou
        _frames[rel] = packet;
        if (_frames.Count > MaxBuffered) Resync();
    }

    private void Resync()
    {
        // Salta para os blocos mais recentes (evita acumular atraso).
        var keys = new List<int>(_frames.Keys);
        int skip = keys[^StartFrames];
        Advance(skip);
    }

    private void Advance(int by)
    {
        if (by <= 0) return;
        var moved = new SortedDictionary<int, byte[]>();
        foreach (var (k, v) in _frames) if (k - by >= 0) moved[k - by] = v;
        _frames.Clear();
        foreach (var (k, v) in moved) _frames[k] = v;
        _next = (ushort)(_next + by);
    }

    public enum Step { Wait, Play, Conceal }

    /// <summary>O que fazer para os próximos 20 ms. Em Play, <paramref name="packet"/> é o bloco a descodificar.</summary>
    public Step Next(out byte[] packet)
    {
        packet = null;
        if (!_playing)
        {
            if (_frames.Count < StartFrames) return Step.Wait;
            _playing = true;
            // Começa no primeiro bloco disponível.
            foreach (var k in _frames.Keys) { Advance(k); break; }
        }
        if (_frames.Remove(0, out packet))
        {
            Advance(1);
            _concealed = 0;
            return Step.Play;
        }
        if (_frames.Count > 0 && _concealed < MaxConcealed)
        {
            _concealed++;
            Advance(1);
            return Step.Conceal;
        }
        if (_frames.Count > 0) { foreach (var k in _frames.Keys) { Advance(k); break; } _concealed = 0; return Next(out packet); }
        _playing = false; // a pessoa parou de falar: volta a acumular
        return Step.Wait;
    }
}

/// <summary>Voz de um jogador a tocar num AudioStreamGenerator (2D no lobby, 3D na partida).</summary>
public sealed class VoiceStream
{
    public int SpeakerId { get; }
    public double LastPacketAt { get; private set; }
    public Node Anchor { get; private set; }
    public float Level { get; private set; }
    /// <summary>Volume individual deste jogador (definição pessoal de quem ouve).</summary>
    public float Gain { get; set; } = 1f;

    private readonly JitterBuffer _jitter = new();
    private readonly VoiceDecoder _decoder = new();
    private Node _player;
    private AudioStreamGeneratorPlayback _playback;
    private readonly Vector2[] _buf = new Vector2[VoiceFormat.FrameSamples];

    public VoiceStream(int speakerId) => SpeakerId = speakerId;

    public void Push(ushort seq, byte[] packet, double now)
    {
        LastPacketAt = now;
        _jitter.Push(seq, packet);
    }

    /// <summary>Muda onde a voz "está" (null = 2D, sem posição).</summary>
    public void SetAnchor(Node anchor, Node fallbackParent, float maxDistance)
    {
        if (_player != null && GodotObject.IsInstanceValid(_player) && Anchor == anchor) return;
        Free();
        Anchor = anchor;
        var gen = new AudioStreamGenerator { MixRate = VoiceFormat.SampleRate, BufferLength = 0.25f };
        if (anchor is Node3D a3)
        {
            var p = new AudioStreamPlayer3D
            {
                Stream = gen, Bus = AudioBuses.Voice, MaxDistance = maxDistance, UnitSize = 6f,
                AttenuationModel = AudioStreamPlayer3D.AttenuationModelEnum.InverseDistance,
                Position = new Vector3(0, 1.2f, 0), Name = $"Voz{SpeakerId}",
            };
            a3.AddChild(p);
            p.Play();
            _player = p;
            _playback = (AudioStreamGeneratorPlayback)p.GetStreamPlayback();
        }
        else
        {
            var p = new AudioStreamPlayer { Stream = gen, Bus = AudioBuses.Voice, Name = $"Voz{SpeakerId}" };
            fallbackParent.AddChild(p);
            p.Play();
            _player = p;
            _playback = (AudioStreamGeneratorPlayback)p.GetStreamPlayback();
        }
    }

    /// <summary>Mantém o gerador alimentado (chamado em cada frame).</summary>
    public void Pump()
    {
        if (_playback == null || _player == null || !GodotObject.IsInstanceValid(_player)) return;
        float levelSum = 0; int levelN = 0;
        while (_playback.GetFramesAvailable() >= VoiceFormat.FrameSamples)
        {
            var step = _jitter.Next(out var packet);
            if (step == JitterBuffer.Step.Wait) break;
            float[] pcm = step == JitterBuffer.Step.Play ? _decoder.Decode(packet) ?? _decoder.Conceal() : _decoder.Conceal();
            for (int i = 0; i < pcm.Length; i++) { float x = Math.Clamp(pcm[i] * Gain, -1f, 1f); _buf[i] = new Vector2(x, x); }
            _playback.PushBuffer(_buf);
            levelSum += AudioLevel.Rms(pcm); levelN++;
        }
        Level = levelN > 0 ? levelSum / levelN : Level * 0.9f;
    }

    public void Free()
    {
        if (_player != null && GodotObject.IsInstanceValid(_player)) _player.QueueFree();
        _player = null;
        _playback = null;
    }
}
