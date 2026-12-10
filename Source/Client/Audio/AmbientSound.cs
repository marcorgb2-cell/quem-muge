using Godot;

namespace QuemMuge.Client.Audio;

/// <summary>
/// Som ambiente (pássaros e vento, OpenGameArt, CC0) em ciclo contínuo, no menu e nas partidas.
/// Toca no canal "Ambiente", que tem volume próprio nas definições de som.
/// </summary>
public partial class AmbientSound : AudioStreamPlayer
{
    public const string Path = "res://Assets/Sound/BirdsAndWind.ogg";
    /// <summary>Nível de base (dB): fica por baixo dos sons dos animais e das vozes.</summary>
    public const float BaseDb = -9f;

    public override void _Ready()
    {
        AudioBuses.Ensure();
        var stream = GD.Load<AudioStream>(Path);
        if (stream is AudioStreamOggVorbis ogg) ogg.Loop = true;
        Stream = stream;
        Bus = AudioBuses.Ambient;
        VolumeDb = BaseDb;
        Play();
    }
}