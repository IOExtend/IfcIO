using IfcIO.Geometry;
using IfcIO.Schema;
using IfcIO.Validation;
using Xunit;

namespace IfcIO.Tests;

public class RoundedRectangleProfileTests
{
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void RoundedRectangle_RoundTripsPlacementAndRetainsItsTrueQuantities(IfcSchema schema)
    {
        var model = IfcModel.Create("Rounded", schema);
        var origin = new IfcVector3(3, 5, 0);
        var element = model.AddExtrudedRectangle("Rounded beam", 8, 4, 6);
        element.Solid!.Profile = new IfcRoundedRectangleProfileDef(8, 4, 1, origin,
            "R1", rotationRadians: Math.PI / 2);

        string step = model.ToStepString();
        Assert.Contains("IFCROUNDEDRECTANGLEPROFILEDEF", step);
        using var reader = new StringReader(step);
        var actual = Assert.Single(IfcModel.Open(reader).AllElements);
        var profile = Assert.IsType<IfcRoundedRectangleProfileDef>(actual.Solid!.Profile);
        Assert.Equal(8, profile.XDim);
        Assert.Equal(4, profile.YDim);
        Assert.Equal(1, profile.RoundingRadius);
        Assert.Equal(origin, profile.Position);
        Assert.Equal("R1", profile.ProfileName);
        Assert.Equal(Math.PI / 2, profile.RotationRadians, 12);
        Assert.Equal(28 + Math.PI, IfcQuantityCalculator.ComputeProfileArea(profile), 12);
        Assert.Equal(16 + 2 * Math.PI, IfcQuantityCalculator.ComputeProfilePerimeter(profile), 12);

        var mesh = Assert.IsType<IfcMesh>(actual.Mesh);
        Assert.Equal(268, mesh.TriangleCount);
        Assert.Equal(1, mesh.BoundingBox.Min.X, 10);
        Assert.Equal(5, mesh.BoundingBox.Max.X, 10);
        Assert.Equal(1, mesh.BoundingBox.Min.Y, 10);
        Assert.Equal(9, mesh.BoundingBox.Max.Y, 10);
        Assert.Equal(0, mesh.BoundingBox.Min.Z, 10);
        Assert.Equal(6, mesh.BoundingBox.Max.Z, 10);
        double fineVolume = IfcQuantityCalculator.ComputeMeshVolume(actual.Solid.ToMesh(segments: 512));
        Assert.InRange(fineVolume, 6 * (28 + Math.PI) - 0.001, 6 * (28 + Math.PI));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 4e-7)]
    [InlineData(IfcSchema.Ifc2x3, 4e-10)]
    [InlineData(IfcSchema.Ifc4, 4e-7)]
    [InlineData(IfcSchema.Ifc4, 4e-10)]
    public void RoundedRectangle_RoundTripsSmallPlacementOffsets(IfcSchema schema, double offset)
    {
        var model = IfcModel.Create("Rounded", schema);
        var position = new IfcVector3(offset, -offset, 0);
        var element = model.AddExtrudedRectangle("Rounded beam", 8, 4, 6);
        element.Solid!.Profile = new IfcRoundedRectangleProfileDef(8, 4, 1, position);

        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        var restored = Assert.IsType<IfcRoundedRectangleProfileDef>(Assert.Single(reopened.AllElements).Solid?.Profile);
        Assert.Equal(position.X, restored.Position.X);
        Assert.Equal(position.Y, restored.Position.Y);
    }

    [Fact]
    public void MaxRadius_DoesNotDuplicateCornersWhenTheStraightSidesVanish()
    {
        var profile = new IfcRoundedRectangleProfileDef(4, 4, 2);
        var points = profile.GetBoundaryPoints();
        Assert.Equal(16, points.Count);
        Assert.Equal(points.Count, points.Distinct().Count());
        Assert.Equal(4 * Math.PI, IfcQuantityCalculator.ComputeProfileArea(profile), 12);
        Assert.Equal(4 * Math.PI, IfcQuantityCalculator.ComputeProfilePerimeter(profile), 12);
        Assert.Equal(60, new IfcExtrudedAreaSolid(profile, 1).ToMesh().TriangleCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2.01)]
    public void InvalidRadius_IsReportedAndNotWritten(double radius)
    {
        var model = IfcModel.Create("Invalid radius", IfcSchema.Ifc4);
        var element = model.AddExtrudedRectangle("Invalid", 8, 4, 6);
        element.Solid!.Profile = new IfcRoundedRectangleProfileDef(8, 4, radius);
        Assert.Contains(IfcValidator.Validate(model).Issues, issue => issue.RuleId == "IFC_PROFILE_DIMENSIONS");
        Assert.Throws<InvalidDataException>(() => model.ToStepString());
    }
}
