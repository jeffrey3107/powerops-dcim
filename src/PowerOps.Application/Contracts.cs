using PowerOps.Domain;

namespace PowerOps.Application;

public record Page<T>(IReadOnlyList<T> Items, int Total, int PageNumber, int PageSize);
public record CursorPage<T>(IReadOnlyList<T> Items, string? NextCursor);

public record SiteDto(Guid Id, string Name, string Region, string Timezone);

public record MeterDto(decimal? Kw, DateTime? ObservedAtUtc, bool IsStale);
public record EnergyDto(DateTime FromUtc, DateTime ToUtc, decimal? FacilityKwh, decimal? ItKwh, decimal? Pue, decimal CoverageRatio, bool IsComplete);
public record CapacityDto(decimal AllocatedKw, decimal UsableKw, decimal HeadroomKw, string Basis);
public record AlertCountsDto(int Open, int Acknowledged);
public record FreshnessDto(int Sensors, int Stale);
public record OverviewDto(SiteDto Site, DateTime AsOfUtc, MeterDto FacilityPower, MeterDto ItPower,
    EnergyDto Energy, CapacityDto Capacity, AlertCountsDto Alerts, FreshnessDto Freshness);

public record EnergyPointDto(DateTime AtUtc, decimal? FacilityKw, decimal? ItKw);
public record EnergySeriesDto(EnergyDto Summary, int ResolutionSeconds, IReadOnlyList<EnergyPointDto> Points);

public record RackDto(Guid Id, string Label, string Room, int UsableHeightU, int OccupiedU, int ReservedU,
    int FreeU, int LargestFreeBlockU, decimal AllocatedKw, decimal? MeasuredKw, bool MeasuredIsStale, decimal? FeedCapacityKw);

public record AssetDto(Guid Id, string ExternalId, string Name, AssetType Type, string Manufacturer, string Model,
    AssetStatus Status, LifecycleState LifecycleState, decimal RatedPowerKw, string? Rack, int? StartU, int? HeightU);

public record SensorDto(Guid Id, string DisplayName, MetricType MetricType, string Unit, decimal? Value,
    DateTime? ObservedAtUtc, bool IsStale, decimal? Threshold, SimulationMode SimulationMode, DeviceProtocol Protocol);
public record TelemetryPointDto(DateTime AtUtc, decimal Average, decimal Minimum, decimal Maximum);
public record TelemetrySeriesDto(Guid SensorId, string DisplayName, string Unit, int ResolutionSeconds,
    decimal? Threshold, decimal? ResetThreshold, IReadOnlyList<TelemetryPointDto> Points);

public record AlertDto(Guid Id, Guid SiteId, Guid SensorId, string Summary, AlertSeverity Severity, AlertStatus Status,
    DateTime FirstSeenUtc, DateTime LastSeenUtc, decimal LastValue, string Unit, TicketDto? Ticket);
public record TicketDto(string? Number, TicketState State, int FailedAttempts, string? LastError);
public record AlertEventDto(string Transition, DateTime TimestampUtc, string Actor, string? Reason);

public record ReserveRequest(string? Name, AssetType Type, int StartU, int HeightU, decimal RatedPowerKw, decimal WeightKg, int HoldDays, string? Reason);
public record ReservationDto(Guid Id, Guid RackId, string AssetName, int StartU, int HeightU, decimal RatedPowerKw, string Reason,
    string RequestedBy, DateTime CreatedUtc, DateTime ExpiresUtc, ReservationStatus Status)
{
    public static ReservationDto From(RackReservation r) => new(r.Id, r.RackId, r.Asset!.Name, r.StartU, r.HeightU, r.Asset.RatedPowerKw, r.Reason,
        r.RequestedBy, r.CreatedUtc, r.ExpiresUtc, r.Status);
}
public record PlacementDto(Guid Id, string AssetName, AssetType Type, int StartU, int HeightU, PlacementState State, decimal RatedPowerKw,
    DateTime? ReservedUntilUtc, string? ReservedBy, string? Reason);
/// <param name="PowerHeadroomKw">What the rack can still add without overloading any node on its path, including after losing one feed.</param>
public record RackCapacityDto(int UsableHeightU, int OccupiedU, int ReservedU, int FreeU, int LargestFreeBlockU, decimal OccupiedKw, decimal ReservedKw,
    MeterDto Measured, decimal PowerHeadroomKw, string PowerLimitedBy, decimal CoolingHeadroomKw, decimal WeightKg, decimal MaximumWeightKg, IReadOnlyList<string> NotModelled);
public record RackDetailDto(Guid Id, string Label, string Room, IReadOnlyList<PlacementDto> Placements, RackCapacityDto Capacity);

/// <summary>Loads are design loads. A null load means the node has no supply in that scenario.</summary>
public record TopologyNodeDto(Guid Id, string Name, PowerNodeKind Kind, PowerFeed Feed, Guid? RackId, string? Rack, decimal RatedCapacityKw,
    decimal? NormalKw, decimal? FeedALostKw, decimal? FeedBLostKw, MeterDto? Measured);
public record TopologyLinkDto(Guid SourceId, Guid TargetId, bool Enabled);
public record RackHeadroomDto(Guid RackId, string Rack, decimal DesignKw, decimal HeadroomKw, string LimitedBy);
public record TopologyDto(IReadOnlyList<TopologyNodeDto> Nodes, IReadOnlyList<TopologyLinkDto> Links, IReadOnlyList<RackHeadroomDto> Racks, IReadOnlyList<string> NotModelled);

public record AuditDto(long Id, DateTime TimestampUtc, string Actor, string Action, string Resource, string? Details, string CorrelationId);

public record Reading(Guid EventId, Guid SensorId, MetricType MetricType, string Unit, DateTime ObservedAtUtc,
    decimal Value, SampleQuality Quality = SampleQuality.Good);
public enum IngestOutcome { Accepted, Duplicate, AcceptedLate, Rejected }
public record IngestResult(IngestOutcome Outcome, string? Reason = null, Guid? SiteId = null);
