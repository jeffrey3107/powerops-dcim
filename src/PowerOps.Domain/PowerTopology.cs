namespace PowerOps.Domain;

public enum PowerScenario { Normal, FeedALost, FeedBLost }

/// <param name="NodeKw">Design load on each node that still has supply. Nodes without supply are absent.</param>
/// <param name="UnservedRacks">Racks with equipment but no working feed.</param>
public record PowerLoads(IReadOnlyDictionary<Guid, decimal> NodeKw, IReadOnlySet<Guid> UnservedRacks);

/// <summary>How much more a rack can take, and what stops it taking more.</summary>
public record PowerHeadroom(decimal Kw, string LimitedBy, PowerScenario Scenario);

/// <summary>
/// The path from the utility to each rack. A rack shares its load equally between its working feeds,
/// so losing one feed moves all of its load to the other. Load is carried up every step of the path,
/// because the rack feed can have room when the UPS above it does not.
/// </summary>
public class PowerTopology
{
    public static readonly PowerScenario[] Scenarios = Enum.GetValues<PowerScenario>();

    private readonly Dictionary<Guid, PowerNode> _nodes;
    private readonly Dictionary<Guid, Guid> _parent = [];
    private readonly ILookup<Guid, PowerNode> _rackFeeds;

    public PowerTopology(IEnumerable<PowerNode> nodes, IEnumerable<PowerConnection> connections)
    {
        _nodes = nodes.ToDictionary(n => n.Id);
        _rackFeeds = _nodes.Values.Where(n => n.Kind == PowerNodeKind.RackFeed && n.RackId is not null).ToLookup(n => n.RackId!.Value);
        foreach (var c in connections.Where(c => c.Enabled))
        {
            if (!_nodes.TryGetValue(c.SourceNodeId, out var source) || !_nodes.TryGetValue(c.TargetNodeId, out var target) || source.SiteId != target.SiteId)
                throw new ConflictException("The power model links nodes that are not in the same site.");
            if (!_parent.TryAdd(target.Id, source.Id))
                throw new ConflictException($"The power model gives {target.Name} more than one source, which is not supported.");
        }
        foreach (var node in _nodes.Values)
        {
            var steps = 0;
            for (var id = node.Id; _parent.TryGetValue(id, out id);)
                if (++steps > _nodes.Count) throw new ConflictException("The power model contains a loop.");
        }
    }

    public PowerLoads Loads(PowerScenario scenario, IReadOnlyDictionary<Guid, decimal> rackKw)
    {
        var load = _nodes.Values.Where(n => LivePath(n, scenario) is not null).ToDictionary(n => n.Id, _ => 0m);
        var unserved = new HashSet<Guid>();
        foreach (var (rackId, kw) in rackKw)
        {
            var paths = LivePaths(rackId, scenario);
            if (paths.Count == 0 && kw > 0) unserved.Add(rackId);
            foreach (var node in paths.SelectMany(p => p)) load[node.Id] += kw / paths.Count;
        }
        return new(load, unserved);
    }

    /// <summary>The most a rack can add without overloading any node on its path, in normal running or after losing either feed.</summary>
    public PowerHeadroom HeadroomFor(Guid rackId, IReadOnlyDictionary<Guid, decimal> rackKw)
    {
        PowerHeadroom? tightest = null;
        foreach (var scenario in Scenarios)
        {
            var paths = LivePaths(rackId, scenario);
            if (paths.Count == 0) return new(0, "no working power path", scenario);
            var load = Loads(scenario, rackKw).NodeKw;
            // A node above both feeds, such as the utility, is on several paths and takes a share from each.
            foreach (var group in paths.SelectMany(p => p).GroupBy(n => n.Id))
            {
                var node = group.First();
                var room = (node.RatedCapacityKw - load[node.Id]) * paths.Count / group.Count();
                if (tightest is null || room < tightest.Kw) tightest = new(room, node.Name, scenario);
            }
        }
        return tightest! with { Kw = Math.Max(0, Math.Round(tightest!.Kw, 3, MidpointRounding.ToZero)) };
    }

    private List<List<PowerNode>> LivePaths(Guid rackId, PowerScenario scenario) =>
        _rackFeeds[rackId].Select(f => LivePath(f, scenario)).OfType<List<PowerNode>>().ToList();

    /// <summary>The node and everything above it, or null if the path is broken before it reaches a utility.</summary>
    private List<PowerNode>? LivePath(PowerNode node, PowerScenario scenario)
    {
        var lost = scenario switch { PowerScenario.FeedALost => PowerFeed.A, PowerScenario.FeedBLost => PowerFeed.B, _ => (PowerFeed?)null };
        var path = new List<PowerNode>();
        for (var current = node; ; current = _nodes[_parent[current.Id]])
        {
            if (current.Feed == lost) return null;
            path.Add(current);
            if (current.Kind == PowerNodeKind.Utility) return path;
            if (!_parent.ContainsKey(current.Id)) return null;
        }
    }
}
