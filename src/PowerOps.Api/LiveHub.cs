using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using PowerOps.Application;

namespace PowerOps.Api;

/// <summary>One group per site. Clients ask to watch a site and the server decides, so knowing a site id is not enough.</summary>
[Authorize]
public class LiveHub(IPowerOpsDb db) : Hub
{
    public const string Path = "/hubs/live";
    public static string GroupFor(Guid siteId) => $"site:{siteId:N}";

    public async Task WatchSite(Guid siteId)
    {
        // The hub has no per-call HttpContext, so the user comes from the connection.
        var scope = new SiteScope(db, new ClaimsUser(Context.User!, Context.ConnectionId));
        if (!await scope.AllowsAsync(siteId, Context.ConnectionAborted)) throw new HubException("Site was not found.");
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupFor(siteId), Context.ConnectionAborted);
    }
}

public class SignalRNotifier(IHubContext<LiveHub> hub) : ILiveNotifier
{
    public Task SendAsync(LiveEvent change, CancellationToken ct) =>
        hub.Clients.Group(LiveHub.GroupFor(change.SiteId)).SendAsync("changed", change, ct);
}
