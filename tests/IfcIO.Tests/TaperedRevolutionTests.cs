using System.Globalization;
using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Schema;
using Xunit;
using static IfcIO.Tests.GeometryItemFile;

namespace IfcIO.Tests;

public sealed class TaperedRevolutionTests
{
    private static int Rectangle(StepBody body, double center, double width, double height, bool rotated = false, double y = 0, string? ratios = null)
    {
        int point = body.Point(center, y);
        string reference = ratios is not null ? $"#{body.Add($"IFCDIRECTION(({ratios}))")}" : rotated ? $"#{body.Add("IFCDIRECTION((0.,1.))")}" : "$";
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

    [Theory]
    [InlineData("IFC4")]
    [InlineData("IFC4X3_ADD2")]
    public void Open_DegreeTaperMatchesRadianControl(string schema)
    {
        var radianBody = new StepBody();
        var degreeBody = new StepBody();
        var radian = Open(schema, radianBody, "AdvancedSweptSolid", Taper(radianBody));
        var degrees = OpenWithDegreeUnit(schema, degreeBody, "AdvancedSweptSolid", Taper(degreeBody, angle: 90));
        Assert.Equal(IfcPlaneAngleUnit.Degree, degrees.AngleUnit);
        Assert.Empty(degrees.SkippedRepresentationItems);
        var expected = Mesh(radian);
        var actual = Mesh(degrees);
        Assert.NotNull(expected);
        Assert.NotNull(actual);
        AssertClosed(actual);
        Assert.Equal(expected.Indices, actual.Indices);
        Assert.Equal(expected.Vertices.Count, actual.Vertices.Count);
        Assert.All(expected.Vertices.Zip(actual.Vertices), pair => Assert.True((pair.First - pair.Second).Length < 1e-9));
        Assert.Equal(SignedVolume(expected), SignedVolume(actual), 9);
        if (schema == "IFC4")
        {
            var reopened = Mesh(IfcModel.Open(new StringReader(SaveText(degrees))));
            Assert.NotNull(reopened);
            Assert.Equal(SignedVolume(actual), SignedVolume(reopened), 7);
            AssertBox(reopened, actual.BoundingBox.Min, actual.BoundingBox.Max, 1e-7);
        }
    }

    [Theory]
    [InlineData(0.0, false, true)]
    [InlineData(4096.0, false, false)]
    [InlineData(4096.0, true, true)]
    public void Open_NearlyCompleteTurnRequiresDistinctPlacedCaps(double shift, bool widerGap, bool accepted)
    {
        var body = new StepBody();
        int position = body.Axis(new(0, 0, shift), IfcVector3.UnitZ);
        double gap = widerGap ? 1e-5 : 16 * (Math.BitIncrement(Math.Tau) - Math.Tau);
        var model = Open("IFC4", body, "AdvancedSweptSolid", Taper(body, angle: Math.Tau - gap, placement: position));
        var mesh = Mesh(model);
        if (!accepted)
        {
            Assert.Null(mesh);
            Assert.Contains("collapsed", Assert.Single(model.SkippedRepresentationItems).Reason);
            return;
        }
        Assert.NotNull(mesh);
        Assert.Empty(model.SkippedRepresentationItems);
        using var output = new StringWriter();
        model.Save(output);
        var reopened = Mesh(IfcModel.Open(new StringReader(output.ToString())));
        Assert.NotNull(reopened);
        AssertClosed(reopened);
        Assert.All(reopened.Vertices.Take(4), p => Assert.Equal(shift, p.Z));
        Assert.All(reopened.Vertices.TakeLast(4), p => Assert.True(p.Z > shift));
    }

    [Fact]
    public void Open_UnionCannotReintroduceCollapsedTaperCapsAtFinalPlacement()
    {
        var body = new StepBody();
        int taper = Taper(body, angle: Math.Tau - 16 * (Math.BitIncrement(Math.Tau) - Math.Tau));
        int section = body.Add("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,4.,8.)");
        int extrusionFrame = body.Axis(new(20, 0, 0), IfcVector3.UnitZ);
        int extrusion = body.Add($"IFCEXTRUDEDAREASOLID(#{section},#{extrusionFrame},#{body.Direction(0, 0, 1)},2.)");
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{taper},#{extrusion})");
        int product = body.Axis(new(0, 0, 4096), IfcVector3.UnitZ);
        var model = OpenPlaced("IFC4", body, "CSG", product, union);
        Assert.Null(Mesh(model));
        Assert.Contains("collapsed", Assert.Single(model.SkippedRepresentationItems).Reason);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Open_IntersectionCanRemoveTaperCapsBeforePlacement(bool reverse, bool widerGap)
    {
        var control = Read(0, reverse, widerGap);
        var shifted = Read(4096, reverse, widerGap);
        Assert.NotNull(control.Mesh);
        Assert.NotNull(shifted.Mesh);
        Assert.InRange(SignedVolume(control.Mesh), 12.78, 12.80);
        var min = control.Mesh.BoundingBox.Min + new IfcVector3(0, 0, 4096);
        var max = control.Mesh.BoundingBox.Max + new IfcVector3(0, 0, 4096);
        AssertBox(shifted.Mesh, min, max, 1e-7);
        Assert.Equal(SignedVolume(control.Mesh), SignedVolume(shifted.Mesh), 7);
        if (!widerGap)
        {
            Assert.Equal(control.Mesh.TriangleCount, shifted.Mesh.TriangleCount);
            AssertClosed(shifted.Mesh);
            for (int i = 0; i < shifted.Mesh.Indices.Count; i += 3)
            {
                var a = shifted.Mesh.Vertices[shifted.Mesh.Indices[i]];
                var b = shifted.Mesh.Vertices[shifted.Mesh.Indices[i + 1]];
                var c = shifted.Mesh.Vertices[shifted.Mesh.Indices[i + 2]];
                Assert.NotEqual(IfcVector3.Zero, IfcVector3.Cross(b - a, c - a));
            }
            Assert.DoesNotContain("IFCBOOLEANRESULT(", shifted.Step);
            Assert.Contains("IFCTRIANGULATEDFACESET(", shifted.Step);
        }

        static (IfcMesh? Mesh, string Step) Read(double shift, bool reverse, bool widerGap)
        {
            var model = OpenTaperIntersection(shift, reverse, widerGap, -4, 2);
            Assert.Empty(model.SkippedRepresentationItems);
            Assert.Empty(model.BooleanImportWarnings);
            using var output = new StringWriter();
            model.Save(output);
            var reopened = IfcModel.Open(new StringReader(output.ToString()));
            Assert.Empty(reopened.SkippedRepresentationItems);
            return (Mesh(reopened), output.ToString());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Open_DisjointTaperIntersectionIsEmptyWithoutCollapseDiagnostic(bool reverse)
    {
        var model = OpenTaperIntersection(4096, reverse, widerGap: false, 20, 2);
        Assert.True(Mesh(model) is not { TriangleCount: > 0 });
        Assert.DoesNotContain(model.SkippedRepresentationItems, warning => warning.Reason.Contains("collapsed", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(model.BooleanImportWarnings);
        using var output = new StringWriter();
        model.Save(output);
        Assert.True(Mesh(IfcModel.Open(new StringReader(output.ToString()))) is not { TriangleCount: > 0 });
        Assert.DoesNotContain("IFCBOOLEANRESULT(", output.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Open_TaperIntersectionRetainingSeamStillRejectsCollapse(bool reverse)
    {
        var model = OpenTaperIntersection(4096, reverse, widerGap: false, 4, 4);
        Assert.True(Mesh(model) is not { TriangleCount: > 0 });
        Assert.Contains(model.SkippedRepresentationItems, warning => warning.Reason.Contains("collapsed", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(false, false, 0.0)]
    [InlineData(true, false, 0.0)]
    [InlineData(false, false, 4096.0)]
    [InlineData(true, false, 4096.0)]
    [InlineData(false, true, 4096.0)]
    [InlineData(true, true, 4096.0)]
    public void Open_MirroredMapKeepsTrimmedTaperVolumeAndWinding(bool reverse, bool widerGap, double shift)
    {
        var control = Read(mirrored: false);
        var mirror = Read(mirrored: true);
        AssertBox(mirror, new(control.BoundingBox.Min.X, -control.BoundingBox.Max.Y, control.BoundingBox.Min.Z),
            new(control.BoundingBox.Max.X, -control.BoundingBox.Min.Y, control.BoundingBox.Max.Z), 1e-7);
        Assert.InRange(SignedVolume(mirror), 12.78, 12.80);
        Assert.Equal(SignedVolume(control), SignedVolume(mirror), 7);
        AssertClosed(mirror);
        if (!widerGap && shift > 0)
        {
            Assert.Equal(control.TriangleCount, mirror.TriangleCount);
            for (int i = 0; i < mirror.Indices.Count; i += 3)
            {
                var a = mirror.Vertices[mirror.Indices[i]];
                var b = mirror.Vertices[mirror.Indices[i + 1]];
                var c = mirror.Vertices[mirror.Indices[i + 2]];
                Assert.NotEqual(IfcVector3.Zero, IfcVector3.Cross(b - a, c - a));
            }
        }

        IfcMesh Read(bool mirrored)
        {
            var model = OpenTaperIntersection(shift, reverse, widerGap, -4, 2, mapped: true, mirrored: mirrored);
            Assert.Empty(model.SkippedRepresentationItems);
            using var output = new StringWriter();
            model.Save(output);
            var reopened = IfcModel.Open(new StringReader(output.ToString()));
            Assert.Empty(reopened.SkippedRepresentationItems);
            return Assert.IsType<IfcMesh>(Mesh(reopened));
        }
    }

    [Theory]
    [InlineData(false, 0.0, true, false)]
    [InlineData(false, 0.0, true, true)]
    [InlineData(true, 0.0, true, false)]
    [InlineData(true, 0.0, true, true)]
    [InlineData(false, 140737488355328.0, true, false)]
    [InlineData(false, 140737488355328.0, true, true)]
    [InlineData(true, 140737488355328.0, true, false)]
    [InlineData(true, 140737488355328.0, true, true)]
    [InlineData(false, 562949953421312.0, false, false)]
    [InlineData(false, 562949953421312.0, false, true)]
    [InlineData(true, 562949953421312.0, false, false)]
    [InlineData(true, 562949953421312.0, false, true)]
    public void Open_ThinTrimmedTaperMustRetainVolumeAfterPlacement(bool reverse, double shift, bool accepted, bool widerGap)
    {
        var body = new StepBody();
        int taper = Taper(body, angle: widerGap ? Math.Tau - 0.1 : Math.Tau - 16 * (Math.BitIncrement(Math.Tau) - Math.Tau));
        int section = body.Add("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,0.5,0.5)");
        int extrusionFrame = body.Axis(new(-4, 0, 0.25), IfcVector3.UnitZ);
        int extrusion = body.Add($"IFCEXTRUDEDAREASOLID(#{section},#{extrusionFrame},#{body.Direction(0, 0, 1)},0.09375)");
        int intersection = body.Add($"IFCBOOLEANRESULT(.INTERSECTION.,#{(reverse ? extrusion : taper)},#{(reverse ? taper : extrusion)})");
        int product = body.Axis(new(0, 0, shift), IfcVector3.UnitZ);
        var model = OpenPlaced("IFC4", body, "CSG", product, intersection);
        using var output = new StringWriter();
        model.Save(output);
        var reopened = IfcModel.Open(new StringReader(output.ToString()));
        if (!accepted)
        {
            Assert.Null(Mesh(model));
            Assert.Contains("volume", Assert.Single(model.SkippedRepresentationItems).Reason);
            Assert.True(Mesh(reopened) is not { TriangleCount: > 0 });
            return;
        }
        Assert.Empty(model.SkippedRepresentationItems);
        var mesh = Assert.IsType<IfcMesh>(Mesh(reopened));
        AssertClosed(mesh);
        Assert.Equal(0.09375, mesh.BoundingBox.Size.Z, 9);
        var origin = mesh.Vertices[0];
        double volume = 0;
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]] - origin;
            var b = mesh.Vertices[mesh.Indices[i + 1]] - origin;
            var c = mesh.Vertices[mesh.Indices[i + 2]] - origin;
            volume += IfcVector3.Dot(a, IfcVector3.Cross(b, c)) / 6;
        }
        Assert.Equal(0.0234375, volume, 9);
    }

    [Theory]
    [InlineData(false, 140737488355328.0, 0.03125, true)]
    [InlineData(true, 140737488355328.0, 0.03125, true)]
    [InlineData(false, 562949953421312.0, 0.03125, false)]
    [InlineData(true, 562949953421312.0, 0.03125, false)]
    [InlineData(false, 562949953421312.0, 0.125, true)]
    [InlineData(true, 562949953421312.0, 0.125, true)]
    public void Open_SeparatedTrimmedTaperComponentsMustRemainSeparated(bool reverse, double shift, double gap, bool accepted)
    {
        var body = new StepBody();
        int taper = Taper(body, angle: Math.Tau - 16 * (Math.BitIncrement(Math.Tau) - Math.Tau));
        int section = body.Add("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,0.5,0.5)");
        int Box(double z)
        {
            int frame = body.Axis(new(-4, 0, z), IfcVector3.UnitZ);
            return body.Add($"IFCEXTRUDEDAREASOLID(#{section},#{frame},#{body.Direction(0, 0, 1)},0.125)");
        }
        int first = Box(0.25), second = Box(0.375 + gap);
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{first},#{second})");
        int intersection = body.Add($"IFCBOOLEANRESULT(.INTERSECTION.,#{(reverse ? union : taper)},#{(reverse ? taper : union)})");
        int product = body.Axis(new(0, 0, shift), IfcVector3.UnitZ);
        var model = OpenPlaced("IFC4", body, "CSG", product, intersection);
        using var output = new StringWriter();
        model.Save(output);
        var reopened = IfcModel.Open(new StringReader(output.ToString()));
        if (!accepted)
        {
            Assert.Null(Mesh(model));
            Assert.Contains("separation", Assert.Single(model.SkippedRepresentationItems).Reason);
            Assert.True(Mesh(reopened) is not { TriangleCount: > 0 });
            return;
        }
        Assert.Empty(model.SkippedRepresentationItems);
        Assert.Empty(reopened.SkippedRepresentationItems);
        var mesh = Assert.IsType<IfcMesh>(Mesh(reopened));
        AssertClosed(mesh);
        Assert.Equal(24, mesh.TriangleCount);
        double[] elevations = mesh.Vertices.Select(p => p.Z - shift).Distinct().Order().ToArray();
        double[] expected = [0.25, 0.375, 0.375 + gap, 0.5 + gap];
        Assert.Equal(expected, elevations);
    }

    [Theory]
    [InlineData(false, 140737488355328.0, true)]
    [InlineData(true, 140737488355328.0, true)]
    [InlineData(false, 562949953421312.0, false)]
    [InlineData(true, 562949953421312.0, false)]
    public void Open_TrimmedTaperComponentsCannotCancelVolumeErrors(bool reverse, double shift, bool accepted)
    {
        var body = new StepBody();
        int taper = Taper(body, angle: Math.Tau - 0.1);
        int section = body.Add("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,0.5,0.5)");
        int Box(double z, double height)
        {
            int frame = body.Axis(new(-4, 0, z), IfcVector3.UnitZ);
            return body.Add($"IFCEXTRUDEDAREASOLID(#{section},#{frame},#{body.Direction(0, 0, 1)},{StepBody.Real(height)})");
        }
        int first = Box(0.25, 0.09375), second = Box(0.75, 0.15625);
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{first},#{second})");
        int intersection = body.Add($"IFCBOOLEANRESULT(.INTERSECTION.,#{(reverse ? union : taper)},#{(reverse ? taper : union)})");
        int product = body.Axis(new(0, 0, shift), IfcVector3.UnitZ);
        var model = OpenPlaced("IFC4", body, "CSG", product, intersection);
        using var output = new StringWriter();
        model.Save(output);
        var reopened = IfcModel.Open(new StringReader(output.ToString()));
        if (!accepted)
        {
            Assert.Null(Mesh(model));
            Assert.Contains("volume", Assert.Single(model.SkippedRepresentationItems).Reason);
            Assert.True(Mesh(reopened) is not { TriangleCount: > 0 });
            return;
        }
        Assert.Empty(model.SkippedRepresentationItems);
        Assert.Empty(reopened.SkippedRepresentationItems);
        var mesh = Assert.IsType<IfcMesh>(Mesh(reopened));
        AssertClosed(mesh);
        Assert.Equal(24, mesh.TriangleCount);
        double[] expected = [0.25, 0.34375, 0.75, 0.90625];
        Assert.Equal(expected, mesh.Vertices.Select(p => p.Z - shift).Distinct().Order().ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Open_OrdinaryPlacedTaperBooleanRepairsOnlyRoundedSlivers(bool union)
    {
        var control = Read(IfcVector3.Zero);
        var shift = new IfcVector3(120.5, 85.25, 3.1);
        var placed = Read(shift);
        AssertBox(placed, control.BoundingBox.Min + shift, control.BoundingBox.Max + shift, 1e-8);
        Assert.Equal(RelativeVolume(control), RelativeVolume(placed), 7);
        AssertClosed(placed);
        AssertNondegenerate(placed);

        IfcMesh Read(IfcVector3 origin)
        {
            var body = new StepBody();
            int taper = Taper(body);
            int profile = union ? body.Add("IFCCIRCLEPROFILEDEF(.AREA.,$,$,0.7)") :
                body.Add("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,12.,12.)");
            int position = body.Axis(union ? new(2.83, 0, -4) : new(0, 0, -0.25), IfcVector3.UnitZ);
            int extrusion = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{position},#{body.Direction(0, 0, 1)},{(union ? "3." : "0.5")})");
            int boolean = body.Add($"IFCBOOLEANRESULT({(union ? ".UNION." : ".DIFFERENCE.")},#{taper},#{extrusion})");
            var model = OpenPlaced("IFC4", body, "CSG", body.Axis(origin, IfcVector3.UnitZ), boolean);
            Assert.Empty(model.SkippedRepresentationItems);
            using var writer = new StringWriter();
            model.Save(writer);
            var reopened = IfcModel.Open(new StringReader(writer.ToString()));
            Assert.Empty(reopened.SkippedRepresentationItems);
            var result = Assert.IsType<IfcMesh>(Mesh(reopened));
            if (origin != IfcVector3.Zero)
                Assert.Equal(Assert.IsType<IfcMesh>(Mesh(model)).TriangleCount, result.TriangleCount);
            return result;
        }
    }

    [Theory]
    [InlineData(0.02)]
    [InlineData(0.05)]
    [InlineData(0.2)]
    public void Open_GeoreferencedSmallTaperCutRetainsVolume(double size)
    {
        var control = Read(IfcVector3.Zero);
        var shift = new IfcVector3(500000.123, 6400000.456, 57.789);
        var placed = Read(shift);
        AssertBox(placed, control.BoundingBox.Min + shift, control.BoundingBox.Max + shift, 1e-8);
        double volume = RelativeVolume(control);
        Assert.InRange(RelativeVolume(placed) / volume, 0.999999, 1.000001);
        Assert.Equal(control.TriangleCount, placed.TriangleCount);

        IfcMesh Read(IfcVector3 origin)
        {
            var body = new StepBody();
            int start = Rectangle(body, size * 2, size, size);
            int end = Rectangle(body, size * 2, size / 2, size / 2);
            int axis = body.Add($"IFCAXIS1PLACEMENT(#5,#{body.Direction(0, 1, 0)})");
            int taper = body.Add($"IFCREVOLVEDAREASOLIDTAPERED(#{start},#6,#{axis},{StepBody.Real(Math.PI / 2)},#{end})");
            int section = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,$,{StepBody.Real(size / 4)},{StepBody.Real(size / 4)})");
            int frame = body.Axis(new(size * 2, 0, -size), IfcVector3.UnitZ);
            int extrusion = body.Add($"IFCEXTRUDEDAREASOLID(#{section},#{frame},#{body.Direction(0, 0, 1)},{StepBody.Real(size * 2)})");
            int intersection = body.Add($"IFCBOOLEANRESULT(.INTERSECTION.,#{taper},#{extrusion})");
            var model = OpenPlaced("IFC4", body, "CSG", body.Axis(origin, IfcVector3.UnitZ), intersection);
            Assert.Empty(model.SkippedRepresentationItems);
            using var output = new StringWriter();
            model.Save(output);
            var reopened = IfcModel.Open(new StringReader(output.ToString()));
            Assert.Empty(reopened.SkippedRepresentationItems);
            var mesh = Assert.IsType<IfcMesh>(Mesh(reopened));
            AssertClosed(mesh);
            AssertNondegenerate(mesh);
            return mesh;
        }
    }

    [Theory]
    [InlineData(false, 0, true, 0.03125)]
    [InlineData(true, 0, true, 0.03125)]
    [InlineData(false, 140737488355328.0, true, 0.03125)]
    [InlineData(true, 140737488355328.0, true, 0.03125)]
    [InlineData(false, 562949953421312.0, false, 0.03125)]
    [InlineData(true, 562949953421312.0, false, 0.03125)]
    [InlineData(false, 562949953421312.0, true, 0.125)]
    [InlineData(true, 562949953421312.0, true, 0.125)]
    public void Open_SlantedTrimmedTaperGapCannotRoundIntoContact(bool reverse, double shift, bool accepted, double gap)
    {
        var body = new StepBody();
        int taper = Taper(body, angle: Math.Tau - 16 * (Math.BitIncrement(Math.Tau) - Math.Tau));
        int section = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,$,0.5,{StepBody.Real(Math.Sqrt(0.5))})");
        int Box(double z)
        {
            int frame = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(-4, 0, z)},#{body.Direction(0, -1, 1)},#{body.Direction(1, 0, 0)})");
            return body.Add($"IFCEXTRUDEDAREASOLID(#{section},#{frame},#{body.Direction(0, 1, 1)},0.125)");
        }
        int first = Box(0.34375), second = Box(0.46875 + gap);
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{first},#{second})");
        int intersection = body.Add($"IFCBOOLEANRESULT(.INTERSECTION.,#{(reverse ? union : taper)},#{(reverse ? taper : union)})");
        var model = OpenPlaced("IFC4", body, "CSG", body.Axis(new(0, 0, shift), IfcVector3.UnitZ), intersection);
        using var output = new StringWriter();
        model.Save(output);
        var reopened = IfcModel.Open(new StringReader(output.ToString()));
        if (!accepted)
        {
            Assert.Null(Mesh(model));
            Assert.Contains("separation", Assert.Single(model.SkippedRepresentationItems).Reason);
            Assert.True(Mesh(reopened) is not { TriangleCount: > 0 });
            return;
        }
        Assert.Empty(model.SkippedRepresentationItems);
        Assert.Empty(reopened.SkippedRepresentationItems);
        var mesh = Assert.IsType<IfcMesh>(Mesh(reopened));
        AssertClosed(mesh);
        AssertNondegenerate(mesh);
        Assert.Equal(24, mesh.TriangleCount);
        // Z−Y is constant on each of the close parallel slanted faces.
        var projections = mesh.Vertices.Select(p => Math.Round(p.Z - shift - p.Y, 8)).Distinct().Order().ToArray();
        Assert.Equal(4, projections.Length);
        Assert.Equal(gap, projections[2] - projections[1], 8);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Open_ConcentricTaperUnionKeepsSeparateShellsAtSiteCoordinates(bool reverse, bool separatedAlongY)
    {
        var control = Read(IfcVector3.Zero);
        var shift = new IfcVector3(120.5, 85.25, 3.1);
        var placed = Read(shift);
        Assert.Equal(control.TriangleCount, placed.TriangleCount);
        AssertBox(placed, control.BoundingBox.Min + shift, control.BoundingBox.Max + shift, 1e-8);
        Assert.Equal(RelativeVolume(control), RelativeVolume(placed), 7);
        AssertClosed(placed);
        AssertNondegenerate(placed);
        var inner = placed.Vertices.Where(p => Math.Sqrt(Math.Pow(p.X - shift.X, 2) + Math.Pow(p.Z - shift.Z, 2)) < 6).ToArray();
        var outer = placed.Vertices.Except(inner).ToArray();
        Assert.NotEmpty(inner);
        Assert.NotEmpty(outer);
        double Radius(IfcVector3 p) => Math.Sqrt(Math.Pow(p.X - shift.X, 2) + Math.Pow(p.Z - shift.Z, 2));
        Assert.InRange(outer.Min(Radius) - inner.Max(Radius), 1.99, 2.01);

        IfcMesh Read(IfcVector3 origin)
        {
            var body = new StepBody();
            int BuildTaper(double radius, double offset)
            {
                int start = Rectangle(body, radius, 2, 1, y: offset);
                int end = Rectangle(body, radius, 1, 0.5, y: offset - 4);
                int axis = body.Add($"IFCAXIS1PLACEMENT(#5,#{body.Direction(0, 1, 0)})");
                return body.Add($"IFCREVOLVEDAREASOLIDTAPERED(#{start},#6,#{axis},{StepBody.Real(Math.PI / 2)},#{end})");
            }
            int a = BuildTaper(4, 0), b = BuildTaper(8, separatedAlongY ? 8 : 0);
            int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{(reverse ? b : a)},#{(reverse ? a : b)})");
            var model = OpenPlaced("IFC4", body, "CSG", body.Axis(origin, IfcVector3.UnitZ), union);
            Assert.Empty(model.SkippedRepresentationItems);
            Assert.Empty(model.BooleanImportWarnings);
            using var output = new StringWriter();
            model.Save(output);
            var reopened = IfcModel.Open(new StringReader(output.ToString()));
            Assert.Empty(reopened.SkippedRepresentationItems);
            Assert.Empty(reopened.BooleanImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(Mesh(reopened));
            Assert.Equal(Assert.IsType<IfcMesh>(Mesh(model)).TriangleCount, mesh.TriangleCount);
            return mesh;
        }
    }

    [Theory]
    [InlineData(false, 0, 0.03125, true)]
    [InlineData(true, 0, 0.03125, true)]
    [InlineData(false, 562949953421312.0, 0.03125, false)]
    [InlineData(true, 562949953421312.0, 0.03125, false)]
    [InlineData(false, 0, 0.5, true)]
    [InlineData(false, 562949953421312.0, 0.5, false)]
    [InlineData(true, 562949953421312.0, 0.5, false)]
    public void Open_TaperCutNeverSavesCollapsedOperand(bool reverse, double shift, double endHeight, bool retainsTree)
    {
        var body = new StepBody();
        int start = Rectangle(body, 4, 2, 2);
        int end = Rectangle(body, 4, 1, endHeight);
        int axis = body.Add($"IFCAXIS1PLACEMENT(#5,#{body.Direction(0, 1, 0)})");
        int taper = body.Add($"IFCREVOLVEDAREASOLIDTAPERED(#{start},#6,#{axis},{StepBody.Real(2 * Math.PI / 3)},#{end})");
        int profile = body.Add("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,0.25,0.25)");
        int box = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{body.Axis(new(3.875, 0, -0.5), IfcVector3.UnitZ)},#{body.Direction(0, 0, 1)},0.25)");
        int cut = body.Add($"IFCBOOLEANRESULT(.INTERSECTION.,#{(reverse ? box : taper)},#{(reverse ? taper : box)})");
        var model = OpenPlaced("IFC4", body, "CSG", body.Axis(new(0, shift, 0), IfcVector3.UnitZ), cut);
        Assert.Empty(model.SkippedRepresentationItems);
        using var output = new StringWriter();
        model.Save(output);
        var saved = StepReader.Read(new StringReader(output.ToString()));
        Assert.Equal(retainsTree, saved.OfType("IFCBOOLEANRESULT").Any());
        var sets = saved.OfType("IFCTRIANGULATEDFACESET").ToArray();
        Assert.NotEmpty(sets);
        foreach (var set in sets)
        {
            Assert.Equal(".T.", set.GetRaw(2));
            var coordinates = saved.Find(set.GetRef(0))!;
            var vertices = StepEntity.ParseArguments(coordinates.GetRaw(0)![1..^1])
                .Select(row => StepEntity.ParseArguments(row[1..^1])
                    .Select(value => double.Parse(value, CultureInfo.InvariantCulture)).ToArray())
                .Select(row => new IfcVector3(row[0], row[1], row[2])).ToArray();
            foreach (var row in StepEntity.ParseArguments(set.GetRaw(3)![1..^1]))
            {
                var indices = StepEntity.ParseArguments(row[1..^1])
                    .Select(value => int.Parse(value, CultureInfo.InvariantCulture) - 1).ToArray();
                var a = vertices[indices[0]];
                Assert.NotEqual(IfcVector3.Zero, IfcVector3.Cross(vertices[indices[1]] - a, vertices[indices[2]] - a));
            }
        }
        var reopened = IfcModel.Open(new StringReader(output.ToString()));
        Assert.Empty(reopened.SkippedRepresentationItems);
        var mesh = Assert.IsType<IfcMesh>(Mesh(reopened));
        AssertClosed(mesh);
        AssertNondegenerate(mesh);
        Assert.Equal(0.015625, RelativeVolume(mesh), 8);
    }

    [Theory]
    [InlineData(false, -2, 0, true)]
    [InlineData(true, -2, 0, true)]
    [InlineData(false, -2, 1125899906842624.0, false)]
    [InlineData(true, -2, 1125899906842624.0, false)]
    [InlineData(false, 20, 1125899906842624.0, false)]
    [InlineData(true, 20, 1125899906842624.0, false)]
    public void Open_DisjointTaperUnionValidatesEvenWithZeroDatum(bool reverse, double x, double shift, bool accepted)
    {
        var body = new StepBody();
        int taper = Taper(body);
        int profile = body.Add("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,1.25,1.25)");
        int box = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{body.Axis(new(x, 0, -4), IfcVector3.UnitZ)},#{body.Direction(0, 0, 1)},0.75)");
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{(reverse ? box : taper)},#{(reverse ? taper : box)})");
        var model = OpenPlaced("IFC4", body, "CSG", body.Axis(new(shift, 0, 0), IfcVector3.UnitZ), union);
        if (!accepted)
        {
            Assert.Null(Mesh(model));
            Assert.Contains("volume", Assert.Single(model.SkippedRepresentationItems).Reason);
            return;
        }
        Assert.Empty(model.SkippedRepresentationItems);
        using var output = new StringWriter();
        model.Save(output);
        var reopened = IfcModel.Open(new StringReader(output.ToString()));
        Assert.Empty(reopened.SkippedRepresentationItems);
        var mesh = Assert.IsType<IfcMesh>(Mesh(reopened));
        AssertClosed(mesh);
        AssertNondegenerate(mesh);
        Assert.InRange(RelativeVolume(mesh), 15.822, 15.823);
    }

    private static int ConstantHeightTaper(StepBody body)
    {
        int start = Rectangle(body, 4, 2, 2), end = Rectangle(body, 4, 1, 2);
        int axis = body.Add($"IFCAXIS1PLACEMENT(#5,#{body.Direction(0, 1, 0)})");
        return body.Add($"IFCREVOLVEDAREASOLIDTAPERED(#{start},#6,#{axis},{StepBody.Real(Math.PI / 2)},#{end})");
    }

    [Theory]
    [InlineData(false, 0, 0.125, 0.0625, true)]
    [InlineData(true, 0, 0.125, 0.0625, true)]
    [InlineData(false, 562949953421328.0, 0.125, 0.0625, false)]
    [InlineData(true, 562949953421328.0, 0.125, 0.0625, false)]
    [InlineData(false, 562949953421328.0, 0.25, 0.125, true)]
    [InlineData(true, 562949953421328.0, 0.25, 0.125, true)]
    public void Open_TaperCutDoesNotSerializeCollapsedExtrusion(bool reverse, double shift, double width, double center, bool retainsTree)
    {
        var body = new StepBody();
        int taper = ConstantHeightTaper(body);
        int profile = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,$,0.25,{StepBody.Real(width)})");
        int box = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{body.Axis(new(3.875, center, -0.5), IfcVector3.UnitZ)},#{body.Direction(0, 0, 1)},0.25)");
        int cut = body.Add($"IFCBOOLEANRESULT(.INTERSECTION.,#{(reverse ? box : taper)},#{(reverse ? taper : box)})");
        var model = OpenPlaced("IFC4", body, "CSG", body.Axis(new(0, shift, 0), IfcVector3.UnitZ), cut);
        Assert.Empty(model.SkippedRepresentationItems);
        var mesh = Assert.IsType<IfcMesh>(Mesh(model));
        Assert.Equal(0.25 * width * 0.25, RelativeVolume(mesh), 8);
        using var output = new StringWriter();
        model.Save(output);
        Assert.Equal(retainsTree, output.ToString().Contains("IFCBOOLEANRESULT(", StringComparison.Ordinal));
        var reopened = IfcModel.Open(new StringReader(output.ToString()));
        Assert.Empty(reopened.SkippedRepresentationItems);
        Assert.Empty(reopened.BooleanImportWarnings);
        var result = Assert.IsType<IfcMesh>(Mesh(reopened));
        AssertClosed(result);
        AssertNondegenerate(result);
        Assert.Equal(RelativeVolume(mesh), RelativeVolume(result), 8);
    }

    [Theory]
    [InlineData(0, 0.375)]
    [InlineData(140737488355344.0, 0.375)]
    [InlineData(0, 0.3)]
    [InlineData(562949953421328.0, 0.3)]
    public void Open_TaperHalfSpaceCutPreservesPlaneAndDiagnosesDegenerateResult(double shift, double offset)
    {
        var body = new StepBody();
        int taper = ConstantHeightTaper(body);
        int plane = body.Add($"IFCPLANE(#{body.Axis(new(0, offset, 0), IfcVector3.UnitY)})");
        int half = body.Add($"IFCHALFSPACESOLID(#{plane},.F.)");
        int cut = body.Add($"IFCBOOLEANCLIPPINGRESULT(.DIFFERENCE.,#{taper},#{half})");
        var model = OpenPlaced("IFC4", body, "Clipping", body.Axis(new(0, shift, 0), IfcVector3.UnitZ), cut);
        if (offset == 0.3 && shift != 0)
        {
            Assert.Null(Mesh(model));
            Assert.NotEmpty(model.SkippedRepresentationItems);
            return;
        }
        // The 0.3 plane may introduce collinear BSP slivers even at the datum.
        // Any unsupported repair must be diagnosed, not silently accepted.
        if (offset == 0.3 && Mesh(model) is null)
        {
            Assert.Contains("degenerate", Assert.Single(model.SkippedRepresentationItems).Reason);
            return;
        }
        Assert.Empty(model.SkippedRepresentationItems);
        var mesh = Assert.IsType<IfcMesh>(Mesh(model));
        AssertNondegenerate(mesh);
        using var output = new StringWriter();
        model.Save(output);
        Assert.DoesNotContain("IFCHALFSPACESOLID(", output.ToString());
        var reopened = IfcModel.Open(new StringReader(output.ToString()));
        Assert.Empty(reopened.SkippedRepresentationItems);
        var result = Assert.IsType<IfcMesh>(Mesh(reopened));
        AssertClosed(result);
        AssertNondegenerate(result);
        Assert.Equal(RelativeVolume(mesh), RelativeVolume(result), 7);
        Assert.InRange(RelativeVolume(result), offset == 0.375 ? 12.949 : 12.243, offset == 0.375 ? 12.951 : 12.245);
    }

    [Theory]
    [InlineData(false, 0, 1.15625)]
    [InlineData(true, 0, 1.15625)]
    [InlineData(false, 562949953421328.0, 1.15625)]
    [InlineData(true, 562949953421328.0, 1.15625)]
    [InlineData(false, 562949953421328.0, 1.09375)]
    [InlineData(true, 562949953421328.0, 1.09375)]
    public void Open_TaperUnionAllowsRoundedAxisGapWhenShellsStillSeparated(bool reverse, double shift, double y)
    {
        var body = new StepBody();
        int taper = ConstantHeightTaper(body);
        int profile = body.Add("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,0.25,0.25)");
        int box = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{body.Axis(new(-4, y, -0.5), IfcVector3.UnitZ)},#{body.Direction(0, 0, 1)},0.25)");
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{(reverse ? box : taper)},#{(reverse ? taper : box)})");
        var model = OpenPlaced("IFC4", body, "CSG", body.Axis(new(0, shift, 0), IfcVector3.UnitZ), union);
        Assert.Empty(model.SkippedRepresentationItems);
        var mesh = Assert.IsType<IfcMesh>(Mesh(model));
        AssertClosed(mesh);
        AssertNondegenerate(mesh);
        Assert.Equal(208, mesh.TriangleCount);
        using var output = new StringWriter();
        model.Save(output);
        var reopened = IfcModel.Open(new StringReader(output.ToString()));
        Assert.Empty(reopened.SkippedRepresentationItems);
        var result = Assert.IsType<IfcMesh>(Mesh(reopened));
        AssertClosed(result);
        AssertNondegenerate(result);
        Assert.Equal(RelativeVolume(mesh), RelativeVolume(result), 7);
        Assert.InRange(RelativeVolume(result), 18.851, 18.853);
    }

    [Theory]
    [InlineData(false, 0, 2e-15, true)]
    [InlineData(true, 0, 2e-15, true)]
    [InlineData(false, 128, 2e-15, false)]
    [InlineData(true, 128, 2e-15, false)]
    [InlineData(false, 128, 1e-12, true)]
    [InlineData(true, 128, 1e-12, true)]
    public void Open_TaperUnionRejectsLostGapBelowSatMargin(bool reverse, double shift, double gap, bool accepted)
    {
        var body = new StepBody();
        int taper = ConstantHeightTaper(body);
        int plane = body.Add($"IFCPLANE(#{body.Axis(new(0, 0.375, 0), IfcVector3.UnitY)})");
        int half = body.Add($"IFCHALFSPACESOLID(#{plane},.F.)");
        int clipped = body.Add($"IFCBOOLEANCLIPPINGRESULT(.DIFFERENCE.,#{taper},#{half})");
        int profile = body.Add("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,0.5,0.125)");
        int Box(double y) => body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{body.Axis(new(-4, y, -0.5), IfcVector3.UnitZ)},#{body.Direction(0, 0, 1)},0.5)");
        int a = Box(0.0625), b = Box(0.1875 + gap);
        int boxes = body.Add($"IFCBOOLEANRESULT(.UNION.,#{(reverse ? b : a)},#{(reverse ? a : b)})");
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{(reverse ? boxes : clipped)},#{(reverse ? clipped : boxes)})");
        var model = OpenPlaced("IFC4", body, "CSG", body.Axis(new(0, shift, 0), IfcVector3.UnitZ), union);
        if (!accepted)
        {
            Assert.Null(Mesh(model));
            Assert.Contains("separation", Assert.Single(model.SkippedRepresentationItems).Reason);
            return;
        }
        Assert.Empty(model.SkippedRepresentationItems);
        Assert.Empty(model.BooleanImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(Mesh(model));
        using var output = new StringWriter();
        model.Save(output);
        var reopened = IfcModel.Open(new StringReader(output.ToString()));
        Assert.Empty(reopened.SkippedRepresentationItems);
        var result = Assert.IsType<IfcMesh>(Mesh(reopened));
        AssertClosed(result);
        AssertNondegenerate(result);
        Assert.Equal(RelativeVolume(mesh), RelativeVolume(result), 8);
        var boxPlanes = result.Vertices.Where(v => v.X < -3).Select(v => v.Y).Distinct().Order().ToArray();
        Assert.Equal(4, boxPlanes.Length);
        Assert.True(boxPlanes[2] > boxPlanes[1]);
    }

    [Theory]
    [InlineData(false, 0, 2.4e-6, 0)]
    [InlineData(true, 0, 2.4e-6, 0)]
    [InlineData(false, 85.25, 2.4e-6, 0)]
    [InlineData(true, 85.25, 2.4e-6, 0)]
    [InlineData(false, 85.25, 1e-5, 0)]
    [InlineData(true, 85.25, 1e-5, 0)]
    [InlineData(false, 85.25, 2.4e-6, 5e-10)]
    [InlineData(true, 85.25, 2.4e-6, 5e-10)]
    public void Open_TaperIntersectionKeepsSerializedProfileDimensions(bool reverse, double shift, double width, double profileOffset)
    {
        var body = new StepBody();
        int taper = ConstantHeightTaper(body);
        string profilePlacement = profileOffset == 0 ? "$" :
            $"#{body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(0, profileOffset)},$)")}";
        int profile = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,{profilePlacement},0.25,{StepBody.Real(width)})");
        int box = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{body.Axis(new(3.875, 0, -0.5), IfcVector3.UnitZ)},#{body.Direction(0, 0, 1)},0.25)");
        int cut = body.Add($"IFCBOOLEANRESULT(.INTERSECTION.,#{(reverse ? box : taper)},#{(reverse ? taper : box)})");
        var model = OpenPlaced("IFC4", body, "CSG", body.Axis(new(0, shift, 0), IfcVector3.UnitZ), cut);
        Assert.Empty(model.SkippedRepresentationItems);
        Assert.Empty(model.BooleanImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(Mesh(model));
        double expected = width * 0.25 * 0.25;
        Assert.InRange(RelativeVolume(mesh) / expected, 0.999999, 1.000001);
        using var output = new StringWriter();
        model.Save(output);
        var saved = StepReader.Read(new StringReader(output.ToString()));
        Assert.Single(saved.OfType("IFCBOOLEANRESULT"));
        Assert.Equal(width, Assert.Single(saved.OfType("IFCRECTANGLEPROFILEDEF")).GetReal(4));
        var reopened = IfcModel.Open(new StringReader(output.ToString()));
        Assert.Empty(reopened.SkippedRepresentationItems);
        Assert.Empty(reopened.BooleanImportWarnings);
        var result = Assert.IsType<IfcMesh>(Mesh(reopened));
        AssertClosed(result);
        AssertNondegenerate(result);
        Assert.InRange(RelativeVolume(result) / expected, 0.999999, 1.000001);
        AssertBox(result, mesh.BoundingBox.Min, mesh.BoundingBox.Max, 1e-12);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Open_TaperIntersectionRetainsCircularProfileRadiusAndOffset(bool reverse)
    {
        var body = new StepBody();
        int taper = ConstantHeightTaper(body);
        const double radius = 0.06250024, offset = 0.0000004;
        int profilePlacement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(0, offset)},$)");
        int profile = body.Add($"IFCCIRCLEPROFILEDEF(.AREA.,$,#{profilePlacement},{StepBody.Real(radius)})");
        int cylinder = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{body.Axis(new(3.875, 0, -0.5), IfcVector3.UnitZ)},#{body.Direction(0, 0, 1)},0.25)");
        int cut = body.Add($"IFCBOOLEANRESULT(.INTERSECTION.,#{(reverse ? cylinder : taper)},#{(reverse ? taper : cylinder)})");
        var model = OpenPlaced("IFC4", body, "CSG", body.Axis(new(0, 85.25, 0), IfcVector3.UnitZ), cut);
        Assert.Empty(model.SkippedRepresentationItems);
        var mesh = Assert.IsType<IfcMesh>(Mesh(model));
        using var output = new StringWriter();
        model.Save(output);
        var step = StepReader.Read(new StringReader(output.ToString()));
        var circle = Assert.Single(step.OfType("IFCCIRCLEPROFILEDEF"));
        Assert.Equal(radius, circle.GetReal(3));
        var placement = step.Find(circle.GetRef(2))!;
        var point = step.Find(placement.GetRef(0))!;
        Assert.Equal(offset, double.Parse(StepEntity.ParseArguments(point.GetRaw(0)![1..^1])[1], CultureInfo.InvariantCulture));
        var reopened = IfcModel.Open(new StringReader(output.ToString()));
        Assert.Empty(reopened.SkippedRepresentationItems);
        var result = Assert.IsType<IfcMesh>(Mesh(reopened));
        AssertClosed(result);
        AssertNondegenerate(result);
        Assert.Equal(RelativeVolume(mesh), RelativeVolume(result), 10);
        AssertBox(result, mesh.BoundingBox.Min, mesh.BoundingBox.Max, 1e-12);
    }

    [Theory]
    [InlineData(false, 0, 0.125, 0.0625, true)]
    [InlineData(true, 0, 0.125, 0.0625, true)]
    [InlineData(false, 562949953421328.0, 0.125, 0.0625, false)]
    [InlineData(true, 562949953421328.0, 0.125, 0.0625, false)]
    [InlineData(false, 562949953421328.0, 0.25, 0.125, true)]
    [InlineData(true, 562949953421328.0, 0.25, 0.125, true)]
    public void Open_TaperUnionDoesNotSerializeCollapsedOrdinaryRevolution(bool reverse, double shift, double width, double center, bool retainsTree)
    {
        var body = new StepBody();
        int taper = ConstantHeightTaper(body);
        int profile = Rectangle(body, 4, 0.25, width);
        int axis = body.Add($"IFCAXIS1PLACEMENT(#5,#{body.Direction(0, 1, 0)})");
        int revolution = body.Add($"IFCREVOLVEDAREASOLID(#{profile},#{body.Axis(new(-12, center, 0), IfcVector3.UnitZ)},#{axis},{StepBody.Real(Math.PI / 2)})");
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{(reverse ? revolution : taper)},#{(reverse ? taper : revolution)})");
        var model = OpenPlaced("IFC4", body, "CSG", body.Axis(new(0, shift, 0), IfcVector3.UnitZ), union);
        Assert.Empty(model.SkippedRepresentationItems);
        Assert.Empty(model.BooleanImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(Mesh(model));
        AssertClosed(mesh);
        AssertNondegenerate(mesh);
        double volume = RelativeVolume(mesh);
        Assert.InRange(volume, width == 0.125 ? 19.0322 : 19.2284, width == 0.125 ? 19.0324 : 19.2287);
        using var output = new StringWriter();
        model.Save(output);
        var saved = StepReader.Read(new StringReader(output.ToString()));
        Assert.Equal(retainsTree, saved.OfType("IFCREVOLVEDAREASOLID").Any());
        var reopened = IfcModel.Open(new StringReader(output.ToString()));
        Assert.Empty(reopened.SkippedRepresentationItems);
        Assert.Empty(reopened.BooleanImportWarnings);
        var result = Assert.IsType<IfcMesh>(Mesh(reopened));
        AssertClosed(result);
        AssertNondegenerate(result);
        Assert.Equal(volume, RelativeVolume(result), 7);
        AssertBox(result, mesh.BoundingBox.Min, mesh.BoundingBox.Max, 1e-8);
        var axial = result.Vertices.Where(v => v.X < -6).Select(v => v.Y - shift).Distinct().Order().ToArray();
        Assert.Equal(2, axial.Length);
        Assert.Equal(width, axial[1] - axial[0]);
    }

    [Theory]
    [InlineData(false, 0, 2e-15, true)]
    [InlineData(true, 0, 2e-15, true)]
    [InlineData(false, 128, 2e-15, false)]
    [InlineData(true, 128, 2e-15, false)]
    [InlineData(false, 128, 1e-12, true)]
    [InlineData(true, 128, 1e-12, true)]
    public void Open_TaperUnionRejectsLostObliqueGapBelowSatMargin(bool reverse, double shift, double gap, bool accepted)
    {
        var body = new StepBody();
        int taper = ConstantHeightTaper(body);
        int plane = body.Add($"IFCPLANE(#{body.Axis(new(0, 0.375, 0), IfcVector3.UnitY)})");
        int half = body.Add($"IFCHALFSPACESOLID(#{plane},.F.)");
        int clipped = body.Add($"IFCBOOLEANCLIPPINGRESULT(.DIFFERENCE.,#{taper},#{half})");
        var vertices = new List<IfcVector3>();
        var faces = new List<string>();
        int[][] boxFaces = [[1,3,2],[1,4,3],[5,6,7],[5,7,8],[1,2,6],[1,6,5],
            [2,3,7],[2,7,6],[3,4,8],[3,8,7],[4,1,5],[4,5,8]];
        void AddBox(double lower, double upper)
        {
            int offset = vertices.Count;
            foreach (double z in new[] { lower, upper })
                foreach (var (x, y) in new[] { (-4.25, -0.25), (-3.75, -0.25), (-3.75, 0.25), (-4.25, 0.25) })
                    vertices.Add(new(x, y, z + y));
            faces.AddRange(boxFaces.Select(f => $"({string.Join(",", f.Select(i => i + offset))})"));
        }
        AddBox(0.34375, 0.46875);
        AddBox(0.46875 + gap, 0.59375 + gap);
        int coordinates = body.Add($"IFCCARTESIANPOINTLIST3D(({string.Join(",", vertices.Select(p =>
            $"({StepBody.Real(p.X)},{StepBody.Real(p.Y)},{StepBody.Real(p.Z)})"))}))");
        int boxes = body.Add($"IFCTRIANGULATEDFACESET(#{coordinates},$,.T.,({string.Join(",", faces)}),$)");
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{(reverse ? boxes : clipped)},#{(reverse ? clipped : boxes)})");
        var model = OpenPlaced("IFC4", body, "CSG", body.Axis(new(0, 0, shift), IfcVector3.UnitZ), union);
        if (!accepted)
        {
            Assert.Null(Mesh(model));
            Assert.Contains("separation", Assert.Single(model.SkippedRepresentationItems).Reason);
            return;
        }
        Assert.Empty(model.SkippedRepresentationItems);
        Assert.Empty(model.BooleanImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(Mesh(model));
        using var output = new StringWriter();
        model.Save(output);
        var reopened = IfcModel.Open(new StringReader(output.ToString()));
        Assert.Empty(reopened.SkippedRepresentationItems);
        var result = Assert.IsType<IfcMesh>(Mesh(reopened));
        AssertClosed(result);
        AssertNondegenerate(result);
        Assert.Equal(RelativeVolume(mesh), RelativeVolume(result), 8);
        var corner = result.Vertices.Where(v => v.X == -4.25 && v.Y == -0.25).Select(v => v.Z).Distinct().Order().ToArray();
        Assert.Equal(4, corner.Length);
        Assert.True(corner[2] > corner[1]);
    }

    [Theory]
    [InlineData(500, 0)]
    [InlineData(1000, 0)]
    [InlineData(1000, 2e-15)]
    public void Open_TaperUnionPreservesFinelyDividedShells(int strips, double gap)
    {
        var body = new StepBody();
        int taper = ConstantHeightTaper(body);
        var vertices = new List<IfcVector3>();
        var faces = new List<string>();
        void AddBox(double y0, double y1)
        {
            int start = vertices.Count + 1;
            for (int i = 0; i <= strips; i++)
            {
                double x = -24.0 + 16.0 * i / strips;
                vertices.AddRange([new(x, y0, 0), new(x, y1, 0), new(x, y1, 0.5), new(x, y0, 0.5)]);
            }
            void Triangle(int a, int b, int c) => faces.Add($"({a},{b},{c})");
            Triangle(start, start + 2, start + 1);
            Triangle(start, start + 3, start + 2);
            for (int i = 0; i < strips; i++)
                for (int k = 0; k < 4; k++)
                {
                    int a = start + 4 * i + k, b = start + 4 * i + (k + 1) % 4;
                    Triangle(a, b, b + 4); Triangle(a, b + 4, a + 4);
                }
            int end = start + 4 * strips;
            Triangle(end, end + 1, end + 2);
            Triangle(end, end + 2, end + 3);
        }
        AddBox(-0.5, 0);
        AddBox(gap, 0.5 + gap);
        int coordinates = body.Add($"IFCCARTESIANPOINTLIST3D(({string.Join(",", vertices.Select(p =>
            $"({StepBody.Real(p.X)},{StepBody.Real(p.Y)},{StepBody.Real(p.Z)})"))}))");
        int boxes = body.Add($"IFCTRIANGULATEDFACESET(#{coordinates},$,.T.,({string.Join(",", faces)}),$)");
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{taper},#{boxes})");
        // For the nonzero-gap control translate X and Z only, so the tiny
        // original Y separation is representable after placement.
        var origin = new IfcVector3(120.5, gap == 0 ? 85.25 : 0, 3.1);
        var model = OpenPlaced("IFC4", body, "CSG", body.Axis(origin, IfcVector3.UnitZ), union);
        Assert.Empty(model.SkippedRepresentationItems);
        Assert.Empty(model.BooleanImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(Mesh(model));
        Assert.Equal(196 + 2 * (strips * 8 + 4), mesh.TriangleCount);
        AssertClosed(mesh);
        AssertNondegenerate(mesh);
        Assert.InRange(RelativeVolume(mesh), 26.8360, 26.8362);
        using var output = new StringWriter();
        model.Save(output);
        var reopened = IfcModel.Open(new StringReader(output.ToString()));
        Assert.Empty(reopened.SkippedRepresentationItems);
        var result = Assert.IsType<IfcMesh>(Mesh(reopened));
        Assert.Equal(mesh.TriangleCount, result.TriangleCount);
        Assert.Equal(RelativeVolume(mesh), RelativeVolume(result), 7);
        AssertClosed(result);
        AssertNondegenerate(result);
    }

    private static double RelativeVolume(IfcMesh mesh)
    {
        var origin = mesh.Vertices[0];
        double volume = 0;
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]] - origin;
            var b = mesh.Vertices[mesh.Indices[i + 1]] - origin;
            var c = mesh.Vertices[mesh.Indices[i + 2]] - origin;
            volume += IfcVector3.Dot(a, IfcVector3.Cross(b, c)) / 6;
        }
        return volume;
    }

    private static void AssertNondegenerate(IfcMesh mesh)
    {
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]];
            var b = mesh.Vertices[mesh.Indices[i + 1]];
            var c = mesh.Vertices[mesh.Indices[i + 2]];
            Assert.NotEqual(IfcVector3.Zero, IfcVector3.Cross(b - a, c - a));
        }
    }

    private static IfcModel OpenTaperIntersection(double shift, bool reverse, bool widerGap, double center, double width, bool mapped = false, bool mirrored = false)
    {
        var body = new StepBody();
        double gap = widerGap ? 1e-5 : 16 * (Math.BitIncrement(Math.Tau) - Math.Tau);
        int taper = Taper(body, angle: Math.Tau - gap);
        int section = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,$,{StepBody.Real(width)},4.)");
        int extrusionFrame = body.Axis(new(center, 0, -6), IfcVector3.UnitZ);
        int extrusion = body.Add($"IFCEXTRUDEDAREASOLID(#{section},#{extrusionFrame},#{body.Direction(0, 0, 1)},12.)");
        int intersection = body.Add($"IFCBOOLEANRESULT(.INTERSECTION.,#{(reverse ? extrusion : taper)},#{(reverse ? taper : extrusion)})");
        int product = body.Axis(new(0, 0, shift), IfcVector3.UnitZ);
        if (!mapped) return OpenPlaced("IFC4", body, "CSG", product, intersection);
        int representation = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','CSG',(#{intersection}))");
        int map = body.Add($"IFCREPRESENTATIONMAP(#6,#{representation})");
        int y = body.Direction(0, mirrored ? -1 : 1, 0);
        int target = body.Add($"IFCCARTESIANTRANSFORMATIONOPERATOR3D($,#{y},#5,$,$)");
        int item = body.Add($"IFCMAPPEDITEM(#{map},#{target})");
        return OpenPlaced("IFC4", body, "MappedRepresentation", product, item);
    }

    [Theory]
    [InlineData(4503599627370496.0)]
    [InlineData(9007199254740992.0)]
    public void Open_DiagonalAxisWithCancellingProfileAndProductOrigins(double offset)
    {
        var expected = Read(0);
        var actual = Read(offset);
        Assert.Equal(expected.Indices, actual.Indices);
        Assert.Equal(expected.Vertices.Count, actual.Vertices.Count);
        for (int i = 0; i < expected.Vertices.Count; i++)
            Assert.True((expected.Vertices[i] - actual.Vertices[i]).Length < 1e-8);
        Assert.Equal(SignedVolume(expected), SignedVolume(actual), 7);

        static IfcMesh Read(double shift)
        {
            var body = new StepBody();
            int start = Rectangle(body, shift + 8, 2, 2, y: shift);
            int end = Rectangle(body, shift + 8, 1, 1, y: shift);
            int axis = body.Add($"IFCAXIS1PLACEMENT(#{body.Point(shift, shift, 0)},#{body.Direction(3, 4, 0)})");
            int taper = body.Add($"IFCREVOLVEDAREASOLIDTAPERED(#{start},#6,#{axis},{StepBody.Real(Math.PI / 2)},#{end})");
            int product = body.Axis(new(-shift, -shift, 0), IfcVector3.UnitZ);
            var model = OpenPlaced("IFC4", body, "AdvancedSweptSolid", product, taper);
            Assert.Empty(model.SkippedRepresentationItems);
            using var output = new StringWriter();
            model.Save(output);
            return Assert.IsType<IfcMesh>(Mesh(IfcModel.Open(new StringReader(output.ToString()))));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Open_UnionWithCancellingSolidAndProductOrigins(bool reverse)
    {
        var expected = Read(0, reverse);
        var actual = Read(4503599627370496.0, reverse);
        Assert.Equal(208, actual.TriangleCount);
        AssertBox(actual, expected.BoundingBox.Min, expected.BoundingBox.Max, 1e-8);
        Assert.Equal(SignedVolume(expected), SignedVolume(actual), 7);
        Assert.Equal(expected.Vertices.Count, actual.Vertices.Count);
        Assert.All(actual.Vertices, p => Assert.Contains(expected.Vertices, q => (p - q).Length < 1e-8));

        static IfcMesh Read(double shift, bool reverse)
        {
            var body = new StepBody();
            int taper = Taper(body, placement: body.Axis(new(0, shift, 0), IfcVector3.UnitZ));
            int section = body.Add("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,4.,8.)");
            int extrusionFrame = body.Axis(new(20, shift, 0), IfcVector3.UnitZ);
            int extrusion = body.Add($"IFCEXTRUDEDAREASOLID(#{section},#{extrusionFrame},#{body.Direction(0, 0, 1)},2.)");
            int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{(reverse ? extrusion : taper)},#{(reverse ? taper : extrusion)})");
            int product = body.Axis(new(0, -shift, 0), IfcVector3.UnitZ);
            var model = OpenPlaced("IFC4", body, "CSG", product, union);
            Assert.Empty(model.SkippedRepresentationItems);
            using var output = new StringWriter();
            model.Save(output);
            var reopened = IfcModel.Open(new StringReader(output.ToString()));
            Assert.Empty(reopened.SkippedRepresentationItems);
            return Assert.IsType<IfcMesh>(Mesh(reopened));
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
    [InlineData(4503599627370496.0)]
    [InlineData(9007199254740992.0)]
    public void Open_AxisPointAlongLineDoesNotChangeGeometry(double ordinate)
    {
        var body = new StepBody();
        var actual = Mesh(Open("IFC4", body, "AdvancedSweptSolid", Taper(body, axisOrigin: new IfcVector3(0, ordinate, 0))));
        var control = new StepBody();
        var expected = Mesh(Open("IFC4", control, "AdvancedSweptSolid", Taper(control)));
        Assert.NotNull(actual);
        Assert.NotNull(expected);
        Assert.Equal(expected.Vertices, actual.Vertices);
        Assert.Equal(expected.Indices, actual.Indices);
    }

    [Theory]
    [InlineData(4503599627370496.0, false)]
    [InlineData(9007199254740992.0, false)]
    [InlineData(4503599627370496.0, true)]
    [InlineData(9007199254740992.0, true)]
    public void Open_CancellingPlacementsKeepLocalCorners(double offset, bool mapped)
    {
        var body = new StepBody();
        int solid = body.Axis(new(0, mapped ? 0 : offset, 0), IfcVector3.UnitZ);
        int product = body.Axis(new(0, -offset, 0), IfcVector3.UnitZ);
        int taper = Taper(body, placement: solid);
        IfcModel model;
        if (mapped)
        {
            int rep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','AdvancedSweptSolid',(#{taper}))");
            int map = body.Add($"IFCREPRESENTATIONMAP(#6,#{rep})");
            int target = body.Add($"IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#{body.Point(0, offset, 0)},$,$)");
            int item = body.Add($"IFCMAPPEDITEM(#{map},#{target})");
            model = OpenPlaced("IFC4", body, "MappedRepresentation", product, item);
        }
        else model = OpenPlaced("IFC4", body, "AdvancedSweptSolid", product, taper);
        var actual = Mesh(model);
        var control = new StepBody();
        var expected = Mesh(Open("IFC4", control, "AdvancedSweptSolid", Taper(control)));
        Assert.NotNull(actual);
        Assert.NotNull(expected);
        Assert.Equal(expected.Vertices, actual.Vertices);
        Assert.Equal(expected.Indices, actual.Indices);
        Assert.Empty(model.SkippedRepresentationItems);
        using var output = new StringWriter();
        model.Save(output);
        var reopened = Mesh(IfcModel.Open(new StringReader(output.ToString())));
        Assert.NotNull(reopened);
        AssertBox(reopened, expected.BoundingBox.Min, expected.BoundingBox.Max, 1e-7);
        Assert.Equal(SignedVolume(expected), SignedVolume(reopened), 7);
    }

    [Theory]
    [InlineData("0.3,0.4", true)]
    [InlineData("3.,4.", true)]
    [InlineData("3.,4.00001", false)]
    public void Open_EquivalentDirectionRatiosMatch(string ratios, bool accepted)
    {
        var body = new StepBody();
        int start = Rectangle(body, 4, 2, 2, ratios: "3.,4.");
        int end = Rectangle(body, 4, 1, 1, ratios: ratios);
        int axis = body.Add($"IFCAXIS1PLACEMENT(#5,#{body.Direction(0, 1, 0)})");
        int taper = body.Add($"IFCREVOLVEDAREASOLIDTAPERED(#{start},#6,#{axis},{StepBody.Real(Math.PI / 2)},#{end})");
        var model = Open("IFC4", body, "AdvancedSweptSolid", taper);
        if (accepted)
        {
            var mesh = Mesh(model);
            Assert.NotNull(mesh);
            AssertClosed(mesh);
            Assert.Equal(196, mesh.TriangleCount);
        }
        else
        {
            Assert.Null(Mesh(model));
            Assert.Contains("orientations", Assert.Single(model.SkippedRepresentationItems).Reason);
        }
    }

    [Theory]
    [InlineData(0.01)]
    [InlineData(0.02)]
    public void Open_ThinAxiallyMovingTaperHasNoCrossedSectionsAfterSaving(double height)
    {
        var body = new StepBody();
        int start = Rectangle(body, 4, 2, height);
        int end = Rectangle(body, 4, 1, height / 2, y: -4);
        int axis = body.Add($"IFCAXIS1PLACEMENT(#5,#{body.Direction(0, 1, 0)})");
        int taper = body.Add($"IFCREVOLVEDAREASOLIDTAPERED(#{start},#6,#{axis},{StepBody.Real(Math.PI / 2)},#{end})");
        var model = Open("IFC4", body, "AdvancedSweptSolid", taper);
        var source = Mesh(model);
        Assert.NotNull(source);
        Assert.True(source.Vertices.Count > 100);
        AssertClosed(source);
        using var output = new StringWriter();
        model.Save(output);
        var mesh = Mesh(IfcModel.Open(new StringReader(output.ToString())));
        Assert.NotNull(mesh);
        int sections = source.Vertices.Count / 4 - 1;
        for (int i = 0; i < sections; i += Math.Max(1, sections / 16))
            foreach (double t in new[] { 0.125, 0.25, 0.5, 0.75, 0.875 })
                AssertNonCrossingSlice(mesh, (i + t) * Math.PI / (2 * sections));
        double volume = 4 * Math.PI / 2 * 7 / 3 * height / 2;
        Assert.InRange(SignedVolume(mesh), volume * 0.99, volume * 1.01);
    }

    private static void AssertNonCrossingSlice(IfcMesh mesh, double angle)
    {
        var radial = new IfcVector3(Math.Cos(angle), 0, -Math.Sin(angle));
        var normal = new IfcVector3(Math.Sin(angle), 0, Math.Cos(angle));
        var segments = new List<(IfcVector3 A, IfcVector3 B)>();
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var points = new List<IfcVector3>(2);
            for (int j = 0; j < 3; j++)
            {
                int ia = mesh.Indices[i + j], ib = mesh.Indices[i + (j + 1) % 3];
                // Adjacent faces share an indexed edge. Intersect it in the
                // same direction so their common slice endpoint is exact.
                var a = mesh.Vertices[Math.Min(ia, ib)];
                var b = mesh.Vertices[Math.Max(ia, ib)];
                double x = IfcVector3.Dot(normal, a), y = IfcVector3.Dot(normal, b);
                if ((x < 0) == (y < 0)) continue;
                var p = a + (b - a) * (x / (x - y));
                double r = IfcVector3.Dot(radial, p);
                if (r > 0) points.Add(new IfcVector3(r, p.Y, 0));
            }
            if (points.Count == 2) segments.Add((points[0], points[1]));
        }
        Assert.Equal(8, segments.Count);
        for (int i = 0; i < segments.Count; i++)
            for (int j = i + 1; j < segments.Count; j++)
            {
                var (a, b) = segments[i];
                var (c, d) = segments[j];
                double p = Cross(a, b, c), q = Cross(a, b, d);
                double r = Cross(c, d, a), s = Cross(c, d, b);
                Assert.False(p * q < -1e-24 && r * s < -1e-24, FormattableString.Invariant($"Section crossing at {angle:R}: {a}--{b}, {c}--{d} ({p:R},{q:R},{r:R},{s:R})"));
            }

        static double Cross(IfcVector3 a, IfcVector3 b, IfcVector3 c) => IfcVector3.Cross(b - a, c - a).Z;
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

    [Theory]
    [InlineData(3.0, -3.0, 1.0, -1.0, true, 4.5155)]
    [InlineData(3.0, -3.0, 1.0, -1.0, false, 10.1348)]
    [InlineData(2.8, -2.8, 1.0, 1.0, true, 9.4802)]
    [InlineData(2.8, -2.8, 1.0, 1.0, false, 5.1701)]
    public void Open_HalfSpaceClipOfTaperKeepsClosedVolumeAfterSaving(double px, double pz,
        double ny, double nz, bool agreement, double expectedVolume)
    {
        var body = new StepBody();
        int taper = Taper(body);
        int placement = body.Axis(new(px, 0, pz), new IfcVector3(0, ny, nz));
        int plane = body.Add($"IFCPLANE(#{placement})");
        int halfSpace = body.Add($"IFCHALFSPACESOLID(#{plane},{(agreement ? ".T." : ".F.")})");
        int difference = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{taper},#{halfSpace})");
        var model = Open("IFC4", body, "CSG", difference);
        Assert.Empty(model.SkippedRepresentationItems);
        var mesh = Mesh(model);
        Assert.NotNull(mesh);
        Assert.InRange(SignedVolume(mesh), expectedVolume - 1e-3, expectedVolume + 1e-3);
        using var output = new StringWriter();
        model.Save(output);
        var reopened = Mesh(IfcModel.Open(new StringReader(output.ToString())));
        Assert.NotNull(reopened);
        Assert.Equal(SignedVolume(mesh), SignedVolume(reopened), 7);
    }

    // A shift moves the boundary coordinates one way and Position the other, so the corners stay where they are.
    // It assumes a +Y axis, where local X is world +X and local Y is world -Z.
    private static int BoundedHalfSpace(StepBody body, IfcVector3 point, IfcVector3 normal, bool agreement,
        double shift = 0, bool clockwise = false)
    {
        int placement = body.Axis(point, normal);
        int plane = body.Add($"IFCPLANE(#{placement})");
        int position = body.Axis(point + new IfcVector3(-shift, 0, shift), normal);
        int p1 = body.Point(shift - 20, shift - 20), p2 = body.Point(shift + 20, shift - 20);
        int p3 = body.Point(shift + 20, shift + 20), p4 = body.Point(shift - 20, shift + 20);
        if (clockwise) (p2, p4) = (p4, p2);
        int boundary = body.Add($"IFCPOLYLINE((#{p1},#{p2},#{p3},#{p4},#{p1}))");
        return body.Add($"IFCPOLYGONALBOUNDEDHALFSPACE(#{plane},{(agreement ? ".T." : ".F.")},#{position},#{boundary})");
    }

    private static int Cube(StepBody body, double x, double y, double baseZ, double size)
    {
        int profile = Rectangle(body, x, size, size, y: y);
        int position = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(0, 0, baseZ)},$,$)");
        return body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{position},#{body.Direction(0, 0, 1)},{StepBody.Real(size)})");
    }

    private static string SaveText(IfcModel model)
    {
        using var output = new StringWriter();
        model.Save(output);
        return output.ToString();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Open_BoundedHalfSpaceCutOfTaperIsNotWrittenAsOpenShell(bool agreement)
    {
        var body = new StepBody();
        int taper = Taper(body);
        int cut = BoundedHalfSpace(body, new IfcVector3(3, 0, -3), new IfcVector3(0, 1, -1), agreement);
        int difference = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{taper},#{cut})");
        var model = Open("IFC4", body, "CSG", difference);
        // The bounded clip evaluates to an open shell, which cannot be exported as a closed solid and
        // cannot be written as a polygonal bounded half-space. The item is reported, and saving succeeds.
        Assert.Null(Mesh(model));
        Assert.Contains("polygonal bounded half-space", Assert.Single(model.SkippedRepresentationItems, item => item.ItemId == difference).Reason);
        Assert.NotNull(IfcModel.Open(new StringReader(SaveText(model))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Open_BoundedHalfSpaceRemovingWholeTaperIsWritableAfterSaving(bool agreement)
    {
        var body = new StepBody();
        int taper = Taper(body);
        int cut = BoundedHalfSpace(body, new IfcVector3(0, -2, 0), new IfcVector3(0, 1, 0), agreement);
        int difference = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{taper},#{cut})");
        var model = Open("IFC4", body, "CSG", difference);
        // The plane removes the side away from the taper for agreement=true (196 triangles remain) and the whole taper otherwise.
        Assert.Equal(agreement ? 196 : 0, Mesh(model)?.TriangleCount ?? 0);
        string saved = SaveText(model);
        Assert.NotNull(IfcModel.Open(new StringReader(saved)));
    }

    [Theory]
    [InlineData("DIFFERENCE", true)]
    [InlineData("INTERSECTION", true)]
    [InlineData("DIFFERENCE", false)]
    [InlineData("INTERSECTION", false)]
    public void Open_BoundedClipOfEmptyTaperDoesNotDiscardDisjointUnion(string operation, bool tessellation)
    {
        var body = new StepBody();
        int taper = Taper(body);
        int first = BoundedHalfSpace(body, new IfcVector3(0, -2, 0), IfcVector3.UnitY, false);
        int empty = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{taper},#{first})");
        int second = BoundedHalfSpace(body, new IfcVector3(0, 0, 0), IfcVector3.UnitY, true);
        int clipped = body.Add($"IFCBOOLEANRESULT(.{operation}.,#{empty},#{second})");
        int cube = Cube(body, 10, 0, 0, 0.5);
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{clipped},#{cube})");
        var model = Open("IFC4", body, "CSG", union);
        Assert.Empty(model.SkippedRepresentationItems);
        Assert.Empty(model.BooleanImportWarnings);
        var mesh = Mesh(model);
        Assert.NotNull(mesh);
        AssertClosed(mesh);
        Assert.Equal(0.125, SignedVolume(mesh), 9);
        AssertBox(mesh, new IfcVector3(9.75, -0.25, 0), new IfcVector3(10.25, 0.25, 0.5));
        model.UseTessellationInIfc4 = tessellation;
        var reopened = IfcModel.Open(new StringReader(SaveText(model)));
        Assert.Empty(reopened.SkippedRepresentationItems);
        Assert.Empty(reopened.BooleanImportWarnings);
        var reopenedMesh = Mesh(reopened);
        Assert.NotNull(reopenedMesh);
        Assert.Equal(0.125, SignedVolume(reopenedMesh), 9);
        AssertBox(reopenedMesh, mesh.BoundingBox.Min, mesh.BoundingBox.Max);
    }

    [Theory]
    [InlineData("0.,0.,1.", false)]
    [InlineData("0.,1.,5.E-14", false)]
    [InlineData("0.,1.,1.E-170", true)]
    public void Open_FirstBoundedCutterUsesExplicitProjectedReference(string ratios, bool tessellation)
    {
        var body = new StepBody();
        int taper = Taper(body);
        var origin = new IfcVector3(0, -2, 0);
        int plane = body.Add($"IFCPLANE(#{body.Axis(origin, IfcVector3.UnitY)})");
        int position = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(0, -2, 0)},"
            + $"#{body.Direction(0, 1, 0)},#{body.Add($"IFCDIRECTION(({ratios}))")})");
        int a = body.Point(-1, -1), b = body.Point(6, -1), c = body.Point(6, 6), d = body.Point(-1, 6);
        int boundary = body.Add($"IFCPOLYLINE((#{a},#{b},#{c},#{d},#{a}))");
        int first = body.Add($"IFCPOLYGONALBOUNDEDHALFSPACE(#{plane},.F.,#{position},#{boundary})");
        int clip = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{taper},#{first})");
        int second = BoundedHalfSpace(body, new(0, 10, 0), IfcVector3.UnitY, false);
        clip = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{clip},#{second})");
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{clip},#{Cube(body, 10, 0, 0, 0.5)})");
        var model = Open("IFC4", body, "CSG", union);
        model.UseTessellationInIfc4 = tessellation;
        Assert.Empty(model.BooleanImportWarnings);
        Assert.Empty(model.SkippedRepresentationItems);
        var mesh = Assert.IsType<IfcMesh>(Mesh(model));
        Assert.InRange(SignedVolume(mesh), 11.059, 11.060);
        var reopened = Assert.IsType<IfcMesh>(Mesh(IfcModel.Open(new StringReader(SaveText(model)))));
        Assert.Equal(SignedVolume(mesh), SignedVolume(reopened), 8);
        AssertBox(reopened, mesh.BoundingBox.Min, mesh.BoundingBox.Max);
    }

    [Theory]
    [InlineData(false, 0.125)]
    [InlineData(true, 1)]
    public void Open_EmptyOrdinaryClipNeedsValidSourcePlane(bool zeroAxis, double expectedVolume)
    {
        var body = new StepBody();
        int taper = Taper(body);
        int plane = body.Add($"IFCPLANE(#{body.Axis(new(0, 0, -10), zeroAxis ? IfcVector3.Zero : IfcVector3.UnitZ)})");
        int first = body.Add($"IFCHALFSPACESOLID(#{plane},.F.)");
        int empty = body.Add($"IFCBOOLEANCLIPPINGRESULT(.DIFFERENCE.,#{taper},#{first})");
        int second = BoundedHalfSpace(body, IfcVector3.Zero, IfcVector3.UnitY, true);
        int clipped = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{empty},#{second})");
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{clipped},#{Cube(body, 10, 0, 0, 0.5)})");
        AssertRepeatedClip(body, union, expectedVolume);
    }

    [Theory]
    [InlineData("1.,1.,1.", "1.,4.,-5.", "1.,0.,0.", 1)]
    [InlineData("1.,1.,1.", "1.,4.,-4.99", "1.,0.,0.", 0.125)]
    [InlineData("1.,1.,1.", "1.,4.,-5.00000000000000001", "1.,0.,0.", 0.125)]
    [InlineData("0.,1.,0.", "0.3,0.4,0.", "3.,4.,0.", 1)]
    [InlineData("0.,1.,0.", "0.,1.,0.", "0.,1.,1.E-170", 0.125)]
    public void Open_EmptyBoundedClipChecksStoredPlacementRatios(string normal, string axis, string reference, double expectedVolume)
    {
        var body = new StepBody();
        int point = body.Point(0, 0, 0);
        int plane = body.Add($"IFCPLANE(#{Placement(normal, "1.,0.,0.")})");
        int position = Placement(axis, reference);
        int a = body.Point(-20, -20), b = body.Point(20, -20), c = body.Point(20, 20), d = body.Point(-20, 20);
        int boundary = body.Add($"IFCPOLYLINE((#{a},#{b},#{c},#{d},#{a}))");
        AssertRepeatedClip(body, RepeatedClipUnion(body, plane, position, boundary), expectedVolume);

        int Direction(string ratios) => body.Add($"IFCDIRECTION(({ratios}))");
        int Placement(string z, string x) => body.Add($"IFCAXIS2PLACEMENT3D(#{point},#{Direction(z)},#{Direction(x)})");
    }

    [Theory]
    [InlineData("plain polyline", 0.125)]
    [InlineData("polyline", 0.125)]
    [InlineData("indexed", 0.125)]
    [InlineData("implicit indexed", 0.125)]
    [InlineData("trailing comma", 1)]
    [InlineData("invalid index", 1)]
    public void Open_EmptyBoundedClipReadsBoundarySeparators(string kind, double expectedVolume)
    {
        var body = new StepBody();
        int position = body.Axis(IfcVector3.Zero, IfcVector3.UnitY);
        int plane = body.Add($"IFCPLANE(#{position})");
        int boundary;
        if (kind == "plain polyline")
        {
            int a = body.Point(-20, -20), b = body.Point(20, -20), c = body.Point(20, 20), d = body.Point(-20, 20);
            boundary = body.Add($"IFCPOLYLINE((#{a},#{b},#{c},#{d},#{a}))");
        }
        else if (kind is "polyline" or "trailing comma")
        {
            int a = body.Point(-20, -20), b = body.Add(@"IFCCARTESIANPOINT((\F\20.\N\,-20.))");
            int c = body.Point(20, 20), d = body.Point(-20, 20);
            string tail = kind == "trailing comma" ? @",\N\" : "";
            boundary = body.Add($@"IFCPOLYLINE(\N\(#{a},\N\#{b}\F\,#{c},#{d},#{a}{tail})\F\)");
        }
        else
        {
            bool implicitSegments = kind == "implicit indexed";
            string closing = implicitSegments ? ",(-20.,-20.)" : "";
            int points = body.Add($@"IFCCARTESIANPOINTLIST2D(\N\((-20.,-20.),\F\(\N\20.,-20.)\N\,(20.,20.),(-20.,20.){closing})\F\)");
            int last = kind == "invalid index" ? 5 : 1;
            string segments = implicitSegments ? @"\N\$\F\" : $@"(\N\IFCLINEINDEX\F\((1,\N\2,3)),IFCLINEINDEX((3,4,{last})))";
            boundary = body.Add($@"IFCINDEXEDPOLYCURVE(\N\#{points}\F\,{segments},.F.)");
        }
        AssertRepeatedClip(body, RepeatedClipUnion(body, plane, position, boundary), expectedVolume);
    }

    [Fact]
    public void Open_AllocationsForRepeatedEmptyClipsGrowWithChainLength()
    {
        double Allocation(int clips)
        {
            var body = new StepBody();
            int taper = Taper(body);
            int position = body.Axis(new(0, -2, 0), IfcVector3.UnitY);
            int plane = body.Add($"IFCPLANE(#{position})");
            var ring = Enumerable.Range(0, 384).Select(i =>
            {
                double angle = i * Math.Tau / 384, radius = (i % 2 == 0 ? 22 : 20);
                return body.Point(radius * Math.Cos(angle), radius * Math.Sin(angle));
            }).ToArray();
            int boundary = body.Add("IFCPOLYLINE((" + string.Join(",", ring.Append(ring[0]).Select(id => $"#{id}")) + "))");
            int cutoff = body.Add($"IFCPOLYGONALBOUNDEDHALFSPACE(#{plane},.F.,#{position},#{boundary})");
            int first = BoundedHalfSpace(body, new(0, -2, 0), IfcVector3.UnitY, false);
            int clip = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{taper},#{first})");
            for (int i = 1; i < clips; i++)
                clip = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{clip},#{cutoff})");
            int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{clip},#{Cube(body, 10, 0, 0, 0.5)})");
            _ = Open("IFC4", body, "CSG", union);
            long start = GC.GetAllocatedBytesForCurrentThread();
            var model = Open("IFC4", body, "CSG", union);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            Assert.Empty(model.SkippedRepresentationItems);
            Assert.Equal(0.125, SignedVolume(Assert.IsType<IfcMesh>(Mesh(model))), 9);
            return allocated;
        }

        double one = Allocation(1), sixteen = Allocation(16), thirtyTwo = Allocation(32);
        Assert.True(thirtyTwo - one < 2.5 * (sixteen - one), $"Allocated {one:N0}, {sixteen:N0}, {thirtyTwo:N0} bytes.");
    }

    private static int RepeatedClipUnion(StepBody body, int plane, int position, int boundary)
    {
        int taper = Taper(body);
        int first = BoundedHalfSpace(body, new(0, -2, 0), IfcVector3.UnitY, false);
        int empty = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{taper},#{first})");
        int second = body.Add($"IFCPOLYGONALBOUNDEDHALFSPACE(#{plane},.T.,#{position},#{boundary})");
        int clipped = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{empty},#{second})");
        return body.Add($"IFCBOOLEANRESULT(.UNION.,#{clipped},#{Cube(body, 10, 0, 0, 0.5)})");
    }

    private static void AssertRepeatedClip(StepBody body, int union, double expectedVolume)
    {
        int fallback = Cube(body, 20, 0, 0, 1);
        int rep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','SweptSolid',(#{fallback}))");
        var model = OpenWithFallback("IFC4", body, "CSG", rep, union);
        var mesh = Assert.IsType<IfcMesh>(Mesh(model));
        Assert.Equal(expectedVolume, SignedVolume(mesh), 9);
        if (expectedVolume == 1)
        {
            Assert.NotEmpty(model.BooleanImportWarnings);
            AssertBox(mesh, new(19.5, -0.5, 0), new(20.5, 0.5, 1));
        }
        else
        {
            Assert.Empty(model.BooleanImportWarnings);
            Assert.Empty(model.SkippedRepresentationItems);
            AssertBox(mesh, new(9.75, -0.25, 0), new(10.25, 0.25, 0.5));
        }
        var reopened = Assert.IsType<IfcMesh>(Mesh(IfcModel.Open(new StringReader(SaveText(model)))));
        Assert.Equal(expectedVolume, SignedVolume(reopened), 9);
        AssertBox(reopened, mesh.BoundingBox.Min, mesh.BoundingBox.Max);
    }

    // At 2^40 the shoelace sum of the raw boundary coordinates rounds to zero.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Open_BoundedCutterFarFromItsPositionStillClips(bool shiftSecond, bool clockwise)
    {
        const double shift = 1099511627776;
        var body = new StepBody();
        int taper = Taper(body);
        int first = BoundedHalfSpace(body, new IfcVector3(0, -2, 0), IfcVector3.UnitY, false,
            shiftSecond ? 0 : shift, clockwise);
        int clipped = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{taper},#{first})");
        if (shiftSecond)
        {
            int second = BoundedHalfSpace(body, IfcVector3.Zero, IfcVector3.UnitY, true, shift, clockwise);
            clipped = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{clipped},#{second})");
        }
        int cube = Cube(body, 10, 0, 0, 0.5);
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{clipped},#{cube})");
        var model = Open("IFC4", body, "CSG", union);
        Assert.Empty(model.SkippedRepresentationItems);
        Assert.Empty(model.BooleanImportWarnings);
        var mesh = Mesh(model);
        Assert.NotNull(mesh);
        AssertClosed(mesh);
        Assert.Equal(0.125, SignedVolume(mesh), 9);
        using var saved = new StringReader(SaveText(model));
        var reopened = Mesh(IfcModel.Open(saved));
        Assert.NotNull(reopened);
        Assert.Equal(0.125, SignedVolume(reopened), 9);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("(IFCLINEINDEX((1,2,3)),IFCLINEINDEX((3,4,1)))")]
    [InlineData("(IFCLINEINDEX((1,2,3,4,1)))")]
    public void Open_ClosedIndexedSecondCutterKeepsEmptyTaper(string? segments)
    {
        var body = new StepBody();
        int taper = Taper(body);
        int first = BoundedHalfSpace(body, new IfcVector3(0, -2, 0), IfcVector3.UnitY, false);
        int empty = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{taper},#{first})");
        int placement = body.Axis(IfcVector3.Zero, IfcVector3.UnitY);
        int plane = body.Add($"IFCPLANE(#{placement})");
        string closing = segments is null ? ",(-20.,-20.)" : "";
        int points = body.Add($"IFCCARTESIANPOINTLIST2D(((-20.,-20.),(20.,-20.),(20.,20.),(-20.,20.){closing}))");
        int boundary = body.Add($"IFCINDEXEDPOLYCURVE(#{points},{segments ?? "$"},.F.)");
        int second = body.Add($"IFCPOLYGONALBOUNDEDHALFSPACE(#{plane},.T.,#{placement},#{boundary})");
        int clipped = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{empty},#{second})");
        int cube = Cube(body, 10, 0, 0, 0.5);
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{clipped},#{cube})");
        var model = Open("IFC4", body, "CSG", union);
        Assert.Empty(model.SkippedRepresentationItems);
        Assert.Empty(model.BooleanImportWarnings);
        var mesh = Mesh(model);
        Assert.NotNull(mesh);
        Assert.Equal(0.125, SignedVolume(mesh), 9);
    }

    [Fact]
    public void Open_EmptyBoundedClipAcceptsOmittedOptionalDirections()
    {
        var body = new StepBody();
        int taper = Taper(body);
        int first = BoundedHalfSpace(body, new IfcVector3(0, -2, 0), IfcVector3.UnitY, false);
        int empty = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{taper},#{first})");
        int placement = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(0, 0, 0)},$,$)");
        int plane = body.Add($"IFCPLANE(#{placement})");
        int p1 = body.Point(-20, -20), p2 = body.Point(20, -20), p3 = body.Point(20, 20), p4 = body.Point(-20, 20);
        int boundary = body.Add($"IFCPOLYLINE((#{p1},#{p2},#{p3},#{p4},#{p1}))");
        int second = body.Add($"IFCPOLYGONALBOUNDEDHALFSPACE(#{plane},.T.,#{placement},#{boundary})");
        int clipped = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{empty},#{second})");
        int cube = Cube(body, 10, 0, 0, 0.5);
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{clipped},#{cube})");
        var model = Open("IFC4", body, "CSG", union);
        Assert.Empty(model.SkippedRepresentationItems);
        Assert.Empty(model.BooleanImportWarnings);
        var mesh = Mesh(model);
        Assert.NotNull(mesh);
        Assert.Equal(0.125, SignedVolume(mesh), 9);
    }

    [Theory]
    [InlineData("2D position location")]
    [InlineData("2D base surface location")]
    [InlineData("2D position axis")]
    [InlineData("2D position reference")]
    [InlineData("2D base surface axis")]
    [InlineData("2D base surface reference")]
    [InlineData("lone position axis")]
    [InlineData("lone position reference")]
    [InlineData("star position directions")]
    [InlineData("missing position directions")]
    public void Open_SecondBoundedCutterWithMalformedAxis2PlacementSelectsCompleteFallback(string defect)
    {
        var body = new StepBody();
        int taper = Taper(body);
        int first = BoundedHalfSpace(body, new IfcVector3(0, -2, 0), IfcVector3.UnitY, false);
        int empty = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{taper},#{first})");
        int point = body.Point(0, 0, 0);
        int flatPoint = body.Point(0, 0);
        int axis = body.Direction(0, 1, 0);
        int flatDirection = body.Add("IFCDIRECTION((0.,1.))");
        int reference = body.Direction(1, 0, 0);
        int planePlacement = defect switch
        {
            "2D base surface location" => body.Add($"IFCAXIS2PLACEMENT3D(#{flatPoint},#{axis},#{reference})"),
            "2D base surface axis" => body.Add($"IFCAXIS2PLACEMENT3D(#{point},#{flatDirection},#{reference})"),
            "2D base surface reference" => body.Add($"IFCAXIS2PLACEMENT3D(#{point},#{axis},#{flatDirection})"),
            _ => body.Axis(IfcVector3.Zero, IfcVector3.UnitY),
        };
        int position = defect switch
        {
            "2D position location" => body.Add($"IFCAXIS2PLACEMENT3D(#{flatPoint},#{axis},#{reference})"),
            "2D position axis" => body.Add($"IFCAXIS2PLACEMENT3D(#{point},#{flatDirection},#{reference})"),
            "2D position reference" => body.Add($"IFCAXIS2PLACEMENT3D(#{point},#{axis},#{flatDirection})"),
            "lone position axis" => body.Add($"IFCAXIS2PLACEMENT3D(#{point},#{axis},$)"),
            "lone position reference" => body.Add($"IFCAXIS2PLACEMENT3D(#{point},$,#{reference})"),
            "star position directions" => body.Add($"IFCAXIS2PLACEMENT3D(#{point},*,*)"),
            "missing position directions" => body.Add($"IFCAXIS2PLACEMENT3D(#{point})"),
            _ => body.Axis(IfcVector3.Zero, IfcVector3.UnitY),
        };
        int plane = body.Add($"IFCPLANE(#{planePlacement})");
        int c1 = body.Point(-20, -20), c2 = body.Point(20, -20), c3 = body.Point(20, 20), c4 = body.Point(-20, 20);
        int boundary = body.Add($"IFCPOLYLINE((#{c1},#{c2},#{c3},#{c4},#{c1}))");
        int second = body.Add($"IFCPOLYGONALBOUNDEDHALFSPACE(#{plane},.T.,#{position},#{boundary})");
        int clipped = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{empty},#{second})");
        int cube = Cube(body, 10, 0, 0, 0.5);
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{clipped},#{cube})");
        int fallback = Cube(body, 20, 0, 0, 1);
        int rep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','SweptSolid',(#{fallback}))");
        var model = OpenWithFallback("IFC4", body, "CSG", rep, union);
        var mesh = Mesh(model);
        Assert.NotNull(mesh);
        Assert.Equal(1, SignedVolume(mesh), 9);
        Assert.Contains(model.BooleanImportWarnings, warning => warning.Contains("polygonal bounded half-space", StringComparison.Ordinal));
        var reopened = Mesh(IfcModel.Open(new StringReader(SaveText(model))));
        Assert.NotNull(reopened);
        Assert.Equal(1, SignedVolume(reopened), 9);
    }

    [Theory]
    [InlineData("axis reference")]
    [InlineData("reference direction")]
    [InlineData("direction ratio")]
    [InlineData("location component")]
    [InlineData("omitted directions")]
    [InlineData("base surface axis reference")]
    public void Open_EmptyBoundedClipAcceptsPrintControlsInSecondCutterPlacement(string defect)
    {
        var body = new StepBody();
        int taper = Taper(body);
        int first = BoundedHalfSpace(body, new IfcVector3(0, -2, 0), IfcVector3.UnitY, false);
        int empty = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{taper},#{first})");
        int point = body.Point(0, 0, 0);
        int axis = body.Direction(0, 1, 0);
        int reference = body.Direction(1, 0, 0);
        int planePlacement = defect switch
        {
            "base surface axis reference" => body.Add($"IFCAXIS2PLACEMENT3D(#{point},\\N\\#{axis}\\F\\,#{reference})"),
            "omitted directions" => body.Add($"IFCAXIS2PLACEMENT3D(#{point},\\N\\$\\F\\,\\N\\$\\F\\)"),
            _ => body.Axis(IfcVector3.Zero, IfcVector3.UnitY),
        };
        int position = defect switch
        {
            "axis reference" => body.Add($"IFCAXIS2PLACEMENT3D(#{point},\\N\\#{axis}\\F\\,#{reference})"),
            "reference direction" => body.Add($"IFCAXIS2PLACEMENT3D(#{point},#{axis},\\F\\#{reference}\\N\\)"),
            "direction ratio" => body.Add($"IFCAXIS2PLACEMENT3D(#{point},#{body.Add("IFCDIRECTION((0.,\\N\\1.\\F\\,0.))")},#{reference})"),
            "location component" => body.Add(
                $"IFCAXIS2PLACEMENT3D(#{body.Add("IFCCARTESIANPOINT((\\N\\0.\\F\\,0.,0.))")},#{axis},#{reference})"),
            "omitted directions" => body.Add($"IFCAXIS2PLACEMENT3D(#{point},\\N\\$\\F\\,\\N\\$\\F\\)"),
            _ => body.Axis(IfcVector3.Zero, IfcVector3.UnitY),
        };
        int plane = body.Add($"IFCPLANE(#{planePlacement})");
        int c1 = body.Point(-20, -20), c2 = body.Point(20, -20), c3 = body.Point(20, 20), c4 = body.Point(-20, 20);
        int boundary = body.Add($"IFCPOLYLINE((#{c1},#{c2},#{c3},#{c4},#{c1}))");
        int second = body.Add($"IFCPOLYGONALBOUNDEDHALFSPACE(#{plane},.T.,#{position},#{boundary})");
        int clipped = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{empty},#{second})");
        int cube = Cube(body, 10, 0, 0, 0.5);
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{clipped},#{cube})");
        var model = Open("IFC4", body, "CSG", union);
        Assert.Empty(model.SkippedRepresentationItems);
        Assert.Empty(model.BooleanImportWarnings);
        var mesh = Mesh(model);
        Assert.NotNull(mesh);
        Assert.Equal(0.125, SignedVolume(mesh), 9);
        var reopened = Mesh(IfcModel.Open(new StringReader(SaveText(model))));
        Assert.NotNull(reopened);
        Assert.Equal(0.125, SignedVolume(reopened), 9);
    }

    [Theory]
    [InlineData("nearly perpendicular extrusion")]
    [InlineData("nearly parallel reference direction")]
    public void Open_EmptyBoundedClipAcceptsNearlyPerpendicularAxisAndReference(string defect)
    {
        var body = new StepBody();
        int taper = Taper(body);
        int first = BoundedHalfSpace(body, new IfcVector3(0, -2, 0), IfcVector3.UnitY, false);
        int empty = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{taper},#{first})");
        int planePlacement = body.Axis(IfcVector3.Zero, IfcVector3.UnitY);
        int position = defect switch
        {
            "nearly perpendicular extrusion" => body.Axis(IfcVector3.Zero, new IfcVector3(0, 5e-10, 1)),
            _ => body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(0, 0, 0)},#{body.Direction(0, 1, 0)},#{body.Direction(0, 1, 5e-10)})"),
        };
        int plane = body.Add($"IFCPLANE(#{planePlacement})");
        int c1 = body.Point(-20, -20), c2 = body.Point(20, -20), c3 = body.Point(20, 20), c4 = body.Point(-20, 20);
        int boundary = body.Add($"IFCPOLYLINE((#{c1},#{c2},#{c3},#{c4},#{c1}))");
        int second = body.Add($"IFCPOLYGONALBOUNDEDHALFSPACE(#{plane},.T.,#{position},#{boundary})");
        int clipped = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{empty},#{second})");
        int cube = Cube(body, 10, 0, 0, 0.5);
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{clipped},#{cube})");
        var model = Open("IFC4", body, "CSG", union);
        Assert.Empty(model.SkippedRepresentationItems);
        Assert.Empty(model.BooleanImportWarnings);
        var mesh = Mesh(model);
        Assert.NotNull(mesh);
        Assert.Equal(0.125, SignedVolume(mesh), 9);
        var reopened = Mesh(IfcModel.Open(new StringReader(SaveText(model))));
        Assert.NotNull(reopened);
        Assert.Equal(0.125, SignedVolume(reopened), 9);
    }

    [Fact]
    public void Open_FirstBoundedCutterWithOpenPolylineSelectsCompleteFallback()
    {
        var body = new StepBody();
        int taper = Taper(body);
        int firstPlacement = body.Axis(new IfcVector3(0, -2, 0), IfcVector3.UnitY);
        int firstPlane = body.Add($"IFCPLANE(#{firstPlacement})");
        int c1 = body.Point(-20, -20), c2 = body.Point(20, -20), c3 = body.Point(20, 20), c4 = body.Point(-20, 20);
        int firstBoundary = body.Add($"IFCPOLYLINE((#{c1},#{c2},#{c3},#{c4}))");
        int first = body.Add($"IFCPOLYGONALBOUNDEDHALFSPACE(#{firstPlane},.F.,#{firstPlacement},#{firstBoundary})");
        int empty = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{taper},#{first})");
        int second = BoundedHalfSpace(body, IfcVector3.Zero, IfcVector3.UnitY, true);
        int clipped = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{empty},#{second})");
        int cube = Cube(body, 10, 0, 0, 0.5);
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{clipped},#{cube})");
        int fallback = Cube(body, 20, 0, 0, 1);
        int rep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','SweptSolid',(#{fallback}))");
        var model = OpenWithFallback("IFC4", body, "CSG", rep, union);
        var mesh = Mesh(model);
        Assert.NotNull(mesh);
        Assert.Equal(1, SignedVolume(mesh), 9);
        Assert.Contains(model.BooleanImportWarnings, warning => warning.Contains("polygonal bounded half-space", StringComparison.Ordinal));
        var reopened = Mesh(IfcModel.Open(new StringReader(SaveText(model))));
        Assert.NotNull(reopened);
        Assert.Equal(1, SignedVolume(reopened), 9);
    }

    [Theory]
    [InlineData("perpendicular")]
    [InlineData("collinear")]
    [InlineData("open")]
    [InlineData("3D")]
    [InlineData("open indexed")]
    [InlineData("3D indexed")]
    [InlineData("disconnected segments")]
    [InlineData("coincident join indices")]
    [InlineData("open duplicate closure")]
    [InlineData("empty line index")]
    [InlineData("single index line index")]
    [InlineData("unresolved position location")]
    [InlineData("malformed position location")]
    [InlineData("parallel position directions")]
    [InlineData("unresolved position axis")]
    [InlineData("zero base surface axis")]
    [InlineData("parallel base surface directions")]
    [InlineData("malformed base surface location")]
    public void Open_MalformedSecondBoundedCutterSelectsCompleteFallback(string defect)
    {
        var body = new StepBody();
        int taper = Taper(body);
        int first = BoundedHalfSpace(body, new IfcVector3(0, -2, 0), IfcVector3.UnitY, false);
        int empty = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{taper},#{first})");
        int point0 = body.Point(0, 0, 0);
        int planePlacement = defect switch
        {
            "zero base surface axis" => body.Add($"IFCAXIS2PLACEMENT3D(#{point0},#{body.Direction(0, 0, 0)},#{body.Direction(1, 0, 0)})"),
            "parallel base surface directions" => body.Add($"IFCAXIS2PLACEMENT3D(#{point0},#{body.Direction(0, 0, 1)},#{body.Direction(0, 0, 1)})"),
            "malformed base surface location" => body.Add(
                $"IFCAXIS2PLACEMENT3D(#{body.Add("IFCCARTESIANPOINT(('x',0.,0.))")},#{body.Direction(0, 0, 1)},#{body.Direction(1, 0, 0)})"),
            "unresolved position axis" => body.Axis(IfcVector3.Zero, IfcVector3.UnitZ),
            _ => body.Axis(IfcVector3.Zero, IfcVector3.UnitY),
        };
        int position = defect switch
        {
            "perpendicular" => body.Axis(IfcVector3.Zero, IfcVector3.UnitZ),
            "unresolved position location" => body.Add($"IFCAXIS2PLACEMENT3D(#9999,#{body.Direction(0, 1, 0)},#{body.Direction(1, 0, 0)})"),
            "malformed position location" => body.Add(
                $"IFCAXIS2PLACEMENT3D(#{body.Add("IFCCARTESIANPOINT(('x',0.,0.))")},#{body.Direction(0, 1, 0)},#{body.Direction(1, 0, 0)})"),
            "parallel position directions" => body.Add($"IFCAXIS2PLACEMENT3D(#{point0},#{body.Direction(0, 1, 0)},#{body.Direction(0, 1, 0)})"),
            "unresolved position axis" => body.Add($"IFCAXIS2PLACEMENT3D(#{point0},#9999,#{body.Direction(1, 0, 0)})"),
            "zero base surface axis" or "parallel base surface directions" or "malformed base surface location" =>
                body.Axis(IfcVector3.Zero, IfcVector3.UnitZ),
            _ => body.Axis(IfcVector3.Zero, IfcVector3.UnitY),
        };
        int plane = body.Add($"IFCPLANE(#{planePlacement})");
        int Polyline(params (double X, double Y)[] corners) => body.Add("IFCPOLYLINE((" + string.Join(",",
            corners.Select(c => "#" + (defect == "3D" ? body.Point(c.X, c.Y, 0) : body.Point(c.X, c.Y)))) + "))");
        int Indexed(string points, string segments) => body.Add(
            $"IFCINDEXEDPOLYCURVE(#{body.Add($"IFCCARTESIANPOINTLIST2D({points})")},{segments},.F.)");
        int boundary = defect switch
        {
            "perpendicular" => Polyline((-20, -20), (20, -20), (20, 20), (-20, -20)),
            "collinear" => Polyline((-20, -20), (20, -20), (40, -20), (-20, -20)),
            "open" => Polyline((-20, -20), (20, -20), (20, 20), (-20, 20)),
            "3D" => Polyline((-20, -20), (20, -20), (20, 20), (-20, 20), (-20, -20)),
            "open indexed" => Indexed("((-20.,-20.),(20.,-20.),(20.,20.),(-20.,20.))", "$"),
            "3D indexed" => Indexed("((-20.,-20.,0.),(20.,-20.,0.),(20.,20.,0.),(-20.,20.,0.),(-20.,-20.,0.))", "$"),
            "disconnected segments" => Indexed("((-20.,-20.),(20.,-20.),(20.,20.),(-20.,20.))",
                "(IFCLINEINDEX((1,2)),IFCLINEINDEX((3,4,1)))"),
            "coincident join indices" => Indexed("((-20.,-20.),(20.,-20.),(20.,20.),(-20.,20.),(20.,20.))",
                "(IFCLINEINDEX((1,2,3)),IFCLINEINDEX((5,4,1)))"),
            "open duplicate closure" => Indexed("((-20.,-20.),(20.,-20.),(20.,20.),(-20.,20.),(0.,0.),(-20.,-20.))",
                "(IFCLINEINDEX((1,2,3)),IFCLINEINDEX((3,4,6)))"),
            "empty line index" => Indexed("((-20.,-20.),(20.,-20.),(20.,20.),(-20.,20.))",
                "(IFCLINEINDEX((1,2,3)),IFCLINEINDEX(()),IFCLINEINDEX((3,4,1)))"),
            "single index line index" => Indexed("((-20.,-20.),(20.,-20.),(20.,20.),(-20.,20.))",
                "(IFCLINEINDEX((1,2,3)),IFCLINEINDEX((3)),IFCLINEINDEX((3,4,1)))"),
            _ => Polyline((-20, -20), (20, -20), (20, 20), (-20, 20), (-20, -20)),
        };
        int second = body.Add($"IFCPOLYGONALBOUNDEDHALFSPACE(#{plane},.T.,#{position},#{boundary})");
        int clipped = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{empty},#{second})");
        int cube = Cube(body, 10, 0, 0, 0.5);
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{clipped},#{cube})");
        int fallback = Cube(body, 20, 0, 0, 1);
        int rep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','SweptSolid',(#{fallback}))");
        var model = OpenWithFallback("IFC4", body, "CSG", rep, union);
        var mesh = Mesh(model);
        Assert.NotNull(mesh);
        Assert.Equal(1, SignedVolume(mesh), 9);
        AssertBox(mesh, new(19.5, -0.5, 0), new(20.5, 0.5, 1));
        Assert.Contains(model.BooleanImportWarnings, warning => warning.Contains("polygonal bounded half-space", StringComparison.Ordinal));
        var reopened = Mesh(IfcModel.Open(new StringReader(SaveText(model))));
        Assert.NotNull(reopened);
        Assert.Equal(1, SignedVolume(reopened), 9);
    }

    [Fact]
    public void Open_OrdinaryRepeatedBoundedClipRetainsUnsupportedDiagnostic()
    {
        var body = new StepBody();
        int box = Cube(body, 0, 0, 0, 1);
        int first = BoundedHalfSpace(body, new IfcVector3(0, -2, 0), IfcVector3.UnitY, false);
        int empty = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{box},#{first})");
        int second = BoundedHalfSpace(body, IfcVector3.Zero, IfcVector3.UnitY, true);
        int clipped = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{empty},#{second})");
        int cube = Cube(body, 10, 0, 0, 0.5);
        int union = body.Add($"IFCBOOLEANRESULT(.UNION.,#{clipped},#{cube})");
        var model = Open("IFC4", body, "CSG", union);
        Assert.Contains(model.BooleanImportWarnings, warning => warning.Contains("polygonal bounded half-space", StringComparison.Ordinal));
    }

    [Fact]
    public void BoundedClipOfMissingNestedOperandStillReportsUnevaluated()
    {
        var incomplete = new IfcBooleanResult { Operator = IfcBooleanOperator.Difference,
            FirstMesh = IfcMesh.Create(0, "Empty", [], []) };
        var clip = new IfcBooleanResult
        {
            FirstBoolean = incomplete,
            SecondBoundedHalfSpace = new IfcPolygonalBoundedHalfSpace(new IfcHalfSpaceSolid(),
                IfcTransform.Identity, [new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)])
            {
                HasClosed2DSource = true,
                HasValidSourceFrame = true,
            },
        };
        var warnings = new List<string>();
        Assert.False(incomplete.HasRequiredOperands());
        Assert.True(IfcHalfSpaceBody.IsValidBoundedCutter(clip.SecondBoundedHalfSpace!));
        Assert.Empty(clip.ToMesh("Incomplete", null, warnings.Add, allowEmptyBoundedClip: true).Indices);
        Assert.Contains("polygonal bounded half-space", Assert.Single(warnings), StringComparison.Ordinal);
    }

    [Fact]
    public void Open_EnclosedVoidInClosedTaperIsNotWrittenAsStandaloneSolid()
    {
        var body = new StepBody();
        int taper = Taper(body);
        int cube = Cube(body, 0.5, 0, -4, 0.5);
        int void_ = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{taper},#{cube})");
        var control = Open("IFC4", body, "CSG", void_);
        double expected = SignedVolume(Mesh(control)!);

        var body2 = new StepBody();
        int taper2 = Taper(body2);
        int cube2 = Cube(body2, 0.5, 0, -4, 0.5);
        int voided = body2.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{taper2},#{cube2})");
        int plane = body2.Add($"IFCPLANE(#{body2.Axis(new IfcVector3(0, -2, 0), IfcVector3.UnitY)})");
        int halfSpace = body2.Add($"IFCHALFSPACESOLID(#{plane},.T.)");
        int cut = body2.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{voided},#{halfSpace})");
        var model = Open("IFC4", body2, "CSG", cut);
        var mesh = Mesh(model)!;
        Assert.Equal(expected, SignedVolume(mesh), 9);
        // The cavity shell is inward-facing, so the Boolean tree is written instead of a mesh of shells.
        string saved = SaveText(model);
        Assert.Contains("IFCBOOLEAN", saved, StringComparison.Ordinal);
        var reopened = Mesh(IfcModel.Open(new StringReader(saved)))!;
        Assert.Equal(expected, SignedVolume(reopened), 9);
    }

    [Fact]
    public void Open_IntersectionWithEnclosedCubeDoesNotUseOpenIntermediate()
    {
        var body = new StepBody();
        int taper = Taper(body);
        int cut = Plane(body, new IfcVector3(3, 0, -3), new IfcVector3(0, 1, -1));
        int child = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{taper},#{cut})");
        int cube = Cube(body, 0.5, 0, -4, 0.25);
        int parent = body.Add($"IFCBOOLEANRESULT(.INTERSECTION.,#{child},#{cube})");
        var model = Open("IFC4", body, "CSG", parent);
        var mesh = Mesh(model);
        if (mesh is null)
        {
            Assert.Contains(model.SkippedRepresentationItems, item => item.ItemId == parent);
            return;
        }
        Assert.Equal(0.015625, Math.Abs(SignedVolume(mesh)), 1e-6);
    }

    private static int Plane(StepBody body, IfcVector3 point, IfcVector3 normal)
    {
        int placement = body.Axis(point, normal);
        int plane = body.Add($"IFCPLANE(#{placement})");
        return body.Add($"IFCHALFSPACESOLID(#{plane},.T.)");
    }
}
