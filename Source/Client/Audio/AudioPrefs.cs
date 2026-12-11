using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace QuemMuge.Client.Audio;

public enum MicMode { AlwaysOn = 0, PushToTalk = 1 }

/// <summary>Definições pessoais de som (guardadas no perfil deste PC).</summary>
public sealed class AudioPrefs
{
    /// <summary>Sempre ligado (predefinição) ou Pressionar para falar.</summary>
    public MicMode Mode { get; set; } = MicMode.AlwaysOn;
    /// <summary>Tecla de Pressionar para falar (código físico Godot).</summary>
    public long TalkKey { get; set; } = (long)Key.V;
    /// <summary>Nome do microfone ("" = o predefinido do Windows).</summary>
    public string InputDevice { get; set; } = "";
    /// <summary>Ganho do microfone (1 = sem alteração).</summary>
    public float MicGain { get; set; } = 1f;
    /// <summary>Abaixo deste nível (RMS) não se envia nada (corta o ruído de fundo).</summary>
    public float NoiseGate { get; set; } = 0.012f;
    /// <summary>Volume das vozes dos outros (0–1.5).</summary>
    public float VoiceVolume { get; set; } = 1f;
    /// <summary>Volume dos sons dos animais/NPCs e efeitos (0–1.5).</summary>
    public float EffectsVolume { get; set; } = 1f;
    /// <summary>Volume do som ambiente (pássaros e vento; 0–1.5). Baixo por omissão para não tapar os animais.</summary>
    public float AmbientVolume { get; set; } = 0.6f;
    /// <summary>Volume individual da voz de cada jogador (pelo nome; 0 = silenciado). Sem entrada = 100%.</summary>
    public Dictionary<string, float> PlayerVolumes { get; set; } = new();

    public float VolumeFor(string name) => name != null && PlayerVolumes.TryGetValue(name, out var v) ? v : 1f;

    public void SetVolumeFor(string name, float v)
    {
        if (string.IsNullOrEmpty(name)) return;
        v = Math.Clamp(v, 0f, 2f);
        if (MathF.Abs(v - 1f) < 0.001f) PlayerVolumes.Remove(name); else PlayerVolumes[name] = v;
    }

    public void Sanitize()
    {
        if (!Enum.IsDefined(Mode)) Mode = MicMode.AlwaysOn;
        if (TalkKey <= 0) TalkKey = (long)Key.V;
        TalkKey = (long)InputSetup.SafeTalkKey((Key)TalkKey);
        InputDevice ??= "";
        MicGain = Math.Clamp(float.IsFinite(MicGain) ? MicGain : 1f, 0.1f, 8f);
        NoiseGate = Math.Clamp(float.IsFinite(NoiseGate) ? NoiseGate : 0.012f, 0f, 0.2f);
        VoiceVolume = Math.Clamp(float.IsFinite(VoiceVolume) ? VoiceVolume : 1f, 0f, 1.5f);
        EffectsVolume = Math.Clamp(float.IsFinite(EffectsVolume) ? EffectsVolume : 1f, 0f, 1.5f);
        AmbientVolume = Math.Clamp(float.IsFinite(AmbientVolume) ? AmbientVolume : 0.6f, 0f, 1.5f);
        PlayerVolumes ??= new();
        foreach (var k in PlayerVolumes.Keys.ToList())
            if (string.IsNullOrEmpty(k) || !float.IsFinite(PlayerVolumes[k])) PlayerVolumes.Remove(k);
            else PlayerVolumes[k] = Math.Clamp(PlayerVolumes[k], 0f, 2f);
    }
}
