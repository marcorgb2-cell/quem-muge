using System;
using System.Collections.Generic;
using Concentus;
using Concentus.Enums;

namespace QuemMuge.Shared.Audio;

/// <summary>Formato único de áudio de voz do jogo: 48 kHz, mono, blocos de 20 ms em Opus.</summary>
public static class VoiceFormat
{
    public const int SampleRate = 48000;
    public const int FrameSamples = 960;              // 20 ms
    public const float FrameSeconds = FrameSamples / (float)SampleRate;
    public const int MaxPacketBytes = 400;            // bem acima dos ~60 bytes a 24 kbps
    public const int Bitrate = 24000;
}

/// <summary>Comprime blocos de 20 ms em Opus (Concentus, C# puro).</summary>
public sealed class VoiceEncoder
{
    private readonly IOpusEncoder _enc;
    private readonly byte[] _out = new byte[VoiceFormat.MaxPacketBytes];

    public VoiceEncoder()
    {
        _enc = OpusCodecFactory.CreateEncoder(VoiceFormat.SampleRate, 1, OpusApplication.OPUS_APPLICATION_VOIP);
        _enc.Bitrate = VoiceFormat.Bitrate;
        _enc.Complexity = 5;
        _enc.UseInbandFEC = true;
        _enc.PacketLossPercent = 5;
        _enc.SignalType = OpusSignal.OPUS_SIGNAL_AUTO;
    }

    /// <summary>Comprime exatamente <see cref="VoiceFormat.FrameSamples"/> amostras (−1..1).</summary>
    public byte[] Encode(ReadOnlySpan<float> frame)
    {
        if (frame.Length != VoiceFormat.FrameSamples) throw new ArgumentException("bloco com tamanho errado");
        int n = _enc.Encode(frame, VoiceFormat.FrameSamples, _out, _out.Length);
        return _out.AsSpan(0, n).ToArray();
    }
}

/// <summary>Descomprime pacotes Opus (um descodificador por pessoa que fala).</summary>
public sealed class VoiceDecoder
{
    private readonly IOpusDecoder _dec = OpusCodecFactory.CreateDecoder(VoiceFormat.SampleRate, 1);

    /// <summary>Devolve as amostras do bloco; null se o pacote for inválido (ignorado, sem rebentar).</summary>
    public float[] Decode(byte[] packet)
    {
        if (packet == null || packet.Length == 0 || packet.Length > VoiceFormat.MaxPacketBytes) return null;
        var pcm = new float[VoiceFormat.FrameSamples];
        try
        {
            int n = _dec.Decode(packet, pcm, VoiceFormat.FrameSamples, false);
            return n == VoiceFormat.FrameSamples ? pcm : null;
        }
        catch (Exception) { return null; } // pacote corrompido ou malicioso
    }

    /// <summary>Gera 20 ms de "continuação" quando um pacote se perde (evita estalos).</summary>
    public float[] Conceal()
    {
        var pcm = new float[VoiceFormat.FrameSamples];
        try { _dec.Decode(ReadOnlySpan<byte>.Empty, pcm, VoiceFormat.FrameSamples, false); }
        catch (Exception) { Array.Clear(pcm); }
        return pcm;
    }
}

/// <summary>Medições de nível de som (usadas pelo medidor, pelos desafios e pela pontuação).</summary>
public static class AudioLevel
{
    /// <summary>Valor eficaz (RMS) das amostras, 0–1.</summary>
    public static float Rms(ReadOnlySpan<float> s)
    {
        if (s.Length == 0) return 0;
        double sum = 0;
        foreach (float v in s) sum += v * v;
        return (float)Math.Sqrt(sum / s.Length);
    }

    public static float Peak(ReadOnlySpan<float> s)
    {
        float p = 0;
        foreach (float v in s) p = Math.Max(p, Math.Abs(v));
        return p;
    }

    /// <summary>Converte RMS para uma escala 0–1 "como se ouve" (−60 dB → 0, 0 dB → 1), boa para medidores.</summary>
    public static float ToMeter(float rms)
    {
        if (rms <= 1e-6f) return 0;
        float db = 20f * MathF.Log10(rms);
        return Math.Clamp((db + 60f) / 60f, 0f, 1f);
    }
}

/// <summary>Ferramentas para a gravação do som do animal.</summary>
public static class RecordingTools
{
    public const float MinSeconds = 0.5f;
    public const float MaxSeconds = 4f;
    public const int MaxFrames = (int)(MaxSeconds / VoiceFormat.FrameSeconds) + 1;

    /// <summary>
    /// Remove silêncio no início e no fim (blocos abaixo do limiar). Devolve os índices
    /// [primeiro, último] dos blocos com som, ou (−1, −1) se for tudo silêncio.
    /// </summary>
    public static (int first, int last) SoundSpan(IReadOnlyList<float[]> frames, float threshold)
    {
        int first = -1, last = -1;
        for (int i = 0; i < frames.Count; i++)
            if (AudioLevel.Rms(frames[i]) >= threshold) { if (first < 0) first = i; last = i; }
        return (first, last);
    }

    public static float DurationSeconds(int frameCount) => frameCount * VoiceFormat.FrameSeconds;

    /// <summary>Divide amostras contínuas em blocos de 20 ms (o resto incompleto fica de fora).</summary>
    public static List<float[]> ToFrames(ReadOnlySpan<float> samples)
    {
        var list = new List<float[]>();
        for (int i = 0; i + VoiceFormat.FrameSamples <= samples.Length; i += VoiceFormat.FrameSamples)
            list.Add(samples.Slice(i, VoiceFormat.FrameSamples).ToArray());
        return list;
    }
}
