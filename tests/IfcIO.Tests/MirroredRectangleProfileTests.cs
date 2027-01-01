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
