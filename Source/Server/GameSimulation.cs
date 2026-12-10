using System;
using System.Collections.Generic;
using QuemMuge.Shared;

namespace QuemMuge.Server;

/// <summary>Um jogador do ponto de vista do servidor.</summary>
public sealed class SimPlayer
{
    public int Id { get; init; }
    public Role Role { get; set; }
    public string SpeciesId { get; set; }
    public int Variant { get; set; }
    public MoverState State;
    /// <summary>Último número de sequência de input aplicado (para o cliente reconciliar).</summary>
    public uint LastSeq { get; set; }
    public MoverParams Params { get; set; }
    /// <summary>Segundos de movimento que este jogador ainda pode simular (ver <see cref="GameSimulation.Tick"/>).</summary>
    public float TimeBudget { get; set; } = GameSimulation.MaxTimeBudget;
}

/// <summary>
/// Simulação com autoridade de uma partida: o servidor guarda o estado verdadeiro de cada
/// jogador e só muda posições aplicando inputs através de <see cref="Movement.Step"/>,
/// com as velocidades das configurações da sala (um cliente alterado não consegue correr mais).
/// Na fase 2 corre no mesmo processo (sessão local); na fase 3 fica atrás da rede (ENet).
/// </summary>
public sealed class GameSimulation
{
    public WorldMap Map { get; }
    public MatchSettings Settings { get; }
    public IReadOnlyDictionary<int, SimPlayer> Players => _players;

    private readonly Dictionary<int, SimPlayer> _players = new();
    private int _spawnIndex;
    private int _hunterSpawnIndex;

    /// <summary>Tempo máximo de inputs aceite por segundo real (margem para jitter da rede).</summary>
    public const float InputTimeBudgetFactor = 1.25f;
    /// <summary>Máximo de tempo acumulado (inputs atrasados que chegam juntos).</summary>
    public const float MaxTimeBudget = 0.5f;

    /// <summary>Avança o relógio do servidor: dá a cada jogador o direito a simular esse tempo.</summary>
    public void Tick(float realDt)
    {
        if (!float.IsFinite(realDt) || realDt <= 0f) return;
        foreach (var p in _players.Values)
            p.TimeBudget = MathF.Min(MaxTimeBudget, p.TimeBudget + realDt * InputTimeBudgetFactor);
    }

    public GameSimulation(int seed, MatchSettings settings)
    {
        Map = new WorldMap(seed);
        Settings = settings ?? MatchSettings.Defaults();
        Settings.Sanitize();
    }

    public SimPlayer AddPlayer(int id, Role role, string speciesId = null, int variant = 0)
    {
        if (_players.ContainsKey(id)) throw new InvalidOperationException($"Jogador {id} já existe.");
        SpeciesInfo species = null;
        if (role == Role.Animal)
        {
            species = SpeciesCatalog.Get(speciesId) ?? throw new ArgumentException($"Espécie desconhecida: {speciesId}");
        }
        // Os Caçadores começam dentro da cabana, virados para a porta; os Animais espalhados pelo mapa.
        bool hunter = role == Role.Hunter;
        var spawn = hunter ? Map.Cabin.HunterSpawn(_hunterSpawnIndex++) : Map.SpawnPoint(_spawnIndex++);
        var p = new SimPlayer
        {
            Id = id,
            Role = role,
            SpeciesId = species?.Id,
            Variant = variant,
            Params = MoverParams.For(role, Settings, species),
        };
        p.State.Position = spawn;
        p.State.Height = Map.HeightAt(spawn);
        p.State.Yaw = hunter ? Cabin.HunterSpawnYaw : MathF.Atan2(spawn.X, spawn.Y); // Animais: virados para o centro do mapa
        _players[id] = p;
        return p;
    }

    public bool RemovePlayer(int id) => _players.Remove(id);

    /// <summary>
    /// Aplica um input recebido. Ignora inputs repetidos/antigos (sequência) e corrige
    /// valores impossíveis. Devolve false se o input foi rejeitado.
    /// </summary>
    /// <summary>Diferença (n.º de inputs, ~10 s) a partir da qual uma sequência mais baixa conta como recomeço.</summary>
    public const uint SeqResetGap = 600;

    public bool ApplyInput(int playerId, PlayerInput input)
    {
        if (!_players.TryGetValue(playerId, out var p)) return false;
        // Repetido ou atrasado: ignora. Mas um número MUITO mais baixo quer dizer que o cliente recomeçou
        // a contar (jogo reaberto, versão antiga): aceita, para o jogador nunca ficar preso no lugar.
        if (input.Seq <= p.LastSeq && p.LastSeq != 0 && p.LastSeq - input.Seq < SeqResetGap) return false;
        input = input.Sanitized();
        // Anti "speed hack": um cliente não pode simular mais tempo do que passou de verdade.
        input.Dt = MathF.Min(input.Dt, p.TimeBudget);
        p.TimeBudget -= input.Dt;
        p.State = Movement.Step(p.State, input, p.Params, Map);
        p.LastSeq = input.Seq;
        return true;
    }
}
