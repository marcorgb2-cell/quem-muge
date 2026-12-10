using System;
using Godot;

namespace QuemMuge.Shared;

/// <summary>Hora do dia escolhida pelo anfitrião.</summary>
public enum TimeOfDay : byte { Manha, MeioDia, FimDeTarde, Noite, Ciclo }

/// <summary>Luz de um instante do dia (calculada igual em todos os jogadores).</summary>
public struct DayLight
{
    public float Hour;
    /// <summary>Direção PARA a luz principal (sol de dia, lua de noite), normalizada.</summary>
    public Vector3 ToLight;
    public bool IsMoon;
    public Color LightColor;
    public float LightEnergy;
    public Color SkyTop, SkyHorizon, GroundHorizon, GroundBottom;
    public Color Ambient;
    public float AmbientEnergy;
    public Color Fog;
    public float FogDensity;
    /// <summary>Neblina junto ao chão (manhã e madrugada).</summary>
    public float Mist;
    public float Exposure;
    public float Stars;
}

/// <summary>
/// Hora do dia: 4 horas fixas e o ciclo automático. O ciclo começa às 7h no início da partida e dá a
/// volta completa no tempo escolhido (20 min por omissão), com o dia mais longo que a noite.
/// </summary>
public static class DayCycle
{
    public const float MorningHour = 8.5f, NoonHour = 13f, EveningHour = 19f, NightHour = 23.5f;
    public const float CycleStartHour = 7f;
    public const float SunRise = 6f, SunSet = 20f;

    public static float PresetHour(TimeOfDay t) => t switch
    {
        TimeOfDay.Manha => MorningHour,
        TimeOfDay.MeioDia => NoonHour,
        TimeOfDay.FimDeTarde => EveningHour,
        TimeOfDay.Noite => NightHour,
        _ => CycleStartHour,
    };

    // Ciclo: (hora de início do troço, parte do tempo total). 7→12, 12→17, 17→21 (pôr do sol mais
    // lento), 21→7 (noite e madrugada). A noite ocupa ~1/3 do tempo, não 10/24.
    private static readonly (float From, float To, float Share)[] Segments =
    {
        (7f, 12f, 0.22f), (12f, 17f, 0.22f), (17f, 21f, 0.22f), (21f, 31f, 0.34f),
    };

    /// <summary>Hora (0–24) ao fim de <paramref name="elapsedSec"/> segundos de ciclo.</summary>
    public static float CycleHour(double elapsedSec, int minutes)
    {
        double len = Math.Max(1, minutes) * 60.0;
        double f = elapsedSec / len;
        f -= Math.Floor(f);
        foreach (var (from, to, share) in Segments)
        {
            if (f < share) return Wrap24(from + (to - from) * (float)(f / share));
            f -= share;
        }
        return CycleStartHour;
    }

    public static float HourAt(TimeOfDay mode, int minutes, double elapsedSec) =>
        mode == TimeOfDay.Ciclo ? CycleHour(elapsedSec, minutes) : PresetHour(mode);

    public static float Wrap24(float h) => ((h % 24f) + 24f) % 24f;

    public static string Name(float hour)
    {
        hour = Wrap24(hour);
        return hour switch
        {
            >= 5.5f and < 11f => "Manhã",
            >= 11f and < 16f => "Meio-dia",
            >= 16f and < 20.5f => "Fim de tarde",
            _ => "Noite",
        };
    }

    /// <summary>Altura do sol em graus (negativo = abaixo do horizonte).</summary>
    public static float SunElevation(float hour)
    {
        hour = Wrap24(hour);
        float x = (hour - SunRise) / (SunSet - SunRise);
        return x is >= 0 and <= 1 ? 62f * MathF.Sin(x * MathF.PI) : -10f;
    }

    /// <summary>Altura da lua (19,5h → 6,5h).</summary>
    public static float MoonElevation(float hour)
    {
        float h = Wrap24(hour - 19.5f);
        return h <= 11f ? 48f * MathF.Sin(h / 11f * MathF.PI) : -10f;
    }

    private static Vector3 Direction(float elevationDeg, float azimuthDeg)
    {
        float el = Mathf.DegToRad(elevationDeg), az = Mathf.DegToRad(azimuthDeg);
        return new Vector3(MathF.Cos(el) * MathF.Sin(az), MathF.Sin(el), -MathF.Cos(el) * MathF.Cos(az)).Normalized();
    }

    private struct Key
    {
        public float Hour;
        public Color Light; public float Energy;
        public Color Top, Horizon, GHorizon, GBottom, Ambient; public float AmbientEnergy;
        public Color Fog; public float FogDensity, Mist, Exposure, Stars;
    }

    private static Key K(float h, Color light, float energy, Color top, Color horizon, Color gh, Color gb, Color amb, float ambE,
        Color fog, float fogD, float mist, float exposure, float stars) => new()
    {
        Hour = h, Light = light, Energy = energy, Top = top, Horizon = horizon, GHorizon = gh, GBottom = gb, Ambient = amb,
        AmbientEnergy = ambE, Fog = fog, FogDensity = fogD, Mist = mist, Exposure = exposure, Stars = stars,
    };

    private static Color C(float r, float g, float b) => new(r, g, b);

    // Momentos-chave do dia; entre eles a luz muda gradualmente. A noite tem um mínimo de luz
    // (lua forte e luz ambiente azulada) para se continuar a distinguir os animais e o Caçador.
    private static readonly Key[] Keys =
    {
        K(5.0f,  C(0.55f, 0.66f, 1f),    0.42f, C(0.02f, 0.035f, 0.08f), C(0.07f, 0.10f, 0.19f), C(0.06f, 0.08f, 0.09f), C(0.02f, 0.03f, 0.03f), C(0.32f, 0.40f, 0.62f), 0.78f, C(0.06f, 0.08f, 0.14f), 0.010f, 0.020f, 1.30f, 1f),
        K(6.4f,  C(1f, 0.60f, 0.42f),    0.55f, C(0.22f, 0.32f, 0.56f), C(0.95f, 0.66f, 0.52f), C(0.45f, 0.42f, 0.40f), C(0.16f, 0.18f, 0.15f), C(0.55f, 0.52f, 0.58f), 0.50f, C(0.78f, 0.68f, 0.64f), 0.008f, 0.050f, 1.10f, 0.15f),
        K(8.5f,  C(1f, 0.90f, 0.76f),    1.05f, C(0.33f, 0.54f, 0.86f), C(0.80f, 0.85f, 0.90f), C(0.55f, 0.60f, 0.55f), C(0.24f, 0.30f, 0.22f), C(0.62f, 0.70f, 0.80f), 0.55f, C(0.80f, 0.85f, 0.90f), 0.0042f, 0.018f, 1.00f, 0f),
        K(13f,   C(1f, 0.97f, 0.92f),    1.35f, C(0.24f, 0.49f, 0.88f), C(0.66f, 0.79f, 0.92f), C(0.55f, 0.62f, 0.55f), C(0.25f, 0.32f, 0.22f), C(0.60f, 0.70f, 0.85f), 0.50f, C(0.72f, 0.82f, 0.92f), 0.0028f, 0f, 0.95f, 0f),
        K(17f,   C(1f, 0.87f, 0.68f),    1.15f, C(0.28f, 0.48f, 0.82f), C(0.80f, 0.80f, 0.78f), C(0.55f, 0.58f, 0.50f), C(0.25f, 0.30f, 0.20f), C(0.65f, 0.66f, 0.70f), 0.50f, C(0.80f, 0.80f, 0.78f), 0.0032f, 0f, 1.00f, 0f),
        K(19f,   C(1f, 0.60f, 0.30f),    0.95f, C(0.28f, 0.36f, 0.62f), C(1f, 0.60f, 0.34f),    C(0.55f, 0.45f, 0.35f), C(0.22f, 0.22f, 0.16f), C(0.72f, 0.58f, 0.52f), 0.50f, C(0.92f, 0.66f, 0.46f), 0.0040f, 0.008f, 1.05f, 0f),
        K(20.2f, C(0.95f, 0.45f, 0.36f), 0.38f, C(0.10f, 0.12f, 0.28f), C(0.58f, 0.33f, 0.34f), C(0.25f, 0.20f, 0.22f), C(0.08f, 0.08f, 0.08f), C(0.42f, 0.40f, 0.55f), 0.55f, C(0.32f, 0.24f, 0.30f), 0.0065f, 0.010f, 1.18f, 0.35f),
        K(21.5f, C(0.55f, 0.66f, 1f),    0.42f, C(0.02f, 0.035f, 0.08f), C(0.07f, 0.10f, 0.19f), C(0.06f, 0.08f, 0.09f), C(0.02f, 0.03f, 0.03f), C(0.32f, 0.40f, 0.62f), 0.78f, C(0.06f, 0.08f, 0.14f), 0.010f, 0.012f, 1.30f, 1f),
    };

    public static DayLight Evaluate(float hour)
    {
        hour = Wrap24(hour);
        // Encontra os dois momentos-chave à volta (com a volta da meia-noite).
        float h = hour < Keys[0].Hour ? hour + 24f : hour;
        Key a = Keys[^1], b = Keys[0];
        float ah = Keys[^1].Hour, bh = Keys[0].Hour + 24f;
        for (int i = 0; i < Keys.Length - 1; i++)
            if (h >= Keys[i].Hour && h < Keys[i + 1].Hour) { a = Keys[i]; b = Keys[i + 1]; ah = a.Hour; bh = b.Hour; break; }
        float t = Math.Clamp((h - ah) / Math.Max(0.001f, bh - ah), 0f, 1f);
        t = t * t * (3 - 2 * t);
        var d = new DayLight
        {
            Hour = hour,
            LightColor = a.Light.Lerp(b.Light, t),
            LightEnergy = Mathf.Lerp(a.Energy, b.Energy, t),
            SkyTop = a.Top.Lerp(b.Top, t),
            SkyHorizon = a.Horizon.Lerp(b.Horizon, t),
            GroundHorizon = a.GHorizon.Lerp(b.GHorizon, t),
            GroundBottom = a.GBottom.Lerp(b.GBottom, t),
            Ambient = a.Ambient.Lerp(b.Ambient, t),
            AmbientEnergy = Mathf.Lerp(a.AmbientEnergy, b.AmbientEnergy, t),
            Fog = a.Fog.Lerp(b.Fog, t),
            FogDensity = Mathf.Lerp(a.FogDensity, b.FogDensity, t),
            Mist = Mathf.Lerp(a.Mist, b.Mist, t),
            Exposure = Mathf.Lerp(a.Exposure, b.Exposure, t),
            Stars = Mathf.Lerp(a.Stars, b.Stars, t),
        };
        // Sol: nasce a este, põe-se a oeste, mais a sul ao meio-dia. Abaixo de 4° passa para a lua.
        float sunEl = SunElevation(hour);
        if (sunEl >= 4f)
        {
            float az = Mathf.Lerp(-100f, 100f, (hour - SunRise) / (SunSet - SunRise)) + 180f;
            d.ToLight = Direction(sunEl, az);
            d.LightEnergy *= Math.Clamp((sunEl - 4f) / 5f, 0f, 1f);
        }
        else
        {
            float moonEl = Math.Max(MoonElevation(hour), 18f);
            float mh = Wrap24(hour - 19.5f);
            float az = Mathf.Lerp(-70f, 70f, Math.Clamp(mh / 11f, 0f, 1f)) + 200f;
            d.ToLight = Direction(moonEl, az);
            d.IsMoon = true;
            // Junto à troca sol ↔ lua a luz desce a zero e volta a subir (sem saltos nas sombras).
            float rise = SunRise + (SunSet - SunRise) * MathF.Asin(4f / 62f) / MathF.PI;
            float set = SunSet - (rise - SunRise);
            float dist = MathF.Min(MathF.Abs(Wrap24(hour - set + 12f) - 12f), MathF.Abs(Wrap24(hour - rise + 12f) - 12f));
            d.LightEnergy *= Math.Clamp(dist / 0.5f, 0f, 1f);
        }
        return d;
    }
}
