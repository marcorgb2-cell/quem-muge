using System;
using Godot;

namespace QuemMuge.Client.Audio;

/// <summary>Efeitos sonoros gerados por código (sem ficheiros de som externos).</summary>
public static class SoundFx
{
    private static AudioStreamWav _shot;

    /// <summary>Tiro: estalo de ruído com decaimento rápido e um "boom" grave.</summary>
    public static AudioStreamWav Gunshot => _shot ??= MakeGunshot();

    private static AudioStreamWav MakeGunshot()
    {
        const int rate = 44100;
        int n = (int)(rate * 0.6f);
        var s = new float[n];
        var rng = new Random(7);
        float lp = 0;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)rate;
            float noise = (float)(rng.NextDouble() * 2 - 1);
            lp += (noise - lp) * MathF.Max(0.08f, 0.9f * MathF.Exp(-t * 25f)); // vai ficando mais "abafado"
            float crack = lp * MathF.Exp(-t * 9f);
            float boom = MathF.Sin(2 * MathF.PI * 70f * t) * MathF.Exp(-t * 14f) * 0.8f;
            s[i] = Math.Clamp((crack + boom) * 0.9f, -1f, 1f);
        }
        var wav = RecordingLibrary.ToWav(s);
        wav.MixRate = rate;
        return wav;
    }

    private static AudioStreamWav _plop;

    /// <summary>"Plop" do coco: um "blup" grave que desce de tom, com um pouco de ruído húmido.</summary>
    public static AudioStreamWav Plop => _plop ??= MakePlop();

    private static AudioStreamWav MakePlop()
    {
        const int rate = 44100;
        int n = (int)(rate * 0.32f);
        var s = new float[n];
        var rng = new Random(11);
        float phase = 0, lp = 0;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)rate;
            float f = 90f + 260f * MathF.Exp(-t * 22f);
            phase += MathF.Tau * f / rate;
            float blup = MathF.Sin(phase) * MathF.Exp(-t * 14f) * MathF.Min(1f, t * 400f);
            lp += ((float)(rng.NextDouble() * 2 - 1) - lp) * 0.2f;
            float squish = lp * MathF.Exp(-t * 30f) * 0.5f;
            s[i] = Math.Clamp((blup + squish) * 0.85f, -1f, 1f);
        }
        var wav = RecordingLibrary.ToWav(s);
        wav.MixRate = rate;
        return wav;
    }

    private static AudioStreamWav _bark, _thud;

    /// <summary>Ladrar do cão de guarda: dois "ão!" curtos (tom que desce, harmónicos e ar).</summary>
    public static AudioStreamWav Bark => _bark ??= MakeBark();

    /// <summary>Pancada surda do Caçador a cair no chão.</summary>
    public static AudioStreamWav Thud => _thud ??= MakeThud();

    private static AudioStreamWav MakeBark()
    {
        const int rate = 44100;
        int n = (int)(rate * 0.62f);
        var s = new float[n];
        var rng = new Random(23);
        float phase = 0, lp = 0;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)rate;
            float tb = t < 0.3f ? t : t - 0.3f; // dois latidos
            if (tb > 0.2f) { s[i] = 0; continue; }
            float f = 360f - 190f * (tb / 0.2f);
            phase += MathF.Tau * f / rate;
            float env = MathF.Min(1f, tb * 120f) * MathF.Exp(-tb * 14f);
            float voice = MathF.Sin(phase) + 0.55f * MathF.Sin(phase * 2) + 0.3f * MathF.Sin(phase * 3) + 0.15f * MathF.Sin(phase * 5);
            lp += ((float)(rng.NextDouble() * 2 - 1) - lp) * 0.35f;
            s[i] = Math.Clamp((voice * 0.42f + lp * 0.35f) * env, -1f, 1f);
        }
        var wav = RecordingLibrary.ToWav(s);
        wav.MixRate = rate;
        return wav;
    }

    private static AudioStreamWav MakeThud()
    {
        const int rate = 44100;
        int n = (int)(rate * 0.4f);
        var s = new float[n];
        var rng = new Random(5);
        float lp = 0;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)rate;
            lp += ((float)(rng.NextDouble() * 2 - 1) - lp) * 0.06f;
            float boom = MathF.Sin(MathF.Tau * (55f + 40f * MathF.Exp(-t * 20f)) * t) * MathF.Exp(-t * 11f);
            s[i] = Math.Clamp((boom * 0.9f + lp * 2.5f * MathF.Exp(-t * 18f)) * 0.9f, -1f, 1f);
        }
        var wav = RecordingLibrary.ToWav(s);
        wav.MixRate = rate;
        return wav;
    }

    public static void PlayAt(Node parent, AudioStream stream, Vector3 position, float volumeDb = 0, float maxDistance = 220f)
    {
        var p = new AudioStreamPlayer3D
        {
            Stream = stream, Bus = AudioBuses.Effects, VolumeDb = volumeDb, MaxDistance = maxDistance, UnitSize = 25f,
            AttenuationModel = AudioStreamPlayer3D.AttenuationModelEnum.InverseDistance,
        };
        parent.AddChild(p);
        p.GlobalPosition = position;
        p.Finished += p.QueueFree;
        p.Play();
    }
}
