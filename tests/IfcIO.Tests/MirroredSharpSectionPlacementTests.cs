using IfcIO.Geometry;
using IfcIO.Patch;
using Xunit;

namespace IfcIO.Tests;

public class MirroredSharpSectionPlacementTests
{
    [Theory]
    [InlineData("IFC4", false, false)]
    [InlineData("IFC4", false, true)]
    [InlineData("IFC4", true, false)]
    [InlineData("IFC4", true, true)]
    [InlineData("IFC4X3_ADD2", false, false)]
    [InlineData("IFC4X3_ADD2", false, true)]
    [InlineData("IFC4X3_ADD2", true, false)]
    [InlineData("IFC4X3_ADD2", true, true)]
    public void Import_CancelsOffsetsBeforePlacingSharpCorners(string schema, bool tee, bool composite)
    {
        const double offset = 4503599627370496;
        var body = new StepBody();
        int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(offset, 0)},$)");
        int parent = body.Add(tee
            ? $"IFCTSHAPEPROFILEDEF(.AREA.,$,#{placement},4.,3.,0.5,0.5,0.,$,$,$,$)"
            : $"IFCLSHAPEPROFILEDEF(.AREA.,$,#{placement},4.,3.,0.5,$,$,$)");
        int profile = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        if (composite)
        {
            int centre = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-offset, 10)},$)");
            int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{centre},2.,2.)");
            profile = body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{rectangle},#{profile}),$)");
        }
        int axis = body.Direction(0, 0, 1);
        int frame = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(offset, 0, 0)},#{axis},$)");
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{frame},#{axis},3.)");
        var model = GeometryItemFile.Open(schema, body, "SweptSolid", sweep);
        Check(model);
        if (schema == "IFC4") Check(IfcModel.Open(new StringReader(model.ToStepString())));

        void Check(IfcModel result)
        {
            Assert.Empty(result.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(result));
            GeometryItemFile.AssertClosed(mesh);
            GeometryItemFile.AssertBox(mesh, new(-1.5, -2, 0), new(1.5, composite ? 11 : 2, 3));
            Assert.Equal((tee ? 16 : 12) + (composite ? 8 : 0), mesh.Vertices.Count);
            Assert.Equal(composite ? 21.75 : 9.75, GeometryItemFile.SignedVolume(mesh), 8);
            var corner = tee ? new IfcVector3(.25, -2, 0) : new IfcVector3(1, -1.5, 0);
            Assert.Contains(mesh.Vertices, p => (p - corner).Length < 1e-9);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Union_PreservesNarrowLeafEvenWhenSubtreeBoundsOverlap(bool straddle)
    {
        var model = Union(5512345.678, nested: true, straddle: straddle);
        CheckVolume(model, straddle ? 33.7506 : 21.7506);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Union_ExactSharpOperandsCanScale(bool tee)
    {
        var model = Union(0, tee: tee);
        CheckVolume(model, 21.75);
        IfcPatch.ScaleModel(model, 2);
        CheckVolume(model, 174);
    }

    [Fact]
    public void Union_FilletStillRequiresCurvedOperandGuard()
    {
        var model = Union(0, radius: "0.1");
        Assert.NotNull(GeometryItemFile.Mesh(model));
        Assert.Throws<InvalidDataException>(() => IfcPatch.ScaleModel(model, 2));
    }

    private static void CheckVolume(IfcModel model, double volume)
    {
        Check(model);
        Check(IfcModel.Open(new StringReader(model.ToStepString())));

        void Check(IfcModel result)
        {
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(result));
            GeometryItemFile.AssertClosed(mesh);
            Assert.Equal(volume, GeometryItemFile.SignedVolume(mesh), 6);
        }
    }

    private static IfcModel Union(double x, bool nested = false, bool straddle = false, bool tee = true, string radius = "$")
    {
        var body = new StepBody();
        int axis = body.Direction(0, 0, 1);
        int parent = body.Add(tee
            ? $"IFCTSHAPEPROFILEDEF(.AREA.,$,$,4.,3.,0.5,0.5,{radius},$,$,$,$)"
            : "IFCLSHAPEPROFILEDEF(.AREA.,$,$,4.,3.,0.5,0.,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int square = body.Add("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,2.,2.)");
        int other = Sweep(square, x, 100);
        if (nested)
        {
            int narrow = body.Add("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,0.0001,2.)");
            other = Join(other, Sweep(narrow, 40, 100));
            if (straddle) other = Join(other, Sweep(square, x, -100));
        }
        return GeometryItemFile.Open("IFC4", body, "CSG", Join(Sweep(mirrored, x, 0), other));

        int Sweep(int profile, double px, double py) =>
            body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{body.Axis(new(px, py, 0), IfcVector3.UnitZ)},#{axis},3.)");
        int Join(int first, int second) => body.Add($"IFCBOOLEANRESULT(.UNION.,#{first},#{second})");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2251799813685248)]
    [InlineData(4503599627370496)]
    public void Intersection_CancelsProductTranslationBeforeClippingWeb(double x)
    {
        var body = new StepBody();
        int axis = body.Direction(0, 0, 1);
        int product = body.Axis(new(-x, 0, 0), IfcVector3.UnitZ);
        int parent = body.Add("IFCTSHAPEPROFILEDEF(.AREA.,$,$,4.,4.,0.5,1.,$,$,$,$,$)");
        int tee = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int box = body.Add("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,4.,6.)");
        int first = body.Add($"IFCEXTRUDEDAREASOLID(#{tee},#{body.Axis(new(x, 0, 0), IfcVector3.UnitZ)},#{axis},3.)");
        int second = body.Add($"IFCEXTRUDEDAREASOLID(#{box},#{body.Axis(new(x, -2, -1), IfcVector3.UnitZ)},#{axis},5.)");
        int intersection = body.Add($"IFCBOOLEANRESULT(.INTERSECTION.,#{first},#{second})");
        var model = GeometryItemFile.OpenPlaced("IFC4", body, "CSG", product, intersection);
        Assert.Empty(model.BooleanImportWarnings);
        CheckVolume(model, 4.5);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Union_StraddlingPatchesRequireClosedShells(bool closed)
    {
        var body = new StepBody();
        int profile = body.Add("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,4.,4.)");
        int box = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#6,#{body.Direction(0, 0, 1)},3.)");
        int points = body.Add("IFCCARTESIANPOINTLIST3D(((0.,-10.,0.),(1.,-10.,0.),(0.,-9.,0.),(0.,-10.,1.)," +
            "(0.,10.,0.),(1.,10.,0.),(0.,11.,0.),(0.,10.,1.)))");
        string faces = "(1,3,2),(1,2,4),(2,3,4),(5,7,6),(5,6,8),(6,7,8)";
        if (closed) faces += ",(3,1,4),(7,5,8)";
        int patches = body.Add($"IFCTRIANGULATEDFACESET(#{points},$,{(closed ? ".T." : ".F.")},({faces}),$)");
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{box},#{patches})");
        var model = GeometryItemFile.Open("IFC4", body, "CSG", union);
        if (closed) Assert.Empty(model.BooleanImportWarnings);
        else Assert.NotEmpty(model.BooleanImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        GeometryItemFile.AssertClosed(mesh);
        Assert.Equal(closed ? 20 : 12, mesh.Indices.Count / 3);
        Assert.Equal(closed ? 48 + 1.0 / 3 : 48, GeometryItemFile.SignedVolume(mesh), 8);
    }

    [Theory]
    [InlineData(2251799813685248, false)]
    [InlineData(4503599627370496, false)]
    [InlineData(2251799813685248, true)]
    public void Union_RegroupingDisjointBoxesPreservesClippedWeb(double x, bool remoteTee)
    {
        for (int group = 0; group < 3; group++)
        {
            foreach (bool swap in new[] { false, true })
            {
                var body = new StepBody();
                int product = body.Axis(new(-x, 0, 0), IfcVector3.UnitZ);
                int axis = body.Direction(0, 0, 1);
                int parent = body.Add("IFCISHAPEPROFILEDEF(.AREA.,$,$,4.,4.,0.5,0.5,$,$,$)");
                int section = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
                int clip = body.Add("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,4.,2.)");
                int box = body.Add("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,2.,2.)");
                int host = Sweep(section, x, 0, 0, 3);
                int cutter = Sweep(clip, x, 0, -1, 5);
                int web = body.Add($"IFCBOOLEANRESULT(.INTERSECTION.,#{host},#{cutter})");
                int a = Sweep(box, x + 32, 100, 0, 3);
                int remote = box;
                if (remoteTee)
                {
                    int tee = body.Add("IFCTSHAPEPROFILEDEF(.AREA.,$,$,4.,4.,1.,1.,$,$,$,$,$)");
                    remote = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{tee},*,$)");
                }
                int b = Sweep(remote, 0, 200, 0, 3);
                var (left, right) = group switch
                {
                    0 => (web, Join(a, b)),
                    1 => (Join(web, a), b),
                    _ => (Join(web, b), a),
                };
                int root = swap ? Join(right, left) : Join(left, right);
                var model = GeometryItemFile.OpenPlaced("IFC4", body, "CSG", product, root);
                Check(model);
                Check(IfcModel.Open(new StringReader(model.ToStepString())));

                int Sweep(int profile, double px, double py, double pz, int height) =>
                    body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{body.Axis(new(px, py, pz), IfcVector3.UnitZ)},#{axis},{height}.)");
                int Join(int first, int second) => body.Add($"IFCBOOLEANRESULT(.UNION.,#{first},#{second})");
            }
        }

        void Check(IfcModel result)
        {
            Assert.Empty(result.BooleanImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(result));
            GeometryItemFile.AssertClosed(mesh);
            var web = mesh.Vertices.Where(v => v.Y < 50).ToArray();
            Assert.Equal(-0.25, web.Min(v => v.X), 8);
            Assert.Equal(0.25, web.Max(v => v.X), 8);
            Assert.Equal(3, GeometryItemFile.SignedVolume(mesh, v => v.Y < 50), 8);
            Assert.Equal(12, GeometryItemFile.SignedVolume(mesh, v => v.Y > 50 && v.Y < 150), 8);
            // Sum the remote box around its own origin rather than subtracting huge volumes.
            var local = IfcTransform.Translation(new(x, -200, 0)).ApplyTo(mesh);
            Assert.Equal(remoteTee ? 21 : 12, GeometryItemFile.SignedVolume(local, v => v.Y > -50), 8);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Union_PartialCancellationPreservesNarrowSibling(bool tee, bool swap)
    {
        var body = new StepBody();
        int product = body.Axis(new(-3000000, 0, 0), IfcVector3.UnitZ);
        int axis = body.Direction(0, 0, 1);
        int parent = body.Add(tee
            ? "IFCTSHAPEPROFILEDEF(.AREA.,$,$,4.,4.,1.,1.,$,$,$,$,$)"
            : "IFCISHAPEPROFILEDEF(.AREA.,$,$,4.,4.,1.,1.,$,$,$)");
        int section = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int box = body.Add("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,0.0001,2.)");
        int a = body.Add($"IFCEXTRUDEDAREASOLID(#{section},#{body.Axis(new(5512345.678, 0, 0), IfcVector3.UnitZ)},#{axis},3.)");
        int b = body.Add($"IFCEXTRUDEDAREASOLID(#{box},#{body.Axis(new(40, 100, 0), IfcVector3.UnitZ)},#{axis},3.)");
        int root = body.Add($"IFCBOOLEANRESULT(.UNION.,#{(swap ? b : a)},#{(swap ? a : b)})");
        var model = GeometryItemFile.OpenPlaced("IFC4", body, "CSG", product, root);
        Check(model);
        Check(IfcModel.Open(new StringReader(model.ToStepString())));

        void Check(IfcModel result)
        {
            Assert.Empty(result.BooleanImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(result));
            GeometryItemFile.AssertClosed(mesh);
            var local = IfcTransform.Translation(new(2999960, -100, 0)).ApplyTo(mesh);
            Assert.Equal(0.0006, GeometryItemFile.SignedVolume(local, v => v.Y > -50), 8);
            Assert.Equal(tee ? 21 : 30, GeometryItemFile.SignedVolume(mesh, v => v.Y < 50), 6);
        }
    }
}
