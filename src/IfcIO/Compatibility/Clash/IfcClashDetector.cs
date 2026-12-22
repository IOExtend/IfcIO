using System.Diagnostics;
using System.Runtime.InteropServices;
using IfcIO.Geometry;
using IfcIO.Model;
using static IfcIO.Clash.ClearancePredicates;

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
                return gap <= tolerance ? Result(midpoint, gap) : null;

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

            // Only triangles whose boxes are within the best gap so far, and the limit, can improve it.
            candidates.Clear();
            treeB.Query(boxA, Math.Min(best, limit), candidates);
            candidates.Sort();
            foreach (int j in candidates)
            {
                if (BoxGap(boxA, boxesB[j]) > Math.Min(best, limit)) continue;

                var (point, distance) = TriangleGap(a0, a1, a2,
                    vertsB[idxB[j * 3]], vertsB[idxB[j * 3 + 1]], vertsB[idxB[j * 3 + 2]]);
                if (distance < best)
                {
                    best = distance;
                    midpoint = point;
                    if (best == 0) return (midpoint, best);
                }
            }
        }

        return (midpoint, best);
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
    /// is zero and the point lies on both.
    /// </summary>
    internal static (IfcVector3 Midpoint, double Distance) TriangleGap(
        IfcVector3 a0, IfcVector3 a1, IfcVector3 a2,
        IfcVector3 b0, IfcVector3 b1, IfcVector3 b2)
    {
        if (!IsFinite(a0) || !IsFinite(a1) || !IsFinite(a2) || !IsFinite(b0) || !IsFinite(b1) || !IsFinite(b2))
            return (default, double.PositiveInfinity);

        // Use the original coordinates in the predicates. Translating every vertex by a common anchor can
        // round away the gap before the test. Only the final witness is formed from rounded closest points.
        if (EdgeThroughTriangle(a0, a1, a2, b0, b1, b2, out var hit, out bool coplanarWithB)
            || EdgeThroughTriangle(b0, b1, b2, a0, a1, a2, out hit, out bool coplanarWithA)
            || (coplanarWithA && CoplanarOverlap(a0, a1, a2, b0, b1, b2, out hit))
            || (coplanarWithB && CoplanarOverlap(b0, b1, b2, a0, a1, a2, out hit)))
        {
            return (hit, 0.0);
        }

        ReadOnlySpan<IfcVector3> first = [a0, a1, a2];
        ReadOnlySpan<IfcVector3> second = [b0, b1, b2];
        double shortest = double.PositiveInfinity;
        var midpoint = IfcVector3.Zero;

        // Otherwise the minimum is a vertex-to-face or an edge-to-edge distance. The edge pairs also
        // cover a vertex whose orthogonal projection is outside the other triangle, and degenerate faces.
        for (int i = 0; i < 3; i++)
        {
            Consider(VertexFaceGap(first[i], b0, b1, b2));
            Consider(VertexFaceGap(second[i], a0, a1, a2));
        }
        for (int i = 0; i < 3; i++)
        {
            for (int j = 0; j < 3; j++)
            {
                Consider(SegmentGap(first[i], first[(i + 1) % 3], second[j], second[(j + 1) % 3]));
            }
        }

        return (midpoint, shortest);

        void Consider((IfcVector3 Midpoint, double Distance) candidate)
        {
            if (!(candidate.Distance < shortest)) return;
            (midpoint, shortest) = candidate;
        }

        static bool IsFinite(IfcVector3 p) => double.IsFinite(p.X) && double.IsFinite(p.Y) && double.IsFinite(p.Z);
    }

    private static (IfcVector3 Midpoint, double Distance) VertexFaceGap(IfcVector3 p, IfcVector3 a, IfcVector3 b, IfcVector3 c)
    {
        Delta ab = new(a, b), ac = new(a, c), ap = new(a, p);
        var normal = Cross(ab, ac);
        double length = normal.Length;
        // Dotting the edge cross products with the face normal tests the orthogonal projection
        // without constructing (and rounding) that projection in world coordinates.
        if (!(length > 0)
            || CrossDot(ab, ac, normal, ab, ap) < 0
            || CrossDot(ab, ac, normal, new(b, c), new(b, p)) < 0
            || CrossDot(ab, ac, normal, new(c, a), new(c, p)) < 0)
            return (default, double.PositiveInfinity);

        double signedDistance = Triple(ab, ac, ap) / length;
        var midpoint = p - (normal * (1.0 / length)) * (signedDistance * 0.5);
        return (midpoint, Math.Abs(signedDistance));
    }

    /// <summary>True when an edge of the first triangle crosses or touches the second triangle out of its plane.</summary>
    private static bool EdgeThroughTriangle(IfcVector3 p0, IfcVector3 p1, IfcVector3 p2,
        IfcVector3 t0, IfcVector3 t1, IfcVector3 t2, out IfcVector3 hit, out bool coplanar)
    {
        double d0 = Orient(t0, t1, t2, p0), d1 = Orient(t0, t1, t2, p1), d2 = Orient(t0, t1, t2, p2);
        coplanar = d0 == 0 && d1 == 0 && d2 == 0;
        return SegmentThroughTriangle(p0, p1, d0, d1, t0, t1, t2, out hit)
            || SegmentThroughTriangle(p1, p2, d1, d2, t0, t1, t2, out hit)
            || SegmentThroughTriangle(p2, p0, d2, d0, t0, t1, t2, out hit);
    }

    /// <summary>
    /// True when the segment from <paramref name="p"/> to <paramref name="q"/> crosses or touches the triangle, which it
    /// does when its ends are not on the same side of the triangle's plane and its line passes the three edges on the
    /// same side. A segment in the plane is left to the distance test. The point is on the segment and in the triangle.
    /// </summary>
    private static bool SegmentThroughTriangle(IfcVector3 p, IfcVector3 q, double dp, double dq,
        IfcVector3 a, IfcVector3 b, IfcVector3 c, out IfcVector3 hit)
    {
        hit = default;
        if ((dp > 0 && dq > 0) || (dp < 0 && dq < 0) || dp == dq) return false;

        double s1 = Orient(p, q, a, b);
        double s2 = Orient(p, q, b, c);
        double s3 = Orient(p, q, c, a);
        if (!((s1 >= 0 && s2 >= 0 && s3 >= 0) || (s1 <= 0 && s2 <= 0 && s3 <= 0))) return false;

        hit = CrossingPoint(p, q, dp, dq);
        return true;
    }

    /// <summary>
    /// Tests already coplanar triangles for a vertex of one inside the other, or for crossing edges. The first
    /// triangle must have area. Drop the coordinate of the largest normal component.
    /// </summary>
    private static bool CoplanarOverlap(IfcVector3 a0, IfcVector3 a1, IfcVector3 a2,
        IfcVector3 b0, IfcVector3 b1, IfcVector3 b2, out IfcVector3 hit)
    {
        hit = default;
        var normal = Cross(new(a0, a1), new(a0, a2));
        if (normal == IfcVector3.Zero) return false;

        double nx = Math.Abs(normal.X), ny = Math.Abs(normal.Y), nz = Math.Abs(normal.Z);
        int drop = nx >= ny && nx >= nz ? 0 : ny >= nz ? 1 : 2;
        ReadOnlySpan<IfcVector3> a = [a0, a1, a2];
        ReadOnlySpan<IfcVector3> b = [b0, b1, b2];

        // A triangle with no area in the plane contains nothing; its edges still take part below.
        bool bHasArea = Orient2D(b0, b1, b2, drop) != 0;
        for (int i = 0; i < 3; i++)
        {
            if (InTriangle2D(b[i], a0, a1, a2, drop)) { hit = b[i]; return true; }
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
                double o1 = Orient2D(p, q, c, drop), o2 = Orient2D(p, q, d, drop);
                double o3 = Orient2D(c, d, p, drop), o4 = Orient2D(c, d, q, drop);
                // Collinear overlapping edges put a vertex of one triangle on the other, which the loop above found.
                if (Math.Sign(o1) * Math.Sign(o2) > 0 || Math.Sign(o3) * Math.Sign(o4) > 0 || o3 == o4) continue;
                hit = CrossingPoint(p, q, o3, o4);
                return true;
            }
        }

        return false;
    }

    private static bool InTriangle2D(IfcVector3 point, IfcVector3 a, IfcVector3 b, IfcVector3 c, int drop)
    {
        double s1 = Orient2D(a, b, point, drop), s2 = Orient2D(b, c, point, drop), s3 = Orient2D(c, a, point, drop);
        return (s1 >= 0 && s2 >= 0 && s3 >= 0) || (s1 <= 0 && s2 <= 0 && s3 <= 0);
    }

    /// <summary>Twice the signed area of the triangle p, q, r projected along the axis <paramref name="drop"/>.</summary>
    private static double Orient2D(IfcVector3 p, IfcVector3 q, IfcVector3 r, int drop) => Minor(new(p, q), new(p, r), drop);

    /// <summary>
    /// Closest points of two segments. The interior solution of the two lines counts when it lies on both segments; it
    /// is computed from cross products, which keep it for nearly parallel segments. Each end against the other segment
    /// covers the rest, parallel and degenerate segments included.
    /// </summary>
    private static (IfcVector3 Midpoint, double Distance) SegmentGap(IfcVector3 p1, IfcVector3 q1, IfcVector3 p2, IfcVector3 q2)
    {
        Delta d1 = new(p1, q1), d2 = new(p2, q2), r = new(p1, p2);

        var best = VertexSegmentGap(p1, p2, q2, d2);
        Consider(VertexSegmentGap(q1, p2, q2, d2));
        Consider(VertexSegmentGap(p2, p1, q1, d1));
        Consider(VertexSegmentGap(q2, p1, q1, d1));

        var normal = Cross(d1, d2);
        double lengthSquared = IfcVector3.Dot(normal, normal);
        if (lengthSquared > 0
            && InteriorPoint(p1, q1, p2, d1, d2, normal, lengthSquared, out var one)
            && InteriorPoint(p2, q2, p1, d2, d1, normal * -1, lengthSquared, out var two))
        {
            double distance = Math.Abs(Triple(d1, d2, r)) / Math.Sqrt(lengthSquared);
            Consider((Midpoint(one, two), distance));
        }

        return best;

        void Consider((IfcVector3 Midpoint, double Distance) candidate)
        {
            if (candidate.Distance < best.Distance) best = candidate;
        }

        static bool InteriorPoint(IfcVector3 p, IfcVector3 q, IfcVector3 other, Delta edge, Delta otherEdge,
            IfcVector3 normal, double lengthSquared, out IfcVector3 point)
        {
            point = default;
            // Test the parameter from each end independently: subtracting a rounded parameter from 1
            // could admit a closest point outside the segment or discard a small offset from the end.
            double fromStart = CrossDot(edge, otherEdge, normal, new(p, other), otherEdge);
            if (!(fromStart > 0)) return false;
            double fromEnd = CrossDot(edge, otherEdge, normal, new(other, q), otherEdge);
            if (!(fromEnd > 0)) return false;
            point = fromStart <= fromEnd ? p + edge.Value * (fromStart / lengthSquared)
                                        : q - edge.Value * (fromEnd / lengthSquared);
            return true;
        }
    }

    private static (IfcVector3 Midpoint, double Distance) VertexSegmentGap(IfcVector3 p, IfcVector3 a, IfcVector3 b, Delta ab)
    {
        Delta ap = new(a, p);
        double fromStart = Dot(ap, ab);
        if (!(fromStart > 0)) return (Midpoint(p, a), ap.Value.Length);
        Delta pb = new(p, b);
        double fromEnd = Dot(pb, ab);
        if (!(fromEnd > 0)) return (Midpoint(p, b), pb.Value.Length);
        double lengthSquared = IfcVector3.Dot(ab.Value, ab.Value);
        var closest = fromStart <= fromEnd ? a + ab.Value * (fromStart / lengthSquared)
                                          : b - ab.Value * (fromEnd / lengthSquared);
        return (Midpoint(p, closest), Cross(ab, ap).Length / Math.Sqrt(lengthSquared));
    }

    private static IfcVector3 CrossingPoint(IfcVector3 a, IfcVector3 b, double da, double db) =>
        Math.Abs(da) <= Math.Abs(db) ? a + (b - a) * (da / (da - db)) : b + (a - b) * (db / (db - da));

    private static IfcVector3 Midpoint(IfcVector3 a, IfcVector3 b) => a * 0.5 + b * 0.5;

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

        for (int i = 0; i < meshA.Vertices.Count; i++)
        {
            if (!((meshA.Vertices[i] - meshB.Vertices[i]).Length <= tolerance)) return false;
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
