using PowerOps.Application;
using PowerOps.Domain;

namespace PowerOps.UnitTests;

public class AlertingTests
{
    private static readonly AlertRule Rule = new() { Threshold = 32, ResetThreshold = 28, ConsecutiveBreach = 3, ConsecutiveRecovery = 3 };

    private static List<AlertDecision> Run(params decimal[] values)
    {
        var state = new SensorRuleState();
        var active = false;
        return values.Select(v =>
        {
            var decision = state.Apply(Rule, v, active);
            active = decision switch { AlertDecision.Open => true, AlertDecision.Recover => false, _ => active };
            return decision;
        }).ToList();
    }

    [Fact]
    public void Opens_on_the_third_breach_in_a_row_and_only_once() =>
        Assert.Equal([AlertDecision.None, AlertDecision.None, AlertDecision.Open, AlertDecision.StillBreaching], Run(33, 33, 33, 33));

    [Fact]
    public void A_normal_reading_restarts_the_count() => Assert.DoesNotContain(AlertDecision.Open, Run(33, 33, 25, 33, 33));

    [Fact]
    public void A_reading_exactly_at_the_threshold_is_a_breach() => Assert.Equal(AlertDecision.Open, Run(32, 32, 32)[^1]);

    [Fact]
    public void Recovers_only_after_three_readings_below_the_reset_level() =>
        Assert.Equal(AlertDecision.Recover, Run(33, 33, 33, 27, 27, 27)[^1]);

    [Fact]
    public void Hovering_between_reset_and_threshold_does_not_recover_or_flap()
    {
        var decisions = Run(33, 33, 33, 30, 30, 30, 30, 27, 27, 30, 27, 27);
        Assert.Single(decisions, AlertDecision.Open);
        Assert.DoesNotContain(AlertDecision.Recover, decisions);
    }

    [Fact]
    public void Acknowledging_twice_or_after_recovery_is_a_conflict()
    {
        var alert = NewAlert();
        alert.Acknowledge("op", null, DateTime.UtcNow);
        Assert.Equal(AlertStatus.Acknowledged, alert.Status);
        Assert.Throws<ConflictException>(() => alert.Acknowledge("op", null, DateTime.UtcNow));
        alert.Recover(20, "°C", DateTime.UtcNow);
        Assert.Throws<ConflictException>(() => alert.Acknowledge("op", null, DateTime.UtcNow));
        Assert.Equal(["Opened", "Acknowledged", "Recovered"], alert.Events.Select(e => e.Transition));
    }

    private static Alert NewAlert() => Alert.Open(new Sensor { Unit = "°C", DisplayName = "Rack" }, Rule, 33, DateTime.UtcNow);
}

public class FreshnessTests
{
    private static readonly DateTime Now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(0, false)]
    [InlineData(120, false)]
    [InlineData(121, true)]
    public void Stale_after_two_missed_intervals(int secondsAgo, bool stale) =>
        Assert.Equal(stale, Freshness.IsStale(Now.AddSeconds(-secondsAgo), 60, Now));

    [Fact]
    public void Never_reported_is_stale() => Assert.True(Freshness.IsStale(null, 60, Now));

    [Fact]
    public void Older_observations_do_not_replace_newer_ones()
    {
        var latest = new LatestMeasurement { ObservedAtUtc = Now, EventId = new Guid("00000000-0000-0000-0000-000000000005") };
        Assert.False(latest.IsSupersededBy(Now.AddSeconds(-1), Guid.NewGuid()));
        Assert.True(latest.IsSupersededBy(Now.AddSeconds(1), Guid.Empty));
        Assert.True(latest.IsSupersededBy(Now, new Guid("00000000-0000-0000-0000-000000000006")));
        Assert.False(latest.IsSupersededBy(Now, latest.EventId));
    }
}

public class RackSpaceTests
{
    [Fact]
    public void An_empty_rack_is_one_block() => Assert.Equal(42, RackSpace.LargestFreeBlock(42, []));

    [Fact]
    public void Finds_the_largest_gap_not_the_total() => Assert.Equal(4, RackSpace.LargestFreeBlock(20, [(1, 5), (10, 2), (15, 4)]));

    [Fact]
    public void Counts_the_space_above_the_last_device() => Assert.Equal(40, RackSpace.LargestFreeBlock(42, [(1, 2)]));

    [Fact]
    public void A_full_rack_has_none() => Assert.Equal(0, RackSpace.LargestFreeBlock(4, [(1, 2), (3, 2)]));
}

public class SimulatedSignalTests
{
    private static readonly DateTime Now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void The_same_sensor_and_time_always_give_the_same_event()
    {
        var sensor = new Sensor { Id = Guid.NewGuid(), Unit = "kW", DisplayName = "x", MetricType = MetricType.RackPower, NominalValue = 5 };
        Assert.Equal(SimulatedSignal.ReadingAt(sensor, null, Now), SimulatedSignal.ReadingAt(sensor, null, Now));
        Assert.NotEqual(SimulatedSignal.EventIdFor(sensor.Id, Now), SimulatedSignal.EventIdFor(sensor.Id, Now.AddSeconds(1)));
    }

    [Fact]
    public void A_suppressed_sensor_is_silent_only_after_it_was_suppressed()
    {
        var sensor = new Sensor { Id = Guid.NewGuid(), Unit = "kW", DisplayName = "x", NominalValue = 5, SimulationMode = SimulationMode.Suppressed, SimulationModeSinceUtc = Now };
        Assert.Null(SimulatedSignal.ReadingAt(sensor, null, Now));
        Assert.NotNull(SimulatedSignal.ReadingAt(sensor, null, Now.AddSeconds(-1)));
    }
}
