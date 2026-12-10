using IfcIO.Geometry;
using IfcIO.Model;
using Xunit;

namespace IfcIO.Tests;

public class OpeningCutTests
{
    // A 4000 x 200 x 3000 mm wall centred on the origin in plan, from z = 0 to z = 3000.
    private static (IfcModel Model, IfcElement Wall) Wall()
    {
        var model = IfcModel.Create("OpeningCut");
        var wall = model.AddExtrudedRectangle("Wall", xDim: 4000.0, yDim: 200.0, depth: 3000.0, ifcType: "IFCWALL");
        return (model, wall);
    }

    private static IfcExtrudedAreaSolid Box(double x, double y, double z, double xDim, double yDim, double zDim) =>
        new(new IfcRectangleProfileDef(xDim, yDim), zDim, position: new IfcVector3(x, y, z));

    [Fact]
    public void ThroughOpening_IsSubtractedFromTheWall()
    {
        var (model, wall) = Wall();
        model.AddOpening(wall, "Window opening", solid: Box(0, 0, 1000, 1000, 400, 1000));

        var cut = wall.GetCutMesh(out int uncut);

        Assert.Equal(0, uncut);
        Assert.NotNull(cut);
        Assert.Equal(2.2e9, Volume(cut), 1e-6 * 2.2e9);
        // 26.8 m² of box, less two 1 m² faces, plus four 1 x 0.2 m reveals.
        Assert.Equal(25.6e6, Area(cut), 1e-6 * 25.6e6);
        Assert.Equal(26.8e6, Area(wall.GetEffectiveMesh()!), 1e-6 * 26.8e6);
        Assert.False(ContainsPointInside(cut, new IfcVector3(0, 0, 1500)), "The opening is still filled.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GeoreferencedWall_KeepsItsPositionAndVolumeAfterCut(bool reopen)
    {
        var offset = new IfcVector3(500000012.345, 6000006789.123, 125654.321);
        var (model, wall) = Wall();
        wall.Solid!.Position = offset;
        model.AddOpening(wall, "Service opening", solid: Box(offset.X, offset.Y, offset.Z + 1000, 100, 300, 100));
        if (reopen)
        {
            model = IfcModel.Open(new StringReader(model.ToStepString()));
            wall = Assert.Single(model.AllElements);
        }

        var cut = wall.GetCutMesh(out int uncut);
        Assert.NotNull(cut);
        Assert.Equal(0, uncut);
        Assert.Equal(2.398e9, Volume(cut), 1.0);
        Assert.Equal(wall.GetEffectiveMesh()!.BoundingBox, cut.BoundingBox);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisjointPanels_CutCorrectlyWithEitherWinding(bool reverseSecond)
    {
        var (model, wall) = Wall();
        var left = Box(-2000, 0, 0, 2000, 200, 3000).ToMesh();
        var right = Box(2000, 0, 0, 1000, 200, 3000).ToMesh();
        var mesh = JoinShells(left, right, reverseSecond);
        wall.Mesh = mesh;
        model.AddOpening(wall, "Opening in the right panel", solid: Box(2000, 0, 1000, 500, 300, 1000));

        var cut = wall.GetCutMesh(out int uncut);
        Assert.NotNull(cut);
        Assert.Equal(0, uncut);
        Assert.Equal(1.7e9, Volume(cut), 1.0);
        Assert.Equal(mesh.BoundingBox, cut.BoundingBox);
        Assert.False(ContainsPointInside(cut, new IfcVector3(2000, 0, 1500)));
    }

    [Fact]
    public void OppositeWoundShellsWithOverlappingBounds_LeaveHostUncut()
    {
        var (model, wall) = Wall();
        var outer = wall.GetEffectiveMesh()!;
        var cavity = Box(0, 0, 2000, 1000, 100, 500).ToMesh();
        var mesh = JoinShells(outer, cavity, reverseSecond: true);
        wall.Mesh = mesh;
        model.AddOpening(wall, "Service opening", solid: Box(0, 0, 1000, 100, 300, 100));

        var cut = wall.GetCutMesh(out int uncut);
        Assert.Equal(1, uncut);
        Assert.Same(mesh, cut);
    }

    [Fact]
    public void Niche_RemovesOnlyItsDepth()
    {
        var (model, wall) = Wall();
        model.AddOpening(wall, "Niche", solid: Box(0, 50, 1000, 1000, 100, 1000));

        var cut = wall.GetCutMesh(out int uncut);

        Assert.Equal(0, uncut);
        Assert.Equal(2.3e9, Volume(cut!), 1e-6 * 2.3e9);
        // The face loses 1 m² and the niche adds a 1 m² back and four 1 x 0.1 m sides.
        Assert.Equal(27.2e6, Area(cut!), 1e-6 * 27.2e6);
    }

    [Fact]
    public void SeveralOpenings_AreAllSubtracted()
    {
        var (model, wall) = Wall();
        model.AddOpening(wall, "Left", solid: Box(-1200, 0, 900, 800, 400, 1200));
        model.AddOpening(wall, "Right", solid: Box(1200, 0, 900, 800, 400, 1200));
        model.AddOpening(wall, "Door at the edge", solid: Box(2000, 0, -100, 600, 400, 2200));

        var cut = wall.GetCutMesh(out int uncut);

        Assert.Equal(0, uncut);
        // Two 0.8 x 0.2 x 1.2 windows and the inner half of a door 0.6 wide and 2.1 high inside the wall.
        double expected = 2.4e9 - 2 * (800 * 200 * 1200) - 300 * 200 * 2100;
        Assert.Equal(expected, Volume(cut!), 1e-6 * expected);
    }

    [Fact]
    public void OpeningOutsideTheWall_LeavesTheMeshAsItIs()
    {
        var (model, wall) = Wall();
        var mesh = wall.GetEffectiveMesh()!;
        wall.Mesh = mesh;
        model.AddOpening(wall, "Elsewhere", solid: Box(0, 1000, 1000, 1000, 400, 1000));

        var cut = wall.GetCutMesh(out int uncut);

        Assert.Equal(0, uncut);
        Assert.Same(mesh, cut);
    }

    [Fact]
    public void OpeningsWithoutAClosedBody_AreCountedAndLeftUncut()
    {
        var (model, wall) = Wall();
        model.AddOpening(wall, "No body");
        var open = Box(0, 0, 1000, 1000, 400, 1000).ToMesh();
        var oneFaceMissing = IfcMesh.Create(0, "Open", open.Vertices, open.Indices.Take(open.Indices.Count - 3).ToArray());
        model.AddOpening(wall, "Open body", mesh: oneFaceMissing);

        var cut = wall.GetCutMesh(out int uncut);

        Assert.Equal(2, uncut);
        Assert.Equal(2.4e9, Volume(cut!), 1e-6 * 2.4e9);
    }

    [Fact]
    public void InwardFacingOpening_IsStillSubtracted()
    {
        var (model, wall) = Wall();
        var box = Box(0, 0, 1000, 1000, 400, 1000).ToMesh();
        var reversed = ReverseWinding(box.Indices);
        model.AddOpening(wall, "Inward", mesh: IfcMesh.Create(0, "Inward", box.Vertices, reversed));

        var cut = wall.GetCutMesh(out int uncut);

        Assert.Equal(0, uncut);
        Assert.Equal(2.2e9, Volume(cut!), 1e-6 * 2.2e9);
    }

    [Fact]
    public void Cut_IsTheSameAfterSavingAndReopening()
    {
        var (model, wall) = Wall();
        model.AddOpening(wall, "Window opening", solid: Box(0, 0, 1000, 1000, 400, 1000));

        using var stream = new MemoryStream();
        model.Save(stream);
        stream.Position = 0;
        var reopened = IfcModel.Open(stream, "Reopened");

        var reopenedWall = Assert.Single(reopened.AllElements, e => e.Name == "Wall");
        var cut = reopenedWall.GetCutMesh(out int uncut);
        Assert.Equal(0, uncut);
        Assert.Equal(2.2e9, Volume(cut!), 1e-6 * 2.2e9);
    }

    private static IfcMesh JoinShells(IfcMesh first, IfcMesh second, bool reverseSecond)
    {
        var secondIndices = reverseSecond ? ReverseWinding(second.Indices) : second.Indices;
        return IfcMesh.Create(0, "Two shells", first.Vertices.Concat(second.Vertices).ToArray(),
            first.Indices.Concat(secondIndices.Select(index => index + first.Vertices.Count)).ToArray());
    }

    private static int[] ReverseWinding(IReadOnlyList<int> indices)
    {
        var reversed = indices.ToArray();
        for (int i = 0; i < reversed.Length; i += 3)
        {
            (reversed[i + 1], reversed[i + 2]) = (reversed[i + 2], reversed[i + 1]);
        }
        return reversed;
    }

    private static double Volume(IfcMesh mesh)
    {
        var origin = mesh.Vertices.Count == 0 ? IfcVector3.Zero : mesh.Vertices[0];
        double sum = 0;
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]] - origin;
            var b = mesh.Vertices[mesh.Indices[i + 1]] - origin;
            var c = mesh.Vertices[mesh.Indices[i + 2]] - origin;
            sum += IfcVector3.Dot(a, IfcVector3.Cross(b, c));
        }
        return Math.Abs(sum) / 6.0;
    }

    private static double Area(IfcMesh mesh)
    {
        double sum = 0;
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]];
            var b = mesh.Vertices[mesh.Indices[i + 1]];
            var c = mesh.Vertices[mesh.Indices[i + 2]];
            sum += IfcVector3.Cross(b - a, c - a).Length / 2.0;
        }
        return sum;
    }

    // Counts crossings of a ray along +X; an odd count means the point is inside the closed mesh.
    private static bool ContainsPointInside(IfcMesh mesh, IfcVector3 point)
    {
        int crossings = 0;
        var direction = new IfcVector3(1, 1e-7, 2e-7);
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]];
            var b = mesh.Vertices[mesh.Indices[i + 1]];
            var c = mesh.Vertices[mesh.Indices[i + 2]];
            var e1 = b - a;
            var e2 = c - a;
            var p = IfcVector3.Cross(direction, e2);
            double det = IfcVector3.Dot(e1, p);
            if (Math.Abs(det) < 1e-12) continue;
            var t0 = point - a;
            double u = IfcVector3.Dot(t0, p) / det;
            if (u < 0 || u > 1) continue;
            var q = IfcVector3.Cross(t0, e1);
            double v = IfcVector3.Dot(direction, q) / det;
            if (v < 0 || u + v > 1) continue;
            if (IfcVector3.Dot(e2, q) / det > 0) crossings++;
        }
        return crossings % 2 == 1;
    }
}
