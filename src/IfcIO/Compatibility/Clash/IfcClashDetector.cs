using System.Diagnostics;
using System.Runtime.InteropServices;
using IfcIO.Geometry;
using IfcIO.Model;

namespace IfcIO.Clash;

/// <summary>
/// High-performance 3D geometric clash detection and interference analysis engine for IFC models.
/// Performs broad-phase bounding box pruning, then the test of <see cref="IfcClashOptions.ClashType"/> on the triangles:
/// <see cref="IfcClashType.Hard"/> finds intersecting triangles, <see cref="IfcClashType.Clearance"/> finds surfaces
/// closer than <see cref="IfcClashOptions.Tolerance"/> and <see cref="IfcClashType.Duplicates"/> finds identical meshes.
/// </summary>
public static class IfcClashDetector
{
    /// <summary>
    /// Performs geometric clash detection between two IFC models (e.g. Architectural vs Structural or Structural vs MEP).
    /// </summary>
    public static IfcClashReport DetectClashes(IfcModel modelA, IfcModel modelB, IfcClashOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(modelA);
        ArgumentNullException.ThrowIfNull(modelB);

        options ??= new IfcClashOptions();
        ValidateClashType(options.ClashType);
        var sw = Stopwatch.StartNew();

        var report = new IfcClashReport
        {
            ModelAName = modelA.ProjectName,
            ModelBName = modelB.ProjectName,
            Tolerance = options.Tolerance,
        };

        var elemsA = GetParticipatingElements(modelA, options.SelectorA);
        var elemsB = GetParticipatingElements(modelB, options.SelectorB);

        var storeyMapA = BuildStoreyMap(modelA);
        var storeyMapB = BuildStoreyMap(modelB);

        double tol = Math.Max(0.0, options.Tolerance);

        // Broad phase: the non-empty B boxes go into an AABB tree. Each A box is queried with the
        // tolerance as inflation, which is the same closed Min - tol / Max + tol overlap test as the
        // all-pairs loop, and the candidates are visited in ascending B order, so the clashes come out
        // in the same (A, B) order.
        var treeB = BuildBoxTree(elemsB);
        var meshIndexCache = new MeshTriangleIndexCache();
        var triangleBoxes = options.ClashType == IfcClashType.Clearance ? new TriangleBoxCache() : null;
        var candidates = new List<int>();

        foreach (var (elemA, meshA) in elemsA)
        {
            var boxA = meshA.BoundingBox;
            if (boxA.IsEmpty) continue;

            storeyMapA.TryGetValue(elemA, out var sA);

            candidates.Clear();
            treeB.Query(boxA, tol, candidates);
            candidates.Sort();

            foreach (int j in candidates)
            {
                var (elemB, meshB) = elemsB[j];

                if (options.ExcludeSameType && elemA.IfcType.Equals(elemB.IfcType, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (options.ExcludeSameStorey && sA is not null && storeyMapB.TryGetValue(elemB, out var sB) && sA.Name.Equals(sB.Name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Narrow phase: the test of the requested clash type on the triangles
                if (TestPair(elemA, meshA, elemB, meshB, options.ClashType, tol, meshIndexCache, triangleBoxes) is { } clash)
                {
                    report.Clashes.Add(clash);
                }
            }
        }

        sw.Stop();
        report.Elapsed = sw.Elapsed;
        return report;
    }

    /// <summary>
    /// Performs geometric self-clash detection within a single IFC model.
    /// </summary>
    public static IfcClashReport DetectClashes(IfcModel model, IfcClashOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        options ??= new IfcClashOptions();
        ValidateClashType(options.ClashType);
        var sw = Stopwatch.StartNew();

        var report = new IfcClashReport
        {
            ModelAName = model.ProjectName,
            Tolerance = options.Tolerance,
        };

        var elems = GetParticipatingElements(model, options.SelectorA);
        var storeyMap = BuildStoreyMap(model);
        double tol = Math.Max(0.0, options.Tolerance);

        // Same broad phase as the two-model overload, over one tree. Only candidates j > i are kept, with
        // i as the inflated side, exactly as in the all-pairs loop over i < j.
        var tree = BuildBoxTree(elems);
        var meshIndexCache = new MeshTriangleIndexCache();
        var triangleBoxes = options.ClashType == IfcClashType.Clearance ? new TriangleBoxCache() : null;
        var candidates = new List<int>();

        int count = elems.Count;
        for (int i = 0; i < count; i++)
        {
            var (elemA, meshA) = elems[i];
            var boxA = meshA.BoundingBox;
            if (boxA.IsEmpty) continue;

            storeyMap.TryGetValue(elemA, out var sA);

            candidates.Clear();
            tree.Query(boxA, tol, candidates);
            candidates.Sort();

            foreach (int j in candidates)
            {
                if (j <= i) continue;

                var (elemB, meshB) = elems[j];

                if (options.ExcludeSameType && elemA.IfcType.Equals(elemB.IfcType, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (options.ExcludeSameStorey && sA is not null && storeyMap.TryGetValue(elemB, out var sB) && ReferenceEquals(sA, sB))
                {
                    continue;
                }

                // Narrow phase: the test of the requested clash type on the triangles
                if (TestPair(elemA, meshA, elemB, meshB, options.ClashType, tol, meshIndexCache, triangleBoxes) is { } clash)
                {
                    report.Clashes.Add(clash);
                }
            }
        }

        sw.Stop();
        report.Elapsed = sw.Elapsed;
        return report;
    }

    private static void ValidateClashType(IfcClashType type)
    {
        if (!Enum.IsDefined(type))
        {
            throw new ArgumentOutOfRangeException(nameof(type), type, "The clash type is not Hard, Clearance or Duplicates.");
        }
    }

    /// <summary>Runs the narrow phase of one clash type on a pair whose boxes, enlarged by the tolerance, overlap.</summary>
    internal static IfcClashResult? TestPair(IfcElement elemA, IfcMesh meshA, IfcElement elemB, IfcMesh meshB,
        IfcClashType type, double tolerance, MeshTriangleIndexCache cache, TriangleBoxCache? triangleBoxes = null)
    {
        switch (type)
        {
            case IfcClashType.Clearance:
                // Touching or crossing surfaces have a gap of zero, at a point on both of them.
                var (midpoint, gap) = MinimumGap(meshA, meshB, tolerance, triangleBoxes ?? new TriangleBoxCache());
                return double.IsFinite(gap) && gap <= tolerance ? Result(midpoint, gap) : null;

            case IfcClashType.Duplicates:
                return AreDuplicates(meshA, meshB, tolerance) ? Result(Center(meshA.BoundingBox), 0.0) : null;

            default:
                return CheckMeshIntersection(meshA, meshB, cache, out var clashPoint, out double distance)
                    ? Result(clashPoint, distance)
                    : null;
        }

        IfcClashResult Result(IfcVector3 point, double distance) => new()
        {
            ElementA = elemA,
            ElementB = elemB,
            ClashPoint = point,
            Distance = distance,
            ClashType = type,
        };
    }

    /// <summary>
    /// Returns the shortest distance between the surfaces of two meshes and the midpoint of that gap, looking only for
    /// gaps up to <paramref name="limit"/>. Surfaces that touch or cross have a gap of zero, at a point on both. When
    /// there is no gap up to the limit, the distance is positive infinity.
    /// </summary>
    private static (IfcVector3 Midpoint, double Distance) MinimumGap(IfcMesh meshA, IfcMesh meshB, double limit, TriangleBoxCache cache)
    {
        if (!(limit >= 0)) return (IfcVector3.Zero, double.PositiveInfinity);

        var vertsA = meshA.Vertices;
        var idxA = meshA.Indices;
        var vertsB = meshB.Vertices;
        var idxB = meshB.Indices;
        int triCountA = idxA.Count / 3;
        var (treeB, boxesB) = cache.Get(meshB);
        if (treeB is null) return (IfcVector3.Zero, double.PositiveInfinity);

        double best = double.PositiveInfinity;
        var midpoint = IfcVector3.Zero;
        var candidates = new List<int>();
        for (int i = 0; i < triCountA; i++)
        {
            var a0 = vertsA[idxA[i * 3]];
            var a1 = vertsA[idxA[i * 3 + 1]];
            var a2 = vertsA[idxA[i * 3 + 2]];
            var boxA = TriangleBox(a0, a1, a2);

            // Only triangles whose boxes are within the best gap so far, and the limit, can improve it. The box gap is
            // a lower bound of the gap; the factor covers its rounding.
            double reach = Math.Min(best, limit) * (1 + 1e-12);
            candidates.Clear();
            treeB.Query(boxA, reach, candidates);
            candidates.Sort();
            foreach (int j in candidates)
            {
                if (BoxGap(boxA, boxesB[j]) > reach) continue;

                var b0 = vertsB[idxB[j * 3]];
                var b1 = vertsB[idxB[j * 3 + 1]];
                var b2 = vertsB[idxB[j * 3 + 2]];
                var (point, distance) = TriangleGap(a0, a1, a2, b0, b1, b2);
                if (!(distance < best)) continue;

                // Zero means the triangles touch, decided exactly. A rounded gap this close to the limit is compared
                // with it exactly, so a gap equal to the tolerance counts and one just above it does not.
                if (distance != 0 && double.IsFinite(limit) && !(distance <= limit - Window(limit, boxA, boxesB[j])))
                {
                    if (distance > limit + Window(limit, boxA, boxesB[j])
                        || !RobustGeometry.GapWithin(a0, a1, a2, b0, b1, b2, limit))
                    {
                        continue;
                    }
                    distance = Math.Min(distance, limit);
                    if (!(distance < best)) continue;
                }

                best = distance;
                midpoint = point;
                if (best == 0) return (midpoint, best);
            }

        }

        return (midpoint, best);
    }

    /// <summary>
    /// How far a rounded gap can be from the exact one: well above the rounding error of the gap computation, relative
    /// to the tolerance and the size of the two triangles.
    /// </summary>
    private static double Window(double limit, IfcBoundingBox a, IfcBoundingBox b)
    {
        double size = Math.Max(Math.Max(a.Max.X, b.Max.X) - Math.Min(a.Min.X, b.Min.X),
            Math.Max(Math.Max(a.Max.Y, b.Max.Y) - Math.Min(a.Min.Y, b.Min.Y), Math.Max(a.Max.Z, b.Max.Z) - Math.Min(a.Min.Z, b.Min.Z)));
        return 1e-6 * (limit + size);
    }

    /// <summary>
    /// The boxes of the triangles of each mesh and a tree over them, for the clearance search. Like
    /// <see cref="MeshTriangleIndexCache"/>, it keeps the most recently used meshes up to a number of triangles; a mesh
    /// with more is built and returned but not kept. Not thread-safe; one cache per detection call.
    /// </summary>
    internal sealed class TriangleBoxCache
    {
        /// <summary>The default number of triangles kept, about 128 MB of boxes and trees.</summary>
        public const int DefaultTriangleBudget = 1_000_000;

        private readonly Dictionary<IfcMesh, LinkedListNode<(IfcMesh Mesh, AabbTree? Tree, IfcBoundingBox[] Boxes)>> _map =
            new(ReferenceEqualityComparer.Instance);

        // Most recently used first.
        private readonly LinkedList<(IfcMesh Mesh, AabbTree? Tree, IfcBoundingBox[] Boxes)> _lru = new();

        public TriangleBoxCache(long triangleBudget = DefaultTriangleBudget)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(triangleBudget);
            TriangleBudget = triangleBudget;
        }

        /// <summary>The largest total number of triangles kept.</summary>
        public long TriangleBudget { get; }

        /// <summary>The total number of triangles currently kept.</summary>
        internal long RetainedTriangles { get; private set; }

        public (AabbTree? Tree, IfcBoundingBox[] Boxes) Get(IfcMesh mesh)
        {
            if (_map.TryGetValue(mesh, out var node))
            {
                if (!ReferenceEquals(_lru.First, node))
                {
                    _lru.Remove(node);
                    _lru.AddFirst(node);
                }
                return (node.Value.Tree, node.Value.Boxes);
            }

            var verts = mesh.Vertices;
            var idx = mesh.Indices;
            int count = idx.Count / 3;
            var boxes = new IfcBoundingBox[count];
            var ids = new int[count];
            for (int j = 0; j < count; j++)
            {
                boxes[j] = TriangleBox(verts[idx[j * 3]], verts[idx[j * 3 + 1]], verts[idx[j * 3 + 2]]);
                ids[j] = j;
            }
            var tree = count == 0 ? null : AabbTree.Build(ids, boxes);
            if (count > TriangleBudget) return (tree, boxes);

            while (RetainedTriangles + count > TriangleBudget && _lru.Last is { } last)
            {
                _lru.RemoveLast();
                _map.Remove(last.Value.Mesh);
                RetainedTriangles -= last.Value.Boxes.Length;
            }
            _map[mesh] = _lru.AddFirst((mesh, tree, boxes));
            RetainedTriangles += count;
            return (tree, boxes);
        }
    }

    /// <summary>
    /// The shortest distance between two triangles and the midpoint of that gap. When they touch or cross the distance
    /// is zero and the point lies on both. A triangle with a coordinate that is not a number, or is infinite, has no
    /// gap to anything: the distance is positive infinity.
    /// </summary>
    internal static (IfcVector3 Midpoint, double Distance) TriangleGap(
        IfcVector3 a0, IfcVector3 a1, IfcVector3 a2,
        IfcVector3 b0, IfcVector3 b1, IfcVector3 b2)
    {
        if (!IsFinite(a0) || !IsFinite(a1) || !IsFinite(a2) || !IsFinite(b0) || !IsFinite(b1) || !IsFinite(b2))
            return (IfcVector3.Zero, double.PositiveInfinity);

        var boxA = TriangleBox(a0, a1, a2);
        var boxB = TriangleBox(b0, b1, b2);
        if (!Disjoint(boxA, boxB) && Contact(a0, a1, a2, b0, b1, b2, out var hit)) return (hit, 0.0);

        ReadOnlySpan<IfcVector3> first = [a0, a1, a2];
        ReadOnlySpan<IfcVector3> second = [b0, b1, b2];
        double shortest = double.PositiveInfinity;
        var midpoint = IfcVector3.Zero;

        // Otherwise the minimum lies between a vertex and the inside of the other face, or between two edges, which
        // includes a vertex against an edge. Each gap is measured as a vector from the coordinates it joins, without
        // going through world coordinates, so a gap much smaller than the coordinates keeps its value. A candidate whose
        // boxes are already farther apart than the shortest gap so far is skipped.
        var faceA = new Face(a0, a1, a2);
        var faceB = new Face(b0, b1, b2);
        for (int i = 0; i < 3; i++)
        {
            if (faceB.HasArea && Within(PointBox(first[i]), boxB) && VertexOverFace(first[i], faceB, out var toFace))
                Consider(first[i], toFace);
            if (faceA.HasArea && Within(PointBox(second[i]), boxA) && VertexOverFace(second[i], faceA, out toFace))
                Consider(second[i] + toFace, -toFace);
        }
        for (int i = 0; i < 3; i++)
        {
            for (int j = 0; j < 3; j++)
            {
                var (p1, q1, p2, q2) = (first[i], first[(i + 1) % 3], second[j], second[(j + 1) % 3]);
                if (!Within(SegmentBox(p1, q1), SegmentBox(p2, q2))) continue;
                if (SegmentGap(p1, q1, p2, q2, shortest, out var from, out var gap)) Consider(from, gap);
            }
        }

        return (midpoint, shortest);

        // Zero is kept for triangles that touch, as decided exactly above; a gap that rounds to zero stays positive.
        void Consider(IfcVector3 from, IfcVector3 gap)
        {
            double distance = Math.Max(RobustGeometry.Norm(gap), double.Epsilon);
            if (!(distance < shortest)) return;
            shortest = distance;
            midpoint = from + gap * 0.5;
        }

        // The box gap is a lower bound of the gap; the factor covers its rounding.
        bool Within(IfcBoundingBox one, IfcBoundingBox two) => !(BoxGap(one, two) * (1 - 1e-9) > shortest);
    }

    private static IfcBoundingBox PointBox(IfcVector3 p) => new(p, p);

    /// <summary>True when the boxes have no point in common, compared exactly.</summary>
    private static bool Disjoint(IfcBoundingBox a, IfcBoundingBox b) =>
        a.Min.X > b.Max.X || b.Min.X > a.Max.X || a.Min.Y > b.Max.Y || b.Min.Y > a.Max.Y || a.Min.Z > b.Max.Z || b.Min.Z > a.Max.Z;

    private static IfcBoundingBox SegmentBox(IfcVector3 p, IfcVector3 q) => new(
        new IfcVector3(Math.Min(p.X, q.X), Math.Min(p.Y, q.Y), Math.Min(p.Z, q.Z)),
        new IfcVector3(Math.Max(p.X, q.X), Math.Max(p.Y, q.Y), Math.Max(p.Z, q.Z)));

    /// <summary>
    /// True when the triangles cross or touch, with a point on both. Triangles that cross have an edge of one through
    /// the other, and coplanar ones overlap in their plane. Both tests use orientation signs that are exact for the input
    /// coordinates, so a small, thin or nearly parallel pair, or one far from the origin, is judged by its own
    /// coordinates. A plane with all of the other triangle strictly on one side rules both out.
    /// </summary>
    private static bool Contact(IfcVector3 a0, IfcVector3 a1, IfcVector3 a2, IfcVector3 b0, IfcVector3 b1, IfcVector3 b2,
        out IfcVector3 hit)
    {
        hit = default;
        int a0Side = RobustGeometry.Orient3D(b0, b1, b2, a0, out _);
        int a1Side = RobustGeometry.Orient3D(b0, b1, b2, a1, out _);
        int a2Side = RobustGeometry.Orient3D(b0, b1, b2, a2, out _);
        if (a0Side != 0 && a0Side == a1Side && a1Side == a2Side) return false;

        int b0Side = RobustGeometry.Orient3D(a0, a1, a2, b0, out _);
        int b1Side = RobustGeometry.Orient3D(a0, a1, a2, b1, out _);
        int b2Side = RobustGeometry.Orient3D(a0, a1, a2, b2, out _);
        if (b0Side != 0 && b0Side == b1Side && b1Side == b2Side) return false;

        bool inPlane = (a0Side == 0 && a1Side == 0 && a2Side == 0) || (b0Side == 0 && b1Side == 0 && b2Side == 0);
        return (inPlane && CoplanarOverlap(a0, a1, a2, b0, b1, b2, out hit))
            || EdgeThroughTriangle(a0, a1, a2, a0Side, a1Side, a2Side, b0, b1, b2, out hit)
            || EdgeThroughTriangle(b0, b1, b2, b0Side, b1Side, b2Side, a0, a1, a2, out hit);
    }

    private static bool IsFinite(IfcVector3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    /// <summary>A triangle with its normal and, for each edge, the direction in its plane that points out across it.</summary>
    private readonly struct Face
    {
        public readonly IfcVector3 T0, T1, T2, Normal, Out01, Out12, Out20;
        public readonly double NormalSquared;

        public Face(IfcVector3 t0, IfcVector3 t1, IfcVector3 t2)
        {
            (T0, T1, T2) = (t0, t1, t2);
            Normal = IfcVector3.Cross(t1 - t0, t2 - t0);
            NormalSquared = IfcVector3.Dot(Normal, Normal);
            Out01 = IfcVector3.Cross(t1 - t0, Normal);
            Out12 = IfcVector3.Cross(t2 - t1, Normal);
            Out20 = IfcVector3.Cross(t0 - t2, Normal);
        }

        public bool HasArea => NormalSquared > 0 && double.IsFinite(NormalSquared);
    }

    /// <summary>
    /// True when the foot of <paramref name="point"/> on the plane of the face lies inside the face, with the vector
    /// from the point to that foot. The inside test asks on which side of each edge the point lies, within the plane
    /// through the edge along the normal; a foot outside is left to the edges.
    /// </summary>
    private static bool VertexOverFace(IfcVector3 point, in Face face, out IfcVector3 toFace)
    {
        toFace = default;
        if (RobustGeometry.OffsetSign(face.Out01, point, face.T0) > 0
            || RobustGeometry.OffsetSign(face.Out12, point, face.T1) > 0
            || RobustGeometry.OffsetSign(face.Out20, point, face.T2) > 0)
        {
            return false;
        }

        // The distance to the plane is measured from the nearest vertex, where the rounding of the normal matters least.
        var nearest = face.T0;
        double nearestSquared = SquaredDistance(point, face.T0);
        double squared = SquaredDistance(point, face.T1);
        if (squared < nearestSquared) (nearest, nearestSquared) = (face.T1, squared);
        if (SquaredDistance(point, face.T2) < nearestSquared) nearest = face.T2;

        toFace = face.Normal * (-RobustGeometry.Offset(face.Normal, point, nearest) / face.NormalSquared);
        return double.IsFinite(toFace.X) && double.IsFinite(toFace.Y) && double.IsFinite(toFace.Z);
    }

    private static double SquaredDistance(IfcVector3 a, IfcVector3 b)
    {
        var d = a - b;
        return IfcVector3.Dot(d, d);
    }

    /// <summary>
    /// True when an edge of the first triangle crosses or touches the second one, with the point. An edge does when its
    /// ends are not on the same side of the triangle's plane and its line passes the three edges on the same side. An
    /// edge in the plane is left to the coplanar test. The sides are exact signs of the first triangle's vertices against
    /// the second one's plane; the point on the edge is interpolated from their rounded values.
    /// </summary>
    private static bool EdgeThroughTriangle(IfcVector3 p0, IfcVector3 p1, IfcVector3 p2, int s0, int s1, int s2,
        IfcVector3 a, IfcVector3 b, IfcVector3 c, out IfcVector3 hit)
    {
        return SegmentThroughTriangle(p0, p1, s0, s1, a, b, c, out hit)
            || SegmentThroughTriangle(p1, p2, s1, s2, a, b, c, out hit)
            || SegmentThroughTriangle(p2, p0, s2, s0, a, b, c, out hit);
    }

    private static bool SegmentThroughTriangle(IfcVector3 p, IfcVector3 q, int sp, int sq,
        IfcVector3 a, IfcVector3 b, IfcVector3 c, out IfcVector3 hit)
    {
        hit = default;
        if (sp == sq) return false;

        int s1 = RobustGeometry.Orient3D(p, q, a, b, out _);
        int s2 = RobustGeometry.Orient3D(p, q, b, c, out _);
        if (s1 * s2 < 0) return false;
        int s3 = RobustGeometry.Orient3D(p, q, c, a, out _);
        if (!((s1 >= 0 && s2 >= 0 && s3 >= 0) || (s1 <= 0 && s2 <= 0 && s3 <= 0))) return false;

        hit = sp == 0 ? p : sq == 0 ? q : RobustGeometry.SegmentPlanePoint(p, q, a, b, c);
        return true;
    }

    /// <summary>
    /// True when the triangles lie in one plane and overlap there, with a point they share: a vertex of one inside the
    /// other, or the crossing of two edges. The plane is that of the triangle with the larger area; the test runs in the
    /// coordinate plane that its normal is most nearly perpendicular to, where exact orientation signs carry over.
    /// </summary>
    private static bool CoplanarOverlap(IfcVector3 a0, IfcVector3 a1, IfcVector3 a2,
        IfcVector3 b0, IfcVector3 b1, IfcVector3 b2, out IfcVector3 hit)
    {
        hit = default;
        var normalA = IfcVector3.Cross(a1 - a0, a2 - a0);
        var normalB = IfcVector3.Cross(b1 - b0, b2 - b0);
        bool onA = IfcVector3.Dot(normalA, normalA) >= IfcVector3.Dot(normalB, normalB);
        var normal = onA ? normalA : normalB;
        if (!(IfcVector3.Dot(normal, normal) > 0)) return false;

        double nx = Math.Abs(normal.X), ny = Math.Abs(normal.Y), nz = Math.Abs(normal.Z);
        int drop = nx >= ny && nx >= nz ? 0 : ny >= nz ? 1 : 2;
        ReadOnlySpan<IfcVector3> a = [a0, a1, a2];
        ReadOnlySpan<IfcVector3> b = [b0, b1, b2];

        var plane = onA ? a : b;
        var other = onA ? b : a;
        for (int i = 0; i < 3; i++)
        {
            if (RobustGeometry.Orient3D(plane[0], plane[1], plane[2], other[i], out _) != 0) return false;
        }

        // The triangle that gives the plane must have area there, or every point would count as in its plane.
        bool aHasArea = Orient2D(a0, a1, a2, drop, out _) != 0;
        bool bHasArea = Orient2D(b0, b1, b2, drop, out _) != 0;
        if (!(onA ? aHasArea : bHasArea)) return false;

        // A triangle with no area in the plane contains nothing; its edges still take part below.
        for (int i = 0; i < 3; i++)
        {
            if (aHasArea && InTriangle2D(b[i], a0, a1, a2, drop)) { hit = b[i]; return true; }
            if (bHasArea && InTriangle2D(a[i], b0, b1, b2, drop)) { hit = a[i]; return true; }
        }

        for (int i = 0; i < 3; i++)
        {
            var p = a[i];
            var q = a[(i + 1) % 3];
            for (int j = 0; j < 3; j++)
            {
                var c = b[j];
                var d = b[(j + 1) % 3];
                int o1 = Orient2D(p, q, c, drop, out _), o2 = Orient2D(p, q, d, drop, out _);
                int o3 = Orient2D(c, d, p, drop, out _), o4 = Orient2D(c, d, q, drop, out _);
                // Collinear edges that overlap put a vertex of one triangle on the other, which the loop above found.
                if (o1 * o2 > 0 || o3 * o4 > 0 || (o3 == 0 && o4 == 0) || (o1 == 0 && o2 == 0)) continue;
                hit = o3 == 0 ? p : o4 == 0 ? q : RobustGeometry.SegmentLinePoint(p, q, c, d, drop);
                return true;
            }
        }

        return false;
    }

    private static bool InTriangle2D(IfcVector3 point, IfcVector3 a, IfcVector3 b, IfcVector3 c, int drop)
    {
        int s1 = Orient2D(a, b, point, drop, out _), s2 = Orient2D(b, c, point, drop, out _), s3 = Orient2D(c, a, point, drop, out _);
        return (s1 >= 0 && s2 >= 0 && s3 >= 0) || (s1 <= 0 && s2 <= 0 && s3 <= 0);
    }

    /// <summary>The exact sign of the signed area of p, q, r projected along the axis <paramref name="drop"/>.</summary>
    private static int Orient2D(IfcVector3 p, IfcVector3 q, IfcVector3 r, int drop, out double value)
    {
        var (pu, pv) = Project(p, drop);
        var (qu, qv) = Project(q, drop);
        var (ru, rv) = Project(r, drop);
        return RobustGeometry.Orient2D(pu, pv, qu, qv, ru, rv, out value);

        static (double U, double V) Project(IfcVector3 v, int drop) => drop switch
        {
            0 => (v.Y, v.Z),
            1 => (v.Z, v.X),
            _ => (v.X, v.Y),
        };
    }

    /// <summary>
    /// The closest points of two segments, as the point on the first and the vector from it to the point on the
    /// second; false when the gap is certainly longer than <paramref name="limit"/>. Each end against the other segment
    /// covers parallel and degenerate segments; the interior solution of the two lines counts when it lies on both, and
    /// comes from cross products, which keep it for nearly parallel segments. The gap vector is summed from the nearer
    /// end of each segment with the rounding errors kept.
    /// </summary>
    private static bool SegmentGap(IfcVector3 p1, IfcVector3 q1, IfcVector3 p2, IfcVector3 q2, double limit,
        out IfcVector3 from, out IfcVector3 gap)
    {
        (from, gap) = (default, default);
        var d1 = q1 - p1;
        var d2 = q2 - p2;
        double length1 = IfcVector3.Dot(d1, d1), length2 = IfcVector3.Dot(d2, d2);

        // Each end against the other segment, then the interior solution when it lies on both.
        double s0 = 0, t0 = Parameter(p1, p2, d2, length2);
        double s1 = 1, t1 = Parameter(q1, p2, d2, length2);
        double s2 = Parameter(p2, p1, d1, length1), t2 = 0;
        double s3 = Parameter(q2, p1, d1, length1), t3 = 1;
        double s4 = 0, t4 = 0;
        bool interior = false;
        var normal = IfcVector3.Cross(d1, d2);
        double normalSquared = IfcVector3.Dot(normal, normal);
        if (normalSquared > 0)
        {
            var r = p2 - p1;
            s4 = IfcVector3.Dot(IfcVector3.Cross(r, d2), normal) / normalSquared;
            t4 = IfcVector3.Dot(IfcVector3.Cross(r, d1), normal) / normalSquared;
            interior = s4 >= 0 && s4 <= 1 && t4 >= 0 && t4 <= 1;
        }

        // The rounded gap of each candidate is within the radius of the true one, as the points lie between the ends.
        // Only the candidates that can still be the shortest get the compensated sums; usually that is one.
        double radius = 8 * RobustGeometry.Epsilon * (Abs(p1) + Abs(q1) + Abs(p2) + Abs(q2));
        double g0 = RoundedSquared(p1, d1, p2, d2, s0, t0), g1 = RoundedSquared(p1, d1, p2, d2, s1, t1);
        double g2 = RoundedSquared(p1, d1, p2, d2, s2, t2), g3 = RoundedSquared(p1, d1, p2, d2, s3, t3);
        double g4 = interior ? RoundedSquared(p1, d1, p2, d2, s4, t4) : double.PositiveInfinity;
        double reach = Math.Sqrt(Math.Min(Math.Min(Math.Min(g0, g1), Math.Min(g2, g3)), g4)) + 2 * radius;
        if (reach - 4 * radius > limit) return false;
        reach *= reach;

        var best = (From: p1, Gap: new IfcVector3(double.PositiveInfinity, 0, 0));
        double shortest = double.PositiveInfinity;
        if (g0 <= reach) Keep(GapAt(p1, q1, d1, p2, q2, d2, s0, t0), ref best, ref shortest);
        if (g1 <= reach) Keep(GapAt(p1, q1, d1, p2, q2, d2, s1, t1), ref best, ref shortest);
        if (g2 <= reach) Keep(GapAt(p1, q1, d1, p2, q2, d2, s2, t2), ref best, ref shortest);
        if (g3 <= reach) Keep(GapAt(p1, q1, d1, p2, q2, d2, s3, t3), ref best, ref shortest);
        if (g4 <= reach) Keep(GapAt(p1, q1, d1, p2, q2, d2, s4, t4), ref best, ref shortest);
        (from, gap) = best;
        return shortest < double.PositiveInfinity;

        static double Abs(IfcVector3 v) => Math.Abs(v.X) + Math.Abs(v.Y) + Math.Abs(v.Z);

        static void Keep((IfcVector3 From, IfcVector3 Gap) candidate, ref (IfcVector3 From, IfcVector3 Gap) best, ref double shortest)
        {
            double distance = RobustGeometry.Norm(candidate.Gap);
            if (!(distance < shortest)) return;
            shortest = distance;
            best = candidate;
        }
    }

    /// <summary>The squared length of the rounded gap between the points at s and t of the two segments.</summary>
    private static double RoundedSquared(IfcVector3 p1, IfcVector3 d1, IfcVector3 p2, IfcVector3 d2, double s, double t)
    {
        double x = (p2.X + d2.X * t) - (p1.X + d1.X * s);
        double y = (p2.Y + d2.Y * t) - (p1.Y + d1.Y * s);
        double z = (p2.Z + d2.Z * t) - (p1.Z + d1.Z * s);
        return x * x + y * y + z * z;
    }

    /// <summary>
    /// The point at s on the first segment and the gap vector to the point at t on the second. Each point is measured
    /// from the nearer end of its segment, and the sum keeps its rounding errors.
    /// </summary>
    private static (IfcVector3 From, IfcVector3 Gap) GapAt(IfcVector3 p1, IfcVector3 q1, IfcVector3 d1,
        IfcVector3 p2, IfcVector3 q2, IfcVector3 d2, double s, double t)
    {
        var (fromA, sa) = s <= 0.5 ? (p1, s) : (q1, s - 1);
        var (fromB, tb) = t <= 0.5 ? (p2, t) : (q2, t - 1);
        var gap = new IfcVector3(
            RobustGeometry.Combine(fromB.X, fromA.X, d2.X, tb, d1.X, sa),
            RobustGeometry.Combine(fromB.Y, fromA.Y, d2.Y, tb, d1.Y, sa),
            RobustGeometry.Combine(fromB.Z, fromA.Z, d2.Z, tb, d1.Z, sa));
        return (fromA + d1 * sa, gap);
    }

    /// <summary>The parameter in [0, 1] of the point of the segment from <paramref name="start"/> along <paramref name="direction"/> closest to <paramref name="point"/>.</summary>
    private static double Parameter(IfcVector3 point, IfcVector3 start, IfcVector3 direction, double lengthSquared)
    {
        if (!(lengthSquared > 0)) return 0;
        double t = IfcVector3.Dot(point - start, direction) / lengthSquared;
        return double.IsNaN(t) ? 0 : Math.Clamp(t, 0, 1);
    }

    /// <summary>
    /// True when both meshes have the same triangles: the same vertex and index counts, the same indices in the same
    /// order, and each vertex within <paramref name="tolerance"/> of the vertex with the same number in the other mesh.
    /// </summary>
    private static bool AreDuplicates(IfcMesh meshA, IfcMesh meshB, double tolerance)
    {
        if (meshA.Vertices.Count != meshB.Vertices.Count || meshA.Indices.Count != meshB.Indices.Count) return false;

        for (int i = 0; i < meshA.Indices.Count; i++)
        {
            if (meshA.Indices[i] != meshB.Indices[i]) return false;
        }

        if (double.IsPositiveInfinity(tolerance))
            return meshA.Vertices.All(IsFinite) && meshB.Vertices.All(IsFinite);

        for (int i = 0; i < meshA.Vertices.Count; i++)
        {
            if (!(tolerance >= 0) || RobustGeometry.CompareDistance(meshA.Vertices[i], meshB.Vertices[i], tolerance) > 0) return false;
        }

        return true;
    }

    private static IfcBoundingBox TriangleBox(IfcVector3 a, IfcVector3 b, IfcVector3 c) => new(
        new IfcVector3(Math.Min(a.X, Math.Min(b.X, c.X)), Math.Min(a.Y, Math.Min(b.Y, c.Y)), Math.Min(a.Z, Math.Min(b.Z, c.Z))),
        new IfcVector3(Math.Max(a.X, Math.Max(b.X, c.X)), Math.Max(a.Y, Math.Max(b.Y, c.Y)), Math.Max(a.Z, Math.Max(b.Z, c.Z))));

    /// <summary>The distance between two boxes, zero when they overlap; no point of one is closer to the other.</summary>
    private static double BoxGap(IfcBoundingBox a, IfcBoundingBox b)
    {
        double dx = Math.Max(0, Math.Max(a.Min.X - b.Max.X, b.Min.X - a.Max.X));
        double dy = Math.Max(0, Math.Max(a.Min.Y - b.Max.Y, b.Min.Y - a.Max.Y));
        double dz = Math.Max(0, Math.Max(a.Min.Z - b.Max.Z, b.Min.Z - a.Max.Z));
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private static IfcVector3 Center(IfcBoundingBox box) => (box.Min + box.Max) * 0.5;

    /// <summary>
    /// Builds an AABB tree over the bounding boxes of <paramref name="elements"/> that are not empty; the
    /// ids are positions in <paramref name="elements"/>. <see cref="AabbTree.Query"/> applies the closed
    /// overlap test <c>a.Min - tol &lt;= b.Max &amp;&amp; a.Max + tol &gt;= b.Min</c> on every axis.
    /// </summary>
    private static AabbTree BuildBoxTree(List<(IfcElement Element, IfcMesh Mesh)> elements)
    {
        var ids = new List<int>(elements.Count);
        var boxes = new List<IfcBoundingBox>(elements.Count);
        for (int k = 0; k < elements.Count; k++)
        {
            var box = elements[k].Mesh.BoundingBox;
            if (box.IsEmpty) continue;
            ids.Add(k);
            boxes.Add(box);
        }
        return AabbTree.Build(CollectionsMarshal.AsSpan(ids), CollectionsMarshal.AsSpan(boxes));
    }

    private static List<(IfcElement Element, IfcMesh Mesh)> GetParticipatingElements(IfcModel model, string? selector)
    {
        var elements = !string.IsNullOrEmpty(selector)
            ? model.Select(selector)
            : model.AllElements;

        var list = new List<(IfcElement, IfcMesh)>();
        foreach (var elem in elements)
        {
            var mesh = elem.GetEffectiveMesh();
            if (mesh is not null && mesh.Vertices.Count >= 3 && mesh.Indices.Count >= 3)
            {
                list.Add((elem, mesh));
            }
        }
        return list;
    }

    private static Dictionary<IfcElement, IfcBuildingStorey> BuildStoreyMap(IfcModel model)
    {
        var map = new Dictionary<IfcElement, IfcBuildingStorey>(ReferenceEqualityComparer.Instance);
        foreach (var storey in model.Storeys)
        {
            foreach (var elem in storey.Elements)
            {
                map[elem] = storey;
            }
        }
        return map;
    }

    /// <summary>
    /// Checks for triangle-level geometric intersection between two meshes.
    /// </summary>
    public static bool CheckMeshIntersection(IfcMesh meshA, IfcMesh meshB, out IfcVector3 clashPoint, out double distance)
    {
        // The result is the first triangle pair (i, j), in A-major order, for which TrianglesIntersect is true;
        // small pairs are compared directly, and an index of B only skips pairs that cannot intersect.
        return MeshTriangleIndex.CheckMeshIntersection(meshA, meshB, null, out clashPoint, out distance);
    }

    /// <summary>
    /// Same as <see cref="CheckMeshIntersection(IfcMesh, IfcMesh, out IfcVector3, out double)"/>, but takes the
    /// triangle index of <paramref name="meshB"/> from <paramref name="cache"/>, so a mesh is indexed once.
    /// </summary>
    internal static bool CheckMeshIntersection(IfcMesh meshA, IfcMesh meshB, MeshTriangleIndexCache cache, out IfcVector3 clashPoint, out double distance)
    {
        return MeshTriangleIndex.CheckMeshIntersection(meshA, meshB, cache, out clashPoint, out distance);
    }

    /// <summary>
    /// Pure managed Möller 3D triangle-to-triangle intersection test.
    /// </summary>
    public static bool TrianglesIntersect(
        IfcVector3 v0, IfcVector3 v1, IfcVector3 v2,
        IfcVector3 u0, IfcVector3 u1, IfcVector3 u2,
        out IfcVector3 intersectionPoint)
    {
        intersectionPoint = IfcVector3.Zero;

        // Plane equation of triangle 1: N1 . X + d1 = 0
        var e1 = v1 - v0;
        var e2 = v2 - v0;
        var n1 = IfcVector3.Cross(e1, e2);
        double d1 = -IfcVector3.Dot(n1, v0);

        // Signed distances of vertices of triangle 2 to plane 1
        double du0 = IfcVector3.Dot(n1, u0) + d1;
        double du1 = IfcVector3.Dot(n1, u1) + d1;
        double du2 = IfcVector3.Dot(n1, u2) + d1;

        if (Math.Abs(du0) < 1e-7) du0 = 0.0;
        if (Math.Abs(du1) < 1e-7) du1 = 0.0;
        if (Math.Abs(du2) < 1e-7) du2 = 0.0;

        double du0du1 = du0 * du1;
        double du0du2 = du0 * du2;

        if (du0du1 > 0.0 && du0du2 > 0.0)
        {
            // All vertices of triangle 2 are on the same side of plane 1
            return false;
        }

        // Plane equation of triangle 2: N2 . X + d2 = 0
        var f1 = u1 - u0;
        var f2 = u2 - u0;
        var n2 = IfcVector3.Cross(f1, f2);
        double d2 = -IfcVector3.Dot(n2, u0);

        // Signed distances of vertices of triangle 1 to plane 2
        double dv0 = IfcVector3.Dot(n2, v0) + d2;
        double dv1 = IfcVector3.Dot(n2, v1) + d2;
        double dv2 = IfcVector3.Dot(n2, v2) + d2;

        if (Math.Abs(dv0) < 1e-7) dv0 = 0.0;
        if (Math.Abs(dv1) < 1e-7) dv1 = 0.0;
        if (Math.Abs(dv2) < 1e-7) dv2 = 0.0;

        double dv0dv1 = dv0 * dv1;
        double dv0dv2 = dv0 * dv2;

        if (dv0dv1 > 0.0 && dv0dv2 > 0.0)
        {
            // All vertices of triangle 1 are on the same side of plane 2
            return false;
        }

        // Line of intersection L = D * t + O where D = N1 x N2
        var d = IfcVector3.Cross(n1, n2);
        double lenD = d.Length;
        if (lenD < 1e-9)
        {
            // Triangles are coplanar
            return false;
        }

        // Compute intervals on line of intersection
        if (!ComputeIntersectionInterval(v0, v1, v2, dv0, dv1, dv2, dv0dv1, dv0dv2, d, out double t1Min, out double t1Max) ||
            !ComputeIntersectionInterval(u0, u1, u2, du0, du1, du2, du0du1, du0du2, d, out double t2Min, out double t2Max))
        {
            return false;
        }

        if (t1Min > t1Max) (t1Min, t1Max) = (t1Max, t1Min);
        if (t2Min > t2Max) (t2Min, t2Max) = (t2Max, t2Min);

        if (t1Max < t2Min || t2Max < t1Min)
        {
            return false;
        }

        double overlapStart = Math.Max(t1Min, t2Min);
        double overlapEnd = Math.Min(t1Max, t2Max);
        double midT = (overlapStart + overlapEnd) * 0.5;

        // Approximate point on line of intersection
        var triCenter1 = (v0 + v1 + v2) * (1.0 / 3.0);
        var triCenter2 = (u0 + u1 + u2) * (1.0 / 3.0);
        intersectionPoint = (triCenter1 + triCenter2) * 0.5;
        return true;
    }

    private static bool ComputeIntersectionInterval(
        IfcVector3 v0, IfcVector3 v1, IfcVector3 v2,
        double vv0, double vv1, double vv2,
        double vv0vv1, double vv0vv2,
        IfcVector3 d,
        out double tMin, out double tMax)
    {
        tMin = 0; tMax = 0;

        double proj0 = IfcVector3.Dot(d, v0);
        double proj1 = IfcVector3.Dot(d, v1);
        double proj2 = IfcVector3.Dot(d, v2);

        if (vv0vv1 > 0.0)
        {
            // v0 and v1 are on the same side, v2 is on the opposite side
            tMin = proj0 + (proj2 - proj0) * (vv0 / (vv0 - vv2));
            tMax = proj1 + (proj2 - proj1) * (vv1 / (vv1 - vv2));
            return true;
        }
        else if (vv0vv2 > 0.0)
        {
            // v0 and v2 are on the same side, v1 is on the opposite side
            tMin = proj0 + (proj1 - proj0) * (vv0 / (vv0 - vv1));
            tMax = proj2 + (proj1 - proj2) * (vv2 / (vv2 - vv1));
            return true;
        }
        else if (vv1 * vv2 > 0.0 || vv0 != 0.0)
        {
            // v1 and v2 are on the same side, v0 is on the opposite side
            tMin = proj1 + (proj0 - proj1) * (vv1 / (vv1 - vv0));
            tMax = proj2 + (proj0 - proj2) * (vv2 / (vv2 - vv0));
            return true;
        }
        else
        {
            return false;
        }
    }
}
