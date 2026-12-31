using IfcIO.Geometry;
using Xunit;

namespace IfcIO.Tests;

public class TriangulatedIrregularNetworkTests
{
    private static IfcModel Open(string flags, string closed = ".F.", string schema = "IFC4X3_ADD2",
        bool pointNumbers = true, bool ordinary = false)
    {
        var body = new StepBody();
        // Two visible triangles and two remote invisible triangles. PnIndex reverses the order
        // of the blocks of three vertices, but flags refer to triangles in CoordIndex order.
        string points = "((30.,0.,6.),(32.,0.,6.),(30.,2.,6.),(20.,0.,5.),(22.,0.,5.),(20.,2.,5.),(4.,0.,2.),(6.,0.,2.),(4.,2.,2.),(0.,0.,1.),(2.,0.,1.),(0.,2.,1.))";
        int list = body.Add($"IFCCARTESIANPOINTLIST3D({points}{(schema == "IFC4" ? "" : ",$")})");
        string pn = pointNumbers ? "(10,11,12,4,5,6,7,8,9,1,2,3)" : "$";
        string kind = ordinary ? "IFCTRIANGULATEDFACESET" : "IFCTRIANGULATEDIRREGULARNETWORK";
        int network = body.Add($"{kind}(#{list},$,{closed},((1,2,3),(4,5,6),(7,8,9),(10,11,12)),{pn}{(ordinary ? "" : "," + flags)})");
        int axis = body.Axis(new IfcVector3(100, 200, 300), IfcVector3.UnitZ);
        return GeometryItemFile.OpenPlaced(schema, body, "Tessellation", axis, network);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Open_Tin_UsesFaceFlagsAndPointNumbers(bool pointNumbers)
    {
        var model = Open("(0,-1,7,-2)", pointNumbers: pointNumbers);
        var mesh = GeometryItemFile.Mesh(model);
        Assert.NotNull(mesh);
        Assert.Equal(2, mesh.TriangleCount);
        Assert.Equal(6, mesh.Vertices.Count);
        GeometryItemFile.AssertBox(mesh,
            pointNumbers ? new(100, 200, 301) : new(104, 200, 302),
            pointNumbers ? new(106, 202, 302) : new(132, 202, 306));
        Assert.Empty(model.SkippedRepresentationItems);
        Assert.Empty(model.GeometryImportWarnings);
        Assert.All(mesh.Indices.Chunk(3), triangle =>
        {
            var a = mesh.Vertices[triangle[0]];
            var b = mesh.Vertices[triangle[1]];
            var c = mesh.Vertices[triangle[2]];
            Assert.Equal(4, IfcVector3.Cross(b - a, c - a).Z);
        });
    }

    [Fact]
    public void Open_Tin_FutureNegativeFlagIsInvisible()
    {
        var mesh = GeometryItemFile.Mesh(Open("(1,-9,2,-2)"));
        Assert.NotNull(mesh);
        Assert.Equal(2, mesh.TriangleCount);
    }

    [Theory]
    [InlineData("(0,-1,7)", ".F.")]
    [InlineData("(0,-1,7,-2,1)", ".F.")]
    [InlineData("(0,$,7,-2)", ".F.")]
    [InlineData("(0,-1,7,-2)", ".T.")]
    [InlineData("(0,-1,7,-2)", "$")]
    public void Open_Tin_InvalidFlagListOrClosedShellIsDiagnosed(string flags, string closed)
    {
        var model = Open(flags, closed);
        Assert.Null(GeometryItemFile.Mesh(model));
        Assert.Contains(model.GeometryImportWarnings, warning => warning.Contains("IFCTRIANGULATEDIRREGULARNETWORK"));
    }

    [Fact]
    public void Open_Tin_AllInvisible_HasNoGeometry()
    {
        var model = Open("(-1,-2,-3,-2)");
        Assert.Null(GeometryItemFile.Mesh(model));
        Assert.Empty(model.GeometryImportWarnings);
        Assert.Empty(model.SkippedRepresentationItems);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Open_EntirelyHiddenTinDoesNotSelectFallbackOrSuppressVisibleSibling(bool mapped)
    {
        var body = new StepBody();
        int points = body.Add("IFCCARTESIANPOINTLIST3D(((0.,0.,0.),(2.,0.,0.),(0.,2.,0.)),$)");
        int hidden = body.Add($"IFCTRIANGULATEDIRREGULARNETWORK(#{points},$,.F.,((1,2,3)),$,(-2))");
        int visible = body.Add($"IFCTRIANGULATEDFACESET(#{points},$,.F.,((1,2,3)),$)");
        int fallback = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','Tessellation',(#{visible}))");
        if (mapped)
        {
            int rep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','Tessellation',(#{hidden}))");
            int map = body.Add($"IFCREPRESENTATIONMAP(#6,#{rep})");
            int target = body.Add("IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#5,$,$)");
            hidden = body.Add($"IFCMAPPEDITEM(#{map},#{target})");
        }
        var empty = GeometryItemFile.OpenWithFallback("IFC4X3_ADD2", body, "Tessellation", fallback, hidden);
        Assert.Null(GeometryItemFile.Mesh(empty));
        Assert.Empty(empty.SkippedRepresentationItems);

        var mixed = GeometryItemFile.OpenWithFallback("IFC4X3_ADD2", body, "Tessellation", fallback, hidden, visible);
        Assert.Equal(1, GeometryItemFile.Mesh(mixed)!.TriangleCount);
        Assert.Empty(mixed.SkippedRepresentationItems);
        Assert.Empty(mixed.GeometryImportWarnings);
    }

    [Fact]
    public void Open_OrdinaryFaceSetIsUnchanged()
    {
        var mesh = GeometryItemFile.Mesh(Open("$", ordinary: true));
        Assert.NotNull(mesh);
        Assert.Equal(4, mesh.TriangleCount);
        Assert.Equal(12, mesh.Vertices.Count);
    }

    private const string NetworkPoints = "((30.,0.,6.),(32.,0.,6.),(30.,2.,6.),(20.,0.,5.),(22.,0.,5.),(20.,2.,5.),(4.,0.,2.),(6.,0.,2.),(4.,2.,2.),(0.,0.,1.),(2.,0.,1.),(0.,2.,1.))";

    private static IfcModel OpenNetwork(string faces, string pointNumbers, string flags)
    {
        var body = new StepBody();
        int list = body.Add($"IFCCARTESIANPOINTLIST3D({NetworkPoints},$)");
        int network = body.Add($"IFCTRIANGULATEDIRREGULARNETWORK(#{list},$,.F.,{faces},{pointNumbers},{flags})");
        int axis = body.Axis(new IfcVector3(100, 200, 300), IfcVector3.UnitZ);
        return GeometryItemFile.OpenPlaced("IFC4X3_ADD2", body, "Tessellation", axis, network);
    }

    [Fact]
    public void Open_Tin_PrintControlsDoNotChangeVisibleTriangles()
    {
        var plain = GeometryItemFile.Mesh(OpenNetwork(
            "((1,2,3),(4,5,6),(7,8,9),(10,11,12))", "(10,11,12,4,5,6,7,8,9,1,2,3)", "(0,-1,7,-2)"));
        var decorated = GeometryItemFile.Mesh(OpenNetwork(
            "(\\N\\(1,2,3),\\F\\(4,5,6),( 7 , 8 ,9),\\N\\(10,11,12))", "\\N\\(10,11,12,\\F\\4,5,6,7,8,9,1,2,3)",
            "\\N\\(0,\\F\\-1,7,-2)"));
        Assert.NotNull(plain);
        Assert.NotNull(decorated);
        Assert.Equal(2, plain.TriangleCount);
        Assert.Equal(plain.Vertices, decorated.Vertices);
        Assert.Equal(plain.Indices, decorated.Indices);
    }

    [Fact]
    public void Open_Tin_DecoratedFlagListIsReadNotRejected()
    {
        var model = OpenNetwork("((1,2,3),(4,5,6),(7,8,9),(10,11,12))", "(10,11,12,4,5,6,7,8,9,1,2,3)", "\\N\\(0,-2,7,-2)");
        Assert.Equal(2, GeometryItemFile.Mesh(model)!.TriangleCount);
        Assert.Empty(model.GeometryImportWarnings);
    }

    [Theory]
    [InlineData("((1,2),(4,5,6),(7,8,9),(10,11,12))")]
    [InlineData("((1,2,3),(4,5,6),(7,8,99),(10,11,12))")]
    public void Open_AllHiddenNetworkValidatesHiddenTriangles(string faces)
    {
        // Every triangle is hidden, but a malformed hidden triangle must not produce an accepted empty body.
        var body = new StepBody();
        int list = body.Add($"IFCCARTESIANPOINTLIST3D({NetworkPoints},$)");
        int hidden = body.Add($"IFCTRIANGULATEDIRREGULARNETWORK(#{list},$,.F.,{faces},$,(-1,-2,-3,-2))");
        int visible = body.Add($"IFCTRIANGULATEDFACESET(#{list},$,.F.,((1,2,3)),$)");
        int fallback = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','Tessellation',(#{visible}))");
        var model = GeometryItemFile.OpenWithFallback("IFC4X3_ADD2", body, "Tessellation", fallback, hidden);
        var mesh = GeometryItemFile.Mesh(model);
        Assert.NotNull(mesh);
        Assert.Equal(1, mesh.TriangleCount);
        Assert.Contains(model.GeometryImportWarnings, warning => warning.Contains("IFCTRIANGULATEDIRREGULARNETWORK"));
    }

    [Fact]
    public void Open_MappedDisjointIntersectionIsSkippedNotHidden()
    {
        // The intersection of two disjoint boxes is an empty solid. It is not a deliberately hidden TIN,
        // so the mapped item is skipped and the readable fallback is used instead.
        var body = new StepBody();
        int boxA = Box(body, 0, 10);
        int boxB = Box(body, 100, 10);
        int intersection = body.Add($"IFCBOOLEANRESULT(.INTERSECTION.,#{boxA},#{boxB})");
        int rep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','SweptSolid',(#{intersection}))");
        int map = body.Add($"IFCREPRESENTATIONMAP(#6,#{rep})");
        int target = body.Add("IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#5,$,$)");
        int mapped = body.Add($"IFCMAPPEDITEM(#{map},#{target})");
        int list = body.Add("IFCCARTESIANPOINTLIST3D(((0.,0.,0.),(2.,0.,0.),(0.,2.,0.)),$)");
        int visible = body.Add($"IFCTRIANGULATEDFACESET(#{list},$,.F.,((1,2,3)),$)");
        int fallback = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','Tessellation',(#{visible}))");
        var model = GeometryItemFile.OpenWithFallback("IFC4", body, "SweptSolid", fallback, mapped);
        Assert.Equal(1, GeometryItemFile.Mesh(model)!.TriangleCount);
        Assert.NotEmpty(model.SkippedRepresentationItems);
    }

    // A 10 mm rectangular prism at (x, 0, 0) of the given size, as an IfcExtrudedAreaSolid.
    private static int Box(StepBody body, double x, double size)
    {
        int profile = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,$,{StepBody.Real(size)},{StepBody.Real(size)})");
        int placement = body.Axis(new IfcVector3(x, 0, 0), IfcVector3.UnitZ);
        int direction = body.Direction(0, 0, 1);
        return body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{placement},#{direction},10.)");
    }

    [Fact]
    public void Open_Ifc4DoesNotSupportTin()
    {
        var model = Open("(0,-1,7,-2)", schema: "IFC4");
        Assert.Null(GeometryItemFile.Mesh(model));
    }

    [Fact]
    public void Open_Tin_DecoratedOmittedPointNumbersAreOmitted()
    {
        const string faces = "((1,2,3),(4,5,6),(7,8,9),(10,11,12))";
        var plain = GeometryItemFile.Mesh(OpenNetwork(faces, "$", "(0,-1,7,-2)"));
        var decorated = GeometryItemFile.Mesh(OpenNetwork(faces, "\\N\\$\\F\\", "(0,-1,7,-2)"));
        Assert.NotNull(plain);
        Assert.NotNull(decorated);
        Assert.Equal(2, plain.TriangleCount);
        Assert.Equal(plain.Vertices, decorated.Vertices);
        Assert.Equal(plain.Indices, decorated.Indices);
    }

    [Theory]
    [InlineData("((1,1,3))", "$")]
    [InlineData("((1,2,3))", "(1,1,3)")]
    public void Open_DegenerateHiddenTriangleDoesNotEstablishVoid(string faces, string pointNumbers)
    {
        // The hidden triangle repeats a vertex, directly or through PnIndex, so the void is not validated
        // and the readable fallback is used, with a diagnostic.
        var body = new StepBody();
        int list = body.Add($"IFCCARTESIANPOINTLIST3D({NetworkPoints},$)");
        int hidden = body.Add($"IFCTRIANGULATEDIRREGULARNETWORK(#{list},$,.F.,{faces},{pointNumbers},(-2))");
        int visible = body.Add($"IFCTRIANGULATEDFACESET(#{list},$,.F.,((1,2,3)),$)");
        int fallback = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','Tessellation',(#{visible}))");
        var model = GeometryItemFile.OpenWithFallback("IFC4X3_ADD2", body, "Tessellation", fallback, hidden);
        Assert.Equal(1, GeometryItemFile.Mesh(model)!.TriangleCount);
        Assert.Contains(model.GeometryImportWarnings, warning => warning.Contains("IFCTRIANGULATEDIRREGULARNETWORK"));
    }

    // A TIN with two triangles, the second of which is hidden, next to an unsupported CSG sibling
    // and a Body-FallBack that holds both triangles.
    private static IfcModel OpenVoidWithUnsupportedSibling(string flags, string faces = "((1,2,3),(2,4,3))")
    {
        var body = new StepBody();
        int points = body.Add("IFCCARTESIANPOINTLIST3D(((0.,0.,0.),(2.,0.,0.),(0.,2.,0.),(2.,2.,0.)),$)");
        int hidden = body.Add($"IFCTRIANGULATEDIRREGULARNETWORK(#{points},$,.F.,{faces},$,{flags})");
        int csg = body.Add($"IFCCSGSOLID(#{points})");
        int set = body.Add($"IFCTRIANGULATEDFACESET(#{points},$,.F.,((1,2,3),(2,4,3)),$)");
        int fallback = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','Tessellation',(#{set}))");
        return GeometryItemFile.OpenWithFallback("IFC4X3_ADD2", body, "Tessellation", fallback, hidden, csg);
    }

    [Theory]
    [InlineData("(0,-2)", 1)]
    [InlineData("(0,-9)", 1)]
    [InlineData("(0,-1)", 2)]
    public void Open_FallbackFillsAHoleButNotAVoid(string flags, int triangles)
    {
        var model = OpenVoidWithUnsupportedSibling(flags);
        var mesh = GeometryItemFile.Mesh(model);
        Assert.NotNull(mesh);
        Assert.Equal(triangles, mesh.TriangleCount);
        Assert.Equal(2.0 * triangles, HorizontalArea(mesh), 9);
        Assert.NotEmpty(model.SkippedRepresentationItems);
    }

    [Theory]
    [InlineData("(-2,-2)", 0)]
    [InlineData("(-1,-2)", 1)]
    [InlineData("(-1,-1)", 2)]
    public void Open_WhollyHiddenTinWithUnsupportedSiblingLetsFallbackFillOnlyHoles(string flags, int triangles)
    {
        var model = OpenVoidWithUnsupportedSibling(flags);
        Assert.Equal(triangles, GeometryItemFile.Mesh(model)?.TriangleCount ?? 0);
        Assert.NotEmpty(model.SkippedRepresentationItems);
    }

    [Theory]
    [InlineData("(0,-2)")]
    [InlineData("(0,-1)")]
    public void Open_FallbackKeepsGeometryAwayFromTheVoid(string flags)
    {
        var body = new StepBody();
        int points = body.Add($"IFCCARTESIANPOINTLIST3D({SquarePoints},$)");
        int hidden = body.Add($"IFCTRIANGULATEDIRREGULARNETWORK(#{points},$,.F.,((1,2,3),(2,4,3)),$,{flags})");
        int csg = body.Add($"IFCCSGSOLID(#{points})");
        int visible = body.Add($"IFCTRIANGULATEDFACESET(#{points},$,.F.,((1,2,3)),$)");
        int block = Box(body, 100, 10);
        int fallback = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','Tessellation',(#{visible},#{block}))");
        var model = GeometryItemFile.OpenWithFallback("IFC4X3_ADD2", body, "Tessellation", fallback, hidden, csg);
        Assert.Equal(13, GeometryItemFile.Mesh(model)!.TriangleCount);
    }

    [Fact]
    public void Open_FallbackCutsAVoidThatStartsBeforeInterveningDisjointVoids()
    {
        var body = new StepBody();
        // The first void spans all the fallback's X coordinates. The other voids start
        // closer to the fallback but are above it, and both input face lists are unsorted.
        int points = body.Add("IFCCARTESIANPOINTLIST3D(((0.,0.,0.),(20.,0.,0.),(0.,20.,0.),(4.,30.,0.),(6.,30.,0.),(4.,32.,0.),(8.,30.,0.),(10.,30.,0.),(8.,32.,0.)),$)");
        int hidden = body.Add($"IFCTRIANGULATEDIRREGULARNETWORK(#{points},$,.F.,((7,8,9),(1,2,3),(4,5,6)),$,(-2,-2,-2))");
        int csg = body.Add($"IFCCSGSOLID(#{points})");
        int visible = body.Add("IFCCARTESIANPOINTLIST3D(((10.,18.,0.),(12.,18.,0.),(10.,20.,0.),(9.,1.,0.),(11.,1.,0.),(9.,3.,0.)),$)");
        int set = body.Add($"IFCTRIANGULATEDFACESET(#{visible},$,.F.,((1,2,3),(4,5,6)),$)");
        int fallback = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','Tessellation',(#{set}))");
        var mesh = GeometryItemFile.Mesh(GeometryItemFile.OpenWithFallback("IFC4X3_ADD2", body, "Tessellation", fallback, hidden, csg));

        Assert.NotNull(mesh);
        Assert.Equal(1, mesh.TriangleCount);
        GeometryItemFile.AssertBox(mesh, new(10, 18, 0), new(12, 20, 0));
        Assert.Equal(2, HorizontalArea(mesh), 9);
    }

    // One fallback triangle covers the whole square and more; only the part over the void is removed.
    [Fact]
    public void Open_FallbackTriangleAcrossAVoidIsCutToItsOutline()
    {
        var body = new StepBody();
        int points = body.Add($"IFCCARTESIANPOINTLIST3D({SquarePoints},$)");
        int hidden = body.Add($"IFCTRIANGULATEDIRREGULARNETWORK(#{points},$,.F.,((1,2,3),(2,4,3)),$,(0,-2))");
        int csg = body.Add($"IFCCSGSOLID(#{points})");
        int large = body.Add("IFCCARTESIANPOINTLIST3D(((0.,0.,1.),(4.,0.,1.),(0.,4.,1.)),$)");
        int cover = body.Add($"IFCTRIANGULATEDFACESET(#{large},$,.F.,((1,2,3)),$)");
        int fallback = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','Tessellation',(#{cover}))");
        var mesh = GeometryItemFile.Mesh(GeometryItemFile.OpenWithFallback("IFC4X3_ADD2", body, "Tessellation", fallback, hidden, csg));
        Assert.NotNull(mesh);
        // The void (2,0), (2,2), (0,2) lies inside the cover of area 8.
        Assert.Equal(6, HorizontalArea(mesh), 9);
        Assert.False(Covers(mesh, 1.5, 1.5));
        Assert.True(Covers(mesh, 0.5, 0.5));
        Assert.True(Covers(mesh, 2.5, 1.0));
        Assert.True(Covers(mesh, 1.0, 2.5));
        Assert.All(mesh.Vertices, vertex => Assert.Equal(1, vertex.Z, 9));
        Assert.All(mesh.Indices.Chunk(3), t => Assert.True(
            IfcVector3.Cross(mesh.Vertices[t[1]] - mesh.Vertices[t[0]], mesh.Vertices[t[2]] - mesh.Vertices[t[0]]).Z > 0));
    }

    [Theory]
    [InlineData("(0,-2,0)", "(99,4,2)")]
    [InlineData("(0,-2,0)", "(2,4)")]
    [InlineData("(-1,-2,0)", "(99,4,2)")]
    public void Open_UnreadableFaceDoesNotDropAVoid(string flags, string badFace)
    {
        var body = new StepBody();
        int points = body.Add("IFCCARTESIANPOINTLIST3D(((0.,0.,0.),(2.,0.,0.),(0.,2.,0.),(2.,2.,0.),(4.,0.,0.)),$)");
        int hidden = body.Add($"IFCTRIANGULATEDIRREGULARNETWORK(#{points},$,.F.,((1,2,3),(2,4,3),{badFace}),$,{flags})");
        int set = body.Add($"IFCTRIANGULATEDFACESET(#{points},$,.F.,((1,2,3),(2,4,3),(2,5,4)),$)");
        int fallback = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','Tessellation',(#{set}))");
        var model = GeometryItemFile.OpenWithFallback("IFC4X3_ADD2", body, "Tessellation", fallback, hidden);
        var mesh = GeometryItemFile.Mesh(model);
        Assert.NotNull(mesh);
        Assert.Equal(2, mesh.TriangleCount);
        Assert.False(Covers(mesh, 1.5, 1.5));
        Assert.Contains(model.GeometryImportWarnings, warning => warning.Contains("IFCTRIANGULATEDIRREGULARNETWORK"));
    }

    [Theory]
    [InlineData("((0.,0.,0.),(1.,0.,0.),(2.,0.,0.))", "-2")]
    [InlineData("((0.,0.,0.),(0.,0.,1.),(2.,0.,0.))", "-2")]
    [InlineData("((0.,0.,0.),(0.1,0.3,0.),(0.7,2.1,0.))", "-2")]
    [InlineData("((0.,0.,0.),(1.,0.,0.),(2.,0.,0.))", "-1")]
    public void Open_HiddenTriangleWithoutHorizontalAreaIsDiagnosed(string points, string flag)
    {
        var body = new StepBody();
        int list = body.Add($"IFCCARTESIANPOINTLIST3D({points},$)");
        int hidden = body.Add($"IFCTRIANGULATEDIRREGULARNETWORK(#{list},$,.F.,((1,2,3)),$,({flag}))");
        int flat = body.Add("IFCCARTESIANPOINTLIST3D(((0.,0.,0.),(2.,0.,0.),(0.,2.,0.)),$)");
        int visible = body.Add($"IFCTRIANGULATEDFACESET(#{flat},$,.F.,((1,2,3)),$)");
        int fallback = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','Tessellation',(#{visible}))");
        var model = GeometryItemFile.OpenWithFallback("IFC4X3_ADD2", body, "Tessellation", fallback, hidden);
        Assert.Equal(1, GeometryItemFile.Mesh(model)!.TriangleCount);
        Assert.Contains(model.GeometryImportWarnings, warning => warning.Contains("IFCTRIANGULATEDIRREGULARNETWORK"));
    }

    // A cut fallback is a mesh: a kept extrusion would be written again over the void.
    [Fact]
    public void Open_CutExtrudedFallbackIsNotKeptAsASolid()
    {
        var body = new StepBody();
        int points = body.Add($"IFCCARTESIANPOINTLIST3D({SquarePoints},$)");
        int hidden = body.Add($"IFCTRIANGULATEDIRREGULARNETWORK(#{points},$,.F.,((1,2,3),(2,4,3)),$,(0,-2))");
        int csg = body.Add($"IFCCSGSOLID(#{points})");
        int box = Box(body, 0, 10);
        int fallback = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','SweptSolid',(#{box}))");
        var model = GeometryItemFile.OpenWithFallback("IFC4X3_ADD2", body, "Tessellation", fallback, hidden, csg);
        var element = Assert.Single(model.AllElements);
        Assert.Null(element.Solid);
        Assert.NotNull(element.Mesh);
        // Points off the diagonals of the box caps.
        Assert.False(Covers(element.Mesh, 1.75, 1.5));
        Assert.True(Covers(element.Mesh, 0.5, 0.25));
    }

    // A fallback over the void alone contributes nothing, so the readable body stays.
    [Fact]
    public void Open_FallbackThatOnlyFillsAVoidLeavesTheReadableBody()
    {
        var body = new StepBody();
        int points = body.Add($"IFCCARTESIANPOINTLIST3D({SquarePoints},$)");
        int hidden = body.Add($"IFCTRIANGULATEDIRREGULARNETWORK(#{points},$,.F.,((1,2,3),(2,4,3)),$,(0,-2))");
        int csg = body.Add($"IFCCSGSOLID(#{points})");
        int set = body.Add($"IFCTRIANGULATEDFACESET(#{points},$,.F.,((2,4,3)),$)");
        int fallback = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','Tessellation',(#{set}))");
        var mesh = GeometryItemFile.Mesh(GeometryItemFile.OpenWithFallback("IFC4X3_ADD2", body, "Tessellation", fallback, hidden, csg));
        Assert.NotNull(mesh);
        Assert.Equal(1, mesh.TriangleCount);
        Assert.True(Covers(mesh, 0.5, 0.25));
    }

    [Theory]
    [InlineData(0, 0, -2, 1)]
    [InlineData(500000, 6000000, -2, 1)]
    [InlineData(500000, 6000000, -1, 2)]
    public void Open_ThinCoincidentVoidIsNotRestoredByFallback(int x, int y, int flag, int triangles)
    {
        var body = new StepBody();
        double top = y + 0.000004;
        int points = body.Add(FormattableString.Invariant(
            $"IFCCARTESIANPOINTLIST3D((({x}.,{y}.,0.),({x + 10}.,{y}.,0.),({x}.,{StepBody.Real(top)},0.),({x + 10}.,{y + 1}.,0.)),$)"));
        int hidden = body.Add(FormattableString.Invariant(
            $"IFCTRIANGULATEDIRREGULARNETWORK(#{points},$,.F.,((1,2,3),(2,4,3)),$,({flag},0))"));
        int csg = body.Add($"IFCCSGSOLID(#{points})");
        int set = body.Add($"IFCTRIANGULATEDFACESET(#{points},$,.F.,((1,2,3),(2,4,3)),$)");
        int fallback = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','Tessellation',(#{set}))");
        var mesh = GeometryItemFile.Mesh(GeometryItemFile.OpenWithFallback("IFC4X3_ADD2", body, "Tessellation", fallback, hidden, csg));

        Assert.NotNull(mesh);
        Assert.Equal(triangles, mesh.TriangleCount);
        Assert.Equal(5 + (flag == -1 ? 5 * (top - y) : 0), HorizontalArea(mesh), 10);
        Assert.Equal(flag == -1, Covers(mesh, x + 2, y + 0.000001));
        Assert.True(Covers(mesh, x + 9, y + 0.25));
    }

    // At site coordinates a rotated network and its world-coordinate fallback differ by rounding.
    // Triangles that only share an edge with a void must not be split into slivers.
    [Fact]
    public void Open_RoundingAtSiteCoordinatesDoesNotSplitTrianglesBesideAVoid()
    {
        const int cells = 8;
        double cos = Math.Cos(0.7), sin = Math.Sin(0.7);
        var local = (from y in Enumerable.Range(0, cells + 1)
                     from x in Enumerable.Range(0, cells + 1)
                     select new IfcVector3(x * 0.1 + y * 0.013, y * 0.1 + x * 0.007, 0)).ToArray();
        var world = local.Select(p => new IfcVector3(
            Math.Round(cos * p.X - sin * p.Y + 500000.25, 8), Math.Round(sin * p.X + cos * p.Y + 6000000.75, 8), 0));
        var faces = (from y in Enumerable.Range(0, cells)
                     from x in Enumerable.Range(0, cells)
                     let a = y * (cells + 1) + x + 1
                     from face in new[] { $"({a},{a + 1},{a + cells + 2})", $"({a},{a + cells + 2},{a + cells + 1})" }
                     select face).ToArray();
        string tuples = string.Join(",", faces);
        string flags = string.Join(",", faces.Select((_, i) => i % 3 == 0 ? "-2" : "0"));
        static string List(IEnumerable<IfcVector3> points) => string.Join(",",
            points.Select(p => $"({StepBody.Real(p.X)},{StepBody.Real(p.Y)},{StepBody.Real(p.Z)})"));

        var body = new StepBody();
        int points = body.Add($"IFCCARTESIANPOINTLIST3D(({List(local)}),$)");
        int hidden = body.Add($"IFCTRIANGULATEDIRREGULARNETWORK(#{points},$,.F.,({tuples}),$,({flags}))");
        int rep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','Tessellation',(#{hidden}))");
        int map = body.Add($"IFCREPRESENTATIONMAP(#6,#{rep})");
        int target = body.Add($"IFCCARTESIANTRANSFORMATIONOPERATOR3D(#{body.Direction(cos, sin, 0)},#{body.Direction(-sin, cos, 0)},#{body.Point(500000.25, 6000000.75, 0)},$,$)");
        int mapped = body.Add($"IFCMAPPEDITEM(#{map},#{target})");
        int csg = body.Add($"IFCCSGSOLID(#{points})");
        int moved = body.Add($"IFCCARTESIANPOINTLIST3D(({List(world)}),$)");
        int set = body.Add($"IFCTRIANGULATEDFACESET(#{moved},$,.F.,({tuples}),$)");
        int fallback = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','Tessellation',(#{set}))");
        var mesh = GeometryItemFile.Mesh(GeometryItemFile.OpenWithFallback("IFC4X3_ADD2", body, "Tessellation", fallback, mapped, csg));
        Assert.NotNull(mesh);
        Assert.Equal(faces.Length - (faces.Length + 2) / 3, mesh.TriangleCount);
    }

    // A swept disk makes the map placement-dependent, so the network's mesh and void come from the item cache.
    [Fact]
    public void Open_VoidFollowsEveryMappedOccurrence()
    {
        var body = new StepBody();
        int points = body.Add($"IFCCARTESIANPOINTLIST3D({SquarePoints},$)");
        int hidden = body.Add($"IFCTRIANGULATEDIRREGULARNETWORK(#{points},$,.F.,((1,2,3),(2,4,3)),$,(0,-2))");
        var (map, _) = MapWithDisk(body, hidden);
        int first = Occurrence(body, map, 0);
        int second = Occurrence(body, map, 10);
        int csg = body.Add($"IFCCSGSOLID(#{points})");
        int shifted = body.Add("IFCCARTESIANPOINTLIST3D(((10.,0.,0.),(12.,0.,0.),(10.,2.,0.),(12.,2.,0.)),$)");
        int here = body.Add($"IFCTRIANGULATEDFACESET(#{points},$,.F.,((1,2,3),(2,4,3)),$)");
        int there = body.Add($"IFCTRIANGULATEDFACESET(#{shifted},$,.F.,((1,2,3),(2,4,3)),$)");
        int fallback = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','Tessellation',(#{here},#{there}))");
        var mesh = GeometryItemFile.Mesh(
            GeometryItemFile.OpenWithFallback("IFC4X3_ADD2", body, "Tessellation", fallback, first, second, csg));
        Assert.NotNull(mesh);
        Assert.Equal(2, mesh.TriangleCount);
        Assert.Equal(4, HorizontalArea(mesh), 9);
        Assert.False(Covers(mesh, 1.5, 1.5));
        Assert.False(Covers(mesh, 11.5, 1.5));
    }

    [Theory]
    [InlineData("-2")]
    [InlineData("-1")]
    public void Open_ReusedPartlyHiddenTinIsChargedOnce(string flag)
    {
        const int triangles = 2133, occurrences = 110;
        var coordinates = string.Join(",", Enumerable.Range(0, triangles).Select(i => FormattableString.Invariant(
            $"({3 * i}.,0.,0.),({3 * i + 2}.,0.,0.),({3 * i}.,2.,0.)")));
        var faces = string.Join(",", Enumerable.Range(0, triangles).Select(i => FormattableString.Invariant(
            $"({3 * i + 1},{3 * i + 2},{3 * i + 3})")));
        var flags = string.Join(",", Enumerable.Range(0, triangles).Select(i => i == 0 ? flag : "0"));
        var body = new StepBody();
        int points = body.Add($"IFCCARTESIANPOINTLIST3D(({coordinates}),$)");
        int network = body.Add($"IFCTRIANGULATEDIRREGULARNETWORK(#{points},$,.F.,({faces}),$,({flags}))");
        var (map, disk) = MapWithDisk(body, network);
        var items = Enumerable.Range(0, occurrences).Select(i => Occurrence(body, map, 0)).ToArray();
        var model = GeometryItemFile.Open("IFC4X3_ADD2", body, "Tessellation", items);
        var alone = GeometryItemFile.Mesh(GeometryItemFile.Open("IFC4X3_ADD2", body, "SweptSolid", disk))!;
        Assert.Equal(occurrences * (triangles - 1 + alone.TriangleCount), GeometryItemFile.Mesh(model)!.TriangleCount);
    }

    private const string SquarePoints = "((0.,0.,0.),(2.,0.,0.),(0.,2.,0.),(2.,2.,0.))";

    private static (int Map, int Disk) MapWithDisk(StepBody body, int network)
    {
        int line = body.Add($"IFCPOLYLINE((#{body.Point(0, 0, 50)},#{body.Point(1, 0, 50)}))");
        int disk = body.Add($"IFCSWEPTDISKSOLID(#{line},0.1,$,$,$)");
        int rep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','Tessellation',(#{network},#{disk}))");
        return (body.Add($"IFCREPRESENTATIONMAP(#6,#{rep})"), disk);
    }

    private static int Occurrence(StepBody body, int map, double x)
    {
        int target = body.Add($"IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#{body.Point(x, 0, 0)},$,$)");
        return body.Add($"IFCMAPPEDITEM(#{map},#{target})");
    }

    private static double HorizontalArea(IfcMesh mesh) => mesh.Indices.Chunk(3).Sum(t =>
        Math.Abs(IfcVector3.Cross(mesh.Vertices[t[1]] - mesh.Vertices[t[0]], mesh.Vertices[t[2]] - mesh.Vertices[t[0]]).Z) / 2);

    private static bool Covers(IfcMesh mesh, double x, double y) => mesh.Indices.Chunk(3).Any(t =>
    {
        var p = new IfcVector3(x, y, 0);
        var sides = Enumerable.Range(0, 3).Select(k =>
        {
            var from = mesh.Vertices[t[k]];
            var to = mesh.Vertices[t[(k + 1) % 3]];
            return (to.X - from.X) * (p.Y - from.Y) - (to.Y - from.Y) * (p.X - from.X);
        }).ToArray();
        return sides.All(side => side > 0) || sides.All(side => side < 0);
    });
}
