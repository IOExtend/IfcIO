using IfcIO.Geometry;
using IfcIO.Schema;
using IfcIO.Validation;
using Xunit;

namespace IfcIO.Tests;

public class UShapePlacementTests
{
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Channel_RotatesAroundItsBoundingBoxCentreOnReadAndWrite(IfcSchema schema)
    {
        var model = IfcModel.Create("Channel placement", schema);
        var e = model.AddExtrudedRectangle("Channel", 1, 1, 3, position: new(20, 30, 40));
        var profile = new IfcUShapeProfileDef(10, 4, 1, 1, position: new(2, -3, 0), name: "U")
        {
            RotationRadians = Math.PI / 2,
        };
        e.Solid!.Profile = profile;

        var actualModel = IfcModel.Open(new StringReader(model.ToStepString()));
        Assert.Empty(actualModel.RepresentationImportWarnings);
        var element = Assert.Single(actualModel.AllElements);
        var actual = Assert.IsType<IfcUShapeProfileDef>(element.Solid?.Profile);
        Assert.Equal(profile.Position, actual.Position);
        Assert.Equal(profile.RotationRadians, actual.RotationRadians, 12);
        var mesh = Assert.IsType<IfcMesh>(element.Mesh);
        Assert.Equal(new IfcVector3(17, 25, 40), mesh.BoundingBox.Min);
        Assert.Equal(new IfcVector3(27, 29, 43), mesh.BoundingBox.Max);
        Assert.Contains(new IfcVector3(18, 26, 40), mesh.Vertices);
        Assert.Contains(new IfcVector3(26, 26, 40), mesh.Vertices);
        Assert.Equal(48, IfcQuantityCalculator.ComputeMeshVolume(mesh), 10);

        var second = IfcModel.Open(new StringReader(actualModel.ToStepString()));
        var roundTrip = Assert.IsType<IfcMesh>(Assert.Single(second.AllElements).Mesh);
        Assert.Equal(mesh.Vertices, roundTrip.Vertices);
        Assert.Equal(mesh.Indices, roundTrip.Indices);
    }

    [Fact]
    public void Channel_No2DPositionUsesTheProfileCentreAtTheOrigin()
    {
        var model = IfcModel.Create("Default profile placement", IfcSchema.Ifc4);
        model.AddExtrudedRectangle("Channel", 1, 1, 3).Solid!.Profile = new IfcUShapeProfileDef(10, 4, 1, 1);
        var actual = IfcModel.Open(new StringReader(model.ToStepString()));
        var mesh = Assert.IsType<IfcMesh>(Assert.Single(actual.AllElements).Mesh);
        Assert.Equal(new IfcVector3(-2, -5, 0), mesh.BoundingBox.Min);
        Assert.Equal(new IfcVector3(2, 5, 3), mesh.BoundingBox.Max);
    }

    [Fact]
    public void Channel_NonFiniteRotationIsRejected()
    {
        var model = IfcModel.Create("Invalid channel placement", IfcSchema.Ifc4);
        model.AddExtrudedRectangle("Channel", 1, 1, 3).Solid!.Profile = new IfcUShapeProfileDef(10, 4, 1, 1)
        {
            RotationRadians = double.NaN,
        };
        Assert.Contains(IfcValidator.Validate(model).Issues, issue => issue.RuleId == "IFC_PROFILE_PLACEMENT");
        Assert.Throws<InvalidDataException>(() => model.ToStepString());
    }
}
