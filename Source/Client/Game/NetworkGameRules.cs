using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Godot;
using QuemMuge.Client.Audio;
using QuemMuge.Client.Net;
using QuemMuge.Server;
using QuemMuge.Shared;
using QuemMuge.Shared.Net;

namespace QuemMuge.Client.Game;

/// <summary>Mira do Caçador (fica mais clara enquanto recarrega).</summary>
public partial class Crosshair : Control
{
    public float Ready { get; set; } = 1f;

    public Crosshair()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        CustomMinimumSize = new Vector2(40, 40);
    }

    public override void _Process(double delta) => QueueRedraw();

    public override void _Draw()
    {
        var c = Size / 2;
        var col = new Color(1, 1, 1, 0.35f + 0.6f * Ready);
        float gap = 4 + (1 - Ready) * 6;
        foreach (var d in new[] { Vector2.Up, Vector2.Down, Vector2.Left, Vector2.Right })
        {
            DrawLine(c + d * gap, c + d * (gap + 9), Colors.Black, 4);
            DrawLine(c + d * gap, c + d * (gap + 9), col, 2);
        }
        DrawCircle(c, 1.6f, col);
    }
}

/// <summary>Textos dos resultados (partilhados pela partida e pelo lobby).</summary>
public static class ResultsText
{
    public static string Title(RoundResultInfo r, int hunters) => r.Winner switch
    {
        Winner.Animals => "Os Animais ganharam!",
        Winner.Hunters => hunters > 1 ? "Os Caçadores ganharam!" : "O Caçador ganhou!",
        _ => "Ronda terminada",
    };

    public static string Table(RoundResultInfo r)
    {
        var sb = new StringBuilder();
        if (r.Final)
        {
            // Classificação final: todos pelos pontos de todas as rondas (o Caçador roda).
            sb.AppendLine("Classificação final:");
            int p = 1;
            foreach (var e in r.Entries.OrderByDescending(e => e.total))
                sb.AppendLine($"{p++}. {e.name}   {e.total:0} pontos{(e.role == Team.Hunter ? "   (Caçador na última ronda)" : "")}");
            return sb.ToString();
        }
        foreach (var e in r.Entries.Where(e => e.role == Team.Hunter)) sb.AppendLine($"Caçador: {e.name}");
        int pos = 1;
        foreach (var e in r.Entries.Where(e => e.role != Team.Hunter).OrderByDescending(e => e.total))
            sb.AppendLine($"{pos++}. {e.name}   ronda: {e.round:0}   total: {e.total:0}{(e.role == Team.Animal && !e.alive ? "   (apanhado)" : "")}");
        return sb.ToString();
    }
}

/// <summary>Regras na partida: NPCs, tiros, morte, tempo, pontuação e resultados das rondas.</summary>
public partial class NetworkGame
{
    private readonly Dictionary<int, RemoteActor> _npcs = new();
    public IReadOnlyDictionary<int, RemoteActor> Npcs => _npcs;
    private Label _timerLabel;
    private Label _roundLabel;
    private Crosshair _crosshair;
    private VBoxContainer _board;
    private PanelContainer _resultPanel;
    private Label _resultTitle;
    private Label _resultBody;
    private Label _resultCountdown;
    private RoundResultInfo _result;
    private double _lastShotLocal = -10;
    private double _boardRefreshAt;

    private float ServerNow => _latestServerTime + (float)(Time.GetTicksMsec() / 1000.0 - _latestReceivedAt);
    private bool InIntermission => Client.MatchState is { } st && st.MatchId == Client.Room?.MatchId && st.InIntermission;

    private void UpdateNpcs()
    {
        if (Client.Room == null || Client.NpcCatalogMatch != Client.Room.MatchId) return;
        var cat = Client.NpcCatalog;
        var st = Client.SnapshotNpcs;
        int n = Math.Min(cat.Count, st.Count);
        for (int i = 0; i < n; i++)
        {
            int id = NetConfig.NpcIdBase + i;
            if (!_npcs.TryGetValue(id, out var actor))
            {
                var species = SpeciesCatalog.Get(cat[i].species);
                if (species == null) continue;
                actor = RemoteActor.Create(id, Role.Animal, species, cat[i].variant);
                actor.RunSpeed = _settings.AnimalSpeed;
                _npcs[id] = actor;
                AddChild(actor);
            }
            var (pos, yaw, speed) = st[i];
            actor.Push(Client.SnapshotTime, new MoverState
            {
                Position = pos, Height = Map.HeightAt(pos), Yaw = yaw, Velocity = Movement.Forward(yaw) * speed,
            });
        }
    }

    // ---------- Tiros ----------

    /// <summary>Automação (testes com janelas): dispara mesmo sem o rato capturado.</summary>
    public bool AutomationControlled { get; set; }

    private bool CanShoot => Player != null && Client.Me?.PlayingAs == Team.Hunter && !InIntermission && !_menu.Visible
                             && (Input.MouseMode == Input.MouseModeEnum.Captured || AutomationControlled);

    /// <summary>Dispara (o servidor decide o que foi atingido, com base no que este ecrã mostrava).</summary>
    public bool TryShoot()
    {
        if (!CanShoot) return false;
        double now = Client.Now;
        if (now - _lastShotLocal < MatchRules.ShotCooldown) return false;
        _lastShotLocal = now;
        Client.Shoot(ServerNow - RemoteActor.InterpolationDelay, _rig.Yaw, _rig.Pitch);
        return true;
    }

    private void OnShot(ShotInfo s)
    {
        SoundFx.PlayAt(this, SoundFx.Gunshot, s.From, 2f);
        SpawnTracer(s.From + Vector3.Down * 0.15f, s.To);
        if (s.Kind != HitKind.None) SpawnImpact(s.To, s.Kind);
        bool iShot = s.ShooterId == Client.PlayerId;
        switch (s.Kind)
        {
            case HitKind.Npc:
                if (_npcs.TryGetValue(s.TargetId, out var npc))
                {
                    // O NPC atingido foge e faz o som gravado pelo jogador da sua espécie.
                    var rec = Voice.Recordings.ForSpecies(Client.Room, npc.Species?.Id);
                    RecordingLibrary.Play(rec, npc, npc.GlobalPosition + Vector3.Up * npc.Height * 0.7f, _settings.NpcVolume, 60f);
                }
                if (iShot) ShowToast($"Era um NPC!  −{_settings.NpcHitPenaltySec} s", new Color(1f, 0.5f, 0.35f));
                break;
            case HitKind.Animal:
            {
                string name = Member(s.TargetId)?.Name ?? "?";
                if (iShot) ShowToast($"Apanhaste {name}!  +{_settings.PlayerHitBonusSec} s", new Color(0.5f, 1f, 0.5f));
                else if (s.TargetId == Client.PlayerId) ShowToast("Foste apanhado! Agora estás a ver como espectador.", new Color(1f, 0.45f, 0.35f), 6);
                else ShowToast($"{name} foi apanhado!", new Color(1f, 0.8f, 0.5f));
                break;
            }
        }
    }

    private void SpawnTracer(Vector3 from, Vector3 to)
    {
        float len = from.DistanceTo(to);
        if (len < 0.5f) return;
        var mat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color(1f, 0.92f, 0.6f, 0.75f),
        };
        var mi = new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = 0.015f, BottomRadius = 0.015f, Height = len, Material = mat, RadialSegments = 6 },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        AddChild(mi);
        mi.GlobalPosition = (from + to) / 2;
        // O cilindro está alinhado com Y: roda-o para apontar de "from" para "to".
        var dir = (to - from).Normalized();
        var axis = Vector3.Up.Cross(dir);
        float angle = Mathf.Acos(Mathf.Clamp(Vector3.Up.Dot(dir), -1, 1));
        if (axis.LengthSquared() > 1e-6f) mi.GlobalBasis = new Basis(axis.Normalized(), angle);
        GetTree().CreateTimer(0.12).Timeout += mi.QueueFree;
    }

    private void SpawnImpact(Vector3 at, HitKind kind)
    {
        var mat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = kind == HitKind.World ? new Color(0.55f, 0.45f, 0.35f, 0.8f) : new Color(1f, 0.85f, 0.4f, 0.8f),
        };
        var mi = new MeshInstance3D { Mesh = new SphereMesh { Radius = 0.18f, Height = 0.36f, Material = mat } };
        AddChild(mi);
        mi.GlobalPosition = at;
        var tw = mi.CreateTween();
        tw.TweenProperty(mi, "scale", Vector3.One * 2.5f, 0.4);
        tw.Parallel().TweenProperty(mat, "albedo_color:a", 0f, 0.4);
        tw.TweenCallback(Callable.From(mi.QueueFree));
    }

    // ---------- Morte, tempo, tabela, resultados ----------

    /// <summary>Animal apanhado: passa a espectador (sempre em 3.ª pessoa).</summary>
    private void CheckDeath()
    {
        if (Player == null || !IsSpectator) return;
        Player.QueueFree();
        Player = null;
        _rig.SetThirdPerson(1.5f);
        CycleSpectator(1);
        UpdateHud();
    }

    private void OnRoundEnded(RoundResultInfo r)
    {
        _result = r;
        int hunters = r.Entries.Count(e => e.role == Team.Hunter);
        _resultTitle.Text = ResultsText.Title(r, hunters);
        _resultBody.Text = $"{r.Reason}\n\nRonda {r.Round} de {r.Rounds}\n\n{ResultsText.Table(r)}";
    }

    private void BuildRulesUi(CanvasLayer ui)
    {
        _timerLabel = OutlinedLabel(Vector2.Zero);
        _timerLabel.AddThemeFontSizeOverride("font_size", 38);
        _timerLabel.AddThemeConstantOverride("outline_size", 10);
        _timerLabel.HorizontalAlignment = HorizontalAlignment.Center;
        Place(_timerLabel, Control.LayoutPreset.CenterTop, -120, 4, 120, 52);
        ui.AddChild(_timerLabel);
        _roundLabel = OutlinedLabel(Vector2.Zero);
        _roundLabel.HorizontalAlignment = HorizontalAlignment.Center;
        Place(_roundLabel, Control.LayoutPreset.CenterTop, -200, 52, 200, 76);
        ui.AddChild(_roundLabel);

        _crosshair = new Crosshair { Visible = false };
        Place(_crosshair, Control.LayoutPreset.Center, -20, -20, 20, 20);
        ui.AddChild(_crosshair);

        var bp = new PanelContainer();
        var sb = new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.45f) };
        sb.SetCornerRadiusAll(6);
        sb.SetContentMarginAll(10);
        bp.AddThemeStyleboxOverride("panel", sb);
        Place(bp, Control.LayoutPreset.TopRight, -300, 12, -12, 40);
        _board = new VBoxContainer();
        bp.AddChild(_board);
        ui.AddChild(bp);

        _resultPanel = new PanelContainer { Visible = false };
        var rsb = new StyleBoxFlat { BgColor = new Color(0.08f, 0.1f, 0.09f, 0.92f) };
        rsb.SetCornerRadiusAll(10);
        rsb.SetContentMarginAll(24);
        _resultPanel.AddThemeStyleboxOverride("panel", rsb);
        Place(_resultPanel, Control.LayoutPreset.Center, -360, -230, 360, 230);
        var rbox = new VBoxContainer();
        rbox.AddThemeConstantOverride("separation", 10);
        _resultTitle = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        _resultTitle.AddThemeFontSizeOverride("font_size", 34);
        _resultTitle.AddThemeColorOverride("font_color", new Color(1f, 0.85f, 0.45f));
        rbox.AddChild(_resultTitle);
        _resultBody = new Label { HorizontalAlignment = HorizontalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _resultBody.AddThemeFontSizeOverride("font_size", 18);
        rbox.AddChild(_resultBody);
        _resultCountdown = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        _resultCountdown.AddThemeColorOverride("font_color", new Color(0.75f, 0.9f, 1f));
        rbox.AddChild(_resultCountdown);
        _resultPanel.AddChild(rbox);
        ui.AddChild(_resultPanel);
    }

    private void UpdateRulesUi()
    {
        if (_timerLabel == null) return;
        var st = Client.MatchState;
        bool current = st != null && st.MatchId == Client.Room?.MatchId;
        if (current)
        {
            float left = st.TimeLeft;
            if (!st.InIntermission && st.Winner == Winner.None) left -= (float)(Client.Now - st.ReceivedAt);
            left = Math.Max(0, left);
            _timerLabel.Text = $"{(int)left / 60}:{(int)left % 60:00}";
            _timerLabel.AddThemeColorOverride("font_color", left < 60 ? new Color(1f, 0.45f, 0.35f) : Colors.White);
            _roundLabel.Text = $"Ronda {st.Round} de {st.Rounds}";
        }

        _crosshair.Visible = Player != null && Client.Me?.PlayingAs == Team.Hunter && !InIntermission;
        _crosshair.Ready = (float)Math.Clamp((Client.Now - _lastShotLocal) / MatchRules.ShotCooldown, 0, 1);

        if (Player != null) Player.InputEnabled = !_menu.Visible && !InIntermission;

        _resultPanel.Visible = InIntermission && _result != null;
        if (_resultPanel.Visible)
        {
            float l = Math.Max(0, st.IntermissionLeft - (float)(Client.Now - st.ReceivedAt));
            _resultCountdown.Text = _result.Final ? $"Fim da partida. A voltar ao lobby em {l:0} s…" : $"Ronda seguinte em {l:0} s…";
        }

        if (current && Client.Now >= _boardRefreshAt)
        {
            _boardRefreshAt = Client.Now + 0.25;
            RefreshBoard(st);
        }
    }

    /// <summary>Tabela ao vivo: Caçador(es) e Animais por pontos; apanhados ficam esbatidos.</summary>
    private void RefreshBoard(MatchStatusInfo st)
    {
        foreach (Node c in _board.GetChildren()) { _board.RemoveChild(c); c.QueueFree(); }
        var title = new Label { Text = "Pontos" };
        title.AddThemeColorOverride("font_color", new Color(1f, 0.85f, 0.45f));
        _board.AddChild(title);
        var members = Client.Room.Members;
        foreach (var (id, e) in st.Players.Where(p => members.FirstOrDefault(m => m.Id == p.Key)?.PlayingAs == Team.Hunter))
            _board.AddChild(new Label { Text = $"Caçador: {Member(id)?.Name}" });
        foreach (var (id, e) in st.Players.Where(p => members.FirstOrDefault(m => m.Id == p.Key)?.PlayingAs == Team.Animal)
                                          .OrderByDescending(p => p.Value.total))
        {
            var m = Member(id);
            var l = new Label { Text = $"{m?.Name}{(id == Client.PlayerId ? " (tu)" : "")}   {e.total:0}{(e.alive ? "" : "   apanhado")}" };
            if (!e.alive) l.Modulate = new Color(1, 1, 1, 0.4f);
            if (m != null && !m.Connected) l.Text += "   [sem ligação]";
            _board.AddChild(l);
        }
        _board.AddChild(new Label { Text = $"NPCs atingidos: {st.NpcHits}", Modulate = new Color(1, 1, 1, 0.7f) });
    }
}
