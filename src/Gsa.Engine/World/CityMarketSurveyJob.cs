using Gsa.Core.Geometry;
using Gsa.Core.Mobility;
using Gsa.Core.World;
using Gsa.Engine.Visuals;
using Gsa.Missions.Activities;
using Godot;

namespace Gsa.Engine.World;

public partial class SaoDatumCityScene
{
    private bool _quickMarketJob, _marketCalm, _marketCapture;
    private MarketSurveyJob _marketJob = null!;
    private StaticBody3D _marketTruck = null!;
    private CollisionShape3D _marketTruckShape = null!;
    private Node3D _marketWaypoint = null!;
    private Label3D _marketTarget = null!, _marketWaypointLabel = null!;
    private Label _marketProgress = null!, _marketClock = null!, _marketHint = null!, _marketObjective = null!, _marketBearing = null!;
    private Button _marketStart = null!, _marketCalmButton = null!, _marketRetry = null!, _marketMenu = null!;
    private string? _marketFeedback;
    private double _marketHudElapsed;
    private bool _marketTruckActive;

    private static readonly Color MarketCream = new("fff0d7"), MarketMint = new("84edca"), MarketAmber = new("ffc365");

    private void BuildMarketJob()
    {
        var scene = new Node3D { Name = "MarketJobWorld" };
        AddChild(scene);
        BuildMarketDressing(scene);
        _marketTruck = new StaticBody3D { Name = "DeliveryTruck", CollisionLayer = 4, CollisionMask = 0 };
        scene.AddChild(_marketTruck);
        Box(_marketTruck, new(-.65f, .35f, 0), new(3.2f, 2.7f, 2.35f), "d8ac69");
        Box(_marketTruck, new(1.58f, -.03f, 0), new(1.25f, 1.75f, 2.15f), "49636b");
        Box(_marketTruck, new(2.025f, .37f, 0), new(.18f, .47f, 1.92f), "213e48");
        foreach (var x in new[] { -1.40f, 1.40f })
        foreach (var z in new[] { -1.02f, 1.02f })
            Box(_marketTruck, new(x, -.90f, z), new(.67f, .62f, .34f), "24313b");
        _marketTruckShape = new CollisionShape3D
        {
            Position = new Vector3(0, .35f, 0),
            Shape = new BoxShape3D { Size = new Vector3(4.5f, 2.7f, 2.35f) },
        };
        _marketTruck.AddChild(_marketTruckShape);

        var stall = new Node3D
        {
            Name = "VendorStall",
            Position = _coordinates.ToGodot(MarketSurveyJob.Vendor + new Vector3d(-4, 0, 0)),
        };
        scene.AddChild(stall);
        Box(stall, new(0, .65f, 0), new(2.3f, 1.3f, 1.1f), "635c43");
        for (var i = 0; i < 6; i++)
            Box(stall, new(-1.25f + i * .50f, 2.2f, 0), new(.50f, .14f, 1.8f), i % 2 == 0 ? "498d78" : "f0d7a9");
        foreach (var x in new[] { -1f, 1f })
        {
            Box(stall, new(x, 1.5f, .35f), new(.1f, 1.4f, .1f), "635c43");
            Box(stall, new(x * .68f, 1.40f, 0), new(.65f, .20f, .55f), x > 0 ? "d7a451" : "9c5838");
        }

        _marketWaypoint = new Node3D { Name = "PhotoWaypoint" };
        scene.AddChild(_marketWaypoint);
        _marketWaypoint.AddChild(new MeshInstance3D
        {
            Position = new Vector3(0, .09f, 0),
            Mesh = new TorusMesh { InnerRadius = .74f, OuterRadius = .86f, Rings = 24, RingSegments = 8 },
            MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = MarketMint, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        });
        _marketWaypointLabel = Marker("WaypointLabel", MarketMint);
        _marketWaypointLabel.Position = new Vector3(0, .64f, 0);
        _marketWaypoint.AddChild(_marketWaypointLabel);
        _marketTarget = Marker("FacadeLabel", MarketAmber);
        scene.AddChild(_marketTarget);

        var layer = new CanvasLayer { Name = "MarketJobHud", Layer = 4 };
        AddChild(layer);
        var hud = new Control { Name = "MarketHud", MouseFilter = Control.MouseFilterEnum.Ignore };
        layer.AddChild(hud);
        hud.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var info = Card(hud, "Brief", 0, 0, 16, 16, 322, 16);
        Line(info, "Title", Text("market.title"), 20, MarketCream);
        _marketProgress = Line(info, "Progress", "", 15, MarketMint);
        _marketObjective = Line(info, "Objective", "", 15, MarketCream);
        var timing = Card(hud, "ClockCard", 1, 0, -188, 16, -16, 16);
        _marketClock = Line(timing, "Clock", "", 22, MarketMint);
        _marketBearing = Line(timing, "Bearing", "", 15, MarketCream);

        var cues = Card(hud, "Cues", .5f, 1, -259, -125, 259, -14);
        _marketHint = Line(cues, "Hint", "", 16, MarketCream);
        Line(cues, "Controls", Text("market.controls"), 13, MarketMint);
        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        cues.AddChild(buttons);
        _marketStart = MakeMarketButton(buttons, "Start", Text("market.start"), StartMarketJob);
        _marketCalmButton = MakeMarketButton(buttons, "Calm", "", ToggleMarketCalm);
        _marketRetry = MakeMarketButton(buttons, "Retry", Text("market.retry"), RestartMarketJob);
        _marketMenu = MakeMarketButton(buttons, "Menu", Text("market.menu_return"), LeaveMarketJob);
    }

    private void BuildMarketDressing(Node3D scene)
    {
        // Shallow decorative geometry stays outside the walking stations.
        var front = new Node3D { Name = "MarketShopfront", Position = _coordinates.ToGodot(WesternNeighborhoods.Market) };
        scene.AddChild(front);
        Box(front, new(0, 2.40f, -8.06f), new(31.5f, 4.72f, .10f), "c88d59", .30f);
        Box(front, new(0, .40f, -8.13f), new(31.5f, .75f, .09f), "4c7a6d", .18f);
        foreach (var x in new[] { -12.5f, -6.25f, 0, 6.25f, 12.5f })
        {
            Box(front, new(x, 2.03f, -8.16f), new(4.6f, 2.95f, .10f), "72563f", .12f);
            Box(front, new(x, 2.09f, -8.23f), new(4.26f, 2.65f, .09f), "273f49", .12f);
            Box(front, new(x, 2.43f, -8.29f), new(4.32f, .13f, .06f), "d09856", .12f);
            Box(front, new(x, 2.09f, -8.29f), new(.12f, 2.65f, .06f), "d09856", .12f);
        }
        var sign = new Label3D
        {
            Text = Text("market.hall_sign"), Position = new Vector3(0, 5.16f, -8.13f), RotationDegrees = new(0, 180, 0),
            Modulate = MarketCream, FontSize = 48, PixelSize = .014f, OutlineSize = 6, VisibilityRangeEnd = 65,
        };
        front.AddChild(sign);
    }

    private static Label3D Marker(string name, Color color) => new()
    {
        Name = name, FontSize = 42, PixelSize = .010f, Modulate = color, OutlineSize = 9,
        Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, VisibilityRangeEnd = 120,
    };

    private static void Box(Node3D parent, Vector3 position, Vector3 size, string color, float glow = 0) =>
        parent.AddChild(new MeshInstance3D
        {
            Position = position, Mesh = new BoxMesh { Size = size },
            MaterialOverride = GsaMeshBuilder.SolidMat(new Color(color), emit: glow > 0, emissionEnergy: glow),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        });

    private static VBoxContainer Card(Control parent, string name, float x, float y, float l, float t, float r, float b)
    {
        var card = new PanelContainer
        {
            Name = name, AnchorLeft = x, AnchorRight = x, AnchorTop = y, AnchorBottom = y,
            OffsetLeft = l, OffsetRight = r, OffsetTop = t, OffsetBottom = b,
            GrowVertical = y == 1 ? Control.GrowDirection.Begin : Control.GrowDirection.End,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        var style = new StyleBoxFlat { BgColor = new Color("11272df5"), BorderColor = new Color("4e786f") };
        style.SetBorderWidthAll(1);
        style.SetCornerRadiusAll(8);
        style.ContentMarginLeft = style.ContentMarginRight = 12;
        style.ContentMarginTop = style.ContentMarginBottom = 7;
        card.AddThemeStyleboxOverride("panel", style);
        parent.AddChild(card);
        var box = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        box.AddThemeConstantOverride("separation", 5);
        card.AddChild(box);
        return box;
    }

    private static Label Line(VBoxContainer box, string name, string content, int size, Color color)
    {
        var line = new Label { Name = name, Text = content, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        line.AddThemeFontSizeOverride("font_size", size);
        line.AddThemeColorOverride("font_color", color);
        box.AddChild(line);
        return line;
    }

    private static Button MakeMarketButton(HBoxContainer box, string name, string content, Action callback)
    {
        var button = new Button { Name = name, Text = content, CustomMinimumSize = new Vector2(0, 30) };
        button.Pressed += callback;
        box.AddChild(button);
        return button;
    }

    private void RestartMarketJob()
    {
        _marketJob = new MarketSurveyJob(_marketCalm);
        _marketCapture = false;
        _marketFeedback = null;
        var spawn = MarketSurveyJob.Vendor;
        var extent = new Vector3d(47, 40, 50);
        _locomotion = new LocomotionSimulator(spawn, -Math.PI / 2, LocomotionMode.OnFoot,
            new WorldBounds(WesternNeighborhoods.Market - extent, WesternNeighborhoods.Market + extent));
        _mobility.SetVisualPlatformMode(LocomotionMode.OnFoot);
        _mobility.SyncAvatarPose(spawn, -Math.PI / 2);
        UpdateMarketTruck();
        _atmosphere.Update(_calendar.ExportSnapshot(), _coordinates.ToGodot(spawn), 0);
        _chaseCamera.SetMode(GsaCameraMode.Chase);
        SnapCamera();
        RefreshMarketHud();
    }

    private void StartMarketJob()
    {
        _marketJob.Start();
        RefreshMarketHud();
    }

    private void ToggleMarketCalm()
    {
        if (_marketJob.State != MarketJobState.Briefing) return;
        _marketCalm = !_marketCalm;
        RestartMarketJob();
    }

    private void LeaveMarketJob()
    {
        GetTree().Root.RemoveMeta(SandboxModeKey);
        GetTree().ChangeSceneToFile("res://Bootstrap.tscn");
    }

    private void HandleMarketInput(InputEvent input)
    {
        if (input.IsActionPressed("ui_cancel"))
        {
            GetViewport().SetInputAsHandled();
            LeaveMarketJob();
            return;
        }
        if (input is not InputEventKey { Pressed: true, Echo: false } key) return;
        switch (key.PhysicalKeycode)
        {
            case Key.E when _marketJob.State == MarketJobState.Briefing:
                StartMarketJob();
                break;
            case Key.E when _marketJob.State == MarketJobState.ReturnToVendor:
                if (_marketJob.TryDeliver(_locomotion.PositionEnu))
                    _audio.PlayMissionPassedFanfare();
                RefreshMarketHud();
                break;
            case Key.C when _marketJob.State == MarketJobState.Collecting:
                _marketCapture = true;
                break;
            case Key.V when _marketJob.State == MarketJobState.Collecting:
                _chaseCamera.SetMode(_chaseCamera.Mode == GsaCameraMode.SurveyView ? GsaCameraMode.Chase : GsaCameraMode.SurveyView);
                break;
            case Key.R:
                RestartMarketJob();
                break;
            default:
                return;
        }
        GetViewport().SetInputAsHandled();
    }

    private Vector3d GroundMarketPosition(Vector3d p) => new(p.X, p.Y, GetTerrainElevationEnu(p.X, p.Y));

    private void UpdateMarketTruck()
    {
        _marketTruck.Position = _coordinates.ToGodot(_marketJob.TruckPosition);
        if (_marketTruckActive == _marketJob.TruckPresent) return;
        _marketTruckActive = _marketJob.TruckPresent;
        _marketTruck.Visible = _marketTruckActive;
        _marketTruckShape.SetDeferred(CollisionShape3D.PropertyName.Disabled, !_marketTruckActive);
    }

    private void StepMarketJob(double delta)
    {
        _marketJob.Step(delta);
        UpdateMarketTruck();
        var position = _locomotion.PositionEnu;
        var heading = _locomotion.HeadingRadians;
        var speed = 0d;
        if (_marketJob.State is MarketJobState.Collecting or MarketJobState.ReturnToVendor)
        {
            var input = _mobility.SampleLiveInput(_locomotion.ForwardSpeedMetresPerSecond);
            var obstacles = GetNearbyObstacles(position);
            // Keep the delivery vehicle solid; the authored courtyard stays out of ambient traffic.
            IReadOnlyList<ObstacleBoxEnu> collision = _marketTruckActive
                ? obstacles.Append(new ObstacleBoxEnu("MarketTruck", _marketJob.TruckPosition + new Vector3d(0, 0, .35),
                    new(4.5, 2.35, 2.7), true)).ToArray()
                : obstacles;
            var step = _locomotion.Step(delta, input, obstacles: collision,
                groundElevationAt: p => GetTerrainElevationEnu(p.X, p.Y));
            (position, heading, speed) = (step.PositionEnu, step.HeadingRadians, step.ForwardSpeedMetresPerSecond);
            _mobility.SyncAvatarPose(position, heading, delta, speed, input.Steer);
        }
        if (_marketCapture)
        {
            _marketCapture = false;
            if (_marketJob.State == MarketJobState.Collecting && _marketJob.ActiveFacade is { } facade)
            {
                var eye = position + new Vector3d(0, 0, 1.55);
                // The target sits just in front of the façade (including its decorative trim).
                using var ray = PhysicsRayQueryParameters3D.Create(_coordinates.ToGodot(eye), _coordinates.ToGodot(facade.Target),
                    _marketTruckActive ? 5u : 1u);
                var hit = GetWorld3D().DirectSpaceState.IntersectRay(ray);
                var result = _marketJob.Capture(eye, heading, hit.Count != 0);
                var key = result.ToString().ToLowerInvariant();
                if (result == MarketShotResult.Blocked && hit.TryGetValue("collider", out var collider) &&
                    collider.AsGodotObject() == _marketTruck) key = "truck";
                _marketFeedback = $"market.shot.{key}";
                if (result is MarketShotResult.FirstAngle or MarketShotResult.Surveyed) _audio.PlayOffloadChime();
                RefreshMarketHud();
            }
        }
        _chaseCamera.Update(delta, _coordinates.ToGodot(position), heading, speed, LocomotionMode.OnFoot,
            GetWorld3D().DirectSpaceState, 0, _calendar.CalendarTimeSeconds, allowKeyboardOrbit: false);
        if ((_marketHudElapsed += delta) >= .1)
        {
            _marketHudElapsed = 0;
            RefreshMarketHud();
        }
    }

    private void RefreshMarketHud()
    {
        var state = _marketJob.State;
        var briefing = state == MarketJobState.Briefing;
        var done = state is MarketJobState.Paid or MarketJobState.Expired;
        var returning = state == MarketJobState.ReturnToVendor;
        var label = _marketJob.ActiveFacade is { } f ? Text(f.NameKey) : "";
        _marketProgress.Text = string.Format(Text("market.progress"), _marketJob.Completed, MarketSurveyJob.Facades.Count);
        var seconds = (int)Math.Ceiling(Math.Max(0, MarketSurveyJob.TimeLimitSeconds - _marketJob.ElapsedSeconds));
        _marketClock.Text = _marketJob.Calm ? Text("market.calm_clock") : $"{seconds / 60}:{seconds % 60:00}";
        _marketBearing.Visible = !done && !briefing;
        if (_marketBearing.Visible)
        {
            var offset = _marketJob.Waypoint - _locomotion.PositionEnu;
            var distance = double.Hypot(offset.X, offset.Y);
            var difference = Math.IEEERemainder(Math.Atan2(offset.Y, offset.X) - _locomotion.HeadingRadians, Math.Tau);
            var arrow = Math.Abs(difference) > 2.45 ? "↓" : difference > .55 ? "←" : difference < -.55 ? "→" : "↑";
            _marketBearing.Text = distance <= 1.5 ? Text("market.at_marker") :
                string.Format(Text("market.marker_distance"), arrow, (int)Math.Round(distance));
        }
        _marketObjective.Text = briefing ? Text("market.brief_objective") :
            returning ? Text("market.return") : done ? Text(state == MarketJobState.Paid ? "market.delivered" : "market.closed")
            : string.Format(Text("market.objective"), label, _marketJob.HasFirstAngle ? 2 : 1);
        _marketHint.Text = state switch
        {
            MarketJobState.Briefing => Text("market.briefing"),
            MarketJobState.Expired => Text("market.expired"),
            MarketJobState.Paid => string.Format(Text("market.paid"), MarketSurveyJob.Reward),
            MarketJobState.ReturnToVendor => Text("market.deliver_hint"),
            _ => string.Format(Text(_marketFeedback ?? "market.shot.walk"), label),
        };
        var invalidShot = state == MarketJobState.Collecting && _marketFeedback is not
            (null or "market.shot.firstangle" or "market.shot.surveyed");
        _marketHint.AddThemeColorOverride("font_color", invalidShot || state == MarketJobState.Expired ? MarketAmber : MarketCream);
        _marketStart.Visible = _marketCalmButton.Visible = briefing;
        _marketCalmButton.Text = Text(_marketCalm ? "market.calm_on" : "market.calm_off");
        _marketRetry.Visible = done;
        _marketMenu.Visible = briefing || done;
        _marketWaypoint.Visible = !done && !briefing;
        _marketWaypoint.Position = _coordinates.ToGodot(GroundMarketPosition(_marketJob.Waypoint));
        _marketWaypointLabel.Text = Text(returning ? "market.vendor" :
            _marketJob.HasFirstAngle ? "market.second_spot" : "market.first_spot");
        _marketTarget.Visible = state == MarketJobState.Collecting;
        if (_marketJob.ActiveFacade is { } active)
        {
            _marketTarget.Position = _coordinates.ToGodot(active.Target + new Vector3d(0, 0, 1.98) + active.Outward * .45);
            _marketTarget.Text = label;
        }
    }
}
