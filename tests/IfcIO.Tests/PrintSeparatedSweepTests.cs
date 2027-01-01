using Xunit;

namespace IfcIO.Tests;

/// <summary>Print separators around the area type and the sweep depth must not change the meaning of the sweep.</summary>
public class PrintSeparatedSweepTests
{
    [Theory]
    [InlineData(".AREA.", "\\N\\3.\\F\\")]
    [InlineData("\\N\\.AREA.\\F\\", "3.")]
    [InlineData("\\N\\.AREA.\\F\\", "\\N\\3.\\F\\")]
    public void StandaloneRectangle_ReadsPrintSeparatedAreaAndDepth(string area, string depth)
    {
        var body = new StepBody();
        int profile = Rectangle(body, area, 0);
        int sweep = Extrude(body, profile, depth);

        var mesh = GeometryItemFile.Mesh(GeometryItemFile.Open("IFC4", body, "SweptSolid", sweep));
        Assert.NotNull(mesh);
        GeometryItemFile.AssertClosed(mesh);
        Assert.Equal(12, GeometryItemFile.SignedVolume(mesh), 9);
    }

    [Theory]
    [InlineData(".AREA.", "\\N\\3.\\F\\")]
    [InlineData("\\N\\.AREA.\\F\\", "3.")]
    [InlineData("\\N\\.AREA.\\F\\", "\\N\\3.\\F\\")]
    public void Composite_ReadsPrintSeparatedAreaAndDepthOfCompositeAndChildren(string area, string depth)
    {
        var body = new StepBody();
        int first = Rectangle(body, area, 0);
        int second = Rectangle(body, area, 10);
        int composite = body.Add($"IFCCOMPOSITEPROFILEDEF({area},$,(#{first},#{second}),$)");
        int sweep = Extrude(body, composite, depth);

        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", sweep);
        Assert.Empty(model.RepresentationImportWarnings);
        var mesh = GeometryItemFile.Mesh(model);
        Assert.NotNull(mesh);
        GeometryItemFile.AssertClosed(mesh);
        // Two disjoint 2 by 2 rectangles, each swept 3 deep.
        Assert.Equal(24, GeometryItemFile.SignedVolume(mesh), 9);
    }

    // A 2 by 2 rectangle centred at (x, 0) in the profile plane.
    private static int Rectangle(StepBody body, string area, double x)
    {
        int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(x, 0)},$)");
        return body.Add($"IFCRECTANGLEPROFILEDEF({area},$,#{placement},2.,2.)");
    }

    private static int Extrude(StepBody body, int profile, string depth)
    {
        int position = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(0, 0, 0)},$,$)");
        int direction = body.Direction(0, 0, 1);
        return body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{position},#{direction},{depth})");
    }
}
