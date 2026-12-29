using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PowerOps.Application;
using PowerOps.Infrastructure;
using PowerOps.Infrastructure.Messaging;
using RabbitMQ.Client;

namespace PowerOps.IntegrationTests;

/// <summary>Forwards TCP to the real broker, and can cut every connection to act out an outage without stopping the broker itself.</summary>
public sealed class CuttableProxy : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly ConcurrentDictionary<TcpClient, bool> _open = new();
    private readonly int _target;
    private volatile bool _down;

    public CuttableProxy(int target)
    {
        _target = target;
        _listener.Start();
        _ = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public void Restore() => _down = false;
    public void Cut()
    {
        _down = true;
        // A client that has already closed has no socket left to reset.
        foreach (var c in _open.Keys) { if (c.Client is { } socket) try { socket.LingerState = new(true, 0); } catch (Exception e) when (e is SocketException or ObjectDisposedException) { } c.Dispose(); }
        _open.Clear();
    }

    private async Task AcceptAsync()
    {
        while (true)
        {
            TcpClient inbound;
            try { inbound = await _listener.AcceptTcpClientAsync(); } catch { return; }
            if (_down) { inbound.Dispose(); continue; }
            var outbound = new TcpClient();
            _open[inbound] = _open[outbound] = true;
            _ = Task.Run(async () =>
            {
                try
                {
                    await outbound.ConnectAsync(IPAddress.Loopback, _target);
                    var (a, b) = (inbound.GetStream(), outbound.GetStream());
                    await Task.WhenAny(a.CopyToAsync(b), b.CopyToAsync(a));
                }
                catch { /* A cut connection is the point of this class. */ }
                finally { inbound.Dispose(); outbound.Dispose(); _open.TryRemove(inbound, out _); _open.TryRemove(outbound, out _); }
            });
        }
    }

    public void Dispose() { Cut(); _listener.Dispose(); }
}

/// <summary>The API in broker mode, plus workers started by each test, on queues that only this test run uses.</summary>
public class BrokerFixture : AppFixture
{
    public CuttableProxy Proxy { get; } = new(int.Parse(Environment.GetEnvironmentVariable("RabbitMq__Port")
        ?? throw new InvalidOperationException("These tests need RabbitMQ. Start it from the infra repo, then run scripts/test.sh.")));
    private readonly string _prefix = $"test-{Guid.NewGuid():N}";

    protected override Dictionary<string, string> Settings => new() { ["RabbitMq:Host"] = "127.0.0.1", ["RabbitMq:Port"] = Proxy.Port.ToString(), ["RabbitMq:Prefix"] = _prefix };

    /// <summary>The same registrations as PowerOps.Worker.</summary>
    public async Task<IHost> StartWorkerAsync()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(Settings.Append(new("ConnectionStrings:PowerOps", Connection))!);
        builder.Logging.SetMinimumLevel(LogLevel.Error);
        builder.Services.AddPowerOpsCore(builder.Configuration);
        builder.Services.AddSingleton<ILiveNotifier, RabbitLiveNotifier>();
        builder.Services.AddBackgroundWork();
        builder.Services.AddSingleton<TelemetryConsumer>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<TelemetryConsumer>());
        var host = builder.Build();
        await host.StartAsync();
        await EventuallyAsync(() => Task.FromResult(host.Services.GetRequiredService<TelemetryConsumer>().Subscribed), "worker subscribed");
        return host;
    }

    public IReadingSink Sink => Services.GetRequiredService<IReadingSink>();
    public DeadLetters Pipeline => Services.GetRequiredService<DeadLetters>();
    public SimulatedCollector NewCollector() => new(Services.GetRequiredService<IServiceScopeFactory>(), new(), [], new(), Sink, TimeProvider.System, NullLogger<SimulatedCollector>.Instance);

    public static async Task EventuallyAsync(Func<Task<bool>> done, string what, int seconds = 30)
    {
        for (var until = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < until; await Task.Delay(100))
            if (await done()) return;
        Assert.Fail($"Timed out waiting for: {what}");
    }

    protected override async Task CleanUpAsync()
    {
        Proxy.Restore();
        var settings = RabbitSettings.From(new ConfigurationBuilder().AddInMemoryCollection(Settings!).AddEnvironmentVariables().Build()) with { Prefix = _prefix };
        var topology = new RabbitTopology(settings);
        await using (var connection = new RabbitConnection(settings, topology, NullLogger<RabbitConnection>.Instance))
        await using (var channel = await connection.OpenChannelAsync(null, default))
        {
            foreach (var queue in new[] { topology.Readings, topology.Dead }) await channel.QueueDeleteAsync(queue, false, false);
            foreach (var exchange in new[] { topology.Exchange, topology.DeadExchange, topology.Live }) await channel.ExchangeDeleteAsync(exchange);
        }
        Proxy.Dispose();
    }
}

[CollectionDefinition("broker")]
public class BrokerCollection : ICollectionFixture<BrokerFixture>;
