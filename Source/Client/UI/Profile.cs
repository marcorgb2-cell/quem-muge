using System.Text.Json;
using Godot;

namespace QuemMuge.Client.UI;

/// <summary>Dados locais deste jogador (só neste PC): nome e últimos valores usados no menu.</summary>
public sealed class Profile
{
    public string Name { get; set; } = "";
    public string LastAddress { get; set; } = "";
    public string LastRoomName { get; set; } = "";
    /// <summary>Definições pessoais de som e microfone.</summary>
    public QuemMuge.Client.Audio.AudioPrefs Audio { get; set; } = new();
    /// <summary>Opções gráficas e de controlo.</summary>
    public GraphicsPrefs Graphics { get; set; } = new();

    public const string Path = "user://perfil.json";

    /// <summary>Caminho alternativo (testes/automação), para não mexer no perfil real.</summary>
    public static string OverridePath { get; set; }

    public static Profile Load()
    {
        string path = OverridePath ?? Path;
        if (!FileAccess.FileExists(path)) return FirstRun();
        try
        {
            var p = JsonSerializer.Deserialize<Profile>(FileAccess.GetFileAsString(path)) ?? new Profile();
            p.Audio ??= new();
            p.Audio.Sanitize();
            p.Graphics ??= new();
            p.Graphics.Sanitize();
            return p;
        }
        catch (JsonException) { return FirstRun(); }
    }

    /// <summary>Primeira vez neste PC: com placa gráfica integrada começa na qualidade Baixa.</summary>
    private static Profile FirstRun()
    {
        var p = new Profile { Name = "Jogador" };
        p.Graphics.Quality = GraphicsPrefs.SuggestedQuality(RenderingServer.GetVideoAdapterType());
        return p;
    }

    public void Save()
    {
        using var f = FileAccess.Open(OverridePath ?? Path, FileAccess.ModeFlags.Write);
        f?.StoreString(JsonSerializer.Serialize(this));
    }
}
