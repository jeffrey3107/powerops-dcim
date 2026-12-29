using System.Buffers.Binary;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using PowerOps.Domain;

namespace PowerOps.Application;

/// <summary>
/// Deterministic fake telemetry. The value and event id depend only on the sensor and the time,
/// so generating the same reading twice gives the same event, and rack readings add up to the IT meter.
/// </summary>
public static class SimulatedSignal
{
    public static Reading? ReadingAt(Sensor s, AlertRule? rule, DateTime atUtc)
    {
        var since = s.SimulationModeSinceUtc;
        var mode = since is not null && atUtc >= since ? s.SimulationMode : SimulationMode.Normal;
        if (mode == SimulationMode.Suppressed) return null;
        var value = mode == SimulationMode.Breach && rule is not null
            ? rule.Threshold * 1.08m + (decimal)Jitter(s.Id, atUtc) * 0.3m
            : Normal(s, atUtc);
        return new Reading(EventIdFor(s.Id, atUtc), s.Id, s.MetricType, s.Unit, atUtc, Math.Round(value, 3));
    }

    public static Guid EventIdFor(Guid sensorId, DateTime atUtc)
    {
        Span<byte> input = stackalloc byte[24];
        sensorId.TryWriteBytes(input);
        BinaryPrimitives.WriteInt64LittleEndian(input[16..], atUtc.Ticks);
        return new Guid(SHA256.HashData(input).AsSpan(0, 16));
    }

    private static decimal Normal(Sensor s, DateTime t)
    {
        var hours = t.TimeOfDay.TotalHours;
        if (s.MetricType == MetricType.InletTemperature)
            return s.NominalValue + (decimal)(0.8 * Math.Sin(hours * Math.PI / 6) + 0.2 * Jitter(s.Id, t));
        // Every power sensor shares this load curve, which keeps parent and child readings consistent.
        var load = 1 + 0.06 * Math.Sin((hours - 9) * Math.PI / 12) + 0.02 * Math.Sin(hours * 5);
        // Cooling overhead drifts around the design ratio, so PUE moves a little around 1.50.
        var overhead = s.MetricType == MetricType.FacilityPower ? 1 + 0.012 * Math.Sin(hours * 2.2) : 1;
        return s.NominalValue * (decimal)(load * overhead);
    }

    private static double Jitter(Guid id, DateTime t)
    {
        var bytes = EventIdFor(id, t).ToByteArray();
        return BinaryPrimitives.ReadUInt16LittleEndian(bytes) / 32767.5 - 1;
    }
}

public enum Scenario { Breach, Recover, Stale, Replay }
public record ScenarioResult(string Message, IngestOutcome? Outcome);

/// <summary>Demo-only controls. They change how the simulator behaves and never touch a device.</summary>
public class ScenarioService(IPowerOpsDb db, SiteScope scope, ICurrentUser user, TelemetryIngestion ingestion, TimeProvider clock)
{
    public async Task<ScenarioResult> RunAsync(Guid sensorId, Scenario scenario, CancellationToken ct)
    {
        var sensor = await db.Sensors.FirstOrDefaultAsync(s => s.Id == sensorId, ct);
        if (sensor is null || !await scope.AllowsAsync(sensor.SiteId, ct)) throw new NotFoundException("Sensor");
        var now = clock.GetUtcNow().UtcDateTime;

        if (scenario == Scenario.Breach && !await db.AlertRules.AnyAsync(r => r.SiteId == sensor.SiteId && r.MetricType == sensor.MetricType && r.Enabled, ct))
            throw new ConflictException("This sensor has no alert rule, so there is no threshold to breach.");

        db.AuditRecords.Add(new AuditRecord
        {
            TenantId = user.TenantId, SiteId = sensor.SiteId, Actor = user.Name, Action = $"demo.{scenario.ToString().ToLowerInvariant()}",
            Resource = $"sensor/{sensor.Id}", TimestampUtc = now, CorrelationId = user.CorrelationId,
        });

        if (scenario == Scenario.Replay)
        {
            var last = await db.TelemetrySamples.AsNoTracking().Where(s => s.SensorId == sensorId).OrderByDescending(s => s.ObservedAtUtc).FirstOrDefaultAsync(ct)
                ?? throw new ConflictException("This sensor has no reading to replay.");
            await db.SaveChangesAsync(ct);
            var result = await ingestion.IngestAsync(new Reading(last.EventId, sensor.Id, sensor.MetricType, sensor.Unit, last.ObservedAtUtc, last.Value), ct);
            return new($"Sent event {last.EventId} again. Outcome: {result.Outcome}.", result.Outcome);
        }

        (sensor.SimulationMode, var message) = scenario switch
        {
            Scenario.Breach => (SimulationMode.Breach, $"{sensor.DisplayName} now reads above its threshold."),
            Scenario.Stale => (SimulationMode.Suppressed, $"{sensor.DisplayName} has stopped reporting."),
            _ => (SimulationMode.Normal, $"{sensor.DisplayName} is back to normal readings."),
        };
        sensor.SimulationModeSinceUtc = now;
        await db.SaveChangesAsync(ct);
        return new(message, null);
    }
}
