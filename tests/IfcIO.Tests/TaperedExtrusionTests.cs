using IfcIO.Geometry;
using Xunit;
using static IfcIO.Tests.GeometryItemFile;

namespace IfcIO.Tests;

public sealed class TaperedExtrusionTests
{
    private static int Rectangle(StepBody body, double x, double y) =>
        body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(0, 0)},$)")},{StepBody.Real(x)},{StepBody.Real(y)})");

    private static int Circle(StepBody body, double radius) =>
        body.Add($"IFCCIRCLEPROFILEDEF(.AREA.,$,#{body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(0, 0)},$)")},{StepBody.Real(radius)})");

    private static int IShape(StepBody body, double width, double depth, string fillet) =>
        body.Add($"IFCISHAPEPROFILEDEF(.AREA.,$,$,{StepBody.Real(width)},{StepBody.Real(depth)},0.01,0.015,{fillet},$,$)");

    private static IfcModel Open(
        StepBody body, int start, int end, double depth, IfcVector3? position = null, IfcVector3? direction = null,
        IfcVector3? referenceDirection = null, string schema = "IFC4")
    {
        var origin = position ?? IfcVector3.Zero;
        var reference = referenceDirection ?? IfcVector3.UnitX;
        int placement = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(origin.X, origin.Y, origin.Z)},#{body.Direction(0, 0, 1)},#{body.Direction(reference.X, reference.Y, reference.Z)})");
        var extrusion = direction ?? IfcVector3.UnitZ;
        int solid = body.Add($"IFCEXTRUDEDAREASOLIDTAPERED(#{start},#{placement},#{body.Direction(extrusion.X, extrusion.Y, extrusion.Z)},{StepBody.Real(depth)},#{end})");
        return GeometryItemFile.Open(schema, body, "SweptSolid", solid);
    }

    private static double PolygonArea(double radius, int sides) => 0.5 * sides * radius * radius * Math.Sin(2 * Math.PI / sides);

    [Theory]
    [InlineData("IFC2X3")]
    [InlineData("IFC4")]
    public void Open_RectangleTaperedToASmallerOneHasThePrismoidVolume(string schema)
    {
        var body = new StepBody();
        // A square frustum of height h between squares of area A0 and A1 holds h/3 * (A0 + A1 + sqrt(A0 * A1)).
        var model = Open(body, Rectangle(body, 4, 4), Rectangle(body, 2, 2), depth: 3, schema: schema);
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        Assert.Equal(3.0 / 3.0 * (16 + 4 + 8), Volume(mesh), 9);
        Assert.Equal(28.0, SignedVolume(mesh), 9);
        AssertBox(mesh, new(-2, -2, 0), new(2, 2, 3));
        Assert.Equal(8, mesh.Vertices.Count);
        AssertClosed(mesh);
        Assert.Empty(model.GeometryImportWarnings);
        Assert.Empty(model.RepresentationImportWarnings);
    }

    [Theory]
    [InlineData("IFC4", "0.", "0.", true)]
    [InlineData("IFC4", "0.", "$", true)]
    [InlineData("IFC4", "$", "0.", true)]
    [InlineData("IFC4", "$", "$", false)]
    [InlineData("IFC2X3", "0.", "0.", false)]
    [InlineData("IFC2X3", "0.", "$", false)]
    [InlineData("IFC2X3", "$", "0.", false)]
    [InlineData("IFC2X3", "$", "$", false)]
    public void Open_CSectionsWithZeroOrOmittedRadiiKeepTheTaper(string schema, string startRadius, string endRadius, bool warns)
    {
        var body = new StepBody();
        bool legacy = schema == "IFC2X3";
        string placement = legacy ? $"#{body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(0, 0)},$)")}" : "$";
        string suffix = legacy ? ",$" : "";
        var start = body.Add($"IFCCSHAPEPROFILEDEF(.AREA.,$,{placement},8.,6.,0.5,1.5,{startRadius}{suffix})");
        var end = body.Add($"IFCCSHAPEPROFILEDEF(.AREA.,$,{placement},6.,4.,0.5,1.5,{endRadius}{suffix})");
        var model = Open(body, start, end, depth: 2, schema: schema);
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        Assert.Equal(24, mesh.Vertices.Count);
        Assert.Equal(44, mesh.TriangleCount);
        // Constant thickness and lip depth make the sharp section area linear along the sweep:
        // start 10.5, end 7.5, average 9 over depth 2.
        Assert.Equal(18.0, SignedVolume(mesh), 9);
        AssertBox(mesh, new(-3, -4, 0), new(3, 4, 2));
        AssertClosed(mesh);
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]];
            var b = mesh.Vertices[mesh.Indices[i + 1]];
            var c = mesh.Vertices[mesh.Indices[i + 2]];
            Assert.True(IfcVector3.Cross(b - a, c - a).Length > 0);
        }
        Assert.Empty(model.RepresentationImportWarnings);
        if (warns)
            Assert.Contains("partially supported", Assert.Single(model.GeometryImportWarnings));
        else
            Assert.Empty(model.GeometryImportWarnings);
    }

    [Theory]
    [InlineData("0.25", "0.")]
    [InlineData("0.", "0.25")]
    [InlineData("0.25", "0.25")]
    public void Open_IndependentCSectionsWithPositiveRadiiRemainUnsupported(string startRadius, string endRadius)
    {
        var body = new StepBody();
        var start = body.Add($"IFCCSHAPEPROFILEDEF(.AREA.,$,$,8.,6.,0.5,1.5,{startRadius})");
        var end = body.Add($"IFCCSHAPEPROFILEDEF(.AREA.,$,$,6.,4.,0.5,1.5,{endRadius})");
        var model = Open(body, start, end, depth: 2);
        Assert.Null(Mesh(model));
        Assert.Contains("filleted C-section", Assert.Single(model.SkippedRepresentationItems).Reason);
    }

    [Theory]
    [InlineData("0.", 0.0)]
    [InlineData("0.25", 0.25)]
    public void Open_ScaledCSectionTaperRetainsBends(string stepRadius, double radius)
    {
        var body = new StepBody();
        var start = body.Add($"IFCCSHAPEPROFILEDEF(.AREA.,$,$,8.,6.,0.5,1.5,{stepRadius})");
        var model = Open(body, start, ScaledEnd(body, start, 0.5), depth: 2);
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        Assert.True(mesh.TriangleCount > 44);
        double area = 10.5 - (4 - Math.PI) * 0.5 * (2 * radius + 0.5);
        double volume = 2.0 / 3 * area * (1 + 0.5 + 0.25);
        Assert.Equal(volume, SignedVolume(mesh), tolerance: volume * 0.002);
        AssertBox(mesh, new(-3, -4, 0), new(3, 4, 2));
        AssertClosed(mesh);
        Assert.Empty(model.GeometryImportWarnings);
        Assert.Empty(model.RepresentationImportWarnings);
    }

    [Theory]
    [InlineData("0.015", "$")]
    [InlineData("$", "0.015")]
    [InlineData("0.015", "0.")]
    [InlineData("0.015", "0.085")] // The end is at the depth limit, where its fillets meet.
    [InlineData("0.015", "0.5")] // The end radius does not fit.
    public void Open_ISectionsWithDifferentFilletOutlinesUseSharpCorners(string startFillet, string endFillet)
    {
        var body = new StepBody();
        var model = Open(body, IShape(body, 0.2, 0.3, startFillet), IShape(body, 0.2, 0.2, endFillet), depth: 2);
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        Assert.Equal(24, mesh.Vertices.Count);
        Assert.Equal(44, mesh.TriangleCount);
        AssertClosed(mesh);
        // Only the web depth changes, so the section area is linear along the sweep.
        Assert.Equal(2 * (2 * 0.2 * 0.015 + 0.01 * (0.27 + 0.17) / 2), SignedVolume(mesh), 9);
        Assert.Contains(model.GeometryImportWarnings, warning => warning.StartsWith("IFCEXTRUDEDAREASOLIDTAPERED", StringComparison.Ordinal));
        Assert.Empty(model.SkippedRepresentationItems);
    }

    [Fact]
    public void Open_ISectionsWithMatchingFilletOutlinesKeepTheFillets()
    {
        var body = new StepBody();
        var model = Open(body, IShape(body, 0.2, 0.3, "0.015"), IShape(body, 0.2, 0.2, "0.01"), depth: 2);
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        Assert.Equal(56, mesh.Vertices.Count);
        AssertClosed(mesh);
        Assert.Empty(model.GeometryImportWarnings);
    }

    [Theory]
    [InlineData("0.01", "$")]
    [InlineData("$", "0.01")]
    [InlineData("0.01", "0.09")]
    public void Open_AnglesWithDifferentFilletOutlinesUseSharpCorners(string startFillet, string endFillet)
    {
        var body = new StepBody();
        int start = body.Add($"IFCLSHAPEPROFILEDEF(.AREA.,$,$,0.15,0.1,0.01,{startFillet},$,$)");
        int end = body.Add($"IFCLSHAPEPROFILEDEF(.AREA.,$,$,0.15,0.1,0.01,{endFillet},$,$)");
        var model = Open(body, start, end, depth: 2);
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        Assert.Equal(12, mesh.Vertices.Count);
        Assert.Equal(20, mesh.TriangleCount);
        AssertClosed(mesh);
        Assert.Equal(2 * 0.01 * (0.15 + 0.1 - 0.01), SignedVolume(mesh), 9);
        Assert.Contains(model.GeometryImportWarnings, warning => warning.StartsWith("IFCEXTRUDEDAREASOLIDTAPERED", StringComparison.Ordinal));
        Assert.Empty(model.SkippedRepresentationItems);
    }

    [Fact]
    public void Open_AnglesWithEqualPointCountsButDifferentLimitingLegsUseSharpCorners()
    {
        var body = new StepBody();
        int start = body.Add("IFCLSHAPEPROFILEDEF(.AREA.,$,$,0.15,0.1,0.01,0.09,$,$)");
        int end = body.Add("IFCLSHAPEPROFILEDEF(.AREA.,$,$,0.1,0.15,0.01,0.09,$,$)");
        var model = Open(body, start, end, depth: 2);
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        Assert.Equal(12, mesh.Vertices.Count);
        AssertClosed(mesh);
        Assert.Equal(2 * 0.01 * (0.15 + 0.1 - 0.01), SignedVolume(mesh), 9);
        Assert.Contains(model.GeometryImportWarnings, warning => warning.StartsWith("IFCEXTRUDEDAREASOLIDTAPERED", StringComparison.Ordinal));
        Assert.Empty(model.SkippedRepresentationItems);
    }

    [Fact]
    public void Open_AnglesWithMatchingFilletOutlinesKeepTheirFillets()
    {
        var body = new StepBody();
        int start = body.Add("IFCLSHAPEPROFILEDEF(.AREA.,$,$,0.15,0.1,0.01,0.01,$,$)");
        int end = body.Add("IFCLSHAPEPROFILEDEF(.AREA.,$,$,0.15,0.1,0.01,0.02,$,$)");
        var model = Open(body, start, end, depth: 2);
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        Assert.Equal(20, mesh.Vertices.Count);
        AssertClosed(mesh);
        Assert.True(SignedVolume(mesh) > 2 * 0.01 * (0.15 + 0.1 - 0.01));
        Assert.Empty(model.GeometryImportWarnings);
    }

    [Fact]
    public void Open_NarrowsTheEndCapAndLeavesTheStartCapUntouched()
    {
        var body = new StepBody();
        var model = Open(body, Rectangle(body, 4, 4), Rectangle(body, 2, 2), depth: 3);
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        Assert.Equal(8, mesh.Vertices.Count);
        Assert.Equal(4, mesh.Vertices.Count(v => v.Z == 0 && Math.Abs(v.X) == 2 && Math.Abs(v.Y) == 2));
        Assert.Equal(4, mesh.Vertices.Count(v => v.Z == 3 && Math.Abs(v.X) == 1 && Math.Abs(v.Y) == 1));
        Assert.Equal(12, mesh.TriangleCount);

        // The imported mesh keeps its shape through IFC export.
        var exported = Mesh(IfcModel.Open(new StringReader(model.ToStepString())));
        Assert.NotNull(exported);
        Assert.Equal(28.0, Volume(exported), 9);
        AssertBox(exported, mesh.BoundingBox.Min, mesh.BoundingBox.Max);
    }

    [Fact]
    public void Open_ScalesDerivedEndAboutTheSectionOriginAfterProfilePlacement()
    {
        var body = new StepBody();
        int origin = body.Point(6, 2);
        int axis = body.Add("IFCDIRECTION((0.,1.))");
        int profilePlacement = body.Add($"IFCAXIS2PLACEMENT2D(#{origin},#{axis})");
        int start = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{profilePlacement},4.,2.)");
        int op = body.Add($"IFCCARTESIANTRANSFORMATIONOPERATOR2D($,$,#{body.Point(0, 0)},0.5)");
        int end = body.Add($"IFCDERIVEDPROFILEDEF(.AREA.,$,#{start},#{op},$)");
        var model = Open(body, start, end, depth: 4, position: new(10, 20, 30));
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        Assert.Equal(8, mesh.Vertices.Count);
        Assert.Equal(12, mesh.TriangleCount);
        Assert.Equal(4, mesh.Vertices.Count(v => v.Z == 30 && v.X is 15 or 17 && v.Y is 20 or 24));
        Assert.Equal(4, mesh.Vertices.Count(v => v.Z == 34 && v.X is 12.5 or 13.5 && v.Y is 20 or 22));
        Assert.Equal(4.0 * (8 + 2 + 4) / 3, SignedVolume(mesh), 9);
        AssertClosed(mesh);
        Assert.Empty(model.SkippedRepresentationItems);
    }

    [Theory]
    [InlineData("IFC4")]
    [InlineData("IFC4X3_ADD2")]
    public void Open_UniformScalePreservesAnOffCenterVoidInBothCaps(string schema)
    {
        var body = new StepBody();
        int Ring(double minX, double minY, double maxX, double maxY)
        {
            int a = body.Point(minX, minY);
            return body.Add($"IFCPOLYLINE((#{a},#{body.Point(maxX, minY)},#{body.Point(maxX, maxY)},#{body.Point(minX, maxY)},#{a}))");
        }
        int start = body.Add($"IFCARBITRARYPROFILEDEFWITHVOIDS(.AREA.,$,#{Ring(-4, -4, 4, 4)},(#{Ring(0, -1, 2, 1)}))");
        var model = Open(body, start, ScaledEnd(body, start), depth: 4, schema: schema);
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        AssertClosed(mesh);
        AssertBox(mesh, new(-4, -4, 0), new(4, 4, 4));
        Assert.Equal(140, SignedVolume(mesh), 9);
        Assert.Equal(16, mesh.Vertices.Count);
        Assert.Equal(32, mesh.TriangleCount);
        Assert.Contains(new IfcVector3(1, 0.5, 4), mesh.Vertices);
        Assert.False(CapCovers(0.8, 0.2, 0));
        Assert.False(CapCovers(0.4, 0.1, 4));
        Assert.True(CapCovers(1.5, 0.1, 4));
        Assert.True(CapCovers(-1.4, -0.6, 0));
        Assert.Empty(model.SkippedRepresentationItems);

        if (schema == "IFC4")
        {
            var exported = Mesh(IfcModel.Open(new StringReader(model.ToStepString())));
            Assert.NotNull(exported);
            AssertClosed(exported);
            Assert.Equal(140, SignedVolume(exported), 9);
        }

        bool CapCovers(double x, double y, double z)
        {
            var p = new IfcVector3(x, y, z);
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                var a = mesh.Vertices[mesh.Indices[i]];
                var b = mesh.Vertices[mesh.Indices[i + 1]];
                var c = mesh.Vertices[mesh.Indices[i + 2]];
                if (a.Z != z || b.Z != z || c.Z != z) continue;
                double ab = IfcVector3.Cross(b - a, p - a).Z;
                double bc = IfcVector3.Cross(c - b, p - b).Z;
                double ca = IfcVector3.Cross(a - c, p - c).Z;
                if ((ab >= 0 && bc >= 0 && ca >= 0) || (ab <= 0 && bc <= 0 && ca <= 0)) return true;
            }
            return false;
        }
    }

    [Theory]
    [InlineData("IFCRECTANGLEHOLLOWPROFILEDEF", "8.,4.,1.,$,$", 20)]
    [InlineData("IFCRECTANGLEHOLLOWPROFILEDEF", "8.,4.,1.,0.5,1.5", -1)]
    [InlineData("IFCCIRCLEHOLLOWPROFILEDEF", "4.,1.", 0)]
    public void Open_UniformScaleKeepsAPlacedHollowSectionWatertight(string type, string parameters, double area)
    {
        var body = new StepBody();
        if (area == 0) area = PolygonArea(4, 64) - PolygonArea(3, 64);
        if (area < 0) area = 20 - (4 - PolygonArea(1, 128)) * (1.5 * 1.5 - 0.5 * 0.5);
        int axis = body.Add("IFCDIRECTION((0.,1.))");
        int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(6, 2)},#{axis})");
        int start = body.Add($"{type}(.AREA.,$,#{placement},{parameters})");
        var model = Open(body, start, ScaledEnd(body, start), depth: 4, direction: new(0, 0.6, -0.8));
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        AssertClosed(mesh);
        Assert.Equal(0.8 * area * 4 * (1 + 0.5 + 0.25) / 3, SignedVolume(mesh), 9);
        var end = mesh.Vertices.Where(v => Math.Abs(v.Z + 3.2) < 1e-9).ToArray();
        Assert.Equal(3, (end.Min(v => v.X) + end.Max(v => v.X)) / 2, 9);
        Assert.Equal(3.4, (end.Min(v => v.Y) + end.Max(v => v.Y)) / 2, 9);
        Assert.Empty(model.SkippedRepresentationItems);
    }

    [Theory]
    [InlineData(0, 0.3, true, false)]
    [InlineData(9007199254740984d, 1.0, true, false)] // 2^53 - 8
    [InlineData(9007199254740984d, 0.3, false, false)]
    [InlineData(9007199254740984d, 1.0, true, true)]
    [InlineData(9007199254740984d, 0.3, false, true)]
    public void Open_RejectsRoundedCapThatLosesAWall(double offsetX, double scale, bool supported, bool offsetSolid)
    {
        var body = new StepBody();
        double centerX = offsetSolid ? 0 : offsetX;
        var solidPosition = new IfcVector3(offsetSolid ? offsetX : 0, 0, 0);
        int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(centerX, 0)},$)");
        int start = body.Add($"IFCRECTANGLEHOLLOWPROFILEDEF(.AREA.,$,#{placement},8.,4.,1.,$,$)");
        var model = Open(body, start, ScaledEnd(body, start, scale), depth: 4, position: solidPosition);
        var mesh = Mesh(model);
        if (!supported)
        {
            // Moving the offset from the profile to the solid makes rounding happen
            // after scaling. Neither path should return a closed mesh with a missing wall.
            Assert.Null(mesh);
            Assert.Contains("collapsed", Assert.Single(model.SkippedRepresentationItems).Reason);
            return;
        }

        Assert.NotNull(mesh);
        AssertClosed(mesh);
        Assert.Empty(model.SkippedRepresentationItems);
        var endTriangles = 0;
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]];
            var b = mesh.Vertices[mesh.Indices[i + 1]];
            var c = mesh.Vertices[mesh.Indices[i + 2]];
            if (a.Z != 4 || b.Z != 4 || c.Z != 4) continue;
            Assert.True(IfcVector3.Cross(b - a, c - a).Z > 0);
            endTriangles++;
        }
        Assert.Equal(8, endTriangles);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(0.3)]
    public void Open_RejectsVoidedTaperWhoseDepthCollapsesAfterPlacement(double scale)
    {
        var body = new StepBody();
        int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(0, 0)},$)");
        int start = body.Add($"IFCRECTANGLEHOLLOWPROFILEDEF(.AREA.,$,#{placement},8.,4.,1.,$,$)");
        var model = Open(body, start, ScaledEnd(body, start, scale), depth: 0.25,
            position: new(0, 0, 9007199254740984d));

        Assert.Null(Mesh(model));
        Assert.Contains("collapsed", Assert.Single(model.SkippedRepresentationItems).Reason);
    }

    [Theory]
    [InlineData(false, false, false, 0.3)]
    [InlineData(true, false, false, 0.3)]
    [InlineData(false, true, false, 0.3)]
    [InlineData(true, true, false, 0.3)]
    [InlineData(false, false, true, 0.3)]
    [InlineData(true, true, true, 0.3)]
    [InlineData(false, false, true, 1.0)]
    [InlineData(true, true, true, 1.0)]
    public void Open_RejectsOnlyTheCollapsedInstanceOfASharedRepresentation(
        bool farFirst, bool useElementPlacement, bool useFallback, double scale)
    {
        var body = new StepBody();
        const double far = 9007199254740984d;
        int origin = body.Axis(IfcVector3.Zero, IfcVector3.UnitZ);
        int dir = body.Direction(0, 0, 1);
        int profile2d = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(0, 0)},$)");
        int hollow = body.Add($"IFCRECTANGLEHOLLOWPROFILEDEF(.AREA.,$,#{profile2d},8.,4.,1.,$,$)");
        int taper = body.Add($"IFCEXTRUDEDAREASOLIDTAPERED(#{hollow},#{origin},#{dir},4.,#{ScaledEnd(body, hollow, scale)})");
        int sibling = Box(20);
        int mappedRep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','SweptSolid',(#{taper},#{sibling}))");
        int map = body.Add($"IFCREPRESENTATIONMAP(#{origin},#{mappedRep})");
        // Put the taper behind two map cache lookups, not just the top-level one.
        int innerTarget = body.Add($"IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#{body.Point(0, 0, 0)},$,$)");
        int innerItem = body.Add($"IFCMAPPEDITEM(#{map},#{innerTarget})");
        int innerRep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','MappedRepresentation',(#{innerItem}))");
        int outerMap = body.Add($"IFCREPRESENTATIONMAP(#{origin},#{innerRep})");
        int fallback = Box(60);
        var order = farFirst ? new[] { true, false } : new[] { false, true };
        int farProduct = 0;
        foreach (bool isFar in order)
        {
            double x = isFar ? far : 0;
            int position = body.Axis(new(useElementPlacement ? x : 0, 0, 0), IfcVector3.UnitZ);
            int placement = body.Add($"IFCLOCALPLACEMENT($,#{position})");
            int target = body.Add($"IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#{body.Point(useElementPlacement ? 0 : x, 0, 0)},$,$)");
            int item = body.Add($"IFCMAPPEDITEM(#{outerMap},#{target})");
            int rep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','MappedRepresentation',(#{item}))");
            string reps = "#" + rep;
            if (useFallback)
                reps += ",#" + body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','SweptSolid',(#{fallback}))");
            int shape = body.Add($"IFCPRODUCTDEFINITIONSHAPE($,$,({reps}))");
            int product = body.Add($"IFCBUILDINGELEMENTPROXY('{(isFar ? "2" : "1")}YvctVUKr0kugbFTf53O9L',$,'{(isFar ? "Far" : "Near")}',$,$,#{placement},#{shape},$,$)");
            if (isFar) farProduct = product;
        }

        var model = OpenProducts(body);
        var farMesh = Assert.Single(model.AllElements, e => e.Name == "Far").Mesh;
        var nearMesh = Assert.Single(model.AllElements, e => e.Name == "Near").Mesh;
        Assert.NotNull(farMesh);
        Assert.NotNull(nearMesh);
        Assert.Equal(44, nearMesh.TriangleCount);
        AssertClosed(nearMesh);
        bool collapsed = scale != 1;
        Assert.Equal(collapsed ? 12 : 44, farMesh.TriangleCount);
        Assert.Equal(collapsed ? (useFallback ? 58 : 18) : -2, farMesh.BoundingBox.Min.Y, 8);
        AssertClosed(farMesh);
        if (collapsed)
        {
            var skipped = Assert.Single(model.SkippedRepresentationItems);
            Assert.Equal(farProduct, skipped.ElementId);
            Assert.Equal(taper, skipped.ItemId);
            Assert.Contains("collapsed", skipped.Reason);
        }
        else
        {
            Assert.Empty(model.SkippedRepresentationItems);
        }

        using var output = new StringWriter();
        model.Save(output);
        var reopened = IfcModel.Open(new StringReader(output.ToString()));
        var reopenedFar = Assert.Single(reopened.AllElements, e => e.Name == "Far").Mesh;
        var reopenedNear = Assert.Single(reopened.AllElements, e => e.Name == "Near").Mesh;
        Assert.NotNull(reopenedFar);
        Assert.NotNull(reopenedNear);
        Assert.Equal(farMesh.TriangleCount, reopenedFar.TriangleCount);
        Assert.Equal(nearMesh.TriangleCount, reopenedNear.TriangleCount);
        Assert.All(new[] { reopenedFar, reopenedNear }, mesh =>
        {
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                var a = mesh.Vertices[mesh.Indices[i]];
                var b = mesh.Vertices[mesh.Indices[i + 1]];
                var c = mesh.Vertices[mesh.Indices[i + 2]];
                Assert.NotEqual(IfcVector3.Zero, IfcVector3.Cross(b - a, c - a));
            }
        });

        int Box(double y)
        {
            int at = body.Axis(new(0, y, 0), IfcVector3.UnitZ);
            return body.Add($"IFCEXTRUDEDAREASOLID(#{Rectangle(body, 8, 4)},#{at},#{dir},3.)");
        }
    }

    [Theory]
    [InlineData(false, false, 0.3)]
    [InlineData(true, false, 0.3)]
    [InlineData(false, true, 0.3)]
    [InlineData(true, true, 0.3)]
    [InlineData(true, false, 1)]
    [InlineData(true, true, 1)]
    public void Open_RejectsBooleanWithCollapsedTaperInEitherOperand(bool nested, bool taperIsCutter, double scale)
    {
        var body = new StepBody();
        int origin = body.Axis(IfcVector3.Zero, IfcVector3.UnitZ), dir = body.Direction(0, 0, 1);
        int profile2d = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(0, 0)},$)");
        int hollow = body.Add($"IFCRECTANGLEHOLLOWPROFILEDEF(.AREA.,$,#{profile2d},8.,4.,1.,$,$)");
        int taper = body.Add($"IFCEXTRUDEDAREASOLIDTAPERED(#{hollow},#{origin},#{dir},4.,#{ScaledEnd(body, hollow, scale)})");
        int boxPosition = body.Axis(new(0, 20, 0), IfcVector3.UnitZ);
        int box = body.Add($"IFCEXTRUDEDAREASOLID(#{Rectangle(body, 8, 4)},#{boxPosition},#{dir},4.)");
        int solid = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{(taperIsCutter ? box : taper)},#{(taperIsCutter ? taper : box)})");
        if (nested)
            solid = body.Add($"IFCBOOLEANRESULT(.UNION.,#{solid},#{box})");
        int far = body.Axis(new(9007199254740984d, 0, 0), IfcVector3.UnitZ);
        int placement = body.Add($"IFCLOCALPLACEMENT($,#{far})");
        int rep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','CSG',(#{solid}))");
        int shape = body.Add($"IFCPRODUCTDEFINITIONSHAPE($,$,(#{rep}))");
        body.Add($"IFCBUILDINGELEMENTPROXY('1YvctVUKr0kugbFTf53O9L',$,'Boolean',$,$,#{placement},#{shape},$,$)");

        var model = OpenProducts(body);
        if (scale == 1)
        {
            Assert.NotNull(Mesh(model));
            Assert.Empty(model.SkippedRepresentationItems);
        }
        else
        {
            Assert.Null(Mesh(model));
            var skipped = Assert.Single(model.SkippedRepresentationItems);
            Assert.Equal(solid, skipped.ItemId);
            Assert.Contains($"operand #{taper} collapsed", skipped.Reason);
        }
    }

    [Fact]
    public void Open_ReusesOrdinarySourceMeshesInARepeatedMapContainingAVoidedTaper()
    {
        var body = new StepBody();
        int origin = body.Axis(IfcVector3.Zero, IfcVector3.UnitZ), dir = body.Direction(0, 0, 1);
        int profile2d = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(0, 0)},$)");
        int hollow = body.Add($"IFCRECTANGLEHOLLOWPROFILEDEF(.AREA.,$,#{profile2d},8.,4.,1.,$,$)");
        int taper = body.Add($"IFCEXTRUDEDAREASOLIDTAPERED(#{hollow},#{origin},#{dir},4.,#{ScaledEnd(body, hollow, 0.3)})");
        int circle = body.Add($"IFCCIRCLEHOLLOWPROFILEDEF(.AREA.,$,#{profile2d},2.,1.)");
        var items = new List<string> { $"#{taper}" };
        for (int i = 0; i < 8; i++)
        {
            int axis = body.Axis(new(0, 20 + 10 * i, 0), IfcVector3.UnitZ);
            items.Add("#" + body.Add($"IFCEXTRUDEDAREASOLID(#{circle},#{axis},#{dir},4.)"));
        }
        int mappedRep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','AdvancedSweptSolid',({string.Join(",", items)}))");
        int map = body.Add($"IFCREPRESENTATIONMAP(#{origin},#{mappedRep})");
        int placement = body.Add($"IFCLOCALPLACEMENT($,#{origin})");
        for (int i = 0; i < 420; i++)
        {
            int target = body.Add($"IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#{body.Point(10 * i, 0, 0)},$,$)");
            int instance = body.Add($"IFCMAPPEDITEM(#{map},#{target})");
            int rep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','MappedRepresentation',(#{instance}))");
            int shape = body.Add($"IFCPRODUCTDEFINITIONSHAPE($,$,(#{rep}))");
            body.Add(System.FormattableString.Invariant(
                $"IFCBUILDINGELEMENTPROXY('{i + 1:0000000000000000000000}',$,'Part',$,$,#{placement},#{shape},$,$)"));
        }

        var model = OpenProducts(body);
        Assert.Equal(420, model.AllElements.Count());
        Assert.Empty(model.SkippedRepresentationItems);
        Assert.All(model.AllElements, e => Assert.Equal(4128, e.Mesh?.TriangleCount));
    }

    private static IfcModel OpenProducts(StepBody body)
    {
        return IfcModel.Open(new StringReader($$"""
            ISO-10303-21;
            HEADER;
            FILE_SCHEMA(('IFC4'));
            ENDSEC;
            DATA;
            #1=IFCPROJECT('0YvctVUKr0kugbFTf53O9L',$,'Geometry items',$,$,$,$,(#7),#2);
            #2=IFCUNITASSIGNMENT((#3,#4));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #4=IFCSIUNIT(*,.PLANEANGLEUNIT.,$,.RADIAN.);
            #5=IFCCARTESIANPOINT((0.,0.,0.));
            #6=IFCAXIS2PLACEMENT3D(#5,$,$);
            #7=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-05,#6,$);
            {{body}}
            ENDSEC;
            END-ISO-10303-21;
            """));
    }

    private static int ScaledEnd(StepBody body, int start, double scale = 0.5)
    {
        int op = body.Add($"IFCCARTESIANTRANSFORMATIONOPERATOR2D($,$,#{body.Point(0, 0)},{StepBody.Real(scale)})");
        return body.Add($"IFCDERIVEDPROFILEDEF(.AREA.,$,#{start},#{op},$)");
    }

    [Theory]
    [InlineData("different parent", "0.5")]
    [InlineData("translated operator", "0.5")]
    [InlineData("zero scale", "0.")]
    [InlineData("negative scale", "-0.5")]
    public void Open_DoesNotGuessUnsupportedDerivedEndTransforms(string kind, string scale)
    {
        var body = new StepBody();
        int start = Rectangle(body, 4, 2);
        int parent = kind == "different parent" ? Rectangle(body, 4, 2) : start;
        int origin = body.Point(kind == "translated operator" ? 1 : 0, 0);
        int op = body.Add($"IFCCARTESIANTRANSFORMATIONOPERATOR2D($,$,#{origin},{scale})");
        int end = body.Add($"IFCDERIVEDPROFILEDEF(.AREA.,$,#{parent},#{op},$)");
        var model = Open(body, start, end, depth: 4);

        Assert.Null(Mesh(model));
        Assert.Contains("end swept area", Assert.Single(model.SkippedRepresentationItems).Reason);
    }

    [Fact]
    public void Open_CircleTaperedToACircleHasTheFrustumVolumeOfTheMeshedPolygons()
    {
        var body = new StepBody();
        var mesh = Mesh(Open(body, Circle(body, 2), Circle(body, 1), depth: 6));

        Assert.NotNull(mesh);
        double a0 = PolygonArea(2, 16), a1 = PolygonArea(1, 16);
        Assert.Equal(6.0 / 3.0 * (a0 + a1 + Math.Sqrt(a0 * a1)), Volume(mesh), 9);
        // The meshed frustum stays inside the true cone frustum.
        Assert.True(Volume(mesh) < 6.0 / 3.0 * Math.PI * (4 + 2 + 1));
        AssertBox(mesh, new(-2, -2, 0), new(2, 2, 6));
        AssertClosed(mesh);
    }

    [Fact]
    public void Open_PlacesTheSolidWithItsPositionAndReferenceDirection()
    {
        var body = new StepBody();
        // Turn the profile a quarter turn: 6 x 2 tapering to 3 x 1 lies along Y after the placement.
        var mesh = Mesh(Open(body, Rectangle(body, 6, 2), Rectangle(body, 3, 1), depth: 4,
            position: new(10, 20, 30), referenceDirection: IfcVector3.UnitY));

        Assert.NotNull(mesh);
        Assert.Equal(4.0 / 3.0 * (12 + 3 + 6), Volume(mesh), 9);
        Assert.True(SignedVolume(mesh) > 0);
        AssertBox(mesh, new(9, 17, 30), new(11, 23, 34));
        AssertClosed(mesh);
    }

    [Fact]
    public void Open_ShearsTheEndProfileOntoAnObliqueExtrusionDirection()
    {
        var body = new StepBody();
        var mesh = Mesh(Open(body, Rectangle(body, 4, 4), Rectangle(body, 2, 2), depth: 3,
            position: new(10, 20, 30), direction: new(0, 0.6, 0.8)));

        Assert.NotNull(mesh);
        // Depth is measured along the direction, so the end profile sits 0.6 * 3 aside and 0.8 * 3 above the start.
        AssertBox(mesh, new(8, 18, 30), new(12, 22.8, 32.4), 1e-9);
        Assert.Equal(0.8 * 28.0, Volume(mesh), 9);
        Assert.True(SignedVolume(mesh) > 0);
        AssertClosed(mesh);
    }

    [Fact]
    public void Open_KeepsTheSolidOutwardWhenTheDirectionPointsBackThroughTheProfilePlane()
    {
        var body = new StepBody();
        var mesh = Mesh(Open(body, Rectangle(body, 4, 4), Rectangle(body, 2, 2), depth: 3, direction: new(0, 0, -1)));

        Assert.NotNull(mesh);
        AssertBox(mesh, new(-2, -2, -3), new(2, 2, 0));
        Assert.Equal(28.0, SignedVolume(mesh), 9);
        AssertClosed(mesh);
    }

    [Fact]
    public void Open_ReportsProfilesWithDifferentVertexCountsAsUnsupported()
    {
        var body = new StepBody();
        var model = Open(body, Rectangle(body, 4, 4), Circle(body, 1), depth: 3);

        Assert.Null(Mesh(model));
        string warning = Assert.Single(model.GeometryImportWarnings);
        Assert.Contains("IFCEXTRUDEDAREASOLIDTAPERED", warning);
        Assert.Contains("4 vertices", warning);
        Assert.Contains("16", warning);
        var skipped = Assert.Single(model.RepresentationImportWarnings);
        Assert.Equal("IFCEXTRUDEDAREASOLIDTAPERED", skipped.ItemType);
        Assert.Equal("IFCRECTANGLEPROFILEDEF", skipped.SweptProfileType);
    }

    [Theory]
    [InlineData(0.0, 0, 0, 1, "depth")]
    [InlineData(-2.0, 0, 0, 1, "depth")]
    [InlineData(3.0, 1, 0, 0, "direction")]
    public void Open_RejectsADepthOrDirectionThatCannotBeSwept(double depth, double x, double y, double z, string reason)
    {
        var body = new StepBody();
        var model = Open(body, Rectangle(body, 4, 4), Rectangle(body, 2, 2), depth, direction: new(x, y, z));

        Assert.Null(Mesh(model));
        Assert.Contains(reason, Assert.Single(model.GeometryImportWarnings));
    }

    [Fact]
    public void Open_RejectsAMissingEndProfile()
    {
        var body = new StepBody();
        int start = Rectangle(body, 4, 4);
        int solid = body.Add($"IFCEXTRUDEDAREASOLIDTAPERED(#{start},$,#{body.Direction(0, 0, 1)},3.,$)");
        var model = GeometryItemFile.Open("IFC4", body, "SweptSolid", solid);

        Assert.Null(Mesh(model));
        Assert.Contains("end swept area", Assert.Single(model.GeometryImportWarnings));
    }

    [Fact]
    public void Open_RejectsProfilesWithVoids()
    {
        var body = new StepBody();
        int Ring(double half) => body.Add($"IFCPOLYLINE((#{body.Point(-half, -half)},#{body.Point(half, -half)},#{body.Point(half, half)},#{body.Point(-half, half)},#{body.Point(-half, -half)}))");
        int WithHole(double half) => body.Add($"IFCARBITRARYPROFILEDEFWITHVOIDS(.AREA.,$,#{Ring(half)},(#{Ring(half / 2)}))");
        var model = Open(body, WithHole(4), WithHole(2), depth: 3);

        Assert.Null(Mesh(model));
        Assert.Contains("voids", Assert.Single(model.GeometryImportWarnings));
    }

    [Fact]
    public void Open_TaperedItemWorksAsAnOperandOfABooleanDifference()
    {
        var body = new StepBody();
        int frustum = body.Add($"IFCEXTRUDEDAREASOLIDTAPERED(#{Rectangle(body, 4, 4)},$,#{body.Direction(0, 0, 1)},3.,#{Rectangle(body, 2, 2)})");
        // A 1 x 1 x 2 bar through the base of the frustum removes the 1 x 1 x 1 part inside it.
        int below = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(0, 0, -1)},$,$)");
        int cutter = body.Add($"IFCEXTRUDEDAREASOLID(#{Rectangle(body, 1, 1)},#{below},#{body.Direction(0, 0, 1)},2.)");
        int difference = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{frustum},#{cutter})");
        var model = GeometryItemFile.Open("IFC4", body, "CSG", difference);

        var mesh = Mesh(model);
        Assert.NotNull(mesh);
        Assert.Empty(model.BooleanImportWarnings);
        Assert.Equal(28.0 - 1.0, Volume(mesh), 6);
    }
}
