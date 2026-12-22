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
    public void MaximumFilletRadius_DoesNotDuplicateBoundaryVertices(double width, double depth, double web, double flange, double radius)
    {
        var section = new IfcIShapeProfileDef(width, depth, web, flange, radius);
        var points = section.GetBoundaryPoints(32);
        Assert.True(points.Count > 12);
        Assert.Equal(points.Count, points.Distinct().Count());
        Assert.True(new IfcExtrudedAreaSolid(section, 1).ToMesh(32).TriangleCount > 44);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(8.01)]
    public void InvalidFilletRadius_IsReportedAndNotWritten(double radius)
    {
        var model = IfcModel.Create("Invalid I-section", IfcSchema.Ifc4);
        var element = model.AddExtrudedRectangle("Beam", 1, 1, 1);
        var section = new IfcIShapeProfileDef(20, 30, 4, 3, radius);
        element.Solid!.Profile = section;
        Assert.Empty(section.GetBoundaryPoints());
        Assert.Contains(model.Validate().Issues, i => i.RuleId == "IFC_PROFILE_SECTION");
        Assert.Throws<InvalidDataException>(() => model.ToStepString());
    }
}
