using System.Globalization;
using System.Text;
using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class SweptSolidTests
{
    [Fact]
    public void ExtrudedRectangle_GeneratesCorrectMesh()
    {
        var profile = new IfcRectangleProfileDef(200.0, 400.0);
        var solid = new IfcExtrudedAreaSolid(profile, 3000.0);

        var mesh = solid.ToMesh();

        Assert.NotNull(mesh);
        Assert.Equal(8, mesh.Vertices.Count);
        Assert.Equal(12, mesh.TriangleCount); // 2 bottom, 2 top, 8 sides = 12

        // Verify bounding box
        Assert.Equal(-100.0, mesh.BoundingBox.Min.X, precision: 3);
        Assert.Equal(100.0, mesh.BoundingBox.Max.X, precision: 3);
        Assert.Equal(-200.0, mesh.BoundingBox.Min.Y, precision: 3);
        Assert.Equal(200.0, mesh.BoundingBox.Max.Y, precision: 3);
        Assert.Equal(0.0, mesh.BoundingBox.Min.Z, precision: 3);
        Assert.Equal(3000.0, mesh.BoundingBox.Max.Z, precision: 3);
    }

    [Fact]
    public void ExtrudedCircle_GeneratesCorrectMesh()
    {
        var profile = new IfcCircleProfileDef(150.0);
        var solid = new IfcExtrudedAreaSolid(profile, 2000.0);

        int segments = 16;
        var mesh = solid.ToMesh(segments);

        Assert.NotNull(mesh);
        Assert.Equal(segments * 2, mesh.Vertices.Count);
        // (16 - 2) * 2 cap triangles + 16 * 2 side triangles = 28 + 32 = 60 triangles
        Assert.Equal((segments - 2) * 2 + segments * 2, mesh.TriangleCount);

        Assert.Equal(-150.0, mesh.BoundingBox.Min.X, precision: 1);
        Assert.Equal(150.0, mesh.BoundingBox.Max.X, precision: 1);
        Assert.Equal(0.0, mesh.BoundingBox.Min.Z, precision: 3);
        Assert.Equal(2000.0, mesh.BoundingBox.Max.Z, precision: 3);
    }

    [Theory]
    [InlineData(4, 2, 19.376896441095352)]
    [InlineData(2, 4, 19.376896441095352)]
    [InlineData(100, 1, 400.10983297226519)]
    [InlineData(1, 1, 6.283185307179586)]
    [InlineData(1, 1e-8, 4.000000000000004)]
    [InlineData(4, 1.992942970474654, 19.359116202017677)]
    [InlineData(1, 1.1e-9, 4)]
    [InlineData(1, 1e-9, 4)]
    [InlineData(1e150, 1e-150, 4e150)]
    [InlineData(2, double.Epsilon, 8)]
    [InlineData(0.0001, 0.00005, 0.00048442241102738384)]
    public void EllipsePerimeter_IntegratesTheCurveIndependentlyOfPlacement(double a, double b, double expected)
    {
        // Reference values from the complete elliptic integral of the second kind.
        var profile = new IfcEllipseProfileDef(a, b, new IfcVector3(1e16, -1e16, 0), rotationRadians: 0.371);
        Assert.InRange(IfcQuantityCalculator.ComputeProfilePerimeter(profile) / expected, 1 - 1e-13, 1 + 1e-13);
        profile.Position = IfcVector3.Zero;
        Assert.InRange(IfcQuantityCalculator.ComputeProfilePerimeter(profile) / expected, 1 - 1e-13, 1 + 1e-13);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void EllipticalColumn_RoundtripQuantitiesUseTruePerimeter(IfcSchema schema)
    {
        var model = IfcModel.Create("Oval column", schema);
        var element = model.AddExtrudedCircle("Column", 4, 10, ifcType: "IFCCOLUMN");
        element.Solid!.Profile = new IfcEllipseProfileDef(4, 2, new IfcVector3(3, 5, 0), rotationRadians: 0.371);
        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        var actual = Assert.Single(reopened.AllElements);
        Assert.IsType<IfcEllipseProfileDef>(actual.Solid!.Profile);
        var qto = IfcQuantityCalculator.CalculateBaseQuantities(actual);
        Assert.Equal(193.7690, qto.GetArea("OuterSurfaceArea"));
        Assert.Equal(244.0344, qto.GetArea("TotalSurfaceArea"));
        Assert.Equal(251.3274, qto.GetVolume("GrossVolume"));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void EllipseProfile_RoundtripsWithRotatedOffsetAndExactArea(IfcSchema schema)
    {
        var model = IfcModel.Create("Ellipse", schema);
        var element = model.AddExtrudedCircle("Ellipse", 2, 10);
        element.Solid!.Profile = new IfcEllipseProfileDef(4, 2, new IfcVector3(3, 5, 0),
            "Oval", rotationRadians: Math.PI / 2);
        string step = model.ToStepString();
        Assert.Contains("IFCELLIPSEPROFILEDEF", step);
        using var reader = new StringReader(step);
        var reopened = IfcModel.Open(reader);
        var actual = Assert.Single(reopened.AllElements, e => e.Name == "Ellipse");
        var ellipse = Assert.IsType<IfcEllipseProfileDef>(actual.Solid!.Profile);
        Assert.Equal(4, ellipse.SemiAxis1);
        Assert.Equal(2, ellipse.SemiAxis2);
        Assert.Equal(new IfcVector3(3, 5, 0), ellipse.Position);
        Assert.Equal(Math.PI / 2, ellipse.RotationRadians, 9);
        Assert.Equal("Oval", ellipse.ProfileName);
        Assert.Equal(8 * Math.PI, IfcQuantityCalculator.ComputeProfileArea(ellipse), 9);
        var mesh = Assert.IsType<IfcMesh>(actual.Mesh);
        Assert.Equal(128, mesh.Vertices.Count);
        Assert.Equal(252, mesh.TriangleCount);
        Assert.Equal(1, mesh.BoundingBox.Min.X, 8);
        Assert.Equal(5, mesh.BoundingBox.Max.X, 8);
        Assert.Equal(1, mesh.BoundingBox.Min.Y, 8);
        Assert.Equal(9, mesh.BoundingBox.Max.Y, 8);
        Assert.Equal(0, mesh.BoundingBox.Min.Z, 8);
        Assert.Equal(10, mesh.BoundingBox.Max.Z, 8);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void EllipseProfile_RoundtripsSmallSemiAxisAndRotation(IfcSchema schema)
    {
        const double semiAxis1 = 4.123456789012345;
        const double semiAxis2 = 0.0000004;
        const double rotation = 0.123456789;
        var model = IfcModel.Create("Ellipse", schema);
        var element = model.AddExtrudedCircle("Ellipse", 2, 10);
        element.Solid!.Profile = new IfcEllipseProfileDef(semiAxis1, semiAxis2, rotationRadians: rotation);

        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        var ellipse = Assert.IsType<IfcEllipseProfileDef>(Assert.Single(reopened.AllElements).Solid!.Profile);
        Assert.Equal(semiAxis1, ellipse.SemiAxis1);
        Assert.Equal(semiAxis2, ellipse.SemiAxis2);
        Assert.Equal(rotation, ellipse.RotationRadians, 12);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ImportedEllipseProfile_ValidatesSemiAxesEvenWithMesh(IfcSchema schema)
    {
        var model = IfcModel.Create("Ellipse", schema);
        var element = model.AddExtrudedCircle("Ellipse", 2, 10);
        element.Solid!.Profile = new IfcEllipseProfileDef(4, 2);
        string step = model.ToStepString().Replace(",4.,2.);", ",4.,-2.);", StringComparison.Ordinal);

        var reopened = IfcModel.Open(new StringReader(step));
        var actual = Assert.Single(reopened.AllElements);
        Assert.NotNull(actual.Mesh);
        Assert.Equal(-2, Assert.IsType<IfcEllipseProfileDef>(actual.Solid!.Profile).SemiAxis2);
        Assert.Contains(reopened.Validate().Issues, issue => issue.RuleId == "IFC_PROFILE_DIMENSIONS");
        Assert.Throws<InvalidDataException>(() => reopened.ToStepString());
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void EllipseProfile_InvalidRotationFailsValidationAndExport(double rotation)
    {
        var model = IfcModel.Create("Ellipse", IfcSchema.Ifc4);
        var element = model.AddExtrudedCircle("Ellipse", 2, 10);
        element.Solid!.Profile = new IfcEllipseProfileDef(4, 2, rotationRadians: rotation);

        Assert.Contains(model.Validate().Issues, issue => issue.RuleId == "IFC_PROFILE_PLACEMENT");
        Assert.Throws<InvalidDataException>(() => model.ToStepString());
    }

    [Theory]
    [InlineData(".ifc")]
    [InlineData(".ifczip")]
    public void Save_InvalidEllipseProfile_PreservesExistingFile(string extension)
    {
        var model = IfcModel.Create("Ellipse", IfcSchema.Ifc4);
        var element = model.AddExtrudedCircle("Ellipse", 2, 10);
        element.Solid!.Profile = new IfcEllipseProfileDef(4, 2, rotationRadians: double.PositiveInfinity);
        string path = Path.Combine(Path.GetTempPath(), $"ifcio-ellipse-{Guid.NewGuid():N}{extension}");
        try
        {
            File.WriteAllText(path, "existing file");
            Assert.Throws<InvalidDataException>(() => model.Save(path));
            Assert.Equal("existing file", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void TrapeziumProfile_ImportsAndRoundtripsWithPlacement(IfcSchema schema)
    {
        var model = IfcModel.Create("Trapezium", schema);
        var element = model.AddExtrudedCircle("Member", 2, 5, ifcType: "IFCBUILDINGELEMENTPROXY");
        element.Solid!.Profile = new IfcEllipseProfileDef(4, 2, new IfcVector3(10, 20, 0), "Section", Math.PI / 2);
        // Use a manually authored schema record with the existing fixture's placement and extrusion.
        string step = model.ToStepString().Replace("IFCELLIPSEPROFILEDEF", "IFCTRAPEZIUMPROFILEDEF", StringComparison.Ordinal)
            .Replace(",4.,2.);", ",8.,3.,4.,-2.);", StringComparison.Ordinal);
        Assert.Contains(",8.,3.,4.,-2.);", step, StringComparison.Ordinal);
        var imported = IfcModel.Open(new StringReader(step));
        Check(imported);
        string exported = imported.ToStepString();
        Assert.Contains("IFCTRAPEZIUMPROFILEDEF", exported, StringComparison.Ordinal);
        Check(IfcModel.Open(new StringReader(exported)));

        static void Check(IfcModel model)
        {
            var element = Assert.Single(model.AllElements, e => e.Name == "Member");
            var profile = Assert.IsType<IfcTrapeziumProfileDef>(element.Solid!.Profile);
            Assert.Equal(8, profile.BottomXDim);
            Assert.Equal(3, profile.TopXDim);
            Assert.Equal(4, profile.YDim);
            Assert.Equal(-2, profile.TopXOffset);
            Assert.Equal(new IfcVector3(10, 20, 0), profile.Position);
            Assert.Equal(Math.PI / 2, profile.RotationRadians, 10);
            Assert.Equal("Section", profile.ProfileName);
            var boundary = profile.GetBoundaryPoints();
            IfcVector3[] expected = [new(12, 17, 0), new(12, 25, 0), new(8, 18, 0), new(8, 15, 0)];
            Assert.Equal(expected.Length, boundary.Count);
            for (int i = 0; i < expected.Length; i++)
                Assert.Equal(0, (expected[i] - boundary[i]).Length, 10);
            Assert.Equal(22, IfcQuantityCalculator.ComputeProfileArea(profile), 9);
            Assert.Equal(11 + Math.Sqrt(20) + Math.Sqrt(65), IfcQuantityCalculator.ComputeProfilePerimeter(profile), 9);
            var mesh = Assert.IsType<IfcMesh>(element.Mesh);
            Assert.Equal(8, mesh.Vertices.Count);
            Assert.Equal(12, mesh.TriangleCount);
            Assert.Equal(8, mesh.BoundingBox.Min.X, 9);
            Assert.Equal(12, mesh.BoundingBox.Max.X, 9);
            Assert.Equal(15, mesh.BoundingBox.Min.Y, 9);
            Assert.Equal(25, mesh.BoundingBox.Max.Y, 9);
            Assert.Equal(0, mesh.BoundingBox.Min.Z, 9);
            Assert.Equal(5, mesh.BoundingBox.Max.Z, 9);
            Assert.Equal(110, IfcQuantityCalculator.ComputeMeshVolume(mesh), 9);
            var quantities = IfcQuantityCalculator.CalculateBaseQuantities(element);
            Assert.Equal(110, quantities.GetVolume("GrossVolume"));
            Assert.Equal(10, quantities.GetLength("Length"));
            Assert.Equal(4, quantities.GetLength("Width"));
            Assert.Equal(5, quantities.GetLength("Height"));
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 4e-7)]
    [InlineData(IfcSchema.Ifc2x3, 4e-10)]
    [InlineData(IfcSchema.Ifc4, 4e-7)]
    [InlineData(IfcSchema.Ifc4, 4e-10)]
    public void TrapeziumProfile_RoundtripsSmallPlacementOffsets(IfcSchema schema, double offset)
    {
        var model = IfcModel.Create("Trapezium", schema);
        var element = model.AddExtrudedRectangle("Member", 8, 4, 5);
        element.Solid!.Profile = new IfcTrapeziumProfileDef(8, 3, 4, -2, new IfcVector3(offset, 0, 0));

        var imported = IfcModel.Open(new StringReader(model.ToStepString()));
        var profile = Assert.IsType<IfcTrapeziumProfileDef>(Assert.Single(imported.AllElements).Solid!.Profile);
        Assert.Equal(offset, profile.Position.X);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4, 0, ".CURVE.")]
    [InlineData(IfcSchema.Ifc4, 2, "#900000")]
    [InlineData(IfcSchema.Ifc2x3, 2, "$")]
    [InlineData(IfcSchema.Ifc4, 6, "$")]
    [InlineData(IfcSchema.Ifc4, 6, "1.E+999")]
    [InlineData(IfcSchema.Ifc4, 3, "0.")]
    public void TrapeziumProfile_ReportsInvalidStepProfiles(IfcSchema schema, int field, string token)
    {
        var model = IfcModel.Create("Invalid trapezium import", schema);
        var element = model.AddExtrudedRectangle("Member", 8, 4, 5);
        element.Solid!.Profile = new IfcTrapeziumProfileDef(8, 3, 4, -2, position: new(2, 0, 0));
        string step = model.ToStepString();
        var profile = Assert.Single(StepReader.Read(new StringReader(step)).OfType("IFCTRAPEZIUMPROFILEDEF"));
        string[] fields = profile.Arguments.ToArray();
        fields[field] = token;
        step = step.Replace($"#{profile.Id}={profile.Type}({profile.RawArgs});",
            $"#{profile.Id}={profile.Type}({string.Join(",", fields)});", StringComparison.Ordinal);

        var imported = IfcModel.Open(new StringReader(step));
        Assert.Null(Assert.Single(imported.AllElements).Mesh);
        var warning = Assert.Single(imported.RepresentationImportWarnings);
        Assert.Equal("IFCTRAPEZIUMPROFILEDEF", warning.SweptProfileType);
        Assert.Equal(profile.Id, warning.SweptProfileId);
    }

    [Theory]
    [InlineData(0, 0, "IFC_PROFILE_DIMENSIONS")]
    [InlineData(-1, 0, "IFC_PROFILE_DIMENSIONS")]
    [InlineData(3, double.NaN, "IFC_PROFILE_PLACEMENT")]
    public void TrapeziumProfile_RejectsInvalidDimensionsOrPlacement(double topWidth, double offset, string rule)
    {
        var model = IfcModel.Create("Trapezium", IfcSchema.Ifc4);
        var element = model.AddExtrudedCircle("Member", 2, 5);
        element.Solid!.Profile = new IfcTrapeziumProfileDef(8, topWidth, 4, offset);
        Assert.Contains(model.Validate().Issues, i => i.RuleId == rule);
        Assert.Throws<InvalidDataException>(() => model.ToStepString());
    }

    [Fact]
    public void ExtrudedArbitraryPolygon_GeneratesMesh()
    {
        var points = new List<IfcVector3>
        {
            new(0, 0, 0),
            new(500, 0, 0),
            new(500, 300, 0),
            new(250, 500, 0),
            new(0, 300, 0),
        };
        var profile = new IfcArbitraryClosedProfileDef(points);
        var solid = new IfcExtrudedAreaSolid(profile, 1000.0);

        var mesh = solid.ToMesh();

        Assert.NotNull(mesh);
        Assert.Equal(10, mesh.Vertices.Count);
        // 5-gon: 3 triangles bottom, 3 triangles top, 10 side triangles = 16
        Assert.Equal(16, mesh.TriangleCount);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 0, false)]
    [InlineData(IfcSchema.Ifc2x3, 1e9, false)]
    [InlineData(IfcSchema.Ifc4, 0, true)]
    [InlineData(IfcSchema.Ifc4, 1e9, true)]
    public void PolygonProfileQuantities_AreIndependentOfOffsetAndWinding(
        IfcSchema schema, double offset, bool reverse)
    {
        IfcVector3[] outline = [new(0, 0, 0), new(6, 0, 0), new(6, 2, 0), new(2, 2, 0), new(2, 5, 0), new(0, 5, 0)];
        if (reverse) Array.Reverse(outline);
        var points = outline.Select(p => p + new IfcVector3(offset, -offset, 0)).ToArray();
        var model = IfcModel.Create("Slab quantities", schema);
        var slab = model.AddExtrudedCircle("Slab", 1, 4, ifcType: "IFCSLAB");
        slab.Solid!.Profile = new IfcArbitraryClosedProfileDef(points);
        Check(slab, points);

        using var input = new StringReader(model.ToStepString());
        var imported = IfcModel.Open(input);
        Check(Assert.Single(imported.AllElements, e => e.Name == "Slab"), [.. points, points[0]]);

        static void Check(IfcElement slab, IfcVector3[] expected)
        {
            var profile = Assert.IsType<IfcArbitraryClosedProfileDef>(slab.Solid!.Profile);
            var boundary = profile.GetBoundaryPoints();
            Assert.Equal<IfcVector3>(expected, boundary);
            Assert.Equal(18, IfcQuantityCalculator.ComputeProfileArea(profile));
            Assert.Equal(22, IfcQuantityCalculator.ComputeProfilePerimeter(profile));
            var quantities = IfcQuantityCalculator.CalculateBaseQuantities(slab);
            Assert.Equal(18, quantities.GetArea("GrossArea"));
            Assert.Equal(72, quantities.GetVolume("GrossVolume"));
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 32_769, false)]
    [InlineData(IfcSchema.Ifc4, 32_768, false)]
    [InlineData(IfcSchema.Ifc4, 32_769, false)]
    [InlineData(IfcSchema.Ifc4, 32_769, true)]
    public void ClosedPolygonSweep_RoundTripsAboveFaceVertexLimit(IfcSchema schema, int count, bool indexed)
    {
        var model = IfcModel.Create("Large closed profile", schema);
        var proxy = model.AddExtrudedCircle("Sweep", 1, 4, ifcType: "IFCBUILDINGELEMENTPROXY");
        const double radius = 1000;
        var ring = Enumerable.Range(0, count).Select(i =>
        {
            double angle = Math.Tau * i / count;
            return new IfcVector3(radius * Math.Cos(angle), radius * Math.Sin(angle), 0);
        }).ToArray();
        proxy.Solid!.Profile = new IfcArbitraryClosedProfileDef(ring);
        string source = model.ToStepString();
        if (indexed)
        {
            using var reader = new StringReader(source);
            var records = StepReader.Read(reader);
            var profile = Assert.Single(records.OfType("IFCARBITRARYCLOSEDPROFILEDEF"));
            var polyline = records.Find(profile.GetRef(2))!;
            int points = records.Entities.Keys.Max() + 1;
            string xy = string.Join(",", ring.Append(ring[0]).Select(p =>
                $"({StepWriter.RealRoundTrip(p.X)},{StepWriter.RealRoundTrip(p.Y)})"));
            source = source.Replace($"#{polyline.Id}=IFCPOLYLINE({polyline.RawArgs});",
                $"#{polyline.Id}=IFCINDEXEDPOLYCURVE(#{points},$,.F.);\n#{points}=IFCCARTESIANPOINTLIST2D(({xy}));",
                StringComparison.Ordinal);
        }

        var opened = Check(source);
        Check(opened.ToStepString());
        Assert.Empty(opened.SaveWarnings);

        IfcModel Check(string text)
        {
            using var reader = new StringReader(text);
            var reopened = IfcModel.Open(reader);
            Assert.Empty(reopened.SkippedRepresentationItems);
            var mesh = Assert.IsType<IfcMesh>(Assert.Single(reopened.AllElements).GetEffectiveMesh());
            Assert.Equal(2 * count, mesh.Vertices.Count);
            Assert.Equal(4 * count - 4, mesh.TriangleCount);
            Assert.InRange(BooleanOperandTests.Volume(mesh), 0.999999 * Math.PI * radius * radius * 4,
                Math.PI * radius * radius * 4);
            return reopened;
        }
    }

    [Fact]
    public void SweptSolid_RoundtripsThroughStepSerialization()
    {
        var model = IfcModel.Create("SweptSolidRoundtrip");
        var wall = model.AddExtrudedRectangle(
            name: "ParametricWall",
            xDim: 300.0,
            yDim: 5000.0,
            depth: 2800.0,
            position: new IfcVector3(100, 200, 0));

        var col = model.AddExtrudedCircle(
            name: "ParametricColumn",
            radius: 250.0,
            depth: 3500.0,
            position: new IfcVector3(1000, 2000, 0));

        using var ms = new MemoryStream();
        model.Save(ms);
        ms.Position = 0;

        string stepText = Encoding.UTF8.GetString(ms.ToArray());
        Assert.Contains("IFCEXTRUDEDAREASOLID", stepText);
        Assert.Contains("IFCRECTANGLEPROFILEDEF", stepText);
        Assert.Contains("IFCCIRCLEPROFILEDEF", stepText);

        ms.Position = 0;
        using var reader = new StreamReader(ms, Encoding.UTF8);
        var reopened = IfcModel.Open(reader, "Reopened");

        var reopenedWall = Assert.Single(reopened.AllElements, e => e.Name == "ParametricWall");
        Assert.NotNull(reopenedWall.Solid);
        Assert.IsType<IfcRectangleProfileDef>(reopenedWall.Solid.Profile);
        var rectProfile = (IfcRectangleProfileDef)reopenedWall.Solid.Profile;
        Assert.Equal(300.0, rectProfile.XDim);
        Assert.Equal(5000.0, rectProfile.YDim);
        Assert.Equal(2800.0, reopenedWall.Solid.Depth);
        Assert.NotNull(reopenedWall.Mesh);
        Assert.Equal(8, reopenedWall.Mesh.Vertices.Count);

        var reopenedCol = Assert.Single(reopened.AllElements, e => e.Name == "ParametricColumn");
        Assert.NotNull(reopenedCol.Solid);
        Assert.IsType<IfcCircleProfileDef>(reopenedCol.Solid.Profile);
        var circProfile = (IfcCircleProfileDef)reopenedCol.Solid.Profile;
        Assert.Equal(250.0, circProfile.Radius);
        Assert.Equal(3500.0, reopenedCol.Solid.Depth);
        Assert.NotNull(reopenedCol.Mesh);
    }

    [Fact]
    public void SweptSolid_ExportsToGlbAndObj()
    {
        var model = IfcModel.Create("ExportTest");
        model.AddExtrudedRectangle("SolidBox", 100.0, 200.0, 300.0);

        using var glbMs = new MemoryStream();
        model.SaveGlb(glbMs);
        Assert.True(glbMs.Length > 0);

        // Verify GLB magic header "glTF"
        var glbBytes = glbMs.ToArray();
        Assert.Equal(0x67, glbBytes[0]); // 'g'
        Assert.Equal(0x6C, glbBytes[1]); // 'l'
        Assert.Equal(0x54, glbBytes[2]); // 'T'
        Assert.Equal(0x46, glbBytes[3]); // 'F'

        using var objWriter = new StringWriter();
        using var mtlWriter = new StringWriter();
        IfcIO.Exporters.IfcObjExporter.Write(model, objWriter, mtlWriter);

        string objText = objWriter.ToString();
        Assert.Contains("v ", objText);
        Assert.Contains("f ", objText);
        Assert.Contains("o SolidBox_1", objText);
    }

    [Fact]
    public void SweptSolid_ValidationRulesCatchInvalidDimensions()
    {
        var model = IfcModel.Create("InvalidSolid");
        var invalidWall = model.AddExtrudedRectangle("BadWall", -100.0, 200.0, -50.0);

        var result = model.Validate();
        Assert.False(result.IsValid);
        Assert.Contains(result.Issues, i => i.RuleId == "IFC_SOLID_DEPTH");
        Assert.Contains(result.Issues, i => i.RuleId == "IFC_PROFILE_DIMENSIONS");
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ObliqueExtrusion_FormsBothRingsBeforeAddingThePlacementTranslation(IfcSchema schema)
    {
        double offset = Math.Pow(2, 53);
        var offsetMesh = OpenObliqueBox(schema, offset);
        Assert.Equal(12, offsetMesh.TriangleCount);
        Assert.Equal(6, RelativeVolume(offsetMesh), 10);
        for (int i = 0; i < offsetMesh.Indices.Count; i += 3)
        {
            var a = offsetMesh.Vertices[offsetMesh.Indices[i]];
            var b = offsetMesh.Vertices[offsetMesh.Indices[i + 1]];
            var c = offsetMesh.Vertices[offsetMesh.Indices[i + 2]];
            Assert.NotEqual(IfcVector3.Zero, IfcVector3.Cross(b - a, c - a));
        }

        Assert.Equal(6, RelativeVolume(OpenObliqueBox(schema, 0)), 10);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(9007199254740992.0)] // 2^53
    public void ObliqueExtrusion_PreservesThinSweepWhenBoundaryAndPlacementOffsetsCancel(double offset)
    {
        var direction = new IfcVector3(1, 1, 0);
        var profileX = IfcVector3.Cross(IfcVector3.UnitZ, direction.Normalized()).Normalized();
        var profile = new IfcArbitraryClosedProfileDef([
            new(offset - 4, -0.25, 0), new(offset + 4, -0.25, 0),
            new(offset + 4, 0.25, 0), new(offset - 4, 0.25, 0)]);
        var mesh = new IfcExtrudedAreaSolid(profile, 0.25, -offset * profileX, direction).ToMesh();

        Assert.Equal(12, mesh.TriangleCount);
        Assert.Equal(1, RelativeVolume(mesh), 10);
        for (int i = 0; i < 4; i++)
            Assert.Equal(0.25, (mesh.Vertices[i + 4] - mesh.Vertices[i]).Length, 10);
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]];
            var b = mesh.Vertices[mesh.Indices[i + 1]];
            var c = mesh.Vertices[mesh.Indices[i + 2]];
            Assert.NotEqual(IfcVector3.Zero, IfcVector3.Cross(b - a, c - a));
        }
    }

    private static IfcMesh OpenObliqueBox(IfcSchema schema, double offset)
    {
        var model = IfcModel.Create("Oblique", schema);
        model.AddExtrudedRectangle("Box", 1.5, 4, 1.25, new IfcVector3(offset, 0, 0));
        var lines = model.ToStepString().Replace("\r\n", "\n").Split('\n').ToList();
        int maxId = lines.Select(l => l.StartsWith('#') && l.Contains('=') &&
            int.TryParse(l[1..l.IndexOf('=')], NumberStyles.None, CultureInfo.InvariantCulture, out int id) ? id : 0).Max();
        int directionId = maxId + 1;
        int endIndex = lines.FindLastIndex(l => l.Trim().Equals("ENDSEC;", StringComparison.Ordinal));
        lines.Insert(endIndex, $"#{directionId}=IFCDIRECTION((3.,0.,4.));");
        int solidLine = lines.FindIndex(l => l.Contains("=IFCEXTRUDEDAREASOLID(", StringComparison.Ordinal));
        Assert.True(solidLine >= 0);
        lines[solidLine] = ReplaceArgument(lines[solidLine], 2, $"#{directionId}");
        var reopened = IfcModel.Open(new StringReader(string.Join("\n", lines)));
        Assert.Empty(reopened.RepresentationImportWarnings);
        return Assert.IsType<IfcMesh>(Assert.Single(reopened.AllElements).Mesh);
    }

    private static string ReplaceArgument(string line, int index, string value)
    {
        int open = line.IndexOf('(');
        int close = line.LastIndexOf(')');
        var args = StepEntity.ParseArguments(line[(open + 1)..close]);
        args[index] = value;
        return line[..(open + 1)] + string.Join(",", args) + line[close..];
    }

    private static double RelativeVolume(IfcMesh mesh)
    {
        var reference = mesh.Vertices[0];
        double total = 0;
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]] - reference;
            var b = mesh.Vertices[mesh.Indices[i + 1]] - reference;
            var c = mesh.Vertices[mesh.Indices[i + 2]] - reference;
            total += IfcVector3.Dot(a, IfcVector3.Cross(b, c));
        }
        return Math.Abs(total) / 6.0;
    }
}
