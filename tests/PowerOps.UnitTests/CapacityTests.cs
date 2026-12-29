using PowerOps.Domain;

namespace PowerOps.UnitTests;

public class CapacityTests
{
    private static readonly Guid Site = Guid.NewGuid(), R1 = Guid.NewGuid(), R2 = Guid.NewGuid();

    private static PowerNode Node(string name, PowerNodeKind kind, PowerFeed feed, decimal kw, Guid? rack = null) =>
        new() { Id = Guid.NewGuid(), SiteId = Site, Name = name, Kind = kind, Feed = feed, RatedCapacityKw = kw, RackId = rack };
    private static PowerConnection Link(PowerNode from, PowerNode to) => new() { Id = Guid.NewGuid(), SourceNodeId = from.Id, TargetNodeId = to.Id, Enabled = true };

    /// <summary>Two racks, each on both feeds, under one UPS per feed.</summary>
    private static (PowerTopology Topology, Dictionary<string, PowerNode> Nodes) TwoRacks(decimal upsKw = 20, decimal feedKw = 10)
    {
        var all = new List<PowerNode> { Node("Utility", PowerNodeKind.Utility, PowerFeed.Shared, 100) };
        var links = new List<PowerConnection>();
        foreach (var feed in new[] { PowerFeed.A, PowerFeed.B })
        {
            var ups = Node($"UPS {feed}", PowerNodeKind.Ups, feed, upsKw);
            links.Add(Link(all[0], ups));
            all.Add(ups);
            foreach (var (name, id) in new[] { ("R1", R1), ("R2", R2) })
            {
                var leaf = Node($"{name} feed {feed}", PowerNodeKind.RackFeed, feed, feedKw, id);
                links.Add(Link(ups, leaf));
                all.Add(leaf);
            }
        }
        return (new PowerTopology(all, links), all.ToDictionary(n => n.Name));
    }

    [Fact]
    public void Load_is_shared_normally_and_moves_to_the_other_feed_when_one_is_lost()
    {
        var (topology, nodes) = TwoRacks();
        var load = new Dictionary<Guid, decimal> { [R1] = 6, [R2] = 4 };

        var normal = topology.Loads(PowerScenario.Normal, load).NodeKw;
        Assert.Equal((3m, 5m, 5m, 10m), (normal[nodes["R1 feed A"].Id], normal[nodes["UPS A"].Id], normal[nodes["UPS B"].Id], normal[nodes["Utility"].Id]));

        var lost = topology.Loads(PowerScenario.FeedALost, load);
        Assert.Equal((6m, 10m, 10m), (lost.NodeKw[nodes["R1 feed B"].Id], lost.NodeKw[nodes["UPS B"].Id], lost.NodeKw[nodes["Utility"].Id]));
        Assert.False(lost.NodeKw.ContainsKey(nodes["UPS A"].Id));
        Assert.Empty(lost.UnservedRacks);
    }

    [Fact]
    public void Headroom_is_set_by_losing_a_feed_not_by_normal_running()
    {
        var headroom = TwoRacks().Topology.HeadroomFor(R1, new Dictionary<Guid, decimal> { [R1] = 9 });
        // Normally each feed carries 4.5 of 10 kW. After a loss, one carries all 9.
        Assert.Equal(1m, headroom.Kw);
        Assert.NotEqual(PowerScenario.Normal, headroom.Scenario);
    }

    [Fact]
    public void A_full_ups_limits_a_rack_whose_own_feeds_have_room()
    {
        var headroom = TwoRacks(upsKw: 12).Topology.HeadroomFor(R1, new Dictionary<Guid, decimal> { [R1] = 2, [R2] = 9 });
        Assert.Equal(1m, headroom.Kw);
        Assert.StartsWith("UPS", headroom.LimitedBy);
    }

    [Fact]
    public void A_rack_on_one_feed_or_with_no_modelled_path_has_no_headroom()
    {
        var utility = Node("Utility", PowerNodeKind.Utility, PowerFeed.Shared, 100);
        var only = Node("R1 feed A", PowerNodeKind.RackFeed, PowerFeed.A, 10, R1);
        var topology = new PowerTopology([utility, only], [Link(utility, only)]);
        Assert.Equal((0m, PowerScenario.FeedALost), (topology.HeadroomFor(R1, new Dictionary<Guid, decimal>()).Kw, topology.HeadroomFor(R1, new Dictionary<Guid, decimal>()).Scenario));
        Assert.Equal(0m, topology.HeadroomFor(R2, new Dictionary<Guid, decimal>()).Kw);
        Assert.Contains(R1, topology.Loads(PowerScenario.FeedALost, new Dictionary<Guid, decimal> { [R1] = 1 }).UnservedRacks);
    }

    [Fact]
    public void Loops_double_sources_and_links_to_other_sites_are_refused()
    {
        var a = Node("A", PowerNodeKind.Ups, PowerFeed.A, 1);
        var b = Node("B", PowerNodeKind.Pdu, PowerFeed.A, 1);
        var c = Node("C", PowerNodeKind.Utility, PowerFeed.Shared, 1);
        Assert.Throws<ConflictException>(() => new PowerTopology([a, b], [Link(a, b), Link(b, a)]));
        Assert.Throws<ConflictException>(() => new PowerTopology([a, b, c], [Link(a, b), Link(c, b)]));
        var elsewhere = Node("Elsewhere", PowerNodeKind.Pdu, PowerFeed.A, 1);
        elsewhere.SiteId = Guid.NewGuid();
        Assert.Throws<ConflictException>(() => new PowerTopology([a, elsewhere], [Link(a, elsewhere)]));
    }

    private static readonly Rack Rack = new() { Label = "R", UsableHeightU = 42, RatedCoolingKw = 12, MaximumWeightKg = 900 };
    private static readonly PowerHeadroom Plenty = new(100, "none", PowerScenario.Normal);
    private static Placement Held(int startU, int heightU, decimal kw = 1, decimal kg = 10) => new()
    {
        StartU = startU, HeightU = heightU,
        Asset = new Asset { ExternalId = "x", Name = "existing", Manufacturer = "m", Model = "m", RatedPowerKw = kw, WeightKg = kg },
    };

    [Theory]
    [InlineData(6, 4, true)]    // ends at U9, touching the equipment at U10
    [InlineData(6, 5, false)]
    [InlineData(12, 1, true)]   // starts right after U11
    [InlineData(11, 1, false)]
    [InlineData(9, 6, false)]   // surrounds it
    [InlineData(41, 2, true)]   // last two units
    [InlineData(42, 2, false)]
    [InlineData(0, 1, false)]
    public void Placement_must_be_inside_the_rack_and_overlap_nothing(int startU, int heightU, bool fits) =>
        Assert.Equal(fits, PlacementCheck.Problems(Rack, [Held(10, 2)], new(startU, heightU, 1, 1), Plenty).Count == 0);

    [Fact]
    public void Power_cooling_and_weight_are_each_checked_even_when_space_is_free()
    {
        string Only(PlannedEquipment item, PowerHeadroom power) => Assert.Single(PlacementCheck.Problems(Rack, [Held(1, 2, 8, 850)], item, power));
        Assert.Contains("UPS B when feed A is lost", Only(new(10, 1, 2, 1), new(1.5m, "UPS B", PowerScenario.FeedALost)));
        Assert.Contains("cooling", Only(new(10, 1, 4.5m, 1), Plenty));
        Assert.Contains("kg", Only(new(10, 1, 1, 51), Plenty));
    }

    [Fact]
    public void A_reservation_ends_only_once()
    {
        var r = new RackReservation { Reason = "r", RequestedBy = "u", IdempotencyKey = "k", RequestHash = "h" };
        r.Close(ReservationStatus.Cancelled, DateTime.UtcNow);
        Assert.Throws<ConflictException>(() => r.Close(ReservationStatus.Expired, DateTime.UtcNow));
    }
}
