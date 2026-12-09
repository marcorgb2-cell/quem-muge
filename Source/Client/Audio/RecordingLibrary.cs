using System.Collections.Generic;
using System.Linq;
using Godot;
using QuemMuge.Shared.Audio;
using QuemMuge.Shared.Net;

namespace QuemMuge.Client.Audio;

/// <summary>
/// Gravações dos jogadores recebidas do servidor (só em memória; apagadas quando o jogador
/// sai ou quando se sai da sala). Os NPCs de uma espécie tocam a gravação do jogador dessa espécie.
/// </summary>
public sealed class RecordingLibrary
{
    public sealed class Entry
    {
        public float Seconds;
        public float[] Samples;
        public AudioStreamWav Stream;
    }

    private readonly Dictionary<int, Entry> _byPlayer = new();
    public IReadOnlyDictionary<int, Entry> All => _byPlayer;

    public void Add(int playerId, IReadOnlyList<byte[]> frames)
    {
        var dec = new VoiceDecoder();
        var samples = new List<float>(frames.Count * VoiceFormat.FrameSamples);
        foreach (var f in frames) samples.AddRange(dec.Decode(f) ?? dec.Conceal());
        var arr = samples.ToArray();
        _byPlayer[playerId] = new Entry { Seconds = arr.Length / (float)VoiceFormat.SampleRate, Samples = arr, Stream = ToWav(arr) };
    }

    public void Remove(int playerId) => _byPlayer.Remove(playerId);
    public void Clear() => _byPlayer.Clear();
    public Entry Get(int playerId) => _byPlayer.GetValueOrDefault(playerId);

    /// <summary>Gravação usada pelos NPCs de uma espécie (a do jogador que a escolheu).</summary>
    public Entry ForSpecies(RoomInfo room, string speciesId)
    {
        var owner = room?.Members.FirstOrDefault(m => m.SpeciesId == speciesId && _byPlayer.ContainsKey(m.Id));
        return owner == null ? null : _byPlayer[owner.Id];
    }

    public static AudioStreamWav ToWav(float[] samples)
    {
        var data = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            short v = (short)Mathf.Clamp(samples[i] * 32767f, -32768f, 32767f);
            data[i * 2] = (byte)(v & 0xFF);
            data[i * 2 + 1] = (byte)((v >> 8) & 0xFF);
        }
        return new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = VoiceFormat.SampleRate, Stereo = false, Data = data };
    }

    /// <summary>
    /// Toca uma gravação uma vez: num ponto do mundo (3D, para NPCs) ou sem posição (2D, para
    /// ouvir no lobby). O nó apaga-se sozinho no fim. <paramref name="volume"/> 0–1 (Volume dos NPCs).
    /// </summary>
    public static Node Play(Entry e, Node parent, Vector3? worldPosition, float volume, float maxDistance = 40f)
    {
        if (e == null || parent == null) return null;
        float db = Mathf.LinearToDb(Mathf.Max(volume, 0.0001f));
        if (worldPosition is Vector3 pos && parent is Node3D)
        {
            var p = new AudioStreamPlayer3D
            {
                Stream = e.Stream, Bus = AudioBuses.Effects, VolumeDb = db, MaxDistance = maxDistance, UnitSize = 8f,
                AttenuationModel = AudioStreamPlayer3D.AttenuationModelEnum.InverseDistance,
            };
            parent.AddChild(p);
            p.GlobalPosition = pos;
            p.Finished += p.QueueFree;
            p.Play();
            return p;
        }
        var p2 = new AudioStreamPlayer { Stream = e.Stream, Bus = AudioBuses.Effects, VolumeDb = db };
        parent.AddChild(p2);
        p2.Finished += p2.QueueFree;
        p2.Play();
        return p2;
    }
}
