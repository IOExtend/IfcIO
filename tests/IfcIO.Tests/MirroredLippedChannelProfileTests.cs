using IfcIO.Geometry;
using Xunit;

namespace IfcIO.Tests;

public class MirroredLippedChannelProfileTests
{
    [Theory]
    [InlineData("IFC4", false)]
    [InlineData("IFC4", true)]
    [InlineData("IFC4X3_ADD2", false)]
    [InlineData("IFC4X3_ADD2", true)]
    public void Import_MirrorsSharpLippedChannelAfterItsParentPlacement(string schema, bool composite)
    {
        var body = new StepBody();
        int mirrored = MirroredLippedChannel(body);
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

    [Theory]
    [InlineData("IFC4", false, 0)]
    [InlineData("IFC4", true, 0)]
    [InlineData("IFC4X3_ADD2", false, 0)]
    [InlineData("IFC4X3_ADD2", true, 0)]
    [InlineData("IFC4", false, 0.25)]
    [InlineData("IFC4", true, 0.25)]
    [InlineData("IFC4X3_ADD2", false, 0.25)]
    [InlineData("IFC4X3_ADD2", true, 0.25)]
    [InlineData("IFC4", false, 1)]
    [InlineData("IFC4X3_ADD2", true, 1)]
    public void Import_MirrorsRoundedLippedChannelAfterParentPlacement(string schema, bool composite, double radius)
    {
        var body = new StepBody();
        int mirrored = MirroredLippedChannel(body, radius switch
        {
            0 => "8.,6.,0.5,1.5,0.",
            1 => "8.,6.,0.5,1.5,1.",
            _ => "8.,6.,0.5,1.5,0.25",
        });
        int profile = composite ? Composite(body, mirrored) : mirrored;
        var model = GeometryItemFile.Open(schema, body, "SweptSolid", Sweep(body, profile));
        Check(model);
        if (schema == "IFC4")
            Check(IfcModel.Open(new StringReader(model.ToStepString())));

        void Check(IfcModel imported)
        {
            Assert.Empty(imported.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(imported));
            int corners = radius switch { 0 => 140, 1 => 264, _ => 268 };
            Assert.Equal(2 * corners + (composite ? 8 : 0), mesh.Vertices.Count);
            Assert.Equal(4 * corners - 4 + (composite ? 12 : 0), mesh.TriangleCount);
            double outer = radius + .5;
            double area = 10.5 - 4 * (outer * outer - radius * radius) * (1 - 16 * Math.Sin(Math.PI / 64));
            Assert.Equal(3 * (area + (composite ? 4 : 0)), GeometryItemFile.SignedVolume(mesh), 7);
            GeometryItemFile.AssertClosed(mesh);
            // A tangent on the negative-X web at the upper-left bend centre,
            // applying the parent's rotation, then mirror, then the sweep frame.
            var point = new IfcVector3(10 - .6 * -3 - .8 * (4 - outer), -70 - .8 * -3 + .6 * (4 - outer), 4);
            Assert.Contains(mesh.Vertices, p => (p - point).Length < 1e-9);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Import_MirrorsDecimalMaximumRadiusLippedChannel(bool composite)
    {
        var body = new StepBody();
        int mirrored = MirroredLippedChannel(body, "0.1,0.05,0.0015,0.018,0.0165");
        int profile = composite ? Composite(body, mirrored) : mirrored;
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", Sweep(body, profile));
        Assert.Empty(model.RepresentationImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        const int corners = 264;
        Assert.Equal(2 * corners + (composite ? 8 : 0), mesh.Vertices.Count);
        Assert.Equal(4 * corners - 4 + (composite ? 12 : 0), mesh.TriangleCount);
        const double inner = 0.0165, outer = 0.018;
        double area = 0.000345 - 4 * (outer * outer - inner * inner) * (1 - 16 * Math.Sin(Math.PI / 64));
        Assert.Equal(3 * (area + (composite ? 4 : 0)), GeometryItemFile.SignedVolume(mesh), 9);
        GeometryItemFile.AssertClosed(mesh);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Import_MirrorsFullRadiusLippedChannelWithCoincidentBendTangents(bool composite)
    {
        var body = new StepBody();
        int mirrored = MirroredLippedChannel(body, "8.,6.,0.5,3.,2.5");
        int profile = composite ? Composite(body, mirrored) : mirrored;
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", Sweep(body, profile));
        Assert.Empty(model.RepresentationImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        const int corners = 260;
        Assert.Equal(2 * corners + (composite ? 8 : 0), mesh.Vertices.Count);
        Assert.Equal(4 * corners - 4 + (composite ? 12 : 0), mesh.TriangleCount);
        const double inner = 2.5, outer = 3;
        double area = 12 - 4 * (outer * outer - inner * inner) * (1 - 16 * Math.Sin(Math.PI / 64));
        Assert.Equal(3 * (area + (composite ? 4 : 0)), GeometryItemFile.SignedVolume(mesh), 7);
        GeometryItemFile.AssertClosed(mesh);
    }

    [Theory]
    [InlineData(false, "8.,6.,0.5,1.5,0.")]
    [InlineData(true, "8.,6.,0.5,1.5,0.25")]
    public void Import_MappedRoundedChannelRejectsCollapsedPlacement(bool composite, string dimensions)
    {
        foreach (bool collapsed in new[] { false, true })
        {
            var body = new StepBody();
            int mirrored = MirroredLippedChannel(body, dimensions);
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
                Assert.Empty(model.RepresentationImportWarnings);
                GeometryItemFile.AssertClosed(mesh);
            }
        }
    }

    private static void AssertGeometry(IfcModel model, bool composite)
    {
        Assert.Empty(model.RepresentationImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        GeometryItemFile.AssertBox(mesh, new(5, -74.8, 4), composite ? new(21, 28, 7) : new(15, -65.2, 7));
        Assert.Equal(composite ? 43.5 : 31.5, GeometryItemFile.SignedVolume(mesh), 8);
        Assert.Equal(composite ? 32 : 24, mesh.Vertices.Count);
        Assert.Equal(composite ? 56 : 44, mesh.TriangleCount);
        GeometryItemFile.AssertClosed(mesh);
        // Independent corner formula: rotate around the bounding centre, translate,
        // reflect across Y, then rotate the sweep by 90 degrees and translate again.
        foreach (var (x, y) in new (double, double)[] { (-3, -4), (3, -4), (3, -2.5), (2.5, -2.5),
            (2.5, -3.5), (-2.5, -3.5), (-2.5, 3.5), (2.5, 3.5),
            (2.5, 2.5), (3, 2.5), (3, 4), (-3, 4) })
        {
            var bottom = new IfcVector3(10 - .6 * x - .8 * y, -70 - .8 * x + .6 * y, 4);
            Assert.Contains(mesh.Vertices, p => (p - bottom).Length < 1e-9);
            Assert.Contains(mesh.Vertices, p => (p - bottom - new IfcVector3(0, 0, 3)).Length < 1e-9);
        }
    }

    [Fact]
    public void Import_OmittedPositionUsesBoundingCentre()
    {
        var body = new StepBody();
        int parent = body.Add("IFCCSHAPEPROFILEDEF(.AREA.,$,$,8.,6.,0.5,1.5,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int direction = body.Direction(0, 0, 1);
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#6,#{direction},3.)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", sweep);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        GeometryItemFile.AssertBox(mesh, new(-3, -4, 0), new(3, 4, 3));
        Assert.Equal(31.5, GeometryItemFile.SignedVolume(mesh), 9);
        Assert.Empty(model.RepresentationImportWarnings);
        GeometryItemFile.AssertClosed(mesh);
    }

    [Theory]
    [InlineData("IFC4", "8.,6.,0.5,1.5,-0.1", "*")]
    [InlineData("IFC4", "8.,6.,0.5,1.5,1.01", "*")]
    [InlineData("IFC4X3_ADD2", "8.,6.,0.5,1.5,1e-14", "*")]
    [InlineData("IFC4", "8.,6.,0.5,1.5,*", "*")]
    [InlineData("IFC4", "8.,6.,3.,3.5,$", "*")]
    [InlineData("IFC4", "8.,6.,0.,1.5,$", "*")]
    [InlineData("IFC4", "8.,6.,0.5,4.,$", "*")]
    [InlineData("IFC4", "8.,6.,0.5,0.5,$", "*")]
    [InlineData("IFC4", "8.,$,0.5,1.5,$", "*")]
    [InlineData("IFC4", "8.,6.,0.5,1.5", "*")]
    [InlineData("IFC4", "8.,6.,0.5,1.5,$,$", "*")]
    [InlineData("IFC4", "8.,6.,0.5,1.5,$", "$")]
    [InlineData("IFC2X3", "8.,6.,0.5,1.5,$", "*")]
    public void Import_RejectsUnsupportedOrInvalidMirroredLippedChannels(string schema, string dimensions, string operation)
    {
        foreach (bool composite in new[] { false, true })
        {
            var body = new StepBody();
            int mirrored = MirroredLippedChannel(body, dimensions, operation);
            var model = GeometryItemFile.Open(schema, body, "SweptSolid", Sweep(body, composite ? Composite(body, mirrored) : mirrored));
            Assert.Null(GeometryItemFile.Mesh(model));
            Assert.NotEmpty(model.RepresentationImportWarnings);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Import_RejectsNonAreaLippedSection(bool parentIsCurve)
    {
        foreach (bool composite in new[] { false, true })
        {
            var body = new StepBody();
            string parentType = parentIsCurve ? ".CURVE." : ".AREA.";
            string mirrorType = parentIsCurve ? ".AREA." : ".CURVE.";
            int parent = body.Add($"IFCCSHAPEPROFILEDEF({parentType},$,$,8.,6.,0.5,1.5,$)");
            int mirror = body.Add($"IFCMIRROREDPROFILEDEF({mirrorType},$,#{parent},*,$)");
            var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", Sweep(body, composite ? Composite(body, mirror) : mirror));
            Assert.Null(GeometryItemFile.Mesh(model));
            Assert.NotEmpty(model.RepresentationImportWarnings);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Import_RejectsInvalidLippedChannelParentPlacement(bool threeDimensional)
    {
        foreach (bool composite in new[] { false, true })
        {
            var body = new StepBody();
            int placement = threeDimensional ? 6 :
                body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(100, 10)},#{body.Add("IFCDIRECTION((0.,0.))")})");
            int parent = body.Add($"IFCCSHAPEPROFILEDEF(.AREA.,$,#{placement},8.,6.,0.5,1.5,$)");
            int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
            var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", Sweep(body, composite ? Composite(body, mirrored) : mirrored));
            Assert.Null(GeometryItemFile.Mesh(model));
            Assert.NotEmpty(model.RepresentationImportWarnings);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Import_MappedLippedChannelRetainsGeometryAndRejectsCollapsedPlacement(bool composite)
    {
        foreach (bool collapsed in new[] { false, true })
        {
            var body = new StepBody();
            int mirrored = MirroredLippedChannel(body);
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
                GeometryItemFile.AssertBox(mesh, new(105, -74.8, 4), composite ? new(121, 28, 7) : new(115, -65.2, 7));
                Assert.Equal(composite ? 43.5 : 31.5, GeometryItemFile.SignedVolume(mesh), 8);
                GeometryItemFile.AssertClosed(mesh);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Import_MirroredLippedChannelSurvivesBooleanUnionInEitherOperand(bool swap)
    {
        var body = new StepBody();
        int mirrored = MirroredLippedChannel(body);
        int sweep = Sweep(body, mirrored);
        int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-3, 0)},$)");
        int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,'Post',#{placement},2.,2.)");
        int box = Sweep(body, rectangle);
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{(swap ? box : sweep)},#{(swap ? sweep : box)})");
        var model = GeometryItemFile.Open("IFC4", body, "CSG", union);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        Assert.Empty(model.RepresentationImportWarnings);
        GeometryItemFile.AssertBox(mesh, new(5, -74.8, 4), new(21, 28, 7));
        Assert.Equal(43.5, GeometryItemFile.SignedVolume(mesh), 8);
    }

    [Fact]
    public void Import_TouchingMirroredLippedChannelRejectsWholeComposite()
    {
        var body = new StepBody();
        int mirrored = MirroredLippedChannel(body);
        int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-100, 10)},$)");
        int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,'Overlap',#{placement},2.,2.)");
        int composite = body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{rectangle},#{mirrored}),$)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", Sweep(body, composite));
        Assert.Null(GeometryItemFile.Mesh(model));
        Assert.NotEmpty(model.RepresentationImportWarnings);
    }

    [Fact]
    public void Import_CollapsedDirectMirroredLippedChannelReportsTheSweep()
    {
        var body = new StepBody();
        int mirrored = MirroredLippedChannel(body);
        int direction = body.Direction(0, 0, 1);
        int frame = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(1152921504606846976, 30, 4)},#{direction},#{body.Direction(0, 1, 0)})");
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#{frame},#{direction},3.)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", sweep);
        Assert.Null(GeometryItemFile.Mesh(model));
        Assert.Contains(model.SkippedRepresentationItems, skipped => skipped.ItemId == sweep &&
            skipped.Reason.Contains("mirrored C-section extrusion collapsed", StringComparison.Ordinal));
    }

    private static int MirroredLippedChannel(StepBody body, string dimensions = "8.,6.,0.5,1.5,$", string operation = "*")
    {
        int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(100, 10)},#{body.Add("IFCDIRECTION((0.8,0.6))")})");
        int parent = body.Add($"IFCCSHAPEPROFILEDEF(.AREA.,'LippedChannel',#{placement},{dimensions})");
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
