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

    [Fact]
    public void Open_PartlyHiddenTinKeepsReadableBodyWhenSiblingIsUnsupported()
    {
        var model = OpenVoidWithUnsupportedSibling("(0,-2)");
        var mesh = GeometryItemFile.Mesh(model);
        Assert.NotNull(mesh);
        // The Body-FallBack would bring back the hidden triangle; the readable body is kept instead.
        Assert.Equal(1, mesh.TriangleCount);
        Assert.DoesNotContain(mesh.Vertices, vertex => vertex.X == 2 && vertex.Y == 2);
        Assert.NotEmpty(model.SkippedRepresentationItems);
    }

    [Fact]
    public void Open_WhollyHiddenTinWithUnsupportedSiblingDoesNotSelectFallback()
    {
        var model = OpenVoidWithUnsupportedSibling("(-1,-2)");
        var mesh = GeometryItemFile.Mesh(model);
        Assert.True(mesh is null || mesh.TriangleCount == 0);
        Assert.NotEmpty(model.SkippedRepresentationItems);
    }
}
