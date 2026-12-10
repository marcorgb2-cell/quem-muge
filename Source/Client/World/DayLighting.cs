using System;
using Godot;
using QuemMuge.Shared;

namespace QuemMuge.Client.World;

/// <summary>
/// Luz do mapa conforme a hora do dia (<see cref="DayCycle"/>): sol ou lua, céu, estrelas, luz
/// ambiente, nevoeiro e neblina. Também aplica as melhorias por qualidade (sombras suaves, SSAO,
/// SSIL, brilho). A hora vem de <see cref="HourSource"/> (na partida: do servidor).
/// </summary>
public partial class DayLighting : Node
{
    public const string Group = "hora_do_dia";

    public Godot.Environment Env { get; private set; }
    public ProceduralSkyMaterial SkyMat { get; private set; }
    public DirectionalLight3D Light { get; private set; }
    public Func<float> HourSource { get; set; }
    public float Hour { get; private set; } = DayCycle.NoonHour;
    public DayLight Current { get; private set; }

    private double _nextUpdate;
    private float _shownHour = float.NaN;

    public static DayLighting Create(Node3D root, float hour)
    {
        var sky = new ProceduralSkyMaterial
        {
            SunAngleMax = 18f,
            SunCurve = 0.12f,
            SkyCover = Stars(),
            SkyEnergyMultiplier = 1f,
        };
        var env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Sky,
            Sky = new Sky { SkyMaterial = sky, ProcessMode = Sky.ProcessModeEnum.Incremental, RadianceSize = Sky.RadianceSizeEnum.Size128 },
            AmbientLightSource = Godot.Environment.AmbientSource.Sky,
            AmbientLightSkyContribution = 0.55f,
            ReflectedLightSource = Godot.Environment.ReflectionSource.Sky,
            TonemapMode = Godot.Environment.ToneMapper.Filmic,
            TonemapWhite = 6f,
            FogEnabled = true,
            FogSkyAffect = 0.25f,
            FogSunScatter = 0.12f,
            FogAerialPerspective = 0.25f,
            FogHeight = 1.5f,
            AdjustmentEnabled = true,
            AdjustmentSaturation = 1.06f,
            AdjustmentContrast = 1.03f,
        };
        root.AddChild(new WorldEnvironment { Name = "Ambiente", Environment = env });
        var light = new DirectionalLight3D
        {
            Name = "Sol",
            ShadowEnabled = true,
            DirectionalShadowMaxDistance = 70f,
            DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel4Splits,
            ShadowBias = 0.03f,
            ShadowNormalBias = 1.2f,
        };
        light.AddToGroup(GraphicsPrefs.SunGroup);
        root.AddChild(light);
        var d = new DayLighting { Name = "HoraDoDia", Env = env, SkyMat = sky, Light = light, Hour = hour };
        d.AddToGroup(Group);
        root.AddChild(d);
        d.ApplyQuality(GraphicsPrefs.Current);
        d.Apply(hour);
        return d;
    }

    /// <summary>Céu estrelado (panorama) que aparece de noite.</summary>
    private static ImageTexture Stars()
    {
        const int w = 2048, h = 1024;
        var img = Image.CreateEmpty(w, h, false, Image.Format.Rgba8);
        img.Fill(new Color(0, 0, 0, 0));
        var rng = new Random(77);
        for (int i = 0; i < 2600; i++)
        {
            int x = rng.Next(w), y = rng.Next(h / 2 - 40); // só na metade de cima
            float b = 0.35f + 0.65f * (float)Math.Pow(rng.NextDouble(), 3);
            var c = new Color(b * (0.85f + 0.15f * (float)rng.NextDouble()), b * 0.92f, b, 1);
            img.SetPixel(x, y, c);
            if (b > 0.85f && x + 1 < w) img.SetPixel(x + 1, y, c * 0.6f);
        }
        return ImageTexture.CreateFromImage(img);
    }

    /// <summary>Melhorias que dependem da qualidade escolhida (Baixa fica leve).</summary>
    public void ApplyQuality(GraphicsPrefs p)
    {
        bool high = p.Quality == GraphicsQuality.Alta, mid = p.Quality == GraphicsQuality.Media;
        Env.SsaoEnabled = high || mid;
        Env.SsaoRadius = 1.4f;
        Env.SsaoIntensity = 1.6f;
        Env.SsaoPower = 1.4f;
        Env.SsaoDetail = 0.4f;
        Env.SsilEnabled = high;
        Env.SsilRadius = 4f;
        Env.SsilIntensity = 0.7f;
        Env.GlowEnabled = high || mid;
        Env.GlowIntensity = 0.35f;
        Env.GlowBloom = 0.03f;
        Env.GlowHdrThreshold = 1.1f;
        // Sombras suaves: desfoque das bordas (a penumbra "real" custava ~15% dos FPS e quase não se via).
        Light.LightAngularDistance = 0f;
        Light.ShadowBlur = high ? 1.6f : mid ? 1.3f : 1f;
        // Diagnóstico de desempenho: --qm-luz=sem-ssil,sem-ssao,sem-suaves,sem-brilho.
        foreach (var a in OS.GetCmdlineUserArgs())
        {
            if (!a.StartsWith("--qm-luz=")) continue;
            if (a.Contains("sem-ssil")) Env.SsilEnabled = false;
            if (a.Contains("sem-ssao")) Env.SsaoEnabled = false;
            if (a.Contains("sem-suaves")) Light.LightAngularDistance = 0;
            if (a.Contains("sem-brilho")) Env.GlowEnabled = false;
        }
        p.ConfigureSun(Light);
    }

    public override void _Process(double delta)
    {
        if (HourSource != null) Hour = DayCycle.Wrap24(HourSource());
        double now = Time.GetTicksMsec() / 1000.0;
        // A luz muda devagar: atualiza 5×/s (o céu recalcula o reflexo aos poucos) ou já, se saltar.
        // Só mexe quando a hora muda a sério: mudar o céu obriga a recalcular os reflexos (custa FPS).
        float diff = float.IsNaN(_shownHour) ? 99f : MathF.Abs(DayCycle.Wrap24(Hour - _shownHour + 12f) - 12f);
        if (diff < 0.01f) return;
        if (diff < 0.5f && now < _nextUpdate) return;
        _nextUpdate = now + 0.5;
        Apply(Hour);
    }

    public void Apply(float hour)
    {
        _shownHour = hour;
        var d = DayCycle.Evaluate(hour);
        Current = d;
        Light.LightColor = d.LightColor;
        Light.LightEnergy = d.LightEnergy;
        Light.Basis = Basis.LookingAt(-d.ToLight, Mathf.Abs(d.ToLight.Y) > 0.99f ? Vector3.Forward : Vector3.Up);
        SkyMat.SkyTopColor = d.SkyTop;
        SkyMat.SkyHorizonColor = d.SkyHorizon;
        SkyMat.GroundHorizonColor = d.GroundHorizon;
        SkyMat.GroundBottomColor = d.GroundBottom;
        SkyMat.SkyCoverModulate = new Color(1, 1, 1, d.Stars);
        // De noite o disco do "sol" é a lua: mais pequeno e branco-azulado.
        SkyMat.SunAngleMax = d.IsMoon ? 6f : 18f;
        Env.AmbientLightColor = d.Ambient;
        Env.AmbientLightEnergy = d.AmbientEnergy;
        Env.FogLightColor = d.Fog;
        Env.FogDensity = d.FogDensity;
        Env.FogHeightDensity = d.Mist;
        Env.TonemapExposure = d.Exposure;
    }
}
