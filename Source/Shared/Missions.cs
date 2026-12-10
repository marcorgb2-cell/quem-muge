using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace QuemMuge.Shared;

/// <summary>Onde se faz uma missão.</summary>
public enum MissionTarget { Lake, Stream, Tree, DeadTree, Feature }

/// <summary>Como o animal se mexe durante a missão (igual para todos os jogadores).</summary>
public enum ActionStyle : byte { Eat, Drink, Wade, Scratch, Headbutt, Sleep, Mark, Dig, Sniff, Roll, Howl, Hop, Claw, Fish, Kick, Watch }

/// <summary>Uma mini-missão dos Animais.</summary>
public sealed record MissionDef(int Id, string Name, string Doing, MissionTarget Target, FeatureKind Feature,
    float Duration, ActionStyle Style, string[] Species, string Where);

/// <summary>
/// As 20 mini-missões. O servidor sorteia <see cref="PerRound"/> por Animal e por ronda (só esse
/// jogador as vê) e valida cada uma com <see cref="TargetNear"/>; o cliente usa a mesma função para
/// mostrar "E — …" quando o jogador está no sítio certo.
/// </summary>
public static class MissionCatalog
{
    public const int PerRound = 5;

    private static readonly string[] Herb = { "alpaca", "touro", "vaca", "corca", "burro", "cavalo", "veado", "lirili" };
    private static readonly string[] Canid = { "raposa", "husky", "shiba", "lobo" };
    private static string[] With(string[] a, params string[] more) => a.Concat(more).ToArray();

    public static readonly IReadOnlyList<MissionDef> All = new MissionDef[]
    {
        new(0, "Beber água no lago", "A beber água", MissionTarget.Lake, default, 4f, ActionStyle.Drink, null, "num lago"),
        new(1, "Refrescar-se no riacho", "A refrescar-se", MissionTarget.Stream, default, 4f, ActionStyle.Wade, null, "no riacho"),
        new(2, "Pastar na erva alta", "A pastar", MissionTarget.Feature, FeatureKind.TallGrassMeadow, 5f, ActionStyle.Eat, With(Herb, "macaco"), "num prado de erva alta"),
        new(3, "Comer bagas", "A comer bagas", MissionTarget.Feature, FeatureKind.BerryBush, 4f, ActionStyle.Eat,
            new[] { "alpaca", "corca", "burro", "veado", "lirili", "raposa", "husky", "shiba", "lobo", "macaco" }, "num arbusto com bagas vermelhas"),
        new(4, "Coçar-se numa árvore", "A coçar-se", MissionTarget.Tree, default, 4f, ActionStyle.Scratch, null, "encostado a uma árvore"),
        new(5, "Esfregar a cabeça numa árvore jovem", "A esfregar a cabeça", MissionTarget.Feature, FeatureKind.Sapling, 4f, ActionStyle.Headbutt, Herb, "numa árvore pequena"),
        new(6, "Dormir no local de descanso", "A dormir", MissionTarget.Feature, FeatureKind.RestSpot, 6f, ActionStyle.Sleep, null, "num local com musgo e fetos"),
        new(7, "Marcar território num cepo", "A marcar território", MissionTarget.Feature, FeatureKind.Stump, 3f, ActionStyle.Mark, With(Canid, "veado", "touro"), "junto a um cepo"),
        new(8, "Escavar uma toca", "A escavar", MissionTarget.Feature, FeatureKind.Burrow, 5f, ActionStyle.Dig, With(Canid, "macaco"), "numa toca (monte de terra)"),
        new(9, "Cheirar uma roda de cogumelos", "A cheirar", MissionTarget.Feature, FeatureKind.MushroomRing, 3f, ActionStyle.Sniff, null, "numa roda de cogumelos"),
        new(10, "Rebolar na lama", "A rebolar na lama", MissionTarget.Feature, FeatureKind.MudPit, 5f, ActionStyle.Roll, null, "num charco de lama"),
        new(11, "Tomar banho de pó", "A tomar banho de pó", MissionTarget.Feature, FeatureKind.DustPatch, 4f, ActionStyle.Roll, null, "numa zona de terra seca"),
        new(12, "Uivar no rochedo", "A uivar", MissionTarget.Feature, FeatureKind.RockFormation, 4f, ActionStyle.Howl, With(Canid, "macaco"), "junto às rochas grandes"),
        new(13, "Lamber a pedra de sal", "A lamber o sal", MissionTarget.Feature, FeatureKind.SaltLick, 4f, ActionStyle.Eat, Herb, "numa pedra de sal branca"),
        new(14, "Saltar o tronco caído", "A saltar", MissionTarget.Feature, FeatureKind.FallenLog, 2.5f, ActionStyle.Hop, null, "junto a um tronco caído"),
        new(15, "Arranhar um tronco caído", "A arranhar", MissionTarget.Feature, FeatureKind.FallenLog, 4f, ActionStyle.Claw, With(Canid, "macaco"), "junto a um tronco caído"),
        new(16, "Comer flores no prado", "A comer flores", MissionTarget.Feature, FeatureKind.FlowerMeadow, 4f, ActionStyle.Eat, With(Herb, "macaco"), "num prado de flores"),
        new(17, "Pescar no riacho", "A pescar", MissionTarget.Stream, default, 5f, ActionStyle.Fish, With(Canid, "macaco"), "no riacho"),
        new(18, "Derrubar um ramo seco", "A derrubar um ramo", MissionTarget.DeadTree, default, 3f, ActionStyle.Kick,
            new[] { "alpaca", "touro", "vaca", "burro", "cavalo", "veado", "lirili", "macaco" }, "numa árvore seca (sem folhas)"),
        new(19, "Vigiar do miradouro", "A vigiar", MissionTarget.Feature, FeatureKind.Lookout, 6f, ActionStyle.Watch, null, "no ponto mais alto (marco de pedras)"),
    };

    public static MissionDef Get(int id) => id >= 0 && id < All.Count ? All[id] : null;

    public static bool Allowed(MissionDef m, string speciesId) => m.Species == null || m.Species.Contains(speciesId);

    /// <summary>Distância extra (além dos raios) a que se pode fazer a missão.</summary>
    public const float Reach = 1.0f;
    /// <summary>Margem do servidor (atraso entre o que o jogador vê e a posição real).</summary>
    public const float ServerSlack = 0.4f;

    /// <summary>Margem até à orla da zona de jogo (lá fora ninguém chega).</summary>
    private static bool InPlay(Vector2 p, float margin = 0.5f) => p.Length() < WorldMap.PlayRadius - margin;

    /// <summary>Pontos onde a missão se pode fazer (para "o mais perto" e para saber se existe no mapa).</summary>
    private static IEnumerable<Vector2> Candidates(MissionDef m, WorldMap map)
    {
        switch (m.Target)
        {
            case MissionTarget.Lake:
                foreach (var l in map.Lakes) yield return l.Center;
                break;
            case MissionTarget.Stream:
                if (map.Stream != null)
                    foreach (var p in map.Stream.Points) if (InPlay(p, 1.5f)) yield return p;
                break;
            case MissionTarget.Tree:
            case MissionTarget.DeadTree:
                foreach (var o in map.Obstacles)
                    if (IsTreeFor(m, o) && InPlay(o.Position, 1.5f)) yield return o.Position;
                break;
            default:
                foreach (var f in map.Features)
                    if (f.Kind == m.Feature && InPlay(f.Position)) yield return f.Position;
                break;
        }
    }

    private static bool IsTreeFor(MissionDef m, Obstacle o) => m.Target == MissionTarget.DeadTree
        ? o.Kind == ObstacleKind.DeadTree
        : o.Kind is ObstacleKind.Tree or ObstacleKind.Pine or ObstacleKind.Twisted;

    /// <summary>A missão existe neste mapa (há pelo menos um sítio dentro da zona de jogo).</summary>
    public static bool Available(MissionDef m, WorldMap map) => Candidates(m, map).Any();

    /// <summary>Sítio mais perto onde a missão se pode fazer (para a indicação no painel).</summary>
    public static Vector2? Nearest(MissionDef m, WorldMap map, Vector2 from)
    {
        Vector2? best = null; float bd = float.MaxValue;
        if (m.Target == MissionTarget.Stream && map.Stream != null)
        {
            var pts = map.Stream.Points;
            for (int i = 0; i < pts.Count - 1; i++)
            {
                var q = WorldMap.ClosestOnSegment(from, pts[i], pts[i + 1]);
                if (!InPlay(q, 1.5f)) continue;
                float d = q.DistanceTo(from);
                if (d < bd) { bd = d; best = q; }
            }
            return best;
        }
        foreach (var c in Candidates(m, map))
        {
            var p = c;
            if (m.Target == MissionTarget.Lake)
            {
                var lake = map.Lakes.First(l => l.Center == c);
                var dir = from - c;
                p = c + (dir.LengthSquared() > 1e-6f ? dir.Normalized() : Vector2.Right) * (lake.Radius - 0.5f);
            }
            float d = p.DistanceTo(from);
            if (d < bd) { bd = d; best = p; }
        }
        return best;
    }

    /// <summary>
    /// Se um animal (raio <paramref name="radius"/>) em <paramref name="pos"/> pode fazer a missão,
    /// devolve o ponto para onde deve olhar; senão null. <paramref name="slack"/> dá folga ao servidor.
    /// </summary>
    public static Vector2? TargetNear(MissionDef m, WorldMap map, Vector2 pos, float radius, float slack = 0f)
    {
        float reach = radius + Reach + slack;
        switch (m.Target)
        {
            case MissionTarget.Lake:
                foreach (var l in map.Lakes)
                    if (pos.DistanceTo(l.Center) <= l.Radius + reach + 0.5f) return l.Center;
                return null;
            case MissionTarget.Stream:
            {
                if (map.Stream == null) return null;
                var pts = map.Stream.Points;
                for (int i = 0; i < pts.Count - 1; i++)
                {
                    var q = WorldMap.ClosestOnSegment(pos, pts[i], pts[i + 1]);
                    if (pos.DistanceTo(q) <= WaterStream.HalfWidth + reach - 0.3f && InPlay(q, 1f)) return q;
                }
                return null;
            }
            case MissionTarget.Tree:
            case MissionTarget.DeadTree:
                foreach (var o in map.Obstacles)
                    if (IsTreeFor(m, o) && pos.DistanceTo(o.Position) <= o.Radius + reach) return o.Position;
                return null;
        }
        foreach (var f in map.Features)
        {
            if (f.Kind != m.Feature) continue;
            switch (f.Kind)
            {
                case FeatureKind.FallenLog:
                {
                    var dir = new Vector2(MathF.Cos(f.Yaw), MathF.Sin(f.Yaw)) * (f.Scale / 2f);
                    var q = WorldMap.ClosestOnSegment(pos, f.Position - dir, f.Position + dir);
                    if (pos.DistanceTo(q) <= 0.35f + reach) return q;
                    break;
                }
                // Zonas: o animal tem de estar dentro (ou mesmo na borda).
                case FeatureKind.TallGrassMeadow or FeatureKind.FlowerMeadow or FeatureKind.MudPit or FeatureKind.DustPatch
                    or FeatureKind.RestSpot or FeatureKind.MushroomRing or FeatureKind.Lookout:
                    if (pos.DistanceTo(f.Position) <= f.Radius + radius * 0.5f + slack) return f.Position;
                    break;
                default:
                    if (pos.DistanceTo(f.Position) <= f.Radius + reach) return f.Position;
                    break;
            }
        }
        return null;
    }

    /// <summary>Sorteia as missões de um Animal: só as da sua espécie e que existem neste mapa.</summary>
    public static List<int> Pick(WorldMap map, string speciesId, Random rng, int count = PerRound)
    {
        var pool = All.Where(m => Allowed(m, speciesId) && Available(m, map)).Select(m => m.Id).ToList();
        for (int i = pool.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (pool[i], pool[j]) = (pool[j], pool[i]);
        }
        return pool.Take(count).OrderBy(i => i).ToList();
    }
}
