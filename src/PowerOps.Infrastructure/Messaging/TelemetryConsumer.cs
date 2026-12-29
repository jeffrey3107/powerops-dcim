using System.Diagnostics.Metrics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PowerOps.Application;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace PowerOps.Infrastructure.Messaging;

/// <summary>
/// Reads the telemetry queue and calls the same ingestion use case as everything else.
/// A message is acknowledged only after its transaction commits. A crash in between delivers it again,
/// and ingestion recognises the event id. That is at-least-once delivery with effects that happen once.
/// </summary>
public class TelemetryConsumer(RabbitConnection connection, RabbitPublisher publisher, RabbitTopology topology,
    IServiceScopeFactory scopes, TelemetryTicker ticker, TimeProvider clock, ILogger<TelemetryConsumer> log) : BackgroundService
{
    public const int MaxAttempts = 5;
    private const ushort Prefetch = 100;
    private static readonly TimeSpan Reconnect = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Summary = TimeSpan.FromMinutes(1);

    private static readonly Meter Meter = new("PowerOps.Ingestion");
    private static readonly Counter<long> Outcomes = Meter.CreateCounter<long>("powerops.readings", description: "Readings by outcome");
    private static readonly Histogram<double> Lag = Meter.CreateHistogram<double>("powerops.reading.lag", "s", "From observed to processed");

    private readonly Dictionary<string, int> _counts = [];
    private double _worstLag;
    private DateTimeOffset _summaryDue = clock.GetUtcNow() + Summary;

    /// <summary>True while subscribed. A standby worker is subscribed too.</summary>
    public bool Subscribed { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { await ConsumeUntilClosedAsync(stop); }
            // The connection has already logged why the broker is unavailable.
            catch (DeliveryUnavailableException) { }
            catch (Exception e) when (!stop.IsCancellationRequested) { log.LogError(e, "Telemetry consumer stopped unexpectedly"); }
            try { await Task.Delay(Reconnect, clock, stop); } catch (OperationCanceledException) { }
        }
    }

    private async Task ConsumeUntilClosedAsync(CancellationToken stop)
    {
        await using var channel = await connection.OpenChannelAsync(null, stop);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.ChannelShutdownAsync += (_, _) => { closed.TrySetResult(); return Task.CompletedTask; };
        await using var onStop = stop.Register(() => closed.TrySetResult());
        using var busy = new SemaphoreSlim(1, 1);

        await channel.BasicQosAsync(0, Prefetch, global: false, stop);
        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, delivery) =>
        {
            await busy.WaitAsync(CancellationToken.None);
            try { if (!closed.Task.IsCompleted) await HandleAsync(channel, delivery, stop); }
            finally { busy.Release(); }
        };
        await channel.BasicConsumeAsync(topology.Readings, autoAck: false, consumer, stop);
        Subscribed = true;
        try { await closed.Task; }
        finally
        {
            Subscribed = false;
            // Let the current reading finish. The rest were never acknowledged, so the broker delivers them again.
            await busy.WaitAsync(CancellationToken.None);
            busy.Release();
        }
    }

    private async Task HandleAsync(IChannel channel, BasicDeliverEventArgs delivery, CancellationToken stop)
    {
        try
        {
            var (reading, problem) = Read(delivery);
            if (reading is not null) problem = await IngestAsync(channel, reading, stop);
            if (problem is not null) await SetAsideAsync(delivery, problem, stop);
            await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, CancellationToken.None);
        }
        catch (Exception e) when (!channel.IsOpen || stop.IsCancellationRequested)
        {
            // Unacknowledged, so it comes back after reconnecting or goes to another worker.
            log.LogDebug(e, "Reading {EventId} will be delivered again", delivery.BasicProperties.MessageId);
        }
        catch (Exception e)
        {
            log.LogWarning(e, "Could not finish reading {EventId}, returning it to the queue", delivery.BasicProperties.MessageId);
            await Task.Delay(Reconnect, clock, CancellationToken.None);
            if (channel.IsOpen) await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: true, CancellationToken.None);
        }
    }

    private static (Reading?, string?) Read(BasicDeliverEventArgs delivery)
    {
        if (delivery.BasicProperties.Type != RabbitTopology.ReadingType) return (null, "unsupported message type");
        try { return JsonSerializer.Deserialize<Reading>(delivery.Body.Span, RabbitTopology.Json) is { } r ? (r, null) : (null, "empty message"); }
        catch (JsonException) { return (null, "unreadable message"); }
    }

    /// <summary>Returns why the reading must be set aside, or null when it is done.</summary>
    private async Task<string?> IngestAsync(IChannel channel, Reading reading, CancellationToken stop)
    {
        for (var attempt = 1; ;)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                // Not cancelled on shutdown: finishing one short transaction is better than repeating it.
                var result = await scope.ServiceProvider.GetRequiredService<TelemetryIngestion>().IngestAsync(reading, CancellationToken.None);
                Record(result.Outcome.ToString(), reading);
                if (result.SiteId is { } site && result.Outcome != IngestOutcome.Duplicate) ticker.Changed(site);
                return result.Outcome == IngestOutcome.Rejected ? result.Reason : null;
            }
            catch (Exception e)
            {
                if (!channel.IsOpen) throw;
                if (await DatabaseAnswersAsync())
                {
                    if (attempt++ == MaxAttempts)
                    {
                        log.LogError(e, "Reading {EventId} failed {Attempts} times", reading.EventId, MaxAttempts);
                        Record("Failed", reading);
                        return $"failed {MaxAttempts} times: {e.GetBaseException().GetType().Name}";
                    }
                }
                // An outage is not this reading's fault, so waiting for the database does not count as an attempt.
                else log.LogWarning("SQL Server is not answering. Holding telemetry until it does");
                await Task.Delay(TimeSpan.FromSeconds(attempt), clock, stop);
            }
        }
    }

    private async Task<bool> DatabaseAnswersAsync()
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PowerOpsDb>().Database.CanConnectAsync(CancellationToken.None);
    }

    /// <summary>Copies the message, unchanged, to the dead letter queue with the reason. The original is acknowledged after that is confirmed.</summary>
    private async Task SetAsideAsync(BasicDeliverEventArgs delivery, string reason, CancellationToken ct)
    {
        var properties = new BasicProperties
        {
            Persistent = true, ContentType = delivery.BasicProperties.ContentType, Type = delivery.BasicProperties.Type, MessageId = delivery.BasicProperties.MessageId,
            Headers = new Dictionary<string, object?> { [DeadLetters.ReasonHeader] = reason, [DeadLetters.TimeHeader] = clock.GetUtcNow().ToString("O") },
        };
        await publisher.PublishAsync(topology.DeadExchange, "", [new(delivery.Body.ToArray(), properties)], mustRoute: true, ct);
        log.LogWarning("Set aside message {MessageId}: {Reason}", delivery.BasicProperties.MessageId, reason);
    }

    private void Record(string outcome, Reading reading)
    {
        var now = clock.GetUtcNow();
        var lag = (now.UtcDateTime - reading.ObservedAtUtc).TotalSeconds;
        Outcomes.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
        Lag.Record(lag);
        _counts[outcome] = _counts.GetValueOrDefault(outcome) + 1;
        _worstLag = Math.Max(_worstLag, lag);
        if (now < _summaryDue) return;
        log.LogInformation("Telemetry in the last minute: {Counts}. Longest lag {Lag:0.0} s", string.Join(", ", _counts.Select(c => $"{c.Value} {c.Key}")), _worstLag);
        _counts.Clear();
        _worstLag = 0;
        _summaryDue = now + Summary;
    }
}
