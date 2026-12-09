using System;
using Godot;

namespace QuemMuge.Client.Cameras;

/// <summary>Contas das câmaras, separadas dos nós para poderem ser testadas sem janela.</summary>
public static class CameraMath
{
    public const float MinOrbitPitch = -0.35f;   // um pouco abaixo do horizonte
    public const float MaxOrbitPitch = 1.25f;    // quase por cima
    public const float MinFirstPersonPitch = -1.45f;
    public const float MaxFirstPersonPitch = 1.45f;
    public const float GroundClearance = 0.35f;

    /// <summary>Direção para onde a câmara orbital olha (pitch positivo = olha para baixo).</summary>
    public static Vector3 OrbitLookDirection(float yaw, float pitch)
    {
        float cp = MathF.Cos(pitch);
        return new Vector3(-MathF.Sin(yaw) * cp, -MathF.Sin(pitch), -MathF.Cos(yaw) * cp);
    }

    /// <summary>
    /// Posição da câmara em terceira pessoa: atrás do ponto de foco, à distância pedida,
    /// e nunca abaixo do terreno (aproxima-se em vez de entrar no chão).
    /// </summary>
    public static Vector3 OrbitPosition(Vector3 pivot, float yaw, float pitch, float distance, Func<float, float, float> groundHeight)
    {
        pitch = Math.Clamp(pitch, MinOrbitPitch, MaxOrbitPitch);
        Vector3 dir = OrbitLookDirection(yaw, pitch);
        Vector3 pos = pivot - dir * distance;
        if (groundHeight != null)
        {
            // Encurta o braço da câmara enquanto estiver enterrada.
            for (int i = 0; i < 12; i++)
            {
                float g = groundHeight(pos.X, pos.Z) + GroundClearance;
                if (pos.Y >= g) break;
                distance *= 0.85f;
                pos = pivot - dir * distance;
            }
            float ground = groundHeight(pos.X, pos.Z) + GroundClearance;
            if (pos.Y < ground) pos.Y = ground;
        }
        return pos;
    }

    /// <summary>Distância e altura do foco da câmara em terceira pessoa para um animal desta altura.</summary>
    public static (float distance, float pivotHeight) OrbitFor(float targetHeight) =>
        (Math.Clamp(2.2f + targetHeight * 2.0f, 3.2f, 7.5f), targetHeight * 0.9f + 0.3f);
}
