using IfcIO.Geometry;
using Xunit;

namespace IfcIO.Tests;

public class MirroredISectionProfileTests
{
    [Theory]
    [InlineData("IFC4", false)]
    [InlineData("IFC4", true)]
    [InlineData("IFC4X3_ADD2", false)]
    [InlineData("IFC4X3_ADD2", true)]
    public void Import_MirrorsSharpISectionAfterItsParentPlacement(string schema, bool composite)
    {
        var body = new StepBody();
        int mirrored = MirroredISection(body);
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
        GeometryItemFile.AssertBox(mesh, new(7.5, -72.4, 4), composite ? new(21, 28, 7) : new(12.5, -67.6, 7));
        Assert.Equal(composite ? 25.5 : 13.5, GeometryItemFile.SignedVolume(mesh), 8);
        Assert.Equal(composite ? 32 : 24, mesh.Vertices.Count);
        Assert.Equal(composite ? 56 : 44, mesh.TriangleCount);
        GeometryItemFile.AssertClosed(mesh);
        // Independent corner formula: rotate around the bounding centre, translate,
        // reflect across Y, then rotate the sweep by 90 degrees and translate again.
        foreach (var (x, y) in new (double, double)[] { (-1.5, -2), (1.5, -2), (1.5, -1.5), (.25, -1.5), (.25, 1.5), (1.5, 1.5), (1.5, 2), (-1.5, 2), (-1.5, 1.5), (-.25, 1.5), (-.25, -1.5), (-1.5, -1.5) })
        {
            var bottom = new IfcVector3(10 - .6 * x - .8 * y, -70 - .8 * x + .6 * y, 4);
            Assert.Contains(mesh.Vertices, p => (p - bottom).Length < 1e-9);
            Assert.Contains(mesh.Vertices, p => (p - bottom - new IfcVector3(0, 0, 3)).Length < 1e-9);
        }
    }

    [Theory]
    [InlineData("IFC4", false, 3, 4, .25, 140)]
    [InlineData("IFC4", true, 3, 4, 1.25, 136)]
    [InlineData("IFC4X3_ADD2", false, 4, 3, 1, 138)]
    [InlineData("IFC4X3_ADD2", true, 2.5, 3, 1, 134)]
    [InlineData("IFC4X3_ADD2", false, 4, 3, 0.999999997, 140)]
    [InlineData("IFC4X3_ADD2", true, 4, 3, 0.999999997, 140)]
    public void Import_RoundedISectionRetainsFourRootFillets(string schema, bool composite,
        double width, double depth, double radius, int ringCount)
    {
        var body = new StepBody();
        int mirrored = MirroredISection(body, $"{StepBody.Real(width)},{StepBody.Real(depth)},0.5,0.5,{StepBody.Real(radius)},$,$");
        var model = GeometryItemFile.Open(schema, body, "SweptSolid", Sweep(body, composite ? Composite(body, mirrored) : mirrored));
        Check(model);
        if (schema == "IFC4") Check(IfcModel.Open(new StringReader(model.ToStepString())));

        void Check(IfcModel imported)
        {
            Assert.Empty(imported.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(imported));
            double hx = .6 * width / 2 + .8 * depth / 2;
            double hy = .8 * width / 2 + .6 * depth / 2;
            GeometryItemFile.AssertBox(mesh, new(10 - hx, -70 - hy, 4),
                composite ? new(21, 28, 7) : new(10 + hx, -70 + hy, 7));
            Assert.Equal(2 * ringCount + (composite ? 8 : 0), mesh.Vertices.Count);
            double area = width + .5 * (depth - 1) + 4 * radius * radius * (1 - 16 * Math.Sin(Math.PI / 64));
            Assert.Equal(3 * area + (composite ? 12 : 0), GeometryItemFile.SignedVolume(mesh), 8);
            GeometryItemFile.AssertClosed(mesh);
            foreach (double sx in new[] { -1.0, 1.0 })
            foreach (double sy in new[] { -1.0, 1.0 })
            {
                double x = sx * (.25 + radius * (1 - Math.Sqrt(.5)));
                double y = sy * (depth * .5 - .5 - radius * (1 - Math.Sqrt(.5)));
                var expected = new IfcVector3(10 - .6 * x - .8 * y, -70 - .8 * x + .6 * y, 4);
                Assert.Contains(mesh.Vertices, p => (p - expected).Length < 1e-9);
                Assert.Contains(mesh.Vertices, p => (p - expected - new IfcVector3(0, 0, 3)).Length < 1e-9);
            }
        }
    }

    [Theory]
    [InlineData("IFC4", false)]
    [InlineData("IFC4", true)]
    [InlineData("IFC4X3_ADD2", false)]
    [InlineData("IFC4X3_ADD2", true)]
    public void Import_RoundedISectionNearFlangeTangencyUsesSampledEndpoints(string schema, bool composite)
    {
        const double width = 0.04, depth = 0.05, web = 0.01, flange = 0.001;
        const double radius = 0.01499999995;
        var body = new StepBody();
        int mirrored = MirroredISection(body,
            $"{StepBody.Real(width)},{StepBody.Real(depth)},{StepBody.Real(web)},{StepBody.Real(flange)},{StepBody.Real(radius)},$,$");
        var model = GeometryItemFile.Open(schema, body, "SweptSolid",
            Sweep(body, composite ? Composite(body, mirrored) : mirrored));
        Check(model);
        if (schema == "IFC4") Check(IfcModel.Open(new StringReader(model.ToStepString())));

        void Check(IfcModel imported)
        {
            Assert.Empty(imported.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(imported));
            Assert.Equal(280 + (composite ? 8 : 0), mesh.Vertices.Count);
            double area = 2 * flange * width + web * (depth - 2 * flange)
                + 4 * radius * radius * (1 - 16 * Math.Sin(Math.PI / 64));
            Assert.Equal(3 * area + (composite ? 12 : 0), GeometryItemFile.SignedVolume(mesh), 8);
            GeometryItemFile.AssertClosed(mesh);
        }
    }

    [Theory]
    [InlineData("IFC4", false)]
    [InlineData("IFC4", true)]
    [InlineData("IFC4X3_ADD2", false)]
    [InlineData("IFC4X3_ADD2", true)]
    public void Import_RoundedISectionWithSmallFilletAdaptsItsChordCount(string schema, bool composite)
    {
        const double width = 0.3, depth = 0.4, web = 0.005, flange = 0.008;
        const double radius = 1.0E-08;
        var body = new StepBody();
        int mirrored = MirroredISection(body,
            $"{StepBody.Real(width)},{StepBody.Real(depth)},{StepBody.Real(web)},{StepBody.Real(flange)},{StepBody.Real(radius)},$,$");
        var model = GeometryItemFile.Open(schema, body, "SweptSolid",
            Sweep(body, composite ? Composite(body, mirrored) : mirrored));
        Check(model);
        if (schema == "IFC4") Check(IfcModel.Open(new StringReader(model.ToStepString())));

        void Check(IfcModel imported)
        {
            Assert.Empty(imported.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(imported));
            Assert.Equal(56 + (composite ? 8 : 0), mesh.Vertices.Count);
            double area = 2 * flange * width + web * (depth - 2 * flange)
                + 4 * radius * radius * (1 - 2 * Math.Sin(Math.PI / 8));
            Assert.Equal(3 * area + (composite ? 12 : 0), GeometryItemFile.SignedVolume(mesh), 8);
            GeometryItemFile.AssertClosed(mesh);
        }
    }

    [Theory]
    [InlineData("IFC4", false, 5.0E-10)]
    [InlineData("IFC4", true, 5.0E-10)]
    [InlineData("IFC4X3_ADD2", false, 4.1E-10)]
    [InlineData("IFC4X3_ADD2", true, 5.6E-10)]
    public void Import_RoundedISectionKeepsTheOnlyInteriorPointOfATinyRoot(string schema, bool composite, double radius)
    {
        const double width = 0.3, depth = 0.4, web = 0.005, flange = 0.008;
        var body = new StepBody();
        int mirrored = MirroredISection(body,
            $"{StepBody.Real(width)},{StepBody.Real(depth)},{StepBody.Real(web)},{StepBody.Real(flange)},{StepBody.Real(radius)},$,$");
        var model = GeometryItemFile.Open(schema, body, "SweptSolid",
            Sweep(body, composite ? Composite(body, mirrored) : mirrored));
        Check(model);
        if (schema == "IFC4")
        {
            using var reader = new StringReader(model.ToStepString());
            Check(IfcModel.Open(reader));
        }

        void Check(IfcModel imported)
        {
            Assert.Empty(imported.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(imported));
            Assert.Equal(40 + (composite ? 8 : 0), mesh.Vertices.Count);
            GeometryItemFile.AssertClosed(mesh);
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                var a = mesh.Vertices[mesh.Indices[i]];
                var b = mesh.Vertices[mesh.Indices[i + 1]];
                var c = mesh.Vertices[mesh.Indices[i + 2]];
                Assert.True(IfcVector3.Cross(b - a, c - a).Length > 0);
            }
            double innerY = depth * .5 - flange, inset = radius * (1 - Math.Sqrt(.5));
            foreach (double sx in new[] { -1.0, 1.0 })
            foreach (double sy in new[] { -1.0, 1.0 })
            foreach (var (x, y) in new[]
                { (web / 2, innerY - radius), (web / 2 + inset, innerY - inset), (web / 2 + radius, innerY) })
            {
                var expected = new IfcVector3(10 - .6 * sx * x - .8 * sy * y, -70 - .8 * sx * x + .6 * sy * y, 4);
                Assert.Contains(mesh.Vertices, p => (p - expected).Length < 1e-12);
            }
        }
    }

    [Fact]
    public void Import_OmittedPositionUsesBoundingCentre()
    {
        var body = new StepBody();
        int parent = body.Add("IFCISHAPEPROFILEDEF(.AREA.,$,$,3.,4.,0.5,0.5,0.,0.,0.)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int direction = body.Direction(0, 0, 1);
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#6,#{direction},3.)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", sweep);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        GeometryItemFile.AssertBox(mesh, new(-1.5, -2, 0), new(1.5, 2, 3));
        Assert.Equal(13.5, GeometryItemFile.SignedVolume(mesh), 9);
        Assert.Empty(model.RepresentationImportWarnings);
        GeometryItemFile.AssertClosed(mesh);
    }

    [Theory]
    [InlineData(4503599627370496d, 1.25, false)]
    [InlineData(4503599627370496d, 1.25, true)]
    [InlineData(9007199254740992d, 0.5, false)]
    [InlineData(9007199254740992d, 0.5, true)]
    public void ImportAndReopen_PreserveWebWhenParentAndSweepOffsetsCancel(double offset, double web, bool composite)
    {
        var body = new StepBody();
        string dimensions = $"8.,4.,{StepBody.Real(web)},0.5,$,$,$";
        int parentPlacement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(offset, 0)},$)");
        int parent = body.Add($"IFCISHAPEPROFILEDEF(.AREA.,$,#{parentPlacement},{dimensions})");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int profile = mirrored;
        if (composite)
        {
            // A separate unmirrored child at the same X exercises the separation check.
            int otherPlacement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-offset, 10)},$)");
            int other = body.Add($"IFCISHAPEPROFILEDEF(.AREA.,$,#{otherPlacement},{dimensions})");
            profile = body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{mirrored},#{other}),$)");
        }

        int frame = body.Axis(new(offset, 0, 0), IfcVector3.UnitZ);
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{frame},#{body.Direction(0, 0, 1)},3.)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", sweep);
        AssertGeometry(model);
        AssertGeometry(IfcModel.Open(new StringReader(model.ToStepString())));

        void AssertGeometry(IfcModel imported)
        {
            Assert.Empty(imported.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(imported));
            GeometryItemFile.AssertBox(mesh, new(-4, -2, 0), new(4, composite ? 12 : 2, 3));
            Assert.Equal(composite ? 48 : 24, mesh.Vertices.Count);
            Assert.Equal((composite ? 2 : 1) * (8 + 3 * web) * 3, GeometryItemFile.SignedVolume(mesh), 9);
            GeometryItemFile.AssertClosed(mesh);
            foreach (double x in new[] { -web / 2, web / 2 })
            foreach (double y in new[] { -1.5, 1.5 })
            {
                Assert.Contains(new IfcVector3(x, y, 0), mesh.Vertices);
                Assert.Contains(new IfcVector3(x, y, 3), mesh.Vertices);
            }
        }
    }

    [Theory]
    [InlineData("product", 0, 0.5, true, 0.25)]
    [InlineData("product", 4503599627370496d, 1.25, true)]
    [InlineData("product", 9007199254740992d, 0.5, false, 0.25)]
    [InlineData("product", 9007199254740992d, 0.5, true)]
    [InlineData("map", 9007199254740992d, 0.5, false, 0.25)]
    [InlineData("map", 9007199254740992d, 0.5, true)]
    [InlineData("boolean", 9007199254740992d, 0.5, false, 0.25)]
    [InlineData("boolean-swapped", 4503599627370496d, 1.25, false)]
    [InlineData("mapped-boolean", 9007199254740992d, 0.5, false, 0.25)]
    [InlineData("product", 9007199254740992d, 0.5, true, 0.25, 0.25)]
    [InlineData("map", 9007199254740992d, 0.5, false, 0.25, 0.25)]
    [InlineData("mapped-boolean", 9007199254740992d, 0.5, false, 0.25, 0.25)]
    public void ImportAndReopen_ComposeEnclosingPlacementBeforeMeshingTheSection(string wrapper, double offset, double web,
        bool composite, double sweepX = 0, double radius = 0)
    {
        var body = new StepBody();
        int direction = body.Direction(0, 0, 1);
        int section = Section(0);
        int profile = composite ? body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{section},#{Section(10)}),$)") : section;
        // This small sweep offset must survive even when the two large offsets enclose it.
        int frame = body.Axis(new(sweepX, 0, 0), IfcVector3.UnitZ);
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{frame},#{direction},3.)");
        int item = sweep;
        string type = "SweptSolid";
        bool boolean = wrapper.Contains("boolean", StringComparison.Ordinal);
        if (boolean)
        {
            int rectanglePlacement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(0, 10)},$)");
            int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{rectanglePlacement},2.,2.)");
            int boxFrame = body.Axis(new(-offset, 0, 0), IfcVector3.UnitZ);
            int box = body.Add($"IFCEXTRUDEDAREASOLID(#{rectangle},#{boxFrame},#{direction},3.)");
            bool swap = wrapper == "boolean-swapped";
            item = body.Add($"IFCBOOLEANRESULT(.UNION.,#{(swap ? box : sweep)},#{(swap ? sweep : box)})");
            type = "CSG";
        }

        int product = 6;
        if (wrapper is "map" or "mapped-boolean")
        {
            item = Map(item, type, offset, reflectAndScale: wrapper == "mapped-boolean");
            // A nested map and a product placement must not place already composed items again.
            item = Map(item, "MappedRepresentation", 0, reflectAndScale: false);
            product = body.Axis(new(0, 20, 0), IfcVector3.UnitZ);
            type = "MappedRepresentation";
        }
        else
        {
            product = body.Axis(new(offset, 0, 0), IfcVector3.UnitZ);
        }
        var model = GeometryItemFile.OpenPlaced("IFC4", body, type, product, item);
        Check(model);
        Check(IfcModel.Open(new StringReader(model.ToStepString())));

        int Section(double y)
        {
            int parentPlacement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(offset, y)},$)");
            int parent = body.Add($"IFCISHAPEPROFILEDEF(.AREA.,$,#{parentPlacement},8.,4.,{StepBody.Real(web)},0.5,{(radius == 0 ? "$" : StepBody.Real(radius))},$,$)");
            return body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        }

        int Map(int source, string sourceType, double x, bool reflectAndScale)
        {
            int rep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','{sourceType}',(#{source}))");
            int mapOrigin = reflectAndScale ? body.Axis(new(0, 2, 0), IfcVector3.UnitZ) : 6;
            int map = body.Add($"IFCREPRESENTATIONMAP(#{mapOrigin},#{rep})");
            int origin = body.Point(reflectAndScale ? 2 * x : x, 0, 0);
            int target = reflectAndScale
                ? body.Add($"IFCCARTESIANTRANSFORMATIONOPERATOR3DNONUNIFORM($,#{body.Direction(0, -1, 0)},#{origin},2.,$,1.,1.)")
                : body.Add($"IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#{origin},1.,$)");
            return body.Add($"IFCMAPPEDITEM(#{map},#{target})");
        }

        void Check(IfcModel imported)
        {
            Assert.Empty(imported.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(imported));
            double xScale = wrapper == "mapped-boolean" ? 2 : 1;
            double ySign = wrapper == "mapped-boolean" ? -1 : 1;
            double yOffset = wrapper == "mapped-boolean" ? 18 : wrapper == "map" ? 20 : 0;
            double minY = yOffset - (wrapper == "mapped-boolean" ? 11 : 2);
            double maxY = yOffset + (wrapper == "mapped-boolean" ? 2 : composite ? 12 : boolean ? 11 : 2);
            GeometryItemFile.AssertBox(mesh, new(xScale * (sweepX - 4), minY, 0), new(xScale * (sweepX + 4), maxY, 3));
            Assert.Equal(xScale * ((composite ? 2 : 1) * (8 + 3 * web + 4 * radius * radius * (1 - 16 * Math.Sin(Math.PI / 64))) * 3 + (boolean ? 12 : 0)),
                GeometryItemFile.SignedVolume(mesh), 9);
            GeometryItemFile.AssertClosed(mesh);
            foreach (double x in new[] { (sweepX - web / 2) * xScale, (sweepX + web / 2) * xScale })
            foreach (double y in composite ? new[] { -1.5 + radius, 1.5 - radius, 8.5 + radius, 11.5 - radius } : new[] { -1.5 + radius, 1.5 - radius })
            {
                Assert.Contains(new IfcVector3(x, yOffset + ySign * y, 0), mesh.Vertices);
                Assert.Contains(new IfcVector3(x, yOffset + ySign * y, 3), mesh.Vertices);
            }
        }
    }

    [Theory]
    [InlineData(0, 1.5, false)]
    [InlineData(9007199254740992d, 1.5, false)]
    [InlineData(9007199254740992d, 1.5, true)]
    [InlineData(9007199254740992d, 2, false)]
    [InlineData(9007199254740992d, 2, true)]
    public void ImportAndReopen_CompareCompositeGapBeforeAddingTheChildOrigins(double offset, double width, bool reverse)
    {
        var body = new StepBody();
        int first = Section(offset), second = Section(offset - 2);
        int composite = body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{(reverse ? second : first)},#{(reverse ? first : second)}),$)");
        int position = body.Axis(new(offset, 0, 0), IfcVector3.UnitZ);
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{composite},#{position},#{body.Direction(0, 0, 1)},3.)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", sweep);
        if (width == 2)
        {
            Assert.Null(GeometryItemFile.Mesh(model));
            Assert.Contains(model.SkippedRepresentationItems, item => item.ItemId == sweep);
            return;
        }

        Check(model);
        Check(IfcModel.Open(new StringReader(model.ToStepString())));

        int Section(double x)
        {
            int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(x, 0)},$)");
            int parent = body.Add($"IFCISHAPEPROFILEDEF(.AREA.,$,#{placement},{StepBody.Real(width)},4.,0.5,0.5,$,$,$)");
            return body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        }

        static void Check(IfcModel imported)
        {
            Assert.Empty(imported.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(imported));
            GeometryItemFile.AssertBox(mesh, new(-0.75, -2, 0), new(2.75, 2, 3));
            Assert.Equal(0.5, mesh.Vertices.Where(p => p.X > 1).Min(p => p.X) -
                mesh.Vertices.Where(p => p.X < 1).Max(p => p.X));
            Assert.Equal(18, GeometryItemFile.SignedVolume(mesh), 9);
            GeometryItemFile.AssertClosed(mesh);
        }
    }

    [Theory]
    [InlineData(1.5)]
    [InlineData(2)]
    public void Import_CompareRelativeISectionBoundsAgainstAnAbsoluteRectangle(double width)
    {
        const double offset = 9007199254740992;
        var body = new StepBody();
        int parentPlacement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(offset, 0)},$)");
        int parent = body.Add($"IFCISHAPEPROFILEDEF(.AREA.,$,#{parentPlacement},{StepBody.Real(width)},4.,0.5,0.5,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int rectanglePlacement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-offset + 3, 0)},$)");
        int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{rectanglePlacement},4.,2.)");
        int composite = body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{rectangle},#{mirrored}),$)");
        int position = body.Axis(new(offset, 0, 0), IfcVector3.UnitZ);
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{composite},#{position},#{body.Direction(0, 0, 1)},3.)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", sweep);
        if (width == 2)
        {
            Assert.Null(GeometryItemFile.Mesh(model));
            Assert.Contains(model.SkippedRepresentationItems, item => item.ItemId == sweep);
            return;
        }
        Assert.Empty(model.RepresentationImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        Assert.Contains(new IfcVector3(0.75, -2, 0), mesh.Vertices);
        Assert.Contains(new IfcVector3(1, -1, 0), mesh.Vertices);
        Assert.Equal(33, GeometryItemFile.SignedVolume(mesh), 9);
        GeometryItemFile.AssertClosed(mesh);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportAndReopen_ApplySmallSweepRotationToEveryCorner(bool composite)
    {
        const double slope = 5e-10;
        var control = Open(0);
        var rotated = Open(slope);
        CompareCorners(control, rotated);
        CompareCorners(IfcModel.Open(new StringReader(control.ToStepString())),
            IfcModel.Open(new StringReader(rotated.ToStepString())));

        IfcModel Open(double refY)
        {
            var body = new StepBody();
            int parentPlacement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(6400000, 0)},$)");
            int parent = body.Add($"IFCISHAPEPROFILEDEF(.AREA.,$,#{parentPlacement},8.,4.,0.5,0.5,$,$,$)");
            int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
            int profile = composite ? Composite(body, mirrored) : mirrored;
            int direction = body.Direction(0, 0, 1);
            int frame = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(0, 0, 0)},#{direction},#{body.Direction(1, refY, 0)})");
            int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{frame},#{direction},3.)");
            return GeometryItemFile.Open("IFC4", body, "SweptSolid", sweep);
        }

        static void CompareCorners(IfcModel control, IfcModel rotated)
        {
            Assert.Empty(control.RepresentationImportWarnings);
            Assert.Empty(rotated.RepresentationImportWarnings);
            var original = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(control));
            var turned = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(rotated));
            Assert.Equal(original.Vertices.Count, turned.Vertices.Count);
            foreach (var p in original.Vertices)
            {
                // cos(theta) rounds to 1; sin(theta) rounds to the direction's slope.
                var expected = new IfcVector3(p.X - p.Y * slope, p.Y + p.X * slope, p.Z);
                Assert.Contains(turned.Vertices, q => (expected - q).Length < 1e-8);
            }
        }
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(1e-12, false)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(1e-12, true)]
    [InlineData(0, true)]
    public void ImportAndReopen_UseTheNonzeroSweepReferenceProjection(double refY, bool composite)
    {
        var body = new StepBody();
        int parent = body.Add("IFCISHAPEPROFILEDEF(.AREA.,$,$,8.,4.,0.5,0.5,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int profile = composite ? Composite(body, mirrored, 20) : mirrored;
        int z = body.Direction(0, 0, 1);
        int frame = body.Add($"IFCAXIS2PLACEMENT3D(#5,#{z},#{body.Direction(0, refY, 2)})");
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{frame},#{z},3.)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", sweep);
        if (refY == 0)
        {
            Assert.Null(GeometryItemFile.Mesh(model));
            Assert.Contains(model.SkippedRepresentationItems, item => item.ItemId == sweep);
            return;
        }

        Check(model);
        Check(IfcModel.Open(new StringReader(model.ToStepString())));

        void Check(IfcModel imported)
        {
            Assert.Empty(imported.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(imported));
            GeometryItemFile.AssertBox(mesh, new(-2, -4, 0), new(2, composite ? 21 : 4, 3));
            Assert.Contains(new IfcVector3(1.5, 0.25, 0), mesh.Vertices);
        }
    }

    [Theory]
    [InlineData(false, false, -1)]
    [InlineData(false, false, 0)]
    [InlineData(false, false, 1)]
    [InlineData(false, false, 2)]
    [InlineData(false, false, 3)]
    [InlineData(false, true, 3)]
    [InlineData(true, false, 0)]
    [InlineData(true, false, 3)]
    public void ImportAndReopen_MirroredSweepPlacementAcceptsPrintSeparators(bool composite, bool omitReference, int decoratedSlot)
    {
        var body = new StepBody();
        int parent = body.Add("IFCISHAPEPROFILEDEF(.AREA.,$,$,8.,4.,0.5,0.5,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int profile = composite ? Composite(body, mirrored, 20) : mirrored;
        int location = body.Point(10, 20, 30);
        int z = body.Direction(0, 0, 1);
        int y = body.Direction(0, 1, 0);
        int axis = decoratedSlot == 2 ? body.Direction(0, 0, -1) : z;
        int placement = body.Add($"IFCAXIS2PLACEMENT3D({Decorate(1, $"#{location}")}," +
            $"{Decorate(2, omitReference ? "$" : $"#{axis}")},{Decorate(3, omitReference ? "$" : $"#{y}")})");
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},{Decorate(0, $"#{placement}")},#{z},5.)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", sweep);

        Check(model);
        Check(IfcModel.Open(new StringReader(model.ToStepString())));

        string Decorate(int slot, string token) => slot == decoratedSlot ? @"\N\" + token : token;

        void Check(IfcModel imported)
        {
            Assert.Empty(imported.SkippedRepresentationItems);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(imported));
            var min = omitReference ? new IfcVector3(6, 18, 30) : new IfcVector3(8, 16, decoratedSlot == 2 ? 25 : 30);
            var max = omitReference ? new IfcVector3(14, 22, 35) : new IfcVector3(12, composite ? 41 : 24, decoratedSlot == 2 ? 30 : 35);
            GeometryItemFile.AssertBox(mesh, min, max);
            Assert.Equal(composite ? 67.5 : 47.5, GeometryItemFile.SignedVolume(mesh), 9);
            GeometryItemFile.AssertClosed(mesh);
        }
    }

    [Theory]
    [InlineData("IFC4", "3.,4.,0.5,0.5,1.251,$,$", "*")]
    [InlineData("IFC4", "3.,4.,0.5,0.5,-0.25,$,$", "*")]
    [InlineData("IFC4", "3.,4.,0.5,0.5,1.E-12,$,$", "*")]
    [InlineData("IFC4", "3.,4.,0.5,0.5,$,0.1,$", "*")]
    [InlineData("IFC4", "3.,4.,0.5,0.5,$,$,0.1", "*")]
    [InlineData("IFC4", "3.,4.,3.,0.5,$,$,$", "*")]
    [InlineData("IFC4", "3.,4.,0.,0.5,$,$,$", "*")]
    [InlineData("IFC4", "3.,4.,0.5,2.,$,$,$", "*")]
    [InlineData("IFC4", "3.,4.,0.5,0.,$,$,$", "*")]
    [InlineData("IFC4", "3.,$,0.5,0.5,$,$,$", "*")]
    [InlineData("IFC4", "3.,4.,0.5,0.5,$,$", "*")]
    [InlineData("IFC4", "3.,4.,0.5,0.5,$,$,$", "$")]
    [InlineData("IFC2X3", "3.,4.,0.5,0.5,$", "*")]
    public void Import_RejectsUnsupportedOrInvalidMirroredISections(string schema, string dimensions, string operation)
    {
        foreach (bool composite in new[] { false, true })
        {
            var body = new StepBody();
            int mirrored = MirroredISection(body, dimensions, operation);
            var model = GeometryItemFile.Open(schema, body, "SweptSolid", Sweep(body, composite ? Composite(body, mirrored) : mirrored));
            Assert.Null(GeometryItemFile.Mesh(model));
            Assert.NotEmpty(model.RepresentationImportWarnings);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Import_RejectsInvalidISectionParentPlacement(bool threeDimensional)
    {
        foreach (bool composite in new[] { false, true })
        {
            var body = new StepBody();
            int placement = threeDimensional ? 6 :
                body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(100, 10)},#{body.Add("IFCDIRECTION((0.,0.))")})");
            int parent = body.Add($"IFCISHAPEPROFILEDEF(.AREA.,$,#{placement},3.,4.,0.5,0.5,$,$,$)");
            int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
            var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", Sweep(body, composite ? Composite(body, mirrored) : mirrored));
            Assert.Null(GeometryItemFile.Mesh(model));
            Assert.NotEmpty(model.RepresentationImportWarnings);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Import_MappedISectionRetainsGeometryAndRejectsCollapsedPlacement(bool composite)
    {
        foreach (bool collapsed in new[] { false, true })
        {
            var body = new StepBody();
            int mirrored = MirroredISection(body);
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
                GeometryItemFile.AssertBox(mesh, new(107.5, -72.4, 4), composite ? new(121, 28, 7) : new(112.5, -67.6, 7));
                Assert.Equal(composite ? 25.5 : 13.5, GeometryItemFile.SignedVolume(mesh), 8);
                GeometryItemFile.AssertClosed(mesh);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Import_MirroredISectionSurvivesBooleanUnionInEitherOperand(bool swap)
    {
        var body = new StepBody();
        int mirrored = MirroredISection(body);
        int sweep = Sweep(body, mirrored);
        int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-3, 0)},$)");
        int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,'Post',#{placement},2.,2.)");
        int box = Sweep(body, rectangle);
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{(swap ? box : sweep)},#{(swap ? sweep : box)})");
        var model = GeometryItemFile.Open("IFC4", body, "CSG", union);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        Assert.Empty(model.RepresentationImportWarnings);
        GeometryItemFile.AssertBox(mesh, new(7.5, -72.4, 4), new(21, 28, 7));
        Assert.Equal(25.5, GeometryItemFile.SignedVolume(mesh), 8);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9007199254740992d)]
    public void ImportAndReopen_RebaseTheHalfSpaceWithTheMirroredOperand(double offset)
    {
        var body = new StepBody();
        int parentPlacement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(offset, 0)},$)");
        int parent = body.Add($"IFCISHAPEPROFILEDEF(.AREA.,$,#{parentPlacement},8.,4.,0.5,0.5,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#6,#{body.Direction(0, 0, 1)},3.)");
        int plane = body.Add($"IFCPLANE(#{body.Axis(new(-offset, 0, 0), IfcVector3.UnitX)})");
        int halfSpace = body.Add($"IFCHALFSPACESOLID(#{plane},.F.)");
        int clip = body.Add($"IFCBOOLEANCLIPPINGRESULT(.DIFFERENCE.,#{sweep},#{halfSpace})");
        int placement = body.Axis(new(offset, 0, 0), IfcVector3.UnitZ);
        var model = GeometryItemFile.OpenPlaced("IFC4", body, "Clipping", placement, clip);
        Check(model);
        Check(IfcModel.Open(new StringReader(model.ToStepString())));

        static void Check(IfcModel imported)
        {
            Assert.Empty(imported.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(imported));
            GeometryItemFile.AssertBox(mesh, new(-4, -2, 0), new(0, 2, 3));
            Assert.Equal(14.25, GeometryItemFile.SignedVolume(mesh), 9);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Import_ReusedMapKeepsStaticItemsButChecksTheISectionAtEachPlacement(bool collapsedFirst)
    {
        const double offset = 9007199254740992;
        var body = new StepBody();
        int parentPlacement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(offset, 0)},$)");
        int parent = body.Add($"IFCISHAPEPROFILEDEF(.AREA.,$,#{parentPlacement},8.,4.,0.5,0.5,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#6,#{body.Direction(0, 0, 1)},3.)");
        string x = StepBody.Real(-offset), x4 = StepBody.Real(-offset + 4);
        int points = body.Add($"IFCCARTESIANPOINTLIST3D((({x},20.,0.),({x4},20.,0.),({x},24.,0.),({x},20.,4.)))");
        int tetrahedron = body.Add($"IFCTRIANGULATEDFACESET(#{points},$,.T.,((1,3,2),(1,2,4),(2,3,4),(3,1,4)),$)");
        int rep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','SolidModel',(#{sweep},#{tetrahedron}))");
        int map = body.Add($"IFCREPRESENTATIONMAP(#6,#{rep})");
        int target = body.Add("IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#5,1.,$)");
        int item = body.Add($"IFCMAPPEDITEM(#{map},#{target})");
        int frame = body.Axis(new(offset, 0, 0), IfcVector3.UnitZ);
        int otherPlacement = body.Add($"IFCLOCALPLACEMENT($,#{(collapsedFirst ? frame : 6)})");
        int otherRep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','MappedRepresentation',(#{item}))");
        int otherShape = body.Add($"IFCPRODUCTDEFINITIONSHAPE($,$,(#{otherRep}))");
        body.Add($"IFCBUILDINGELEMENTPROXY('2YvctVUKr0kugbFTf53O9L',$,'Other',$,$,#{otherPlacement},#{otherShape},$,$)");
        var model = GeometryItemFile.OpenPlaced("IFC4", body, "MappedRepresentation", collapsedFirst ? 6 : frame, item);

        var valid = Assert.Single(model.AllElements, element => element.Name == (collapsedFirst ? "Other" : "Item"));
        var collapsed = Assert.Single(model.AllElements, element => element.Name != valid.Name);
        var mesh = Assert.IsType<IfcMesh>(valid.Mesh);
        GeometryItemFile.AssertBox(mesh, new(-4, -2, 0), new(4, 24, 4));
        Assert.Contains(new IfcVector3(0.25, 1.5, 3), mesh.Vertices);
        Assert.Contains(new IfcVector3(4, 20, 0), mesh.Vertices);
        Assert.Equal(48, mesh.TriangleCount);
        var surviving = Assert.IsType<IfcMesh>(collapsed.Mesh);
        Assert.Equal(4, surviving.TriangleCount);
        Assert.Contains(new IfcVector3(-offset + 4, 20, 0), surviving.Vertices);
        var skipped = Assert.Single(model.SkippedRepresentationItems);
        Assert.Equal(collapsed.Name, skipped.ElementName);
        Assert.Equal(sweep, skipped.ItemId);
        Assert.Contains("collapsed", skipped.Reason);
    }

    [Fact]
    public void Import_TouchingMirroredISectionRejectsWholeComposite()
    {
        var body = new StepBody();
        int mirrored = MirroredISection(body);
        int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-100, 10)},$)");
        int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,'Overlap',#{placement},2.,2.)");
        int composite = body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{rectangle},#{mirrored}),$)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", Sweep(body, composite));
        Assert.Null(GeometryItemFile.Mesh(model));
        Assert.NotEmpty(model.RepresentationImportWarnings);
    }

    [Fact]
    public void Import_CollapsedDirectMirroredISectionReportsTheSweep()
    {
        var body = new StepBody();
        int mirrored = MirroredISection(body);
        int direction = body.Direction(0, 0, 1);
        int frame = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(1152921504606846976, 30, 4)},#{direction},#{body.Direction(0, 1, 0)})");
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#{frame},#{direction},3.)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", sweep);
        Assert.Null(GeometryItemFile.Mesh(model));
        Assert.Contains(model.SkippedRepresentationItems, skipped => skipped.ItemId == sweep &&
            skipped.Reason.Contains("mirrored I-section extrusion collapsed", StringComparison.Ordinal));
    }

    private static int MirroredISection(StepBody body, string dimensions = "3.,4.,0.5,0.5,$,$,$", string operation = "*")
    {
        int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(100, 10)},#{body.Add("IFCDIRECTION((0.8,0.6))")})");
        int parent = body.Add($"IFCISHAPEPROFILEDEF(.AREA.,'ISection',#{placement},{dimensions})");
        return body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,'Mirror',#{parent},{operation},$)");
    }

    private static int Composite(StepBody body, int mirrored, double postX = -3)
    {
        int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(postX, 0)},$)");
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
