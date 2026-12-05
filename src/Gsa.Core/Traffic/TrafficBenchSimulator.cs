using Gsa.Core.Geometry;
using Gsa.Core.Randomness;

namespace Gsa.Core.Traffic;

public readonly record struct TrafficVisualAgent(
    string Id,
    bool IsVehicle,
    Vector3d PositionEnu,
    double HeadingRadians,
    double SpeedMetresPerSecond,
    bool IsErratic = false,
    bool IsStartled = false);

public sealed record TrafficAgentSnapshot(
    string Id,
    bool IsVehicle,
    string SegmentId,
    double DistanceAlongSegmentMetres,
    Vector3d PositionEnu,
    double HeadingRadians,
    double SpeedMetresPerSecond,
    double StalledSeconds,
    bool OnCrosswalk,
    bool WaitingAtSignal);

public sealed record TrafficStepSummary(
    long Tick,
    double ElapsedSeconds,
    int ActiveVehicles,
    int ActivePedestrians,
    int VehiclesStoppedAtSignal,
    int PedestriansCrossing,
    int DeadlockRemovals,
    double MinOfficeExitClearanceMetres,
    double MinVehicleCenterSpacingMetres,
    bool PlayerBlocked);

/// <summary>Deterministic 60 Hz bench traffic simulator with 50 cars, 30 pedestrians, signals, and 20 s deadlock eviction.</summary>
public sealed partial class TrafficBenchSimulator
{
    public const int TargetVehicleCount = 50;
    public const int TargetPedestrianCount = 30;
    public const double FixedDtSeconds = 1.0 / 60.0;
    public const double SignalCycleSeconds = 24.0;
    public const double DeadlockThresholdSeconds = 20.0;
    public const double VehicleLengthMetres = 4.2;
    public const double MinVehicleBumperGapMetres = 2.0;

    private sealed class AgentState
    {
        public required string Id { get; init; }
        public required bool IsVehicle { get; init; }
        public required string SegmentId { get; set; }
        public required double DistanceAlongSegment { get; set; }
        public required double Speed { get; set; }
        public required double NominalSpeedScale { get; init; }
        public required Vector3d PositionEnu { get; set; }
        public required double HeadingRadians { get; set; }
        public double StalledSeconds { get; set; }
        public bool WaitingAtSignal { get; set; }
        public bool ForcedStall { get; set; }
        public Vector3d PreviousPositionEnu { get; set; }
        public bool CitySpawnClassified { get; set; }
        public double? ErraticAgeSeconds { get; set; }
        public double ErraticPeriodSeconds { get; set; }
        public double AggressiveLungeOffsetMetres { get; set; }
        public bool? IgnoreSignalThisApproach { get; set; }
        public double StartledSeconds { get; set; }
        public Vector3d DodgeOffsetEnu { get; set; }
        public double CollisionPauseSeconds { get; set; }
        public double ArrivalPauseSeconds { get; set; }
        public string? PendingSegmentId { get; set; }
        public string? ReservedJunction { get; set; }
    }

    private readonly RoadNetworkGraph _graph;
    private readonly GaussianRandom _rng;
    private readonly GaussianRandom _hazardRng;
    private readonly List<AgentState> _agents = [];
    private readonly List<AgentState> _deadlockRemovalScratch = [];
    private readonly List<string> _viableSegmentScratch = [];
    private readonly Dictionary<string, List<AgentState>> _vehiclesByLane = new(StringComparer.Ordinal);
    private readonly bool _respawnAfterDeadlockRemoval;
    private readonly bool _enableAmbientTraffic;
    private long _nextSpawnSerial;

    public long Tick { get; private set; }
    public double ElapsedSeconds => Tick * FixedDtSeconds;
    public int DeadlockRemovals { get; private set; }
    public double MinOfficeExitClearanceMetres { get; private set; } = double.PositiveInfinity;
    public bool AutoRespawnOnDeadlockRemoval => _respawnAfterDeadlockRemoval;

    public TrafficBenchSimulator(
        RoadNetworkGraph? graph = null,
        ulong seed = 20261114UL,
        bool respawnAfterDeadlockRemoval = true,
        bool enableAmbientTraffic = true)
    {
        _graph = graph ?? RoadNetworkGraph.CreateTutorialBlockGraph();
        _rng = new GaussianRandom(seed);
        _respawnAfterDeadlockRemoval = respawnAfterDeadlockRemoval;
        _hazardRng = new GaussianRandom(seed ^ 0xBD384227UL);
        _enableAmbientTraffic = enableAmbientTraffic;
        if (!enableAmbientTraffic) return;
        IndexWesternSpawnSlots();
        SeedInitialAgents();
        foreach (var agent in _agents)
            if (agent.IsVehicle)
                AddLaneOccupant(agent.SegmentId, agent);
    }

    public RoadNetworkGraph Graph => _graph;

    public SignalAspect GetSignalAspect(SignalGroup group)
    {
        if (group == SignalGroup.AlwaysGreen)
            return SignalAspect.Green;

        var phase = ElapsedSeconds % SignalCycleSeconds;
        return group switch
        {
            SignalGroup.EastWestRoad => phase < 10.0 ? SignalAspect.Green
                : phase < 11.2 ? SignalAspect.Amber
                : SignalAspect.Red,
            SignalGroup.EastWestCrosswalk => phase < 10.0 ? SignalAspect.Green : SignalAspect.Red,
            SignalGroup.NorthSouthRoad => phase is >= 12.0 and < 22.0 ? SignalAspect.Green
                : phase is >= 22.0 and < 23.2 ? SignalAspect.Amber
                : SignalAspect.Red,
            SignalGroup.NorthSouthCrosswalk => phase is >= 12.0 and < 22.0 ? SignalAspect.Green : SignalAspect.Red,
            _ => SignalAspect.Red,
        };
    }

    public void CopyVisualAgentsTo(List<TrafficVisualAgent> destination)
    {
        destination.Clear();
        for (var i = 0; i < _agents.Count; i++)
        {
            var a = _agents[i];
            destination.Add(new TrafficVisualAgent(a.Id, a.IsVehicle, a.PositionEnu, a.HeadingRadians, a.Speed, a.ErraticAgeSeconds.HasValue, a.StartledSeconds > 0.0));
        }
    }

    public IReadOnlyList<TrafficAgentSnapshot> GetSnapshots() =>
        _agents.Select(a => new TrafficAgentSnapshot(
            a.Id,
            a.IsVehicle,
            a.SegmentId,
            a.DistanceAlongSegment,
            a.PositionEnu,
            a.HeadingRadians,
            a.Speed,
            a.StalledSeconds,
            _graph.Segments[a.SegmentId].IsCrosswalk,
            a.WaitingAtSignal)).ToArray();

    public void ForceStallForTest(string agentId, double? setStalledSeconds = null)
    {
        var agent = _agents.FirstOrDefault(a => string.Equals(a.Id, agentId, StringComparison.Ordinal))
                    ?? throw new KeyNotFoundException($"Agent {agentId} not found.");
        agent.ForcedStall = true;
        agent.Speed = 0.0;
        if (setStalledSeconds.HasValue)
            agent.StalledSeconds = setStalledSeconds.Value;
    }

    public TrafficStepSummary Step(
        double dtSeconds = FixedDtSeconds,
        Vector3d? cameraPositionEnu = null,
        Vector3d? cameraForwardEnu = null,
        Vector3d? playerPositionEnu = null)
    {
        Advance(dtSeconds, cameraPositionEnu, cameraForwardEnu);

        var stoppedAtSignal = 0;
        var pedCrossing = 0;
        foreach (var agent in _agents)
        {
            if (agent.WaitingAtSignal) stoppedAtSignal++;
            if (!agent.IsVehicle && _graph.Segments[agent.SegmentId].IsCrosswalk) pedCrossing++;
        }
        UpdateOfficeClearance();

        var minSpacing = ComputeMinimumVehicleSpacing();
        var playerBlocked = IsPlayerBlocked(playerPositionEnu);

        var activeVehicles = 0;
        var activePeds = 0;
        for (var i = 0; i < _agents.Count; i++)
        {
            if (_agents[i].IsVehicle) activeVehicles++;
            else activePeds++;
        }

        return new TrafficStepSummary(
            Tick,
            ElapsedSeconds,
            activeVehicles,
            activePeds,
            stoppedAtSignal,
            pedCrossing,
            DeadlockRemovals,
            MinOfficeExitClearanceMetres,
            minSpacing,
            playerBlocked);
    }

    public void Advance(double dtSeconds, Vector3d? cameraPositionEnu = null,
        Vector3d? cameraForwardEnu = null, CityTrafficConditions? city = null)
    {
        if (!double.IsFinite(dtSeconds) || dtSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(dtSeconds));

        Tick++;
        if (!_enableAmbientTraffic) return; // Keep the signal clock, with no agents or respawns.
        _blitzRemovalScratch.Clear();
        if (city is { } area)
            ActivateWesternTraffic(dtSeconds, area.PlayerPositionEnu, cameraPositionEnu, cameraForwardEnu);
        foreach (var agent in _agents)
        {
            if (city is { } conditions && agent.IsVehicle)
                UpdateCityDriver(agent, dtSeconds, conditions);

            agent.PreviousPositionEnu = agent.PositionEnu;
            StepSingleAgent(agent, dtSeconds, city?.CruiseSpeedMultiplier ?? 1, city?.PlayerPositionEnu);
            if (agent.ErraticAgeSeconds.HasValue && city is not null &&
                RoadNetworkGraph.DistancePointToSegmentXy(OldCenterTrafficNetwork.CheckpointEnu,
                    agent.PreviousPositionEnu, agent.PositionEnu) <= CityBlitzRadiusMetres)
                _blitzRemovalScratch.Add(agent);
        }

        foreach (var agent in _blitzRemovalScratch)
        {
            RemoveAgent(agent);
            BlitzRemovals++;
            _vacantVehicleSlots++;
        }

        HandleOffCameraDeadlocks(dtSeconds, cameraPositionEnu, cameraForwardEnu, city?.PlayerPositionEnu);
        if (city is { } live)
        {
            // Retry a vacancy when an off-screen stretch is blocked by other cars.
            if (_vacantVehicleSlots > 0 && RespawnCleanly(true, cameraPositionEnu, cameraForwardEnu, live.PlayerPositionEnu))
                _vacantVehicleSlots--;
            if (_vacantPedestrianSlots > 0 && RespawnCleanly(false, cameraPositionEnu, cameraForwardEnu, live.PlayerPositionEnu))
                _vacantPedestrianSlots--;
        }
    }

    private void StepSingleAgent(AgentState agent, double dt, double cruiseMultiplier, Vector3d? playerPosEnu = null)
    {
        if (agent.ForcedStall)
        {
            agent.Speed = 0.0;
            agent.WaitingAtSignal = false;
            return;
        }

        if (agent.ArrivalPauseSeconds > 0)
        {
            agent.ArrivalPauseSeconds -= dt;
            return;
        }

        if (agent.CollisionPauseSeconds > 0.0)
        {
            agent.CollisionPauseSeconds = Math.Max(0.0, agent.CollisionPauseSeconds - dt);
            agent.Speed = Math.Max(0.0, agent.Speed - 12.0 * dt);
            if (agent.CollisionPauseSeconds > 0.0)
            {
                agent.WaitingAtSignal = true;
                return;
            }
        }

        var segment = _graph.Segments[agent.SegmentId];
        var desiredSpeed = segment.SpeedLimitMetresPerSecond * agent.NominalSpeedScale;
        var western = WesternTrafficNetwork.Contains(segment);
        var waitingAtSignal = false;
        var maxTravel = double.PositiveInfinity;

        if (!agent.IsVehicle)
        {
            if (agent.StartledSeconds > 0.0)
            {
                agent.StartledSeconds = Math.Max(0.0, agent.StartledSeconds - dt);
                desiredSpeed *= 1.85;
            }
            else if (agent.DodgeOffsetEnu != Vector3d.Zero)
            {
                var decay = Math.Max(0.0, 1.0 - dt * 1.4);
                agent.DodgeOffsetEnu *= decay;
                if (agent.DodgeOffsetEnu.Length < 0.02)
                    agent.DodgeOffsetEnu = Vector3d.Zero;
            }
        }

        var remainingOnSegment = segment.LengthMetres - agent.DistanceAlongSegment;
        ErraticDriverSample? erratic = agent.ErraticAgeSeconds is >= ErraticWarningSeconds
            ? GetErraticMotion(agent) : null;
        if (agent.IsVehicle)
            desiredSpeed *= cruiseMultiplier;
        if (erratic is { } motion)
            desiredSpeed *= motion.SpeedMultiplier;
        if (agent.IsVehicle)
        {
            if (segment.SignalGroup != SignalGroup.AlwaysGreen && remainingOnSegment < 5.0)
            {
                if (erratic.HasValue && !agent.IgnoreSignalThisApproach.HasValue)
                {
                    agent.IgnoreSignalThisApproach = ErraticDriverSimulator.EvaluateDriverStep(agent.Id, 0,
                        atIntersection: true, infractionRoll01: _hazardRng.NextUniformOpenUnit()).CommittedIntersectionInfraction;
                }
                if (GetSignalAspect(segment.SignalGroup) != SignalAspect.Green && agent.IgnoreSignalThisApproach != true)
                {
                    desiredSpeed = 0.0;
                    waitingAtSignal = true;
                }
            }

            if (!western && HasPedestrianOnUpcomingCrosswalk(segment, remainingOnSegment))
            {
                desiredSpeed = Math.Min(desiredSpeed, remainingOnSegment <= 4.0 ? 0.0 : 2.5);
                if (desiredSpeed == 0.0)
                    waitingAtSignal = true;
            }

            var minGapAhead = FindGapToLeadingVehicle(agent, segment);
            var desiredCenterGap = VehicleLengthMetres + MinVehicleBumperGapMetres;
            if (western)
                maxTravel = Math.Max(0, minGapAhead - desiredCenterGap);
            if (minGapAhead < desiredCenterGap * 1.6)
            {
                var factor = Math.Clamp((minGapAhead - desiredCenterGap) / desiredCenterGap, 0.0, 1.0);
                desiredSpeed = Math.Min(desiredSpeed, desiredSpeed * factor);
            }
        }
        else if (!western)
        {
            var nextSeg = _graph.Segments[segment.NextSegmentIds[0]];
            if (nextSeg.IsCrosswalk && remainingOnSegment < 1.2 && GetSignalAspect(nextSeg.SignalGroup) != SignalAspect.Green)
            {
                desiredSpeed = 0.0;
                waitingAtSignal = true;
            }
        }

        if (western && remainingOnSegment <= (agent.IsVehicle ? 22.0 : 2.0))
        {
            agent.PendingSegmentId ??= ChooseNextSegment(segment, agent);
            var movement = _graph.Segments[agent.PendingSegmentId];
            if (movement.JunctionId is not null)
            {
                var canProceed = CanUseJunction(agent, movement);
                var entrySpeed = canProceed ? movement.SpeedLimitMetresPerSecond : 0.0;
                var brakingSpeed = Math.Sqrt(entrySpeed * entrySpeed + 7 * remainingOnSegment);
                desiredSpeed = Math.Min(desiredSpeed, brakingSpeed);
                waitingAtSignal = !canProceed && remainingOnSegment < 1;
            }
        }

        agent.WaitingAtSignal = waitingAtSignal;
        var maxAccel = agent.IsVehicle ? 3.0 : 2.5;
        var maxDecel = agent.IsVehicle ? 6.5 : 4.0;
        if (agent.Speed < desiredSpeed)
            agent.Speed = Math.Min(desiredSpeed, agent.Speed + maxAccel * dt);
        else
            agent.Speed = Math.Max(desiredSpeed, agent.Speed - maxDecel * dt);

        agent.Speed = Math.Min(agent.Speed, maxTravel / dt);
        var nextDistance = agent.DistanceAlongSegment + agent.Speed * dt;
        while (nextDistance >= segment.LengthMetres)
        {
            var overflow = nextDistance - segment.LengthMetres;
            var nextSegId = agent.PendingSegmentId ?? ChooseNextSegment(segment, agent);
            var nextSegment = _graph.Segments[nextSegId];
            if (!CanUseJunction(agent, nextSegment) || !CanEnterSegmentSafely(agent, nextSegId))
            {
                nextDistance = segment.LengthMetres - 0.05;
                if (western)
                    nextDistance = Math.Max(nextDistance, agent.DistanceAlongSegment);
                agent.Speed = 0.0;
                if (nextSegment.JunctionId is not null)
                    agent.WaitingAtSignal = true;
                break;
            }
            if (agent.IsVehicle)
            {
                _vehiclesByLane[segment.Id].Remove(agent);
                AddLaneOccupant(nextSegId, agent);
            }
            EnterJunction(agent, nextSegment);
            agent.SegmentId = nextSegId;
            agent.DistanceAlongSegment = 0;
            agent.PendingSegmentId = null;
            agent.IgnoreSignalThisApproach = null;
            agent.AggressiveLungeOffsetMetres = 0.0;
            nextDistance = overflow;
            if (segment.ArrivalPauseSeconds > 0)
            {
                agent.ArrivalPauseSeconds = segment.ArrivalPauseSeconds;
                agent.Speed = 0;
                nextDistance = 0;
            }
            segment = nextSegment;
        }

        agent.DistanceAlongSegment = Math.Max(0.0, nextDistance);
        agent.PositionEnu = segment.EvaluateEnu(agent.DistanceAlongSegment);
        agent.HeadingRadians = segment.EvaluateHeadingRadians(agent.DistanceAlongSegment);
        if (agent.ReservedJunction is not null && segment.JunctionId is null &&
            (!agent.IsVehicle || agent.DistanceAlongSegment >= 4))
            ReleaseJunction(agent);
        if (!agent.IsVehicle)
        {
            if (western && !segment.IsCrosswalk)
            {
                // Opposing walkers pass on the right. Taper into the common corner node.
                var offset = Math.Min(.38, Math.Min(nextDistance, segment.LengthMetres - nextDistance) * .25);
                agent.PositionEnu += new Vector3d(segment.TangentXy.Y, -segment.TangentXy.X, 0) * offset;
            }
            agent.PositionEnu += agent.DodgeOffsetEnu;
        }
        if (erratic is { })
        {
            var age = agent.ErraticAgeSeconds!.Value - ErraticWarningSeconds;
            var blend = Math.Clamp(age / .75, 0, 1);
            var rollScale = Math.Clamp(agent.Speed / 1.2, 0, 1);
            var yawScale = Math.Clamp(agent.Speed / 1.2, 0.15, 1);
            var clampedPeriod = Math.Clamp(agent.ErraticPeriodSeconds, 2.0, 5.0);
            var omega = 2.0 * Math.PI / clampedPeriod;
            // Incoming: heading follows the curved/junction segment at this distance, so derive the frame from it.
            var baseHeading = agent.HeadingRadians;
            var (sin, cos) = Math.SinCos(baseHeading);
            var tangent = new Vector3d(cos, sin, 0);
            var lateral = new Vector3d(-sin, cos, 0);

            var wiggleLat = blend * rollScale * (1.10 * Math.Sin(omega * age) + 0.36 * Math.Sin(2.7 * omega * age + 0.6));
            var wiggleVelLat = blend * yawScale * (1.10 * omega * Math.Cos(omega * age) + 0.36 * 2.7 * omega * Math.Cos(2.7 * omega * age + 0.6));
            var lungeVelLat = 0.0;

            if (playerPosEnu is { } pPos && IsAggressiveErraticAgent(agent.Id) &&
                !_graph.ExclusionZones.Any(z => RoadNetworkGraph.DistanceXy(pPos, z.CenterEnu) <= z.RadiusMetres + 1.5))
            {
                var toPlayer = pPos - agent.PositionEnu;
                var ahead = Vector3d.Dot(toPlayer, tangent);
                var pLat = Vector3d.Dot(toPlayer, lateral);
                var prevLunge = agent.AggressiveLungeOffsetMetres;
                if (ahead is >= -1.0 and <= 28.0 && Math.Abs(pLat) <= 5.2 && rollScale > 0.2)
                {
                    var desired = Math.Clamp(pLat, -2.8, 2.8) * blend;
                    var lungeDelta = desired - prevLunge;
                    var maxStep = 4.5 * dt;
                    agent.AggressiveLungeOffsetMetres = prevLunge + (Math.Abs(lungeDelta) <= maxStep ? lungeDelta : Math.CopySign(maxStep, lungeDelta));
                }
                else
                {
                    var maxDecay = 2.2 * dt;
                    agent.AggressiveLungeOffsetMetres = Math.Abs(prevLunge) <= maxDecay ? 0.0 : prevLunge - Math.CopySign(maxDecay, prevLunge);
                }
                lungeVelLat = (agent.AggressiveLungeOffsetMetres - prevLunge) / dt;
            }
            else if (Math.Abs(agent.AggressiveLungeOffsetMetres) > 0.0)
            {
                var maxDecay = 2.2 * dt;
                var prevLunge = agent.AggressiveLungeOffsetMetres;
                agent.AggressiveLungeOffsetMetres = Math.Abs(prevLunge) <= maxDecay ? 0.0 : prevLunge - Math.CopySign(maxDecay, prevLunge);
            }

            var totalLat = Math.Clamp(wiggleLat + agent.AggressiveLungeOffsetMetres * rollScale, -3.2, 3.2);
            agent.PositionEnu += lateral * totalLat;
            agent.HeadingRadians = baseHeading + Math.Atan2(wiggleVelLat + lungeVelLat, Math.Max(2.0, agent.Speed));
        }
        else
        {
            agent.AggressiveLungeOffsetMetres = 0.0;
        }
    }

    private string ChooseNextSegment(RoadLaneSegment current, AgentState agent)
    {
        var nextIds = current.NextSegmentIds;
        if (nextIds.Count == 1)
            return nextIds[0];

        _viableSegmentScratch.Clear();
        for (var i = 0; i < nextIds.Count; i++)
        {
            var nextId = nextIds[i];
            var group = _graph.Segments[nextId].SignalGroup;
            if (group == SignalGroup.AlwaysGreen || GetSignalAspect(group) == SignalAspect.Green)
                _viableSegmentScratch.Add(nextId);
        }

        if (_viableSegmentScratch.Count > 0)
        {
            var idx = Math.Clamp((int)(_rng.NextUniformOpenUnit() * _viableSegmentScratch.Count), 0, _viableSegmentScratch.Count - 1);
            return _viableSegmentScratch[idx];
        }

        var fallbackIdx = Math.Clamp((int)(_rng.NextUniformOpenUnit() * nextIds.Count), 0, nextIds.Count - 1);
        return nextIds[fallbackIdx];
    }

    private void RemoveAgent(AgentState agent)
    {
        _agents.Remove(agent);
        if (agent.IsVehicle)
            _vehiclesByLane[agent.SegmentId].Remove(agent);
        ReleaseJunction(agent);
    }

    private void AddLaneOccupant(string laneId, AgentState agent)
    {
        if (!_vehiclesByLane.TryGetValue(laneId, out var lane))
            _vehiclesByLane[laneId] = lane = [];
        lane.Add(agent);
    }

    private bool CanEnterSegmentSafely(AgentState agent, string nextSegId) =>
        !agent.IsVehicle || !LaneEntryOccupied(agent, nextSegId, VehicleLengthMetres + MinVehicleBumperGapMetres);

    private bool LaneEntryOccupied(AgentState agent, string laneId, double clearance)
    {
        if (!_vehiclesByLane.TryGetValue(laneId, out var lane)) return false;
        foreach (var other in lane)
            if (!ReferenceEquals(agent, other) && other.DistanceAlongSegment < clearance)
                return true;
        return false;
    }

    private double FindGapToLeadingVehicle(AgentState agent, RoadLaneSegment segment)
    {
        var minGap = double.PositiveInfinity;
        ScanLane(agent.SegmentId, -agent.DistanceAlongSegment);
        var remaining = segment.LengthMetres - agent.DistanceAlongSegment;
        if (remaining < (VehicleLengthMetres + MinVehicleBumperGapMetres) * 1.6)
        {
            foreach (var nextId in segment.NextSegmentIds)
                ScanLane(nextId, remaining);
        }
        return minGap;

        void ScanLane(string laneId, double offset)
        {
            if (!_vehiclesByLane.TryGetValue(laneId, out var lane)) return;
            foreach (var other in lane)
            {
                if (ReferenceEquals(other, agent)) continue;
                var diff = other.DistanceAlongSegment + offset;
                if (diff > 0 && diff < minGap)
                    minGap = diff;
            }
        }
    }

    private bool HasPedestrianOnUpcomingCrosswalk(RoadLaneSegment vehicleSegment, double remainingOnSegment)
    {
        if (remainingOnSegment > 10.0)
            return false;
        var intersectionEnd = vehicleSegment.EndEnu;
        foreach (var other in _agents)
        {
            if (other.IsVehicle)
                continue;
            var pedSeg = _graph.Segments[other.SegmentId];
            if (!pedSeg.IsCrosswalk)
                continue;
            // Only yield to crosswalk pedestrians crossing perpendicular to the vehicle's travel direction
            if (Math.Abs(pedSeg.TangentXy.X * vehicleSegment.TangentXy.X + pedSeg.TangentXy.Y * vehicleSegment.TangentXy.Y) > 0.5)
                continue;
            if (Math.Abs(other.PositionEnu.X - intersectionEnd.X) <= 4.0 &&
                Math.Abs(other.PositionEnu.Y - intersectionEnd.Y) <= 2.2)
                return true;
        }
        return false;
    }

    private void HandleOffCameraDeadlocks(double dt, Vector3d? cameraPos, Vector3d? cameraForward, Vector3d? playerPos)
    {
        _deadlockRemovalScratch.Clear();
        for (var i = 0; i < _agents.Count; i++)
        {
            var agent = _agents[i];
            if (agent.Speed < 0.05 && (!agent.WaitingAtSignal || agent.ForcedStall))
                agent.StalledSeconds += dt;
            else
                agent.StalledSeconds = 0.0;

            if (agent.StalledSeconds + 1e-9 >= DeadlockThresholdSeconds &&
                (playerPos.HasValue
                    ? IsOutsideCityCamera(agent.PositionEnu, cameraPos, cameraForward)
                    : IsOffCamera(agent.PositionEnu, cameraPos, cameraForward)))
                _deadlockRemovalScratch.Add(agent);
        }

        for (var i = 0; i < _deadlockRemovalScratch.Count; i++)
        {
            var dead = _deadlockRemovalScratch[i];
            RemoveAgent(dead);
            DeadlockRemovals++;
            if (_respawnAfterDeadlockRemoval)
            {
                if (!playerPos.HasValue) RespawnCleanly(dead.IsVehicle);
                else if (dead.IsVehicle) _vacantVehicleSlots++;
                else _vacantPedestrianSlots++;
            }
        }
    }

    public static bool IsOffCamera(Vector3d pointEnu, Vector3d? cameraPos, Vector3d? cameraForward)
    {
        if (!cameraPos.HasValue)
            return true;

        var offset = pointEnu - cameraPos.Value;
        var distance = Math.Sqrt(offset.X * offset.X + offset.Y * offset.Y);
        if (distance > 80.0)
            return true;

        if (!cameraForward.HasValue || distance <= 1e-6)
            return distance > 20.0;

        var forwardNorm = new Vector3d(cameraForward.Value.X, cameraForward.Value.Y, 0.0);
        if (forwardNorm.Length <= 1e-6)
            return true;
        var dirXy = new Vector3d(offset.X / distance, offset.Y / distance, 0.0);
        return Vector3d.Dot(forwardNorm.Normalized(), dirXy) < 0.25;
    }

    private bool RespawnCleanly(bool isVehicle, Vector3d? cameraPos = null, Vector3d? cameraForward = null, Vector3d? playerPos = null)
    {
        var pool = isVehicle ? _graph.VehicleSegments : _graph.PedestrianSegments;
        foreach (var seg in pool)
        {
            if (WesternTrafficNetwork.Contains(seg) || seg.LengthMetres < 12.0)
                continue;
            var candidateDist = seg.LengthMetres * 0.5;
            var pos = seg.EvaluateEnu(candidateDist);
            if (playerPos is { } player &&
                (RoadNetworkGraph.DistanceXy(pos, player) < 80 || !IsOutsideCityCamera(pos, cameraPos, cameraForward)))
                continue;
            if (IsSpacingClear(pos, isVehicle ? 8.0 : 1.5, isVehicle))
            {
                _nextSpawnSerial++;
                var replacement = new AgentState
                {
                    Id = $"{(isVehicle ? "car" : "ped")}_respawn_{_nextSpawnSerial}",
                    IsVehicle = isVehicle,
                    SegmentId = seg.Id,
                    DistanceAlongSegment = candidateDist,
                    Speed = isVehicle ? seg.SpeedLimitMetresPerSecond * 0.5 : 1.3,
                    NominalSpeedScale = 0.9,
                    PositionEnu = pos,
                    PreviousPositionEnu = pos,
                    HeadingRadians = seg.HeadingRadians,
                };
                _agents.Add(replacement);
                if (isVehicle) AddLaneOccupant(seg.Id, replacement);
                return true;
            }
        }
        return false;
    }

    private bool IsSpacingClear(Vector3d pos, double minRadius, bool vehiclesOnly)
    {
        foreach (var other in _agents)
        {
            if (vehiclesOnly && !other.IsVehicle)
                continue;
            if (RoadNetworkGraph.DistanceXy(other.PositionEnu, pos) < minRadius)
                return false;
        }
        return true;
    }

    private void SeedInitialAgents()
    {
        var vehicleSlots = new List<(RoadLaneSegment Seg, double Dist, Vector3d Pos)>();
        foreach (var seg in _graph.VehicleSegments.Where(s => !WesternTrafficNetwork.Contains(s) && s.LengthMetres >= 12.0))
        {
            for (var d = 5.0; d <= seg.LengthMetres - 5.0; d += 7.5)
            {
                var pos = seg.EvaluateEnu(d);
                if (vehicleSlots.All(existing => RoadNetworkGraph.DistanceXy(existing.Pos, pos) >= 7.0))
                    vehicleSlots.Add((seg, d, pos));
            }
        }

        if (vehicleSlots.Count < TargetVehicleCount)
            throw new InvalidOperationException($"Insufficient spaced vehicle slots ({vehicleSlots.Count}) for {TargetVehicleCount} vehicles.");

        for (var i = 0; i < TargetVehicleCount; i++)
        {
            var slotIndex = (i * vehicleSlots.Count) / TargetVehicleCount;
            var (seg, dist, pos) = vehicleSlots[slotIndex];
            _agents.Add(new AgentState
            {
                Id = $"car_{i:00}",
                IsVehicle = true,
                SegmentId = seg.Id,
                DistanceAlongSegment = dist,
                Speed = seg.SpeedLimitMetresPerSecond * 0.75,
                NominalSpeedScale = 0.85 + 0.15 * _rng.NextUniformOpenUnit(),
                PositionEnu = pos,
                HeadingRadians = seg.HeadingRadians,
            });
        }

        var pedSlots = new List<(RoadLaneSegment Seg, double Dist, Vector3d Pos)>();
        foreach (var seg in _graph.PedestrianSegments)
        {
            if (WesternTrafficNetwork.Contains(seg) || seg.IsCrosswalk || seg.LengthMetres < 8.0)
                continue;
            for (var d = 2.0; d <= seg.LengthMetres - 2.0; d += 5.5)
                pedSlots.Add((seg, d, seg.EvaluateEnu(d)));
        }

        for (var i = 0; i < TargetPedestrianCount; i++)
        {
            var (seg, dist, pos) = pedSlots[(i * pedSlots.Count) / TargetPedestrianCount];
            _agents.Add(new AgentState
            {
                Id = $"ped_{i:00}",
                IsVehicle = false,
                SegmentId = seg.Id,
                DistanceAlongSegment = dist,
                Speed = 1.25,
                NominalSpeedScale = 0.9 + 0.15 * _rng.NextUniformOpenUnit(),
                PositionEnu = pos,
                HeadingRadians = seg.HeadingRadians,
            });
        }
    }

    private void UpdateOfficeClearance()
    {
        var office = _graph.ExclusionZones.FirstOrDefault(z => z.Id == "office_entry");
        if (office is null)
            return;

        foreach (var agent in _agents)
        {
            var d = RoadNetworkGraph.DistanceXy(agent.PositionEnu, office.CenterEnu);
            if (d < MinOfficeExitClearanceMetres)
                MinOfficeExitClearanceMetres = d;
        }
    }

    private double ComputeMinimumVehicleSpacing()
    {
        var minSq = double.PositiveInfinity;
        for (var i = 0; i < _agents.Count; i++)
        {
            var a = _agents[i];
            if (!a.IsVehicle) continue;
            for (var j = i + 1; j < _agents.Count; j++)
            {
                var b = _agents[j];
                if (!b.IsVehicle) continue;
                var dx = a.PositionEnu.X - b.PositionEnu.X;
                var dy = a.PositionEnu.Y - b.PositionEnu.Y;
                var dSq = dx * dx + dy * dy;
                if (dSq < minSq) minSq = dSq;
            }
        }
        return double.IsPositiveInfinity(minSq) ? minSq : Math.Sqrt(minSq);
    }

    private bool IsPlayerBlocked(Vector3d? playerPos)
    {
        if (!playerPos.HasValue)
            return false;
        foreach (var agent in _agents)
        {
            if (agent.StalledSeconds >= DeadlockThresholdSeconds &&
                RoadNetworkGraph.DistanceXy(agent.PositionEnu, playerPos.Value) < 4.0)
            {
                return true;
            }
        }
        return false;
    }
}
