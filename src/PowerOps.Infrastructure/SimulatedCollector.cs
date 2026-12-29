using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PowerOps.Application;
using PowerOps.Domain;

namespace PowerOps.Infrastructure;

/// <summary>Process-wide pause switch for the demo.</summary>
public class SimulatorControl
{
    private volatile bool _paused;
    public bool Paused { get => _paused; set => _paused = value; }
}

/// <summary>
/// Plays the part of a site collector: every few seconds it reads each fake sensor and hands the readings over.
/// Rounds that cannot be delivered wait in memory and are sent in order later, as a real field collector would do.
/// </summary>
public class SimulatedCollector(IServiceScopeFactory scopes, SimulatorControl control, IEnumerable<IDeviceAdapter> adapters, SimulatedPlant plant, IReadingSink sink, TimeProvider clock, ILogger<SimulatedCollector> log) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    /// <summary>Ten minutes. Bounded, so a long outage loses the oldest rounds instead of using up memory.</summary>
    public const int MaxWaitingRounds = 120;
    private readonly Queue<IReadOnlyList<Reading>> _waiting = new();
    private (List<Sensor> Sensors, List<AlertRule> Rules)? _known;
    private bool _behind;

    // Two loops, so a slow or failed delivery never delays the next collection.
    protected override Task ExecuteAsync(CancellationToken stop) => Task.WhenAll(
        RepeatAsync(Interval, async () => { if (!control.Paused) Enqueue(await CollectAsync(stop)); }, stop),
        RepeatAsync(TimeSpan.FromSeconds(1), () => DeliverAsync(stop), stop));

    private async Task RepeatAsync(TimeSpan interval, Func<Task> work, CancellationToken stop)
    {
        using var timer = new PeriodicTimer(interval, clock);
        while (await timer.WaitForNextTickAsync(stop))
        {
            try { await work(); }
            catch (Exception e) when (!stop.IsCancellationRequested) { log.LogError(e, "Simulated collector step failed"); }
        }
    }

    private async Task<IReadOnlyList<Reading>> CollectAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        now = new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        // Real sensors keep measuring when the database is away, so fall back to the last known list.
        try { _known = await LoadAsync(ct); }
        catch (Exception) when (_known is not null && !ct.IsCancellationRequested) { }
        (var sensors, plant.Rules) = _known!.Value;
        return await ReadAllAsync(adapters, sensors, now, log, ct);
    }

    /// <summary>One failing protocol must not cost the others their readings.</summary>
    public static async Task<IReadOnlyList<Reading>> ReadAllAsync(IEnumerable<IDeviceAdapter> adapters, IReadOnlyList<Sensor> sensors, DateTime atUtc, ILogger log, CancellationToken ct)
    {
        var rounds = await Task.WhenAll(adapters.Select(async adapter =>
        {
            try { return await adapter.ReadAsync(sensors.Where(s => s.Protocol == adapter.Protocol).ToList(), atUtc, ct).WaitAsync(TimeSpan.FromSeconds(3), ct); }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(e, "Reading {Protocol} devices failed", adapter.Protocol);
                return [];
            }
        }));
        return rounds.SelectMany(r => r).ToList();
    }

    private async Task<(List<Sensor>, List<AlertRule>)> LoadAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPowerOpsDb>();
        return (await db.Sensors.AsNoTracking().ToListAsync(timeout.Token), await db.AlertRules.AsNoTracking().Where(r => r.Enabled).ToListAsync(timeout.Token));
    }

    public void Enqueue(IReadOnlyList<Reading> round)
    {
        lock (_waiting)
        {
            if (_waiting.Count == MaxWaitingRounds)
            {
                _waiting.Dequeue();
                log.LogError("Collector buffer is full. Dropped the oldest round");
            }
            _waiting.Enqueue(round);
        }
    }

    public async Task DeliverAsync(CancellationToken ct)
    {
        try
        {
            while (Oldest() is { } round)
            {
                await sink.SendAsync(round, ct);
                // Removed only after delivery, unless a full buffer already dropped it.
                lock (_waiting) if (_waiting.TryPeek(out var head) && ReferenceEquals(head, round)) _waiting.Dequeue();
            }
            if (_behind) log.LogInformation("Collector caught up");
            _behind = false;
        }
        catch (DeliveryUnavailableException e)
        {
            if (!_behind) log.LogWarning("Collector is holding readings until the broker returns: {Reason}", e.Message);
            _behind = true;
        }
    }

    private IReadOnlyList<Reading>? Oldest() { lock (_waiting) return _waiting.TryPeek(out var round) ? round : null; }
}
