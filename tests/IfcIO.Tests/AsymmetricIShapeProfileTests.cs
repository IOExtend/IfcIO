using IfcIO.Geometry;
using IfcIO.Schema;
using IfcIO.Validation;
using Xunit;

namespace IfcIO.Tests;

public class AsymmetricIShapeProfileTests
{
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void RoundTrip_PreservesTheTwoFlangesAndTheRotatedSection(IfcSchema schema)
    {
        var model = CreateModel(schema);
        var profile = Assert.IsType<IfcAsymmetricIShapeProfileDef>(Assert.Single(model.AllElements).Solid?.Profile);
        profile.Position = new(20, 30, 0);
        profile.RotationRadians = Math.PI / 2;
        profile.CentreOfGravityInY = schema == IfcSchema.Ifc2x3 ? 0.25 : null;
        // In IFC4 the top flange may also be the wider one.
        if (schema == IfcSchema.Ifc4)
        {
            profile.BottomFlangeWidth = 4;
            profile.TopFlangeWidth = 6;
        }

        var step = model.ToStepString();
        Assert.Contains("IFCASYMMETRICISHAPEPROFILEDEF", step);
        var reopened = IfcModel.Open(new StringReader(step));
        Assert.Empty(reopened.RepresentationImportWarnings);
        var element = Assert.Single(reopened.AllElements);
        var actual = Assert.IsType<IfcAsymmetricIShapeProfileDef>(element.Solid?.Profile);
        Assert.Equal(profile.Position, actual.Position);
        Assert.Equal(profile.RotationRadians, actual.RotationRadians, 12);
        Assert.Equal(profile.BottomFlangeWidth, actual.BottomFlangeWidth);
        Assert.Equal(profile.TopFlangeWidth, actual.TopFlangeWidth);
        Assert.Equal(2, actual.BottomFlangeThickness);
        Assert.Equal(1, actual.TopFlangeThickness);
        Assert.Equal(2, actual.WebThickness);
        Assert.Equal(10, actual.OverallDepth);
        Assert.Equal(profile.CentreOfGravityInY, actual.CentreOfGravityInY);
        Assert.Equal(36, IfcQuantityCalculator.ComputeProfilePerimeter(actual), 10);
        double sectionArea = schema == IfcSchema.Ifc2x3 ? 30 : 28;
        Assert.Equal(sectionArea, IfcQuantityCalculator.ComputeProfileArea(actual), 10);
        var mesh = Assert.IsType<IfcMesh>(element.Mesh);
        Assert.Equal(new IfcVector3(15, 27, 0), mesh.BoundingBox.Min);
        Assert.Equal(new IfcVector3(25, 33, 3), mesh.BoundingBox.Max);
        Assert.Equal(44, mesh.TriangleCount);
        Assert.Equal(3 * sectionArea, IfcQuantityCalculator.ComputeMeshVolume(mesh), 10);
        Assert.Equal(2 * sectionArea + 108, IfcQuantityCalculator.ComputeMeshSurfaceArea(mesh), 10);
        Assert.Contains(mesh.Vertices, v => v.X == 16 && v.Y == 31 && v.Z == 0);
        Assert.Contains(mesh.Vertices, v => v.X == 23 && v.Y == 31 && v.Z == 0);
    }

    [Theory]
    [InlineData("6.,10.,2.,2.,0.,4.,$,0.,0.,0.,0.,0.")]
    [InlineData("6.,10.,2.,2.,0.25,4.,1.,0.,0.,0.,0.,0.")]
    [InlineData("6.,10.,2.,2.,0.,4.,1.,0.25,0.,0.,0.,0.")]
    [InlineData("6.,10.,2.,2.,0.,4.,1.,0.,0.25,0.,0.,0.")]
    [InlineData("6.,10.,2.,2.,0.,4.,1.,0.,0.,0.1,0.,0.")]
    [InlineData("6.,10.,2.,2.,0.,4.,1.,0.,0.,0.,0.25,0.")]
    [InlineData("6.,10.,2.,2.,0.,4.,1.,0.,0.,0.,0.,0.1")]
    public void Import_DoesNotInventMissingDimensionsOrFlattenModifiers(string parameters)
    {
        var step = CreateModel(IfcSchema.Ifc4).ToStepString();
        const string original = "6.,10.,2.,2.,0.,4.,1.,0.,0.,0.,0.,0.";
        Assert.Contains(original, step);
        var reopened = IfcModel.Open(new StringReader(step.Replace(original, parameters, StringComparison.Ordinal)));
        Assert.Null(Assert.Single(reopened.AllElements).Mesh);
        Assert.Equal("IFCEXTRUDEDAREASOLID", Assert.Single(reopened.RepresentationImportWarnings).ItemType);
    }

    [Fact]
    public void InvalidDimensions_AreDiagnosedAndRefused()
    {
        var model = CreateModel(IfcSchema.Ifc4);
        var profile = Assert.IsType<IfcAsymmetricIShapeProfileDef>(Assert.Single(model.AllElements).Solid?.Profile);
        profile.WebThickness = profile.TopFlangeWidth;
        Assert.Empty(profile.GetBoundaryPoints());
        Assert.Contains(IfcValidator.Validate(model).Issues, i => i.RuleId == "IFC_PROFILE_DIMENSIONS");
        Assert.Throws<InvalidDataException>(() => model.ToStepString());
    }

    [Fact]
    public void Import_Ifc2x3_OmittedTopFlangeThicknessInheritsBottomFlangeThickness()
    {
        var model = CreateModel(IfcSchema.Ifc2x3);
        var step = model.ToStepString();
        const string original = "6.,10.,2.,2.,$,4.,1.,$,$";
        Assert.Contains(original, step);
        var reopened = IfcModel.Open(new StringReader(step.Replace(
            original, "6.,10.,2.,2.,$,4.,$,$,$", StringComparison.Ordinal)));
        Assert.Empty(reopened.RepresentationImportWarnings);
        var element = Assert.Single(reopened.AllElements);
        var profile = Assert.IsType<IfcAsymmetricIShapeProfileDef>(element.Solid?.Profile);
        Assert.Equal(2, profile.BottomFlangeThickness);
        Assert.Equal(2, profile.TopFlangeThickness);
        var mesh = Assert.IsType<IfcMesh>(element.Mesh);
        Assert.Equal(44, mesh.TriangleCount);
        Assert.Equal(96, IfcQuantityCalculator.ComputeMeshVolume(mesh), 10);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "6.,10.,2.,2.,$,4.,.BAD.,$,$")]
    [InlineData(IfcSchema.Ifc4, "6.,10.,2.,2.,0.,4.,.BAD.,0.,0.,0.,0.,0.")]
    public void Import_RejectsMalformedTopFlangeThickness(IfcSchema schema, string parameters)
    {
        var step = CreateModel(schema).ToStepString();
        const string original = "6.,10.,2.,2.,$,4.,1.,$,$";
        const string original4 = "6.,10.,2.,2.,0.,4.,1.,0.,0.,0.,0.,0.";
        string actualOriginal = schema == IfcSchema.Ifc2x3 ? original : original4;
        Assert.Contains(actualOriginal, step);
        var reopened = IfcModel.Open(new StringReader(step.Replace(
            actualOriginal, parameters, StringComparison.Ordinal)));
        Assert.Null(Assert.Single(reopened.AllElements).Mesh);
        Assert.Equal("IFCEXTRUDEDAREASOLID", Assert.Single(reopened.RepresentationImportWarnings).ItemType);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void LargeProfileAndSolidOffsetsCancelBeforeSectionVerticesAreRounded(IfcSchema schema)
    {
        var model = CreateModel(schema);
        var element = Assert.Single(model.AllElements);
        var profile = Assert.IsType<IfcAsymmetricIShapeProfileDef>(element.Solid?.Profile);
        double offset = Math.Pow(2, 53);
        profile.Position = new(offset, 0, 0);
        element.Solid!.Position = new(-offset, 0, 0);

        var direct = element.Solid.ToMesh();
        Assert.Equal(90, IfcQuantityCalculator.ComputeMeshVolume(direct), 10);
        Assert.Equal(new IfcVector3(-3, -5, 0), direct.BoundingBox.Min);
        Assert.Equal(new IfcVector3(3, 5, 3), direct.BoundingBox.Max);

        for (int pass = 0; pass < 2; pass++)
        {
            var step = model.ToStepString();
            var reopened = IfcModel.Open(new StringReader(step));
            Assert.Empty(reopened.RepresentationImportWarnings);
            var reopenedElement = Assert.Single(reopened.AllElements);
            var actual = Assert.IsType<IfcAsymmetricIShapeProfileDef>(reopenedElement.Solid?.Profile);
            Assert.Equal(profile.Position, actual.Position);
            Assert.Equal(element.Solid.Position, reopenedElement.Solid!.Position);
            var mesh = Assert.IsType<IfcMesh>(reopenedElement.Mesh);
            Assert.Equal(44, mesh.TriangleCount);
            Assert.Equal(90, IfcQuantityCalculator.ComputeMeshVolume(mesh), 10);
            Assert.Equal(new IfcVector3(-3, -5, 0), mesh.BoundingBox.Min);
            Assert.Equal(new IfcVector3(3, 5, 3), mesh.BoundingBox.Max);
            model = reopened;
            element = reopenedElement;
            profile = actual;
        }
    }

    [Fact]
    public void Validate_ReportsIfc2x3SectionConstraintsThatExportEnforces()
    {
        var ifc2x3 = CreateModel(IfcSchema.Ifc2x3, bottomFlangeThickness: 6, topFlangeThickness: 1);
        var issue = Assert.Single(IfcValidator.Validate(ifc2x3).Issues, i => i.RuleId == "IFC_PROFILE_SECTION");
        Assert.Equal(IfcIssueSeverity.Error, issue.Severity);
        Assert.Throws<InvalidDataException>(() => ifc2x3.ToStepString());

        var ifc4 = CreateModel(IfcSchema.Ifc4, bottomFlangeThickness: 6, topFlangeThickness: 1);
        Assert.DoesNotContain(IfcValidator.Validate(ifc4).Issues, i => i.RuleId.StartsWith("IFC_PROFILE", StringComparison.Ordinal));
        Assert.Contains("IFCASYMMETRICISHAPEPROFILEDEF", ifc4.ToStepString());
    }

    private static IfcModel CreateModel(IfcSchema schema, double bottomFlangeThickness = 2, double topFlangeThickness = 1)
    {
        var model = IfcModel.Create("Asymmetric I-section", schema);
        model.AddExtrudedRectangle("Section", 6, 10, 3).Solid!.Profile = new IfcAsymmetricIShapeProfileDef
        {
            ProfileName = "I60/40",
            BottomFlangeWidth = 6,
            OverallDepth = 10,
            WebThickness = 2,
            BottomFlangeThickness = bottomFlangeThickness,
            TopFlangeWidth = 4,
            TopFlangeThickness = topFlangeThickness,
        };
        return model;
    }
}
