using System;
using Godot;

namespace QuemMuge.Client;

public enum GraphicsQuality { Baixa = 0, Media = 1, Alta = 2 }

/// <summary>
/// Opções gráficas e de controlo pessoais (só neste PC; não mudam nada para os outros jogadores).
/// <see cref="Current"/> é lido pela câmara (campo de visão, sensibilidade) e pelo mapa
/// (densidade da relva baixa, sombras). <see cref="Apply"/> aplica o resto à janela.
/// </summary>
public sealed class GraphicsPrefs
{
    public static GraphicsPrefs Current { get; set; } = new();

    public bool Fullscreen { get; set; }
    public bool VSync { get; set; } = true;
    /// <summary>Limite de imagens por segundo (0 = sem limite).</summary>
    public int MaxFps { get; set; } = 0;
    public GraphicsQuality Quality { get; set; } = GraphicsQuality.Alta;
    /// <summary>Resolução 3D (0.5–1): menos = mais rápido em PCs fracos.</summary>
    public float RenderScale { get; set; } = 1f;
    /// <summary>
    /// Densidade da decoração baixa (relva curta, trevos, pedrinhas, flores, cogumelos), 0.25–1.
    /// A relva alta, arbustos e fetos (onde os animais se escondem) ficam SEMPRE, para ninguém
    /// ganhar vantagem a baixar a qualidade.
    /// </summary>
    public float DecorDensity { get; set; } = 1f;
    /// <summary>Campo de visão (graus) em 1.ª pessoa; a 3.ª pessoa usa menos 5.</summary>
    public float Fov { get; set; } = 75f;
    /// <summary>Multiplicador da sensibilidade do rato.</summary>
    public float MouseSensitivity { get; set; } = 1f;
    public bool InvertY { get; set; }
    public bool ShowFps { get; set; }

    public static readonly int[] FpsOptions = { 0, 30, 60, 90, 120, 144, 240 };

    /// <summary>Qualidade inicial conforme a placa gráfica (integradas são bem mais fracas).</summary>
    public static GraphicsQuality SuggestedQuality(RenderingDevice.DeviceType type) => type switch
    {
        RenderingDevice.DeviceType.IntegratedGpu or RenderingDevice.DeviceType.Cpu => GraphicsQuality.Baixa,
        RenderingDevice.DeviceType.VirtualGpu => GraphicsQuality.Media,
        _ => GraphicsQuality.Alta,
    };

    public void Sanitize()
    {
        if (!Enum.IsDefined(Quality)) Quality = GraphicsQuality.Alta;
        if (Array.IndexOf(FpsOptions, MaxFps) < 0) MaxFps = 0;
        RenderScale = Math.Clamp(float.IsFinite(RenderScale) ? RenderScale : 1f, 0.5f, 1f);
        DecorDensity = Math.Clamp(float.IsFinite(DecorDensity) ? DecorDensity : 1f, 0.25f, 1f);
        Fov = Math.Clamp(float.IsFinite(Fov) ? Fov : 75f, 60f, 100f);
        MouseSensitivity = Math.Clamp(float.IsFinite(MouseSensitivity) ? MouseSensitivity : 1f, 0.2f, 3f);
    }

    /// <summary>Distância das sombras do sol por qualidade (0 = sem sombras).</summary>
    public float ShadowDistance => Quality switch { GraphicsQuality.Baixa => 0f, GraphicsQuality.Media => 45f, _ => 70f };

    /// <summary>Aplica à janela/ao ecrã tudo o que não precisa de reconstruir o mapa.</summary>
    public void Apply(Viewport root)
    {
        Sanitize();
        Current = this;
        bool headless = DisplayServer.GetName() == "headless";
        if (!headless && !OS.HasFeature("editor"))
        {
            var want = Fullscreen ? DisplayServer.WindowMode.Fullscreen : DisplayServer.WindowMode.Windowed;
            if (DisplayServer.WindowGetMode() != want && !(want == DisplayServer.WindowMode.Windowed && DisplayServer.WindowGetMode() == DisplayServer.WindowMode.Maximized))
                DisplayServer.WindowSetMode(want);
        }
        if (!headless) DisplayServer.WindowSetVsyncMode(VSync ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Disabled);
        Engine.MaxFps = MaxFps;
        if (root != null)
        {
            root.Scaling3DScale = RenderScale;
            root.Msaa3D = Quality == GraphicsQuality.Alta ? Viewport.Msaa.Msaa2X : Viewport.Msaa.Disabled;
            ApplyToSuns(root);
        }
        RenderingServer.DirectionalShadowAtlasSetSize(Quality == GraphicsQuality.Alta ? 4096 : 2048, true);
    }

    public const string SunGroup = "sol";

    /// <summary>Atualiza as sombras dos sóis já criados (o mapa adiciona o sol a este grupo).</summary>
    public void ApplyToSuns(Node anyNode)
    {
        var tree = anyNode.GetTree();
        if (tree == null) return;
        foreach (var n in tree.GetNodesInGroup(SunGroup))
            if (n is DirectionalLight3D sun) ConfigureSun(sun);
    }

    public void ConfigureSun(DirectionalLight3D sun)
    {
        sun.ShadowEnabled = ShadowDistance > 0;
        if (ShadowDistance > 0) sun.DirectionalShadowMaxDistance = ShadowDistance;
    }
}
