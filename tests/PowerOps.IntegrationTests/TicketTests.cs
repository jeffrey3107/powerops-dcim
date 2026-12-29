using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PowerOps.Api.Controllers;
using PowerOps.Application;
using PowerOps.Domain;
using PowerOps.Infrastructure;

namespace PowerOps.IntegrationTests;

/// <summary>The real background worker does the syncing here, against the simulated ticketing system.</summary>
[Collection("app")]
public class TicketTests(AppFixture app)
{
    private async Task SetModeAsync(TicketSystemMode mode) =>
        (await app.As("admin").PutAsJsonAsync("/api/v1/demo/ticket-system", new TicketSystemDto(mode), AppFixture.Json)).EnsureSuccessStatusCode();

    private async Task<Guid> BreachAsync(Sensor sensor)
    {
        var start = DateTime.UtcNow.AddMinutes(-10);
        for (var i = 0; i < 3; i++) await app.IngestAsync(AppFixture.Read(sensor, 40, start.AddSeconds(i)));
        await using var db = app.NewDb();
        return (await db.Alerts.SingleAsync(a => a.SensorId == sensor.Id)).Id;
    }

    private async Task RecoverAsync(Sensor sensor)
    {
        for (var i = 0; i < 3; i++) await app.IngestAsync(AppFixture.Read(sensor, 20, DateTime.UtcNow.AddMinutes(-5).AddSeconds(i)));
    }

    private async Task<Ticket> WaitAsync(Guid alertId, Func<Ticket, bool> until)
    {
        for (var i = 0; ; i++)
        {
            await using var db = app.NewDb();
            var ticket = await db.Tickets.AsNoTracking().SingleAsync(t => t.AlertId == alertId);
            if (until(ticket)) return ticket;
            Assert.True(i < 150, $"Still {ticket.State} after 15 s, {ticket.FailedAttempts} failures, {ticket.LastError}");
            await Task.Delay(100);
        }
    }

    private async Task<SimulatedTicket> OnlyOutsideTicketAsync(Guid alertId)
    {
        await using var db = app.NewDb();
        return await db.SimulatedTickets.SingleAsync(t => t.Reference == Ticket.ReferenceFor(alertId));
    }

    [Fact]
    public async Task An_alert_opens_one_ticket_and_recovery_closes_it()
    {
        var sensor = await app.NewSensorAsync();
        var alertId = await BreachAsync(sensor);
        var open = await WaitAsync(alertId, t => t.State == TicketState.Open);
        Assert.Equal((await OnlyOutsideTicketAsync(alertId)).Number, open.Number);
        var shown = (await app.GetAsync<Page<AlertDto>>("admin", $"/api/v1/alerts?siteId={sensor.SiteId}&pageSize=100")).Items.Single(a => a.Id == alertId);
        Assert.Equal(new TicketDto(open.Number, TicketState.Open, 0, null), shown.Ticket);

        await RecoverAsync(sensor);
        await WaitAsync(alertId, t => t.State == TicketState.Closed);
        Assert.True((await OnlyOutsideTicketAsync(alertId)).IsClosed);
    }

    [Fact]
    public async Task A_lost_reply_does_not_create_a_second_ticket()
    {
        await SetModeAsync(TicketSystemMode.LosesReplies);
        try
        {
            var alertId = await BreachAsync(await app.NewSensorAsync());
            await WaitAsync(alertId, t => t is { FailedAttempts: 1, Number: null });
            var outside = await OnlyOutsideTicketAsync(alertId);
            var ticket = await WaitAsync(alertId, t => t.State == TicketState.Open);
            Assert.Equal(outside.Number, ticket.Number);
            await OnlyOutsideTicketAsync(alertId);
        }
        finally { await SetModeAsync(TicketSystemMode.Working); }
    }

    [Fact]
    public async Task An_alert_that_recovers_during_an_outage_still_gets_its_ticket_opened_and_closed()
    {
        await SetModeAsync(TicketSystemMode.Down);
        try
        {
            var sensor = await app.NewSensorAsync();
            var alertId = await BreachAsync(sensor);
            Assert.Equal("The ticketing system is not available.", (await WaitAsync(alertId, t => t.FailedAttempts > 0)).LastError);
            await RecoverAsync(sensor);
            await SetModeAsync(TicketSystemMode.Working);
            var ticket = await WaitAsync(alertId, t => t.State == TicketState.Closed);
            Assert.Null(ticket.LastError);
            Assert.True((await OnlyOutsideTicketAsync(alertId)).IsClosed);
        }
        finally { await SetModeAsync(TicketSystemMode.Working); }
    }

    [Fact]
    public async Task Two_workers_asking_at_once_get_one_ticket()
    {
        var system = app.Services.GetRequiredService<ITicketSystem>();
        var request = new TicketRequest($"test-{Guid.NewGuid():N}", "x", AlertSeverity.Warning);
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ => { try { return await system.OpenAsync(request, default); } catch (TicketSystemException) { return null; } }));
        await using var db = app.NewDb();
        var only = await db.SimulatedTickets.SingleAsync(t => t.Reference == request.Reference);
        Assert.Equal([only.Number], answers.OfType<string>().Distinct());
    }

    [Fact]
    public async Task The_forecast_uses_seeded_history_and_todays_real_load()
    {
        var forecast = await app.GetAsync<ForecastDto>("admin", $"/api/v1/sites/{DemoSeeder.OttawaId}/capacity-forecast");
        Assert.Equal(91, forecast.Days.Count);
        Assert.False(forecast.Days[^1].IsSynthetic);
        Assert.All(forecast.Days.SkipLast(1), d => Assert.True(d.IsSynthetic));
        var overview = await app.GetAsync<OverviewDto>("admin", $"/api/v1/sites/{DemoSeeder.OttawaId}/overview");
        Assert.Equal(overview.Capacity.UsableKw, forecast.UsableKw);
        Assert.True(forecast.Trend!.FullOn > forecast.Days[^1].Day);
        Assert.True(forecast.Trend.Earliest <= forecast.Trend.FullOn && forecast.Trend.FullOn <= forecast.Trend.Latest);
    }

    [Fact]
    public async Task Recording_capacity_twice_in_a_day_keeps_one_row()
    {
        for (var i = 0; i < 2; i++)
        {
            await using var scope = app.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<CapacityRecorder>().RecordAsync(default);
        }
        await using var db = app.NewDb();
        Assert.Equal(1, await db.CapacityDays.CountAsync(d => d.SiteId == DemoSeeder.OttawaId && !d.IsSynthetic));
    }
}
