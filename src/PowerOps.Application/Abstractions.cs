using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using PowerOps.Domain;

namespace PowerOps.Application;

/// <summary>The database as the use cases see it. Infrastructure supplies the SQL Server version.</summary>
public interface IPowerOpsDb
{
    DbSet<Site> Sites { get; }
    DbSet<Rack> Racks { get; }
    DbSet<Asset> Assets { get; }
    DbSet<Placement> Placements { get; }
    DbSet<RackReservation> Reservations { get; }
    DbSet<PowerNode> PowerNodes { get; }
    DbSet<PowerConnection> PowerConnections { get; }
    DbSet<Sensor> Sensors { get; }
    DbSet<TelemetrySample> TelemetrySamples { get; }
    DbSet<LatestMeasurement> LatestMeasurements { get; }
    DbSet<AlertRule> AlertRules { get; }
    DbSet<SensorRuleState> SensorRuleStates { get; }
    DbSet<Alert> Alerts { get; }
    DbSet<AlertEvent> AlertEvents { get; }
    DbSet<AuditRecord> AuditRecords { get; }
    DbSet<OutboxMessage> Outbox { get; }
    DbSet<Ticket> Tickets { get; }
    DbSet<CapacityDay> CapacityDays { get; }

    Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken ct);

    /// <summary>
    /// Loads a sensor and holds an update lock on its row until the transaction ends,
    /// so readings for one sensor are processed one at a time.
    /// </summary>
    Task<Sensor?> LockSensorAsync(Guid sensorId, CancellationToken ct);

    /// <summary>
    /// Holds an update lock on the site row until the transaction ends. Every change to rack space or
    /// design load takes it first. It has to be the site, not the rack, because racks share PDUs and UPSs.
    /// </summary>
    Task LockSiteAsync(Guid siteId, CancellationToken ct);

    Task<int> SaveChangesAsync(CancellationToken ct);
}

public enum Role { Viewer, Operator, CapacityPlanner, Administrator }

/// <summary>The caller, resolved on the server. SiteIds lists every site the caller may see.</summary>
public interface ICurrentUser
{
    string Name { get; }
    Role Role { get; }
    Guid TenantId { get; }
    IReadOnlyCollection<Guid> SiteIds { get; }
    string CorrelationId { get; }
}

/// <summary>Also used for resources outside the caller's scope, so their existence is not revealed.</summary>
public class NotFoundException(string resource) : Exception($"{resource} was not found.");

public class InvalidRequestException(string field, string message) : Exception(message)
{
    public string Field { get; } = field;
}

public class SiteScope(IPowerOpsDb db, ICurrentUser user)
{
    public IQueryable<Site> Sites =>
        db.Sites.AsNoTracking().Where(s => s.TenantId == user.TenantId && user.SiteIds.Contains(s.Id));

    public async Task<Site> RequireAsync(Guid siteId, CancellationToken ct) =>
        await Sites.FirstOrDefaultAsync(s => s.Id == siteId, ct) ?? throw new NotFoundException("Site");

    /// <summary>For resources found by their own id. Checks the tenant as well as the site list.</summary>
    public Task<bool> AllowsAsync(Guid siteId, CancellationToken ct) => Sites.AnyAsync(s => s.Id == siteId, ct);
}

/// <summary>Tells browsers watching a site that something changed. It says what to fetch again and carries no data.</summary>
public record LiveEvent(string Type, Guid SiteId, string Resource, DateTime AtUtc);

public interface ILiveNotifier
{
    Task SendAsync(LiveEvent change, CancellationToken ct);
}

/// <summary>Where a collector hands over its readings: straight to ingestion, or to the broker.</summary>
public interface IReadingSink
{
    /// <summary>Returns once every reading is safe. If it throws, send all of them again. Repeats are harmless.</summary>
    Task SendAsync(IReadOnlyList<Reading> readings, CancellationToken ct);
}

/// <summary>The broker cannot be reached or did not confirm. Not the message's fault, so try again later.</summary>
public class DeliveryUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
