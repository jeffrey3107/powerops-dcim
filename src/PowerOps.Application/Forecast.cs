using Microsoft.EntityFrameworkCore;
using PowerOps.Domain;

namespace PowerOps.Application;

public record CapacityDayDto(DateOnly Day, decimal DesignKw, bool IsSynthetic);
public record ForecastDto(IReadOnlyList<CapacityDayDto> Days, decimal UsableKw, CapacityTrend? Trend, int MinimumDays, IReadOnlyList<string> Assumptions);

public class ForecastQueries(IPowerOpsDb db, SiteScope scope, TimeProvider clock)
{
    private const int WindowDays = 90;
    private static readonly string[] Assumptions =
    [
        "Growth continues at the average pace of the last 90 days. Large planned projects are not known here.",
        "The limit is one UPS path, so that the site can lose the other.",
        "The date range allows only for noise in the pace. Real plans change more than that, so treat the date as a prompt to plan, not a deadline.",
    ];

    public async Task<ForecastDto> ForSiteAsync(Guid siteId, CancellationToken ct)
    {
        await scope.RequireAsync(siteId, ct);
        var from = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddDays(-WindowDays);
        var days = await db.CapacityDays.AsNoTracking().Where(d => d.SiteId == siteId && d.Day >= from).OrderBy(d => d.Day).ToListAsync(ct);
        var usable = await UsableKwAsync(db, siteId, ct);
        return new(days.Select(d => new CapacityDayDto(d.Day, d.DesignKw, d.IsSynthetic)).ToList(), usable, CapacityTrend.Fit(days, usable), CapacityTrend.MinimumDays, Assumptions);
    }

    /// <summary>Either UPS must be able to carry the whole site alone, so the smaller one is the limit.</summary>
    public static async Task<decimal> UsableKwAsync(IPowerOpsDb db, Guid siteId, CancellationToken ct) =>
        await db.PowerNodes.Where(n => n.SiteId == siteId && n.Kind == PowerNodeKind.Ups).MinAsync(n => (decimal?)n.RatedCapacityKw, ct) ?? 0;
}

/// <summary>Records today's design load for every site. Running it again updates today's row.</summary>
public class CapacityRecorder(IPowerOpsDb db, SitePower power, TimeProvider clock)
{
    public async Task RecordAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(now);
        foreach (var siteId in await db.Sites.Select(s => s.Id).ToListAsync(ct))
        {
            var kw = (await power.LoadAsync(siteId, now, ct)).RackKw.Values.Sum();
            var row = await db.CapacityDays.FirstOrDefaultAsync(d => d.SiteId == siteId && d.Day == today, ct);
            if (row is null) db.CapacityDays.Add(row = new CapacityDay { SiteId = siteId, Day = today });
            (row.DesignKw, row.IsSynthetic) = (kw, false);
        }
        await db.SaveChangesAsync(ct);
    }
}
