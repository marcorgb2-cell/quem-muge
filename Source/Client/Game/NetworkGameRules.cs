using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using QuemMuge.Client.Actors;
using QuemMuge.Client.Audio;
using QuemMuge.Client.Net;
using QuemMuge.Client.UI;
using QuemMuge.Server;
using QuemMuge.Shared;
using QuemMuge.Shared.Net;

namespace QuemMuge.Client.Game;

/// <summary>Mira do Caçador: fica mais clara quando a arma está pronta e mostra um "X" ao acertar.</summary>
public partial class Crosshair : Control
{
    public float Ready { get; set; } = 1f;
    private double _hitUntil;
    private Color _hitColor;

    public Crosshair()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        CustomMinimumSize = new Vector2(40, 40);
    }

    /// <summary>Marcador de acerto (vermelho = animal, laranja = NPC).</summary>
    public void Hit(Color c)
    {
        _hitColor = c;
        _hitUntil = Time.GetTicksMsec() / 1000.0 + 0.35;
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
        double left = _hitUntil - Time.GetTicksMsec() / 1000.0;
        if (left > 0)
        {
            var hc = new Color(_hitColor, (float)Math.Min(1, left / 0.2));
            foreach (var d in new[] { new Vector2(1, 1), new Vector2(-1, 1), new Vector2(1, -1), new Vector2(-1, -1) })
            {
                DrawLine(c + d * 6, c + d * 14, Colors.Black, 5);
                DrawLine(c + d * 6, c + d * 14, hc, 3);
            }
        }
    }
}

/// <summary>Regras na partida: NPCs, tiros, morte, tempo, tabela de pontos e resultados das rondas.</summary>
public partial class NetworkGame
{
    private readonly Dictionary<int, RemoteActor> _npcs = new();
    public IReadOnlyDictionary<int, RemoteActor> Npcs => _npcs;
    private Label _timerLabel;
    private Label _roundLabel;
    private Crosshair _crosshair;
    private VBoxContainer _board;
    private string _boardKey = "";
    private PanelContainer _resultPanel;
    private VBoxContainer _resultBox;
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

    private bool CanShoot => Player != null && Client.Me?.PlayingAs == Team.Hunter && !InIntermission && !_menu.Visible && !Player.Stunned
                             && (Input.MouseMode == Input.MouseModeEnum.Captured || AutomationControlled);

    /// <summary>Dispara (o servidor decide o que foi atingido, com base no que este ecrã mostrava).</summary>
    public bool TryShoot()
    {
        if (!CanShoot) return false;
        double now = Client.Now;
        if (now - _lastShotLocal < MatchRules.ShotCooldown) return false;
        if (!HunterCanFire()) return false;
        _lastShotLocal = now;
        _shotsSinceStatus++;
        Client.Shoot(ServerNow - RemoteActor.InterpolationDelay, _rig.Yaw, _rig.Pitch);
        Player.Recoil(); // resposta imediata no ecrã; o resultado chega do servidor
        return true;
    }

    // ---------- Cocos (só por diversão) ----------

    /// <summary>Máximo de cocos desenhados ao mesmo tempo (os mais antigos saem primeiro).</summary>
    public const int MaxPoops = 150;
    private readonly List<PoopVisual> _poops = new();
    private double _lastPoopLocal = -10;
    public IReadOnlyList<PoopVisual> Poops => _poops;

    private bool CanPoop => Player != null && Client.Me?.PlayingAs == Team.Animal && Client.IsAlive(Client.PlayerId)
                            && !InIntermission && !_menu.Visible;

    /// <summary>Animal: pede ao servidor para deixar um coco (tecla C).</summary>
    public bool TryPoop()
    {
        if (!CanPoop) return false;
        double now = Client.Now;
        if (now - _lastPoopLocal < MatchRules.PoopCooldown) return false;
        _lastPoopLocal = now;
        Client.Poop();
        return true;
    }

    /// <summary>Sons de NPCs tocados neste cliente (testes e registo).</summary>
    public int NpcCallsPlayed { get; private set; }

    /// <summary>O servidor escolheu um NPC para fazer o som gravado pelo jogador da sua espécie.</summary>
    private void OnNpcCall(int npcId)
    {
        if (!_npcs.TryGetValue(npcId, out var npc)) return;
        var rec = Voice.Recordings.ForSpecies(Client.Room, npc.Species?.Id);
        if (rec == null) return; // o jogador dessa espécie ainda não gravou
        NpcCallsPlayed++;
        GD.Print($"[som-npc] {npc.Species?.Name} #{npcId - NetConfig.NpcIdBase} ({rec.Seconds:0.0} s)");
        RecordingLibrary.Play(rec, npc, npc.GlobalPosition + Vector3.Up * npc.Height * 0.7f, _settings.NpcVolume, 60f);
    }

    private void OnPoop(PoopInfo p)
    {
        double now = Time.GetTicksMsec() / 1000.0;
        var v = PoopVisual.Create(p.Id, p.OwnerId, p.Size, now);
        AddChild(v);
        v.GlobalPosition = p.Position;
        v.Rotation = new Vector3(0, (p.Id * 2.3999f) % Mathf.Tau, 0);
        _poops.Add(v);
        while (_poops.Count > MaxPoops) { _poops[0].QueueFree(); _poops.RemoveAt(0); }
        SoundFx.PlayAt(this, SoundFx.Plop, p.Position + Vector3.Up * 0.1f, -2f, 30f);
    }

    /// <summary>Tira os cocos que já passaram do tempo (e todos no fim de cada ronda).</summary>
    private void ExpirePoops(bool all = false)
    {
        double now = Time.GetTicksMsec() / 1000.0;
        for (int i = _poops.Count - 1; i >= 0; i--)
            if (all || now >= _poops[i].ExpiresAt || !GodotObject.IsInstanceValid(_poops[i]))
            {
                if (GodotObject.IsInstanceValid(_poops[i])) _poops[i].QueueFree();
                _poops.RemoveAt(i);
            }
    }

    private void OnShot(ShotInfo s)
    {
        bool iShot = s.ShooterId == Client.PlayerId;
        SoundFx.PlayAt(this, SoundFx.Gunshot, s.From, 2f);
        var dir = (s.To - s.From).Normalized();
        // O traço sai da arma (um pouco abaixo e à frente dos olhos), não do meio do ecrã.
        var muzzle = s.From + dir * 0.9f + Vector3.Down * (iShot ? 0.25f : 0.45f);
        SpawnTracer(muzzle, s.To);
        if (!iShot) Effects.MuzzleFlash(this, muzzle);
        if (!iShot && Remotes.TryGetValue(s.ShooterId, out var shooter)) shooter.ShowShot();
        if (s.Kind != HitKind.None) Effects.Impact(this, s.To, -dir, s.Kind);
        switch (s.Kind)
        {
            case HitKind.Npc:
                if (_npcs.TryGetValue(s.TargetId, out var npc))
                {
                    // O NPC atingido reage, foge e faz o som gravado pelo jogador da sua espécie.
                    npc.React();
                    var rec = Voice.Recordings.ForSpecies(Client.Room, npc.Species?.Id);
                    RecordingLibrary.Play(rec, npc, npc.GlobalPosition + Vector3.Up * npc.Height * 0.7f, _settings.NpcVolume, 60f);
                }
                if (iShot) { ShowToast($"Era um NPC!  −{_settings.NpcHitPenaltySec} s", UiTheme.Danger); _crosshair.Hit(new Color(1f, 0.6f, 0.2f)); }
                break;
            case HitKind.Animal:
            {
                string name = Member(s.TargetId)?.Name ?? "?";
                if (_remotes.TryGetValue(s.TargetId, out var victim)) Effects.DeathCopy(this, victim);
                if (iShot) { ShowToast($"Apanhaste {name}!  +{_settings.PlayerHitBonusSec} s", UiTheme.AnimalColor); _crosshair.Hit(new Color(1f, 0.15f, 0.1f)); }
                else if (s.TargetId == Client.PlayerId)
                {
                    if (Player != null) Effects.DeathCopy(this, Player.Visual);
                    ShowToast("Foste apanhado! Agora estás a ver como espectador.", UiTheme.Danger, 6);
                }
                else ShowToast($"{name} foi apanhado!", UiTheme.Gold);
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
            Mesh = new CylinderMesh { TopRadius = 0.012f, BottomRadius = 0.012f, Height = len, Material = mat, RadialSegments = 6 },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        AddChild(mi);
        mi.GlobalPosition = (from + to) / 2;
        // O cilindro está alinhado com Y: roda-o para apontar de "from" para "to".
        var dir = (to - from).Normalized();
        var axis = Vector3.Up.Cross(dir);
        float angle = Mathf.Acos(Mathf.Clamp(Vector3.Up.Dot(dir), -1, 1));
        if (axis.LengthSquared() > 1e-6f) mi.GlobalBasis = new Basis(axis.Normalized(), angle);
        var tw = mi.CreateTween();
        tw.TweenProperty(mat, "albedo_color:a", 0f, 0.15);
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
        ExpirePoops(all: true);
        _result = r;
        foreach (Node c in _resultBox.GetChildren()) { _resultBox.RemoveChild(c); c.QueueFree(); }
        _resultBox.AddChild(new ResultsView(r, Client.PlayerId, _settings.NpcHitPenaltySec));
    }

    private void BuildRulesUi(CanvasLayer ui)
    {
        _timerLabel = OutlinedLabel(Vector2.Zero);
        _timerLabel.AddThemeFontSizeOverride("font_size", 40);
        _timerLabel.AddThemeConstantOverride("outline_size", 10);
        _timerLabel.HorizontalAlignment = HorizontalAlignment.Center;
        Place(_timerLabel, Control.LayoutPreset.CenterTop, -120, 4, 120, 54);
        ui.AddChild(_timerLabel);
        _roundLabel = OutlinedLabel(Vector2.Zero);
        _roundLabel.HorizontalAlignment = HorizontalAlignment.Center;
        Place(_roundLabel, Control.LayoutPreset.CenterTop, -200, 54, 200, 78);
        ui.AddChild(_roundLabel);

        _crosshair = new Crosshair { Visible = false };
        Place(_crosshair, Control.LayoutPreset.Center, -20, -20, 20, 20);
        ui.AddChild(_crosshair);

        var bp = new PanelContainer();
        bp.AddThemeStyleboxOverride("panel", UiTheme.Box(new Color(0, 0, 0, 0.45f), new Color(1, 1, 1, 0.08f), 8, 8));
        Place(bp, Control.LayoutPreset.TopRight, -320, 12, -12, 40);
        bp.GrowHorizontal = Control.GrowDirection.Begin;
        _board = new VBoxContainer();
        _board.AddThemeConstantOverride("separation", 2);
        bp.AddChild(_board);
        ui.AddChild(bp);

        _resultPanel = new PanelContainer { Visible = false };
        _resultPanel.AddThemeStyleboxOverride("panel", UiTheme.Box(new Color(0.06f, 0.08f, 0.07f, 0.94f), UiTheme.Gold, 12, 22));
        Place(_resultPanel, Control.LayoutPreset.Center, -540, -290, 540, 290);
        var rbox = new VBoxContainer();
        rbox.AddThemeConstantOverride("separation", 12);
        _resultBox = new VBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        rbox.AddChild(_resultBox);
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
            _timerLabel.Text = ResultsView.Clock(MathF.Floor(left));
            _timerLabel.AddThemeColorOverride("font_color", left < 60 ? UiTheme.Danger : Colors.White);
            _roundLabel.Text = $"Ronda {st.Round} de {st.Rounds}";
        }

        _crosshair.Visible = Player != null && Client.Me?.PlayingAs == Team.Hunter && !InIntermission;
        _crosshair.Ready = (float)Math.Clamp((Client.Now - _lastShotLocal) / MatchRules.ShotCooldown, 0, 1);

        if (Player != null) Player.InputEnabled = !_menu.Visible && !InIntermission;

        _resultPanel.Visible = InIntermission && _result != null;
        if (_resultPanel.Visible)
        {
            float l = Math.Max(0, st.IntermissionLeft - (float)(Client.Now - st.ReceivedAt));
            _resultCountdown.Text = _result.Final ? $"Fim da partida. A voltar ao lobby em {l:0} s…" : $"Ronda seguinte em {l:0} s…  (o Caçador muda)";
        }

        if (current && Client.Now >= _boardRefreshAt)
        {
            _boardRefreshAt = Client.Now + 0.25;
            RefreshBoard(st);
        }
    }

    /// <summary>
    /// Tabela ao vivo: posição, retrato do animal, nome e pontos; os apanhados ficam
    /// esbatidos. O Caçador aparece por cima (não pontua).
    /// </summary>
    private void RefreshBoard(MatchStatusInfo st)
    {
        var members = Client.Room.Members;
        var hunters = st.Players.Keys.Where(id => members.FirstOrDefault(m => m.Id == id)?.PlayingAs == Team.Hunter).ToList();
        var animals = st.Players.Where(p => members.FirstOrDefault(m => m.Id == p.Key)?.PlayingAs == Team.Animal)
                                .OrderByDescending(p => p.Value.total).ThenBy(p => p.Key).ToList();
        string key = string.Join(";", hunters) + "|" + string.Join(";", animals.Select(p =>
            $"{p.Key}:{p.Value.total:0}:{p.Value.alive}:{members.FirstOrDefault(m => m.Id == p.Key)?.Connected}")) + "|" + st.NpcHits;
        if (key == _boardKey) return;
        _boardKey = key;

        foreach (Node c in _board.GetChildren()) { _board.RemoveChild(c); c.QueueFree(); }
        var title = UiTheme.Title("Classificação", 16);
        _board.AddChild(title);
        foreach (int id in hunters)
            _board.AddChild(BoardRow("", SpeciesIcons.Hunter, $"{Member(id)?.Name}{(id == Client.PlayerId ? " (tu)" : "")}", "Caçador", UiTheme.HunterColor, true));
        int pos = 1;
        foreach (var (id, e) in animals)
        {
            var m = Member(id);
            string name = $"{m?.Name}{(id == Client.PlayerId ? " (tu)" : "")}{(m != null && !m.Connected ? " ⚠" : "")}";
            var row = BoardRow($"{pos++}.", SpeciesIcons.ForSpecies(m?.SpeciesId), name, $"{e.total:0}", UiTheme.Gold, e.alive);
            if (m != null && !m.Connected) row.TooltipText = "Sem ligação: o servidor controla-o como um NPC";
            _board.AddChild(row);
        }
        var npc = UiTheme.Hint($"NPCs atingidos: {st.NpcHits}");
        _board.AddChild(npc);
    }

    private static HBoxContainer BoardRow(string place, Texture2D icon, string name, string value, Color valueColor, bool alive)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 6);
        var p = new Label { Text = place, CustomMinimumSize = new Vector2(24, 0), HorizontalAlignment = HorizontalAlignment.Right };
        p.AddThemeColorOverride("font_color", UiTheme.Gold);
        row.AddChild(p);
        row.AddChild(SpeciesIcons.Rect(icon, 30));
        row.AddChild(new Label { Text = name, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipText = true, CustomMinimumSize = new Vector2(150, 0) });
        var v = new Label { Text = value, HorizontalAlignment = HorizontalAlignment.Right, CustomMinimumSize = new Vector2(56, 0) };
        v.AddThemeColorOverride("font_color", valueColor);
        row.AddChild(v);
        if (!alive) row.Modulate = new Color(0.6f, 0.6f, 0.6f, 0.45f); // apanhado: linha escurecida
        return row;
    }
}

/// <summary>Efeitos visuais curtos (clarão do tiro, impacto, animal apanhado).</summary>
public static class Effects
{
    public static void MuzzleFlash(Node parent, Vector3 at)
    {
        var light = new OmniLight3D { LightColor = new Color(1f, 0.8f, 0.45f), LightEnergy = 4f, OmniRange = 6f, ShadowEnabled = false };
        parent.AddChild(light);
        light.GlobalPosition = at;
        var tw = light.CreateTween();
        tw.TweenProperty(light, "light_energy", 0f, 0.09);
        tw.TweenCallback(Callable.From(light.QueueFree));
    }

    /// <summary>Pó (chão/árvore/rocha) ou pelos (animal) a saltar do ponto atingido.</summary>
    public static void Impact(Node parent, Vector3 at, Vector3 normal, HitKind kind)
    {
        bool creature = kind is HitKind.Npc or HitKind.Animal;
        var mat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            VertexColorUseAsAlbedo = true,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
        };
        var p = new CpuParticles3D
        {
            Emitting = false,
            OneShot = true,
            Explosiveness = 0.95f,
            Amount = creature ? 18 : 26,
            Lifetime = creature ? 0.5f : 0.8f,
            Mesh = new QuadMesh { Size = Vector2.One * (creature ? 0.08f : 0.14f), Material = mat },
            Direction = normal == Vector3.Zero ? Vector3.Up : normal,
            Spread = 55f,
            InitialVelocityMin = 1.5f,
            InitialVelocityMax = creature ? 3.5f : 4.5f,
            Gravity = new Vector3(0, creature ? -6f : -3f, 0),
            ScaleAmountMin = 0.6f,
            ScaleAmountMax = 1.4f,
            Color = creature ? new Color(0.95f, 0.88f, 0.75f) : new Color(0.55f, 0.47f, 0.36f),
            ColorRamp = Fade(),
        };
        parent.AddChild(p);
        p.GlobalPosition = at;
        p.Emitting = true;
        p.GetTree().CreateTimer(1.2).Timeout += p.QueueFree;
    }

    private static Gradient Fade()
    {
        var g = new Gradient();
        g.SetColor(0, Colors.White);
        g.SetColor(1, new Color(1, 1, 1, 0));
        return g;
    }

    /// <summary>
    /// O jogador apanhado sai logo do jogo no servidor; para não "desaparecer" de repente,
    /// fica uma cópia a fazer a animação de cair que depois se afunda no chão.
    /// </summary>
    public static void DeathCopy(Node parent, Node3D source)
    {
        if (source == null || !GodotObject.IsInstanceValid(source)) return;
        var species = source switch { RemoteActor ra => ra.Species, LocalPlayer lp => lp.Species, _ => null };
        int variant = source is RemoteActor r ? r.Variant : source is LocalPlayer l ? l.Variant : 0;
        if (species == null) return;
        var v = AnimalVisual.Create(species, variant);
        parent.AddChild(v);
        v.GlobalTransform = source.GlobalTransform;
        if (v.HasAnimation(AnimalAnim.Death)) v.PlayOnce(AnimalAnim.Death);
        else v.Play(AnimalAnim.HitReact);
        var tw = v.CreateTween();
        tw.TweenInterval(2.2);
        tw.TweenProperty(v, "position:y", v.Position.Y - species.Height * 1.2f, 1.2);
        tw.TweenCallback(Callable.From(v.QueueFree));
    }
}
