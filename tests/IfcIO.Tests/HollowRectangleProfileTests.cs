using IfcIO.Geometry;
using IfcIO.Schema;
using IfcIO.Validation;
using Xunit;

namespace IfcIO.Tests;

public class HollowRectangleProfileTests
{
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void HollowRectangle_RoundTripsWithAnOpenInteriorAndExactQuantities(IfcSchema schema)
    {
        var model = IfcModel.Create("Hollow sections", schema);
        var element = model.AddExtrudedRectangle("Tube", 6, 4, 3, position: new(20, 29, 4));
        var offset = new IfcVector3(-1, 1, 0);
        element.Solid!.Profile = new IfcRectangleHollowProfileDef(6, 4, 0.5, offset, "RHS", -Math.PI / 2);

        string step = model.ToStepString();
        Assert.Contains("IFCRECTANGLEHOLLOWPROFILEDEF", step);
        var reopened = IfcModel.Open(new StringReader(step));
        Assert.Empty(reopened.RepresentationImportWarnings);
        var actual = Assert.Single(reopened.AllElements);
        var profile = Assert.IsType<IfcRectangleHollowProfileDef>(actual.Solid?.Profile);
        Assert.Equal(offset, profile.Position);
        Assert.Equal(-Math.PI / 2, profile.RotationRadians, 12);
        Assert.Equal("RHS", profile.ProfileName);
        Assert.Equal(6, profile.XDim);
        Assert.Equal(4, profile.YDim);
        Assert.Equal(0.5, profile.WallThickness);
        Assert.Equal(9, IfcQuantityCalculator.ComputeProfileArea(profile), 10);
        Assert.Equal(36, IfcQuantityCalculator.ComputeProfilePerimeter(profile), 10);

        var mesh = Assert.IsType<IfcMesh>(actual.Mesh);
        var bounds = mesh.BoundingBox;
        Assert.Equal(new IfcVector3(17, 27, 4), bounds.Min);
        Assert.Equal(new IfcVector3(21, 33, 7), bounds.Max);
        Assert.Equal(27, IfcQuantityCalculator.ComputeMeshVolume(mesh), 10);
        Assert.Equal(126, IfcQuantityCalculator.ComputeMeshSurfaceArea(mesh), 10);
        Assert.Equal(32, mesh.TriangleCount);
        var pairedEdges = new Dictionary<(int, int), int>();
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            Add(mesh.Indices[i], mesh.Indices[i + 1]);
            Add(mesh.Indices[i + 1], mesh.Indices[i + 2]);
            Add(mesh.Indices[i + 2], mesh.Indices[i]);
        }
        Assert.All(pairedEdges.Values, uses => Assert.Equal(2, uses));
        void Add(int a, int b)
        {
            var key = (Math.Min(a, b), Math.Max(a, b));
            pairedEdges[key] = pairedEdges.GetValueOrDefault(key) + 1;
        }
    }

    [Theory]
    [InlineData("0.5,0.1,$")]
    [InlineData("0.5,$,0.2")]
    [InlineData("2.,$,$")]
    public void Open_UnsupportedFilletsOrClosedInteriorAreReported(string parameters)
    {
        var model = IfcModel.Create("Unsupported hollow section", IfcSchema.Ifc4);
        var element = model.AddExtrudedRectangle("Tube", 6, 4, 3);
        element.Solid!.Profile = new IfcRectangleHollowProfileDef(6, 4, 0.5);
        string step = model.ToStepString().Replace("IFCRECTANGLEHOLLOWPROFILEDEF(.AREA.,$,$,6.,4.,0.5,$,$)",
            "IFCRECTANGLEHOLLOWPROFILEDEF(.AREA.,$,$,6.,4.," + parameters + ")", StringComparison.Ordinal);
        var reopened = IfcModel.Open(new StringReader(step));

        var actual = Assert.Single(reopened.AllElements);
        Assert.Null(actual.Solid);
        Assert.Null(actual.Mesh);
        Assert.Equal("IFCEXTRUDEDAREASOLID", Assert.Single(reopened.RepresentationImportWarnings).ItemType);
    }

    [Fact]
    public void ThicknessCannotConsumeTheOpening()
    {
        var model = IfcModel.Create("Invalid tube", IfcSchema.Ifc4);
        var element = model.AddExtrudedRectangle("Tube", 6, 4, 3);
        element.Solid!.Profile = new IfcRectangleHollowProfileDef(6, 4, 2);
        Assert.Contains(IfcValidator.Validate(model).Issues, i => i.RuleId == "IFC_PROFILE_DIMENSIONS");
        Assert.Throws<InvalidDataException>(() => model.ToStepString());
    }

    [Fact]
    public void HollowRectangle_BaseQuantitiesUseOuterDimensions()
    {
        var model = IfcModel.Create("Hollow rectangle", IfcSchema.Ifc4);
        var element = model.AddExtrudedRectangle("Section", 6, 4, 3, ifcType: "IFCBUILDINGELEMENTPROXY");
        element.Solid!.Profile = new IfcRectangleHollowProfileDef(6, 4, 0.5);
        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));

        var quantities = IfcQuantityCalculator.CalculateBaseQuantities(Assert.Single(reopened.AllElements));

        Assert.Equal(6, quantities.GetLength("Length"));
        Assert.Equal(4, quantities.GetLength("Width"));
        Assert.Equal(27, quantities.GetVolume("GrossVolume"));
    }
}
