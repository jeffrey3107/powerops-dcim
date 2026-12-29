namespace PowerOps.Domain;

public enum ReservationStatus { Active, Cancelled, Expired }

/// <summary>
/// The lasting record of who asked for space and why. The space itself is held by the Placement with the
/// same id, which is deleted when the reservation ends so that the slot can be used again.
/// </summary>
public class RackReservation
{
    public Guid Id { get; set; }
    public Guid SiteId { get; set; }
    public Guid RackId { get; set; }
    public Guid AssetId { get; set; }
    public Asset? Asset { get; set; }
    public int StartU { get; set; }
    public int HeightU { get; set; }
    public required string Reason { get; set; }
    public required string RequestedBy { get; set; }
    public required string IdempotencyKey { get; set; }
    /// <summary>Hash of the request, to spot a key that is reused for something different.</summary>
    public required string RequestHash { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public ReservationStatus Status { get; private set; }
    public DateTime? ClosedUtc { get; private set; }

    public void Close(ReservationStatus outcome, DateTime atUtc)
    {
        if (Status != ReservationStatus.Active)
            throw new ConflictException($"This reservation is already {Status.ToString().ToLowerInvariant()}.");
        Status = outcome;
        ClosedUtc = atUtc;
    }
}

public record PlannedEquipment(int StartU, int HeightU, decimal Kw, decimal WeightKg);

public static class PlacementCheck
{
    /// <summary>Every reason the equipment cannot go there. Expects only placements that still hold their space, with assets loaded.</summary>
    public static IReadOnlyList<string> Problems(Rack rack, IReadOnlyCollection<Placement> held, PlannedEquipment item, PowerHeadroom power)
    {
        var problems = new List<string>();
        var end = item.StartU + item.HeightU;
        if (item.StartU < 1 || item.HeightU < 1 || end > rack.UsableHeightU + 1)
            problems.Add($"{Range(item.StartU, item.HeightU)} is outside this {rack.UsableHeightU}U rack.");
        // Half-open intervals: equipment ending at U4 leaves U5 free for the next one.
        if (held.OrderBy(p => p.StartU).FirstOrDefault(p => item.StartU < p.StartU + p.HeightU && p.StartU < end) is { } other)
            problems.Add($"{Range(item.StartU, item.HeightU)} overlaps {other.Asset!.Name} at {Range(other.StartU, other.HeightU)}.");

        if (item.Kw > power.Kw)
            problems.Add($"It needs {item.Kw:0.##} kW but the rack can take only {power.Kw:0.##} kW more. The limit is {power.LimitedBy}{When(power.Scenario)}.");

        // Nearly all power a device draws leaves it as heat, so design load stands in for cooling demand.
        var cooling = rack.RatedCoolingKw - held.Sum(p => p.Asset!.RatedPowerKw);
        if (item.Kw > cooling) problems.Add($"It adds {item.Kw:0.##} kW of heat but only {Math.Max(0, cooling):0.##} kW of cooling is left.");
        var weight = rack.MaximumWeightKg - held.Sum(p => p.Asset!.WeightKg);
        if (item.WeightKg > weight) problems.Add($"It weighs {item.WeightKg:0.##} kg but the rack can hold only {Math.Max(0, weight):0.##} kg more.");
        return problems;
    }

    public static string When(PowerScenario scenario) => scenario switch
    {
        PowerScenario.FeedALost => " when feed A is lost", PowerScenario.FeedBLost => " when feed B is lost", _ => " in normal running",
    };

    public static string Range(int startU, int heightU) => heightU == 1 ? $"U{startU}" : $"U{startU} to U{startU + heightU - 1}";
}
