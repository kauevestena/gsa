using Godot;
using Gsa.Core.Geometry;
using Gsa.Core.Mobility;
using Gsa.Core.Traffic;
using Gsa.Core.World;
using Gsa.Engine.Visuals;

namespace Gsa.Engine.World;

public partial class SaoDatumCityScene
{
    private readonly List<ObstacleBoxEnu> _westernBuildings = [];

    private void BuildWesternNeighborhoods(Node3D parent)
    {
        var groundSize = new Vector3(2000, .2f, 2024);
        var ground = new StaticBody3D { Name = "WestGround",
            Position = _coordinates.ToGodot(new(499000, 7400988, 99.62)) };
        ground.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = groundSize } });
        ground.AddChild(new MeshInstance3D { Mesh = GsaMeshBuilder.CreateWorldUvBoxMesh(groundSize, .14f),
            MaterialOverride = GsaRetroTextures.CreateWorldMaterial("west_ground", "sidewalk", new Color(.75f,.78f,.75f)),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        parent.AddChild(ground);

        var asphalt = GsaRetroTextures.CreateWorldMaterial("city_road_asphalt_uv", "asphalt", new Color(.78f,.80f,.85f));
        var paint = GsaMeshBuilder.SolidMat(new Color(.92f,.74f,.14f));
        var crosswalkPaint = GsaMeshBuilder.SolidMat(new Color(.89f, .88f, .82f));
        var crosswalks = WesternTrafficNetwork.Crosswalks;
        var entrancePaths = WesternTrafficNetwork.EntrancePaths;
        var entrancePaving = GsaMeshBuilder.SolidMat(new Color(.63f, .62f, .55f));
        // Split long streets at tile boundaries for frustum culling.
        for (var x = WesternNeighborhoods.West; x < WesternNeighborhoods.Seam; x += 500)
        for (var y = WesternNeighborhoods.South; y < WesternNeighborhoods.South + 2000; y += 500)
        {
            var batch = new GsaStaticMeshBatcher();
            foreach (var r in WesternNeighborhoods.Streets)
            {
                var horizontal = r.WidthEast > r.WidthNorth;
                var z = horizontal ? 99.82 : 99.84;
                Strip(r.WidthEast, r.WidthNorth, z, asphalt);
                Strip(horizontal ? r.WidthEast : .24, horizontal ? .24 : r.WidthNorth, z + .06, paint);
                void Strip(double w, double d, double height, Material material)
                {
                    var west = Math.Max(x, r.East - w / 2);
                    var east = Math.Min(x + 500, r.East + w / 2);
                    var south = Math.Max(y == WesternNeighborhoods.South ? y - 24 : y, r.North - d / 2);
                    var north = Math.Min(y + 500, r.North + d / 2);
                    if (east <= west || north <= south) return;
                    batch.AddBox(material, _coordinates.ToGodot(new((west + east)/2, (south + north)/2, height)),
                        new((float)(east-west), .03f, (float)(north-south)), uvScale: .14f);
                }
            }
            foreach (var crossing in crosswalks)
            {
                var mid = (crossing.StartEnu + crossing.EndEnu) * .5;
                if (mid.X < x || mid.X >= x + 500 || mid.Y < y || mid.Y >= y + 500) continue;
                var horizontal = crossing.StartEnu.Y == crossing.EndEnu.Y;
                var across = horizontal ? Vector3d.UnitX : Vector3d.UnitY;
                var size = horizontal ? new Vector3(1.15f, .02f, 3.3f) : new Vector3(3.3f, .02f, 1.15f);
                for (var stripe = -2; stripe <= 2; stripe++)
                {
                    var center = new Vector3d(mid.X, mid.Y, 99.94) + across * (stripe * 2.5);
                    batch.AddBox(crosswalkPaint, _coordinates.ToGodot(center), size);
                }
            }
            foreach (var entrance in entrancePaths)
            {
                var mid = (entrance.StartEnu + entrance.EndEnu) * .5;
                if (mid.X < x || mid.X >= x + 500 || mid.Y < y || mid.Y >= y + 500) continue;
                batch.AddBox(entrancePaving, _coordinates.ToGodot(new(mid.X, mid.Y, 99.75)),
                    new Vector3(2.8f, .04f, (float)entrance.LengthMetres));
            }
            if (batch.BuildSingleMeshInstance($"WestRoad_{x}_{y}", GeometryInstance3D.ShadowCastingSetting.Off) is { } tile)
                parent.AddChild(tile);
        }
        BuildStation(WesternNeighborhoods.Market, true);
        BuildStation(WesternNeighborhoods.Depot, false);

        void BuildStation(Vector3d site, bool market)
        {
            var root = new StaticBody3D { Name = market ? "MarketHall" : "FreightDepot", Position = _coordinates.ToGodot(site) };
            var batch = new GsaStaticMeshBatcher();
            var material = GsaMeshBuilder.SolidMat(Colors.White);
            void Box(Vector3 pos, Vector3 size, string color, bool solid = false)
            {
                batch.AddBox(material, pos, size, vertexColor: new Color(color));
                if (!solid) return;
                root.AddChild(new CollisionShape3D { Position = pos, Shape = new BoxShape3D { Size = size } });
                _westernBuildings.Add(new($"{root.Name}_{_westernBuildings.Count}", site + new Vector3d(pos.X,-pos.Z,pos.Y),
                    new(size.X,size.Z,size.Y), true));
            }
            if (market)
            {
                Box(new(0,3,0), new(32,6,16), "e3bd86", true);
                Box(new(0,6.4f,0), new(35,.9f,18.5f), "ad5038");
                Box(new(11,10,0), new(5.5f,8,5.5f), "f1d298", true);
                for (var i = -3; i <= 3; i++)
                    Box(new(i*4.4f,3.8f,-9), new(4.4f,.5f,3.5f), i%2 == 0 ? "c2523c" : "efdaa9");
            }
            else
            {
                Box(new(0,4,0), new(48,8,19), "995f47", true);
                Box(new(0,8.4f,0), new(52,.8f,23), "58676b");
                for (var i = -1; i <= 1; i++)
                {
                    var pos = new Vector3(11*i,10,19);
                    batch.AddCylinder(material,pos,4.4f,4.4f,20,12,vertexColor:new Color("c5c5ad"));
                    root.AddChild(new CollisionShape3D { Position = pos, Shape = new CylinderShape3D { Radius = 4.4f, Height = 20 } });
                    _westernBuildings.Add(new($"DepotSilo_{i}", site + new Vector3d(pos.X,-pos.Z,pos.Y), new(8.8,8.8,20), true));
                }
            }
            root.AddChild(batch.BuildSingleMeshInstance("Building", GeometryInstance3D.ShadowCastingSetting.Off)!);
            if (!market || !_quickMarketJob)
                root.AddChild(new Label3D { Text = market ? "west.market_hall" : "west.depot", Position = new(0,5,-11),
                    Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, VisibilityRangeEnd = 90 });
            parent.AddChild(root);
        }
    }
}
