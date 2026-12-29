using Microsoft.EntityFrameworkCore;
using PowerOps.Domain;

namespace PowerOps.Application;

public record SitePowerModel(PowerTopology Topology, IReadOnlyList<PowerNode> Nodes, IReadOnlyList<PowerConnection> Connections, IReadOnlyDictionary<Guid, decimal> RackKw);

/// <summary>Loads the power path and the design load of every rack in a site, counting live reservations.</summary>
public class SitePower(IPowerOpsDb db)
{
    public async Task<SitePowerModel> LoadAsync(Guid siteId, DateTime now, CancellationToken ct)
    {
        var nodes = await db.PowerNodes.AsNoTracking().Where(n => n.SiteId == siteId).ToListAsync(ct);
        var links = await db.PowerConnections.AsNoTracking()
            .Where(c => db.PowerNodes.Any(n => n.SiteId == siteId && (n.Id == c.SourceNodeId || n.Id == c.TargetNodeId))).ToListAsync(ct);
        var rackKw = await db.Placements.AsNoTracking()
            .Where(p => p.Rack!.Room!.SiteId == siteId && (p.State == PlacementState.Occupied || p.ReservedUntilUtc > now))
            .GroupBy(p => p.RackId).Select(g => new { g.Key, Kw = g.Sum(p => p.Asset!.RatedPowerKw) }).ToDictionaryAsync(x => x.Key, x => x.Kw, ct);
        return new(new PowerTopology(nodes, links), nodes, links, rackKw);
    }
}

public class CapacityQueries(IPowerOpsDb db, SiteScope scope, SitePower sitePower, TimeProvider clock)
{
    private static readonly string[] NotModelled =
    [
        "Design load counts IT equipment only. Cooling and other site loads are not modelled.",
        "Phase balance, breaker derating and outlet counts are not modelled.",
        "This is a planning aid with synthetic ratings, not an engineering or safety certification.",
    ];

    public async Task<TopologyDto> TopologyAsync(Guid siteId, CancellationToken ct)
    {
        await scope.RequireAsync(siteId, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var model = await sitePower.LoadAsync(siteId, now, ct);
        var loads = PowerTopology.Scenarios.ToDictionary(s => s, s => model.Topology.Loads(s, model.RackKw));
        var racks = await db.Racks.AsNoTracking().Where(r => r.Room!.SiteId == siteId).ToDictionaryAsync(r => r.Id, r => r.Label, ct);
        var meters = await (from s in db.Sensors.AsNoTracking()
                            where s.SiteId == siteId && s.NodeId != null
                            join l in db.LatestMeasurements.AsNoTracking() on s.Id equals l.SensorId into latest
                            from l in latest.DefaultIfEmpty()
                            select new { NodeId = s.NodeId!.Value, s.ExpectedIntervalSeconds, Kw = l == null ? null : (decimal?)l.Value, At = l == null ? null : (DateTime?)l.ObservedAtUtc })
            .ToDictionaryAsync(m => m.NodeId, ct);

        var nodes = model.Nodes.OrderBy(n => n.Kind).ThenBy(n => n.Name).Select(n =>
        {
            decimal? At(PowerScenario s) => loads[s].NodeKw.TryGetValue(n.Id, out var kw) ? kw : null;
            var meter = meters.GetValueOrDefault(n.Id);
            return new TopologyNodeDto(n.Id, n.Name, n.Kind, n.Feed, n.RackId, n.RackId is { } r ? racks.GetValueOrDefault(r) : null, n.RatedCapacityKw,
                At(PowerScenario.Normal), At(PowerScenario.FeedALost), At(PowerScenario.FeedBLost),
                meter is null ? null : new MeterDto(meter.Kw, meter.At, Freshness.IsStale(meter.At, meter.ExpectedIntervalSeconds, now)));
        }).ToList();
        var headroom = racks.OrderBy(r => r.Value).Select(r =>
        {
            var h = model.Topology.HeadroomFor(r.Key, model.RackKw);
            return new RackHeadroomDto(r.Key, r.Value, model.RackKw.GetValueOrDefault(r.Key), h.Kw, h.LimitedBy + PlacementCheck.When(h.Scenario));
        }).ToList();
        return new(nodes, model.Connections.Select(c => new TopologyLinkDto(c.SourceNodeId, c.TargetNodeId, c.Enabled)).ToList(), headroom, NotModelled);
    }

    public async Task<RackDetailDto> RackAsync(Guid rackId, CancellationToken ct)
    {
        var rack = await db.Racks.AsNoTracking().Include(r => r.Room).FirstOrDefaultAsync(r => r.Id == rackId, ct);
        if (rack is null || !await scope.AllowsAsync(rack.Room!.SiteId, ct)) throw new NotFoundException("Rack");
        var now = clock.GetUtcNow().UtcDateTime;
        var held = await db.Placements.AsNoTracking().Include(p => p.Asset)
            .Where(p => p.RackId == rackId && (p.State == PlacementState.Occupied || p.ReservedUntilUtc > now)).OrderBy(p => p.StartU).ToListAsync(ct);
        var notes = await db.Reservations.AsNoTracking().Where(r => r.RackId == rackId && r.Status == ReservationStatus.Active).ToDictionaryAsync(r => r.Id, ct);
        var measured = await (from s in db.Sensors.AsNoTracking()
                              where s.RackId == rackId && s.MetricType == MetricType.RackPower
                              join l in db.LatestMeasurements.AsNoTracking() on s.Id equals l.SensorId
                              select new { l.Value, l.ObservedAtUtc, s.ExpectedIntervalSeconds }).FirstOrDefaultAsync(ct);
        var power = await sitePower.LoadAsync(rack.Room!.SiteId, now, ct);
        var headroom = power.Topology.HeadroomFor(rackId, power.RackKw);

        decimal Kw(PlacementState s) => held.Where(p => p.State == s).Sum(p => p.Asset!.RatedPowerKw);
        int Units(PlacementState s) => held.Where(p => p.State == s).Sum(p => p.HeightU);
        var (used, booked) = (Units(PlacementState.Occupied), Units(PlacementState.Reserved));
        return new(rack.Id, rack.Label, rack.Room.Name, held.Select(p =>
            {
                var note = notes.GetValueOrDefault(p.Id);
                return new PlacementDto(p.Id, p.Asset!.Name, p.Asset.Type, p.StartU, p.HeightU, p.State, p.Asset.RatedPowerKw, p.ReservedUntilUtc, note?.RequestedBy, note?.Reason);
            }).ToList(),
            new(rack.UsableHeightU, used, booked, rack.UsableHeightU - used - booked,
                RackSpace.LargestFreeBlock(rack.UsableHeightU, held.Select(p => (p.StartU, p.HeightU))),
                Kw(PlacementState.Occupied), Kw(PlacementState.Reserved),
                new(measured?.Value, measured?.ObservedAtUtc, Freshness.IsStale(measured?.ObservedAtUtc, measured?.ExpectedIntervalSeconds ?? 60, now)),
                headroom.Kw, headroom.LimitedBy + PlacementCheck.When(headroom.Scenario),
                rack.RatedCoolingKw - held.Sum(p => p.Asset!.RatedPowerKw), held.Sum(p => p.Asset!.WeightKg), rack.MaximumWeightKg, NotModelled));
    }
}

public class AuditQueries(IPowerOpsDb db, SiteScope scope)
{
    public async Task<Page<AuditDto>> ListAsync(Guid siteId, string? action, int page, int pageSize, CancellationToken ct)
    {
        Paging.Validate(page, pageSize);
        if (action?.Length > 100) throw new InvalidRequestException("action", "Keep the action to 100 characters or fewer.");
        await scope.RequireAsync(siteId, ct);
        var query = db.AuditRecords.AsNoTracking().Where(a => a.SiteId == siteId);
        // A prefix, so "reservation" finds every reservation action.
        if (!string.IsNullOrWhiteSpace(action)) query = query.Where(a => a.Action.StartsWith(action.Trim()));
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(a => a.TimestampUtc).ThenByDescending(a => a.Id).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(a => new AuditDto(a.Id, a.TimestampUtc, a.Actor, a.Action, a.Resource, a.Details, a.CorrelationId)).ToListAsync(ct);
        return new(items, total, page, pageSize);
    }
}
