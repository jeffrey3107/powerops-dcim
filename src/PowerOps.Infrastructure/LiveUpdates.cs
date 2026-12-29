using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PowerOps.Application;

namespace PowerOps.Infrastructure;

/// <summary>
/// Sends saved outbox messages in order. A message is marked sent only after sending, so a crash in between
/// sends it again. That is harmless, because all a browser does with one is fetch current data.
/// </summary>
public class OutboxDispatcher(IServiceScopeFactory scopes, ILiveNotifier notifier, TimeProvider clock, ILogger<OutboxDispatcher> log) : BackgroundService
{
    public const int MaxAttempts = 10;
    private const int BatchSize = 50;
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        while (await timer.WaitForNextTickAsync(stop))
        {
            try { while (await DispatchBatchAsync(stop) == BatchSize) { } }
            catch (Exception e) when (!stop.IsCancellationRequested) { log.LogError(e, "Outbox dispatch failed"); }
        }
    }

    public async Task<int> DispatchBatchAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PowerOpsDb>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // READPAST lets a second worker skip rows this one is already sending.
        var batch = await db.Outbox.FromSql($"""
            SELECT TOP ({BatchSize}) * FROM Outbox WITH (UPDLOCK, ROWLOCK, READPAST)
            WHERE ProcessedUtc IS NULL AND Attempts < {MaxAttempts} ORDER BY Id
            """).ToListAsync(ct);
        var sent = 0;
        foreach (var message in batch)
        {
            message.Attempts++;
            try
            {
                await notifier.SendAsync(new(message.EventType, message.SiteId, message.Resource, message.CreatedUtc), ct);
                message.ProcessedUtc = clock.GetUtcNow().UtcDateTime;
                sent++;
            }
            catch (DeliveryUnavailableException)
            {
                // The broker is away. Waiting for it must not use up the attempts of the message.
                message.Attempts--;
                break;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(e, "Outbox message {Id} failed on attempt {Attempt} of {Max}", message.Id, message.Attempts, MaxAttempts);
            }
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return sent;
    }
}

/// <summary>Frees the space of reservations that ran out, even if nobody books in that site again.</summary>
public class ReservationSweeper(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ReservationSweeper> log) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        while (await timer.WaitForNextTickAsync(stop))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ReservationExpiry>().SweepAsync(stop);
            }
            catch (Exception e) when (!stop.IsCancellationRequested) { log.LogError(e, "Reservation sweep failed"); }
        }
    }
}
