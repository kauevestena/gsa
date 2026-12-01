using Gsa.Core.Geometry;
using Gsa.Core.Traffic;
using Gsa.Core.World;
using Xunit;

namespace Gsa.Core.Tests;

public sealed class WesternTrafficTests
{
    [Fact]
    public void WesternGridConnectsBothDirectionsBetweenTheMarketAndRailYards()
    {
        var graph = OldCenterTrafficNetwork.Create(westernNeighborhoods: true);
        var lanes = graph.VehicleSegments.Where(Western).ToArray();
        var sidewalks = graph.PedestrianSegments.Where(Western).ToArray();

        Assert.Equal(lanes.Length, Reachable(graph, lanes.First()).Count);
        Assert.Equal(lanes.Length, Reachable(graph, lanes.Last()).Count);
        Assert.Equal(sidewalks.Length, Reachable(graph, graph.Segments["west_market_hall_visit"]).Count);
        Assert.Equal(sidewalks.Length, Reachable(graph, graph.Segments["west_freight_depot_visit"]).Count);
        Assert.Contains(lanes, lane => lane.StartEnu.Y < 7401000 && lane.EndEnu.Y > 7401000);
        Assert.Contains(lanes, lane => lane.StartEnu.Y > 7401000 && lane.EndEnu.Y < 7401000);
        Assert.Contains(sidewalks, path => path.StartEnu.Y < 7401000 && path.EndEnu.Y > 7401000);

        foreach (var (name, site) in new[] { ("market_hall", WesternNeighborhoods.Market), ("freight_depot", WesternNeighborhoods.Depot) })
        {
            var arrival = graph.Segments[$"west_{name}_visit"];
            Assert.InRange(RoadNetworkGraph.DistanceXy(arrival.EndEnu, site), 11, 15);
            Assert.True(arrival.ArrivalPauseSeconds > 0);
            Assert.Equal($"west_{name}_leave", Assert.Single(arrival.NextSegmentIds));
        }

        Assert.NotEmpty(WesternTrafficNetwork.Crosswalks);
        foreach (var crosswalk in WesternTrafficNetwork.Crosswalks)
        {
            var center = (crosswalk.StartEnu + crosswalk.EndEnu) * .5;
            Assert.Contains(WesternNeighborhoods.Streets, street => street.Intersects(center.X, center.Y, 0, 0));
            Assert.NotNull(crosswalk.JunctionId);
        }
    }

    [Fact]
    public void LanesKeepRightAndTurnsMeetBothLanesWithContinuousHeading()
    {
        var graph = OldCenterTrafficNetwork.Create(westernNeighborhoods: true);
        var gridLanes = graph.VehicleSegments.Where(lane => Western(lane) && lane.JunctionId is null).ToArray();
        foreach (var lane in gridLanes)
        {
            var midpoint = lane.EvaluateEnu(lane.LengthMetres / 2);
            var right = new Vector3d(lane.TangentXy.Y, -lane.TangentXy.X, 0);
            var center = midpoint - right * 2.4;
            Assert.Contains(WesternNeighborhoods.Streets, street => street.Intersects(center.X, center.Y, 0, 0) &&
                (lane.TangentXy.X == 0 ? street.East == center.X : street.North == center.Y));
            Assert.Contains(gridLanes, other => other.TangentXy == -lane.TangentXy &&
                RoadNetworkGraph.DistanceXy(other.EvaluateEnu(other.LengthMetres / 2), midpoint - right * 4.8) < 1e-6);

            foreach (var next in lane.NextSegmentIds.Select(id => graph.Segments[id]))
            {
                var exit = graph.Segments[Assert.Single(next.NextSegmentIds)];
                Assert.Equal(lane.EndEnu, next.StartEnu);
                Assert.Equal(next.EndEnu, exit.StartEnu);
                Assert.Equal(lane.HeadingRadians, next.EvaluateHeadingRadians(0), 8);
                Assert.Equal(exit.HeadingRadians, next.EvaluateHeadingRadians(next.LengthMetres), 8);
                Assert.NotEqual(-lane.TangentXy, exit.TangentXy);
            }
        }
    }

    [Fact]
    public void CityFocusReusesAgentsAndMovesThePoolFromMarketToDepotAndBackEast()
    {
        var graph = OldCenterTrafficNetwork.Create(westernNeighborhoods: true);
        var simulator = new TrafficBenchSimulator(graph);
        var originalIds = simulator.GetSnapshots().Select(a => a.Id).Order().ToArray();
        var visual = new List<TrafficVisualAgent>();
        var dt = TrafficBenchSimulator.FixedDtSeconds;
        var east = new Vector3d(500230, 7400080, 100);
        RunTo(east, Vector3d.UnitX);
        RunTo(WesternNeighborhoods.Market, -Vector3d.UnitX);
        var market = simulator.GetSnapshots().Where(a => Western(graph.Segments[a.SegmentId])).ToArray();
        Assert.Contains(market, a => a.IsVehicle && RoadNetworkGraph.DistanceXy(a.PositionEnu, WesternNeighborhoods.Market) < 400);
        Assert.Contains(market, a => !a.IsVehicle && RoadNetworkGraph.DistanceXy(a.PositionEnu, WesternNeighborhoods.Market) < 300);
        RunTo(WesternNeighborhoods.Depot, Vector3d.UnitY);
        var freight = simulator.GetSnapshots().Where(a => Western(graph.Segments[a.SegmentId])).ToArray();
        Assert.Contains(freight, a => a.IsVehicle && RoadNetworkGraph.DistanceXy(a.PositionEnu, WesternNeighborhoods.Depot) < 400);
        Assert.Contains(freight, a => !a.IsVehicle && RoadNetworkGraph.DistanceXy(a.PositionEnu, WesternNeighborhoods.Depot) < 300);

        RunTo(east + Vector3d.UnitX * 360, Vector3d.UnitX);
        var returned = simulator.GetSnapshots();
        Assert.True(returned.Count(a => Western(graph.Segments[a.SegmentId])) < freight.Length);
        Assert.Equal(originalIds, returned.Select(a => a.Id).Order().ToArray());

        void RunTo(Vector3d player, Vector3d forward)
        {
            var conditions = new CityTrafficConditions(player, false, false, true);
            for (var tick = 0; tick < 1500; tick++)
            {
                simulator.Advance(dt, player, forward, conditions);
                if (tick % 60 != 0) continue;
                simulator.CopyVisualAgentsTo(visual);
                Assert.Equal(TrafficBenchSimulator.TargetVehicleCount, visual.Count(a => a.IsVehicle));
                Assert.Equal(TrafficBenchSimulator.TargetPedestrianCount, visual.Count(a => !a.IsVehicle));
            }
        }
    }

    [Fact]
    public void JunctionsProtectCrossingPedestriansAndSpaceVehicles()
    {
        var graph = OldCenterTrafficNetwork.Create(westernNeighborhoods: true);
        var simulator = new TrafficBenchSimulator(graph);
        var player = WesternNeighborhoods.Market;
        var conditions = new CityTrafficConditions(player, false, false, true);
        var dt = TrafficBenchSimulator.FixedDtSeconds;
        var sawOccupiedCrosswalk = false;
        var sawTurningVehicle = false;
        var sawYield = false;
        var sawAlignedCars = false;
        for (var tick = 0; tick < 18000; tick++)
        {
            simulator.Advance(dt, player, Vector3d.UnitX, conditions);
            if (tick % 10 != 0) continue;
            var western = simulator.GetSnapshots().Where(a => Western(graph.Segments[a.SegmentId])).ToArray();
            var occupied = new HashSet<string>();
            foreach (var agent in western)
            {
                var lane = graph.Segments[agent.SegmentId];
                if (lane.JunctionId is { } junction)
                {
                    Assert.True(occupied.Add(junction), $"Two agents entered {junction} at tick {tick}.");
                    sawOccupiedCrosswalk |= lane.IsCrosswalk;
                    sawTurningVehicle |= lane.IsVehicleLane;
                }

                sawYield |= agent.WaitingAtSignal;
                if (!agent.IsVehicle) continue;
                foreach (var other in western)
                {
                    if (!other.IsVehicle || agent.Id == other.Id || agent.SegmentId != other.SegmentId) continue;
                    sawAlignedCars = true;
                    var gap = Math.Abs(agent.DistanceAlongSegmentMetres - other.DistanceAlongSegmentMetres);
                    Assert.True(gap >= TrafficBenchSimulator.VehicleLengthMetres + TrafficBenchSimulator.MinVehicleBumperGapMetres - 1e-8,
                        $"Gap {gap:G17} on {lane.Id} at tick {tick}: {agent.Id} at {agent.DistanceAlongSegmentMetres:G17}, {other.Id} at {other.DistanceAlongSegmentMetres:G17}.");
                }
            }
        }
        Assert.True(sawOccupiedCrosswalk);
        Assert.True(sawTurningVehicle);
        Assert.True(sawYield);
        Assert.True(sawAlignedCars);
    }

    private static bool Western(RoadLaneSegment segment) => segment.Id.StartsWith("west_", StringComparison.Ordinal);

    private static HashSet<string> Reachable(RoadNetworkGraph graph, RoadLaneSegment start)
    {
        var visited = new HashSet<string>();
        var pending = new Queue<string>();
        pending.Enqueue(start.Id);
        while (pending.TryDequeue(out var id))
            if (visited.Add(id))
                foreach (var next in graph.Segments[id].NextSegmentIds)
                    pending.Enqueue(next);
        return visited;
    }
}
