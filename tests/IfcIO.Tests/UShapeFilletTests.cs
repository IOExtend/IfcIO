using IfcIO.Geometry;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public sealed class UShapeFilletTests
{
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void FilletsRoundTripWithRotationAndAnalyticQuantities(IfcSchema schema)
    {
        var model = IfcModel.Create("Channel", schema);
        var profile = new IfcUShapeProfileDef(200, 75, 8, 12, 10, new(20, -30, 0))
        {
            RotationRadians = Math.PI / 2,
        };
        model.AddExtrudedRectangle("Channel", 1, 1, 1000).Solid!.Profile = profile;
        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        var element = Assert.Single(reopened.AllElements);
        var section = Assert.IsType<IfcUShapeProfileDef>(element.Solid!.Profile);
        Assert.Equal(10, section.FilletRadius);
        Assert.Equal(profile.RotationRadians, section.RotationRadians, 12);
        double area = 2 * 75 * 12 + 8 * 176 + (2 - Math.PI / 2) * 100;
        double perimeter = 2 * (200 + 2 * 75 - 8) - (4 - Math.PI) * 10;
        Assert.Equal(area, IfcQuantityCalculator.ComputeProfileArea(section), 9);
        Assert.Equal(perimeter, IfcQuantityCalculator.ComputeProfilePerimeter(section), 9);
        var mesh = element.Solid.ToMesh(512);
        GeometryItemFile.AssertClosed(mesh);
        double chordAreaExcess = 100 * (Math.PI / 2 - 128 * Math.Sin(Math.PI / 256));
        Assert.Equal((area + chordAreaExcess) * 1000, IfcQuantityCalculator.ComputeMeshVolume(mesh), 5);
        GeometryItemFile.AssertBox(mesh, new(-80, -30, 0), new(120, 45, 1000));
        Assert.Empty(reopened.GeometryImportWarnings);
    }

    [Theory]
    [InlineData(0.202, 0.0754375, 0.008, 0.012, 0.0674375)]
    [InlineData(0.133, 0.15, 0.008, 0.012, 0.0545)]
    [InlineData(0.13, 0.063, 0.01, 0.012, 0.053)]
    public void LimitingRadiusPreservesClosedMeshThroughSave(double depth, double width, double web, double flange, double radius)
    {
        var model = IfcModel.Create("Limiting channel", IfcSchema.Ifc4);
        model.AddExtrudedRectangle("Channel", 1, 1, 1).Solid!.Profile = new IfcUShapeProfileDef(depth, width, web, flange, radius);
        for (int pass = 0; pass < 2; pass++)
        {
            model = IfcModel.Open(new StringReader(model.ToStepString()));
            var element = Assert.Single(model.AllElements);
            var section = Assert.IsType<IfcUShapeProfileDef>(element.Solid!.Profile);
            Assert.Equal(radius, section.FilletRadius);
            Assert.Empty(model.GeometryImportWarnings);
            Assert.DoesNotContain(model.Validate().Issues, i => i.RuleId == "IFC_PROFILE_SECTION");
            Assert.True(element.Mesh!.TriangleCount > 28);
            GeometryItemFile.AssertClosed(element.Mesh);
        }
    }

    [Theory]
    [InlineData(1e-14)]
    [InlineData(1e-10)]
    [InlineData(0)]
    public void NegligibleRadiusKeepsSharpGeometry(double radius)
    {
        var p = new IfcUShapeProfileDef(0.2, 0.075, 0.008, 0.012, radius);
        var mesh = new IfcExtrudedAreaSolid(p, 1).ToMesh();
        Assert.Equal(28, mesh.TriangleCount);
        GeometryItemFile.AssertClosed(mesh);
    }

    [Theory]
    [InlineData(-0.001)]
    [InlineData(0.1)]
    public void InvalidRadiusIsRetainedButReported(double radius)
    {
        var model = IfcModel.Create("Invalid channel", IfcSchema.Ifc4);
        model.AddExtrudedRectangle("Channel", 1, 1, 1).Solid!.Profile = new IfcUShapeProfileDef(0.2, 0.075, 0.008, 0.012, radius);
        model = IfcModel.Open(new StringReader(model.ToStepString()));
        var element = Assert.Single(model.AllElements);
        Assert.Equal(radius, Assert.IsType<IfcUShapeProfileDef>(element.Solid!.Profile).FilletRadius);
        Assert.Equal(28, element.Mesh!.TriangleCount);
        Assert.Contains(model.GeometryImportWarnings, w => w.Contains("fillet radius"));
        Assert.Contains(model.Validate().Issues, i => i.RuleId == "IFC_PROFILE_SECTION");
    }

    [Fact]
    public void NonFiniteRadiusIsReportedAndOmittedOnSave()
    {
        var model = IfcModel.Create("Channel", IfcSchema.Ifc4);
        var profile = new IfcUShapeProfileDef(0.2, 0.075, 0.008, 0.012, double.PositiveInfinity);
        model.AddExtrudedRectangle("Channel", 1, 1, 1).Solid!.Profile = profile;
        Assert.Contains(model.Validate().Issues, i => i.RuleId == "IFC_PROFILE_SECTION");
        var restored = Assert.Single(IfcModel.Open(new StringReader(model.ToStepString())).AllElements);
        Assert.Null(Assert.IsType<IfcUShapeProfileDef>(restored.Solid!.Profile).FilletRadius);
        Assert.Equal(28, restored.Mesh!.TriangleCount);
    }

    [Theory]
    [InlineData("0.01", "0.012", false)]
    [InlineData("0.01", "$", true)]
    [InlineData("0.065", "0.07", true)]
    public void TaperedChannelMatchesOnlyCorrespondingFilletOutlines(string r1, string r2, bool sharp)
    {
        var body = new StepBody();
        int start = body.Add($"IFCUSHAPEPROFILEDEF(.AREA.,$,$,0.2,0.075,0.01,0.012,{r1},$,$)");
        int end = body.Add($"IFCUSHAPEPROFILEDEF(.AREA.,$,$,0.164,0.09,0.01,0.012,{r2},$,$)");
        int item = body.Add($"IFCEXTRUDEDAREASOLIDTAPERED(#{start},$,#{body.Direction(0, 0, 1)},1.,#{end})");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", item);
        var mesh = GeometryItemFile.Mesh(model);
        Assert.NotNull(mesh);
        GeometryItemFile.AssertClosed(mesh);
        if (sharp)
        {
            Assert.Equal(16, mesh.Vertices.Count);
            Assert.Contains(model.GeometryImportWarnings, w => w.Contains("outlines do not match"));
        }
        else
        {
            Assert.True(mesh.Vertices.Count > 16);
            Assert.Empty(model.GeometryImportWarnings);
        }
    }
}
