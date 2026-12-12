using System;
using Godot;
using QuemMuge.Shared;

namespace QuemMuge.Server;

/// <summary>
/// "Cérebro" de um NPC (e de um Animal cujo jogador perdeu a ligação): alterna entre ficar
/// parado, passear perto da manada (às vezes a correr), ir fazer uma missão perto (como os
/// jogadores, para os disfarçar) e fugir quando é atingido. Produz o mesmo tipo de input que um
/// jogador, por isso move-se exatamente com as mesmas regras (<see cref="Movement"/>).
/// </summary>
public sealed class NpcBrain
{
    public enum Mode { Idle, Walk, Flee, ToMission, Acting }

    public const float HerdRadius = 10f;
    public const float FleeRepickSec = 1.2f;
    /// <summary>Probabilidade de um passeio ser a correr.</summary>
    public const float RunChance = 0.22f;
    /// <summary>Probabilidade de, ao acabar uma pausa, ir fazer uma missão (se estiver pronto).</summary>
    public const float MissionChance = 0.14f;
    /// <summary>Tempo mínimo entre missões do mesmo NPC (s).</summary>
    public const float MissionCooldownMin = 30f, MissionCooldownMax = 70f;
    /// <summary>Tempo máximo para chegar ao sítio da missão (s).</summary>
    public const float MissionTravelSec = 30f;

    public Mode Current { get; private set; } = Mode.Idle;
    public Vector2 Home { get; private set; }
    public Vector2 Target { get; private set; }
    public bool Fleeing => Current == Mode.Flee;
    public bool Running { get; private set; }
    /// <summary>Missão a caminho ou em curso (−1 = nenhuma).</summary>
    public int MissionId { get; private set; } = -1;

    /// <summary>
    /// Escolhe uma missão perto de uma posição (id e sítio) ou null. Só os NPCs têm isto; os Animais
    /// sem ligação não fazem missões por eles.
    /// </summary>
    public Func<Vector2, Random, (int Mission, Vector2 Target)?> MissionPicker { get; set; }

    private readonly Random _rng;
    private float _timer;
    private float _stuck;
    private float _repick;
    private Vector2 _fleeFrom;
    private float _fleeYaw;
    private float _missionCooldown;

    public NpcBrain(Vector2 home, Random rng)
    {
        Home = home;
        _rng = rng;
        _timer = Range(0.5f, 6f);
        _missionCooldown = Range(8f, MissionCooldownMax); // não vão todos ao mesmo tempo no início
    }

    private float Range(float a, float b) => a + (float)_rng.NextDouble() * (b - a);

    /// <summary>Atingido: foge de <paramref name="from"/> durante <paramref name="seconds"/> (larga a missão).</summary>
    public void Flee(Vector2 from, float seconds)
    {
        Current = Mode.Flee;
        _timer = seconds;
        _fleeFrom = from;
        _repick = 0;
        MissionId = -1;
        Running = true;
    }

    /// <summary>O servidor confirmou que chegou ao sítio: fica parado a fazer a missão.</summary>
    public void BeginAction(float seconds)
    {
        Current = Mode.Acting;
        _timer = seconds;
        Running = false;
    }

    private static Vector2 ClampToMap(Vector2 p, float max)
    {
        float len = p.Length();
        return len > max ? p / len * max : p;
    }

    private void ToIdle(float min, float max)
    {
        Current = Mode.Idle;
        _timer = Range(min, max);
        Running = false;
    }

    public PlayerInput Think(in MoverState s, float dt)
    {
        _timer -= dt;
        _missionCooldown -= dt;
        var input = new PlayerInput { Dt = dt, ViewYaw = s.Yaw };
        switch (Current)
        {
            case Mode.Idle:
                if (_timer <= 0)
                {
                    if (MissionPicker != null && _missionCooldown <= 0 && _rng.NextDouble() < MissionChance
                        && MissionPicker(s.Position, _rng) is (int mission, Vector2 spot))
                    {
                        Current = Mode.ToMission;
                        MissionId = mission;
                        Target = spot;
                        Running = _rng.NextDouble() < 0.3;
                        _timer = MissionTravelSec;
                        _stuck = 0;
                        _missionCooldown = Range(MissionCooldownMin, MissionCooldownMax);
                        return input;
                    }
                    // De vez em quando a manada desloca-se um pouco.
                    if (_rng.NextDouble() < 0.15)
                        Home = ClampToMap(Home + new Vector2(Range(-6, 6), Range(-6, 6)), WorldMap.PlayRadius * 0.8f);
                    Running = _rng.NextDouble() < RunChance;
                    float ang = Range(0, MathF.Tau);
                    // A correr vai mais longe (uma corrida de 1 m não parece natural).
                    float dist = Running ? Range(0.6f, 1.3f) * HerdRadius : MathF.Sqrt((float)_rng.NextDouble()) * HerdRadius;
                    Target = ClampToMap(Home + new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * dist, WorldMap.PlayRadius * 0.9f);
                    Current = Mode.Walk;
                    _timer = 15f;
                    _stuck = 0;
                }
                return input;

            case Mode.Walk:
            case Mode.ToMission:
            {
                Vector2 to = Target - s.Position;
                _stuck = s.Speed < 0.2f ? _stuck + dt : 0;
                // Na missão, quem decide que chegou é o servidor (MatchRules); se não conseguir, desiste.
                if (to.Length() < (Current == Mode.ToMission ? 0.3f : 0.8f) || _timer <= 0 || _stuck > 1.5f)
                {
                    MissionId = -1;
                    ToIdle(2f, 9f);
                    return input;
                }
                input.Move = new Vector2(0, 1);
                input.Run = Running;
                input.ViewYaw = Movement.YawOf(to.Normalized());
                return input;
            }

            case Mode.Acting:
                if (_timer <= 0)
                {
                    MissionId = -1;
                    ToIdle(1.5f, 5f);
                }
                return input; // parado durante a ação

            default: // Flee
            {
                if (_timer <= 0)
                {
                    ToIdle(1f, 3f);
                    Home = s.Position; // a manada reagrupa-se onde parou
                    return input;
                }
                _repick -= dt;
                if (_repick <= 0)
                {
                    _repick = FleeRepickSec;
                    Vector2 away = s.Position - _fleeFrom;
                    away = away.LengthSquared() < 0.01f ? new Vector2(Range(-1, 1), Range(-1, 1)) : away.Normalized();
                    // Perto do limite do mapa, curva para dentro.
                    float edge = s.Position.Length() / WorldMap.PlayRadius;
                    if (edge > 0.8f) away = (away - s.Position.Normalized() * (edge - 0.6f) * 3f).Normalized();
                    _fleeYaw = Movement.YawOf(away) + Range(-0.5f, 0.5f);
                }
                input.Move = new Vector2(0, 1);
                input.Run = true;
                input.ViewYaw = _fleeYaw;
                return input;
            }
        }
    }
}
