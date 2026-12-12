using System;
using System.Collections.Generic;
using Godot;

namespace QuemMuge.Shared;

/// <summary>
/// Elementos naturais com função (servem às mini-missões dos Animais). Cada um tem um número
/// fixo (<see cref="Feature.Id"/>) igual no servidor e em todos os jogadores.
/// </summary>
public enum FeatureKind
{
    BerryBush, FallenLog, Stump, Burrow, RockFormation, MudPit, DustPatch,
    MushroomRing, RestSpot, SaltLick, Lookout, Sapling, TallGrassMeadow, FlowerMeadow,
}

/// <summary>
/// Um elemento natural. Para um tronco caído, <see cref="Scale"/> é o comprimento e a direção é
/// (cos <see cref="Yaw"/>, sin <see cref="Yaw"/>) no plano X/Z.
/// </summary>
public readonly record struct Feature(int Id, FeatureKind Kind, Vector2 Position, float Radius, float Yaw, float Scale);

/// <summary>
/// Lago: margem pouco funda (dá para andar) e centro fundo (não se atravessa).
/// O terreno é escavado em bacia por <see cref="Shape"/>.
/// </summary>
public sealed class Lake
{
    public const float ShallowWidth = 1.6f, MaxDepth = 1.5f, ShoreBlend = 5f;
    public Vector2 Center { get; }
    public float Radius { get; }
    /// <summary>Altura da superfície da água.</summary>
    public float WaterLevel { get; }
    /// <summary>Raio da parte funda, que trava o movimento.</summary>
    public float DeepRadius => Radius - ShallowWidth;

    public Lake(Vector2 center, float radius, float waterLevel) { Center = center; Radius = radius; WaterLevel = waterLevel; }

    public bool Contains(Vector2 p, float extra) => p.DistanceSquaredTo(Center) < (Radius + extra) * (Radius + extra);

    public float Shape(float x, float z, float h)
    {
        float dx = x - Center.X, dz = z - Center.Y, outer = Radius + ShoreBlend;
        float d2 = dx * dx + dz * dz;
        if (d2 >= outer * outer) return h;
        float d = MathF.Sqrt(d2);
        float edge = WaterLevel - 0.05f;
        if (d < Radius) return edge - MaxDepth * WorldMap.Smooth((Radius - d) / (Radius * 0.7f));
        return edge + (h - edge) * WorldMap.Smooth((d - Radius) / ShoreBlend);
    }
}

/// <summary>Riacho pouco fundo (atravessa-se a pé) que corre da orla do mapa até ao lago grande.</summary>
public sealed class WaterStream
{
    public const float HalfWidth = 1.4f, Depth = 0.35f, BankBlend = 2.8f;
    public IReadOnlyList<Vector2> Points => _points;
    /// <summary>Altura da água em cada ponto (desce sempre em direção ao lago).</summary>
    public IReadOnlyList<float> Levels => _levels;
    private readonly Vector2[] _points;
    private readonly float[] _levels;
    private readonly float _minX, _maxX, _minZ, _maxZ;

    public WaterStream(Vector2[] points, float[] levels)
    {
        _points = points; _levels = levels;
        float reach = HalfWidth + BankBlend;
        _minX = _minZ = float.MaxValue; _maxX = _maxZ = float.MinValue;
        foreach (var p in points)
        {
            _minX = MathF.Min(_minX, p.X - reach); _maxX = MathF.Max(_maxX, p.X + reach);
            _minZ = MathF.Min(_minZ, p.Y - reach); _maxZ = MathF.Max(_maxZ, p.Y + reach);
        }
    }

    /// <summary>Distância ao eixo do riacho, com a altura da água e a posição ao longo dele (0..1).</summary>
    public float DistanceTo(Vector2 p, out float level, out float along)
    {
        float best = float.MaxValue; level = 0; along = 0;
        for (int i = 0; i < _points.Length - 1; i++)
        {
            Vector2 a = _points[i], ab = _points[i + 1] - a;
            float t = Math.Clamp((p - a).Dot(ab) / MathF.Max(1e-6f, ab.LengthSquared()), 0f, 1f);
            float d = p.DistanceTo(a + ab * t);
            if (d >= best) continue;
            best = d;
            level = _levels[i] + (_levels[i + 1] - _levels[i]) * t;
            along = (i + t) / (_points.Length - 1);
        }
        return best;
    }

    public float DistanceTo(Vector2 p) => DistanceTo(p, out _, out _);

    public float Shape(float x, float z, float h)
    {
        if (x < _minX || x > _maxX || z < _minZ || z > _maxZ) return h;
        float dist = DistanceTo(new Vector2(x, z), out float level, out _);
        if (dist >= HalfWidth + BankBlend) return h;
        float bed = level - 0.06f;
        if (dist < HalfWidth) bed -= Depth * (1f - dist * dist / (HalfWidth * HalfWidth));
        float w = dist <= HalfWidth ? 1f : 1f - WorldMap.Smooth((dist - HalfWidth) / BankBlend);
        return h + (bed - h) * w;
    }
}

/// <summary>
/// Cabana do Caçador: sítio fixo (a norte do mapa), porta virada para o centro, interior com a
/// zona de recarga. As paredes travam o movimento e os tiros; a porta só deixa passar Caçadores.
/// Coordenadas "locais" = posição relativa ao centro da cabana (X para a direita, Z para a porta).
/// </summary>
public sealed class Cabin
{
    public static readonly Vector2 FixedCenter = new(0f, -50f);
    public const float HalfWidth = 3f, HalfDepth = 2.5f, WallHeight = 2.6f, RidgeHeight = 4.1f;
    public const float DoorHalfWidth = 0.6f, DoorHeight = 2.1f, WallHalfThickness = 0.17f;
    public const float PorchDepth = 1.8f;
    /// <summary>Chão plano até este raio; depois volta ao relevo natural até <see cref="BlendRadius"/>.</summary>
    public const float FlatRadius = 7.5f, BlendRadius = 12f;
    public const float ReloadRadius = 1.0f;
    public static readonly Vector2 ReloadLocal = new(1.5f, -1.2f);
    /// <summary>Onde nascem os Caçadores (alinhados com a porta, virados para fora).</summary>
    public static readonly Vector2[] SpawnsLocal =
        { new(0f, 1.3f), new(-1f, 1.2f), new(1f, 1.2f), new(0f, 0.2f), new(-1f, 0.2f), new(1f, 0.2f) };
    public const float HunterSpawnYaw = MathF.PI;
    /// <summary>Móveis sólidos: lareira, mesa e caixa das munições.</summary>
    public static readonly (Vector2 Local, float Radius)[] Furniture =
        { (new(-2.4f, -1.95f), 0.45f), (new(-2.0f, -0.2f), 0.55f), (new(2.25f, -1.85f), 0.45f) };
    /// <summary>Lenha encostada à parede esquerda, cepo de rachar lenha e barril (lá fora, sólidos).</summary>
    public static readonly (Vector2 Local, float Radius)[] OutsideSolids =
    {
        (new(-3.7f, -1.2f), 0.38f), (new(-3.7f, -0.4f), 0.38f), (new(-3.7f, 0.4f), 0.38f), (new(-3.7f, 1.2f), 0.38f),
        (new(-4.4f, 3.3f), 0.3f), (new(3.7f, 2.0f), 0.33f),
    };
    public static readonly Vector2[] PorchPostsLocal = { new(-2.85f, HalfDepth + PorchDepth - 0.05f), new(2.85f, HalfDepth + PorchDepth - 0.05f) };

    public Vector2 Center { get; }
    /// <summary>Altura do chão (plano) da cabana e do terreiro à volta.</summary>
    public float Floor { get; }
    public Vector2 DoorCenter => Center + new Vector2(0f, HalfDepth);
    public Vector2 ReloadZone => Center + ReloadLocal;

    public Cabin(Vector2 center, float floor) { Center = center; Floor = floor; }

    public Vector2 HunterSpawn(int index)
    {
        int n = SpawnsLocal.Length;
        return Center + SpawnsLocal[index % n] + new Vector2(0.25f * (index / n % 2), 0f);
    }

    public bool Contains(Vector2 p, float margin)
    {
        Vector2 l = p - Center;
        return MathF.Abs(l.X) < HalfWidth + margin && MathF.Abs(l.Y) < HalfDepth + margin;
    }

    public bool InReloadZone(Vector2 p) => p.DistanceTo(ReloadZone) <= ReloadRadius;

    public float Shape(float x, float z, float h)
    {
        float dx = x - Center.X, dz = z - Center.Y, d2 = dx * dx + dz * dz;
        if (d2 >= BlendRadius * BlendRadius) return h;
        float d = MathF.Sqrt(d2);
        if (d <= FlatRadius) return Floor;
        return Floor + (h - Floor) * WorldMap.Smooth((d - FlatRadius) / (BlendRadius - FlatRadius));
    }

    /// <summary>Paredes (local), na ordem: fundo, esquerda, direita, frente esq., frente dir., porta.</summary>
    public static readonly (Vector2 A, Vector2 B, bool Door)[] WallsLocal =
    {
        (new(-HalfWidth, -HalfDepth), new(HalfWidth, -HalfDepth), false),
        (new(-HalfWidth, -HalfDepth), new(-HalfWidth, HalfDepth), false),
        (new(HalfWidth, -HalfDepth), new(HalfWidth, HalfDepth), false),
        (new(-HalfWidth, HalfDepth), new(-DoorHalfWidth, HalfDepth), false),
        (new(DoorHalfWidth, HalfDepth), new(HalfWidth, HalfDepth), false),
        (new(-DoorHalfWidth, HalfDepth), new(DoorHalfWidth, HalfDepth), true),
    };

    internal void Build(List<Wall> walls, List<ShotBlocker> blockers, Action<Vector2, float> solid)
    {
        foreach (var (a, b, door) in WallsLocal)
            walls.Add(new Wall(Center + a, Center + b, WallHalfThickness, door));
        foreach (var (p, r) in Furniture) solid(Center + p, r);
        foreach (var (p, r) in OutsideSolids) solid(Center + p, r);
        foreach (var p in PorchPostsLocal) solid(Center + p, 0.12f);

        const float t = WallHalfThickness, o = 0.2f;
        float bottom = Floor - 0.5f, top = Floor + WallHeight;
        void Box(float x0, float x1, float z0, float z1, float y0, float y1) =>
            blockers.Add(new ShotBlocker(Center.X + x0, Center.X + x1, Center.Y + z0, Center.Y + z1, y0, y1));
        Box(-HalfWidth - o, HalfWidth + o, -HalfDepth - t, -HalfDepth + t, bottom, top);           // fundo
        Box(-HalfWidth - t, -HalfWidth + t, -HalfDepth - o, HalfDepth + o, bottom, top);           // esquerda
        Box(HalfWidth - t, HalfWidth + t, -HalfDepth - o, HalfDepth + o, bottom, top);             // direita
        Box(-HalfWidth - o, -DoorHalfWidth, HalfDepth - t, HalfDepth + t, bottom, top);            // frente
        Box(DoorHalfWidth, HalfWidth + o, HalfDepth - t, HalfDepth + t, bottom, top);
        Box(-DoorHalfWidth, DoorHalfWidth, HalfDepth - t, HalfDepth + t, Floor + DoorHeight, top); // por cima da porta
        Box(-HalfWidth - 0.4f, HalfWidth + 0.4f, -HalfDepth - 0.6f, HalfDepth + 0.6f, top, Floor + RidgeHeight); // telhado
        Box(-2.85f, -2.05f, -2.45f, -1.65f, Floor, Floor + RidgeHeight + 0.8f);                   // chaminé
    }
}

public sealed partial class WorldMap
{
    public Cabin Cabin { get; private set; }
    public IReadOnlyList<Lake> Lakes => _lakes;
    public WaterStream Stream { get; private set; }
    public IReadOnlyList<Feature> Features => _features;

    private readonly List<Lake> _lakes = new();
    private readonly List<Feature> _features = new();

    public static float Smooth(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// <summary>True se o ponto está na água (lago ou riacho), com uma margem extra.</summary>
    public bool InWater(Vector2 p, float extra = 0f)
    {
        foreach (var lake in _lakes) if (lake.Contains(p, extra)) return true;
        return Stream != null && Stream.DistanceTo(p) < WaterStream.HalfWidth + extra;
    }

    private void Generate(Random rng)
    {
        float Rand(float a, float b) => a + (float)rng.NextDouble() * (b - a);
        Vector2 Polar(float a, float r) => new(MathF.Cos(a) * r, MathF.Sin(a) * r);
        Vector2 RandPoint(float maxR) => Polar(Rand(0, MathF.Tau), maxR * MathF.Sqrt((float)rng.NextDouble()));
        float AngleDiff(float a, float b) => MathF.Abs(Mathf.Wrap(a - b, -MathF.PI, MathF.PI));

        // ---------- 1) Cabana (sítio fixo a norte) ----------
        Vector2 cc = Cabin.FixedCenter;
        float floor = 0;
        for (int i = 0; i < 9; i++) floor += BaseHeight(cc.X + (i % 3 - 1) * 4f, cc.Y + (i / 3 - 1) * 4f);
        Cabin = new Cabin(cc, floor / 9f);
        Cabin.Build(_walls, _blockers, AddSolid);

        // ---------- 2) Regiões: zona húmida (sul) e zona rochosa (de lado, longe da cabana) ----------
        float cabinAngle = MathF.Atan2(cc.Y, cc.X);
        float aW = MathF.PI / 2f + Rand(-1.1f, 1.1f);
        float sideR = rng.NextDouble() < 0.5 ? -1f : 1f;
        float aR = aW + sideR * Rand(1.8f, 2.3f);
        if (AngleDiff(aR, cabinAngle) < 1.2f) aR = aW - sideR * Rand(1.8f, 2.3f);

        // ---------- 3) Lagos e riacho ----------
        Lake MakeLake(Vector2 c, float r)
        {
            float level = BaseHeight(c.X, c.Y);
            foreach (float ring in new[] { r, r + 2.5f, r + Lake.ShoreBlend })
                for (int i = 0; i < 16; i++)
                {
                    var q = c + Polar(i * MathF.Tau / 16f, ring);
                    level = MathF.Min(level, BaseHeight(q.X, q.Y));
                }
            return new Lake(c, r, level - 0.12f);
        }
        var c1 = Polar(aW, Rand(34f, 40f));
        float r1 = Rand(7.5f, 9f);
        _lakes.Add(MakeLake(c1, r1));
        float side2 = rng.NextDouble() < 0.5 ? -1f : 1f;
        float a2 = aW + side2 * Rand(0.55f, 0.8f);
        for (int tries = 0; tries < 12; tries++, a2 += side2 * 0.12f)
        {
            var c2 = Polar(a2, Rand(23f, 28f));
            float r2 = Rand(4.5f, 5.5f);
            if (c2.DistanceTo(c1) < r1 + r2 + 10f) continue;
            _lakes.Add(MakeLake(c2, r2));
            break;
        }
        {
            float aS = aW - side2 * Rand(0.35f, 0.6f);
            Vector2 start = Polar(aS, PlayRadius + 6f);
            Vector2 dir = (c1 - start).Normalized();
            Vector2 end = c1 - dir * (r1 - 0.5f);
            Vector2 perp = new(-dir.Y, dir.X);
            const int n = 13;
            float amp = Rand(2.5f, 4.5f), ph = Rand(0, MathF.Tau);
            var pts = new Vector2[n];
            var raw = new float[n];
            for (int i = 0; i < n; i++)
            {
                float t = i / (n - 1f);
                pts[i] = start.Lerp(end, t) + perp * (MathF.Sin(t * MathF.Tau * 1.1f + ph) * amp * MathF.Sin(t * MathF.PI));
                raw[i] = BaseHeight(pts[i].X, pts[i].Y);
            }
            var levels = new float[n];
            levels[n - 1] = _lakes[0].WaterLevel;
            for (int i = n - 2; i >= 0; i--)
            {
                float smooth = (raw[Math.Max(0, i - 1)] + raw[i] + raw[Math.Min(n - 1, i + 1)]) / 3f;
                levels[i] = MathF.Max(smooth - 0.3f, levels[i + 1] + 0.03f);
            }
            Stream = new WaterStream(pts, levels);
        }

        // ---------- Regras de colocação ----------
        bool SpotOk(Vector2 p, float radius, float free, float waterMargin = 1.5f)
        {
            float len = p.Length();
            if (len + radius > PlayRadius - 3f || len - radius < 12f) return false;
            if (p.DistanceTo(Cabin.Center) < Cabin.BlendRadius + radius) return false;
            if (InWater(p, radius + waterMargin)) return false;
            if (!IsFree(p, free)) return false;
            foreach (var f in _features)
                if (p.DistanceTo(f.Position) < f.Radius + radius + 1.2f) return false;
            return true;
        }
        void AddFeature(FeatureKind kind, Vector2 p, float radius, float yaw = 0f, float scale = 1f) =>
            _features.Add(new Feature(_features.Count, kind, p, radius, yaw, scale));
        void AddObstacle(ObstacleKind kind, int variant, Vector2 p, float radius, float yaw, float scale)
        {
            if (kind == ObstacleKind.Rock) radius = RockRadius(variant, scale); // tamanho real do modelo
            _obstacles.Add(new Obstacle(kind, variant, p, radius, yaw, scale));
            AddSolid(SolidCenter(kind, variant, p, yaw, scale), radius);
        }
        Vector2? Find(Func<Vector2> where, float radius, float free, float waterMargin = 1.5f, int tries = 40)
        {
            for (int i = 0; i < tries; i++)
            {
                var p = where();
                if (SpotOk(p, radius, free, waterMargin)) return p;
            }
            return null;
        }

        // ---------- 4) Zona rochosa: formações, miradouro, tocas, pedra de sal ----------
        Vector2 rocky = Polar(aR, Rand(40f, 47f));
        var formations = new List<Vector2>();
        for (int f = 0; f < 3; f++)
        {
            if (Find(() => rocky + RandPoint(12f), 3.6f, 3.2f) is not Vector2 p) continue;
            float big = Rand(1.9f, 2.5f);
            AddObstacle(ObstacleKind.Rock, rng.Next(3), p, 0.9f * big, Rand(0, MathF.Tau), big);
            int k = rng.Next(3, 6);
            for (int i = 0; i < k; i++)
            {
                float s = Rand(0.9f, 1.5f);
                var q = p + Polar(i * MathF.Tau / k + Rand(-0.3f, 0.3f), Rand(2.2f, 3.0f));
                if (!InWater(q, 1f)) AddObstacle(ObstacleKind.Rock, rng.Next(3), q, 0.9f * s, Rand(0, MathF.Tau), s);
            }
            AddFeature(FeatureKind.RockFormation, p, 3.6f);
            formations.Add(p);
        }
        {
            Vector2 best = Vector2.Zero; float bestH = float.MinValue;
            for (int i = 0; i < 40; i++)
            {
                var p = rocky + RandPoint(15f);
                if (!SpotOk(p, 2.5f, 2.5f)) continue;
                float h = BaseHeight(p.X, p.Y);
                if (h > bestH) { bestH = h; best = p; }
            }
            if (bestH > float.MinValue)
            {
                AddObstacle(ObstacleKind.Rock, rng.Next(3), best + Polar(Rand(0, MathF.Tau), 2.3f), 0.9f * 1.5f, Rand(0, MathF.Tau), 1.5f);
                AddFeature(FeatureKind.Lookout, best, 2.5f);
            }
        }
        foreach (var f in formations)
            if (Find(() => f + Polar(Rand(0, MathF.Tau), Rand(4.6f, 6f)), 0.9f, 1.0f) is Vector2 p)
                AddFeature(FeatureKind.Burrow, p, 0.9f, Rand(0, MathF.Tau));
        if (Find(() => rocky + RandPoint(15f), 0.6f, 1.0f) is Vector2 salt1)
        {
            AddSolid(salt1, 0.5f);
            AddFeature(FeatureKind.SaltLick, salt1, 0.6f, Rand(0, MathF.Tau));
        }

        // ---------- 5) Bosques de vários tipos e árvores soltas ----------
        void TryAddObstacle(ObstacleKind kind, Vector2 p, float radius, float scale)
        {
            if (p.Length() > PlayRadius + 8f) return;
            if (p.Length() < 10f) return; // centro livre
            if (p.DistanceTo(Cabin.Center) < Cabin.BlendRadius) return;
            if (InWater(p, radius + 1.5f)) return;
            foreach (var o in _obstacles)
                if (p.DistanceTo(SolidCenter(o)) < o.Radius + radius + 2.2f) return; // passagem entre obstáculos
            int variant = kind == ObstacleKind.Rock ? rng.Next(3) : rng.Next(5);
            AddObstacle(kind, variant, p, radius, Rand(0, MathF.Tau), scale);
        }

        // 0 pinhal, 1 folhosas, 2 árvores torcidas, 3 misto
        int[] groveTypes = { 0, 0, 0, 1, 1, 1, 2, 2, 3 };
        var groves = new List<Vector2>();
        foreach (int type in groveTypes)
        {
            Vector2 c = Vector2.Zero; bool ok = false;
            for (int t = 0; t < 30 && !ok; t++)
            {
                c = RandPoint(PlayRadius - 10f);
                ok = c.Length() > 16f && c.DistanceTo(Cabin.Center) > 16f && !InWater(c, 8f) && c.DistanceTo(rocky) > 12f;
            }
            if (!ok) continue;
            groves.Add(c);
            int n = rng.Next(7, 13);
            for (int i = 0; i < n; i++)
            {
                var p = c + new Vector2(Rand(-11, 11), Rand(-11, 11));
                double k = rng.NextDouble();
                var kind = type switch
                {
                    0 => k < 0.88 ? ObstacleKind.Pine : ObstacleKind.Tree,
                    1 => k < 0.85 ? ObstacleKind.Tree : k < 0.95 ? ObstacleKind.Pine : ObstacleKind.DeadTree,
                    2 => k < 0.7 ? ObstacleKind.Twisted : ObstacleKind.Tree,
                    _ => k < 0.35 ? ObstacleKind.Tree : k < 0.6 ? ObstacleKind.Pine : k < 0.85 ? ObstacleKind.Twisted : ObstacleKind.DeadTree,
                };
                TryAddObstacle(kind, p, 0.55f, Rand(0.9f, 1.3f));
            }
        }
        for (int i = 0; i < 26; i++)
        {
            double k = rng.NextDouble();
            var kind = k < 0.4 ? ObstacleKind.Tree : k < 0.62 ? ObstacleKind.Pine : k < 0.72 ? ObstacleKind.Twisted : k < 0.84 ? ObstacleKind.DeadTree : ObstacleKind.Rock;
            float scale = kind == ObstacleKind.Rock ? Rand(0.8f, 1.6f) : Rand(0.9f, 1.25f);
            float radius = kind == ObstacleKind.Rock ? 0.9f * scale : 0.55f;
            TryAddObstacle(kind, RandPoint(PlayRadius + 6f), radius, scale);
        }
        // Árvores na orla (colinas) para fechar o horizonte.
        for (int i = 0; i < 70; i++)
        {
            var p = Polar(Rand(0, MathF.Tau), Rand(PlayRadius + 2f, HalfSize - 3f));
            var kind = rng.NextDouble() < 0.5 ? ObstacleKind.Pine : ObstacleKind.Tree;
            int variant = rng.Next(5);
            float yaw = Rand(0, MathF.Tau), scale = Rand(1.0f, 1.5f);
            if (Stream.DistanceTo(p) < WaterStream.HalfWidth + 1.5f) continue;
            AddObstacle(kind, variant, p, 0.55f, yaw, scale);
        }

        // ---------- 6) Elementos naturais com função ----------
        Vector2 NearGroveAt(float min, float max) =>
            groves.Count == 0 ? RandPoint(PlayRadius - 12f) : groves[rng.Next(groves.Count)] + Polar(Rand(0, MathF.Tau), Rand(min, max));
        Vector2 Open() => RandPoint(PlayRadius - 10f);
        bool FarFromGroves(Vector2 p, float d) { foreach (var g in groves) if (p.DistanceTo(g) < d) return false; return true; }

        for (int i = 0; i < 5; i++)
            if (Find(() => NearGroveAt(9f, 15f), 0.4f, 0.9f) is Vector2 p)
            {
                AddObstacle(ObstacleKind.Tree, rng.Next(5), p, 0.22f, Rand(0, MathF.Tau), Rand(0.42f, 0.55f));
                AddFeature(FeatureKind.Sapling, p, 0.4f);
            }
        for (int i = 0; i < 6; i++)
        {
            float len = Rand(3.5f, 5f), r = Rand(0.26f, 0.34f), yaw = Rand(0, MathF.Tau);
            var dir = new Vector2(MathF.Cos(yaw), MathF.Sin(yaw));
            for (int t = 0; t < 40; t++)
            {
                var mid = NearGroveAt(6f, 14f);
                Vector2 a = mid - dir * (len / 2f), b = mid + dir * (len / 2f);
                if (!SpotOk(mid, len / 2f, 1.0f) || !IsFree(a, 0.9f) || !IsFree(b, 0.9f) || InWater(a, 1.5f) || InWater(b, 1.5f)) continue;
                _walls.Add(new Wall(a, b, r, false));
                AddFeature(FeatureKind.FallenLog, mid, len / 2f, yaw, len);
                break;
            }
        }
        for (int i = 0; i < 6; i++)
            if (Find(() => NearGroveAt(4f, 12f), 0.5f, 0.8f) is Vector2 p)
            {
                AddSolid(p, 0.42f);
                AddFeature(FeatureKind.Stump, p, 0.5f, Rand(0, MathF.Tau));
            }
        for (int i = 0; i < 8; i++)
            if (Find(() => i % 2 == 0 ? NearGroveAt(9f, 15f) : Open(), 1.0f, 1.3f) is Vector2 p)
            {
                float s = Rand(1.05f, 1.35f);
                AddSolid(p, BushRadiusPerScale * s);
                AddFeature(FeatureKind.BerryBush, p, BushRadiusPerScale * s, Rand(0, MathF.Tau), s);
            }
        for (int i = 0; i < 2; i++)
            if (Find(() => NearGroveAt(8f, 13f), 0.9f, 1.0f) is Vector2 p)
                AddFeature(FeatureKind.Burrow, p, 0.9f, Rand(0, MathF.Tau));
        for (int i = 0; i < 4; i++)
            if (Find(() => NearGroveAt(3f, 9f), 1.4f, 1.6f) is Vector2 p)
                AddFeature(FeatureKind.MushroomRing, p, 1.4f);
        for (int i = 0; i < 4; i++)
            if (Find(() => NearGroveAt(3f, 9f), 2.2f, 2.0f, tries: 80) is Vector2 p)
                AddFeature(FeatureKind.RestSpot, p, 2.2f);
        for (int i = 0; i < 3; i++)
        {
            Func<Vector2> where = i < 2
                ? () => c1 + Polar(Rand(0, MathF.Tau), r1 + Rand(3.2f, 5f))
                : () => { var s = Stream.Points[rng.Next(3, Stream.Points.Count - 3)]; return s + Polar(Rand(0, MathF.Tau), Rand(4.5f, 6f)); };
            if (Find(where, 2.4f, 1.5f, waterMargin: 0.3f) is Vector2 p) AddFeature(FeatureKind.MudPit, p, 2.4f);
        }
        for (int i = 0; i < 3; i++)
            if (Find(() => { var p = Open(); return FarFromGroves(p, 13f) ? p : new Vector2(999, 999); }, 2.4f, 2.0f) is Vector2 p)
                AddFeature(FeatureKind.DustPatch, p, 2.4f);
        if (Find(() => { var p = Open(); return FarFromGroves(p, 10f) ? p : new Vector2(999, 999); }, 0.6f, 1.0f) is Vector2 salt2)
        {
            AddSolid(salt2, 0.5f);
            AddFeature(FeatureKind.SaltLick, salt2, 0.6f, Rand(0, MathF.Tau));
        }
        for (int i = 0; i < 3; i++)
            if (Find(() => { var p = Open(); return FarFromGroves(p, 12f) ? p : new Vector2(999, 999); }, 5.5f, 2.0f, tries: 80) is Vector2 p)
                AddFeature(FeatureKind.TallGrassMeadow, p, 5.5f);
        for (int i = 0; i < 3; i++)
            if (Find(() => { var p = Open(); return FarFromGroves(p, 10f) ? p : new Vector2(999, 999); }, 5f, 2.0f, tries: 80) is Vector2 p)
                AddFeature(FeatureKind.FlowerMeadow, p, 5f);

        // ---------- 7) Decoração ----------
        bool DecorOk(DecorKind kind, Vector2 p)
        {
            if (p.Length() > PlayRadius + 4f) return false;
            if (p.DistanceTo(Cabin.Center) < 8.5f) return false; // terreiro da cabana
            if (kind is not (DecorKind.Reed or DecorKind.Plant) && InWater(p, 0.3f)) return false;
            if (kind is DecorKind.Grass or DecorKind.TallGrass or DecorKind.Flowers or DecorKind.Clover or DecorKind.Bush)
                foreach (var f in _features)
                    if (f.Kind is FeatureKind.MudPit or FeatureKind.DustPatch or FeatureKind.RestSpot && p.DistanceTo(f.Position) < f.Radius * 0.85f)
                        return false;
            return true;
        }
        void AddDecor(DecorKind kind, int count, int variants, float minS, float maxS, Func<Vector2> where)
        {
            for (int i = 0; i < count; i++)
            {
                var p = where();
                int variant = rng.Next(variants);
                float yaw = Rand(0, MathF.Tau), scale = Rand(minS, maxS);
                if (DecorOk(kind, p)) _decor.Add(new Decor(kind, variant, p, yaw, scale));
            }
        }
        Vector2 NearGrove() => groves.Count == 0 ? RandPoint(PlayRadius) : groves[rng.Next(groves.Count)] + new Vector2(Rand(-16, 16), Rand(-16, 16));
        Vector2 InDisk(Vector2 c, float r) => c + RandPoint(r);
        Vector2 Ring(Vector2 c, float r0, float r1) => c + Polar(Rand(0, MathF.Tau), Rand(r0, r1));

        AddDecor(DecorKind.Grass, 9000, 2, 0.8f, 1.4f, () => RandPoint(PlayRadius + 4f));
        AddDecor(DecorKind.TallGrass, 1400, 2, 0.9f, 1.4f, () => RandPoint(PlayRadius + 4f));
        AddDecor(DecorKind.Clover, 500, 2, 0.8f, 1.3f, () => RandPoint(PlayRadius));
        AddDecor(DecorKind.Flowers, 450, 2, 0.8f, 1.2f, () => RandPoint(PlayRadius));
        AddDecor(DecorKind.Bush, 110, 2, 0.9f, 1.6f, NearGrove);
        AddDecor(DecorKind.Fern, 160, 1, 0.8f, 1.4f, NearGrove);
        AddDecor(DecorKind.Mushroom, 60, 2, 0.8f, 1.3f, NearGrove);
        AddDecor(DecorKind.Pebble, 120, 5, 0.6f, 1.2f, () => RandPoint(PlayRadius));

        foreach (var f in _features)
        {
            switch (f.Kind)
            {
                case FeatureKind.TallGrassMeadow:
                    AddDecor(DecorKind.TallGrass, 150, 2, 1.0f, 1.5f, () => InDisk(f.Position, f.Radius)); break;
                case FeatureKind.FlowerMeadow:
                    AddDecor(DecorKind.Flowers, 110, 2, 0.8f, 1.3f, () => InDisk(f.Position, f.Radius));
                    AddDecor(DecorKind.Clover, 40, 2, 0.8f, 1.3f, () => InDisk(f.Position, f.Radius)); break;
                case FeatureKind.MushroomRing:
                    for (int i = 0; i < 11; i++)
                    {
                        var p = f.Position + Polar(i * MathF.Tau / 11f + Rand(-0.15f, 0.15f), f.Radius * Rand(0.85f, 1.05f));
                        _decor.Add(new Decor(DecorKind.Mushroom, rng.Next(2), p, Rand(0, MathF.Tau), Rand(1.0f, 1.5f)));
                    }
                    break;
                case FeatureKind.RestSpot:
                    AddDecor(DecorKind.Fern, 9, 1, 1.0f, 1.5f, () => Ring(f.Position, f.Radius + 0.2f, f.Radius + 1.0f)); break;
                case FeatureKind.RockFormation:
                    AddDecor(DecorKind.Pebble, 8, 5, 0.8f, 1.4f, () => Ring(f.Position, 2.5f, 4.5f));
                    AddDecor(DecorKind.Fern, 4, 1, 0.9f, 1.3f, () => Ring(f.Position, 2.8f, 4.2f)); break;
                case FeatureKind.Burrow:
                    AddDecor(DecorKind.Pebble, 4, 5, 0.7f, 1.1f, () => Ring(f.Position, 0.8f, 1.6f)); break;
            }
        }
        foreach (var lake in _lakes)
        {
            AddDecor(DecorKind.Reed, (int)(lake.Radius * 9), 1, 0.8f, 1.3f, () => Ring(lake.Center, lake.Radius - 1.1f, lake.Radius + 0.8f));
            AddDecor(DecorKind.Plant, (int)(lake.Radius * 4), 2, 0.8f, 1.3f, () => Ring(lake.Center, lake.Radius + 0.4f, lake.Radius + 3f));
        }
        for (int i = 0; i < Stream.Points.Count - 1; i++)
        {
            Vector2 a = Stream.Points[i], b = Stream.Points[i + 1], perp = (b - a).Normalized().Orthogonal();
            Vector2 Bank(float min, float max) => a.Lerp(b, Rand(0, 1)) + perp * (rng.NextDouble() < 0.5 ? -1 : 1) * Rand(min, max);
            AddDecor(DecorKind.Reed, 4, 1, 0.8f, 1.2f, () => Bank(WaterStream.HalfWidth - 0.3f, WaterStream.HalfWidth + 0.7f));
            AddDecor(DecorKind.Plant, 2, 2, 0.8f, 1.2f, () => Bank(WaterStream.HalfWidth + 0.6f, WaterStream.HalfWidth + 2.2f));
            AddDecor(DecorKind.Pebble, 3, 5, 0.8f, 1.3f, () => Bank(WaterStream.HalfWidth + 0.2f, WaterStream.HalfWidth + 1.2f));
        }

        // Arbustos sólidos (pedido do utilizador): ninguém fica escondido dentro deles.
        foreach (var d in _decor)
            if (d.Kind == DecorKind.Bush) AddSolid(d.Position, BushRadiusPerScale * d.Scale);
    }
}
