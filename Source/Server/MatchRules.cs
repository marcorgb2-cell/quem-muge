using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using QuemMuge.Shared;
using QuemMuge.Shared.Audio;
using QuemMuge.Shared.Net;

namespace QuemMuge.Server;

/// <summary>Um NPC (animal controlado pelo servidor).</summary>
public sealed class SimNpc
{
    public int Index;
    public int Id => NetConfig.NpcIdBase + Index;
    public string SpeciesId;
    public int Variant;
    public MoverState State;
    public MoverParams Params;
    public NpcBrain Brain;
}

/// <summary>Resultado de um tiro (também enviado a todos para o efeito e o som).</summary>
public readonly record struct ShotResult(int ShooterId, Vector3 From, Vector3 To, HitKind Kind, int TargetId);

/// <summary>
/// Regras de uma ronda, com autoridade do servidor: NPCs, tiros (com compensação do atraso
/// da rede), tempo (±), pontuação dos Animais por barulho perto do Caçador e fim da ronda.
/// </summary>
public sealed partial class MatchRules
{
    public const float ShotCooldown = 0.9f;
    public const float MaxShotRange = 150f;
    /// <summary>Máximo de pontos por segundo (limite pedido: "com teto por segundo").</summary>
    public const float PointsPerSecond = 10f;
    /// <summary>Quanto o servidor pode "voltar atrás" para ver o que o Caçador via quando disparou.</summary>
    public const float MaxRewind = 0.5f;
    public const float HistoryStep = 0.05f;
    public const float HitboxScale = 1.15f;
    /// <summary>Segundos entre cocos do mesmo Animal.</summary>
    public const float PoopCooldown = 4f;
    /// <summary>Intervalo (s) entre sons de NPCs de cada espécie: um NPC da manada faz o som gravado.</summary>
    public const float NpcCallMin = 10f, NpcCallMax = 25f;

    public GameSimulation Sim { get; }
    public MatchSettings Settings { get; }
    public List<SimNpc> Npcs { get; } = new();
    public float TimeLeft { get; private set; }
    public Winner Winner { get; private set; } = Winner.None;
    public string EndReason { get; private set; } = "";
    /// <summary>Pontos desta ronda (só Animais).</summary>
    public Dictionary<int, float> Scores { get; } = new();
    /// <summary>Animais apanhados nesta ronda.</summary>
    public HashSet<int> Caught { get; } = new();
    public List<Outgoing> Outbox { get; } = new();
    public int NpcHits { get; private set; }
    /// <summary>Estatísticas da ronda (ecrã de resultados).</summary>
    public int ShotsFired { get; private set; }
    public float Elapsed { get; private set; }
    /// <summary>Animais encontrados: quem, por que Caçador e a que segundo da ronda.</summary>
    public List<(int id, int by, float at)> CaughtLog { get; } = new();

    private readonly Func<int, bool> _isAway;
    private readonly Random _rng;
    private readonly Dictionary<int, double> _lastShot = new();
    private readonly Dictionary<int, double> _lastPoop = new();
    private int _poopSeq;
    public int PoopsDropped { get; private set; }
    /// <summary>Sons de NPCs enviados nesta ronda (testes).</summary>
    public int NpcCalls { get; private set; }
    private readonly Dictionary<string, double> _nextCall = new();
    private readonly Dictionary<int, NpcBrain> _awayBrains = new();
    private readonly Dictionary<int, (double start, float pts)> _scoreWindow = new();
    private readonly List<(double time, Dictionary<int, Vector2> pos)> _history = new();
    private double _lastNow = double.NaN;
    private double _lastHistory = double.NegativeInfinity;

    /// <param name="isAway">Diz se um jogador está sem ligação (o servidor controla-o como NPC).</param>
    public MatchRules(GameSimulation sim, int seed, Func<int, bool> isAway)
    {
        Sim = sim;
        Settings = sim.Settings;
        _isAway = isAway ?? (_ => false);
        _rng = new Random(seed ^ 0x5bd1e995);
        TimeLeft = Math.Min(Settings.InitialTimeSec, Settings.MaxTimeSec);
        SpawnHerds();
        Sim.Map.HunterDoorLocked = true; // o Caçador começa trancado na cabana
    }

    /// <summary>
    /// Uma manada por espécie em jogo: os NPCs ficam à volta do sítio onde o jogador dessa espécie
    /// nasce, e o jogador é colocado num lugar ao acaso dentro da manada (não fica no centro).
    /// </summary>
    private void SpawnHerds()
    {
        var animals = Sim.Players.Values.Where(p => p.Role == Role.Animal).OrderBy(p => p.SpeciesId).ToList();
        foreach (var player in animals)
        {
            var species = SpeciesCatalog.Get(player.SpeciesId);
            Vector2 center = player.State.Position * 0.85f; // um pouco para dentro do mapa
            int slots = Settings.NpcsPerSpecies + 1;
            int playerSlot = _rng.Next(slots);
            for (int i = 0; i < slots; i++)
            {
                Vector2 pos = FreeSpot(center, species.Radius);
                float yaw = (float)(_rng.NextDouble() * MathF.Tau - MathF.PI);
                if (i == playerSlot)
                {
                    player.State.Position = pos;
                    player.State.Height = Sim.Map.HeightAt(pos);
                    player.State.Yaw = yaw;
                    continue;
                }
                var npc = new SimNpc
                {
                    Index = Npcs.Count,
                    SpeciesId = species.Id,
                    Variant = species.Models.Length > 1 ? _rng.Next(species.Models.Length) : 0,
                    Params = MoverParams.For(Role.Animal, Settings, species),
                    Brain = new NpcBrain(center, new Random(_rng.Next())),
                };
                var who = npc;
                npc.Brain.MissionPicker = (from, rng) => PickNpcMission(who, from, rng);
                npc.State.Position = pos;
                npc.State.Height = Sim.Map.HeightAt(pos);
                npc.State.Yaw = yaw;
                Npcs.Add(npc);
            }
        }
    }

    private Vector2 FreeSpot(Vector2 center, float radius)
    {
        for (int tries = 0; tries < 40; tries++)
        {
            float ang = (float)(_rng.NextDouble() * MathF.Tau);
            float dist = MathF.Sqrt((float)_rng.NextDouble()) * NpcBrain.HerdRadius * 0.8f;
            var p = center + new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * dist;
            if (p.Length() < WorldMap.PlayRadius * 0.92f && Sim.Map.IsFree(p, radius + 0.3f)) return p;
        }
        return Sim.Map.ResolveCollisions(center, radius);
    }

    public SimNpc Npc(int id)
    {
        int i = id - NetConfig.NpcIdBase;
        return i >= 0 && i < Npcs.Count ? Npcs[i] : null;
    }

    public bool IsAliveAnimal(int id) => Sim.Players.TryGetValue(id, out var p) && p.Role == Role.Animal;

    // ---------- Ciclo ----------

    public void Update(double now)
    {
        float dt = double.IsNaN(_lastNow) ? 0f : (float)Math.Clamp(now - _lastNow, 0, 0.1);
        _lastNow = now;
        if (Winner != Winner.None || dt <= 0) { RecordHistory(now); return; }

        TimeLeft -= dt;
        Elapsed += dt;
        Sim.Map.HunterDoorLocked = DoorLockLeft > 0;
        foreach (var n in Npcs)
        {
            n.State = Movement.Step(n.State, n.Brain.Think(n.State, dt), n.Params, Sim.Map);
            NpcMissionTick(n, now);
        }

        // Animal sem ligação: o servidor controla-o como um NPC até voltar (decisão aprovada).
        foreach (var p in Sim.Players.Values.Where(p => p.Role == Role.Animal))
        {
            if (_isAway(p.Id))
            {
                if (!_awayBrains.TryGetValue(p.Id, out var b))
                    _awayBrains[p.Id] = b = new NpcBrain(p.State.Position, new Random(_rng.Next()));
                p.State = Movement.Step(p.State, b.Think(p.State, dt), p.Params, Sim.Map);
            }
            else _awayBrains.Remove(p.Id);
        }
        NpcCallsTick(now);
        MissionsTick(now);
        HunterToolsTick(now);
        RecordHistory(now);
        CheckEnd();
    }

    /// <summary>
    /// De vez em quando, um NPC ao acaso de cada espécie faz o som gravado pelo jogador dessa espécie
    /// (o servidor escolhe para que todos o ouçam ao mesmo tempo e do mesmo NPC). Ajuda os Animais a
    /// disfarçarem-se. Não conta para desafios nem pontos (só o microfone real conta).
    /// </summary>
    private void NpcCallsTick(double now)
    {
        foreach (var g in Npcs.GroupBy(n => n.SpeciesId))
        {
            if (!_nextCall.TryGetValue(g.Key, out var due))
            {
                _nextCall[g.Key] = now + 3 + _rng.NextDouble() * 9; // o primeiro som chega cedo
                continue;
            }
            if (now < due) continue;
            var list = g.ToList();
            var npc = list[_rng.Next(list.Count)];
            NpcCalls++;
            Outbox.Add(new Outgoing(0, new PacketWriter(Msg.NpcCall).Int(npc.Id), true));
            _nextCall[g.Key] = now + NpcCallMin + _rng.NextDouble() * (NpcCallMax - NpcCallMin);
        }
    }

    private void CheckEnd()
    {
        if (Winner != Winner.None) return;
        if (!Sim.Players.Values.Any(p => p.Role == Role.Animal))
            End(Winner.Hunters, AnimalsLeft == 0 ? "Todos os Animais foram apanhados!"
                : CaughtLog.Count == 0 ? "Os Animais saíram da partida."
                : "Os Animais foram apanhados ou saíram da partida.");
        else if (!Sim.Players.Values.Any(p => p.Role == Role.Hunter))
            End(Winner.Animals, "O Caçador saiu da partida.");
        else if (TimeLeft <= 0)
            End(Winner.Animals, "O tempo acabou: os Animais sobreviveram!");
    }

    /// <summary>Segundos em que o Caçador fica trancado na cabana no início de cada ronda.</summary>
    public const float HunterLockSec = 8f;
    /// <summary>Quanto falta para a porta da cabana abrir (0 = aberta).</summary>
    public float DoorLockLeft => Winner == Winner.None ? Math.Max(0f, HunterLockSec - Elapsed) : 0f;

    private void End(Winner w, string reason)
    {
        Sim.Map.HunterDoorLocked = false;
        Winner = w;
        EndReason = reason;
        TimeLeft = Math.Max(0, TimeLeft);
    }

    /// <summary>Termina já (ex.: o anfitrião terminou, testes).</summary>
    public void ForceEnd(Winner w, string reason) { if (Winner == Winner.None) End(w, reason); }

    /// <summary>Um jogador saiu de vez: deixa de contar.</summary>
    public void OnPlayerRemoved(int id, bool wasAnimal)
    {
        _awayBrains.Remove(id);
        if (wasAnimal && Winner == Winner.None) AnimalsLeft++;
        CheckEnd();
    }

    /// <summary>Animais que saíram da ronda sem serem apanhados.</summary>
    public int AnimalsLeft { get; private set; }

    /// <summary>Testes e automação: muda o tempo que falta (o fim continua a ser decidido pelas regras).</summary>
    public void SetTimeLeft(float seconds) { if (Winner == Winner.None) TimeLeft = seconds; }

    // ---------- Histórico para compensar o atraso ----------

    private void RecordHistory(double now)
    {
        if (now - _lastHistory < HistoryStep) return;
        _lastHistory = now;
        var d = new Dictionary<int, Vector2>();
        foreach (var p in Sim.Players.Values) if (p.Role == Role.Animal) d[p.Id] = p.State.Position;
        foreach (var n in Npcs) d[n.Id] = n.State.Position;
        _history.Add((now, d));
        while (_history.Count > 2 && now - _history[0].time > MaxRewind + 0.2) _history.RemoveAt(0);
    }

    /// <summary>Posição de um alvo num instante recente (interpolada no histórico).</summary>
    public Vector2? PositionAt(int id, double time)
    {
        for (int i = _history.Count - 1; i > 0; i--)
        {
            var (t1, p1) = _history[i];
            var (t0, p0) = _history[i - 1];
            if (time < t0) continue;
            if (!p0.TryGetValue(id, out var a) || !p1.TryGetValue(id, out var b)) return null;
            if (time >= t1) return b;
            float k = (float)((time - t0) / Math.Max(1e-6, t1 - t0));
            return a.Lerp(b, k);
        }
        return null;
    }

    // ---------- Cocos ----------

    /// <summary>
    /// Um Animal (vivo) deixa um coco atrás de si — só por diversão, sem efeito nas regras. Todos o
    /// veem. Devolve a posição, ou null se não é permitido (não é Animal, ronda acabada, a esperar).
    /// </summary>
    public Vector3? Poop(int animalId, double now)
    {
        if (Winner != Winner.None) return null;
        if (!Sim.Players.TryGetValue(animalId, out var p) || p.Role != Role.Animal) return null;
        if (_lastPoop.TryGetValue(animalId, out var last) && now - last < PoopCooldown - 0.05) return null;
        _lastPoop[animalId] = now;
        var sp = SpeciesCatalog.Get(p.SpeciesId);
        var behind = p.State.Position - Movement.Forward(p.State.Yaw) * (sp.Radius * 1.1f);
        var pos = new Vector3(behind.X, Sim.Map.HeightAt(behind), behind.Y);
        float size = Math.Clamp(sp.Height * 0.11f, 0.07f, 0.2f);
        PoopsDropped++;
        Outbox.Add(new Outgoing(0, new PacketWriter(Msg.PoopDropped).Int(++_poopSeq).Int(animalId).Vec3(pos).Float(size), true));
        return pos;
    }

    // ---------- Tiros ----------

    public static Vector3 AimDirection(float yaw, float pitch) =>
        new Vector3(-MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), -MathF.Cos(yaw) * MathF.Cos(pitch)).Normalized();

    /// <summary>
    /// Disparo do Caçador. <paramref name="viewTime"/> é o instante (relógio do servidor) do que o
    /// Caçador via; o servidor volta atrás no máximo <see cref="MaxRewind"/> s. Devolve null se o
    /// tiro não é permitido (não é Caçador, ronda terminada, ainda a recarregar).
    /// </summary>
    public ShotResult? Shoot(int hunterId, double viewTime, float yaw, float pitch, double now)
    {
        if (Winner != Winner.None) return null;
        if (!Sim.Players.TryGetValue(hunterId, out var hunter) || hunter.Role != Role.Hunter) return null;
        if (_lastShot.TryGetValue(hunterId, out var last) && now - last < ShotCooldown - 0.05) return null;
        if (!float.IsFinite(yaw) || !float.IsFinite(pitch)) return null;
        if (now < Kit(hunterId).StunUntil) return null; // caído (rasteira)
        if (!UseAmmo(hunterId)) return null;           // sem munições: tem de ir à cabana
        _lastShot[hunterId] = now;
        ShotsFired++;
        pitch = Math.Clamp(pitch, -PlayerInput.MaxPitch, PlayerInput.MaxPitch);

        Vector3 origin = hunter.State.Position3 + Vector3.Up * MoverParams.HunterEyeHeight;
        Vector3 dir = AimDirection(yaw, pitch);
        double t = double.IsFinite(viewTime) ? Math.Clamp(viewTime, now - MaxRewind, now) : now;

        float best = MaxShotRange;
        HitKind kind = HitKind.None;
        int target = 0;

        foreach (var ob in Sim.Map.Obstacles)
        {
            float h = ob.Kind == ObstacleKind.Rock ? ob.Radius * 1.4f : 14f;
            var oc = WorldMap.SolidCenter(ob);
            float baseY = Sim.Map.HeightAt(oc) - 1f;
            if (RayCylinder(origin, dir, oc, ob.Radius, baseY, baseY + h + 1f, out float d) && d < best)
            { best = d; kind = HitKind.World; target = 0; }
        }
        // Paredes, telhado e chaminé da cabana.
        foreach (var b in Sim.Map.ShotBlockers)
            if (WorldMap.RayBox(origin, dir, b, out float d) && d < best) { best = d; kind = HitKind.World; target = 0; }
        foreach (var p in Sim.Players.Values.Where(p => p.Role == Role.Animal))
        {
            var sp = SpeciesCatalog.Get(p.SpeciesId);
            var pos = PositionAt(p.Id, t) ?? p.State.Position;
            if (TestActor(origin, dir, pos, sp, out float d) && d < best) { best = d; kind = HitKind.Animal; target = p.Id; }
        }
        foreach (var n in Npcs)
        {
            var sp = SpeciesCatalog.Get(n.SpeciesId);
            var pos = PositionAt(n.Id, t) ?? n.State.Position;
            if (TestActor(origin, dir, pos, sp, out float d) && d < best) { best = d; kind = HitKind.Npc; target = n.Id; }
        }
        // O terreno (colinas) também trava a bala.
        for (float s = 0.5f; s < best; s += 0.5f)
        {
            var q = origin + dir * s;
            if (q.Y < Sim.Map.HeightAt(q.X, q.Z)) { best = s; kind = HitKind.World; target = 0; break; }
        }

        Vector2 hunterPos = hunter.State.Position;
        switch (kind)
        {
            case HitKind.Npc:
                NpcHits++;
                TimeLeft -= Settings.NpcHitPenaltySec;
                Npc(target).Brain.Flee(hunterPos, Settings.NpcFleeSec);
                break;
            case HitKind.Animal:
                Caught.Add(target);
                CaughtLog.Add((target, hunterId, Elapsed));
                Sim.RemovePlayer(target);
                _awayBrains.Remove(target);
                TimeLeft = Math.Min(Settings.MaxTimeSec, TimeLeft + Settings.PlayerHitBonusSec);
                break;
        }
        var result = new ShotResult(hunterId, origin, origin + dir * best, kind, target);
        Outbox.Add(new Outgoing(0, new PacketWriter(Msg.ShotFired).Int(hunterId).Vec3(result.From).Vec3(result.To).Byte((byte)kind).Int(target), true));
        if (kind == HitKind.Npc && TimeLeft <= 0) TimeLeft = 0;
        CheckEnd();
        return result;
    }

    private bool TestActor(Vector3 o, Vector3 dir, Vector2 pos, SpeciesInfo sp, out float dist)
    {
        float baseY = Sim.Map.HeightAt(pos);
        return RayCylinder(o, dir, pos, sp.Radius * HitboxScale, baseY - 0.1f, baseY + sp.Height, out dist);
    }

    /// <summary>Raio contra um cilindro vertical (centro no chão, raio, alturas mínima e máxima).</summary>
    public static bool RayCylinder(Vector3 o, Vector3 d, Vector2 c, float r, float yMin, float yMax, out float dist)
    {
        dist = 0;
        float ox = o.X - c.X, oz = o.Z - c.Y;
        float a = d.X * d.X + d.Z * d.Z;
        float t0, t1;
        if (a < 1e-8f)
        {
            if (ox * ox + oz * oz > r * r) return false;
            t0 = float.NegativeInfinity; t1 = float.PositiveInfinity;
        }
        else
        {
            float b = 2 * (ox * d.X + oz * d.Z);
            float cc = ox * ox + oz * oz - r * r;
            float disc = b * b - 4 * a * cc;
            if (disc < 0) return false;
            float sq = MathF.Sqrt(disc);
            t0 = (-b - sq) / (2 * a);
            t1 = (-b + sq) / (2 * a);
        }
        // Intervalo em que a altura está dentro do cilindro.
        float y0, y1;
        if (MathF.Abs(d.Y) < 1e-8f)
        {
            if (o.Y < yMin || o.Y > yMax) return false;
            y0 = float.NegativeInfinity; y1 = float.PositiveInfinity;
        }
        else
        {
            float ta = (yMin - o.Y) / d.Y, tb = (yMax - o.Y) / d.Y;
            y0 = MathF.Min(ta, tb); y1 = MathF.Max(ta, tb);
        }
        float enter = MathF.Max(MathF.Max(t0, y0), 0f);
        float exit = MathF.Min(t1, y1);
        if (enter > exit) return false;
        dist = enter;
        return true;
    }

    // ---------- Pontuação ----------

    /// <summary>
    /// Chamado para cada bloco de voz medido pelo servidor (20 ms). Só Animais vivos pontuam, só
    /// acima da intensidade mínima e só dentro da distância de deteção do Caçador mais próximo.
    /// </summary>
    public float OnVoiceLevel(int id, float rms, double now)
    {
        if (Winner != Winner.None || !Sim.Players.TryGetValue(id, out var p) || p.Role != Role.Animal) return 0;
        if (rms < Settings.MinSoundIntensity) return 0;
        float nearest = float.MaxValue;
        foreach (var h in Sim.Players.Values.Where(h => h.Role == Role.Hunter))
            nearest = MathF.Min(nearest, h.State.Position.DistanceTo(p.State.Position));
        float radius = Settings.SoundDetectionRadius;
        if (nearest > radius) return 0;
        float intensity = AudioLevel.ToMeter(rms);
        float proximity = 1f - nearest / radius;
        float factor = Settings.Scoring switch
        {
            ScoringMode.SoProximidade => proximity,
            ScoringMode.SoIntensidade => intensity,
            _ => intensity * proximity,
        };
        float pts = PointsPerSecond * factor * VoiceFormat.FrameSeconds;
        // Teto por segundo (não adianta enviar mais pacotes do que o normal).
        var (start, sum) = _scoreWindow.GetValueOrDefault(id, (now, 0f));
        if (now - start >= 1.0) { start = now; sum = 0; }
        pts = MathF.Max(0, MathF.Min(pts, PointsPerSecond - sum));
        _scoreWindow[id] = (start, sum + pts);
        if (pts > 0) Scores[id] = Scores.GetValueOrDefault(id) + pts;
        return pts;
    }
}
