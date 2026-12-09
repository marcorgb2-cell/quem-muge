using System;
using Godot;
using QuemMuge.Shared;

namespace QuemMuge.Server;

/// <summary>
/// "Cérebro" de um NPC (e de um Animal cujo jogador perdeu a ligação): alterna entre ficar
/// parado, passear perto da manada e fugir quando é atingido. Produz o mesmo tipo de input
/// que um jogador, por isso move-se exatamente com as mesmas regras (<see cref="Movement"/>).
/// </summary>
public sealed class NpcBrain
{
    public enum Mode { Idle, Walk, Flee }

    public const float HerdRadius = 10f;
    public const float FleeRepickSec = 1.2f;

    public Mode Current { get; private set; } = Mode.Idle;
    public Vector2 Home { get; private set; }
    public Vector2 Target { get; private set; }
    public bool Fleeing => Current == Mode.Flee;

    private readonly Random _rng;
    private float _timer;
    private float _stuck;
    private float _repick;
    private Vector2 _fleeFrom;
    private float _fleeYaw;

    public NpcBrain(Vector2 home, Random rng)
    {
        Home = home;
        _rng = rng;
        _timer = Range(0.5f, 6f);
    }

    private float Range(float a, float b) => a + (float)_rng.NextDouble() * (b - a);

    /// <summary>Atingido: foge de <paramref name="from"/> durante <paramref name="seconds"/>.</summary>
    public void Flee(Vector2 from, float seconds)
    {
        Current = Mode.Flee;
        _timer = seconds;
        _fleeFrom = from;
        _repick = 0;
    }

    private static Vector2 ClampToMap(Vector2 p, float max)
    {
        float len = p.Length();
        return len > max ? p / len * max : p;
    }

    public PlayerInput Think(in MoverState s, float dt)
    {
        _timer -= dt;
        var input = new PlayerInput { Dt = dt, ViewYaw = s.Yaw };
        switch (Current)
        {
            case Mode.Idle:
                if (_timer <= 0)
                {
                    // De vez em quando a manada desloca-se um pouco.
                    if (_rng.NextDouble() < 0.15)
                        Home = ClampToMap(Home + new Vector2(Range(-6, 6), Range(-6, 6)), WorldMap.PlayRadius * 0.8f);
                    float ang = Range(0, MathF.Tau), dist = MathF.Sqrt((float)_rng.NextDouble()) * HerdRadius;
                    Target = ClampToMap(Home + new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * dist, WorldMap.PlayRadius * 0.9f);
                    Current = Mode.Walk;
                    _timer = 15f;
                    _stuck = 0;
                }
                return input;

            case Mode.Walk:
            {
                Vector2 to = Target - s.Position;
                _stuck = s.Speed < 0.2f ? _stuck + dt : 0;
                if (to.Length() < 0.8f || _timer <= 0 || _stuck > 1.5f)
                {
                    Current = Mode.Idle;
                    _timer = Range(2f, 9f);
                    return input;
                }
                input.Move = new Vector2(0, 1);
                input.ViewYaw = Movement.YawOf(to.Normalized());
                return input;
            }

            default: // Flee
            {
                if (_timer <= 0)
                {
                    Current = Mode.Idle;
                    _timer = Range(1f, 3f);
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
