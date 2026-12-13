using IfcIO.Geometry;
using IfcIO.Schema;
using IfcIO.Validation;
using Xunit;

namespace IfcIO.Tests;

public class CShapeProfileTests
{
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void CChannel_RoundTripsWithBothLipsAndAnOpenSection(IfcSchema schema)
    {
        var model = IfcModel.Create("Lipped channel", schema);
        var element = model.AddExtrudedRectangle("Channel", 6, 8, 3, position: new(20, 29, 4));
        var offset = new IfcVector3(-1, 1, 0);
        double? centre = schema == IfcSchema.Ifc2x3 ? 1.3 : null;
        element.Solid!.Profile = new IfcCShapeProfileDef(8, 6, 0.5, 1.5, offset, "C80", -Math.PI / 2)
        {
            CentreOfGravityInX = centre
        };

        string step = model.ToStepString();
        Assert.Contains("IFCCSHAPEPROFILEDEF", step);
        var reopened = IfcModel.Open(new StringReader(step));
        Assert.Empty(reopened.RepresentationImportWarnings);
        var actual = Assert.Single(reopened.AllElements);
        var profile = Assert.IsType<IfcCShapeProfileDef>(actual.Solid?.Profile);
        Assert.Equal(offset, profile.Position);
        Assert.Equal(-Math.PI / 2, profile.RotationRadians, 12);
        Assert.Equal("C80", profile.ProfileName);
        Assert.Equal(8, profile.Depth);
        Assert.Equal(6, profile.Width);
        Assert.Equal(0.5, profile.WallThickness);
        Assert.Equal(1.5, profile.Girth);
        Assert.Equal(centre, profile.CentreOfGravityInX);
        Assert.Equal(10.5, IfcQuantityCalculator.ComputeProfileArea(profile), 10);
        Assert.Equal(43, IfcQuantityCalculator.ComputeProfilePerimeter(profile), 10);

        var mesh = Assert.IsType<IfcMesh>(actual.Mesh);
        Assert.Equal(new IfcVector3(15, 27, 4), mesh.BoundingBox.Min);
        Assert.Equal(new IfcVector3(23, 33, 7), mesh.BoundingBox.Max);
        Assert.Contains(new IfcVector3(16.5, 27.5, 4), mesh.Vertices);
        Assert.Contains(new IfcVector3(21.5, 27.5, 4), mesh.Vertices);
        Assert.Equal(44, mesh.TriangleCount);
        Assert.Equal(31.5, IfcQuantityCalculator.ComputeMeshVolume(mesh), 10);
        Assert.Equal(150, IfcQuantityCalculator.ComputeMeshSurfaceArea(mesh), 10);
    }

    [Fact]
    public void Open_NonzeroFilletIsReportedWithoutAFalseSharpChannel()
    {
        var model = IfcModel.Create("Filleted", IfcSchema.Ifc4);
        var element = model.AddExtrudedRectangle("Channel", 6, 8, 3);
        element.Solid!.Profile = new IfcCShapeProfileDef(8, 6, 0.5, 1.5);
        string step = model.ToStepString().Replace("IFCCSHAPEPROFILEDEF(.AREA.,$,$,8.,6.,0.5,1.5,$)",
            "IFCCSHAPEPROFILEDEF(.AREA.,$,$,8.,6.,0.5,1.5,0.25)", StringComparison.Ordinal);

        var reopened = IfcModel.Open(new StringReader(step));
        Assert.Null(Assert.Single(reopened.AllElements).Mesh);
        Assert.Equal("IFCEXTRUDEDAREASOLID", Assert.Single(reopened.RepresentationImportWarnings).ItemType);
    }

    [Theory]
    [InlineData(0.4)]
    [InlineData(4)]
    public void InvalidLipCannotConsumeTheChannelOpening(double girth)
    {
        var model = IfcModel.Create("Invalid lip", IfcSchema.Ifc4);
        var element = model.AddExtrudedRectangle("Channel", 6, 8, 3);
        element.Solid!.Profile = new IfcCShapeProfileDef(8, 6, 0.5, girth);
        Assert.Contains(IfcValidator.Validate(model).Issues, i => i.RuleId == "IFC_PROFILE_DIMENSIONS");
        Assert.Throws<InvalidDataException>(() => model.ToStepString());
    }

    [Fact]
    public void SmallSection_CapFollowsTheConcaveBoundary()
    {
        var model = IfcModel.Create("Small section", IfcSchema.Ifc4);
        var original = model.AddExtrudedRectangle("Section", 4e-5, 2e-5, 1e-4);
        original.Solid!.Profile = new IfcCShapeProfileDef(4e-5, 2e-5, 5e-6, 1e-5);

        var imported = IfcModel.Open(new StringReader(model.ToStepString()));
        var element = Assert.Single(imported.AllElements);
        var mesh = Assert.IsType<IfcMesh>(element.Mesh);
        var profile = Assert.IsType<IfcCShapeProfileDef>(element.Solid?.Profile);

        double area = 0;
        int capTriangles = 0;
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]];
            var b = mesh.Vertices[mesh.Indices[i + 1]];
            var c = mesh.Vertices[mesh.Indices[i + 2]];
            if (a.Z != 1e-4 || b.Z != 1e-4 || c.Z != 1e-4) continue;

            double triangle = IfcVector3.Cross(b - a, c - a).Z / 2.0;
            Assert.True(triangle > 0);
            area += triangle;
            capTriangles++;
        }

        Assert.Equal(profile.GetBoundaryPoints().Count - 2, capTriangles);
        Assert.Equal(IfcQuantityCalculator.ComputeProfileArea(profile), area, tolerance: 1e-18);
        Assert.Empty(imported.RepresentationImportWarnings);
    }

    [Theory]
    [InlineData(".T.")]
    [InlineData("*")]
    public void Ifc2x3_MalformedCentreOfGravitySkipsExtrusion(string value)
    {
        var model = IfcModel.Create("Legacy section", IfcSchema.Ifc2x3);
        var element = model.AddExtrudedRectangle("Section", 4, 2, 1);
        element.Solid!.Profile = new IfcCShapeProfileDef(4, 2, 0.15, 0.75) { CentreOfGravityInX = 0.25 };
        string step = model.ToStepString();
        string invalid = System.Text.RegularExpressions.Regex.Replace(step,
            @"(IFCCSHAPEPROFILEDEF\([^;]+),0\.25\);", "$1," + value + ");");
        Assert.NotEqual(step, invalid);

        var imported = IfcModel.Open(new StringReader(invalid));
        Assert.Null(Assert.Single(imported.AllElements).Mesh);
        Assert.Equal("IFCCSHAPEPROFILEDEF", Assert.Single(imported.RepresentationImportWarnings).SweptProfileType);
    }
}
