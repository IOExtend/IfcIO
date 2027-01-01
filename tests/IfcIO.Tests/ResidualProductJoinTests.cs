using IfcIO.Geometry;
using Xunit;

namespace IfcIO.Tests;

/// <summary>
/// Items of one body share a product frame. With a 2^53 ancestor the product origin rounds, so both the
/// composed mirrored section and an ordinary rectangle must carry the same residual to keep their join.
/// </summary>
public class ResidualProductJoinTests
{
    private const double Offset = 9007199254740992; // 2^53

    [Theory]
    [InlineData("IFC4")]
    [InlineData("IFC4X3_ADD2")]
    public void MirroredTrapeziumAndRectangle_MeetAtTheSameEdgeAtLargeOffset(string schema)
    {
        var expected = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(Read(schema, 0)));
        var large = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(Read(schema, Offset)));

        // The trapezium's left edge is at -2.75 and the rectangle's right edge must coincide with it.
        Assert.Equal(-4.75, large.Vertices.Min(v => v.X), 9);
        Assert.Contains(large.Vertices, v => Math.Abs(v.X + 2.75) < 1e-9);
        Assert.Equal(expected.Vertices.Count, large.Vertices.Count);
        AssertSameVertices(expected, large);
    }

    [Theory]
    [InlineData("IFC4")]
    public void MirroredTrapeziumAndRectangle_JoinSurvivesExportAtLargeOffset(string schema)
    {
        var model = Read(schema, Offset);
        var reopened = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(IfcModel.Open(new StringReader(model.ToStepString()))));
        Assert.Equal(-4.75, reopened.Vertices.Min(v => v.X), 9);
        Assert.Contains(reopened.Vertices, v => Math.Abs(v.X + 2.75) < 1e-9);
        AssertSameVertices(Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(Read(schema, 0))), reopened);
    }

    private static void AssertSameVertices(IfcMesh expected, IfcMesh actual)
    {
        foreach (var point in expected.Vertices)
            Assert.Contains(actual.Vertices, other => (other - point).Length < 1e-9);
        foreach (var point in actual.Vertices)
            Assert.Contains(expected.Vertices, other => (other - point).Length < 1e-9);
    }

    // The trapezium is mirrored about a pivot at the ancestor offset; the rectangle's sweep is translated back by
    // the same amount, so both sit at the same world coordinates with or without the large offset.
    private static IfcModel Read(string schema, double offset)
    {
        var body = new StepBody();
        int position = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(offset, 0)},$)");
        int parent = body.Add($"IFCTRAPEZIUMPROFILEDEF(.AREA.,$,#{position},6.,2.,4.,1.5)");
        int profile = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int trapezium = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{body.Axis(IfcVector3.Zero, IfcVector3.UnitZ)},#{body.Direction(0, 0, 1)},3.)");

        int rectanglePosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-4, 0)},$)");
        int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{rectanglePosition},2.,2.)");
        int rectangleSweep = body.Add($"IFCEXTRUDEDAREASOLID(#{rectangle},#{body.Axis(new IfcVector3(-offset, 0, 0), IfcVector3.UnitZ)},#{body.Direction(0, 0, 1)},3.)");

        int ancestor = body.Add($"IFCLOCALPLACEMENT($,#{body.Axis(new IfcVector3(offset, 0, 0), IfcVector3.UnitZ)})");
        int placement = body.Add($"IFCLOCALPLACEMENT(#{ancestor},#{body.Axis(new IfcVector3(0.25, 0, 0), IfcVector3.UnitZ)})");
        return GeometryItemFile.OpenWithPlacementChain(schema, body, "SweptSolid", placement, trapezium, rectangleSweep);
    }
}
