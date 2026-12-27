using IfcIO.Geometry;
using IfcIO.Schema;
using IfcIO.Validation;
using Xunit;

namespace IfcIO.Tests;

public class ZShapeProfileTests
{
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ZSection_RoundTripsWithOppositeFlangesAndWorldPlacement(IfcSchema schema)
    {
        var model = IfcModel.Create("Z-section", schema);
        var original = model.AddExtrudedRectangle("Zed", 9, 12, 5, position: new(20, 30, 4));
        original.Solid!.Profile = new IfcZShapeProfileDef(12, 5, 1, 2, new(3, -2, 0), "Z120", Math.PI / 2);
        string step = model.ToStepString();
        Assert.Contains("IFCZSHAPEPROFILEDEF(.AREA.,'Z120',", step);

        var imported = IfcModel.Open(new StringReader(step));
        Assert.Empty(imported.RepresentationImportWarnings);
        var element = Assert.Single(imported.AllElements);
        var profile = Assert.IsType<IfcZShapeProfileDef>(element.Solid?.Profile);
        Assert.Equal("Z120", profile.ProfileName);
        Assert.Equal((12.0, 5.0, 1.0, 2.0), (profile.Depth, profile.FlangeWidth, profile.WebThickness, profile.FlangeThickness));
        Assert.Equal(new IfcVector3(3, -2, 0), profile.Position);
        Assert.Equal(Math.PI / 2, profile.RotationRadians, 12);
        Assert.Equal(28, IfcQuantityCalculator.ComputeProfileArea(profile), 10);
        Assert.Equal(42, IfcQuantityCalculator.ComputeProfilePerimeter(profile), 10);

        var mesh = Assert.IsType<IfcMesh>(element.Mesh);
        (double X, double Y)[] world = [(29, 27.5), (29, 32.5), (27, 32.5), (27, 28.5),
            (17, 28.5), (17, 23.5), (19, 23.5), (19, 27.5)];
        Assert.Equal(16, mesh.Vertices.Distinct().Count());
        foreach (var (x, y) in world)
            foreach (double z in new[] { 4.0, 9.0 })
                Assert.Contains(mesh.Vertices, p => Math.Abs(p.X - x) < 1e-10 && Math.Abs(p.Y - y) < 1e-10 && Math.Abs(p.Z - z) < 1e-10);
        Assert.Equal(28, mesh.TriangleCount);
        Assert.Equal(140, IfcQuantityCalculator.ComputeMeshVolume(mesh), 9);
        Assert.Equal(266, IfcQuantityCalculator.ComputeMeshSurfaceArea(mesh), 9);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 0, 5, 12, 9)]
    [InlineData(IfcSchema.Ifc2x3, Math.PI / 2, 8, 15, 12)]
    [InlineData(IfcSchema.Ifc4, 0, 8, 15, 12)]
    [InlineData(IfcSchema.Ifc4, Math.PI / 2, 5, 12, 9)]
    public void ZSection_BaseQuantitiesUseOverallDimensionsAfterRoundTrip(
        IfcSchema schema, double rotation, double flangeWidth, double expectedLength, double expectedWidth)
    {
        var model = IfcModel.Create("Z-section quantities", schema);
        var element = model.AddExtrudedRectangle("Zed", 1, 1, 5);
        element.Solid!.Profile = new IfcZShapeProfileDef(12, flangeWidth, 1, 2, rotationRadians: rotation);

        var imported = IfcModel.Open(new StringReader(model.ToStepString()));
        Assert.Empty(imported.RepresentationImportWarnings);
        var actual = Assert.Single(imported.AllElements);
        Assert.IsType<IfcZShapeProfileDef>(actual.Solid?.Profile);
        var quantities = IfcQuantityCalculator.CalculateBaseQuantities(actual);
        Assert.Equal(expectedLength, quantities.GetLength("Length"));
        Assert.Equal(expectedWidth, quantities.GetLength("Width"));
    }

    [Theory]
    [InlineData("5,$")]
    [InlineData("-0.25,$")]
    [InlineData(".T.,$")]
    [InlineData("$,0.25")]
    [InlineData("$,.T.")]
    public void Open_DoesNotFlattenUnsupportedRadii(string radii)
    {
        var model = IfcModel.Create("Rounded Z", IfcSchema.Ifc4);
        var element = model.AddExtrudedRectangle("Zed", 9, 12, 5);
        element.Solid!.Profile = new IfcZShapeProfileDef(12, 5, 1, 2);
        string step = model.ToStepString().Replace("IFCZSHAPEPROFILEDEF(.AREA.,$,$,12.,5.,1.,2.,$,$)",
            $"IFCZSHAPEPROFILEDEF(.AREA.,$,$,12.,5.,1.,2.,{radii})", StringComparison.Ordinal);
        Assert.Contains($"{radii});", step);

        var imported = IfcModel.Open(new StringReader(step));
        Assert.Null(Assert.Single(imported.AllElements).Mesh);
        Assert.Equal("IFCZSHAPEPROFILEDEF", Assert.Single(imported.RepresentationImportWarnings).SweptProfileType);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void RootFilletsRoundTripWithPlacedClosedMeshAndAnalyticQuantities(IfcSchema schema)
    {
        var model = IfcModel.Create("Filleted Z", schema);
        var original = model.AddExtrudedRectangle("Zed", 9, 12, 5, position: new(20, 30, 4));
        original.Solid!.Profile = new IfcZShapeProfileDef(12, 5, 1, 2, new(3, -2, 0), "Z120", Math.PI / 2)
        {
            FilletRadius = 1.25,
        };
        var imported = IfcModel.Open(new StringReader(model.ToStepString()));
        Assert.Empty(imported.RepresentationImportWarnings);
        Assert.Empty(imported.GeometryImportWarnings);
        var element = Assert.Single(imported.AllElements);
        var profile = Assert.IsType<IfcZShapeProfileDef>(element.Solid!.Profile);
        Assert.Equal(1.25, profile.FilletRadius);
        Assert.Equal(new IfcVector3(3, -2, 0), profile.Position);
        Assert.Equal(Math.PI / 2, profile.RotationRadians, 12);
        double area = 28 + (2 - Math.PI / 2) * 1.25 * 1.25;
        Assert.Equal(area, IfcQuantityCalculator.ComputeProfileArea(profile), 10);
        Assert.Equal(42 - (4 - Math.PI) * 1.25, IfcQuantityCalculator.ComputeProfilePerimeter(profile), 10);
        var mesh = element.Solid.ToMesh(512);
        GeometryItemFile.AssertClosed(mesh);
        double chordAreaExcess = 1.25 * 1.25 * (Math.PI / 2 - 128 * Math.Sin(Math.PI / 256));
        Assert.Equal((area + chordAreaExcess) * 5, IfcQuantityCalculator.ComputeMeshVolume(mesh), 8);
        var worldMesh = Assert.IsType<IfcMesh>(element.Mesh);
        GeometryItemFile.AssertBox(worldMesh, new(17, 23.5, 4), new(29, 32.5, 9));
        double delta = 1.25 * (1 - Math.Sqrt(0.5));
        Assert.Contains(worldMesh.Vertices, p => Math.Abs(p.X - (27 - delta)) < 1e-10 &&
            Math.Abs(p.Y - (28.5 + delta)) < 1e-10 && Math.Abs(p.Z - 4) < 1e-10);
        Assert.Contains(worldMesh.Vertices, p => Math.Abs(p.X - (19 + delta)) < 1e-10 &&
            Math.Abs(p.Y - (27.5 - delta)) < 1e-10 && Math.Abs(p.Z - 4) < 1e-10);
    }

    [Theory]
    [InlineData(12, 5, 4)] // flange tips reached
    [InlineData(6, 8, 5)] // web tips reached
    [InlineData(6, 6, 5)] // both tangent limits reached
    public void LimitingRootFilletsKeepClosedGeometry(double depth, double width, double radius)
    {
        var profile = new IfcZShapeProfileDef(depth, width, 1, 1) { FilletRadius = radius };
        var mesh = new IfcExtrudedAreaSolid(profile, 3).ToMesh(512);
        GeometryItemFile.AssertClosed(mesh);
        Assert.True(mesh.TriangleCount > 28);
        Assert.Equal(IfcQuantityCalculator.ComputeProfileArea(profile) * 3,
            IfcQuantityCalculator.ComputeMeshVolume(mesh), tolerance: 0.01);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, null)]
    [InlineData(IfcSchema.Ifc4, 0.0)]
    public void ZeroRootRadiusIsWrittenAccordingToSchema(IfcSchema schema, double? expected)
    {
        var model = IfcModel.Create("Sharp Z", schema);
        model.AddExtrudedRectangle("Zed", 9, 12, 5).Solid!.Profile =
            new IfcZShapeProfileDef(12, 5, 1, 2) { FilletRadius = 0 };
        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        var element = Assert.Single(reopened.AllElements);
        Assert.Equal(expected, Assert.IsType<IfcZShapeProfileDef>(element.Solid!.Profile).FilletRadius);
        Assert.Equal(28, element.Mesh!.TriangleCount);
    }

    [Theory]
    [InlineData(0, 12, 5, false)]
    [InlineData(4, 5, 8, false)] // different tangent limits, same vertex count
    [InlineData(4, 14, 5, true)]
    public void TaperedFilletsRequireCorrespondingTangents(double endRadius, double endDepth, double endWidth, bool supported)
    {
        var body = new StepBody();
        int start = body.Add("IFCZSHAPEPROFILEDEF(.AREA.,$,$,12.,5.,1.,1.,4.,$)");
        int end = body.Add($"IFCZSHAPEPROFILEDEF(.AREA.,$,$,{StepBody.Real(endDepth)},{StepBody.Real(endWidth)},1.,1.,{StepBody.Real(endRadius)},$)");
        int item = body.Add($"IFCEXTRUDEDAREASOLIDTAPERED(#{start},$,#{body.Direction(0, 0, 1)},1.,#{end})");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", item);
        var mesh = GeometryItemFile.Mesh(model);
        if (supported)
        {
            Assert.NotNull(mesh);
            GeometryItemFile.AssertClosed(mesh);
            Assert.Empty(model.GeometryImportWarnings);
        }
        else
        {
            Assert.Null(mesh);
            Assert.Contains(model.GeometryImportWarnings, warning => warning.Contains("fillet outlines do not correspond"));
        }
    }

    [Theory]
    [InlineData(-0.25)]
    [InlineData(5)]
    public void InvalidRootRadiiAreRejected(double radius)
    {
        var model = IfcModel.Create("Invalid Z radius", IfcSchema.Ifc4);
        var element = model.AddExtrudedRectangle("Zed", 9, 12, 5);
        var profile = new IfcZShapeProfileDef(12, 5, 1, 2) { FilletRadius = radius };
        element.Solid!.Profile = profile;
        Assert.Empty(profile.GetBoundaryPoints());
        Assert.Equal(0, IfcQuantityCalculator.ComputeProfileArea(profile));
        Assert.Contains(IfcValidator.Validate(model).Issues, issue => issue.RuleId == "IFC_PROFILE_DIMENSIONS");
        Assert.Throws<InvalidDataException>(() => model.ToStepString());
    }

    [Theory]
    [InlineData(5, 6)]
    [InlineData(1, 2)]
    public void InvalidDimensionsAreRejected(double width, double flangeThickness)
    {
        var model = IfcModel.Create("Invalid Z", IfcSchema.Ifc4);
        var element = model.AddExtrudedRectangle("Zed", 9, 12, 5);
        element.Solid!.Profile = new IfcZShapeProfileDef(12, width, 1, flangeThickness);

        Assert.Contains(IfcValidator.Validate(model).Issues, issue => issue.RuleId == "IFC_PROFILE_DIMENSIONS");
        Assert.Throws<InvalidDataException>(() => model.ToStepString());
    }
}
