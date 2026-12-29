using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using PowerOps.Application;
using PowerOps.Infrastructure.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace PowerOps.Api;

/// <summary>Whether changes can reach this API instance. Browsers go back to polling while they cannot.</summary>
public class LiveFeed
{
    private volatile bool _up = true;
    public bool Up { get => _up; set => _up = value; }
}

/// <summary>
/// Forwards live updates from the worker to the browsers connected to this API instance. Each instance has its own
/// temporary queue on the fanout exchange, so every instance gets every message and no SignalR backplane is needed.
/// </summary>
public class LiveRelay(RabbitConnection connection, RabbitTopology topology, SignalRNotifier browsers, IHubContext<LiveHub> hub, LiveFeed feed, TimeProvider clock, ILogger<LiveRelay> log) : BackgroundService
{
    private static readonly TimeSpan Reconnect = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        feed.Up = false;
        while (!stop.IsCancellationRequested)
        {
            try { await RelayUntilClosedAsync(stop); }
            catch (DeliveryUnavailableException) { }
            catch (Exception e) when (!stop.IsCancellationRequested) { log.LogError(e, "Live relay stopped unexpectedly"); }
            try
            {
                if (feed.Up) await AnnounceAsync(false, stop);
                await Task.Delay(Reconnect, clock, stop);
            }
            catch (OperationCanceledException) { }
        }
    }

    private async Task RelayUntilClosedAsync(CancellationToken stop)
    {
        await using var channel = await connection.OpenChannelAsync(null, stop);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.ChannelShutdownAsync += (_, _) => { closed.TrySetResult(); return Task.CompletedTask; };
        await using var onStop = stop.Register(() => closed.TrySetResult());

        var queue = await channel.QueueDeclareAsync("", durable: false, exclusive: true, autoDelete: true, cancellationToken: stop);
        await channel.QueueBindAsync(queue.QueueName, topology.Live, "", cancellationToken: stop);
        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, m) =>
        {
            try { if (JsonSerializer.Deserialize<LiveEvent>(m.Body.Span, RabbitTopology.Json) is { } change) await browsers.SendAsync(change, stop); }
            catch (Exception e) when (!stop.IsCancellationRequested) { log.LogWarning(e, "Could not forward a live update"); }
        };
        await channel.BasicConsumeAsync(queue.QueueName, autoAck: true, consumer, stop);
        await AnnounceAsync(true, stop);
        await closed.Task;
    }

    /// <summary>Messages sent while this instance was away are gone, so on return browsers are told to fetch everything.</summary>
    private Task AnnounceAsync(bool up, CancellationToken ct)
    {
        feed.Up = up;
        return hub.Clients.All.SendAsync("changed", new LiveEvent(up ? "feed.up" : "feed.down", Guid.Empty, "", clock.GetUtcNow().UtcDateTime), ct);
    }
}
