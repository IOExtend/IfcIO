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

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 8, 6, 0.5, 1.5, 0.25, 0)]
    [InlineData(IfcSchema.Ifc4, 8, 6, 0.5, 1.5, 0.25, 0)]
    [InlineData(IfcSchema.Ifc4, 8, 6, 0.5, 1.5, 0, 0)]
    [InlineData(IfcSchema.Ifc2x3, 0.6, 0.4, 0.05, 0.2, 0.15, 0.37)]
    [InlineData(IfcSchema.Ifc4, 0.6, 0.4, 0.05, 0.2, 0.15, 0.37)]
    public void RoundedChannel_PreservesTheBendsAndSection(IfcSchema schema,
        double depth, double width, double thickness, double girth, double radius, double rotation)
    {
        var model = IfcModel.Create("Filleted channel", schema);
        var element = model.AddExtrudedRectangle("Channel", width, depth, 3);
        element.Solid!.Profile = new IfcCShapeProfileDef(depth, width, thickness, girth, new(2, 3, 0),
            rotationRadians: rotation);
        string step = model.ToStepString();
        // Author the nonzero radius directly in STEP; the original API did not expose it.
        step = System.Text.RegularExpressions.Regex.Replace(step,
            @"(IFCCSHAPEPROFILEDEF\([^;]+),\$" + (schema == IfcSchema.Ifc2x3 ? @",\$" : "") + @"\);",
            "$1," + radius.ToString("R", System.Globalization.CultureInfo.InvariantCulture) +
            (schema == IfcSchema.Ifc2x3 ? ",$);" : ");"));
        var reopened = IfcModel.Open(new StringReader(step));
        Assert.Empty(reopened.RepresentationImportWarnings);
        var actual = Assert.Single(reopened.AllElements);
        var profile = Assert.IsType<IfcCShapeProfileDef>(actual.Solid?.Profile);
        double outer = radius + thickness;
        double expectedArea = thickness * (depth + 2 * (width + girth - 2 * thickness)) -
            (4 - Math.PI) * (outer * outer - radius * radius);
        double expectedPerimeter = 4 * (width + girth) + 2 * depth - 6 * thickness -
            (8 - 2 * Math.PI) * (outer + radius);
        Assert.Equal(expectedArea, IfcQuantityCalculator.ComputeProfileArea(profile), tolerance: 1e-10);
        Assert.Equal(expectedPerimeter, IfcQuantityCalculator.ComputeProfilePerimeter(profile), tolerance: 1e-10);
        var mesh = Assert.IsType<IfcMesh>(actual.Mesh);
        Assert.True(mesh.TriangleCount > 44);
        Assert.Equal(expectedArea * 3, IfcQuantityCalculator.ComputeMeshVolume(mesh), tolerance: expectedArea * 3 * 0.002);
        Assert.Equal(2 * expectedArea + 3 * expectedPerimeter, IfcQuantityCalculator.ComputeMeshSurfaceArea(mesh),
            tolerance: (2 * expectedArea + 3 * expectedPerimeter) * 0.002);
        var roundTrip = IfcModel.Open(new StringReader(reopened.ToStepString()));
        Assert.Empty(roundTrip.RepresentationImportWarnings);
        var roundTripped = Assert.Single(roundTrip.AllElements);
        Assert.Equal(radius, Assert.IsType<IfcCShapeProfileDef>(roundTripped.Solid?.Profile).InternalFilletRadius);
        var otherMesh = Assert.IsType<IfcMesh>(roundTripped.Mesh);
        Assert.Equal(mesh.Indices, otherMesh.Indices);
        Assert.Equal(mesh.Vertices.Count, otherMesh.Vertices.Count);
        for (int i = 0; i < mesh.Vertices.Count; i++)
            Assert.True((mesh.Vertices[i] - otherMesh.Vertices[i]).Length < 1e-12);
        // Tangent-limit bends meet without duplicate vertices or collapsed cap/side triangles.
        Assert.Equal(mesh.Vertices.Count, mesh.Vertices.Distinct().Count());
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]];
            var b = mesh.Vertices[mesh.Indices[i + 1]];
            var c = mesh.Vertices[mesh.Indices[i + 2]];
            Assert.True(IfcVector3.Cross(b - a, c - a).Length > 1e-14);
        }
    }

    [Fact]
    public void RadiusThatDoesNotFitTheLipIsNotAValidSection()
    {
        var profile = new IfcCShapeProfileDef(8, 6, 0.5, 1.5) { InternalFilletRadius = 1.1 };
        var model = IfcModel.Create("Channel", IfcSchema.Ifc4);
        var element = model.AddExtrudedRectangle("Channel", 6, 8, 3);
        element.Solid!.Profile = profile;
        Assert.Empty(profile.GetBoundaryPoints());
        Assert.Contains(IfcValidator.Validate(model).Issues, i => i.RuleId == "IFC_PROFILE_DIMENSIONS");
        Assert.Throws<InvalidDataException>(() => model.ToStepString());
    }

    [Fact]
    public void Ifc2x3_ImportsLegacyExplicitZeroAsOmittedAndWritesSharpSection()
    {
        var model = IfcModel.Create("Legacy channel", IfcSchema.Ifc2x3);
        var element = model.AddExtrudedRectangle("Channel", 6, 8, 3, position: new(20, 29, 4));
        element.Solid!.Profile = new IfcCShapeProfileDef(8, 6, 0.5, 1.5, new(-1, 1, 0),
            rotationRadians: -Math.PI / 2)
        { CentreOfGravityInX = 1.3 };
        string step = model.ToStepString();
        string legacy = System.Text.RegularExpressions.Regex.Replace(step,
            @"(IFCCSHAPEPROFILEDEF\([^;]+),\$,1\.3\);", "$1,0.,1.3);");
        Assert.NotEqual(step, legacy);

        var imported = IfcModel.Open(new StringReader(legacy));
        Assert.Empty(imported.RepresentationImportWarnings);
        Assert.Empty(imported.GeometryImportWarnings);
        var actual = Assert.Single(imported.AllElements);
        var profile = Assert.IsType<IfcCShapeProfileDef>(actual.Solid?.Profile);
        Assert.Null(profile.InternalFilletRadius);
        Assert.Equal(1.3, profile.CentreOfGravityInX);
        var mesh = Assert.IsType<IfcMesh>(actual.Mesh);
        Assert.Equal(24, mesh.Vertices.Count);
        Assert.Equal(44, mesh.TriangleCount);
        Assert.Equal(31.5, IfcQuantityCalculator.ComputeMeshVolume(mesh), 10);
        Assert.Equal(new IfcVector3(15, 27, 4), mesh.BoundingBox.Min);
        Assert.Equal(new IfcVector3(23, 33, 7), mesh.BoundingBox.Max);
        string exported = imported.ToStepString();
        Assert.Matches(@"IFCCSHAPEPROFILEDEF\([^;]+,\$,1\.3\);", exported);
        var reopened = IfcModel.Open(new StringReader(exported));
        Assert.Empty(reopened.RepresentationImportWarnings);
        var reopenedElement = Assert.Single(reopened.AllElements);
        Assert.Null(Assert.IsType<IfcCShapeProfileDef>(reopenedElement.Solid?.Profile).InternalFilletRadius);
        Assert.Equal(mesh.Vertices, Assert.IsType<IfcMesh>(reopenedElement.Mesh).Vertices);
    }

    [Fact]
    public void ExplicitZeroBendCannotBeWrittenAsIfc2x3SharpBend()
    {
        var model = IfcModel.Create("Legacy channel", IfcSchema.Ifc2x3);
        var element = model.AddExtrudedRectangle("Channel", 6, 8, 3);
        element.Solid!.Profile = new IfcCShapeProfileDef(8, 6, 0.5, 1.5) { InternalFilletRadius = 0 };
        Assert.Contains(IfcValidator.Validate(model).Issues, i => i.RuleId == "IFC_PROFILE_DIMENSIONS");
        Assert.Throws<InvalidDataException>(() => model.ToStepString());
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
