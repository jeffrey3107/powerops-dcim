using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using PowerOps.Application;
using PowerOps.Domain;
using PowerOps.Infrastructure;
using static PowerOps.IntegrationTests.AppFixture;

namespace PowerOps.IntegrationTests;

[Collection("capacity")]
public class LiveTests(AppFixture app)
{
    private async Task<(HubConnection Hub, BlockingCollection<LiveEvent> Seen)> ConnectAsync(string user)
    {
        var hub = new HubConnectionBuilder().WithUrl("http://localhost/hubs/live", o =>
        {
            o.HttpMessageHandlerFactory = _ => app.Server.CreateHandler();
            o.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling;
            o.AccessTokenProvider = () => Task.FromResult<string?>(user);
        }).Build();
        var seen = new BlockingCollection<LiveEvent>();
        hub.On<LiveEvent>("changed", seen.Add);
        await hub.StartAsync();
        return (hub, seen);
    }

    [Fact]
    public async Task An_alert_reaches_people_watching_that_site_and_nobody_else()
    {
        var (west, seenWest) = await ConnectAsync("viewer.west");
        var (ottawa, seenOttawa) = await ConnectAsync("operator.ottawa");
        await using var _ = west;
        await using var __ = ottawa;
        await west.InvokeAsync("WatchSite", DemoSeeder.WestId);
        await ottawa.InvokeAsync("WatchSite", DemoSeeder.OttawaId);
        await Assert.ThrowsAsync<HubException>(() => ottawa.InvokeAsync("WatchSite", DemoSeeder.WestId));

        var sensor = await app.NewSensorAsync();
        for (var i = 0; i < 3; i++) await app.IngestAsync(Read(sensor, 40, DateTime.UtcNow.AddMinutes(-10 + i)));
        await using var db = app.NewDb();
        var alert = await db.Alerts.SingleAsync(a => a.SensorId == sensor.Id);

        LiveEvent? got = null;
        while (seenWest.TryTake(out var e, TimeSpan.FromSeconds(10)) && (got = e).Resource != $"alert/{alert.Id}") { }
        Assert.Equal(("alert.opened", $"alert/{alert.Id}", DemoSeeder.WestId), (got?.Type, got?.Resource, got!.SiteId));
        Assert.DoesNotContain(seenOttawa, e => e.SiteId == DemoSeeder.WestId);
    }

    [Fact]
    public async Task The_hub_refuses_unknown_and_anonymous_callers()
    {
        await Assert.ThrowsAsync<HttpRequestException>(() => ConnectAsync("nobody"));
        await Assert.ThrowsAsync<HttpRequestException>(() => ConnectAsync(""));
        // The query token is for the hub only. It must not sign anyone in to the API.
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await app.As(null).GetAsync("/api/v1/sites?access_token=admin")).StatusCode);
    }

    private class Flaky(int failures) : ILiveNotifier
    {
        public readonly ConcurrentQueue<LiveEvent> Sent = new();
        private int _left = failures;
        public Task SendAsync(LiveEvent change, CancellationToken ct)
        {
            if (Interlocked.Decrement(ref _left) >= 0) throw new InvalidOperationException("The hub is down.");
            Sent.Enqueue(change);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task A_message_that_fails_to_send_is_kept_and_sent_later()
    {
        // A database of its own, with no dispatcher running except the one under test.
        await using var other = new AppFixture();
        await ((IAsyncLifetime)other).InitializeAsync();
        await using (var db = other.NewDb())
        {
            db.Outbox.Add(new OutboxMessage { SiteId = DemoSeeder.WestId, EventType = "test", Resource = "x/1", CreatedUtc = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        var services = new ServiceCollection().AddDbContext<PowerOpsDb>(o => o.UseSqlServer(other.NewDb().Database.GetConnectionString()));
        await using var provider = services.BuildServiceProvider();
        var notifier = new Flaky(1);
        var dispatcher = new OutboxDispatcher(provider.GetRequiredService<IServiceScopeFactory>(), notifier, TimeProvider.System, NullLogger<OutboxDispatcher>.Instance);

        Assert.Equal(0, await dispatcher.DispatchBatchAsync(default));
        Assert.Equal(1, await dispatcher.DispatchBatchAsync(default));
        Assert.Equal(0, await dispatcher.DispatchBatchAsync(default));
        Assert.Equal("x/1", Assert.Single(notifier.Sent).Resource);
        await using (var db = other.NewDb()) Assert.Equal(2, (await db.Outbox.SingleAsync()).Attempts);
        await ((IAsyncLifetime)other).DisposeAsync();
    }
}
