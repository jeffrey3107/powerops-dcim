using Microsoft.EntityFrameworkCore;
using PowerOps.Domain;

namespace PowerOps.Application;

public class AlertService(IPowerOpsDb db, SiteScope scope, ICurrentUser user, TimeProvider clock)
{
    public async Task<Page<AlertDto>> ListAsync(Guid siteId, AlertStatus? status, AlertSeverity? severity, int page, int pageSize, CancellationToken ct)
    {
        Paging.Validate(page, pageSize);
        await scope.RequireAsync(siteId, ct);
        var query = db.Alerts.AsNoTracking().Where(a => a.SiteId == siteId);
        if (status is not null) query = query.Where(a => a.Status == status);
        if (severity is not null) query = query.Where(a => a.Severity == severity);
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(a => a.FirstSeenUtc).ThenBy(a => a.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).Select(ToDto(db)).ToListAsync(ct);
        return new(items, total, page, pageSize);
    }

    public async Task<AlertDto> AcknowledgeAsync(Guid alertId, string? reason, CancellationToken ct)
    {
        if (reason?.Length > 500) throw new InvalidRequestException("reason", "Keep the reason to 500 characters or fewer.");
        var alert = await db.Alerts.FirstOrDefaultAsync(a => a.Id == alertId, ct);
        if (alert is null || !await scope.AllowsAsync(alert.SiteId, ct)) throw new NotFoundException("Alert");

        var now = clock.GetUtcNow().UtcDateTime;
        alert.Acknowledge(user.Name, string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(), now);
        db.AlertEvents.AddRange(alert.Events);
        db.AuditRecords.Add(new AuditRecord
        {
            TenantId = user.TenantId, SiteId = alert.SiteId, Actor = user.Name, Action = "alert.acknowledge",
            Resource = $"alert/{alert.Id}", TimestampUtc = now, CorrelationId = user.CorrelationId,
        });
        db.Outbox.Add(new OutboxMessage { SiteId = alert.SiteId, EventType = "alert.acknowledged", Resource = $"alert/{alert.Id}", CreatedUtc = now });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ConflictException("The alert changed while you were acknowledging it. Refresh and try again."); }
        return await db.Alerts.AsNoTracking().Where(a => a.Id == alertId).Select(ToDto(db)).FirstAsync(ct);
    }

    public async Task<IReadOnlyList<AlertEventDto>> EventsAsync(Guid alertId, CancellationToken ct)
    {
        var siteId = await db.Alerts.Where(a => a.Id == alertId).Select(a => (Guid?)a.SiteId).FirstOrDefaultAsync(ct);
        if (siteId is null || !await scope.AllowsAsync(siteId.Value, ct)) throw new NotFoundException("Alert");
        return await db.AlertEvents.AsNoTracking().Where(e => e.AlertId == alertId).OrderBy(e => e.TimestampUtc)
            .Select(e => new AlertEventDto(e.Transition, e.TimestampUtc, e.Actor, e.Reason)).ToListAsync(ct);
    }

    private static System.Linq.Expressions.Expression<Func<Alert, AlertDto>> ToDto(IPowerOpsDb db) => a =>
        new AlertDto(a.Id, a.SiteId, a.SensorId, a.Summary, a.Severity, a.Status, a.FirstSeenUtc, a.LastSeenUtc, a.LastValue, a.Sensor!.Unit,
            db.Tickets.Where(t => t.AlertId == a.Id).Select(t => new TicketDto(t.Number, t.State, t.FailedAttempts, t.LastError)).FirstOrDefault());
}

public static class Paging
{
    public const int MaxPageSize = 100;

    public static void Validate(int page, int pageSize)
    {
        if (page is < 1 or > 100_000) throw new InvalidRequestException("page", "Page must be between 1 and 100000.");
        ValidateSize(pageSize, "pageSize");
    }

    public static void ValidateSize(int size, string field)
    {
        if (size is < 1 or > MaxPageSize) throw new InvalidRequestException(field, $"{field} must be between 1 and {MaxPageSize}.");
    }
}
