using System.Diagnostics;
using Gsa.Core.Geometry;
using Gsa.Core.Traffic;
using Xunit;
using Xunit.Abstractions;

namespace Gsa.Core.Tests;

public sealed class OldCenterTrafficTests(ITestOutputHelper output)
{
    [Fact]
    public void ClosedCourseKeepsTheTrafficGraphAndSignalClockWithoutSpawningAgents()
    {
        var graph = OldCenterTrafficNetwork.Create();
        var simulator = new TrafficBenchSimulator(graph, enableAmbientTraffic: false);
        var player = new Vector3d(500480, 7400348.6, 100);
        var city = new CityTrafficConditions(player, true, true, false);
        var agents = new List<TrafficVisualAgent>();

        for (var i = 0; i < 25 * 60; i++)
            simulator.Advance(TrafficBenchSimulator.FixedDtSeconds, player, Vector3d.UnitX, city);

        simulator.CopyVisualAgentsTo(agents);
        Assert.Empty(agents);
        Assert.Same(graph, simulator.Graph);
        Assert.Equal(25 * 60, simulator.Tick);
        Assert.Null(simulator.FindVehicleContact(player, player + Vector3d.UnitX, 0.45, TrafficBenchSimulator.FixedDtSeconds));
    }

    [Fact]
    public void FiveMinutesWithFiftyCarsKeepsTheOfficeClearAndTrafficMoving()
    {
        var simulator = new TrafficBenchSimulator(OldCenterTrafficNetwork.Create());
        var office = simulator.Graph.ExclusionZones.Single(z => z.Id == "office_entry");
        var weather = new CityTrafficConditions(office.CenterEnu, true, true, false, Math.Sqrt(.6));
        var agents = new List<TrafficVisualAgent>();
        const double dt = TrafficBenchSimulator.FixedDtSeconds;
        var minCarCount = int.MaxValue;
        var maxCarCount = 0;
        var minOfficeClearance = double.PositiveInfinity;
        var stoppedIntervals = 0;
        var travelled = new Dictionary<string, Vector3d>();
        var duration = Stopwatch.StartNew();
        for (var i = 0; i < 300 * 60; i++)
        {
            simulator.Advance(dt, office.CenterEnu, -Vector3d.UnitY, weather);
            if (i % 60 != 0) continue;
            simulator.CopyVisualAgentsTo(agents);
            var cars = agents.Where(a => a.IsVehicle).ToArray();
            minCarCount = Math.Min(minCarCount, cars.Length);
            maxCarCount = Math.Max(maxCarCount, cars.Length);
            minOfficeClearance = Math.Min(minOfficeClearance,
                agents.Min(agent => RoadNetworkGraph.DistanceXy(agent.PositionEnu, office.CenterEnu)));
            if (i > 0 && !cars.Any(a => travelled.TryGetValue(a.Id, out var position) &&
                RoadNetworkGraph.DistanceXy(position, a.PositionEnu) > 1))
                stoppedIntervals++;
            foreach (var car in cars) travelled[car.Id] = car.PositionEnu;
        }
        output.WriteLine($"300 s simulated in {duration.Elapsed.TotalMilliseconds:F0} ms, cars {minCarCount}–{maxCarCount}, office clearance {minOfficeClearance:F1} m, checkpoint removals {simulator.BlitzRemovals}.");
        Assert.Equal(50, minCarCount);
        Assert.Equal(50, maxCarCount);
        Assert.True(minOfficeClearance >= office.RadiusMetres);
        Assert.Equal(0, stoppedIntervals);
        Assert.True(simulator.BlitzRemovals > 0);
    }

    [Fact]
    public void CheckpointReplacementWaitsUntilAStreetIsOutOfView()
    {
        var simulator = new TrafficBenchSimulator(OldCenterTrafficNetwork.Create());
        var camera = new Vector3d(500228, 7400000.7, 100);
        var weather = new CityTrafficConditions(camera, true, true, false);
        const double dt = TrafficBenchSimulator.FixedDtSeconds;
        var agents = new List<TrafficVisualAgent>();
        for (var tick = 0; tick < 300 * 60 && simulator.BlitzRemovals == 0; tick++)
            simulator.Advance(dt, camera, Vector3d.UnitY, weather);
        Assert.True(simulator.BlitzRemovals > 0);
        simulator.CopyVisualAgentsTo(agents);
        var count = agents.Count(a => a.IsVehicle);
        Assert.True(count < TrafficBenchSimulator.TargetVehicleCount);
        simulator.Advance(dt, camera, -Vector3d.UnitY, weather);
        simulator.CopyVisualAgentsTo(agents);
        Assert.Equal(count + 1, agents.Count(a => a.IsVehicle));
        var replacement = Assert.Single(agents.Where(a => a.IsVehicle && a.Id.Contains("_respawn_", StringComparison.Ordinal)));
        Assert.True(RoadNetworkGraph.DistanceXy(replacement.PositionEnu, camera) >= 80);
        Assert.True(replacement.PositionEnu.Y > camera.Y);
    }

    [Fact]
    public void MovingContactSweepsTheFootprintAndIgnoresAnOverpass()
    {
        var simulator = new TrafficBenchSimulator(OldCenterTrafficNetwork.Create());
        const double dt = 1.0 / 60;
        simulator.Advance(dt);
        var agent = simulator.GetSnapshots()[0];
        var forward = new Vector3d(Math.Cos(agent.HeadingRadians), Math.Sin(agent.HeadingRadians), 0);
        var from = agent.PositionEnu + forward * 4.5;
        var to = agent.PositionEnu - forward * 4.5;
        var contact = simulator.FindVehicleContact(from, to, 1, dt);
        Assert.NotNull(contact);
        Assert.Equal(agent.Id, contact.Value.AgentId);
        Assert.True(contact.Value.ClosingSpeedMetresPerSecond > agent.SpeedMetresPerSecond);
        Assert.True(Vector3d.Dot(contact.Value.SafePlayerPositionEnu - agent.PositionEnu, forward) > 3.1);
        Assert.Null(simulator.FindVehicleContact(from + Vector3d.UnitZ * 6, to + Vector3d.UnitZ * 6, 1, dt));
    }

    [Fact]
    public void ErraticVehiclesTrackAlongVelocityAndAggressiveSubsetSwervesTowardPlayer()
    {
        var graph = OldCenterTrafficNetwork.Create();
        var baseline = new TrafficBenchSimulator(graph, seed: 20261114UL);
        var farPlayer = new Vector3d(500311, 7400126, 100);
        const double dt = TrafficBenchSimulator.FixedDtSeconds;
        var active = new CityTrafficConditions(farPlayer, IsNight: true, IsWeekend: true, ProtectFromErraticDrivers: false);

        for (var i = 0; i < 240; i++)
            baseline.Advance(dt, farPlayer, Vector3d.UnitY, active);

        var agents = new List<TrafficVisualAgent>();
        var checkedAlignment = 0;
        for (var tick = 0; tick < 120; tick++)
        {
            baseline.CopyVisualAgentsTo(agents);
            var prev = agents.Where(a => a.IsErratic).ToDictionary(a => a.Id, a => a.PositionEnu);
            baseline.Advance(dt, farPlayer, Vector3d.UnitY, active);
            baseline.CopyVisualAgentsTo(agents);
            foreach (var curr in agents.Where(a => a.IsErratic && a.SpeedMetresPerSecond > 2.5))
            {
                if (!prev.TryGetValue(curr.Id, out var p0)) continue;
                var delta = new Vector3d(curr.PositionEnu.X - p0.X, curr.PositionEnu.Y - p0.Y, 0);
                if (delta.Length < 0.02 || delta.Length > 1.0) continue;
                var stepDir = delta / delta.Length;
                var headingDir = new Vector3d(Math.Cos(curr.HeadingRadians), Math.Sin(curr.HeadingRadians), 0);
                Assert.True(Vector3d.Dot(headingDir, stepDir) > 0.96,
                    $"Erratic car {curr.Id} moved sideways (dot={Vector3d.Dot(headingDir, stepDir):F3}).");
                checkedAlignment++;
            }
        }
        Assert.True(checkedAlignment > 10);

        // Compare two identical simulators around an aggressive erratic car with vs without an ahead player.
        var simBaseline = new TrafficBenchSimulator(graph, seed: 20261114UL);
        var simTargeting = new TrafficBenchSimulator(graph, seed: 20261114UL);
        for (var i = 0; i < 180; i++)
        {
            simBaseline.Advance(dt, farPlayer, Vector3d.UnitY, active);
            simTargeting.Advance(dt, farPlayer, Vector3d.UnitY, active);
        }
        simBaseline.CopyVisualAgentsTo(agents);
        var hunterSnap = simBaseline.GetSnapshots().First(s =>
        {
            var vis = agents.First(a => a.Id == s.Id);
            return vis.IsErratic && TrafficBenchSimulator.IsAggressiveErraticAgent(vis.Id) &&
                   s.SpeedMetresPerSecond > 2.0 &&
                   s.DistanceAlongSegmentMetres < simBaseline.Graph.Segments[s.SegmentId].LengthMetres - 35.0;
        });
        var seg = simBaseline.Graph.Segments[hunterSnap.SegmentId];
        var lateral = new Vector3d(-seg.TangentXy.Y, seg.TangentXy.X, 0);
        var targetPlayer = seg.EvaluateEnu(hunterSnap.DistanceAlongSegmentMetres + 12.0) + lateral * 2.4;
        var hunting = active with { PlayerPositionEnu = targetPlayer };

        for (var i = 0; i < 60; i++)
        {
            simBaseline.Advance(dt, farPlayer, Vector3d.UnitY, active);
            simTargeting.Advance(dt, targetPlayer, Vector3d.UnitY, hunting);
        }

        var baseSnap = simBaseline.GetSnapshots().First(s => s.Id == hunterSnap.Id);
        var aimSnap = simTargeting.GetSnapshots().First(s => s.Id == hunterSnap.Id);
        var lungeTowardPlayer = Vector3d.Dot(aimSnap.PositionEnu - baseSnap.PositionEnu, lateral);
        Assert.True(lungeTowardPlayer > 0.5, $"Expected aggressive erratic car to swerve toward player, delta={lungeTowardPlayer:F3} m");

        simTargeting.Advance(dt, targetPlayer, Vector3d.UnitY, hunting with { ProtectFromErraticDrivers = true });
        simTargeting.CopyVisualAgentsTo(agents);
        Assert.DoesNotContain(agents, a => a.IsErratic);
    }
}
