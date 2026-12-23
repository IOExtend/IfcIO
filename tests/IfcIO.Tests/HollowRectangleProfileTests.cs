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
    [InlineData(IfcSchema.Ifc2x3, 0.25, 0.75)]
    [InlineData(IfcSchema.Ifc4, 0.25, 0.75)]
    [InlineData(IfcSchema.Ifc4, 0.5, null)]
    [InlineData(IfcSchema.Ifc4, null, 0.4)]
    [InlineData(IfcSchema.Ifc4, 1.5, 2.0)]
    public void RoundedHollowRectanglePreservesBothLoops(IfcSchema schema, double? inner, double? outer)
    {
        var model = IfcModel.Create("Rounded hollow", schema);
        var element = model.AddExtrudedRectangle("Tube", 6, 4, 3, position: new(20, 29, 4));
        element.Solid!.Profile = new IfcRectangleHollowProfileDef(6, 4, 0.5, new(-1, 1, 0), "RHS", -Math.PI / 2);
        string Radius(double? radius) => radius?.ToString("0.0########", System.Globalization.CultureInfo.InvariantCulture) ?? "$";
        string step = model.ToStepString().Replace("6.,4.,0.5,$,$)", $"6.,4.,0.5,{Radius(inner)},{Radius(outer)})", StringComparison.Ordinal);
        var reopened = IfcModel.Open(new StringReader(step));
        Assert.Empty(reopened.RepresentationImportWarnings);
        var actual = Assert.Single(reopened.AllElements);
        var profile = Assert.IsType<IfcRectangleHollowProfileDef>(actual.Solid?.Profile);
        Assert.Equal(inner, profile.InnerFilletRadius);
        Assert.Equal(outer, profile.OuterFilletRadius);
        Assert.Equal(new IfcVector3(-1, 1, 0), profile.Position);
        Assert.Equal(-Math.PI / 2, profile.RotationRadians, 12);
        double ri = inner ?? 0, ro = outer ?? 0;
        double area = 9 - (4 - Math.PI) * (ro * ro - ri * ri);
        double perimeter = 36 - (8 - 2 * Math.PI) * (ro + ri);
        Assert.Equal(area, IfcQuantityCalculator.ComputeProfileArea(profile), 10);
        Assert.Equal(perimeter, IfcQuantityCalculator.ComputeProfilePerimeter(profile), 10);
        var mesh = Assert.IsType<IfcMesh>(actual.Mesh);
        Assert.Equal(new IfcVector3(17, 27, 4), mesh.BoundingBox.Min);
        Assert.Equal(new IfcVector3(21, 33, 7), mesh.BoundingBox.Max);
        Assert.InRange(Math.Abs(IfcQuantityCalculator.ComputeMeshVolume(mesh) - area * 3), 0, 0.02);
        Assert.InRange(Math.Abs(IfcQuantityCalculator.ComputeMeshSurfaceArea(mesh) - (2 * area + perimeter * 3)), 0, 0.03);
        var edges = new Dictionary<(int, int), int>();
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            Add(mesh.Indices[i], mesh.Indices[i + 1]);
            Add(mesh.Indices[i + 1], mesh.Indices[i + 2]);
            Add(mesh.Indices[i + 2], mesh.Indices[i]);
        }
        Assert.All(edges.Values, count => Assert.Equal(2, count));
        void Add(int a, int b)
        {
            var key = (Math.Min(a, b), Math.Max(a, b));
            edges[key] = edges.GetValueOrDefault(key) + 1;
        }
        var roundTrip = IfcModel.Open(new StringReader(reopened.ToStepString()));
        Assert.Empty(roundTrip.RepresentationImportWarnings);
        var roundTripProfile = Assert.IsType<IfcRectangleHollowProfileDef>(Assert.Single(roundTrip.AllElements).Solid?.Profile);
        Assert.Equal(inner, roundTripProfile.InnerFilletRadius);
        Assert.Equal(outer, roundTripProfile.OuterFilletRadius);
        Assert.Equal(area, IfcQuantityCalculator.ComputeProfileArea(roundTripProfile), 10);
        Assert.Equal(perimeter, IfcQuantityCalculator.ComputeProfilePerimeter(roundTripProfile), 10);
    }

    [Theory]
    [InlineData("2.,$,$")]
    public void Open_ClosedInteriorIsReported(string parameters)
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

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 0.3, 0.6, 0.05, 0.1, null)]
    [InlineData(IfcSchema.Ifc4, 0.3, 0.6, 0.05, 0.1, null)]
    [InlineData(IfcSchema.Ifc2x3, 0.06, 0.12, 0.01, 0.02, 0.03)]
    [InlineData(IfcSchema.Ifc4, 0.06, 0.12, 0.01, 0.02, 0.03)]
    public void DecimalRadiiAtTheLimitsRoundTrip(IfcSchema schema, double xDim, double yDim,
        double thickness, double? inner, double? outer)
    {
        var model = IfcModel.Create("Decimal radii", schema);
        var element = model.AddExtrudedRectangle("Tube", 6, 4, 3);
        element.Solid!.Profile = new IfcRectangleHollowProfileDef(xDim, yDim, thickness)
        {
            InnerFilletRadius = inner,
            OuterFilletRadius = outer,
        };
        Assert.DoesNotContain(IfcValidator.Validate(model).Issues,
            issue => issue.RuleId == "IFC_PROFILE_DIMENSIONS");

        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        Assert.Empty(reopened.RepresentationImportWarnings);
        var profile = Assert.IsType<IfcRectangleHollowProfileDef>(
            Assert.Single(reopened.AllElements).Solid?.Profile);
        Assert.Equal(inner, profile.InnerFilletRadius);
        Assert.Equal(outer, profile.OuterFilletRadius);
        double ri = inner ?? 0, ro = outer ?? 0;
        double area = 2 * thickness * (xDim + yDim - 2 * thickness) -
            (4 - Math.PI) * (ro * ro - ri * ri);
        double perimeter = 4 * (xDim + yDim - 2 * thickness) -
            (8 - 2 * Math.PI) * (ro + ri);
        Assert.Equal(area, IfcQuantityCalculator.ComputeProfileArea(profile), 9);
        Assert.Equal(perimeter, IfcQuantityCalculator.ComputeProfilePerimeter(profile), 9);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 0.4, 0.8, 0.05, 0.15, 0.2)]
    [InlineData(IfcSchema.Ifc4, 0.4, 0.8, 0.05, 0.15, 0.2)]
    [InlineData(IfcSchema.Ifc4, 0.1, 0.2, 0.0125, 0.0375, 0.05)]
    [InlineData(IfcSchema.Ifc4, 0.1, 0.2, 0.005, 0.045, 0.05)]
    public void CapsuleRadiiMeshWithClosedNonDegenerateFaces(IfcSchema schema, double xDim,
        double yDim, double thickness, double inner, double outer)
    {
        var model = IfcModel.Create("Capsule", schema);
        var element = model.AddExtrudedRectangle("Tube", 6, 4, 3);
        element.Solid!.Profile = new IfcRectangleHollowProfileDef(xDim, yDim, thickness)
        {
            InnerFilletRadius = inner,
            OuterFilletRadius = outer,
        };

        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        Assert.Empty(reopened.RepresentationImportWarnings);
        var actual = Assert.Single(reopened.AllElements);
        var profile = Assert.IsType<IfcRectangleHollowProfileDef>(actual.Solid?.Profile);
        Assert.DoesNotContain(IfcValidator.Validate(reopened).Issues,
            issue => issue.RuleId == "IFC_PROFILE_DIMENSIONS");

        double area = 2 * thickness * (xDim + yDim - 2 * thickness) -
            (4 - Math.PI) * (outer * outer - inner * inner);
        Assert.Equal(area, IfcQuantityCalculator.ComputeProfileArea(profile), 9);

        var mesh = Assert.IsType<IfcMesh>(actual.Mesh);
        Assert.True(mesh.TriangleCount > 0);
        Assert.Equal(0, CountZeroAreaTriangles(mesh));
        var edges = new Dictionary<(int, int), int>();
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            Add(mesh.Indices[i], mesh.Indices[i + 1]);
            Add(mesh.Indices[i + 1], mesh.Indices[i + 2]);
            Add(mesh.Indices[i + 2], mesh.Indices[i]);
        }
        Assert.All(edges.Values, uses => Assert.Equal(2, uses));
        Assert.InRange(Math.Abs(IfcQuantityCalculator.ComputeMeshVolume(mesh) - area * 3), 0, 0.01);
        void Add(int a, int b)
        {
            var key = (Math.Min(a, b), Math.Max(a, b));
            edges[key] = edges.GetValueOrDefault(key) + 1;
        }
    }

    [Theory]
    [InlineData(0.04, 0.04, 0.006, 0.003)]
    [InlineData(0.04, 0.06, 0.004, 0.006)]
    public void OuterRadiusEqualToWallMeshesWithoutZeroAreaTriangles(double xDim, double yDim,
        double thickness, double innerRadius)
    {
        var model = IfcModel.Create("Thin wall", IfcSchema.Ifc4);
        var element = model.AddExtrudedRectangle("Tube", 0.04, 0.04, 0.01);
        element.Solid!.Profile = new IfcRectangleHollowProfileDef(xDim, yDim, thickness)
        {
            InnerFilletRadius = innerRadius,
            OuterFilletRadius = thickness,
        };

        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        Assert.Empty(reopened.RepresentationImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(Assert.Single(reopened.AllElements).Mesh);
        Assert.Equal(0, CountZeroAreaTriangles(mesh));
    }

    [Fact]
    public void OuterRadiusEqualToWallScaledTaperMeshesWithoutZeroAreaTriangles()
    {
        var body = new StepBody();
        int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(0, 0)},$)");
        int start = body.Add($"IFCRECTANGLEHOLLOWPROFILEDEF(.AREA.,$,#{placement},0.04,0.04,0.006,0.003,0.006)");
        int op = body.Add($"IFCCARTESIANTRANSFORMATIONOPERATOR2D($,$,#{body.Point(0, 0)},{StepBody.Real(0.5)})");
        int end = body.Add($"IFCDERIVEDPROFILEDEF(.AREA.,$,#{start},#{op},$)");
        int solidPlacement = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(12.3456, 6.17, 3)},{body.Direction(0, 0, 1)},{body.Direction(1, 0, 0)})");
        int solid = body.Add($"IFCEXTRUDEDAREASOLIDTAPERED(#{start},#{solidPlacement},#{body.Direction(0, 0, 1)},4.,#{end})");

        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", solid);
        Assert.Empty(model.SkippedRepresentationItems);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        Assert.Equal(0, CountZeroAreaTriangles(mesh));
        GeometryItemFile.AssertClosed(mesh);
    }

    private static int CountZeroAreaTriangles(IfcMesh mesh)
    {
        int count = 0;
        for (int i = 0; i + 2 < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]];
            var b = mesh.Vertices[mesh.Indices[i + 1]];
            var c = mesh.Vertices[mesh.Indices[i + 2]];
            if (IfcVector3.Cross(b - a, c - a).Length <= 1e-12) count++;
        }
        return count;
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
