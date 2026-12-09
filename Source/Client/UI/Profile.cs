using System.Text.Json;
using Godot;

namespace QuemMuge.Client.UI;

/// <summary>Dados locais deste jogador (só neste PC): nome e últimos valores usados no menu.</summary>
public sealed class Profile
{
    public string Name { get; set; } = "";
    public string LastAddress { get; set; } = "";
    public string LastRoomName { get; set; } = "";

    public const string Path = "user://perfil.json";

    /// <summary>Caminho alternativo (testes/automação), para não mexer no perfil real.</summary>
    public static string OverridePath { get; set; }

    public static Profile Load()
    {
        string path = OverridePath ?? Path;
        if (!FileAccess.FileExists(path)) return new Profile { Name = "Jogador" };
        try { return JsonSerializer.Deserialize<Profile>(FileAccess.GetFileAsString(path)) ?? new Profile(); }
        catch (JsonException) { return new Profile { Name = "Jogador" }; }
    }

    public void Save()
    {
        using var f = FileAccess.Open(OverridePath ?? Path, FileAccess.ModeFlags.Write);
        f?.StoreString(JsonSerializer.Serialize(this));
    }
}
