using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using QuemMuge.Shared;
using QuemMuge.Shared.Net;

namespace QuemMuge.Server;

/// <summary>Estado privado de um Caçador: munições, recarga, cão e queda (rasteira).</summary>
public sealed class HunterKit
{
    public int Ammo;
    /// <summary>Instante em que começou a recarregar (NaN = não está a recarregar).</summary>
    public double ReloadStart = double.NaN;
    public double DogReadyAt;
    /// <summary>Até quando está caído (rasteira): não anda nem dispara.</summary>
    public double StunUntil = double.NegativeInfinity;
    /// <summary>Último estado enviado (para só enviar quando muda).</summary>
    public string SentKey = "";
}

/// <summary>Cão de guarda posto por um Caçador.</summary>
public sealed class SimDog
{
    public int Id;
    public int Owner;
    public Vector2 Position;
    public float Yaw;
    public double ExpiresAt;
    public readonly Dictionary<int, double> LastAlert = new();
}

/// <summary>
/// Ferramentas do Caçador e rasteira dos Animais (etapa 4), com autoridade do servidor:
/// munições limitadas que só recarregam na zona da cabana, cão de guarda que avisa quando um Animal
/// (jogador) se aproxima, e rasteira por trás que deita o Caçador ao chão durante uns segundos.
/// </summary>
public sealed partial class MatchRules
{
    public const float DogPlaceRange = 12f, DogLifetime = 60f, DogCooldown = 90f, DogRadius = 12f;
    public const float DogMarkerSec = 3f /* duração do aviso no ecrã */, DogRealertSec = 8f;
    public const float TripRange = 2f, TripCooldown = 20f;
    /// <summary>Ângulo (graus, para cada lado) da zona atrás do Caçador onde a rasteira resulta.</summary>
    public const float TripRearHalfAngle = 60f;
    /// <summary>Queda: atingido 0,5 s + a cair 0,9 s + deitado 2,5 s + a levantar-se 1 s.</summary>
    public const float TripHitSec = 0.5f, TripFallSec = 0.9f, TripLieSec = 2.5f, TripGetUpSec = 1.0f;
    public const float TripStunSec = TripHitSec + TripFallSec + TripLieSec + TripGetUpSec;

    public Dictionary<int, HunterKit> Kits { get; } = new();
    public List<SimDog> Dogs { get; } = new();
    public int Trips { get; private set; }
    public int DogAlerts { get; private set; }
    private readonly Dictionary<int, double> _lastTrip = new();
    private int _dogSeq;

    public HunterKit Kit(int hunterId)
    {
        if (!Kits.TryGetValue(hunterId, out var k))
            Kits[hunterId] = k = new HunterKit { Ammo = Settings.MagazineSize };
        return k;
    }

    public bool IsStunned(int id, double now) => Kits.TryGetValue(id, out var k) && now < k.StunUntil;

    /// <summary>O jogador não se pode mexer (a meio de uma missão ou caído).</summary>
    public bool IsFrozen(int id, double now) => IsActing(id) || IsStunned(id, now);

    /// <summary>Gasta uma bala. False se não há munições (com munições ilimitadas, sempre true).</summary>
    private bool UseAmmo(int hunterId)
    {
        if (!Settings.AmmoEnabled) return true;
        var k = Kit(hunterId);
        if (k.Ammo <= 0) return false;
        k.Ammo--;
        return true;
    }

    // ---------- Cão ----------

    /// <summary>Põe o cão no ponto pedido (até 12 m). Devolve null se resultou, ou o motivo.</summary>
    public string PlaceDog(int hunterId, Vector3 target, double now)
    {
        if (Winner != Winner.None) return "A ronda já acabou.";
        if (!Sim.Players.TryGetValue(hunterId, out var h) || h.Role != Role.Hunter) return "Só os Caçadores têm cão.";
        if (!target.IsFinite()) return "Sítio inválido.";
        var k = Kit(hunterId);
        if (now < k.StunUntil) return "Estás caído!";
        if (Dogs.Any(d => d.Owner == hunterId)) return "O teu cão já está de guarda.";
        if (now < k.DogReadyAt) return $"O cão ainda está a descansar ({k.DogReadyAt - now:0} s).";
        var from = h.State.Position;
        var p = new Vector2(target.X, target.Z);
        if (p.DistanceTo(from) > DogPlaceRange + 0.5f)
            p = from + (p - from).Normalized() * DogPlaceRange;
        p = Sim.Map.ResolveCollisions(p, 0.35f, hunter: true, from: from);
        var dog = new SimDog
        {
            Id = ++_dogSeq, Owner = hunterId, Position = p, Yaw = Movement.YawOf(p.DistanceTo(from) > 0.1f ? (p - from).Normalized() : Movement.Forward(h.State.Yaw)),
            ExpiresAt = now + DogLifetime,
        };
        Dogs.Add(dog);
        k.DogReadyAt = now + DogCooldown;
        Outbox.Add(new Outgoing(0, DogPacket(dog, now), true));
        return null;
    }

    private PacketWriter DogPacket(SimDog d, double now) =>
        new PacketWriter(Msg.DogPlaced).Int(d.Id).Int(d.Owner).Vec3(new Vector3(d.Position.X, Sim.Map.HeightAt(d.Position), d.Position.Y))
            .Float(d.Yaw).Float((float)Math.Max(0, d.ExpiresAt - now));

    private void DogsTick(double now)
    {
        for (int i = Dogs.Count - 1; i >= 0; i--)
        {
            var d = Dogs[i];
            if (now >= d.ExpiresAt || !Sim.Players.ContainsKey(d.Owner))
            {
                Dogs.RemoveAt(i);
                Outbox.Add(new Outgoing(0, new PacketWriter(Msg.DogGone).Int(d.Id), true));
                continue;
            }
            foreach (var a in Sim.Players.Values.Where(p => p.Role == Role.Animal))
            {
                if (a.State.Position.DistanceTo(d.Position) > DogRadius) continue;
                if (d.LastAlert.TryGetValue(a.Id, out var last) && now - last < DogRealertSec) continue;
                d.LastAlert[a.Id] = now;
                DogAlerts++;
                // Todos ouvem o ladrar. Os Caçadores sabem que há um Animal na área do cão, mas não qual
                // (id 0, nunca é enviado quem foi); só o próprio Animal recebe o seu id, para ser avisado.
                Outbox.Add(new Outgoing(0, new PacketWriter(Msg.DogBark).Int(d.Id), true));
                foreach (var p in Sim.Players.Values.Where(p => p.Role == Role.Hunter || p.Id == a.Id))
                    Outbox.Add(new Outgoing(p.Id, new PacketWriter(Msg.DogAlert).Int(d.Id).Int(p.Id == a.Id ? a.Id : 0).Float(DogMarkerSec), true));
            }
        }
    }

    // ---------- Rasteira ----------

    /// <summary>Um Animal passa uma rasteira ao Caçador que está mesmo à sua frente, de costas para ele.</summary>
    public string Trip(int animalId, double now)
    {
        if (Winner != Winner.None) return "A ronda já acabou.";
        if (!Sim.Players.TryGetValue(animalId, out var a) || a.Role != Role.Animal) return "Só os Animais passam rasteiras.";
        if (IsActing(animalId)) return "Estás a meio de uma missão.";
        if (_lastTrip.TryGetValue(animalId, out var last) && now - last < TripCooldown - 0.05)
            return $"A rasteira ainda não está pronta ({TripCooldown - (now - last):0} s).";
        var sp = SpeciesCatalog.Get(a.SpeciesId);
        SimPlayer best = null; float bestD = float.MaxValue; bool nearButFront = false;
        foreach (var h in Sim.Players.Values.Where(p => p.Role == Role.Hunter))
        {
            float dist = h.State.Position.DistanceTo(a.State.Position);
            if (dist > TripRange + (sp?.Radius ?? 0.4f) + MissionCatalog.ServerSlack) continue;
            if (now < Kit(h.Id).StunUntil) continue;
            if (!IsBehind(h, a.State.Position)) { nearButFront = true; continue; }
            if (dist < bestD) { bestD = dist; best = h; }
        }
        if (best == null) return nearButFront ? "Tens de estar atrás do Caçador!" : "Nenhum Caçador perto (a 2 m, por trás).";
        _lastTrip[animalId] = now;
        Kit(best.Id).StunUntil = now + TripStunSec;
        Kit(best.Id).ReloadStart = double.NaN;
        best.State.Velocity = Vector2.Zero;
        Trips++;
        Outbox.Add(new Outgoing(0, new PacketWriter(Msg.Tripped).Int(best.Id).Int(animalId).Float(TripStunSec), true));
        return null;
    }

    /// <summary>O ponto está na zona atrás do Caçador (±<see cref="TripRearHalfAngle"/>° a partir das costas).</summary>
    public static bool IsBehind(SimPlayer hunter, Vector2 p)
    {
        var d = p - hunter.State.Position;
        if (d.LengthSquared() < 1e-6f) return true;
        float cos = Movement.Forward(hunter.State.Yaw).Dot(d.Normalized());
        return cos <= -MathF.Cos(Mathf.DegToRad(TripRearHalfAngle));
    }

    // ---------- Munições e estado privado ----------

    private void HunterToolsTick(double now)
    {
        foreach (var h in Sim.Players.Values.Where(p => p.Role == Role.Hunter))
        {
            var k = Kit(h.Id);
            if (Settings.AmmoEnabled && k.Ammo < Settings.MagazineSize && now >= k.StunUntil && Sim.Map.Cabin.InReloadZone(h.State.Position))
            {
                if (double.IsNaN(k.ReloadStart)) k.ReloadStart = now;
                else if (now - k.ReloadStart >= Settings.ReloadSec) { k.Ammo = Settings.MagazineSize; k.ReloadStart = double.NaN; }
            }
            else k.ReloadStart = double.NaN;
            SendKit(h.Id, now, force: false);
        }
        DogsTick(now);
    }

    /// <summary>Envia o estado do Caçador (só a ele) quando muda.</summary>
    public void SendKit(int hunterId, double now, bool force)
    {
        if (!Sim.Players.TryGetValue(hunterId, out var h) || h.Role != Role.Hunter) return;
        var k = Kit(hunterId);
        var dog = Dogs.FirstOrDefault(d => d.Owner == hunterId);
        string key = $"{k.Ammo}|{double.IsNaN(k.ReloadStart)}|{k.DogReadyAt}|{dog?.Id}|{k.StunUntil}";
        if (!force && key == k.SentKey) return;
        k.SentKey = key;
        float reloadLeft = double.IsNaN(k.ReloadStart) ? -1f : (float)Math.Max(0, Settings.ReloadSec - (now - k.ReloadStart));
        Outbox.Add(new Outgoing(hunterId, new PacketWriter(Msg.HunterStatus).Bool(Settings.AmmoEnabled).Byte((byte)k.Ammo)
            .Byte((byte)Settings.MagazineSize).Float(reloadLeft).Float((float)Math.Max(0, k.DogReadyAt - now))
            .Float(dog == null ? -1f : (float)Math.Max(0, dog.ExpiresAt - now)), true));
    }

    /// <summary>Quem volta a ligar-se recebe o estado do Caçador e os cães que estão de guarda.</summary>
    /// <summary>Cães já postos, para quem entra a meio da partida.</summary>
    public void SendDogsTo(int playerId, double now)
    {
        foreach (var d in Dogs) Outbox.Add(new Outgoing(playerId, DogPacket(d, now), true));
    }

    public void SendHunterToolsTo(int playerId, double now)
    {
        SendKit(playerId, now, force: true);
        foreach (var d in Dogs) Outbox.Add(new Outgoing(playerId, DogPacket(d, now), true));
    }
}
