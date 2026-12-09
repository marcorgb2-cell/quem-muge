using QuemMuge.Shared;

namespace QuemMuge.Client.Net;

/// <summary>Sessão de jogo através da rede: inputs vão para o servidor, estados vêm dos snapshots.</summary>
public sealed class NetSession : IPlayerSession
{
    private readonly GameClient _client;
    private int _lastSnapshotSeen;

    public WorldMap Map { get; }
    public Role Role { get; }
    public SpeciesInfo Species { get; }
    public int Variant { get; }
    public MoverParams Params { get; }
    public MoverState Initial { get; }

    public NetSession(GameClient client, WorldMap map, MatchSettings settings, Role role, SpeciesInfo species, int variant, MoverState initial)
    {
        _client = client;
        Map = map;
        Role = role;
        Species = species;
        Variant = variant;
        Params = MoverParams.For(role, settings, species);
        Initial = initial;
        _lastSnapshotSeen = client.SnapshotsReceived;
        client.ResetInputs();
    }

    public void Tick(float dt) { }

    public void SendInput(PlayerInput input) => _client.SendInput(input);

    public bool TryTakeAuthoritative(out MoverState state, out uint ackSeq)
    {
        state = default;
        ackSeq = 0;
        if (_client.SnapshotsReceived == _lastSnapshotSeen) return false;
        _lastSnapshotSeen = _client.SnapshotsReceived;
        if (!_client.SnapshotActors.TryGetValue(_client.PlayerId, out state)) return false;
        ackSeq = _client.SnapshotAck;
        return true;
    }
}
