namespace IfcIO.Geometry;

/// <summary>A closed polygonal IFC profile with one or more interior polygonal voids in its XY plane.</summary>
public sealed class IfcArbitraryProfileDefWithVoids : IfcProfileDef
{
    private readonly Lazy<Cap?> _cap;

    internal override bool HasVoids => true;

    /// <summary>Exterior vertices in traversal order, without a repeated closing vertex.</summary>
    public IReadOnlyList<IfcVector3> OuterBoundary { get; }

    /// <summary>Interior loops in traversal order, without repeated closing vertices.</summary>
    public IReadOnlyList<IReadOnlyList<IfcVector3>> InnerBoundaries { get; }

    /// <summary>Creates a profile from the XY coordinates of the exterior and interior loops.</summary>
    public IfcArbitraryProfileDefWithVoids(IEnumerable<IfcVector3> outerBoundary,
        IEnumerable<IEnumerable<IfcVector3>> innerBoundaries, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(outerBoundary);
        ArgumentNullException.ThrowIfNull(innerBoundaries);
        OuterBoundary = CopyLoop(outerBoundary);
        InnerBoundaries = Array.AsReadOnly(innerBoundaries.Select(CopyLoop).ToArray());
        ProfileName = name;
        _cap = new Lazy<Cap?>(Triangulate);
    }

    /// <summary>Returns the exterior loop. Use <see cref="InnerBoundaries"/> for the voids.</summary>
    public override IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments = 16) => OuterBoundary;

    internal Cap? TriangulatedCap => _cap.Value;

    internal sealed record Cap(List<IfcVector3> Vertices, List<int> Indices,
        List<(int From, int To)> BoundaryEdges, double Area, double Perimeter);

    private static IReadOnlyList<IfcVector3> CopyLoop(IEnumerable<IfcVector3> loop)
    {
        var points = loop.Select(p => new IfcVector3(p.X, p.Y, 0)).ToList();
        while (points.Count > 1 && points[^1] == points[0]) points.RemoveAt(points.Count - 1);
        return points.AsReadOnly();
    }

    private Cap? Triangulate()
    {
        return InnerBoundaries.Count == 0 ? null : TriangulateCap(OuterBoundary, InnerBoundaries);
    }

    internal static Cap? TriangulateCap(IReadOnlyList<IfcVector3> outerBoundary,
        IReadOnlyList<IReadOnlyList<IfcVector3>> innerBoundaries)
    {

        var vertices = new List<IfcVector3>();
        var bounds = new List<IfcFaceTriangulator.Bound>();
        if (!AddLoop(IfcExtrudedAreaSolid.GetCounterClockwiseBoundary(outerBoundary), outer: true))
            return null;
        foreach (var hole in innerBoundaries)
            if (!AddLoop(hole, outer: false)) return null;

        if (IfcFaceTriangulator.Triangulate(vertices, bounds, strictPolygon: true) is not { } triangles)
            return null;

        // Derive the walls from the actual cap boundary so equivalent vertices collapsed in the cap
        // cannot leave gaps. Half-edges inside the cap, including bridges to the holes, pair off.
        var edges = new Dictionary<(int Low, int High), (int From, int To, bool Paired)>();
        double area = 0;
        for (int i = 0; i < triangles.Count; i += 3)
        {
            int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
            if (!AddEdge(a, b) || !AddEdge(b, c) || !AddEdge(c, a)) return null;
            area += IfcVector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]).Z * 0.5;
        }

        var boundary = new List<(int From, int To)>();
        double perimeter = 0;
        foreach (var edge in edges.Values)
        {
            if (edge.Paired) continue;
            boundary.Add((edge.From, edge.To));
            perimeter += (vertices[edge.To] - vertices[edge.From]).Length;
        }
        return area > 0 && double.IsFinite(area) && double.IsFinite(perimeter)
            ? new Cap(vertices, triangles, boundary, area, perimeter)
            : null;

        bool AddLoop(IReadOnlyList<IfcVector3> loop, bool outer)
        {
            if (loop.Count < 3 || loop.Count > IfcFaceTriangulator.MaxFaceVertices - vertices.Count ||
                loop.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
                return false;
            bounds.Add(new(Enumerable.Range(vertices.Count, loop.Count).ToArray(), outer));
            vertices.AddRange(loop);
            return true;
        }

        bool AddEdge(int from, int to)
        {
            var key = (Math.Min(from, to), Math.Max(from, to));
            if (edges.TryAdd(key, (from, to, false))) return true;
            var previous = edges[key];
            if (previous.Paired || previous.From != to || previous.To != from) return false;
            edges[key] = (from, to, true);
            return true;
        }
    }
}
