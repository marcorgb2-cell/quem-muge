using QuemMuge.Server;
using QuemMuge.Shared;

namespace QuemMuge.Client.Net;

/// <summary>
/// Sessão de jogo no mesmo processo (fase 2): o cliente fala com uma <see cref="GameSimulation"/>
/// local como falaria com o servidor. Na fase 3 é trocada por uma sessão de rede (ENet) com
/// a mesma forma de uso: enviar inputs, receber estados com autoridade.
/// </summary>
public sealed class LocalSession
{
    public GameSimulation Simulation { get; }
    public int LocalPlayerId { get; }

    public LocalSession(GameSimulation sim, int localPlayerId)
    {
        Simulation = sim;
        LocalPlayerId = localPlayerId;
    }

    public void Tick(float dt) => Simulation.Tick(dt);

    public void SendInput(PlayerInput input) => Simulation.ApplyInput(LocalPlayerId, input);

    /// <summary>Estado com autoridade do jogador local e último input aplicado.</summary>
    public (MoverState state, uint ackSeq) LocalSnapshot()
    {
        var p = Simulation.Players[LocalPlayerId];
        return (p.State, p.LastSeq);
    }
}
