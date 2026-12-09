using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Godot;
using QuemMuge.Shared.Net;

namespace QuemMuge.Server;

/// <summary>
/// Responde a pedidos de descoberta na rede local ou virtual (Hamachi, Radmin VPN, ZeroTier):
/// os clientes enviam um pedido em broadcast e cada servidor responde com as suas salas
/// públicas — e com a sala privada cujo código foi pedido, se a tiver.
/// </summary>
public sealed class LanDiscovery
{
    public const string QueryPrefix = "QMDISC1|";

    private readonly GameServer _server;
    private UdpClient _udp;

    public LanDiscovery(GameServer server) => _server = server;

    public void Start(int port = NetConfig.DiscoveryPort)
    {
        try
        {
            _udp = new UdpClient(AddressFamily.InterNetwork);
            _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _udp.Client.Bind(new IPEndPoint(IPAddress.Any, port));
            _udp.Client.Blocking = false;
        }
        catch (Exception ex)
        {
            // Sem descoberta o servidor continua a funcionar ("Ligar por IP").
            GD.PrintErr($"[descoberta] não foi possível abrir a porta {port}: {ex.Message}");
            _udp?.Dispose();
            _udp = null;
        }
    }

    public void Stop()
    {
        _udp?.Dispose();
        _udp = null;
    }

    public void Poll()
    {
        if (_udp == null) return;
        for (int i = 0; i < 32 && _udp.Available > 0; i++)
        {
            IPEndPoint from = new(IPAddress.Any, 0);
            byte[] data;
            try { data = _udp.Receive(ref from); }
            catch (SocketException) { break; }
            if (data.Length > 256) continue;
            string text = Encoding.UTF8.GetString(data);
            if (!text.StartsWith(QueryPrefix)) continue;
            string code = text[QueryPrefix.Length..].Trim().ToUpperInvariant();
            byte[] reply = Encoding.UTF8.GetBytes(BuildReply(code));
            try { _udp.Send(reply, reply.Length, from); } catch (SocketException) { }
        }
    }

    public string BuildReply(string code)
    {
        var rooms = _server.Rooms.PublicSummaries();
        var wanted = string.IsNullOrEmpty(code) ? null : _server.Rooms.Find(code);
        if (wanted != null && !rooms.Any(r => r.Code == wanted.Code)) rooms.Add(wanted.ToSummary());
        return JsonSerializer.Serialize(new DiscoveryReply
        {
            Server = _server.ServerName,
            Port = _server.Port,
            Version = NetConfig.ProtocolVersion,
            Rooms = rooms.Select(r => new DiscoveryRoom
            {
                Code = r.IsPublic || r.Code == wanted?.Code ? r.Code : "",
                Name = r.Name, Players = r.Players, Max = r.MaxPlayers, Playing = r.Playing, Public = r.IsPublic,
            }).ToList(),
        });
    }
}

public sealed class DiscoveryReply
{
    public string Server { get; set; } = "";
    public int Port { get; set; }
    public int Version { get; set; }
    public List<DiscoveryRoom> Rooms { get; set; } = new();
}

public sealed class DiscoveryRoom
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public int Players { get; set; }
    public int Max { get; set; }
    public bool Playing { get; set; }
    public bool Public { get; set; }
}
