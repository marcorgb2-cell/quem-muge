using System;
using System.Collections.Generic;
using Godot;

namespace QuemMuge.Shared;

public enum ObstacleKind { Tree, Pine, DeadTree, Rock }
public enum DecorKind { Grass, TallGrass, Flowers, Bush, Fern, Clover, Pebble, Mushroom }

/// <summary>Obstáculo sólido: os jogadores e os NPCs não o atravessam.</summary>
public readonly record struct Obstacle(ObstacleKind Kind, int Variant, Vector2 Position, float Radius, float Yaw, float Scale);

/// <summary>
/// Decoração (erva, arbustos, flores…). Só os arbustos são sólidos (ninguém fica escondido lá dentro);
/// a erva alta e os fetos continuam a servir de esconderijo. Nada disto trava os tiros.
/// </summary>
public readonly record struct Decor(DecorKind Kind, int Variant, Vector2 Position, float Yaw, float Scale);

/// <summary>
/// O mapa, gerado de forma determinística a partir de uma semente: o servidor e todos os
/// clientes obtêm exatamente o mesmo mapa sem o enviar pela rede. Contém o relevo
/// (função de altura), os obstáculos sólidos, a decoração e os pontos de partida.
/// Não depende de nós Godot, por isso corre no servidor sem janela.
/// </summary>
public sealed class WorldMap
{
    /// <summary>Metade do lado do mapa (o mapa vai de -HalfSize a +HalfSize em X e Z).</summary>
    public const float HalfSize = 80f;
    /// <summary>Raio da zona jogável; para lá disto o terreno sobe em colinas.</summary>
    public const float PlayRadius = 68f;

    public int Seed { get; }
    public IReadOnlyList<Obstacle> Obstacles => _obstacles;
    public IReadOnlyList<Decor> Decor => _decor;
    /// <summary>Raio de colisão de um arbusto por unidade de escala (o desenho tem ~0,8 m de raio por unidade).</summary>
    public const float BushRadiusPerScale = 0.7f;
    /// <summary>Tudo o que trava o movimento: obstáculos e arbustos (círculos).</summary>
    public IReadOnlyList<(Vector2 Position, float Radius)> Solids => _solids;

    private readonly List<Obstacle> _obstacles = new();
    private readonly List<Decor> _decor = new();
    private readonly List<(Vector2 Position, float Radius)> _solids = new();
    private readonly float[] _phase = new float[6];

    // Grelha espacial dos obstáculos para colisões rápidas.
    private const float Cell = 8f;
    private readonly Dictionary<(int, int), List<int>> _grid = new();

    public WorldMap(int seed)
    {
        Seed = seed;
        var rng = new Random(seed);
        for (int i = 0; i < _phase.Length; i++) _phase[i] = (float)(rng.NextDouble() * Math.PI * 2);
        Generate(rng);
    }

    /// <summary>Altura do terreno num ponto (suave, com colinas à volta da zona jogável).</summary>
    public float HeightAt(float x, float z)
    {
        float h = 0.9f * MathF.Sin(x * 0.045f + _phase[0]) * MathF.Cos(z * 0.05f + _phase[1])
                + 0.5f * MathF.Sin(x * 0.11f + z * 0.07f + _phase[2])
                + 0.25f * MathF.Cos(x * 0.19f - z * 0.23f + _phase[3]);
        float r = MathF.Sqrt(x * x + z * z);
        if (r > PlayRadius - 6f)
        {
            // Limitado: nos cantos do terreno (r até ~113 m) as colinas não podem virar picos.
            float t = MathF.Min((r - (PlayRadius - 6f)) / 18f, 1.25f);
            h += t * t * 9f * (1f + 0.3f * MathF.Sin(MathF.Atan2(z, x) * 5f + _phase[4]));
        }
        return h;
    }

    public float HeightAt(Vector2 p) => HeightAt(p.X, p.Y);

    /// <summary>Pontos de partida espalhados pela zona jogável, longe dos obstáculos.</summary>
    public Vector2 SpawnPoint(int index)
    {
        // Espiral de ouro: pontos bem distribuídos e sempre iguais para o mesmo índice.
        const float golden = 2.39996323f;
        for (int attempt = 0; attempt < 64; attempt++)
        {
            int k = index * 7 + attempt * 13 + 3;
            float r = (PlayRadius - 12f) * MathF.Sqrt((k % 97 + 0.5f) / 97f);
            float a = k * golden;
            var p = new Vector2(MathF.Cos(a) * r, MathF.Sin(a) * r);
            if (IsFree(p, 1.5f)) return p;
        }
        return Vector2.Zero;
    }

    /// <summary>True se um círculo de raio <paramref name="radius"/> não toca nenhum obstáculo.</summary>
    public bool IsFree(Vector2 p, float radius)
    {
        foreach (int i in Nearby(p, radius))
        {
            var o = _solids[i];
            if (p.DistanceTo(o.Position) < o.Radius + radius) return false;
        }
        return true;
    }

    /// <summary>
    /// Empurra um círculo para fora dos obstáculos e para dentro da zona jogável.
    /// É a única regra de colisão do jogo: igual no servidor e na previsão do cliente.
    /// </summary>
    public Vector2 ResolveCollisions(Vector2 p, float radius)
    {
        for (int iter = 0; iter < 3; iter++)
        {
            bool moved = false;
            foreach (int i in Nearby(p, radius))
            {
                var o = _solids[i];
                Vector2 d = p - o.Position;
                float min = o.Radius + radius;
                float dist = d.Length();
                if (dist >= min) continue;
                Vector2 n = dist > 1e-4f ? d / dist : new Vector2(1, 0);
                p = o.Position + n * min;
                moved = true;
            }
            if (!moved) break;
        }
        float r = p.Length();
        float max = PlayRadius - radius;
        if (r > max) p *= max / r;
        return p;
    }

    private IEnumerable<int> Nearby(Vector2 p, float radius)
    {
        const float maxObstacleRadius = 2f;
        float reach = radius + maxObstacleRadius;
        int x0 = (int)MathF.Floor((p.X - reach) / Cell), x1 = (int)MathF.Floor((p.X + reach) / Cell);
        int z0 = (int)MathF.Floor((p.Y - reach) / Cell), z1 = (int)MathF.Floor((p.Y + reach) / Cell);
        for (int cx = x0; cx <= x1; cx++)
            for (int cz = z0; cz <= z1; cz++)
                if (_grid.TryGetValue((cx, cz), out var list))
                    foreach (int i in list) yield return i;
    }

    private void Generate(Random rng)
    {
        float Rand(float a, float b) => a + (float)rng.NextDouble() * (b - a);
        Vector2 RandPoint(float maxR)
        {
            float r = maxR * MathF.Sqrt((float)rng.NextDouble());
            float a = Rand(0, MathF.Tau);
            return new Vector2(MathF.Cos(a) * r, MathF.Sin(a) * r);
        }

        // Bosques: alguns centros com árvores agrupadas, mais árvores soltas, deixando prados abertos.
        var groves = new List<Vector2>();
        for (int i = 0; i < 7; i++) groves.Add(RandPoint(PlayRadius - 10f));

        void TryAddObstacle(ObstacleKind kind, Vector2 p, float radius, float scale)
        {
            if (p.Length() > PlayRadius + 8f) return;
            if (p.Length() < 10f) return; // centro livre
            foreach (var o in _obstacles)
                if (p.DistanceTo(o.Position) < o.Radius + radius + 2.2f) return; // passagem entre obstáculos
            int variant = rng.Next(5);
            if (kind == ObstacleKind.Rock) variant = rng.Next(3);
            _obstacles.Add(new Obstacle(kind, variant, p, radius, Rand(0, MathF.Tau), scale));
        }

        foreach (var g in groves)
        {
            int n = rng.Next(6, 12);
            for (int i = 0; i < n; i++)
            {
                var p = g + new Vector2(Rand(-11, 11), Rand(-11, 11));
                var kind = rng.NextDouble() < 0.35 ? ObstacleKind.Pine : ObstacleKind.Tree;
                TryAddObstacle(kind, p, 0.55f, Rand(0.9f, 1.3f));
            }
        }
        for (int i = 0; i < 26; i++)
        {
            double k = rng.NextDouble();
            var kind = k < 0.45 ? ObstacleKind.Tree : k < 0.7 ? ObstacleKind.Pine : k < 0.82 ? ObstacleKind.DeadTree : ObstacleKind.Rock;
            float scale = kind == ObstacleKind.Rock ? Rand(0.8f, 1.6f) : Rand(0.9f, 1.25f);
            float radius = kind == ObstacleKind.Rock ? 0.9f * scale : 0.55f;
            TryAddObstacle(kind, RandPoint(PlayRadius + 6f), radius, scale);
        }
        // Árvores na orla (colinas) para fechar o horizonte.
        for (int i = 0; i < 70; i++)
        {
            float a = Rand(0, MathF.Tau), r = Rand(PlayRadius + 2f, HalfSize - 3f);
            var p = new Vector2(MathF.Cos(a) * r, MathF.Sin(a) * r);
            _obstacles.Add(new Obstacle(rng.NextDouble() < 0.5 ? ObstacleKind.Pine : ObstacleKind.Tree, rng.Next(5), p, 0.55f, Rand(0, MathF.Tau), Rand(1.0f, 1.5f)));
        }

        foreach (var o in _obstacles) AddSolid(o.Position, o.Radius);

        // Decoração: muita erva, manchas de flores, arbustos (bons esconderijos).
        void AddDecor(DecorKind kind, int count, int variants, float minS, float maxS, Func<Vector2> where)
        {
            for (int i = 0; i < count; i++)
            {
                var p = where();
                if (p.Length() > PlayRadius + 4f) continue;
                _decor.Add(new Decor(kind, rng.Next(variants), p, Rand(0, MathF.Tau), Rand(minS, maxS)));
            }
        }
        Vector2 NearGrove() => groves[rng.Next(groves.Count)] + new Vector2(Rand(-16, 16), Rand(-16, 16));

        AddDecor(DecorKind.Grass, 9000, 2, 0.8f, 1.4f, () => RandPoint(PlayRadius + 4f));
        AddDecor(DecorKind.TallGrass, 1400, 2, 0.9f, 1.4f, () => RandPoint(PlayRadius + 4f));
        AddDecor(DecorKind.Clover, 500, 2, 0.8f, 1.3f, () => RandPoint(PlayRadius));
        AddDecor(DecorKind.Flowers, 450, 2, 0.8f, 1.2f, () => RandPoint(PlayRadius));
        AddDecor(DecorKind.Bush, 110, 2, 0.9f, 1.6f, NearGrove);
        AddDecor(DecorKind.Fern, 160, 1, 0.8f, 1.4f, NearGrove);
        AddDecor(DecorKind.Mushroom, 60, 2, 0.8f, 1.3f, NearGrove);
        AddDecor(DecorKind.Pebble, 120, 5, 0.6f, 1.2f, () => RandPoint(PlayRadius));

        // Arbustos sólidos (pedido do utilizador): ninguém fica escondido dentro deles.
        foreach (var d in _decor)
            if (d.Kind == DecorKind.Bush) AddSolid(d.Position, BushRadiusPerScale * d.Scale);
    }

    private void AddSolid(Vector2 p, float radius)
    {
        _solids.Add((p, radius));
        var key = ((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell));
        if (!_grid.TryGetValue(key, out var list)) _grid[key] = list = new List<int>();
        list.Add(_solids.Count - 1);
    }
}
