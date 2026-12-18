using System.Buffers;
using IfcIO.Geometry;

namespace IfcIO.Clash;

/// <summary>
/// A per-mesh triangle index used by the clash narrow phase. It finds the same first intersecting
/// triangle pair as comparing every triangle of one mesh with every triangle of the other.
/// </summary>
/// <remarks>
/// <para>
/// Each triangle t of the indexed mesh is stored with its box inflated by
/// <c>r_t = 101 * |n_t| + 1e-6</c>, where <c>n_t</c> is the unnormalised normal that
/// <see cref="IfcClashDetector.TrianglesIntersect"/> computes. When that test returns true, the
/// direction of the intersection line has length at least 1e-9, so every point it uses lies within
/// <c>100 * |n|</c> of that line (the plane distances are snapped below 1e-7). Two triangles that
/// intersect therefore always have overlapping inflated boxes, and pruning by box never drops a
/// positive pair. Inflated boxes are rounded outwards.
/// </para>
/// <para>
/// Pairs with <c>|n_i| * |n_j| &lt; 0.5e-9</c> are skipped, because the intersection-line direction is
/// then shorter than 1e-9 and the exact test returns false. Triangles with a non-finite vertex or
/// normal, and triangles whose normal is too small to compute its length reliably, are always
/// tested, because the exact test can return true for them regardless of position. Triangles whose
/// normal is exactly zero are never tested against finite triangles, because the exact test returns
/// false for them.
/// </para>
/// <para>
/// The margin grows with the triangle area, so on meshes whose triangles are more than a few
/// centimetres wide every box covers most of the mesh and a tree cannot prune. Such meshes get no
/// tree, and every pair is tested in order, as are the triangles of A whose query box covers the
/// whole tree. Wherever the index does not prune, it runs the all-pairs loop itself.
/// </para>
/// </remarks>
internal sealed class MeshTriangleIndex
{
    // Below this normal length the squared components may be subnormal, so |n| is not reliable
    // enough for the margin and degenerate-pair arguments; such triangles are always tested.
    private const double MinReliableNormalLength = 1e-140;

    private const double MarginFactor = 101.0;
    private const double MarginOffset = 1e-6;
    private const double DegenerateProductLimit = 0.5e-9;

    /// <summary>
    /// Mesh pairs with fewer triangle pairs than this are compared directly, without an index of B:
    /// building one costs more than the triangle tests it could save.
    /// </summary>
    internal const long MinIndexedPairs = 4096;

    /// <summary>
    /// A mesh A with fewer triangles than this is compared directly with mesh B, because an index of B
    /// is paid for by the triangles of A that query it.
    /// </summary>
    internal const int MinIndexedTrianglesA = 8;

    /// <summary>
    /// No tree is built when the mean coverage of the inflated triangle boxes (see <see cref="Build"/>)
    /// reaches this value, because a query would return most of the mesh.
    /// </summary>
    internal const double MaxPrunableCoverage = 0.05;

    // A query that returns at least 1/SortLimitDivisor of the triangles visits them in order through a
    // mark per triangle instead of sorting them.
    private const int SortLimitDivisor = 16;

    // Three vertices per triangle, copied from the mesh in triangle order.
    private readonly IfcVector3[] _vertices;

    // Null when the inflated boxes cover so much of the mesh that a tree could not prune.
    private readonly AabbTree? _tree;

    // The union of the stored inflated boxes: a query box that contains it matches every stored box.
    private readonly IfcBoundingBox _treeBounds;
    private readonly int[] _alwaysCandidates;
    private readonly double _maxFiniteNormalLength;
    private readonly int _indexedTriangleCount;

    private MeshTriangleIndex(IfcVector3[] vertices, AabbTree? tree, IfcBoundingBox treeBounds, int[] alwaysCandidates,
        double maxFiniteNormalLength, int indexedTriangleCount)
    {
        _vertices = vertices;
        _tree = tree;
        _treeBounds = treeBounds;
        _alwaysCandidates = alwaysCandidates;
        _maxFiniteNormalLength = maxFiniteNormalLength;
        _indexedTriangleCount = indexedTriangleCount;
    }

    /// <summary>The number of triangles in the indexed mesh (<c>Indices.Count / 3</c>).</summary>
    public int TriangleCount => _vertices.Length / 3;

    /// <summary>The ids of the triangles that are tested against every finite triangle, in ascending order.</summary>
    internal ReadOnlySpan<int> AlwaysCandidates => _alwaysCandidates;

    /// <summary>
    /// The number of triangles with a finite, reliably measured, non-zero normal: the triangles the box
    /// tree holds when <see cref="CanPrune"/> is true.
    /// </summary>
    internal int IndexedTriangleCount => _indexedTriangleCount;

    /// <summary>
    /// True when a box tree was built. When false, <see cref="FindFirstIntersection"/> tests every
    /// triangle pair in order.
    /// </summary>
    internal bool CanPrune => _tree is not null;

    /// <summary>
    /// True when <see cref="CheckMeshIntersection"/> uses an index of mesh B for a mesh A with
    /// <paramref name="triangleCountA"/> triangles and a mesh B with <paramref name="triangleCountB"/>
    /// triangles, and false when it compares every triangle pair of the meshes directly.
    /// </summary>
    internal static bool UsesIndex(int triangleCountA, int triangleCountB) =>
        triangleCountA >= MinIndexedTrianglesA && (long)triangleCountA * triangleCountB >= MinIndexedPairs;

    /// <summary>
    /// Finds the lexicographically first intersecting triangle pair (i, j) of <paramref name="meshA"/> and
    /// <paramref name="meshB"/> exactly as the all-pairs loop does. Small pairs (see <see cref="UsesIndex"/>)
    /// are compared directly; otherwise the index of B is taken from <paramref name="cache"/>, or built for
    /// this call when it is null. Nothing of B is read when A has no triangles.
    /// </summary>
    public static bool CheckMeshIntersection(IfcMesh meshA, IfcMesh meshB, MeshTriangleIndexCache? cache,
        out IfcVector3 clashPoint, out double distance)
    {
        int triCountA = meshA.Indices.Count / 3;
        if (triCountA == 0)
        {
            clashPoint = IfcVector3.Zero;
            distance = 0.0;
            return false;
        }

        if (!UsesIndex(triCountA, meshB.Indices.Count / 3))
        {
            return AllPairs(meshA, meshB, out clashPoint, out distance);
        }

        var index = cache is null ? Build(meshB) : cache.Get(meshB);
        return index.FindFirstIntersection(meshA, out clashPoint, out distance);
    }

    /// <summary>Builds the index over the triangles of <paramref name="mesh"/>.</summary>
    /// <remarks>
    /// The box tree is built only if it can prune. The coverage of a stored triangle is the product over the
    /// three axes of min(1, size of its inflated box / size of the mesh), an estimate of the share of the mesh
    /// that a small query box overlapping it returns. When the mean coverage is at least
    /// <see cref="MaxPrunableCoverage"/>, or not a number, no tree is built. The result of
    /// <see cref="FindFirstIntersection"/> does not depend on this choice.
    /// </remarks>
    public static MeshTriangleIndex Build(IfcMesh mesh) => Build(mesh, buildTree: null);

    /// <summary>
    /// Builds the index; <paramref name="buildTree"/> true or false overrides the coverage estimate (for tests),
    /// null applies it. A mesh without stored triangles never gets a tree.
    /// </summary>
    internal static MeshTriangleIndex Build(IfcMesh mesh, bool? buildTree)
    {
        ArgumentNullException.ThrowIfNull(mesh);

        var verts = mesh.Vertices;
        var idx = mesh.Indices;
        int triCount = idx.Count / 3;

        var vertices = new IfcVector3[triCount * 3];
        var always = new List<int>();
        double maxN = 0.0;
        int indexed = 0;
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;

        // The normal length of each stored triangle, and -1 for the others.
        var normals = ArrayPool<double>.Shared.Rent(triCount);
        try
        {
            for (int t = 0; t < triCount; t++)
            {
                var p0 = verts[idx[t * 3]];
                var p1 = verts[idx[t * 3 + 1]];
                var p2 = verts[idx[t * 3 + 2]];
                vertices[t * 3] = p0;
                vertices[t * 3 + 1] = p1;
                vertices[t * 3 + 2] = p2;

                normals[t] = -1.0;
                switch (Classify(p0, p1, p2, out double n))
                {
                    case TriangleKind.Indexed:
                        normals[t] = n;
                        indexed++;
                        if (n > maxN) maxN = n;
                        minX = Math.Min(minX, Math.Min(p0.X, Math.Min(p1.X, p2.X)));
                        minY = Math.Min(minY, Math.Min(p0.Y, Math.Min(p1.Y, p2.Y)));
                        minZ = Math.Min(minZ, Math.Min(p0.Z, Math.Min(p1.Z, p2.Z)));
                        maxX = Math.Max(maxX, Math.Max(p0.X, Math.Max(p1.X, p2.X)));
                        maxY = Math.Max(maxY, Math.Max(p0.Y, Math.Max(p1.Y, p2.Y)));
                        maxZ = Math.Max(maxZ, Math.Max(p0.Z, Math.Max(p1.Z, p2.Z)));
                        break;
                    case TriangleKind.Special:
                        always.Add(t);
                        break;
                }
            }

            var alwaysCandidates = always.ToArray();
            if (indexed == 0 || buildTree == false)
            {
                return new MeshTriangleIndex(vertices, null, default, alwaysCandidates, maxN, indexed);
            }

            if (buildTree is null && !IsPrunable(vertices, normals, triCount, indexed, minX, minY, minZ, maxX, maxY, maxZ))
            {
                return new MeshTriangleIndex(vertices, null, default, alwaysCandidates, maxN, indexed);
            }

            var ids = ArrayPool<int>.Shared.Rent(indexed);
            var boxes = ArrayPool<IfcBoundingBox>.Shared.Rent(indexed);
            try
            {
                double bMinX = double.PositiveInfinity, bMinY = double.PositiveInfinity, bMinZ = double.PositiveInfinity;
                double bMaxX = double.NegativeInfinity, bMaxY = double.NegativeInfinity, bMaxZ = double.NegativeInfinity;
                int k = 0;
                for (int t = 0; t < triCount; t++)
                {
                    double n = normals[t];
                    if (n < 0.0) continue;
                    var box = InflatedBox(vertices[t * 3], vertices[t * 3 + 1], vertices[t * 3 + 2], n);
                    ids[k] = t;
                    boxes[k] = box;
                    k++;
                    bMinX = Math.Min(bMinX, box.Min.X);
                    bMinY = Math.Min(bMinY, box.Min.Y);
                    bMinZ = Math.Min(bMinZ, box.Min.Z);
                    bMaxX = Math.Max(bMaxX, box.Max.X);
                    bMaxY = Math.Max(bMaxY, box.Max.Y);
                    bMaxZ = Math.Max(bMaxZ, box.Max.Z);
                }

                var tree = AabbTree.Build(ids.AsSpan(0, indexed), boxes.AsSpan(0, indexed));
                var bounds = new IfcBoundingBox(new IfcVector3(bMinX, bMinY, bMinZ), new IfcVector3(bMaxX, bMaxY, bMaxZ));
                return new MeshTriangleIndex(vertices, tree, bounds, alwaysCandidates, maxN, indexed);
            }
            finally
            {
                ArrayPool<int>.Shared.Return(ids);
                ArrayPool<IfcBoundingBox>.Shared.Return(boxes);
            }
        }
        finally
        {
            ArrayPool<double>.Shared.Return(normals);
        }
    }

    // True when the mean coverage of the stored triangles is below MaxPrunableCoverage (false for NaN).
    private static bool IsPrunable(IfcVector3[] vertices, double[] normals, int triCount, int indexed,
        double minX, double minY, double minZ, double maxX, double maxY, double maxZ)
    {
        double extentX = maxX - minX, extentY = maxY - minY, extentZ = maxZ - minZ;
        double coverage = 0.0;
        for (int t = 0; t < triCount; t++)
        {
            double n = normals[t];
            if (n < 0.0) continue;
            double twiceMargin = 2.0 * (MarginFactor * n + MarginOffset);
            int o = t * 3;
            coverage +=
                AxisCoverage(vertices[o].X, vertices[o + 1].X, vertices[o + 2].X, twiceMargin, extentX) *
                AxisCoverage(vertices[o].Y, vertices[o + 1].Y, vertices[o + 2].Y, twiceMargin, extentY) *
                AxisCoverage(vertices[o].Z, vertices[o + 1].Z, vertices[o + 2].Z, twiceMargin, extentZ);
        }

        return coverage < MaxPrunableCoverage * indexed;
    }

    // min(1, size of the inflated box / extent of the mesh) on one axis, and 1 when the mesh is flat on it.
    private static double AxisCoverage(double c0, double c1, double c2, double twiceMargin, double extent)
    {
        double size = Math.Max(c0, Math.Max(c1, c2)) - Math.Min(c0, Math.Min(c1, c2)) + twiceMargin;
        return size >= extent ? 1.0 : size / extent;
    }

    /// <summary>
    /// Finds the lexicographically first pair (i, j) of a triangle i of <paramref name="meshA"/> and a
    /// triangle j of this mesh for which <see cref="IfcClashDetector.TrianglesIntersect"/> is true, and
    /// reports the clash point and distance for it exactly as the all-pairs loop does.
    /// </summary>
    public bool FindFirstIntersection(IfcMesh meshA, out IfcVector3 clashPoint, out double distance)
    {
        ArgumentNullException.ThrowIfNull(meshA);

        var vertsA = meshA.Vertices;
        var idxA = meshA.Indices;
        int triCountA = idxA.Count / 3;
        int triCountB = TriangleCount;
        var b = _vertices;
        var tree = _tree;

        if (tree is null)
        {
            // No tree: test every pair in order.
            for (int i = 0; i < triCountA; i++)
            {
                var a = new PlaneTriangle(vertsA[idxA[i * 3]], vertsA[idxA[i * 3 + 1]], vertsA[idxA[i * 3 + 2]]);
                if (TestAll(a, b, triCountB, out clashPoint, out distance)) return true;
            }

            clashPoint = IfcVector3.Zero;
            distance = 0.0;
            return false;
        }

        var bounds = _treeBounds;
        List<int>? candidates = null;
        bool[]? marks = null;

        for (int i = 0; i < triCountA; i++)
        {
            var a = new PlaneTriangle(vertsA[idxA[i * 3]], vertsA[idxA[i * 3 + 1]], vertsA[idxA[i * 3 + 2]]);

            var kind = Classify(a.P0, a.P1, a.P2, out double n);
            if (kind == TriangleKind.Special)
            {
                if (TestAll(a, b, triCountB, out clashPoint, out distance)) return true;
                continue;
            }

            if (kind == TriangleKind.ZeroNormal || n * _maxFiniteNormalLength < DegenerateProductLimit)
            {
                foreach (int j in _alwaysCandidates)
                {
                    if (Test(a, b, j, out clashPoint, out distance)) return true;
                }
                continue;
            }

            var query = InflatedBox(a.P0, a.P1, a.P2, n);
            if (query.Min.X <= bounds.Min.X && query.Min.Y <= bounds.Min.Y && query.Min.Z <= bounds.Min.Z &&
                query.Max.X >= bounds.Max.X && query.Max.Y >= bounds.Max.Y && query.Max.Z >= bounds.Max.Z)
            {
                // The query would return every stored triangle, so test every triangle in order.
                if (TestAll(a, b, triCountB, out clashPoint, out distance)) return true;
                continue;
            }

            candidates ??= new List<int>();
            candidates.Clear();
            tree.Query(query, 0.0, candidates);
            if (candidates.Count == 0 && _alwaysCandidates.Length == 0) continue;

            candidates.AddRange(_alwaysCandidates);
            if (candidates.Count * SortLimitDivisor >= triCountB)
            {
                // Many candidates: mark them and visit the marks in triangle order, which is cheaper than
                // sorting. Every mark is cleared before the next triangle of A.
                marks ??= new bool[triCountB];
                foreach (int j in candidates) marks[j] = true;
                bool found = false;
                clashPoint = IfcVector3.Zero;
                distance = 0.0;
                for (int j = 0; j < triCountB; j++)
                {
                    if (!marks[j]) continue;
                    marks[j] = false;
                    if (!found && Test(a, b, j, out clashPoint, out distance)) found = true;
                }
                if (found) return true;
                continue;
            }

            candidates.Sort();
            foreach (int j in candidates)
            {
                if (Test(a, b, j, out clashPoint, out distance)) return true;
            }
        }

        clashPoint = IfcVector3.Zero;
        distance = 0.0;
        return false;
    }

    // Tests triangle a against triangles 0 .. count - 1 of b, in order.
    private static bool TestAll(in PlaneTriangle a, IfcVector3[] b, int count, out IfcVector3 clashPoint, out double distance)
    {
        for (int j = 0; j < count; j++)
        {
            if (Test(a, b[j * 3], b[j * 3 + 1], b[j * 3 + 2], out clashPoint, out distance)) return true;
        }

        clashPoint = IfcVector3.Zero;
        distance = 0.0;
        return false;
    }

    // The all-pairs loop on the meshes themselves, for mesh pairs too small to index.
    private static bool AllPairs(IfcMesh meshA, IfcMesh meshB, out IfcVector3 clashPoint, out double distance)
    {
        var vertsA = meshA.Vertices;
        var idxA = meshA.Indices;
        var vertsB = meshB.Vertices;
        var idxB = meshB.Indices;
        int triCountA = idxA.Count / 3;
        int triCountB = idxB.Count / 3;

        for (int i = 0; i < triCountA; i++)
        {
            var a = new PlaneTriangle(vertsA[idxA[i * 3]], vertsA[idxA[i * 3 + 1]], vertsA[idxA[i * 3 + 2]]);
            for (int j = 0; j < triCountB; j++)
            {
                if (Test(a, vertsB[idxB[j * 3]], vertsB[idxB[j * 3 + 1]], vertsB[idxB[j * 3 + 2]], out clashPoint, out distance))
                {
                    return true;
                }
            }
        }

        clashPoint = IfcVector3.Zero;
        distance = 0.0;
        return false;
    }

    private static bool Test(in PlaneTriangle a, IfcVector3[] b, int j, out IfcVector3 clashPoint, out double distance) =>
        Test(a, b[j * 3], b[j * 3 + 1], b[j * 3 + 2], out clashPoint, out distance);

    private static bool Test(in PlaneTriangle a, IfcVector3 b0, IfcVector3 b1, IfcVector3 b2, out IfcVector3 clashPoint, out double distance)
    {
        // The first rejection of TrianglesIntersect, with the plane of a computed once per triangle of A: the
        // same expressions in the same order, so it rejects exactly the pairs that TrianglesIntersect rejects
        // there, and every other pair goes through TrianglesIntersect itself.
        double du0 = IfcVector3.Dot(a.Normal, b0) + a.Offset;
        double du1 = IfcVector3.Dot(a.Normal, b1) + a.Offset;
        double du2 = IfcVector3.Dot(a.Normal, b2) + a.Offset;
        if (Math.Abs(du0) < 1e-7) du0 = 0.0;
        if (Math.Abs(du1) < 1e-7) du1 = 0.0;
        if (Math.Abs(du2) < 1e-7) du2 = 0.0;
        if (du0 * du1 > 0.0 && du0 * du2 > 0.0)
        {
            clashPoint = IfcVector3.Zero;
            distance = 0.0;
            return false;
        }

        if (IfcClashDetector.TrianglesIntersect(a.P0, a.P1, a.P2, b0, b1, b2, out var pt))
        {
            clashPoint = pt;
            distance = PenetrationDistance(a.P0, a.P1, a.P2, b0, b1, b2);
            return true;
        }

        clashPoint = IfcVector3.Zero;
        distance = 0.0;
        return false;
    }

    // A triangle of mesh A with the plane N . X + D = 0 that TrianglesIntersect computes for its first argument.
    private readonly struct PlaneTriangle
    {
        public readonly IfcVector3 P0, P1, P2, Normal;
        public readonly double Offset;

        public PlaneTriangle(IfcVector3 p0, IfcVector3 p1, IfcVector3 p2)
        {
            P0 = p0;
            P1 = p1;
            P2 = p2;
            var e1 = p1 - p0;
            var e2 = p2 - p0;
            Normal = IfcVector3.Cross(e1, e2);
            Offset = -IfcVector3.Dot(Normal, p0);
        }
    }

    // Penetration depth approximation, the same expression as the all-pairs loop.
    private static double PenetrationDistance(IfcVector3 a0, IfcVector3 a1, IfcVector3 a2, IfcVector3 b0, IfcVector3 b1, IfcVector3 b2)
    {
        var centerA = (a0 + a1 + a2) * (1.0 / 3.0);
        var centerB = (b0 + b1 + b2) * (1.0 / 3.0);
        return -(centerA - centerB).Length;
    }

    private enum TriangleKind
    {
        // Finite, with a reliable non-zero normal length: stored in the box tree.
        Indexed,

        // Finite with a normal of exactly zero: the exact test is false against any finite triangle.
        ZeroNormal,

        // Non-finite vertex or normal, or a normal too small to measure: always tested.
        Special,
    }

    private static TriangleKind Classify(IfcVector3 p0, IfcVector3 p1, IfcVector3 p2, out double normalLength)
    {
        // The same expression TrianglesIntersect uses for the plane normal.
        var normal = IfcVector3.Cross(p1 - p0, p2 - p0);
        normalLength = normal.Length;

        if (!double.IsFinite(p0.X) || !double.IsFinite(p0.Y) || !double.IsFinite(p0.Z) ||
            !double.IsFinite(p1.X) || !double.IsFinite(p1.Y) || !double.IsFinite(p1.Z) ||
            !double.IsFinite(p2.X) || !double.IsFinite(p2.Y) || !double.IsFinite(p2.Z) ||
            !double.IsFinite(normalLength))
        {
            return TriangleKind.Special;
        }

        if (normal.X == 0.0 && normal.Y == 0.0 && normal.Z == 0.0)
        {
            return TriangleKind.ZeroNormal;
        }

        return normalLength < MinReliableNormalLength ? TriangleKind.Special : TriangleKind.Indexed;
    }

    private static IfcBoundingBox InflatedBox(IfcVector3 p0, IfcVector3 p1, IfcVector3 p2, double normalLength)
    {
        double r = MarginFactor * normalLength + MarginOffset;
        return new IfcBoundingBox(
            new IfcVector3(
                Math.BitDecrement(Math.Min(p0.X, Math.Min(p1.X, p2.X)) - r),
                Math.BitDecrement(Math.Min(p0.Y, Math.Min(p1.Y, p2.Y)) - r),
                Math.BitDecrement(Math.Min(p0.Z, Math.Min(p1.Z, p2.Z)) - r)),
            new IfcVector3(
                Math.BitIncrement(Math.Max(p0.X, Math.Max(p1.X, p2.X)) + r),
                Math.BitIncrement(Math.Max(p0.Y, Math.Max(p1.Y, p2.Y)) + r),
                Math.BitIncrement(Math.Max(p0.Z, Math.Max(p1.Z, p2.Z)) + r)));
    }
}

/// <summary>
/// A least-recently-used cache of <see cref="MeshTriangleIndex"/> instances keyed by mesh reference,
/// so that an element taking part in several candidate pairs is indexed once per detection call.
/// </summary>
/// <remarks>
/// Not thread-safe; use one cache per detection call. The cache keeps at most
/// <see cref="TriangleBudget"/> triangles; a mesh with more triangles than the budget is built and
/// returned but not retained. Eviction only affects speed, never results.
/// </remarks>
internal sealed class MeshTriangleIndexCache
{
    /// <summary>
    /// The default number of triangles kept: about 150 MB for meshes without a tree (72 bytes of vertices per
    /// triangle) and about 250 MB when every mesh has one.
    /// </summary>
    public const int DefaultTriangleBudget = 2_000_000;

    private readonly Dictionary<IfcMesh, LinkedListNode<(IfcMesh Mesh, MeshTriangleIndex Index)>> _map =
        new(ReferenceEqualityComparer.Instance);

    // Most recently used first.
    private readonly LinkedList<(IfcMesh Mesh, MeshTriangleIndex Index)> _lru = new();

    public MeshTriangleIndexCache()
        : this(DefaultTriangleBudget)
    {
    }

    internal MeshTriangleIndexCache(long triangleBudget)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(triangleBudget);
        TriangleBudget = triangleBudget;
    }

    /// <summary>The largest total number of triangles retained.</summary>
    public long TriangleBudget { get; }

    /// <summary>The number of meshes currently retained.</summary>
    internal int Count => _map.Count;

    /// <summary>The total number of triangles currently retained.</summary>
    internal long RetainedTriangles { get; private set; }

    /// <summary>Returns the index for <paramref name="mesh"/>, building it if it is not cached.</summary>
    public MeshTriangleIndex Get(IfcMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);

        if (_map.TryGetValue(mesh, out var node))
        {
            if (!ReferenceEquals(_lru.First, node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
            }
            return node.Value.Index;
        }

        var index = MeshTriangleIndex.Build(mesh);
        long size = index.TriangleCount;
        if (size > TriangleBudget)
        {
            return index;
        }

        while (RetainedTriangles + size > TriangleBudget && _lru.Last is { } last)
        {
            _lru.RemoveLast();
            _map.Remove(last.Value.Mesh);
            RetainedTriangles -= last.Value.Index.TriangleCount;
        }

        _map[mesh] = _lru.AddFirst((mesh, index));
        RetainedTriangles += size;
        return index;
    }
}
