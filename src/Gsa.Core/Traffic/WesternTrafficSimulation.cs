using Gsa.Core.Geometry;
using Gsa.Core.World;

namespace Gsa.Core.Traffic;

public sealed partial class TrafficBenchSimulator
{
    private readonly record struct SpawnSlot(RoadLaneSegment Segment, double Distance, Vector3d Position);

    private const int WesternVehicleLimit = 24;
    private const int WesternPedestrianLimit = 18;
    private const int SpawnCellSize = 200;
    private const double ActivationRadius = 700;
    private readonly Dictionary<(int X, int Y), List<SpawnSlot>> _westernSpawnCells = [];
    private readonly List<SpawnSlot> _nearbyWesternSlots = [];
    private readonly List<SpawnSlot> _marketFootTraffic = [];
    private readonly List<SpawnSlot> _depotFootTraffic = [];
    private readonly Dictionary<string, AgentState> _junctionOwners = new(StringComparer.Ordinal);
    private (int X, int Y)? _lastSpawnCell;
    private double _timeUntilActivation;

    private void IndexWesternSpawnSlots()
    {
        foreach (var lane in _graph.Segments.Values)
        {
            if (!WesternTrafficNetwork.Contains(lane) || lane.JunctionId is not null || lane.LengthMetres < 24)
                continue;
            // Keep every spawn away from the stop lines, crosswalks and driveway ends.
            var buffer = lane.IsVehicleLane ? 25.0 : 8.0;
            for (var distance = buffer; distance <= lane.LengthMetres - buffer; distance += lane.IsVehicleLane ? 52 : 34)
            {
                var position = lane.EvaluateEnu(distance);
                var cell = SpawnCell(position);
                if (!_westernSpawnCells.TryGetValue(cell, out var slots))
                    _westernSpawnCells[cell] = slots = [];
                var slot = new SpawnSlot(lane, distance, position);
                slots.Add(slot);
                if (lane.IsVehicleLane) continue;
                if (DistanceSquaredXy(position, WesternNeighborhoods.Market) < 180 * 180)
                    _marketFootTraffic.Add(slot);
                if (DistanceSquaredXy(position, WesternNeighborhoods.Depot) < 180 * 180)
                    _depotFootTraffic.Add(slot);
            }
        }
    }

    private static (int X, int Y) SpawnCell(Vector3d position) =>
        ((int)Math.Floor((position.X - WesternNeighborhoods.Seam) / SpawnCellSize),
         (int)Math.Floor((position.Y - WesternNeighborhoods.South) / SpawnCellSize));

    private void ActivateWesternTraffic(double dt, Vector3d player, Vector3d? camera, Vector3d? forward)
    {
        if (_westernSpawnCells.Count == 0) return;
        _timeUntilActivation -= dt;
        if (_timeUntilActivation > 0) return;
        _timeUntilActivation = .25;
        var cell = SpawnCell(player);
        if (_lastSpawnCell != cell)
        {
            _lastSpawnCell = cell;
            _nearbyWesternSlots.Clear();
            const int reach = (int)(ActivationRadius / SpawnCellSize) + 1;
            for (var y = cell.Y - reach; y <= cell.Y + reach; y++)
            for (var x = cell.X - reach; x <= cell.X + reach; x++)
                if (_westernSpawnCells.TryGetValue((x, y), out var slots))
                    _nearbyWesternSlots.AddRange(slots);
        }

        var wantWest = player.X < WesternNeighborhoods.Seam + 60;
        Redistribute(true, wantWest ? WesternVehicleLimit : 0);
        Redistribute(false, wantWest ? WesternPedestrianLimit : 0);

        void Redistribute(bool vehicle, int limit)
        {
            var westernCount = 0;
            foreach (var agent in _agents)
                if (agent.IsVehicle == vehicle && WesternTrafficNetwork.Contains(_graph.Segments[agent.SegmentId]))
                    westernCount++;

            // Use a small per-update budget. Existing visible agents continue their route.
            for (var move = 0; move < 3; move++)
            {
                AgentState? source = null;
                var moveWest = false;
                var farthest = 0.0;
                foreach (var agent in _agents)
                {
                    if (agent.IsVehicle != vehicle || agent.ReservedJunction is not null ||
                        !IsHiddenForActivation(agent.PositionEnu, player, camera, forward))
                        continue;
                    var west = WesternTrafficNetwork.Contains(_graph.Segments[agent.SegmentId]);
                    var distance = DistanceSquaredXy(agent.PositionEnu, player);
                    var eligible = west
                        ? westernCount > limit || distance > ActivationRadius * ActivationRadius
                        : westernCount < limit;
                    if (!eligible || distance <= farthest) continue;
                    source = agent;
                    farthest = distance;
                    moveWest = westernCount <= limit && (west || westernCount < limit);
                }

                if (source is null) break;
                var wasWest = WesternTrafficNetwork.Contains(_graph.Segments[source.SegmentId]);
                var slot = moveWest ? FindWesternSlot(vehicle, player, camera, forward) : FindLegacySlot(vehicle, player, camera, forward);
                if (slot is null) break;
                PlaceAgent(source, slot.Value);
                westernCount += (moveWest ? 1 : 0) - (wasWest ? 1 : 0);
            }
        }
    }

    private SpawnSlot? FindWesternSlot(bool vehicle, Vector3d player, Vector3d? camera, Vector3d? forward)
    {
        // Seed some foot traffic on the frontage streets when the player visits a station.
        if (!vehicle && _rng.NextUniformOpenUnit() < .65)
        {
            if (DistanceSquaredXy(player, WesternNeighborhoods.Market) < 270 * 270 &&
                FindCandidate(_marketFootTraffic, 16) is { } market)
                return market;
            if (DistanceSquaredXy(player, WesternNeighborhoods.Depot) < 270 * 270 &&
                FindCandidate(_depotFootTraffic, 16) is { } depot)
                return depot;
        }
        return FindCandidate(_nearbyWesternSlots, 48);

        SpawnSlot? FindCandidate(List<SpawnSlot> slots, int budget)
        {
            if (slots.Count == 0) return null;
            var start = (int)(_rng.NextUniformOpenUnit() * slots.Count);
            // Spread probes across populated cells even when no placement is possible.
            var attempts = Math.Min(slots.Count, budget);
            for (var probe = 0; probe < attempts; probe++)
            {
                var candidate = slots[(start + probe * slots.Count / attempts) % slots.Count];
                if (candidate.Segment.IsVehicleLane == vehicle &&
                    DistanceSquaredXy(candidate.Position, player) <= ActivationRadius * ActivationRadius &&
                    IsHiddenForActivation(candidate.Position, player, camera, forward) &&
                    IsSpacingClear(candidate.Position, vehicle ? 8 : 1.5, vehicle))
                    return candidate;
            }
            return null;
        }
    }

    private SpawnSlot? FindLegacySlot(bool vehicle, Vector3d player, Vector3d? camera, Vector3d? forward)
    {
        var lanes = vehicle ? _graph.VehicleSegments : _graph.PedestrianSegments;
        foreach (var lane in lanes)
        {
            // Western lanes are appended after the legacy city routes.
            if (WesternTrafficNetwork.Contains(lane)) break;
            if (lane.IsCrosswalk || lane.LengthMetres < 12) continue;
            for (var distance = 8.0; distance <= lane.LengthMetres - 5; distance += 8)
            {
                var position = lane.EvaluateEnu(distance);
                if (IsHiddenForActivation(position, player, camera, forward) &&
                    IsSpacingClear(position, vehicle ? 8 : 1.5, vehicle))
                    return new(lane, distance, position);
            }
        }
        return null;
    }

    private void PlaceAgent(AgentState agent, SpawnSlot slot)
    {
        ReleaseJunction(agent);
        agent.PendingSegmentId = null;
        agent.ArrivalPauseSeconds = 0;
        if (agent.IsVehicle)
        {
            _vehiclesByLane[agent.SegmentId].Remove(agent);
            AddLaneOccupant(slot.Segment.Id, agent);
        }
        agent.SegmentId = slot.Segment.Id;
        agent.DistanceAlongSegment = slot.Distance;
        agent.PositionEnu = agent.PreviousPositionEnu = slot.Position;
        agent.HeadingRadians = slot.Segment.HeadingRadians;
        agent.Speed = agent.IsVehicle ? slot.Segment.SpeedLimitMetresPerSecond * .65 : 1.25;
        agent.StalledSeconds = agent.StartledSeconds = agent.CollisionPauseSeconds = 0;
        agent.WaitingAtSignal = agent.ForcedStall = agent.CitySpawnClassified = false;
        agent.ErraticAgeSeconds = null;
        agent.IgnoreSignalThisApproach = null;
        agent.DodgeOffsetEnu = Vector3d.Zero;
    }

    private static double DistanceSquaredXy(Vector3d a, Vector3d b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return dx * dx + dy * dy;
    }

    private static bool IsHiddenForActivation(Vector3d position, Vector3d player, Vector3d? camera, Vector3d? forward)
    {
        if (DistanceSquaredXy(position, player) < 95 * 95) return false;
        var offset = position - (camera ?? player);
        return offset.X * offset.X + offset.Y * offset.Y > 625 * 625 ||
            forward is { } view && offset.X * view.X + offset.Y * view.Y < -18;
    }

    private bool CanUseJunction(AgentState agent, RoadLaneSegment movement)
    {
        if (movement.JunctionId is not { } junction) return true;
        if (_junctionOwners.TryGetValue(junction, out var owner) && !ReferenceEquals(agent, owner))
            return false;
        // A car must have room to clear the far crosswalk before holding the junction.
        return !agent.IsVehicle || !LaneEntryOccupied(agent, movement.NextSegmentIds[0], 11);
    }

    private void EnterJunction(AgentState agent, RoadLaneSegment movement)
    {
        if (movement.JunctionId is not { } junction) return;
        _junctionOwners[junction] = agent;
        agent.ReservedJunction = junction;
    }

    private void ReleaseJunction(AgentState agent)
    {
        if (agent.ReservedJunction is not { } junction) return;
        _junctionOwners.Remove(junction);
        agent.ReservedJunction = null;
    }
}
