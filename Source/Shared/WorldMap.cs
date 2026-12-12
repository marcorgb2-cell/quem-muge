using System;
using System.Collections.Generic;
using Godot;

namespace QuemMuge.Shared;

public enum ObstacleKind { Tree, Pine, DeadTree, Rock, Twisted }
public enum DecorKind { Grass, TallGrass, Flowers, Bush, Fern, Clover, Pebble, Mushroom, Reed, Plant }

/// <summary>Obstáculo sólido: os jogadores e os NPCs não o atravessam.</summary>
public readonly record struct Obstacle(ObstacleKind Kind, int Variant, Vector2 Position, float Radius, float Yaw, float Scale);

/// <summary>
/// Decoração (erva, arbustos, flores…). Só os arbustos são sólidos (ninguém fica escondido lá dentro);
/// a erva alta, os fetos e os juncos continuam a servir de esconderijo. Nada disto trava os tiros.
/// </summary>
public readonly record struct Decor(DecorKind Kind, int Variant, Vector2 Position, float Yaw, float Scale);

/// <summary>
/// Parede (segmento com espessura): paredes da cabana e troncos caídos. <see cref="HunterDoor"/>:
/// a porta da cabana, que só trava os Animais (os Caçadores passam).
/// </summary>
public readonly record struct Wall(Vector2 A, Vector2 B, float HalfThickness, bool HunterDoor);

/// <summary>Caixa (alinhada com os eixos) que trava os tiros: paredes, telhado e chaminé da cabana.</summary>
public readonly record struct ShotBlocker(float MinX, float MaxX, float MinZ, float MaxZ, float Bottom, float Top);

/// <summary>
/// O mapa, gerado de forma determinística a partir de uma semente: o servidor e todos os
/// clientes obtêm exatamente o mesmo mapa sem o enviar pela rede. Contém o relevo
/// (função de altura), os obstáculos sólidos, a decoração, a cabana do Caçador, a água
/// (lagos e riacho), os elementos naturais com função (ver <see cref="Features"/>) e os pontos de partida.
/// Não depende de nós Godot, por isso corre no servidor sem janela.
/// </summary>
public sealed partial class WorldMap
{
    /// <summary>Metade do lado do mapa (o mapa vai de -HalfSize a +HalfSize em X e Z).</summary>
    public const float HalfSize = 80f;
    /// <summary>Raio da zona jogável; para lá disto o terreno sobe em colinas.</summary>
    public const float PlayRadius = 68f;
    /// <summary>Distância mínima entre a cabana e o sítio onde nasce um Animal.</summary>
    public const float AnimalSpawnCabinDistance = 20f;

    public int Seed { get; }
    /// <summary>A porta da cabana está trancada: nem os Caçadores passam (início de cada ronda).</summary>
    public bool HunterDoorLocked { get; set; }
    public IReadOnlyList<Obstacle> Obstacles => _obstacles;
    public IReadOnlyList<Decor> Decor => _decor;
    /// <summary>
    /// Raio de colisão de um arbusto por unidade de escala: só o miolo denso (medido no modelo: metade
    /// das folhas junto ao chão fica a menos de ~0,45 m por unidade). Antes era 0,7 (quase até à ponta
    /// das folhas) e não se passava entre dois arbustos mesmo com espaço à vista.
    /// </summary>
    public const float BushRadiusPerScale = 0.45f;

    /// <summary>
    /// Base de cada modelo de rocha (Rock_Medium_1..3), medida nos modelos à altura do chão: raio e
    /// centro (o desenho não está centrado na origem; a 3.ª rocha está 0,85 m para um lado), por
    /// unidade de escala. Antes usava-se 0,9 × escala na origem: entrava-se nas rochas e batia-se no ar.
    /// </summary>
    public static readonly (float Radius, float OffsetX, float OffsetZ)[] RockShape =
        { (1.40f, -0.11f, 0.34f), (1.40f, -0.19f, 0.08f), (1.55f, -0.11f, 0.85f) };

    /// <summary>Raio de colisão de uma rocha (variante, escala).</summary>
    public static float RockRadius(int variant, float scale) => RockShape[variant % RockShape.Length].Radius * scale;

    /// <summary>Centro da colisão de um obstáculo (nas rochas, o centro do desenho rodado com a rocha).</summary>
    public static Vector2 SolidCenter(ObstacleKind kind, int variant, Vector2 position, float yaw, float scale)
    {
        if (kind != ObstacleKind.Rock) return position;
        var (_, ox, oz) = RockShape[variant % RockShape.Length];
        // Igual à rotação do desenho (Basis(Vector3.Up, yaw)): x' = x·cos + z·sin, z' = −x·sin + z·cos.
        float c = MathF.Cos(yaw), sn = MathF.Sin(yaw);
        return position + new Vector2(ox * c + oz * sn, -ox * sn + oz * c) * scale;
    }

    public static Vector2 SolidCenter(Obstacle o) => SolidCenter(o.Kind, o.Variant, o.Position, o.Yaw, o.Scale);
    /// <summary>Tudo o que trava o movimento em forma de círculo: obstáculos, arbustos, cepos, móveis da cabana…</summary>
    public IReadOnlyList<(Vector2 Position, float Radius)> Solids => _solids;
    /// <summary>Paredes da cabana e troncos caídos (travam o movimento).</summary>
    public IReadOnlyList<Wall> Walls => _walls;
    /// <summary>Caixas que travam os tiros (além das árvores, rochas e do terreno).</summary>
    public IReadOnlyList<ShotBlocker> ShotBlockers => _blockers;

    private readonly List<Obstacle> _obstacles = new();
    private readonly List<Decor> _decor = new();
    private readonly List<(Vector2 Position, float Radius)> _solids = new();
    private readonly List<Wall> _walls = new();
    private readonly List<ShotBlocker> _blockers = new();
    private readonly float[] _phase = new float[6];

    // Grelha espacial dos obstáculos para colisões rápidas.
    private const float Cell = 8f;
    /// <summary>Maior raio de um sólido circular (rochas grandes das formações rochosas).</summary>
    private const float MaxSolidRadius = 4f;
    private readonly Dictionary<(int, int), List<int>> _grid = new();

    public WorldMap(int seed)
    {
        Seed = seed;
        var rng = new Random(seed);
        for (int i = 0; i < _phase.Length; i++) _phase[i] = (float)(rng.NextDouble() * Math.PI * 2);
        Generate(rng);
    }

    /// <summary>Relevo natural, antes de aplanar a cabana e escavar a água.</summary>
    public float BaseHeight(float x, float z)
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

    /// <summary>Altura do terreno num ponto: relevo natural, chão plano à volta da cabana, lagos e riacho.</summary>
    public float HeightAt(float x, float z)
    {
        float h = BaseHeight(x, z);
        if (Cabin != null) h = Cabin.Shape(x, z, h);
        bool inLake = false;
        foreach (var lake in _lakes)
        {
            h = lake.Shape(x, z, h);
            inLake |= lake.Contains(new Vector2(x, z), 0f);
        }
        if (Stream != null)
        {
            float hs = Stream.Shape(x, z, h);
            h = inLake ? MathF.Min(h, hs) : hs;
        }
        return h;
    }

    public float HeightAt(Vector2 p) => HeightAt(p.X, p.Y);

    /// <summary>Pontos de partida dos Animais, espalhados pela zona jogável, longe dos obstáculos, da água e da cabana.</summary>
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
            if (p.DistanceTo(Cabin.Center) < AnimalSpawnCabinDistance) continue;
            if (IsFree(p, 1.5f) && !InWater(p, 1f)) return p;
        }
        return Vector2.Zero;
    }

    /// <summary>
    /// True se um círculo de raio <paramref name="radius"/> não toca nenhum sólido, parede ou água funda.
    /// Para os Animais, o interior da cabana também não conta como livre (a porta só deixa entrar Caçadores).
    /// </summary>
    public bool IsFree(Vector2 p, float radius, bool hunter = false)
    {
        foreach (int i in Nearby(p, radius))
        {
            var o = _solids[i];
            if (p.DistanceTo(o.Position) < o.Radius + radius) return false;
        }
        foreach (var w in _walls)
        {
            if (w.HunterDoor && hunter && !HunterDoorLocked) continue;
            if (p.DistanceTo(ClosestOnSegment(p, w.A, w.B)) < w.HalfThickness + radius) return false;
        }
        foreach (var lake in _lakes)
            if (p.DistanceTo(lake.Center) < lake.DeepRadius + radius) return false;
        if (!hunter && Cabin != null && Cabin.Contains(p, radius)) return false;
        return true;
    }

    /// <summary>
    /// Empurra um círculo para fora dos sólidos, paredes e água funda, e para dentro da zona jogável.
    /// É a única regra de colisão do jogo: igual no servidor e na previsão do cliente.
    /// <paramref name="from"/> (a posição anterior) impede que um passo grande atravesse uma parede fina.
    /// </summary>
    public Vector2 ResolveCollisions(Vector2 p, float radius, bool hunter = false, Vector2? from = null)
    {
        if (from is Vector2 f) p = SweepWalls(f, p, hunter);
        for (int iter = 0; iter < 4; iter++)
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
            foreach (var w in _walls)
            {
                if (w.HunterDoor && hunter && !HunterDoorLocked) continue;
                Vector2 q = ClosestOnSegment(p, w.A, w.B);
                Vector2 d = p - q;
                float min = w.HalfThickness + radius;
                float dist = d.Length();
                if (dist >= min) continue;
                Vector2 n;
                if (dist > 1e-4f) n = d / dist;
                else
                {
                    // Mesmo em cima da linha: sai para o lado de onde veio.
                    Vector2 u = (w.B - w.A).Normalized();
                    n = new Vector2(-u.Y, u.X);
                    if (from is Vector2 f2 && (f2 - q).Dot(n) < 0) n = -n;
                }
                p = q + n * min;
                moved = true;
            }
            foreach (var lake in _lakes)
            {
                Vector2 d = p - lake.Center;
                float min = lake.DeepRadius + radius;
                float dist = d.Length();
                if (dist >= min) continue;
                Vector2 n = dist > 1e-4f ? d / dist : new Vector2(1, 0);
                p = lake.Center + n * min;
                moved = true;
            }
            if (!moved) break;
        }
        float r = p.Length();
        float max = PlayRadius - radius;
        if (r > max) p *= max / r;
        return p;
    }

    /// <summary>Se o passo de <paramref name="from"/> a <paramref name="to"/> atravessa uma parede, desliza ao longo dela.</summary>
    private Vector2 SweepWalls(Vector2 from, Vector2 to, bool hunter)
    {
        for (int pass = 0; pass < 2; pass++)
        {
            bool changed = false;
            foreach (var w in _walls)
            {
                if (w.HunterDoor && hunter && !HunterDoorLocked) continue;
                if (!SegmentsCross(from, to, w.A, w.B)) continue;
                Vector2 u = (w.B - w.A).Normalized();
                to = from + u * (to - from).Dot(u);
                changed = true;
            }
            if (!changed) break;
        }
        return to;
    }

    public static Vector2 ClosestOnSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float len2 = ab.LengthSquared();
        if (len2 < 1e-8f) return a;
        float t = Math.Clamp((p - a).Dot(ab) / len2, 0f, 1f);
        return a + ab * t;
    }

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    /// <summary>True se os segmentos p1-p2 e q1-q2 se cruzam (tocar num extremo não conta).</summary>
    public static bool SegmentsCross(Vector2 p1, Vector2 p2, Vector2 q1, Vector2 q2)
    {
        Vector2 r = p2 - p1, s = q2 - q1;
        float den = Cross(r, s);
        if (MathF.Abs(den) < 1e-9f) return false;
        Vector2 qp = q1 - p1;
        float t = Cross(qp, s) / den, u = Cross(qp, r) / den;
        return t > 0f && t <= 1f && u >= 0f && u <= 1f;
    }

    private IEnumerable<int> Nearby(Vector2 p, float radius)
    {
        float reach = radius + MaxSolidRadius;
        int x0 = (int)MathF.Floor((p.X - reach) / Cell), x1 = (int)MathF.Floor((p.X + reach) / Cell);
        int z0 = (int)MathF.Floor((p.Y - reach) / Cell), z1 = (int)MathF.Floor((p.Y + reach) / Cell);
        for (int cx = x0; cx <= x1; cx++)
            for (int cz = z0; cz <= z1; cz++)
                if (_grid.TryGetValue((cx, cz), out var list))
                    foreach (int i in list) yield return i;
    }

    private void AddSolid(Vector2 p, float radius)
    {
        _solids.Add((p, MathF.Min(radius, MaxSolidRadius)));
        var key = ((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell));
        if (!_grid.TryGetValue(key, out var list)) _grid[key] = list = new List<int>();
        list.Add(_solids.Count - 1);
    }

    /// <summary>Raio contra as caixas que travam tiros. Devolve a distância do primeiro impacto.</summary>
    public static bool RayBox(Vector3 o, Vector3 d, ShotBlocker b, out float dist)
    {
        dist = 0;
        float tMin = 0f, tMax = float.PositiveInfinity;
        if (!Slab(o.X, d.X, b.MinX, b.MaxX, ref tMin, ref tMax)) return false;
        if (!Slab(o.Y, d.Y, b.Bottom, b.Top, ref tMin, ref tMax)) return false;
        if (!Slab(o.Z, d.Z, b.MinZ, b.MaxZ, ref tMin, ref tMax)) return false;
        dist = tMin;
        return true;
    }

    private static bool Slab(float o, float d, float min, float max, ref float tMin, ref float tMax)
    {
        if (MathF.Abs(d) < 1e-8f) return o >= min && o <= max;
        float t1 = (min - o) / d, t2 = (max - o) / d;
        if (t1 > t2) (t1, t2) = (t2, t1);
        tMin = MathF.Max(tMin, t1);
        tMax = MathF.Min(tMax, t2);
        return tMin <= tMax;
    }
}
