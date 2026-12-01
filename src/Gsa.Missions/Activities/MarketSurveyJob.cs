using Gsa.Core.Geometry;
using Gsa.Core.World;

namespace Gsa.Missions.Activities;

public enum MarketShotResult { Inactive, OutOfRange, WrongSide, Aim, Blocked, FirstAngle, MoreParallax, Surveyed }
public enum MarketJobState { Briefing, Collecting, ReturnToVendor, Paid, Expired }

public readonly record struct MarketFacade(
    string NameKey, Vector3d Target, Vector3d Outward, Vector3d FirstStation, Vector3d SecondStation);

/// <summary>Quick-play survey scoring. Bearings are horizontal ENU; no survey products or campaign state are written.</summary>
public sealed class MarketSurveyJob(bool calm)
{
    public const double TimeLimitSeconds = 300;
    public const double TruckWaitSeconds = 16;
    public const double TruckExitSeconds = 2;
    public const int Reward = 100;
    private static readonly Vector3d Hall = WesternNeighborhoods.Market;
    public static readonly Vector3d Vendor = Hall + new Vector3d(0, 18, 0);
    public static readonly Vector3d TruckStart = Hall + new Vector3d(4.5, 14, 1.1);

    public static IReadOnlyList<MarketFacade> Facades { get; } = Array.AsReadOnly<MarketFacade>(
    [
        new("market.facade.awning", Hall + new Vector3d(0, 8.36, 2.3), Vector3d.UnitY,
            Vendor, Hall + new Vector3d(12, 26, 0)),
        new("market.facade.produce", Hall + new Vector3d(16.03, 0, 2.3), Vector3d.UnitX,
            Hall + new Vector3d(24, 8, 0), Hall + new Vector3d(28, -8, 0)),
        new("market.facade.warehouse", Hall + new Vector3d(-16.03, 0, 2.3), -1 * Vector3d.UnitX,
            Hall + new Vector3d(-24, -8, 0), Hall + new Vector3d(-28, 8, 0)),
    ]);

    private Vector3d? _firstRay;
    private double? _truckStartTime;
    public bool Calm { get; } = calm;
    public int Completed { get; private set; }
    public bool HasFirstAngle => _firstRay.HasValue;
    public MarketFacade? ActiveFacade => Completed < Facades.Count ? Facades[Completed] : null;
    public MarketJobState State { get; private set; } = MarketJobState.Briefing;
    public double ElapsedSeconds { get; private set; }
    private double TruckAge => _truckStartTime is { } start ? ElapsedSeconds - start : 0;
    public bool TruckPresent => TruckAge < TruckWaitSeconds + TruckExitSeconds;
    public Vector3d TruckPosition => TruckStart + new Vector3d(
        20 * Math.Clamp((TruckAge - TruckWaitSeconds) / TruckExitSeconds, 0, 1), 0, 0);
    public Vector3d Waypoint => ActiveFacade is { } f ? (HasFirstAngle ? f.SecondStation : f.FirstStation) : Vendor;

    public void Start()
    {
        if (State == MarketJobState.Briefing) State = MarketJobState.Collecting;
    }

    public void Step(double deltaSeconds)
    {
        if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0 ||
            State is not (MarketJobState.Collecting or MarketJobState.ReturnToVendor)) return;
        ElapsedSeconds += deltaSeconds;
        if (!Calm && ElapsedSeconds >= TimeLimitSeconds) State = MarketJobState.Expired;
    }

    public MarketShotResult Capture(Vector3d eye, double heading, bool blocked)
    {
        if (State != MarketJobState.Collecting || ActiveFacade is not { } facade || !double.IsFinite(heading))
            return MarketShotResult.Inactive;
        var offset = new Vector3d(eye.X - facade.Target.X, eye.Y - facade.Target.Y, 0);
        var range = offset.Length;
        if (range < 4 || range > 32) return MarketShotResult.OutOfRange;
        var ray = offset / range;
        if (Vector3d.Dot(ray, facade.Outward) < 0.25) return MarketShotResult.WrongSide;
        var forward = new Vector3d(Math.Cos(heading), Math.Sin(heading), 0);
        if (Vector3d.Dot(ray, forward) > -0.82) return MarketShotResult.Aim;
        if (blocked) return MarketShotResult.Blocked;
        if (_firstRay is null)
        {
            _firstRay = ray;
            if (Completed == 0) _truckStartTime = ElapsedSeconds;
            return MarketShotResult.FirstAngle;
        }
        // Two nearly collinear rays cannot constrain depth well, even if the camera moved.
        if (Vector3d.Dot(ray, _firstRay.Value) > Math.Cos(18 * Math.PI / 180))
            return MarketShotResult.MoreParallax;
        _firstRay = null;
        if (++Completed == Facades.Count) State = MarketJobState.ReturnToVendor;
        return MarketShotResult.Surveyed;
    }

    public bool TryDeliver(Vector3d position)
    {
        if (State != MarketJobState.ReturnToVendor ||
            double.Hypot(position.X - Vendor.X, position.Y - Vendor.Y) > 3) return false;
        State = MarketJobState.Paid;
        return true;
    }
}
