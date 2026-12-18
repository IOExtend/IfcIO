using IfcIO.Clash;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

/// <summary>
/// Checks that the indexed element broad phase in <see cref="IfcClashDetector.DetectClashes(IfcModel, IfcModel, IfcClashOptions?)"/>
/// and <see cref="IfcClashDetector.DetectClashes(IfcModel, IfcClashOptions?)"/> returns exactly what the all-pairs loop in
/// <see cref="ClashReference"/> returns: the same clashes, in the same order, with bit-identical values.
/// </summary>
public sealed class ClashBroadPhaseEquivalenceTests
{
    private static readonly string[] Types = ["IFCWALL", "IFCBEAM", "IFCCOLUMN", "IFCFLOWSEGMENT"];

    public static TheoryData<double> Tolerances => new() { 0.0, 0.001, 0.05, double.NaN, double.PositiveInfinity, -1.0 };

    // ---- builders -----------------------------------------------------------------------------

    private static IfcVector3 V(double x, double y, double z) => new(x, y, z);

    /// <summary>A closed box mesh (12 triangles) whose stored bounding box is <paramref name="declared"/>, or the vertex box.</summary>
    private static IfcMesh BoxMesh(IfcVector3 min, IfcVector3 max, IfcBoundingBox? declared = null)
    {
        IfcVector3[] v =
        [
            V(min.X, min.Y, min.Z), V(max.X, min.Y, min.Z), V(max.X, max.Y, min.Z), V(min.X, max.Y, min.Z),
            V(min.X, min.Y, max.Z), V(max.X, min.Y, max.Z), V(max.X, max.Y, max.Z), V(min.X, max.Y, max.Z),
        ];
        int[] indices =
        [
            0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7,
            0, 1, 5, 0, 5, 4, 3, 7, 6, 3, 6, 2,
            0, 4, 7, 0, 7, 3, 1, 2, 6, 1, 6, 5,
        ];
        return new IfcMesh
        {
            Vertices = v,
            Indices = indices,
            BoundingBox = declared ?? new IfcBoundingBox(min, max),
        };
    }

    private static IfcElement Add(IfcModel model, IfcBuildingStorey storey, string name, string type, IfcMesh mesh)
    {
        var element = new IfcElement { Id = 0, Name = name, IfcType = type, Mesh = mesh };
        model.AddElement(element, storey);
        return element;
    }

    /// <summary>
    /// A seeded model with <paramref name="count"/> elements of very different sizes on a coarse grid (so many touch
    /// exactly), plus elements with a stored box that differs from the vertices, an empty or default box, and duplicates.
    /// </summary>
    private static IfcModel CreateModel(int seed, string name, int count, string[] storeyNames)
    {
        var rng = new Random(seed);
        var model = IfcModel.Create(name, IfcSchema.Ifc4);
        var storeys = storeyNames.Select((s, k) => model.AddStorey(s, 3.0 * k)).ToArray();

        double Grid(double max) => Math.Round(rng.NextDouble() * max * 8) / 8;

        var meshes = new List<IfcMesh>();
        for (int i = 0; i < count; i++)
        {
            var storey = storeys[rng.Next(storeys.Length)];
            string type = Types[rng.Next(Types.Length)];
            int kind = rng.Next(100);

            if (kind < 5 && meshes.Count > 0)
            {
                // Duplicate: another element sharing an existing mesh instance.
                Add(model, storey, $"{name}{i}-dup", type, meshes[rng.Next(meshes.Count)]);
                continue;
            }

            IfcVector3 size = kind switch
            {
                < 20 => V(0.001 + rng.NextDouble() * 0.05, 0.001 + rng.NextDouble() * 0.05, 0.001 + rng.NextDouble() * 0.05),
                < 30 => V(10 + rng.NextDouble() * 30, 0.2 + rng.NextDouble() * 10, 0.2 + rng.NextDouble() * 0.3),
                _ => V(Grid(3) + 0.125, Grid(3) + 0.125, Grid(3) + 0.125),
            };
            var min = V(Grid(30), Grid(30), Grid(6));
            var max = min + size;

            IfcBoundingBox? declared = (kind % 10) switch
            {
                // Stored box shrunk away from the vertices: the broad phase must use it verbatim.
                0 => new IfcBoundingBox(min + size * 0.25, max - size * 0.25),
                // Stored box shifted.
                1 => new IfcBoundingBox(min + V(0.5, 0, 0), max + V(0.5, 0, 0)),
                // Empty (inverted) box: skipped on both sides.
                2 when kind < 60 => new IfcBoundingBox(max, min),
                // Default box (0,0,0)-(0,0,0): not empty, a point at the origin.
                3 when kind < 60 => default(IfcBoundingBox),
                _ => null,
            };

            var mesh = BoxMesh(min, max, declared);
            meshes.Add(mesh);
            Add(model, storey, $"{name}{i}", type, mesh);

            if (kind % 17 == 0)
            {
                // Duplicate geometry in a separate mesh instance.
                Add(model, storey, $"{name}{i}-copy", type, BoxMesh(min, max, declared));
            }
        }
        return model;
    }

    /// <summary>
    /// Adds element pairs whose meshes interpenetrate but whose stored boxes are separated along X by exactly
    /// <c>gap</c>, and by the next double above it, in both index orders. Whether such a pair clashes is decided by
    /// the broad phase alone.
    /// </summary>
    private static void AddGapPairs(IfcModel model, double gap, double originY)
    {
        var storey = model.Storeys[0];
        double x = 100;
        foreach (bool justAbove in new[] { false, true })
        {
            foreach (bool lowFirst in new[] { true, false })
            {
                var lowMin = V(x, originY, 0);
                var lowMax = V(x + 1, originY + 1, 1);
                double boundary = lowMax.X + gap;
                if (justAbove) boundary = Math.BitIncrement(boundary);

                var lowMesh = BoxMesh(lowMin, lowMax);
                var highMesh = BoxMesh(
                    V(x + 0.5, originY + 0.25, 0.25),
                    V(x + 1.5, originY + 0.75, 0.75),
                    new IfcBoundingBox(V(boundary, originY + 0.25, 0.25), V(boundary + 1, originY + 0.75, 0.75)));

                if (lowFirst)
                {
                    Add(model, storey, $"gap{x}-low", "IFCWALL", lowMesh);
                    Add(model, storey, $"gap{x}-high", "IFCBEAM", highMesh);
                }
                else
                {
                    Add(model, storey, $"gap{x}-high", "IFCBEAM", highMesh);
                    Add(model, storey, $"gap{x}-low", "IFCWALL", lowMesh);
                }
                x += 10;
            }
        }
    }

    private static void AssertSame(IfcClashReport expected, IfcClashReport actual)
    {
        string? difference = ClashReference.FirstDifference(expected, actual);
        Assert.True(difference is null, difference);
    }

    // ---- tests --------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Tolerances))]
    public void SelfClash_MatchesAllPairs(double tolerance)
    {
        foreach (int seed in new[] { 11, 12 })
        {
            var model = CreateModel(seed, "S", 300, ["Level 1", "Level 2", "Level 3"]);
            AddGapPairs(model, double.IsFinite(tolerance) ? Math.Max(0, tolerance) : 0.05, 0);

            foreach (var (sameType, sameStorey) in new[] { (false, false), (true, false), (false, true), (true, true) })
            {
                var options = new IfcClashOptions
                {
                    Tolerance = tolerance,
                    ExcludeSameType = sameType,
                    ExcludeSameStorey = sameStorey,
                    ClashType = IfcClashType.Clearance,
                };

                var expected = ClashReference.DetectClashes(model, options);
                var actual = IfcClashDetector.DetectClashes(model, options);
                AssertSame(expected, actual);

                if (double.IsNaN(tolerance)) Assert.Empty(actual.Clashes);
                else Assert.NotEmpty(actual.Clashes);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Tolerances))]
    public void CrossClash_MatchesAllPairs(double tolerance)
    {
        foreach (int seed in new[] { 21, 22 })
        {
            // Storey names overlap case-insensitively across the models ("Level 1" / "LEVEL 1").
            var a = CreateModel(seed, "A", 250, ["Level 1", "Level 2"]);
            var b = CreateModel(seed + 100, "B", 250, ["LEVEL 1", "Level 3"]);
            double gap = double.IsFinite(tolerance) ? Math.Max(0, tolerance) : 0.05;
            AddGapPairs(a, gap, 0);
            AddGapPairs(b, gap, 0);

            foreach (var (sameType, sameStorey) in new[] { (false, false), (true, false), (false, true), (true, true) })
            {
                var options = new IfcClashOptions
                {
                    Tolerance = tolerance,
                    ExcludeSameType = sameType,
                    ExcludeSameStorey = sameStorey,
                };

                var expected = ClashReference.DetectClashes(a, b, options);
                var actual = IfcClashDetector.DetectClashes(a, b, options);
                AssertSame(expected, actual);

                if (double.IsNaN(tolerance)) Assert.Empty(actual.Clashes);
                else Assert.NotEmpty(actual.Clashes);

                // Swapping the models changes which side is inflated.
                AssertSame(ClashReference.DetectClashes(b, a, options), IfcClashDetector.DetectClashes(b, a, options));
            }
        }
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.001)]
    [InlineData(0.05)]
    public void Selectors_MatchAllPairs(double tolerance)
    {
        var a = CreateModel(31, "A", 200, ["Level 1"]);
        var b = CreateModel(32, "B", 200, ["Level 1"]);

        var cross = new IfcClashOptions { Tolerance = tolerance, SelectorA = "IfcWall, IfcColumn", SelectorB = "IfcBeam" };
        var expected = ClashReference.DetectClashes(a, b, cross);
        Assert.NotEmpty(expected.Clashes);
        AssertSame(expected, IfcClashDetector.DetectClashes(a, b, cross));

        var self = new IfcClashOptions { Tolerance = tolerance, SelectorA = "IfcBeam, IfcFlowSegment" };
        var expectedSelf = ClashReference.DetectClashes(a, self);
        Assert.NotEmpty(expectedSelf.Clashes);
        AssertSame(expectedSelf, IfcClashDetector.DetectClashes(a, self));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.001)]
    [InlineData(0.05)]
    [InlineData(0.1)]
    public void BoxesSeparatedByExactlyTolerance_ClashOnlyFromTheInflatedSide(double tolerance)
    {
        // Low box stored as [0,1] in X; high box stored from fl(1 + tol). The meshes interpenetrate, so only the
        // broad phase decides. With the low element first, its inflated Max equals the high Min exactly: clash.
        var model = IfcModel.Create("Gap", IfcSchema.Ifc4);
        AddGapPairs(model, tolerance, 0);
        var options = new IfcClashOptions { Tolerance = tolerance };

        var expected = ClashReference.DetectClashes(model, options);
        var actual = IfcClashDetector.DetectClashes(model, options);
        AssertSame(expected, actual);

        Assert.Contains(actual.Clashes, c => c.ElementA.Name == "gap100-low" && c.ElementB.Name == "gap100-high");
        Assert.DoesNotContain(actual.Clashes, c => c.ElementA.Name == "gap120-low");
    }

    [Fact]
    public void ManySmallElements_MatchAllPairs()
    {
        var rng = new Random(41);
        var model = IfcModel.Create("Dense", IfcSchema.Ifc4);
        var storey = model.Storeys[0];
        for (int i = 0; i < 2000; i++)
        {
            var min = V(Math.Round(rng.NextDouble() * 400) / 8, Math.Round(rng.NextDouble() * 400) / 8, Math.Round(rng.NextDouble() * 40) / 8);
            var max = min + V(0.125 + rng.Next(4) * 0.125, 0.125 + rng.Next(4) * 0.125, 0.125 + rng.Next(4) * 0.125);
            Add(model, storey, $"E{i}", Types[rng.Next(Types.Length)], BoxMesh(min, max));
        }

        foreach (double tolerance in new[] { 0.0, 0.05 })
        {
            var options = new IfcClashOptions { Tolerance = tolerance };
            var expected = ClashReference.DetectClashes(model, options);
            Assert.NotEmpty(expected.Clashes);
            AssertSame(expected, IfcClashDetector.DetectClashes(model, options));
        }
    }

    [Fact]
    public void EmptyAndDegenerateInputs_MatchAllPairs()
    {
        var empty = IfcModel.Create("Empty", IfcSchema.Ifc4);
        var single = IfcModel.Create("Single", IfcSchema.Ifc4);
        Add(single, single.Storeys[0], "only", "IFCWALL", BoxMesh(V(0, 0, 0), V(1, 1, 1)));
        var allEmptyBoxes = IfcModel.Create("Inverted", IfcSchema.Ifc4);
        Add(allEmptyBoxes, allEmptyBoxes.Storeys[0], "inv1", "IFCWALL", BoxMesh(V(0, 0, 0), V(1, 1, 1), new IfcBoundingBox(V(1, 1, 1), V(0, 0, 0))));
        Add(allEmptyBoxes, allEmptyBoxes.Storeys[0], "inv2", "IFCWALL", BoxMesh(V(0, 0, 0), V(1, 1, 1), new IfcBoundingBox(V(1, 1, 1), V(0, 0, 0))));
        var nanBox = IfcModel.Create("NaN", IfcSchema.Ifc4);
        Add(nanBox, nanBox.Storeys[0], "nan", "IFCWALL", BoxMesh(V(0, 0, 0), V(1, 1, 1), new IfcBoundingBox(V(double.NaN, 0, 0), V(1, 1, 1))));
        Add(nanBox, nanBox.Storeys[0], "ok", "IFCBEAM", BoxMesh(V(0.5, 0.5, 0.5), V(2, 2, 2)));
        Add(nanBox, nanBox.Storeys[0], "inf", "IFCBEAM", BoxMesh(V(0.5, 0.5, 0.5), V(2, 2, 2), new IfcBoundingBox(V(double.NegativeInfinity, 0, 0), V(double.PositiveInfinity, 1, 1))));

        IfcModel[] models = [empty, single, allEmptyBoxes, nanBox];
        foreach (double tolerance in new[] { 0.0, 0.001, double.NaN, double.PositiveInfinity })
        {
            var options = new IfcClashOptions { Tolerance = tolerance };
            foreach (var a in models)
            {
                AssertSame(ClashReference.DetectClashes(a, options), IfcClashDetector.DetectClashes(a, options));
                foreach (var b in models)
                {
                    AssertSame(ClashReference.DetectClashes(a, b, options), IfcClashDetector.DetectClashes(a, b, options));
                }
            }
        }
    }
}
