using IfcIO.Geometry;
using Xunit;
using static IfcIO.Tests.GeometryItemFile;

namespace IfcIO.Tests;

public sealed class TaperedExtrusionTests
{
    private static int Rectangle(StepBody body, double x, double y) =>
        body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(0, 0)},$)")},{StepBody.Real(x)},{StepBody.Real(y)})");

    private static int Circle(StepBody body, double radius) =>
        body.Add($"IFCCIRCLEPROFILEDEF(.AREA.,$,#{body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(0, 0)},$)")},{StepBody.Real(radius)})");

    private static IfcModel Open(
        StepBody body, int start, int end, double depth, IfcVector3? position = null, IfcVector3? direction = null,
        IfcVector3? referenceDirection = null, string schema = "IFC4")
    {
        var origin = position ?? IfcVector3.Zero;
        var reference = referenceDirection ?? IfcVector3.UnitX;
        int placement = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(origin.X, origin.Y, origin.Z)},#{body.Direction(0, 0, 1)},#{body.Direction(reference.X, reference.Y, reference.Z)})");
        var extrusion = direction ?? IfcVector3.UnitZ;
        int solid = body.Add($"IFCEXTRUDEDAREASOLIDTAPERED(#{start},#{placement},#{body.Direction(extrusion.X, extrusion.Y, extrusion.Z)},{StepBody.Real(depth)},#{end})");
        return GeometryItemFile.Open(schema, body, "SweptSolid", solid);
    }

    private static double PolygonArea(double radius, int sides) => 0.5 * sides * radius * radius * Math.Sin(2 * Math.PI / sides);

    [Theory]
    [InlineData("IFC2X3")]
    [InlineData("IFC4")]
    public void Open_RectangleTaperedToASmallerOneHasThePrismoidVolume(string schema)
    {
        var body = new StepBody();
        // A square frustum of height h between squares of area A0 and A1 holds h/3 * (A0 + A1 + sqrt(A0 * A1)).
        var model = Open(body, Rectangle(body, 4, 4), Rectangle(body, 2, 2), depth: 3, schema: schema);
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        Assert.Equal(3.0 / 3.0 * (16 + 4 + 8), Volume(mesh), 9);
        Assert.Equal(28.0, SignedVolume(mesh), 9);
        AssertBox(mesh, new(-2, -2, 0), new(2, 2, 3));
        Assert.Equal(8, mesh.Vertices.Count);
        AssertClosed(mesh);
        Assert.Empty(model.GeometryImportWarnings);
        Assert.Empty(model.RepresentationImportWarnings);
    }

    [Fact]
    public void Open_NarrowsTheEndCapAndLeavesTheStartCapUntouched()
    {
        var body = new StepBody();
        var model = Open(body, Rectangle(body, 4, 4), Rectangle(body, 2, 2), depth: 3);
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        Assert.Equal(8, mesh.Vertices.Count);
        Assert.Equal(4, mesh.Vertices.Count(v => v.Z == 0 && Math.Abs(v.X) == 2 && Math.Abs(v.Y) == 2));
        Assert.Equal(4, mesh.Vertices.Count(v => v.Z == 3 && Math.Abs(v.X) == 1 && Math.Abs(v.Y) == 1));
        Assert.Equal(12, mesh.TriangleCount);

        // The imported mesh keeps its shape through IFC export.
        var exported = Mesh(IfcModel.Open(new StringReader(model.ToStepString())));
        Assert.NotNull(exported);
        Assert.Equal(28.0, Volume(exported), 9);
        AssertBox(exported, mesh.BoundingBox.Min, mesh.BoundingBox.Max);
    }

    [Fact]
    public void Open_ScalesDerivedEndAboutTheSectionOriginAfterProfilePlacement()
    {
        var body = new StepBody();
        int origin = body.Point(6, 2);
        int axis = body.Add("IFCDIRECTION((0.,1.))");
        int profilePlacement = body.Add($"IFCAXIS2PLACEMENT2D(#{origin},#{axis})");
        int start = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{profilePlacement},4.,2.)");
        int op = body.Add($"IFCCARTESIANTRANSFORMATIONOPERATOR2D($,$,#{body.Point(0, 0)},0.5)");
        int end = body.Add($"IFCDERIVEDPROFILEDEF(.AREA.,$,#{start},#{op},$)");
        var model = Open(body, start, end, depth: 4, position: new(10, 20, 30));
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        Assert.Equal(8, mesh.Vertices.Count);
        Assert.Equal(12, mesh.TriangleCount);
        Assert.Equal(4, mesh.Vertices.Count(v => v.Z == 30 && v.X is 15 or 17 && v.Y is 20 or 24));
        Assert.Equal(4, mesh.Vertices.Count(v => v.Z == 34 && v.X is 12.5 or 13.5 && v.Y is 20 or 22));
        Assert.Equal(4.0 * (8 + 2 + 4) / 3, SignedVolume(mesh), 9);
        AssertClosed(mesh);
        Assert.Empty(model.SkippedRepresentationItems);
    }

    [Theory]
    [InlineData("different parent", "0.5")]
    [InlineData("translated operator", "0.5")]
    [InlineData("zero scale", "0.")]
    [InlineData("negative scale", "-0.5")]
    public void Open_DoesNotGuessUnsupportedDerivedEndTransforms(string kind, string scale)
    {
        var body = new StepBody();
        int start = Rectangle(body, 4, 2);
        int parent = kind == "different parent" ? Rectangle(body, 4, 2) : start;
        int origin = body.Point(kind == "translated operator" ? 1 : 0, 0);
        int op = body.Add($"IFCCARTESIANTRANSFORMATIONOPERATOR2D($,$,#{origin},{scale})");
        int end = body.Add($"IFCDERIVEDPROFILEDEF(.AREA.,$,#{parent},#{op},$)");
        var model = Open(body, start, end, depth: 4);

        Assert.Null(Mesh(model));
        Assert.Contains("end swept area", Assert.Single(model.SkippedRepresentationItems).Reason);
    }

    [Fact]
    public void Open_CircleTaperedToACircleHasTheFrustumVolumeOfTheMeshedPolygons()
    {
        var body = new StepBody();
        var mesh = Mesh(Open(body, Circle(body, 2), Circle(body, 1), depth: 6));

        Assert.NotNull(mesh);
        double a0 = PolygonArea(2, 16), a1 = PolygonArea(1, 16);
        Assert.Equal(6.0 / 3.0 * (a0 + a1 + Math.Sqrt(a0 * a1)), Volume(mesh), 9);
        // The meshed frustum stays inside the true cone frustum.
        Assert.True(Volume(mesh) < 6.0 / 3.0 * Math.PI * (4 + 2 + 1));
        AssertBox(mesh, new(-2, -2, 0), new(2, 2, 6));
        AssertClosed(mesh);
    }

    [Fact]
    public void Open_PlacesTheSolidWithItsPositionAndReferenceDirection()
    {
        var body = new StepBody();
        // Turn the profile a quarter turn: 6 x 2 tapering to 3 x 1 lies along Y after the placement.
        var mesh = Mesh(Open(body, Rectangle(body, 6, 2), Rectangle(body, 3, 1), depth: 4,
            position: new(10, 20, 30), referenceDirection: IfcVector3.UnitY));

        Assert.NotNull(mesh);
        Assert.Equal(4.0 / 3.0 * (12 + 3 + 6), Volume(mesh), 9);
        Assert.True(SignedVolume(mesh) > 0);
        AssertBox(mesh, new(9, 17, 30), new(11, 23, 34));
        AssertClosed(mesh);
    }

    [Fact]
    public void Open_ShearsTheEndProfileOntoAnObliqueExtrusionDirection()
    {
        var body = new StepBody();
        var mesh = Mesh(Open(body, Rectangle(body, 4, 4), Rectangle(body, 2, 2), depth: 3,
            position: new(10, 20, 30), direction: new(0, 0.6, 0.8)));

        Assert.NotNull(mesh);
        // Depth is measured along the direction, so the end profile sits 0.6 * 3 aside and 0.8 * 3 above the start.
        AssertBox(mesh, new(8, 18, 30), new(12, 22.8, 32.4), 1e-9);
        Assert.Equal(0.8 * 28.0, Volume(mesh), 9);
        Assert.True(SignedVolume(mesh) > 0);
        AssertClosed(mesh);
    }

    [Fact]
    public void Open_KeepsTheSolidOutwardWhenTheDirectionPointsBackThroughTheProfilePlane()
    {
        var body = new StepBody();
        var mesh = Mesh(Open(body, Rectangle(body, 4, 4), Rectangle(body, 2, 2), depth: 3, direction: new(0, 0, -1)));

        Assert.NotNull(mesh);
        AssertBox(mesh, new(-2, -2, -3), new(2, 2, 0));
        Assert.Equal(28.0, SignedVolume(mesh), 9);
        AssertClosed(mesh);
    }

    [Fact]
    public void Open_ReportsProfilesWithDifferentVertexCountsAsUnsupported()
    {
        var body = new StepBody();
        var model = Open(body, Rectangle(body, 4, 4), Circle(body, 1), depth: 3);

        Assert.Null(Mesh(model));
        string warning = Assert.Single(model.GeometryImportWarnings);
        Assert.Contains("IFCEXTRUDEDAREASOLIDTAPERED", warning);
        Assert.Contains("4 vertices", warning);
        Assert.Contains("16", warning);
        var skipped = Assert.Single(model.RepresentationImportWarnings);
        Assert.Equal("IFCEXTRUDEDAREASOLIDTAPERED", skipped.ItemType);
        Assert.Equal("IFCRECTANGLEPROFILEDEF", skipped.SweptProfileType);
    }

    [Theory]
    [InlineData(0.0, 0, 0, 1, "depth")]
    [InlineData(-2.0, 0, 0, 1, "depth")]
    [InlineData(3.0, 1, 0, 0, "direction")]
    public void Open_RejectsADepthOrDirectionThatCannotBeSwept(double depth, double x, double y, double z, string reason)
    {
        var body = new StepBody();
        var model = Open(body, Rectangle(body, 4, 4), Rectangle(body, 2, 2), depth, direction: new(x, y, z));

        Assert.Null(Mesh(model));
        Assert.Contains(reason, Assert.Single(model.GeometryImportWarnings));
    }

    [Fact]
    public void Open_RejectsAMissingEndProfile()
    {
        var body = new StepBody();
        int start = Rectangle(body, 4, 4);
        int solid = body.Add($"IFCEXTRUDEDAREASOLIDTAPERED(#{start},$,#{body.Direction(0, 0, 1)},3.,$)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", solid);

        Assert.Null(Mesh(model));
        Assert.Contains("end swept area", Assert.Single(model.GeometryImportWarnings));
    }

    [Fact]
    public void Open_RejectsProfilesWithVoids()
    {
        var body = new StepBody();
        int Ring(double half) => body.Add($"IFCPOLYLINE((#{body.Point(-half, -half)},#{body.Point(half, -half)},#{body.Point(half, half)},#{body.Point(-half, half)},#{body.Point(-half, -half)}))");
        int WithHole(double half) => body.Add($"IFCARBITRARYPROFILEDEFWITHVOIDS(.AREA.,$,#{Ring(half)},(#{Ring(half / 2)}))");
        var model = Open(body, WithHole(4), WithHole(2), depth: 3);

        Assert.Null(Mesh(model));
        Assert.Contains("voids", Assert.Single(model.GeometryImportWarnings));
    }

    [Fact]
    public void Open_TaperedItemWorksAsAnOperandOfABooleanDifference()
    {
        var body = new StepBody();
        int frustum = body.Add($"IFCEXTRUDEDAREASOLIDTAPERED(#{Rectangle(body, 4, 4)},$,#{body.Direction(0, 0, 1)},3.,#{Rectangle(body, 2, 2)})");
        // A 1 x 1 x 2 bar through the base of the frustum removes the 1 x 1 x 1 part inside it.
        int below = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(0, 0, -1)},$,$)");
        int cutter = body.Add($"IFCEXTRUDEDAREASOLID(#{Rectangle(body, 1, 1)},#{below},#{body.Direction(0, 0, 1)},2.)");
        int difference = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{frustum},#{cutter})");
        var model = GeometryItemFile.Open("IFC4", body, "CSG", difference);

        var mesh = Mesh(model);
        Assert.NotNull(mesh);
        Assert.Empty(model.BooleanImportWarnings);
        Assert.Equal(28.0 - 1.0, Volume(mesh), 6);
    }
}
