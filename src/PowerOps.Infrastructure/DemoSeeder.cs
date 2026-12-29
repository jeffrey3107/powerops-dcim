using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using PowerOps.Application;
using PowerOps.Domain;

namespace PowerOps.Infrastructure;

/// <summary>
/// Synthetic data only. Ids are derived from names, so running it again finds the same rows and adds nothing.
/// </summary>
public class DemoSeeder(PowerOpsDb db, TimeProvider clock)
{
    private static readonly TimeSpan HistoryLength = TimeSpan.FromHours(24);
    private static readonly TimeSpan HistoryStep = TimeSpan.FromMinutes(1);

    public static readonly Guid TenantId = IdFor("tenant/demo");
    public static readonly Guid OttawaId = IdFor("site/ottawa");
    public static readonly Guid WestId = IdFor("site/west");

    public static Guid IdFor(string key) => new(SHA256.HashData(Encoding.UTF8.GetBytes("powerops/" + key)).AsSpan(0, 16));

    public async Task SeedAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        now = new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerMinute, DateTimeKind.Utc);
        if (!await db.Tenants.AnyAsync(t => t.Id == TenantId, ct))
        {
            db.Tenants.Add(new Tenant { Id = TenantId, Name = "Demo Operations" });
            AddSite(OttawaId, "ottawa", "OTT", "Ottawa Lab", "Canada East", "America/Toronto", 1.0m, now);
            AddSite(WestId, "west", "WST", "West Lab", "Canada West", "America/Vancouver", 0.8m, now);
            AddOpeningStory(now);
            await db.SaveChangesAsync(ct);
        }
        await RecordSeededReservationsAsync(now, ct);
        await AddMissingTicketsAsync(now, ct);
        await AddCapacityHistoryAsync(now, ct);
        await FillHistoryAsync(now, ct);
    }

    /// <summary>Alerts that were active before ticketing existed get a ticket like any other.</summary>
    private async Task AddMissingTicketsAsync(DateTime now, CancellationToken ct)
    {
        var alerts = await db.Alerts.Where(a => a.Status != AlertStatus.Recovered && !db.Tickets.Any(t => t.AlertId == a.Id)).Select(a => a.Id).ToListAsync(ct);
        db.Tickets.AddRange(alerts.Select(id => new Ticket { AlertId = id, NextAttemptUtc = now }));
        await db.SaveChangesAsync(ct);
    }

    private static DeviceProtocol ProtocolFor(MetricType metric) => metric switch
    {
        MetricType.InletTemperature => DeviceProtocol.Bacnet,
        MetricType.PduPower or MetricType.RackPower => DeviceProtocol.Snmp,
        _ => DeviceProtocol.Modbus,
    };

    /// <summary>Ninety days of growth that end at today's real design load, in steps, as equipment arrives in batches.</summary>
    private async Task AddCapacityHistoryAsync(DateTime now, CancellationToken ct)
    {
        const int length = 90;
        var today = DateOnly.FromDateTime(now);
        foreach (var (siteId, startShare) in new[] { (OttawaId, 0.72m), (WestId, 0.86m) })
        {
            if (await db.CapacityDays.AnyAsync(d => d.SiteId == siteId && d.IsSynthetic, ct)) continue;
            var kw = (await new SitePower(db).LoadAsync(siteId, now, ct)).RackKw.Values.Sum();
            for (var ago = length; ago > 0; ago--)
            {
                var share = startShare + (1 - startShare) * (length - ago) / length;
                db.CapacityDays.Add(new CapacityDay { SiteId = siteId, Day = today.AddDays(-ago), DesignKw = Math.Floor(kw * share / 0.55m) * 0.55m, IsSynthetic = true });
            }
        }
        await db.SaveChangesAsync(ct);
        await new CapacityRecorder(db, new SitePower(db), clock).RecordAsync(ct);
    }

    /// <summary>Gives seeded reservations their record. Separate from the first run because older demo databases lack it.</summary>
    private async Task RecordSeededReservationsAsync(DateTime now, CancellationToken ct)
    {
        var missing = await db.Placements.Include(p => p.Rack!.Room)
            .Where(p => p.State == PlacementState.Reserved && !db.Reservations.Any(r => r.Id == p.Id)).ToListAsync(ct);
        db.Reservations.AddRange(missing.Select(p => new RackReservation
        {
            Id = p.Id, SiteId = p.Rack!.Room!.SiteId, RackId = p.RackId, AssetId = p.AssetId, StartU = p.StartU, HeightU = p.HeightU,
            Reason = "Extra server planned for next quarter", RequestedBy = "planner", IdempotencyKey = $"seed-{p.Id:N}", RequestHash = "seed",
            CreatedUtc = now, ExpiresUtc = p.ReservedUntilUtc!.Value,
        }));
        await db.SaveChangesAsync(ct);
    }

    private record Gear(AssetType Type, string Maker, string Model, int Height, decimal Kw, decimal Kg, int GapAbove = 0);

    private static readonly Gear Switch = new(AssetType.NetworkSwitch, "Northwind", "NX-48", 1, 0.25m, 9);
    private static readonly Gear Server1 = new(AssetType.Server, "Contoso", "R1-Compact", 1, 0.55m, 18);
    private static readonly Gear Server2 = new(AssetType.Server, "Contoso", "R2-General", 2, 0.90m, 28);
    private static readonly Gear Server4 = new(AssetType.Server, "Fabrikam", "G4-Accelerator", 4, 2.10m, 52);
    private static readonly Gear Storage = new(AssetType.Storage, "Fabrikam", "S4-Array", 4, 1.10m, 60);

    private static readonly Gear[][] RackLayouts =
    [
        [Switch, Server1, Server1, Server2, Server2, Server2, Storage, Storage],
        [Switch, Switch, Server2, Server2, Server2, Server2, Server4, Storage],
        // Plenty of free U, but never more than 4 in a row.
        [Switch with { GapAbove = 4 }, Server2 with { GapAbove = 4 }, Server2 with { GapAbove = 3 }, Storage with { GapAbove = 4 },
         Server1 with { GapAbove = 4 }, Storage with { GapAbove = 4 }, Server2],
        // Plenty of space, but close to what one rack feed can carry alone.
        [Switch, Server4, Server4, Server4, Server4, Server1],
    ];

    private void AddSite(Guid siteId, string key, string code, string name, string region, string timezone, decimal scale, DateTime now)
    {
        db.Sites.Add(new Site { Id = siteId, TenantId = TenantId, Name = name, Region = region, Timezone = timezone });
        var roomId = IdFor($"{key}/room");
        db.Rooms.Add(new Room { Id = roomId, SiteId = siteId, Name = "Hall 1" });

        PowerNode Node(string label, PowerNodeKind kind, PowerFeed feed, decimal kw, Guid? rackId = null)
        {
            var node = new PowerNode { Id = IdFor($"{key}/node/{label}"), SiteId = siteId, RackId = rackId, Kind = kind, Feed = feed, Name = $"{code} {label}", RatedCapacityKw = kw };
            db.PowerNodes.Add(node);
            return node;
        }
        void Connect(PowerNode from, PowerNode to) => db.PowerConnections.Add(new PowerConnection
            { Id = IdFor($"{from.Id}>{to.Id}"), SourceNodeId = from.Id, TargetNodeId = to.Id, Feed = to.Feed, Enabled = true });
        Sensor AddSensor(string label, MetricType metric, string unit, decimal nominal, Guid? rackId = null, Guid? nodeId = null)
        {
            var sensor = new Sensor { Id = IdFor($"{key}/sensor/{label}"), SiteId = siteId, RackId = rackId, NodeId = nodeId, MetricType = metric, Protocol = ProtocolFor(metric),
                Unit = unit, DisplayName = $"{code} {label}", ExpectedIntervalSeconds = 60, NominalValue = nominal };
            db.Sensors.Add(sensor);
            return sensor;
        }

        var utility = Node("Utility", PowerNodeKind.Utility, PowerFeed.Shared, 80);
        var pdus = new Dictionary<PowerFeed, PowerNode>();
        foreach (var feed in new[] { PowerFeed.A, PowerFeed.B })
        {
            var ups = Node($"UPS {feed}", PowerNodeKind.Ups, feed, 40);
            pdus[feed] = Node($"PDU {feed}", PowerNodeKind.Pdu, feed, 40);
            Connect(utility, ups);
            Connect(ups, pdus[feed]);
        }

        decimal itNominal = 0;
        for (var r = 0; r < RackLayouts.Length; r++)
        {
            var label = $"R{r + 1:00}";
            var rackId = IdFor($"{key}/rack/{label}");
            db.Racks.Add(new Rack { Id = rackId, RoomId = roomId, Label = $"{code}-{label}", UsableHeightU = 42, RatedCoolingKw = 12, MaximumWeightKg = 900 });
            foreach (var feed in pdus.Keys)
                Connect(pdus[feed], Node($"{label} feed {feed}", PowerNodeKind.RackFeed, feed, 10, rackId));

            int nextU = 1, n = 0;
            decimal rated = 0;
            foreach (var g in RackLayouts[r])
            {
                AddAsset(g, ++n, nextU, PlacementState.Occupied, null, AssetStatus.Healthy, LifecycleState.Active);
                nextU += g.Height + g.GapAbove;
                rated += g.Kw;
            }
            if (r == 0) AddAsset(Server2, ++n, 30, PlacementState.Reserved, now.AddDays(14), AssetStatus.Offline, LifecycleState.Planned);

            // Equipment draws less than its design load. The rack readings add up to the site's IT meter.
            var nominal = Math.Round(rated * 0.78m * scale, 3);
            itNominal += nominal;
            AddSensor($"{label} power", MetricType.RackPower, "kW", nominal, rackId);
            AddSensor($"{label} inlet temperature", MetricType.InletTemperature, "°C", 22 + r * 0.6m, rackId);

            void AddAsset(Gear g, int number, int startU, PlacementState state, DateTime? until, AssetStatus status, LifecycleState lifecycle)
            {
                var external = $"{code}-{label}-{number:00}";
                var asset = new Asset { Id = IdFor($"asset/{external}"), SiteId = siteId, ExternalId = external, Type = g.Type,
                    Name = $"{code.ToLowerInvariant()}-{(g.Type == AssetType.Server ? "srv" : g.Type == AssetType.Storage ? "sto" : "net")}-{r + 1}{number:00}",
                    Manufacturer = g.Maker, Model = g.Model, Status = status, RatedPowerKw = g.Kw, WeightKg = g.Kg, LifecycleState = lifecycle };
                db.Assets.Add(asset);
                db.Placements.Add(new Placement { Id = IdFor($"placement/{external}"), RackId = rackId, AssetId = asset.Id, StartU = startU, HeightU = g.Height, State = state, ReservedUntilUtc = until });
            }
        }

        AddSensor("IT meter", MetricType.ItPower, "kW", itNominal);
        AddSensor("facility meter", MetricType.FacilityPower, "kW", itNominal * 1.5m, nodeId: utility.Id);
        foreach (var feed in pdus.Keys) AddSensor($"PDU {feed} power", MetricType.PduPower, "kW", itNominal / 2, nodeId: pdus[feed].Id);

        AddRule(MetricType.InletTemperature, 32, 28, AlertSeverity.Critical);
        AddRule(MetricType.PduPower, 32, 28, AlertSeverity.Warning);
        void AddRule(MetricType metric, decimal threshold, decimal reset, AlertSeverity severity) => db.AlertRules.Add(new AlertRule
            { Id = IdFor($"{key}/rule/{metric}"), SiteId = siteId, MetricType = metric, Threshold = threshold, ResetThreshold = reset,
              ConsecutiveBreach = 3, ConsecutiveRecovery = 3, Severity = severity, Enabled = true });
    }

    /// <summary>One acknowledged active alert, one recovered alert and one silent sensor, each backed by matching telemetry.</summary>
    private void AddOpeningStory(DateTime now)
    {
        Sensor Find(string label) => db.Sensors.Local.Single(s => s.Id == IdFor($"ottawa/sensor/{label}"));
        var rule = db.AlertRules.Local.Single(r => r.SiteId == OttawaId && r.MetricType == MetricType.InletTemperature);

        var hot = Find("R02 inlet temperature");
        hot.SimulationMode = SimulationMode.Breach;
        hot.SimulationModeSinceUtc = now.AddMinutes(-35);
        var active = Alert.Open(hot, rule, 34.5m, now.AddMinutes(-33));
        active.Acknowledge("operator.ottawa", "Checking the cooling unit beside this rack", now.AddMinutes(-28));
        db.Alerts.Add(active);

        var past = Find("R01 inlet temperature");
        var recovered = Alert.Open(past, rule, 34.6m, RecoveredBreach(now).Start.AddMinutes(2));
        recovered.ObserveBreach(34.4m, RecoveredBreach(now).End.AddMinutes(-1));
        recovered.Recover(22.4m, "°C", RecoveredBreach(now).End.AddMinutes(2));
        db.Alerts.Add(recovered);

        var silent = Find("R03 inlet temperature");
        silent.SimulationMode = SimulationMode.Suppressed;
        silent.SimulationModeSinceUtc = now.AddMinutes(-40);
    }

    private static (DateTime Start, DateTime End) RecoveredBreach(DateTime now) => (now.AddHours(-3), now.AddMinutes(-160));

    /// <summary>
    /// Fills the last 24 hours on first run, and only the downtime since the last reading after that.
    /// This is backdated history, so it does not go through alert evaluation.
    /// </summary>
    private async Task FillHistoryAsync(DateTime now, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        var rules = await db.AlertRules.AsNoTracking().ToListAsync(ct);
        foreach (var site in await db.Sites.AsNoTracking().ToListAsync(ct))
        {
            var sensors = await db.Sensors.AsNoTracking().Where(s => s.SiteId == site.Id).ToListAsync(ct);
            var ids = sensors.Select(s => s.Id).ToList();
            var last = await db.LatestMeasurements.Where(l => ids.Contains(l.SensorId)).MaxAsync(l => (DateTime?)l.ObservedAtUtc, ct);
            var firstRun = last is null;
            var from = last is { } l && l > now - HistoryLength ? l + HistoryStep : now - HistoryLength;
            from = new DateTime(from.Ticks - from.Ticks % HistoryStep.Ticks, DateTimeKind.Utc);

            foreach (var sensor in sensors)
            {
                var rule = rules.FirstOrDefault(r => r.SiteId == site.Id && r.MetricType == sensor.MetricType);
                var source = sensor;
                TelemetrySample? newest = null;
                for (var t = from; t <= now; t += HistoryStep)
                {
                    var breach = RecoveredBreach(now);
                    source = firstRun && sensor.Id == IdFor("ottawa/sensor/R01 inlet temperature") && t >= breach.Start && t < breach.End
                        ? new Sensor { Id = sensor.Id, DisplayName = sensor.DisplayName, Unit = sensor.Unit, MetricType = sensor.MetricType, SimulationMode = SimulationMode.Breach, SimulationModeSinceUtc = breach.Start }
                        : sensor;
                    if (SimulatedSignal.ReadingAt(source, rule, t) is not { } reading) continue;
                    newest = new TelemetrySample { EventId = reading.EventId, SensorId = sensor.Id, ObservedAtUtc = t, ReceivedAtUtc = now, Value = reading.Value };
                    db.TelemetrySamples.Add(newest);
                }
                if (newest is null) continue;
                var latest = await db.LatestMeasurements.AsTracking().FirstOrDefaultAsync(x => x.SensorId == sensor.Id, ct);
                if (latest is null) db.LatestMeasurements.Add(latest = new LatestMeasurement { SensorId = sensor.Id });
                (latest.EventId, latest.ObservedAtUtc, latest.ReceivedAtUtc, latest.Value) = (newest.EventId, newest.ObservedAtUtc, now, newest.Value);
                db.ChangeTracker.DetectChanges();
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
            }
        }
        db.ChangeTracker.AutoDetectChangesEnabled = true;
    }
}
