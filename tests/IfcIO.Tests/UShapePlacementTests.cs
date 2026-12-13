using System.Text.RegularExpressions;
using IfcIO.Core;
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
        var profile = new IfcUShapeProfileDef(10, 4, 1, 1, position: new(2, -5, 0), name: "U")
        {
            RotationRadians = Math.PI / 2,
        };
        e.Solid!.Profile = profile;

        string step = model.ToStepString();
        var file = StepReader.Read(new StringReader(step));
        var channel = Assert.Single(file.OfType("IFCUSHAPEPROFILEDEF"));
        var placement = file.Find(channel.GetRef(2));
        Assert.Equal("(2.,-3.)", file.Find(placement?.GetRef(0))?.GetRaw(0));

        var actualModel = IfcModel.Open(new StringReader(step));
        Assert.Empty(actualModel.RepresentationImportWarnings);
        var element = Assert.Single(actualModel.AllElements);
        var actual = Assert.IsType<IfcUShapeProfileDef>(element.Solid?.Profile);
        Assert.Equal(profile.Position.X, actual.Position.X, 12);
        Assert.Equal(profile.Position.Y, actual.Position.Y, 12);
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
        model.AddExtrudedRectangle("Channel", 1, 1, 3).Solid!.Profile = new IfcUShapeProfileDef(10, 4, 1, 1, position: new(-2, 0, 0));
        string step = model.ToStepString();
        var file = StepReader.Read(new StringReader(step));
        Assert.Equal("$", Assert.Single(file.OfType("IFCUSHAPEPROFILEDEF")).Arguments[2]);

        var actual = IfcModel.Open(new StringReader(step));
        var mesh = Assert.IsType<IfcMesh>(Assert.Single(actual.AllElements).Mesh);
        Assert.Equal(new IfcVector3(-2, -5, 0), mesh.BoundingBox.Min);
        Assert.Equal(new IfcVector3(2, 5, 3), mesh.BoundingBox.Max);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Channel_AuthoredWebPositionKeepsBoundsAndWritesIfcCentre(IfcSchema schema)
    {
        var model = IfcModel.Create("Channel web placement", schema);
        var profile = new IfcUShapeProfileDef(10, 4, 1, 1, position: new(2, -3, 0));
        var element = model.AddExtrudedRectangle("Channel", 1, 1, 3);
        element.Solid!.Profile = profile;

        var mesh = element.Solid.ToMesh();
        Assert.Equal(new IfcVector3(2, -8, 0), mesh.BoundingBox.Min);
        Assert.Equal(new IfcVector3(6, 2, 3), mesh.BoundingBox.Max);

        string step = model.ToStepString();
        var file = StepReader.Read(new StringReader(step));
        var channel = Assert.Single(file.OfType("IFCUSHAPEPROFILEDEF"));
        var placement = file.Find(channel.GetRef(2));
        var point = file.Find(placement?.GetRef(0));
        Assert.Equal("(4.,-3.)", point?.GetRaw(0));

        var reopened = IfcModel.Open(new StringReader(step));
        var actual = Assert.Single(reopened.AllElements);
        Assert.Equal(profile.Position, Assert.IsType<IfcUShapeProfileDef>(actual.Solid?.Profile).Position);
        Assert.Equal(mesh.Vertices, Assert.IsType<IfcMesh>(actual.Mesh).Vertices);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void RotatedChannel_PreservesSubMicrometreExtrusionDepth(IfcSchema schema)
    {
        const double depth = 4e-7;
        var model = IfcModel.Create("Thin channel extrusion", schema);
        model.LengthUnit = IfcLengthUnit.Metre;
        model.AddExtrudedRectangle("Channel", 1, 1, 3).Solid!.Profile = new IfcUShapeProfileDef(10, 4, 1, 1)
        {
            RotationRadians = Math.PI / 2,
        };

        string step = Regex.Replace(model.ToStepString(), @"(IFCEXTRUDEDAREASOLID\([^;\r\n]+,)3\.\);", match => match.Groups[1].Value + "4.E-7);")
            .Replace(",'Model',3,1.E-05,", ",'Model',3,1.E-09,", StringComparison.Ordinal);
        var imported = IfcModel.Open(new StringReader(step));
        var before = Assert.Single(imported.AllElements);
        Assert.Equal(depth, Assert.IsType<IfcExtrudedAreaSolid>(before.Solid).Depth);

        var reopened = IfcModel.Open(new StringReader(imported.ToStepString()));
        Assert.Empty(reopened.RepresentationImportWarnings);
        var actual = Assert.Single(reopened.AllElements);
        Assert.Equal(depth, Assert.IsType<IfcExtrudedAreaSolid>(actual.Solid).Depth);
        var mesh = Assert.IsType<IfcMesh>(actual.Mesh);
        Assert.Equal(depth, mesh.BoundingBox.Max.Z - mesh.BoundingBox.Min.Z);
        Assert.Equal(16 * depth, IfcQuantityCalculator.ComputeMeshVolume(mesh), 15);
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
