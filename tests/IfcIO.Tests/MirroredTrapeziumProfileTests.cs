using IfcIO.Geometry;
using Xunit;

namespace IfcIO.Tests;

public class MirroredTrapeziumProfileTests
{
    [Theory]
    [InlineData("IFC4", false)]
    [InlineData("IFC4", true)]
    [InlineData("IFC4X3_ADD2", false)]
    [InlineData("IFC4X3_ADD2", true)]
    public void Import_ReflectsPlacedTrapeziumBeforeSweepRotation(string schema, bool composite)
    {
        var model = Read(schema, composite);
        Check(model);
        if (schema == "IFC4") Check(IfcModel.Open(new StringReader(model.ToStepString())));

        void Check(IfcModel imported)
        {
            Assert.Empty(imported.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(imported));
            GeometryItemFile.AssertClosed(mesh);
            Assert.Equal(composite ? 16 : 8, mesh.Vertices.Count);
            Assert.Equal(composite ? 60 : 48, GeometryItemFile.SignedVolume(mesh), 8);
            // Parent rotation and offset, negation of placed X, then a quarter turn about Z.
            foreach (var (x, y) in new (double, double)[] { (-3, -2), (3, -2), (.5, 2), (-1.5, 2) })
            {
                foreach (double z in new[] { 4.0, 7.0 })
                {
                    var expected = new IfcVector3(8 - .6 * x - .8 * y, 12 - .8 * x + .6 * y, z);
                    Assert.Contains(mesh.Vertices, point => (point - expected).Length < 1e-9);
                }
            }
        }
    }

    [Theory]
    [InlineData("IFC2X3", "6.,2.,4.,1.5", "*")]
    [InlineData("IFC4", "6.,2.,4.,1.5", "$")]
    [InlineData("IFC4", "6.,2.,4.,$", "*")]
    [InlineData("IFC4", "6.,0.,4.,1.", "*")]
    [InlineData("IFC4X3_ADD2", "6.,2.,-4.,1.", "*")]
    [InlineData("IFC4X3_ADD2", "6.,2.,4.,1.,2.", "*")]
    public void Import_InvalidChildRejectsEntireComposite(string schema, string dimensions, string operation)
    {
        var model = Read(schema, true, dimensions, operation);
        Assert.Null(GeometryItemFile.Mesh(model));
        Assert.NotEmpty(model.RepresentationImportWarnings);
    }

    [Theory]
    [InlineData("IFC4", false, "6.,2.,4.,\\N\\1.5\\F\\", "*")]
    [InlineData("IFC4", true, "6.,2.,4.,\\N\\1.5\\F\\", "*")]
    [InlineData("IFC4X3_ADD2", false, "\\N\\6.\\F\\,2.,\\N\\4.\\F\\,1.5", "*")]
    [InlineData("IFC4", false, "6.,2.,4.,1.5", "\\N\\*\\F\\")]
    [InlineData("IFC4", true, "6.,2.,4.,1.5", "\\N\\*\\F\\")]
    public void Import_IgnoresPrintSeparatorsAroundStepTokens(string schema, bool composite, string dimensions, string operation)
    {
        var expected = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(Read(schema, composite)));
        var model = Read(schema, composite, dimensions, operation);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        Assert.Empty(model.RepresentationImportWarnings);
        GeometryItemFile.AssertClosed(mesh);
        Assert.Equal(expected.Vertices.Count, mesh.Vertices.Count);
        Assert.Equal(GeometryItemFile.SignedVolume(expected), GeometryItemFile.SignedVolume(mesh), 8);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Import_NearParallelSweepUsesStoredRatioProjection(bool composite)
    {
        // As stored, (1.00000000000000001, 1, 0) has a tiny nonzero projection off (1, 1, 0),
        // so the section orientation is the same as with the reference (1, -1, 0).
        var expected = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(Read("IFC4", composite,
            sweepAxis: "IFCDIRECTION((1.,1.,0.))", sweepReference: "IFCDIRECTION((1.,-1.,0.))")));
        var model = Read("IFC4", composite,
            sweepAxis: "IFCDIRECTION((1.,1.,0.))", sweepReference: "IFCDIRECTION((1.00000000000000001,1.,0.))");
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        Assert.Empty(model.RepresentationImportWarnings);
        Assert.Equal(expected.Vertices.Count, mesh.Vertices.Count);
        foreach (var point in expected.Vertices)
            Assert.Contains(mesh.Vertices, other => (other - point).Length < 1e-9);
    }

    [Fact]
    public void Import_ExactlyParallelStoredRatiosRejectSweep()
    {
        // (0.1, 0.3, 0) and (1, 3, 0) are parallel as written, although their binary64 cross product is nonzero.
        var model = Read("IFC4", false,
            sweepAxis: "IFCDIRECTION((0.1,0.3,0.))", sweepReference: "IFCDIRECTION((1.,3.,0.))");
        Assert.Null(GeometryItemFile.Mesh(model));
        Assert.NotEmpty(model.RepresentationImportWarnings);
    }

    [Theory]
    [InlineData("IFC4", false)]
    [InlineData("IFC4", true)]
    [InlineData("IFC4X3_ADD2", false)]
    public void Import_CarriesPlacementResidualIntoComposedSection(string schema, bool composite)
    {
        var model = ReadLargeOffset(schema, composite);
        Assert.Empty(model.RepresentationImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        // A composite's rectangle lies near the large product origin, so only the trapezium's vertices are tested.
        var xs = mesh.Vertices.Select(v => v.X).Where(x => Math.Abs(x) < 100).ToList();
        Assert.Equal(-2.75, xs.Min(), 9);
        Assert.Equal(3.25, xs.Max(), 9);
    }

    private static IfcModel Read(string schema, bool composite, string dimensions = "6.,2.,4.,1.5", string operation = "*",
        string sweepAxis = "IFCDIRECTION((0.,0.,1.))", string sweepReference = "IFCDIRECTION((0.,1.,0.))")
    {
        var body = new StepBody();
        int axis = body.Add("IFCDIRECTION((0.8,0.6))");
        int position = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(8, 2)},#{axis})");
        int parent = body.Add($"IFCTRAPEZIUMPROFILEDEF(.AREA.,$,#{position},{dimensions})");
        int profile = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},{operation},$)");
        if (composite)
        {
            int origin = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(0, 0)},$)");
            int other = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{origin},2.,2.)");
            profile = body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{other},#{profile}),$)");
        }
        int z = body.Direction(0, 0, 1);
        int frame = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(10, 20, 4)},#{body.Add(sweepAxis)},#{body.Add(sweepReference)})");
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{frame},#{z},3.)");
        return GeometryItemFile.Open(schema, body, "SweptSolid", sweep);
    }

    // A 2^53 ancestor translation with a 0.25 child offset. The 0.25 survives only if the
    // placement residual is carried into the composed frame.
    private static IfcModel ReadLargeOffset(string schema, bool composite)
    {
        const double ancestorOffset = 9007199254740992; // 2^53
        var body = new StepBody();
        int position = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(ancestorOffset, 0)},$)");
        int parent = body.Add($"IFCTRAPEZIUMPROFILEDEF(.AREA.,$,#{position},6.,2.,4.,1.5)");
        int profile = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        if (composite)
        {
            int origin = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-10, 0)},$)");
            int other = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{origin},2.,2.)");
            profile = body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{other},#{profile}),$)");
        }
        int sweepFrame = body.Axis(IfcVector3.Zero, IfcVector3.UnitZ);
        int extrudeDirection = body.Direction(0, 0, 1);
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{sweepFrame},#{extrudeDirection},3.)");
        int ancestorAxis = body.Axis(new IfcVector3(ancestorOffset, 0, 0), IfcVector3.UnitZ);
        int ancestor = body.Add($"IFCLOCALPLACEMENT($,#{ancestorAxis})");
        int childAxis = body.Axis(new IfcVector3(0.25, 0, 0), IfcVector3.UnitZ);
        int placement = body.Add($"IFCLOCALPLACEMENT(#{ancestor},#{childAxis})");
        return GeometryItemFile.OpenWithPlacementChain(schema, body, "SweptSolid", placement, sweep);
    }
}
