using System;
using System.Linq;
using Godot;
using QuemMuge.Client.Net;
using QuemMuge.Shared;
using QuemMuge.Shared.Net;

namespace QuemMuge.Client.UI;

/// <summary>
/// Ecrã de resultados de uma ronda (ou da partida inteira): equipa vencedora, pontuações dos
/// jogadores com o retrato do animal, animais encontrados (por quem e quando) e estatísticas
/// da ronda. Usado na pausa entre rondas e no lobby depois da partida.
/// </summary>
public partial class ResultsView : VBoxContainer
{
    private readonly RoundResultInfo _r;
    private readonly int _me;
    private readonly float _npcPenalty;

    public ResultsView(RoundResultInfo result, int myId, float npcPenaltySec)
    {
        _r = result;
        _me = myId;
        _npcPenalty = npcPenaltySec;
    }

    public static string WinnerTitle(RoundResultInfo r) => r.Winner switch
    {
        Winner.Animals => "Os Animais ganharam!",
        Winner.Hunters => r.Entries.Count(e => e.role == Team.Hunter) > 1 ? "Os Caçadores ganharam!" : "O Caçador ganhou!",
        _ => "Ronda terminada",
    };

    public static string Clock(float s)
    {
        int t = (int)MathF.Round(Math.Max(0, s));
        return $"{t / 60}:{t % 60:00}";
    }

    public override void _Ready()
    {
        AddThemeConstantOverride("separation", 10);
        var title = new Label { Text = WinnerTitle(_r), HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeFontSizeOverride("font_size", 36);
        title.AddThemeColorOverride("font_color", _r.Winner == Winner.Hunters ? UiTheme.HunterColor : _r.Winner == Winner.Animals ? UiTheme.AnimalColor : UiTheme.Gold);
        AddChild(title);
        var sub = new Label { Text = $"{_r.Reason}   ·   Ronda {_r.Round} de {_r.Rounds}", HorizontalAlignment = HorizontalAlignment.Center };
        sub.AddThemeColorOverride("font_color", UiTheme.Muted);
        AddChild(sub);

        var cols = new HBoxContainer();
        cols.AddThemeConstantOverride("separation", 24);
        AddChild(cols);
        var left = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        left.AddThemeConstantOverride("separation", 6);
        cols.AddChild(left);
        var right = new VBoxContainer { CustomMinimumSize = new Vector2(300, 0) };
        right.AddThemeConstantOverride("separation", 6);
        cols.AddChild(right);

        // Pontuações (na última ronda: classificação final pelos pontos de todas as rondas).
        left.AddChild(UiTheme.Title(_r.Final ? "Classificação final" : "Pontuações"));
        var grid = new GridContainer { Columns = 6 };
        grid.AddThemeConstantOverride("h_separation", 14);
        grid.AddThemeConstantOverride("v_separation", 4);
        foreach (var h in new[] { "", "", "Jogador", _r.Final ? "Última ronda" : "Ronda", "Total", "Desafios" }) grid.AddChild(Head(h));
        var ordered = _r.Final
            ? _r.Entries.OrderByDescending(e => e.total).ToList()
            : _r.Entries.OrderBy(e => e.role == Team.Hunter ? 0 : 1).ThenByDescending(e => e.round).ToList();
        int pos = 1;
        foreach (var e in ordered)
        {
            bool hunter = e.role == Team.Hunter;
            string place = _r.Final || !hunter ? $"{pos++}.º" : "";
            grid.AddChild(Cell(place, UiTheme.Gold));
            grid.AddChild(SpeciesIcons.Rect(hunter && !_r.Final ? SpeciesIcons.Hunter : SpeciesIcons.ForSpecies(e.species) ?? SpeciesIcons.Hunter, 40));
            var name = new HBoxContainer();
            name.AddThemeConstantOverride("separation", 8);
            name.AddChild(new Label { Text = e.name + (e.id == _me ? " (tu)" : "") });
            // Na classificação final o estado refere-se só à última ronda (o Caçador roda).
            string when = _r.Final ? "última ronda: " : "";
            if (hunter) name.AddChild(UiTheme.Badge(when + "Caçador", UiTheme.HunterColor));
            else if (e.role == Team.Animal && !e.alive) name.AddChild(UiTheme.Badge(when + "apanhado", UiTheme.Danger));
            else if (e.role == Team.Animal) name.AddChild(UiTheme.Badge(when + "escapou", UiTheme.AnimalColor));
            grid.AddChild(name);
            grid.AddChild(Cell(hunter ? "—" : $"{e.round:0}"));
            grid.AddChild(Cell($"{e.total:0}", UiTheme.Gold));
            grid.AddChild(Cell(hunter ? "—" : e.challengesOk + e.challengesFailed == 0 ? "—" : $"{e.challengesOk} ✓  {e.challengesFailed} ✗"));
            if (!_r.Final && e.role == Team.Animal && !e.alive)
                for (int i = grid.GetChildCount() - 6; i < grid.GetChildCount(); i++) ((CanvasItem)grid.GetChild(i)).Modulate = new Color(1, 1, 1, 0.55f);
        }
        left.AddChild(grid);

        // Animais encontrados.
        right.AddChild(UiTheme.Title("Animais encontrados"));
        if (_r.Caught.Count == 0) right.AddChild(UiTheme.Hint("Nenhum animal foi encontrado."));
        foreach (var (id, by, at) in _r.Caught.OrderBy(c => c.at))
        {
            var e = _r.Entries.FirstOrDefault(x => x.id == id);
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 8);
            row.AddChild(SpeciesIcons.Rect(SpeciesIcons.ForSpecies(e?.species), 30));
            string sp = SpeciesCatalog.Get(e?.species)?.Name ?? "?";
            row.AddChild(new Label { Text = $"{_r.NameOf(id)} ({sp}) — por {_r.NameOf(by)} aos {Clock(at)}" });
            right.AddChild(row);
        }

        // Estatísticas da ronda.
        right.AddChild(UiTheme.Title("Estatísticas da ronda"));
        int ok = _r.Entries.Sum(e => e.challengesOk), failed = _r.Entries.Sum(e => e.challengesFailed);
        string stats =
            $"Duração: {Clock(_r.Elapsed)}" + (_r.Winner == Winner.Hunters ? $"   (sobravam {Clock(_r.TimeLeft)})" : "") + "\n" +
            $"Tiros: {_r.Shots}   ·   precisão: {_r.Accuracy * 100:0}%\n" +
            $"NPCs atingidos: {_r.NpcHits} de {_r.NpcCount}" + (_r.NpcHits > 0 ? $"   (−{_r.NpcHits * _npcPenalty:0} s)" : "") + "\n" +
            $"Animais apanhados: {_r.Caught.Count} de {_r.Entries.Count(e => e.role == Team.Animal)}\n" +
            $"Desafios de som: {ok} cumpridos, {failed} falhados";
        right.AddChild(new Label { Text = stats });
    }

    private static Label Head(string t)
    {
        var l = new Label { Text = t };
        l.AddThemeColorOverride("font_color", UiTheme.Muted);
        l.AddThemeFontSizeOverride("font_size", 14);
        return l;
    }

    private static Label Cell(string t, Color? c = null)
    {
        var l = new Label { Text = t, VerticalAlignment = VerticalAlignment.Center, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        if (c != null) l.AddThemeColorOverride("font_color", c.Value);
        return l;
    }
}
