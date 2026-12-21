using IfcIO.Clash;
using IfcIO.Geometry;
using Xunit;

namespace IfcIO.Tests;

public sealed class AabbTreeTests
{
    private static IfcBoundingBox Box(double minX, double minY, double minZ, double maxX, double maxY, double maxZ) =>
        new(new IfcVector3(minX, minY, minZ), new IfcVector3(maxX, maxY, maxZ));

    private static bool HasNaN(IfcBoundingBox b) =>
        double.IsNaN(b.Min.X) || double.IsNaN(b.Min.Y) || double.IsNaN(b.Min.Z) ||
        double.IsNaN(b.Max.X) || double.IsNaN(b.Max.Y) || double.IsNaN(b.Max.Z);

    // The brute-force predicate, written the same way as IfcClashDetector's expanded box and BoxesOverlap.
    private static List<int> BruteForce(int[] ids, IfcBoundingBox[] boxes, IfcBoundingBox query, double inflate)
    {
        var q = new IfcBoundingBox(
            new IfcVector3(query.Min.X - inflate, query.Min.Y - inflate, query.Min.Z - inflate),
            new IfcVector3(query.Max.X + inflate, query.Max.Y + inflate, query.Max.Z + inflate));

        var result = new List<int>();
        for (int k = 0; k < boxes.Length; k++)
        {
            var b = boxes[k];
            if (q.Min.X <= b.Max.X && q.Max.X >= b.Min.X &&
                q.Min.Y <= b.Max.Y && q.Max.Y >= b.Min.Y &&
                q.Min.Z <= b.Max.Z && q.Max.Z >= b.Min.Z)
            {
                result.Add(ids[k]);
            }
        }
        result.Sort();
        return result;
    }

    private static List<int> TreeQuery(AabbTree tree, IfcBoundingBox query, double inflate)
    {
        var result = new List<int>();
        tree.Query(query, inflate, result);
        result.Sort();
        return result;
    }

    /// <summary>
    /// Queries every box (and every extra query box) against the tree and requires the sorted ids to equal
    /// the brute-force scan exactly; this also covers all ordered pairs (i, j) of the input set.
    /// </summary>
    private static void AssertMatchesBruteForce(IfcBoundingBox[] boxes, double[] inflates, IEnumerable<IfcBoundingBox>? extraQueries = null, int[]? ids = null)
    {
        ids ??= Enumerable.Range(0, boxes.Length).ToArray();
        var tree = AabbTree.Build(ids, boxes);
        Assert.Equal(boxes.Count(b => !HasNaN(b)), tree.Count);

        var queries = boxes.Concat(extraQueries ?? []).ToArray();
        foreach (double inflate in inflates)
        {
            for (int q = 0; q < queries.Length; q++)
            {
                var expected = BruteForce(ids, boxes, queries[q], inflate);
                var actual = TreeQuery(tree, queries[q], inflate);
                if (!expected.SequenceEqual(actual))
                {
                    Assert.Fail($"Query {q} {queries[q]} inflate {inflate:R}: expected [{string.Join(",", expected)}], actual [{string.Join(",", actual)}]");
                }
            }
        }
    }

    private static readonly double[] Inflates = [0.0, 1e-9, 0.001, 0.05, 1.0];

    [Fact]
    public void Build_Empty_QueryReturnsNothing()
    {
        var tree = AabbTree.Build([], []);
        Assert.Equal(0, tree.Count);

        var results = new List<int>();
        tree.Query(Box(double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity, double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity), 1.0, results);
        Assert.Empty(results);
    }

    [Fact]
    public void Build_LengthMismatch_Throws()
    {
        Assert.Throws<ArgumentException>(() => AabbTree.Build([1, 2], [Box(0, 0, 0, 1, 1, 1)]));
    }

    [Fact]
    public void Query_AppendsWithoutClearing()
    {
        var tree = AabbTree.Build([7], [Box(0, 0, 0, 1, 1, 1)]);
        var results = new List<int> { -1 };
        tree.Query(Box(0.5, 0.5, 0.5, 0.5, 0.5, 0.5), 0.0, results);
        Assert.Equal([-1, 7], results);
    }

    [Fact]
    public void SingleItem_MatchesBruteForce()
    {
        AssertMatchesBruteForce(
            [Box(0, 0, 0, 1, 1, 1)],
            Inflates,
            [Box(1, 1, 1, 2, 2, 2), Box(1.0005, 0, 0, 2, 1, 1), Box(-3, -3, -3, -2, -2, -2), Box(2, 2, 2, 1.5, 1.5, 1.5)]);
    }

    [Fact]
    public void IdenticalBoxes_AllReported()
    {
        var boxes = Enumerable.Repeat(Box(1, 2, 3, 4, 5, 6), 37).ToArray();
        AssertMatchesBruteForce(boxes, Inflates);

        var tree = AabbTree.Build(Enumerable.Range(0, 37).ToArray(), boxes);
        Assert.Equal(Enumerable.Range(0, 37), TreeQuery(tree, boxes[0], 0.0));
    }

    [Fact]
    public void DuplicateIds_AreReportedPerBox()
    {
        var boxes = new[] { Box(0, 0, 0, 1, 1, 1), Box(0, 0, 0, 1, 1, 1), Box(5, 5, 5, 6, 6, 6) };
        int[] ids = [3, 3, 3];
        AssertMatchesBruteForce(boxes, Inflates, ids: ids);

        var tree = AabbTree.Build(ids, boxes);
        Assert.Equal([3, 3], TreeQuery(tree, boxes[0], 0.0));
    }

    [Fact]
    public void TouchingBoxes_AreReported()
    {
        // A row of unit cubes sharing faces, plus cubes touching only at an edge or a vertex.
        var boxes = new List<IfcBoundingBox>();
        for (int i = 0; i < 20; i++) boxes.Add(Box(i, 0, 0, i + 1, 1, 1));
        boxes.Add(Box(1, 1, 1, 2, 2, 2));   // touches cubes 0..2 at edges/vertices
        boxes.Add(Box(-1, -1, -1, 0, 0, 0)); // touches cube 0 at a vertex only
        AssertMatchesBruteForce([.. boxes], Inflates);

        var tree = AabbTree.Build(Enumerable.Range(0, boxes.Count).ToArray(), [.. boxes]);
        Assert.Equal([0, 1, 2, 20], TreeQuery(tree, boxes[1], 0.0));
        Assert.Equal([0, 21], TreeQuery(tree, boxes[21], 0.0));
    }

    [Fact]
    public void ZeroVolumeBoxes_MatchBruteForce()
    {
        var boxes = new[]
        {
            Box(0, 0, 0, 0, 0, 0),
            Box(0, 0, 0, 0, 0, 0),
            Box(1, 1, 1, 1, 1, 1),
            Box(0, 0, 0, 1, 0, 0),       // segment
            Box(0, 0, 0, 1, 1, 0),       // flat square
            Box(0.5, 0.5, 0, 0.5, 0.5, 0),
            Box(-0.0, -0.0, -0.0, -0.0, -0.0, -0.0),
            Box(1 + 1e-12, 1, 1, 1 + 1e-12, 1, 1),
            Box(2, 0, 0, 2, 0, 0),
            Box(2.001, 0, 0, 2.001, 0, 0),
        };
        AssertMatchesBruteForce(boxes, [0.0, 1e-12, 0.001, 0.0010000000000000002, 1.0]);
    }

    [Fact]
    public void SeparatedByExactlyTheInflation_MatchesBruteForce()
    {
        var boxes = new[]
        {
            Box(0, 0, 0, 1, 1, 1),
            Box(1.001, 0, 0, 2, 1, 1),
            Box(1.05, 0, 0, 2, 1, 1),
            Box(0, 1.1, 0, 1, 2, 1),
            Box(0, 0, 0.30000000000000004, 1, 1, 2),
            Box(0.1, 0.2, 1.3, 0.4, 0.5, 2),
        };
        AssertMatchesBruteForce(boxes, [0.0, 0.001, 0.05, 0.1, 0.3, 0.30000000000000004]);
    }

    [Fact]
    public void VeryLargeAndVerySmallBoxes_MatchBruteForce()
    {
        var rng = new Random(1234);
        var boxes = new List<IfcBoundingBox>();
        for (int i = 0; i < 300; i++)
        {
            double x = rng.NextDouble() * 1e3, y = rng.NextDouble() * 1e3, z = rng.NextDouble() * 10;
            boxes.Add(Box(x, y, z, x + 1e-9, y + 1e-9, z + 1e-9));
        }
        boxes.Add(Box(-1e6, -1e6, -1e6, 1e6, 1e6, 1e6));
        boxes.Add(Box(0, 0, 0, 1e6, 1e-9, 1e-9));
        boxes.Add(Box(1e6, 1e6, 1e6, 2e6, 2e6, 2e6));
        boxes.Add(Box(1e300, 1e300, 1e300, 1.5e300, 1.5e300, 1.5e300));
        boxes.Add(Box(-1e-300, -1e-300, -1e-300, 1e-300, 1e-300, 1e-300));
        boxes.Add(Box(double.Epsilon, 0, 0, double.Epsilon, 0, 0));
        AssertMatchesBruteForce([.. boxes], [0.0, 1e-9, 0.001, 1e6]);
    }

    [Fact]
    public void InvertedAndInfiniteBoxes_AreKeptAndMatchBruteForce()
    {
        var inf = double.PositiveInfinity;
        var boxes = new[]
        {
            IfcBoundingBox.Empty,
            Box(1, 1, 1, 0, 0, 0),                 // inverted
            Box(0, 0, 0, 1, -1, 1),                // inverted in Y only
            Box(-inf, -inf, -inf, inf, inf, inf),  // everything
            Box(-inf, 0, 0, 0, 1, 1),              // half-infinite
            Box(inf, inf, inf, inf, inf, inf),     // point at +inf
            Box(-inf, -inf, -inf, -inf, -inf, -inf),
            Box(0, 0, 0, 1, 1, 1),
            Box(5, 5, 5, 6, 6, 6),
        };
        AssertMatchesBruteForce(boxes, [0.0, 0.5, inf, -inf, -0.5],
            [Box(-inf, -inf, -inf, inf, inf, inf), Box(0.5, 0.5, 0.5, 0.5, 0.5, 0.5), Box(inf, -inf, inf, -inf, inf, -inf)]);

        var tree = AabbTree.Build(Enumerable.Range(0, boxes.Length).ToArray(), boxes);
        Assert.Equal(boxes.Length, tree.Count);
    }

    [Fact]
    public void NaNBoxes_AreDropped()
    {
        var nan = double.NaN;
        var boxes = new[]
        {
            Box(0, 0, 0, 1, 1, 1),
            Box(nan, 0, 0, 1, 1, 1),
            Box(0, 0, 0, 1, 1, nan),
            Box(nan, nan, nan, nan, nan, nan),
            Box(0.5, 0.5, 0.5, 2, 2, 2),
        };
        var tree = AabbTree.Build(Enumerable.Range(0, boxes.Length).ToArray(), boxes);
        Assert.Equal(2, tree.Count);
        Assert.Equal([0, 4], TreeQuery(tree, Box(0, 0, 0, 1, 1, 1), 0.0));

        // The brute-force predicate never matches a NaN box either.
        AssertMatchesBruteForce(boxes, Inflates);
    }

    [Fact]
    public void NaNQueryOrInflate_ReturnsNothing()
    {
        var boxes = Enumerable.Range(0, 50).Select(i => Box(i, 0, 0, i + 1, 1, 1)).ToArray();
        var tree = AabbTree.Build(Enumerable.Range(0, boxes.Length).ToArray(), boxes);

        Assert.Empty(TreeQuery(tree, boxes[3], double.NaN));
        Assert.Empty(TreeQuery(tree, Box(double.NaN, 0, 0, 5, 1, 1), 0.0));
        Assert.Empty(TreeQuery(tree, Box(0, 0, 0, 5, 1, double.NaN), 0.0));

        // -inf - (-inf) is NaN: an infinite query box with a -inf inflation matches nothing, like brute force.
        var inf = double.PositiveInfinity;
        Assert.Empty(BruteForce(Enumerable.Range(0, boxes.Length).ToArray(), boxes, Box(-inf, 0, 0, inf, 1, 1), -inf));
        Assert.Empty(TreeQuery(tree, Box(-inf, 0, 0, inf, 1, 1), -inf));

        // -inf - inf stays -inf, so the same box with +inf inflation matches everything.
        Assert.Equal(boxes.Length, TreeQuery(tree, Box(-inf, 0, 0, inf, 1, 1), inf).Count);
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 17)]
    [InlineData(3, 64)]
    [InlineData(4, 257)]
    [InlineData(5, 1000)]
    [InlineData(6, 3000)]
    public void RandomBoxes_MatchBruteForce(int seed, int count)
    {
        var rng = new Random(seed);
        var boxes = new IfcBoundingBox[count];
        for (int i = 0; i < count; i++)
        {
            // Sizes spanning several orders of magnitude, coordinates snapped to a coarse grid so that
            // touching and identical boxes are common.
            double size = Math.Pow(10, rng.Next(-4, 2));
            double x = Math.Round(rng.NextDouble() * 50, 1);
            double y = Math.Round(rng.NextDouble() * 50, 1);
            double z = Math.Round(rng.NextDouble() * 10, 1);
            double sx = rng.Next(4) == 0 ? 0 : size * rng.Next(1, 20);
            double sy = rng.Next(4) == 0 ? 0 : size * rng.Next(1, 20);
            double sz = rng.Next(4) == 0 ? 0 : size * rng.Next(1, 20);
            boxes[i] = Box(x, y, z, x + sx, y + sy, z + sz);
        }

        var queries = new List<IfcBoundingBox>();
        for (int i = 0; i < 50; i++)
        {
            double x = rng.NextDouble() * 60 - 5, y = rng.NextDouble() * 60 - 5, z = rng.NextDouble() * 12 - 1;
            queries.Add(Box(x, y, z, x + rng.NextDouble() * 5, y + rng.NextDouble() * 5, z + rng.NextDouble()));
        }

        AssertMatchesBruteForce(boxes, [0.0, 0.001, 0.1, 2.5], queries);
    }

    [Fact]
    public void RandomClusteredAndAlignedBoxes_MatchBruteForce()
    {
        // Building-like data: storeys share Z bands, walls and pipes are long along X or Y.
        var rng = new Random(42);
        var boxes = new List<IfcBoundingBox>();
        for (int storey = 0; storey < 5; storey++)
        {
            double z0 = storey * 3.0;
            for (int i = 0; i < 120; i++)
            {
                double x = rng.Next(0, 40), y = rng.Next(0, 40);
                boxes.Add(rng.Next(3) switch
                {
                    0 => Box(x, y, z0, x + rng.Next(1, 20), y + 0.2, z0 + 3.0),
                    1 => Box(x, y, z0, x + 0.2, y + rng.Next(1, 20), z0 + 3.0),
                    _ => Box(x, y, z0 + 2.5, x + 0.05, y + 0.05, z0 + 2.55),
                });
            }
            boxes.Add(Box(0, 0, z0 - 0.3, 60, 60, z0)); // slab, touching the walls above it
        }
        AssertMatchesBruteForce([.. boxes], [0.0, 0.001, 0.3]);
    }

    [Fact]
    public void LargeInput_BuildsWithinDepthBoundAndMatchesBruteForceSample()
    {
        const int n = 200_000;
        var rng = new Random(7);
        var boxes = new IfcBoundingBox[n];
        var ids = new int[n];
        for (int i = 0; i < n; i++)
        {
            double x = rng.NextDouble() * 1000, y = rng.NextDouble() * 1000, z = rng.NextDouble() * 100;
            double s = rng.NextDouble() * 2;
            boxes[i] = Box(x, y, z, x + s, y + s, z + s);
            ids[i] = i;
        }

        var tree = AabbTree.Build(ids, boxes);
        Assert.Equal(n, tree.Count);

        for (int q = 0; q < 200; q++)
        {
            var query = boxes[rng.Next(n)];
            Assert.Equal(BruteForce(ids, boxes, query, 0.01), TreeQuery(tree, query, 0.01));
        }
    }

    [Fact]
    public void LargeDegenerateInput_IdenticalBoxes_DoesNotOverflow()
    {
        // All keys equal on every axis: the median split must still halve the set.
        const int n = 200_000;
        var boxes = new IfcBoundingBox[n];
        Array.Fill(boxes, Box(0, 0, 0, 1, 1, 1));
        var ids = Enumerable.Range(0, n).ToArray();

        var tree = AabbTree.Build(ids, boxes);
        Assert.Equal(n, tree.Count);

        var results = new List<int>();
        tree.Query(Box(0.5, 0.5, 0.5, 0.5, 0.5, 0.5), 0.0, results);
        Assert.Equal(n, results.Count);
        results.Sort();
        Assert.Equal(ids, results);

        results.Clear();
        tree.Query(Box(2, 2, 2, 3, 3, 3), 0.5, results);
        Assert.Empty(results);
    }

    [Fact]
    public void LargeInput_ConcurrentQueries_MatchSequential()
    {
        const int n = 20_000;
        var rng = new Random(99);
        var boxes = new IfcBoundingBox[n];
        for (int i = 0; i < n; i++)
        {
            double x = rng.NextDouble() * 200, y = rng.NextDouble() * 200, z = rng.NextDouble() * 20;
            boxes[i] = Box(x, y, z, x + 1, y + 1, z + 1);
        }
        var ids = Enumerable.Range(0, n).ToArray();
        var tree = AabbTree.Build(ids, boxes);

        var expected = new List<int>[500];
        for (int q = 0; q < expected.Length; q++) expected[q] = TreeQuery(tree, boxes[q], 0.5);

        var actual = new List<int>[expected.Length];
        Parallel.For(0, expected.Length, q => actual[q] = TreeQuery(tree, boxes[q], 0.5));

        for (int q = 0; q < expected.Length; q++) Assert.Equal(expected[q], actual[q]);
    }
}
