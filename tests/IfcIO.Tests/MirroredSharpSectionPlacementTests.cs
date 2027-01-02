using IfcIO.Geometry;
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
}
