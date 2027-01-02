using IfcIO.Geometry;
using Xunit;

namespace IfcIO.Tests;

public class BooleanUnionShellGroupTests
{
    private const double DistantX = 2251799813685248; // 2^51

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TiltedUnion_PreservesClippedWebOnReopen(bool swapRoot, bool swapInner)
    {
        var body = new StepBody();
        int product = body.Axis(new(-DistantX, 0, 0), new(0, -1, 1));
        int section = body.Add("IFCISHAPEPROFILEDEF(.AREA.,$,$,4.,4.,0.5,0.5,$,$,$)");
        int mirror = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{section},*,$)");
        int host = Sweep(body, mirror, DistantX, 0, 0, 3);
        int cutter = Box(body, DistantX, 0, -1, 4, 2, 5);
        int web = body.Add($"IFCBOOLEANRESULT(.INTERSECTION.,#{host},#{cutter})");
        int tall = Box(body, DistantX, 40, -50, 2, 2, 100);
        int remote = Box(body, 0, 200, 0, 2, 2, 3);
        int pair = Union(body, tall, remote, swapInner);
        var model = GeometryItemFile.OpenPlaced("IFC4", body, "CSG", product, Union(body, web, pair, swapRoot));

        Check(model, "import");
        Check(Reopen(model), "reopen");

        static void Check(IfcModel model, string stage)
        {
            var shells = CheckShells(model, stage, 3, 12, 400);
            Assert.Equal(-0.25, shells[0].MinX, 8);
            Assert.Equal(0.25, shells[0].MaxX, 8);
        }
    }

    [Theory]
    [InlineData(1e6)]
    [InlineData(1e7)]
    [InlineData(DistantX)]
    public void Union_IntersectsWebWithoutWeldingToRemoteBox(double distance)
    {
        var body = new StepBody();
        int web = Box(body, 0, 0, 0, 0.5, 2, 3);
        int tall = Box(body, 0, 1, -50, 2, 2, 100);
        int remote = Box(body, -distance, 200, 0, 2, 2, 3);
        int pair = Union(body, tall, remote);
        var model = GeometryItemFile.Open("IFC4", body, "CSG", Union(body, web, pair));

        CheckShells(model, "import", 12, 401.5);
        CheckShells(Reopen(model), "reopen", 12, 401.5);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1e-12)]
    [InlineData(1e-9)]
    public void Union_MergesNearlyTouchingTiltedShells(double gap)
    {
        var body = new StepBody();
        var tilt = new IfcVector3(0, -1, 1);
        int left = Box(body, 0.5, 0, 0, 1, 1, 1, tilt);
        int right = Box(body, 1.5 + gap, 0, 0, 1, 1, 1, tilt);
        int first = Union(body, left, Box(body, 5.5, 0, 0, 1, 1, 1, tilt));
        int second = Union(body, right, Box(body, 20.5, 0, 0, 1, 1, 1, tilt));
        var model = GeometryItemFile.Open("IFC4", body, "CSG", Union(body, first, second));

        CheckShells(model, "import", 1, 1, 2);
        CheckShells(Reopen(model), "reopen", 1, 1, 2);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1e-7, false)]
    [InlineData(1e-5, false)]
    [InlineData(1.25e-8, false)]
    [InlineData(1e-7, true)]
    public void Union_OffsetBoxesKeepClosedShellsOnReopen(double overlap, bool swap)
    {
        var body = new StepBody();
        int left = Box(body, 0.5, 0.5, 0, 1, 1, 1);
        int right = Box(body, 1.5 - overlap, 1, 0, 1, 1, 1);
        int remote = Box(body, 1.5, 32.5, 0, 3, 1, 1);
        int pair = Union(body, left, remote);
        var model = GeometryItemFile.Open("IFC4", body, "CSG", Union(body, pair, right, swap));

        double expected = 2 - overlap / 2;
        var imported = CheckShells(model, "import", expected, 3);
        var reopened = CheckShells(Reopen(model), "reopen", expected, 3);
        // The reversed BSP may close without retrying and approximate the near-coplanar face.
        double tolerance = swap ? 2e-8 : 1e-9;
        Assert.InRange(Math.Abs(imported[0].Volume - expected), 0, tolerance);
        Assert.InRange(Math.Abs(reopened[0].Volume - expected), 0, tolerance);
    }

    [Fact]
    public void Union_TouchingOnlyMixedGroupKeepsClosedShells()
    {
        // The right cube touches the left one only along an edge; the remote box stands apart.
        var body = new StepBody();
        int left = Box(body, 0.5, 0.5, 0, 1, 1, 1);
        int right = Box(body, 1.5, 1.5, 0, 1, 1, 1);
        int remote = Box(body, 1.5, 32.5, 0, 3, 1, 1);
        int pair = Union(body, left, remote);
        var model = GeometryItemFile.Open("IFC4", body, "CSG", Union(body, pair, right));

        CheckShells(model, "import", 1, 1, 3);
        CheckShells(Reopen(model), "reopen", 1, 1, 3);
    }

    [Theory]
    [InlineData("IFC4", 1, 0, false)]
    [InlineData("IFC4", 1, 0, true)]
    [InlineData("IFC4", 100000, 0, false)]
    [InlineData("IFC4", 100000, 0, true)]
    [InlineData("IFC4", 100000, 0.25, false)]
    [InlineData("IFC2X3", 1, 0, false)]
    [InlineData("IFC2X3", 100000, 0, false)]
    public void Union_EdgeContactDoesNotPreventOverlapFromMerging(string schema, double size, double gap, bool swap)
    {
        var body = new StepBody();
        int touching = Box(body, -size / 2 - gap, -size / 2, 0, size, size, 1);
        int overlapping = Box(body, 1, 1, 0, 1, 1, 1);
        int remote = Box(body, 1.5, 32.5, 0, 3, 1, 1);
        int first = Union(body, Union(body, touching, overlapping), remote);
        int second = Box(body, 0.5, 0.5, 0, 1, 1, 1);
        var model = GeometryItemFile.Open(schema, body, "CSG", Union(body, first, second, swap));

        Check(model, "import");
        Check(Reopen(model), "reopen");

        void Check(IfcModel candidate, string stage)
        {
            double[] volumes = [size * size, 1.75, 3];
            Array.Sort(volumes);
            var shells = CheckShells(candidate, stage, volumes);
            var merged = Assert.Single(shells, shell => shell.MinX == 0 && shell.MaxX == 1.5);
            Assert.Equal(1.75, merged.Volume, 6);
        }
    }

    [Fact]
    public void Union_OpenShellWarnsAndKeepsFirstOperand()
    {
        var body = new StepBody();
        int box = Box(body, 0, 0, 0, 2, 2, 2);
        int points = body.Add("IFCCARTESIANPOINTLIST3D(((0.,0.,0.),(2.,0.,0.),(0.,2.,0.),(0.,0.,2.)))");
        int open = body.Add($"IFCTRIANGULATEDFACESET(#{points},$,.F.,((1,3,2),(1,2,4),(2,3,4)),$)");
        var model = GeometryItemFile.Open("IFC4", body, "CSG", Union(body, box, open));
        var control = GeometryItemFile.Open("IFC4", body, "SweptSolid", box);

        Assert.Contains("union", Assert.Single(model.BooleanImportWarnings), StringComparison.OrdinalIgnoreCase);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        var expected = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(control));
        Assert.Equal(expected.Vertices, mesh.Vertices);
        Assert.Equal(expected.Indices, mesh.Indices);
    }

    [Fact]
    public void Union_RejectsTwoGroupsThatExhaustOneSharedBudget()
    {
        // Each horizontal band is cut by the same vertical BSP planes. Translating the pair far enough along X
        // gives two independent groups, without changing the number of splits in either group.
        const int bands = 8192;
        var a = StripedBox(0, 0, bands);
        var b = StripedBox(0.5, 0.5, bands);
        var c = StripedBox(32, 0, bands);
        var d = StripedBox(32.5, 0.5, bands);
        Assert.NotNull(IfcMeshBoolean.Combine(a, b, IfcBooleanOperator.Union));
        Assert.NotNull(IfcMeshBoolean.Combine(c, d, IfcBooleanOperator.Union));
        Assert.Null(IfcMeshBoolean.Combine(Pair(a, c), Pair(b, d), IfcBooleanOperator.Union));

        static IfcMesh Pair(IfcMesh first, IfcMesh second) => IfcMesh.Create(0, "Pair",
            [.. first.Vertices, .. second.Vertices],
            [.. first.Indices, .. second.Indices.Select(i => i + first.Vertices.Count)]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Union_SparseShellGridFitsBroadPhaseBudgetInEitherOrientation(bool rotate)
    {
        const int side = 96;
        // A sweep along the common axis would check every pair despite the clear gaps in the grid.
        IfcVector3 Orient(IfcVector3 v) => rotate ? new(v.Y, v.Z, v.X) : v;
        var unit = StripedBox(0, 0, 1);
        var grid = RepeatShell(unit, side * side,
            (i, v) => Orient(new(v.X / 2, v.Y / 2 + 2 * (i % side), v.Z + 2 * (i / side))));
        var cutter = RepeatShell(unit, 1, (_, v) => Orient(new(0.5 + v.X / 2, 0.5 + v.Y / 2, v.Z)));

        var result = Assert.IsType<IfcMesh>(IfcMeshBoolean.Combine(grid, cutter, IfcBooleanOperator.Union));
        GeometryItemFile.AssertClosed(result);
        var parts = IfcMeshTopology.GetParts(result.Vertices.Count, result.Indices);
        Assert.Equal(side * side, parts.Count);
        Assert.Equal(side * side + 0.75, parts.Sum(part => MeasureShell(result, part.Indices).Volume), 7);
    }

    [Fact]
    public void Union_RejectsShellsThatExhaustTheBroadPhaseBudgetOnEveryAxis()
    {
        // Thin disjoint sheared boxes whose bounds all overlap. The other operand does not reach this cluster,
        // but it overlaps a remote box of the same input so the union cannot skip the grouping pass.
        const double spacing = 1.0 / 8192;
        var unit = StripedBox(0, 0, 1);
        var first = RepeatShell(unit, 6000, (i, v) => new(v.X, v.X + (i + v.Y / 4) * spacing, v.Z),
            StripedBox(0, 32, 1));
        var second = StripedBox(0.5, 32.5, 1);

        Assert.Null(IfcMeshBoolean.Combine(first, second, IfcBooleanOperator.Union));
    }

    private static IfcMesh RepeatShell(IfcMesh source, int count, Func<int, IfcVector3, IfcVector3> transform,
        IfcMesh? last = null)
    {
        var vertices = new List<IfcVector3>(source.Vertices.Count * count + (last?.Vertices.Count ?? 0));
        var indices = new List<int>(source.Indices.Count * count + (last?.Indices.Count ?? 0));
        for (int i = 0; i < count; i++)
        {
            int offset = vertices.Count;
            foreach (var vertex in source.Vertices) vertices.Add(transform(i, vertex));
            foreach (int index in source.Indices) indices.Add(offset + index);
        }
        if (last is not null)
        {
            int offset = vertices.Count;
            vertices.AddRange(last.Vertices);
            foreach (int index in last.Indices) indices.Add(offset + index);
        }
        return IfcMesh.Create(0, "Shells", vertices, indices);
    }

    private static IfcMesh StripedBox(double x, double y, int bands)
    {
        var vertices = new List<IfcVector3>(4 * (bands + 1));
        var indices = new List<int>(24 * bands + 12);
        for (int band = 0; band <= bands; band++)
        {
            double z = (double)band / bands;
            vertices.AddRange([new(x, y, z), new(x + 2, y, z), new(x + 2, y + 2, z), new(x, y + 2, z)]);
        }

        indices.AddRange([0, 2, 1, 0, 3, 2]);
        for (int band = 0; band < bands; band++)
        {
            for (int edge = 0; edge < 4; edge++)
            {
                int a = 4 * band + edge, b = 4 * band + ((edge + 1) % 4);
                indices.AddRange([a, b, b + 4, a, b + 4, a + 4]);
            }
        }
        int top = 4 * bands;
        indices.AddRange([top, top + 1, top + 2, top, top + 2, top + 3]);
        return IfcMesh.Create(0, "Striped box", vertices, indices);
    }

    private static int Box(StepBody body, double x, double y, double z, double width, double depth, int height,
        IfcVector3? axis = null)
    {
        int profile = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,$,{StepBody.Real(width)},{StepBody.Real(depth)})");
        return Sweep(body, profile, x, y, z, height, axis);
    }

    private static int Sweep(StepBody body, int profile, double x, double y, double z, int height, IfcVector3? axis = null)
        => body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{body.Axis(new(x, y, z), axis ?? IfcVector3.UnitZ)},#{body.Direction(0, 0, 1)},{height}.)");

    private static int Union(StepBody body, int first, int second, bool swap = false)
        => body.Add($"IFCBOOLEANRESULT(.UNION.,#{(swap ? second : first)},#{(swap ? first : second)})");

    private static IfcModel Reopen(IfcModel model) => IfcModel.Open(new StringReader(model.ToStepString()));

    private static (double Volume, double MinX, double MaxX)[] CheckShells(
        IfcModel model, string stage, params double[] volumes)
    {
        Assert.True(model.BooleanImportWarnings.Count == 0, $"{stage}: {string.Join("; ", model.BooleanImportWarnings)}");
        Assert.Empty(model.RepresentationImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        GeometryItemFile.AssertClosed(mesh);
        var shells = IfcMeshTopology.GetParts(mesh.Vertices.Count, mesh.Indices)
            .Select(part => MeasureShell(mesh, part.Indices)).OrderBy(shell => shell.Volume).ToArray();
        Assert.Equal(volumes.Length, shells.Length);
        for (int i = 0; i < volumes.Length; i++) Assert.Equal(volumes[i], shells[i].Volume, 6);
        return shells;
    }

    // Measure from a vertex of the shell, not from the world origin, to avoid cancellation at the remote box.
    private static (double Volume, double MinX, double MaxX) MeasureShell(IfcMesh mesh, List<int> indices)
    {
        var vertices = mesh.Vertices;
        var origin = vertices[indices[0]];
        double volume = 0, minX = origin.X, maxX = origin.X;
        for (int i = 0; i < indices.Count; i += 3)
        {
            var a = vertices[indices[i]];
            var b = vertices[indices[i + 1]];
            var c = vertices[indices[i + 2]];
            volume += IfcVector3.Dot(a - origin, IfcVector3.Cross(b - origin, c - origin)) / 6;
            minX = Math.Min(minX, Math.Min(a.X, Math.Min(b.X, c.X)));
            maxX = Math.Max(maxX, Math.Max(a.X, Math.Max(b.X, c.X)));
        }
        return (volume, minX, maxX);
    }
}
