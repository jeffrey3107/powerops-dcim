using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PowerOps.Domain;

namespace PowerOps.Application;

/// <summary>
/// The only way a reading enters the system. One transaction stores the sample, moves the latest
/// value forward and updates alert state, so none of them can be saved without the others.
/// </summary>
public class TelemetryIngestion(IPowerOpsDb db, TimeProvider clock, ILogger<TelemetryIngestion> log)
{
    private static readonly TimeSpan MaxFutureSkew = TimeSpan.FromMinutes(5);
    private const decimal MaxMagnitude = 1_000_000m;

    public async Task<IngestResult> IngestAsync(Reading reading, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(ct);

        var now = clock.GetUtcNow().UtcDateTime;
        var sensor = await db.LockSensorAsync(reading.SensorId, ct);
        if (Validate(reading, sensor, now) is { } reason)
        {
            log.LogWarning("Rejected reading {EventId} for sensor {SensorId}: {Reason}", reading.EventId, reading.SensorId, reason);
            return new(IngestOutcome.Rejected, reason);
        }

        // Safe to check then insert: the sensor lock serialises readings for this sensor,
        // and the primary key on EventId still protects against anything unexpected.
        if (await db.TelemetrySamples.AnyAsync(s => s.EventId == reading.EventId, ct))
            return new(IngestOutcome.Duplicate, SiteId: sensor!.SiteId);

        db.TelemetrySamples.Add(new TelemetrySample
        {
            EventId = reading.EventId, SensorId = reading.SensorId, ObservedAtUtc = reading.ObservedAtUtc,
            ReceivedAtUtc = now, Value = reading.Value, Quality = reading.Quality,
        });

        var isNewest = await MoveLatestForwardAsync(reading, now, ct);
        // Alert streaks are evaluated in event-time order. A late reading is kept for
        // history but must not open or recover an alert based on the past.
        if (isNewest) await EvaluateRulesAsync(sensor!, reading, ct);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(isNewest ? IngestOutcome.Accepted : IngestOutcome.AcceptedLate, SiteId: sensor!.SiteId);
    }

    private static string? Validate(Reading r, Sensor? sensor, DateTime now)
    {
        if (sensor is null) return "unknown sensor";
        if (r.EventId == Guid.Empty) return "missing event id";
        if (r.MetricType != sensor.MetricType) return "metric type does not match the sensor";
        if (r.Unit != sensor.Unit) return $"expected unit {sensor.Unit}";
        if (r.ObservedAtUtc.Kind != DateTimeKind.Utc) return "timestamp must be UTC";
        if (r.ObservedAtUtc > now + MaxFutureSkew) return "timestamp is in the future";
        if (Math.Abs(r.Value) > MaxMagnitude) return "value out of range";
        if (sensor.Unit == "kW" && r.Value < 0) return "power cannot be negative";
        return null;
    }

    private async Task<bool> MoveLatestForwardAsync(Reading r, DateTime now, CancellationToken ct)
    {
        var latest = await db.LatestMeasurements.FirstOrDefaultAsync(l => l.SensorId == r.SensorId, ct);
        if (latest is null)
            db.LatestMeasurements.Add(latest = new LatestMeasurement { SensorId = r.SensorId });
        else if (!latest.IsSupersededBy(r.ObservedAtUtc, r.EventId))
            return false;

        latest.EventId = r.EventId;
        latest.ObservedAtUtc = r.ObservedAtUtc;
        latest.ReceivedAtUtc = now;
        latest.Value = r.Value;
        latest.Quality = r.Quality;
        return true;
    }

    private async Task EvaluateRulesAsync(Sensor sensor, Reading r, CancellationToken ct)
    {
        var rules = await db.AlertRules.AsNoTracking()
            .Where(x => x.SiteId == sensor.SiteId && x.MetricType == sensor.MetricType && x.Enabled).ToListAsync(ct);

        foreach (var rule in rules)
        {
            var state = await db.SensorRuleStates.FirstOrDefaultAsync(s => s.SensorId == sensor.Id && s.RuleId == rule.Id, ct);
            if (state is null)
                db.SensorRuleStates.Add(state = new SensorRuleState { SensorId = sensor.Id, RuleId = rule.Id });

            var fingerprint = Alert.FingerprintFor(sensor.Id, rule.Id);
            var active = await db.Alerts.FirstOrDefaultAsync(a => a.Fingerprint == fingerprint && a.Status != AlertStatus.Recovered, ct);

            switch (state.Apply(rule, r.Value, active is not null))
            {
                case AlertDecision.Open:
                    var opened = Alert.Open(sensor, rule, r.Value, r.ObservedAtUtc);
                    db.Alerts.Add(opened);
                    db.Tickets.Add(new Ticket { AlertId = opened.Id, NextAttemptUtc = clock.GetUtcNow().UtcDateTime });
                    Notify("alert.opened", opened);
                    log.LogWarning("Alert opened for {Sensor} at {Value} {Unit}", sensor.DisplayName, r.Value, sensor.Unit);
                    break;
                case AlertDecision.StillBreaching:
                    active!.ObserveBreach(r.Value, r.ObservedAtUtc);
                    break;
                case AlertDecision.Recover:
                    active!.Recover(r.Value, sensor.Unit, r.ObservedAtUtc);
                    // The alert is already tracked, so new events must be added explicitly.
                    db.AlertEvents.AddRange(active.Events);
                    var now = clock.GetUtcNow().UtcDateTime;
                    await db.Tickets.Where(t => t.AlertId == active.Id)
                        .ExecuteUpdateAsync(s => s.SetProperty(t => t.State, TicketState.ToClose).SetProperty(t => t.NextAttemptUtc, now), ct);
                    Notify("alert.recovered", active);
                    log.LogInformation("Alert recovered for {Sensor}", sensor.DisplayName);
                    break;
            }
        }
    }

    private void Notify(string type, Alert alert) => db.Outbox.Add(new OutboxMessage
        { SiteId = alert.SiteId, EventType = type, Resource = $"alert/{alert.Id}", CreatedUtc = clock.GetUtcNow().UtcDateTime });
}
