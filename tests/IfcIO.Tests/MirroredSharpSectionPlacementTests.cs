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
}
