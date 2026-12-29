using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using PowerOps.Application;
using PowerOps.Domain;
using PowerOps.Infrastructure;
using static PowerOps.IntegrationTests.AppFixture;

namespace PowerOps.IntegrationTests;

[Collection("app")]
public class ApiTests(AppFixture app)
{
    private static readonly Guid Ottawa = DemoSeeder.OttawaId, West = DemoSeeder.WestId;

    [Fact]
    public async Task Seeding_again_adds_no_inventory_or_alerts()
    {
        async Task<int[]> Count()
        {
            await using var db = app.NewDb();
            return [await db.Sites.CountAsync(), await db.Racks.CountAsync(), await db.Assets.CountAsync(), await db.Placements.CountAsync(),
                await db.PowerNodes.CountAsync(), await db.PowerConnections.CountAsync(), await db.AlertRules.CountAsync()];
        }
        var before = await Count();
        await using (var db = app.NewDb()) await new DemoSeeder(db, TimeProvider.System).SeedAsync();
        Assert.Equal(before, await Count());
        Assert.Equal([2, 8, 60], before[..3]);
    }

    [Fact]
    public async Task Overview_energy_comes_from_the_two_site_meters_only()
    {
        var overview = await app.GetAsync<OverviewDto>("admin", $"/api/v1/sites/{Ottawa}/overview");
        Assert.InRange(overview.Energy.Pue!.Value, 1.47m, 1.53m);
        Assert.True(overview.Energy.IsComplete);

        // Racks are the same power measured downstream. They must match the IT meter, not add to it.
        await using var db = app.NewDb();
        var racks = await (from s in db.Sensors where s.SiteId == Ottawa && s.MetricType == MetricType.RackPower
                           join l in db.LatestMeasurements on s.Id equals l.SensorId select l.Value).SumAsync();
        Assert.InRange(overview.ItPower.Kw!.Value, racks - 0.01m, racks + 0.01m);
    }

    [Fact]
    public async Task Each_site_has_its_own_figures_and_silence_is_reported_as_stale()
    {
        var ottawa = await app.GetAsync<OverviewDto>("admin", $"/api/v1/sites/{Ottawa}/overview");
        var west = await app.GetAsync<OverviewDto>("admin", $"/api/v1/sites/{West}/overview");
        Assert.NotEqual(ottawa.ItPower.Kw, west.ItPower.Kw);
        Assert.Equal(1, ottawa.Freshness.Stale);
    }

    [Fact]
    public async Task A_period_with_no_telemetry_has_no_pue()
    {
        var energy = await app.GetAsync<EnergySeriesDto>("admin", $"/api/v1/sites/{Ottawa}/energy?from=2020-01-01T00:00:00Z&to=2020-01-01T04:00:00Z");
        Assert.Null(energy.Summary.Pue);
        Assert.Equal(0, energy.Summary.CoverageRatio);
        Assert.All(energy.Points, p => Assert.Null(p.ItKw));
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("nobody", HttpStatusCode.Unauthorized)]
    [InlineData("viewer.west", HttpStatusCode.NotFound)]
    [InlineData("operator.ottawa", HttpStatusCode.OK)]
    public async Task Every_site_route_enforces_sign_in_and_site_scope(string? user, HttpStatusCode expected)
    {
        await using var db = app.NewDb();
        var sensor = await db.Sensors.FirstAsync(s => s.SiteId == Ottawa);
        var alert = await db.Alerts.FirstAsync(a => a.SiteId == Ottawa);
        string[] paths = [$"sites/{Ottawa}/overview", $"sites/{Ottawa}/energy", $"sites/{Ottawa}/racks", $"sites/{Ottawa}/sensors",
            $"assets?siteId={Ottawa}", $"alerts?siteId={Ottawa}", $"alerts/{alert.Id}/events", $"sensors/{sensor.Id}/telemetry"];
        foreach (var path in paths)
            Assert.Equal((path, expected), (path, (await app.As(user).GetAsync("/api/v1/" + path)).StatusCode));
    }

    [Fact]
    public async Task Users_only_see_their_own_sites() =>
        Assert.Equal(["West Lab"], (await app.GetAsync<List<SiteDto>>("viewer.west", "/api/v1/sites")).Select(s => s.Name));

    [Fact]
    public async Task Only_operators_can_acknowledge_and_it_is_audited_once()
    {
        var sensor = await app.NewSensorAsync();
        for (var i = 0; i < 3; i++) await app.IngestAsync(Read(sensor, 40, DateTime.UtcNow.AddMinutes(-10 + i)));
        await using var db = app.NewDb();
        var path = $"/api/v1/alerts/{(await db.Alerts.SingleAsync(a => a.SensorId == sensor.Id)).Id}";

        Task<HttpResponseMessage> Ack(string user) => app.As(user).PostAsJsonAsync(path + "/acknowledgements", new { reason = "Looking" });
        Assert.Equal(HttpStatusCode.Forbidden, (await Ack("viewer.west")).StatusCode);
        // Right role, wrong site.
        Assert.Equal(HttpStatusCode.NotFound, (await Ack("operator.ottawa")).StatusCode);

        var racing = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Ack("admin")));
        Assert.Single(racing, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Equal(4, racing.Count(r => r.StatusCode == HttpStatusCode.Conflict));

        var events = await app.GetAsync<List<AlertEventDto>>("admin", path + "/events");
        Assert.Equal(["Opened", "Acknowledged"], events.Select(e => e.Transition));
        Assert.Equal(("admin", "Looking"), (events[1].Actor, events[1].Reason));
        var resource = path.Replace("/api/v1/alerts/", "alert/");
        Assert.Equal(1, await db.AuditRecords.CountAsync(a => a.Resource == resource && a.Actor == "admin"));
    }

    [Theory]
    [InlineData("assets?siteId={0}&limit=0")]
    [InlineData("assets?siteId={0}&limit=101")]
    [InlineData("assets?siteId={0}&type=Toaster")]
    [InlineData("alerts?siteId={0}&page=0")]
    [InlineData("sites/{0}/energy?from=2020-01-01T00:00:00Z")]
    [InlineData("sites/{0}/energy?from=2020-01-02T00:00:00Z&to=2020-01-01T00:00:00Z")]
    public async Task Bad_input_gets_a_400_problem(string path)
    {
        var response = await app.As("admin").GetAsync("/api/v1/" + string.Format(path, Ottawa));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Asset_pages_cover_every_asset_exactly_once()
    {
        var seen = new List<string>();
        string? cursor = null;
        do
        {
            var page = await app.GetAsync<CursorPage<AssetDto>>("admin", $"/api/v1/assets?siteId={Ottawa}&limit=7&cursor={cursor}");
            seen.AddRange(page.Items.Select(a => a.ExternalId));
            cursor = page.NextCursor;
        } while (cursor is not null);
        Assert.Equal(30, seen.Count);
        Assert.Equal(30, seen.Distinct().Count());
    }

    [Fact]
    public async Task Scenarios_need_an_administrator()
    {
        var sensor = await app.NewSensorAsync();
        async Task<HttpStatusCode> Run(string user) => (await app.As(user).PostAsJsonAsync("/api/v1/demo/scenarios", new { sensorId = sensor.Id, scenario = "Breach" })).StatusCode;
        Assert.Equal(HttpStatusCode.Forbidden, await Run("viewer.west"));
        Assert.Equal(HttpStatusCode.OK, await Run("admin"));
    }
}
