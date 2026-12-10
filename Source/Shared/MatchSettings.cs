using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QuemMuge.Shared;

/// <summary>Como os pontos dos Animais são calculados (secção 6 do documento).</summary>
public enum ScoringMode
{
    /// <summary>Pontos = base × intensidade × proximidade (predefinição aprovada).</summary>
    IntensidadeEProximidade,
    /// <summary>Só conta a proximidade ao Caçador.</summary>
    SoProximidade,
    /// <summary>Só conta a intensidade do som.</summary>
    SoIntensidade,
}

/// <summary>
/// Todas as configurações de uma sala (secção 10). O servidor é o dono deste objeto:
/// recebe alterações só do anfitrião, passa-as sempre por <see cref="Sanitize"/> e
/// envia a versão final a todos os jogadores.
/// </summary>
public sealed class MatchSettings
{
    // --- Partida ---
    public int InitialTimeSec { get; set; } = 420;
    public int MaxTimeSec { get; set; } = 600;
    public int NpcHitPenaltySec { get; set; } = 30;
    public int PlayerHitBonusSec { get; set; } = 30;
    public int Rounds { get; set; } = 3;

    // --- Jogadores ---
    public int MaxPlayers { get; set; } = 10;
    public int HunterCount { get; set; } = 1;
    public int MaxAnimals { get; set; } = 9;
    public bool AutoTeams { get; set; } = true;
    /// <summary>Espécies que os Animais podem escolher (ids do catálogo). Vazio = todas.</summary>
    public List<string> AvailableSpecies { get; set; } = new();

    // --- Áudio ---
    /// <summary>Volume dos sons dos NPCs, 0–1.</summary>
    public float NpcVolume { get; set; } = 0.8f;
    /// <summary>Raio do chat de proximidade, em metros.</summary>
    public float ProximityRadius { get; set; } = 25f;
    /// <summary>Intensidade mínima (RMS 0–1) para um som contar.</summary>
    public float MinSoundIntensity { get; set; } = 0.03f;
    public int ChallengeResponseSec { get; set; } = 15;
    public int ChallengeIntervalSec { get; set; } = 60;

    // --- Jogabilidade ---
    public float HunterSpeed { get; set; } = 5.5f;
    /// <summary>Velocidade a correr dos Animais; também é a dos NPCs, para não os denunciar.</summary>
    public float AnimalSpeed { get; set; } = 5.0f;
    public int NpcFleeSec { get; set; } = 8;
    /// <summary>NPCs em cada manada (uma manada por espécie em jogo; o jogador é mais um).</summary>
    public int NpcsPerSpecies { get; set; } = 8;
    public int FailHighlightSec { get; set; } = 10;
    public ScoringMode Scoring { get; set; } = ScoringMode.IntensidadeEProximidade;
    /// <summary>Distância máxima ao Caçador para o som de um Animal dar pontos, em metros.</summary>
    public float SoundDetectionRadius { get; set; } = 20f;
    /// <summary>Pontos por cada mini-missão cumprida (0 = as missões não dão pontos).</summary>
    public int MissionPoints { get; set; } = 20;
    /// <summary>Munições limitadas (recarregam na zona da cabana).</summary>
    public bool AmmoEnabled { get; set; } = true;
    /// <summary>Balas no carregador.</summary>
    public int MagazineSize { get; set; } = 6;
    /// <summary>Segundos a recarregar dentro da zona da cabana.</summary>
    public int ReloadSec { get; set; } = 5;
    /// <summary>Hora do dia (só o anfitrião escolhe; igual para todos).</summary>
    public TimeOfDay TimeOfDay { get; set; } = TimeOfDay.Ciclo;
    /// <summary>Minutos de um dia completo no ciclo automático.</summary>
    public int DayCycleMinutes { get; set; } = 20;

    // --- Sala ---
    public string RoomName { get; set; } = "Sala";
    public string AccessCode { get; set; } = "";
    public bool IsPublic { get; set; } = true;
    public bool AllowJoinInProgress { get; set; } = true;
    public bool ManualStart { get; set; } = true;

    public const int MaxRoomNameLength = 32;

    /// <summary>Configurações da "Partida rápida".</summary>
    public static MatchSettings Defaults() => new();

    public MatchSettings Clone() => FromJson(ToJson());

    /// <summary>
    /// Corrige valores fora dos limites (vindos da interface ou da rede) e devolve a lista
    /// do que foi corrigido. Nunca lança exceção: o servidor aplica sempre um resultado válido.
    /// </summary>
    public List<string> Sanitize()
    {
        var fixes = new List<string>();

        int ClampI(string name, int v, int min, int max)
        {
            int c = Math.Clamp(v, min, max);
            if (c != v) fixes.Add($"{name}: {v} → {c}");
            return c;
        }
        float ClampF(string name, float v, float min, float max)
        {
            float c = float.IsFinite(v) ? Math.Clamp(v, min, max) : min;
            if (c != v) fixes.Add($"{name}: {v} → {c}");
            return c;
        }

        MaxTimeSec = ClampI(nameof(MaxTimeSec), MaxTimeSec, 60, 3600);
        InitialTimeSec = ClampI(nameof(InitialTimeSec), InitialTimeSec, 30, MaxTimeSec);
        NpcHitPenaltySec = ClampI(nameof(NpcHitPenaltySec), NpcHitPenaltySec, 0, 300);
        PlayerHitBonusSec = ClampI(nameof(PlayerHitBonusSec), PlayerHitBonusSec, 0, 300);
        Rounds = ClampI(nameof(Rounds), Rounds, 1, 20);

        MaxPlayers = ClampI(nameof(MaxPlayers), MaxPlayers, 2, 16);
        HunterCount = ClampI(nameof(HunterCount), HunterCount, 1, MaxPlayers - 1);
        MaxAnimals = ClampI(nameof(MaxAnimals), MaxAnimals, 1, MaxPlayers - HunterCount);

        AvailableSpecies = (AvailableSpecies ?? new())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim().ToLowerInvariant())
            .Distinct()
            .ToList();

        NpcVolume = ClampF(nameof(NpcVolume), NpcVolume, 0f, 1f);
        ProximityRadius = ClampF(nameof(ProximityRadius), ProximityRadius, 3f, 200f);
        MinSoundIntensity = ClampF(nameof(MinSoundIntensity), MinSoundIntensity, 0.005f, 0.5f);
        ChallengeResponseSec = ClampI(nameof(ChallengeResponseSec), ChallengeResponseSec, 3, 120);
        ChallengeIntervalSec = ClampI(nameof(ChallengeIntervalSec), ChallengeIntervalSec, 10, 600);

        HunterSpeed = ClampF(nameof(HunterSpeed), HunterSpeed, 1f, 20f);
        AnimalSpeed = ClampF(nameof(AnimalSpeed), AnimalSpeed, 1f, 20f);
        NpcFleeSec = ClampI(nameof(NpcFleeSec), NpcFleeSec, 1, 60);
        NpcsPerSpecies = ClampI(nameof(NpcsPerSpecies), NpcsPerSpecies, 1, 30);
        FailHighlightSec = ClampI(nameof(FailHighlightSec), FailHighlightSec, 1, 120);
        if (!Enum.IsDefined(Scoring))
        {
            fixes.Add($"{nameof(Scoring)}: {Scoring} → {ScoringMode.IntensidadeEProximidade}");
            Scoring = ScoringMode.IntensidadeEProximidade;
        }
        SoundDetectionRadius = ClampF(nameof(SoundDetectionRadius), SoundDetectionRadius, 2f, 200f);
        MissionPoints = ClampI(nameof(MissionPoints), MissionPoints, 0, 100);
        MagazineSize = ClampI(nameof(MagazineSize), MagazineSize, 1, 20);
        ReloadSec = ClampI(nameof(ReloadSec), ReloadSec, 1, 20);
        if (!Enum.IsDefined(TimeOfDay))
        {
            fixes.Add($"{nameof(TimeOfDay)}: {TimeOfDay} → {TimeOfDay.Ciclo}");
            TimeOfDay = TimeOfDay.Ciclo;
        }
        DayCycleMinutes = ClampI(nameof(DayCycleMinutes), DayCycleMinutes, 5, 60);

        string name = (RoomName ?? "").Trim();
        if (name.Length == 0) name = "Sala";
        if (name.Length > MaxRoomNameLength) name = name[..MaxRoomNameLength];
        if (name != RoomName) fixes.Add($"{nameof(RoomName)} corrigido");
        RoomName = name;
        AccessCode = (AccessCode ?? "").Trim().ToUpperInvariant();

        return fixes;
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Lê configurações recebidas (rede ou ficheiro); o resultado já vem corrigido.</summary>
    public static MatchSettings FromJson(string json)
    {
        MatchSettings s;
        try
        {
            s = JsonSerializer.Deserialize<MatchSettings>(json ?? "", Json) ?? new MatchSettings();
        }
        catch (JsonException)
        {
            s = new MatchSettings();
        }
        s.Sanitize();
        return s;
    }
}
