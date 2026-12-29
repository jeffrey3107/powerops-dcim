namespace PowerOps.Domain;

public readonly record struct PowerReading(DateTime AtUtc, decimal Kw);

/// <param name="FacilityKwh">Facility energy over time covered by the facility meter.</param>
/// <param name="ItKwh">IT energy over time covered by the IT meter.</param>
/// <param name="Pue">Null when there is no usable IT energy.</param>
/// <param name="CoverageRatio">Share of the window in which both meters have valid data (0 to 1).</param>
public record EnergyResult(decimal? FacilityKwh, decimal? ItKwh, decimal? Pue, decimal CoverageRatio)
{
    public const decimal CompleteCoverage = 0.95m;
    public bool IsComplete => CoverageRatio >= CompleteCoverage;
}

/// <summary>
/// Turns power readings (kW) into energy (kWh) by trapezoidal integration. A gap longer than
/// maxGap is left out, not interpolated, and lowers coverage. PUE uses only the time both
/// meters cover, so an outage on one meter cannot skew the ratio.
/// </summary>
public static class EnergyCalculator
{
    private readonly record struct Segment(DateTime Start, DateTime End, decimal StartKw, decimal EndKw)
    {
        public decimal KwAt(DateTime t) =>
            StartKw + (EndKw - StartKw) * (t - Start).Ticks / (End - Start).Ticks;

        public decimal KwhBetween(DateTime from, DateTime to) =>
            (KwAt(from) + KwAt(to)) / 2m * (to - from).Ticks / TimeSpan.TicksPerHour;
    }

    public static EnergyResult Calculate(
        IEnumerable<PowerReading> facility, IEnumerable<PowerReading> it,
        DateTime fromUtc, DateTime toUtc, TimeSpan maxGap)
    {
        if (toUtc <= fromUtc) throw new ArgumentException("The window must end after it starts.");
        var f = Segments(facility, fromUtc, toUtc, maxGap);
        var i = Segments(it, fromUtc, toUtc, maxGap);

        decimal sharedFacility = 0, sharedIt = 0;
        long sharedTicks = 0;
        for (int a = 0, b = 0; a < f.Count && b < i.Count;)
        {
            var start = f[a].Start > i[b].Start ? f[a].Start : i[b].Start;
            var end = f[a].End < i[b].End ? f[a].End : i[b].End;
            if (end > start)
            {
                sharedFacility += f[a].KwhBetween(start, end);
                sharedIt += i[b].KwhBetween(start, end);
                sharedTicks += (end - start).Ticks;
            }
            if (f[a].End < i[b].End) a++; else b++;
        }

        return new EnergyResult(
            Total(f), Total(i),
            sharedIt > 0 ? Math.Round(sharedFacility / sharedIt, 3) : null,
            Math.Round((decimal)sharedTicks / (toUtc - fromUtc).Ticks, 4));
    }

    private static decimal? Total(List<Segment> segments) =>
        segments.Count == 0 ? null : Math.Round(segments.Sum(s => s.KwhBetween(s.Start, s.End)), 3);

    private static List<Segment> Segments(IEnumerable<PowerReading> readings, DateTime from, DateTime to, TimeSpan maxGap)
    {
        var result = new List<Segment>();
        PowerReading? previous = null;
        foreach (var r in readings.Where(r => r.Kw >= 0).OrderBy(r => r.AtUtc))
        {
            if (previous is { } p && r.AtUtc > p.AtUtc && r.AtUtc - p.AtUtc <= maxGap)
            {
                var whole = new Segment(p.AtUtc, r.AtUtc, p.Kw, r.Kw);
                var start = whole.Start < from ? from : whole.Start;
                var end = whole.End > to ? to : whole.End;
                if (end > start) result.Add(new Segment(start, end, whole.KwAt(start), whole.KwAt(end)));
            }
            previous = r;
        }
        return result;
    }
}

public static class Freshness
{
    public const int StaleAfterMissedIntervals = 2;

    /// <summary>A sensor that has never reported counts as stale. Silence is never healthy.</summary>
    public static bool IsStale(DateTime? lastObservedUtc, int expectedIntervalSeconds, DateTime nowUtc) =>
        lastObservedUtc is not { } last ||
        nowUtc - last > TimeSpan.FromSeconds(expectedIntervalSeconds * StaleAfterMissedIntervals);
}

public static class RackSpace
{
    /// <summary>Largest run of free U. Expects valid placements and ignores none.</summary>
    public static int LargestFreeBlock(int usableHeightU, IEnumerable<(int StartU, int HeightU)> placements)
    {
        int next = 1, largest = 0;
        foreach (var (start, height) in placements.OrderBy(p => p.StartU))
        {
            largest = Math.Max(largest, start - next);
            next = Math.Max(next, start + height);
        }
        return Math.Max(largest, usableHeightU + 1 - next);
    }
}
