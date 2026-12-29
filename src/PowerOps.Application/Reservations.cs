using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PowerOps.Domain;

namespace PowerOps.Application;

/// <summary>
/// Books rack space for planned equipment. The site lock makes check-then-insert safe: a second request for
/// the site waits, then checks against what the first one saved. A row version could not do this, because two
/// inserts into empty space have no existing row to conflict on.
/// </summary>
public class ReservationService(IPowerOpsDb db, SiteScope scope, ICurrentUser user, SitePower sitePower, ReservationExpiry expiry, TimeProvider clock)
{
    public const int MaxHoldDays = 90;

    /// <returns>The reservation, and whether this call created it.</returns>
    public async Task<(ReservationDto Reservation, bool Created)> ReserveAsync(Guid rackId, string? key, ReserveRequest request, CancellationToken ct)
    {
        var siteId = await db.Racks.Where(r => r.Id == rackId).Select(r => (Guid?)r.Room!.SiteId).FirstOrDefaultAsync(ct);
        if (siteId is null || !await scope.AllowsAsync(siteId.Value, ct)) throw new NotFoundException("Rack");
        if (string.IsNullOrWhiteSpace(key) || key.Length > 100)
            throw new InvalidRequestException("Idempotency-Key", "Send an Idempotency-Key header of 1 to 100 characters, and reuse it only to retry the same request.");
        var item = Clean(request);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { rackId, item }))));

        await using var tx = await db.BeginTransactionAsync(ct);
        await db.LockSiteAsync(siteId.Value, ct);
        var now = clock.GetUtcNow().UtcDateTime;

        var earlier = await db.Reservations.AsNoTracking().Include(r => r.Asset)
            .FirstOrDefaultAsync(r => r.SiteId == siteId && r.RequestedBy == user.Name && r.IdempotencyKey == key, ct);
        if (earlier is not null)
            return earlier.RequestHash == hash ? (ReservationDto.From(earlier), false)
                : throw new ConflictException("This Idempotency-Key was already used for a different request.");

        // An expired booking still occupies its row until it is released, so clear those before checking.
        await expiry.ReleaseAsync(siteId.Value, now, ct);

        var rack = await db.Racks.AsNoTracking().FirstAsync(r => r.Id == rackId, ct);
        if (item.StartU + item.HeightU > rack.UsableHeightU + 1)
            throw new InvalidRequestException("startU", $"{PlacementCheck.Range(item.StartU, item.HeightU)} is outside this {rack.UsableHeightU}U rack.");
        var held = await db.Placements.AsNoTracking().Include(p => p.Asset).Where(p => p.RackId == rackId).ToListAsync(ct);
        var power = await sitePower.LoadAsync(siteId.Value, now, ct);
        var problems = PlacementCheck.Problems(rack, held, new(item.StartU, item.HeightU, item.RatedPowerKw, item.WeightKg),
            power.Topology.HeadroomFor(rackId, power.RackKw));
        if (problems.Count > 0) throw new ConflictException(string.Join(" ", problems));

        var id = Guid.NewGuid();
        var asset = new Asset
        {
            Id = Guid.NewGuid(), SiteId = siteId.Value, ExternalId = $"PLAN-{id:N}", Type = item.Type, Name = item.Name!, Manufacturer = "To be confirmed",
            Model = "Planned", Status = AssetStatus.Offline, LifecycleState = LifecycleState.Planned, RatedPowerKw = item.RatedPowerKw, WeightKg = item.WeightKg,
        };
        var reservation = new RackReservation
        {
            Id = id, SiteId = siteId.Value, RackId = rackId, AssetId = asset.Id, Asset = asset, StartU = item.StartU, HeightU = item.HeightU,
            Reason = item.Reason!, RequestedBy = user.Name, IdempotencyKey = key, RequestHash = hash, CreatedUtc = now, ExpiresUtc = now.AddDays(item.HoldDays),
        };
        db.Reservations.Add(reservation);
        db.Placements.Add(new Placement { Id = id, RackId = rackId, AssetId = asset.Id, StartU = item.StartU, HeightU = item.HeightU,
            State = PlacementState.Reserved, ReservedUntilUtc = reservation.ExpiresUtc });
        Record(reservation, "reservation.created", $"{item.Name} in {rack.Label} at {PlacementCheck.Range(item.StartU, item.HeightU)}. {item.Reason}", now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (ReservationDto.From(reservation), true);
    }

    public async Task CancelAsync(Guid reservationId, CancellationToken ct)
    {
        var siteId = await db.Reservations.Where(r => r.Id == reservationId).Select(r => (Guid?)r.SiteId).FirstOrDefaultAsync(ct);
        if (siteId is null || !await scope.AllowsAsync(siteId.Value, ct)) throw new NotFoundException("Reservation");

        await using var tx = await db.BeginTransactionAsync(ct);
        await db.LockSiteAsync(siteId.Value, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var reservation = await db.Reservations.Include(r => r.Asset).FirstAsync(r => r.Id == reservationId, ct);
        reservation.Close(ReservationStatus.Cancelled, now);
        await ReservationExpiry.FreeSpaceAsync(db, reservation, ct);
        Record(reservation, "reservation.cancelled", $"{reservation.Asset!.Name} at {PlacementCheck.Range(reservation.StartU, reservation.HeightU)}", now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private void Record(RackReservation r, string action, string details, DateTime now)
    {
        db.AuditRecords.Add(new AuditRecord { TenantId = user.TenantId, SiteId = r.SiteId, Actor = user.Name, Action = action,
            Resource = $"reservation/{r.Id}", TimestampUtc = now, CorrelationId = user.CorrelationId, Details = details });
        db.Outbox.Add(new OutboxMessage { SiteId = r.SiteId, EventType = action, Resource = $"rack/{r.RackId}", CreatedUtc = now });
    }

    private static ReserveRequest Clean(ReserveRequest r)
    {
        static string Text(string? value, string field, int max) =>
            value?.Trim() is { Length: > 0 } text && text.Length <= max ? text : throw new InvalidRequestException(field, $"{field} must be 1 to {max} characters.");
        static void Between(decimal value, decimal min, decimal max, string field, string unit)
        {
            if (value < min || value > max) throw new InvalidRequestException(field, $"{field} must be between {min} and {max}{unit}.");
        }
        if (!Enum.IsDefined(r.Type)) throw new InvalidRequestException("type", "type is not a known asset type.");
        Between(r.StartU, 1, 60, "startU", "");
        Between(r.HeightU, 1, 60, "heightU", "");
        Between(r.RatedPowerKw, 0.001m, 100, "ratedPowerKw", " kW");
        Between(r.WeightKg, 0, 2000, "weightKg", " kg");
        Between(r.HoldDays, 1, MaxHoldDays, "holdDays", " days");
        // Rounded up to what the column stores, so the value checked is the value saved.
        return r with { Name = Text(r.Name, "name", 100), Reason = Text(r.Reason, "reason", 300),
            RatedPowerKw = Math.Round(r.RatedPowerKw, 3, MidpointRounding.ToPositiveInfinity), WeightKg = Math.Round(r.WeightKg, 3, MidpointRounding.ToPositiveInfinity) };
    }
}

/// <summary>Ends reservations that ran out. Callers must hold the site lock.</summary>
public class ReservationExpiry(IPowerOpsDb db, TimeProvider clock)
{
    public async Task<int> ReleaseAsync(Guid siteId, DateTime now, CancellationToken ct)
    {
        var expired = await db.Reservations.Include(r => r.Asset)
            .Where(r => r.SiteId == siteId && r.Status == ReservationStatus.Active && r.ExpiresUtc <= now).ToListAsync(ct);
        if (expired.Count == 0) return 0;
        var tenantId = await db.Sites.Where(s => s.Id == siteId).Select(s => s.TenantId).FirstAsync(ct);
        foreach (var r in expired)
        {
            r.Close(ReservationStatus.Expired, now);
            await FreeSpaceAsync(db, r, ct);
            db.AuditRecords.Add(new AuditRecord { TenantId = tenantId, SiteId = siteId, Actor = "system", Action = "reservation.expired",
                Resource = $"reservation/{r.Id}", TimestampUtc = now, CorrelationId = "expiry", Details = $"{r.Asset!.Name} at {PlacementCheck.Range(r.StartU, r.HeightU)}" });
            db.Outbox.Add(new OutboxMessage { SiteId = siteId, EventType = "reservation.expired", Resource = $"rack/{r.RackId}", CreatedUtc = now });
        }
        await db.SaveChangesAsync(ct);
        return expired.Count;
    }

    public async Task SweepAsync(CancellationToken ct)
    {
        var due = clock.GetUtcNow().UtcDateTime;
        var sites = await db.Reservations.Where(r => r.Status == ReservationStatus.Active && r.ExpiresUtc <= due).Select(r => r.SiteId).Distinct().ToListAsync(ct);
        foreach (var siteId in sites)
        {
            await using var tx = await db.BeginTransactionAsync(ct);
            await db.LockSiteAsync(siteId, ct);
            await ReleaseAsync(siteId, clock.GetUtcNow().UtcDateTime, ct);
            await tx.CommitAsync(ct);
        }
    }

    internal static async Task FreeSpaceAsync(IPowerOpsDb db, RackReservation r, CancellationToken ct)
    {
        db.Placements.Remove(await db.Placements.FirstAsync(p => p.Id == r.Id, ct));
        r.Asset!.LifecycleState = LifecycleState.Retired;
    }
}
