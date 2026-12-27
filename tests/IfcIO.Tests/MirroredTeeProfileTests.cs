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

    [Theory]
    [InlineData("IFC4", false, 4, 3, .25, 72)]
    [InlineData("IFC4", true, 4, 3, 1.25, 70)]
    [InlineData("IFC4X3_ADD2", false, 1.5, 4, 1, 70)]
    [InlineData("IFC4X3_ADD2", true, 1.5, 2.5, 1, 68)]
    public void Import_RoundedTeeRetainsBothFillets(string schema, bool composite, double depth, double width,
        double radius, int ringCount)
    {
        var body = new StepBody();
        int mirrored = MirroredTee(body, $"{StepBody.Real(depth)},{StepBody.Real(width)},0.5,0.5,{StepBody.Real(radius)},$,$,$,$");
        var model = GeometryItemFile.Open(schema, body, "SweptSolid", Sweep(body, composite ? Composite(body, mirrored) : mirrored));
        Check(model);
        if (schema == "IFC4")
        {
            using var reader = new StringReader(model.ToStepString());
            Check(IfcModel.Open(reader));
        }

        void Check(IfcModel result)
        {
            Assert.Empty(result.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(result));
            Assert.Equal(2 * ringCount + (composite ? 8 : 0), mesh.Vertices.Count);
            double area = width * .5 + .5 * (depth - .5) + 2 * radius * radius * (1 - 16 * Math.Sin(Math.PI / 64));
            Assert.Equal(3 * area + (composite ? 12 : 0), GeometryItemFile.SignedVolume(mesh), 8);
            GeometryItemFile.AssertClosed(mesh);
            // At each root the two tangent points and the intermediate arc lie in local coordinates.
            foreach (double sign in new[] { -1.0, 1.0 })
            {
                double x = sign * (.25 + radius * (1 - Math.Sqrt(.5)));
                double y = depth * .5 - .5 - radius * (1 - Math.Sqrt(.5));
                var expected = new IfcVector3(10 - .6 * x - .8 * y, -70 - .8 * x + .6 * y, 4);
                Assert.Contains(mesh.Vertices, p => (p - expected).Length < 1e-9);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Import_RoundedTeePreservesLocalCornersWhenOffsetsCancel(bool composite)
    {
        var body = new StepBody();
        int parentPosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(4503599627370496, 0)},$)");
        int parent = body.Add($"IFCTSHAPEPROFILEDEF(.AREA.,$,#{parentPosition},4.,3.,0.5,0.5,0.25,$,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int profile = mirrored;
        if (composite)
        {
            int rectPosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-4503599627370496, 10)},$)");
            int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{rectPosition},2.,2.)");
            profile = body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{rectangle},#{mirrored}),$)");
        }
        int axis = body.Direction(0, 0, 1);
        int position = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(4503599627370496, 0, 0)},#{axis},$)");
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{position},#{axis},3.)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", sweep);
        Check(model);
        using var reader = new StringReader(model.ToStepString());
        Check(IfcModel.Open(reader));

        void Check(IfcModel result)
        {
            Assert.Empty(result.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(result));
            GeometryItemFile.AssertBox(mesh, new(-1.5, -2, 0), new(1.5, composite ? 11 : 2, 3));
            Assert.Contains(mesh.Vertices, p => (p - new IfcVector3(.25, -2, 0)).Length < 1e-9);
            Assert.Equal(144 + (composite ? 8 : 0), mesh.Vertices.Count);
            GeometryItemFile.AssertClosed(mesh);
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
    [InlineData("IFC4", "4.,3.,0.5,0.5,1.26,$,$,$,$", "*")]
    [InlineData("IFC4", "4.,3.,0.5,0.5,-0.25,$,$,$,$", "*")]
    [InlineData("IFC4", "4.,3.,0.5,0.5,0.0000000001,$,$,$,$", "*")]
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
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Import_MappedTeeRetainsGeometryAndRejectsCollapsedPlacement(bool composite, bool rounded)
    {
        foreach (bool collapsed in new[] { false, true })
        {
            var body = new StepBody();
            int mirrored = rounded ? MirroredTee(body, "4.,3.,0.5,0.5,0.25,$,$,$,$") : MirroredTee(body);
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
    public void Import_MirroredTeeSurvivesBooleanUnionInEitherOperand(bool swap, bool rounded)
    {
        var body = new StepBody();
        int mirrored = rounded ? MirroredTee(body, "4.,3.,0.5,0.5,0.25,$,$,$,$") : MirroredTee(body);
        int sweep = Sweep(body, mirrored);
        int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-3, 0)},$)");
        int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,'Post',#{placement},2.,2.)");
        int box = Sweep(body, rectangle);
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{(swap ? box : sweep)},#{(swap ? sweep : box)})");
        var model = GeometryItemFile.Open("IFC4", body, "CSG", union);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        Assert.Empty(model.RepresentationImportWarnings);
        GeometryItemFile.AssertBox(mesh, new(7.5, -71.4, 4), new(21, 28, 7));
        Assert.Equal(21.75 + (rounded ? RootVolume : 0), GeometryItemFile.SignedVolume(mesh), 8);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void Import_DisjointUnionPreservesRoundedSectionWhenProductCancelsDatum(bool swap, bool angle, bool shiftSection)
    {
        const double offset = 4503599627370496d;
        var body = new StepBody();
        int parent = body.Add(angle ? "IFCLSHAPEPROFILEDEF(.AREA.,$,$,4.,3.,0.5,0.25,$,$)"
            : "IFCTSHAPEPROFILEDEF(.AREA.,$,$,4.,3.,0.5,0.5,0.25,$,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int direction = body.Direction(0, 0, 1);
        int sectionFrame = body.Axis(new(-offset, shiftSection ? 100 : 0, 0), IfcVector3.UnitZ);
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#{sectionFrame},#{direction},3.)");
        int rectangle = body.Add("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,4.,2.)");
        int boxFrame = body.Axis(new(-offset, shiftSection ? 0 : 100, 0), IfcVector3.UnitZ);
        int box = body.Add($"IFCEXTRUDEDAREASOLID(#{rectangle},#{boxFrame},#{direction},3.)");
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{(swap ? box : sweep)},#{(swap ? sweep : box)})");
        int placement = body.Axis(new(offset, 0, 0), IfcVector3.UnitZ);
        var model = GeometryItemFile.OpenPlaced("IFC4", body, "CSG", placement, union);
        Check(model);
        using var reader = new StringReader(model.ToStepString());
        Check(IfcModel.Open(reader));

        void Check(IfcModel result)
        {
            Assert.Empty(result.RepresentationImportWarnings);
            Assert.Empty(result.BooleanImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(result));
            GeometryItemFile.AssertBox(mesh, new(-2, shiftSection ? -1 : -2, 0), new(2, shiftSection ? 102 : 101, 3));
            GeometryItemFile.AssertClosed(mesh);
            double oneRoot = 3 * .25 * .25 * (1 - 16 * Math.Sin(Math.PI / 64));
            Assert.Equal(9.75 + (angle ? oneRoot : 2 * oneRoot), GeometryItemFile.SignedVolume(mesh, p => (p.Y > 50) == shiftSection), 8);
            Assert.Equal(24, GeometryItemFile.SignedVolume(mesh, p => (p.Y > 50) != shiftSection), 8);
        }
    }

    [Theory]
    [InlineData(60000, 0)]
    [InlineData(70000, 0)]
    [InlineData(70000, -1)]
    public void Import_DisjointUnionDoesNotTessellateFaceSetTwice(int tetrahedra, double sectionX)
    {
        var body = new StepBody();
        int parent = body.Add("IFCTSHAPEPROFILEDEF(.AREA.,$,$,4.,3.,0.5,0.5,0.25,$,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int direction = body.Direction(0, 0, 1);
        int sectionFrame = body.Axis(new(sectionX, 0, 0), IfcVector3.UnitZ);
        int tee = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#{sectionFrame},#{direction},3.)");
        var points = new System.Text.StringBuilder();
        var faces = new System.Text.StringBuilder();
        for (int i = 0; i < tetrahedra; i++)
        {
            if (i != 0) { points.Append(','); faces.Append(','); }
            int x = 10 + 2 * i, a = 4 * i + 1;
            points.Append(System.Globalization.CultureInfo.InvariantCulture, $"({x}.,0.,0.),({x + 1}.,0.,0.),({x}.,1.,0.),({x}.,0.,1.)");
            faces.Append(System.Globalization.CultureInfo.InvariantCulture, $"({a},{a + 2},{a + 1}),({a},{a + 1},{a + 3}),({a},{a + 3},{a + 2}),({a + 1},{a + 2},{a + 3})");
        }
        int coordinates = body.Add($"IFCCARTESIANPOINTLIST3D(({points}))");
        int faceSet = body.Add($"IFCTRIANGULATEDFACESET(#{coordinates},$,.T.,({faces}),$)");
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{tee},#{faceSet})");
        var model = GeometryItemFile.Open("IFC4", body, "CSG", union);

        Assert.Empty(model.RepresentationImportWarnings);
        Assert.Empty(model.BooleanImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        Assert.Equal(tetrahedra * 4 + 144, mesh.Vertices.Count);
        Assert.Equal(tetrahedra * 4 + 284, mesh.TriangleCount);
        GeometryItemFile.AssertBox(mesh, new(sectionX - 1.5, -2, 0), new(9 + 2 * tetrahedra, 2, 3));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Import_DisjointUnionDoesNotTessellateSweptDiskTwice(bool swap)
    {
        const int rings = 11000;
        var body = new StepBody();
        int parent = body.Add("IFCTSHAPEPROFILEDEF(.AREA.,$,$,4.,3.,0.5,0.5,0.25,$,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int direction = body.Direction(0, 0, 1);
        int frame = body.Axis(new(-1, 0, 0), IfcVector3.UnitZ);
        int tee = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#{frame},#{direction},3.)");
        var points = new System.Text.StringBuilder();
        for (int i = 0; i < rings; i++)
        {
            if (i != 0) points.Append(',');
            points.Append(System.Globalization.CultureInfo.InvariantCulture, $"(40.,{i % 2}.,{2 * i}.)");
        }
        int coordinates = body.Add($"IFCCARTESIANPOINTLIST3D(({points}))");
        int directrix = body.Add($"IFCINDEXEDPOLYCURVE(#{coordinates},$,.F.)");
        int disk = body.Add($"IFCSWEPTDISKSOLID(#{directrix},0.25,0.125,$,$)");
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{(swap ? disk : tee)},#{(swap ? tee : disk)})");
        var model = GeometryItemFile.Open("IFC4", body, "CSG", union);

        Assert.Empty(model.RepresentationImportWarnings);
        Assert.Empty(model.BooleanImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        Assert.Equal(rings * 32 + 144, mesh.Vertices.Count);
        Assert.Equal(rings * 64 + 284, mesh.TriangleCount);
        Assert.Equal(40.25, mesh.BoundingBox.Max.X, 9);
        Assert.Equal(9.75 + RootVolume, GeometryItemFile.SignedVolume(mesh, p => p.X < 10), 8);
    }

    [Theory]
    [InlineData(false, false, false, 15000)]
    [InlineData(true, false, false, 15000)]
    [InlineData(true, true, false, 15000)]
    [InlineData(false, false, true, 64)]
    [InlineData(true, false, false, 64)]
    public void Import_DisjointBooleanReusesRevolvedSourceFromBounds(bool revolutionFirst, bool difference,
        bool rotated, int points)
    {
        var body = new StepBody();
        int parent = body.Add("IFCTSHAPEPROFILEDEF(.AREA.,$,$,4.,3.,0.5,0.5,0.25,$,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int direction = body.Direction(0, 0, 1);
        int sectionFrame = body.Axis(new(-1, 0, 0), IfcVector3.UnitZ);
        int tee = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#{sectionFrame},#{direction},3.)");

        var ring = new System.Text.StringBuilder();
        for (int i = 0; i <= points; i++)
        {
            if (i != 0) ring.Append(',');
            double angle = Math.Tau * (i % points) / points;
            ring.Append(System.Globalization.CultureInfo.InvariantCulture, $"({StepBody.Real(3 + Math.Cos(angle))},{StepBody.Real(Math.Sin(angle))})");
        }
        int coordinates = body.Add($"IFCCARTESIANPOINTLIST2D(({ring}))");
        int curve = body.Add($"IFCINDEXEDPOLYCURVE(#{coordinates},$,.F.)");
        int profile = body.Add($"IFCARBITRARYCLOSEDPROFILEDEF(.AREA.,$,#{curve})");
        int position = body.Axis(new(40, 0, 0), rotated ? IfcVector3.UnitY : IfcVector3.UnitZ);
        int axis = body.Add($"IFCAXIS1PLACEMENT(#{body.Point(0, 0, 0)},#{body.Direction(0, 1, 0)})");
        int revolution = body.Add($"IFCREVOLVEDAREASOLID(#{profile},#{position},#{axis},{StepBody.Real(Math.Tau)})");
        string op = difference ? ".DIFFERENCE." : ".UNION.";
        int boolean = body.Add($"IFCBOOLEANRESULT({op},#{(revolutionFirst ? revolution : tee)},#{(revolutionFirst ? tee : revolution)})");
        var model = GeometryItemFile.Open("IFC4", body, "CSG", boolean);

        Check(model);
        if (points == 64)
        {
            using var reader = new StringReader(model.ToStepString());
            Check(IfcModel.Open(reader));
        }

        void Check(IfcModel result)
        {
            Assert.Empty(result.RepresentationImportWarnings);
            Assert.Empty(result.BooleanImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(result));
            Assert.Equal(points * 24 + (difference ? 0 : 144), mesh.Vertices.Count);
            Assert.Equal(points * 48 + (difference ? 0 : 284), mesh.TriangleCount);
            GeometryItemFile.AssertBox(mesh, rotated ? new(-2.5, -4, -1)
                : difference ? new(36, -1, -4) : new(-2.5, -2, -4),
                rotated ? new(44, 4, 3) : difference ? new(44, 1, 4) : new(44, 2, 4), 1e-8);
            // Area of the regular profile polygon, multiplied by the radius and
            // the inscribed 24-sector revolution's angular factor.
            double volume = 0.5 * points * Math.Sin(Math.Tau / points) * 3 * 24 * Math.Sin(Math.Tau / 24);
            Assert.Equal(volume + (difference ? 0 : 9.75 + RootVolume), GeometryItemFile.SignedVolume(mesh), 5);
        }
    }

    [Theory]
    [InlineData(false, 9007199254740992d)]
    [InlineData(true, 9007199254740992d)]
    [InlineData(false, 1000000000000d)]
    [InlineData(true, 1000000000000d)]
    [InlineData(false, 9007199254740992d, 3)]
    [InlineData(true, 9007199254740992d, 3)]
    [InlineData(false, 1000000000000d, 3)]
    [InlineData(true, 1000000000000d, 3)]
    public void Import_DisjointUnionKeepsFineOperandInItsOwnFrame(bool swap, double offset, double width = 0.5)
    {
        var body = new StepBody();
        int parentPosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(offset, 0)},$)");
        int parent = body.Add($"IFCTSHAPEPROFILEDEF(.AREA.,$,#{parentPosition},16384.,16384.,4096.,4096.,4096.,$,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int direction = body.Direction(0, 0, 1);
        int tee = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#6,#{direction},3.)");
        int rectanglePosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(20000, 0)},$)");
        int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{rectanglePosition},{StepBody.Real(width)},2.)");
        int box = body.Add($"IFCEXTRUDEDAREASOLID(#{rectangle},#6,#{direction},3.)");
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{(swap ? box : tee)},#{(swap ? tee : box)})");
        var model = GeometryItemFile.Open("IFC4", body, "CSG", union);
        Check(model);
        using var reader = new StringReader(model.ToStepString());
        Check(IfcModel.Open(reader));

        void Check(IfcModel result)
        {
            Assert.Empty(result.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(result));
            var boxVertices = mesh.Vertices.Where(v => v.X > 10000).Distinct().ToArray();
            Assert.Equal(8, boxVertices.Length);
            Assert.Equal(20000 - width / 2, boxVertices.Min(v => v.X), 9);
            Assert.Equal(20000 + width / 2, boxVertices.Max(v => v.X), 9);
            Assert.Equal(width * 6, GeometryItemFile.SignedVolume(mesh, v => v.X > 10000), 8);
        }
    }

    [Theory]
    [InlineData("IFCCIRCLEPROFILEDEF", "2.5")]
    [InlineData("IFCCIRCLEHOLLOWPROFILEDEF", "2.5,0.25")]
    [InlineData("IFCELLIPSEPROFILEDEF", "2.5,0.125")]
    [InlineData("IFCROUNDEDRECTANGLEPROFILEDEF", "5.,0.25,0.0625")]
    [InlineData("IFCRECTANGLEHOLLOWPROFILEDEF", "5.,0.25,0.03125,$,$")]
    [InlineData("IFCTRAPEZIUMPROFILEDEF", "5.,5.,0.25,0.")]
    public void Import_CompositeKeepsCentredSiblingBoundsAndGeometryLocal(string type, string dimensions)
    {
        const double large = 9007199254740992d;
        foreach (bool swap in new[] { false, true })
        {
            foreach (double offset in new[] { 0d, large })
            {
                var overlap = Read(offset, 1.75, swap);
                Assert.Null(GeometryItemFile.Mesh(overlap));
                Assert.NotEmpty(overlap.RepresentationImportWarnings);
            }
            var reference = Read(0, 10, swap);
            var translated = Read(large, 10, swap);
            Assert.Empty(reference.RepresentationImportWarnings);
            Assert.Empty(translated.RepresentationImportWarnings);
            var expected = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(reference));
            var actual = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(translated));
            Assert.Equal(expected.Indices, actual.Indices);
            Assert.Equal(expected.Vertices.Count, actual.Vertices.Count);
            for (int i = 0; i < actual.Vertices.Count; i++)
                Assert.True((expected.Vertices[i] - actual.Vertices[i]).Length < 1e-9);
        }

        IfcModel Read(double offset, double y, bool swap)
        {
            var body = new StepBody();
            int parentPosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(offset, 0)},$)");
            int parent = body.Add($"IFCTSHAPEPROFILEDEF(.AREA.,$,#{parentPosition},4.,3.5,0.5,0.5,0.25,$,$,$,$)");
            int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
            int siblingPosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-offset - 4, y)},$)");
            int sibling = body.Add($"{type}(.AREA.,$,#{siblingPosition},{dimensions})");
            int composite = body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{(swap ? sibling : mirrored)},#{(swap ? mirrored : sibling)}),$)");
            int sweepFrame = body.Axis(new(offset, 0, 0), IfcVector3.UnitZ);
            int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{composite},#{sweepFrame},#{body.Direction(0, 0, 1)},3.)");
            return GeometryItemFile.Open("IFC4", body, "SweptSolid", sweep);
        }
    }

    [Theory]
    [InlineData(0d, false)]
    [InlineData(4503599627370496d, false)]
    [InlineData(4503599627370496d, true)]
    [InlineData(0d, false, 8191.75)]
    [InlineData(4503599627370496d, false, 8191.75)]
    public void Import_BooleanChecksThePlacedIntersection(double offset, bool empty, double centre = 8193.75)
    {
        var body = new StepBody();
        int parent = body.Add("IFCTSHAPEPROFILEDEF(.AREA.,$,$,16384.,16384.,4096.,4096.,4096.,$,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int direction = body.Direction(0, 0, 1);
        int tee = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#6,#{direction},3.)");
        int rectanglePosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(empty ? 10000 : centre, 6000)},$)");
        int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{rectanglePosition},4.,100.)");
        int boxFrame = body.Axis(new(0, 0, -1), IfcVector3.UnitZ);
        int box = body.Add($"IFCEXTRUDEDAREASOLID(#{rectangle},#{boxFrame},#{direction},5.)");
        int intersection = body.Add($"IFCBOOLEANRESULT(.INTERSECTION.,#{tee},#{box})");
        int placement = body.Axis(new(offset, 0, 0), IfcVector3.UnitZ);
        var model = GeometryItemFile.OpenPlaced("IFC4", body, "CSG", placement, intersection);
        if (empty)
        {
            Assert.DoesNotContain(model.SkippedRepresentationItems, item => item.Reason.Contains("Boolean result collapsed", StringComparison.Ordinal));
            Assert.True(GeometryItemFile.Mesh(model) is null or { TriangleCount: 0 });
        }
        else if (offset != 0)
        {
            Assert.Null(GeometryItemFile.Mesh(model));
            Assert.Contains(model.SkippedRepresentationItems, item => item.ItemId == intersection &&
                item.Reason.Contains("Boolean result collapsed", StringComparison.Ordinal));
        }
        else
        {
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
            Assert.Empty(model.RepresentationImportWarnings);
            double width = 8194 - centre;
            Assert.Equal(width, mesh.BoundingBox.Size.X, 8);
            Assert.Equal(width * 300, GeometryItemFile.SignedVolume(mesh), 7);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Import_BooleanKeepsFineCutGeometryAtSiteCoordinates(bool iSection, bool endCut)
    {
        var body = new StepBody();
        int parent = body.Add(iSection
            ? "IFCISHAPEPROFILEDEF(.AREA.,$,$,0.15,0.3,0.0071,0.0107,$,$,$)"
            : "IFCTSHAPEPROFILEDEF(.AREA.,$,$,0.15,0.15,0.0071,0.0107,0.012,$,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int direction = body.Direction(0, 0, 1);
        int section = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#6,#{direction},3.)");
        int cut;
        if (endCut)
        {
            int planeFrame = body.Axis(new(0, 0, 2.98765), new(0.19, 0.17, 1));
            int plane = body.Add($"IFCPLANE(#{planeFrame})");
            cut = body.Add($"IFCHALFSPACESOLID(#{plane},.F.)");
        }
        else
        {
            int circle = body.Add("IFCCIRCLEPROFILEDEF(.AREA.,$,$,0.009)");
            int cylinderFrame = body.Axis(new(-0.1, 0.0137, 1.12345), IfcVector3.UnitX);
            cut = body.Add($"IFCEXTRUDEDAREASOLID(#{circle},#{cylinderFrame},#{direction},0.2)");
        }
        int difference = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{section},#{cut})");
        var local = GeometryItemFile.Open("IFC4", body, "CSG", difference);
        var expected = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(local));
        Assert.Empty(local.RepresentationImportWarnings);
        Assert.True(GeometryItemFile.Volume(expected) > 0);
        var origin = iSection ? new IfcVector3(500123.456, 5512345.678, 0) : new IfcVector3(1234.567, 2345.678, 0);
        int placement = body.Axis(origin, IfcVector3.UnitZ);
        var placed = GeometryItemFile.OpenPlaced("IFC4", body, "CSG", placement, difference);
        Check(placed, exactTessellation: true);
        Check(IfcModel.Open(new StringReader(placed.ToStepString())), exactTessellation: false);

        void Check(IfcModel model, bool exactTessellation)
        {
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
            Assert.Empty(model.RepresentationImportWarnings);
            Assert.True(mesh.TriangleCount > 0);
            if (exactTessellation) Assert.Equal(expected.TriangleCount, mesh.TriangleCount);
            GeometryItemFile.AssertBox(mesh, expected.BoundingBox.Min + origin, expected.BoundingBox.Max + origin, 1e-7);
            var unplaced = IfcMesh.Create(mesh.Id, mesh.Name, mesh.Vertices.Select(v => v - origin).ToArray(), mesh.Indices);
            Assert.Equal(GeometryItemFile.Volume(expected), GeometryItemFile.Volume(unplaced), 8);
        }
    }

    [Theory]
    [InlineData(0d, false)]
    [InlineData(9007199254740992d, false)]
    [InlineData(9007199254740992d, true)]
    public void Import_CompositeKeepsCentredAngleCornerLocal(double offset, bool swap)
    {
        var body = new StepBody();
        int parentPosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(offset, 0)},$)");
        int parent = body.Add($"IFCTSHAPEPROFILEDEF(.AREA.,$,#{parentPosition},4.,3.5,0.5,0.5,0.25,$,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int anglePosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-offset - 4, 1.875)},$)");
        int angle = body.Add($"IFCLSHAPEPROFILEDEF(.AREA.,$,#{anglePosition},0.25,4.375,0.125,$,$,$)");
        int composite = body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{(swap ? angle : mirrored)},#{(swap ? mirrored : angle)}),$)");
        int sweepFrame = body.Axis(new(offset, 0, 0), IfcVector3.UnitZ);
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{composite},#{sweepFrame},#{body.Direction(0, 0, 1)},3.)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", sweep);
        Check(model);
        Check(IfcModel.Open(new StringReader(model.ToStepString())));

        static void Check(IfcModel result)
        {
            Assert.Empty(result.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(result));
            GeometryItemFile.AssertClosed(mesh);
            Assert.Equal(-6.1875, mesh.BoundingBox.Min.X, 9);
            Assert.Contains(mesh.Vertices, v => v.X == -1.8125 && v.Y == 1.75);
            Assert.DoesNotContain(mesh.Vertices, v => v.X == -1.625 && v.Y == 1.75);
        }
    }

    [Theory]
    [InlineData(0d, false, false)]
    [InlineData(0d, true, true)]
    [InlineData(35184372088832d, false, false)]
    [InlineData(35184372088832d, true, true)]
    public void Import_NestedIntersectionMustRetainRelativePlacement(double offset, bool swap, bool useSweepPlacement)
    {
        var body = new StepBody();
        int direction = body.Direction(0, 0, 1);
        int parentPosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(offset, 0)},$)");
        int parent = body.Add($"IFCTSHAPEPROFILEDEF(.AREA.,$,#{parentPosition},1048576.,1048576.,262144.,262144.,262144.,$,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int tee = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#6,#{direction},3.)");
        int first = Box(2000000, 0, 3);
        int second = Box(2000003.998, -1, 5);
        int intersection = body.Add($"IFCBOOLEANRESULT(.INTERSECTION.,#{first},#{second})");
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{(swap ? intersection : tee)},#{(swap ? tee : intersection)})");
        var model = GeometryItemFile.Open("IFC4", body, "CSG", union);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        Assert.Empty(model.RepresentationImportWarnings);
        var intersectionVertices = mesh.Vertices.Where(v => v.X > 1000000).ToArray();
        Assert.NotEmpty(intersectionVertices);
        Assert.Equal(0.002, intersectionVertices.Max(v => v.X) - intersectionVertices.Min(v => v.X), 6);

        int Box(double x, double z, double depth)
        {
            int position = useSweepPlacement ? 6 : body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(x, 0)},$)");
            int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{position},4.,2.)");
            int frame = body.Axis(new(useSweepPlacement ? x : 0, 0, z), IfcVector3.UnitZ);
            return body.Add($"IFCEXTRUDEDAREASOLID(#{rectangle},#{frame},#{direction},{StepBody.Real(depth)})");
        }
    }

    [Theory]
    [InlineData(0d, false, false)]
    [InlineData(0d, true, true)]
    [InlineData(9007199254740992d, false, false)]
    [InlineData(9007199254740992d, true, false)]
    [InlineData(9007199254740992d, false, true)]
    [InlineData(9007199254740992d, true, true)]
    public void Import_CompositeKeepsOrdinaryTeeBoundsLocal(double offset, bool swap, bool disjoint)
    {
        var body = new StepBody();
        int parentPosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(offset, 0)},$)");
        int parent = body.Add($"IFCTSHAPEPROFILEDEF(.AREA.,$,#{parentPosition},4.,3.5,0.5,0.5,0.25,$,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int teePosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-offset - 4, disjoint ? 10 : 1.8125)},$)");
        int tee = body.Add($"IFCTSHAPEPROFILEDEF(.AREA.,$,#{teePosition},0.25,5.,0.5,0.125,$,$,$,$,$)");
        int composite = body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{(swap ? tee : mirrored)},#{(swap ? mirrored : tee)}),$)");
        int sweepFrame = body.Axis(new(offset, 0, 0), IfcVector3.UnitZ);
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{composite},#{sweepFrame},#{body.Direction(0, 0, 1)},3.)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", sweep);
        if (!disjoint)
        {
            Assert.Null(GeometryItemFile.Mesh(model));
            Assert.NotEmpty(model.RepresentationImportWarnings);
        }
        else
        {
            Check(model);
            Check(IfcModel.Open(new StringReader(model.ToStepString())));
        }

        static void Check(IfcModel result)
        {
            Assert.Empty(result.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(result));
            var teeVertices = mesh.Vertices.Where(v => v.Y > 5).ToArray();
            Assert.Equal(-6.5, teeVertices.Min(v => v.X), 9);
            Assert.Equal(-1.5, teeVertices.Max(v => v.X), 9);
            Assert.Equal(2.0625, GeometryItemFile.SignedVolume(mesh, v => v.Y > 5), 8);
        }
    }

    [Theory]
    [InlineData(0d, false)]
    [InlineData(4503599627370496d, false)]
    [InlineData(4503599627370496d, true)]
    public void Import_DisjointCutterIsNotMaterializedInTheProductFrame(double offset, bool intersection)
    {
        var body = new StepBody();
        int direction = body.Direction(0, 0, 1);
        int parent = body.Add("IFCISHAPEPROFILEDEF(.AREA.,$,$,16.,4.,8.,0.5,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int section = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#6,#{direction},3.)");
        int rectanglePosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(40, 0)},$)");
        int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{rectanglePosition},0.25,2.)");
        int frame = body.Axis(new(0, 0, -1), IfcVector3.UnitZ);
        int box = body.Add($"IFCEXTRUDEDAREASOLID(#{rectangle},#{frame},#{direction},5.)");
        int result = body.Add($"IFCBOOLEANRESULT(.{(intersection ? "INTERSECTION" : "DIFFERENCE")}.,#{section},#{box})");
        int placement = body.Axis(new(offset, 0, 0), IfcVector3.UnitZ);
        var model = GeometryItemFile.OpenPlaced("IFC4", body, "CSG", placement, result);
        Assert.Empty(model.RepresentationImportWarnings);
        if (intersection)
        {
            Assert.True(GeometryItemFile.Mesh(model) is null or { TriangleCount: 0 });
        }
        else
        {
            Check(model);
            Check(IfcModel.Open(new StringReader(model.ToStepString())));
        }

        void Check(IfcModel imported)
        {
            Assert.Empty(imported.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(imported));
            Assert.Equal(44, mesh.TriangleCount);
            GeometryItemFile.AssertBox(mesh, new(offset - 8, -2, 0), new(offset + 8, 2, 3));
            GeometryItemFile.AssertClosed(mesh);
            var relative = IfcMesh.Create(0, "Relative", mesh.Vertices.Select(v => v - new IfcVector3(offset, 0, 0)).ToArray(), mesh.Indices);
            Assert.Equal(120, GeometryItemFile.SignedVolume(relative), 8);
        }
    }

    [Theory]
    [InlineData(-5512345.678, 0.0001)]
    [InlineData(0d, 0.0001)]
    [InlineData(-5512345.678, 0.001)]
    public void Import_DisjointFineCutterDoesNotNeedTheHostDatum(double hostX, double cutterWidth)
    {
        var body = new StepBody();
        int direction = body.Direction(0, 0, 1);
        int parent = body.Add("IFCISHAPEPROFILEDEF(.AREA.,$,$,16.,4.,8.,0.5,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int sectionFrame = body.Axis(new(hostX, 0, 0), IfcVector3.UnitZ);
        int section = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#{sectionFrame},#{direction},3.)");
        int rectanglePosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(40, 0)},$)");
        int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{rectanglePosition},{StepBody.Real(cutterWidth)},2.)");
        int boxFrame = body.Axis(new(0, 0, -1), IfcVector3.UnitZ);
        int box = body.Add($"IFCEXTRUDEDAREASOLID(#{rectangle},#{boxFrame},#{direction},5.)");
        int result = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{section},#{box})");
        var model = GeometryItemFile.Open("IFC4", body, "CSG", result);
        Assert.Empty(model.RepresentationImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        Assert.Equal(44, mesh.TriangleCount);
        GeometryItemFile.AssertBox(mesh, new(hostX - 8, -2, 0), new(hostX + 8, 2, 3), 1e-6);
        GeometryItemFile.AssertClosed(mesh);
        var relative = IfcMesh.Create(0, "Relative", mesh.Vertices.Select(v => v - new IfcVector3(hostX, 0, 0)).ToArray(), mesh.Indices);
        Assert.Equal(120, GeometryItemFile.SignedVolume(relative), 6);
    }

    [Theory]
    [InlineData(-40d, 8d)]
    [InlineData(-5512345.678, 8d)]
    [InlineData(-4503599627370496d, 0.25)]
    public void Import_DisjointMirroredCutterKeepsHostInItsOwnFrame(double cutterX, double web)
    {
        var body = new StepBody();
        int direction = body.Direction(0, 0, 1);
        int p1 = body.Point(-2, -1);
        int p2 = body.Point(2 - 0.0001, -1);
        int p3 = body.Point(2, -1 + 0.0001);
        int p4 = body.Point(2, 1);
        int p5 = body.Point(-2, 1);
        int polyline = body.Add($"IFCPOLYLINE((#{p1},#{p2},#{p3},#{p4},#{p5},#{p1}))");
        int profile = body.Add($"IFCARBITRARYCLOSEDPROFILEDEF(.AREA.,'Chamfered',#{polyline})");
        int hostFrame = body.Axis(IfcVector3.Zero, IfcVector3.UnitZ);
        int host = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{hostFrame},#{direction},3.)");
        int parent = body.Add($"IFCISHAPEPROFILEDEF(.AREA.,$,$,16.,4.,{StepBody.Real(web)},0.5,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int cutterFrame = body.Axis(new(cutterX, 0, 0), IfcVector3.UnitZ);
        int cutter = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#{cutterFrame},#{direction},3.)");
        int result = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{host},#{cutter})");
        var model = GeometryItemFile.Open("IFC4", body, "CSG", result);
        Check(model);
        Check(IfcModel.Open(new StringReader(model.ToStepString())));

        static void Check(IfcModel imported)
        {
            Assert.Empty(imported.RepresentationImportWarnings);
            Assert.Empty(imported.BooleanImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(imported));
            Assert.Equal(16, mesh.TriangleCount);
            GeometryItemFile.AssertBox(mesh, new(-2, -1, 0), new(2, 1, 3), 1e-9);
            Assert.Equal(24, GeometryItemFile.SignedVolume(mesh), 6);
            GeometryItemFile.AssertClosed(mesh);
        }
    }

    [Theory]
    [InlineData(0d, 0.75, 905.25)]
    [InlineData(4503599627370496d, 0.75, 905.25)]
    [InlineData(0d, 0.25, 909.75)]
    [InlineData(4503599627370496d, 0.25, 909.75)]
    public void Import_OverlappingMirroredCutterUsesLocalDatum(double x, double web, double volume)
    {
        var body = new StepBody();
        int direction = body.Direction(0, 0, 1);
        int hostProfile = body.Add("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,32.,10.)");
        int hostFrame = body.Axis(new(x, 0, 0), IfcVector3.UnitZ);
        int host = body.Add($"IFCEXTRUDEDAREASOLID(#{hostProfile},#{hostFrame},#{direction},3.)");
        int parent = body.Add($"IFCISHAPEPROFILEDEF(.AREA.,$,$,16.,4.,{StepBody.Real(web)},0.5,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int cutterFrame = body.Axis(new(x, 0, -1), IfcVector3.UnitZ);
        int cutter = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#{cutterFrame},#{direction},5.)");
        int result = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{host},#{cutter})");
        int placement = body.Axis(new(-x, 0, 0), IfcVector3.UnitZ);
        var model = GeometryItemFile.OpenPlaced("IFC4", body, "CSG", placement, result);
        Check(model);
        string saved = model.ToStepString();
        Assert.Contains("=IFCBOOLEANRESULT(.DIFFERENCE.,", saved, StringComparison.Ordinal);
        Check(IfcModel.Open(new StringReader(saved)));

        void Check(IfcModel imported)
        {
            Assert.Empty(imported.RepresentationImportWarnings);
            Assert.Empty(imported.BooleanImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(imported));
            GeometryItemFile.AssertBox(mesh, new(-16, -5, 0), new(16, 5, 3));
            GeometryItemFile.AssertClosed(mesh);
            Assert.Equal(volume, GeometryItemFile.SignedVolume(mesh), 7);
        }
    }

    [Fact]
    public void Import_NestedDisjointCutterDoesNotRejectHost()
    {
        var body = new StepBody();
        int direction = body.Direction(0, 0, 1);
        double hostX = -5512345.678;
        int parent = body.Add("IFCISHAPEPROFILEDEF(.AREA.,$,$,16.,4.,8.,0.5,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int sectionFrame = body.Axis(new(hostX, 0, 0), IfcVector3.UnitZ);
        int section = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#{sectionFrame},#{direction},3.)");
        int cutterPosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(40, 0)},$)");
        int cutterRectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{cutterPosition},0.0001,2.)");
        int cutterFrame = body.Axis(new(0, 0, -1), IfcVector3.UnitZ);
        int cutter = body.Add($"IFCEXTRUDEDAREASOLID(#{cutterRectangle},#{cutterFrame},#{direction},5.)");
        int otherPosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(50, 0)},$)");
        int otherRectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{otherPosition},2.,2.)");
        int otherFrame = body.Axis(IfcVector3.Zero, IfcVector3.UnitZ);
        int other = body.Add($"IFCEXTRUDEDAREASOLID(#{otherRectangle},#{otherFrame},#{direction},3.)");
        int combined = body.Add($"IFCBOOLEANRESULT(.UNION.,#{cutter},#{other})");
        int result = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{section},#{combined})");
        var model = GeometryItemFile.Open("IFC4", body, "CSG", result);
        Check(model);
        Check(IfcModel.Open(new StringReader(model.ToStepString())));

        static void Check(IfcModel imported)
        {
            Assert.Empty(imported.RepresentationImportWarnings);
            Assert.Empty(imported.BooleanImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(imported));
            Assert.Equal(44, mesh.TriangleCount);
            GeometryItemFile.AssertBox(mesh, new(-5512345.678 - 8, -2, 0), new(-5512345.678 + 8, 2, 3), 1e-6);
            GeometryItemFile.AssertClosed(mesh);
            var relative = IfcMesh.Create(0, "Relative", mesh.Vertices.Select(v => v - new IfcVector3(-5512345.678, 0, 0)).ToArray(), mesh.Indices);
            Assert.Equal(120, GeometryItemFile.SignedVolume(relative), 6);
        }
    }

    [Fact]
    public void Import_DisjointCutterDoesNotRejectBooleanHost()
    {
        var body = new StepBody();
        int direction = body.Direction(0, 0, 1);
        double hostX = -5512345.678;
        int parent = body.Add("IFCISHAPEPROFILEDEF(.AREA.,$,$,16.,4.,8.,0.5,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int sectionFrame = body.Axis(new(hostX, 0, 0), IfcVector3.UnitZ);
        int section = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#{sectionFrame},#{direction},3.)");
        int cutterPosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(40, 0)},$)");
        int cutterRectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{cutterPosition},0.0001,2.)");
        int cutterFrame = body.Axis(new(0, 0, -1), IfcVector3.UnitZ);
        int cutter = body.Add($"IFCEXTRUDEDAREASOLID(#{cutterRectangle},#{cutterFrame},#{direction},5.)");
        int boxPosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(hostX + 20, 0)},$)");
        int boxRectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{boxPosition},2.,2.)");
        int boxFrame = body.Axis(IfcVector3.Zero, IfcVector3.UnitZ);
        int box = body.Add($"IFCEXTRUDEDAREASOLID(#{boxRectangle},#{boxFrame},#{direction},3.)");
        int host = body.Add($"IFCBOOLEANRESULT(.UNION.,#{section},#{box})");
        int result = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{host},#{cutter})");
        var model = GeometryItemFile.Open("IFC4", body, "CSG", result);
        Check(model);
        Check(IfcModel.Open(new StringReader(model.ToStepString())));

        static void Check(IfcModel imported)
        {
            Assert.Empty(imported.RepresentationImportWarnings);
            Assert.Empty(imported.BooleanImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(imported));
            Assert.Equal(56, mesh.TriangleCount);
            GeometryItemFile.AssertClosed(mesh);
            var relative = IfcMesh.Create(0, "Relative", mesh.Vertices.Select(v => v - new IfcVector3(-5512345.678, 0, 0)).ToArray(), mesh.Indices);
            Assert.Equal(132, GeometryItemFile.SignedVolume(relative), 6);
        }
    }

    [Theory]
    [InlineData(0d, false)]
    [InlineData(-5512345.678, false)]
    [InlineData(-5512345.678, true)]
    public void Import_DisjointIntersectionKeepsUnionSibling(double sectionX, bool swap)
    {
        var body = new StepBody();
        int direction = body.Direction(0, 0, 1);
        int parent = body.Add("IFCISHAPEPROFILEDEF(.AREA.,$,$,16.,4.,8.,0.5,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int sectionFrame = body.Axis(new(sectionX, 0, 0), IfcVector3.UnitZ);
        int section = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#{sectionFrame},#{direction},5.)");
        int thinProfile = body.Add("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,0.0001,2.)");
        int thinFrame = body.Axis(new(40, 0, 0), IfcVector3.UnitZ);
        int thin = body.Add($"IFCEXTRUDEDAREASOLID(#{thinProfile},#{thinFrame},#{direction},5.)");
        int boxProfile = body.Add("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,2.,2.)");
        int boxFrame = body.Axis(new(sectionX + 20, 0, 0), IfcVector3.UnitZ);
        int box = body.Add($"IFCEXTRUDEDAREASOLID(#{boxProfile},#{boxFrame},#{direction},3.)");
        int empty = body.Add($"IFCBOOLEANRESULT(.INTERSECTION.,#{(swap ? thin : section)},#{(swap ? section : thin)})");
        int result = body.Add($"IFCBOOLEANRESULT(.UNION.,#{empty},#{box})");
        int placement = body.Axis(new(-sectionX, 0, 0), IfcVector3.UnitZ);
        var model = GeometryItemFile.OpenPlaced("IFC4", body, "CSG", placement, result);
        Check(model);
        Check(IfcModel.Open(new StringReader(model.ToStepString())));

        static void Check(IfcModel imported)
        {
            Assert.Empty(imported.RepresentationImportWarnings);
            Assert.Empty(imported.BooleanImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(imported));
            Assert.Equal(12, mesh.TriangleCount);
            GeometryItemFile.AssertBox(mesh, new(19, -1, 0), new(21, 1, 3));
            GeometryItemFile.AssertClosed(mesh);
            Assert.Equal(12, GeometryItemFile.SignedVolume(mesh), 8);
        }
    }

    [Theory]
    [InlineData(0d, 0.01)]
    [InlineData(-4503599627370496d, 0.01)]
    [InlineData(-4503599627370496d, 4d)]
    public void Import_DisjointSweptDiskDoesNotRejectHost(double sectionX, double radius)
    {
        var body = new StepBody();
        int direction = body.Direction(0, 0, 1);
        int parent = body.Add("IFCISHAPEPROFILEDEF(.AREA.,$,$,16.,4.,8.,0.5,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int sectionFrame = body.Axis(new(sectionX, 0, 0), IfcVector3.UnitZ);
        int section = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#{sectionFrame},#{direction},5.)");
        int path = body.Add($"IFCPOLYLINE((#{body.Point(40, 0, -1)},#{body.Point(40, 0, 4)}))");
        int disk = body.Add($"IFCSWEPTDISKSOLID(#{path},{StepBody.Real(radius)},$,$,$)");
        int result = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{section},#{disk})");
        int placement = body.Axis(new(-sectionX, 0, 0), IfcVector3.UnitZ);
        var model = GeometryItemFile.OpenPlaced("IFC4", body, "CSG", placement, result);
        Check(model);
        string saved = model.ToStepString();
        if (sectionX != 0 && radius == 0.01)
            Assert.DoesNotContain("=IFCBOOLEANRESULT(", saved, StringComparison.Ordinal);
        Check(IfcModel.Open(new StringReader(saved)));

        static void Check(IfcModel imported)
        {
            Assert.Empty(imported.RepresentationImportWarnings);
            Assert.Empty(imported.BooleanImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(imported));
            Assert.Equal(44, mesh.TriangleCount);
            GeometryItemFile.AssertBox(mesh, new(-8, -2, 0), new(8, 2, 5));
            GeometryItemFile.AssertClosed(mesh);
            Assert.Equal(200, GeometryItemFile.SignedVolume(mesh), 8);
        }
    }

    [Fact]
    public void Import_DisjointMeshCutterDoesNotRejectHost()
    {
        var body = new StepBody();
        int direction = body.Direction(0, 0, 1);
        double hostX = -5512345.678;
        int parent = body.Add("IFCISHAPEPROFILEDEF(.AREA.,$,$,16.,4.,8.,0.5,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int sectionFrame = body.Axis(new(hostX, 0, 0), IfcVector3.UnitZ);
        int section = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#{sectionFrame},#{direction},3.)");
        int coordinates = body.Add("IFCCARTESIANPOINTLIST3D(((40.,-1.,-1.),(40.0001,-1.,-1.),(40.0001,1.,-1.),(40.,1.,-1.),(40.,-1.,4.),(40.0001,-1.,4.),(40.0001,1.,4.),(40.,1.,4.)))");
        int mesh = body.Add($"IFCTRIANGULATEDFACESET(#{coordinates},$,.T.,((1,3,2),(1,4,3),(1,2,6),(1,6,5),(2,3,7),(2,7,6),(3,4,8),(3,8,7),(4,1,5),(4,5,8),(5,6,7),(5,7,8)),$)");
        int result = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{section},#{mesh})");
        var model = GeometryItemFile.Open("IFC4", body, "CSG", result);
        Check(model);
        Check(IfcModel.Open(new StringReader(model.ToStepString())));

        static void Check(IfcModel imported)
        {
            Assert.Empty(imported.RepresentationImportWarnings);
            Assert.Empty(imported.BooleanImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(imported));
            Assert.Equal(44, mesh.TriangleCount);
            GeometryItemFile.AssertBox(mesh, new(-5512345.678 - 8, -2, 0), new(-5512345.678 + 8, 2, 3), 1e-6);
            GeometryItemFile.AssertClosed(mesh);
            var relative = IfcMesh.Create(0, "Relative", mesh.Vertices.Select(v => v - new IfcVector3(-5512345.678, 0, 0)).ToArray(), mesh.Indices);
            Assert.Equal(120, GeometryItemFile.SignedVolume(relative), 6);
        }
    }

    [Fact]
    public void Import_MappedBooleanDoesNotChargeTheSameOperandTwice()
    {
        const int occurrences = 220;
        var body = new StepBody();
        int direction = body.Direction(0, 0, 1);
        int parent = body.Add("IFCISHAPEPROFILEDEF(.AREA.,$,$,8.,4.,0.5,0.5,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int union = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#6,#{direction},3.)");
        for (int i = 1; i <= 4; i++)
        {
            int frame = body.Axis(new(i * 20, 0, 0), IfcVector3.UnitZ);
            int tube = body.Add("IFCCIRCLEHOLLOWPROFILEDEF(.AREA.,$,$,2.,0.5)");
            int extrusion = body.Add($"IFCEXTRUDEDAREASOLID(#{tube},#{frame},#{direction},3.)");
            union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{union},#{extrusion})");
        }
        int source = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','CSG',(#{union}))");
        int map = body.Add($"IFCREPRESENTATIONMAP(#6,#{source})");
        var items = new int[occurrences];
        for (int i = 0; i < occurrences; i++)
        {
            int point = body.Point(0, i * 20, 0);
            int target = body.Add($"IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#{point},1.,$)");
            items[i] = body.Add($"IFCMAPPEDITEM(#{map},#{target})");
        }
        var model = GeometryItemFile.Open("IFC4", body, "MappedRepresentation", items);
        Assert.Empty(model.RepresentationImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        Assert.Equal(230560, mesh.Vertices.Count);
    }

    [Theory]
    [InlineData(0d, true, false)]
    [InlineData(0d, false, true)]
    [InlineData(9007199254740992d, true, false)]
    [InlineData(9007199254740992d, true, true)]
    [InlineData(9007199254740992d, false, false)]
    [InlineData(9007199254740992d, false, true)]
    public void Import_CompositeKeepsRectangleBoundsAndCornersLocal(double offset, bool overlap, bool swap)
    {
        var body = new StepBody();
        int parentPosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(offset, 0)},$)");
        int parent = body.Add($"IFCTSHAPEPROFILEDEF(.AREA.,$,#{parentPosition},4.,3.5,0.5,0.5,0.25,$,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int rectanglePosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-offset - 4, overlap ? 1.75 : 10)},$)");
        int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{rectanglePosition},5.,0.25)");
        int composite = body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{(swap ? rectangle : mirrored)},#{(swap ? mirrored : rectangle)}),$)");
        int sweepFrame = body.Axis(new(offset, 0, 0), IfcVector3.UnitZ);
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{composite},#{sweepFrame},#{body.Direction(0, 0, 1)},3.)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", sweep);
        if (overlap)
        {
            Assert.Null(GeometryItemFile.Mesh(model));
            Assert.NotEmpty(model.RepresentationImportWarnings);
        }
        else
        {
            Check(model);
            using var reader = new StringReader(model.ToStepString());
            Check(IfcModel.Open(reader));
        }

        static void Check(IfcModel result)
        {
            Assert.Empty(result.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(result));
            GeometryItemFile.AssertClosed(mesh);
            var boxVertices = mesh.Vertices.Where(v => v.Y > 5).ToArray();
            Assert.Equal(8, boxVertices.Length);
            Assert.Equal(-6.5, boxVertices.Min(v => v.X), 9);
            Assert.Equal(-1.5, boxVertices.Max(v => v.X), 9);
            Assert.Equal(3.75, GeometryItemFile.SignedVolume(mesh, v => v.Y > 5), 8);
        }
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

    private static double RootVolume => 6 * .25 * .25 * (1 - 16 * Math.Sin(Math.PI / 64));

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
