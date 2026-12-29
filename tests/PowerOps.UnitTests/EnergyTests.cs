using PowerOps.Domain;

namespace PowerOps.UnitTests;

public class EnergyTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan MaxGap = TimeSpan.FromMinutes(2);

    private static IEnumerable<PowerReading> Constant(decimal kw, int fromMinute, int toMinute) =>
        Enumerable.Range(fromMinute, toMinute - fromMinute + 1).Select(m => new PowerReading(T0.AddMinutes(m), kw));

    private static EnergyResult Hour(IEnumerable<PowerReading> facility, IEnumerable<PowerReading> it) =>
        EnergyCalculator.Calculate(facility, it, T0, T0.AddHours(1), MaxGap);

    [Fact]
    public void A_150_kwh_facility_and_100_kwh_it_hour_gives_pue_1_50()
    {
        var result = Hour(Constant(150, 0, 60), Constant(100, 0, 60));
        Assert.Equal(150m, result.FacilityKwh);
        Assert.Equal(100m, result.ItKwh);
        Assert.Equal(1.5m, result.Pue);
        Assert.Equal(1m, result.CoverageRatio);
        Assert.True(result.IsComplete);
    }

    [Fact]
    public void A_ramp_is_integrated_by_its_average()
    {
        var ramp = Enumerable.Range(0, 61).Select(m => new PowerReading(T0.AddMinutes(m), m));
        Assert.Equal(30m, Hour(ramp, ramp).ItKwh);
    }

    [Fact]
    public void Zero_it_energy_makes_pue_unavailable() => Assert.Null(Hour(Constant(150, 0, 60), Constant(0, 0, 60)).Pue);

    [Fact]
    public void A_missing_meter_makes_pue_unavailable()
    {
        var result = Hour(Constant(150, 0, 60), []);
        Assert.Null(result.Pue);
        Assert.Null(result.ItKwh);
        Assert.Equal(0m, result.CoverageRatio);
    }

    [Fact]
    public void An_outage_on_one_meter_lowers_coverage_but_does_not_skew_pue()
    {
        var result = Hour(Constant(150, 0, 60), Constant(100, 0, 20).Concat(Constant(100, 50, 60)));
        Assert.Equal(1.5m, result.Pue);
        Assert.Equal(0.5m, result.CoverageRatio);
        Assert.False(result.IsComplete);
        Assert.Equal(50m, result.ItKwh);
    }

    [Fact]
    public void Readings_outside_the_window_only_count_up_to_its_edges()
    {
        var wide = Enumerable.Range(-5, 71).Select(m => new PowerReading(T0.AddMinutes(m).AddSeconds(30), 60m));
        Assert.Equal(60m, Hour(wide, wide).ItKwh);
    }

    [Fact]
    public void Negative_power_is_ignored() =>
        Assert.Equal(1.5m, Hour(Constant(150, 0, 60).Append(new(T0.AddSeconds(90), -999)), Constant(100, 0, 60)).Pue);
}
