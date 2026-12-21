using System.Diagnostics;
using System.Runtime.InteropServices;
using IfcIO.Geometry;
using IfcIO.Measure;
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
                if (TestPair(elemA, meshA, elemB, meshB, options.ClashType, tol, meshIndexCache) is { } clash)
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
                if (TestPair(elemA, meshA, elemB, meshB, options.ClashType, tol, meshIndexCache) is { } clash)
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
        IfcClashType type, double tolerance, MeshTriangleIndexCache cache)
    {
        switch (type)
        {
            case IfcClashType.Clearance:
                // Touching or intersecting surfaces are within any clearance; they report a gap of zero.
                if (CheckMeshIntersection(meshA, meshB, cache, out var contact, out _))
                {
                    return Result(contact, 0.0);
                }
                var (midpoint, gap) = MinimumGap(meshA, meshB, tolerance);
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
    /// gaps up to <paramref name="limit"/>. When there is none, the distance is positive infinity.
    /// </summary>
    private static (IfcVector3 Midpoint, double Distance) MinimumGap(IfcMesh meshA, IfcMesh meshB, double limit)
    {
        var vertsA = meshA.Vertices;
        var idxA = meshA.Indices;
        var vertsB = meshB.Vertices;
        var idxB = meshB.Indices;
        int triCountA = idxA.Count / 3;
        int triCountB = idxB.Count / 3;

        var boxesB = new IfcBoundingBox[triCountB];
        for (int j = 0; j < triCountB; j++)
        {
            boxesB[j] = TriangleBox(vertsB[idxB[j * 3]], vertsB[idxB[j * 3 + 1]], vertsB[idxB[j * 3 + 2]]);
        }

        double best = double.PositiveInfinity;
        var midpoint = IfcVector3.Zero;
        for (int i = 0; i < triCountA; i++)
        {
            var a0 = vertsA[idxA[i * 3]];
            var a1 = vertsA[idxA[i * 3 + 1]];
            var a2 = vertsA[idxA[i * 3 + 2]];
            var boxA = TriangleBox(a0, a1, a2);

            for (int j = 0; j < triCountB; j++)
            {
                // A pair whose boxes are farther apart than the best gap so far, or the limit, cannot improve it.
                if (BoxGap(boxA, boxesB[j]) > Math.Min(best, limit)) continue;

                var (point, distance) = TriangleGap(a0, a1, a2,
                    vertsB[idxB[j * 3]], vertsB[idxB[j * 3 + 1]], vertsB[idxB[j * 3 + 2]]);
                if (distance < best)
                {
                    best = distance;
                    midpoint = point;
                }
            }
        }

        return (midpoint, best);
    }

    /// <summary>The shortest distance between two triangles that do not intersect, and the midpoint of that gap.</summary>
    private static (IfcVector3 Midpoint, double Distance) TriangleGap(
        IfcVector3 a0, IfcVector3 a1, IfcVector3 a2,
        IfcVector3 b0, IfcVector3 b1, IfcVector3 b2)
    {
        ReadOnlySpan<IfcVector3> first = [a0, a1, a2];
        ReadOnlySpan<IfcVector3> second = [b0, b1, b2];
        double shortest = double.PositiveInfinity;
        var midpoint = IfcVector3.Zero;

        // For disjoint triangles the minimum lies between a vertex and the other face, or between two edges.
        for (int i = 0; i < 3; i++)
        {
            Consider(first[i], IfcMeasureEngine.ClosestPointOnTriangle(first[i], b0, b1, b2));
            Consider(IfcMeasureEngine.ClosestPointOnTriangle(second[i], a0, a1, a2), second[i]);
            for (int j = 0; j < 3; j++)
            {
                var (one, two) = ClosestOnSegments(first[i], first[(i + 1) % 3], second[j], second[(j + 1) % 3]);
                Consider(one, two);
            }
        }

        return (midpoint, shortest);

        void Consider(IfcVector3 one, IfcVector3 two)
        {
            double distance = (one - two).Length;
            // A degenerate triangle can give a point that is not a number; it is skipped, and its edges still count.
            if (!(distance < shortest)) return;
            shortest = distance;
            midpoint = (one + two) * 0.5;
        }
    }

    /// <summary>Closest points of two segments (Ericson, Real-Time Collision Detection, 5.1.9), degenerate ones included.</summary>
    private static (IfcVector3 First, IfcVector3 Second) ClosestOnSegments(IfcVector3 p1, IfcVector3 q1, IfcVector3 p2, IfcVector3 q2)
    {
        var d1 = q1 - p1;
        var d2 = q2 - p2;
        var r = p1 - p2;
        double a = IfcVector3.Dot(d1, d1);
        double e = IfcVector3.Dot(d2, d2);
        double f = IfcVector3.Dot(d2, r);
        double s, t;

        if (a == 0 && e == 0) return (p1, p2);
        if (a == 0)
        {
            s = 0;
            t = Math.Clamp(f / e, 0, 1);
        }
        else
        {
            double c = IfcVector3.Dot(d1, r);
            if (e == 0)
            {
                t = 0;
                s = Math.Clamp(-c / a, 0, 1);
            }
            else
            {
                double b = IfcVector3.Dot(d1, d2);
                double denominator = a * e - b * b;
                s = denominator > 0 ? Math.Clamp((b * f - c * e) / denominator, 0, 1) : 0;
                t = (b * s + f) / e;
                if (t < 0)
                {
                    t = 0;
                    s = Math.Clamp(-c / a, 0, 1);
                }
                else if (t > 1)
                {
                    t = 1;
                    s = Math.Clamp((b - c) / a, 0, 1);
                }
            }
        }

        return (p1 + d1 * s, p2 + d2 * t);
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

        for (int i = 0; i < meshA.Vertices.Count; i++)
        {
            if ((meshA.Vertices[i] - meshB.Vertices[i]).Length > tolerance) return false;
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
