using System;
using System.Collections.Generic;
using Godot;
using QuemMuge.Shared.Audio;

namespace QuemMuge.Client.Audio;

/// <summary>Canais de som do jogo (criados em código).</summary>
public static class AudioBuses
{
    public const string Voice = "Voz";
    public const string Effects = "Efeitos";
    public const string Mic = "Microfone";
    public const string Ambient = "Ambiente";

    public static void Ensure()
    {
        Add(Voice);
        Add(Effects);
        Add(Ambient);
        if (AudioServer.GetBusIndex(Mic) < 0)
        {
            int i = Add(Mic);
            AudioServer.AddBusEffect(i, new AudioEffectCapture { BufferLength = 0.5f }, 0);
            // Depois da captura, o som do microfone é silenciado (não se ouve a si próprio).
            AudioServer.AddBusEffect(i, new AudioEffectAmplify { VolumeDb = -80f }, 1);
        }
    }

    private static int Add(string name)
    {
        int i = AudioServer.GetBusIndex(name);
        if (i >= 0) return i;
        AudioServer.AddBus();
        i = AudioServer.BusCount - 1;
        AudioServer.SetBusName(i, name);
        AudioServer.SetBusSend(i, "Master");
        return i;
    }

    public static void ApplyVolumes(AudioPrefs p)
    {
        Ensure();
        AudioServer.SetBusVolumeDb(AudioServer.GetBusIndex(Voice), Mathf.LinearToDb(Mathf.Max(p.VoiceVolume, 0.0001f)));
        AudioServer.SetBusVolumeDb(AudioServer.GetBusIndex(Effects), Mathf.LinearToDb(Mathf.Max(p.EffectsVolume, 0.0001f)));
        AudioServer.SetBusVolumeDb(AudioServer.GetBusIndex(Ambient), Mathf.LinearToDb(Mathf.Max(p.AmbientVolume, 0.0001f)));
    }

    public static AudioEffectCapture Capture =>
        AudioServer.GetBusEffect(AudioServer.GetBusIndex(Mic), 0) as AudioEffectCapture;
}

/// <summary>Origem do som "do microfone": devolve amostras novas a 48 kHz, mono.</summary>
public interface IMicSource
{
    bool IsReal { get; }
    string Description { get; }
    /// <summary>Devolve o erro (pt-PT) ou null.</summary>
    string Start(Node owner);
    void Stop();
    void Read(List<float> output);
}

/// <summary>Microfone real (AudioStreamMicrophone + captura), convertido para 48 kHz mono.</summary>
public sealed class GodotMicSource : IMicSource
{
    private AudioStreamPlayer _player;
    private double _pos;      // posição fracionária para a reamostragem
    private float _last;
    private readonly List<float> _mono = new();

    public bool IsReal => true;
    public string Description => string.IsNullOrEmpty(AudioServer.InputDevice) ? "Microfone" : AudioServer.InputDevice;

    public static string[] Devices() => AudioServer.GetInputDeviceList();

    public string Start(Node owner)
    {
        AudioBuses.Ensure();
        if (Devices().Length == 0) return "Não foi encontrado nenhum microfone.";
        _player = new AudioStreamPlayer { Stream = new AudioStreamMicrophone(), Bus = AudioBuses.Mic, Name = "Microfone" };
        owner.AddChild(_player);
        _player.Play();
        AudioBuses.Capture?.ClearBuffer();
        return null;
    }

    public void Stop()
    {
        _player?.Stop();
        _player?.QueueFree();
        _player = null;
    }

    public void Read(List<float> output)
    {
        var cap = AudioBuses.Capture;
        if (cap == null || _player == null) return;
        int n = cap.GetFramesAvailable();
        if (n <= 0) return;
        Vector2[] buf = cap.GetBuffer(n);
        _mono.Clear();
        foreach (var v in buf) _mono.Add((v.X + v.Y) * 0.5f);
        Resample(_mono, (float)AudioServer.GetMixRate(), output);
    }

    /// <summary>Reamostragem linear de <paramref name="rate"/> para 48 kHz.</summary>
    private void Resample(List<float> input, float rate, List<float> output)
    {
        if (Math.Abs(rate - VoiceFormat.SampleRate) < 1f) { output.AddRange(input); return; }
        double step = rate / VoiceFormat.SampleRate;
        // _pos é relativo ao início de "input" (pode ser negativo: interpola com a última amostra anterior).
        while (_pos < input.Count - 1)
        {
            int i = (int)Math.Floor(_pos);
            float frac = (float)(_pos - i);
            float a = i < 0 ? _last : input[i];
            float b = input[i + 1];
            output.Add(a + (b - a) * frac);
            _pos += step;
        }
        _pos -= input.Count;
        _last = input[^1];
    }
}

/// <summary>
/// Microfone simulado (testes e automação, ou PCs sem microfone em modo de teste): produz um
/// "mugido" contínuo, silêncio ou alternância, ao ritmo do tempo real.
/// </summary>
public sealed class SimulatedMicSource : IMicSource
{
    public enum Pattern { Silence, Sound, Alternate }
    public Pattern Mode { get; set; }
    private readonly float[] _moo = SyntheticSound.Moo(1.5f, 0.3f);
    private ulong _lastUsec;
    private long _cursor;

    public SimulatedMicSource(Pattern p) => Mode = p;

    public bool IsReal => false;
    public string Description => "Microfone simulado (" + Mode switch { Pattern.Sound => "som contínuo", Pattern.Alternate => "som/silêncio", _ => "silêncio" } + ")";

    public string Start(Node owner) { _lastUsec = Time.GetTicksUsec(); return null; }
    public void Stop() { }

    public void Read(List<float> output)
    {
        ulong now = Time.GetTicksUsec();
        int n = (int)Math.Min((now - _lastUsec) * (ulong)VoiceFormat.SampleRate / 1_000_000UL, (ulong)VoiceFormat.SampleRate);
        if (n <= 0) return;
        _lastUsec += (ulong)n * 1_000_000UL / (ulong)VoiceFormat.SampleRate;
        for (int i = 0; i < n; i++, _cursor++)
        {
            bool loud = Mode == Pattern.Sound || (Mode == Pattern.Alternate && (_cursor / (VoiceFormat.SampleRate * 2)) % 2 == 0);
            output.Add(loud ? _moo[_cursor % _moo.Length] : 0f);
        }
    }
}
