using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using RandomNumberGenerator = System.Security.Cryptography.RandomNumberGenerator;
using QuemMuge.Shared;
using QuemMuge.Shared.Audio;
using QuemMuge.Shared.Net;

namespace QuemMuge.Server;

/// <summary>
/// Servidor do jogo (ENet/UDP). Pode correr dentro do jogo de quem carrega em
/// "Alojar servidor" ou sozinho, sem janela (<c>--qm-servidor</c>). É a autoridade: recebe
/// pedidos e inputs, aplica as regras das salas e envia o estado a todos.
/// </summary>
public partial class GameServer : Node
{
    private sealed class Session
    {
        public int PlayerId;
        public string Token;
        public string Name;
        public int PeerId; // 0 = desligado
    }

    public int Port { get; private set; }
    public string ServerName { get; set; } = "Servidor";
    public RoomManager Rooms { get; } = new();
    public bool Running => _peer != null;
    /// <summary>Relógio do servidor (segundos desde o arranque).</summary>
    public double Now { get; private set; }

    private ENetMultiplayerPeer _peer;
    private readonly Dictionary<int, Session> _byPeer = new();
    private readonly Dictionary<int, Session> _byPlayer = new();
    private readonly Dictionary<string, Session> _byToken = new();
    private readonly Dictionary<Room, int> _sentVersion = new();
    private int _nextPlayerId = 1;
    private float _snapshotTimer;
    private float _statusTimer;
    /// <summary>Envios por segundo do estado da partida (tempo, pontos, vivos).</summary>
    public const int StatusRate = 5;
    private LanDiscovery _discovery;

    /// <summary>Arranca na primeira porta livre a partir de <paramref name="port"/>. Devolve o erro ou null.</summary>
    public string Start(int port = NetConfig.GamePort, bool discovery = true)
    {
        for (int p = port; p < port + NetConfig.GamePortAttempts; p++)
        {
            var peer = new ENetMultiplayerPeer();
            if (peer.CreateServer(p, NetConfig.MaxClientsPerServer) != Error.Ok) continue;
            _peer = peer;
            Port = p;
            _peer.PeerConnected += id => NetConfig.TunePeer(_peer?.GetPeer((int)id));
            _peer.PeerDisconnected += OnPeerDisconnected;
            if (discovery)
            {
                _discovery = new LanDiscovery(this);
                _discovery.Start();
            }
            GD.Print($"[servidor] a ouvir na porta UDP {p}");
            return null;
        }
        return $"Não foi possível abrir nenhuma porta UDP entre {port} e {port + NetConfig.GamePortAttempts - 1}.";
    }

    public void Stop()
    {
        if (_peer == null) return;
        foreach (var s in _byPeer.Values.ToList())
            Send(s.PeerId, new PacketWriter(Msg.RoomClosed).Str("O servidor foi fechado."), reliable: true);
        _peer.Poll();
        _peer.Close();
        _peer = null;
        _discovery?.Stop();
        _discovery = null;
    }

    public override void _ExitTree() => Stop();

    /// <summary>Custo médio de um passo do servidor (ms), para medir o desempenho.</summary>
    public double AvgTickMs { get; private set; }
    public double MaxTickMs { get; private set; }
    private readonly System.Diagnostics.Stopwatch _tickWatch = new();

    public void ResetTickStats() { AvgTickMs = 0; MaxTickMs = 0; }

    public override void _PhysicsProcess(double delta)
    {
        if (_peer == null) return;
        _tickWatch.Restart();
        Tick(delta);
        double ms = _tickWatch.Elapsed.TotalMilliseconds;
        AvgTickMs = AvgTickMs == 0 ? ms : AvgTickMs * 0.98 + ms * 0.02;
        MaxTickMs = Math.Max(MaxTickMs, ms);
    }

    private void Tick(double delta)
    {
        float dt = (float)delta;
        Now += dt;
        _peer.Poll();
        while (_peer != null && _peer.GetAvailablePacketCount() > 0)
        {
            int from = _peer.GetPacketPeer();
            byte[] data = _peer.GetPacket();
            try { Handle(from, new PacketReader(data)); }
            catch (Exception ex) { GD.PrintErr($"[servidor] pacote ignorado de {from}: {ex.Message}"); }
        }
        _discovery?.Poll();

        foreach (var room in Rooms.Rooms.ToList())
        {
            room.Simulation?.Tick(dt);
            // "Início manual" desligado: a partida começa sozinha quando a sala enche.
            if (!room.Settings.ManualStart && room.Phase == RoomPhase.Lobby && room.ConnectedCount >= room.Settings.MaxPlayers)
                room.StartMatch(room.HostId, RandomNumberGenerator.GetInt32(1, int.MaxValue));
            bool empty = room.Update(Now);
            FlushAudio(room);
            if (empty)
            {
                Rooms.Close(room);
                _sentVersion.Remove(room);
                continue;
            }
        }
        BroadcastRoomChanges();

        _snapshotTimer += dt;
        if (_snapshotTimer >= 1f / NetConfig.SnapshotRate)
        {
            _snapshotTimer = 0;
            SendSnapshots();
        }
        _statusTimer += dt;
        if (_statusTimer >= 1f / StatusRate)
        {
            _statusTimer = 0;
            SendMatchStatus();
        }
    }

    // ---------- Receção ----------

    private void Handle(int peerId, PacketReader r)
    {
        _byPeer.TryGetValue(peerId, out var s);
        if (r.Type == Msg.Hello) { HandleHello(peerId, r); return; }
        if (s == null) return; // ainda não se apresentou

        Room room = Rooms.RoomOf(s.PlayerId);
        string error = null;
        switch (r.Type)
        {
            case Msg.ListRooms:
                Send(peerId, new PacketWriter(Msg.RoomList).Summaries(Rooms.PublicSummaries()), true);
                return;
            case Msg.CreateRoom:
            {
                bool custom = r.Bool();
                string json = r.Str(16384);
                if (room != null) { error = "Já estás numa sala."; break; }
                (room, error) = Rooms.Create(s.PlayerId, s.Name, json, custom);
                break;
            }
            case Msg.JoinRoom:
            {
                string code = r.Str(16).Trim().ToUpperInvariant();
                if (room != null && room.Code == code) break;
                if (room != null) { error = "Sai primeiro da sala atual."; break; }
                var target = Rooms.Find(code);
                if (target == null) { error = $"Não existe nenhuma sala com o código {code}."; break; }
                error = target.Join(s.PlayerId, s.Name);
                break;
            }
            case Msg.LeaveRoom:
                room?.Leave(s.PlayerId);
                if (room != null && room.Members.Count == 0) Rooms.Close(room);
                Send(peerId, new PacketWriter(Msg.RoomClosed).Str(""), true);
                return;
            // Nota: as regras devolvem null em caso de sucesso, por isso "sem sala" verifica-se à parte.
            case Msg.PickSpecies: { string id = r.Str(32); error = room == null ? NotInRoom : room.PickSpecies(s.PlayerId, id); break; }
            case Msg.SetTeam: { int t = r.Int(); var team = (Team)r.Byte(); error = room == null ? NotInRoom : room.SetTeam(s.PlayerId, t, team); break; }
            case Msg.Kick:
            {
                int t = r.Int();
                error = room == null ? NotInRoom : room.Kick(s.PlayerId, t);
                if (error == null && _byPlayer.TryGetValue(t, out var ks) && ks.PeerId != 0)
                    Send(ks.PeerId, new PacketWriter(Msg.Kicked).Str("O anfitrião expulsou-te da sala."), true);
                break;
            }
            case Msg.TransferHost: { int t = r.Int(); error = room == null ? NotInRoom : room.TransferHost(s.PlayerId, t); break; }
            case Msg.SetCustomMode: { bool v = r.Bool(); error = room == null ? NotInRoom : room.SetCustom(s.PlayerId, v); break; }
            case Msg.UpdateSettings: { string json = r.Str(16384); error = room == null ? NotInRoom : room.UpdateSettings(s.PlayerId, json); break; }
            case Msg.StartMatch: error = room == null ? NotInRoom : room.StartMatch(s.PlayerId, RandomNumberGenerator.GetInt32(1, int.MaxValue)); break;
            case Msg.EndMatch: error = room == null ? NotInRoom : room.EndMatch(s.PlayerId); break;
            case Msg.Inputs:
            {
                // Vários inputs por pacote (redundância contra pacotes perdidos).
                int n = r.Count(8);
                for (int i = 0; i < n; i++)
                {
                    var input = new PlayerInput { Seq = r.UInt(), Move = r.Vec2(), ViewYaw = r.Float(), ViewPitch = r.Float(), Run = r.Bool(), Dt = r.Float() };
                    room?.ApplyInput(s.PlayerId, input);
                }
                return;
            }
            case Msg.Voice:
            {
                ushort seq = r.UShort();
                byte[] packet = r.Bytes(VoiceFormat.MaxPacketBytes);
                if (room == null) return;
                room.Audio.OnVoice(s.PlayerId, seq, packet, Now);
                FlushAudio(room);
                return;
            }
            case Msg.UploadRecording:
            {
                var frames = r.Frames(RecordingTools.MaxFrames, VoiceFormat.MaxPacketBytes);
                error = room == null ? NotInRoom : room.UploadRecording(s.PlayerId, frames);
                break;
            }
            case Msg.SpectateTarget:
                room?.Audio.SetSpectateTarget(s.PlayerId, r.Int());
                return;
            case Msg.Shoot:
            {
                float viewTime = r.Float(), yaw = r.Float(), pitch = r.Float();
                if (room == null) return;
                room.Shoot(s.PlayerId, viewTime, yaw, pitch);
                FlushAudio(room);
                BroadcastRoomChanges();
                return;
            }
            case Msg.Poop:
                if (room == null) return;
                room.Poop(s.PlayerId);
                FlushAudio(room);
                return;
            case Msg.MissionStart:
            {
                int missionId = r.Byte();
                if (room == null) return;
                room.StartMission(s.PlayerId, missionId);
                FlushAudio(room);
                return;
            }
            case Msg.PlaceDog:
            {
                var target = r.Vec3();
                if (room == null) return;
                room.PlaceDog(s.PlayerId, target);
                FlushAudio(room);
                return;
            }
            case Msg.Trip:
                if (room == null) return;
                room.Trip(s.PlayerId);
                FlushAudio(room);
                return;
            case Msg.MissionCancel:
                if (room == null) return;
                room.CancelMission(s.PlayerId);
                FlushAudio(room);
                return;
            default: return;
        }
        if (error != null) Send(peerId, new PacketWriter(Msg.Error).Str(error), true);
        if (room != null) FlushAudio(room);
        foreach (var other in Rooms.Rooms) if (other != room) FlushAudio(other);
        BroadcastRoomChanges();
    }

    private const string NotInRoom = "Não estás em nenhuma sala.";

    private void HandleHello(int peerId, PacketReader r)
    {
        int version = r.Int();
        string name = Names.CleanPlayerName(r.Str(64));
        string token = r.Str(64);
        if (version != NetConfig.ProtocolVersion)
        {
            Send(peerId, new PacketWriter(Msg.Error).Str("Versão do jogo diferente da do servidor. Atualizem todos para a mesma versão."), true);
            _peer.DisconnectPeer(peerId);
            return;
        }
        Session s;
        if (!string.IsNullOrEmpty(token) && _byToken.TryGetValue(token, out s))
        {
            // Reconexão: o mesmo jogador volta com o token que recebeu.
            if (s.PeerId != 0 && s.PeerId != peerId) _byPeer.Remove(s.PeerId);
            s.PeerId = peerId;
            Rooms.RoomOf(s.PlayerId)?.MarkReconnected(s.PlayerId);
        }
        else
        {
            s = new Session
            {
                PlayerId = _nextPlayerId++,
                Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)),
                Name = name,
                PeerId = peerId,
            };
            _byToken[s.Token] = s;
            _byPlayer[s.PlayerId] = s;
        }
        _byPeer[peerId] = s;
        Send(peerId, new PacketWriter(Msg.Welcome).Int(s.PlayerId).Str(s.Token).Str(ServerName), true);
        var room = Rooms.RoomOf(s.PlayerId);
        if (room != null) Send(peerId, new PacketWriter(Msg.RoomState).Room(room.ToInfo()), true);
    }

    private void OnPeerDisconnected(long peerId)
    {
        if (!_byPeer.Remove((int)peerId, out var s)) return;
        if (s.PeerId == (int)peerId) s.PeerId = 0;
        Rooms.RoomOf(s.PlayerId)?.MarkDisconnected(s.PlayerId, Now);
    }

    // ---------- Envio ----------

    private void Send(int peerId, PacketWriter w, bool reliable, bool voice = false)
    {
        if (_peer == null || peerId == 0) return;
        _peer.TransferChannel = voice ? NetConfig.VoiceChannel : 0;
        _peer.TransferMode = reliable ? MultiplayerPeer.TransferModeEnum.Reliable
            : voice ? MultiplayerPeer.TransferModeEnum.Unreliable : MultiplayerPeer.TransferModeEnum.UnreliableOrdered;
        _peer.SetTargetPeer(peerId);
        _peer.PutPacket(w.ToArray());
    }

    private IEnumerable<Session> ConnectedMembers(Room room) =>
        room.Members.Select(m => _byPlayer.GetValueOrDefault(m.Id)).Where(s => s != null && s.PeerId != 0);

    /// <summary>Envia as mensagens de áudio pendentes da sala (gravações, voz, desafios, destaques).</summary>
    private void FlushAudio(Room room)
    {
        FlushBox(room, room.Outbox);
        if (room.Match != null) FlushBox(room, room.Match.Outbox);
        FlushBox(room, room.Audio.Outbox);
    }

    private void FlushBox(Room room, List<Outgoing> box)
    {
        if (box.Count == 0) return;
        foreach (var o in box)
        {
            if (o.To != 0)
            {
                if (_byPlayer.TryGetValue(o.To, out var target)) Send(target.PeerId, o.Packet, o.Reliable, voice: !o.Reliable);
            }
            else foreach (var s in ConnectedMembers(room)) Send(s.PeerId, o.Packet, o.Reliable, voice: !o.Reliable);
        }
        box.Clear();
    }

    private void BroadcastRoomChanges()
    {
        foreach (var room in Rooms.Rooms)
        {
            if (_sentVersion.TryGetValue(room, out int v) && v == room.Version) continue;
            _sentVersion[room] = room.Version;
            var info = room.ToInfo();
            foreach (var s in ConnectedMembers(room)) Send(s.PeerId, new PacketWriter(Msg.RoomState).Room(info), true);
        }
        // Quem já não está em nenhuma sala (expulso, sala fechada) recebe a indicação.
    }

    public static ushort QuantizeYaw(float yaw) => (ushort)Math.Round((Mathf.Wrap(yaw, -MathF.PI, MathF.PI) + MathF.PI) / MathF.Tau * 65535f);
    public static float DequantizeYaw(ushort q) => q / 65535f * MathF.Tau - MathF.PI;

    /// <summary>Tempo, ronda, intervalo e pontos de cada jogador (todos os membros da sala).</summary>
    private void SendMatchStatus()
    {
        foreach (var room in Rooms.Rooms.Where(r => r.Phase == RoomPhase.Playing && r.Match != null))
        {
            var m = room.Match;
            float inter = room.IntermissionUntil is double until ? (float)Math.Max(0, until - Now) : -1f;
            var w = new PacketWriter(Msg.MatchStatus).Int(room.MatchId).Float(m.TimeLeft).Int(room.Round).Int(room.Settings.Rounds)
                .Float(inter).Byte((byte)m.Winner).Int(m.NpcHits).Float(m.DoorLockLeft);
            var list = room.Members.Where(x => x.Info.PlayingAs is Team.Animal or Team.Hunter).ToList();
            w.Int(list.Count);
            foreach (var x in list)
                w.Int(x.Id).Float(room.IntermissionUntil == null ? m.Scores.GetValueOrDefault(x.Id) : 0f).Float(room.TotalScore(x.Id))
                 .Bool(x.Info.PlayingAs == Team.Hunter || m.IsAliveAnimal(x.Id));
            foreach (var s in ConnectedMembers(room)) Send(s.PeerId, w, reliable: false);
        }
    }

    private void SendSnapshots()
    {
        foreach (var room in Rooms.Rooms.Where(r => r.Phase == RoomPhase.Playing && r.Simulation != null))
        {
            var players = room.Simulation.Players.Values.ToList();
            foreach (var s in ConnectedMembers(room))
            {
                uint ack = room.Simulation.Players.TryGetValue(s.PlayerId, out var me) ? me.LastSeq : 0;
                var w = new PacketWriter(Msg.Snapshot).Int(room.MatchId).Float((float)Now).UInt(ack).Int(players.Count);
                foreach (var p in players) w.Int(p.Id).Mover(p.State);
                // NPCs em formato compacto (a altura calcula-se no cliente pelo mapa).
                var npcs = room.Match?.Npcs;
                w.Int(npcs?.Count ?? 0);
                if (npcs != null)
                    foreach (var n in npcs)
                        w.Float(n.State.Position.X).Float(n.State.Position.Y).UShort(QuantizeYaw(n.State.Yaw))
                         .Byte((byte)Math.Clamp((int)MathF.Round(n.State.Speed * 10f), 0, 255));
                Send(s.PeerId, w, reliable: false);
            }
        }
    }
}
