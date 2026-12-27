using IfcIO.Geometry;
using Xunit;
using static IfcIO.Tests.GeometryItemFile;

namespace IfcIO.Tests;

public sealed class TaperedRevolutionTests
{
    private static int Rectangle(StepBody body, double center, double width, double height, bool rotated = false)
    {
        int point = body.Point(center, 0);
        string reference = rotated ? $"#{body.Add("IFCDIRECTION((0.,1.))")}" : "$";
        int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{point},{reference})");
        return body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{placement},{StepBody.Real(width)},{StepBody.Real(height)})");
    }

    private static int Taper(StepBody body, double startCenter = 4, double endCenter = 4,
        double angle = Math.PI / 2, IfcVector3? direction = null, int placement = 6,
        bool rotateEnd = false, double endSize = 1, IfcVector3? axisOrigin = null)
    {
        int start = Rectangle(body, startCenter, 2, 2);
        int end = Rectangle(body, endCenter, endSize, endSize, rotateEnd);
        var d = direction ?? IfcVector3.UnitY;
        var o = axisOrigin ?? IfcVector3.Zero;
        int axis = body.Add($"IFCAXIS1PLACEMENT(#{body.Point(o.X, o.Y, o.Z)},#{body.Direction(d.X, d.Y, d.Z)})");
        return body.Add($"IFCREVOLVEDAREASOLIDTAPERED(#{start},#{placement},#{axis},{StepBody.Real(angle)},#{end})");
    }

    [Theory]
    [InlineData("IFC4", 4.0)]
    [InlineData("IFC4X3_ADD2", 4.0)]
    [InlineData("IFC4", -4.0)]
    public void Open_TaperedElbowHasBothSectionsAndOutwardWinding(string schema, double center)
    {
        var body = new StepBody();
        var model = Open(schema, body, "AdvancedSweptSolid", Taper(body, center, center));
        var mesh = Mesh(model);
        Assert.NotNull(mesh);
        Assert.Equal(100, mesh.Vertices.Count);
        Assert.Equal(196, mesh.TriangleCount);
        AssertClosed(mesh);
        // A square of width 2-t and constant radial centroid R encloses
        // integral(0..1) R * pi/2 * (2-t)^2 dt. Check the faceted result.
        double analyticVolume = 4 * Math.PI / 2 * 7 / 3;
        Assert.InRange(SignedVolume(mesh), analyticVolume * 0.999, analyticVolume);
        double sign = Math.Sign(center);
        for (int j = 0; j <= 24; j++)
        {
            double t = j / 24.0, half = (2 - t) / 2, theta = t * Math.PI / 2;
            foreach (var (x, y) in new[] { (-half, -half), (half, -half), (half, half), (-half, half) })
            {
                double radius = center + x;
                var expected = new IfcVector3(radius * Math.Cos(theta), y, -radius * Math.Sin(theta));
                Assert.Contains(mesh.Vertices.Skip(j * 4).Take(4), p => (p - expected).Length < 1e-9);
            }
        }
        Assert.Equal(5, sign > 0 ? mesh.BoundingBox.Max.X : -mesh.BoundingBox.Min.X, 9);
        Assert.Empty(model.SkippedRepresentationItems);
        if (schema == "IFC4")
        {
            using var writer = new StringWriter();
            model.Save(writer);
            var reopened = Mesh(IfcModel.Open(new StringReader(writer.ToString())));
            Assert.NotNull(reopened);
            Assert.Equal(mesh.TriangleCount, reopened.TriangleCount);
            Assert.Equal(SignedVolume(mesh), SignedVolume(reopened), 7);
            AssertBox(reopened, mesh.BoundingBox.Min, mesh.BoundingBox.Max, 1e-7);
        }
    }

    [Fact]
    public void Open_OffsetAxisAndTranslatedRotatedSolidAndProduct()
    {
        var body = new StepBody();
        int solidFrame = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(10, 20, 30)},#{body.Direction(0, 0, 1)},#{body.Direction(0, 1, 0)})");
        int productFrame = body.Axis(new(100, 200, 300), IfcVector3.UnitZ);
        var model = OpenPlaced("IFC4", body, "AdvancedSweptSolid", productFrame,
            Taper(body, startCenter: 6, endCenter: 7, placement: solidFrame, axisOrigin: new IfcVector3(2, 0, 0)));
        var mesh = Mesh(model);
        Assert.NotNull(mesh);
        AssertClosed(mesh);
        // First profile centered at (6,0); last profile centered at x=7
        // rotates about x=2 to (2,0,-5). Solid frame then rotates +90 around Z.
        Assert.Contains(mesh.Vertices, p => (p - new IfcVector3(111, 225, 330)).Length < 1e-9);
        Assert.Contains(mesh.Vertices, p => (p - new IfcVector3(110.5, 222, 325.5)).Length < 1e-9);
        Assert.Equal(100, mesh.Vertices.Count);
    }

    [Fact]
    public void Open_RotatedRectanglesAboutHorizontalAxis()
    {
        var body = new StepBody();
        int reference = body.Add("IFCDIRECTION((0.,1.))");
        int position = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(0, 4)},#{reference})");
        int start = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{position},2.,4.)");
        int end = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{position},1.,2.)");
        int axis = body.Add($"IFCAXIS1PLACEMENT(#5,#{body.Direction(1, 0, 0)})");
        int taper = body.Add($"IFCREVOLVEDAREASOLIDTAPERED(#{start},#6,#{axis},{StepBody.Real(Math.PI / 2)},#{end})");
        var mesh = Mesh(Open("IFC4", body, "AdvancedSweptSolid", taper));
        Assert.NotNull(mesh);
        AssertClosed(mesh);
        Assert.Equal(196, mesh.TriangleCount);
        Assert.Contains(mesh.Vertices, p => (p - new IfcVector3(2, 3, 0)).Length < 1e-9);
        Assert.Contains(mesh.Vertices, p => (p - new IfcVector3(-1, 0, 4.5)).Length < 1e-9);
        double expected = 2 * 4 * Math.PI / 2 * 7 / 3;
        Assert.InRange(SignedVolume(mesh), expected * 0.999, expected);
    }

    [Theory]
    [InlineData("IFC4", 0.0, 4.0, 1.5, false, 1.0, "touch, cross")]
    [InlineData("IFC4", 4.0, -4.0, 1.5, false, 1.0, "opposite sides")]
    [InlineData("IFC4", 4.0, 4.0, 1.5, true, 1.0, "orientations")]
    [InlineData("IFC4", 4.0, 4.0, 1.5, false, 0.0, "positive dimensions")]
    [InlineData("IFC4", 4.0, 4.0, 0.0, false, 1.0, "partial turns")]
    [InlineData("IFC4", 4.0, 4.0, Math.Tau, false, 1.0, "partial turns")]
    [InlineData("IFC2X3", 4.0, 4.0, 1.5, false, 1.0, "does not exist")]
    public void Open_UnsupportedTapersAreDiagnosed(string schema, double start, double end, double angle,
        bool rotate, double endSize, string reason)
    {
        var body = new StepBody();
        var model = Open(schema, body, "AdvancedSweptSolid", Taper(body, start, end, angle, rotateEnd: rotate, endSize: endSize));
        Assert.Null(Mesh(model));
        Assert.Contains(reason, Assert.Single(model.SkippedRepresentationItems).Reason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Open_ARepeatedMapValidatesEachTaperPlacement(bool farFirst)
    {
        var body = new StepBody();
        int taper = Taper(body);
        int rep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','AdvancedSweptSolid',(#{taper}))");
        int map = body.Add($"IFCREPRESENTATIONMAP(#6,#{rep})");
        int Instance(double x)
        {
            int target = body.Add($"IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#{body.Point(x, 0, 0)},$,$)");
            return body.Add($"IFCMAPPEDITEM(#{map},#{target})");
        }
        int near = Instance(0), far = Instance(1e20);
        var model = Open("IFC4", body, "MappedRepresentation", farFirst ? [far, near] : [near, far]);
        var mesh = Mesh(model);
        Assert.NotNull(mesh);
        Assert.Equal(100, mesh.Vertices.Count);
        Assert.Equal(196, mesh.TriangleCount);
        AssertClosed(mesh);
        Assert.Contains("collapsed", Assert.Single(model.SkippedRepresentationItems, item => item.ItemId == taper).Reason);
        Assert.Equal(far, Assert.Single(model.SkippedRepresentationItems, item => item.ItemType == "IFCMAPPEDITEM").ItemId);
    }
}
