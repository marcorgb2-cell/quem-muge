using System.Collections.Generic;
using QuemMuge.Shared;

namespace QuemMuge.Client.Net;

/// <summary>
/// Previsão do movimento do jogador local: o cliente move-se logo (sem esperar pelo
/// servidor) usando a mesma regra <see cref="Movement.Step"/>. Quando chega o estado
/// verdadeiro do servidor, volta a esse estado e reaplica os inputs ainda não confirmados.
/// Assim o jogo responde de imediato e o servidor continua a ter a última palavra.
/// </summary>
public sealed class PredictedMover
{
    public MoverState State;
    public MoverParams Params { get; set; }
    public WorldMap Map { get; }

    private readonly List<PlayerInput> _pending = new();
    /// <summary>
    /// Números de sequência únicos em todo o jogo (não recomeçam a cada ronda): no início de uma
    /// ronda ainda chegam ao servidor inputs da ronda anterior; se a nova ronda recomeçasse no 1,
    /// o servidor ignorava os inputs novos até a contagem os ultrapassar e o animal ficava parado.
    /// </summary>
    private static uint s_nextSeq = 1;

    /// <summary>Inputs enviados que o servidor ainda não confirmou.</summary>
    public int PendingCount => _pending.Count;

    /// <summary>Distância da última correção feita pelo servidor (0 = previsão certa).</summary>
    public float LastCorrection { get; private set; }

    public PredictedMover(WorldMap map, MoverParams p, MoverState initial)
    {
        Map = map;
        Params = p;
        State = initial;
    }

    /// <summary>Cria o input deste passo, aplica-o localmente e devolve-o para enviar ao servidor.</summary>
    public PlayerInput Predict(PlayerInput input)
    {
        input.Seq = s_nextSeq++;
        input = input.Sanitized();
        State = Movement.Step(State, input, Params, Map);
        _pending.Add(input);
        if (_pending.Count > 256) _pending.RemoveAt(0); // ligação muito má: não crescer sem limite
        return input;
    }

    /// <summary>Recebe o estado com autoridade e o último input que o servidor aplicou.</summary>
    public void Reconcile(MoverState serverState, uint ackSeq)
    {
        _pending.RemoveAll(i => i.Seq <= ackSeq);
        var before = State.Position;
        var s = serverState;
        foreach (var i in _pending) s = Movement.Step(s, i, Params, Map);
        LastCorrection = before.DistanceTo(s.Position);
        State = s;
    }
}
