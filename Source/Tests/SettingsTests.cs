using QuemMuge.Shared;

namespace QuemMuge.Tests;

public static class SettingsTests
{
    [Test]
    public static void Defaults_MatchTheDocument()
    {
        var s = MatchSettings.Defaults();
        Assert.Equal(420, s.InitialTimeSec, "tempo inicial");
        Assert.Equal(600, s.MaxTimeSec, "tempo máximo");
        Assert.Equal(30, s.NpcHitPenaltySec, "penalização NPC");
        Assert.Equal(30, s.PlayerHitBonusSec, "bónus jogador");
        Assert.Equal(0, s.Sanitize().Count, "as predefinições já são válidas");
    }

    [Test]
    public static void Sanitize_KeepsInitialTimeBelowMax()
    {
        var s = new MatchSettings { InitialTimeSec = 900, MaxTimeSec = 600 };
        s.Sanitize();
        Assert.Equal(600, s.InitialTimeSec);
    }

    [Test]
    public static void Sanitize_TeamsFitInRoom()
    {
        var s = new MatchSettings { MaxPlayers = 4, HunterCount = 9, MaxAnimals = 9 };
        s.Sanitize();
        Assert.Equal(3, s.HunterCount, "fica pelo menos um lugar para Animais");
        Assert.Equal(1, s.MaxAnimals);
    }

    [Test]
    public static void Sanitize_RejectsNonFiniteAndCleansText()
    {
        var s = new MatchSettings
        {
            ProximityRadius = float.NaN,
            RoomName = "   " + new string('x', 80),
            AccessCode = " ab12 ",
            AvailableSpecies = new() { "Lobo", "lobo", " ", "VACA" },
        };
        s.Sanitize();
        Assert.Near(3f, s.ProximityRadius);
        Assert.Equal(MatchSettings.MaxRoomNameLength, s.RoomName.Length);
        Assert.Equal("AB12", s.AccessCode);
        Assert.Equal("lobo,vaca", string.Join(",", s.AvailableSpecies));
    }

    [Test]
    public static void Json_RoundTripAndBadInput()
    {
        var s = new MatchSettings { Rounds = 5, Scoring = ScoringMode.SoProximidade, RoomName = "Quinta" };
        var back = MatchSettings.FromJson(s.ToJson());
        Assert.Equal(5, back.Rounds);
        Assert.Equal(ScoringMode.SoProximidade, back.Scoring);
        Assert.Equal("Quinta", back.RoomName);

        var bad = MatchSettings.FromJson("{\"rounds\": 999, \"scoring\": \"Batota\"}");
        Assert.Equal(420, bad.InitialTimeSec, "JSON inválido cai nas predefinições");
        var clamped = MatchSettings.FromJson("{\"rounds\": 999}");
        Assert.Equal(20, clamped.Rounds, "valores enviados pela rede são limitados");
    }
}
