namespace PowerOps.Domain;

/// <summary>What still has to happen in the ticketing system. ToOpen and ToClose are work, Open and Closed are at rest.</summary>
public enum TicketState { ToOpen, Open, ToClose, Closed }

/// <summary>
/// Our side of a ticket in an outside system. Saved with the alert it belongs to, so neither exists without the other.
/// The outside call happens later and may be repeated, which is safe because the reference never changes.
/// </summary>
public class Ticket
{
    public Guid AlertId { get; set; }
    public Alert? Alert { get; set; }
    public TicketState State { get; set; }
    /// <summary>Given by the ticketing system. Null until it has answered.</summary>
    public string? Number { get; set; }
    public int FailedAttempts { get; set; }
    public DateTime NextAttemptUtc { get; set; }
    public string? LastError { get; set; }

    public static string ReferenceFor(Guid alertId) => $"powerops-alert-{alertId:N}";

    /// <summary>Doubles from 2 seconds up to 5 minutes. It never gives up, because an outage must not lose a ticket.</summary>
    public static TimeSpan DelayAfter(int failedAttempts) => TimeSpan.FromSeconds(Math.Min(300, Math.Pow(2, Math.Min(failedAttempts, 9))));
}
