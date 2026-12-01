using Gsa.Core.Geometry;
using Gsa.Core.World;

namespace Gsa.Core.Traffic;

public static class WesternTrafficNetwork
{
    private const double LaneOffset = 2.4;
    private const double StopSetback = 11;
    private const double SidewalkOffset = 8.25;
    private static readonly Vector3d[] Directions =
        [Vector3d.UnitX, Vector3d.UnitY, -Vector3d.UnitX, -Vector3d.UnitY];

    private sealed record Link(string Id, RoadLaneNode From, RoadLaneNode To, double Speed,
        bool Vehicle, string? Junction = null, Vector3d? TurnControl = null, double ArrivalPause = 0);

    private static readonly Lazy<RoadNetworkGraph> Layout = new(Build);
    public static IReadOnlyList<RoadLaneSegment> Crosswalks => Layout.Value.PedestrianSegments
        .Where(segment => segment.IsCrosswalk && segment.Id.EndsWith("_out", StringComparison.Ordinal)).ToArray();
    public static IReadOnlyList<RoadLaneSegment> EntrancePaths => Layout.Value.PedestrianSegments
        .Where(segment => segment.ArrivalPauseSeconds > 0).ToArray();

    internal static bool Contains(RoadLaneSegment segment) => segment.Id.StartsWith("west_", StringComparison.Ordinal);

    internal static void AppendTo(List<RoadLaneNode> nodes, List<RoadLaneSegment> segments)
    {
        nodes.AddRange(Layout.Value.Nodes.Values);
        segments.AddRange(Layout.Value.VehicleSegments);
        segments.AddRange(Layout.Value.PedestrianSegments);
    }

    private static RoadNetworkGraph Build()
    {
        // Leave the southern Commerce access road available as the through route for the player.
        var eastings = WesternNeighborhoods.Streets.Where(r => r.WidthEast < r.WidthNorth)
            .Select(r => r.East).Order().ToArray();
        var northings = WesternNeighborhoods.Streets.Where(r => r.WidthEast > r.WidthNorth && r.North >= WesternNeighborhoods.South)
            .Select(r => r.North).Order().ToArray();
        var nodes = new List<RoadLaneNode>();
        var links = new List<Link>();
        var approaches = new RoadLaneNode?[eastings.Length, northings.Length, 4];
        var departures = new RoadLaneNode?[eastings.Length, northings.Length, 4];
        var corners = new RoadLaneNode[eastings.Length, northings.Length, 4];

        for (var x = 0; x < eastings.Length; x++)
        for (var y = 0; y < northings.Length; y++)
        {
            var center = new Vector3d(eastings[x], northings[y], 100);
            var junction = $"west_{x}_{y}";
            for (var arm = 0; arm < 4; arm++)
            {
                var dir = Directions[arm];
                corners[x, y, arm] = AddNode($"{junction}_walk_{arm}",
                    center + (dir + Directions[(arm + 1) % 4]) * SidewalkOffset);
                if (!HasArm(x, y, arm)) continue;
                var side = RightOf(dir) * LaneOffset;
                approaches[x, y, arm] = AddNode($"{junction}_in_{arm}", center + dir * StopSetback - side, true);
                departures[x, y, arm] = AddNode($"{junction}_out_{arm}", center + dir * StopSetback + side);
            }

            for (var arm = 0; arm < 4; arm++)
            {
                var approach = approaches[x, y, arm];
                var cornerA = corners[x, y, arm];
                var cornerB = corners[x, y, (arm + 3) % 4];
                AddWalkPair($"{junction}_walk_around_{arm}", cornerA, cornerB, approach is null ? null : junction);
                if (approach is null) continue;

                for (var exit = 0; exit < 4; exit++)
                {
                    if (exit == arm || departures[x, y, exit] is not { } departure) continue;
                    var incoming = -Directions[arm];
                    var outgoing = Directions[exit];
                    Vector3d? control = null;
                    if (incoming != outgoing)
                    {
                        var delta = departure.PositionEnu - approach.PositionEnu;
                        control = approach.PositionEnu + incoming * Vector3d.Dot(delta, incoming);
                    }

                    links.Add(new($"{junction}_turn_{arm}_{exit}", approach, departure, control.HasValue ? 4.8 : 7,
                        true, junction, control));
                }
            }
        }

        for (var x = 0; x < eastings.Length; x++)
        for (var y = 0; y < northings.Length; y++)
        {
            if (x + 1 < eastings.Length)
            {
                AddStreet(x, y, x + 1, y, 0);
                AddSidewalk($"west_{x}_{y}_walk_n", corners[x, y, 0], corners[x + 1, y, 1]);
                AddSidewalk($"west_{x}_{y}_walk_s", corners[x, y, 3], corners[x + 1, y, 2]);
            }
            if (y + 1 < northings.Length)
            {
                AddStreet(x, y, x, y + 1, 1);
                AddSidewalk($"west_{x}_{y}_walk_e", corners[x, y, 0], corners[x, y + 1, 3]);
                AddSidewalk($"west_{x}_{y}_walk_w", corners[x, y, 1], corners[x, y + 1, 2]);
            }
        }

        var outgoingLinks = links.ToLookup(link => link.From.Id);
        var segments = links.Select(link =>
        {
            var outgoing = outgoingLinks[link.To.Id].ToArray();
            var successors = outgoing.Length == 1 ? outgoing : outgoing.Where(next => next.To != link.From);
            return new RoadLaneSegment(link.Id, link.From.Id, link.To.Id, link.From.PositionEnu, link.To.PositionEnu,
                link.Vehicle, !link.Vehicle && link.Junction is not null, SignalGroup.AlwaysGreen, link.Speed,
                successors.Select(next => next.Id), link.Junction, link.TurnControl, link.ArrivalPause);
        });
        return new RoadNetworkGraph(nodes, segments, []);

        RoadLaneNode AddNode(string id, Vector3d position, bool intersection = false)
        {
            var node = new RoadLaneNode(id, position, intersection);
            nodes.Add(node);
            return node;
        }

        bool HasArm(int x, int y, int arm) => arm switch
        {
            0 => x + 1 < eastings.Length,
            1 => y + 1 < northings.Length,
            2 => x > 0,
            _ => y > 0,
        };

        void AddStreet(int x, int y, int nextX, int nextY, int dir)
        {
            var opposite = dir + 2;
            links.Add(new($"west_{x}_{y}_lane_{dir}", departures[x, y, dir]!, approaches[nextX, nextY, opposite]!, 10.5, true));
            links.Add(new($"west_{nextX}_{nextY}_lane_{opposite}", departures[nextX, nextY, opposite]!, approaches[x, y, dir]!, 10.5, true));
        }

        void AddWalkPair(string id, RoadLaneNode a, RoadLaneNode b, string? junction = null)
        {
            links.Add(new(id + "_out", a, b, 1.4, false, junction));
            links.Add(new(id + "_back", b, a, 1.4, false, junction));
        }

        void AddSidewalk(string id, RoadLaneNode a, RoadLaneNode b)
        {
            // On the south sidewalk of the two frontage streets, short walkways reach
            // the awnings/platform without going through the landmarks' collision boxes.
            var first = a.PositionEnu;
            var last = b.PositionEnu;
            foreach (var (name, site, entranceOffset) in new[]
            {
                ("market_hall", WesternNeighborhoods.Market, 12.0),
                ("freight_depot", WesternNeighborhoods.Depot, 13.0),
            })
            {
                if (first.Y != last.Y || site.X <= first.X || site.X >= last.X ||
                    first.Y - site.Y is < 18 or > 25) continue;
                var frontage = AddNode($"west_{name}_frontage", new(site.X, first.Y, first.Z));
                var entrance = AddNode($"west_{name}_entrance", site + Vector3d.UnitY * entranceOffset);
                AddWalkPair(id + "_first", a, frontage);
                AddWalkPair(id + "_last", frontage, b);
                links.Add(new($"west_{name}_visit", frontage, entrance, 1.25, false, ArrivalPause: 4));
                links.Add(new($"west_{name}_leave", entrance, frontage, 1.25, false));
                return;
            }
            AddWalkPair(id, a, b);
        }
    }

    private static Vector3d RightOf(Vector3d direction) => new(direction.Y, -direction.X, 0);
}
