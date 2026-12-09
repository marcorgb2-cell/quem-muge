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
