using QuemMuge.Server;
using QuemMuge.Shared;

namespace QuemMuge.Client.Net;

/// <summary>
/// O que o jogador local precisa de uma sessão de jogo: enviar inputs e receber o estado
/// com autoridade. Implementado pela sessão local (modo de teste) e pela sessão de rede.
/// </summary>
public interface IPlayerSession
{
    WorldMap Map { get; }
    Role Role { get; }
    SpeciesInfo Species { get; }
    int Variant { get; }
    MoverParams Params { get; }
    MoverState Initial { get; }
    void Tick(float dt);
    void SendInput(PlayerInput input);
    /// <summary>Devolve true quando chegou um estado novo do servidor (para reconciliar).</summary>
    bool TryTakeAuthoritative(out MoverState state, out uint ackSeq);
}

/// <summary>
/// Sessão de jogo no mesmo processo (modo de teste sozinho): o cliente fala com uma
/// <see cref="GameSimulation"/> local como falaria com o servidor.
/// </summary>
public sealed class LocalSession : IPlayerSession
{
    public GameSimulation Simulation { get; }
    public int LocalPlayerId { get; }

    public LocalSession(GameSimulation sim, int localPlayerId)
    {
        Simulation = sim;
        LocalPlayerId = localPlayerId;
    }

    private SimPlayer Me => Simulation.Players[LocalPlayerId];
    public WorldMap Map => Simulation.Map;
    public Role Role => Me.Role;
    public SpeciesInfo Species => SpeciesCatalog.Get(Me.SpeciesId);
    public int Variant => Me.Variant;
    public MoverParams Params => Me.Params;
    public MoverState Initial => Me.State;

    public void Tick(float dt) => Simulation.Tick(dt);

    public void SendInput(PlayerInput input) => Simulation.ApplyInput(LocalPlayerId, input);

    public bool TryTakeAuthoritative(out MoverState state, out uint ackSeq)
    {
        state = Me.State;
        ackSeq = Me.LastSeq;
        return true;
    }
}
