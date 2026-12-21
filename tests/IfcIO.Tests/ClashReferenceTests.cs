using IfcIO.Clash;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

/// <summary>
/// Checks that <see cref="ClashReference"/> reproduces the shipped clash detection and grouping, and that
/// <see cref="ClashReference.FirstDifference"/> reports differences.
/// </summary>
public sealed class ClashReferenceTests
{
    private static (IfcModel A, IfcModel B) CreateModels(int seed)
    {
        var rng = new Random(seed);
        var a = IfcModel.Create("A", IfcSchema.Ifc4);
        var b = IfcModel.Create("B", IfcSchema.Ifc4);
        string[] types = ["IFCWALL", "IFCBEAM", "IFCFLOWSEGMENT"];
        for (int i = 0; i < 40; i++)
        {
            var model = i % 2 == 0 ? a : b;
            model.AddExtrudedRectangle(
                name: $"E{i}",
                xDim: 0.2 + rng.NextDouble() * 3,
                yDim: 0.2 + rng.NextDouble() * 3,
                depth: 0.2 + rng.NextDouble() * 3,
                position: new IfcVector3(Math.Round(rng.NextDouble() * 10, 1), Math.Round(rng.NextDouble() * 10, 1), Math.Round(rng.NextDouble() * 3, 1)),
                ifcType: types[rng.Next(types.Length)]);
        }
        return (a, b);
    }

    [Theory]
    [InlineData(1, 0.0, false)]
    [InlineData(2, 0.001, false)]
    [InlineData(3, 0.05, true)]
    public void DetectClashes_MatchesShippedDetector(int seed, double tolerance, bool excludeSameType)
    {
        var (a, b) = CreateModels(seed);
        var options = new IfcClashOptions { Tolerance = tolerance, ExcludeSameType = excludeSameType };

        var expectedCross = ClashReference.DetectClashes(a, b, options);
        Assert.NotEmpty(expectedCross.Clashes);
        Assert.Null(ClashReference.FirstDifference(expectedCross, IfcClashDetector.DetectClashes(a, b, options)));

        var expectedSelf = ClashReference.DetectClashes(a, options);
        Assert.Null(ClashReference.FirstDifference(expectedSelf, IfcClashDetector.DetectClashes(a, options)));
    }

    [Theory]
    [InlineData(0.5, 2)]
    [InlineData(2.0, 1)]
    [InlineData(0.0, 2)]
    public void GroupByProximity_MatchesShippedGrouper(double clusterDistance, int minGroupSize)
    {
        var (a, b) = CreateModels(4);
        var expected = ClashReference.DetectClashes(a, b);
        var actual = ClashReference.DetectClashes(a, b);
        Assert.Null(ClashReference.FirstDifference(expected, actual));

        // Share the clash objects, as the grouping equivalence tests will.
        actual.Clashes.Clear();
        actual.Clashes.AddRange(expected.Clashes);

        int expectedGroups = ClashReference.GroupByProximity(expected, clusterDistance, "Cluster", minGroupSize);
        int actualGroups = actual.GroupByProximity(clusterDistance, "Cluster", minGroupSize);

        Assert.Equal(expectedGroups, actualGroups);
        Assert.Null(ClashReference.FirstDifference(expected, actual));
    }

    [Fact]
    public void FirstDifference_ReportsChangedFields()
    {
        var (a, b) = CreateModels(5);
        var expected = ClashReference.DetectClashes(a, b);
        Assert.NotEmpty(expected.Clashes);

        var reordered = ClashReference.DetectClashes(a, b);
        reordered.Clashes.Reverse();
        if (reordered.Clashes.Count > 1)
        {
            Assert.NotNull(ClashReference.FirstDifference(expected, reordered));
        }

        var first = expected.Clashes[0];
        var negativeZero = ClashReference.DetectClashes(a, b);
        negativeZero.Clashes[0] = new IfcClashResult
        {
            ElementA = first.ElementA,
            ElementB = first.ElementB,
            ClashPoint = first.ClashPoint,
            Distance = first.Distance == 0.0 ? -0.0 : BitIncrement(first.Distance),
            ClashType = first.ClashType,
        };
        Assert.Contains("Distance", ClashReference.FirstDifference(expected, negativeZero), StringComparison.Ordinal);

        var status = ClashReference.DetectClashes(a, b);
        status.Clashes[0].Status = "Resolved";
        Assert.Contains("Status", ClashReference.FirstDifference(expected, status), StringComparison.Ordinal);

        var missing = ClashReference.DetectClashes(a, b);
        missing.Clashes.RemoveAt(missing.Clashes.Count - 1);
        Assert.Contains("Count", ClashReference.FirstDifference(expected, missing), StringComparison.Ordinal);
    }

    private static double BitIncrement(double value) => Math.BitIncrement(value);
}
