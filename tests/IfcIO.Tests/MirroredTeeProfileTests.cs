using IfcIO.Geometry;
using Xunit;

namespace IfcIO.Tests;

public class MirroredTeeProfileTests
{
    [Theory]
    [InlineData("IFC4", false)]
    [InlineData("IFC4", true)]
    [InlineData("IFC4X3_ADD2", false)]
    [InlineData("IFC4X3_ADD2", true)]
    public void Import_MirrorsSharpTeeAfterItsParentPlacement(string schema, bool composite)
    {
        var body = new StepBody();
        int mirrored = MirroredTee(body);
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
        GeometryItemFile.AssertBox(mesh, new(7.5, -71.4, 4), composite ? new(21, 28, 7) : new(11.75, -67.6, 7));
        Assert.Equal(composite ? 21.75 : 9.75, GeometryItemFile.SignedVolume(mesh), 8);
        Assert.Equal(composite ? 24 : 16, mesh.Vertices.Count);
        Assert.Equal(composite ? 40 : 28, mesh.TriangleCount);
        GeometryItemFile.AssertClosed(mesh);
        // Independent corner formula: rotate around the bounding centre, translate,
        // reflect across Y, then rotate the sweep by 90 degrees and translate again.
        foreach (var (x, y) in new (double, double)[] { (-.25, -2), (.25, -2), (.25, 1.5), (1.5, 1.5), (1.5, 2), (-1.5, 2), (-1.5, 1.5), (-.25, 1.5) })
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
        int parent = body.Add("IFCTSHAPEPROFILEDEF(.AREA.,$,$,4.,3.,0.5,0.5,0.,0.,0.,0.,0.)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int direction = body.Direction(0, 0, 1);
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#6,#{direction},3.)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", sweep);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        GeometryItemFile.AssertBox(mesh, new(-1.5, -2, 0), new(1.5, 2, 3));
        Assert.Equal(9.75, GeometryItemFile.SignedVolume(mesh), 9);
        Assert.Empty(model.RepresentationImportWarnings);
        GeometryItemFile.AssertClosed(mesh);
    }

    [Theory]
    [InlineData("IFC4", "4.,3.,0.5,0.5,0.25,$,$,$,$", "*")]
    [InlineData("IFC4", "4.,3.,0.5,0.5,$,0.1,$,$,$", "*")]
    [InlineData("IFC4", "4.,3.,0.5,0.5,$,$,0.1,$,$", "*")]
    [InlineData("IFC4", "4.,3.,0.5,0.5,$,$,$,0.1,$", "*")]
    [InlineData("IFC4", "4.,3.,0.5,0.5,$,$,$,$,0.1", "*")]
    [InlineData("IFC4", "4.,3.,3.,0.5,$,$,$,$,$", "*")]
    [InlineData("IFC4", "4.,3.,0.,0.5,$,$,$,$,$", "*")]
    [InlineData("IFC4", "4.,3.,0.5,4.,$,$,$,$,$", "*")]
    [InlineData("IFC4", "4.,3.,0.5,0.,$,$,$,$,$", "*")]
    [InlineData("IFC4", "4.,$,0.5,0.5,$,$,$,$,$", "*")]
    [InlineData("IFC4", "4.,3.,0.5,0.5,$,$,$,$,$,$", "*")]
    [InlineData("IFC4", "4.,3.,0.5,0.5,$,$,$,$,$", "$")]
    [InlineData("IFC2X3", "4.,3.,0.5,0.5,$,$,$,$,$,$", "*")]
    public void Import_RejectsUnsupportedOrInvalidMirroredTees(string schema, string dimensions, string operation)
    {
        foreach (bool composite in new[] { false, true })
        {
            var body = new StepBody();
            int mirrored = MirroredTee(body, dimensions, operation);
            var model = GeometryItemFile.Open(schema, body, "SweptSolid", Sweep(body, composite ? Composite(body, mirrored) : mirrored));
            Assert.Null(GeometryItemFile.Mesh(model));
            Assert.NotEmpty(model.RepresentationImportWarnings);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Import_RejectsInvalidTeeParentPlacement(bool threeDimensional)
    {
        foreach (bool composite in new[] { false, true })
        {
            var body = new StepBody();
            int placement = threeDimensional ? 6 :
                body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(100, 10)},#{body.Add("IFCDIRECTION((0.,0.))")})");
            int parent = body.Add($"IFCTSHAPEPROFILEDEF(.AREA.,$,#{placement},4.,3.,0.5,0.5,$,$,$,$,$)");
            int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
            var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", Sweep(body, composite ? Composite(body, mirrored) : mirrored));
            Assert.Null(GeometryItemFile.Mesh(model));
            Assert.NotEmpty(model.RepresentationImportWarnings);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Import_MappedTeeRetainsGeometryAndRejectsCollapsedPlacement(bool composite)
    {
        foreach (bool collapsed in new[] { false, true })
        {
            var body = new StepBody();
            int mirrored = MirroredTee(body);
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
                GeometryItemFile.AssertBox(mesh, new(107.5, -71.4, 4), composite ? new(121, 28, 7) : new(111.75, -67.6, 7));
                Assert.Equal(composite ? 21.75 : 9.75, GeometryItemFile.SignedVolume(mesh), 8);
                GeometryItemFile.AssertClosed(mesh);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Import_MirroredTeeSurvivesBooleanUnionInEitherOperand(bool swap)
    {
        var body = new StepBody();
        int mirrored = MirroredTee(body);
        int sweep = Sweep(body, mirrored);
        int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-3, 0)},$)");
        int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,'Post',#{placement},2.,2.)");
        int box = Sweep(body, rectangle);
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{(swap ? box : sweep)},#{(swap ? sweep : box)})");
        var model = GeometryItemFile.Open("IFC4", body, "CSG", union);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        Assert.Empty(model.RepresentationImportWarnings);
        GeometryItemFile.AssertBox(mesh, new(7.5, -71.4, 4), new(21, 28, 7));
        Assert.Equal(21.75, GeometryItemFile.SignedVolume(mesh), 8);
    }

    [Fact]
    public void Import_TouchingMirroredTeeRejectsWholeComposite()
    {
        var body = new StepBody();
        int mirrored = MirroredTee(body);
        int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-100, 10)},$)");
        int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,'Overlap',#{placement},2.,2.)");
        int composite = body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{rectangle},#{mirrored}),$)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", Sweep(body, composite));
        Assert.Null(GeometryItemFile.Mesh(model));
        Assert.NotEmpty(model.RepresentationImportWarnings);
    }

    [Fact]
    public void Import_CollapsedDirectMirroredTeeReportsTheSweep()
    {
        var body = new StepBody();
        int mirrored = MirroredTee(body);
        int direction = body.Direction(0, 0, 1);
        int frame = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(1152921504606846976, 30, 4)},#{direction},#{body.Direction(0, 1, 0)})");
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#{frame},#{direction},3.)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", sweep);
        Assert.Null(GeometryItemFile.Mesh(model));
        Assert.Contains(model.SkippedRepresentationItems, skipped => skipped.ItemId == sweep &&
            skipped.Reason.Contains("mirrored T-section extrusion collapsed", StringComparison.Ordinal));
    }

    private static int MirroredTee(StepBody body, string dimensions = "4.,3.,0.5,0.5,$,$,$,$,$", string operation = "*")
    {
        int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(100, 10)},#{body.Add("IFCDIRECTION((0.8,0.6))")})");
        int parent = body.Add($"IFCTSHAPEPROFILEDEF(.AREA.,'Tee',#{placement},{dimensions})");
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
