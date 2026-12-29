namespace PowerOps.Domain;

/// <summary>A site's design load on one day.</summary>
public class CapacityDay
{
    public Guid SiteId { get; set; }
    public DateOnly Day { get; set; }
    public decimal DesignKw { get; set; }
    /// <summary>Made up by the demo seeder, not recorded by the running app.</summary>
    public bool IsSynthetic { get; set; }
}

/// <param name="KwPerDay">Average growth.</param>
/// <param name="LineTodayKw">Where the line is on the last day. The real value can be a little above or below.</param>
/// <param name="FullOn">When the line reaches the limit, or null if it does not within two years.</param>
/// <param name="Earliest">The same with growth two standard errors faster.</param>
/// <param name="Latest">The same with growth two standard errors slower. Null if it might not happen.</param>
/// <param name="RSquared"> 1 means the days sit exactly on the line.</param>
public record CapacityTrend(double KwPerDay, double LineTodayKw, DateOnly? FullOn, DateOnly? Earliest, DateOnly? Latest, double RSquared)
{
    public const int MinimumDays = 14;
    private const int HorizonDays = 730;

    /// <summary>Fits a straight line by least squares. Returns null when there are too few days to say anything.</summary>
    public static CapacityTrend? Fit(IReadOnlyList<CapacityDay> days, decimal limitKw)
    {
        if (days.Count < MinimumDays) return null;
        var last = days.Max(d => d.Day);
        // Day 0 is the last day, so the intercept is the value today.
        var points = days.Select(d => (X: (double)(d.Day.DayNumber - last.DayNumber), Y: (double)d.DesignKw)).ToList();
        double n = points.Count, meanX = points.Average(p => p.X), meanY = points.Average(p => p.Y);
        var spreadX = points.Sum(p => (p.X - meanX) * (p.X - meanX));
        if (spreadX == 0) return null;
        var slope = points.Sum(p => (p.X - meanX) * (p.Y - meanY)) / spreadX;
        var today = meanY - slope * meanX;
        var missed = points.Sum(p => Math.Pow(p.Y - (today + slope * p.X), 2));
        var total = points.Sum(p => Math.Pow(p.Y - meanY, 2));
        var slopeError = Math.Sqrt(missed / (n - 2) / spreadX);

        DateOnly? Reaches(double perDay)
        {
            var room = (double)limitKw - today;
            if (room <= 0) return last;
            if (perDay <= 1e-9) return null;
            // The small allowance stops rounding noise from adding a day.
            var wait = Math.Ceiling(room / perDay - 1e-6);
            return wait > HorizonDays ? null : last.AddDays((int)wait);
        }
        return new(slope, today, Reaches(slope), Reaches(slope + 2 * slopeError), Reaches(slope - 2 * slopeError), total == 0 ? 1 : 1 - missed / total);
    }
}
