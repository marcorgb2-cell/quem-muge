using System;
using System.Collections.Generic;

namespace QuemMuge.Shared.Audio;

/// <summary>
/// Sons gerados por código (48 kHz, mono). Servem para os testes automáticos e para o
/// "microfone simulado" quando não há microfone (nunca substituem o microfone real no jogo).
/// </summary>
public static class SyntheticSound
{
    /// <summary>Um "mugido" artificial: tom grave com harmónicos e um deslize de frequência.</summary>
    public static float[] Moo(float seconds, float amplitude = 0.35f, float baseHz = 140f)
    {
        int n = (int)(seconds * VoiceFormat.SampleRate);
        var s = new float[n];
        double phase = 0;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)n;
            float hz = baseHz * (1f + 0.25f * MathF.Sin(MathF.PI * t));
            phase += 2 * Math.PI * hz / VoiceFormat.SampleRate;
            float env = MathF.Min(1f, MathF.Min(t * 12f, (1f - t) * 8f));
            float v = (float)(Math.Sin(phase) * 0.6 + Math.Sin(phase * 2) * 0.25 + Math.Sin(phase * 3) * 0.15);
            s[i] = v * amplitude * env;
        }
        return s;
    }

    public static float[] Silence(float seconds) => new float[(int)(seconds * VoiceFormat.SampleRate)];

    /// <summary>Junta partes de som seguidas.</summary>
    public static float[] Concat(params float[][] parts)
    {
        int total = 0;
        foreach (var p in parts) total += p.Length;
        var r = new float[total];
        int o = 0;
        foreach (var p in parts) { Array.Copy(p, 0, r, o, p.Length); o += p.Length; }
        return r;
    }

    /// <summary>Codifica amostras em blocos Opus (como faz a gravação do jogo).</summary>
    public static List<byte[]> EncodeFrames(float[] samples)
    {
        var enc = new VoiceEncoder();
        var list = new List<byte[]>();
        foreach (var f in RecordingTools.ToFrames(samples)) list.Add(enc.Encode(f));
        return list;
    }
}
