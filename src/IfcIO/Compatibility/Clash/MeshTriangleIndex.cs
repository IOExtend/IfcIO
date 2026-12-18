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
/// </remarks>
internal sealed class MeshTriangleIndex
{
    // Below this normal length the squared components may be subnormal, so |n| is not reliable
    // enough for the margin and degenerate-pair arguments; such triangles are always tested.
    private const double MinReliableNormalLength = 1e-140;

    private const double MarginFactor = 101.0;
    private const double MarginOffset = 1e-6;
    private const double DegenerateProductLimit = 0.5e-9;

    // Three vertices per triangle, copied from the mesh in triangle order.
    private readonly IfcVector3[] _vertices;
    private readonly AabbTree _tree;
    private readonly int[] _alwaysCandidates;
    private readonly double _maxFiniteNormalLength;

    private MeshTriangleIndex(IfcVector3[] vertices, AabbTree tree, int[] alwaysCandidates, double maxFiniteNormalLength)
    {
        _vertices = vertices;
        _tree = tree;
        _alwaysCandidates = alwaysCandidates;
        _maxFiniteNormalLength = maxFiniteNormalLength;
    }

    /// <summary>The number of triangles in the indexed mesh (<c>Indices.Count / 3</c>).</summary>
    public int TriangleCount => _vertices.Length / 3;

    /// <summary>The ids of the triangles that are tested against every finite triangle, in ascending order.</summary>
    internal ReadOnlySpan<int> AlwaysCandidates => _alwaysCandidates;

    /// <summary>The number of triangles stored in the box tree.</summary>
    internal int IndexedTriangleCount => _tree.Count;

    /// <summary>Builds the index over the triangles of <paramref name="mesh"/>.</summary>
    public static MeshTriangleIndex Build(IfcMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);

        var verts = mesh.Vertices;
        var idx = mesh.Indices;
        int triCount = idx.Count / 3;

        var vertices = new IfcVector3[triCount * 3];
        var ids = new List<int>(triCount);
        var boxes = new List<IfcBoundingBox>(triCount);
        var always = new List<int>();
        double maxN = 0.0;

        for (int t = 0; t < triCount; t++)
        {
            var p0 = verts[idx[t * 3]];
            var p1 = verts[idx[t * 3 + 1]];
            var p2 = verts[idx[t * 3 + 2]];
            vertices[t * 3] = p0;
            vertices[t * 3 + 1] = p1;
            vertices[t * 3 + 2] = p2;

            switch (Classify(p0, p1, p2, out double n))
            {
                case TriangleKind.Indexed:
                    ids.Add(t);
                    boxes.Add(InflatedBox(p0, p1, p2, n));
                    if (n > maxN) maxN = n;
                    break;
                case TriangleKind.Special:
                    always.Add(t);
                    break;
            }
        }

        var tree = AabbTree.Build(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(ids),
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(boxes));
        return new MeshTriangleIndex(vertices, tree, always.ToArray(), maxN);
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
        List<int>? candidates = null;

        for (int i = 0; i < triCountA; i++)
        {
            var a0 = vertsA[idxA[i * 3]];
            var a1 = vertsA[idxA[i * 3 + 1]];
            var a2 = vertsA[idxA[i * 3 + 2]];

            var kind = Classify(a0, a1, a2, out double n);
            if (kind == TriangleKind.Special)
            {
                for (int j = 0; j < triCountB; j++)
                {
                    if (Test(a0, a1, a2, b, j, out clashPoint, out distance)) return true;
                }
                continue;
            }

            if (kind == TriangleKind.ZeroNormal || n * _maxFiniteNormalLength < DegenerateProductLimit)
            {
                foreach (int j in _alwaysCandidates)
                {
                    if (Test(a0, a1, a2, b, j, out clashPoint, out distance)) return true;
                }
                continue;
            }

            candidates ??= new List<int>();
            candidates.Clear();
            _tree.Query(InflatedBox(a0, a1, a2, n), 0.0, candidates);
            if (candidates.Count == 0 && _alwaysCandidates.Length == 0) continue;

            candidates.AddRange(_alwaysCandidates);
            candidates.Sort();
            foreach (int j in candidates)
            {
                if (Test(a0, a1, a2, b, j, out clashPoint, out distance)) return true;
            }
        }

        clashPoint = IfcVector3.Zero;
        distance = 0.0;
        return false;
    }

    private static bool Test(IfcVector3 a0, IfcVector3 a1, IfcVector3 a2, IfcVector3[] b, int j, out IfcVector3 clashPoint, out double distance)
    {
        var b0 = b[j * 3];
        var b1 = b[j * 3 + 1];
        var b2 = b[j * 3 + 2];

        if (IfcClashDetector.TrianglesIntersect(a0, a1, a2, b0, b1, b2, out var pt))
        {
            clashPoint = pt;
            // Compute penetration depth approximation (same expression as the all-pairs loop).
            var centerA = (a0 + a1 + a2) * (1.0 / 3.0);
            var centerB = (b0 + b1 + b2) * (1.0 / 3.0);
            distance = -(centerA - centerB).Length;
            return true;
        }

        clashPoint = IfcVector3.Zero;
        distance = 0.0;
        return false;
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
    /// <summary>The default number of triangles kept (about 180 MB).</summary>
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
