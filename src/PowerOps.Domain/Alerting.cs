namespace PowerOps.Domain;

/// <summary>
/// Opens after ConsecutiveBreach readings at or above Threshold and recovers after
/// ConsecutiveRecovery readings below ResetThreshold. Readings between the two change nothing.
/// </summary>
public class AlertRule
{
    public Guid Id { get; set; }
    public Guid SiteId { get; set; }
    public MetricType MetricType { get; set; }
    public decimal Threshold { get; set; }
    public decimal ResetThreshold { get; set; }
    public int ConsecutiveBreach { get; set; }
    public int ConsecutiveRecovery { get; set; }
    public AlertSeverity Severity { get; set; }
    public bool Enabled { get; set; }
}

public enum AlertDecision { None, Open, StillBreaching, Recover }

/// <summary>Per sensor and rule counters. Persisted, so a restart does not lose a partial streak.</summary>
public class SensorRuleState
{
    public Guid SensorId { get; set; }
    public Guid RuleId { get; set; }
    public int BreachCount { get; set; }
    public int RecoveryCount { get; set; }

    public AlertDecision Apply(AlertRule rule, decimal value, bool hasActiveAlert)
    {
        if (value >= rule.Threshold)
        {
            RecoveryCount = 0;
            BreachCount = Math.Min(BreachCount + 1, rule.ConsecutiveBreach);
            if (hasActiveAlert) return AlertDecision.StillBreaching;
            return BreachCount >= rule.ConsecutiveBreach ? AlertDecision.Open : AlertDecision.None;
        }

        BreachCount = 0;
        if (value >= rule.ResetThreshold)
        {
            // Hysteresis band: neither a breach nor a recovery.
            RecoveryCount = 0;
            return AlertDecision.None;
        }

        if (!hasActiveAlert) return AlertDecision.None;
        RecoveryCount++;
        if (RecoveryCount < rule.ConsecutiveRecovery) return AlertDecision.None;
        RecoveryCount = 0;
        return AlertDecision.Recover;
    }
}

public class Alert
{
    public Guid Id { get; set; }
    public Guid SiteId { get; set; }
    public Guid SensorId { get; set; }
    public Sensor? Sensor { get; set; }
    public Guid RuleId { get; set; }
    public required string Fingerprint { get; set; }
    public required string Summary { get; set; }
    public AlertSeverity Severity { get; set; }
    public AlertStatus Status { get; private set; }
    public DateTime FirstSeenUtc { get; set; }
    public DateTime LastSeenUtc { get; set; }
    public decimal LastValue { get; set; }
    public byte[] RowVersion { get; set; } = [];
    public List<AlertEvent> Events { get; set; } = [];

    public static string FingerprintFor(Guid sensorId, Guid ruleId) => $"{sensorId:N}:{ruleId:N}";

    public static Alert Open(Sensor sensor, AlertRule rule, decimal value, DateTime atUtc)
    {
        var alert = new Alert
        {
            Id = Guid.NewGuid(),
            SiteId = sensor.SiteId,
            SensorId = sensor.Id,
            RuleId = rule.Id,
            Fingerprint = FingerprintFor(sensor.Id, rule.Id),
            Summary = $"{sensor.DisplayName} at or above {rule.Threshold:0.##} {sensor.Unit}",
            Severity = rule.Severity,
            Status = AlertStatus.Open,
            FirstSeenUtc = atUtc,
            LastSeenUtc = atUtc,
            LastValue = value,
        };
        alert.Record("Opened", atUtc, "system", $"{value:0.##} {sensor.Unit} for {rule.ConsecutiveBreach} consecutive readings");
        return alert;
    }

    public void ObserveBreach(decimal value, DateTime atUtc)
    {
        LastValue = value;
        LastSeenUtc = atUtc;
    }

    /// <summary>Acknowledging records ownership. The condition stays active until readings recover.</summary>
    public void Acknowledge(string actor, string? reason, DateTime atUtc)
    {
        if (Status != AlertStatus.Open)
            throw new ConflictException($"Only an open alert can be acknowledged. This one is {Status.ToString().ToLowerInvariant()}.");
        Status = AlertStatus.Acknowledged;
        Record("Acknowledged", atUtc, actor, reason);
    }

    public void Recover(decimal value, string unit, DateTime atUtc)
    {
        if (Status == AlertStatus.Recovered) return;
        Status = AlertStatus.Recovered;
        LastValue = value;
        Record("Recovered", atUtc, "system", $"Back to {value:0.##} {unit}");
    }

    private void Record(string transition, DateTime atUtc, string actor, string? reason) =>
        Events.Add(new AlertEvent { Id = Guid.NewGuid(), AlertId = Id, Transition = transition, TimestampUtc = atUtc, Actor = actor, Reason = reason });
}

public class AlertEvent
{
    public Guid Id { get; set; }
    public Guid AlertId { get; set; }
    public required string Transition { get; set; }
    public DateTime TimestampUtc { get; set; }
    public required string Actor { get; set; }
    public string? Reason { get; set; }
}

public class ConflictException(string message) : Exception(message);
