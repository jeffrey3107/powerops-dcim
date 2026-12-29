using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using PowerOps.Application;
using PowerOps.Domain;
using PowerOps.Infrastructure;
using static PowerOps.IntegrationTests.AppFixture;

namespace PowerOps.IntegrationTests;

/// <summary>A database of its own, because these tests change how full the racks are.</summary>
[CollectionDefinition("capacity")]
public class CapacityCollection : ICollectionFixture<AppFixture>;

[Collection("capacity")]
public class ReservationTests(AppFixture app)
{
    private static Guid RackId(string site, string label) => DemoSeeder.IdFor($"{site}/rack/{label}");

    private static object Body(int startU, int heightU = 1, decimal kw = 0.1m, decimal kg = 5, int days = 7, string name = "new-srv") =>
        new { name, type = "Server", startU, heightU, ratedPowerKw = kw, weightKg = kg, holdDays = days, reason = "Test growth" };

    private Task<HttpResponseMessage> Reserve(Guid rack, object body, string? key = null, string user = "planner")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/racks/{rack}/reservations") { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return app.As(user).SendAsync(request);
    }

    private static async Task<ReservationDto> Read(HttpResponseMessage r) => (await r.Content.ReadFromJsonAsync<ReservationDto>(Json))!;

    [Fact]
    public async Task Ten_requests_for_the_same_slot_at_once_give_one_reservation()
    {
        var rack = RackId("west", "R02");
        // Different start positions that all include U30, so the unique index on start position cannot be what saves us.
        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => Reserve(rack, Body(26 + i % 5, 5))));

        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(9, results.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        await using var db = app.NewDb();
        Assert.Equal(1, await db.Placements.CountAsync(p => p.RackId == rack && p.StartU <= 30 && p.StartU + p.HeightU > 30));
        // A refused request leaves nothing behind.
        var made = await db.Reservations.SingleAsync(r => r.RackId == rack);
        Assert.Equal(1, await db.Assets.CountAsync(a => a.SiteId == made.SiteId && a.Name == "new-srv" && db.Placements.Any(p => p.AssetId == a.Id && p.RackId == rack)));
        Assert.Equal(1, await db.AuditRecords.CountAsync(a => a.Resource == $"reservation/{made.Id}"));
    }

    [Fact]
    public async Task Two_racks_cannot_both_take_the_last_of_a_shared_ups()
    {
        var ups = DemoSeeder.IdFor("ottawa/node/UPS B");
        await using var db = app.NewDb();
        var allocated = await db.Placements.Where(p => p.Rack!.Room!.SiteId == DemoSeeder.OttawaId).SumAsync(p => p.Asset!.RatedPowerKw);
        await db.PowerNodes.Where(n => n.Id == ups).ExecuteUpdateAsync(s => s.SetProperty(n => n.RatedCapacityKw, allocated + 1.5m));
        try
        {
            // Each fits alone, and the racks do not overlap. Only a lock wider than one rack can catch this.
            var results = await Task.WhenAll(Reserve(RackId("ottawa", "R01"), Body(40, 1, 1)), Reserve(RackId("ottawa", "R03"), Body(42, 1, 1)));
            Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
            var refused = Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
            Assert.Contains("OTT UPS B when feed A is lost", await refused.Content.ReadAsStringAsync());
        }
        finally { await db.PowerNodes.Where(n => n.Id == ups).ExecuteUpdateAsync(s => s.SetProperty(n => n.RatedCapacityKw, 40m)); }
    }

    [Fact]
    public async Task Free_space_is_not_enough_when_one_feed_could_not_carry_the_load()
    {
        var rack = RackId("west", "R04");
        var detail = await app.GetAsync<RackDetailDto>("planner", $"/api/v1/racks/{rack}");
        Assert.True(detail.Capacity.LargestFreeBlockU >= 20);
        Assert.Equal(0.8m, detail.Capacity.PowerHeadroomKw);

        var refused = await Reserve(rack, Body(30, 1, 0.81m));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("is lost", await refused.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, (await Reserve(rack, Body(30, 1, 0.8m))).StatusCode);
    }

    [Fact]
    public async Task Retrying_with_the_same_key_returns_the_first_result()
    {
        var rack = RackId("west", "R03");
        var body = Body(41);
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Reserve(rack, body, "retry-1")));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(4, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Single((await Task.WhenAll(results.Select(Read))).Select(r => r.Id).Distinct());

        Assert.Equal(HttpStatusCode.Conflict, (await Reserve(rack, Body(42), "retry-1")).StatusCode);
        // Keys belong to the person who sent them.
        Assert.Equal(HttpStatusCode.Created, (await Reserve(rack, Body(42), "retry-1", "admin")).StatusCode);
    }

    [Fact]
    public async Task Cancelling_frees_the_slot_once_and_is_audited()
    {
        var rack = RackId("west", "R01");
        var made = await Read(await Reserve(rack, Body(38, 2)));
        Assert.Contains((await app.GetAsync<RackDetailDto>("viewer.west", $"/api/v1/racks/{rack}")).Placements,
            p => p.Id == made.Id && p.State == PlacementState.Reserved && p.ReservedBy == "planner" && p.Reason == "Test growth");

        var cancels = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => app.As("planner").DeleteAsync($"/api/v1/reservations/{made.Id}")));
        Assert.Single(cancels, r => r.StatusCode == HttpStatusCode.NoContent);
        Assert.Equal(3, cancels.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(HttpStatusCode.Created, (await Reserve(rack, Body(38, 2))).StatusCode);

        var audit = await app.GetAsync<Page<AuditDto>>("admin", $"/api/v1/audit?siteId={DemoSeeder.WestId}&action=reservation&pageSize=100");
        Assert.Equal(["reservation.cancelled", "reservation.created"], audit.Items.Where(a => a.Resource == $"reservation/{made.Id}").Select(a => a.Action));
    }

    [Fact]
    public async Task An_expired_reservation_gives_its_slot_back()
    {
        var rack = RackId("west", "R01");
        var made = await Read(await Reserve(rack, Body(35)));
        await using var db = app.NewDb();
        var past = DateTime.UtcNow.AddMinutes(-1);
        await db.Placements.Where(p => p.Id == made.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.ReservedUntilUtc, past));
        await db.Reservations.Where(r => r.Id == made.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.ExpiresUtc, past));

        Assert.DoesNotContain((await app.GetAsync<RackDetailDto>("planner", $"/api/v1/racks/{rack}")).Placements, p => p.Id == made.Id);
        Assert.Equal(HttpStatusCode.Created, (await Reserve(rack, Body(35))).StatusCode);
        Assert.Equal(ReservationStatus.Expired, (await db.Reservations.AsNoTracking().SingleAsync(r => r.Id == made.Id)).Status);
        Assert.Equal("system", (await db.AuditRecords.SingleAsync(a => a.Resource == $"reservation/{made.Id}" && a.Action == "reservation.expired")).Actor);
    }

    [Fact]
    public async Task Bad_requests_are_refused_with_the_field_named()
    {
        var rack = RackId("west", "R02");
        (object Body, string Field)[] cases =
        [
            (Body(42, 2), "startU"), (Body(0), "startU"), (Body(20, 0), "heightU"), (Body(20, kw: 0), "ratedPowerKw"),
            (Body(20, kg: -1), "weightKg"), (Body(20, days: 91), "holdDays"), (Body(20, name: " "), "name"),
        ];
        foreach (var (body, field) in cases)
        {
            var response = await Reserve(rack, body);
            Assert.Equal((field, HttpStatusCode.BadRequest), (field, response.StatusCode));
            Assert.Contains($"\"{field}\"", await response.Content.ReadAsStringAsync());
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await app.As("planner").PostAsJsonAsync($"/api/v1/racks/{rack}/reservations", Body(20))).StatusCode);
    }

    [Fact]
    public async Task Topology_shows_each_feed_carrying_everything_when_the_other_is_lost()
    {
        var topology = await app.GetAsync<TopologyDto>("viewer.west", $"/api/v1/sites/{DemoSeeder.WestId}/power-topology");
        var design = topology.Racks.Sum(r => r.DesignKw);
        var upsA = topology.Nodes.Single(n => n is { Kind: PowerNodeKind.Ups, Feed: PowerFeed.A });
        Assert.Equal((design / 2, null, design), (upsA.NormalKw, upsA.FeedALostKw, upsA.FeedBLostKw));
        Assert.Equal(13, topology.Nodes.Count);
        Assert.Equal(12, topology.Links.Count);
        Assert.Equal(3, topology.Nodes.Count(n => n.Measured?.Kw > 0));
    }
}
