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
    [InlineData("0.25,$")]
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
