using System;
using Godot;

namespace QuemMuge.Client;

public enum GraphicsQuality { Baixa = 0, Media = 1, Alta = 2 }

/// <summary>Suavização das bordas no ecrã (além do MSAA, que depende da qualidade).</summary>
public enum AntiAliasMode { Desligado = 0, Fxaa = 1, Smaa = 2, Taa = 3 }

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
    /// <summary>
    /// Suavização no ecrã. SMAA por omissão: nítida e sem rasto (o TAA suaviza mais, mas desfoca e
    /// deixa rasto atrás do que se mexe, o que atrapalha a procurar animais).
    /// </summary>
    public AntiAliasMode AntiAliasing { get; set; } = AntiAliasMode.Smaa;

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
        if (!Enum.IsDefined(AntiAliasing)) AntiAliasing = AntiAliasMode.Smaa;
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
            // MSAA suaviza as bordas dos modelos e, com "alpha to coverage", as folhas recortadas.
            root.Msaa3D = Quality switch { GraphicsQuality.Alta => Viewport.Msaa.Msaa4X, GraphicsQuality.Media => Viewport.Msaa.Msaa2X, _ => Viewport.Msaa.Disabled };
            root.UseTaa = AntiAliasing == AntiAliasMode.Taa;
            root.ScreenSpaceAA = AntiAliasing switch
            {
                AntiAliasMode.Fxaa => Viewport.ScreenSpaceAAEnum.Fxaa,
                AntiAliasMode.Smaa => Viewport.ScreenSpaceAAEnum.Smaa,
                _ => Viewport.ScreenSpaceAAEnum.Disabled,
            };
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
        foreach (var n in tree.GetNodesInGroup(World.DayLighting.Group))
            if (n is World.DayLighting d) d.ApplyQuality(this);
    }

    public void ConfigureSun(DirectionalLight3D sun)
    {
        sun.ShadowEnabled = ShadowDistance > 0;
        if (ShadowDistance > 0) sun.DirectionalShadowMaxDistance = ShadowDistance;
    }
}
