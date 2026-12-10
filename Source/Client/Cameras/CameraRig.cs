using System;
using Godot;
using QuemMuge.Shared;

namespace QuemMuge.Client.Cameras;

public enum CameraMode { FirstPerson, ThirdPerson }

/// <summary>
/// Câmara do jogador: primeira pessoa (Caçador) ou terceira pessoa orbital (Animais e,
/// mais tarde, espectadores — sempre em terceira pessoa, mesmo a ver o Caçador).
/// O rato controla <see cref="Yaw"/>/<see cref="Pitch"/>; o movimento do jogador usa este Yaw.
/// </summary>
public partial class CameraRig : Node3D
{
    public CameraMode Mode { get; set; } = CameraMode.ThirdPerson;
    public Camera3D Camera { get; private set; }

    /// <summary>Direção horizontal da câmara (rad).</summary>
    public float Yaw { get; set; }
    /// <summary>1.ª pessoa: positivo = olhar para cima. 3.ª pessoa: positivo = câmara por cima a olhar para baixo.</summary>
    public float Pitch { get; set; } = 0.35f;
    public float Distance { get; set; } = 5f;
    public float PivotHeight { get; set; } = 1.2f;
    /// <summary>Sensibilidade base do rato (rad por píxel); multiplicada pela opção pessoal.</summary>
    public float MouseSensitivity { get; set; } = 0.0028f;
    private static GraphicsPrefs G => GraphicsPrefs.Current;
    private float Sens => MouseSensitivity * G.MouseSensitivity;
    private float DyFactor => G.InvertY ? -1f : 1f;

    /// <summary>Função de altura do terreno, para a câmara não entrar no chão.</summary>
    public Func<float, float, float> GroundHeight { get; set; }

    /// <summary>1.ª pessoa: 0 = de pé, 1 = deitado no chão (rasteira).</summary>
    public float Fall { get; set; }

    private Vector3 _smoothedPivot;
    private bool _hasPivot;

    public override void _Ready()
    {
        Camera = new Camera3D { Name = "Camera", Current = true, Fov = 70f, Near = 0.05f, Far = 400f };
        AddChild(Camera);
        TopLevel = true;
    }

    public void SetThirdPerson(float targetHeight)
    {
        Mode = CameraMode.ThirdPerson;
        (Distance, PivotHeight) = CameraMath.OrbitFor(targetHeight);
        Pitch = 0.3f;
        Camera.Fov = 70f;
        _hasPivot = false;
    }

    public void SetFirstPerson()
    {
        Mode = CameraMode.FirstPerson;
        Pitch = 0f;
        Camera.Fov = 75f;
    }

    /// <summary>Aplica movimento do rato (já com o rato capturado).</summary>
    public void ApplyMouse(Vector2 relative)
    {
        Yaw = Mathf.Wrap(Yaw - relative.X * Sens, -MathF.PI, MathF.PI);
        float dy = relative.Y * Sens * DyFactor;
        if (Mode == CameraMode.FirstPerson)
            Pitch = Math.Clamp(Pitch - dy, CameraMath.MinFirstPersonPitch, CameraMath.MaxFirstPersonPitch);
        else
            Pitch = Math.Clamp(Pitch + dy, CameraMath.MinOrbitPitch, CameraMath.MaxOrbitPitch);
    }

    public void Zoom(float delta)
    {
        if (Mode == CameraMode.ThirdPerson) Distance = Math.Clamp(Distance * (1f + delta), 2f, 12f);
    }

    /// <summary>Coloca a câmara para o alvo (posição no chão) neste frame.</summary>
    public void Follow(Vector3 targetGround, float dt)
    {
        Camera.Fov = Mode == CameraMode.FirstPerson ? G.Fov : G.Fov - 5f;
        if (Mode == CameraMode.FirstPerson)
        {
            float f = Math.Clamp(Fall, 0f, 1f);
            GlobalPosition = targetGround + Vector3.Up * Mathf.Lerp(MoverParams.HunterEyeHeight, 0.32f, f);
            GlobalRotation = new Vector3(Mathf.Lerp(Pitch, 0.25f, f), Yaw, 1.3f * f);
            return;
        }
        Vector3 pivot = targetGround + Vector3.Up * PivotHeight;
        // Suaviza só a altura (o terreno é ondulado); na horizontal segue de imediato.
        if (!_hasPivot) { _smoothedPivot = pivot; _hasPivot = true; }
        _smoothedPivot = new Vector3(pivot.X, Mathf.Lerp(_smoothedPivot.Y, pivot.Y, 1f - MathF.Exp(-10f * dt)), pivot.Z);
        GlobalPosition = CameraMath.OrbitPosition(_smoothedPivot, Yaw, Pitch, Distance, GroundHeight);
        if (GlobalPosition.DistanceSquaredTo(_smoothedPivot) > 1e-6f) LookAt(_smoothedPivot, Vector3.Up);
    }
}
