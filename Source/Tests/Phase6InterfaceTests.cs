using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;
using QuemMuge.Client;
using QuemMuge.Client.Audio;
using QuemMuge.Client.Net;
using QuemMuge.Client.UI;
using QuemMuge.Client.World;
using QuemMuge.Server;
using QuemMuge.Shared;
using QuemMuge.Shared.Net;

namespace QuemMuge.Tests;

/// <summary>Fase 6: personalização individual, estatísticas da ronda e construção real dos ecrãs.</summary>
public static class Phase6InterfaceTests
{
    private static Node Root => TestRunner.Current;

    private static async Task Frames(int n)
    {
        for (int i = 0; i < n; i++) await Root.ToSignal(Root.GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    /// <summary>Todo o texto visível de um ramo de interface (para verificar o conteúdo).</summary>
    private static string AllText(Node n)
    {
        var parts = new List<string>();
        if (n is Label l) parts.Add(l.Text);
        if (n is Button b) parts.Add(b.Text);
        if (n is TabContainer tc) for (int i = 0; i < tc.GetTabCount(); i++) parts.Add(tc.GetTabTitle(i));
        foreach (Node c in n.GetChildren()) parts.Add(AllText(c));
        return string.Join("\n", parts.Where(p => p != ""));
    }

    // ---------- Personalização ----------

    [Test]
    public static void Prefs_SanitizeAndPlayerVolumes()
    {
        var g = new GraphicsPrefs { RenderScale = 7, DecorDensity = -1, Fov = 300, MouseSensitivity = float.NaN, MaxFps = 33, Quality = (GraphicsQuality)9 };
        g.Sanitize();
        Assert.Near(1f, g.RenderScale);
        Assert.Near(0.25f, g.DecorDensity);
        Assert.Near(100f, g.Fov);
        Assert.Near(1f, g.MouseSensitivity);
        Assert.Equal(0, g.MaxFps, "limite inválido = sem limite");
        Assert.Equal(GraphicsQuality.Alta, g.Quality);
        Assert.Equal(0f, new GraphicsPrefs { Quality = GraphicsQuality.Baixa }.ShadowDistance, "qualidade baixa: sem sombras");

        var a = new AudioPrefs();
        Assert.Equal(1f, a.VolumeFor("Bruno"), "sem ajuste = 100%");
        a.SetVolumeFor("Bruno", 0f);
        a.SetVolumeFor("Carla", 5f);
        Assert.Equal(0f, a.VolumeFor("Bruno"), "silenciado");
        Assert.Equal(2f, a.VolumeFor("Carla"), "máximo 200%");
        a.SetVolumeFor("Carla", 1f);
        Assert.False(a.PlayerVolumes.ContainsKey("Carla"), "100% não precisa de ficar guardado");
        a.PlayerVolumes["X"] = float.NaN;
        a.Sanitize();
        Assert.False(a.PlayerVolumes.ContainsKey("X"), "valores inválidos no ficheiro são ignorados");
    }

    [Test]
    public static void Profile_SavesPersonalSettings()
    {
        string path = "user://teste_perfil_fase6.json";
        Profile.OverridePath = path;
        try
        {
            var p = new Profile { Name = "Ana" };
            p.Graphics.Fov = 90; p.Graphics.InvertY = true; p.Graphics.Quality = GraphicsQuality.Media; p.Graphics.DecorDensity = 0.5f;
            p.Audio.SetVolumeFor("Bruno", 0.4f);
            p.Save();
            var q = Profile.Load();
            Assert.Near(90f, q.Graphics.Fov);
            Assert.True(q.Graphics.InvertY);
            Assert.Equal(GraphicsQuality.Media, q.Graphics.Quality);
            Assert.Near(0.5f, q.Graphics.DecorDensity);
            Assert.Near(0.4f, q.Audio.VolumeFor("Bruno"));
        }
        finally
        {
            DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(path));
            Profile.OverridePath = null;
        }
    }

    [Test]
    public static void Graphics_HidingSpotsNeverReduced()
    {
        // Baixar a relva não pode dar vantagem: os esconderijos ficam sempre.
        foreach (var k in new[] { DecorKind.TallGrass, DecorKind.Bush, DecorKind.Fern })
            Assert.False(MapBuilder.IsLowDecor(k), $"{k} é esconderijo");
        foreach (var k in new[] { DecorKind.Grass, DecorKind.Clover, DecorKind.Pebble })
            Assert.True(MapBuilder.IsLowDecor(k), $"{k} pode ser reduzido");
    }

    [Test]
    public static async Task Graphics_QualityAppliesToSun()
    {
        var sun = new DirectionalLight3D();
        sun.AddToGroup(GraphicsPrefs.SunGroup);
        Root.AddChild(sun);
        var before = GraphicsPrefs.Current;
        try
        {
            new GraphicsPrefs { Quality = GraphicsQuality.Baixa, MaxFps = 60 }.Apply(Root.GetTree().Root);
            Assert.False(sun.ShadowEnabled, "baixa: sem sombras");
            Assert.Equal(60, Engine.MaxFps, "limite de imagens");
            new GraphicsPrefs { Quality = GraphicsQuality.Media, RenderScale = 0.75f }.Apply(Root.GetTree().Root);
            Assert.True(sun.ShadowEnabled, "média: com sombras");
            Assert.Near(45f, sun.DirectionalShadowMaxDistance);
            Assert.Near(0.75f, Root.GetTree().Root.Scaling3DScale, 1e-3f, "resolução 3D");
            await Frames(1);
        }
        finally
        {
            before.Apply(Root.GetTree().Root);
            Engine.MaxFps = 0;
            sun.QueueFree();
        }
    }

    // ---------- Estatísticas da ronda (servidor) ----------

    [Test]
    public static void RoundStats_ChallengesShotsAndCaught()
    {
        var mgr = new RoomManager(seed: 3) { RequireRecordings = false };
        var (room, _) = mgr.Create(1, "Ana", MatchSettings.Defaults().ToJson(), true);
        room.Join(2, "Bruno");
        room.PickSpecies(2, "vaca");
        Assert.Equal(null, room.StartMatch(1, 5));
        room.Update(0);
        Assert.Equal(1, room.Audio.StartChallengeNow(0.1), "desafio para o Bruno");
        room.Update(0.2 + room.Settings.ChallengeResponseSec);
        Assert.Equal((0, 1), room.Audio.ChallengeStats.GetValueOrDefault(2), "desafio falhado contado");
        room.Shoot(1, 1, 0, 0);
        Assert.Equal(1, room.Match.ShotsFired);
        Assert.True(room.Match.Elapsed > 0);
    }

    // ---------- Ecrãs (construídos de verdade) ----------

    private static RoundResultInfo SampleResult() => new()
    {
        Final = true, Round = 3, Rounds = 3, Winner = Winner.Hunters, Reason = "Todos os Animais foram apanhados!",
        Elapsed = 125, TimeLeft = 300, Shots = 4, NpcHits = 1, NpcCount = 16,
        Entries =
        {
            new ResultEntry(1, "Ana", Team.Hunter, false, 0, 11, "alpaca", 0, 0),
            new ResultEntry(2, "Bruno", Team.Animal, false, 4, 7, "vaca", 2, 1),
            new ResultEntry(3, "Carla", Team.Animal, false, 3, 9, "lobo", 1, 0),
        },
        Caught = { (2, 1, 83f), (3, 1, 125f) },
    };

    [Test]
    public static async Task ResultsView_ShowsEverything()
    {
        SpeciesIcons.Init(Root);
        var view = new ResultsView(SampleResult(), 2, 30);
        Root.AddChild(view);
        await Frames(2);
        string text = AllText(view);
        foreach (var expected in new[]
                 {
                     "O Caçador ganhou!", "Classificação final", "Animais encontrados", "Bruno (Vaca) — por Ana aos 1:23",
                     "Carla (Lobo) — por Ana aos 2:05", "Estatísticas da ronda", "Duração: 2:05", "Tiros: 4", "precisão: 50%",
                     "NPCs atingidos: 1 de 16", "(−30 s)", "Desafios de som: 3 cumpridos, 1 falhados", "2 ✓  1 ✗",
                 })
            Assert.True(text.Contains(expected), $"falta \"{expected}\" em:\n{text}");
        // Classificação final pelos pontos totais: Ana (11) > Carla (9) > Bruno (7).
        int ana = text.IndexOf("Ana"), carla = text.IndexOf("Carla"), bruno = text.IndexOf("Bruno");
        Assert.True(ana < carla && carla < bruno, "ordenado pelo total");
        view.QueueFree();
    }

    [Test]
    public static async Task SettingsPanel_HasAllTabs()
    {
        SpeciesIcons.Init(Root);
        VoiceChat.ForcedSimulation = "silencio";
        var voice = new VoiceChat();
        Root.AddChild(voice);
        var profile = new Profile { Name = "Ana" };
        var panel = new SettingsPanel(voice, profile, null, SettingsTab.Graficos);
        Root.AddChild(panel);
        try
        {
            await Frames(2);
            string text = AllText(panel);
            foreach (var expected in new[]
                     {
                         "Som e microfone", "Volume dos jogadores", "Gráficos", "Controlos", "Sensibilidade do microfone (ganho)",
                         "Teste: ouvir o meu microfone", "Ecrã inteiro", "Qualidade", "Resolução 3D", "Relva baixa e pedras",
                         "Sensibilidade do rato", "Inverter o eixo vertical do rato", "Campo de visão",
                         "Entra numa sala para ajustar o volume de cada jogador.",
                     })
                Assert.True(text.Contains(expected), $"falta \"{expected}\"");
            var tabs = panel.FindChildren("*", "TabContainer", true, false).OfType<TabContainer>().Single();
            Assert.Equal((int)SettingsTab.Graficos, tabs.CurrentTab, "abre no separador pedido");
        }
        finally
        {
            panel.QueueFree();
            voice.ReleaseMic();
            voice.QueueFree();
            VoiceChat.ForcedSimulation = "";
        }
    }
}
