using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace Ticketing.IntegrationTests;

/// <summary>
/// A pass-through in front of a real server that a test can cut and restore, to act out an outage without
/// stopping anything that other tests or a running app depend on. Cutting drops every open connection and
/// turns new ones away.
/// </summary>
public sealed class FaultProxy : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly int _targetPort;
    private readonly ConcurrentDictionary<TcpClient, byte> _open = new();
    private volatile bool _cut;

    public FaultProxy(int targetPort)
    {
        _targetPort = targetPort;
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = AcceptAsync();
    }

    public int Port { get; }

    public static FaultProxy ForBroker() => new(new Uri(TestBroker.BrokerAddress).Port);

    public static FaultProxy ForRedis() => new(int.Parse(
        (Environment.GetEnvironmentVariable("TEST_REDIS_CONNECTION") ?? "127.0.0.1:6379").Split(':')[1]));

    public string BrokerAddress => $"amqp://127.0.0.1:{Port}/";

    public string RedisAddress => $"127.0.0.1:{Port}";

    public void Cut()
    {
        _cut = true;
        foreach (var connection in _open.Keys)
            connection.Dispose();
    }

    public void Restore() => _cut = false;

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync();
                if (_cut)
                    client.Dispose();
                else
                    _ = PipeAsync(client);
            }
        }
        catch (Exception exception) when (exception is ObjectDisposedException or SocketException)
        {
            // Disposed: the test is over.
        }
    }

    private async Task PipeAsync(TcpClient client)
    {
        using var server = new TcpClient();
        try
        {
            await server.ConnectAsync(IPAddress.Loopback, _targetPort);
            _open[client] = 0;
            _open[server] = 0;
            var toServer = client.GetStream().CopyToAsync(server.GetStream());
            var toClient = server.GetStream().CopyToAsync(client.GetStream());
            await Task.WhenAny(toServer, toClient);
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException
                                              or InvalidOperationException)
        {
            // One side went away, which is what this class is for.
        }
        finally
        {
            _open.TryRemove(client, out _);
            _open.TryRemove(server, out _);
            client.Dispose();
        }
    }

    public void Dispose() => _listener.Stop();
}
