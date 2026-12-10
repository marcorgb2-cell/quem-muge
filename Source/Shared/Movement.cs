using System;
using Godot;

namespace QuemMuge.Shared;

public enum Role { Hunter, Animal }

/// <summary>
/// Intenção de movimento enviada pelo cliente em cada passo de física. O servidor nunca
/// confia nela às cegas: <see cref="Sanitized"/> corrige valores impossíveis.
/// </summary>
public struct PlayerInput
{
    public uint Seq;
    /// <summary>Movimento pedido no referencial da câmara: X = direita, Y = frente (−1..1).</summary>
    public Vector2 Move;
    /// <summary>Direção horizontal para onde a câmara olha, em radianos.</summary>
    public float ViewYaw;
    /// <summary>Inclinação vertical da câmara (só o Caçador a usa), em radianos.</summary>
    public float ViewPitch;
    public bool Run;
    public float Dt;

    public const float MaxDt = 0.1f;
    public const float MaxPitch = 1.45f;

    public readonly PlayerInput Sanitized()
    {
        var s = this;
        if (!float.IsFinite(s.Move.X) || !float.IsFinite(s.Move.Y)) s.Move = Vector2.Zero;
        if (s.Move.LengthSquared() > 1f) s.Move = s.Move.Normalized();
        s.ViewYaw = float.IsFinite(s.ViewYaw) ? Mathf.Wrap(s.ViewYaw, -MathF.PI, MathF.PI) : 0f;
        s.ViewPitch = float.IsFinite(s.ViewPitch) ? Math.Clamp(s.ViewPitch, -MaxPitch, MaxPitch) : 0f;
        s.Dt = float.IsFinite(s.Dt) ? Math.Clamp(s.Dt, 0f, MaxDt) : 0f;
        return s;
    }
}

/// <summary>Estado de movimento de um ator (jogador ou NPC).</summary>
public struct MoverState
{
    /// <summary>Posição no chão (X, Z).</summary>
    public Vector2 Position;
    /// <summary>Altura (Y) do chão nessa posição; calculada pelo mapa.</summary>
    public float Height;
    /// <summary>Para onde o corpo está virado, em radianos (0 = −Z, como no Godot).</summary>
    public float Yaw;
    /// <summary>Inclinação da cabeça/câmara (Caçador).</summary>
    public float Pitch;
    /// <summary>Velocidade horizontal atual.</summary>
    public Vector2 Velocity;

    public readonly Vector3 Position3 => new(Position.X, Height, Position.Y);
    public readonly float Speed => Velocity.Length();
}

/// <summary>Parâmetros de movimento de um ator, derivados das configurações da sala e da espécie.</summary>
public readonly record struct MoverParams(Role Role, float RunSpeed, float Radius)
{
    /// <summary>Velocidade a andar, em fração da velocidade a correr.</summary>
    public const float WalkFraction = 0.42f;
    public const float HunterRadius = 0.35f;
    public const float HunterEyeHeight = 1.65f;

    public static MoverParams For(Role role, MatchSettings settings, SpeciesInfo species = null) => role == Role.Hunter
        ? new MoverParams(Role.Hunter, settings.HunterSpeed, HunterRadius)
        : new MoverParams(Role.Animal, settings.AnimalSpeed, species?.Radius ?? 0.4f);
}

/// <summary>
/// Regra de movimento única do jogo, determinística e sem nós Godot: o servidor usa-a com
/// autoridade, o cliente usa-a para prever o próprio movimento e os NPCs vão usá-la também
/// (fase 5), para que um Animal controlado por um jogador se mova exatamente como um NPC.
/// </summary>
public static class Movement
{
    /// <summary>Aceleração horizontal (m/s²).</summary>
    public const float Acceleration = 14f;
    /// <summary>Rotação máxima do corpo dos Animais (rad/s), como um animal real que tem de curvar.</summary>
    public const float AnimalTurnRate = 4.2f;

    public static MoverState Step(MoverState s, PlayerInput input, MoverParams p, WorldMap map)
    {
        input = input.Sanitized();
        float dt = input.Dt;
        if (dt <= 0f) return s;

        float targetSpeed = input.Move == Vector2.Zero ? 0f : p.RunSpeed * (input.Run ? 1f : MoverParams.WalkFraction) * input.Move.Length();
        Vector2 wishDir = input.Move == Vector2.Zero ? Vector2.Zero : WorldDirection(input.Move.Normalized(), input.ViewYaw);
        Vector2 desiredVel;

        if (p.Role == Role.Hunter)
        {
            // Primeira pessoa: o corpo segue a câmara e pode andar de lado.
            s.Yaw = input.ViewYaw;
            s.Pitch = input.ViewPitch;
            desiredVel = wishDir * targetSpeed;
        }
        else
        {
            // Animal: vira o corpo para a direção pedida e só anda para a frente (sem andar de lado).
            if (wishDir != Vector2.Zero)
            {
                float wishYaw = YawOf(wishDir);
                float diff = Mathf.Wrap(wishYaw - s.Yaw, -MathF.PI, MathF.PI);
                float maxTurn = AnimalTurnRate * dt;
                s.Yaw = Mathf.Wrap(s.Yaw + Math.Clamp(diff, -maxTurn, maxTurn), -MathF.PI, MathF.PI);
                float align = MathF.Max(0f, MathF.Cos(diff));
                desiredVel = Forward(s.Yaw) * targetSpeed * align;
            }
            else desiredVel = Vector2.Zero;
            s.Pitch = 0f;
        }

        Vector2 dv = desiredVel - s.Velocity;
        float maxDv = Acceleration * dt;
        if (dv.Length() > maxDv) dv = dv.Normalized() * maxDv;
        s.Velocity += dv;
        if (s.Velocity.LengthSquared() < 1e-6f) s.Velocity = Vector2.Zero;

        Vector2 before = s.Position;
        Vector2 next = map.ResolveCollisions(s.Position + s.Velocity * dt, p.Radius, p.Role == Role.Hunter, s.Position);
        // A velocidade real é a que sobrou depois das colisões (encostar a uma árvore trava).
        Vector2 actual = (next - before) / dt;
        if (actual.Length() < s.Velocity.Length()) s.Velocity = actual;
        s.Position = next;
        s.Height = map.HeightAt(next);
        return s;
    }

    /// <summary>Converte um vetor do referencial da câmara (X direita, Y frente) para o mundo (X, Z).</summary>
    public static Vector2 WorldDirection(Vector2 local, float yaw)
    {
        Vector2 fwd = Forward(yaw);
        Vector2 right = new(-fwd.Y, fwd.X);
        return right * local.X + fwd * local.Y;
    }

    /// <summary>Frente para um yaw (0 = −Z, sentido do Godot).</summary>
    public static Vector2 Forward(float yaw) => new(-MathF.Sin(yaw), -MathF.Cos(yaw));

    public static float YawOf(Vector2 dir) => MathF.Atan2(-dir.X, -dir.Y);
}
