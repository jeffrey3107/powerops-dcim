using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using PowerOps.Application;
using RabbitMQ.Client;

namespace PowerOps.Infrastructure.Messaging;

/// <summary>Settings from the RabbitMq section. Without a host, everything runs in one process and no broker is used.</summary>
public record RabbitSettings(string? Host, int Port, string User, string Password, string VirtualHost, string Prefix)
{
    public bool Enabled => !string.IsNullOrEmpty(Host);

    public static RabbitSettings From(IConfiguration config)
    {
        var s = config.GetSection("RabbitMq");
        return new(s["Host"], int.TryParse(s["Port"], out var port) ? port : 5672, s["User"] ?? "powerops", s["Password"] ?? "",
            s["VirtualHost"] ?? "powerops", s["Prefix"] ?? "powerops");
    }
}

/// <summary>Every exchange and queue, in one place. Declaring them again is harmless as long as nothing changed.</summary>
public class RabbitTopology(RabbitSettings settings)
{
    public const string ReadingType = "reading.v1";
    public const string LiveType = "live.v1";

    public string Exchange => $"{settings.Prefix}.telemetry";
    public string Readings => $"{settings.Prefix}.telemetry.readings";
    public string DeadExchange => $"{settings.Prefix}.telemetry.dead";
    public string Dead => $"{settings.Prefix}.telemetry.dead-letters";
    public string Live => $"{settings.Prefix}.live";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        { Converters = { new JsonStringEnumConverter() }, RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true };

    public async Task DeclareAsync(IChannel channel, CancellationToken ct)
    {
        await channel.ExchangeDeclareAsync(DeadExchange, ExchangeType.Fanout, durable: true, autoDelete: false, cancellationToken: ct);
        await channel.QueueDeclareAsync(Dead, durable: true, exclusive: false, autoDelete: false, cancellationToken: ct);
        await channel.QueueBindAsync(Dead, DeadExchange, "", cancellationToken: ct);

        await channel.ExchangeDeclareAsync(Exchange, ExchangeType.Direct, durable: true, autoDelete: false, cancellationToken: ct);
        await channel.QueueDeclareAsync(Readings, durable: true, exclusive: false, autoDelete: false, new Dictionary<string, object?>
        {
            ["x-queue-type"] = "quorum",
            // Alert streaks need event order, so one worker reads at a time. Others stand by and take over.
            ["x-single-active-consumer"] = true,
            // A reading that keeps crashing the worker is set aside after this many deliveries.
            ["x-delivery-limit"] = 5,
            ["x-dead-letter-exchange"] = DeadExchange,
            ["x-dead-letter-strategy"] = "at-least-once",
            // When full, refuse new readings. The collector then keeps them, so nothing is dropped silently.
            ["x-max-length"] = 500_000,
            ["x-overflow"] = "reject-publish",
        }, cancellationToken: ct);
        await channel.QueueBindAsync(Readings, Exchange, "reading", cancellationToken: ct);

        await channel.ExchangeDeclareAsync(Live, ExchangeType.Fanout, durable: true, autoDelete: false, cancellationToken: ct);
    }
}

/// <summary>
/// One shared connection, opened on first use and opened again after a failure. The client's own automatic
/// recovery is off: each user of the connection has a simple retry loop instead, so there is one way to recover.
/// </summary>
public class RabbitConnection(RabbitSettings settings, RabbitTopology topology, ILogger<RabbitConnection> log) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IConnection? _connection;
    private bool? _wasUp;

    public bool IsOpen => _connection?.IsOpen == true;

    public async Task<IChannel> OpenChannelAsync(CreateChannelOptions? options, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!IsOpen) await ConnectAsync(ct);
            return await _connection!.CreateChannelAsync(options, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            if (_wasUp != false) log.LogWarning("RabbitMQ is not available at {Host}:{Port}: {Reason}", settings.Host, settings.Port, e.Message);
            _wasUp = false;
            throw new DeliveryUnavailableException("RabbitMQ is not available.", e);
        }
        finally { _gate.Release(); }
    }

    private async Task ConnectAsync(CancellationToken ct)
    {
        if (_connection is { } old) { _connection = null; await old.DisposeAsync(); }
        var factory = new ConnectionFactory
        {
            HostName = settings.Host!, Port = settings.Port, UserName = settings.User, Password = settings.Password, VirtualHost = settings.VirtualHost,
            AutomaticRecoveryEnabled = false, TopologyRecoveryEnabled = false, RequestedConnectionTimeout = TimeSpan.FromSeconds(5),
            RequestedHeartbeat = TimeSpan.FromSeconds(15), ClientProvidedName = AppDomain.CurrentDomain.FriendlyName,
        };
        var connection = await factory.CreateConnectionAsync(ct);
        try
        {
            await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);
            await topology.DeclareAsync(channel, ct);
        }
        catch { await connection.DisposeAsync(); throw; }
        _connection = connection;
        _wasUp = true;
        log.LogInformation("Connected to RabbitMQ at {Host}:{Port}", settings.Host, settings.Port);
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null) await _connection.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}

public record OutgoingMessage(byte[] Body, BasicProperties Properties);

/// <summary>Publishes with confirms: a call returns only when the broker has taken responsibility for every message.</summary>
public class RabbitPublisher(RabbitConnection connection) : IAsyncDisposable
{
    private const int BatchSize = 100;
    private static readonly TimeSpan ConfirmTimeout = TimeSpan.FromSeconds(10);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IChannel? _channel;

    /// <param name="mustRoute">Fail when no queue receives the message. Off for live updates, which may have no listener.</param>
    public async Task PublishAsync(string exchange, string routingKey, IReadOnlyList<OutgoingMessage> messages, bool mustRoute, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ConfirmTimeout);
        try
        {
            if (_channel is not { IsOpen: true })
            {
                await DropChannelAsync();
                _channel = await connection.OpenChannelAsync(new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), timeout.Token);
            }
            foreach (var batch in messages.Chunk(BatchSize))
            {
                await Task.WhenAll(batch.Select(m => _channel.BasicPublishAsync(exchange, routingKey, mustRoute, m.Properties, m.Body, timeout.Token).AsTask()));
                timeout.CancelAfter(ConfirmTimeout);
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            await DropChannelAsync();
            throw e as DeliveryUnavailableException ?? new DeliveryUnavailableException("RabbitMQ did not confirm the messages.", e);
        }
        finally { _gate.Release(); }
    }

    private async Task DropChannelAsync()
    {
        if (_channel is not { } old) return;
        _channel = null;
        try { await old.DisposeAsync(); } catch (Exception e) when (e is IOException or SocketException or RabbitMQ.Client.Exceptions.RabbitMQClientException or ObjectDisposedException) { }
    }

    public async ValueTask DisposeAsync() { await DropChannelAsync(); GC.SuppressFinalize(this); }
}

/// <summary>Sends readings to the durable queue that the worker reads.</summary>
public class RabbitReadingSink(RabbitPublisher publisher, RabbitTopology topology) : IReadingSink
{
    public Task SendAsync(IReadOnlyList<Reading> readings, CancellationToken ct) =>
        publisher.PublishAsync(topology.Exchange, "reading", readings.Select(ToMessage).ToList(), mustRoute: true, ct);

    public static OutgoingMessage ToMessage(Reading r) => new(JsonSerializer.SerializeToUtf8Bytes(r, RabbitTopology.Json), new BasicProperties
        { Persistent = true, ContentType = "application/json", Type = RabbitTopology.ReadingType, MessageId = r.EventId.ToString() });
}

/// <summary>Sends live updates to every API instance. Each one forwards them to its own browsers.</summary>
public class RabbitLiveNotifier(RabbitPublisher publisher, RabbitTopology topology) : ILiveNotifier
{
    public Task SendAsync(LiveEvent change, CancellationToken ct) => publisher.PublishAsync(topology.Live, "",
        [new(JsonSerializer.SerializeToUtf8Bytes(change, RabbitTopology.Json), new BasicProperties { ContentType = "application/json", Type = RabbitTopology.LiveType })], mustRoute: false, ct);
}
