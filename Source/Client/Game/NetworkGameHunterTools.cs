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

/// <summary>
/// Etapa 4 no ecrã: munições e recarga (Caçador), cão de guarda (G), marcador do cão, rasteira (F,
/// Animais) e a queda do Caçador (vista por todos e na câmara do próprio).
/// </summary>
public partial class NetworkGame
{
    private Label _ammoLabel;
    private ProgressBar _reloadBar;
    private Label _dogLabel;
    private Label _tripLabel;
    private Label _dayLabel;
    private readonly Dictionary<int, DogVisual> _dogs = new();
    private double _tripReadyAt;
    private int _shotsSinceStatus;
    public IReadOnlyDictionary<int, DogVisual> Dogs => _dogs;
    /// <summary>Automação/testes: rasteiras e latidos vistos neste cliente.</summary>
    public int TripsSeen { get; private set; }
    public int BarksHeard { get; private set; }
    public event Action<string> ToolEvent;
    /// <summary>Luz do mapa (hora do dia).</summary>
    public World.DayLighting Lighting { get; private set; }

    private bool IsHunter => Client.Me?.PlayingAs == Team.Hunter && Player != null;

    private void HookTools(bool on)
    {
        if (on)
        {
            Client.HunterStatusChanged += OnHunterStatus;
            Client.DogPlaced += OnDogPlaced;
            Client.DogGone += OnDogGone;
            Client.DogBarked += OnDogBark;
            Client.DogAlerted += OnDogAlert;
            Client.Tripped += OnTripped;
            Client.DayTimeChanged += OnDayTime;
        }
        else
        {
            Client.HunterStatusChanged -= OnHunterStatus;
            Client.DogPlaced -= OnDogPlaced;
            Client.DogGone -= OnDogGone;
            Client.DogBarked -= OnDogBark;
            Client.DogAlerted -= OnDogAlert;
            Client.Tripped -= OnTripped;
            Client.DayTimeChanged -= OnDayTime;
        }
    }

    private void BuildToolsUi(CanvasLayer ui)
    {
        _ammoLabel = OutlinedLabel(Vector2.Zero);
        _ammoLabel.AddThemeFontSizeOverride("font_size", 24);
        _ammoLabel.HorizontalAlignment = HorizontalAlignment.Right;
        Place(_ammoLabel, Control.LayoutPreset.BottomRight, -460, -96, -24, -62);
        ui.AddChild(_ammoLabel);
        _reloadBar = new ProgressBar { ShowPercentage = false, Visible = false };
        Place(_reloadBar, Control.LayoutPreset.BottomRight, -260, -58, -24, -46);
        ui.AddChild(_reloadBar);
        _dogLabel = OutlinedLabel(Vector2.Zero);
        _dogLabel.HorizontalAlignment = HorizontalAlignment.Right;
        Place(_dogLabel, Control.LayoutPreset.BottomRight, -460, -40, -24, -16);
        ui.AddChild(_dogLabel);
        _tripLabel = OutlinedLabel(new Vector2(16, 60));
        ui.AddChild(_tripLabel);
        _dayLabel = OutlinedLabel(Vector2.Zero);
        _dayLabel.HorizontalAlignment = HorizontalAlignment.Center;
        _dayLabel.AddThemeFontSizeOverride("font_size", 15);
        _dayLabel.AddThemeColorOverride("font_color", new Color(0.92f, 0.92f, 0.85f));
        Place(_dayLabel, Control.LayoutPreset.CenterTop, -160, 82, 160, 102);
        ui.AddChild(_dayLabel);
    }

    // ---------- Caçador: munições ----------

    private int AmmoNow => Client.HunterStatus is { } s ? Math.Max(0, s.Ammo - _shotsSinceStatus) : int.MaxValue;

    /// <summary>Antes de disparar: caído ou sem munições não dispara (o servidor confirma o mesmo).</summary>
    private bool HunterCanFire()
    {
        if (Player?.Stunned == true) return false;
        if (Client.HunterStatus is { AmmoEnabled: true } && AmmoNow <= 0)
        {
            ShowToast("Sem munições! Volta à cabana e fica no círculo amarelo para recarregar.", UiTheme.Danger, 3f);
            return false;
        }
        return true;
    }

    private void OnHunterStatus() => _shotsSinceStatus = 0;

    // ---------- Caçador: cão ----------

    /// <summary>Onde a mira toca no chão (até 12 m); se não toca, 12 m em frente.</summary>
    private Vector3 DogTarget()
    {
        var eye = Player.GlobalPosition + Vector3.Up * MoverParams.HunterEyeHeight;
        var dir = MatchRules.AimDirection(_rig.Yaw, _rig.Pitch);
        Vector3 p = eye;
        for (float s = 0.25f; s <= MatchRules.DogPlaceRange; s += 0.25f)
        {
            p = eye + dir * s;
            if (p.Y <= Map.HeightAt(p.X, p.Z)) return new Vector3(p.X, Map.HeightAt(p.X, p.Z), p.Z);
        }
        var flat = new Vector2(dir.X, dir.Z);
        var g = new Vector2(eye.X, eye.Z) + (flat.LengthSquared() > 1e-6f ? flat.Normalized() : Movement.Forward(_rig.Yaw)) * MatchRules.DogPlaceRange;
        return new Vector3(g.X, Map.HeightAt(g), g.Y);
    }

    /// <summary>Tecla G: pôr o cão de guarda onde se está a olhar.</summary>
    public bool PlaceDog()
    {
        if (!IsHunter || InIntermission || _menu.Visible || Player.Stunned) return false;
        if (Client.HunterStatus is { } s)
        {
            double since = Client.Now - s.ReceivedAt;
            if (s.DogLeft - since > 0) { ShowToast("O teu cão já está de guarda.", Colors.White, 2f); return false; }
            if (s.DogReadyIn - since > 0.2) { ShowToast($"O cão ainda está a descansar ({s.DogReadyIn - since:0} s).", Colors.White, 2f); return false; }
        }
        Client.PlaceDog(DogTarget());
        return true;
    }

    private void OnDogPlaced(DogInfo d)
    {
        if (_dogs.Remove(d.Id, out var old)) old.QueueFree();
        var v = DogVisual.Create(d.Id, d.OwnerId, Map.HeightAt, d.Position, d.Yaw, MatchRules.DogRadius);
        AddChild(v);
        _dogs[d.Id] = v;
        GD.Print($"[cao] #{d.Id} de {d.OwnerId} em ({d.Position.X:0.0}, {d.Position.Z:0.0})");
        if (d.OwnerId == Client.PlayerId) ShowToast("Cão de guarda a vigiar: ladra se um Animal chegar perto.", new Color(1f, 0.85f, 0.6f), 3f);
        else if (IsAnimal && !IsSpectator) ShowToast("O Caçador pôs um cão de guarda (círculo vermelho): não te aproximes!", new Color(1f, 0.7f, 0.5f), 3.5f);
        ToolEvent?.Invoke("cao");
    }

    private void OnDogGone(int id)
    {
        if (_dogs.Remove(id, out var v))
        {
            var tw = v.CreateTween();
            tw.TweenProperty(v, "scale", Vector3.One * 0.01f, 0.4);
            tw.TweenCallback(Callable.From(v.QueueFree));
        }
    }

    private void OnDogBark(int id)
    {
        BarksHeard++;
        if (_dogs.TryGetValue(id, out var d)) d.Bark();
        GD.Print($"[cao] #{id} ladrou");
    }

    private void OnDogAlert(int dogId, int animalId, float seconds)
    {
        if (animalId == Client.PlayerId)
        {
            ShowToast("O cão farejou-te! O Caçador sabe que há alguém perto do cão.", UiTheme.Danger, 3f);
            return;
        }
        // Os Caçadores não sabem qual foi: só que há um Animal na área (círculo vermelho) deste cão.
        if (Client.Me?.PlayingAs == Team.Hunter) ShowToast("O cão ladrou! Há um Animal na área do cão.", UiTheme.Gold, seconds);
        ToolEvent?.Invoke("alerta");
    }

    // ---------- Animais: rasteira ----------

    /// <summary>Tecla F: rasteira ao Caçador que está mesmo à frente, de costas (o servidor decide).</summary>
    public bool TryTrip()
    {
        if (!IsAnimal || IsSpectator || Player == null || InIntermission || _menu.Visible) return false;
        if (_myAction != null) return false;
        if (Client.Now < _tripReadyAt) { ShowToast($"Rasteira a recarregar ({_tripReadyAt - Client.Now:0} s).", Colors.White, 1.5f); return false; }
        var me = Player.Mover.State.Position;
        float reach = MatchRules.TripRange + Player.Species.Radius + 0.3f;
        var hunters = _remotes.Values.Where(r => r.Role == Role.Hunter).ToList();
        var near = hunters.Where(h => h.Latest.Position.DistanceTo(me) <= reach).ToList();
        if (near.Count == 0) { ShowToast("Aproxima-te do Caçador por trás (a 2 m) e carrega em F.", Colors.White, 2f); return false; }
        if (!near.Any(h => MatchRules.IsBehind(new SimPlayer { Id = h.PlayerId, State = h.Latest }, me)))
        {
            ShowToast("Tens de estar atrás do Caçador!", Colors.White, 2f);
            return false;
        }
        GD.Print($"[rasteira] pedido (agora {Client.Now:0.0}, pronta desde {_tripReadyAt:0.0})");
        Client.Trip();
        return true;
    }

    private void OnTripped(int hunterId, int animalId, float seconds)
    {
        TripsSeen++;
        GD.Print($"[rasteira] Caçador {hunterId} derrubado por {animalId}");
        Vector3 at = Vector3.Zero;
        if (hunterId == Client.PlayerId && Player != null)
        {
            Player.StartFall(seconds);
            at = Player.GlobalPosition;
            ShowToast("Passaram-te uma rasteira! Estás no chão…", UiTheme.Danger, seconds);
        }
        else if (_remotes.TryGetValue(hunterId, out var h))
        {
            h.HunterBody?.PlayTrip();
            at = h.GlobalPosition;
        }
        if (animalId == Client.PlayerId)
        {
            _tripReadyAt = Client.Now + MatchRules.TripCooldown;
            ShowToast("Rasteira! O Caçador caiu — foge!", new Color(0.55f, 1f, 0.5f), 3f);
        }
        // O Animal faz um coice/investida rápido.
        var body = BodyOf(animalId);
        if (body != null && body.Action == null)
        {
            body.StartAction(ActionStyle.Kick, 0.7f);
            GetTree().CreateTimer(0.7).Timeout += () => { if (GodotObject.IsInstanceValid(body) && body.Action == ActionStyle.Kick) body.StopAction(); };
        }
        if (at != Vector3.Zero)
            GetTree().CreateTimer(MatchRules.TripHitSec + MatchRules.TripFallSec * 0.8f).Timeout += () => SoundFx.PlayAt(this, SoundFx.Thud, at + Vector3.Up * 0.3f, 3f, 60f);
        ToolEvent?.Invoke("rasteira");
    }

    private void OnDayTime() => GD.Print($"[hora] {Client.DayMode} {Client.DayHour:0.000}h (ciclo {Client.DayElapsedNow:0.0} s)");

    // ---------- Ecrã ----------

    // ---------- Porta trancada no início da ronda ----------

    private int _lockShown = -1;

    /// <summary>Segundos até a porta abrir, segundo o último estado do servidor (0 = aberta).</summary>
    public float DoorLockLeft => Client.MatchState is { } st && st.MatchId == Client.Room?.MatchId && !InIntermission
        ? Math.Max(0f, st.DoorLockLeft - (float)(Client.Now - st.ReceivedAt)) : 0f;

    /// <summary>Tranca a porta na previsão do movimento e no desenho, e avisa o Caçador (e os Animais) da contagem.</summary>
    private void UpdateDoorLock()
    {
        float left = DoorLockLeft;
        bool locked = left > 0;
        Map.HunterDoorLocked = locked;
        foreach (var d in GetTree().GetNodesInGroup(World.CabinDoor.DoorGroup)) if (d is World.CabinDoor door) door.Locked = locked;
        int secs = locked ? (int)MathF.Ceiling(left) : 0;
        if (secs == _lockShown) return;
        bool first = _lockShown < 0;
        _lockShown = secs;
        bool hunter = Client.Me?.PlayingAs == Team.Hunter && !IsSpectator;
        if (locked && hunter) ShowToast($"Estás trancado na cabana — a porta abre em {secs} s", UiTheme.Gold, 1.2f);
        else if (locked && first) ShowToast($"O Caçador está trancado na cabana durante {secs} s — esconde-te!", UiTheme.Gold, 3f);
        else if (!locked && !first && hunter) ShowToast("A porta abriu! Vai caçar!", UiTheme.Gold, 2f);
    }

    private void UpdateToolsUi()
    {
        if (_ammoLabel == null) return;
        UpdateDoorLock();
        if (Client.HasDayTime)
        {
            float h = Client.DayHour;
            int hh = (int)h, mm = (int)((h - hh) * 60);
            _dayLabel.Text = $"{DayCycle.Name(h)} · {hh:00}:{mm:00}";
        }
        _dayLabel.Visible = Client.HasDayTime;
        bool hunter = IsHunter && !InIntermission;
        var s = Client.HunterStatus;
        _ammoLabel.Visible = hunter && s != null;
        _reloadBar.Visible = false;
        _dogLabel.Visible = hunter && s != null;
        if (hunter && s != null)
        {
            double since = Client.Now - s.ReceivedAt;
            if (!s.AmmoEnabled) _ammoLabel.Text = "Munições: ilimitadas";
            else
            {
                int ammo = AmmoNow;
                string bullets = new string('▮', Math.Min(ammo, 20)) + new string('▯', Math.Max(0, Math.Min(s.Magazine, 20) - ammo));
                float reload = s.ReloadLeft < 0 ? -1 : (float)Math.Max(0, s.ReloadLeft - since);
                bool inZone = Map.Cabin.InReloadZone(Player.Mover.State.Position);
                _ammoLabel.Text = reload >= 0 ? $"A recarregar… {reload:0.0} s   {bullets}"
                    : ammo == 0 ? $"SEM MUNIÇÕES — volta à cabana   {bullets}"
                    : $"{bullets}  {ammo}/{s.Magazine}" + (inZone && ammo < s.Magazine ? "" : "");
                _ammoLabel.AddThemeColorOverride("font_color", ammo == 0 && reload < 0 ? UiTheme.Danger : Colors.White);
                if (reload >= 0)
                {
                    _reloadBar.Visible = true;
                    _reloadBar.Value = (1 - reload / Math.Max(0.1f, _settings.ReloadSec)) * 100;
                }
            }
            float dogLeft = s.DogLeft < 0 ? -1 : (float)Math.Max(0, s.DogLeft - since);
            float ready = (float)Math.Max(0, s.DogReadyIn - since);
            _dogLabel.Text = dogLeft > 0 ? $"Cão de guarda a vigiar: {dogLeft:0} s"
                : ready > 0.5f ? $"Cão a descansar: {ready:0} s" : "G — pôr o cão de guarda (pronto)";
        }
        bool animal = IsAnimal && !IsSpectator && Player != null && !InIntermission;
        _tripLabel.Visible = animal;
        if (animal)
        {
            double left = _tripReadyAt - Client.Now;
            _tripLabel.Text = left > 0 ? $"Rasteira: {left:0} s" : "F — rasteira (por trás do Caçador)";
            _tripLabel.AddThemeColorOverride("font_color", left > 0 ? new Color(0.8f, 0.8f, 0.8f) : new Color(0.7f, 1f, 0.6f));
        }
    }
}
