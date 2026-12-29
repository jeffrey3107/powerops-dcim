using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PowerOps.Domain;

namespace PowerOps.Application;

public record TicketRequest(string Reference, string Title, AlertSeverity Severity);

/// <summary>
/// An outside ticketing system. OpenAsync must return the existing ticket when the reference was used before.
/// Real systems offer this as a correlation or external id field.
/// </summary>
public interface ITicketSystem
{
    Task<string> OpenAsync(TicketRequest request, CancellationToken ct);
    Task CloseAsync(string number, CancellationToken ct);
}

public class TicketSystemException(string message) : Exception(message);

/// <summary>Brings the ticketing system in line with the alerts.</summary>
public class TicketSync(IPowerOpsDb db, ITicketSystem system, TimeProvider clock, ILogger<TicketSync> log)
{
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(30);

    /// <returns>False when nothing is due.</returns>
    public async Task<bool> SyncNextAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var due = db.Tickets.Where(t => (t.State == TicketState.ToOpen || t.State == TicketState.ToClose) && t.NextAttemptUtc <= now);
        var ticket = await due.AsNoTracking().Include(t => t.Alert).OrderBy(t => t.NextAttemptUtc).FirstOrDefaultAsync(ct);
        if (ticket is null) return false;
        // Taking a lease, not a lock: no transaction stays open during the outside call, and a crash only delays the retry.
        if (await due.Where(t => t.AlertId == ticket.AlertId).ExecuteUpdateAsync(s => s.SetProperty(t => t.NextAttemptUtc, now + Lease), ct) == 0) return true;

        var mine = db.Tickets.Where(t => t.AlertId == ticket.AlertId);
        try
        {
            if (ticket.Number is null)
            {
                var number = await system.OpenAsync(new(Ticket.ReferenceFor(ticket.AlertId), ticket.Alert!.Summary, ticket.Alert.Severity), ct);
                // The alert may have recovered meanwhile, so ToClose must not be overwritten.
                await mine.ExecuteUpdateAsync(s => s.SetProperty(t => t.Number, number).SetProperty(t => t.FailedAttempts, 0).SetProperty(t => t.LastError, (string?)null)
                    .SetProperty(t => t.NextAttemptUtc, now).SetProperty(t => t.State, t => t.State == TicketState.ToOpen ? TicketState.Open : t.State), ct);
                log.LogInformation("Ticket {Number} is open for alert {AlertId}", number, ticket.AlertId);
            }
            else
            {
                await system.CloseAsync(ticket.Number, ct);
                await mine.ExecuteUpdateAsync(s => s.SetProperty(t => t.State, TicketState.Closed).SetProperty(t => t.FailedAttempts, 0).SetProperty(t => t.LastError, (string?)null), ct);
                log.LogInformation("Ticket {Number} is closed", ticket.Number);
            }
        }
        catch (Exception e) when (e is TicketSystemException or HttpRequestException or TimeoutException)
        {
            var failed = ticket.FailedAttempts + 1;
            var reason = e.Message.Length > 200 ? e.Message[..200] : e.Message;
            await mine.ExecuteUpdateAsync(s => s.SetProperty(t => t.FailedAttempts, failed).SetProperty(t => t.LastError, reason)
                .SetProperty(t => t.NextAttemptUtc, now + Ticket.DelayAfter(failed)), ct);
            log.LogWarning("Ticket for alert {AlertId} failed, attempt {Attempt}: {Reason}", ticket.AlertId, failed, e.Message);
        }
        // Tells open alert pages to fetch the new ticket state.
        db.Outbox.Add(new OutboxMessage { SiteId = ticket.Alert!.SiteId, EventType = "alert.ticket", Resource = $"alert/{ticket.AlertId}", CreatedUtc = now });
        await db.SaveChangesAsync(ct);
        return true;
    }
}
