using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PowerOps.Application;
using PowerOps.Domain;

namespace PowerOps.Infrastructure;

/// <summary>How the pretend ticketing system behaves. LosesReplies does the work and then fails to answer.</summary>
public enum TicketSystemMode { Working, Down, LosesReplies }

/// <summary>A row inside the pretend outside system. PowerOps itself only ever sees the number.</summary>
public class SimulatedTicket
{
    public int Id { get; set; }
    public required string Reference { get; set; }
    public required string Title { get; set; }
    public bool IsClosed { get; set; }
    public string Number => $"SIM-{1000 + Id}";
}

public class SimulatedTicketSystemSetting
{
    public int Id { get; set; }
    public TicketSystemMode Mode { get; set; }
}

/// <summary>
/// Stands in for a real ticketing product. It keeps its own tables because the API and worker are separate processes.
/// A real adapter would make HTTP calls here and nothing else would change.
/// </summary>
public class SimulatedTicketSystem(IServiceScopeFactory scopes) : ITicketSystem
{
    public async Task<string> OpenAsync(TicketRequest request, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PowerOpsDb>();
        var mode = await RequireUpAsync(db, ct);
        var ticket = await db.SimulatedTickets.FirstOrDefaultAsync(t => t.Reference == request.Reference, ct);
        if (ticket is null)
        {
            db.SimulatedTickets.Add(ticket = new SimulatedTicket { Reference = request.Reference, Title = $"[{request.Severity}] {request.Title}" });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { throw new TicketSystemException("The ticketing system is handling the same reference already."); }
            if (mode == TicketSystemMode.LosesReplies) throw new TicketSystemException("The ticketing system did not answer in time.");
        }
        return ticket.Number;
    }

    public async Task CloseAsync(string number, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PowerOpsDb>();
        await RequireUpAsync(db, ct);
        var id = int.Parse(number.AsSpan(4)) - 1000;
        await db.SimulatedTickets.Where(t => t.Id == id).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsClosed, true), ct);
    }

    public static async Task<TicketSystemMode> ModeAsync(PowerOpsDb db, CancellationToken ct) =>
        await db.SimulatedTicketSystem.Where(s => s.Id == 1).Select(s => (TicketSystemMode?)s.Mode).FirstOrDefaultAsync(ct) ?? TicketSystemMode.Working;

    private static async Task<TicketSystemMode> RequireUpAsync(PowerOpsDb db, CancellationToken ct) =>
        await ModeAsync(db, ct) is var mode && mode != TicketSystemMode.Down ? mode : throw new TicketSystemException("The ticketing system is not available.");
}

public class TicketWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<TicketWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        while (await timer.WaitForNextTickAsync(stop))
        {
            try
            {
                for (var more = true; more;)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    more = await scope.ServiceProvider.GetRequiredService<TicketSync>().SyncNextAsync(stop);
                }
            }
            catch (Exception e) when (!stop.IsCancellationRequested) { log.LogError(e, "Ticket sync failed"); }
        }
    }
}

/// <summary>Keeps today's capacity record current. Hourly, so a short stop does not leave a day without one.</summary>
public class CapacityWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<CapacityWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<CapacityRecorder>().RecordAsync(stop);
            }
            catch (Exception e) when (!stop.IsCancellationRequested) { log.LogError(e, "Recording capacity failed"); }
        } while (await timer.WaitForNextTickAsync(stop));
    }
}
