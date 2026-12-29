using System.Text;
using Microsoft.Extensions.Logging;
using PowerOps.Application;
using RabbitMQ.Client;

namespace PowerOps.Infrastructure.Messaging;

public record DeadLetterDto(string? MessageId, string Reason, string? FailedAtUtc);
/// <param name="Workers">Consumers on the queue. One reads and the others stand by.</param>
public record PipelineDto(bool UsesBroker, bool BrokerUp, uint Waiting, uint Workers, uint DeadLetterCount, IReadOnlyList<DeadLetterDto> DeadLetters);

/// <summary>Lets an administrator see the telemetry queue and send messages that were set aside through it again.</summary>
public class DeadLetters(RabbitSettings settings, RabbitConnection connection, RabbitPublisher publisher, RabbitTopology topology, TimeProvider clock, ILogger<DeadLetters> log)
{
    public const string ReasonHeader = "x-reason";
    public const string TimeHeader = "x-failed-at";
    private const int Shown = 5;
    private const int MaxReplay = 1000;

    public async Task<PipelineDto> StatusAsync(CancellationToken ct)
    {
        if (!settings.Enabled) return new(false, false, 0, 0, 0, []);
        try
        {
            await using var channel = await connection.OpenChannelAsync(null, ct);
            var readings = await channel.QueueDeclarePassiveAsync(topology.Readings, ct);
            var dead = await channel.QueueDeclarePassiveAsync(topology.Dead, ct);
            var sample = new List<DeadLetterDto>();
            // Taken without an acknowledgement, so closing the channel puts them straight back.
            while (sample.Count < Shown && await channel.BasicGetAsync(topology.Dead, autoAck: false, ct) is { } m)
                sample.Add(new(m.BasicProperties.MessageId, Text(m, ReasonHeader) ?? "delivered too many times", Text(m, TimeHeader)));
            return new(true, true, readings.MessageCount, readings.ConsumerCount, dead.MessageCount, sample);
        }
        catch (Exception e) when (e is DeliveryUnavailableException or RabbitMQ.Client.Exceptions.RabbitMQClientException or IOException)
        {
            return new(true, false, 0, 0, 0, []);
        }
    }

    /// <summary>Puts set-aside messages back in the queue, each removed only after the broker confirms the copy.</summary>
    public async Task<int> ReplayAsync(CancellationToken ct)
    {
        RequireBroker();
        await using var channel = await connection.OpenChannelAsync(null, ct);
        // Limited to what is there now, because a message that fails again returns to the same queue.
        var count = Math.Min((await channel.QueueDeclarePassiveAsync(topology.Dead, ct)).MessageCount, MaxReplay);
        var moved = 0;
        for (; moved < count && await channel.BasicGetAsync(topology.Dead, autoAck: false, ct) is { } m; moved++)
        {
            var copy = new BasicProperties { Persistent = true, ContentType = m.BasicProperties.ContentType, Type = m.BasicProperties.Type, MessageId = m.BasicProperties.MessageId };
            await publisher.PublishAsync(topology.Exchange, "reading", [new(m.Body.ToArray(), copy)], mustRoute: true, ct);
            await channel.BasicAckAsync(m.DeliveryTag, multiple: false, ct);
        }
        log.LogInformation("Sent {Count} set-aside messages through the queue again", moved);
        return moved;
    }

    /// <summary>Demo only: a reading from a sensor that does not exist.</summary>
    public async Task SendInvalidAsync(CancellationToken ct)
    {
        RequireBroker();
        var bad = new Reading(Guid.NewGuid(), Guid.NewGuid(), Domain.MetricType.InletTemperature, "°C", clock.GetUtcNow().UtcDateTime, 21);
        await publisher.PublishAsync(topology.Exchange, "reading", [RabbitReadingSink.ToMessage(bad)], mustRoute: true, ct);
    }

    private void RequireBroker()
    {
        if (!settings.Enabled) throw new Domain.ConflictException("The app is running without RabbitMQ, so there is no queue.");
    }

    private static string? Text(BasicGetResult m, string header) =>
        m.BasicProperties.Headers?.TryGetValue(header, out var v) == true && v is byte[] b ? Encoding.UTF8.GetString(b) : null;
}
