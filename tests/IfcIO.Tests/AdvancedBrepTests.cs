using IfcIO.Geometry;
using Xunit;
using static IfcIO.Tests.GeometryItemFile;

namespace IfcIO.Tests;

public sealed class AdvancedBrepTests
{
    // Corner loops of a box whose faces point outwards when read in this vertex order.
    private static readonly int[][] OutwardFaces =
        [[0, 3, 2, 1], [4, 5, 6, 7], [0, 1, 5, 4], [3, 7, 6, 2], [0, 4, 7, 3], [1, 2, 6, 5]];

    private static readonly IfcVector3[] OutwardNormals =
        [new(0, 0, -1), new(0, 0, 1), new(0, -1, 0), new(0, 1, 0), new(-1, 0, 0), new(1, 0, 0)];

    private static readonly (int From, int To)[] BoxEdges =
        [(0, 1), (1, 2), (2, 3), (3, 0), (4, 5), (5, 6), (6, 7), (7, 4), (0, 4), (1, 5), (2, 6), (3, 7)];

    private sealed record BoxOptions(
        bool PointsOutwards = true, bool FlipPlanes = false, string? SurfaceOverride = null, bool CurvedEdge = false,
        bool BreakFace = false, bool ReverseLoops = false);

    /// <summary>Writes an axis-aligned box as an advanced shell of planar faces and straight edges; returns the shell id.</summary>
    private static int Shell(StepBody body, IfcVector3 min, IfcVector3 max, BoxOptions? options = null)
    {
        options ??= new BoxOptions();
        var corners = new IfcVector3[8];
        var vertices = new int[8];
        for (int i = 0; i < 8; i++)
        {
            corners[i] = new((i % 4 is 1 or 2) ? max.X : min.X, (i % 4 is 2 or 3) ? max.Y : min.Y, i >= 4 ? max.Z : min.Z);
            vertices[i] = body.Add($"IFCVERTEXPOINT(#{body.Point(corners[i].X, corners[i].Y, corners[i].Z)})");
        }

        var edges = new Dictionary<(int, int), int>();
        foreach (var (from, to) in BoxEdges)
        {
            var span = corners[to] - corners[from];
            int curve = options.CurvedEdge && (from, to) == (0, 1)
                ? body.Add("IFCBSPLINECURVEWITHKNOTS(1,(" + $"#{body.Point(corners[0].X, corners[0].Y, corners[0].Z)},#{body.Point(corners[1].X, corners[1].Y, corners[1].Z)}" + "),.POLYLINE_FORM.,.F.,.F.,(2,2),(0.,1.),.UNSPECIFIED.)")
                : body.Add($"IFCLINE(#{body.Point(corners[from].X, corners[from].Y, corners[from].Z)},#{body.Add($"IFCVECTOR(#{body.Direction(span.X, span.Y, span.Z)},{StepBody.Real(span.Length)})")})");
            edges[(from, to)] = body.Add($"IFCEDGECURVE(#{vertices[from]},#{vertices[to]},#{curve},.T.)");
        }

        var faces = new List<string>();
        for (int f = 0; f < OutwardFaces.Length; f++)
        {
            var corner = options.PointsOutwards ? OutwardFaces[f] : OutwardFaces[f].Reverse().ToArray();
            var normal = options.PointsOutwards ? OutwardNormals[f] : -OutwardNormals[f];
            if (options.ReverseLoops) corner = corner.Reverse().ToArray();
            var oriented = new List<string>();
            for (int k = 0; k < 4; k++)
            {
                int a = corner[k], b = corner[(k + 1) % 4];
                bool forward = edges.ContainsKey((a, b));
                int edge = forward ? edges[(a, b)] : edges[(b, a)];
                oriented.Add("#" + body.Add($"IFCORIENTEDEDGE(*,*,#{edge},{(forward ? ".T." : ".F.")})"));
            }
            int loop = body.Add($"IFCEDGELOOP(({string.Join(",", oriented)}))");
            if (options.BreakFace && f == 0) loop = body.Add("IFCEDGELOOP((#9999))");
            int bound = body.Add($"IFCFACEOUTERBOUND(#{loop},.T.)");

            if (options.FlipPlanes) normal = -normal;
            int surface = options.SurfaceOverride is { } type && f == 1
                ? body.Add(type)
                : body.Add($"IFCPLANE(#{body.Axis(corners[corner[0]], normal)})");
            faces.Add("#" + body.Add($"IFCADVANCEDFACE((#{bound}),#{surface},{(options.FlipPlanes ? ".F." : ".T.")})"));
        }
        return body.Add($"IFCCLOSEDSHELL(({string.Join(",", faces)}))");
    }

    private static IfcModel Open(string brepType, StepBody body, int outer, params int[] voids)
    {
        string arguments = brepType == "IFCADVANCEDBREPWITHVOIDS"
            ? $"#{outer},({string.Join(",", voids.Select(v => "#" + v))})"
            : $"#{outer}";
        return GeometryItemFile.Open("IFC4", body, "AdvancedBrep", body.Add($"{brepType}({arguments})"));
    }

    private static IfcModel Box(BoxOptions? options = null)
    {
        var body = new StepBody();
        return Open("IFCADVANCEDBREP", body, Shell(body, new(1, 2, 3), new(5, 5, 5), options));
    }

    [Fact]
    public void Open_TessellatesAPlanarBoxWithItsExactVolume()
    {
        var model = Box();
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        Assert.Equal(24.0, Volume(mesh), 9);
        Assert.Equal(24.0, SignedVolume(mesh), 9);
        AssertBox(mesh, new(1, 2, 3), new(5, 5, 5));
        Assert.Equal(12, mesh.TriangleCount);
        Assert.Equal(8, mesh.Vertices.Count);
        AssertClosed(mesh);
        Assert.Empty(model.GeometryImportWarnings);
        Assert.Empty(model.RepresentationImportWarnings);
    }

    [Fact]
    public void Open_FollowsTheSurfaceNormalAndSameSenseNotTheLoopDirection()
    {
        // Every plane is turned over and its face marked SameSense = .F., so the face normals do not change.
        var flipped = Mesh(Box(new BoxOptions(FlipPlanes: true)));
        Assert.NotNull(flipped);
        Assert.Equal(24.0, SignedVolume(flipped), 9);
        AssertClosed(flipped);

        // Loops written against the plane normals do not turn the faces inside out either.
        var reversed = Mesh(Box(new BoxOptions(ReverseLoops: true)));
        Assert.NotNull(reversed);
        Assert.Equal(24.0, SignedVolume(reversed), 9);
        AssertClosed(reversed);
    }

    [Fact]
    public void Open_SubtractsAnAdvancedVoidShell()
    {
        var body = new StepBody();
        int outer = Shell(body, new(0, 0, 0), new(10, 10, 10));
        int cavity = Shell(body, new(2, 2, 2), new(6, 6, 6), new BoxOptions(PointsOutwards: false));
        var model = Open("IFCADVANCEDBREPWITHVOIDS", body, outer, cavity);
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        Assert.Equal(1000.0 - 64.0, Volume(mesh), 9);
        Assert.Equal(24, mesh.TriangleCount);
        AssertClosed(mesh);
        Assert.Empty(model.GeometryImportWarnings);
    }

    /// <summary>
    /// Writes a cylinder of the given radius and height on the Z axis; the side is one band with or without a seam
    /// edge. A nonzero <paramref name="tilt"/> cuts the top by a plane that rises by that much per unit along X,
    /// so the top edge is an ellipse.
    /// </summary>
    private static int CylinderShell(StepBody body, bool withSeam, double radius = 2, double height = 5, double tilt = 0, int? sideSurface = null)
    {
        double cos = 1 / Math.Sqrt(1 + tilt * tilt), sin = tilt * cos;
        var bottomPoint = body.Add($"IFCVERTEXPOINT(#{body.Point(radius, 0, 0)})");
        var topPoint = body.Add($"IFCVERTEXPOINT(#{body.Point(radius, 0, height + radius * tilt)})");
        int bottomCircle = body.Add($"IFCCIRCLE(#{body.Axis(new(0, 0, 0), IfcVector3.UnitZ)},{StepBody.Real(radius)})");
        int tiltedAxis = body.Add($"IFCAXIS2PLACEMENT3D(#{body.Point(0, 0, height)},#{body.Direction(-sin, 0, cos)},#{body.Direction(cos, 0, sin)})");
        int topCircle = tilt == 0
            ? body.Add($"IFCCIRCLE(#{body.Axis(new(0, 0, height), IfcVector3.UnitZ)},{StepBody.Real(radius)})")
            : body.Add($"IFCELLIPSE(#{tiltedAxis},{StepBody.Real(radius / cos)},{StepBody.Real(radius)})");
        int seamLine = body.Add($"IFCLINE(#{body.Point(radius, 0, 0)},#{body.Add($"IFCVECTOR(#{body.Direction(0, 0, 1)},1.)")})");
        int bottomEdge = body.Add($"IFCEDGECURVE(#{bottomPoint},#{bottomPoint},#{bottomCircle},.T.)");
        int topEdge = body.Add($"IFCEDGECURVE(#{topPoint},#{topPoint},#{topCircle},.T.)");
        int seam = body.Add($"IFCEDGECURVE(#{bottomPoint},#{topPoint},#{seamLine},.T.)");

        int Loop(int[] edges, bool[] forward) =>
            body.Add($"IFCEDGELOOP(({string.Join(",", edges.Select((e, i) => "#" + body.Add($"IFCORIENTEDEDGE(*,*,#{e},{(forward[i] ? ".T." : ".F.")})")))}))");
        int Face(int[] bounds, int surface) => body.Add($"IFCADVANCEDFACE(({string.Join(",", bounds.Select(b => "#" + b))}),#{surface},.T.)");
        int Outer(int loop) => body.Add($"IFCFACEOUTERBOUND(#{loop},.T.)");

        int bottom = Face([Outer(Loop([bottomEdge], [true]))], body.Add($"IFCPLANE(#{body.Axis(new(0, 0, 0), -IfcVector3.UnitZ)})"));
        int top = Face([Outer(Loop([topEdge], [true]))], body.Add($"IFCPLANE(#{(tilt == 0 ? body.Axis(new(0, 0, height), IfcVector3.UnitZ) : tiltedAxis)})"));
        int surface = sideSurface ?? body.Add($"IFCCYLINDRICALSURFACE(#{body.Axis(new(0, 0, 0), IfcVector3.UnitZ)},{StepBody.Real(radius)})");
        int side = withSeam
            ? Face([Outer(Loop([bottomEdge, seam, topEdge, seam], [true, true, false, false]))], surface)
            : Face([Outer(Loop([bottomEdge], [true])), body.Add($"IFCFACEBOUND(#{Loop([topEdge], [false])},.T.)")], surface);
        return body.Add($"IFCCLOSEDSHELL((#{bottom},#{top},#{side}))");
    }

    [Fact]
    public void Open_TessellatesACylinderOnItsSurfaceAndItsCircularEdges()
    {
        const double radius = 2, height = 5;
        var body = new StepBody();
        var model = Open("IFCADVANCEDBREP", body, CylinderShell(body, withSeam: true, radius, height));
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        AssertClosed(mesh);
        Assert.Empty(model.GeometryImportWarnings);
        AssertBox(mesh, new(-radius, -radius, 0), new(radius, radius, height), 1e-9);

        // The bounds hold all vertices: 24 per circle. The side joins neighbouring ones, so the mesh is exactly the
        // 24-sided prism, which a flat fan across the circle (the ear-clipped triangulation) would not give.
        double prism = 0.5 * 24 * radius * radius * Math.Sin(2 * Math.PI / 24) * height;
        Assert.Equal(48, mesh.Vertices.Count);
        Assert.Equal(48 + 2 * 22, mesh.TriangleCount);
        Assert.Equal(prism, SignedVolume(mesh), 9);
        Assert.True(prism < Math.PI * radius * radius * height);
        // Every triangle of the side surface keeps its vertices within one angular step, so none cuts across the cylinder.
        var sideTriangles = Triangles(mesh).Where(t => !t.All(v => v.Z == 0) && !t.All(v => v.Z == height)).ToArray();
        Assert.Equal(48, sideTriangles.Length);
        Assert.All(sideTriangles, t => Assert.True(MaxAngleBetween(t) <= 2 * Math.PI / 24 + 1e-6));
    }

    [Fact]
    public void Open_TessellatesACylinderCutObliquelyAlongAnEllipse()
    {
        const double radius = 2, height = 5, tilt = 0.5;
        var body = new StepBody();
        var model = Open("IFCADVANCEDBREP", body, CylinderShell(body, withSeam: true, radius, height, tilt));
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        AssertClosed(mesh);
        Assert.Empty(model.GeometryImportWarnings);
        // The top plane passes through the axis at the full height, so the oblique prism of the 24-gon holds
        // the polygon's area times that height.
        double polygon = 0.5 * 24 * radius * radius * Math.Sin(2 * Math.PI / 24);
        Assert.Equal(48, mesh.Vertices.Count);
        Assert.Equal(polygon * height, SignedVolume(mesh), 9);
        AssertBox(mesh, new(-radius, -radius, 0), new(radius, radius, height + radius * tilt), 1e-9);
        // The top vertices lie in the cutting plane.
        Assert.All(mesh.Vertices.Where(v => v.Z > 0), v => Assert.Equal(height + tilt * v.X, v.Z, 9));
    }

    [Fact]
    public void Open_OmitsACylinderBandWithoutASeamEdgeAndReportsIt()
    {
        var body = new StepBody();
        var model = Open("IFCADVANCEDBREP", body, CylinderShell(body, withSeam: false));
        var mesh = Mesh(model);

        // Only the two discs are left: 2 x 22 triangles.
        Assert.NotNull(mesh);
        Assert.Equal(44, mesh.TriangleCount);
        Assert.Contains("1 of 3 faces could not be read", Assert.Single(model.GeometryImportWarnings));
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    public void Open_AdvancedBrepWithOmissions_PrefersOnlyACompleteFallback(bool mapped, bool missingVoid, bool completeFallback)
    {
        var body = new StepBody();
        int? side = missingVoid ? null : RationalCylinderSurface(body);
        int shell = CylinderShell(body, withSeam: missingVoid, sideSurface: side);
        int brep = body.Add(missingVoid ? $"IFCADVANCEDBREPWITHVOIDS(#{shell},(#9999))" : $"IFCADVANCEDBREP(#{shell})");
        int item = brep;
        if (mapped)
        {
            int source = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','AdvancedBrep',(#{brep}))");
            int map = body.Add($"IFCREPRESENTATIONMAP(#6,#{source})");
            int target = body.Add("IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#5,$,$)");
            item = body.Add($"IFCMAPPEDITEM(#{map},#{target})");
            // Read the same mapping from a second product so the cached source must remain incomplete.
            body.Add("IFCBUILDINGELEMENTPROXY('2YvctVUKr0kugbFTf53O9L',$,'Second item',$,$,#8,#10,$,$)");
        }
        int tessellation = TessellatedCylinder(body);
        int fallback = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','Tessellation',(#{tessellation}{(completeFallback ? "" : ",#9998")}))");

        var model = OpenWithFallback("IFC4", body, mapped ? "MappedRepresentation" : "AdvancedBrep", fallback, item);
        Assert.Equal(mapped ? 2 : 1, model.AllElements.Count());
        Assert.All(model.AllElements, element =>
        {
            var mesh = element.Mesh;
            Assert.NotNull(mesh);
            Assert.Equal(completeFallback ? 60 : 44, mesh.TriangleCount);
            if (completeFallback) AssertClosed(mesh);
        });
        Assert.Contains(missingVoid ? "1 void shell" : "1 of 3 faces", Assert.Single(model.GeometryImportWarnings));
    }

    [Theory]
    [InlineData(16, 60)]
    [InlineData(32_769, 44)]
    public void Open_AdvancedBrepWithOmissions_DoesNotYieldToPolygonalFallbackWithDroppedCaps(int sides, int expectedTriangles)
    {
        var body = new StepBody();
        int shell = CylinderShell(body, withSeam: true, sideSurface: RationalCylinderSurface(body));
        int brep = body.Add($"IFCADVANCEDBREP(#{shell})");
        var faces = new List<int>(sides + 2);
        for (int i = 1; i <= sides; i++)
        {
            int next = i % sides + 1;
            faces.Add(body.Add($"IFCINDEXEDPOLYGONALFACE(({i},{next},{next + sides},{i + sides}))"));
        }
        faces.Add(body.Add($"IFCINDEXEDPOLYGONALFACE(({string.Join(",", Enumerable.Range(1, sides).Reverse())}))"));
        faces.Add(body.Add($"IFCINDEXEDPOLYGONALFACE(({string.Join(",", Enumerable.Range(1 + sides, sides))}))"));
        int coordinates = CylinderCoordinates(body, sides);
        int tessellation = body.Add($"IFCPOLYGONALFACESET(#{coordinates},.T.,({string.Join(",", faces.Select(id => $"#{id}"))}),$)");
        int fallback = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','Tessellation',(#{tessellation}))");

        var model = OpenWithFallback("IFC4", body, "AdvancedBrep", fallback, brep);
        var mesh = Assert.IsType<IfcMesh>(Mesh(model));
        Assert.Equal(expectedTriangles, mesh.TriangleCount);
        if (sides == 16)
        {
            AssertClosed(mesh);
            Assert.Equal(60, Assert.IsType<IfcMesh>(Mesh(Reopen(model))).TriangleCount);
            Assert.Single(model.GeometryImportWarnings);
        }
        else
        {
            Assert.All(Triangles(mesh), triangle => Assert.All(triangle, vertex => Assert.Equal(triangle[0].Z, vertex.Z)));
            Assert.Contains(model.GeometryImportWarnings, warning => warning.Contains($"IFCPOLYGONALFACESET #{tessellation}")
                && warning.Contains("2 of 32771 faces"));
        }
    }

    [Fact]
    public void Open_AdvancedBrepWithOmissions_DoesNotYieldToTriangulatedFallbackWithDroppedTriangle()
    {
        var body = new StepBody();
        int shell = CylinderShell(body, withSeam: true, sideSurface: RationalCylinderSurface(body));
        int brep = body.Add($"IFCADVANCEDBREP(#{shell})");
        int tessellation = TessellatedCylinder(body, brokenTriangle: true);
        int fallback = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','Tessellation',(#{tessellation}))");
        var model = OpenWithFallback("IFC4", body, "AdvancedBrep", fallback, brep);
        Assert.Equal(44, Assert.IsType<IfcMesh>(Mesh(model)).TriangleCount);
        Assert.Contains(model.GeometryImportWarnings, warning => warning.Contains($"IFCTRIANGULATEDFACESET #{tessellation}")
            && warning.Contains("1 of 60 faces"));
    }

    [Theory]
    [InlineData(16, false, 60)]
    [InlineData(32_769, false, 44)]
    [InlineData(16, true, 44)]
    public void Open_AdvancedBrepWithOmissions_PrefersOnlyACompleteFacetedFallback(int sides, bool missingVoid, int expectedTriangles)
    {
        var body = new StepBody();
        int primaryShell = CylinderShell(body, withSeam: true, sideSurface: RationalCylinderSurface(body));
        int primary = body.Add($"IFCADVANCEDBREP(#{primaryShell})");
        var bottom = new int[sides];
        var top = new int[sides];
        for (int i = 0; i < sides; i++)
        {
            double angle = i * Math.Tau / sides;
            double x = 2 * Math.Cos(angle), y = 2 * Math.Sin(angle);
            bottom[i] = body.Point(x, y, 0);
            top[i] = body.Point(x, y, 5);
        }

        var faces = new List<int>(sides + 2);
        for (int i = 0; i < sides; i++)
        {
            int next = (i + 1) % sides;
            faces.Add(Face([bottom[i], bottom[next], top[next], top[i]]));
        }
        faces.Add(Face(bottom.Reverse()));
        faces.Add(Face(top));
        int shell = body.Add($"IFCCLOSEDSHELL(({References(faces)}))");
        int brep = body.Add(missingVoid ? $"IFCFACETEDBREPWITHVOIDS(#{shell},(#9999))" : $"IFCFACETEDBREP(#{shell})");
        int fallback = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','Brep',(#{brep}))");

        var model = OpenWithFallback("IFC4", body, "AdvancedBrep", fallback, primary);
        var mesh = Assert.IsType<IfcMesh>(Mesh(model));
        Assert.Equal(expectedTriangles, mesh.TriangleCount);
        if (expectedTriangles == 60)
        {
            AssertClosed(mesh);
            var reopened = Assert.IsType<IfcMesh>(Mesh(Reopen(model)));
            AssertClosed(reopened);
            Assert.Equal(SignedVolume(mesh), SignedVolume(reopened), 8);
            Assert.Single(model.GeometryImportWarnings);
        }
        else
        {
            Assert.All(Triangles(mesh), triangle => Assert.All(triangle, vertex => Assert.Equal(triangle[0].Z, vertex.Z)));
            Assert.Contains(model.GeometryImportWarnings, warning => warning.Contains($" #{brep}:")
                && warning.Contains(missingVoid ? "1 void shell" : "2 of 32771 faces"));
        }

        int Face(IEnumerable<int> points)
        {
            int loop = body.Add($"IFCPOLYLOOP(({References(points)}))");
            int bound = body.Add($"IFCFACEOUTERBOUND(#{loop},.T.)");
            return body.Add($"IFCFACE((#{bound}))");
        }

        static string References(IEnumerable<int> ids) => string.Join(",", ids.Select(id => $"#{id}"));
    }

    private static IfcModel Reopen(IfcModel model)
    {
        using var text = new StringWriter();
        model.Save(text);
        return IfcModel.Open(new StringReader(text.ToString()));
    }

    private static int RationalCylinderSurface(StepBody body)
    {
        // Four rational quadratic quarter circles, each duplicated at the opposite end of the cylinder.
        (int X, int Y)[] controls = [(2, 0), (2, 2), (0, 2), (-2, 2), (-2, 0), (-2, -2), (0, -2), (2, -2), (2, 0)];
        string points = string.Join(",", controls.Select(p => $"(#{body.Point(p.X, p.Y, 0)},#{body.Point(p.X, p.Y, 5)})"));
        string diagonalWeight = StepBody.Real(Math.Sqrt(0.5));
        string weights = string.Join(",", Enumerable.Range(0, controls.Length).Select(i => i % 2 == 0 ? "(1.,1.)" : $"({diagonalWeight},{diagonalWeight})"));
        return body.Add($"IFCRATIONALBSPLINESURFACEWITHKNOTS(2,1,({points}),.UNSPECIFIED.,.T.,.F.,.F.,(3,2,2,2,3),(2,2),(0.,1.,2.,3.,4.),(0.,1.),.UNSPECIFIED.,({weights}))");
    }

    private static int CylinderCoordinates(StepBody body, int sides)
    {
        string points = string.Join(",", Enumerable.Range(0, 2 * sides).Select(i =>
        {
            double angle = (i % sides) * Math.Tau / sides;
            return $"({StepBody.Real(2 * Math.Cos(angle))},{StepBody.Real(2 * Math.Sin(angle))},{(i < sides ? "0." : "5.")})";
        }));
        return body.Add($"IFCCARTESIANPOINTLIST3D(({points}))");
    }

    private static int TessellatedCylinder(StepBody body, bool brokenTriangle = false)
    {
        const int sides = 16;
        var triangles = new List<string>();
        for (int i = 1; i <= sides; i++)
        {
            int next = i % sides + 1;
            triangles.Add($"({i},{next},{next + sides})");
            triangles.Add($"({i},{next + sides},{i + sides})");
            if (i is 1 or sides) continue;
            triangles.Add($"(1,{next},{i})");
            triangles.Add($"({1 + sides},{i + sides},{next + sides})");
        }
        if (brokenTriangle) triangles[^1] = "(17,32,33)";
        int coordinates = CylinderCoordinates(body, sides);
        return body.Add($"IFCTRIANGULATEDFACESET(#{coordinates},$,.T.,({string.Join(",", triangles)}),$)");
    }

    [Fact]
    public void Open_TessellatesAConeFrustumBetweenItsTwoCircles()
    {
        const double bottomRadius = 3, topRadius = 1, height = 4;
        var body = new StepBody();
        int bottomPoint = body.Add($"IFCVERTEXPOINT(#{body.Point(bottomRadius, 0, 0)})");
        int topPoint = body.Add($"IFCVERTEXPOINT(#{body.Point(topRadius, 0, height)})");
        int bottomCircle = body.Add($"IFCCIRCLE(#{body.Axis(new(0, 0, 0), IfcVector3.UnitZ)},{StepBody.Real(bottomRadius)})");
        int topCircle = body.Add($"IFCCIRCLE(#{body.Axis(new(0, 0, height), IfcVector3.UnitZ)},{StepBody.Real(topRadius)})");
        int generatrix = body.Add($"IFCLINE(#{body.Point(bottomRadius, 0, 0)},#{body.Add($"IFCVECTOR(#{body.Direction(topRadius - bottomRadius, 0, height)},1.)")})");
        int bottomEdge = body.Add($"IFCEDGECURVE(#{bottomPoint},#{bottomPoint},#{bottomCircle},.T.)");
        int topEdge = body.Add($"IFCEDGECURVE(#{topPoint},#{topPoint},#{topCircle},.T.)");
        int seam = body.Add($"IFCEDGECURVE(#{bottomPoint},#{topPoint},#{generatrix},.T.)");

        int Face(int[] edges, bool[] forward, int surface)
        {
            var oriented = edges.Select((e, i) => "#" + body.Add($"IFCORIENTEDEDGE(*,*,#{e},{(forward[i] ? ".T." : ".F.")})"));
            int loop = body.Add($"IFCEDGELOOP(({string.Join(",", oriented)}))");
            return body.Add($"IFCADVANCEDFACE((#{body.Add($"IFCFACEOUTERBOUND(#{loop},.T.)")}),#{surface},.T.)");
        }

        // The cone is measured from its top circle, along an axis pointing down, with a radius that grows by 0.5 per unit.
        double semiAngle = Math.Atan((bottomRadius - topRadius) / height);
        int cone = body.Add($"IFCCONICALSURFACE(#{body.Axis(new(0, 0, height), -IfcVector3.UnitZ)},{StepBody.Real(topRadius)},{StepBody.Real(semiAngle)})");
        int bottom = Face([bottomEdge], [true], body.Add($"IFCPLANE(#{body.Axis(new(0, 0, 0), -IfcVector3.UnitZ)})"));
        int top = Face([topEdge], [true], body.Add($"IFCPLANE(#{body.Axis(new(0, 0, height), IfcVector3.UnitZ)})"));
        int side = Face([bottomEdge, seam, topEdge, seam], [true, true, false, false], cone);
        var model = Open("IFCADVANCEDBREP", body, body.Add($"IFCCLOSEDSHELL((#{bottom},#{top},#{side}))"));
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        AssertClosed(mesh);
        Assert.Empty(model.GeometryImportWarnings);
        // Both circles are 24-gons, so the meshed frustum is the prismoid of those polygons: h/3 (A0 + A1 + sqrt(A0 A1)).
        double bottomArea = 0.5 * 24 * bottomRadius * bottomRadius * Math.Sin(2 * Math.PI / 24);
        double topArea = 0.5 * 24 * topRadius * topRadius * Math.Sin(2 * Math.PI / 24);
        Assert.Equal(48, mesh.Vertices.Count);
        Assert.Equal(48 + 2 * 22, mesh.TriangleCount);
        Assert.Equal(height / 3 * (bottomArea + topArea + Math.Sqrt(bottomArea * topArea)), SignedVolume(mesh), 9);
        // Radius falls linearly with height on the side surface.
        Assert.All(mesh.Vertices, v => Assert.Equal(bottomRadius - 0.5 * v.Z, Math.Sqrt(v.X * v.X + v.Y * v.Y), 9));
    }

    [Fact]
    public void Open_ApproximatesAFaceOnAnUnsupportedSurfaceByItsBoundsAndReportsIt()
    {
        var body = new StepBody();
        // The lid lies on a spherical surface; its bounds are still the flat top of the box.
        int axis = body.Axis(new(0, 0, 0), IfcVector3.UnitZ);
        var model = Open("IFCADVANCEDBREP", body, Shell(body, new(1, 2, 3), new(5, 5, 5),
            new BoxOptions(SurfaceOverride: $"IFCSPHERICALSURFACE(#{axis},1.)")));
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        Assert.Equal(24.0, Volume(mesh), 9);
        AssertClosed(mesh);
        string warning = Assert.Single(model.GeometryImportWarnings);
        Assert.Contains("IFCADVANCEDBREP", warning);
        Assert.Contains("partially supported", warning);
        Assert.Contains("1 of 6 faces on IFCSPHERICALSURFACE", warning);
    }

    [Fact]
    public void Open_ReplacesAnUnsupportedEdgeCurveByAChordAndReportsIt()
    {
        var model = Box(new BoxOptions(CurvedEdge: true));
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        Assert.Equal(24.0, Volume(mesh), 9);
        AssertClosed(mesh);
        string warning = Assert.Single(model.GeometryImportWarnings);
        Assert.Contains("straight chords replace 1 edge on IFCBSPLINECURVEWITHKNOTS", warning);
    }

    [Fact]
    public void Open_LeavesOutAFaceWithAnUnreadableBoundAndReportsIt()
    {
        var model = Box(new BoxOptions(BreakFace: true));
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        Assert.Equal(10, mesh.TriangleCount);
        string warning = Assert.Single(model.GeometryImportWarnings);
        Assert.Contains("1 of 6 faces could not be read", warning);
    }

    [Fact]
    public void Open_ReturnsNoMeshAndDoesNotThrowWhenNoFaceCanBeRead()
    {
        var body = new StepBody();
        int face = body.Add("IFCADVANCEDFACE((#9999),#9998,.T.)");
        int shell = body.Add($"IFCCLOSEDSHELL((#{face},#9997))");
        var model = Open("IFCADVANCEDBREP", body, shell);

        Assert.Null(Mesh(model));
        string warning = Assert.Single(model.GeometryImportWarnings);
        Assert.Contains("no face of the outer shell", warning);
        Assert.Contains(model.RepresentationImportWarnings, w => w.ItemType == "IFCADVANCEDBREP");
    }

    [Fact]
    public void Open_ReturnsNoMeshWhenTheOuterShellIsMissing()
    {
        var body = new StepBody();
        var model = GeometryItemFile.Open("IFC4", body, "AdvancedBrep", body.Add("IFCADVANCEDBREP($)"));

        Assert.Null(Mesh(model));
        Assert.Contains("outer shell is missing", Assert.Single(model.GeometryImportWarnings));
    }

    private static IEnumerable<IfcVector3[]> Triangles(IfcMesh mesh)
    {
        for (int i = 0; i + 2 < mesh.Indices.Count; i += 3)
            yield return [mesh.Vertices[mesh.Indices[i]], mesh.Vertices[mesh.Indices[i + 1]], mesh.Vertices[mesh.Indices[i + 2]]];
    }

    private static double MaxAngleBetween(IfcVector3[] triangle)
    {
        double max = 0;
        for (int i = 0; i < 3; i++)
        {
            var a = triangle[i];
            var b = triangle[(i + 1) % 3];
            double cos = (a.X * b.X + a.Y * b.Y) / Math.Max(Math.Sqrt((a.X * a.X + a.Y * a.Y) * (b.X * b.X + b.Y * b.Y)), 1e-300);
            max = Math.Max(max, Math.Acos(Math.Clamp(cos, -1, 1)));
        }
        return max;
    }
}
