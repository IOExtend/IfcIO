using IfcIO.Geometry;
using IfcIO.Schema;
using IfcIO.Validation;
using Xunit;

namespace IfcIO.Tests;

public class TShapeProfileTests
{
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Tee_RoundTripsTheRotatedWebAndFlange(IfcSchema schema)
    {
        var model = IfcModel.Create("Sharp steel tee", schema);
        var element = model.AddExtrudedRectangle("Tee", 8, 6, 3, position: new(20, 29, 4));
        var offset = new IfcVector3(-1, 1, 0);
        double? centre = schema == IfcSchema.Ifc2x3 ? 0.8 : null;
        element.Solid!.Profile = new IfcTShapeProfileDef(6, 8, 2, 1, offset, "T80", -Math.PI / 2)
        {
            CentreOfGravityInY = centre
        };

        string step = model.ToStepString();
        Assert.Contains("IFCTSHAPEPROFILEDEF", step);
        var reopened = IfcModel.Open(new StringReader(step));
        Assert.Empty(reopened.RepresentationImportWarnings);
        var actual = Assert.Single(reopened.AllElements);
        var profile = Assert.IsType<IfcTShapeProfileDef>(actual.Solid?.Profile);
        Assert.Equal(offset, profile.Position);
        Assert.Equal(-Math.PI / 2, profile.RotationRadians, 12);
        Assert.Equal("T80", profile.ProfileName);
        Assert.Equal(6, profile.Depth);
        Assert.Equal(8, profile.FlangeWidth);
        Assert.Equal(2, profile.WebThickness);
        Assert.Equal(1, profile.FlangeThickness);
        Assert.Equal(centre, profile.CentreOfGravityInY);
        Assert.Equal(18, IfcQuantityCalculator.ComputeProfileArea(profile), 10);
        Assert.Equal(28, IfcQuantityCalculator.ComputeProfilePerimeter(profile), 10);

        var mesh = Assert.IsType<IfcMesh>(actual.Mesh);
        Assert.Equal(new IfcVector3(16, 26, 4), mesh.BoundingBox.Min);
        Assert.Equal(new IfcVector3(22, 34, 7), mesh.BoundingBox.Max);
        Assert.Contains(new IfcVector3(21, 29, 4), mesh.Vertices);
        Assert.Contains(new IfcVector3(21, 31, 4), mesh.Vertices);
        Assert.Equal(28, mesh.TriangleCount);
        Assert.Equal(54, IfcQuantityCalculator.ComputeMeshVolume(mesh), 10);
        Assert.Equal(120, IfcQuantityCalculator.ComputeMeshSurfaceArea(mesh), 10);
    }

    [Theory]
    [InlineData("0.25,$,$,$,$")]
    [InlineData("$,0.25,$,$,$")]
    [InlineData("$,$,0.25,$,$")]
    [InlineData("$,$,$,0.1,$")]
    [InlineData("$,$,$,$,0.1")]
    public void Open_TaperOrRadiusIsReportedWithoutASimplifiedFalseTee(string optionalParameters)
    {
        var model = IfcModel.Create("Unsupported tee", IfcSchema.Ifc4);
        var element = model.AddExtrudedRectangle("Tee", 8, 6, 3);
        element.Solid!.Profile = new IfcTShapeProfileDef(6, 8, 2, 1);
        string step = model.ToStepString().Replace("IFCTSHAPEPROFILEDEF(.AREA.,$,$,6.,8.,2.,1.,$,$,$,$,$)",
            "IFCTSHAPEPROFILEDEF(.AREA.,$,$,6.,8.,2.,1.," + optionalParameters + ")", StringComparison.Ordinal);

        var reopened = IfcModel.Open(new StringReader(step));
        Assert.Null(Assert.Single(reopened.AllElements).Mesh);
        Assert.Equal("IFCEXTRUDEDAREASOLID", Assert.Single(reopened.RepresentationImportWarnings).ItemType);
    }

    [Theory]
    [InlineData(8, 1)]
    [InlineData(2, 6)]
    public void InvalidSectionsAreReportedAndNotWritten(double web, double flange)
    {
        var model = IfcModel.Create("Invalid tee", IfcSchema.Ifc4);
        var element = model.AddExtrudedRectangle("Tee", 8, 6, 3);
        element.Solid!.Profile = new IfcTShapeProfileDef(6, 8, web, flange);
        Assert.Contains(IfcValidator.Validate(model).Issues, i => i.RuleId == "IFC_PROFILE_DIMENSIONS");
        Assert.Throws<InvalidDataException>(() => model.ToStepString());
    }

    [Fact]
    public void SmallSection_CapFollowsTheConcaveBoundary()
    {
        var model = IfcModel.Create("Small section", IfcSchema.Ifc4);
        var original = model.AddExtrudedRectangle("Section", 4e-5, 2e-5, 1e-4);
        original.Solid!.Profile = new IfcTShapeProfileDef(4e-5, 2e-5, 5e-6, 7e-6);

        var imported = IfcModel.Open(new StringReader(model.ToStepString()));
        var element = Assert.Single(imported.AllElements);
        var mesh = Assert.IsType<IfcMesh>(element.Mesh);
        var profile = Assert.IsType<IfcTShapeProfileDef>(element.Solid?.Profile);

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
        element.Solid!.Profile = new IfcTShapeProfileDef(4, 2, 0.15, 0.75) { CentreOfGravityInY = 0.25 };
        string step = model.ToStepString();
        string invalid = System.Text.RegularExpressions.Regex.Replace(step,
            @"(IFCTSHAPEPROFILEDEF\([^;]+),0\.25\);", "$1," + value + ");");
        Assert.NotEqual(step, invalid);

        var imported = IfcModel.Open(new StringReader(invalid));
        Assert.Null(Assert.Single(imported.AllElements).Mesh);
        Assert.Equal("IFCTSHAPEPROFILEDEF", Assert.Single(imported.RepresentationImportWarnings).SweptProfileType);
    }
}
