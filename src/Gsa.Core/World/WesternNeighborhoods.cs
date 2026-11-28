using Gsa.Core.Geometry;

namespace Gsa.Core.World;

public readonly record struct WesternStreet(double East, double North, double WidthEast, double WidthNorth)
{
    public bool Intersects(double e, double n, double width, double depth) =>
        Math.Abs(e - East) * 2 < WidthEast + width && Math.Abs(n - North) * 2 < WidthNorth + depth;
}

public static class WesternNeighborhoods
{
    public const double Seam = OldCenterMvpWorldAssembler.MvpOriginEast;
    public const double West = Seam - 2000;
    public const double South = OldCenterMvpWorldAssembler.MvpOriginNorth;
    public static readonly Vector3d Market = new(499272, 7400329, 100);
    public static readonly Vector3d Depot = new(498452, 7401525, 100);
    public static IReadOnlyList<WesternStreet> Streets { get; } = CreateStreets();

    private static List<WesternStreet> CreateStreets()
    {
        var roads = new List<WesternStreet>();
        const double left = West + 40;
        const double right = Seam - 40;
        void Across(double north, double end) => roads.Add(new((left + end) / 2, north, end - left, 13.5));
        Across(South - 11, Seam);
        for (var n = South + 116; n <= South + 1796; n += 240) Across(n, Seam);
        Across(South + 1956, right);
        for (var e = left; e <= right; e += 240) roads.Add(new(e, South + 972.5, 13.5, 1967));
        return roads;
    }

    public static void CollectSectors(Vector3d position, HashSet<WorldSectorCellId> result)
    {
        result.Clear();
        const double radius = 380;
        const double size = OldCenterMvpWorldAssembler.SectorSizeMetres;
        var px = position.X - Seam;
        var py = position.Y - South;
        for (var y = Math.Max(0, (int)Math.Ceiling((py - radius) / size) - 1);
             y <= Math.Min(19, (int)Math.Floor((py + radius) / size)); y++)
        for (var x = Math.Max(-20, (int)Math.Ceiling((px - radius) / size) - 1);
             x <= Math.Min(19, (int)Math.Floor((px + radius) / size)); x++)
        {
            var dx = px - Math.Clamp(px, x * size, (x + 1) * size);
            var dy = py - Math.Clamp(py, y * size, (y + 1) * size);
            if (dx * dx + dy * dy <= radius * radius) result.Add(new(x, y));
        }
    }
}
