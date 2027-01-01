using IfcIO.Geometry;
using Xunit;

namespace IfcIO.Tests;

public class MirroredRectangleProfileTests
{
    [Theory]
    [InlineData("IFC4", false)]
    [InlineData("IFC4", true)]
    [InlineData("IFC4X3_ADD2", false)]
    [InlineData("IFC4X3_ADD2", true)]
    public void Import_ReflectsPlacedCornersBeforeSweep(string schema, bool composite)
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
            Assert.Equal(composite ? 44 : 40, GeometryItemFile.SignedVolume(mesh), 8);
            // (3,4)/5 parent X axis, then negate placed X, then rotate 90 degrees.
            foreach (double u in new[] { -2.5, 2.5 })
            foreach (double v in new[] { -1.0, 1.0 })
            foreach (double z in new[] { 0.0, 4.0 })
            {
                var expected = new IfcVector3(-3 - .8 * u - .6 * v, -9 - .6 * u + .8 * v, z);
                Assert.Contains(mesh.Vertices, p => (p - expected).Length < 1e-9);
            }
        }
    }

    [Fact]
    public void Import_OmittedPositionUsesCentredRectangle()
    {
        var model = Read("IFC4", false, position: "$");
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        Assert.Contains(mesh.Vertices, p => (p - new IfcVector3(-1, 2.5, 4)).Length < 1e-9);
        Assert.Equal(40, GeometryItemFile.SignedVolume(mesh), 8);
    }

    [Theory]
    [InlineData("IFC2X3", "5.,2.", null)]
    [InlineData("IFC4", "0.,2.", null)]
    [InlineData("IFC4", "5.,-2.", null)]
    [InlineData("IFC4", "5.,$", null)]
    [InlineData("IFC4", "5.", null)]
    [InlineData("IFC4X3_ADD2", "5.,2.,1.", null)]
    [InlineData("IFC4", "5.,2.", "#6")] // 3D placement
    [InlineData("IFC4", "5.,2.", "$")] // overlaps the other child
    public void Import_RejectsEntireInvalidComposite(string schema, string dimensions, string? position)
    {
        var model = Read(schema, true, dimensions, position);
        Assert.Null(GeometryItemFile.Mesh(model));
        Assert.NotEmpty(model.RepresentationImportWarnings);
    }

    [Theory]
    [InlineData(false, 9007199254740992.0)]
    [InlineData(false, 9007199254740996.0)]
    [InlineData(true, 9007199254740992.0)]
    [InlineData(true, 9007199254740996.0)]
    public void Import_KeepsPlacedCornersAtLargeProductOffset(bool composite, double productX)
    {
        // The reflected centre is at X = 1 m, so the corner planes are productX and productX + 2.
        var model = ReadAtProduct(composite, productX);
        Check(model);
        if (!composite) Check(IfcModel.Open(new StringReader(model.ToStepString())));

        void Check(IfcModel imported)
        {
            Assert.Empty(imported.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(imported));
            GeometryItemFile.AssertClosed(mesh);
            Assert.Equal(composite ? 16 : 8, mesh.Vertices.Count);
            foreach (double x in new[] { productX, productX + 2 })
            foreach (double y in new[] { -1.0, 1.0 })
            foreach (double z in new[] { 0.0, 4.0 })
                Assert.Contains(mesh.Vertices, p => p.X == x && p.Y == y && p.Z == z);
            if (!composite)
                Assert.Equal(16, VolumeAbout(mesh, new IfcVector3(productX, 0, 0)), 8);
        }
    }

    [Fact]
    public void Import_MapsMirroredRectangleWithCancellingLargeOffsets()
    {
        // Parent at 2^53 - 1 m and sweep at 2^53 m leave a 1 m source offset after reflection; the map
        // scales it by 1.5, so the 4 m wide rectangle spans X = -1.5 m to 4.5 m.
        var body = new StepBody();
        int axis = body.Add("IFCDIRECTION((1.,0.))");
        int frame = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(9007199254740991.0, 0)},#{axis})");
        int parent = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{frame},4.,2.)");
        int profile = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int z = body.Direction(0, 0, 1);
        int sweepFrame = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(9007199254740992.0, 0, 0)},#{z},#{body.Direction(1, 0, 0)})");
        int solid = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{sweepFrame},#{z},4.)");
        int rep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','SweptSolid',(#{solid}))");
        int mapOrigin = body.Add("IFCAXIS2PLACEMENT3D(#5,$,$)");
        int map = body.Add($"IFCREPRESENTATIONMAP(#{mapOrigin},#{rep})");
        int op = body.Add("IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#5,1.5,$)");
        int mapped = body.Add($"IFCMAPPEDITEM(#{map},#{op})");
        var model = GeometryItemFile.OpenPlaced("IFC4", body, "MappedRepresentation", 6, mapped);
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(model));
        GeometryItemFile.AssertClosed(mesh);
        GeometryItemFile.AssertBox(mesh, new IfcVector3(-1.5, -1.5, 0), new IfcVector3(4.5, 1.5, 6));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    [InlineData(false, 3)]
    [InlineData(true, 3)]
    public void Import_KeepsCentredCornersThroughCancellingPlacementChain(bool composite, int chainCase)
    {
        static double P(int power) => Math.ScaleB(1, power);
        // First chain: 2^108 - 2^54 - 2^108 = -2^54 and the sweep adds +2^54, so the centred section lands
        // on the world origin.
        // Split origin: the chain sums to 2^54 - 1 while plain addition gives 2^53 - 1, and the sweep adds
        // -2^54, so the section is centred at X = -1. No single double holds 2^54 - 1.
        // The last two chains need three distinct magnitudes before cancellation exposes the smallest.
        (double[] chain, double sweepX, double centreX) offsets = chainCase switch
        {
            0 => ([P(108), -P(54), -P(108)], P(54), 0),
            1 => ([P(53), P(106), -P(106), P(53), -1], -P(54), -1),
            2 => ([P(54), 1, P(106), P(106), -P(108), -1], P(107) - P(54), 0),
            _ => ([P(54), -P(162), P(216), -P(162), -P(54)], P(163) - P(216), 0),
        };
        var (chain, sweepX, centreX) = offsets;
        bool trapezium = chainCase == 3;
        var body = new StepBody();
        int parent = body.Add(trapezium ? "IFCTRAPEZIUMPROFILEDEF(.AREA.,$,$,2.,1.,2.,0.5)"
            : "IFCRECTANGLEPROFILEDEF(.AREA.,$,$,2.,2.)");
        int profile = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        if (composite)
        {
            // The other child sits well away from the mirrored rectangle in the section plane.
            int otherFrame = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-5, 0)},$)");
            int other = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{otherFrame},1.,1.)");
            profile = body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{profile},#{other}),$)");
        }
        int z = body.Direction(0, 0, 1);
        int sweepAxis = body.Axis(new IfcVector3(sweepX, 0, 0), IfcVector3.UnitZ);
        int solid = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{sweepAxis},#{z},4.)");
        string parentPlacement = "$";
        int placement = 0;
        foreach (double x in chain)
        {
            placement = body.Add($"IFCLOCALPLACEMENT({parentPlacement},#{body.Axis(new IfcVector3(x, 0, 0), IfcVector3.UnitZ)})");
            parentPlacement = $"#{placement}";
        }
        var model = GeometryItemFile.OpenWithPlacementChain("IFC4", body, "SweptSolid", placement, solid);
        Check(model);
        Check(IfcModel.Open(new StringReader(model.ToStepString())));

        void Check(IfcModel imported)
        {
            Assert.Empty(imported.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(imported));
            GeometryItemFile.AssertClosed(mesh);
            GeometryItemFile.AssertBox(mesh, new IfcVector3(centreX + (composite ? -5.5 : -1), -1, 0),
                new IfcVector3(centreX + 1, 1, 4));
            Assert.Equal(composite ? 16 : 8, mesh.Vertices.Count);
            foreach (double y in new[] { -1.0, 1.0 })
            foreach (double sign in new[] { -1.0, 1.0 })
            foreach (double z in new[] { 0.0, 4.0 })
                Assert.Contains(new IfcVector3(centreX + sign * (trapezium && y > 0 ? 0.5 : 1), y, z), mesh.Vertices);
            Assert.Equal((trapezium ? 12 : 16) + (composite ? 4 : 0), GeometryItemFile.SignedVolume(mesh), 8);
        }
    }

    private static double VolumeAbout(IfcMesh mesh, IfcVector3 origin)
    {
        double sum = 0;
        for (int i = 0; i + 2 < mesh.Indices.Count; i += 3)
        {
            // Subtracting the large origin first keeps the volume terms small and exact.
            var a = mesh.Vertices[mesh.Indices[i]] - origin;
            var b = mesh.Vertices[mesh.Indices[i + 1]] - origin;
            var c = mesh.Vertices[mesh.Indices[i + 2]] - origin;
            sum += IfcVector3.Dot(a, IfcVector3.Cross(b, c)) / 6.0;
        }
        return sum;
    }

    private static IfcModel ReadAtProduct(bool composite, double productX)
    {
        var body = new StepBody();
        int axis = body.Add("IFCDIRECTION((1.,0.))");
        int frame = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-1, 0)},#{axis})");
        int parent = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{frame},2.,2.)");
        int profile = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        if (composite)
        {
            // The other child sits well away from the mirrored rectangle in the section plane.
            int otherFrame = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-5, 0)},$)");
            int other = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{otherFrame},1.,1.)");
            profile = body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{profile},#{other}),$)");
        }
        int z = body.Direction(0, 0, 1);
        int sweepFrame = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(0, 0, 0)},#{z},#{body.Direction(1, 0, 0)})");
        int solid = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{sweepFrame},#{z},4.)");
        int placement = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(productX, 0, 0)},$,$)");
        return GeometryItemFile.OpenPlaced("IFC4", body, "SweptSolid", placement, solid);
    }

    private static IfcModel Read(string schema, bool composite, string dimensions = "5.,2.", string? position = null)
    {
        var body = new StepBody();
        int axis = body.Add("IFCDIRECTION((3.,4.))");
        int frame = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(9, 3)},#{axis})");
        position ??= $"#{frame}";
        int parent = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,{position},{dimensions})");
        int profile = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        if (composite)
        {
            int other = body.Add("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,1.,1.)");
            profile = body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{profile},#{other}),$)");
        }
        int z = body.Direction(0, 0, 1);
        int sweepFrame = body.Add($"IFCAXIS2PLACEMENT3D(#5,#{z},#{body.Direction(0, 1, 0)})");
        int solid = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{sweepFrame},#{z},4.)");
        return GeometryItemFile.Open(schema, body, "SweptSolid", solid);
    }
}
