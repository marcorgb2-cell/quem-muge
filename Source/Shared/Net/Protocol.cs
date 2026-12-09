using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Godot;

namespace QuemMuge.Shared.Net;

/// <summary>Constantes de rede partilhadas por cliente e servidor.</summary>
public static class NetConfig
{
    /// <summary>Muda sempre que o formato das mensagens muda (clientes antigos são recusados).</summary>
    public const int ProtocolVersion = 1;
    /// <summary>Porta UDP do jogo (ENet). Se estiver ocupada, o servidor tenta as seguintes.</summary>
    public const int GamePort = 47810;
    public const int GamePortAttempts = 10;
    /// <summary>Porta UDP da descoberta de salas na rede (LAN / Hamachi / Radmin / ZeroTier).</summary>
    public const int DiscoveryPort = 47811;
    public const int MaxClientsPerServer = 64;
    public const int MaxNameLength = 20;
    /// <summary>Estados enviados por segundo durante a partida.</summary>
    public const int SnapshotRate = 20;
    /// <summary>Segundos que o lugar de um jogador desligado fica guardado.</summary>
    public const float ReconnectGraceMatch = 60f;
    public const float ReconnectGraceLobby = 20f;
    public const int MaxPacketBytes = 64 * 1024;
}

public enum Msg : byte
{
    // Cliente → servidor
    Hello = 1, ListRooms, CreateRoom, JoinRoom, LeaveRoom, PickSpecies, SetTeam, Kick, TransferHost,
    UpdateSettings, SetCustomMode, StartMatch, EndMatch, Inputs,
    // Servidor → cliente
    Welcome = 64, Error, RoomList, RoomState, Kicked, Snapshot, RoomClosed,
}

/// <summary>Equipa de um membro da sala.</summary>
public enum Team : byte { Auto = 0, Hunter, Animal, Spectator }

public enum RoomPhase : byte { Lobby = 0, Playing }

public sealed class MemberInfo
{
    public int Id;
    public string Name = "";
    public Team Team;
    public string SpeciesId = "";
    public int Variant;
    public bool Connected = true;
    /// <summary>Papel nesta partida (definido no início; Spectator se entrou a meio).</summary>
    public Team PlayingAs;
}

public sealed class RoomInfo
{
    public string Code = "";
    public string Name = "";
    public bool IsPublic;
    public bool Custom;
    public string SettingsJson = "";
    public int HostId;
    public RoomPhase Phase;
    public int Seed;
    public int MatchId;
    public List<MemberInfo> Members = new();
}

/// <summary>Resumo de uma sala para listas (descoberta e lista de salas públicas).</summary>
public sealed class RoomSummary
{
    public string Code = "";
    public string Name = "";
    public int Players;
    public int MaxPlayers;
    public bool Playing;
    public bool IsPublic;
}

public struct ActorState
{
    public int Id;
    public MoverState State;
}

/// <summary>
/// Escrita/leitura binária das mensagens. Todas as leituras de dados vindos da rede
/// limitam tamanhos; um pacote mal formado lança exceção e é simplesmente ignorado.
/// </summary>
public sealed class PacketWriter
{
    private readonly MemoryStream _ms = new();
    private readonly BinaryWriter _w;

    public PacketWriter(Msg type)
    {
        _w = new BinaryWriter(_ms, Encoding.UTF8);
        _w.Write((byte)type);
    }

    public PacketWriter Byte(byte v) { _w.Write(v); return this; }
    public PacketWriter Bool(bool v) { _w.Write(v); return this; }
    public PacketWriter Int(int v) { _w.Write(v); return this; }
    public PacketWriter UInt(uint v) { _w.Write(v); return this; }
    public PacketWriter Float(float v) { _w.Write(v); return this; }
    public PacketWriter Str(string v) { _w.Write(v ?? ""); return this; }
    public PacketWriter Vec2(Vector2 v) { _w.Write(v.X); _w.Write(v.Y); return this; }

    public PacketWriter Mover(MoverState s)
    {
        Vec2(s.Position); Float(s.Height); Float(s.Yaw); Float(s.Pitch); Vec2(s.Velocity);
        return this;
    }

    public PacketWriter Room(RoomInfo r)
    {
        Str(r.Code).Str(r.Name).Bool(r.IsPublic).Bool(r.Custom).Str(r.SettingsJson).Int(r.HostId)
            .Byte((byte)r.Phase).Int(r.Seed).Int(r.MatchId).Int(r.Members.Count);
        foreach (var m in r.Members)
            Int(m.Id).Str(m.Name).Byte((byte)m.Team).Str(m.SpeciesId).Int(m.Variant).Bool(m.Connected).Byte((byte)m.PlayingAs);
        return this;
    }

    public PacketWriter Summaries(IReadOnlyList<RoomSummary> list)
    {
        Int(list.Count);
        foreach (var s in list) Str(s.Code).Str(s.Name).Int(s.Players).Int(s.MaxPlayers).Bool(s.Playing).Bool(s.IsPublic);
        return this;
    }

    public byte[] ToArray() => _ms.ToArray();
}

public sealed class PacketReader
{
    private readonly BinaryReader _r;
    public Msg Type { get; }

    public PacketReader(byte[] data)
    {
        if (data == null || data.Length == 0 || data.Length > NetConfig.MaxPacketBytes) throw new InvalidDataException("pacote inválido");
        _r = new BinaryReader(new MemoryStream(data, false), Encoding.UTF8);
        Type = (Msg)_r.ReadByte();
    }

    public byte Byte() => _r.ReadByte();
    public bool Bool() => _r.ReadBoolean();
    public int Int() => _r.ReadInt32();
    public uint UInt() => _r.ReadUInt32();
    public float Float() => _r.ReadSingle();
    public Vector2 Vec2() => new(Float(), Float());

    /// <summary>Lê texto limitado a <paramref name="max"/> caracteres (corta o excesso).</summary>
    public string Str(int max = 256)
    {
        string s = _r.ReadString();
        return s.Length > max ? s[..max] : s;
    }

    public int Count(int max)
    {
        int n = Int();
        if (n < 0 || n > max) throw new InvalidDataException("contagem inválida");
        return n;
    }

    public MoverState Mover() => new()
    {
        Position = Vec2(), Height = Float(), Yaw = Float(), Pitch = Float(), Velocity = Vec2(),
    };

    public RoomInfo Room()
    {
        var r = new RoomInfo
        {
            Code = Str(16), Name = Str(64), IsPublic = Bool(), Custom = Bool(), SettingsJson = Str(16384),
            HostId = Int(), Phase = (RoomPhase)Byte(), Seed = Int(), MatchId = Int(),
        };
        int n = Count(NetConfig.MaxClientsPerServer);
        for (int i = 0; i < n; i++)
            r.Members.Add(new MemberInfo
            {
                Id = Int(), Name = Str(NetConfig.MaxNameLength), Team = (Team)Byte(), SpeciesId = Str(32),
                Variant = Int(), Connected = Bool(), PlayingAs = (Team)Byte(),
            });
        return r;
    }

    public List<RoomSummary> Summaries()
    {
        int n = Count(256);
        var list = new List<RoomSummary>(n);
        for (int i = 0; i < n; i++)
            list.Add(new RoomSummary { Code = Str(16), Name = Str(64), Players = Int(), MaxPlayers = Int(), Playing = Bool(), IsPublic = Bool() });
        return list;
    }
}

public static class Names
{
    /// <summary>Limpa um nome de jogador (tamanho, espaços, caracteres de controlo).</summary>
    public static string CleanPlayerName(string name)
    {
        var sb = new StringBuilder();
        foreach (char c in (name ?? "").Trim())
            if (!char.IsControl(c)) sb.Append(c);
        string s = sb.ToString().Trim();
        if (s.Length > NetConfig.MaxNameLength) s = s[..NetConfig.MaxNameLength].Trim();
        return s.Length == 0 ? "Jogador" : s;
    }
}
