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
    [InlineData("$,0.25,$,$,$")]
    [InlineData("$,$,0.25,$,$")]
    [InlineData("$,$,$,0.1,$")]
    [InlineData("$,$,$,$,0.1")]
    public void Open_TaperOrEdgeRadiusIsReportedWithoutASimplifiedFalseTee(string optionalParameters)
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
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void RootFilletsRoundTripAndRetainAnalyticQuantities(IfcSchema schema)
    {
        var model = IfcModel.Create("Filleted tee", schema);
        var element = model.AddExtrudedRectangle("Tee", 8, 6, 3);
        element.Solid!.Profile = new IfcTShapeProfileDef(6, 8, 2, 1, new(2, -3, 0), "Tee", Math.PI / 2)
        {
            FilletRadius = 1.25,
        };

        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        var actual = Assert.Single(reopened.AllElements);
        var section = Assert.IsType<IfcTShapeProfileDef>(actual.Solid!.Profile);
        Assert.Equal(1.25, section.FilletRadius);
        Assert.Equal(Math.PI / 2, section.RotationRadians, 12);
        Assert.Equal(new IfcVector3(2, -3, 0), section.Position);
        double area = 18 + (2 - Math.PI / 2) * 1.25 * 1.25;
        double perimeter = 28 - (4 - Math.PI) * 1.25;
        Assert.Equal(area, IfcQuantityCalculator.ComputeProfileArea(section), 10);
        Assert.Equal(perimeter, IfcQuantityCalculator.ComputeProfilePerimeter(section), 10);
        var mesh = actual.Solid.ToMesh(512);
        GeometryItemFile.AssertClosed(mesh);
        GeometryItemFile.AssertBox(mesh, new(-1, -7, 0), new(5, 1, 3));
        double chordAreaExcess = 1.25 * 1.25 * (Math.PI / 2 - 128 * Math.Sin(Math.PI / 256));
        Assert.Equal((area + chordAreaExcess) * 3, IfcQuantityCalculator.ComputeMeshVolume(mesh), 8);
        Assert.Empty(reopened.RepresentationImportWarnings);
        Assert.Empty(reopened.GeometryImportWarnings);
    }

    [Theory]
    [InlineData(6, 8, 3)] // both flange tips reached
    [InlineData(4, 10, 3)] // both web tips reached
    [InlineData(4, 8, 3)] // both limits reached
    public void LimitingRootFilletsKeepClosedGeometry(double depth, double width, double radius)
    {
        var profile = new IfcTShapeProfileDef(depth, width, 2, 1) { FilletRadius = radius };
        var mesh = new IfcExtrudedAreaSolid(profile, 3).ToMesh(128);
        Assert.True(mesh.TriangleCount > 28);
        GeometryItemFile.AssertClosed(mesh);
        Assert.Equal(IfcQuantityCalculator.ComputeProfileArea(profile) * 3,
            IfcQuantityCalculator.ComputeMeshVolume(mesh), tolerance: 0.02);
    }

    [Theory]
    [InlineData(-0.5)]
    [InlineData(4)]
    public void OutOfRangeRootFilletsDoNotProduceFalseSharpSections(double radius)
    {
        var model = IfcModel.Create("Out of range tee", IfcSchema.Ifc4);
        var element = model.AddExtrudedRectangle("Tee", 8, 6, 3);
        var section = new IfcTShapeProfileDef(6, 8, 2, 1) { FilletRadius = radius };
        element.Solid!.Profile = section;
        Assert.Empty(section.GetBoundaryPoints());
        Assert.Contains(IfcValidator.Validate(model).Issues, i => i.RuleId == "IFC_PROFILE_DIMENSIONS");
        Assert.Throws<InvalidDataException>(() => model.ToStepString());
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, null)]
    [InlineData(IfcSchema.Ifc4, 0.0)]
    public void ZeroRootRadiusIsWrittenAccordingToSchema(IfcSchema schema, double? expected)
    {
        var model = IfcModel.Create("Sharp tee", schema);
        model.AddExtrudedRectangle("Tee", 8, 6, 3).Solid!.Profile =
            new IfcTShapeProfileDef(6, 8, 2, 1) { FilletRadius = 0 };
        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        var element = Assert.Single(reopened.AllElements);
        Assert.Equal(expected, Assert.IsType<IfcTShapeProfileDef>(element.Solid!.Profile).FilletRadius);
        Assert.Equal(28, element.Mesh!.TriangleCount);
    }

    [Theory]
    [InlineData(3, 4, 10, false)] // flange limit to web limit: same point count, different correspondence
    [InlineData(3, 7, 8, true)]
    public void TaperedFilletsRequireCorrespondingTangents(double endRadius, double endDepth, double endWidth, bool supported)
    {
        var body = new StepBody();
        int start = body.Add("IFCTSHAPEPROFILEDEF(.AREA.,$,$,6.,8.,2.,1.,3.,$,$,$,$)");
        int end = body.Add($"IFCTSHAPEPROFILEDEF(.AREA.,$,$,{StepBody.Real(endDepth)},{StepBody.Real(endWidth)},2.,1.,{StepBody.Real(endRadius)},$,$,$,$)");
        int item = body.Add($"IFCEXTRUDEDAREASOLIDTAPERED(#{start},$,#{body.Direction(0, 0, 1)},1.,#{end})");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", item);
        var mesh = GeometryItemFile.Mesh(model);
        if (supported)
        {
            Assert.NotNull(mesh);
            GeometryItemFile.AssertClosed(mesh);
            Assert.Empty(model.GeometryImportWarnings);
        }
        else
        {
            Assert.Null(mesh);
            Assert.Contains(model.GeometryImportWarnings, warning => warning.Contains("fillet outlines do not correspond"));
        }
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
