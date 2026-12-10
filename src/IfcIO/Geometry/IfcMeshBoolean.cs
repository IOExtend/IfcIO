namespace IfcIO.Geometry;

/// <summary>
/// Subtracts closed triangle meshes from a closed triangle mesh with binary space partitioning (BSP) trees, after
/// W. C. Thibault and B. F. Naylor, "Set operations on polyhedra using binary space partitioning trees", SIGGRAPH 1987.
/// </summary>
/// <remarks>
/// Both operands must be closed and consistently oriented: every edge is shared by exactly two triangles that run
/// along it in opposite directions. Vertices closer than a small fraction of the operands' extent are merged first.
/// Shells with opposite winding are normalized separately when their groups have disjoint bounds.
/// The result is a closed volume, but its faces are split along the cutter's planes and can have T-junctions.
/// </remarks>
internal static class IfcMeshBoolean
{
    /// <summary>The largest number of polygons a subtraction may create before it is abandoned.</summary>
    internal const int PolygonBudget = 250_000;

    // Tolerances relative to the diagonal of the operands' bounding box.
    private const double WeldTolerance = 1e-9;
    private const double PlaneTolerance = 1e-7;

    /// <summary>
    /// Subtracts each cutter from <paramref name="host"/>. Cutters that do not overlap the host are ignored.
    /// </summary>
    /// <param name="host">The mesh to cut.</param>
    /// <param name="cutters">The meshes to subtract, in the same coordinate system as the host.</param>
    /// <param name="uncut">The number of overlapping cutters that could not be subtracted.</param>
    /// <returns>The cut mesh, or <paramref name="host"/> itself when nothing was subtracted.</returns>
    public static IfcMesh Subtract(IfcMesh host, IReadOnlyList<IfcMesh> cutters, out int uncut)
    {
        uncut = 0;
        var hostBox = host.Vertices.Count == 0 ? IfcBoundingBox.Empty : IfcBoundingBox.FromPoints(host.Vertices);
        var overlapping = new List<(IfcMesh Mesh, IfcBoundingBox Box)>();
        foreach (var cutter in cutters)
        {
            if (cutter.Vertices.Count == 0) continue;
            var box = IfcBoundingBox.FromPoints(cutter.Vertices);
            if (Overlaps(hostBox, box)) overlapping.Add((cutter, box));
        }
        if (overlapping.Count == 0) return host;

        var extent = hostBox;
        foreach (var (_, box) in overlapping) extent = Union(extent, box);
        double diagonal = extent.Size.Length;
        if (!double.IsFinite(diagonal) || diagonal <= 0)
        {
            uncut = overlapping.Count;
            return host;
        }

        var tolerances = new Tolerances(diagonal * WeldTolerance, diagonal * PlaneTolerance, diagonal * diagonal * 1e-18);
        // Keep plane distances and vertex welding independent of the model's world coordinates.
        var origin = hostBox.Min;
        var solid = ToPolygons(host, origin, tolerances);
        if (solid is null)
        {
            uncut = overlapping.Count;
            return host;
        }

        bool changed = false;
        foreach (var (mesh, _) in overlapping)
        {
            var cutter = ToPolygons(mesh, origin, tolerances);
            var result = cutter is null ? null : Difference(solid, cutter, tolerances.Plane);
            if (result is null)
            {
                uncut++;
                continue;
            }
            solid = result;
            changed = true;
        }

        return changed ? ToMesh(solid, host.Id, host.Name, origin, tolerances.Area) : host;
    }

    private readonly record struct Tolerances(double Weld, double Plane, double Area);

    private static bool Overlaps(IfcBoundingBox a, IfcBoundingBox b) =>
        !a.IsEmpty && !b.IsEmpty
        && a.Min.X < b.Max.X && b.Min.X < a.Max.X
        && a.Min.Y < b.Max.Y && b.Min.Y < a.Max.Y
        && a.Min.Z < b.Max.Z && b.Min.Z < a.Max.Z;

    private static IfcBoundingBox Union(IfcBoundingBox a, IfcBoundingBox b) => new(
        new(Math.Min(a.Min.X, b.Min.X), Math.Min(a.Min.Y, b.Min.Y), Math.Min(a.Min.Z, b.Min.Z)),
        new(Math.Max(a.Max.X, b.Max.X), Math.Max(a.Max.Y, b.Max.Y), Math.Max(a.Max.Z, b.Max.Z)));

    // Returns the outward-facing triangles of a closed, consistently oriented mesh, or null for any other mesh.
    private static List<Polygon>? ToPolygons(IfcMesh mesh, IfcVector3 origin, Tolerances tolerances)
    {
        var vertices = mesh.Vertices;
        var indices = mesh.Indices;
        if (indices.Count == 0 || indices.Count % 3 != 0) return null;

        var welded = new Dictionary<(long, long, long), int>();
        var points = new List<IfcVector3>();
        var map = new int[vertices.Count];
        for (int i = 0; i < vertices.Count; i++)
        {
            var v = vertices[i] - origin;
            if (!double.IsFinite(v.X) || !double.IsFinite(v.Y) || !double.IsFinite(v.Z)) return null;
            var key = (Quantize(v.X), Quantize(v.Y), Quantize(v.Z));
            if (!welded.TryGetValue(key, out int index))
            {
                index = points.Count;
                welded.Add(key, index);
                points.Add(v);
            }
            map[i] = index;
        }

        var triangles = new List<int>(indices.Count);
        for (int i = 0; i < indices.Count; i += 3)
        {
            if ((uint)indices[i] >= (uint)map.Length || (uint)indices[i + 1] >= (uint)map.Length
                || (uint)indices[i + 2] >= (uint)map.Length) return null;
            int a = map[indices[i]], b = map[indices[i + 1]], c = map[indices[i + 2]];
            if (a == b || b == c || c == a) continue;
            triangles.Add(a);
            triangles.Add(b);
            triangles.Add(c);
        }
        if (triangles.Count < 12) return null;

        var parts = IfcMeshTopology.GetParts(points.Count, triangles);
        var outwardBounds = IfcBoundingBox.Empty;
        var inwardBounds = IfcBoundingBox.Empty;
        var polygons = new List<Polygon>(triangles.Count / 3);
        foreach (var part in parts)
        {
            if (!part.Closed) return null;
            var shellOrigin = points[part.Indices[0]];
            var bounds = IfcBoundingBox.Empty;
            double volume = 0;
            for (int i = 0; i < part.Indices.Count; i += 3)
            {
                var a = points[part.Indices[i]];
                var b = points[part.Indices[i + 1]];
                var c = points[part.Indices[i + 2]];
                volume += IfcVector3.Dot(a - shellOrigin, IfcVector3.Cross(b - shellOrigin, c - shellOrigin));
                bounds = Union(bounds, new(a, a));
                bounds = Union(bounds, new(b, b));
                bounds = Union(bounds, new(c, c));
            }
            if (volume == 0 || !double.IsFinite(volume)) return null;

            bool inward = volume < 0;
            if (inward) inwardBounds = Union(inwardBounds, bounds);
            else outwardBounds = Union(outwardBounds, bounds);
            // Opposite-wound shells with overlapping bounds may describe a cavity.
            if (Overlaps(inwardBounds, outwardBounds)) return null;

            for (int i = 0; i < part.Indices.Count; i += 3)
            {
                var a = points[part.Indices[i]];
                var b = points[part.Indices[i + 1]];
                var c = points[part.Indices[i + 2]];
                if (inward) (b, c) = (c, b);
                var normal = IfcVector3.Cross(b - a, c - a);
                // Slivers have no reliable plane; the faces around them still bound the volume.
                if (normal.Length * 0.5 <= tolerances.Area) continue;
                polygons.Add(new Polygon([a, b, c], Plane.Through(a, normal)));
            }
        }
        return polygons;

        long Quantize(double value) => (long)Math.Round(value / tolerances.Weld);
    }

    private static IfcMesh ToMesh(List<Polygon> polygons, int id, string name, IfcVector3 origin, double minimumArea)
    {
        var vertices = new List<IfcVector3>();
        var indices = new List<int>();
        var lookup = new Dictionary<IfcVector3, int>();
        foreach (var polygon in polygons)
        {
            var corners = polygon.Vertices;
            for (int i = 1; i + 1 < corners.Length; i++)
            {
                var a = corners[0];
                var b = corners[i];
                var c = corners[i + 1];
                if (IfcVector3.Cross(b - a, c - a).Length * 0.5 <= minimumArea) continue;
                indices.Add(Index(a));
                indices.Add(Index(b));
                indices.Add(Index(c));
            }
        }
        return IfcMesh.Create(id, name, vertices, indices);

        int Index(IfcVector3 point)
        {
            if (!lookup.TryGetValue(point, out int index))
            {
                index = vertices.Count;
                lookup.Add(point, index);
                vertices.Add(point + origin);
            }
            return index;
        }
    }

    // host minus cutter, both given by their outward-facing boundary polygons.
    private static List<Polygon>? Difference(List<Polygon> host, List<Polygon> cutter, double epsilon)
    {
        var budget = new Budget(PolygonBudget);
        try
        {
            // The trees flip and split their polygons, so work on copies and keep the host for a failed cut.
            var a = new Node();
            Build(a, host.ConvertAll(polygon => polygon.Clone()), epsilon, budget);
            var b = new Node();
            Build(b, cutter, epsilon, budget);

            // Complement A, keep the parts of each boundary outside the other solid, then complement the union back:
            // the result bounds A ∩ ¬B.
            Invert(a);
            ClipTo(a, b, epsilon, budget);
            ClipTo(b, a, epsilon, budget);
            Invert(b);
            ClipTo(b, a, epsilon, budget);
            Invert(b);
            Build(a, AllPolygons(b), epsilon, budget);
            Invert(a);
            return AllPolygons(a);
        }
        catch (BudgetExceededException)
        {
            return null;
        }
    }

    private sealed class Budget(int remaining)
    {
        public void Spend(int count)
        {
            remaining -= count;
            if (remaining < 0) throw new BudgetExceededException();
        }
    }

    private sealed class BudgetExceededException : Exception;

    private readonly record struct Plane(IfcVector3 Normal, double Offset)
    {
        public static Plane Through(IfcVector3 point, IfcVector3 normal)
        {
            var unit = normal.Normalized();
            return new Plane(unit, IfcVector3.Dot(unit, point));
        }

        public Plane Flipped() => new(-Normal, -Offset);

        public double Distance(IfcVector3 point) => IfcVector3.Dot(Normal, point) - Offset;
    }

    private sealed class Polygon(IfcVector3[] vertices, Plane plane)
    {
        public IfcVector3[] Vertices { get; private set; } = vertices;
        public Plane Plane { get; private set; } = plane;

        public Polygon Clone() => new((IfcVector3[])Vertices.Clone(), Plane);

        public void Flip()
        {
            Array.Reverse(Vertices);
            Plane = Plane.Flipped();
        }
    }

    private sealed class Node
    {
        public Plane? Plane;
        public Node? Front;
        public Node? Back;
        public List<Polygon> Polygons = [];
    }

    private const int Coplanar = 0;
    private const int InFront = 1;
    private const int Behind = 2;
    private const int Spanning = InFront | Behind;

    // Sorts a polygon into the four lists by its position relative to the plane, splitting it when it crosses.
    private static void Split(
        Plane plane, Polygon polygon, double epsilon, Budget budget,
        List<Polygon> coplanarFront, List<Polygon> coplanarBack, List<Polygon> front, List<Polygon> back)
    {
        var vertices = polygon.Vertices;
        Span<int> sides = vertices.Length <= 64 ? stackalloc int[vertices.Length] : new int[vertices.Length];
        int polygonSide = Coplanar;
        for (int i = 0; i < vertices.Length; i++)
        {
            double distance = plane.Distance(vertices[i]);
            sides[i] = distance < -epsilon ? Behind : distance > epsilon ? InFront : Coplanar;
            polygonSide |= sides[i];
        }

        switch (polygonSide)
        {
            case Coplanar:
                (IfcVector3.Dot(plane.Normal, polygon.Plane.Normal) > 0 ? coplanarFront : coplanarBack).Add(polygon);
                return;
            case InFront:
                front.Add(polygon);
                return;
            case Behind:
                back.Add(polygon);
                return;
        }

        var frontVertices = new List<IfcVector3>(vertices.Length + 1);
        var backVertices = new List<IfcVector3>(vertices.Length + 1);
        for (int i = 0; i < vertices.Length; i++)
        {
            int j = (i + 1) % vertices.Length;
            var current = vertices[i];
            if (sides[i] != Behind) frontVertices.Add(current);
            if (sides[i] != InFront) backVertices.Add(current);
            if ((sides[i] | sides[j]) == Spanning)
            {
                var next = vertices[j];
                double t = (plane.Offset - IfcVector3.Dot(plane.Normal, current))
                    / IfcVector3.Dot(plane.Normal, next - current);
                var crossing = current + (next - current) * t;
                frontVertices.Add(crossing);
                backVertices.Add(crossing);
            }
        }
        budget.Spend(2);
        if (frontVertices.Count >= 3) front.Add(new Polygon([.. frontVertices], polygon.Plane));
        if (backVertices.Count >= 3) back.Add(new Polygon([.. backVertices], polygon.Plane));
    }

    // Adds polygons to the tree, splitting them by the planes already in it. Iterative, as trees can be deep.
    private static void Build(Node root, List<Polygon> polygons, double epsilon, Budget budget)
    {
        var pending = new Stack<(Node Node, List<Polygon> Polygons)>();
        pending.Push((root, polygons));
        while (pending.TryPop(out var item))
        {
            var (node, list) = item;
            if (list.Count == 0) continue;
            node.Plane ??= list[0].Plane;
            var front = new List<Polygon>();
            var back = new List<Polygon>();
            foreach (var polygon in list)
                Split(node.Plane.Value, polygon, epsilon, budget, node.Polygons, node.Polygons, front, back);
            if (front.Count > 0) pending.Push((node.Front ??= new Node(), front));
            if (back.Count > 0) pending.Push((node.Back ??= new Node(), back));
        }
    }

    // Removes the parts of the polygons inside the solid the tree bounds.
    private static List<Polygon> ClipPolygons(Node root, List<Polygon> polygons, double epsilon, Budget budget)
    {
        if (root.Plane is null) return [.. polygons];
        var kept = new List<Polygon>();
        var pending = new Stack<(Node Node, List<Polygon> Polygons)>();
        pending.Push((root, polygons));
        while (pending.TryPop(out var item))
        {
            var (node, list) = item;
            var front = new List<Polygon>();
            var back = new List<Polygon>();
            foreach (var polygon in list)
                Split(node.Plane!.Value, polygon, epsilon, budget, front, back, front, back);
            if (node.Front is not null) pending.Push((node.Front, front));
            else kept.AddRange(front);
            if (node.Back is not null) pending.Push((node.Back, back));
        }
        return kept;
    }

    private static void ClipTo(Node target, Node solid, double epsilon, Budget budget)
    {
        foreach (var node in Nodes(target))
            node.Polygons = ClipPolygons(solid, node.Polygons, epsilon, budget);
    }

    private static void Invert(Node root)
    {
        foreach (var node in Nodes(root))
        {
            foreach (var polygon in node.Polygons) polygon.Flip();
            node.Plane = node.Plane?.Flipped();
            (node.Front, node.Back) = (node.Back, node.Front);
        }
    }

    private static List<Polygon> AllPolygons(Node root)
    {
        var polygons = new List<Polygon>();
        foreach (var node in Nodes(root)) polygons.AddRange(node.Polygons);
        return polygons;
    }

    private static List<Node> Nodes(Node root)
    {
        var nodes = new List<Node>();
        var pending = new Stack<Node>();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            nodes.Add(node);
            if (node.Front is not null) pending.Push(node.Front);
            if (node.Back is not null) pending.Push(node.Back);
        }
        return nodes;
    }
}
