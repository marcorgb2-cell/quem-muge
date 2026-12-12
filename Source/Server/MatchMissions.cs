using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using QuemMuge.Shared;
using QuemMuge.Shared.Net;

namespace QuemMuge.Server;

/// <summary>Ação em curso de um Animal (mini-missão): o animal fica parado até acabar.</summary>
public sealed class AnimalAction
{
    public int MissionId;
    public double Start, End;
    public Vector2 Target;
}

/// <summary>
/// Mini-missões (com autoridade do servidor): cada Animal recebe <see cref="MissionCatalog.PerRound"/>
/// missões privadas por ronda. O servidor confirma que o animal está no sítio certo, mantém-no parado
/// durante a ação, avisa todos (para verem a animação) e dá os pontos no fim.
/// </summary>
public sealed partial class MatchRules
{
    /// <summary>Missões de cada Animal nesta ronda (ids) e as que já cumpriu.</summary>
    public Dictionary<int, List<int>> Missions { get; } = new();
    public Dictionary<int, HashSet<int>> MissionsDone { get; } = new();
    public Dictionary<int, AnimalAction> Actions { get; } = new();
    /// <summary>Missões cumpridas nesta ronda (estatística).</summary>
    public int MissionsCompleted { get; private set; }

    private Random _missionRng;

    /// <summary>Sorteia e envia as missões de cada Animal (chamado pela sala depois de definir <see cref="MatchId"/>).</summary>
    public void AssignMissions(int seed)
    {
        _missionRng = new Random(seed ^ 0x2c1b3c6d);
        foreach (var p in Sim.Players.Values.Where(p => p.Role == Role.Animal).OrderBy(p => p.Id))
        {
            Missions[p.Id] = MissionCatalog.Pick(Sim.Map, p.SpeciesId, _missionRng);
            MissionsDone[p.Id] = new HashSet<int>();
            SendMissions(p.Id);
        }
    }

    /// <summary>Envia a lista de missões a um jogador (início da ronda, reconexão, missão cumprida).</summary>
    public void SendMissions(int playerId)
    {
        if (!Missions.TryGetValue(playerId, out var list)) return;
        var done = MissionsDone[playerId];
        var w = new PacketWriter(Msg.MissionList).Int(MatchId).Byte((byte)list.Count);
        foreach (int id in list) w.Byte((byte)id).Bool(done.Contains(id));
        Outbox.Add(new Outgoing(playerId, w, true));
    }

    /// <summary>N.º da partida da sala (para o cliente ignorar listas de rondas antigas).</summary>
    public int MatchId { get; set; }

    /// <summary>O jogador está a meio de uma ação (não se pode mexer).</summary>
    public bool IsActing(int id) => Actions.ContainsKey(id);

    /// <summary>
    /// Pedido de missão. Devolve null se começou, ou o motivo da recusa (enviado só a quem pediu).
    /// </summary>
    public string StartMission(int playerId, int missionId, double now)
    {
        if (Winner != Winner.None) return "A ronda já acabou.";
        if (!Sim.Players.TryGetValue(playerId, out var p) || p.Role != Role.Animal) return "Só os Animais fazem missões.";
        if (!Missions.TryGetValue(playerId, out var list) || !list.Contains(missionId)) return "Essa missão não é tua.";
        if (MissionsDone[playerId].Contains(missionId)) return "Já cumpriste essa missão.";
        if (Actions.ContainsKey(playerId)) return "Já estás a fazer uma missão.";
        var m = MissionCatalog.Get(missionId);
        var sp = SpeciesCatalog.Get(p.SpeciesId);
        if (m == null || sp == null) return "Missão desconhecida.";
        if (MissionCatalog.TargetNear(m, Sim.Map, p.State.Position, sp.Radius, MissionCatalog.ServerSlack) is not Vector2 target)
            return "Não estás no sítio certo: " + m.Where + ".";

        // Vira o animal para o alvo (salvo onde não faz sentido) e para-o.
        if (m.Style is not (ActionStyle.Sleep or ActionStyle.Watch or ActionStyle.Roll))
        {
            var d = target - p.State.Position;
            if (d.LengthSquared() > 0.01f) p.State.Yaw = Movement.YawOf(d.Normalized());
        }
        p.State.Velocity = Vector2.Zero;
        var act = new AnimalAction { MissionId = missionId, Start = now, End = now + m.Duration, Target = target };
        Actions[playerId] = act;
        float ty = Sim.Map.HeightAt(target);
        Outbox.Add(new Outgoing(0, new PacketWriter(Msg.ActionStart).Int(playerId).Byte((byte)missionId).Float(m.Duration)
            .Float(p.State.Yaw).Vec3(new Vector3(target.X, ty, target.Y)), true));
        return null;
    }

    /// <summary>O jogador cancelou (ou deixou de poder continuar).</summary>
    public void CancelMission(int playerId)
    {
        if (!Actions.Remove(playerId)) return;
        Outbox.Add(new Outgoing(0, new PacketWriter(Msg.ActionEnd).Int(playerId).Bool(false), true));
    }

    // ---------- NPCs também fazem missões (disfarce) ----------

    /// <summary>Distância máxima a que um NPC vai fazer uma missão.</summary>
    public const float NpcMissionRange = 25f;
    /// <summary>NPCs a meio de uma ação (para avisar todos quando acaba).</summary>
    private readonly HashSet<int> _npcActing = new();
    /// <summary>Ações de NPCs começadas nesta ronda (testes).</summary>
    public int NpcActionsStarted { get; private set; }

    /// <summary>Uma missão ao acaso da espécie deste NPC, com sítio a menos de <see cref="NpcMissionRange"/>.</summary>
    private (int, Vector2)? PickNpcMission(SimNpc n, Vector2 from, Random rng)
    {
        var options = MissionCatalog.All.Where(m => MissionCatalog.Allowed(m, n.SpeciesId)).ToList();
        for (int k = 0; k < 4 && options.Count > 0; k++)
        {
            var m = options[rng.Next(options.Count)];
            if (MissionCatalog.Nearest(m, Sim.Map, from) is Vector2 t && t.DistanceTo(from) < NpcMissionRange) return (m.Id, t);
        }
        return null;
    }

    /// <summary>Chegou ao sítio da missão: começa (igual a um jogador); acabou ou fugiu: avisa todos.</summary>
    private void NpcMissionTick(SimNpc n, double now)
    {
        var b = n.Brain;
        if (b.Current == NpcBrain.Mode.ToMission && MissionCatalog.Get(b.MissionId) is { } m
            && MissionCatalog.TargetNear(m, Sim.Map, n.State.Position, n.Params.Radius) is Vector2 target)
        {
            if (m.Style is not (ActionStyle.Sleep or ActionStyle.Watch or ActionStyle.Roll))
            {
                var d = target - n.State.Position;
                if (d.LengthSquared() > 0.01f) n.State.Yaw = Movement.YawOf(d.Normalized());
            }
            n.State.Velocity = Vector2.Zero;
            b.BeginAction(m.Duration);
            _npcActing.Add(n.Id);
            NpcActionsStarted++;
            Outbox.Add(new Outgoing(0, new PacketWriter(Msg.ActionStart).Int(n.Id).Byte((byte)m.Id).Float(m.Duration)
                .Float(n.State.Yaw).Vec3(new Vector3(target.X, Sim.Map.HeightAt(target), target.Y)), true));
        }
        else if (b.Current != NpcBrain.Mode.Acting && _npcActing.Remove(n.Id))
            Outbox.Add(new Outgoing(0, new PacketWriter(Msg.ActionEnd).Int(n.Id).Bool(!b.Fleeing), true));
    }

    private void MissionsTick(double now)
    {
        if (Actions.Count == 0) return;
        foreach (var (id, act) in Actions.ToList())
        {
            if (!Sim.Players.TryGetValue(id, out var p) || p.Role != Role.Animal || _isAway(id))
            {
                CancelMission(id);
                continue;
            }
            if (now < act.End) continue;
            Actions.Remove(id);
            MissionsDone[id].Add(act.MissionId);
            MissionsCompleted++;
            Scores[id] = Scores.GetValueOrDefault(id) + Settings.MissionPoints;
            Outbox.Add(new Outgoing(0, new PacketWriter(Msg.ActionEnd).Int(id).Bool(true), true));
            SendMissions(id);
        }
    }
}
