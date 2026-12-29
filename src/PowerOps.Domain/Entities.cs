namespace PowerOps.Domain;

public enum AssetType { Server, NetworkSwitch, Storage }
public enum AssetStatus { Healthy, Degraded, Offline }
public enum LifecycleState { Planned, Active, Retired }
public enum PlacementState { Occupied, Reserved }
public enum PowerNodeKind { Utility, Ups, Pdu, Branch, RackFeed }
public enum PowerFeed { Shared, A, B }
public enum MetricType { FacilityPower, ItPower, PduPower, RackPower, InletTemperature }
public enum SampleQuality { Good, Suspect }
public enum AlertSeverity { Warning, Critical }
public enum AlertStatus { Open, Acknowledged, Recovered }

/// <summary>How a device is read. The adapters for all of them are simulated.</summary>
public enum DeviceProtocol { Modbus, Snmp, Bacnet }

/// <summary>How the simulator treats a sensor. Persisted so a scenario survives a restart.</summary>
public enum SimulationMode { Normal, Breach, Suppressed }

public class Tenant
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
}

public class Site
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string Name { get; set; }
    public required string Region { get; set; }
    public required string Timezone { get; set; }
}

public class Room
{
    public Guid Id { get; set; }
    public Guid SiteId { get; set; }
    public Site? Site { get; set; }
    public required string Name { get; set; }
}

public class Rack
{
    public Guid Id { get; set; }
    public Guid RoomId { get; set; }
    public Room? Room { get; set; }
    public required string Label { get; set; }
    public int UsableHeightU { get; set; }
    public decimal RatedCoolingKw { get; set; }
    public decimal MaximumWeightKg { get; set; }
    public byte[] RowVersion { get; set; } = [];
    public List<Placement> Placements { get; set; } = [];
}

public class Asset
{
    public Guid Id { get; set; }
    public Guid SiteId { get; set; }
    public required string ExternalId { get; set; }
    public AssetType Type { get; set; }
    public required string Name { get; set; }
    public required string Manufacturer { get; set; }
    public required string Model { get; set; }
    public AssetStatus Status { get; set; }
    /// <summary>Design load in kW: the power planned for, not the power measured.</summary>
    public decimal RatedPowerKw { get; set; }
    public decimal WeightKg { get; set; }
    public LifecycleState LifecycleState { get; set; }
    public byte[] RowVersion { get; set; } = [];
}

/// <summary>Occupies the half-open, 1-based interval [StartU, StartU + HeightU).</summary>
public class Placement
{
    public Guid Id { get; set; }
    public Guid RackId { get; set; }
    public Rack? Rack { get; set; }
    public Guid AssetId { get; set; }
    public Asset? Asset { get; set; }
    public int StartU { get; set; }
    public int HeightU { get; set; }
    public PlacementState State { get; set; }
    public DateTime? ReservedUntilUtc { get; set; }
}

public class PowerNode
{
    public Guid Id { get; set; }
    public Guid SiteId { get; set; }
    public Guid? RackId { get; set; }
    public PowerNodeKind Kind { get; set; }
    public PowerFeed Feed { get; set; }
    public required string Name { get; set; }
    public decimal RatedCapacityKw { get; set; }
}

public class PowerConnection
{
    public Guid Id { get; set; }
    public Guid SourceNodeId { get; set; }
    public Guid TargetNodeId { get; set; }
    public PowerFeed Feed { get; set; }
    public bool Enabled { get; set; }
}

public class Sensor
{
    public Guid Id { get; set; }
    public Guid SiteId { get; set; }
    public Guid? RackId { get; set; }
    public Guid? NodeId { get; set; }
    public MetricType MetricType { get; set; }
    public DeviceProtocol Protocol { get; set; }
    public required string Unit { get; set; }
    public required string DisplayName { get; set; }
    public int ExpectedIntervalSeconds { get; set; }
    public decimal NominalValue { get; set; }
    public SimulationMode SimulationMode { get; set; }
    public DateTime? SimulationModeSinceUtc { get; set; }
}

public class TelemetrySample
{
    public Guid EventId { get; set; }
    public Guid SensorId { get; set; }
    public DateTime ObservedAtUtc { get; set; }
    public DateTime ReceivedAtUtc { get; set; }
    public decimal Value { get; set; }
    public SampleQuality Quality { get; set; }
}

public class LatestMeasurement
{
    public Guid SensorId { get; set; }
    public Guid EventId { get; set; }
    public DateTime ObservedAtUtc { get; set; }
    public DateTime ReceivedAtUtc { get; set; }
    public decimal Value { get; set; }
    public SampleQuality Quality { get; set; }

    /// <summary>Newer observation wins. Equal timestamps are broken by event id so replays converge.</summary>
    public bool IsSupersededBy(DateTime observedAtUtc, Guid eventId) =>
        observedAtUtc > ObservedAtUtc ||
        (observedAtUtc == ObservedAtUtc && eventId.CompareTo(EventId) > 0);
}

public class AuditRecord
{
    public long Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid SiteId { get; set; }
    public required string Actor { get; set; }
    public required string Action { get; set; }
    public required string Resource { get; set; }
    public DateTime TimestampUtc { get; set; }
    public required string CorrelationId { get; set; }
    public string? Details { get; set; }
}

/// <summary>
/// A notification saved in the same transaction as the change it describes, then sent by a dispatcher.
/// The change and its notification therefore cannot be separated by a crash.
/// </summary>
public class OutboxMessage
{
    public long Id { get; set; }
    public Guid SiteId { get; set; }
    public required string EventType { get; set; }
    public required string Resource { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? ProcessedUtc { get; set; }
    public int Attempts { get; set; }
}
