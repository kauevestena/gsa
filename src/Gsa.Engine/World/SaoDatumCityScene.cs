using Gsa.Core.Geodesy;
using Gsa.Core.Geometry;
using Gsa.Core.Mobility;
using Gsa.Core.Sensors.Camera;
using Gsa.Core.Sensors.Gnss;
using Gsa.Core.Sensors.Lidar;
using Gsa.Core.Traffic;
using Gsa.Core.World;
using Gsa.Engine.Audio;
using Gsa.Engine.Diagnostics;
using Gsa.Engine.Localization;
using Gsa.Engine.Mobility;
using Gsa.Engine.Sensors;
using Gsa.Engine.Traffic;
using Gsa.Engine.UI;
using Gsa.Engine.Visuals;
using Gsa.Missions.Activities;
using Gsa.Missions.Campaign;
using Gsa.Missions.Contracts;
using Gsa.Missions.Economy;
using Gsa.Missions.Gameplay;
using Gsa.Missions.Office;
using Gsa.Missions.Persistence;
using Gsa.Missions.Presentation;
using Gsa.Missions.Quality;
using Godot;
using Dictionary = Godot.Collections.Dictionary;

namespace Gsa.Engine.World;

/// <summary>Expanded 8 km² São Datum open-world GTA III city supporting Career progression and Free Roam Sandbox.</summary>
public partial class SaoDatumCityScene : Node3D
{
    public const string SandboxModeKey = "gsa_launch_mode"; // "career" or "sandbox"

    private const string TutorialManifestPath = "res://world/tutorial-block.json";
    private const string SkyCachePath = "res://world/tutorial-sky.json";
    private const int MaxLidarDisplayPoints = 18000;
    private const double SouthAccessRoadMinimumNorth = 7399976.0;

    private readonly GodotCoordinateAdapter _coordinates = new();
    private readonly SemanticRegistry _registry = new();
    private WorldSceneManifest _tutorialManifest = null!;
    private WorldSceneManifest _fullManifest = null!;
    private FullCityGeodeticNetwork _geodeticNetwork = null!;
    private readonly HashSet<WorldSectorCellId> _wantedSectors = [];
    private readonly LinkedList<WorldSectorCellId> _detachedSectors = [];
    private const int DetachedSectorLimit = 24;
    private SkyCacheAdapter? _skyCache;

    private Node3D _worldRoot = null!;
    private Node3D _streamedBlocksRoot = null!;
    private Node3D _collectiblesRoot = null!;
    private Node3D _benchRoot = null!;
    private readonly HashSet<WorldSectorCellId> _builtSectors = [];
    private readonly Dictionary<WorldSectorCellId, Node3D> _sectorNodes = new();
    private readonly Dictionary<WorldSectorCellId, List<ObstacleBoxEnu>> _sectorObstacles = new();
    private readonly Dictionary<WorldSectorCellId, (Node3D Node, List<ObstacleBoxEnu> Obstacles)> _sectorCache = new();
    private readonly Dictionary<string, Node3D> _collectibleNodes = new();
    private readonly Dictionary<string, Node3D> _benchmarkBeaconNodes = new(StringComparer.Ordinal);
    private readonly List<(Node3D Node, string Key)> _staticBeaconLabels = [];
    private readonly Dictionary<string, Label3D> _cityFacadeLabels = new(StringComparer.Ordinal);
    private Dictionary<string, WorldBoxObject> _manifestObjectsById = new(StringComparer.Ordinal);
    private WorldSectorCellId? _lastStreamingSector;

    private GsaAtmosphereController _atmosphere = null!;
    private GsaCityVisualBuilder _cityVisuals = null!;
    private GsaCityLandmarksBuilder _landmarks = new();
    private GsaThirdPersonCamera _chaseCamera = null!;
    private GsaProceduralAudio _audio = null!;
    private GsaGtaHud _gtaHud = null!;

    private MobilityBenchAdapter _mobility = null!;
    private TrafficBenchAdapter _traffic = null!;
    private LocomotionSimulator _locomotion = null!;
    private CarSuspensionSimulator? _carSim;
    private GimbalinaStabilizer _gimbalina = new();
    private WorldCalendarAndWeatherController _calendar = new();
    private CalmPolicyCoordinator _calmPolicy = new();
    private TerritoryAttentionTracker _attention = new();
    private readonly AbsurdUrbanEventsCoordinator _absurdEvents = new();
    private readonly RoadNetworkGraph _eventRoadGraph = AbsurdUrbanEventsCoordinator.CreateDetourAndBottleneckTestGraph();
    private readonly CampaignSaveProgressState _campaignState = new();
    private readonly List<(LocomotionMode Mode, Vector3d PosEnu, double Heading, Node3D Root)> _worldParkedVehicles = [];
    private CampaignMissionFullSpec? _activeStorySpec;
    private bool _disguiseActive;
    private double _hazardCooldown;
    private double _wallImpactCooldown;
    private double _stuntJumpCooldown;
    private bool _handbrakeActive;

    private const int MaxVfxParticles = 24;
    private MultiMeshInstance3D? _vfxMesh;
    private readonly Vector3[] _vfxPos = new Vector3[MaxVfxParticles];
    private readonly Vector3[] _vfxVel = new Vector3[MaxVfxParticles];
    private readonly float[] _vfxLife = new float[MaxVfxParticles];
    private readonly float[] _vfxMaxLife = new float[MaxVfxParticles];
    private readonly Color[] _vfxColors = new Color[MaxVfxParticles];
    private int _vfxWriteIdx;
    private double _nextAbsurdEventTimer = 14.0;
    private double _parkBankRadians;
    private LidarBenchSimulator _lidarSim = new(LidarProfile.L4);
    private CameraCaptureScheduler _camScheduler = new("city_cam");

    // Live 3D LiDAR point cloud MultiMesh ring buffer
    private MultiMeshInstance3D _lidarCloudMesh = null!;
    private int _lidarPointWriteIndex;
    private int _lidarPointVisibleCount;
    private int _lidarSliceIndex;
    private readonly List<LidarMeasuredReturn> _lidarSliceScratch = new(320);
    private bool _lidarEnabled = true;

    // Career, Contracts, Economy, Collectibles & Save State
    private bool _isSandbox;
    private CareerLedger _ledger = new(250);
    private CareerProgressionState _progression = new();
    private FleetProgressionManager _fleet = new();
    private GeopediaCatalogCoordinator _geopedia = new();
    private MvpCollectiblesCoordinator _collectibles = new();
    private IReadOnlyList<GoldenEggSpot> _activeEggs = [];
    private readonly List<CameraObservationSample> _fieldSamples = [];
    private readonly List<Vector3d> _coverageSpots = [];
    private readonly HashSet<string> _observedTargetIds = new(StringComparer.Ordinal);
    private ContractDefinition? _activeContract;
    private ContractStateMachine? _activeMachine;
    private ProcessingMode _officeMode = ProcessingMode.Arcade;
    private bool _rackMisaligned;
    private bool _privacyMasksApplied = true;
    private double _benchmarkHoldSeconds;
    private string? _holdingBenchmarkId;

    private ObstacleBoxEnu[] _manifestObstacles = [];
    private CameraVisibilityCandidate[] _liveCandidates = [];
    private readonly List<ObstacleBoxEnu> _cityBlockObstacles = [];
    private readonly List<ObstacleBoxEnu> _nearbyObstacles = new(32);
    private Vector3d _nearbyObstacleAnchor;
    private bool _hasNearbyObstacleAnchor;
    private PhysicsRayQueryParameters3D? _lidarRayQuery;
    private long _tick;
    private double _hudElapsed;
    private double _lastSpeedMps;
    private int _renderFrames;
    private string _feedbackText = "";
    private string _lastDistrict = "";
    private string? _pendingDistrictPopup;
    private string? _pendingVehiclePopup;
    private bool _captureRequested;
    private SaveGameManager _saveManager = null!;
    private GsaPerfProbe? _perfProbe;

    private static string Text(string key) => TranslationServer.Translate(key).ToString();

    public override void _Ready()
    {
        try
        {
            LocalizationService.EnsureCatalogsLoaded();
            var launch = GetTree().Root.GetMeta(SandboxModeKey, "career").AsString();
            _quickParkRun = launch == "park_run";
            _quickMarketJob = launch == "market_job";
            _isSandbox = _quickParkRun || _quickMarketJob || launch == "sandbox" || OS.HasEnvironment("GSA_SANDBOX") ||
                         OS.GetCmdlineUserArgs().Any(a => a.StartsWith("--sandbox", StringComparison.Ordinal));
            _perfProbe = GsaPerfProbe.TryCreateFromArgs(this, _isSandbox ? "sao_datum_sandbox" : "sao_datum_city");

            _tutorialManifest = WorldSceneManifest.Parse(Godot.FileAccess.GetFileAsString(TutorialManifestPath));
            if (Godot.FileAccess.FileExists(SkyCachePath))
                _skyCache = new SkyCacheAdapter(_tutorialManifest, Godot.FileAccess.GetFileAsString(SkyCachePath));

            (_fullManifest, _geodeticNetwork, _) = FullCityGeodeticNetwork.AssembleFullCity(_tutorialManifest);
            _manifestObjectsById = _fullManifest.Objects.ToDictionary(o => o.Id, StringComparer.Ordinal);

            _citySaveSmoke = OS.GetCmdlineUserArgs().Contains("--city-save-smoke");
            if (_citySaveSmoke) _isSandbox = false;
            if (!_quickMarketJob)
            {
                var saveDir = _citySaveSmoke
                    ? (_citySmokeDirectory = Path.Combine(Path.GetTempPath(), "gsa-city-save-smoke-" + Guid.NewGuid().ToString("N")))
                    : ProjectSettings.GlobalizePath(_isSandbox ? "user://sandbox-session" : "user://career-main");
                _saveManager = new SaveGameManager(saveDir);
            }

            BuildCityEnvironment();
            BuildSemanticWorld();
            if (!_quickMarketJob) BuildCollectiblesAndLandmarks();
            BuildPlayerAndTraffic();
            if (!_quickMarketJob)
            {
                BuildCityEverydayActors();
                BuildLidarPointCloudOverlay();
                BuildImpactVfxOverlay();
                BuildHudAndTablet();
                BuildParkHud();
            }

            if (_quickMarketJob)
            {
                BuildMarketJob();
                RestartMarketJob();
            }
            else if (_quickParkRun)
            {
                _calmPolicy.SetCalmCityEnabled(true);
                RestartQuickParkRun();
            }
            else if (_isSandbox)
            {
                SetupSandboxMode();
            }
            else
            {
                TryLoadCareer();
            }

            UpdateSectorStreaming(_locomotion.PositionEnu);
            SnapCamera();
            SetPhysicsProcess(true);
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private void SetupSandboxMode()
    {
        _ledger = new CareerLedger(99500);
        foreach (var mode in new[] { LocomotionMode.Bicycle, LocomotionMode.Scooter, LocomotionMode.Car, LocomotionMode.Kombi, LocomotionMode.Pickup, LocomotionMode.Van })
        {
            _fleet.TryPurchasePlatform($"sandbox_{mode}", 0.0, mode, new CareerLedger(999999),
                CareerProgressionState.FromSnapshot(new CareerProgressionSnapshot(1, 50000,
                    new Dictionary<string, int> { ["city_hall"] = 100 },
                    new Dictionary<string, int> { ["old_center"] = 100 },
                    ["HIST-01", "HIST-02", "HIST-03", "HIST-04", "HIST-05", "HIST-07", "HIST-10"], [])),
                new HashSet<string>(["HIST-01", "HIST-02", "HIST-03", "HIST-04", "HIST-05", "HIST-07", "HIST-10"]),
                out _, out _);
        }
        var streetSpawn = new Vector3d(500208.0, 7399992.5, 100.0);
        _locomotion.RepositionSafeAfterRecovery(streetSpawn, LocomotionMode.Car, Math.PI, refillAutonomy: true, clearStorage: false);
        SwitchPlatform(LocomotionMode.Car);
        if (OS.GetCmdlineUserArgs().Contains("--sandbox-kombi-lidar"))
        {
            SwitchPlatform(LocomotionMode.Kombi);
            _calendar.SetWeather(true, 0.75);
        }
        else if (OS.GetCmdlineUserArgs().Contains("--sandbox-van-night"))
        {
            SwitchPlatform(LocomotionMode.Van);
            _calendar.AdvanceCalendarSeconds(14 * 3600.0); // 22:00 night
        }
        else if (OS.GetCmdlineUserArgs().Contains("--sandbox-waterfront"))
        {
            _carSim = null;
            _locomotion.RepositionSafeAfterRecovery(new Vector3d(501715.0, 7400448.0, 100.0), LocomotionMode.Pickup, 0.0, refillAutonomy: true, clearStorage: false);
            SwitchPlatform(LocomotionMode.Pickup);
            _calendar.AdvanceCalendarSeconds(10 * 3600.0); // 18:00 golden sunset
        }
        else if (OS.GetCmdlineUserArgs().Contains("--sandbox-port"))
        {
            _carSim = null;
            _locomotion.RepositionSafeAfterRecovery(new Vector3d(500360.0, 7401620.0, 100.0), LocomotionMode.Kombi, Math.PI * 0.5, refillAutonomy: true, clearStorage: false);
            SwitchPlatform(LocomotionMode.Kombi);
        }
        else if (OS.GetCmdlineUserArgs().Contains("--sandbox-serra"))
        {
            _carSim = null;
            var sPos = new Vector3d(501460.0, 7401460.0, GetTerrainElevationEnu(501460.0, 7401460.0));
            _locomotion.RepositionSafeAfterRecovery(sPos, LocomotionMode.Pickup, Math.PI * 0.25, refillAutonomy: true, clearStorage: false);
            SwitchPlatform(LocomotionMode.Pickup);
        }
        _feedbackText = Text("city.sandbox.welcome");
    }

    private void BuildCityEnvironment()
    {
        _atmosphere = new GsaAtmosphereController(this, enableRetroDither: false);
        _cityVisuals = new GsaCityVisualBuilder();

        var visualBase = _cityBaseVisuals = new Node3D { Name = "CityBaseVisuals" };
        AddChild(visualBase);

        // Expanded 8 km² terrain & regional decks (world-scale UVs, zero triplanar shader cost)
        var cityGround = new MeshInstance3D
        {
            Name = "CityAsphaltBase",
            Position = _coordinates.ToGodot(new Vector3d(501000, 7401000, 99.45)),
            Mesh = GsaMeshBuilder.CreateWorldUvBoxMesh(new Vector3(2400f, 0.25f, 2400f), 0.12f),
            MaterialOverride = GsaRetroTextures.CreateWorldMaterial(
                "city_base_asphalt_uv", "asphalt", new Color(0.84f, 0.86f, 0.90f), triplanar: false),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        visualBase.AddChild(cityGround);
        BuildWesternNeighborhoods(visualBase);
        BuildPortLidarDeck(visualBase);
        BuildPortTunnel(visualBase);
        BuildPortViaduct(visualBase);
        BuildRainSurveyAvenue(visualBase);
        BuildWorksPerimeter(visualBase);
        BuildBoundaryAccess(visualBase);
        BuildFinalPavementCorridors(visualBase);

        // Central Park grass deck (500285..500415, 7400366..7400446, keeping N=7400356 traffic avenue clear!)
        var parkMat = GsaRetroTextures.CreateWorldMaterial("city_park_grass_uv", "park_grass", Colors.White, triplanar: false);
        visualBase.AddChild(new MeshInstance3D
        {
            Name = "CentralParkLawn",
            Position = _coordinates.ToGodot(new Vector3d(500350, 7400406, 99.62)),
            Mesh = GsaMeshBuilder.CreateWorldUvBoxMesh(new Vector3(130f, 0.16f, 80f), 0.10f),
            MaterialOverride = parkMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        });
        var parkTrees = new List<(Vector3 Position, float Scale)>(20);
        for (var px = 500300.0; px <= 500400.0; px += 25.0)
        {
            foreach (var py in new[] { 7400374.0, 7400408.0, 7400438.0 })
                parkTrees.Add((_coordinates.ToGodot(new Vector3d(px, py, 99.9)), 1.15f));
        }
        GsaMeshBuilder.BuildBatchedStreetTrees(visualBase, "ParkTrees", parkTrees);

        // Waterfront Ocean Bay (East side E > 501850) & Promenade boardwalk
        var oceanMat = GsaRetroTextures.CreateWorldMaterial(
            "city_ocean_water_uv", "water", new Color(0.75f, 0.90f, 1.0f), roughness: 0.14f, triplanar: false);
        visualBase.AddChild(new MeshInstance3D
        {
            Name = "OceanBay",
            Position = _coordinates.ToGodot(new Vector3d(502250, 7400500, 97.6)),
            Mesh = GsaMeshBuilder.CreateWorldUvBoxMesh(new Vector3(950f, 0.4f, 1400f), 0.08f),
            MaterialOverride = oceanMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        });

        // Serra Mountain Smooth Highway, City Hall Monument, Central Park Fountain, Viaduct, Port Cranes/Ship, Waterfront Bridge/Pier & Hazards!
        _landmarks.BuildCityLandmarks(visualBase, _coordinates, _atmosphere);
        BuildBusCorridor(visualBase);

        // Commerce Street promenade, storefronts, curbs, signals, streetlamps & water tanks
        _cityVisuals.BuildCommerceStreetDetails(visualBase, _fullManifest, _coordinates, _atmosphere, includeBeacons: false);
        BuildStreetInteractions(visualBase);
        if (!_quickParkRun && !_quickMarketJob)
        {
            BuildWorldParkedVehicles(visualBase);
            BuildCityEarlyHazardActors(visualBase);
        }

        // Glowing GTA III Beacons for Office, Unload, and 8 Geodetic Benchmarks (hidden in Quick Park Sprint)
        if (!_quickParkRun && !_quickMarketJob)
        {
            foreach (var id in new[] { "office_entry", "unload_point", "unload_point_north" })
            {
                var obj = _fullManifest.Objects.FirstOrDefault(o => o.Id == id);
                if (obj is null) continue;
                var col = id == "office_entry" ? new Color(0.15f, 0.88f, 0.85f) : new Color(0.98f, 0.76f, 0.16f);
                var labelKey = id == "office_entry" ? "beacon.office.label" : "beacon.unload.label";
                var bx = obj.PositionEnu.X;
                var by = obj.PositionEnu.Y - (id == "office_entry" ? 2.4 : 0.0);
                var bz = GetTerrainElevationEnu(bx, by);
                var ring = GsaMeshBuilder.BuildBeaconRing($"Beacon_{id}", col, 1.4f, 1.0f, Text(labelKey));
                ring.Position = _coordinates.ToGodot(new Vector3d(bx, by, bz));
                visualBase.AddChild(ring);
                _cityVisuals.SpinningBeacons.Add(ring);
                _staticBeaconLabels.Add((ring, labelKey));
            }

            foreach (var bm in _geodeticNetwork.Benchmarks.Values)
            {
                var bz = GetTerrainElevationEnu(bm.PhysicalPositionEnu.X, bm.PhysicalPositionEnu.Y);
                var ring = GsaMeshBuilder.BuildBeaconRing($"Beacon_{bm.BenchmarkId}", new Color(0.24f, 0.92f, 0.46f), 0.9f, 0.95f, Text("beacon.benchmark.label"));
                ring.Position = _coordinates.ToGodot(new Vector3d(bm.PhysicalPositionEnu.X, bm.PhysicalPositionEnu.Y, bz));
                ring.AddChild(GsaMeshBuilder.Box("MarkerPlinth", new Vector3(0.32f, 0.16f, 0.32f), new Vector3(0f, 0.08f, 0f),
                    GsaMeshBuilder.SolidMat(new Color(0.58f, 0.60f, 0.62f))));
                ring.AddChild(GsaMeshBuilder.Box("MarkerBrass", new Vector3(0.16f, 0.03f, 0.16f), new Vector3(0f, 0.175f, 0f),
                    GsaMeshBuilder.SolidMat(new Color(0.92f, 0.76f, 0.24f))));
                visualBase.AddChild(ring);
                _cityVisuals.SpinningBeacons.Add(ring);
                _benchmarkBeaconNodes[bm.BenchmarkId] = ring;
            }
        }

        _streamedBlocksRoot = new Node3D { Name = "StreamedCitySectors" };
        AddChild(_streamedBlocksRoot);

        var camera = new Camera3D
        {
            Name = "CityCamera",
            Fov = 58f,
            Near = 0.1f,
            Far = 600f,
            Current = true,
        };
        AddChild(camera);
        _chaseCamera = new GsaThirdPersonCamera(camera);
    }

    private void BuildSemanticWorld()
    {
        _worldRoot = new Node3D { Name = "WorldGeometry" };
        AddChild(_worldRoot);
        // 4x4 grid of 500x500 m chunks: safe 750 m visibility culling without hiding edge landmarks
        var chunks = new GsaStaticMeshBatcher[16];
        for (var i = 0; i < chunks.Length; i++)
            chunks[i] = new GsaStaticMeshBatcher();
        var postMat = GsaMeshBuilder.SolidMat(new Color(.34f, .36f, .38f));

        foreach (var item in _fullManifest.Objects)
        {
            if (item.ObjectClass is "ground" or "training_park" or "calm_zone" or "wifi_hotspot")
                continue; // Handled by full city base decks cleanly (non-solid zone markers omitted)

            var size = new Vector3((float)item.SizeEnu.X, (float)item.SizeEnu.Z, (float)item.SizeEnu.Y);
            if (!size.IsFinite() || size.X <= 0 || size.Y <= 0 || size.Z <= 0)
                continue;

            Node3D node = item.Collision
                ? new StaticBody3D { CollisionLayer = 1, CollisionMask = 1 }
                : new Node3D();
            node.Name = item.Id;
            var posG = _coordinates.ToGodot(item.PositionEnu);
            node.Position = posG;
            _worldRoot.AddChild(node);
            _registry.Register(item, node);

            var matKey = item.ObjectClass switch
            {
                "commercial_tower" => ("bldg_tower_glass_uv", "glass_tower", Colors.White, false),
                "warehouse_facade" => ("bldg_warehouse_uv", "warehouse", Colors.White, false),
                "building_shell" => ("bldg_city_comm_uv", "facade_commercial", Colors.White, true),
                "building_facade" => ("bldg_city_facade_uv", "facade_commercial", new Color(1.0f, 0.94f, 0.82f), true),
                _ => ("", "", Colors.White, false),
            };
            var textured = matKey.Item1.Length > 0;
            var material = textured
                ? GsaRetroTextures.CreateWorldMaterial(matKey.Item1, matKey.Item2, matKey.Item3, triplanar: false, nightWindowGlow: matKey.Item4)
                : GsaMeshBuilder.SolidMat(item.Material switch
                {
                    "glass" => new Color(0.24f, 0.68f, 0.82f, 0.52f),
                    "water" => new Color(0.10f, 0.42f, 0.68f, 0.72f),
                    "vegetation" => new Color(0.22f, 0.48f, 0.24f),
                    "concrete" when item.ObjectClass == "boundary_monument" => new Color(.92f, .61f, .20f),
                    "metal" when item.ObjectClass == "sidewalk_survey_mark" => item.Id.EndsWith("_foot", StringComparison.Ordinal)
                        ? new Color(.96f, .54f, .19f) : new Color(.92f, .94f, .24f),
                    "metal" when item.ObjectClass == "sidewalk_control_mark" => new Color(.18f, .8f, .92f),
                    "metal" when item.Tags.Contains("bus_stop") => new Color(.18f, .55f, .85f),
                    "metal" when item.ObjectClass == "traffic_sign" => new Color(.12f, .56f, .38f),
                    "metal" when item.ObjectClass == "utility_pole" => new Color(0.46f, 0.58f, 0.70f),
                    "metal" when item.ObjectClass == "unload_point" => new Color(.95f, .76f, .20f),
                    "wood" => new Color(.63f, .35f, .19f),
                    "metal" => new Color(0.62f, 0.68f, 0.72f),
                    _ => new Color(0.58f, 0.60f, 0.58f),
                });

            if (item.Collision)
                node.AddChild(new CollisionShape3D { Name = "Collision", Shape = new BoxShape3D { Size = size } });

            var keepDynamicVisual = item.ObjectClass is "survey_control" or "boundary_monument" || item.Material is "glass" or "water";
            if (keepDynamicVisual)
            {
                node.AddChild(new MeshInstance3D
                {
                    Name = "Geometry",
                    Mesh = textured ? GsaMeshBuilder.CreateWorldUvBoxMesh(size, 0.125f) : new BoxMesh { Size = size },
                    MaterialOverride = material,
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                });
            }
            else
            {
                var gx = Math.Clamp((int)((item.PositionEnu.X - 500000.0) / 500.0), 0, 3);
                var gy = Math.Clamp((int)((item.PositionEnu.Y - 7400000.0) / 500.0), 0, 3);
                var batch = chunks[gx + gy * 4];
                if (item.ObjectClass == "unload_point")
                {
                    batch.AddBox(material, new Vector3(posG.X, posG.Y - 0.045f, posG.Z), new Vector3(size.X, 0.03f, size.Z));
                }
                else if (item.ObjectClass != "building_facade")
                {
                    batch.AddBox(material, posG, size, uvScale: textured ? 0.125f : 0.1f);
                }
                if (item.ObjectClass == "building_facade")
                {
                    var tag = new Label3D
                    {
                        Text = $"#{item.Id[7..]}",
                        Position = _coordinates.ToGodot(item.PositionEnu + new Vector3d(0, -0.35, 2.85)),
                        FontSize = 32,
                        PixelSize = 0.006f,
                        Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
                        Modulate = new Color(1f, 0.85f, 0.25f),
                        OutlineModulate = Colors.Black,
                        OutlineSize = 4,
                        AlphaCut = Label3D.AlphaCutMode.Disabled,
                        VisibilityRangeEnd = 55f,
                        Visible = false,
                    };
                    _worldRoot.AddChild(tag);
                    _cityFacadeLabels[item.Id] = tag;
                }
                if (item.ObjectClass == "traffic_sign")
                    batch.AddBox(postMat, posG + new Vector3(0f, -1.1f, .05f), new Vector3(.07f, 1.65f, .07f));
                if (item.ObjectClass == "utility_pole")
                    batch.AddBox(material, posG + new Vector3(0f, size.Y * 0.42f, 0f), new Vector3(1.4f, 0.12f, 0.14f));
                if (item.ObjectClass == "park_bench")
                    batch.AddBox(material, posG + new Vector3(0f, -.25f, .25f), new Vector3(size.X, .10f, .60f));
            }
        }

        for (var q = 0; q < chunks.Length; q++)
        {
            if (chunks[q].BuildSingleMeshInstance($"SemanticWorldChunk_{q}", GeometryInstance3D.ShadowCastingSetting.Off, visibilityRangeEnd: 750f) is { } qMesh)
                _worldRoot.AddChild(qMesh);
        }

        _manifestObstacles = _fullManifest.Objects
            .Where(o => o.ObjectClass is not ("ground" or "training_park" or "calm_zone" or "wifi_hotspot" or "unload_point" or "survey_control"))
            .Select(o => o.ObjectClass == "traffic_sign"
                ? new ObstacleBoxEnu(o.Id, new Vector3d(o.PositionEnu.X, o.PositionEnu.Y, 101.15), new Vector3d(0.45, 0.45, 2.3), o.Collision)
                : new ObstacleBoxEnu(o.Id, o.PositionEnu, o.SizeEnu, o.Collision))
            .Concat(PortTunnelWalls())
            .Concat(PortViaductPiers())
            .Concat(PortWorksColumns())
            .Concat(_cityVisuals.ExtraObstacles)
            .Concat(_landmarks.LandmarkObstacles)
            .Concat(_garageObstacles)
            .Concat(_westernBuildings)
            .ToArray();
        _liveCandidates = _fullManifest.Objects.Select(CameraVisibilityCandidate.FromWorldObject).ToArray();
    }

    private void BuildCollectiblesAndLandmarks()
    {
        _collectiblesRoot = new Node3D { Name = "Collectibles" };
        AddChild(_collectiblesRoot);

        var eggMat = GsaMeshBuilder.SolidMat(new Color(0.98f, 0.80f, 0.16f), roughness: 0.25f, emit: true, emissionEnergy: 0.9f);
        var cardMat = GsaMeshBuilder.SolidMat(new Color(0.24f, 0.82f, 0.96f), roughness: 0.25f, emit: true, emissionEnergy: 0.9f);

        _activeEggs = _collectibles.GetActiveDailyEggs(_calendar.DayIndex);
        foreach (var egg in _activeEggs)
        {
            var n = new Node3D { Name = egg.EggId, Position = _coordinates.ToGodot(egg.PositionEnu + new Vector3d(0, 0, 0.8)) };
            n.AddChild(new MeshInstance3D { Mesh = new SphereMesh { Radius = 0.35f, Height = 0.92f }, MaterialOverride = eggMat });
            _collectiblesRoot.AddChild(n);
            _collectibleNodes[egg.EggId] = n;
        }
        foreach (var card in MvpCollectiblesCoordinator.AllSixProjectionCards)
        {
            var n = new Node3D { Name = card.CardId, Position = _coordinates.ToGodot(card.PositionEnu + new Vector3d(0, 0, 1.0)) };
            n.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.6f, 0.8f, 0.08f) }, MaterialOverride = cardMat });
            _collectiblesRoot.AddChild(n);
            _collectibleNodes[card.CardId] = n;
        }
    }

    private void BuildPlayerAndTraffic()
    {
        _benchRoot = new Node3D { Name = "PlayerAndTraffic" };
        AddChild(_benchRoot);

        _mobility = new MobilityBenchAdapter(_coordinates);
        _mobility.ApplyInputMap(InputActionMap.CreateDefault());
        var spawn = new Vector3d(500228.0, 7400000.7, 100.0);
        _mobility.AttachAvatar(_benchRoot, spawn, LocomotionMode.Handcart);
        _locomotion = new LocomotionSimulator(spawn, Math.PI, LocomotionMode.Handcart, CitySaveBounds);

        _audio = new GsaProceduralAudio(this);
        if (_quickMarketJob) return;
        // Quick Play is a closed timed course. The final leg crosses an active
        // avenue; a queued car must not hold the finish hostage. Career keeps traffic.
        var trafficGraph = OldCenterTrafficNetwork.Create(westernNeighborhoods: !_quickParkRun);
        _traffic = new TrafficBenchAdapter(_coordinates,
            new TrafficBenchSimulator(trafficGraph, enableAmbientTraffic: !_quickParkRun));
        _traffic.AttachBenchMeshes(_benchRoot, warnForErraticDrivers: true);
        _cityVisuals.AddOldCenterTrafficSignals(_benchRoot, _coordinates, _traffic.Simulator.Graph);
        var venue = new Label3D { Name = "OldCenterMusicBar", Text = Text("city.traffic.music_bar"),
            Position = _coordinates.ToGodot(OldCenterTrafficNetwork.MusicBarEnu + Vector3d.UnitZ * 2.6),
            FontSize = 42, PixelSize = .009f, Billboard = BaseMaterial3D.BillboardModeEnum.Enabled };
        _benchRoot.AddChild(venue);
    }

    private void BuildLidarPointCloudOverlay()
    {
        var pointMesh = BuildLidarPointMarkerMesh();
        pointMesh.SurfaceSetMaterial(0, new StandardMaterial3D
        {
            VertexColorUseAsAlbedo = true,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        });
        var mm = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            Mesh = pointMesh,
            InstanceCount = MaxLidarDisplayPoints,
            VisibleInstanceCount = 0,
        };
        _lidarCloudMesh = new MultiMeshInstance3D
        {
            Name = "LiveLidarPointCloud",
            Multimesh = mm,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        AddChild(_lidarCloudMesh);
    }

    private void BuildImpactVfxOverlay()
    {
        var cube = new BoxMesh { Size = new Vector3(0.24f, 0.24f, 0.24f) };
        cube.SurfaceSetMaterial(0, new StandardMaterial3D
        {
            VertexColorUseAsAlbedo = true,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        });
        var mm = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            Mesh = cube,
            InstanceCount = MaxVfxParticles,
            VisibleInstanceCount = 0,
        };
        _vfxMesh = new MultiMeshInstance3D
        {
            Name = "ImpactAndDriftVfx",
            Multimesh = mm,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        AddChild(_vfxMesh);
    }

    private void SpawnImpactSparks(Vector3d posEnu, double speedMps)
    {
        if (_vfxMesh is null)
            return;
        var origin = _coordinates.ToGodot(posEnu + Vector3d.UnitZ * 0.65);
        var count = Math.Clamp((int)(speedMps * 0.8), 4, 8);
        for (var i = 0; i < count; i++)
        {
            var idx = _vfxWriteIdx;
            _vfxWriteIdx = (_vfxWriteIdx + 1) % MaxVfxParticles;
            var ang = (i / (float)count) * MathF.Tau + (_tick % 7) * 0.35f;
            var horiz = 3.2f + (i % 3) * 1.4f;
            _vfxPos[idx] = origin;
            _vfxVel[idx] = new Vector3(MathF.Cos(ang) * horiz, 2.8f + (i % 2) * 1.8f, MathF.Sin(ang) * horiz);
            _vfxMaxLife[idx] = 0.42f;
            _vfxLife[idx] = 0.42f;
            _vfxColors[idx] = i % 2 == 0 ? new Color(1.0f, 0.72f, 0.16f) : new Color(1.0f, 0.94f, 0.42f);
        }
    }

    private void SpawnDriftSmoke(Vector3d posEnu, double headingRadians)
    {
        if (_vfxMesh is null)
            return;
        var backX = -Math.Cos(headingRadians) * 1.3;
        var backY = -Math.Sin(headingRadians) * 1.3;
        var origin = _coordinates.ToGodot(posEnu + new Vector3d(backX, backY, 0.22));
        var idx = _vfxWriteIdx;
        _vfxWriteIdx = (_vfxWriteIdx + 1) % MaxVfxParticles;
        _vfxPos[idx] = origin + new Vector3(((_tick % 3) - 1) * 0.35f, 0f, 0f);
        _vfxVel[idx] = new Vector3(0f, 1.35f, 0f);
        _vfxMaxLife[idx] = 0.55f;
        _vfxLife[idx] = 0.55f;
        _vfxColors[idx] = new Color(0.84f, 0.86f, 0.88f);
    }

    private void StepImpactVfx(double dt)
    {
        if (_vfxMesh is null)
            return;
        var fdt = (float)dt;
        var mm = _vfxMesh.Multimesh;
        var visible = 0;
        for (var i = 0; i < MaxVfxParticles; i++)
        {
            if (_vfxLife[i] <= 0f)
                continue;
            _vfxLife[i] -= fdt;
            if (_vfxLife[i] <= 0f)
                continue;
            _vfxPos[i] += _vfxVel[i] * fdt;
            _vfxVel[i].Y -= 9.5f * fdt;
            if (_vfxVel[i].Y < -1.5f && _vfxColors[i].R < 0.95f)
                _vfxVel[i].Y = 0.8f;
            var s = Math.Max(0.05f, (_vfxLife[i] / Math.Max(0.01f, _vfxMaxLife[i])) * 1.25f);
            mm.SetInstanceTransform(visible, new Transform3D(Basis.Identity.Scaled(new Vector3(s, s, s)), _vfxPos[i]));
            mm.SetInstanceColor(visible, _vfxColors[i]);
            visible++;
        }
        mm.VisibleInstanceCount = visible;
    }

    private void DisposeCachedSectors()
    {
        foreach (var (_, cached) in _sectorCache)
        {
            if (IsInstanceValid(cached.Node) && cached.Node.GetParent() is null)
                cached.Node.Free();
        }
        _sectorCache.Clear();
    }

    private static WorldSectorCellId GetStreamingSectorCell(Vector3d enu) => new(
        (int)Math.Floor((enu.X - OldCenterMvpWorldAssembler.MvpOriginEast) / OldCenterMvpWorldAssembler.SectorSizeMetres),
        (int)Math.Floor((enu.Y - OldCenterMvpWorldAssembler.MvpOriginNorth) / OldCenterMvpWorldAssembler.SectorSizeMetres));

    private void UpdateSectorStreaming(Vector3d playerEnu)
    {
        _lastStreamingSector = GetStreamingSectorCell(playerEnu);
        WesternNeighborhoods.CollectSectors(playerEnu, _wantedSectors);
        var wanted = _wantedSectors;
        var changed = false;

        // Unload far sectors cleanly (keep built geometry & colliders cached to avoid GC/allocation spikes on re-entry)
        foreach (var existing in _builtSectors.ToArray())
        {
            if (wanted.Contains(existing))
                continue;
            if (_sectorNodes.TryGetValue(existing, out var node))
            {
                _streamedBlocksRoot.RemoveChild(node);
                _sectorNodes.Remove(existing);
                _detachedSectors.AddLast(existing);
            }
            _sectorObstacles.Remove(existing);
            _builtSectors.Remove(existing);
            changed = true;
        }

        // Stream procedural neighborhood city blocks inside newly entered 100x100 m sectors!
        foreach (var sector in wanted)
        {
            if (_builtSectors.Contains(sector))
                continue;
            _builtSectors.Add(sector);
            if (!_sectorCache.TryGetValue(sector, out var cached))
            {
                var obstacles = new List<ObstacleBoxEnu>(4);
                var sectorNode = BuildProceduralCitySector(sector, obstacles);
                cached = (sectorNode, obstacles);
                _sectorCache[sector] = cached;
            }
            else _detachedSectors.Remove(sector);
            _sectorNodes[sector] = cached.Node;
            _sectorObstacles[sector] = cached.Obstacles;
            _streamedBlocksRoot.AddChild(cached.Node);
            changed = true;
        }

        while (_detachedSectors.Count > DetachedSectorLimit)
        {
            var oldest = _detachedSectors.First!.Value;
            _detachedSectors.RemoveFirst();
            _sectorCache[oldest].Node.Free();
            _sectorCache.Remove(oldest);
        }

        if (changed || _cityBlockObstacles.Count == 0)
        {
            _cityBlockObstacles.Clear();
            _cityBlockObstacles.AddRange(_manifestObstacles);
            foreach (var list in _sectorObstacles.Values)
                _cityBlockObstacles.AddRange(list);
            _hasNearbyObstacleAnchor = false;
        }
    }

    private Node3D BuildProceduralCitySector(WorldSectorCellId sector, List<ObstacleBoxEnu> obstaclesOut)
    {
        var minE = OldCenterMvpWorldAssembler.MvpOriginEast + sector.SectorX * OldCenterMvpWorldAssembler.SectorSizeMetres;
        var minN = OldCenterMvpWorldAssembler.MvpOriginNorth + sector.SectorY * OldCenterMvpWorldAssembler.SectorSizeMetres;
        var sectorCenterEnu = new Vector3d(minE + 50.0, minN + 50.0, 100.0);
        var sectorOriginG = _coordinates.ToGodot(sectorCenterEnu);
        var node = new Node3D { Name = sector.WireId, Position = sectorOriginG };

        // Leave the tutorial Commerce Street block, Central Park, City Hall/Viaduct, Waterfront Pier bridge lane, Port Harbor quay, Serra mountain, and Ocean free of generic blocks
        if (sector.SectorX >= 0 && ((sector.SectorX <= 2 && sector.SectorY == 0) ||
            (sector.SectorX is >= 2 and <= 4 && sector.SectorY is >= 2 and <= 4) ||
            (sector.SectorX is >= 4 and <= 7 && sector.SectorY is >= 4 and <= 5) ||
            (sector.SectorX >= 17 && sector.SectorY is 4 or 5) ||
            (sector.SectorY >= 17 && sector.SectorX < 10) ||
            (sector.SectorX >= 10 && sector.SectorY >= 10) ||
            sector.SectorX >= 18))
        {
            return node;
        }

        var rng = new Random(sector.SectorX * 7919 + sector.SectorY * 104729 + 31);
        var isPort = sector.SectorY >= 10;
        var isWaterfront = sector.SectorX >= 10 && sector.SectorY < 10;

        var sectorBatch = new GsaStaticMeshBatcher();
        var trim = GsaMeshBuilder.SolidMat(Colors.White);
        StaticBody3D? sectorCollider = null;

        // Place 2x2 sub-block buildings with 24 m avenue corridors clear along sector edges!
        foreach (var (ox, oy) in new (double, double)[] { (26, 26), (74, 26), (26, 74), (74, 74) })
        {
            if (rng.NextDouble() < 0.18) continue;
            var e = minE + ox;
            var n = minN + oy;
            var w = 24f + (float)rng.NextDouble() * 8f;
            var d = 24f + (float)rng.NextDouble() * 8f;
            var h = isWaterfront ? 18f + (float)rng.NextDouble() * 28f
                  : isPort ? 8f + (float)rng.NextDouble() * 10f
                  : 10f + (float)rng.NextDouble() * 16f;
            // City sectors are 100 m wide and the painted avenues repeat every
            // 120 m, so sector-edge setbacks alone do not keep this grid clear.
            if (OldCenterTrafficNetwork.OverlapsAvenueGrid(e, n, w, d) ||
                GimbalinaChallenge.OverlapsCourse(e, n, w, d) ||
                OldCenterMvpWorldAssembler.OverlapsSurveyCorridor(e, n, w, d) ||
                BusSurveyCorridor.OverlapsBuildings(e, n, w, d) || PortTunnelSurvey.OverlapsBuilding(e, n, w, d) ||
                PortViaductSurvey.OverlapsBuilding(e, n, w, d) || WaterfrontRainSurvey.OverlapsBuilding(e, n, w, d) ||
                PortWorksSurvey.OverlapsBuilding(e, n, w, d) || FinalCityPavementSurvey.OverlapsBuildings(e, n, w, d))
                continue;
            if (sector.SectorX < 0 && (WesternNeighborhoods.Streets.Any(r => r.Intersects(e, n, w + 5, d + 5)) ||
                sector == GetStreamingSectorCell(WesternNeighborhoods.Market) || sector == GetStreamingSectorCell(WesternNeighborhoods.Depot)))
                continue;
            var groundZ = GetTerrainElevationEnu(e, n);
            var centerEnu = new Vector3d(e, n, groundZ + h * 0.5);
            var localPos = _coordinates.ToGodot(centerEnu) - sectorOriginG;
            var bldgName = $"Bldg_{sector.SectorX}_{sector.SectorY}_{(int)ox}_{(int)oy}";

            obstaclesOut.Add(new ObstacleBoxEnu(bldgName, centerEnu, new Vector3d(w, d, h), true));

            sectorCollider ??= new StaticBody3D { Name = "SectorColliders", CollisionLayer = 1, CollisionMask = 1 };
            sectorCollider.AddChild(new CollisionShape3D
            {
                Name = bldgName,
                Position = localPos,
                Shape = new BoxShape3D { Size = new Vector3(w, h, d) },
            });

            var style = isPort ? ("bldg_sec_ware_uv", "warehouse", false)
                      : isWaterfront ? ("bldg_sec_glass_uv", "glass_tower", false)
                      : rng.Next(3) switch
                      {
                          0 => ("bldg_sec_comm_uv", "facade_commercial", true),
                          1 => ("bldg_sec_res_uv", "facade_residential", true),
                          _ => ("bldg_sec_conc_uv", "facade_concrete", true),
                      };
            var bMat = GsaRetroTextures.CreateWorldMaterial(style.Item1, style.Item2, Colors.White, triplanar: false, nightWindowGlow: style.Item3);
            sectorBatch.AddBox(bMat, localPos, new Vector3(w, h, d), uvScale: 0.095f);

            // Sculpted Art-Deco stepped upper setback & rooftop penthouse / water tank to avoid flat box silhouettes!
            if (h > 15f && !isPort)
            {
                var ph = 5f + (float)rng.NextDouble() * 7f;
                sectorBatch.AddBox(bMat, localPos + new Vector3(0f, h * 0.5f + ph * 0.5f, 0f), new Vector3(w * 0.64f, ph, d * 0.64f), uvScale: 0.095f);
                sectorBatch.AddBox(trim, localPos + new Vector3(0f, h * 0.5f + ph + 2.75f, 0f), new Vector3(0.35f, 5.5f, 0.35f), vertexColor: new Color(.46f,.48f,.52f));
            }
            else if (!isPort)
            {
                sectorBatch.AddBox(trim, localPos + new Vector3(-w * 0.25f, h * 0.5f + 0.9f, 0f), new Vector3(2.4f, 1.8f, 2.4f), vertexColor: new Color(.18f,.44f,.72f));
            }
        }

        // Add sector street tree directly into the sector batch
        var treeLocal = _coordinates.ToGodot(new Vector3d(minE + 10.0, minN + 12.0, GetTerrainElevationEnu(minE + 10.0, minN + 12.0))) - sectorOriginG;
        sectorBatch.AddCylinder(trim, treeLocal + new Vector3(0f, 1.35f, 0f), 0.16f, 0.22f, 2.7f, radialSegments: 6, vertexColor: new Color(.34f,.22f,.13f));
        sectorBatch.AddBox(trim, treeLocal + new Vector3(0f, 3.25f, 0f), new Vector3(2.8f, 2.2f, 2.8f), vertexColor: new Color(.18f,.44f,.18f));

        if (sectorCollider is not null)
            node.AddChild(sectorCollider);
        var batchMesh = sectorBatch.BuildSingleMeshInstance("SectorMesh", GeometryInstance3D.ShadowCastingSetting.Off, visibilityRangeEnd: 420f);
        if (batchMesh is not null)
            node.AddChild(batchMesh);

        return node;
    }

    public double GetTerrainElevationEnu(double east, double north) =>
        _landmarks.SampleDriveableElevationEnu(east, north);

    private void BuildWorldParkedVehicles(Node3D visualBase)
    {
        var spots = new (LocomotionMode Mode, Vector3d Pos, double Heading)[]
        {
            (LocomotionMode.Bicycle, new Vector3d(500285, 7400338, 100.0), 0.0),
            (LocomotionMode.Scooter, new Vector3d(500116, 7400038, 100.0), Math.PI * 0.5),
            (LocomotionMode.Car, new Vector3d(500220, 7400022, 100.0), Math.PI),
            (LocomotionMode.Kombi, new Vector3d(500450, 7401140, 100.0), 0.0),
            (LocomotionMode.Pickup, new Vector3d(501035, 7401035, 100.0), Math.PI * 0.25),
            (LocomotionMode.Van, new Vector3d(501260, 7400140, 100.0), Math.PI),
        };
        foreach (var (mode, pos, heading) in spots)
        {
            var groundedPos = new Vector3d(pos.X, pos.Y, GetTerrainElevationEnu(pos.X, pos.Y));
            var rig = GsaMeshBuilder.BuildPlayerRig(mode);
            rig.Root.Name = $"ParkedWorld_{mode}";
            rig.Root.Position = _coordinates.ToGodot(groundedPos);
            rig.Root.Rotation = new Vector3(0f, (float)(heading - Math.PI / 2.0), 0f);
            var ring = GsaMeshBuilder.BuildBeaconRing("BoardRing", new Color(0.24f, 0.88f, 0.96f), 1.8f, 0.55f);
            rig.Root.AddChild(ring);
            var lbl = new Label3D
            {
                Text = Text($"platform.{mode.ToString().ToLowerInvariant()}.name"),
                Position = new Vector3(0f, 2.35f, 0f),
                FontSize = 32,
                PixelSize = 0.007f,
                Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
                Modulate = new Color(0.32f, 0.92f, 0.96f),
                OutlineModulate = Colors.Black,
                OutlineSize = 4,
                AlphaCut = Label3D.AlphaCutMode.Disabled,
                VisibilityRangeEnd = 36f,
            };
            rig.Root.AddChild(lbl);
            _parkedVehicleLabels.Add(lbl);
            visualBase.AddChild(rig.Root);
            _worldParkedVehicles.Add((mode, groundedPos, heading, rig.Root));
        }
        SyncWorldParkedVehicleVisibility();
    }

    public string GetRegionIdForEnu(Vector3d enu)
    {
        if (enu.X >= 501000.0 && enu.Y >= 7401000.0) return "serra";
        if (enu.Y >= 7401000.0) return "port";
        if (enu.X >= 501000.0) return "waterfront";
        return "old_center";
    }

    private bool CityMayEnterRegion(Vector3d current, Vector3d candidate)
    {
        var destination = GetRegionIdForEnu(candidate);
        return _isSandbox || _campaignState.UnlockedRegions.Contains(destination) ||
            GetRegionIdForEnu(current) == destination;
    }

    private string GetDistrictBannerKey(Vector3d enu) => GetRegionIdForEnu(enu) switch
    {
        "port" when enu.X < WesternNeighborhoods.Seam => "district.west.freight",
        "old_center" when enu.X < WesternNeighborhoods.Seam => "district.west.market",
        "port" => "district.port",
        "waterfront" => "district.waterfront",
        "serra" => "district.serra",
        _ => (enu.Y < 7400100.0 && enu.X < 500300.0) ? "district.old_center.commerce" : "district.old_center",
    };

    public override void _Process(double delta)
    {
        GsaScreenshotHelper.TryCaptureOnFrame(this, ++_renderFrames, targetFrame: 35);
        _perfProbe?.StepFrame(this);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (delta <= 0) return;
        _tick++;
        if (_quickMarketJob)
        {
            StepMarketJob(delta);
            return;
        }

        if (_citySaveSmoke && !_citySaveSmokeCompleted)
        {
            if (_tick >= 2)
            {
                try { RunCitySaveSmoke(); }
                catch (Exception error)
                {
                    GD.PushError(error.ToString());
                    SetPhysicsProcess(false);
                    GetTree().Quit(1);
                }
            }
            return;
        }

        var weather = _calendar.StepPhysical(delta);
        if (UpdateDrainageWeather()) weather = _calendar.ExportSnapshot();
        var activePos = CurrentPositionEnu();
        var activeHeading = CurrentHeadingRadians();
        var previousPlayerPosition = activePos;
        var previousHeading = activeHeading;
        var activeMode = CurrentActiveMode();
        var activeSpeed = 0.0;
        var activePitch = 0.0;
        var activeRoll = 0.0;
        var saveTrafficImpact = false;
        StepCityTraffic(delta, activePos, weather);
        if (!_quickParkRun && !_citySaveSmoke)
            StepCommerceBoulevardTraffic(delta, activePos, weather);

        var input = _mobility.SampleLiveInput(_carSim?.SpeedMetresPerSecond ?? _locomotion.ForwardSpeedMetresPerSecond);
        input = ApplyCityEverydayInput(input, activeMode);
        input = ApplyStreetDogAndMarathonSlowdown(input, activeMode, activePos);
        var district = GetDistrictBannerKey(activePos);
        if (district != _lastDistrict)
        {
            _lastDistrict = district;
            _pendingDistrictPopup = Text(district);
        }

        _handbrakeActive = false;
        if (_carSim is not null && _locomotion.Mode >= LocomotionMode.Car)
        {
            var terrainZBefore = GetTerrainElevationEnu(_carSim.PositionEnu.X, _carSim.PositionEnu.Y);
            var prevCarPos = _carSim.PositionEnu;
            var speedLimit = _cityHazards.TirePunctured ? 6 : double.PositiveInfinity;
            if (_lidarEnabled && activeMode >= LocomotionMode.Kombi && IsTunnelCollection(_activeContract) && PortTunnelSurvey.IsSurveyLane(prevCarPos))
                speedLimit = Math.Min(speedLimit, PortTunnelSurvey.SurveySpeed);
            if (_lidarEnabled && activeMode >= LocomotionMode.Kombi && IsViaductCollection(_activeContract) && PortViaductSurvey.IsSurveyLane(prevCarPos))
                speedLimit = Math.Min(speedLimit, PortViaductSurvey.SurveySpeed);
            if (_lidarEnabled && activeMode >= LocomotionMode.Pickup && IsRainCollection(_activeContract) && WaterfrontRainSurvey.IsSurveyLane(prevCarPos))
                speedLimit = Math.Min(speedLimit, WaterfrontRainSurvey.SurveySpeed);
            if (_lidarEnabled && activeMode >= LocomotionMode.Kombi && IsWorksSurvey(_activeContract) && PortWorksSurvey.IsSurveyLane(prevCarPos))
                speedLimit = Math.Min(speedLimit, PortWorksSurvey.SurveySpeed);
            if (_lidarEnabled && activeMode == LocomotionMode.Van && IsFinalPavementSurvey(_activeContract) &&
                FinalCityPavementSurvey.LaneAt(prevCarPos) is not null)
                speedLimit = Math.Min(speedLimit, FinalCityPavementSurvey.SurveySpeed);
            if (_lidarEnabled && activeMode >= LocomotionMode.Pickup && IsSerraEarthworksSurvey(_activeContract) &&
                SerraEarthworksSector.ContainsLane(prevCarPos))
                speedLimit = Math.Min(speedLimit, FinalCityPavementSurvey.SurveySpeed);
            if (_lidarEnabled && activeMode == LocomotionMode.Van && TryGetProceduralPavementSector(_activeContract, out var procPavCar) &&
                procPavCar.ContainsLane(prevCarPos))
                speedLimit = Math.Min(speedLimit, FinalCityPavementSurvey.SurveySpeed);
            var handbrake = !_gtaHud.IsCutsceneVisible && Input.IsPhysicalKeyPressed(Key.Space) && Math.Abs(_carSim.SpeedMetresPerSecond) > 3.0;
            _handbrakeActive = handbrake;
            var carSteer = handbrake ? Math.Clamp(input.Steer * 1.45, -1.0, 1.0) : input.Steer;
            var carBrake = handbrake ? Math.Max(input.Brake, 0.35) : input.Brake;
            var carStep = _carSim.StepMotion(
                delta,
                input.Throttle,
                carBrake,
                carSteer,
                weather.SurfaceGripMultiplier,
                0.0,
                _fleet.GetSkillRank(SkillTrackKind.DefensiveDriving),
                speedLimitMetresPerSecond: speedLimit);

            var carRadius = PlatformProfile.ForMode(activeMode).CollisionRadiusMetres;
            var resolvedPos = ResolveObstaclePushout(prevCarPos, carStep.PositionEnu, carRadius, out var hitId);
            if (hitId is not null)
            {
                var intendedDist = Math.Sqrt(
                    (carStep.PositionEnu.X - prevCarPos.X) * (carStep.PositionEnu.X - prevCarPos.X) +
                    (carStep.PositionEnu.Y - prevCarPos.Y) * (carStep.PositionEnu.Y - prevCarPos.Y));
                var actualDist = Math.Sqrt(
                    (resolvedPos.X - prevCarPos.X) * (resolvedPos.X - prevCarPos.X) +
                    (resolvedPos.Y - prevCarPos.Y) * (resolvedPos.Y - prevCarPos.Y));
                var preserved = intendedDist > 1e-5 ? actualDist / intendedDist : 0.0;
                var impactSpeed = Math.Abs(carStep.SpeedMetresPerSecond);
                _carSim.DampSpeedOnWallSlide(preserved);
                if (_wallImpactCooldown <= 0.0 && impactSpeed > 3.2)
                {
                    _wallImpactCooldown = 0.40;
                    _audio.PlayCollisionThud(impactSpeed);
                    _chaseCamera.TriggerShake(0.32f, 0.32f);
                    SpawnImpactSparks(resolvedPos, impactSpeed);
                    var imp = _carSim.ApplyCollisionImpact(impactSpeed * 0.65, hitId, _fleet.GetSkillRank(SkillTrackKind.DefensiveDriving));
                    if (imp.TriggersRackMisalignment)
                    {
                        _rackMisaligned = true;
                        _feedbackText = Text("city.rack.misaligned");
                        _audio.PlayAlert(critical: true);
                    }
                }
            }

            var trafficContact = ResolveCityTrafficContact(delta, activeMode, prevCarPos, ref resolvedPos);
            if (trafficContact is { } vehicleHit)
            {
                saveTrafficImpact = ApplyCityTrafficImpact(vehicleHit, activeMode);
                SpawnImpactSparks(resolvedPos, Math.Max(4.0, vehicleHit.ClosingSpeedMetresPerSecond));
                if (vehicleHit.AgentId.StartsWith("ped_", StringComparison.Ordinal) ||
                    vehicleHit.AgentId.StartsWith("npc_", StringComparison.Ordinal))
                    _carSim.DampSpeedOnWallSlide(0.30);
                else
                    _carSim.StopAtExternalContact();
            }
            if (!_quickParkRun && !_citySaveSmoke && ResolveCommerceTrafficContact(delta, activeMode, prevCarPos, ref resolvedPos))
            {
                _carSim.DampSpeedOnWallSlide(0.25);
            }

            if (!CityMayEnterRegion(prevCarPos, resolvedPos))
            {
                resolvedPos = prevCarPos;
                _carSim.StopAtExternalContact();
                _feedbackText = Text("city.story.region_locked");
            }
            else if (!CityMayEnterBusLane(prevCarPos, resolvedPos, weather))
            {
                resolvedPos = prevCarPos;
                _carSim.StopAtExternalContact();
                _feedbackText = Text("city.bus.window_closed");
            }

            var terrainZ = GetTerrainElevationEnu(resolvedPos.X, resolvedPos.Y);
            var finalCarPos = new Vector3d(
                Math.Clamp(resolvedPos.X, WesternNeighborhoods.West + 5, 501995),
                Math.Clamp(resolvedPos.Y, SouthAccessRoadMinimumNorth, 7401995),
                terrainZ);
            _carSim.ApplyExternalPositionAdjustment(finalCarPos);

            // Keep LocomotionSimulator synced with Car position for smooth dismount/remount
            _locomotion.RepositionSafeAfterRecovery(finalCarPos, activeMode, carStep.HeadingRadians, refillAutonomy: false, clearStorage: false);
            // Update car's internal position back if clamped/elevated
            activePos = finalCarPos;
            activeHeading = carStep.HeadingRadians;
            activeSpeed = _carSim.SpeedMetresPerSecond;
            activePitch = carStep.PitchRadians + Math.Clamp((terrainZ - terrainZBefore) * 0.4, -0.25, 0.25);
            activeRoll = carStep.RollRadians;

            if ((handbrake || (input.Brake > 0.45 && activeSpeed > 5.0)) && _tick % 2 == 0)
                SpawnDriftSmoke(finalCarPos, activeHeading);

            if (!_citySaveSmoke && _stuntJumpCooldown <= 0.0 && Math.Abs(activeSpeed) >= 13.5 && terrainZ >= 104.2 &&
                ((finalCarPos.X is >= 500640.0 and <= 500720.0 && finalCarPos.Y is >= 7400472.0 and <= 7400486.0) ||
                 (finalCarPos.X is >= 501770.0 and <= 501850.0 && finalCarPos.Y is >= 7400440.0 and <= 7400456.0)))
            {
                _stuntJumpCooldown = 25.0;
                _ledger.RecordActivityReward($"stunt_{_tick}", "stunt_jump", _calendar.CalendarTimeSeconds, 15, "stunt", "city.stunt.jump");
                _audio.PlayMissionPassedFanfare();
                _gtaHud.TriggerCelebrationBanner(Text("city.stunt.jump"), "+15 C$");
            }
        }
        else
        {
            var sprintBoost = GimbalinaChallenge.IsEligible(activeMode) &&
                (_quickParkRun || (_activeContract is null &&
                    (_parkRun.State == ParkRunState.Riding || GimbalinaChallenge.IsInSprintCorridor(activePos))))
                ? GimbalinaChallenge.SprintSpeedMultiplier
                : 1.0;
            var step = _locomotion.Step(delta, input, 0.0, weather.SurfaceGripMultiplier, GetNearbyObstacles(activePos),
                p => GetTerrainElevationEnu(p.X, p.Y), sprintBoost);
            activePos = step.PositionEnu;
            activeHeading = step.HeadingRadians;
            activeSpeed = step.ForwardSpeedMetresPerSecond;
            if (!_quickParkRun && HitsParkedVehicle(previousPlayerPosition, activePos, PlatformProfile.ForMode(activeMode).CollisionRadiusMetres, out _))
            {
                activePos = previousPlayerPosition;
                _locomotion.StopAtExternalContact(activePos);
                activeSpeed = 0;
            }
            var contact = ResolveCityTrafficContact(delta, activeMode, previousPlayerPosition, ref activePos);
            if (contact is { } trafficHit)
            {
                activePos = new Vector3d(activePos.X, activePos.Y, GetTerrainElevationEnu(activePos.X, activePos.Y));
                _locomotion.StopAtExternalContact(activePos);
                activeSpeed = 0;
                ApplyCityTrafficImpact(trafficHit, activeMode);
            }
            if (!_quickParkRun && !_citySaveSmoke && ResolveCommerceTrafficContact(delta, activeMode, previousPlayerPosition, ref activePos))
            {
                activePos = new Vector3d(activePos.X, activePos.Y, GetTerrainElevationEnu(activePos.X, activePos.Y));
                _locomotion.StopAtExternalContact(activePos);
                activeSpeed = 0;
            }
            if (!CityMayEnterRegion(previousPlayerPosition, activePos))
            {
                activePos = previousPlayerPosition;
                _locomotion.StopAtExternalContact(activePos);
                activeSpeed = 0;
                _feedbackText = Text("city.story.region_locked");
            }
            if (step.Collided && step.ImpactDeltaVMetresPerSecond > 1.2)
                _gimbalina.ApplyStartle(StartleEventKind.Pothole);
            activePitch = Math.Clamp((_lastSpeedMps - activeSpeed) * 0.04, -0.14, 0.14);
            activeRoll = Math.Clamp(input.Steer * Math.Abs(activeSpeed) * 0.03, -0.14, 0.14);
        }

        if (activeMode == LocomotionMode.Bicycle && _parkRun.State == ParkRunState.Riding)
        {
            // A coordinated turn leans the bike by atan(lateral acceleration / gravity).
            var yawRate = Math.IEEERemainder(activeHeading - previousHeading, Math.Tau) / delta;
            var lean = Math.Atan(activeSpeed * yawRate / 9.80665);
            _parkBankRadians += (lean - _parkBankRadians) * (1 - Math.Exp(-delta / .085));
            activeRoll = _parkBankRadians;
        }
        else _parkBankRadians = activeRoll;

        if (saveTrafficImpact) SaveHazardChange();
        _lastSpeedMps = activeSpeed;
        _lastAngularVelocityRadPerSec = Math.IEEERemainder(activeHeading - previousHeading, Math.Tau) / delta;
        _joltBlurRemainingSeconds = Math.Max(0.0, _joltBlurRemainingSeconds - delta);
        StepCityEverydayEncounters(delta, activePos, activeSpeed, activeMode);
        var gStep = _gimbalina.Step(delta, isResting: Math.Abs(activeSpeed) < 0.1,
            bodyPitchRadians: activePitch, bodyRollRadians: activeRoll);
        if (gStep.HasFledToSafety) _locomotion.MarkGimbalinaFled();
        _mobility.SetGimbalinaPresent(!gStep.HasFledToSafety);

        var brakingNow = input.Brake > 0.1 || input.Throttle < -0.1 || _handbrakeActive;
        _mobility.SetVisualPlatformMode(activeMode);
        _mobility.SyncAvatarPose(activePos, activeHeading, delta, activeSpeed, input.Steer, activePitch, activeRoll,
            gStep.Stress, gStep.ResidualPitchRadians, gStep.ResidualRollRadians, weather.IsNight, brakingNow);

        if (activeMode == LocomotionMode.OnFoot)
            _mobility.SyncParkedVehicle(_benchRoot, _locomotion.MountedVehicleMode, _locomotion.HandcartPositionEnu, _locomotion.HandcartHeadingRadians);
        else
            _mobility.SyncParkedVehicle(_benchRoot, null, Vector3d.Zero, 0.0);

        if (_lastStreamingSector != GetStreamingSectorCell(activePos))
            UpdateSectorStreaming(activePos);

        StepCityPointView(activePos);
        _cityVisuals.UpdateAnimatedProps(delta, _traffic.Simulator);
        _atmosphere.Update(weather, _coordinates.ToGodot(activePos), delta);
        _audio.Step(delta, gStep.Stress, activeMode <= LocomotionMode.Bicycle, weather.IsRaining, activeSpeed, activeMode, brakingNow);
        StepImpactVfx(delta);

        // Step world hazards, police blitz, absurd events & Chicken Challenge (200 m track)
        StepCityHazardsAndEvents(delta, activePos, activeSpeed, activeMode);
        if (!_quickParkRun && !_citySaveSmoke)
            StepEarlyStreetAndSpotterHazards(delta, activePos, activeSpeed, activeMode, weather);
        StepCityStreetInteractions(delta, activePos, activeHeading, activeSpeed, activeMode, input);
        StepParkRun(delta, previousPlayerPosition, activePos, activeMode, gStep);

        // Rotate collectibles & check proximity pickup / benchmark occupation
        StepCollectiblesAndBenchmarks(delta, activePos, activeMode);

        // Live LiDAR continuous rotating sweep on L4+ platforms!
        StepCityNavigation(delta, activePos, activeHeading, activeMode, weather.IsRaining);
        StepLiveLidar(delta, activePos, activeHeading, activeMode, weather.IsRaining);

        // Camera capture tick (Automatic MMS trigger by default, or Manual [C])
        _autoCamera.StepCooldown(delta, _cityHazards.Lens.ObstructionFraction);
        if (_camScheduler.IsCaptureTick(_tick) &&
            (_captureRequested || ShouldAutoCaptureThisTick(activePos, activeHeading, activeSpeed, weather)))
        {
            var wasManual = _captureRequested;
            _captureRequested = false;
            CaptureCityPhoto(activePos, activeHeading, activeSpeed, weather, isAutoTriggered: !wasManual);
        }

        var attn = StepCityFactionHazards(delta, activePos, activeSpeed, activeMode);

        _chaseCamera.Update(delta, _coordinates.ToGodot(activePos), activeHeading, activeSpeed, activeMode,
            GetWorld3D().DirectSpaceState, gStep.Stress, _calendar.CalendarTimeSeconds);

        _hudElapsed += delta;
        if (_hudElapsed >= 0.1)
        {
            _hudElapsed = 0;
            RefreshParkHud();
            RefreshParkedVehicleLabels();
            if (_gtaHud.Layer.Visible) RefreshCityHud(0.1, activePos, activeHeading, activeMode, weather, gStep.Stress, attn);
            if (_tabletPanel.Visible) RefreshCityHazardStatus();
            if (_tabletPanel.Visible && _tabletTabs.CurrentTab is MapTabletTab or TechnicalTabletTab)
                RefreshTechnicalTablet();
        }
    }

    private IReadOnlyList<ObstacleBoxEnu> GetNearbyObstacles(Vector3d pos)
    {
        if (!_hasNearbyObstacleAnchor ||
            Math.Abs(pos.X - _nearbyObstacleAnchor.X) > 20.0 ||
            Math.Abs(pos.Y - _nearbyObstacleAnchor.Y) > 20.0)
        {
            _nearbyObstacles.Clear();
            const double radius = 48.0;
            foreach (var box in _cityBlockObstacles)
            {
                if (!box.Collision) continue;
                if (pos.X + radius >= box.MinX && pos.X - radius <= box.MaxX &&
                    pos.Y + radius >= box.MinY && pos.Y - radius <= box.MaxY)
                {
                    _nearbyObstacles.Add(box);
                }
            }
            if (_roadblockObstacle is { } roadblock) _nearbyObstacles.Add(roadblock);
            _nearbyObstacleAnchor = pos;
            _hasNearbyObstacleAnchor = true;
        }
        return _nearbyObstacles;
    }

    private Vector3d ResolveObstaclePushout(Vector3d prevPos, Vector3d candidate, double radius, out string? hitId)
    {
        hitId = null;
        var cur = prevPos;
        var nearby = GetNearbyObstacles(candidate);

        // Depenetrate first if starting embedded in an obstacle edge
        foreach (var box in nearby)
        {
            if (!box.Collision) continue;
            if (cur.X + radius > box.MinX && cur.X - radius < box.MaxX &&
                cur.Y + radius > box.MinY && cur.Y - radius < box.MaxY &&
                cur.Z + 1.8 > box.MinZ && cur.Z + 0.05 < box.MaxZ)
            {
                var penLeft = (cur.X + radius) - box.MinX;
                var penRight = box.MaxX - (cur.X - radius);
                var penDown = (cur.Y + radius) - box.MinY;
                var penUp = box.MaxY - (cur.Y - radius);
                var minPen = Math.Min(Math.Min(penLeft, penRight), Math.Min(penDown, penUp));
                const double skin = 1e-3;
                if (minPen == penLeft) cur = new Vector3d(box.MinX - radius - skin, cur.Y, cur.Z);
                else if (minPen == penRight) cur = new Vector3d(box.MaxX + radius + skin, cur.Y, cur.Z);
                else if (minPen == penDown) cur = new Vector3d(cur.X, box.MinY - radius - skin, cur.Z);
                else cur = new Vector3d(cur.X, box.MaxY + radius + skin, cur.Z);
                hitId ??= box.Id;
            }
        }

        var dx = candidate.X - cur.X;
        var dy = candidate.Y - cur.Y;
        var dz = candidate.Z - cur.Z;
        var dist = Math.Sqrt(dx * dx + dy * dy);
        var steps = Math.Max(1, (int)Math.Ceiling(dist / 0.35));
        var stepX = dx / steps;
        var stepY = dy / steps;
        var stepZ = dz / steps;

        for (var s = 0; s < steps; s++)
        {
            // X-axis substep with wall sliding
            if (Math.Abs(stepX) > 1e-9)
            {
                var nextX = cur.X + stepX;
                foreach (var box in nearby)
                {
                    if (!box.Collision) continue;
                    if (nextX + radius > box.MinX && nextX - radius < box.MaxX &&
                        cur.Y + radius > box.MinY && cur.Y - radius < box.MaxY &&
                        cur.Z + 1.8 > box.MinZ && cur.Z + 0.05 < box.MaxZ)
                    {
                        hitId ??= box.Id;
                        const double skin = 1e-3;
                        nextX = stepX > 0 ? box.MinX - radius - skin : box.MaxX + radius + skin;
                    }
                }
                cur = new Vector3d(nextX, cur.Y, cur.Z);
            }

            // Y-axis substep with wall sliding
            if (Math.Abs(stepY) > 1e-9)
            {
                var nextY = cur.Y + stepY;
                foreach (var box in nearby)
                {
                    if (!box.Collision) continue;
                    if (cur.X + radius > box.MinX && cur.X - radius < box.MaxX &&
                        nextY + radius > box.MinY && nextY - radius < box.MaxY &&
                        cur.Z + 1.8 > box.MinZ && cur.Z + 0.05 < box.MaxZ)
                    {
                        hitId ??= box.Id;
                        const double skin = 1e-3;
                        nextY = stepY > 0 ? box.MinY - radius - skin : box.MaxY + radius + skin;
                    }
                }
                cur = new Vector3d(cur.X, nextY, cur.Z);
            }

            cur = new Vector3d(cur.X, cur.Y, cur.Z + stepZ);
        }

        // Collide against unoccupied visible world parked vehicles
        if (HitsParkedVehicle(prevPos, cur, radius, out var parkedHitId))
        {
            hitId ??= parkedHitId;
            return prevPos;
        }

        return cur;
    }

    private bool HitsParkedVehicle(Vector3d prevPos, Vector3d cur, double radius, out string? hitId)
    {
        hitId = null;
        foreach (var parked in _worldParkedVehicles)
        {
            if (!parked.Root.Visible || Math.Abs(cur.Z - parked.PosEnu.Z) > 1.8)
                continue;
            const double pHalf = 1.05;
            if (Math.Abs(prevPos.X - parked.PosEnu.X) < pHalf + radius &&
                Math.Abs(prevPos.Y - parked.PosEnu.Y) < pHalf + radius)
                continue; // Do not trap actors spawned directly on a parked vehicle marker
            if (Math.Abs(cur.X - parked.PosEnu.X) < pHalf + radius &&
                Math.Abs(cur.Y - parked.PosEnu.Y) < pHalf + radius)
            {
                hitId = $"ParkedWorld_{parked.Mode}";
                return true;
            }
        }
        return false;
    }

    private void StepCityHazardsAndEvents(
        double dt,
        Vector3d pos,
        double speedMps,
        LocomotionMode mode)
    {
        _hazardCooldown = Math.Max(0.0, _hazardCooldown - dt);
        _wallImpactCooldown = Math.Max(0.0, _wallImpactCooldown - dt);
        _stuntJumpCooldown = Math.Max(0.0, _stuntJumpCooldown - dt);

        // 1. Pothole jolts & rack impact
        if (_hazardCooldown <= 0.0 && Math.Abs(speedMps) > PotholeTriggerSpeedMps(mode) && mode != LocomotionMode.OnFoot)
        {
            foreach (var hole in _landmarks.PotholeCentersEnu)
            {
                if (TrainingContractSession.HorizontalDistance(pos, hole) < 2.1)
                {
                    _hazardCooldown = 3.0;
                    _joltBlurRemainingSeconds = Math.Max(_joltBlurRemainingSeconds, 0.85);
                    _gimbalina.ApplyStartle(StartleEventKind.Pothole);
                    _audio.PlayCollisionThud(Math.Abs(speedMps) * 0.5);
                    _chaseCamera.TriggerShake(0.28f, 0.30f);
                    if (mode >= LocomotionMode.Car && Math.Abs(speedMps) > 9.0 && _carSim is not null)
                    {
                        var imp = _carSim.ApplyCollisionImpact(3.4, "pothole", _fleet.GetSkillRank(SkillTrackKind.DefensiveDriving));
                        if (imp.TriggersRackMisalignment)
                            _rackMisaligned = true;
                    }
                    _feedbackText = Text("city.hazard.pothole");
                    break;
                }
            }
        }

        // 2. Police Blitz speeding enforcement
        if (_hazardCooldown <= 0.0 &&
            Math.Abs(speedMps) > 12.0 &&
            TrainingContractSession.HorizontalDistance(pos, _landmarks.BlitzCheckpointEnu) < 10.5)
        {
            _hazardCooldown = 12.0;
            _ledger.ApplyTrafficFine($"blitz_{_tick}", "police_blitz", _calendar.CalendarTimeSeconds, 20, "city.hazard.blitz");
            _audio.PlayAlert(critical: true);
            _feedbackText = Text("city.hazard.blitz");
        }

        // 3. Absurd Urban Events (Trio Elétrico, Street Marathon, Pigeon Flock) respecting Calm City
        _absurdEvents.ApplyCalmPolicy(_calmPolicy.IsProtectionActive);
        _absurdEvents.StepEvents(dt);

        AbsurdUrbanEventState? activeEv = null;
        foreach (var ev in _absurdEvents.Events.Values)
        {
            if (ev.Active)
            {
                activeEv = ev;
                break;
            }
        }

        if (!_calmPolicy.IsProtectionActive && activeEv is null)
        {
            _nextAbsurdEventTimer -= dt;
            if (_nextAbsurdEventTimer <= 0.0)
            {
                _nextAbsurdEventTimer = 38.0;
                var kind = (AbsurdUrbanEventKind)((_tick / 100) % 3);
                var started = _absurdEvents.TryStartEvent(
                    $"evt_{_tick}", kind, _eventRoadGraph, ["seg_main"], "seg_entry", "seg_unique_bridge", 35.0,
                    isCalmContract: _activeContract?.Calm == true);
                if (started.Started)
                {
                    _feedbackText = Text(kind switch
                    {
                        AbsurdUrbanEventKind.TrioEletrico => "city.event.trio",
                        AbsurdUrbanEventKind.StreetMarathon => "city.event.marathon",
                        _ => "city.event.pigeons",
                    });
                }
            }
        }
        if (_landmarks.TrioTruckNode is not null)
            _landmarks.TrioTruckNode.Visible = activeEv?.Kind == AbsurdUrbanEventKind.TrioEletrico;
        if (_landmarks.MarathonPackNode is not null)
            _landmarks.MarathonPackNode.Visible = activeEv?.Kind == AbsurdUrbanEventKind.StreetMarathon;
        if (_landmarks.PigeonFlockNode is not null)
        {
            _landmarks.PigeonFlockNode.Visible = activeEv?.Kind == AbsurdUrbanEventKind.PigeonFlock;
            if (_landmarks.PigeonFlockNode.Visible)
                _landmarks.PigeonFlockNode.RotateY((float)dt * 1.4f);
        }
        if (!_quickParkRun && !_citySaveSmoke)
            StepProximityAbsurdEventEffects(dt, pos, mode, activeEv);

    }

    private void StepCollectiblesAndBenchmarks(double dt, Vector3d pos, LocomotionMode mode)
    {
        foreach (var (id, node) in _collectibleNodes)
        {
            node.RotateY((float)dt * 2.2f);
            if (!node.Visible) continue;
            if (_coordinates.ToMap(node.Position) is var itemPos &&
                TrainingContractSession.HorizontalDistance(pos, itemPos) < 2.2)
            {
                node.Visible = false;
                if (id.StartsWith("egg_", StringComparison.Ordinal))
                {
                    var spot = _activeEggs.FirstOrDefault(e => e.EggId == id);
                    if (spot is not null)
                    {
                        var outcome = _collectibles.CollectGoldenEgg(spot, _calendar.CalendarTimeSeconds, _ledger);
                        if (outcome.Succeeded && !outcome.AlreadyClaimed)
                        {
                            _audio.PlayPaymentSuccess();
                            _feedbackText = $"{Text("collectible.egg.reward")} (+{outcome.CoordsCredited} C$)";
                        }
                    }
                }
                else if (id.StartsWith("card_", StringComparison.Ordinal))
                {
                    var outcome = _collectibles.CollectProjectionCard(id, _geopedia);
                    if (outcome.Succeeded && !outcome.AlreadyClaimed)
                    {
                        var card = MvpCollectiblesCoordinator.AllSixProjectionCards.First(c => c.CardId == id);
                        _audio.PlayOffloadChime();
                        _feedbackText = Text(card.ProjectionNameKey);
                    }
                }
            }
        }

        if (mode == LocomotionMode.OnFoot)
        {
            string? nearBm = null;
            foreach (var bm in _geodeticNetwork.Benchmarks.Values)
            {
                if (TrainingContractSession.HorizontalDistance(pos, bm.PhysicalPositionEnu) <= 4.0)
                {
                    nearBm = bm.BenchmarkId;
                    break;
                }
            }
            if (nearBm is not null && !_collectibles.OccupiedLandmarkIds.Contains(nearBm))
            {
                if (_holdingBenchmarkId != nearBm)
                {
                    _holdingBenchmarkId = nearBm;
                    _benchmarkHoldSeconds = 0.0;
                }
                _benchmarkHoldSeconds += dt;
                if (_benchmarkHoldSeconds >= 5.0)
                {
                    _collectibles.OccupySurveyLandmark(nearBm, _benchmarkHoldSeconds, pos, _calendar.CalendarTimeSeconds, _ledger, _geopedia);
                    UpdateBenchmarkBeaconVisual(nearBm, occupied: true);
                    _audio.PlayPaymentSuccess();
                    _feedbackText = $"{Text("city.benchmark.occupied")} (+25 C$)";
                }
            }
            else
            {
                _holdingBenchmarkId = null;
                _benchmarkHoldSeconds = 0.0;
            }
        }
    }

    private static ArrayMesh BuildLidarPointMarkerMesh()
    {
        const float r = 0.12f;
        var v0 = new Vector3(0f, r, 0f);
        var v1 = new Vector3(0f, -r * 0.7f, r);
        var v2 = new Vector3(r * 0.866f, -r * 0.7f, -r * 0.5f);
        var v3 = new Vector3(-r * 0.866f, -r * 0.7f, -r * 0.5f);

        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = new[]
        {
            v0, v2, v1,
            v0, v3, v2,
            v0, v1, v3,
            v1, v2, v3,
        };
        arrays[(int)Mesh.ArrayType.Color] = new[]
        {
            Colors.White, Colors.White, Colors.White,
            Colors.White, Colors.White, Colors.White,
            Colors.White, Colors.White, Colors.White,
            Colors.White, Colors.White, Colors.White,
        };
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    private void StepLiveLidar(double dt, Vector3d pos, double heading, LocomotionMode mode, bool isRaining)
    {
        if (!_lidarEnabled || mode < LocomotionMode.Kombi)
            return;

        var scientific = ShouldRecordCityLidar(pos, mode, isRaining);
        var rainySurvey = scientific && IsRainCollection(_activeContract);
        var worksSurvey = scientific && IsWorksSurvey(_activeContract);
        var pavementSurvey = scientific && (IsFinalPavementSurvey(_activeContract) || IsProceduralPavementSurvey(_activeContract));
        var earthworksSurvey = scientific && IsSerraEarthworksSurvey(_activeContract);
        FinalCityPavementSector? corridorSector = null;
        if (scientific && IsFinalPavementSurvey(_activeContract))
            corridorSector = FinalCityPavementSurvey.LaneAt(pos);
        else if (scientific && TryGetProceduralPavementSector(_activeContract, out var procPavLidar) && procPavLidar.ContainsLane(pos))
            corridorSector = procPavLidar;
        else if (earthworksSurvey && SerraEarthworksSector.ContainsLane(pos))
            corridorSector = SerraEarthworksSector;
        var profile = worksSurvey ? LidarProfile.L4 : rainySurvey ? LidarProfile.L5 : CityLidarProfile(mode);
        if (_lidarSim.Profile.Id != profile.Id)
        {
            _lidarSim = new LidarBenchSimulator(profile);
            _lidarSliceIndex = 0;
        }

        // Distribute one 360-degree revolution cleanly across physics ticks matching ScanRateHz (eliminates burst CPU spikes)
        var sliceCount = Math.Max(1, (int)Math.Round(60.0 / profile.ScanRateHz));
        var sliceIdx = _lidarSliceIndex % sliceCount;
        _lidarSliceIndex++;

        var viaduct = scientific && IsViaductCollection(_activeContract);
        var ranges = corridorSector is not null ? FinalCityPavementSurvey.Observe(corridorSector, pos, heading, _tick)
            : worksSurvey ? PortWorksSurvey.Observe(pos, heading, _tick)
            : rainySurvey ? WaterfrontRainSurvey.Observe(pos, heading, _tick)
            : viaduct ? PortViaductSurvey.Observe(pos, heading, _tick)
            : scientific ? ObserveTunnelRanges(pos, heading) : null;
        var navigation = scientific && ranges is null ? _navigationRig?.Estimator?.Current : null;
        if (scientific && navigation is null && ranges is null)
        {
            _lidarTicksWithoutPose++;
            return;
        }

        var time = _tick / (double)CameraCaptureScheduler.PhysicsTicksPerSecond;
        var yaw = Quaterniond.FromAxisAngle(Vector3d.UnitZ, heading);
        // Turn the survey heads toward the contracted underside or pavement.
        var scannerRotation = viaduct ? Quaterniond.FromAxisAngle(Vector3d.UnitY, -Math.PI / 2)
            : rainySurvey || corridorSector is not null || ranges is not null && profile.Grade == 4 ? Quaterniond.FromAxisAngle(Vector3d.UnitY, Math.PI / 2)
            : Quaterniond.Identity;
        var mount = new LidarMountEstimate(new Vector3d(0, 0, mode == LocomotionMode.Van ? 2.4 : 2.0), scannerRotation);
        var physicalMount = scientific ? mount with
        {
            LidarToBodyRotation = Quaterniond.FromAxisAngle(Vector3d.UnitZ, _cityHazards.RackYawErrorRadians) * scannerRotation,
        } : mount;
        var pose = ranges is not null ? PortTunnelSurvey.Solve(ranges, time) : navigation is not null
            ? new EstimatedBodyPose(time, navigation.PositionEnu, navigation.BodyToMapRotation)
            : new EstimatedBodyPose(time, pos, yaw);
        var traj = new EstimatedBodyTrajectory([pose]);
        var lidarToMap = LidarBenchSimulator.ComposeLidarToMap(new RigidTransform(yaw, pos), physicalMount);
        var space = GetWorld3D().DirectSpaceState;
        _lidarRayQuery ??= new PhysicsRayQueryParameters3D { CollisionMask = 1 };
        _lidarRayQuery.CollisionMask = scientific ? 1 | SurveyLidarSurfaceLayer : 1;

        var captureRange = corridorSector is not null ? FinalCityPavementSurvey.CaptureRange : worksSurvey ? PortWorksSurvey.CaptureRange : rainySurvey ? WaterfrontRainSurvey.CaptureRange : double.PositiveInfinity;
        LidarRayHit? CastRay(Vector3d startEnu, Vector3d dirEnu, double maxRange)
        {
            _lidarRayQuery.From = _coordinates.ToGodot(startEnu);
            var queryRange = Math.Min(maxRange, captureRange);
            _lidarRayQuery.To = _coordinates.ToGodot(startEnu + dirEnu * queryRange);
            var hit = space.IntersectRay(_lidarRayQuery);
            if (hit.Count == 0) return null;
            var hitPosG = hit["position"].AsVector3();
            var hitNormG = hit["normal"].AsVector3();
            var dist = (_coordinates.ToMap(hitPosG) - startEnu).Length;
            var colObj = hit["collider"].AsGodotObject();
            string id = "city_block", mat = "concrete";
            if (colObj is not null && _registry.TryGetFastMetadata(colObj.GetInstanceId(), out var regId, out var regMat))
            {
                id = regId;
                mat = regMat;
            }
            return new LidarRayHit(dist, new Vector3d(hitNormG.X, -hitNormG.Z, hitNormG.Y), mat, id);
        }

        var channelStep = corridorSector is not null ? (mode == LocomotionMode.Van ? FinalCityPavementSurvey.LidarChannelStep : 1) : scientific ? 1 : CityLidarChannelStep(profile);
        if (_lidarSim.TrySimulateScanSlice(time, lidarToMap, traj, mount,
            isRaining && !PortTunnelSurvey.IsUnderRoof(pos), CastRay, scientific ? (int)(_tick % sliceCount) : sliceIdx, sliceCount, _lidarSliceScratch, channelStep))
        {
            if (worksSurvey) _lidarSliceScratch.RemoveAll(point => point.MeasuredRangeMetres > PortWorksSurvey.CaptureRange);
            else if (rainySurvey) _lidarSliceScratch.RemoveAll(point => point.MeasuredRangeMetres > WaterfrontRainSurvey.CaptureRange);
            if (corridorSector is not null)
                _lidarSliceScratch.RemoveAll(point => point.MeasuredRangeMetres > captureRange ||
                    Math.Abs(point.GeoreferencedPointEnu.Y - corridorSector.North) > FinalCityPavementSurvey.HalfWidth + .05 ||
                    point.GeoreferencedPointEnu.X < corridorSector.StartEast - .05 || point.GeoreferencedPointEnu.X > corridorSector.EndEast + .05);
            if (scientific)
                RecordCityLidarSlice(profile.Id, pose, mount, ranges,
                    pavementSurvey && corridorSector is not null ? ObserveFinalPavementFrame(corridorSector, pos, pose, isRaining) : null);
            if (!_lidarCloudMesh.Visible) return;
            var mm = _lidarCloudMesh.Multimesh;
            var maxPointsPerSlice = Math.Max(1, 480 / sliceCount);
            var stepStride = Math.Max(1, _lidarSliceScratch.Count / maxPointsPerSlice);
            for (var i = 0; i < _lidarSliceScratch.Count; i += stepStride)
            {
                var ret = _lidarSliceScratch[i];
                var gp = _coordinates.ToGodot(ret.GeoreferencedPointEnu);
                var hNorm = Math.Clamp((gp.Y - 0.0f) / 18f, 0f, 1f);
                var color = ret.IsSpuriousRain
                    ? new Color(0.6f, 0.8f, 1.0f)
                    : new Color(0.15f + 0.80f * hNorm, 0.92f - 0.35f * hNorm, 0.35f + 0.55f * (1f - hNorm));
                mm.SetInstanceTransform(_lidarPointWriteIndex, new Transform3D(Basis.Identity, gp));
                mm.SetInstanceColor(_lidarPointWriteIndex, color);
                _lidarPointWriteIndex = (_lidarPointWriteIndex + 1) % MaxLidarDisplayPoints;
                if (_lidarPointVisibleCount < MaxLidarDisplayPoints)
                    _lidarPointVisibleCount++;
            }
            mm.VisibleInstanceCount = _lidarPointVisibleCount;
        }
    }

    private void CaptureCityPhoto(Vector3d pos, double heading, double speed, WeatherAndTimeSnapshot weather, bool isAutoTriggered = false)
    {
        if (IsBoundarySurvey(_activeContract))
        {
            CaptureBoundaryShot(pos, speed);
            return;
        }
        if (IsFinalPavementSurvey(_activeContract) || IsProceduralPavementSurvey(_activeContract)) return; // Downward frames are recorded with the synchronized L6 slices.
        var usesGimbalina = CurrentActiveMode() is LocomotionMode.Handcart or LocomotionMode.Bicycle ||
            (CurrentActiveMode() == LocomotionMode.OnFoot && _locomotion.MountedVehicleMode <= LocomotionMode.Bicycle);
        if (_gimbalina.HasFledToSafety) { _feedbackText = Text("city.encounters.chicken_safe"); return; }
        var navigation = _navigationRig?.Estimator?.Current;
        var busSurvey = _activeContract?.AreaId == BusSurveyCorridor.AreaId;
        if (!busSurvey && CurrentActiveMode() >= LocomotionMode.Car && navigation is null)
        { _feedbackText = Text("city.hazards.wait_navigation"); return; }
        var mount = CameraMountEstimate.ForwardFacing;
        var origin = pos + Vector3d.UnitZ * 1.4;
        var t = _calendar.CalendarTimeSeconds;
        var rackYaw = CurrentActiveMode() >= LocomotionMode.Car ? _cityHazards.RackYawErrorRadians : 0;
        var effectiveYawRate = _citySaveSmoke
            ? 0.0
            : _lastAngularVelocityRadPerSec + (_joltBlurRemainingSeconds > 0 ? 1.85 * Math.Sin(_tick * 1.7) : 0.0);
        var bodyQuat = Quaterniond.FromAxisAngle(Vector3d.UnitZ, heading + rackYaw);
        EstimatedBodyPose Pose(double dt)
        {
            var q = Math.Abs(effectiveYawRate) > 1e-6
                ? Quaterniond.FromAxisAngle(Vector3d.UnitZ, heading + rackYaw + effectiveYawRate * dt)
                : bodyQuat;
            return new(t + dt, origin + new Vector3d(Math.Cos(heading) * speed * dt, Math.Sin(heading) * speed * dt, 0),
                usesGimbalina ? _gimbalina.ComputeEffectiveBodyToMap(q, dt, _gimbalina.LastBodyPitchRadians, _gimbalina.LastBodyRollRadians) : q);
        }
        var start = CameraGeometry.CameraToMap(Pose(0), mount);
        var end = CameraGeometry.CameraToMap(Pose(weather.IsNight ? CameraSensorProfile.Initial.NightExposureSeconds : CameraSensorProfile.Initial.DayExposureSeconds), mount);
        var readout = CameraGeometry.CameraToMap(Pose(CameraSensorProfile.Initial.ReadoutTimeSeconds), mount);

        bool Occluded(Vector3d fromEnu, Vector3d toEnu, string targetId)
        {
            if (!_citySaveSmoke && IsOccludedByCommerceCar(fromEnu, toEnu))
                return true;
            var from = _coordinates.ToGodot(fromEnu);
            var to = _coordinates.ToGodot(toEnu);
            if (from.DistanceSquaredTo(to) < 1e-8f) return false;
            using var query = PhysicsRayQueryParameters3D.Create(from, to, 1);
            var hit = GetWorld3D().DirectSpaceState.IntersectRay(query);
            if (hit.Count == 0) return false;
            var collider = hit["collider"].AsGodotObject();
            var semantic = collider is null ? new Dictionary() : _registry.GetByInstanceId(collider.GetInstanceId());
            if (semantic.Count > 0 && semantic["id"].AsString() == targetId) return false;
            return from.DistanceTo(hit["position"].AsVector3()) < from.DistanceTo(to) - 0.01f;
        }

        var estimatedPose = CurrentActiveMode() >= LocomotionMode.Car && navigation is not null
            ? new EstimatedBodyPose(t, navigation.PositionEnu + Vector3d.UnitZ * 1.4, navigation.BodyToMapRotation) : new EstimatedBodyPose(t, origin, bodyQuat);
        if (CurrentActiveMode() < LocomotionMode.Car && _activeContract?.AreaId == CitySurveyInventory.SidewalkArea)
        {
            // Reproducible heading-dependent error in the initial light-platform position.
            var cosHeading = Math.Cos(heading);
            var offset = new Vector3d(.55 * cosHeading, .4 * Math.Sin(heading), .24 * cosHeading);
            estimatedPose = new(t, origin + offset, bodyQuat);
        }
        var environment = weather.ToCameraEnvironment();
        var lensObstruction = weather.IsRaining ? weather.RainIntensity * Math.Min(.4, .12 + .04 * Math.Abs(speed)) : 0;
        environment = new CameraEnvironmentSnapshot(environment.IsNight, environment.SunAngleRadians,
            Math.Min(1, Math.Max(environment.LensObstructionFraction, _cityHazards.Lens.ObstructionFraction) + lensObstruction),
            environment.BaseClippingFraction);
        if (busSurvey)
        {
            CaptureBusCorridorSweep(pos, heading, speed, weather, environment, navigation, Occluded);
            return;
        }
        if (_camScheduler.TryEnqueueSimulatedCapture(new CameraCaptureRequest(
            _tick, t, start, end, readout, estimatedPose, mount, environment,
            _liveCandidates, Occluded), _locomotion, out var sample, out _) && sample is not null)
        {
            var observedCellsCount = 0;
            if (sample.Quality.Passed && _cityPhotoCoverage is { } coverage)
            {
                var observedCells = coverage.Observe(start, CameraSensorProfile.Initial, Occluded);
                observedCellsCount = observedCells.Count;
                if (observedCellsCount > 0)
                    sample = new(sample.SampleId, sample.SensorId, sample.Sequence, sample.TimestampSeconds, sample.EstimatedPose,
                        sample.MountEstimate, sample.Intrinsics, sample.Quality, sample.ObservedFeatures.Concat(observedCells),
                        sample.PrivacyMasks, sample.Thumbnail);
            }
            _fieldSamples.Add(sample);
            if (sample.Quality.Passed)
                AddSampleCoverageCells(sample);
            _autoCamera.RecordCaptureOutcome(pos, heading, sample, _activeContract?.RequiredFeatureIds);
            _recentPhotoSeconds = .6;
            _coverageSpots.Add(pos);
            var visibleTargets = sample.ObservedFeatures.Where(f => f.ObjectClass != CityPhotoCoverage.ObservationClass)
                .Select(f => f.TargetId).ToArray();
            if (sample.Quality.Passed) _observedTargetIds.UnionWith(visibleTargets);
            _audio.PlayShutter();
            if (!sample.Quality.Passed)
            {
                if (isAutoTriggered) _audio.PlayAlert();
                _feedbackText = sample.Quality.LensObstructionExceeded
                    ? Text("city.capture.rejected_lens")
                    : (!_citySaveSmoke && usesGimbalina && _gimbalina.Stress >= 40.0)
                        ? Text("training.stabilize_gimbalina")
                        : Text("city.capture.rejected_blur");
            }
            else if (_activeContract?.AreaId == FacadeArea && pos.Y > 7399999.0 && observedCellsCount < 3)
            {
                _feedbackText = Text("city.story.step_back_framing");
            }
            else
            {
                _feedbackText = visibleTargets.Length > 0
                    ? $"{Text("training.observed")} {string.Join(", ", visibleTargets)}"
                    : Text("training.nothing_visible");
            }
        }
        _camScheduler.FlushBatchManifest("city_flush");
    }

    private Vector3d CurrentPositionEnu() =>
        _carSim is not null && _locomotion.Mode >= LocomotionMode.Car ? _carSim.PositionEnu : _locomotion.PositionEnu;

    private double CurrentHeadingRadians() =>
        _carSim is not null && _locomotion.Mode >= LocomotionMode.Car ? _carSim.HeadingRadians : _locomotion.HeadingRadians;

    private LocomotionMode CurrentActiveMode() => _locomotion.Mode;

    private void SwitchPlatform(LocomotionMode targetMode)
    {
        if (targetMode == LocomotionMode.OnFoot)
            return;

        if (_cityHazards.IsVehicleDisabled(targetMode))
        { _feedbackText = Text("city.hazards.disabled_vehicle"); return; }
        var pos = CurrentPositionEnu();
        var heading = CurrentHeadingRadians();
        if (_carSim is not null) _cityHazards.SetVehicleDamage(_carSim.Profile.Mode, _carSim.ConditionDamage);
        _locomotion.SwitchVehiclePlatform(targetMode, refillAutonomy: true, clearStorage: false);
        if (targetMode >= LocomotionMode.Car)
            _carSim = new CarSuspensionSimulator(pos, heading, targetMode, conditionDamage: _cityHazards.GetVehicleDamage(targetMode));
        else
            _carSim = null;

        _mobility.SetVisualPlatformMode(targetMode);
        SyncWorldParkedVehicleVisibility();
        RefreshParkedVehicleLabels();
        _geopedia.UnlockAdvancedForPlatformLevel(PlatformProfile.ForMode(targetMode).Level);
        ResetCityNavigation();
        _pendingVehiclePopup = Text($"platform.{targetMode.ToString().ToLowerInvariant()}.name");
        _audio.PlayOffloadChime();
    }

    private void SnapCamera()
    {
        _chaseCamera.Snap(_coordinates.ToGodot(CurrentPositionEnu()), CurrentHeadingRadians(), CurrentActiveMode(),
            _quickParkRun && _parkRun.State == ParkRunState.Ready ? -.55f : 0);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_quickMarketJob)
        {
            HandleMarketInput(@event);
            return;
        }
        if (_chaseCamera.HandleInput(@event))
        {
            GetViewport().SetInputAsHandled();
            return;
        }
        if (_quickParkRun)
        {
            if (@event is InputEventKey { Pressed: true, Echo: false } parkKey)
            {
                switch (parkKey.PhysicalKeycode)
                {
                    case Key.R:
                        RestartQuickParkRun();
                        GetViewport().SetInputAsHandled();
                        return;
                    case Key.F:
                        if (_locomotion.TryToggleMount(_cityBlockObstacles, out _))
                            _mobility.SetVisualPlatformMode(_locomotion.Mode);
                        GetViewport().SetInputAsHandled();
                        return;
                    case Key.V:
                        _chaseCamera.CycleMode();
                        GetViewport().SetInputAsHandled();
                        return;
                    case Key.G:
                        if (_gimbalina.TryFeedCorn()) _audio.PlayOffloadChime();
                        GetViewport().SetInputAsHandled();
                        return;
                    case Key.H:
                        _audio.PlayHorn(CurrentActiveMode(), _cosmetics.EquippedHornId);
                        GetViewport().SetInputAsHandled();
                        return;
                    case Key.X:
                        _audio.CycleRadioStation();
                        GetViewport().SetInputAsHandled();
                        return;
                }
            }
            if (@event.IsActionPressed("ui_cancel"))
            {
                GetViewport().SetInputAsHandled();
                GetTree().ChangeSceneToFile("res://Bootstrap.tscn");
                return;
            }
            return;
        }
        if (@event is InputEventKey { Pressed: true, Echo: false } key)
        {
            switch (key.PhysicalKeycode)
            {
                case Key.E when HasActiveStreetDogEncounter():
                    TryPacifyStreetDog(); GetViewport().SetInputAsHandled(); return;
                case Key.E when _everyday.DogActive:
                    GiveCityDogTreat(); GetViewport().SetInputAsHandled(); return;
                case Key.E when _everyday.Parking is not null:
                    _tabletPanel.Show(); _tabletTabs.CurrentTab = 1; RefreshTabletContents();
                    GetViewport().SetInputAsHandled(); return;
                case Key.E when TryHandleStreetInteraction(CurrentPositionEnu(), _lastSpeedMps, CurrentActiveMode()):
                    GetViewport().SetInputAsHandled(); return;
                case Key.E when _cityHazards.Lens.ObstructionFraction > 0 && Math.Abs(_lastSpeedMps) < 0.25:
                    _cleanLensRequested = true; GetViewport().SetInputAsHandled(); return;
                case Key.N:
                    _gpsArrowEnabled = !_gpsArrowEnabled;
                    GetViewport().SetInputAsHandled();
                    return;
                case Key.R or Key.Tab or Key.M:
                    ToggleTablet();
                    GetViewport().SetInputAsHandled();
                    return;
                case Key.C:
                    _captureRequested = true;
                    GetViewport().SetInputAsHandled();
                    return;
                case Key.V:
                    _chaseCamera.CycleMode();
                    GetViewport().SetInputAsHandled();
                    return;
                case Key.Space:
                    if (_gtaHud.IsCutsceneVisible)
                    {
                        _gtaHud.HideCutsceneLetterbox();
                        GetViewport().SetInputAsHandled();
                        return;
                    }
                    break;
                case Key.F:
                    if (_locomotion.Mode == LocomotionMode.OnFoot)
                    {
                        var curPos = CurrentPositionEnu();
                        var nearby = _worldParkedVehicles.FirstOrDefault(v =>
                            !_cityHazards.IsVehicleDisabled(v.Mode) &&
                            TrainingContractSession.HorizontalDistance(curPos, v.PosEnu) < 4.2 &&
                            (_isSandbox || _fleet.OwnedPlatforms.Contains(v.Mode)));
                        if (nearby.Root is not null)
                        {
                            if (_carSim is not null) _cityHazards.SetVehicleDamage(_carSim.Profile.Mode, _carSim.ConditionDamage);
                            _carSim = null;
                            _locomotion.RepositionSafeAfterRecovery(nearby.PosEnu, nearby.Mode, nearby.Heading, refillAutonomy: true, clearStorage: false);
                            SwitchPlatform(nearby.Mode);
                            SnapCamera();
                            GetViewport().SetInputAsHandled();
                            return;
                        }
                    }
                    if (_locomotion.TryToggleMount(_cityBlockObstacles, out _))
                    {
                        var mode = _locomotion.Mode;
                        if (mode < LocomotionMode.Car && mode != LocomotionMode.OnFoot) _carSim = null;
                        else if (mode >= LocomotionMode.Car && _carSim is null) _carSim = new CarSuspensionSimulator(_locomotion.PositionEnu, _locomotion.HeadingRadians, mode, conditionDamage: _cityHazards.GetVehicleDamage(mode));
                        _pendingVehiclePopup = Text(mode == LocomotionMode.OnFoot ? "vehicle.on_foot.banner" : $"platform.{mode.ToString().ToLowerInvariant()}.name");
                    }
                    GetViewport().SetInputAsHandled();
                    return;
                case Key.B:
                    CycleOwnedPlatform();
                    GetViewport().SetInputAsHandled();
                    return;
                case Key.G:
                    if (_gimbalina.TryFeedCorn()) _audio.PlayOffloadChime();
                    GetViewport().SetInputAsHandled();
                    return;
                case Key.H:
                    _audio.PlayHorn(CurrentActiveMode(), _cosmetics.EquippedHornId);
                    _traffic.Simulator.StartleNearbyPedestrians(CurrentPositionEnu(), 9.0);
                    if (CurrentActiveMode() <= LocomotionMode.Bicycle) _gimbalina.ApplyStartle(StartleEventKind.Horn);
                    GetViewport().SetInputAsHandled();
                    return;
                case Key.X:
                    _audio.CycleRadioStation();
                    GetViewport().SetInputAsHandled();
                    return;
                case Key.L:
                    _lidarEnabled = !_lidarEnabled;
                    GetViewport().SetInputAsHandled();
                    return;
                case Key.P:
                    ToggleCityRain();
                    GetViewport().SetInputAsHandled();
                    return;
                case Key.T:
                    _calendar.AdvanceCalendarSeconds(7200.0);
                    GetViewport().SetInputAsHandled();
                    return;
                case Key.F10:
                    _atmosphere.SetRetroDitherEnabled(!_atmosphere.RetroDitherEnabled);
                    GetViewport().SetInputAsHandled();
                    return;
                case Key.F5:
                    SaveCareer();
                    GetViewport().SetInputAsHandled();
                    return;
                case Key.F9:
                    TryLoadCareer();
                    GetViewport().SetInputAsHandled();
                    return;
            }
        }
        if (@event.IsActionPressed("ui_cancel"))
        {
            GetViewport().SetInputAsHandled();
            if (!_isSandbox) SaveCareer();
            GetTree().ChangeSceneToFile("res://Bootstrap.tscn");
        }
    }

    private void CycleOwnedPlatform()
    {
        LocomotionMode[] order =
        [
            LocomotionMode.Handcart, LocomotionMode.Bicycle, LocomotionMode.Scooter,
            LocomotionMode.Car, LocomotionMode.Kombi, LocomotionMode.Pickup, LocomotionMode.Van,
        ];
        var current = _locomotion.MountedVehicleMode;
        var idx = Array.IndexOf(order, current);
        for (var step = 1; step <= order.Length; step++)
        {
            var candidate = order[(idx + step) % order.Length];
            if (_fleet.OwnedPlatforms.Contains(candidate))
            {
                SwitchPlatform(candidate);
                return;
            }
        }
    }
}
