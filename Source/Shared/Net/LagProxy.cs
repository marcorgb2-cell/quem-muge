using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace QuemMuge.Shared.Net;

/// <summary>
/// Intermediário UDP que imita uma ligação má (atraso, variação, perda e cortes) entre clientes e
/// servidor. Serve para testar o jogo como se fosse pela internet: o cliente liga-se ao proxy
/// (127.0.0.1:<see cref="Port"/>) e o proxy reencaminha para o servidor verdadeiro.
/// Corre numa thread própria, por isso o atraso não depende das imagens por segundo do jogo.
/// </summary>
public sealed class LagProxy : IDisposable
{
    /// <summary>Atraso de ida e volta acrescentado (ms); metade em cada sentido.</summary>
    public int LatencyMs { get; set; }
    /// <summary>Variação aleatória do atraso por pacote (± ms, em cada sentido).</summary>
    public int JitterMs { get; set; }
    /// <summary>Probabilidade (0–1) de perder cada pacote, em cada sentido.</summary>
    public float Loss { get; set; }
    /// <summary>Corta tudo (como um cabo desligado) enquanto for true.</summary>
    public bool Blackhole { get; set; }
    /// <summary>
    /// Probabilidade de um pacote ultrapassar os anteriores. Na internet os pacotes do mesmo caminho
    /// raramente trocam de ordem: a variação atrasa-os em bloco, por isso por omissão mantém a ordem.
    /// </summary>
    public float ReorderChance { get; set; } = 0.01f;

    public int Port { get; }
    public long BytesToClients => Interlocked.Read(ref _down);
    public long BytesToServer => Interlocked.Read(ref _up);
    public long PacketsDropped => Interlocked.Read(ref _dropped);

    private long _down, _up, _dropped;
    private readonly Socket _front;
    private readonly IPEndPoint _server;
    private readonly Dictionary<EndPoint, Socket> _backByClient = new();
    private readonly Dictionary<Socket, EndPoint> _clientByBack = new();
    private readonly List<(long due, Socket via, EndPoint to, byte[] data)> _queue = new();
    private readonly Random _rng;
    private readonly Dictionary<(Socket, EndPoint), long> _lastDue = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Thread _thread;
    private volatile bool _running = true;
    private readonly byte[] _buffer = new byte[65536];

    public LagProxy(string serverHost, int serverPort, int seed = 1)
    {
        _rng = new Random(seed);
        var addr = IPAddress.TryParse(serverHost, out var ip) ? ip
            : Array.Find(Dns.GetHostAddresses(serverHost), a => a.AddressFamily == AddressFamily.InterNetwork) ?? IPAddress.Loopback;
        _server = new IPEndPoint(addr, serverPort);
        _front = NewSocket(new IPEndPoint(IPAddress.Loopback, 0));
        Port = ((IPEndPoint)_front.LocalEndPoint).Port;
        _thread = new Thread(Loop) { IsBackground = true, Name = "LagProxy" };
        _thread.Start();
    }

    private static Socket NewSocket(IPEndPoint bind)
    {
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { Blocking = false };
        // Windows: um "porto inalcançável" não deve partir o socket.
        if (OperatingSystem.IsWindows())
            try { s.IOControl(unchecked((int)0x9800000C), new byte[] { 0 }, null); } catch { }
        s.Bind(bind);
        return s;
    }

    private void Loop()
    {
        while (_running)
        {
            try { Pump(); }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { }
            Thread.Sleep(1);
        }
    }

    private void Pump()
    {
        // Clientes → servidor.
        while (_front.Available > 0)
        {
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            int n = _front.ReceiveFrom(_buffer, ref from);
            if (!_backByClient.TryGetValue(from, out var back))
            {
                back = NewSocket(new IPEndPoint(IPAddress.Any, 0));
                _backByClient[from] = back;
                _clientByBack[back] = from;
            }
            Schedule(back, _server, n, up: true);
        }
        // Servidor → clientes.
        foreach (var (back, client) in _clientByBack)
            while (back.Available > 0)
            {
                EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                int n = back.ReceiveFrom(_buffer, ref from);
                Schedule(_front, client, n, up: false);
            }
        // Envia o que já "chegou".
        long now = _clock.ElapsedMilliseconds;
        for (int i = 0; i < _queue.Count; i++)
        {
            var q = _queue[i];
            if (q.due > now) continue;
            try { q.via.SendTo(q.data, q.to); } catch (SocketException) { }
            _queue.RemoveAt(i--);
        }
    }

    private void Schedule(Socket via, EndPoint to, int length, bool up)
    {
        if (Blackhole || (Loss > 0 && _rng.NextDouble() < Loss)) { Interlocked.Increment(ref _dropped); return; }
        var data = new byte[length];
        Buffer.BlockCopy(_buffer, 0, data, 0, length);
        if (up) Interlocked.Add(ref _up, length); else Interlocked.Add(ref _down, length);
        int delay = LatencyMs / 2 + (JitterMs > 0 ? _rng.Next(-JitterMs, JitterMs + 1) : 0);
        long due = _clock.ElapsedMilliseconds + Math.Max(0, delay);
        var flow = (via, to);
        if (_rng.NextDouble() >= ReorderChance && _lastDue.TryGetValue(flow, out long prev)) due = Math.Max(due, prev);
        _lastDue[flow] = due;
        _queue.Add((due, via, to, data));
    }

    public void Dispose()
    {
        _running = false;
        _thread.Join(500);
        _front.Dispose();
        foreach (var s in _clientByBack.Keys) s.Dispose();
    }
}
