using IfcIO.Clash;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

/// <summary>
/// Checks that the indexed triangle narrow phase returns exactly what the all-pairs loop in
/// <see cref="ClashReference.CheckMeshIntersection"/> returns: the same bool and bit-identical
/// clash point and distance.
/// </summary>
public sealed class ClashNarrowPhaseEquivalenceTests
{
    // ---- mesh builders ------------------------------------------------------------------------

    private static IfcMesh Mesh(List<IfcVector3> vertices, List<int> indices) =>
        IfcMesh.Create(0, "m", vertices, indices);

    private static IfcMesh Triangles(params IfcVector3[] corners)
    {
        var indices = new List<int>();
        for (int k = 0; k < corners.Length; k++) indices.Add(k);
        return Mesh([.. corners], indices);
    }

    private static IfcVector3 V(double x, double y, double z) => new(x, y, z);

    /// <summary>A closed box whose faces are split into n x n quads (12 n^2 triangles).</summary>
    private static IfcMesh Box(IfcVector3 min, IfcVector3 max, int n = 1)
    {
        var vertices = new List<IfcVector3>();
        var indices = new List<int>();

        void Face(Func<double, double, IfcVector3> at)
        {
            int baseIndex = vertices.Count;
            for (int v = 0; v <= n; v++)
            {
                for (int u = 0; u <= n; u++)
                {
                    vertices.Add(at((double)u / n, (double)v / n));
                }
            }
            for (int v = 0; v < n; v++)
            {
                for (int u = 0; u < n; u++)
                {
                    int i0 = baseIndex + v * (n + 1) + u;
                    int i1 = i0 + 1;
                    int i2 = i0 + n + 1;
                    int i3 = i2 + 1;
                    indices.AddRange([i0, i1, i3, i0, i3, i2]);
                }
            }
        }

        double Lx(double t) => min.X + (max.X - min.X) * t;
        double Ly(double t) => min.Y + (max.Y - min.Y) * t;
        double Lz(double t) => min.Z + (max.Z - min.Z) * t;

        Face((u, v) => V(Lx(u), Ly(v), min.Z));
        Face((u, v) => V(Lx(u), Ly(v), max.Z));
        Face((u, v) => V(Lx(u), min.Y, Lz(v)));
        Face((u, v) => V(Lx(u), max.Y, Lz(v)));
        Face((u, v) => V(min.X, Ly(u), Lz(v)));
        Face((u, v) => V(max.X, Ly(u), Lz(v)));
        return Mesh(vertices, indices);
    }

    private static IfcMesh Box(double x0, double y0, double z0, double x1, double y1, double z1, int n = 1) =>
        Box(V(x0, y0, z0), V(x1, y1, z1), n);

    /// <summary>Rotates about Z by <paramref name="angle"/> around <paramref name="pivot"/>, then translates.</summary>
    private static IfcMesh Transform(IfcMesh mesh, double angle, IfcVector3 pivot, IfcVector3 offset)
    {
        double c = Math.Cos(angle), s = Math.Sin(angle);
        var vertices = new List<IfcVector3>(mesh.Vertices.Count);
        foreach (var p in mesh.Vertices)
        {
            var q = p - pivot;
            vertices.Add(V(c * q.X - s * q.Y, s * q.X + c * q.Y, q.Z) + pivot + offset);
        }
        return Mesh(vertices, [.. mesh.Indices]);
    }

    /// <summary>Random triangles with sizes spread over several orders of magnitude.</summary>
    private static IfcMesh Soup(Random rng, int count, double extent, IfcVector3 origin)
    {
        var vertices = new List<IfcVector3>();
        var indices = new List<int>();
        for (int t = 0; t < count; t++)
        {
            var c = origin + V(rng.NextDouble() * extent, rng.NextDouble() * extent, rng.NextDouble() * extent);
            double size = extent * Math.Pow(10, -3 * rng.NextDouble()) * 0.3;
            for (int k = 0; k < 3; k++)
            {
                indices.Add(vertices.Count);
                vertices.Add(c + V((rng.NextDouble() - 0.5) * size, (rng.NextDouble() - 0.5) * size, (rng.NextDouble() - 0.5) * size));
            }
        }
        return Mesh(vertices, indices);
    }

    private static IfcMesh Empty() => Mesh([], []);

    // ---- comparison ---------------------------------------------------------------------------

    private static bool Same(double a, double b) => BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b);

    /// <summary>Asserts that both narrow-phase entry points match the brute force, and returns the brute-force result.</summary>
    private static bool AssertEquivalent(IfcMesh a, IfcMesh b, MeshTriangleIndexCache? cache = null)
    {
        bool expected = ClashReference.CheckMeshIntersection(a, b, out var expectedPoint, out double expectedDistance);

        bool actual = IfcClashDetector.CheckMeshIntersection(a, b, out var point, out double distance);
        AssertSame(expected, expectedPoint, expectedDistance, actual, point, distance, "public");

        cache ??= new MeshTriangleIndexCache();
        bool cached = IfcClashDetector.CheckMeshIntersection(a, b, cache, out var cachedPoint, out double cachedDistance);
        AssertSame(expected, expectedPoint, expectedDistance, cached, cachedPoint, cachedDistance, "cached");

        // The index itself, with and without a tree, whatever the size of the meshes and the coverage estimate.
        foreach (bool tree in new[] { true, false })
        {
            bool indexed = MeshTriangleIndex.Build(b, tree).FindFirstIntersection(a, out var indexedPoint, out double indexedDistance);
            AssertSame(expected, expectedPoint, expectedDistance, indexed, indexedPoint, indexedDistance, tree ? "tree" : "no tree");
        }
        return expected;
    }

    private static void AssertSame(bool expected, IfcVector3 expectedPoint, double expectedDistance,
        bool actual, IfcVector3 point, double distance, string path)
    {
        Assert.True(expected == actual, $"{path}: expected {expected}, got {actual}");
        Assert.True(
            Same(expectedPoint.X, point.X) && Same(expectedPoint.Y, point.Y) && Same(expectedPoint.Z, point.Z),
            $"{path}: clash point {expectedPoint.X:R},{expectedPoint.Y:R},{expectedPoint.Z:R} != {point.X:R},{point.Y:R},{point.Z:R}");
        Assert.True(Same(expectedDistance, distance), $"{path}: distance {expectedDistance:R} != {distance:R}");
    }

    private static bool AssertEquivalentBothWays(IfcMesh a, IfcMesh b)
    {
        bool ab = AssertEquivalent(a, b);
        AssertEquivalent(b, a);
        return ab;
    }

    // ---- extruded boxes -----------------------------------------------------------------------

    public static TheoryData<string> BoxCases() =>
    [
        "intersect", "contain", "face", "face-shifted", "edge", "vertex", "coplanar-overlap",
        "gap-1e-9", "gap-1e-6", "gap-1e-3", "diagonal-gap-1e-6", "rotated-intersect", "rotated-touch",
    ];

    private static (IfcMesh A, IfcMesh B) BoxPair(string name, int n)
    {
        var a = Box(0, 0, 0, 1, 1, 1, n);
        return name switch
        {
            "intersect" => (a, Box(0.5, 0.25, 0.25, 1.5, 0.75, 1.75, n)),
            "contain" => (a, Box(0.25, 0.25, 0.25, 0.75, 0.75, 0.75, n)),
            "face" => (a, Box(1, 0, 0, 2, 1, 1, n)),
            "face-shifted" => (a, Box(1, 0.3, 0.2, 2, 1.3, 1.2, n)),
            "edge" => (a, Box(1, 1, 0, 2, 2, 1, n)),
            "vertex" => (a, Box(1, 1, 1, 2, 2, 2, n)),
            "coplanar-overlap" => (a, Box(0.4, 0.4, 1, 1.4, 1.4, 2, n)),
            "gap-1e-9" => (a, Box(1 + 1e-9, 0, 0, 2, 1, 1, n)),
            "gap-1e-6" => (a, Box(1 + 1e-6, 0.1, 0.1, 2, 0.9, 0.9, n)),
            "gap-1e-3" => (a, Box(1 + 1e-3, -0.5, -0.5, 2, 1.5, 1.5, n)),
            "diagonal-gap-1e-6" => (a, Box(1 + 1e-6, 1 + 1e-6, 1 + 1e-6, 2, 2, 2, n)),
            "rotated-intersect" => (a, Transform(Box(0, 0, 0, 1, 1, 1, n), 0.3, V(0.5, 0.5, 0.5), V(0.7, 0.2, 0.1))),
            "rotated-touch" => (a, Transform(Box(0, 0, 0, 1, 1, 1, n), Math.PI / 4, V(0, 0, 0), V(1 + Math.Sqrt(0.5), 0.5, 0))),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
    }

    [Theory]
    [MemberData(nameof(BoxCases))]
    public void Boxes_MatchBruteForce(string name)
    {
        var (a, b) = BoxPair(name, 1);
        bool hit = AssertEquivalentBothWays(a, b);
        if (name is "intersect" or "rotated-intersect") Assert.True(hit);
        if (name is "gap-1e-3" or "contain") Assert.False(hit);
    }

    [Theory]
    [MemberData(nameof(BoxCases))]
    public void FineTessellations_MatchBruteForce(string name)
    {
        // 12 * 13^2 = 2028 triangles per box.
        var (a, b) = BoxPair(name, 13);
        Assert.True(a.TriangleCount >= 2000);
        AssertEquivalentBothWays(a, b);
    }

    [Fact]
    public void FineTessellations_FarFromOrigin_MatchBruteForce()
    {
        var offset = V(9876.5, -4321.25, 1234.125);
        foreach (string name in new[] { "intersect", "face-shifted", "gap-1e-6", "rotated-intersect" })
        {
            var (a, b) = BoxPair(name, 13);
            AssertEquivalentBothWays(Transform(a, 0, V(0, 0, 0), offset), Transform(b, 0, V(0, 0, 0), offset));
        }
    }

    [Fact]
    public void CoarseAgainstFine_MatchBruteForce()
    {
        var coarse = Box(0, 0, 0, 10, 10, 3);
        var fine = Box(9.5, 2, -1, 11, 4, 0.5, 15);
        Assert.True(AssertEquivalentBothWays(coarse, fine));
        AssertEquivalentBothWays(coarse, Box(10, 2, 0, 11, 4, 3, 15));
    }

    // ---- triangle soups and near-tolerance pairs -----------------------------------------------

    [Theory]
    [InlineData(1, 1.0, 0.0)]
    [InlineData(2, 10.0, 0.0)]
    [InlineData(3, 0.1, 0.0)]
    [InlineData(4, 5.0, 10000.0)]
    [InlineData(5, 50.0, -3000.0)]
    public void RandomSoups_MatchBruteForce(int seed, double extent, double origin)
    {
        var rng = new Random(seed);
        int hits = 0;
        for (int round = 0; round < 20; round++)
        {
            var o = V(origin, origin * 0.5, -origin * 0.25);
            var a = Soup(rng, 60 + rng.Next(200), extent, o);
            var b = Soup(rng, 60 + rng.Next(200), extent, o + V(extent * 0.3, 0, 0));
            if (AssertEquivalentBothWays(a, b)) hits++;
        }
        Assert.InRange(hits, 1, 20);
    }

    [Theory]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    public void NearCoplanarAndNearTouchingPairs_MatchBruteForce(int seed)
    {
        // Triangle pairs whose plane distances and normal cross products are near the 1e-7 and 1e-9
        // thresholds of TrianglesIntersect, at several scales and offsets.
        var rng = new Random(seed);
        double[] scales = [1e-3, 1e-2, 0.1, 1, 10, 100];
        double[] angles = [0, 1e-12, 1e-10, 1e-8, 1e-6, 1e-4, 1e-2, 0.5];
        double[] shifts = [0, 1e-12, 1e-9, 1e-8, 1e-7, 1e-6, 1e-4];
        int hits = 0, total = 0;
        for (int k = 0; k < 400; k++)
        {
            double scale = scales[rng.Next(scales.Length)];
            double angle = angles[rng.Next(angles.Length)] * (rng.Next(2) == 0 ? 1 : -1);
            double shift = shifts[rng.Next(shifts.Length)] * (rng.Next(2) == 0 ? 1 : -1);
            var origin = V(rng.Next(-1000, 1000), rng.Next(-1000, 1000), rng.Next(-100, 100));

            var p0 = origin + V(rng.NextDouble(), rng.NextDouble(), 0) * scale;
            var p1 = origin + V(1 + rng.NextDouble(), rng.NextDouble(), 0) * scale;
            var p2 = origin + V(rng.NextDouble(), 1 + rng.NextDouble(), 0) * scale;

            // B: a copy of A tilted about an in-plane axis through a point on A, then moved along Z.
            var pivot = origin + V(0.5 + rng.NextDouble(), 0.5 + rng.NextDouble(), 0) * scale;
            double c = Math.Cos(angle), s = Math.Sin(angle);
            IfcVector3 Tilt(IfcVector3 p)
            {
                var q = p - pivot;
                return pivot + V(q.X * c, q.Y, q.X * s + shift) + V(0.3 * scale * rng.NextDouble(), 0.3 * scale * rng.NextDouble(), 0);
            }

            var a = Triangles(p0, p1, p2);
            var b = Triangles(Tilt(p0), Tilt(p1), Tilt(p2));
            total++;
            if (AssertEquivalentBothWays(a, b)) hits++;
        }
        Assert.True(hits > 0 && hits < total, $"{hits} of {total} pairs intersect");
    }

    [Fact]
    public void CrossingTrianglesAtThresholdDistances_MatchBruteForce()
    {
        // A vertical triangle whose lowest vertex sits just above, on or just below a horizontal one.
        foreach (double gap in new[] { -1e-6, -1e-7, -5e-8, 0.0, 5e-8, 1e-7, 2e-7, 1e-6 })
        {
            foreach (double size in new[] { 1e-3, 1.0, 1000.0 })
            {
                var floor = Triangles(V(-size, -size, 0), V(size, -size, 0), V(0, size, 0));
                var post = Triangles(V(0, 0, gap), V(0.1 * size, 0, gap + size), V(-0.1 * size, 0, gap + size));
                AssertEquivalentBothWays(floor, post);
            }
        }
    }

    // ---- degenerate and non-finite triangles ---------------------------------------------------

    [Fact]
    public void ZeroAreaAndSliverTriangles_MatchBruteForce()
    {
        var box = Box(0, 0, 0, 1, 1, 1, 3);
        var zeroArea = Triangles(
            V(0.5, 0.5, -1), V(0.5, 0.5, 2), V(0.5, 0.5, 0.5),      // collinear through the box
            V(0.2, 0.2, 0.2), V(0.2, 0.2, 0.2), V(0.2, 0.2, 0.2),   // a point
            V(0.1, 0.5, 1), V(0.9, 0.5, 1), V(0.5, 0.5, 1));        // collinear on a face
        var slivers = Triangles(
            V(0.5, 0.5, -1), V(0.5, 0.5 + 1e-9, 2), V(0.5 + 1e-12, 0.5, 0.5),
            V(-1, 0.3, 0.3), V(2, 0.3, 0.3), V(0.5, 0.3 + 1e-6, 0.3 + 1e-6),
            V(-1, 0.3, 0.3), V(2, 0.3, 0.3), V(0.5, 0.3 + 1e-150, 0.3));
        AssertEquivalentBothWays(box, zeroArea);
        AssertEquivalentBothWays(box, slivers);
        AssertEquivalentBothWays(zeroArea, slivers);
        AssertEquivalentBothWays(zeroArea, zeroArea);
        AssertEquivalentBothWays(slivers, slivers);
    }

    [Fact]
    public void TinyNormals_MatchBruteForce()
    {
        // Normals whose squared components underflow, so their length cannot be computed reliably.
        var tiny = Triangles(V(0, 0, 0), V(1e-80, 0, 0), V(0, 1e-80, 0));
        var huge = Triangles(V(-1e80, -1e80, 0), V(1e80, -1e80, 0), V(0, 1e80, 1e-300));
        var crossing = Triangles(V(0, 0, -1), V(1e-81, 1e-81, 1), V(-1e-81, 1e-81, 1));
        AssertEquivalentBothWays(tiny, huge);
        AssertEquivalentBothWays(tiny, crossing);
        AssertEquivalentBothWays(huge, crossing);
        AssertEquivalentBothWays(Box(-1, -1, -1, 1, 1, 1, 2), tiny);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void NonFiniteVertices_MatchBruteForce(double bad)
    {
        var box = Box(0, 0, 0, 1, 1, 1, 4);
        var far = Box(10, 10, 10, 11, 11, 11, 4);

        // A mesh with ordinary triangles followed by one with a non-finite vertex.
        var vertices = new List<IfcVector3>(far.Vertices) { V(bad, 0, 0), V(20, 20, 20), V(21, 20, 20) };
        var indices = new List<int>(far.Indices) { vertices.Count - 3, vertices.Count - 2, vertices.Count - 1 };
        var withBad = Mesh(vertices, indices);

        // And one where the bad triangle comes first.
        var firstVertices = new List<IfcVector3> { V(5, 5, bad), V(20, 20, 20), V(21, 20, 20) };
        firstVertices.AddRange(far.Vertices);
        var firstIndices = new List<int> { 0, 1, 2 };
        firstIndices.AddRange(far.Indices.Select(k => k + 3));
        var badFirst = Mesh(firstVertices, firstIndices);

        foreach (var other in new[] { box, far, withBad, badFirst, Triangles(V(0, 0, 0), V(1, 0, 0), V(2, 0, 0)) })
        {
            AssertEquivalentBothWays(withBad, other);
            AssertEquivalentBothWays(badFirst, other);
        }
    }

    [Fact]
    public void HugeCoordinatesWithOverflowingNormals_MatchBruteForce()
    {
        var huge = Triangles(V(-1e200, -1e200, 0), V(1e200, -1e200, 0), V(0, 1e200, 0));
        var box = Box(0, 0, -1, 1, 1, 1, 2);
        AssertEquivalentBothWays(huge, box);
        AssertEquivalentBothWays(huge, huge);
    }

    // ---- empty, self and index-count edge cases ------------------------------------------------

    [Fact]
    public void EmptyMeshes_MatchBruteForce()
    {
        var box = Box(0, 0, 0, 1, 1, 1);
        Assert.False(AssertEquivalent(Empty(), box));
        Assert.False(AssertEquivalent(box, Empty()));
        Assert.False(AssertEquivalent(Empty(), Empty()));

        // Index counts that are not a multiple of three ignore the trailing indices, as before.
        var partial = Mesh([.. box.Vertices], [.. box.Indices, 0, 1]);
        AssertEquivalentBothWays(partial, Box(0.5, 0.5, 0.5, 2, 2, 2));
        AssertEquivalentBothWays(Mesh([.. box.Vertices], [0, 1]), box);
    }

    [Fact]
    public void MeshAgainstItself_MatchesBruteForce()
    {
        foreach (var mesh in new[] { Box(0, 0, 0, 1, 1, 1), Box(0, 0, 0, 2, 1, 3, 8), Soup(new Random(7), 300, 2, V(0, 0, 0)) })
        {
            AssertEquivalent(mesh, mesh);
        }
    }

    [Fact]
    public void EmptyIndexForA_DoesNotReadB()
    {
        // As before, nothing of B is read when A has no triangles.
        var throwing = new IfcMesh { Vertices = new ThrowingList<IfcVector3>(), Indices = new ThrowingList<int>() };
        Assert.False(IfcClashDetector.CheckMeshIntersection(Empty(), throwing, out var point, out double distance));
        Assert.Equal(IfcVector3.Zero, point);
        Assert.Equal(0.0, distance);
        Assert.False(IfcClashDetector.CheckMeshIntersection(Empty(), throwing, new MeshTriangleIndexCache(), out _, out _));
    }

    private sealed class ThrowingList<T> : IReadOnlyList<T>
    {
        public T this[int index] => throw new InvalidOperationException();
        public int Count => throw new InvalidOperationException();
        public IEnumerator<T> GetEnumerator() => throw new InvalidOperationException();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    // ---- index structure and cache -------------------------------------------------------------

    [Fact]
    public void Index_ClassifiesTriangles()
    {
        var mesh = Triangles(
            V(0, 0, 0), V(1, 0, 0), V(0, 1, 0),             // 0: indexed
            V(0, 0, 0), V(1, 0, 0), V(2, 0, 0),             // 1: zero normal, dropped
            V(double.NaN, 0, 0), V(1, 0, 0), V(0, 1, 0),    // 2: non-finite, always tested
            V(0, 0, 0), V(1e-80, 0, 0), V(0, 1e-80, 0),     // 3: unreliable normal length, always tested
            V(0, 0, 1), V(1, 0, 1), V(0, 1, 1));            // 4: indexed

        var index = MeshTriangleIndex.Build(mesh);
        Assert.Equal(5, index.TriangleCount);
        Assert.Equal(2, index.IndexedTriangleCount);
        Assert.Equal([2, 3], index.AlwaysCandidates.ToArray());
    }

    [Fact]
    public void Cache_ReusesIndexForTheSameMesh()
    {
        var a = Box(0, 0, 0, 1, 1, 1, 2);
        var b = Box(0.5, 0.5, 0.5, 2, 2, 2, 2);
        var cache = new MeshTriangleIndexCache();

        var first = cache.Get(b);
        Assert.Same(first, cache.Get(b));
        Assert.Equal(1, cache.Count);
        Assert.Equal(b.TriangleCount, cache.RetainedTriangles);

        // An equal but distinct mesh gets its own entry (the key is the reference).
        var copy = Mesh([.. b.Vertices], [.. b.Indices]);
        Assert.NotSame(first, cache.Get(copy));
        Assert.Equal(2, cache.Count);

        Assert.True(AssertEquivalent(a, b, cache));
        Assert.True(AssertEquivalent(Box(1.5, 1.5, 1.5, 3, 3, 3), b, cache));
        Assert.Same(first, cache.Get(b));
    }

    [Fact]
    public void Cache_EvictsLeastRecentlyUsedWithinBudget()
    {
        var m1 = Box(0, 0, 0, 1, 1, 1);        // 12 triangles each
        var m2 = Box(2, 0, 0, 3, 1, 1);
        var m3 = Box(4, 0, 0, 5, 1, 1);
        var cache = new MeshTriangleIndexCache(30);

        var i1 = cache.Get(m1);
        var i2 = cache.Get(m2);
        Assert.Same(i1, cache.Get(m1));        // m1 is now the most recently used
        var i3 = cache.Get(m3);                // evicts m2
        Assert.Equal(2, cache.Count);
        Assert.Equal(24, cache.RetainedTriangles);
        Assert.Same(i1, cache.Get(m1));
        Assert.Same(i3, cache.Get(m3));
        Assert.NotSame(i2, cache.Get(m2));     // rebuilt, evicting m1

        Assert.NotSame(i1, cache.Get(m1));
        Assert.True(cache.RetainedTriangles <= 30);

        // Results do not depend on what is cached.
        var probe = Box(0.5, 0.5, 0.5, 4.5, 0.75, 0.75);
        foreach (var m in new[] { m1, m2, m3, m1, m3, m2 })
        {
            AssertEquivalent(probe, m, cache);
        }
    }

    [Fact]
    public void Cache_DoesNotRetainMeshesLargerThanTheBudget()
    {
        var big = Box(0, 0, 0, 1, 1, 1, 3);    // 108 triangles
        var small = Box(0, 0, 0, 1, 1, 1);
        var cache = new MeshTriangleIndexCache(100);

        Assert.Same(cache.Get(small), cache.Get(small));
        var bigIndex = cache.Get(big);
        Assert.Equal(108, bigIndex.TriangleCount);
        Assert.NotSame(bigIndex, cache.Get(big));
        Assert.Equal(1, cache.Count);
        Assert.Equal(12, cache.RetainedTriangles);

        Assert.True(AssertEquivalent(Box(0.5, 0.5, 0.5, 2, 2, 2), big, cache));

        var none = new MeshTriangleIndexCache(0);
        Assert.True(AssertEquivalent(Box(0.5, 0.5, 0.5, 2, 2, 2), big, none));
        Assert.Equal(0, none.Count);
    }

    // ---- bypasses: small pairs, meshes without a tree, queries covering the tree ---------------

    [Theory]
    [InlineData(7, 10_000, false)]
    [InlineData(8, 511, false)]
    [InlineData(8, 512, true)]
    [InlineData(4096, 1, true)]
    [InlineData(4095, 1, false)]
    [InlineData(1, 100_000, false)]
    public void SmallPairs_AreComparedWithoutAnIndex(int triangleCountA, int triangleCountB, bool usesIndex)
    {
        Assert.Equal(usesIndex, MeshTriangleIndex.UsesIndex(triangleCountA, triangleCountB));

        // The cached entry point builds (and caches) an index of B only when the pair is large enough.
        var a = Soup(new Random(triangleCountA), triangleCountA, 1.0, V(0, 0, 0));
        var b = Soup(new Random(triangleCountB), triangleCountB, 1.0, V(0.3, 0, 0));
        var cache = new MeshTriangleIndexCache();
        bool expected = ClashReference.CheckMeshIntersection(a, b, out var expectedPoint, out double expectedDistance);
        bool actual = IfcClashDetector.CheckMeshIntersection(a, b, cache, out var point, out double distance);
        AssertSame(expected, expectedPoint, expectedDistance, actual, point, distance, "cached");
        Assert.Equal(usesIndex ? 1 : 0, cache.Count);
        AssertEquivalent(a, b);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void SmallPairs_WithNonFiniteAndDegenerateTriangles_MatchBruteForce(double bad)
    {
        // Meshes on both sides of the small-pair limit, each with a non-finite, a zero-area and a sliver
        // triangle among ordinary ones, and the bad triangle first or last.
        var special = new[]
        {
            V(bad, 0.5, 0.5), V(0.5, 2, 0.5), V(0.5, 0.5, 2),
            V(0.5, 0.5, -1), V(0.5, 0.5, 2), V(0.5, 0.5, 0.5),
            V(-1, 0.3, 0.3), V(2, 0.3, 0.3), V(0.5, 0.3 + 1e-150, 0.3),
            V(0, 0, 0), V(1e-80, 0, 0), V(0, 1e-80, 0),
        };
        var box = Box(0, 0, 0, 1, 1, 1);
        foreach (int padding in new[] { 3, 4, 500, 501 })
        {
            var corners = new List<IfcVector3>(special);
            var rng = new Random(padding);
            for (int t = 0; t < padding; t++)
            {
                var c = V(rng.NextDouble() * 3 - 1, rng.NextDouble() * 3 - 1, rng.NextDouble() * 3 - 1);
                corners.AddRange([c, c + V(0.05, 0, 0.01), c + V(0, 0.05, -0.01)]);
            }
            var last = Triangles([.. corners.Skip(12), .. special]);
            var first = Triangles([.. corners]);
            foreach (var other in new[] { box, Box(0, 0, 0, 1, 1, 1, 7), last, first, Triangles(special) })
            {
                AssertEquivalentBothWays(first, other);
                AssertEquivalentBothWays(last, other);
            }
        }
    }

    [Fact]
    public void Tree_IsBuiltOnlyBelowTheCoverageLimit()
    {
        // Equal right triangles (legs h, in the XY plane) spread along the diagonal of a square of side L, so
        // every one has a coverage of ((h + 2r) / L)^2 with r its margin: 0.05 at L = (h + 2r) / sqrt(0.05).
        const double h = 0.01;
        double r = 101.0 * h * h + 1e-6;
        double limitSide = (h + 2.0 * r) / Math.Sqrt(0.05);

        static IfcMesh Diagonal(double side)
        {
            const int count = 50;
            var corners = new List<IfcVector3>();
            double step = (side - h) / (count - 1);
            for (int k = 0; k < count; k++)
            {
                var c = V(k * step, k * step, 0);
                corners.AddRange([c, c + V(h, 0, 0), c + V(0, h, 0)]);
            }
            return Triangles([.. corners]);
        }

        Assert.True(MeshTriangleIndex.Build(Diagonal(limitSide * 1.001)).CanPrune);
        Assert.False(MeshTriangleIndex.Build(Diagonal(limitSide * 0.999)).CanPrune);

        // Coarse meshes get no tree, fine ones do; NaN and zero-area triangles do not count.
        Assert.False(MeshTriangleIndex.Build(Box(0, 0, 0, 1, 1, 1, 13)).CanPrune);
        Assert.True(MeshTriangleIndex.Build(Box(0, 0, 0, 1, 1, 1, 40)).CanPrune);
        var onlySpecial = Triangles(V(double.NaN, 0, 0), V(1, 0, 0), V(0, 1, 0), V(0, 0, 0), V(1, 0, 0), V(2, 0, 0));
        Assert.False(MeshTriangleIndex.Build(onlySpecial).CanPrune);
        Assert.False(MeshTriangleIndex.Build(onlySpecial, buildTree: true).CanPrune);
        Assert.False(MeshTriangleIndex.Build(Box(0, 0, 0, 1, 1, 1, 40), buildTree: false).CanPrune);
    }

    [Fact]
    public void FineMeshes_WithATree_MatchBruteForce()
    {
        // A fine box (a tree) against probes that make the queries return few, many or all of its triangles,
        // so the sorted, the marked and the covering paths all run; with clashes early, late and none. The
        // shuffled copy lists its triangles in an order unrelated to their position, so the order in which the
        // tree reports candidates differs from the triangle order.
        var fine = Box(0, 0, 0, 1, 1, 1, 30);
        var shuffled = ShuffleTriangles(fine, new Random(5));
        Assert.True(MeshTriangleIndex.Build(fine).CanPrune);
        Assert.True(MeshTriangleIndex.Build(shuffled).CanPrune);
        var probes = new[]
        {
            Box(0.9, 0.2, 0.2, 1.1, 0.4, 0.4, 6),        // small triangles, few candidates
            Box(0.9, 0.2, 0.2, 1.1, 0.4, 0.4),           // larger triangles, more candidates
            Box(-0.5, -0.5, -0.5, 1.5, 1.5, 1.5),        // every query covers the tree, no clash
            Box(0.5, -0.5, -0.5, 1.5, 1.5, 1.5),         // every query covers the tree, clash
            Box(0.2, 0.2, 0.2, 0.8, 0.8, 0.8, 8),        // inside, no clash
            Box(0.2, 0.2, 0.2, 0.8, 0.8, 1.2, 8),        // through the top face
            Box(1 + 1e-6, 0.2, 0.2, 2, 0.8, 0.8, 8),     // just apart
            Box(1, 0.2, 0.2, 2, 0.8, 0.8, 8),            // touching
            Soup(new Random(31), 400, 1.2, V(-0.1, -0.1, -0.1)),
        };
        foreach (var target in new[] { fine, shuffled })
        {
            var cache = new MeshTriangleIndexCache();
            foreach (var probe in probes)
            {
                AssertEquivalent(probe, target, cache);
                AssertEquivalent(target, probe);
            }
        }
    }

    private static IfcMesh ShuffleTriangles(IfcMesh mesh, Random rng)
    {
        var order = Enumerable.Range(0, mesh.TriangleCount).OrderBy(_ => rng.Next()).ToList();
        var indices = new List<int>(mesh.Indices.Count);
        foreach (int t in order)
        {
            indices.AddRange([mesh.Indices[t * 3], mesh.Indices[t * 3 + 1], mesh.Indices[t * 3 + 2]]);
        }
        return Mesh([.. mesh.Vertices], indices);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void FewCandidates_AreTestedInTriangleOrder(int seed)
    {
        // A flat grid (a tree) with its triangles in random order, pierced by a thin triangle that crosses about
        // a dozen of them. Its query returns a few dozen candidates, so they are sorted, and the reported pair is
        // the one with the lowest triangle number, not the first one the tree reports.
        const int n = 60;
        var vertices = new List<IfcVector3>();
        var indices = new List<int>();
        for (int y = 0; y <= n; y++)
        {
            for (int x = 0; x <= n; x++) vertices.Add(V((double)x / n, (double)y / n, 0));
        }
        for (int y = 0; y < n; y++)
        {
            for (int x = 0; x < n; x++)
            {
                int i0 = y * (n + 1) + x, i1 = i0 + 1, i2 = i0 + n + 1, i3 = i2 + 1;
                indices.AddRange([i0, i1, i3, i0, i3, i2]);
            }
        }
        var grid = ShuffleTriangles(Mesh(vertices, indices), new Random(seed));
        Assert.True(MeshTriangleIndex.Build(grid).CanPrune);

        var corners = new List<IfcVector3> { V(0.35, 0.41, -0.001), V(0.45, 0.41, -0.001), V(0.40, 0.41, 0.001) };
        for (int k = 0; k < 7; k++)
        {
            var c = V(0.1 * k, 0.9, 0.5);
            corners.AddRange([c, c + V(0.01, 0, 0), c + V(0, 0.01, 0)]);
        }
        var piercing = Triangles([.. corners]);
        Assert.True(MeshTriangleIndex.UsesIndex(piercing.TriangleCount, grid.TriangleCount));
        Assert.True(AssertEquivalent(piercing, grid));
    }

    // ---- end-to-end ----------------------------------------------------------------------------

    [Theory]
    [InlineData(21)]
    [InlineData(22)]
    public void DetectClashes_MatchesBruteForce(int seed)
    {
        var rng = new Random(seed);
        var a = IfcModel.Create("A", IfcSchema.Ifc4);
        var b = IfcModel.Create("B", IfcSchema.Ifc4);
        for (int i = 0; i < 40; i++)
        {
            var model = i % 2 == 0 ? a : b;
            model.AddExtrudedRectangle(
                name: $"E{i}",
                xDim: 0.2 + rng.NextDouble() * 3,
                yDim: 0.2 + rng.NextDouble() * 3,
                depth: 0.2 + rng.NextDouble() * 3,
                position: new IfcVector3(Math.Round(rng.NextDouble() * 10, 1), Math.Round(rng.NextDouble() * 10, 1), Math.Round(rng.NextDouble() * 3, 1)),
                ifcType: "IFCWALL");
        }

        var options = new IfcClashOptions { Tolerance = 0.01 };
        var expected = ClashReference.DetectClashes(a, b, options);
        Assert.NotEmpty(expected.Clashes);
        Assert.Null(ClashReference.FirstDifference(expected, IfcClashDetector.DetectClashes(a, b, options)));
        Assert.Null(ClashReference.FirstDifference(ClashReference.DetectClashes(a, options), IfcClashDetector.DetectClashes(a, options)));
    }
}
