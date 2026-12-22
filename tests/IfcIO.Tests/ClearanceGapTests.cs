using System.Globalization;
using IfcIO.Clash;
using IfcIO.Geometry;
using IfcIO.Measure;
using IfcIO.Model;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

/// <summary>The gap that <see cref="IfcClashType.Clearance"/> measures, on pairs that are small, nearly parallel or nearly touching.</summary>
public sealed class ClearanceGapTests
{
    private static IfcVector3 V(double x, double y, double z) => new(x, y, z);

    private static IfcVector3[] Scaled(double scale, params IfcVector3[] points) => points.Select(p => p * scale).ToArray();

    private static double DistanceToTriangle(IfcVector3 point, IfcVector3[] t) =>
        (IfcMeasureEngine.ClosestPointOnTriangle(point, t[0], t[1], t[2]) - point).Length;

    /// <summary>A model with one element per triangle list, each element's mesh made of those triangles.</summary>
    private static IfcModel Model(params IfcVector3[][] meshes)
    {
        var model = IfcModel.Create("Model", IfcSchema.Ifc4);
        var storey = model.AddStorey("Level 1", 0);
        for (int m = 0; m < meshes.Length; m++)
        {
            var vertices = meshes[m];
            var min = V(vertices.Min(v => v.X), vertices.Min(v => v.Y), vertices.Min(v => v.Z));
            var max = V(vertices.Max(v => v.X), vertices.Max(v => v.Y), vertices.Max(v => v.Z));
            var mesh = new IfcMesh
            {
                Vertices = vertices,
                Indices = Enumerable.Range(0, vertices.Length).ToArray(),
                BoundingBox = new IfcBoundingBox(min, max),
            };
            model.AddElement(new IfcElement { Id = 0, Name = "E" + m, IfcType = "IFCWALL", Mesh = mesh }, storey);
        }
        return model;
    }

    private static List<IfcClashResult> Clearance(IfcModel model, double tolerance) =>
        model.DetectClashes(new IfcClashOptions { ClashType = IfcClashType.Clearance, Tolerance = tolerance }).Clashes;

    [Fact]
    public void NearlyParallelEdges_KeepTheGapBetweenTheirMiddles()
    {
        // The long edges are almost parallel; their closest points are at their middles, 2e-7 m apart.
        double h = 2e-7, d = Math.Pow(2, -20);
        IfcVector3[] a = [V(-100, 0, 0), V(100, 0, 0), V(0, -1, 0)];
        IfcVector3[] b = [V(-100, h, -d), V(100, h, d), V(0, 1 + h, 0)];

        var (midpoint, gap) = IfcClashDetector.TriangleGap(a[0], a[1], a[2], b[0], b[1], b[2]);

        Assert.Equal(h, gap, 1e-12);
        Assert.Equal(0.0, midpoint.X, 1e-6);
        var clash = Assert.Single(Clearance(Model(a, b), 4e-7));
        Assert.Equal(h, clash.Distance, 1e-12);
    }

    [Fact]
    public void SmallCrossingTriangles_HaveNoGap_AtAPointOnBoth()
    {
        // B passes through the interior of A; at this size the normals' cross product is tiny.
        var a = Scaled(1.0 / 1024, V(0, 0, 0), V(4, 0, 0), V(0, 4, 0));
        var b = Scaled(1.0 / 1024, V(1, 1, -1), V(1, 2, 1), V(1, 3, -1));

        var (point, gap) = IfcClashDetector.TriangleGap(a[0], a[1], a[2], b[0], b[1], b[2]);

        Assert.Equal(0.0, gap);
        Assert.True(DistanceToTriangle(point, a) < 1e-15, "The point is not on A.");
        Assert.True(DistanceToTriangle(point, b) < 1e-15, "The point is not on B.");
        foreach (double tolerance in new[] { 0.0, 1e-5, 1.0 })
        {
            var clash = Assert.Single(Clearance(Model(a, b), tolerance));
            Assert.Equal(0.0, clash.Distance);
        }
    }

    [Fact]
    public void NearlyTouchingTriangles_ReportTheirRealGap()
    {
        // B lies about 2.107e-8 m from A's plane; their boxes overlap.
        double d = Math.Pow(2, -26);
        IfcVector3[] a = [V(0, 0, 0), V(1, 0, 0), V(0, 1, 1)];
        IfcVector3[] b = [V(0.25, 0, 0.5), V(0.25, 0.25 - d, 0.25 + d), V(0.25, 0.5 - d, 0.5 + d)];

        var (_, gap) = IfcClashDetector.TriangleGap(a[0], a[1], a[2], b[0], b[1], b[2]);

        Assert.InRange(gap, 2.10e-8, 2.11e-8);
        Assert.Empty(Clearance(Model(a, b), 0.0));
        Assert.InRange(Assert.Single(Clearance(Model(a, b), 1e-7)).Distance, 2.10e-8, 2.11e-8);
    }

    [Fact]
    public void FarFromTheOrigin_TheGapIsTheSame()
    {
        // The closest points lie inside the last edge of each triangle, h / sqrt(3) apart.
        double h = Math.Pow(2, -30);
        IfcVector3[] a = [V(2, 4, 26), V(1, 7, 24), V(10, 1, 21)];
        IfcVector3[] b = [V(4, 3, 25 + h), V(4, 8, 20 + h), V(7, 8, 17 + h)];
        var shift = V(1 << 22, 1 << 22, 1 << 22);
        var far = a.Concat(b).Select(p => p + shift).ToArray();

        var (_, near) = IfcClashDetector.TriangleGap(a[0], a[1], a[2], b[0], b[1], b[2]);
        var (point, gap) = IfcClashDetector.TriangleGap(far[0], far[1], far[2], far[3], far[4], far[5]);

        Assert.InRange(near, 5.37e-10, 5.38e-10);
        Assert.InRange(gap, 5.37e-10, 5.38e-10);
        Assert.True((point - shift).Length < 30, "The point is not near the triangles.");
        Assert.Empty(Clearance(Model(far[..3], far[3..]), 0.0));
        Assert.Single(Clearance(Model(far[..3], far[3..]), 1e-9));
    }

    [Fact]
    public void CoplanarCrossingEdges_HaveNoGap()
    {
        IfcVector3[] a = [V(1, -1, 0), V(-1, -2, 0), V(2, -4, 0)];
        IfcVector3[] b = [V(3, 2, 0), V(3, 3, 0), V(-2, -4, 0)];
        IfcVector3[] lifted = b.Select(p => p + V(0, 0, 1e-8)).ToArray();

        var (point, gap) = IfcClashDetector.TriangleGap(a[0], a[1], a[2], b[0], b[1], b[2]);
        var (_, liftedGap) = IfcClashDetector.TriangleGap(a[0], a[1], a[2], lifted[0], lifted[1], lifted[2]);

        Assert.Equal(0.0, gap);
        Assert.True(DistanceToTriangle(point, a) < 1e-14 && DistanceToTriangle(point, b) < 1e-14, "The point is not on both triangles.");
        Assert.Equal(0.0, Assert.Single(Clearance(Model(a, b), 0.0)).Distance);
        Assert.Equal(1e-8, liftedGap, 1e-15);
        Assert.Empty(Clearance(Model(a, lifted), 0.0));
    }

    [Fact]
    public void CoplanarTriangleInsideAnother_HasNoGap()
    {
        IfcVector3[] outer = [V(0, 0, 0), V(4, 0, 0), V(0, 4, 0)];
        IfcVector3[] inner = [V(1, 1, 0), V(2, 1, 0), V(1, 2, 0)];

        Assert.Equal(0.0, IfcClashDetector.TriangleGap(outer[0], outer[1], outer[2], inner[0], inner[1], inner[2]).Distance);
        Assert.Equal(0.0, IfcClashDetector.TriangleGap(inner[0], inner[1], inner[2], outer[0], outer[1], outer[2]).Distance);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ParallelPlanesWithARoundedZeroDeterminant_DoNotTouch(bool reverse)
    {
        // The planes are x + y + z = 0 and x + y + z = h, even in the stored coordinates.
        double h = Math.ScaleB(1, -55);
        IfcVector3[] a = [V(0, 0, 0), V(2, 0, -2), V(0, 4, -4)];
        IfcVector3[] b = [V(h, 1, -1), V(0.125 + h, 1, -1.125), V(h, 1.5, -1.5)];
        var model = reverse ? Model(b, a) : Model(a, b);

        Assert.Empty(Clearance(model, 0));
        double expected = h / Math.Sqrt(3);
        Assert.Equal(expected, Assert.Single(Clearance(model, 2 * expected)).Distance, expected * 1e-9);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CoplanarTrianglesWithRoundedNonzeroDeterminants_Touch(bool reverse)
    {
        var u = V(3679890, -8603051, -9544894) * Math.ScaleB(1, -22);
        var v = V(-1375968, 4906353, 7969147) * Math.ScaleB(1, -22);
        IfcVector3[] a = [IfcVector3.Zero, u, v];
        IfcVector3[] b = [(u + v) * 0.25, u * 0.5 + v * 0.25, u * 0.25 + v * 0.5];
        var model = reverse ? Model(b, a) : Model(a, b);

        var clash = Assert.Single(Clearance(model, 0));
        Assert.Equal(0, clash.Distance);
        Assert.Contains(clash.ClashPoint, b);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DistantVertex_DoesNotEraseTheGap(bool reverse)
    {
        double h = Math.ScaleB(1, -32);
        double expected = h / Math.Sqrt(2);
        IfcVector3[] b = [V(0, h, 1), V(1, -1 + h, 1), V(0, h, 2)];
        foreach (double m in new[] { (double)(1 << 22), 1.0 })
        {
            IfcVector3[] a = [V(-m, m, 0), V(2, -2, 0), V(2, -2, 4)];
            var model = reverse ? Model(b, a) : Model(a, b);

            Assert.Empty(Clearance(model, 1e-10));
            var clash = Assert.Single(Clearance(model, 2e-10));
            Assert.Equal(expected, clash.Distance, expected * 1e-9);
            Assert.Equal(h * 0.5, clash.ClashPoint.X + clash.ClashPoint.Y, h * 1e-5);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThinTriangle_MeasuresTheGapToTheFace(bool reverse)
    {
        const double h = 1e-8;
        IfcVector3[] a = [V(0, 0, 0), V(1000, 0, 0), V(1000, 1e-6, 0)];
        IfcVector3[] b = [V(499, 2e-7, h), V(501, 2e-7, h), V(500, 3e-7, h)];
        var model = reverse ? Model(b, a) : Model(a, b);

        Assert.Empty(Clearance(model, h * 0.5));
        var clash = Assert.Single(Clearance(model, 2 * h));
        Assert.Equal(h, clash.Distance, 1e-15);
        Assert.Equal(h * 0.5, clash.ClashPoint.Z, 1e-15);
    }

    [Fact]
    public void ProjectionOutsideThinTriangle_MeasuresTheGapToTheEdge()
    {
        const double h = 1e-8;
        IfcVector3[] a = [V(0, 0, 0), V(1000, 0, 0), V(1000, 1e-6, 0)];
        IfcVector3[] b = [V(499, 7e-7, h), V(501, 7e-7, h), V(500, 8e-7, h)];

        // B is beyond A's slanted edge, although their XY boxes overlap. Its nearest vertex is b[1].
        double inPlaneGap = (7e-7 - 501e-9) / Math.Sqrt(1 + 1e-18);
        double expected = double.Hypot(h, inPlaneGap);
        var model = Model(a, b);
        Assert.Empty(Clearance(model, 2 * h));
        var clash = Assert.Single(Clearance(model, 2 * expected));
        Assert.Equal(expected, clash.Distance, 1e-15);
        Assert.Equal(h * 0.5, clash.ClashPoint.Z, 1e-15);
    }

    [Fact]
    public void AGapEqualToTheTolerance_Counts_AndOneStepBelowItDoesNot()
    {
        // The lowest vertex of b is exactly 0.001 above the inside of a.
        IfcVector3[] a = [V(0, 0, 0), V(0.1, 0, 0), V(0, 0.7, 0)];
        IfcVector3[] b = [V(0.03, 0.13, 0.001), V(0.04, 0.13, 0.01), V(0.03, 0.14, 0.01)];

        foreach (var (x, y) in new[] { (a, b), (b, a) })
        {
            Assert.Single(Clearance(Model(x, y), 0.001));
            Assert.Empty(Clearance(Model(x, y), Math.BitDecrement(0.001)));
        }
    }

    [Theory]
    [InlineData(18014398509481984.0, 0.5)] // 2^54
    [InlineData(4194304.0, 2.3283064365386963e-10)] // 2^22 and 2^-32
    public void ACrossingFarFromItsEdgeEnds_GivesAPointOnBoth(double m, double x)
    {
        // A long edge of a passes through b, which lies in the plane X = x; they share the segment from (x, 0, 0) to
        // (x, 1, 0).
        IfcVector3[] a = [V(-m, 0, 0), V(m, 0, 0), V(0, 2, 0)];
        IfcVector3[] b = [V(x, -1, -1), V(x, 1, -1), V(x, 1, 1)];

        foreach (var (p, q) in new[] { (a, b), (b, a) })
        {
            var (point, gap) = IfcClashDetector.TriangleGap(p[0], p[1], p[2], q[0], q[1], q[2]);
            Assert.Equal(0.0, gap);
            Assert.Equal(x, point.X);
            Assert.Equal(0.0, point.Z);
            Assert.InRange(point.Y, 0.0, 1.0);
        }
    }

    [Fact]
    public void ATinyGap_IsNotRoundedToContact()
    {
        // b's closest vertex is h above a's face, so the gap is h / sqrt(2); its square would underflow.
        double h = 1e-170;
        IfcVector3[] a = [V(0, 0, 0), V(2, 0, 0), V(1, 1, -1)];
        IfcVector3[] b = [V(1, h, 0), V(1, -0.5, 1), V(1, 1, -0.5)];

        foreach (var (x, y) in new[] { (a, b), (b, a) })
        {
            Assert.Equal(h / Math.Sqrt(2), IfcClashDetector.TriangleGap(x[0], x[1], x[2], y[0], y[1], y[2]).Distance, h * 1e-12);
            Assert.Empty(Clearance(Model(x, y), 0.0));
        }
    }

    [Fact]
    public void UnlimitedClearance_RequiresAMeasurableGap()
    {
        IfcVector3[] a = [V(0, 0, 0), V(1, 0, 0), V(0, 1, 0)];
        IfcVector3[] b = [V(0, 0, 1), V(1, 0, 1), V(0, 1, 1)];
        var model = Model(a, b);

        Assert.Equal(1, Assert.Single(Clearance(model, double.PositiveInfinity)).Distance);
        b[1] = V(1, double.NaN, 1);
        Assert.Empty(Clearance(model, double.PositiveInfinity));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(double.PositiveInfinity)]
    public void Duplicates_RejectAVertexThatIsNotANumber(double tolerance)
    {
        var model = IfcModel.Create("Model", IfcSchema.Ifc4);
        var storey = model.AddStorey("Level 1", 0);
        foreach (double y in new[] { 1.0, double.NaN })
        {
            var mesh = new IfcMesh
            {
                Vertices = [V(0, 0, 0), V(1, 0, 0), V(0, 1, 0), V(1, y, 0)],
                Indices = [0, 1, 2, 1, 3, 2],
                BoundingBox = new IfcBoundingBox(V(0, 0, 0), V(1, 1, 0)),
            };
            model.AddElement(new IfcElement { Id = 0, Name = "E", IfcType = "IFCWALL", Mesh = mesh }, storey);
        }

        Assert.Empty(model.DetectClashes(new IfcClashOptions { ClashType = IfcClashType.Duplicates, Tolerance = tolerance }).Clashes);
    }

    [Fact]
    public void Duplicates_CompareAVertexWithTheToleranceExactly()
    {
        // The moved vertex is within 0.11942252718813147 of the origin, though its rounded distance is above it.
        double tolerance = 0.11942252718813147;
        var moved = Model([V(0, 0, 0), V(1, 0, 0), V(0, 1, 0)], [V(0.0562, 0.0819, 0.0663), V(1, 0, 0), V(0, 1, 0)]);

        IfcClashResult[] Duplicates(double t) =>
            [.. moved.DetectClashes(new IfcClashOptions { ClashType = IfcClashType.Duplicates, Tolerance = t }).Clashes];

        Assert.Single(Duplicates(tolerance));
        Assert.Empty(Duplicates(Math.BitDecrement(tolerance)));
        Assert.Single(Duplicates(double.PositiveInfinity));
    }

    [Fact]
    public void TriangleBoxCache_KeepsAtMostItsBudget()
    {
        var cache = new IfcClashDetector.TriangleBoxCache(triangleBudget: 10);
        IfcMesh Mesh(int triangles) => new()
        {
            Vertices = Enumerable.Range(0, triangles * 3).Select(i => V(i, i % 2, 0)).ToArray(),
            Indices = Enumerable.Range(0, triangles * 3).ToArray(),
            BoundingBox = new IfcBoundingBox(V(0, 0, 0), V(triangles * 3, 1, 0)),
        };

        cache.Get(Mesh(8));
        Assert.Equal(8, cache.RetainedTriangles);
        cache.Get(Mesh(8));
        Assert.Equal(8, cache.RetainedTriangles);
        Assert.NotNull(cache.Get(Mesh(20)).Tree);
        Assert.Equal(8, cache.RetainedTriangles);
    }

    [Fact]
    public void ParallelGrids_ReportTheGapBetweenThem()
    {
        // Two grids of 3,200 triangles each, 0.5 mm apart; only neighbouring triangles are within the tolerance.
        var model = Model(Grid(0.0), Grid(0.0005));

        var clash = Assert.Single(Clearance(model, 0.00075));

        Assert.Equal(0.0005, clash.Distance, 1e-12);
        Assert.Equal(0.00025, clash.ClashPoint.Z, 1e-12);

        static IfcVector3[] Grid(double z)
        {
            var triangles = new List<IfcVector3>();
            for (int i = 0; i < 40; i++)
            {
                for (int j = 0; j < 40; j++)
                {
                    // Small triangles with gaps between them, so that the grid is sparse.
                    double x = i * 0.1, y = j * 0.1;
                    triangles.AddRange([V(x, y, z), V(x + 0.05, y, z), V(x, y + 0.05, z)]);
                    triangles.AddRange([V(x + 0.05, y + 0.05, z), V(x + 0.06, y + 0.05, z), V(x + 0.05, y + 0.06, z)]);
                }
            }
            return [.. triangles];
        }
    }

    [Fact]
    public void HardClashText_FollowsTheCurrentCulture()
    {
        var clash = new IfcClashResult
        {
            ElementA = new IfcElement { Id = 1, Name = "A", IfcType = "IFCWALL" },
            ElementB = new IfcElement { Id = 2, Name = "B", IfcType = "IFCWALL" },
            ClashPoint = IfcVector3.Zero,
            Distance = -0.125,
            ClashType = IfcClashType.Hard,
        };

        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.EndsWith("(Penetration: -0,125m)", clash.ToString(), StringComparison.Ordinal);
            Assert.Equal("Penetration: -0.125m", clash.DistanceText(CultureInfo.InvariantCulture));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
