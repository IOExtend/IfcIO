using IfcIO.Geometry;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class IShapeFilletTests
{
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void FilletedIShape_RoundTripsAndMeshesFourInnerFillets(IfcSchema schema)
    {
        var model = IfcModel.Create("Filleted I-section", schema);
        var element = model.AddExtrudedRectangle("Beam", 1, 1, 1);
        var center = new IfcVector3(3, -5, 0);
        element.Solid!.Profile = new IfcIShapeProfileDef(20, 30, 4, 3, 2, center, "I-section");
        element.Solid.Depth = 10;
        var restored = Assert.Single(IfcModel.Open(new StringReader(model.ToStepString())).AllElements);
        var section = Assert.IsType<IfcIShapeProfileDef>(restored.Solid!.Profile);
        Assert.Equal(2, section.FilletRadius);
        Assert.Equal(center, section.Position);
        double area = 2 * 20 * 3 + 4 * (30 - 2 * 3) + (4 - Math.PI) * 4;
        double perimeter = 2 * (30 + 2 * 20 - 4) - (8 - 2 * Math.PI) * 2;
        Assert.Equal(area, IfcQuantityCalculator.ComputeProfileArea(section), 10);
        Assert.Equal(perimeter, IfcQuantityCalculator.ComputeProfilePerimeter(section), 10);
        var mesh = Assert.IsType<IfcMesh>(restored.Mesh);
        Assert.True(mesh.TriangleCount > 44);
        Assert.Equal(-7, mesh.BoundingBox.Min.X, 10);
        Assert.Equal(13, mesh.BoundingBox.Max.X, 10);
        Assert.Equal(-20, mesh.BoundingBox.Min.Y, 10);
        Assert.Equal(10, mesh.BoundingBox.Max.Y, 10);
        double volume = IfcQuantityCalculator.ComputeMeshVolume(restored.Solid.ToMesh(segments: 512));
        Assert.InRange(volume, area * 10, area * 10 + 0.01);
    }

    [Theory]
    [InlineData(20, 30, 4, 3, 8)] // Horizontal tangent reaches the flange edge.
    [InlineData(30, 20, 4, 3, 7)] // Vertical tangents meet halfway down the web.
    [InlineData(0.417, 0.988, 0.151, 0.031, 0.133)] // Width limit, metres.
    [InlineData(0.401, 0.53, 0.143, 0.25, 0.015)] // Depth limit, metres.
    [InlineData(0.3, 0.6, 0.1, 0.1, 0.1)] // Width limit that rounds below the radius.
    [InlineData(0.3, 0.3, 0.1, 0.1, 0.05)] // Depth limit that rounds below the radius.
    public void MaximumFilletRadius_DoesNotDuplicateBoundaryVertices(double width, double depth, double web, double flange, double radius)
    {
        var section = new IfcIShapeProfileDef(width, depth, web, flange, radius);
        Assert.True(section.HasValidFillet);
        double area = 2 * width * flange + web * (depth - 2 * flange) + (4 - Math.PI) * radius * radius;
        Assert.Equal(area, IfcQuantityCalculator.ComputeProfileArea(section), 10);
        foreach (int segments in new[] { 16, 32 })
        {
            var points = section.GetBoundaryPoints(segments);
            Assert.True(points.Count > 12);
            for (int i = 0; i < points.Count; i++)
                Assert.True((points[i] - points[(i + 1) % points.Count]).Length > 1e-6 * width);

            var mesh = new IfcExtrudedAreaSolid(section, 1).ToMesh(segments);
            Assert.Equal(4 * points.Count - 4, mesh.TriangleCount);
            GeometryItemFile.AssertClosed(mesh);
            // Chords across the concave fillets add a little material to the exact section.
            Assert.InRange(GeometryItemFile.SignedVolume(mesh), area, area + 0.1 * radius * radius);
        }
    }

    [Theory]
    [InlineData(0.6, 0.1)]
    [InlineData(0.3, 0.05)]
    public void MaximumMetreRadius_OpensAndSavesWithoutIssues(double depth, double radius)
    {
        var model = OpenBeam(new IfcIShapeProfileDef(0.3, depth, 0.1, 0.1, radius));
        for (int pass = 0; pass < 2; pass++)
        {
            Assert.Empty(model.GeometryImportWarnings);
            Assert.DoesNotContain(model.Validate().Issues, i => i.RuleId == "IFC_PROFILE_SECTION");
            Assert.True(Assert.Single(model.AllElements).Mesh!.TriangleCount > 44);
            model = IfcModel.Open(new StringReader(model.ToStepString()));
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(60)]
    public void UnfittingFilletRadius_OpensSharpIsReportedAndResaves(double radius)
    {
        var model = OpenBeam(new IfcIShapeProfileDef(100, 200, 10, 10, radius));
        for (int pass = 0; pass < 2; pass++)
        {
            var element = Assert.Single(model.AllElements);
            var section = Assert.IsType<IfcIShapeProfileDef>(element.Solid!.Profile);
            Assert.Equal(radius, section.FilletRadius);
            Assert.Equal(44, element.Mesh!.TriangleCount);
            GeometryItemFile.AssertClosed(element.Mesh);
            Assert.Equal(2 * 100 * 10 + 10 * 180, IfcQuantityCalculator.ComputeProfileArea(section), 9);
            Assert.Equal(2 * (200 + 2 * 100 - 10), IfcQuantityCalculator.ComputeProfilePerimeter(section), 9);
            Assert.Contains("fillet radius", Assert.Single(model.GeometryImportWarnings));
            Assert.Contains(model.Validate().Issues, i => i.RuleId == "IFC_PROFILE_SECTION");
            model = IfcModel.Open(new StringReader(model.ToStepString()));
        }
    }

    [Fact]
    public void NonFiniteFilletRadius_IsReportedAndOmittedOnSave()
    {
        var model = IfcModel.Create("Invalid I-section", IfcSchema.Ifc4);
        var section = new IfcIShapeProfileDef(20, 30, 4, 3, double.PositiveInfinity);
        model.AddExtrudedRectangle("Beam", 1, 1, 1).Solid!.Profile = section;
        Assert.Equal(12, section.GetBoundaryPoints().Count);
        Assert.Contains(model.Validate().Issues, i => i.RuleId == "IFC_PROFILE_SECTION");
        var restored = Assert.Single(IfcModel.Open(new StringReader(model.ToStepString())).AllElements);
        Assert.Null(Assert.IsType<IfcIShapeProfileDef>(restored.Solid!.Profile).FilletRadius);
    }

    /// <summary>Opens a one-beam file with the section.</summary>
    private static IfcModel OpenBeam(IfcIShapeProfileDef section)
    {
        var body = new StepBody();
        string dimensions = string.Join(",", new[]
        {
            section.OverallWidth, section.OverallDepth, section.WebThickness, section.FlangeThickness, section.FilletRadius!.Value,
        }.Select(StepBody.Real));
        int profile = body.Add($"IFCISHAPEPROFILEDEF(.AREA.,$,$,{dimensions},$,$)");
        int solid = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},$,#{body.Direction(0, 0, 1)},1.)");
        return GeometryItemFile.Open("IFC4", body, "SweptSolid", solid);
    }
}
