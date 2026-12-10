using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Godot;
using QuemMuge.Shared;

namespace QuemMuge.Client.UI;

/// <summary>
/// Painel com TODAS as configurações da sala, agrupadas como no documento (Partida,
/// Jogadores, Áudio, Jogabilidade, Sala). Gera um campo por propriedade de
/// <see cref="MatchSettings"/>; em modo só de leitura (quem não é anfitrião) os campos ficam
/// bloqueados. As alterações são enviadas ao servidor, que as valida.
/// </summary>
public partial class SettingsForm : VBoxContainer
{
    private sealed record Field(string Property, string Label, string Section, double Min = 0, double Max = 0, double Step = 1, string Unit = "");

    private static readonly Field[] Fields =
    {
        new("InitialTimeSec", "Tempo inicial", "Partida", 30, 3600, 10, "s"),
        new("MaxTimeSec", "Tempo máximo", "Partida", 60, 3600, 10, "s"),
        new("NpcHitPenaltySec", "Penalização por atingir NPC", "Partida", 0, 300, 5, "s"),
        new("PlayerHitBonusSec", "Bónus por atingir jogador", "Partida", 0, 300, 5, "s"),
        new("Rounds", "Número de rondas", "Partida", 1, 20),
        new("MaxPlayers", "Máximo de jogadores", "Jogadores", 2, 16),
        new("HunterCount", "Número de Caçadores", "Jogadores", 1, 15),
        new("MaxAnimals", "Número máximo de Animais", "Jogadores", 1, 15),
        new("AutoTeams", "Equipas automáticas", "Jogadores"),
        new("AvailableSpecies", "Espécies disponíveis", "Jogadores"),
        new("NpcVolume", "Volume dos sons dos NPCs", "Áudio", 0, 1, 0.05),
        new("ProximityRadius", "Distância do chat de proximidade", "Áudio", 3, 200, 1, "m"),
        new("MinSoundIntensity", "Intensidade mínima de som", "Áudio", 0.005, 0.5, 0.005),
        new("ChallengeResponseSec", "Tempo para responder ao desafio", "Áudio", 3, 120, 1, "s"),
        new("ChallengeIntervalSec", "Intervalo entre desafios", "Áudio", 10, 600, 5, "s"),
        new("HunterSpeed", "Velocidade do Caçador", "Jogabilidade", 1, 20, 0.25, "m/s"),
        new("AnimalSpeed", "Velocidade dos Animais (e NPCs)", "Jogabilidade", 1, 20, 0.25, "m/s"),
        new("NpcFleeSec", "Duração da fuga dos NPCs", "Jogabilidade", 1, 60, 1, "s"),
        new("NpcsPerSpecies", "NPCs por manada (por espécie)", "Jogabilidade", 1, 30, 1, ""),
        new("FailHighlightSec", "Destaque de quem falha desafios", "Jogabilidade", 1, 120, 1, "s"),
        new("Scoring", "Sistema de pontuação", "Jogabilidade"),
        new("SoundDetectionRadius", "Distância de deteção de som", "Jogabilidade", 2, 200, 1, "m"),
        new("MissionPoints", "Pontos por mini-missão", "Jogabilidade", 0, 100, 5, ""),
        new("AmmoEnabled", "Munições limitadas (recarga na cabana)", "Jogabilidade"),
        new("MagazineSize", "Balas no carregador", "Jogabilidade", 1, 20, 1, ""),
        new("ReloadSec", "Tempo de recarga", "Jogabilidade", 1, 20, 1, "s"),
        new("TimeOfDay", "Hora do dia", "Partida"),
        new("DayCycleMinutes", "Duração do dia (ciclo automático)", "Partida", 5, 60, 1, "min"),
        new("RoomName", "Nome da sala", "Sala"),
        new("AccessCode", "Código de acesso", "Sala"),
        new("IsPublic", "Sala pública", "Sala"),
        new("AllowJoinInProgress", "Permitir entrar durante a partida", "Sala"),
        new("ManualStart", "Início manual da partida", "Sala"),
    };

    private static readonly Dictionary<ScoringMode, string> ScoringNames = new()
    {
        [ScoringMode.IntensidadeEProximidade] = "Intensidade e proximidade",
        [ScoringMode.SoProximidade] = "Só proximidade",
        [ScoringMode.SoIntensidade] = "Só intensidade",
    };

    private static readonly Dictionary<TimeOfDay, string> TimeNames = new()
    {
        [TimeOfDay.Manha] = "Manhã",
        [TimeOfDay.MeioDia] = "Meio-dia",
        [TimeOfDay.FimDeTarde] = "Fim de tarde",
        [TimeOfDay.Noite] = "Noite",
        [TimeOfDay.Ciclo] = "Ciclo automático (começa de manhã)",
    };

    /// <summary>O utilizador alterou um campo (já com o objeto atualizado).</summary>
    public event Action<MatchSettings> Changed;

    private MatchSettings _settings = MatchSettings.Defaults();
    private bool _editable;
    private bool _updating;
    private readonly Dictionary<string, Control> _controls = new();
    private readonly Dictionary<string, CheckBox> _speciesBoxes = new();

    public override void _Ready()
    {
        string section = null;
        GridContainer grid = null;
        foreach (var f in Fields)
        {
            if (f.Section != section)
            {
                section = f.Section;
                var title = new Label { Text = section };
                title.AddThemeFontSizeOverride("font_size", 17);
                title.AddThemeColorOverride("font_color", new Color(1, 0.85f, 0.45f));
                AddChild(title);
                grid = new GridContainer { Columns = 2 };
                grid.AddThemeConstantOverride("h_separation", 12);
                AddChild(grid);
            }
            grid.AddChild(new Label { Text = f.Label + (f.Unit != "" ? $" ({f.Unit})" : ""), CustomMinimumSize = new Vector2(260, 0) });
            grid.AddChild(BuildControl(f));
        }
        Apply(_settings, _editable);
    }

    private Control BuildControl(Field f)
    {
        var prop = typeof(MatchSettings).GetProperty(f.Property);
        Control c;
        if (f.Property == nameof(MatchSettings.AvailableSpecies))
        {
            var g = new GridContainer { Columns = 3 };
            foreach (var s in SpeciesCatalog.All)
            {
                var cb = new CheckBox { Text = s.Name };
                cb.Toggled += _ => OnSpeciesToggled();
                _speciesBoxes[s.Id] = cb;
                g.AddChild(cb);
            }
            c = g;
        }
        else if (prop.PropertyType == typeof(bool))
        {
            var cb = new CheckBox();
            cb.Toggled += v => Set(prop, v);
            c = cb;
        }
        else if (prop.PropertyType == typeof(string))
        {
            var le = new LineEdit { CustomMinimumSize = new Vector2(200, 0) };
            le.TextSubmitted += t => Set(prop, t);
            le.FocusExited += () => { if (!_updating && le.Text != (string)prop.GetValue(_settings)) Set(prop, le.Text); };
            if (f.Property == nameof(MatchSettings.AccessCode)) le.PlaceholderText = "4 a 8 letras/números";
            c = le;
        }
        else if (prop.PropertyType == typeof(ScoringMode))
        {
            var ob = new OptionButton();
            foreach (var (mode, name) in ScoringNames) ob.AddItem(name, (int)mode);
            ob.ItemSelected += i => Set(prop, (ScoringMode)ob.GetItemId((int)i));
            c = ob;
        }
        else if (prop.PropertyType == typeof(TimeOfDay))
        {
            var ob = new OptionButton();
            foreach (var (mode, name) in TimeNames) ob.AddItem(name, (int)mode);
            ob.ItemSelected += i => Set(prop, (TimeOfDay)ob.GetItemId((int)i));
            c = ob;
        }
        else
        {
            var sb = new SpinBox { MinValue = f.Min, MaxValue = f.Max, Step = f.Step, CustomMinimumSize = new Vector2(140, 0) };
            sb.ValueChanged += v => Set(prop, prop.PropertyType == typeof(int) ? (object)(int)Math.Round(v) : (float)v);
            c = sb;
        }
        _controls[f.Property] = c;
        return c;
    }

    private void Set(PropertyInfo prop, object value)
    {
        if (_updating || !_editable) return;
        var copy = _settings.Clone();
        prop.SetValue(copy, value);
        _settings = copy;
        Changed?.Invoke(copy.Clone());
    }

    private void OnSpeciesToggled()
    {
        if (_updating || !_editable) return;
        var ids = _speciesBoxes.Where(kv => kv.Value.ButtonPressed).Select(kv => kv.Key).ToList();
        if (ids.Count == SpeciesCatalog.All.Count) ids.Clear(); // todas = lista vazia
        var copy = _settings.Clone();
        copy.AvailableSpecies = ids;
        _settings = copy;
        Changed?.Invoke(copy.Clone());
    }

    /// <summary>Mostra as configurações (vindas do servidor) e define se o jogador as pode editar.</summary>
    public void Apply(MatchSettings settings, bool editable)
    {
        _settings = settings.Clone();
        _editable = editable;
        if (_controls.Count == 0) return;
        _updating = true;
        foreach (var f in Fields)
        {
            var prop = typeof(MatchSettings).GetProperty(f.Property);
            var c = _controls[f.Property];
            object v = prop.GetValue(_settings);
            switch (c)
            {
                case CheckBox cb: cb.ButtonPressed = (bool)v; cb.Disabled = !editable; break;
                case LineEdit le: if (!le.HasFocus()) le.Text = (string)v; le.Editable = editable; break;
                case OptionButton ob: ob.Select(ob.GetItemIndex(Convert.ToInt32(v, CultureInfo.InvariantCulture))); ob.Disabled = !editable; break;
                case SpinBox sb: sb.Value = Convert.ToDouble(v, CultureInfo.InvariantCulture); sb.Editable = editable; break;
            }
        }
        bool all = _settings.AvailableSpecies.Count == 0;
        foreach (var (id, cb) in _speciesBoxes)
        {
            cb.ButtonPressed = all || _settings.AvailableSpecies.Contains(id);
            cb.Disabled = !editable;
        }
        _updating = false;
    }
}
