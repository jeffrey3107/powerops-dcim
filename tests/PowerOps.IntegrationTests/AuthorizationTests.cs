using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PowerOps.Application;
using PowerOps.Domain;
using PowerOps.Infrastructure;

namespace PowerOps.IntegrationTests;

[Collection("app")]
public class AuthorizationTests(AppFixture app)
{
    private static readonly Guid Ottawa = DemoSeeder.OttawaId;
    private static readonly Guid OttawaRack = DemoSeeder.IdFor("ottawa/rack/R01");
    private static readonly Guid Unknown = Guid.NewGuid();

    // Requests that would fail for another reason, so a permitted role is shown by "not 401 or 403" without changing data.
    public static TheoryData<string, string, string> Writes => new()
    {
        { "POST", $"alerts/{Unknown}/acknowledgements", "Operator,Administrator" },
        { "POST", $"racks/{Unknown}/reservations", "CapacityPlanner,Administrator" },
        { "DELETE", $"reservations/{Unknown}", "CapacityPlanner,Administrator" },
        { "POST", "demo/scenarios", "Administrator" },
        { "PUT", "demo/simulator", "Administrator" },
        { "GET", "demo/simulator", "Administrator" },
        { "GET", "demo/pipeline", "Administrator" },
        { "POST", "demo/pipeline/invalid-reading", "Administrator" },
        { "POST", "demo/pipeline/replay", "Administrator" },
        { "GET", "demo/ticket-system", "Administrator" },
        { "PUT", "demo/ticket-system", "Administrator" },
        { "GET", $"audit?siteId={Ottawa}", "Administrator" },
    };

    [Theory, MemberData(nameof(Writes))]
    public async Task Each_restricted_route_allows_only_its_roles(string method, string path, string allowed)
    {
        (string User, string Role)[] users = [("admin", "Administrator"), ("planner", "CapacityPlanner"), ("operator.ottawa", "Operator"), ("viewer.west", "Viewer")];
        async Task<HttpStatusCode> Send(string? user)
        {
            var request = new HttpRequestMessage(new(method), "/api/v1/" + path);
            if (method is "POST" or "PUT") request.Content = JsonContent.Create(path.StartsWith("demo/scen") ? new { sensorId = Unknown, scenario = "Recover" } : (object)new { type = "Server" });
            return (await app.As(user).SendAsync(request)).StatusCode;
        }
        Assert.Equal(HttpStatusCode.Unauthorized, await Send(null));
        foreach (var (user, role) in users)
        {
            var refused = await Send(user) == HttpStatusCode.Forbidden;
            Assert.Equal((user, !allowed.Split(',').Contains(role)), (user, refused));
        }
    }

    [Fact]
    public void Every_route_that_changes_something_names_a_role_policy()
    {
        var open = app.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .Where(e => e.Metadata.GetMetadata<ControllerActionDescriptor>() is not null)
            .Where(e => e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Any(m => m != "GET"))
            .Where(e => !e.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(a => a.Policy is not null));
        Assert.Empty(open.Select(e => e.DisplayName));
    }

    [Fact]
    public async Task Racks_topology_and_reservations_of_another_site_look_like_they_do_not_exist()
    {
        foreach (var path in new[] { $"sites/{Ottawa}/power-topology", $"sites/{Ottawa}/capacity-forecast", $"racks/{OttawaRack}", $"racks/{OttawaRack}/capacity" })
        {
            Assert.Equal((path, HttpStatusCode.NotFound), (path, (await app.As("viewer.west").GetAsync("/api/v1/" + path)).StatusCode));
            Assert.Equal((path, HttpStatusCode.OK), (path, (await app.As("operator.ottawa").GetAsync("/api/v1/" + path)).StatusCode));
        }
    }

    private class Caller(params Guid[] sites) : ICurrentUser
    {
        public string Name => "caller";
        public Role Role => Role.Administrator;
        public Guid TenantId => DemoSeeder.TenantId;
        public IReadOnlyCollection<Guid> SiteIds => sites;
        public string CorrelationId => "test";
    }

    [Fact]
    public async Task A_site_of_another_tenant_stays_hidden_even_if_it_is_on_the_callers_list()
    {
        await using var db = app.NewDb();
        await using var tx = await db.Database.BeginTransactionAsync();
        var tenant = new Tenant { Id = Guid.NewGuid(), Name = "Other company" };
        var site = new Site { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = "Private", Region = "r", Timezone = "UTC" };
        var rack = new Rack { Id = Guid.NewGuid(), RoomId = Guid.NewGuid(), Label = "X", UsableHeightU = 42 };
        db.AddRange(tenant, site, new Room { Id = rack.RoomId, SiteId = site.Id, Name = "Room" }, rack);
        await db.SaveChangesAsync();

        var user = new Caller(site.Id, Ottawa);
        var scope = new SiteScope(db, user);
        var capacity = new CapacityQueries(db, scope, new SitePower(db), TimeProvider.System);
        await Assert.ThrowsAsync<NotFoundException>(() => capacity.TopologyAsync(site.Id, default));
        await Assert.ThrowsAsync<NotFoundException>(() => capacity.RackAsync(rack.Id, default));
        await Assert.ThrowsAsync<NotFoundException>(() => new AuditQueries(db, scope).ListAsync(site.Id, null, 1, 10, default));
        Assert.Equal([Ottawa], await scope.Sites.Select(s => s.Id).ToListAsync());
    }
}
