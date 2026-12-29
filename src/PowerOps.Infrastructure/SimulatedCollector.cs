using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PowerOps.Application;

namespace PowerOps.Infrastructure;

/// <summary>Process-wide pause switch for the demo.</summary>
public class SimulatorControl
{
    private volatile bool _paused;
    public bool Paused { get => _paused; set => _paused = value; }
}

/// <summary>Plays the part of a site collector: every few seconds it reads each fake sensor and ingests the result.</summary>
public class SimulatedCollector(IServiceScopeFactory scopes, SimulatorControl control, ILiveNotifier notifier, TimeProvider clock, ILogger<SimulatedCollector> log) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        while (await timer.WaitForNextTickAsync(stop))
        {
            if (control.Paused) continue;
            try { await TickAsync(stop); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // A failed round is skipped. The next one starts from the database again.
                log.LogError(e, "Simulated collection round failed");
            }
        }
    }

    private async Task TickAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        now = new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        await using var listScope = scopes.CreateAsyncScope();
        var db = listScope.ServiceProvider.GetRequiredService<IPowerOpsDb>();
        var sensors = await db.Sensors.AsNoTracking().ToListAsync(ct);
        var rules = await db.AlertRules.AsNoTracking().Where(r => r.Enabled).ToListAsync(ct);

        foreach (var sensor in sensors)
        {
            var rule = rules.FirstOrDefault(r => r.SiteId == sensor.SiteId && r.MetricType == sensor.MetricType);
            if (SimulatedSignal.ReadingAt(sensor, rule, now) is not { } reading) continue;
            // A fresh scope per reading keeps one failure or stale entity from affecting the next.
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<TelemetryIngestion>().IngestAsync(reading, ct);
        }
        // One message per site and round, not one per reading. It skips the outbox because the next round replaces it.
        foreach (var siteId in sensors.Select(s => s.SiteId).Distinct())
            await notifier.SendAsync(new("telemetry.updated", siteId, $"site/{siteId}", now), ct);
    }
}
