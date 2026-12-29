using Microsoft.EntityFrameworkCore;
using PowerOps.Application;
using PowerOps.Domain;
using static PowerOps.IntegrationTests.AppFixture;

namespace PowerOps.IntegrationTests;

[Collection("app")]
public class IngestionTests(AppFixture app)
{
    private static readonly DateTime T0 = DateTime.UtcNow.AddMinutes(-30);

    [Fact]
    public async Task The_same_event_sent_ten_times_at_once_is_stored_once()
    {
        var sensor = await app.NewSensorAsync();
        var reading = Read(sensor, 40, T0);
        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => app.IngestAsync(reading)));

        Assert.Single(results, r => r.Outcome == IngestOutcome.Accepted);
        Assert.Equal(9, results.Count(r => r.Outcome == IngestOutcome.Duplicate));
        await using var db = app.NewDb();
        Assert.Equal(1, await db.TelemetrySamples.CountAsync(s => s.SensorId == sensor.Id));
        // A replay must not count towards the three breaches that open an alert.
        Assert.Equal(1, (await db.SensorRuleStates.SingleAsync(s => s.SensorId == sensor.Id)).BreachCount);
    }

    [Fact]
    public async Task A_late_reading_is_kept_but_does_not_change_the_current_value_or_alert_state()
    {
        var sensor = await app.NewSensorAsync();
        await app.IngestAsync(Read(sensor, 24, T0.AddMinutes(5)));
        for (var i = 0; i < 4; i++)
            Assert.Equal(IngestOutcome.AcceptedLate, (await app.IngestAsync(Read(sensor, 40, T0.AddMinutes(i)))).Outcome);

        await using var db = app.NewDb();
        Assert.Equal(24, (await db.LatestMeasurements.SingleAsync(l => l.SensorId == sensor.Id)).Value);
        Assert.Equal(5, await db.TelemetrySamples.CountAsync(s => s.SensorId == sensor.Id));
        Assert.False(await db.Alerts.AnyAsync(a => a.SensorId == sensor.Id));
    }

    [Fact]
    public async Task A_sustained_breach_opens_one_alert_which_recovers_and_can_open_again()
    {
        var sensor = await app.NewSensorAsync();
        var minute = 0;
        async Task Send(decimal value, int times) { for (var i = 0; i < times; i++) await app.IngestAsync(Read(sensor, value, T0.AddMinutes(minute++))); }

        await Send(35, 6);
        await using (var db = app.NewDb())
            Assert.Equal(AlertStatus.Open, (await db.Alerts.SingleAsync(a => a.SensorId == sensor.Id)).Status);
        await Send(24, 3);
        await using (var db = app.NewDb())
            Assert.Equal(AlertStatus.Recovered, (await db.Alerts.SingleAsync(a => a.SensorId == sensor.Id)).Status);
        await Send(35, 3);
        await using (var db = app.NewDb())
            Assert.Equal(2, await db.Alerts.CountAsync(a => a.SensorId == sensor.Id));
    }

    [Fact]
    public async Task The_database_refuses_a_second_active_alert_for_the_same_condition()
    {
        var sensor = await app.NewSensorAsync();
        await using var db = app.NewDb();
        var rule = await db.AlertRules.FirstAsync(r => r.SiteId == sensor.SiteId && r.MetricType == sensor.MetricType);
        db.Alerts.AddRange(Alert.Open(sensor, rule, 40, T0), Alert.Open(sensor, rule, 41, T0));
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Malformed_readings_are_rejected_with_a_reason_and_not_stored()
    {
        var sensor = await app.NewSensorAsync(MetricType.PduPower);
        var good = Read(sensor, 5, T0);
        Reading[] bad = [good with { Unit = "W" }, good with { MetricType = MetricType.ItPower }, good with { Value = -1 }, good with { Value = 2_000_000 },
            good with { ObservedAtUtc = DateTime.UtcNow.AddHours(1) }, good with { EventId = Guid.Empty }, good with { SensorId = Guid.NewGuid() }];
        foreach (var reading in bad)
        {
            var result = await app.IngestAsync(reading);
            Assert.Equal(IngestOutcome.Rejected, result.Outcome);
            Assert.False(string.IsNullOrEmpty(result.Reason));
        }
        await using var db = app.NewDb();
        Assert.False(await db.TelemetrySamples.AnyAsync(s => s.SensorId == sensor.Id));
    }
}
