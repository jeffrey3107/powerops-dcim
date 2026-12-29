using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PowerOps.Application;
using PowerOps.Domain;
using PowerOps.Infrastructure;
using PowerOps.Infrastructure.Messaging;
using RabbitMQ.Client;
using static PowerOps.IntegrationTests.AppFixture;
using static PowerOps.IntegrationTests.BrokerFixture;

namespace PowerOps.IntegrationTests;

/// <summary>A real RabbitMQ and SQL Server, with outages acted out by a proxy in front of the broker.</summary>
[Collection("broker")]
public class BrokerTests(BrokerFixture app) : IDisposable
{
    /// <summary>A failed test must not leave the broker cut off for the next one.</summary>
    public void Dispose() => app.Proxy.Restore();

    private async Task<int> StoredAsync(Sensor sensor)
    {
        await using var db = app.NewDb();
        return await db.TelemetrySamples.CountAsync(s => s.SensorId == sensor.Id);
    }

    private Task QueueEmptyAsync() => EventuallyAsync(async () => await app.Pipeline.StatusAsync(default) is { BrokerUp: true, Waiting: 0 }, "queue empty");

    [Fact]
    public async Task Repeated_outages_lose_nothing_and_repeat_nothing()
    {
        const int rounds = 60, perRound = 10;
        var sensor = await app.NewSensorAsync();
        var collector = app.NewCollector();
        using var worker = await app.StartWorkerAsync();
        var start = DateTime.UtcNow.AddHours(-1);

        var outages = Task.Run(async () =>
        {
            for (var i = 0; i < 4; i++)
            {
                await Task.Delay(400);
                app.Proxy.Cut();
                await Task.Delay(300);
                app.Proxy.Restore();
            }
        });
        for (var r = 0; r < rounds; r++)
        {
            collector.Enqueue([.. Enumerable.Range(0, perRound).Select(i => Read(sensor, 40, start.AddSeconds(r * perRound + i)))]);
            await collector.DeliverAsync(default);
            await Task.Delay(40);
        }
        await outages;
        await EventuallyAsync(async () => { await collector.DeliverAsync(default); return await StoredAsync(sensor) == rounds * perRound; }, "every reading stored");
        await QueueEmptyAsync();

        await using var db = app.NewDb();
        // Event ids are unique in the table, so an equal count means each was stored exactly once.
        Assert.Equal(rounds * perRound, await StoredAsync(sensor));
        var alert = await db.Alerts.SingleAsync(a => a.SensorId == sensor.Id);
        Assert.Equal(1, await db.Outbox.CountAsync(m => m.Resource == $"alert/{alert.Id}" && m.EventType == "alert.opened"));
        Assert.Equal(start.AddSeconds(rounds * perRound - 1), (await db.LatestMeasurements.SingleAsync(l => l.SensorId == sensor.Id)).ObservedAtUtc, TimeSpan.FromMilliseconds(1));
        await worker.StopAsync();
    }

    [Fact]
    public async Task The_same_message_delivered_many_times_counts_once()
    {
        var sensor = await app.NewSensorAsync();
        using var worker = await app.StartWorkerAsync();
        var reading = Read(sensor, 40, DateTime.UtcNow.AddMinutes(-5));
        await app.Sink.SendAsync([.. Enumerable.Repeat(reading, 20)], default);
        await EventuallyAsync(async () => await StoredAsync(sensor) == 1, "reading stored");
        await QueueEmptyAsync();
        await worker.StopAsync();

        await using var db = app.NewDb();
        Assert.Equal(1, (await db.SensorRuleStates.SingleAsync(s => s.SensorId == sensor.Id)).BreachCount);
    }

    [Fact]
    public async Task Readings_sent_while_no_worker_runs_wait_and_a_standby_worker_takes_over()
    {
        var sensor = await app.NewSensorAsync();
        var start = DateTime.UtcNow.AddHours(-1);
        Task Send(int from, int count) => app.Sink.SendAsync([.. Enumerable.Range(from, count).Select(i => Read(sensor, 24, start.AddSeconds(i)))], default);

        await Send(0, 200);
        Assert.Equal(0, await StoredAsync(sensor));
        using var first = await app.StartWorkerAsync();
        using var standby = await app.StartWorkerAsync();
        await EventuallyAsync(async () => await StoredAsync(sensor) > 20, "first worker busy");
        await first.StopAsync();
        await Send(200, 50);
        await EventuallyAsync(async () => await StoredAsync(sensor) == 250, "standby finished the rest");
        await standby.StopAsync();
    }

    [Fact]
    public async Task Unusable_messages_are_set_aside_with_a_reason_and_can_be_sent_again()
    {
        using var worker = await app.StartWorkerAsync();
        var publisher = app.Services.GetRequiredService<RabbitPublisher>();
        var topology = app.Services.GetRequiredService<RabbitTopology>();
        var missing = new Sensor { Id = Guid.NewGuid(), SiteId = DemoSeeder.WestId, MetricType = MetricType.InletTemperature, Unit = "°C", DisplayName = $"Late {Guid.NewGuid():N}", ExpectedIntervalSeconds = 60 };
        await publisher.PublishAsync(topology.Exchange, "reading",
        [
            RabbitReadingSink.ToMessage(Read(missing, 24, DateTime.UtcNow.AddMinutes(-1))),
            new("{ not json"u8.ToArray(), new BasicProperties { Type = RabbitTopology.ReadingType }),
            new("{}"u8.ToArray(), new BasicProperties { Type = RabbitTopology.ReadingType }),
            new("{}"u8.ToArray(), new BasicProperties { Type = "reading.v9" }),
        ], true, default);
        await EventuallyAsync(async () => (await app.Pipeline.StatusAsync(default)).DeadLetterCount == 4, "four set aside");
        Assert.Equal(["unknown sensor", "unreadable message", "unreadable message", "unsupported message type"],
            (await app.Pipeline.StatusAsync(default)).DeadLetters.Select(d => d.Reason).Order());

        // Once the cause is fixed, the stored message works without being created again.
        await using (var db = app.NewDb()) { db.Sensors.Add(missing); await db.SaveChangesAsync(); }
        await EventuallyAsync(async () => await app.Pipeline.ReplayAsync(default) == 4, "replay");
        await EventuallyAsync(async () => await StoredAsync(missing) == 1, "replayed reading stored");
        await EventuallyAsync(async () => (await app.Pipeline.StatusAsync(default)).DeadLetterCount == 3, "the other three returned");
        await worker.StopAsync();
    }

    [Fact]
    public async Task An_alert_raised_by_the_worker_reaches_a_browser_even_after_an_outage()
    {
        var seen = new System.Collections.Concurrent.ConcurrentQueue<LiveEvent>();
        await using var hub = new HubConnectionBuilder().WithUrl("http://localhost/hubs/live", o =>
        {
            o.HttpMessageHandlerFactory = _ => app.Server.CreateHandler();
            o.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling;
            o.AccessTokenProvider = () => Task.FromResult<string?>("viewer.west");
        }).Build();
        hub.On<LiveEvent>("changed", seen.Enqueue);
        await hub.StartAsync();
        await EventuallyAsync(() => hub.InvokeAsync<bool>("WatchSite", DemoSeeder.WestId), "live feed up");
        using var worker = await app.StartWorkerAsync();

        app.Proxy.Cut();
        await EventuallyAsync(() => Task.FromResult(seen.Any(e => e.Type == "feed.down")), "browser told to poll");
        // Raised while the broker is away: the outbox has to keep it, longer than its ten attempts would last.
        var sensor = await app.NewSensorAsync();
        for (var i = 0; i < 3; i++) await app.IngestAsync(Read(sensor, 40, DateTime.UtcNow.AddMinutes(-10 + i)));
        await Task.Delay(TimeSpan.FromSeconds(OutboxDispatcher.MaxAttempts + 2));
        Assert.False(await hub.InvokeAsync<bool>("WatchSite", DemoSeeder.WestId));
        app.Proxy.Restore();

        await EventuallyAsync(() => Task.FromResult(seen.Any(e => e.Type == "feed.up")), "browser told to refetch");
        await EventuallyAsync(async () => { await using var db = app.NewDb(); return !await db.Outbox.AnyAsync(m => m.ProcessedUtc == null); }, "outbox sent");
        await worker.StopAsync();
    }
}
