using System;
using System.Collections.Generic;
using System.Linq;

namespace QuemMuge.Shared;

/// <summary>Uma espécie jogável (e de NPCs). Os modelos vêm do pack CC0 da Quaternius (o macaco, de tomk no OpenGameArt, CC0; o Lirili Larila, de Szymczakgame no MakerWorld, CC0).</summary>
public sealed class SpeciesInfo
{
    /// <summary>Id estável usado na rede e nas configurações da sala.</summary>
    public string Id { get; init; }
    /// <summary>Nome mostrado ao jogador (pt-PT).</summary>
    public string Name { get; init; }
    /// <summary>Modelo(s) glTF; mais de um = variantes de cor da mesma espécie.</summary>
    public string[] Models { get; init; }
    /// <summary>Altura real pretendida (do chão ao topo da cabeça), em metros.</summary>
    public float Height { get; init; }
    /// <summary>Altura do modelo original (medida), usada para calcular a escala.</summary>
    public float ModelHeight { get; init; }
    /// <summary>Raio de colisão no chão, em metros.</summary>
    public float Radius { get; init; }
    /// <summary>Animações geradas por código (o modelo não traz as de andar/correr/comer).</summary>
    public bool ProceduralAnimations { get; init; }
    /// <summary>Caixa do modelo (em unidades do modelo) quando a do ficheiro não serve (malha com esqueleto FBX).</summary>
    public (float x, float y, float z, float sx, float sy, float sz)? ModelBox { get; init; }

    public float Scale => Height / ModelHeight;
}

/// <summary>Catálogo fixo das espécies. Partilhado por cliente e servidor.</summary>
public static class SpeciesCatalog
{
    public const string AnimalsDir = "res://Assets/Animals/";

    public static readonly IReadOnlyList<SpeciesInfo> All = new List<SpeciesInfo>
    {
        new() { Id = "alpaca",  Name = "Alpaca",  Models = new[] { "Alpaca" },                Height = 1.80f, ModelHeight = 5.40f, Radius = 0.45f },
        new() { Id = "touro",   Name = "Touro",   Models = new[] { "Bull" },                  Height = 1.60f, ModelHeight = 4.59f, Radius = 0.75f },
        new() { Id = "vaca",    Name = "Vaca",    Models = new[] { "Cow" },                   Height = 1.50f, ModelHeight = 4.59f, Radius = 0.70f },
        new() { Id = "corca",   Name = "Corça",   Models = new[] { "Deer" },                  Height = 1.45f, ModelHeight = 4.27f, Radius = 0.45f },
        new() { Id = "burro",   Name = "Burro",   Models = new[] { "Donkey" },                Height = 1.45f, ModelHeight = 3.95f, Radius = 0.50f },
        new() { Id = "raposa",  Name = "Raposa",  Models = new[] { "Fox" },                   Height = 0.75f, ModelHeight = 2.68f, Radius = 0.30f },
        new() { Id = "cavalo",  Name = "Cavalo",  Models = new[] { "Horse", "Horse_White" },  Height = 1.90f, ModelHeight = 4.82f, Radius = 0.60f },
        new() { Id = "husky",   Name = "Husky",   Models = new[] { "Husky" },                 Height = 0.85f, ModelHeight = 3.19f, Radius = 0.32f },
        new() { Id = "shiba",   Name = "Shiba",   Models = new[] { "ShibaInu" },              Height = 0.75f, ModelHeight = 3.10f, Radius = 0.30f },
        new() { Id = "veado",   Name = "Veado",   Models = new[] { "Stag" },                  Height = 2.00f, ModelHeight = 5.38f, Radius = 0.55f },
        new() { Id = "lobo",    Name = "Lobo",    Models = new[] { "Wolf" },                  Height = 0.95f, ModelHeight = 2.68f, Radius = 0.35f },
        new() { Id = "macaco",  Name = "Macaco",  Models = new[] { "Monkey/monkey.FBX" },     Height = 1.05f, ModelHeight = 4.47f, Radius = 0.32f,
                ProceduralAnimations = true, ModelBox = (-1.1f, 0f, -1.4f, 2.2f, 4.47f, 2.6f) },
        // Lirili Larila: modelo de impressão 3D (MakerWorld 1373543, CC0) preparado por Tools/Lirili.
        new() { Id = "lirili",  Name = "Lirili Larila", Models = new[] { "Lirili/lirili.tscn" }, Height = 1.60f, ModelHeight = 1.33f, Radius = 0.50f,
                ProceduralAnimations = true },
    };

    private static readonly Dictionary<string, SpeciesInfo> ById = All.ToDictionary(s => s.Id);

    public static SpeciesInfo Get(string id) =>
        id != null && ById.TryGetValue(id, out var s) ? s : null;

    public static bool Exists(string id) => Get(id) != null;

    /// <summary>Espécies que a sala permite (lista vazia nas configurações = todas).</summary>
    public static IEnumerable<SpeciesInfo> Allowed(MatchSettings settings) =>
        settings.AvailableSpecies.Count == 0 ? All : All.Where(s => settings.AvailableSpecies.Contains(s.Id));

    public static string ModelPath(SpeciesInfo s, int variant = 0) =>
        AnimalsDir + s.Models[Math.Abs(variant) % s.Models.Length] is var m && m.Contains('.') ? m : m + ".gltf";
}
