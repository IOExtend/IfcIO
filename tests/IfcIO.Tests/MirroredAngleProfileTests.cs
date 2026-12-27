using IfcIO.Geometry;
using Xunit;

namespace IfcIO.Tests;

public class MirroredAngleProfileTests
{
    [Theory]
    [InlineData("IFC4", false)]
    [InlineData("IFC4", true)]
    [InlineData("IFC4X3_ADD2", false)]
    [InlineData("IFC4X3_ADD2", true)]
    public void Import_MirrorsSharpAngleAfterItsParentPlacement(string schema, bool composite)
    {
        var body = new StepBody();
        int mirrored = MirroredAngle(body);
        int profile = composite ? Composite(body, mirrored) : mirrored;
        int sweep = Sweep(body, profile);
        var model = GeometryItemFile.Open(schema, body, "SweptSolid", sweep);
        AssertGeometry(model, composite);
        if (schema == "IFC4")
        {
            string output = model.ToStepString();
            Assert.DoesNotContain("IFCMIRROREDPROFILEDEF", output);
            AssertGeometry(IfcModel.Open(new StringReader(output)), composite);
        }
    }

    private static void AssertGeometry(IfcModel model, bool composite)
    {
        Assert.Empty(model.RepresentationImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        GeometryItemFile.AssertBox(mesh, new(9, -72.4, 4), composite ? new(21, 28, 7) : new(12.5, -67.6, 7));
        Assert.Equal(composite ? 21.75 : 9.75, GeometryItemFile.SignedVolume(mesh), 8);
        Assert.Equal(composite ? 20 : 12, mesh.Vertices.Count);
        Assert.Equal(composite ? 32 : 20, mesh.TriangleCount);
        GeometryItemFile.AssertClosed(mesh);
        // Independent corner formula: rotate around the bounding centre, translate,
        // reflect across Y, then rotate the sweep by 90 degrees and translate again.
        foreach (var (x, y) in new (double, double)[] { (-1.5, -2), (1.5, -2), (1.5, -1.5), (-1, -1.5), (-1, 2), (-1.5, 2) })
        {
            var bottom = new IfcVector3(10 - .6 * x - .8 * y, -70 - .8 * x + .6 * y, 4);
            Assert.Contains(mesh.Vertices, p => (p - bottom).Length < 1e-9);
            Assert.Contains(mesh.Vertices, p => (p - bottom - new IfcVector3(0, 0, 3)).Length < 1e-9);
        }
    }

    [Theory]
    [InlineData("IFC4", false, 4, 3, .5, .25, 38)]
    [InlineData("IFC4", true, 4, 3, .5, 2.5, 37)]
    [InlineData("IFC4X3_ADD2", false, 3, 4, .5, 2.5, 37)]
    [InlineData("IFC4X3_ADD2", true, 3, 3, .5, 2.5, 36)]
    [InlineData("IFC4", false, .25, .036, .034, .002, 37)]
    [InlineData("IFC4", true, .25, .036, .034, .002, 37)]
    public void Import_RoundedAnglePreservesRootAndPlacement(string schema, bool composite, double depth,
        double width, double thickness, double radius, int ringCount)
    {
        var body = new StepBody();
        int mirrored = MirroredAngle(body, $"{StepBody.Real(depth)},{StepBody.Real(width)},{StepBody.Real(thickness)},{StepBody.Real(radius)},$,$");
        var model = GeometryItemFile.Open(schema, body, "SweptSolid", Sweep(body, composite ? Composite(body, mirrored) : mirrored));
        Check(model);
        if (schema == "IFC4")
            Check(IfcModel.Open(new StringReader(model.ToStepString())));

        void Check(IfcModel result)
        {
            Assert.Empty(result.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(result));
            Assert.Equal(2 * ringCount + (composite ? 8 : 0), mesh.Vertices.Count);
            double area = thickness * (width + depth - thickness) + radius * radius * (1 - 16 * Math.Sin(Math.PI / 64));
            Assert.Equal(3 * area + (composite ? 12 : 0), GeometryItemFile.SignedVolume(mesh), 8);
            GeometryItemFile.AssertClosed(mesh);
            double root = thickness + radius * (1 - Math.Sqrt(.5));
            double x = root - width * .5, y = root - depth * .5;
            var expected = new IfcVector3(10 - .6 * x - .8 * y, -70 - .8 * x + .6 * y, 4);
            Assert.Contains(mesh.Vertices, p => (p - expected).Length < 1e-9);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Import_RoundedAngleComposesCancellingParentAndSweepOffsets(bool composite)
    {
        var body = new StepBody();
        int parentPosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(4503599627370496, 0)},$)");
        int parent = body.Add($"IFCLSHAPEPROFILEDEF(.AREA.,$,#{parentPosition},4.,3.,0.5,0.25,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int profile = mirrored;
        if (composite)
        {
            int rectPosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-4503599627370496, 10)},$)");
            int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{rectPosition},2.,2.)");
            profile = body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{rectangle},#{mirrored}),$)");
        }
        int direction = body.Direction(0, 0, 1);
        int position = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(4503599627370496, 0, 0)},#{direction},$)");
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{position},#{direction},3.)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", sweep);
        Check(model);
        Check(IfcModel.Open(new StringReader(model.ToStepString())));

        void Check(IfcModel result)
        {
            Assert.Empty(result.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(result));
            GeometryItemFile.AssertBox(mesh, new(-1.5, -2, 0), new(1.5, composite ? 11 : 2, 3));
            Assert.Equal(76 + (composite ? 8 : 0), mesh.Vertices.Count);
            Assert.Contains(mesh.Vertices, p => (p - new IfcVector3(.75, -1.5, 0)).Length < 1e-9);
            GeometryItemFile.AssertClosed(mesh);
        }
    }

    [Fact]
    public void Import_OmittedWidthAndPositionUseEqualLegsAndBoundingCentre()
    {
        var body = new StepBody();
        int parent = body.Add("IFCLSHAPEPROFILEDEF(.AREA.,$,$,4.,$,0.5,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int direction = body.Direction(0, 0, 1);
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#6,#{direction},3.)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", sweep);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        GeometryItemFile.AssertBox(mesh, new(-2, -2, 0), new(2, 2, 3));
        Assert.Equal(11.25, GeometryItemFile.SignedVolume(mesh), 9);
        Assert.Empty(model.RepresentationImportWarnings);
        GeometryItemFile.AssertClosed(mesh);
    }

    [Theory]
    [InlineData("IFC4", "4.,3.,0.5,2.51,$,$", "*")]
    [InlineData("IFC4", "0.25,0.036,0.034,0.002000000001,$,$", "*")]
    [InlineData("IFC4", "4.,3.,0.5,-0.25,$,$", "*")]
    [InlineData("IFC4", "4.,3.,0.5,0.0000000001,$,$", "*")]
    [InlineData("IFC4", "4.,3.,0.5,$,0.1,$", "*")]
    [InlineData("IFC4", "4.,3.,0.5,$,$,0.1", "*")]
    [InlineData("IFC4", "4.,3.,3.,$,$,$", "*")]
    [InlineData("IFC4", "4.,3.,0.,$,$,$", "*")]
    [InlineData("IFC4", "4.,3.,0.5,$,$,$,$", "*")]
    [InlineData("IFC4", "4.,3.,0.5,$,$,$", "$")]
    [InlineData("IFC2X3", "4.,3.,0.5,$,$,$,$,$", "*")]
    public void Import_RejectsUnsupportedOrInvalidMirroredAngles(string schema, string dimensions, string operation)
    {
        foreach (bool composite in new[] { false, true })
        {
            var body = new StepBody();
            int mirrored = MirroredAngle(body, dimensions, operation);
            var model = GeometryItemFile.Open(schema, body, "SweptSolid", Sweep(body, composite ? Composite(body, mirrored) : mirrored));
            Assert.Null(GeometryItemFile.Mesh(model));
            Assert.NotEmpty(model.RepresentationImportWarnings);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Import_MappedAngleRetainsGeometryAndRejectsCollapsedPlacement(bool composite, bool rounded)
    {
        foreach (bool collapsed in new[] { false, true })
        {
            var body = new StepBody();
            int mirrored = rounded ? MirroredAngle(body, "4.,3.,0.5,0.25,$,$") : MirroredAngle(body);
            int sweep = Sweep(body, composite ? Composite(body, mirrored) : mirrored);
            int rep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','SweptSolid',(#{sweep}))");
            int map = body.Add($"IFCREPRESENTATIONMAP(#6,#{rep})");
            int origin = body.Point(collapsed ? 1152921504606846976 : 100, 0, 0);
            int target = body.Add($"IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#{origin},1.,$)");
            int item = body.Add($"IFCMAPPEDITEM(#{map},#{target})");
            var model = GeometryItemFile.Open("IFC4", body, "MappedRepresentation", item);
            if (collapsed)
            {
                Assert.Null(GeometryItemFile.Mesh(model));
                Assert.Contains(model.SkippedRepresentationItems, skipped => skipped.Reason.Contains("collapsed", StringComparison.Ordinal));
            }
            else
            {
                var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
                GeometryItemFile.AssertBox(mesh, new(109, -72.4, 4), composite ? new(121, 28, 7) : new(112.5, -67.6, 7));
                Assert.Equal((composite ? 21.75 : 9.75) + (rounded ? RootVolume : 0), GeometryItemFile.SignedVolume(mesh), 8);
                GeometryItemFile.AssertClosed(mesh);
            }
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Import_MirroredAngleSurvivesBooleanUnionInEitherOperand(bool swap, bool rounded)
    {
        var body = new StepBody();
        int mirrored = rounded ? MirroredAngle(body, "4.,3.,0.5,0.25,$,$") : MirroredAngle(body);
        int sweep = Sweep(body, mirrored);
        int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-3, 0)},$)");
        int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,'Post',#{placement},2.,2.)");
        int box = Sweep(body, rectangle);
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{(swap ? box : sweep)},#{(swap ? sweep : box)})");
        var model = GeometryItemFile.Open("IFC4", body, "CSG", union);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        Assert.Empty(model.RepresentationImportWarnings);
        GeometryItemFile.AssertBox(mesh, new(9, -72.4, 4), new(21, 28, 7));
        Assert.Equal(21.75 + (rounded ? RootVolume : 0), GeometryItemFile.SignedVolume(mesh), 8);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Import_DisjointUnionKeepsAngleAndBoxInTheirOwnFrames(bool swap)
    {
        var body = new StepBody();
        int direction = body.Direction(0, 0, 1);
        int parentPosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(6400000, 0)},$)");
        int parent = body.Add($"IFCLSHAPEPROFILEDEF(.AREA.,'Angle',#{parentPosition},4.,3.,0.5,0.25,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,'Mirror',#{parent},*,$)");
        int angle = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#6,#{direction},3.)");
        int boxPosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(0, 6)},$)");
        int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,'Box',#{boxPosition},0.0001,2.)");
        int box = body.Add($"IFCEXTRUDEDAREASOLID(#{rectangle},#6,#{direction},3.)");
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{(swap ? box : angle)},#{(swap ? angle : box)})");
        var model = GeometryItemFile.Open("IFC4", body, "CSG", union);

        Assert.Empty(model.RepresentationImportWarnings);
        Assert.Empty(model.BooleanImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        GeometryItemFile.AssertClosed(mesh);
        GeometryItemFile.AssertBox(mesh, new(-6400001.5, -2, 0), new(0.00005, 7, 3), 1e-6);
        double angleArea = .5 * (3 + 4 - .5) + .25 * .25 * (1 - 16 * Math.Sin(Math.PI / 64));
        double angleVolume = ComponentVolume(mesh, p => p.X < -1);
        Assert.True(Math.Abs(angleVolume - 3 * angleArea) < 1e-5, $"Angle volume {angleVolume}, expected {3 * angleArea}");
        Assert.Equal(0.0006, ComponentVolume(mesh, p => p.X > -1), 9);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Import_RejectsRoundedAngleRadiusBeyondTheShortLeg(bool composite)
    {
        var body = new StepBody();
        int mirrored = MirroredAngle(body, "10000000.,0.06,0.045,0.01500001,$,$");
        int profile = composite ? Composite(body, mirrored) : mirrored;
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", Sweep(body, profile));

        Assert.Null(GeometryItemFile.Mesh(model));
        Assert.NotEmpty(model.RepresentationImportWarnings);
    }

    [Theory]
    [InlineData(false, 0.015, 37)]
    [InlineData(true, 0.015, 37)]
    [InlineData(false, 0.0101, 38)]
    [InlineData(true, 0.0101, 38)]
    public void Import_RoundedAngleKeepsShortLegRunUnlessTangent(bool composite, double radius, int ringCount)
    {
        var body = new StepBody();
        int direction = body.Direction(0, 0, 1);
        int parentPosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(0, 0)},$)");
        int parent = body.Add($"IFCLSHAPEPROFILEDEF(.AREA.,'Angle',#{parentPosition},10000000.,0.06,0.045,{StepBody.Real(radius)},$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,'Mirror',#{parent},*,$)");
        int profile = mirrored;
        if (composite)
        {
            int rectanglePosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-10, 0)},$)");
            int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,'Post',#{rectanglePosition},2.,2.)");
            profile = body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{rectangle},#{mirrored}),$)");
        }
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#6,#{direction},3.)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", sweep);

        Check(model);
        using var reader = new StringReader(model.ToStepString());
        Check(IfcModel.Open(reader));

        void Check(IfcModel result)
        {
            Assert.Empty(result.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(result));
            Assert.Equal(2 * ringCount + (composite ? 8 : 0), mesh.Vertices.Count);
            const double insideY = -5000000 + .045;
            Assert.Contains(mesh.Vertices, p => (p - new IfcVector3(-.03, insideY, 0)).Length < 1e-9);
            Assert.Contains(mesh.Vertices, p => (p - new IfcVector3(.03 - .045 - radius, insideY, 0)).Length < 1e-9);
            GeometryItemFile.AssertClosed(mesh);
        }
    }

    [Fact]
    public void Import_TouchingMirroredAngleRejectsWholeComposite()
    {
        var body = new StepBody();
        int mirrored = MirroredAngle(body);
        int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-100, 10)},$)");
        int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,'Overlap',#{placement},2.,2.)");
        int composite = body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{rectangle},#{mirrored}),$)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", Sweep(body, composite));
        Assert.Null(GeometryItemFile.Mesh(model));
        Assert.NotEmpty(model.RepresentationImportWarnings);
    }

    [Fact]
    public void Import_CollapsedDirectMirroredAngleReportsTheSweep()
    {
        var body = new StepBody();
        int mirrored = MirroredAngle(body);
        int direction = body.Direction(0, 0, 1);
        int frame = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(1152921504606846976, 30, 4)},#{direction},#{body.Direction(0, 1, 0)})");
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#{frame},#{direction},3.)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", sweep);
        Assert.Null(GeometryItemFile.Mesh(model));
        Assert.Contains(model.SkippedRepresentationItems, skipped => skipped.ItemId == sweep &&
            skipped.Reason.Contains("mirrored angle extrusion collapsed", StringComparison.Ordinal));
    }

    private static double ComponentVolume(IfcMesh mesh, Func<IfcVector3, bool> include)
    {
        var triangles = new List<(IfcVector3 A, IfcVector3 B, IfcVector3 C)>();
        for (int i = 0; i + 2 < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]];
            var b = mesh.Vertices[mesh.Indices[i + 1]];
            var c = mesh.Vertices[mesh.Indices[i + 2]];
            if (include((a + b + c) * (1.0 / 3.0))) triangles.Add((a, b, c));
        }
        Assert.NotEmpty(triangles);
        var origin = triangles[0].A;
        double sum = 0;
        foreach (var (a, b, c) in triangles)
            sum += IfcVector3.Dot(a - origin, IfcVector3.Cross(b - origin, c - origin));
        return Math.Abs(sum) / 6.0;
    }

    private static double RootVolume => 3 * .25 * .25 * (1 - 16 * Math.Sin(Math.PI / 64));

    private static int MirroredAngle(StepBody body, string dimensions = "4.,3.,0.5,$,$,$", string operation = "*")
    {
        int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(100, 10)},#{body.Add("IFCDIRECTION((0.8,0.6))")})");
        int parent = body.Add($"IFCLSHAPEPROFILEDEF(.AREA.,'Angle',#{placement},{dimensions})");
        return body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,'Mirror',#{parent},{operation},$)");
    }

    private static int Composite(StepBody body, int mirrored)
    {
        int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-3, 0)},$)");
        int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,'Post',#{placement},2.,2.)");
        return body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{rectangle},#{mirrored}),$)");
    }

    private static int Sweep(StepBody body, int profile)
    {
        int direction = body.Direction(0, 0, 1);
        int frame = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(20, 30, 4)},#{direction},#{body.Direction(0, 1, 0)})");
        return body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{frame},#{direction},3.)");
    }
}
