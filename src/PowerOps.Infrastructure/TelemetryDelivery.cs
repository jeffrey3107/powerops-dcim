using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PowerOps.Application;

namespace PowerOps.Infrastructure;

/// <summary>
/// Tells browsers about new telemetry at most once a second per site, however many readings arrive.
/// It skips the outbox, because the next message replaces a lost one.
/// </summary>
public class TelemetryTicker(ILiveNotifier notifier, TimeProvider clock, ILogger<TelemetryTicker> log) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private readonly ConcurrentDictionary<Guid, bool> _changed = new();

    public void Changed(Guid siteId) => _changed[siteId] = true;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        while (await timer.WaitForNextTickAsync(stop))
            foreach (var siteId in _changed.Keys)
            {
                _changed.TryRemove(siteId, out _);
                try { await notifier.SendAsync(new("telemetry.updated", siteId, $"site/{siteId}", clock.GetUtcNow().UtcDateTime), stop); }
                catch (DeliveryUnavailableException) { _changed[siteId] = true; }
                catch (Exception e) when (!stop.IsCancellationRequested) { log.LogWarning(e, "Could not announce new telemetry"); }
            }
    }
}

/// <summary>Without a broker: ingest in this process.</summary>
public class DirectReadingSink(IServiceScopeFactory scopes, TelemetryTicker ticker) : IReadingSink
{
    public async Task SendAsync(IReadOnlyList<Reading> readings, CancellationToken ct)
    {
        foreach (var reading in readings)
        {
            // A fresh scope per reading keeps one failure or stale entity from affecting the next.
            await using var scope = scopes.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<TelemetryIngestion>().IngestAsync(reading, ct);
            if (result.SiteId is { } site) ticker.Changed(site);
        }
    }
}
