using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using PowerOps.Application;
using PowerOps.Domain;

namespace PowerOps.Infrastructure;

public class PowerOpsDb(DbContextOptions<PowerOpsDb> options) : DbContext(options), IPowerOpsDb
{
    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<Site> Sites => Set<Site>();
    public DbSet<Room> Rooms => Set<Room>();
    public DbSet<Rack> Racks => Set<Rack>();
    public DbSet<Asset> Assets => Set<Asset>();
    public DbSet<Placement> Placements => Set<Placement>();
    public DbSet<RackReservation> Reservations => Set<RackReservation>();
    public DbSet<PowerNode> PowerNodes => Set<PowerNode>();
    public DbSet<PowerConnection> PowerConnections => Set<PowerConnection>();
    public DbSet<Sensor> Sensors => Set<Sensor>();
    public DbSet<TelemetrySample> TelemetrySamples => Set<TelemetrySample>();
    public DbSet<LatestMeasurement> LatestMeasurements => Set<LatestMeasurement>();
    public DbSet<AlertRule> AlertRules => Set<AlertRule>();
    public DbSet<SensorRuleState> SensorRuleStates => Set<SensorRuleState>();
    public DbSet<Alert> Alerts => Set<Alert>();
    public DbSet<AlertEvent> AlertEvents => Set<AlertEvent>();
    public DbSet<AuditRecord> AuditRecords => Set<AuditRecord>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();
    public DbSet<Ticket> Tickets => Set<Ticket>();
    public DbSet<CapacityDay> CapacityDays => Set<CapacityDay>();
    public DbSet<SimulatedTicket> SimulatedTickets => Set<SimulatedTicket>();
    public DbSet<SimulatedTicketSystemSetting> SimulatedTicketSystem => Set<SimulatedTicketSystemSetting>();

    public Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken ct) => Database.BeginTransactionAsync(ct);

    public Task<Sensor?> LockSensorAsync(Guid sensorId, CancellationToken ct) =>
        Sensors.FromSql($"SELECT * FROM Sensors WITH (UPDLOCK, ROWLOCK) WHERE Id = {sensorId}")
            .AsNoTracking().FirstOrDefaultAsync(ct);

    public async Task LockSiteAsync(Guid siteId, CancellationToken ct) =>
        await Sites.FromSql($"SELECT * FROM Sites WITH (UPDLOCK, ROWLOCK) WHERE Id = {siteId}").AsNoTracking().FirstOrDefaultAsync(ct);

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        b.Properties<decimal>().HavePrecision(12, 3);
        b.Properties<string>().HaveMaxLength(200);
        b.Properties<DateTime>().HaveConversion<UtcConverter>();
        b.Properties<Enum>().HaveConversion<string>().HaveMaxLength(24);
    }

    /// <summary>datetime2 has no time zone, so mark values as UTC when they are read back.</summary>
    private class UtcConverter() : ValueConverter<DateTime, DateTime>(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    protected override void OnModelCreating(ModelBuilder b)
    {
        // Restrict deletes everywhere: removing a site must never silently remove its history.
        b.Entity<Site>(e =>
        {
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique();
        });
        b.Entity<Room>(e =>
        {
            e.HasOne(x => x.Site).WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.SiteId, x.Name }).IsUnique();
        });
        b.Entity<Rack>(e =>
        {
            e.HasOne(x => x.Room).WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.RoomId, x.Label }).IsUnique();
            e.Property(x => x.RowVersion).IsRowVersion();
            e.ToTable(t => t.HasCheckConstraint("CK_Rack_Height", "UsableHeightU BETWEEN 1 AND 60"));
        });
        b.Entity<Asset>(e =>
        {
            e.HasOne<Site>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.ExternalId).HasMaxLength(100);
            e.HasIndex(x => new { x.SiteId, x.ExternalId }).IsUnique();
            e.Property(x => x.RowVersion).IsRowVersion();
            e.ToTable(t => t.HasCheckConstraint("CK_Asset_Power", "RatedPowerKw >= 0"));
        });
        b.Entity<Placement>(e =>
        {
            e.HasOne(x => x.Rack).WithMany(r => r.Placements).HasForeignKey(x => x.RackId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Asset).WithMany().HasForeignKey(x => x.AssetId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.AssetId).IsUnique();
            e.HasIndex(x => new { x.RackId, x.StartU }).IsUnique();
            e.ToTable(t =>
            {
                t.HasCheckConstraint("CK_Placement_Range", "StartU >= 1 AND HeightU >= 1");
                t.HasCheckConstraint("CK_Placement_Reservation", "State <> 'Reserved' OR ReservedUntilUtc IS NOT NULL");
            });
        });
        b.Entity<RackReservation>(e =>
        {
            e.HasOne<Site>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Rack>().WithMany().HasForeignKey(x => x.RackId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Asset).WithMany().HasForeignKey(x => x.AssetId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Reason).HasMaxLength(300);
            e.Property(x => x.IdempotencyKey).HasMaxLength(100);
            e.Property(x => x.RequestHash).HasMaxLength(64);
            e.HasIndex(x => new { x.SiteId, x.RequestedBy, x.IdempotencyKey }).IsUnique();
            e.HasIndex(x => x.ExpiresUtc).HasFilter("[Status] = 'Active'");
        });
        b.Entity<OutboxMessage>(e =>
        {
            e.HasOne<Site>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Restrict);
            // Holds only unsent rows, so finding work stays cheap as history grows.
            e.HasIndex(x => x.Id).HasFilter("[ProcessedUtc] IS NULL").HasDatabaseName("IX_Outbox_Pending");
        });
        b.Entity<Ticket>(e =>
        {
            // One ticket per alert, enforced by the key.
            e.HasKey(x => x.AlertId);
            e.HasOne(x => x.Alert).WithOne().HasForeignKey<Ticket>(x => x.AlertId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.NextAttemptUtc).HasFilter("[State] IN ('ToOpen', 'ToClose')").HasDatabaseName("IX_Ticket_Due");
        });
        b.Entity<CapacityDay>(e =>
        {
            e.HasKey(x => new { x.SiteId, x.Day });
            e.HasOne<Site>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<SimulatedTicket>(e =>
        {
            e.Ignore(x => x.Number);
            e.Property(x => x.Title).HasMaxLength(300);
            e.HasIndex(x => x.Reference).IsUnique();
        });
        b.Entity<SimulatedTicketSystemSetting>(e => e.Property(x => x.Id).ValueGeneratedNever());
        b.Entity<PowerNode>(e =>
        {
            e.HasOne<Site>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Rack>().WithMany().HasForeignKey(x => x.RackId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.SiteId, x.Name }).IsUnique();
        });
        b.Entity<PowerConnection>(e =>
        {
            e.HasOne<PowerNode>().WithMany().HasForeignKey(x => x.SourceNodeId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<PowerNode>().WithMany().HasForeignKey(x => x.TargetNodeId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.SourceNodeId, x.TargetNodeId }).IsUnique();
            e.ToTable(t => t.HasCheckConstraint("CK_PowerConnection_NotSelf", "SourceNodeId <> TargetNodeId"));
        });
        b.Entity<Sensor>(e =>
        {
            e.HasOne<Site>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Rack>().WithMany().HasForeignKey(x => x.RackId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<PowerNode>().WithMany().HasForeignKey(x => x.NodeId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Unit).HasMaxLength(16);
            e.HasIndex(x => new { x.SiteId, x.DisplayName }).IsUnique();
            // One facility meter and one IT meter per site: the guard against double counting.
            e.HasIndex(x => new { x.SiteId, x.MetricType }).IsUnique()
                .HasFilter("[MetricType] IN ('FacilityPower', 'ItPower')").HasDatabaseName("UX_Sensor_SiteMeter");
        });
        b.Entity<TelemetrySample>(e =>
        {
            // Clustered on sensor and time because every read is a time range for one sensor.
            e.HasKey(x => x.EventId).IsClustered(false);
            e.HasIndex(x => new { x.SensorId, x.ObservedAtUtc }).IsClustered();
            e.HasOne<Sensor>().WithMany().HasForeignKey(x => x.SensorId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<LatestMeasurement>(e =>
        {
            e.HasKey(x => x.SensorId);
            e.HasOne<Sensor>().WithOne().HasForeignKey<LatestMeasurement>(x => x.SensorId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<AlertRule>(e =>
        {
            e.HasOne<Site>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.SiteId, x.MetricType, x.Severity }).IsUnique();
            e.ToTable(t => t.HasCheckConstraint("CK_AlertRule_Policy",
                "ResetThreshold < Threshold AND ConsecutiveBreach >= 1 AND ConsecutiveRecovery >= 1"));
        });
        b.Entity<SensorRuleState>(e =>
        {
            e.HasKey(x => new { x.SensorId, x.RuleId });
            e.HasOne<Sensor>().WithMany().HasForeignKey(x => x.SensorId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<AlertRule>().WithMany().HasForeignKey(x => x.RuleId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<Alert>(e =>
        {
            e.HasOne(x => x.Sensor).WithMany().HasForeignKey(x => x.SensorId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<AlertRule>().WithMany().HasForeignKey(x => x.RuleId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Site>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.RowVersion).IsRowVersion();
            // The database itself refuses a second active alert for the same sensor and rule.
            e.HasIndex(x => x.Fingerprint).IsUnique().HasFilter("[Status] <> 'Recovered'").HasDatabaseName("UX_Alert_ActiveFingerprint");
            e.HasIndex(x => new { x.SiteId, x.Status, x.FirstSeenUtc });
        });
        b.Entity<AlertEvent>(e =>
        {
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Reason).HasMaxLength(500);
            e.HasOne<Alert>().WithMany(a => a.Events).HasForeignKey(x => x.AlertId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.AlertId, x.TimestampUtc });
        });
        b.Entity<AuditRecord>(e =>
        {
            e.HasOne<Site>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Details).HasMaxLength(1000);
            e.HasIndex(x => new { x.SiteId, x.TimestampUtc });
        });
    }
}

/// <summary>Lets "dotnet ef migrations add" build the model without a running database.</summary>
public class DesignTimeFactory : IDesignTimeDbContextFactory<PowerOpsDb>
{
    public PowerOpsDb CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<PowerOpsDb>().UseSqlServer("Server=design-time-only").Options);
}
