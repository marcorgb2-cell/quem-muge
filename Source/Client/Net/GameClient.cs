using System;
using System.Collections.Generic;
using Godot;
using QuemMuge.Shared;
using QuemMuge.Shared.Audio;
using QuemMuge.Shared.Net;

namespace QuemMuge.Client.Net;

public enum ClientStatus { Offline, Connecting, Online, Reconnecting }

/// <summary>Estado da partida recebido do servidor (tempo, ronda, pontos, quem está vivo).</summary>
public sealed class MatchStatusInfo
{
    public int MatchId;
    /// <summary>Segundos até a porta da cabana abrir (o Caçador começa trancado lá dentro).</summary>
    public float DoorLockLeft;
    public float TimeLeft;
    public int Round;
    public int Rounds;
    /// <summary>Segundos até à ronda seguinte (negativo = a ronda está a decorrer).</summary>
    public float IntermissionLeft = -1;
    public Winner Winner;
    public int NpcHits;
    public Dictionary<int, (float round, float total, bool alive)> Players = new();
    public double ReceivedAt;
    public bool InIntermission => IntermissionLeft >= 0;
}

/// <summary>Um tiro visto por todos.</summary>
public readonly record struct ShotInfo(int ShooterId, Vector3 From, Vector3 To, HitKind Kind, int TargetId);

/// <summary>Um coco no chão (só visual).</summary>
public readonly record struct PoopInfo(int Id, int OwnerId, Vector3 Position, float Size);
/// <summary>Um Animal começou uma ação (mini-missão): quem, que missão, duração, para onde olha e o alvo.</summary>
public readonly record struct ActionInfo(int PlayerId, int MissionId, float Duration, float Yaw, Vector3 Target);
/// <summary>Cão de guarda: id, dono, posição, yaw e segundos que faltam.</summary>
public readonly record struct DogInfo(int Id, int OwnerId, Vector3 Position, float Yaw, float SecondsLeft);

/// <summary>Estado privado do Caçador (munições, recarga e cão), com a hora local em que chegou.</summary>
public sealed class HunterStatusInfo
{
    public bool AmmoEnabled;
    public int Ammo, Magazine;
    /// <summary>Segundos de recarga que faltavam quando chegou (−1 = não está a recarregar).</summary>
    public float ReloadLeft = -1;
    public float DogReadyIn;
    /// <summary>Segundos de guarda do cão que faltavam (−1 = sem cão).</summary>
    public float DogLeft = -1;
    public double ReceivedAt;
}

/// <summary>Resultado de uma ronda (ou da partida, se Final).</summary>
public sealed class RoundResultInfo
{
    public bool Final;
    public int Round, Rounds;
    public Winner Winner;
    public string Reason = "";
    public List<ResultEntry> Entries = new();
    /// <summary>Estatísticas da ronda.</summary>
    public float Elapsed, TimeLeft;
    public int Shots, NpcHits, NpcCount;
    /// <summary>Animais encontrados: quem, por quem, a que segundo da ronda.</summary>
    public List<(int id, int by, float at)> Caught = new();
    public int AnimalHits => Caught.Count;
    public float Accuracy => Shots == 0 ? 0 : (float)Caught.Count / Shots;
    public string NameOf(int id) => Entries.Find(e => e.id == id)?.name ?? "?";
}

/// <summary>Uma linha dos resultados.</summary>
public sealed record ResultEntry(int id, string name, Team role, bool alive, float round, float total, string species, int challengesOk, int challengesFailed);

/// <summary>Desafio de som recebido do servidor.</summary>
public sealed class ChallengeInfo
{
    public int Id;
    public float Required;
    public float Progress;
    public float Window;
    /// <summary>Hora local (s) em que o tempo acaba.</summary>
    public double Deadline;
}

/// <summary>
/// Ligação do jogo a um servidor. Envia pedidos e inputs; recebe o estado da sala e das
/// posições. Se a ligação cair a meio de uma sala, tenta voltar sozinho com o token de
/// sessão (o servidor guarda o lugar durante algum tempo).
/// </summary>
public partial class GameClient : Node
{
    public ClientStatus Status { get; private set; } = ClientStatus.Offline;
    public int PlayerId { get; private set; }
    public string Token { get; private set; } = "";
    public string ServerName { get; private set; } = "";
    public string Address { get; private set; } = "";
    public int Port { get; private set; }
    public string PlayerName { get; set; } = "Jogador";
    public RoomInfo Room { get; private set; }
    public List<RoomSummary> RoomList { get; private set; } = new();

    // Último estado recebido durante a partida.
    public int SnapshotMatch { get; private set; }
    public float SnapshotTime { get; private set; }
    public uint SnapshotAck { get; private set; }
    public Dictionary<int, MoverState> SnapshotActors { get; } = new();
    public int SnapshotsReceived { get; private set; }
    /// <summary>NPCs do último estado: (posição, yaw, velocidade escalar), pela ordem do catálogo.</summary>
    public List<(Vector2 pos, float yaw, float speed)> SnapshotNpcs { get; } = new();
    /// <summary>Espécie e variante de cada NPC da ronda atual.</summary>
    public List<(string species, int variant)> NpcCatalog { get; } = new();
    public int NpcCatalogMatch { get; private set; } = -1;
    public MatchStatusInfo MatchState { get; private set; }
    public RoundResultInfo LastResult { get; private set; }
    public event Action<ShotInfo> ShotFired;
    /// <summary>Um Animal deixou um coco (id, dono, posição, tamanho).</summary>
    public event Action<PoopInfo> PoopDropped;
    /// <summary>Um NPC faz o som gravado (id do NPC).</summary>
    public event Action<int> NpcCalled;
    public event Action<RoundResultInfo> RoundEnded;
    /// <summary>As minhas mini-missões desta ronda: (id, cumprida). Só valem se <see cref="MissionsMatch"/> for a partida atual.</summary>
    public List<(int id, bool done)> Missions { get; } = new();
    public int MissionsMatch { get; private set; } = -1;
    public event Action MissionsChanged;
    public event Action<ActionInfo> ActionStarted;
    public event Action<int, bool> ActionEnded;
    public event Action<string> MissionRejected;
    public HunterStatusInfo HunterStatus { get; private set; }
    /// <summary>Hora do dia vinda do servidor (modo, minutos do ciclo, segundos decorridos e quando chegou).</summary>
    public TimeOfDay DayMode { get; private set; } = TimeOfDay.MeioDia;
    public int DayMinutes { get; private set; } = 20;
    private double _dayElapsed, _dayReceivedAt = double.NaN;
    public bool HasDayTime => !double.IsNaN(_dayReceivedAt);
    /// <summary>Segundos de ciclo agora (avança sozinho entre mensagens do servidor).</summary>
    public double DayElapsedNow => HasDayTime ? _dayElapsed + (Now - _dayReceivedAt) : 0;
    public float DayHour => DayCycle.HourAt(DayMode, DayMinutes, DayElapsedNow);
    public event Action DayTimeChanged;
    public event Action HunterStatusChanged;
    public event Action<DogInfo> DogPlaced;
    public event Action<int> DogGone;
    public event Action<int> DogBarked;
    /// <summary>O cão farejou um Animal: (cão, Animal — 0 para os Caçadores, que não sabem qual —, segundos do aviso).</summary>
    public event Action<int, int, float> DogAlerted;
    /// <summary>Rasteira: (Caçador, Animal, segundos no chão).</summary>
    public event Action<int, int, float> Tripped;
    public event Action NpcCatalogChanged;

    public event Action Connected;
    public event Action<string> ConnectionFailed;
    public event Action RoomChanged;
    public event Action<string> RoomLeft;
    public event Action<string> ErrorReceived;
    public event Action RoomListChanged;
    public event Action SnapshotReceived;
    public event Action ReconnectStateChanged;

    // Áudio.
    /// <summary>Voz de outro jogador: (quem fala, número de sequência, bloco Opus).</summary>
    public event Action<int, ushort, byte[]> VoiceReceived;
    /// <summary>Gravação de um jogador: (id, duração em s, blocos Opus).</summary>
    public event Action<int, float, List<byte[]>> RecordingReceived;
    public event Action<int> RecordingRemoved;
    public event Action ChallengeChanged;
    public event Action<bool> ChallengeFinished;
    public event Action HighlightsChanged;

    /// <summary>Desafio de som em curso para este jogador (null se não houver).</summary>
    public ChallengeInfo Challenge { get; private set; }
    /// <summary>Caçador: Animais destacados por falharem um desafio → hora local em que o destaque acaba.</summary>
    public Dictionary<int, double> Highlights { get; } = new();

    private ENetMultiplayerPeer _peer;
    private readonly List<PlayerInput> _recentInputs = new();
    private double _reconnectUntil;
    private double _nextReconnectTry;
    private double _connectStarted;
    public double Now => Time.GetTicksMsec() / 1000.0;

    /// <summary>Segundos que o cliente insiste em reconectar.</summary>
    public const float ReconnectWindow = 55f;
    public const float ConnectTimeout = 6f;

    public void Connect(string address, int port, string playerName)
    {
        Disconnect();
        Address = address.Trim();
        Port = port;
        PlayerName = Names.CleanPlayerName(playerName);
        Token = "";
        Room = null;
        OpenPeer();
        Status = ClientStatus.Connecting;
    }

    /// <summary>
    /// Automação/testes (<c>--qm-rede-lenta</c>): liga-se através de um <see cref="LagProxy"/> que
    /// acrescenta atraso, variação e perda, para ver o jogo como numa ligação má.
    /// </summary>
    public static (int latencyMs, float loss, int jitterMs)? SimulatedNetwork { get; set; }
    public LagProxy Proxy { get; private set; }

    private void OpenPeer()
    {
        _peer?.Close();
        _peer = new ENetMultiplayerPeer();
        string host = Address;
        int port = Port;
        if (SimulatedNetwork is var (lat, loss, jit))
        {
            Proxy ??= new LagProxy(Address, Port, PlayerName.GetHashCode()) { LatencyMs = lat, Loss = loss, JitterMs = jit };
            host = "127.0.0.1";
            port = Proxy.Port;
        }
        var err = _peer.CreateClient(host, port);
        _connectStarted = Now;
        if (err != Error.Ok)
        {
            _peer = null;
            if (Status != ClientStatus.Reconnecting) Fail($"Não foi possível ligar a {Address}:{Port} ({err}).");
        }
    }

    public void Disconnect()
    {
        if (_peer != null)
        {
            _peer.Close();
            _peer = null;
        }
        Proxy?.Dispose();
        Proxy = null;
        Status = ClientStatus.Offline;
        Room = null;
        SnapshotActors.Clear();
    }

    private void Fail(string message)
    {
        _peer?.Close();
        _peer = null;
        Status = ClientStatus.Offline;
        ConnectionFailed?.Invoke(message);
    }

    public override void _ExitTree() => Disconnect();

    public override void _PhysicsProcess(double delta) => PollNetwork();

    /// <summary>Processa a rede (chamado em cada passo; os testes também o chamam diretamente).</summary>
    public void PollNetwork()
    {
        if (Status == ClientStatus.Reconnecting && _peer == null)
        {
            if (Now > _reconnectUntil) { GiveUpReconnect(); return; }
            if (Now >= _nextReconnectTry) { _nextReconnectTry = Now + 2; OpenPeer(); }
            return;
        }
        if (_peer == null) return;
        _peer.Poll();
        var st = _peer.GetConnectionStatus();
        if (st == MultiplayerPeer.ConnectionStatus.Connected && !_helloSent)
        {
            _helloSent = true;
            NetConfig.TunePeer(_peer.GetPeer(1));
            Send(new PacketWriter(Msg.Hello).Int(NetConfig.ProtocolVersion).Str(PlayerName).Str(Token), true);
        }
        else if (st == MultiplayerPeer.ConnectionStatus.Connecting && Now - _connectStarted > ConnectTimeout)
        {
            _peer.Close();
            _peer = null;
            _helloSent = false;
            if (Status == ClientStatus.Reconnecting) return;
            Fail($"Sem resposta de {Address}:{Port}. Confirma o endereço, a porta e a firewall do anfitrião.");
            return;
        }
        else if (st == MultiplayerPeer.ConnectionStatus.Disconnected)
        {
            _peer = null;
            _helloSent = false;
            OnLostConnection();
            return;
        }
        while (_peer != null && _peer.GetAvailablePacketCount() > 0)
        {
            byte[] data = _peer.GetPacket();
            try { Handle(new PacketReader(data)); }
            catch (Exception ex) { GD.PrintErr($"[cliente] pacote ignorado: {ex.Message}"); }
        }
    }

    private bool _helloSent;

    /// <summary>Testes: corta a ligação de repente (como um cabo desligado) para testar a reconexão.</summary>
    public void SimulateConnectionLoss()
    {
        _peer?.Close();
        _peer = null;
        _helloSent = false;
        OnLostConnection();
        _nextReconnectTry = Now; // tenta já
    }

    private void OnLostConnection()
    {
        if (Status == ClientStatus.Online && Room != null && Token != "")
        {
            Status = ClientStatus.Reconnecting;
            _reconnectUntil = Now + ReconnectWindow;
            _nextReconnectTry = Now + 1;
            ReconnectStateChanged?.Invoke();
        }
        else if (Status == ClientStatus.Reconnecting) { /* tentativa falhou; tenta de novo */ }
        else if (Status == ClientStatus.Connecting) Fail($"A ligação a {Address}:{Port} foi recusada.");
        else
        {
            Status = ClientStatus.Offline;
            Room = null;
            RoomLeft?.Invoke("A ligação ao servidor terminou.");
        }
    }

    private void GiveUpReconnect()
    {
        Status = ClientStatus.Offline;
        Room = null;
        ReconnectStateChanged?.Invoke();
        RoomLeft?.Invoke("Não foi possível voltar a ligar ao servidor.");
    }

    private void Handle(PacketReader r)
    {
        switch (r.Type)
        {
            case Msg.Welcome:
            {
                PlayerId = r.Int();
                Token = r.Str(64);
                ServerName = r.Str(64);
                bool wasReconnecting = Status == ClientStatus.Reconnecting;
                Status = ClientStatus.Online;
                if (wasReconnecting) ReconnectStateChanged?.Invoke();
                else Connected?.Invoke();
                break;
            }
            case Msg.Error:
                ErrorReceived?.Invoke(r.Str(512));
                break;
            case Msg.RoomList:
                RoomList = r.Summaries();
                RoomListChanged?.Invoke();
                break;
            case Msg.RoomState:
                Room = r.Room();
                RoomChanged?.Invoke();
                break;
            case Msg.Kicked:
            case Msg.RoomClosed:
            {
                string why = r.Str(512);
                Room = null;
                SnapshotActors.Clear();
                Challenge = null;
                Highlights.Clear();
                RoomLeft?.Invoke(why);
                break;
            }
            case Msg.VoiceRelay:
            {
                int speaker = r.Int();
                ushort seq = r.UShort();
                byte[] packet = r.Bytes(VoiceFormat.MaxPacketBytes);
                VoiceReceived?.Invoke(speaker, seq, packet);
                break;
            }
            case Msg.Recording:
            {
                int id = r.Int();
                float seconds = r.Float();
                var frames = r.Frames(RecordingTools.MaxFrames, VoiceFormat.MaxPacketBytes);
                RecordingReceived?.Invoke(id, seconds, frames);
                break;
            }
            case Msg.RecordingRemoved:
                RecordingRemoved?.Invoke(r.Int());
                break;
            case Msg.ChallengeStart:
            {
                int id = r.Int();
                float required = r.Float();
                float window = r.Float();
                Challenge = new ChallengeInfo { Id = id, Required = required, Deadline = Now + window, Window = window };
                ChallengeChanged?.Invoke();
                break;
            }
            case Msg.ChallengeProgress:
            {
                int id = r.Int();
                float p = r.Float();
                if (Challenge != null && Challenge.Id == id) { Challenge.Progress = p; ChallengeChanged?.Invoke(); }
                break;
            }
            case Msg.ChallengeEnd:
            {
                int id = r.Int();
                bool ok = r.Bool();
                if (Challenge != null && Challenge.Id == id)
                {
                    Challenge = null;
                    ChallengeChanged?.Invoke();
                    ChallengeFinished?.Invoke(ok);
                }
                break;
            }
            case Msg.NpcCatalog:
            {
                int match = r.Int();
                int n = r.Count(4096);
                NpcCatalog.Clear();
                for (int i = 0; i < n; i++) NpcCatalog.Add((r.Str(32), r.Byte()));
                NpcCatalogMatch = match;
                NpcCatalogChanged?.Invoke();
                break;
            }
            case Msg.MatchStatus:
            {
                var st = new MatchStatusInfo
                {
                    MatchId = r.Int(), TimeLeft = r.Float(), Round = r.Int(), Rounds = r.Int(),
                    IntermissionLeft = r.Float(), Winner = (Winner)r.Byte(), NpcHits = r.Int(), DoorLockLeft = r.Float(), ReceivedAt = Now,
                };
                int n = r.Count(NetConfig.MaxClientsPerServer);
                for (int i = 0; i < n; i++) st.Players[r.Int()] = (r.Float(), r.Float(), r.Bool());
                MatchState = st;
                break;
            }
            case Msg.ShotFired:
                ShotFired?.Invoke(new ShotInfo(r.Int(), r.Vec3(), r.Vec3(), (HitKind)r.Byte(), r.Int()));
                break;
            case Msg.PoopDropped:
            {
                int id = r.Int(), owner = r.Int();
                var pos = r.Vec3();
                float size = r.Float();
                if (pos.IsFinite() && float.IsFinite(size)) PoopDropped?.Invoke(new PoopInfo(id, owner, pos, Math.Clamp(size, 0.03f, 0.4f)));
                break;
            }
            case Msg.NpcCall:
                NpcCalled?.Invoke(r.Int());
                break;
            case Msg.MissionList:
            {
                int match = r.Int();
                int n = r.Byte();
                if (n > 32) return;
                Missions.Clear();
                for (int i = 0; i < n; i++) Missions.Add((r.Byte(), r.Bool()));
                MissionsMatch = match;
                MissionsChanged?.Invoke();
                break;
            }
            case Msg.ActionStart:
            {
                var a = new ActionInfo(r.Int(), r.Byte(), r.Float(), r.Float(), r.Vec3());
                if (float.IsFinite(a.Duration) && float.IsFinite(a.Yaw) && a.Target.IsFinite())
                    ActionStarted?.Invoke(a with { Duration = Math.Clamp(a.Duration, 0.1f, 30f) });
                break;
            }
            case Msg.ActionEnd:
            {
                int id = r.Int();
                bool ok = r.Bool();
                ActionEnded?.Invoke(id, ok);
                break;
            }
            case Msg.MissionRejected:
                MissionRejected?.Invoke(r.Str(256));
                break;
            case Msg.HunterStatus:
                HunterStatus = new HunterStatusInfo
                {
                    AmmoEnabled = r.Bool(), Ammo = r.Byte(), Magazine = r.Byte(), ReloadLeft = r.Float(),
                    DogReadyIn = r.Float(), DogLeft = r.Float(), ReceivedAt = Now,
                };
                HunterStatusChanged?.Invoke();
                break;
            case Msg.DayTime:
            {
                byte mode = r.Byte(), minutes = r.Byte();
                float elapsed = r.Float();
                if (!Enum.IsDefined((TimeOfDay)mode) || !float.IsFinite(elapsed)) break;
                DayMode = (TimeOfDay)mode;
                DayMinutes = Math.Clamp((int)minutes, 5, 60);
                _dayElapsed = Math.Max(0, elapsed);
                _dayReceivedAt = Now;
                DayTimeChanged?.Invoke();
                break;
            }
            case Msg.DogPlaced:
            {
                var d = new DogInfo(r.Int(), r.Int(), r.Vec3(), r.Float(), r.Float());
                if (d.Position.IsFinite() && float.IsFinite(d.Yaw)) DogPlaced?.Invoke(d with { SecondsLeft = Math.Clamp(d.SecondsLeft, 0, 120) });
                break;
            }
            case Msg.DogGone:
                DogGone?.Invoke(r.Int());
                break;
            case Msg.DogBark:
                DogBarked?.Invoke(r.Int());
                break;
            case Msg.DogAlert:
            {
                int dog = r.Int(), animal = r.Int();
                float secs = r.Float();
                DogAlerted?.Invoke(dog, animal, float.IsFinite(secs) ? Math.Clamp(secs, 0, 10) : 3);
                break;
            }
            case Msg.Tripped:
            {
                int hunter = r.Int(), animal = r.Int();
                float secs = r.Float();
                Tripped?.Invoke(hunter, animal, float.IsFinite(secs) ? Math.Clamp(secs, 0.5f, 10) : 4.9f);
                break;
            }
            case Msg.RoundResult:
            {
                var res = new RoundResultInfo { Final = r.Bool(), Round = r.Int(), Rounds = r.Int(), Winner = (Winner)r.Byte(), Reason = r.Str(256) };
                int n = r.Count(NetConfig.MaxClientsPerServer);
                for (int i = 0; i < n; i++)
                    res.Entries.Add(new ResultEntry(r.Int(), r.Str(NetConfig.MaxNameLength), (Team)r.Byte(), r.Bool(), r.Float(), r.Float(), r.Str(32), r.Byte(), r.Byte()));
                res.Elapsed = r.Float(); res.TimeLeft = r.Float(); res.Shots = r.Int(); res.NpcHits = r.Int(); res.NpcCount = r.Int();
                int c = r.Count(NetConfig.MaxClientsPerServer);
                for (int i = 0; i < c; i++) res.Caught.Add((r.Int(), r.Int(), r.Float()));
                LastResult = res;
                RoundEnded?.Invoke(res);
                break;
            }
            case Msg.Highlights:
            {
                int n = r.Count(NetConfig.MaxClientsPerServer);
                Highlights.Clear();
                for (int i = 0; i < n; i++) { int id = r.Int(); float left = r.Float(); Highlights[id] = Now + left; }
                HighlightsChanged?.Invoke();
                break;
            }
            case Msg.Snapshot:
            {
                int match = r.Int();
                float time = r.Float();
                uint ack = r.UInt();
                int n = r.Count(NetConfig.MaxClientsPerServer);
                if (Room == null || match != Room.MatchId) return; // de uma partida anterior
                SnapshotActors.Clear();
                for (int i = 0; i < n; i++) SnapshotActors[r.Int()] = r.Mover();
                int nn = r.Count(4096);
                SnapshotNpcs.Clear();
                for (int i = 0; i < nn; i++)
                {
                    var pos = r.Vec2();
                    float yaw = QuemMuge.Server.GameServer.DequantizeYaw(r.UShort());
                    float speed = r.Byte() / 10f;
                    SnapshotNpcs.Add((pos, yaw, speed));
                }
                SnapshotMatch = match;
                SnapshotTime = time;
                SnapshotAck = ack;
                SnapshotsReceived++;
                SnapshotReceived?.Invoke();
                break;
            }
        }
    }

    // ---------- Pedidos ----------

    private void Send(PacketWriter w, bool reliable, bool voice = false)
    {
        if (_peer == null || _peer.GetConnectionStatus() != MultiplayerPeer.ConnectionStatus.Connected) return;
        // A voz vai num canal próprio e sem ordem: o amortecedor reordena-a, e assim um bloco
        // atrasado não faz o ENet deitar fora inputs (que são "os mais recentes ganham").
        _peer.TransferChannel = voice ? NetConfig.VoiceChannel : 0;
        _peer.TransferMode = reliable ? MultiplayerPeer.TransferModeEnum.Reliable
            : voice ? MultiplayerPeer.TransferModeEnum.Unreliable : MultiplayerPeer.TransferModeEnum.UnreliableOrdered;
        _peer.SetTargetPeer(1);
        _peer.PutPacket(w.ToArray());
    }

    public void ListRooms() => Send(new PacketWriter(Msg.ListRooms), true);
    public void CreateRoom(MatchSettings settings, bool custom) => Send(new PacketWriter(Msg.CreateRoom).Bool(custom).Str(settings.ToJson()), true);
    public void JoinRoom(string code) => Send(new PacketWriter(Msg.JoinRoom).Str(code), true);
    public void LeaveRoom() => Send(new PacketWriter(Msg.LeaveRoom), true);
    public void PickSpecies(string id) => Send(new PacketWriter(Msg.PickSpecies).Str(id ?? ""), true);
    public void SetTeam(int playerId, Team team) => Send(new PacketWriter(Msg.SetTeam).Int(playerId).Byte((byte)team), true);
    public void Kick(int playerId) => Send(new PacketWriter(Msg.Kick).Int(playerId), true);
    public void TransferHost(int playerId) => Send(new PacketWriter(Msg.TransferHost).Int(playerId), true);
    public void SetCustomMode(bool custom) => Send(new PacketWriter(Msg.SetCustomMode).Bool(custom), true);
    public void UpdateSettings(MatchSettings s) => Send(new PacketWriter(Msg.UpdateSettings).Str(s.ToJson()), true);
    public void StartMatch() => Send(new PacketWriter(Msg.StartMatch), true);
    public void EndMatch() => Send(new PacketWriter(Msg.EndMatch), true);

    /// <summary>Envia o input deste passo juntamente com os 3 anteriores (se um pacote se perder, o seguinte cobre-o).</summary>
    public void SendInput(PlayerInput input)
    {
        _recentInputs.Add(input);
        if (_recentInputs.Count > 4) _recentInputs.RemoveAt(0);
        var w = new PacketWriter(Msg.Inputs).Int(_recentInputs.Count);
        foreach (var i in _recentInputs) w.UInt(i.Seq).Vec2(i.Move).Float(i.ViewYaw).Float(i.ViewPitch).Bool(i.Run).Float(i.Dt);
        Send(w, reliable: false);
    }

    public void ResetInputs() => _recentInputs.Clear();

    /// <summary>Envia um bloco de voz (20 ms, Opus). Sem garantia de entrega: perdas são disfarçadas no recetor.</summary>
    public void SendVoice(ushort seq, byte[] packet) => Send(new PacketWriter(Msg.Voice).UShort(seq).Bytes(packet), reliable: false, voice: true);

    public void UploadRecording(IReadOnlyList<byte[]> frames) => Send(new PacketWriter(Msg.UploadRecording).Frames(frames), true);

    /// <summary>Espectador: diz ao servidor quem está a seguir (para ouvir à volta dessa pessoa).</summary>
    public void SetSpectateTarget(int playerId) => Send(new PacketWriter(Msg.SpectateTarget).Int(playerId), true);

    /// <summary>Caçador dispara: <paramref name="viewTime"/> = instante (relógio do servidor) do que estava a ver.</summary>
    public void Shoot(float viewTime, float yaw, float pitch) => Send(new PacketWriter(Msg.Shoot).Float(viewTime).Float(yaw).Float(pitch), true);

    /// <summary>Pede para deixar um coco (o servidor confirma e avisa todos).</summary>
    public void Poop() => Send(new PacketWriter(Msg.Poop), true);
    public void StartMission(int missionId) => Send(new PacketWriter(Msg.MissionStart).Byte((byte)missionId), true);
    public void CancelMission() => Send(new PacketWriter(Msg.MissionCancel), true);
    public void PlaceDog(Vector3 target) => Send(new PacketWriter(Msg.PlaceDog).Vec3(target), true);
    public void Trip() => Send(new PacketWriter(Msg.Trip), true);

    /// <summary>Este jogador está vivo na ronda (Caçadores estão sempre).</summary>
    public bool IsAlive(int id) => MatchState == null || MatchState.MatchId != Room?.MatchId || !MatchState.Players.TryGetValue(id, out var e) || e.alive;

    public bool IsHighlighted(int playerId) => Highlights.TryGetValue(playerId, out var until) && Now < until;

    public bool IsHost => Room != null && Room.HostId == PlayerId;
    public MemberInfo Me => Room?.Members.Find(m => m.Id == PlayerId);
}
