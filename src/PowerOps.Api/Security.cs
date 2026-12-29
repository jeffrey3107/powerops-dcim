using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using PowerOps.Application;
using PowerOps.Infrastructure;

namespace PowerOps.Api;

public static class Policies
{
    public const string Operate = nameof(Operate);
    public const string Plan = nameof(Plan);
    public const string Administer = nameof(Administer);
}

public record DemoIdentity(string Name, Role Role, Guid[] SiteIds);

/// <summary>
/// Development only. Trusts the X-Demo-User header, so it proves nothing about who is calling.
/// What it does exercise is the real part: role policies and site scoping based on server-side data.
/// With OIDC, a JWT bearer handler replaces this class and nothing else changes.
/// </summary>
public class DemoAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public new const string Scheme = "Demo";
    public const string Header = "X-Demo-User";

    public static readonly DemoIdentity[] Identities =
    [
        new("admin", Role.Administrator, [DemoSeeder.OttawaId, DemoSeeder.WestId]),
        new("planner", Role.CapacityPlanner, [DemoSeeder.OttawaId, DemoSeeder.WestId]),
        new("operator.ottawa", Role.Operator, [DemoSeeder.OttawaId]),
        new("viewer.west", Role.Viewer, [DemoSeeder.WestId]),
    ];

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (CallerName() is not { } name) return Task.FromResult(AuthenticateResult.NoResult());
        if (Identities.FirstOrDefault(i => i.Name == name) is not { } identity)
            return Task.FromResult(AuthenticateResult.Fail("Unknown demo user."));
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, identity.Name), new(ClaimTypes.Role, identity.Role.ToString()), new("tenant", DemoSeeder.TenantId.ToString()),
        };
        claims.AddRange(identity.SiteIds.Select(id => new Claim("site", id.ToString())));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme)));
    }

    /// <summary>
    /// Browsers cannot set headers on a WebSocket, so the SignalR client sends its token as "access_token" instead.
    /// That is accepted for the hub only, the same way a JWT would be.
    /// </summary>
    private string? CallerName()
    {
        if (Request.Headers.TryGetValue(Header, out var name)) return name;
        if (!Request.Path.StartsWithSegments(LiveHub.Path)) return null;
        if (Request.Query.TryGetValue("access_token", out var token)) return token;
        return Request.Headers.Authorization.ToString() is var bearer && bearer.StartsWith("Bearer ") ? bearer["Bearer ".Length..] : null;
    }
}

public class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    private HttpContext Http => accessor.HttpContext ?? throw new InvalidOperationException("There is no request.");
    private ClaimsUser User => new(Http.User, Http.TraceIdentifier);
    public string Name => User.Name;
    public Role Role => User.Role;
    public Guid TenantId => User.TenantId;
    public IReadOnlyCollection<Guid> SiteIds => User.SiteIds;
    public string CorrelationId => User.CorrelationId;
}

/// <summary>Reads the caller from claims. Shared by HTTP requests and SignalR connections, so both follow the same rules.</summary>
public class ClaimsUser(ClaimsPrincipal principal, string correlationId) : ICurrentUser
{
    public string Name => principal.FindFirstValue(ClaimTypes.Name)!;
    public Role Role => Enum.Parse<Role>(principal.FindFirstValue(ClaimTypes.Role)!);
    public Guid TenantId => Guid.Parse(principal.FindFirstValue("tenant")!);
    public IReadOnlyCollection<Guid> SiteIds => principal.FindAll("site").Select(c => Guid.Parse(c.Value)).ToArray();
    public string CorrelationId => correlationId;
}
