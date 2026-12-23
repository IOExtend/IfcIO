using System.Globalization;
using IfcIO.Core;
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
    [InlineData(IfcSchema.Ifc4, 0.75, 0.25)]
    [InlineData(IfcSchema.Ifc4, 2, 1)]
    [InlineData(IfcSchema.Ifc4, 0, 0.5)]
    [InlineData(IfcSchema.Ifc4, 0.5, 0)]
    [InlineData(IfcSchema.Ifc2x3, 0.75, 0.25)]
    public void RootFillets_RoundTripWithClosedMeshAndAnalyticQuantities(IfcSchema schema, double bottom, double top)
    {
        var model = CreateModel(schema);
        var p = Assert.IsType<IfcAsymmetricIShapeProfileDef>(Assert.Single(model.AllElements).Solid!.Profile);
        p.Position = new(20, 30, 0);
        p.RotationRadians = Math.PI / 2;
        p.BottomFlangeFilletRadius = bottom;
        p.TopFlangeFilletRadius = top;
        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        Assert.Empty(reopened.RepresentationImportWarnings);
        var element = Assert.Single(reopened.AllElements);
        var profile = Assert.IsType<IfcAsymmetricIShapeProfileDef>(element.Solid!.Profile);
        Assert.Equal(bottom, profile.BottomFlangeFilletRadius);
        Assert.Equal(top, profile.TopFlangeFilletRadius);
        double area = 30 + (2 - Math.PI / 2) * (bottom * bottom + top * top);
        Assert.Equal(area, IfcQuantityCalculator.ComputeProfileArea(profile), 10);
        Assert.Equal(36 - (4 - Math.PI) * (bottom + top), IfcQuantityCalculator.ComputeProfilePerimeter(profile), 10);
        var mesh = element.Solid.ToMesh(512);
        GeometryItemFile.AssertClosed(mesh);
        GeometryItemFile.AssertBox(mesh, new(15, 27, 0), new(25, 33, 3));
        double excess = (bottom * bottom + top * top) * (Math.PI / 2 - 128 * Math.Sin(Math.PI / 256));
        Assert.Equal((area + excess) * 3, IfcQuantityCalculator.ComputeMeshVolume(mesh), 8);
    }

    [Theory]
    [InlineData(1, 0.5, true)]
    [InlineData(0.5, 1, false)]
    [InlineData(0, 0, false)]
    public void TaperedFilletsRequireCorrespondingCorners(double bottom, double top, bool supported)
    {
        var body = new StepBody();
        int start = body.Add("IFCASYMMETRICISHAPEPROFILEDEF(.AREA.,$,$,6.,10.,2.,2.,1.,4.,1.,0.5,$,$,$,$)");
        int end = body.Add($"IFCASYMMETRICISHAPEPROFILEDEF(.AREA.,$,$,6.,12.,2.,2.,{StepBody.Real(bottom)},4.,1.,{StepBody.Real(top)},$,$,$,$)");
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

    [Fact]
    public void TouchingFilletTangentsKeepAClosedSection()
    {
        var model = CreateModel(IfcSchema.Ifc4);
        var solid = Assert.Single(model.AllElements).Solid!;
        var profile = Assert.IsType<IfcAsymmetricIShapeProfileDef>(solid.Profile);
        profile.OverallDepth = 5.5;
        profile.BottomFlangeFilletRadius = 1.5;
        profile.TopFlangeFilletRadius = 1;
        var mesh = solid.ToMesh(512);
        GeometryItemFile.AssertClosed(mesh);
        Assert.Equal(IfcQuantityCalculator.ComputeProfileArea(profile) * 3, IfcQuantityCalculator.ComputeMeshVolume(mesh), tolerance: 0.01);
    }

    [Theory]
    [InlineData(0.1, 0.0)]
    [InlineData(0.0, 0.1)]
    [InlineData(0.05, 0.05)]
    public void DecimalTouchingFilletsStayValidAndMeshClosed(double bottom, double top)
    {
        const double width = 0.3, depth = 0.3, web = 0.1, flange = 0.1;
        var model = CreateModel(IfcSchema.Ifc4);
        var solid = Assert.Single(model.AllElements).Solid!;
        var profile = Assert.IsType<IfcAsymmetricIShapeProfileDef>(solid.Profile);
        profile.BottomFlangeWidth = width;
        profile.TopFlangeWidth = width;
        profile.OverallDepth = depth;
        profile.WebThickness = web;
        profile.BottomFlangeThickness = flange;
        profile.TopFlangeThickness = flange;
        profile.BottomFlangeFilletRadius = bottom;
        profile.TopFlangeFilletRadius = top;

        Assert.True(profile.HasValidFillets);
        Assert.DoesNotContain(IfcValidator.Validate(model).Issues,
            issue => issue.RuleId.StartsWith("IFC_PROFILE", StringComparison.Ordinal));
        double clearance = depth - flange - flange;
        Assert.InRange(profile.EffectiveBottomRadius, bottom - 1e-9, bottom);
        Assert.InRange(profile.EffectiveTopRadius, top - 1e-9, top);
        Assert.True(profile.EffectiveBottomRadius + profile.EffectiveTopRadius <= clearance + 1e-9);
        Assert.NotEmpty(profile.GetBoundaryPoints(512));

        double area = width * flange + width * flange + web * clearance +
            (2 - Math.PI / 2) * (profile.EffectiveBottomRadius * profile.EffectiveBottomRadius +
                profile.EffectiveTopRadius * profile.EffectiveTopRadius);
        Assert.Equal(area, IfcQuantityCalculator.ComputeProfileArea(profile), 10);

        var mesh = solid.ToMesh(512);
        GeometryItemFile.AssertClosed(mesh);
        double excess = (profile.EffectiveBottomRadius * profile.EffectiveBottomRadius +
            profile.EffectiveTopRadius * profile.EffectiveTopRadius) *
            (Math.PI / 2 - 128 * Math.Sin(Math.PI / 256));
        Assert.Equal((area + excess) * 3, IfcQuantityCalculator.ComputeMeshVolume(mesh), 8);

        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        Assert.Empty(reopened.RepresentationImportWarnings);
        var element = Assert.Single(reopened.AllElements);
        var actual = Assert.IsType<IfcAsymmetricIShapeProfileDef>(element.Solid?.Profile);
        Assert.Equal(bottom, actual.BottomFlangeFilletRadius);
        Assert.Equal(top, actual.TopFlangeFilletRadius);
        var reopenedMesh = Assert.IsType<IfcMesh>(element.Mesh);
        GeometryItemFile.AssertClosed(reopenedMesh);
        Assert.True(IfcQuantityCalculator.ComputeMeshVolume(reopenedMesh) > 0);
    }

    [Fact]
    public void Ifc2x3_CannotWriteSharpTopWithRoundedBottom()
    {
        var model = CreateModel(IfcSchema.Ifc2x3);
        var profile = Assert.IsType<IfcAsymmetricIShapeProfileDef>(Assert.Single(model.AllElements).Solid!.Profile);
        profile.BottomFlangeFilletRadius = 0.5;
        profile.TopFlangeFilletRadius = 0;
        Assert.Contains(IfcValidator.Validate(model).Issues, issue => issue.RuleId == "IFC_PROFILE_SECTION");
        Assert.Throws<InvalidDataException>(() => model.ToStepString());
    }

    [Fact]
    public void Ifc2x3_ImportsInheritedTopFillet()
    {
        var step = CreateModel(IfcSchema.Ifc2x3).ToStepString();
        const string sharp = "6.,10.,2.,2.,$,4.,1.,$,$";
        Assert.Contains(sharp, step);
        var profile = ReopenProfile(step.Replace(sharp, "6.,10.,2.,2.,0.5,4.,1.,$,$", StringComparison.Ordinal));
        Assert.Equal(0.5, profile.BottomFlangeFilletRadius);
        Assert.Equal(0.5, profile.TopFlangeFilletRadius);
    }

    [Theory]
    [InlineData("6.,10.,2.,2.,0.,4.,$,0.,0.,0.,0.,0.")]
    [InlineData("6.,10.,2.,2.,2.25,4.,1.,0.,0.,0.,0.,0.")]
    [InlineData("6.,10.,2.,2.,0.,4.,1.,1.25,0.,0.,0.,0.")]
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

        var step = WithProductPlacementTranslation(model.ToStepString(), new(-offset, 0, 0));
        var reopened = IfcModel.Open(new StringReader(step));
        Assert.Empty(reopened.RepresentationImportWarnings);
        var reopenedElement = Assert.Single(reopened.AllElements);
        var actual = Assert.IsType<IfcAsymmetricIShapeProfileDef>(reopenedElement.Solid?.Profile);
        Assert.Equal(profile.Position, actual.Position);
        Assert.Equal(-offset, reopenedElement.Solid!.Position.X);
        var mesh = Assert.IsType<IfcMesh>(reopenedElement.Mesh);
        Assert.Equal(44, mesh.TriangleCount);
        Assert.Equal(90, IfcQuantityCalculator.ComputeMeshVolume(mesh), 10);
        Assert.Equal(new IfcVector3(-3, -5, 0), mesh.BoundingBox.Min);
        Assert.Equal(new IfcVector3(3, 5, 3), mesh.BoundingBox.Max);

        var retained = reopenedElement.Solid.ToMesh();
        Assert.Equal(mesh.Vertices, retained.Vertices);
        Assert.Equal(mesh.Indices, retained.Indices);
        Assert.Equal(90, IfcQuantityCalculator.ComputeMeshVolume(retained), 10);

        var savedElement = Assert.Single(IfcModel.Open(new StringReader(reopened.ToStepString())).AllElements);
        var saved = Assert.IsType<IfcMesh>(savedElement.Mesh);
        Assert.Equal(mesh.Vertices, saved.Vertices);
        Assert.Equal(mesh.Indices, saved.Indices);
        Assert.Equal(90, IfcQuantityCalculator.ComputeMeshVolume(saved), 10);
        Assert.Equal(new IfcVector3(-3, -5, 0), saved.BoundingBox.Min);
        Assert.Equal(new IfcVector3(3, 5, 3), saved.BoundingBox.Max);
    }

    [Fact]
    public void Ifc4_RoundTripsOmittedAndExplicitZeroFlangeModifiers()
    {
        var explicitZero = CreateModel(IfcSchema.Ifc4);
        Assert.Contains("6.,10.,2.,2.,0.,4.,1.,0.,0.,0.,0.,0.", explicitZero.ToStepString());
        AssertFlangeModifiers(ReopenProfile(explicitZero.ToStepString()), 0, 0, 0, 0, 0, 0);

        var mixed = CreateModel(IfcSchema.Ifc4);
        var mixedProfile = Assert.IsType<IfcAsymmetricIShapeProfileDef>(Assert.Single(mixed.AllElements).Solid!.Profile);
        mixedProfile.BottomFlangeFilletRadius = null;
        mixedProfile.TopFlangeFilletRadius = 0;
        mixedProfile.BottomFlangeEdgeRadius = null;
        mixedProfile.BottomFlangeSlope = 0;
        mixedProfile.TopFlangeEdgeRadius = null;
        mixedProfile.TopFlangeSlope = 0;
        var mixedStep = mixed.ToStepString();
        Assert.Contains("6.,10.,2.,2.,$,4.,1.,0.,$,0.,$,0.", mixedStep);
        AssertFlangeModifiers(ReopenProfile(mixedStep), null, 0, null, 0, null, 0);

        var omitted = CreateModel(IfcSchema.Ifc4);
        var omittedProfile = Assert.IsType<IfcAsymmetricIShapeProfileDef>(Assert.Single(omitted.AllElements).Solid!.Profile);
        omittedProfile.BottomFlangeFilletRadius = null;
        omittedProfile.TopFlangeFilletRadius = null;
        omittedProfile.BottomFlangeEdgeRadius = null;
        omittedProfile.BottomFlangeSlope = null;
        omittedProfile.TopFlangeEdgeRadius = null;
        omittedProfile.TopFlangeSlope = null;
        var omittedStep = omitted.ToStepString();
        Assert.Contains("6.,10.,2.,2.,$,4.,1.,$,$,$,$,$", omittedStep);
        var omittedReopened = IfcModel.Open(new StringReader(omittedStep));
        Assert.Empty(omittedReopened.RepresentationImportWarnings);
        var omittedElement = Assert.Single(omittedReopened.AllElements);
        AssertFlangeModifiers(Assert.IsType<IfcAsymmetricIShapeProfileDef>(omittedElement.Solid!.Profile), null, null, null, null, null, null);
        var omittedMesh = Assert.IsType<IfcMesh>(omittedElement.Mesh);
        Assert.Equal(44, omittedMesh.TriangleCount);
        Assert.Equal(90, IfcQuantityCalculator.ComputeMeshVolume(omittedMesh), 10);
    }

    private static IfcAsymmetricIShapeProfileDef ReopenProfile(string step)
    {
        var reopened = IfcModel.Open(new StringReader(step));
        Assert.Empty(reopened.RepresentationImportWarnings);
        return Assert.IsType<IfcAsymmetricIShapeProfileDef>(Assert.Single(reopened.AllElements).Solid!.Profile);
    }

    private static void AssertFlangeModifiers(IfcAsymmetricIShapeProfileDef profile,
        double? bottomFillet, double? topFillet, double? bottomEdge, double? bottomSlope, double? topEdge, double? topSlope)
    {
        Assert.Equal(bottomFillet, profile.BottomFlangeFilletRadius);
        Assert.Equal(topFillet, profile.TopFlangeFilletRadius);
        Assert.Equal(bottomEdge, profile.BottomFlangeEdgeRadius);
        Assert.Equal(bottomSlope, profile.BottomFlangeSlope);
        Assert.Equal(topEdge, profile.TopFlangeEdgeRadius);
        Assert.Equal(topSlope, profile.TopFlangeSlope);
    }

    private static string WithProductPlacementTranslation(string step, IfcVector3 offset)
    {
        var lines = step.Replace("\r\n", "\n").Split('\n').ToList();
        int elementLine = lines.FindIndex(l => l.Contains("=IFCBUILDINGELEMENTPROXY(", StringComparison.Ordinal));
        Assert.True(elementLine >= 0);
        var elementArgs = StepEntity.ParseArguments(BetweenParentheses(lines[elementLine]));
        int placementId = int.Parse(elementArgs[5][1..], CultureInfo.InvariantCulture);
        int placementLine = lines.FindIndex(l => l.StartsWith($"#{placementId}=", StringComparison.Ordinal));
        Assert.True(placementLine >= 0);

        int maxId = lines.Select(l => l.StartsWith('#') && l.Contains('=') &&
            int.TryParse(l[1..l.IndexOf('=')], NumberStyles.None, CultureInfo.InvariantCulture, out int id) ? id : 0).Max();
        int pointId = maxId + 1, axisId = maxId + 2;
        string point = $"{StepWriter.RealRoundTrip(offset.X)},{StepWriter.RealRoundTrip(offset.Y)},{StepWriter.RealRoundTrip(offset.Z)}";
        int endIndex = lines.FindLastIndex(l => l.Trim().Equals("ENDSEC;", StringComparison.Ordinal));
        lines.Insert(endIndex, $"#{pointId}=IFCCARTESIANPOINT(({point}));");
        lines.Insert(endIndex + 1, $"#{axisId}=IFCAXIS2PLACEMENT3D(#{pointId},$,$);");
        lines[placementLine] = ReplaceArgument(lines[placementLine], 1, $"#{axisId}");
        return string.Join("\n", lines);
    }

    private static string BetweenParentheses(string line) => line[(line.IndexOf('(') + 1)..line.LastIndexOf(')')];

    private static string ReplaceArgument(string line, int index, string value)
    {
        int open = line.IndexOf('(');
        int close = line.LastIndexOf(')');
        var args = StepEntity.ParseArguments(line[(open + 1)..close]);
        args[index] = value;
        return line[..(open + 1)] + string.Join(",", args) + line[close..];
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

    [Fact]
    public void Ifc2x3_BottomRadiusIsLimitedByTheInheritedIShapeRule()
    {
        static IfcAsymmetricIShapeProfileDef Configure(IfcModel model, double bottomRadius)
        {
            var profile = Assert.IsType<IfcAsymmetricIShapeProfileDef>(Assert.Single(model.AllElements).Solid!.Profile);
            profile.BottomFlangeWidth = 10;
            profile.TopFlangeWidth = 4;
            profile.OverallDepth = 10;
            profile.WebThickness = 1;
            profile.BottomFlangeThickness = 4;
            profile.TopFlangeThickness = 1;
            profile.BottomFlangeFilletRadius = bottomRadius;
            profile.TopFlangeFilletRadius = 0.5;
            return profile;
        }

        // (10 - 2 * 4) / 2 = 1, even though the web clearance between the unequal flanges is 5.
        var rejected = CreateModel(IfcSchema.Ifc2x3);
        var invalid = Configure(rejected, 2);
        Assert.True(invalid.HasValidFillets);
        Assert.False(invalid.HasSupportedModifiers(ifc2x3: true));
        Assert.Contains(IfcValidator.Validate(rejected).Issues, i => i.RuleId == "IFC_PROFILE_SECTION");
        Assert.Throws<InvalidDataException>(() => rejected.ToStepString());

        var exact = CreateModel(IfcSchema.Ifc2x3);
        Configure(exact, 1);
        Assert.DoesNotContain(IfcValidator.Validate(exact).Issues,
            i => i.RuleId.StartsWith("IFC_PROFILE", StringComparison.Ordinal));
        Assert.Contains("10.,10.,1.,4.,1.,4.,1.,0.5,", exact.ToStepString());

        var tolerated = CreateModel(IfcSchema.Ifc2x3);
        Configure(tolerated, 1 + 5e-9);
        Assert.DoesNotContain(IfcValidator.Validate(tolerated).Issues,
            i => i.RuleId.StartsWith("IFC_PROFILE", StringComparison.Ordinal));
        Assert.Contains("IFCASYMMETRICISHAPEPROFILEDEF", tolerated.ToStepString());

        var ifc4 = CreateModel(IfcSchema.Ifc4);
        Configure(ifc4, 2);
        Assert.DoesNotContain(IfcValidator.Validate(ifc4).Issues,
            i => i.RuleId.StartsWith("IFC_PROFILE", StringComparison.Ordinal));
        Assert.Contains("IFCASYMMETRICISHAPEPROFILEDEF", ifc4.ToStepString());
    }

    private static IfcModel CreateModel(IfcSchema schema, double bottomFlangeThickness = 2, double topFlangeThickness = 1)
    {
        var model = IfcModel.Create("Asymmetric I-section", schema);
        var profile = new IfcAsymmetricIShapeProfileDef
        {
            ProfileName = "I60/40",
            BottomFlangeWidth = 6,
            OverallDepth = 10,
            WebThickness = 2,
            BottomFlangeThickness = bottomFlangeThickness,
            TopFlangeWidth = 4,
            TopFlangeThickness = topFlangeThickness,
        };
        if (schema == IfcSchema.Ifc4)
        {
            profile.BottomFlangeFilletRadius = 0;
            profile.TopFlangeFilletRadius = 0;
            profile.BottomFlangeEdgeRadius = 0;
            profile.BottomFlangeSlope = 0;
            profile.TopFlangeEdgeRadius = 0;
            profile.TopFlangeSlope = 0;
        }
        model.AddExtrudedRectangle("Section", 6, 10, 3).Solid!.Profile = profile;
        return model;
    }
}
