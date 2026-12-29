using Microsoft.EntityFrameworkCore;
using PowerOps.Domain;

namespace PowerOps.Application;

public class PowerQueries(IPowerOpsDb db, SiteScope scope, TimeProvider clock)
{
    private static readonly TimeSpan MaxWindow = TimeSpan.FromHours(24);
    private const int TargetPoints = 120;
    private const int MaxPoints = 1500;

    public async Task<OverviewDto> OverviewAsync(Guid siteId, DateTime? from, DateTime? to, CancellationToken ct)
    {
        var site = await scope.RequireAsync(siteId, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var window = Window(from, to, now);

        var sensors = await SensorsWithLatest(siteId).ToListAsync(ct);
        MeterDto Meter(MetricType type)
        {
            var row = sensors.SingleOrDefault(s => s.Sensor.MetricType == type);
            return new(row?.Latest?.Value, row?.Latest?.ObservedAtUtc, row is null || IsStale(row, now));
        }

        var allocated = await db.Racks.Where(r => r.Room!.SiteId == siteId)
            .SelectMany(r => r.Placements)
            .Where(p => p.State == PlacementState.Occupied || p.ReservedUntilUtc > now)
            .SumAsync(p => (decimal?)p.Asset!.RatedPowerKw, ct) ?? 0m;
        var ups = await db.PowerNodes.AsNoTracking().Where(n => n.SiteId == siteId && n.Kind == PowerNodeKind.Ups).ToListAsync(ct);
        // Either UPS must be able to carry the whole site alone, so the smaller one is the limit.
        var usable = ups.Count == 0 ? 0m : ups.Min(n => n.RatedCapacityKw);

        var counts = await db.Alerts.Where(a => a.SiteId == siteId && a.Status != AlertStatus.Recovered)
            .GroupBy(a => a.Status).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);

        return new OverviewDto(
            new SiteDto(site.Id, site.Name, site.Region, site.Timezone), now,
            Meter(MetricType.FacilityPower), Meter(MetricType.ItPower),
            await EnergyAsync(siteId, window.From, window.To, ct),
            new CapacityDto(allocated, usable, usable - allocated, "Design load against one UPS path, so the site survives losing the other"),
            new AlertCountsDto(counts.GetValueOrDefault(AlertStatus.Open), counts.GetValueOrDefault(AlertStatus.Acknowledged)),
            new FreshnessDto(sensors.Count, sensors.Count(s => IsStale(s, now))));
    }

    public async Task<EnergySeriesDto> EnergySeriesAsync(Guid siteId, DateTime? from, DateTime? to, CancellationToken ct)
    {
        await scope.RequireAsync(siteId, ct);
        var window = Window(from, to, clock.GetUtcNow().UtcDateTime);
        var resolution = Resolution(window, null);
        var meters = await MetersAsync(siteId, ct);
        var facility = await BucketsAsync(meters.Facility?.Id, window, resolution, ct);
        var it = await BucketsAsync(meters.It?.Id, window, resolution, ct);
        // Emit every bucket, so missing data shows as a gap in the chart and is not joined up.
        var buckets = (int)Math.Ceiling((window.To - window.From).TotalSeconds / resolution);
        var points = Enumerable.Range(0, buckets).Select(b => new EnergyPointDto(
            window.From.AddSeconds((double)b * resolution),
            facility.GetValueOrDefault(b)?.Average, it.GetValueOrDefault(b)?.Average)).ToList();
        return new(await EnergyAsync(siteId, window.From, window.To, ct), resolution, points);
    }

    public async Task<IReadOnlyList<SensorDto>> SensorsAsync(Guid siteId, CancellationToken ct)
    {
        await scope.RequireAsync(siteId, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var thresholds = await db.AlertRules.AsNoTracking().Where(r => r.SiteId == siteId && r.Enabled)
            .GroupBy(r => r.MetricType).ToDictionaryAsync(g => g.Key, g => g.Min(r => r.Threshold), ct);
        var rows = await SensorsWithLatest(siteId).ToListAsync(ct);
        return rows.OrderBy(r => r.Sensor.MetricType).ThenBy(r => r.Sensor.DisplayName).Select(r => new SensorDto(
            r.Sensor.Id, r.Sensor.DisplayName, r.Sensor.MetricType, r.Sensor.Unit, r.Latest?.Value, r.Latest?.ObservedAtUtc,
            IsStale(r, now), thresholds.TryGetValue(r.Sensor.MetricType, out var t) ? t : null, r.Sensor.SimulationMode)).ToList();
    }

    public async Task<TelemetrySeriesDto> TelemetryAsync(Guid sensorId, DateTime? from, DateTime? to, int? resolution, CancellationToken ct)
    {
        var sensor = await db.Sensors.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sensorId, ct);
        if (sensor is null || !await scope.AllowsAsync(sensor.SiteId, ct)) throw new NotFoundException("Sensor");
        var window = Window(from, to, clock.GetUtcNow().UtcDateTime);
        var seconds = Resolution(window, resolution);
        var rule = await db.AlertRules.AsNoTracking().Where(r => r.SiteId == sensor.SiteId && r.MetricType == sensor.MetricType && r.Enabled)
            .OrderBy(r => r.Threshold).FirstOrDefaultAsync(ct);
        var buckets = await BucketsAsync(sensorId, window, seconds, ct);
        return new(sensor.Id, sensor.DisplayName, sensor.Unit, seconds, rule?.Threshold, rule?.ResetThreshold,
            buckets.OrderBy(b => b.Key).Select(b => new TelemetryPointDto(
                window.From.AddSeconds((double)b.Key * seconds), b.Value.Average, b.Value.Minimum, b.Value.Maximum)).ToList());
    }

    /// <summary>
    /// Uses only the two designated site meters. PDU and rack readings are the same power
    /// measured further downstream, so adding them would count it twice.
    /// </summary>
    private async Task<EnergyDto> EnergyAsync(Guid siteId, DateTime from, DateTime to, CancellationToken ct)
    {
        var (facility, it) = await MetersAsync(siteId, ct);
        var interval = Math.Max(facility?.ExpectedIntervalSeconds ?? 60, it?.ExpectedIntervalSeconds ?? 60);
        var maxGap = TimeSpan.FromSeconds(interval * Freshness.StaleAfterMissedIntervals);
        var result = EnergyCalculator.Calculate(
            await ReadingsAsync(facility?.Id, from, to, maxGap, ct), await ReadingsAsync(it?.Id, from, to, maxGap, ct), from, to, maxGap);
        return new(from, to, result.FacilityKwh, result.ItKwh, result.Pue, result.CoverageRatio, result.IsComplete);
    }

    private async Task<(Sensor? Facility, Sensor? It)> MetersAsync(Guid siteId, CancellationToken ct)
    {
        var meters = await db.Sensors.AsNoTracking().Where(s => s.SiteId == siteId &&
            (s.MetricType == MetricType.FacilityPower || s.MetricType == MetricType.ItPower)).ToListAsync(ct);
        return (meters.SingleOrDefault(m => m.MetricType == MetricType.FacilityPower), meters.SingleOrDefault(m => m.MetricType == MetricType.ItPower));
    }

    private async Task<List<PowerReading>> ReadingsAsync(Guid? sensorId, DateTime from, DateTime to, TimeSpan margin, CancellationToken ct)
    {
        if (sensorId is null) return [];
        var (start, end) = (from - margin, to + margin);
        return await db.TelemetrySamples.AsNoTracking()
            .Where(s => s.SensorId == sensorId && s.ObservedAtUtc >= start && s.ObservedAtUtc <= end && s.Quality == SampleQuality.Good)
            .OrderBy(s => s.ObservedAtUtc).Select(s => new PowerReading(s.ObservedAtUtc, s.Value)).ToListAsync(ct);
    }

    private record Bucket(int Index, decimal Average, decimal Minimum, decimal Maximum);

    private async Task<Dictionary<int, Bucket>> BucketsAsync(Guid? sensorId, (DateTime From, DateTime To) window, int seconds, CancellationToken ct)
    {
        if (sensorId is null) return [];
        var from = window.From;
        var rows = await db.TelemetrySamples.AsNoTracking()
            .Where(s => s.SensorId == sensorId && s.ObservedAtUtc >= from && s.ObservedAtUtc < window.To && s.Quality == SampleQuality.Good)
            .GroupBy(s => EF.Functions.DateDiffSecond(from, s.ObservedAtUtc) / seconds)
            .Select(g => new { g.Key, Average = g.Average(s => s.Value), Minimum = g.Min(s => s.Value), Maximum = g.Max(s => s.Value) })
            .ToListAsync(ct);
        return rows.ToDictionary(r => r.Key, r => new Bucket(r.Key, Math.Round(r.Average, 3), r.Minimum, r.Maximum));
    }

    private record SensorRow(Sensor Sensor, LatestMeasurement? Latest);

    private IQueryable<SensorRow> SensorsWithLatest(Guid siteId) =>
        from s in db.Sensors.AsNoTracking().Where(s => s.SiteId == siteId)
        join l in db.LatestMeasurements.AsNoTracking() on s.Id equals l.SensorId into latest
        from l in latest.DefaultIfEmpty()
        select new SensorRow(s, l);

    private static bool IsStale(SensorRow row, DateTime now) =>
        Freshness.IsStale(row.Latest?.ObservedAtUtc, row.Sensor.ExpectedIntervalSeconds, now);

    private static (DateTime From, DateTime To) Window(DateTime? from, DateTime? to, DateTime now)
    {
        // Whole seconds keep chart buckets aligned with SQL Server's DATEDIFF(second).
        var end = Trim(to?.ToUniversalTime() ?? now);
        var start = Trim(from?.ToUniversalTime() ?? end.AddHours(-4));
        if (end <= start) throw new InvalidRequestException("from", "'from' must be earlier than 'to'.");
        if (end - start > MaxWindow) throw new InvalidRequestException("from", "The time range cannot be longer than 24 hours.");
        return (start, end);

        static DateTime Trim(DateTime t) => new(t.Ticks - t.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
    }

    private static int Resolution((DateTime From, DateTime To) window, int? requested)
    {
        var span = (window.To - window.From).TotalSeconds;
        // At least a minute by default, because that is how often history was recorded.
        if (requested is null) return Math.Max(60, (int)Math.Ceiling(span / TargetPoints));
        if (requested < 1 || span / requested > MaxPoints)
            throw new InvalidRequestException("resolution", $"That resolution would return more than {MaxPoints} points. Use {Math.Ceiling(span / MaxPoints)} seconds or more.");
        return requested.Value;
    }
}

public class InventoryQueries(IPowerOpsDb db, SiteScope scope, TimeProvider clock)
{
    public async Task<IReadOnlyList<SiteDto>> SitesAsync(CancellationToken ct) =>
        await scope.Sites.OrderBy(s => s.Name).Select(s => new SiteDto(s.Id, s.Name, s.Region, s.Timezone)).ToListAsync(ct);

    public async Task<Page<RackDto>> RacksAsync(Guid siteId, int page, int pageSize, CancellationToken ct)
    {
        Paging.Validate(page, pageSize);
        await scope.RequireAsync(siteId, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var query = db.Racks.AsNoTracking().Where(r => r.Room!.SiteId == siteId);
        var total = await query.CountAsync(ct);
        var racks = await query.OrderBy(r => r.Label).ThenBy(r => r.Id).Skip((page - 1) * pageSize).Take(pageSize)
            .Include(r => r.Room).Include(r => r.Placements).ThenInclude(p => p.Asset).AsSplitQuery().ToListAsync(ct);

        var ids = racks.Select(r => r.Id).ToList();
        var power = await (from s in db.Sensors.AsNoTracking()
                           where s.RackId != null && ids.Contains(s.RackId.Value) && s.MetricType == MetricType.RackPower
                           join l in db.LatestMeasurements.AsNoTracking() on s.Id equals l.SensorId
                           select new { RackId = s.RackId!.Value, l.Value, l.ObservedAtUtc, s.ExpectedIntervalSeconds }).ToDictionaryAsync(x => x.RackId, ct);
        var feeds = await db.PowerNodes.AsNoTracking().Where(n => n.Kind == PowerNodeKind.RackFeed && n.RackId != null && ids.Contains(n.RackId.Value))
            .GroupBy(n => n.RackId!.Value).Select(g => new { g.Key, Capacity = g.Min(n => n.RatedCapacityKw) }).ToDictionaryAsync(x => x.Key, x => x.Capacity, ct);

        var items = racks.Select(r =>
        {
            var active = r.Placements.Where(p => p.State == PlacementState.Occupied || p.ReservedUntilUtc > now).ToList();
            var occupied = active.Where(p => p.State == PlacementState.Occupied).Sum(p => p.HeightU);
            var reserved = active.Where(p => p.State == PlacementState.Reserved).Sum(p => p.HeightU);
            var measured = power.GetValueOrDefault(r.Id);
            return new RackDto(r.Id, r.Label, r.Room!.Name, r.UsableHeightU, occupied, reserved, r.UsableHeightU - occupied - reserved,
                RackSpace.LargestFreeBlock(r.UsableHeightU, active.Select(p => (p.StartU, p.HeightU))),
                active.Sum(p => p.Asset!.RatedPowerKw), measured?.Value,
                Freshness.IsStale(measured?.ObservedAtUtc, measured?.ExpectedIntervalSeconds ?? 60, now),
                feeds.TryGetValue(r.Id, out var capacity) ? capacity : null);
        }).ToList();
        return new(items, total, page, pageSize);
    }

    /// <summary>Keyset pagination on the unique (SiteId, ExternalId) index: page depth does not affect cost.</summary>
    public async Task<CursorPage<AssetDto>> AssetsAsync(Guid siteId, string? cursor, int limit, string? search, AssetType? type, AssetStatus? status, CancellationToken ct)
    {
        Paging.ValidateSize(limit, "limit");
        if (search?.Length > 100) throw new InvalidRequestException("search", "Keep the search to 100 characters or fewer.");
        if (cursor?.Length > 100) throw new InvalidRequestException("cursor", "The cursor is not valid.");
        await scope.RequireAsync(siteId, ct);

        var query = db.Assets.AsNoTracking().Where(a => a.SiteId == siteId);
        if (!string.IsNullOrEmpty(cursor)) query = query.Where(a => a.ExternalId.CompareTo(cursor) > 0);
        if (type is not null) query = query.Where(a => a.Type == type);
        if (status is not null) query = query.Where(a => a.Status == status);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(a => a.Name.Contains(term) || a.ExternalId.Contains(term) || a.Model.Contains(term));
        }

        var placements = db.Racks.AsNoTracking().SelectMany(r => r.Placements, (r, p) => new { r.Label, p.AssetId, p.StartU, p.HeightU });
        var items = await (from a in query.OrderBy(a => a.ExternalId).Take(limit + 1)
                           join p in placements on a.Id equals p.AssetId into placed
                           from p in placed.DefaultIfEmpty()
                           orderby a.ExternalId
                           select new AssetDto(a.Id, a.ExternalId, a.Name, a.Type, a.Manufacturer, a.Model, a.Status, a.LifecycleState,
                               a.RatedPowerKw, p == null ? null : p.Label, p == null ? null : p.StartU, p == null ? null : p.HeightU)).ToListAsync(ct);
        var more = items.Count > limit;
        if (more) items.RemoveAt(limit);
        return new(items, more ? items[^1].ExternalId : null);
    }
}
