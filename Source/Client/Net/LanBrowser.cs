using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using QuemMuge.Server;
using QuemMuge.Shared.Net;

namespace QuemMuge.Client.Net;

/// <summary>Uma sala encontrada na rede: onde está o servidor e o resumo da sala.</summary>
public sealed record FoundRoom(string Address, int Port, string ServerName, DiscoveryRoom Room);

/// <summary>
/// Procura servidores na rede local e nas redes virtuais (Hamachi, Radmin VPN, ZeroTier).
/// Envia o pedido para o endereço de broadcast de CADA placa de rede (no Windows o
/// broadcast geral só sai por uma placa, e o Hamachi ficava de fora) e para o próprio PC.
/// </summary>
public sealed class LanBrowser : IDisposable
{
    private UdpClient _udp;
    private readonly Dictionary<string, FoundRoom> _found = new();

    public IReadOnlyCollection<FoundRoom> Found => _found.Values;

    /// <summary>Endereços para onde o pedido é enviado (um por rede IPv4 ativa + local).</summary>
    public static List<IPAddress> BroadcastTargets()
    {
        var list = new List<IPAddress> { IPAddress.Loopback, IPAddress.Broadcast };
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                    byte[] ip = ua.Address.GetAddressBytes(), mask = ua.IPv4Mask.GetAddressBytes();
                    var bc = new byte[4];
                    for (int i = 0; i < 4; i++) bc[i] = (byte)(ip[i] | ~mask[i]);
                    var addr = new IPAddress(bc);
                    if (!list.Contains(addr)) list.Add(addr);
                }
            }
        }
        catch (NetworkInformationException) { }
        return list;
    }

    /// <summary>Endereços IPv4 deste PC (para mostrar ao anfitrião, ex.: o IP do Hamachi 25.x.x.x).</summary>
    public static List<(string adapter, string address)> LocalAddresses()
    {
        var list = new List<(string, string)>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                        list.Add((nic.Name, ua.Address.ToString()));
            }
        }
        catch (NetworkInformationException) { }
        return list;
    }

    /// <summary>Envia um pedido (com código opcional) e começa a recolher respostas.</summary>
    public void Query(string code = "", int port = NetConfig.DiscoveryPort)
    {
        _found.Clear();
        if (_udp == null)
        {
            _udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
            _udp.Client.Blocking = false;
        }
        byte[] msg = Encoding.UTF8.GetBytes(LanDiscovery.QueryPrefix + (code ?? "").Trim().ToUpperInvariant());
        foreach (var target in BroadcastTargets())
        {
            try { _udp.Send(msg, msg.Length, new IPEndPoint(target, port)); }
            catch (SocketException) { } // redes sem broadcast: ignora
        }
    }

    /// <summary>Lê as respostas que já chegaram (chamar em cada frame).</summary>
    public void Poll()
    {
        if (_udp == null) return;
        for (int i = 0; i < 64 && _udp.Available > 0; i++)
        {
            IPEndPoint from = new(IPAddress.Any, 0);
            byte[] data;
            try { data = _udp.Receive(ref from); }
            catch (SocketException) { break; }
            DiscoveryReply reply;
            try { reply = JsonSerializer.Deserialize<DiscoveryReply>(Encoding.UTF8.GetString(data)); }
            catch (JsonException) { continue; }
            if (reply == null || reply.Version != NetConfig.ProtocolVersion || reply.Port <= 0 || reply.Port > 65535) continue;
            string addr = from.Address.ToString();
            foreach (var room in reply.Rooms ?? new())
            {
                if (string.IsNullOrEmpty(room.Code)) continue;
                // A mesma sala pode responder por várias redes; fica a primeira (normalmente a mais direta).
                string key = $"{reply.Server}:{reply.Port}:{room.Code}";
                if (!_found.ContainsKey(key) || addr == "127.0.0.1") _found[key] = new FoundRoom(addr, reply.Port, reply.Server, room);
            }
        }
    }

    public FoundRoom FindCode(string code) =>
        _found.Values.FirstOrDefault(f => f.Room.Code.Equals((code ?? "").Trim(), StringComparison.OrdinalIgnoreCase));

    public void Dispose()
    {
        _udp?.Dispose();
        _udp = null;
    }
}
