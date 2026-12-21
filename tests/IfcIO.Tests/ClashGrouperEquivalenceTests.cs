using IfcIO.Clash;
using IfcIO.Geometry;
using IfcIO.Model;
using Xunit;

namespace IfcIO.Tests;

/// <summary>
/// Checks that the indexed <see cref="IfcClashGrouper.GroupByProximity"/> produces exactly what the all-pairs loop in
/// <see cref="ClashReference"/> produces: the same clusters, group order, names, member order, descriptions and
/// remaining clashes, including at the closed distance threshold and for degenerate cluster distances.
/// </summary>
public sealed class ClashGrouperEquivalenceTests
{
    private static readonly IfcElement[] Elements =
    [
        new() { Id = 1, Name = "Pipe", IfcType = "IFCFLOWSEGMENT", GlobalId = "G-PIPE" },
        new() { Id = 2, Name = "Beam", IfcType = "IFCBEAM", GlobalId = "G-BEAM" },
        new() { Id = 3, Name = "Wall", IfcType = "IFCWALL", GlobalId = "G-WALL" },
        new() { Id = 4, Name = "Column", IfcType = "IFCCOLUMN", GlobalId = "G-COLUMN" },
    ];

    public static TheoryData<double> ClusterDistances => new()
    {
        0.0, -0.0, 0.25, 1.0, -1.0, 5.0,
        double.NaN, double.PositiveInfinity, double.NegativeInfinity,
        double.Epsilon, 1e-200, 1e-160, 1e-150, 1e-140, 1e-100,
        1e154, 1e155, 1e200, double.MaxValue,
    };

    public static TheoryData<int> MinGroupSizes => new() { int.MinValue, -1, 0, 1, 2, 3, 100, int.MaxValue };

    // ---- builders -----------------------------------------------------------------------------

    private static IfcVector3 P(double x, double y, double z) => new(x, y, z);

    /// <summary>Clashes at the given points; status, grid location and elements vary so the group metadata is checked too.</summary>
    private static List<IfcClashResult> MakeClashes(List<IfcVector3> points)
    {
        var clashes = new List<IfcClashResult>(points.Count);
        for (int i = 0; i < points.Count; i++)
        {
            clashes.Add(new IfcClashResult
            {
                ElementA = Elements[i % Elements.Length],
                ElementB = Elements[(i * 3 + 1) % Elements.Length],
                ClashPoint = points[i],
                Distance = -0.001 * (i % 17),
                Status = i % 3 == 0 ? "Resolved" : "Active",
                GridLocation = i % 5 == 0 ? null : $"G{i % 5}",
            });
        }
        return clashes;
    }

    /// <summary>A report over <paramref name="clashes"/>. Reports share the clash objects, as two runs over one detection would.</summary>
    private static IfcClashReport NewReport(IEnumerable<IfcClashResult> clashes)
    {
        var report = new IfcClashReport { ModelAName = "A", ModelBName = "B", Tolerance = 0.01 };
        report.Clashes.AddRange(clashes);
        return report;
    }

    /// <summary>Groups one report with the reference and one with the shipped grouper and requires identical results.</summary>
    private static IfcClashReport AssertSameGrouping(
        List<IfcClashResult> clashes,
        double clusterDistance,
        int minGroupSize = 2,
        string prefix = "Cluster")
    {
        var expected = NewReport(clashes);
        var actual = NewReport(clashes);

        int expectedGroups = ClashReference.GroupByProximity(expected, clusterDistance, prefix, minGroupSize);
        int actualGroups = actual.GroupByProximity(clusterDistance, prefix, minGroupSize);

        Assert.Equal(expectedGroups, actualGroups);
        Assert.Equal(expectedGroups, actual.Groups.Count);
        Assert.Null(ClashReference.FirstDifference(expected, actual));
        return actual;
    }

    /// <summary>Groups are ordered by their smallest member and members keep their report order.</summary>
    private static void AssertDeterministicOrder(IfcClashReport report, List<IfcClashResult> original)
    {
        var position = new Dictionary<IfcClashResult, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < original.Count; i++) position[original[i]] = i;

        int previousFirst = -1;
        foreach (var group in report.Groups)
        {
            int previous = -1;
            foreach (var clash in group.Clashes)
            {
                int index = position[clash];
                Assert.True(index > previous, "Group members must keep their report order.");
                previous = index;
            }

            int first = position[group.Clashes[0]];
            Assert.True(first > previousFirst, "Groups must be ordered by their first member.");
            previousFirst = first;
        }
    }

    private static double Gauss(Random rng)
    {
        double u = 1.0 - rng.NextDouble();
        double v = rng.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u)) * Math.Cos(2.0 * Math.PI * v);
    }

    /// <summary>Gaussian blobs, so clusters of every size, chains and isolated outliers occur together.</summary>
    private static List<IfcVector3> BlobPoints(int seed, int blobs, int pointsPerBlob, double extent, double sigma, double offset = 0.0)
    {
        var rng = new Random(seed);
        var points = new List<IfcVector3>(blobs * pointsPerBlob);
        for (int b = 0; b < blobs; b++)
        {
            double cx = offset + rng.NextDouble() * extent;
            double cy = offset + rng.NextDouble() * extent;
            double cz = offset + rng.NextDouble() * extent;
            double s = sigma * (0.3 + rng.NextDouble() * 1.4);
            for (int k = 0; k < pointsPerBlob; k++)
            {
                points.Add(P(cx + Gauss(rng) * s, cy + Gauss(rng) * s, cz + Gauss(rng) * s));
            }
        }

        // Shuffle so that the members of one cluster are not contiguous in the report.
        for (int i = points.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (points[i], points[j]) = (points[j], points[i]);
        }
        return points;
    }

    // ---- sparse, dense, single cluster --------------------------------------------------------

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 2)]
    [InlineData(3, 1)]
    [InlineData(4, 3)]
    public void Sparse_PairsFarFromEachOther_GroupLikeTheReference(int seed, int minGroupSize)
    {
        var rng = new Random(seed);
        var points = new List<IfcVector3>();
        int pairs = 0;
        int singles = 0;

        // Sites are 10 m apart; a pair is 0.3 m wide, so with a distance of 1 only the pairs cluster.
        for (int x = 0; x < 20; x++)
        {
            for (int y = 0; y < 20; y++)
            {
                for (int z = 0; z < 5; z++)
                {
                    var site = P(x * 10.0, y * 10.0, z * 10.0);
                    points.Add(site);
                    if (rng.NextDouble() < 0.15)
                    {
                        double a = rng.NextDouble() * 2.0 * Math.PI;
                        points.Add(P(site.X + 0.3 * Math.Cos(a), site.Y + 0.3 * Math.Sin(a), site.Z));
                        pairs++;
                    }
                    else
                    {
                        singles++;
                    }
                }
            }
        }

        // The site and its partner are not neighbours in the report.
        for (int i = points.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (points[i], points[j]) = (points[j], points[i]);
        }

        var clashes = MakeClashes(points);
        var report = AssertSameGrouping(clashes, 1.0, minGroupSize);

        if (minGroupSize == 2)
        {
            // An independent check: exactly the pairs became groups.
            Assert.True(pairs > 100);
            Assert.Equal(pairs, report.Groups.Count);
            Assert.All(report.Groups, g => Assert.Equal(2, g.Clashes.Count));
            Assert.Equal(singles, report.Clashes.Count);
        }
        else if (minGroupSize == 1)
        {
            Assert.Equal(pairs + singles, report.Groups.Count);
            Assert.Empty(report.Clashes);
        }

        AssertDeterministicOrder(report, clashes);
    }

    [Theory]
    [InlineData(11, 0.25)]
    [InlineData(12, 0.35)]
    [InlineData(13, 0.5)]
    public void Dense_OverlappingBlobs_GroupLikeTheReference(int seed, double clusterDistance)
    {
        var clashes = MakeClashes(BlobPoints(seed, blobs: 60, pointsPerBlob: 150, extent: 40.0, sigma: 0.5));

        var report = AssertSameGrouping(clashes, clusterDistance);

        // Not vacuous: several clusters of different sizes, and some clashes left outside any group.
        Assert.True(report.Groups.Count > 5, $"expected several groups, got {report.Groups.Count}");
        Assert.NotEmpty(report.Clashes);
        Assert.True(report.Groups.Select(g => g.Clashes.Count).Distinct().Count() > 3);
        AssertDeterministicOrder(report, clashes);
    }

    [Theory]
    [InlineData(21, 0.1)]
    [InlineData(22, 0.3)]
    public void Dense_EveryClashHasManyNeighbours_GroupLikeTheReference(int seed, double clusterDistance)
    {
        // Few, tight blobs: most points have dozens of neighbours inside the radius.
        var clashes = MakeClashes(BlobPoints(seed, blobs: 8, pointsPerBlob: 400, extent: 6.0, sigma: 0.15));

        var report = AssertSameGrouping(clashes, clusterDistance, minGroupSize: 1);

        Assert.True(report.Groups.Count >= 2);
        AssertDeterministicOrder(report, clashes);
    }

    [Fact]
    public void SingleCluster_PointsInOneCube_FormOneGroup()
    {
        var rng = new Random(31);
        var points = Enumerable.Range(0, 1000).Select(_ => P(rng.NextDouble(), rng.NextDouble(), rng.NextDouble())).ToList();
        var clashes = MakeClashes(points);

        // Every pair is at most sqrt(3) apart, so one cluster at distance 2.
        var report = AssertSameGrouping(clashes, 2.0);

        var group = Assert.Single(report.Groups);
        Assert.Equal(1000, group.Clashes.Count);
        Assert.Empty(report.Clashes);
        Assert.Equal("Cluster 1", group.Name);
        Assert.Equal(clashes[0].Status, group.Status);
        Assert.Equal(clashes[0].GridLocation, group.GridLocation);
        Assert.Equal(clashes, group.Clashes);
    }

    [Fact]
    public void SingleCluster_ChainWhereEveryLinkIsExactlyTheDistance_FormsOneGroup()
    {
        // 0.5 is exact in binary, so every neighbour in the chain is at exactly the closed threshold.
        var points = Enumerable.Range(0, 2000).Select(i => P(i * 0.5, 3.0, -1.0)).ToList();
        // The report order is not the chain order.
        var rng = new Random(32);
        for (int i = points.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (points[i], points[j]) = (points[j], points[i]);
        }
        var clashes = MakeClashes(points);

        var report = AssertSameGrouping(clashes, 0.5);

        var group = Assert.Single(report.Groups);
        Assert.Equal(2000, group.Clashes.Count);
        Assert.Empty(report.Clashes);
        Assert.Equal(clashes, group.Clashes);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1e-9)]
    [InlineData(1.0)]
    public void SingleCluster_IdenticalPoints_FormOneGroup(double clusterDistance)
    {
        var clashes = MakeClashes(Enumerable.Repeat(P(12.5, -3.0, 7.0), 500).ToList());

        var report = AssertSameGrouping(clashes, clusterDistance);

        var group = Assert.Single(report.Groups);
        Assert.Equal(500, group.Clashes.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void SmallReports_EmptyAndSingleClash(int count)
    {
        var clashes = MakeClashes(Enumerable.Range(0, count).Select(i => P(i, 0, 0)).ToList());

        foreach (int minGroupSize in new[] { 0, 1, 2 })
        {
            var report = AssertSameGrouping(clashes, 1.0, minGroupSize);

            // A single clash is a group of one only when groups of one are allowed.
            Assert.Equal(count == 1 && minGroupSize <= 1 ? 1 : 0, report.Groups.Count);
        }
    }

    // ---- the closed threshold -----------------------------------------------------------------

    [Fact]
    public void Threshold_DistanceExactlyEqualToClusterDistance_IsGrouped()
    {
        // 3-4-5: the squared distance 25 is exactly the squared threshold.
        var clashes = MakeClashes([P(0, 0, 0), P(3, 4, 0)]);

        var report = AssertSameGrouping(clashes, 5.0);

        var group = Assert.Single(report.Groups);
        Assert.Equal(2, group.Clashes.Count);
        Assert.Empty(report.Clashes);
    }

    [Fact]
    public void Threshold_DistanceJustAboveClusterDistance_IsNotGrouped()
    {
        var clashes = MakeClashes([P(0, 0, 0), P(3, 4, 0)]);

        var report = AssertSameGrouping(clashes, Math.BitDecrement(5.0));

        Assert.Empty(report.Groups);
        Assert.Equal(2, report.Clashes.Count);
    }

    [Fact]
    public void Threshold_DistanceJustBelowClusterDistance_IsGrouped()
    {
        var clashes = MakeClashes([P(0, 0, 0), P(3, 4, 0)]);

        var report = AssertSameGrouping(clashes, Math.BitIncrement(5.0));

        Assert.Single(report.Groups);
    }

    [Theory]
    [InlineData(0.5, 0.0, 0.0)]
    [InlineData(0.0, -0.5, 0.0)]
    [InlineData(0.0, 0.0, 0.5)]
    [InlineData(0.3, 0.4, 0.0)]
    [InlineData(1.0, 2.0, 2.0)]
    public void Threshold_ExactSquares_AreGroupedWhenEqualAndNotWhenJustOver(double dx, double dy, double dz)
    {
        var origin = P(10.0, 20.0, 30.0);
        var other = P(origin.X + dx, origin.Y + dy, origin.Z + dz);
        var clashes = MakeClashes([origin, other]);

        // The squared distance as the grouper computes it, and a threshold whose square is that value when it can be.
        double actualSq = (origin.X - other.X) * (origin.X - other.X)
            + (origin.Y - other.Y) * (origin.Y - other.Y)
            + (origin.Z - other.Z) * (origin.Z - other.Z);
        double distance = Math.Sqrt(actualSq);

        var atDistance = AssertSameGrouping(clashes, distance);
        var beyond = AssertSameGrouping(clashes, Math.BitDecrement(Math.BitDecrement(distance)));
        var inside = AssertSameGrouping(clashes, Math.BitIncrement(Math.BitIncrement(distance)));

        // 0.3-0.4-0.5 does not square exactly, so for it only the comparison with the reference is checked.
        if (distance * distance == actualSq)
        {
            Assert.Single(atDistance.Groups);
            Assert.Single(inside.Groups);
            Assert.Empty(beyond.Groups);
        }
    }

    [Theory]
    [InlineData(41)]
    [InlineData(42)]
    public void Threshold_PairsAtTheDistanceWithinOneUlp_MatchTheReference(int seed)
    {
        // Pairs whose separation is the cluster distance stepped by a few ulp (along one axis, or along (1, 2, 2) / 3),
        // so the rounded squared distance falls on both sides of the squared threshold. The pairs are 1000 m apart.
        var rng = new Random(seed);
        foreach (double clusterDistance in new[] { 0.1, 0.3, 0.7, 1.0, 1.7, 3.0, 1e-3, 123.456 })
        {
            var points = new List<IfcVector3>();
            for (int i = 0; i < 600; i++)
            {
                double offset = clusterDistance;
                for (int step = rng.Next(4); step > 0; step--)
                {
                    offset = rng.Next(2) == 0 ? Math.BitIncrement(offset) : Math.BitDecrement(offset);
                }

                var a = P(i * 1000.0 + rng.NextDouble(), rng.NextDouble() * 50.0, rng.NextDouble() * 50.0);

                // b = a + offset is itself rounded, which is what makes the pair borderline.
                var b = (i % 4) switch
                {
                    0 => P(a.X + offset, a.Y, a.Z),
                    1 => P(a.X, a.Y + offset, a.Z),
                    2 => P(a.X, a.Y, a.Z - offset),
                    _ => P(a.X + offset / 3.0, a.Y - offset * 2.0 / 3.0, a.Z + offset * 2.0 / 3.0),
                };
                points.Add(a);
                points.Add(b);
            }

            var clashes = MakeClashes(points);
            var report = AssertSameGrouping(clashes, clusterDistance);

            // Both sides of the threshold occur, so the check is not trivially all-or-nothing.
            Assert.InRange(report.Groups.Count, 1, 599);
        }
    }

    [Fact]
    public void Threshold_PairsWhoseSeparationIsExactlyTheDistance_AreAllGrouped()
    {
        // Points on a 0.125 lattice: every neighbour at 0.125, 0.25, 0.5 or 1 is an exact tie.
        var rng = new Random(43);
        var points = Enumerable.Range(0, 3000)
            .Select(_ => P(rng.Next(0, 49) * 0.125, rng.Next(0, 49) * 0.125, rng.Next(0, 9) * 0.125))
            .ToList();
        var clashes = MakeClashes(points);

        foreach (double clusterDistance in new[] { 0.0, 0.125, 0.25, 0.5, 1.0, 1.5 })
        {
            var report = AssertSameGrouping(clashes, clusterDistance);
            AssertDeterministicOrder(report, clashes);
        }
    }

    // ---- degenerate parameters and points -----------------------------------------------------

    /// <summary>Finite and non-finite points, duplicates, +0 and -0, and separations that underflow when squared.</summary>
    private static List<IfcVector3> NastyPoints(int seed)
    {
        var rng = new Random(seed);
        var points = new List<IfcVector3>
        {
            P(0, 0, 0), P(-0.0, 0, -0.0), P(1e-170, 0, 0), P(1e-170, 1e-170, 1e-170), P(2e-170, 0, -1e-170),
            P(1e-145, 0, 0), P(1e-100, 0, 0), P(1e-300, 0, 0), P(double.Epsilon, double.Epsilon, 0),
            P(1e-139, 0, 0), P(1e-141, 0, 0),
            P(3, 4, 0), P(5, 0, 0), P(0, 5, 0),
            P(double.NaN, 0, 0), P(0, double.NaN, 0), P(0, 0, double.NaN), P(double.NaN, double.NaN, double.NaN),
            P(double.PositiveInfinity, 0, 0), P(0, double.NegativeInfinity, 0), P(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity),
            P(double.PositiveInfinity, 0, 0), P(1e300, 0, 0), P(-1e300, 0, 0), P(1e308, 1e308, 1e308), P(-1e308, 0, 0),
            P(double.MaxValue, 0, 0), P(-double.MaxValue, 0, 0), P(1e154, 0, 0), P(1e155, 1e155, 0),
        };

        for (int i = 0; i < 300; i++)
        {
            double scale = rng.Next(5) switch { 0 => 1e-170, 1 => 1e-3, 2 => 1.0, 3 => 10.0, _ => 1e150 };
            points.Add(P(rng.Next(-3, 4) * scale, rng.Next(-3, 4) * scale, rng.Next(-1, 2) * scale));
        }

        for (int i = points.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (points[i], points[j]) = (points[j], points[i]);
        }
        return points;
    }

    [Theory]
    [MemberData(nameof(ClusterDistances))]
    public void ClusterDistance_Degenerate_MatchesTheReference(double clusterDistance)
    {
        foreach (int seed in new[] { 51, 52, 53 })
        {
            var clashes = MakeClashes(NastyPoints(seed));
            foreach (int minGroupSize in new[] { 1, 2 })
            {
                AssertSameGrouping(clashes, clusterDistance, minGroupSize);
            }
        }
    }

    [Theory]
    [MemberData(nameof(ClusterDistances))]
    public void ClusterDistance_OrdinaryPoints_MatchTheReference(double clusterDistance)
    {
        var clashes = MakeClashes(BlobPoints(54, blobs: 20, pointsPerBlob: 60, extent: 20.0, sigma: 0.4));
        AssertSameGrouping(clashes, clusterDistance);
    }

    [Fact]
    public void ClusterDistance_Zero_GroupsOnlyCoincidentPoints()
    {
        var clashes = MakeClashes(
        [
            P(1, 2, 3), P(1, 2, 3), P(1, 2, 3.0000000000000004), P(-0.0, 0, 0), P(0, 0, 0), P(0, 0, 1e-200), P(5, 5, 5),
            P(0, 0, 1.4e-162), P(1e-162, 1e-162, 1e-162), P(0, 0, 3e-162),
        ]);

        var report = AssertSameGrouping(clashes, 0.0);

        // (1,2,3) twice, and the +0/-0 pair together with the points whose squared offsets (up to 1.4e-162
        // per axis) all round to zero. (0,0,3e-162) is just far enough that its square no longer rounds to zero.
        Assert.Equal(2, report.Groups.Count);
        Assert.Equal([clashes[0], clashes[1]], report.Groups[0].Clashes);
        Assert.Equal([clashes[3], clashes[4], clashes[5], clashes[7], clashes[8]], report.Groups[1].Clashes);
        Assert.Equal([clashes[2], clashes[6], clashes[9]], report.Clashes);
    }

    [Fact]
    public void ClusterDistance_Negative_BehavesLikeItsMagnitude()
    {
        var clashes = MakeClashes([P(0, 0, 0), P(3, 4, 0), P(30, 0, 0)]);

        var negative = AssertSameGrouping(clashes, -5.0);
        var positive = AssertSameGrouping(clashes, 5.0);

        // Only the description differs, because it prints the distance as given.
        Assert.Equal(positive.Groups.Count, negative.Groups.Count);
        Assert.Equal(positive.Groups[0].Clashes, negative.Groups[0].Clashes);
        Assert.Equal(positive.Clashes, negative.Clashes);
        Assert.Single(negative.Groups);
    }

    [Fact]
    public void ClusterDistance_NaN_GroupsNothing()
    {
        var clashes = MakeClashes([P(0, 0, 0), P(0, 0, 0), P(1, 1, 1)]);

        var report = AssertSameGrouping(clashes, double.NaN);

        Assert.Empty(report.Groups);
        Assert.Equal(3, report.Clashes.Count);
    }

    [Theory]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(1e200)]
    public void ClusterDistance_Infinite_JoinsEveryPointExceptNaNOnes(double clusterDistance)
    {
        // With an infinite squared threshold every pair is a neighbour unless its distance is NaN, so infinite
        // points join the finite ones (the all-pairs loop is kept for this degenerate parameter).
        var clashes = MakeClashes(
        [
            P(0, 0, 0), P(1e10, 0, 0), P(double.PositiveInfinity, 0, 0), P(0, double.NegativeInfinity, 0),
            P(double.NaN, 0, 0), P(-5, 7, 9),
        ]);

        var report = AssertSameGrouping(clashes, clusterDistance);

        var group = Assert.Single(report.Groups);
        Assert.Equal([clashes[0], clashes[1], clashes[2], clashes[3], clashes[5]], group.Clashes);
        Assert.Equal([clashes[4]], report.Clashes);
    }

    [Fact]
    public void ClusterDistance_Finite_NeverGroupsNonFinitePoints()
    {
        var clashes = MakeClashes(
        [
            P(double.PositiveInfinity, 0, 0), P(double.PositiveInfinity, 0, 0), P(double.NaN, 0, 0), P(double.NaN, 0, 0),
            P(0, double.NegativeInfinity, 0), P(0, double.NegativeInfinity, 0), P(1, 1, 1), P(1, 1, 1.5),
        ]);

        var report = AssertSameGrouping(clashes, 1.0);

        var group = Assert.Single(report.Groups);
        Assert.Equal([clashes[6], clashes[7]], group.Clashes);
        Assert.Equal(6, report.Clashes.Count);
    }

    [Fact]
    public void ClusterDistance_SmallerThanEveryGap_GroupsNothing()
    {
        // 1e-200 squares to zero, so only coincident points (or ones closer than about 1e-162) group.
        var clashes = MakeClashes(Enumerable.Range(0, 100).Select(i => P(i * 1e-100, 0, 0)).ToList());

        var report = AssertSameGrouping(clashes, 1e-200);

        Assert.Empty(report.Groups);
    }

    // ---- minGroupSize, prefix and existing groups ---------------------------------------------

    [Theory]
    [MemberData(nameof(MinGroupSizes))]
    public void MinGroupSize_MatchesTheReference(int minGroupSize)
    {
        var clashes = MakeClashes(BlobPoints(61, blobs: 25, pointsPerBlob: 20, extent: 15.0, sigma: 0.4));

        var report = AssertSameGrouping(clashes, 0.3, minGroupSize);

        if (minGroupSize >= 3 && minGroupSize <= 100)
        {
            Assert.All(report.Groups, g => Assert.True(g.Clashes.Count >= minGroupSize));
        }
        if (minGroupSize == int.MaxValue)
        {
            Assert.Empty(report.Groups);
        }
    }

    [Fact]
    public void MinGroupSize_BelowTwo_MakesSingletonGroups()
    {
        var clashes = MakeClashes([P(0, 0, 0), P(0.5, 0, 0), P(100, 0, 0), P(200, 0, 0)]);

        var report = AssertSameGrouping(clashes, 1.0, minGroupSize: 1);

        Assert.Equal(3, report.Groups.Count);
        Assert.Equal(["Cluster 1", "Cluster 2", "Cluster 3"], report.Groups.Select(g => g.Name));
        Assert.Equal([2, 1, 1], report.Groups.Select(g => g.Clashes.Count));
        Assert.Empty(report.Clashes);
    }

    [Fact]
    public void GroupingTwice_ContinuesTheGroupNumbering()
    {
        var clashes = MakeClashes(BlobPoints(62, blobs: 30, pointsPerBlob: 25, extent: 12.0, sigma: 0.35));
        var expected = NewReport(clashes);
        var actual = NewReport(clashes);

        // Tight clusters first, then what is left with a wider distance and another prefix.
        Assert.Equal(
            ClashReference.GroupByProximity(expected, 0.2, "Tight", 3),
            actual.GroupByProximity(0.2, "Tight", 3));
        Assert.Equal(
            ClashReference.GroupByProximity(expected, 0.8, "Wide", 2),
            actual.GroupByProximity(0.8, "Wide", 2));

        Assert.Null(ClashReference.FirstDifference(expected, actual));
        Assert.NotEmpty(actual.Groups);
        Assert.Contains(actual.Groups, g => g.Name.StartsWith("Wide ", StringComparison.Ordinal));
    }

    // ---- scale --------------------------------------------------------------------------------

    [Theory]
    [InlineData(71, 0.3)]
    [InlineData(72, 0.6)]
    public void LargeReport_TenThousandClashes_MatchesTheReference(int seed, double clusterDistance)
    {
        var points = BlobPoints(seed, blobs: 250, pointsPerBlob: 48, extent: 120.0, sigma: 0.6);
        Assert.True(points.Count >= 10_000);
        var clashes = MakeClashes(points);

        var report = AssertSameGrouping(clashes, clusterDistance);

        Assert.True(report.Groups.Count > 20);
        AssertDeterministicOrder(report, clashes);
    }

    [Fact]
    public void LargeReport_FarFromTheOrigin_MatchesTheReference()
    {
        // Map coordinates: millimetre-scale gaps survive at 4.5e6 only as a few ulp, so the rounding of the
        // differences decides borderline pairs.
        var rng = new Random(73);
        var points = Enumerable.Range(0, 5000)
            .Select(_ => P(
                4_500_000.0 + Math.Round(rng.NextDouble() * 30.0, 3),
                5_500_000.0 + Math.Round(rng.NextDouble() * 30.0, 3),
                Math.Round(rng.NextDouble() * 3.0, 3)))
            .ToList();
        var clashes = MakeClashes(points);

        foreach (double clusterDistance in new[] { 0.1, 0.25, 0.5, 1.0 })
        {
            AssertSameGrouping(clashes, clusterDistance);
        }
    }

    [Fact]
    public void LargeReport_OneLongChain_IsOneGroup()
    {
        var points = Enumerable.Range(0, 20_000).Select(i => P(i * 0.25, 1.0, -2.0)).ToList();
        var rng = new Random(74);
        for (int i = points.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (points[i], points[j]) = (points[j], points[i]);
        }
        var clashes = MakeClashes(points);

        var report = AssertSameGrouping(clashes, 0.25);

        Assert.Single(report.Groups);
    }

    [Fact]
    public void LargeReport_ManyCoincidentPoints_IsOneGroup()
    {
        var clashes = MakeClashes(Enumerable.Repeat(P(1.0, 2.0, 3.0), 12_000).ToList());

        var report = AssertSameGrouping(clashes, 0.0);

        var group = Assert.Single(report.Groups);
        Assert.Equal(12_000, group.Clashes.Count);
    }
}
