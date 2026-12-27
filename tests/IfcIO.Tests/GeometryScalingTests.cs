using IfcIO.Geometry;
using Xunit;

namespace IfcIO.Tests;

public class GeometryScalingTests
{
    private static readonly IfcVector3 At = new(0.3, -0.2, 0);

    // One profile of every type, off-centre and turned where the type can be, with fillets and edge radii set
    private static IEnumerable<IfcProfileDef> Profiles() =>
    [
        new IfcRectangleProfileDef(0.4, 0.3, At, "R"),
        new IfcRoundedRectangleProfileDef { XDim = 0.4, YDim = 0.3, RoundingRadius = 0.05, Position = At, RotationRadians = 0.3 },
        new IfcCircleProfileDef(0.25, At),
        new IfcCircleHollowProfileDef { Radius = 0.25, WallThickness = 0.02, Position = At, RotationRadians = 0.3 },
        new IfcEllipseProfileDef { SemiAxis1 = 0.3, SemiAxis2 = 0.2, Position = At, RotationRadians = 0.3 },
        new IfcTrapeziumProfileDef { BottomXDim = 0.4, TopXDim = 0.2, YDim = 0.3, TopXOffset = 0.05, Position = At, RotationRadians = 0.3 },
        new IfcArbitraryClosedProfileDef([new(0, 0, 0), new(0.5, 0, 0), new(0.5, 0.2, 0), new(0.1, 0.4, 0)]),
        new IfcArbitraryProfileDefWithVoids([new(0, 0, 0), new(1, 0, 0), new(1, 1, 0), new(0, 1, 0)],
            [[new(0.2, 0.2, 0), new(0.4, 0.2, 0), new(0.4, 0.4, 0), new(0.2, 0.4, 0)]]),
        new IfcCenterLineProfileDef([new(0, 0, 0), new(0.5, 0, 0), new(0.5, 0.4, 0)], 0.02),
        new IfcIShapeProfileDef(0.2, 0.4, 0.01, 0.015, 0.012, At),
        new IfcAsymmetricIShapeProfileDef
        {
            BottomFlangeWidth = 0.3, TopFlangeWidth = 0.2, OverallDepth = 0.5, WebThickness = 0.012,
            BottomFlangeThickness = 0.02, TopFlangeThickness = 0.015, BottomFlangeFilletRadius = 0.015,
            TopFlangeFilletRadius = 0.01, CentreOfGravityInY = 0.21, Position = At, RotationRadians = 0.3,
        },
        new IfcLShapeProfileDef { Depth = 0.2, Width = 0.15, Thickness = 0.012, FilletRadius = 0.01, Position = At },
        new IfcUShapeProfileDef { Depth = 0.3, FlangeWidth = 0.1, WebThickness = 0.008, FlangeThickness = 0.012, FilletRadius = 0.01, Position = At, RotationRadians = 0.3 },
        new IfcCShapeProfileDef(0.2, 0.08, 0.003, 0.02, At, rotationRadians: 0.3) { InternalFilletRadius = 0.004, CentreOfGravityInX = 0.03 },
        new IfcZShapeProfileDef(0.2, 0.08, 0.006, 0.01, At, rotationRadians: 0.3) { FilletRadius = 0.008 },
        new IfcTShapeProfileDef(0.3, 0.2, 0.01, 0.015, At, rotationRadians: 0.3) { FilletRadius = 0.01, CentreOfGravityInY = 0.08 },
        new IfcRectangleHollowProfileDef(0.3, 0.2, 0.01, At, rotationRadians: 0.3) { InnerFilletRadius = 0.01, OuterFilletRadius = 0.02 },
    ];

    [Fact]
    public void Profiles_CoverEveryProfileType()
    {
        var types = typeof(IfcProfileDef).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(IfcProfileDef)) && !t.IsAbstract).ToHashSet();
        Assert.Equal(types, Profiles().Select(p => p.GetType()).ToHashSet());
    }

    // Metres to millimetres and to feet, and millimetres to metres
    public static TheoryData<double> Factors => [1000, 1 / 0.3048, 0.001];

    // The sample profiles are sized in metres; scaling to metres starts from their millimetre version
    private static IfcProfileDef Source(IfcProfileDef profile, double factor) =>
        factor < 1 ? IfcGeometryScaling.Scale(profile, 1 / factor)! : profile;

    [Theory]
    [MemberData(nameof(Factors))]
    public void Scale_ExtrusionGivesTheSameShapeScaled(double factor)
    {
        foreach (var sample in Profiles())
        {
            var profile = Source(sample, factor);
            profile.ProfileName = "Named";
            double size = factor < 1 ? 1 / factor : 1;
            var solid = new IfcExtrudedAreaSolid(profile, 2.5 * size, new IfcVector3(1, 2, 3) * size, new IfcVector3(0.1, -0.2, 1));
            var scaled = IfcGeometryScaling.Scale(solid, factor);
            Assert.NotNull(scaled);
            Assert.NotSame(profile, scaled.Profile);
            Assert.Equal(profile.GetType(), scaled.Profile.GetType());
            Assert.Equal(("Named", profile.ProfileType), (scaled.Profile.ProfileName, scaled.Profile.ProfileType));
            AssertScaled(solid.ToMesh(32), scaled.ToMesh(32), factor, profile.GetType().Name);
        }
    }

    [Theory]
    [MemberData(nameof(Factors))]
    public void Scale_RevolutionGivesTheSameShapeScaled(double factor)
    {
        foreach (var sample in Profiles().Where(p => p is not (IfcCircleHollowProfileDef or IfcArbitraryProfileDefWithVoids or IfcRectangleHollowProfileDef)))
        {
            var profile = Source(sample, factor);
            double size = factor < 1 ? 1 / factor : 1;
            // Clear of the axis, so that every profile revolves into a solid
            var axis = new IfcAxis1Placement(new IfcVector3(-1, 0, 0) * size, new IfcVector3(0, 1, 0));
            var solid = new IfcRevolvedAreaSolid(profile, 1.2, new IfcVector3(1, 2, 3) * size, axis);
            var scaled = IfcGeometryScaling.Scale(solid, factor);
            Assert.NotNull(scaled);
            Assert.Equal(solid.Angle, scaled.Angle);
            Assert.Equal(axis.Axis, scaled.Axis.Axis);
            AssertScaled(solid.ToMesh(32, 16), scaled.ToMesh(32, 16), factor, profile.GetType().Name);
        }
    }

    [Fact]
    public void Scale_LeavesTheSourceUnchanged()
    {
        var profile = new IfcIShapeProfileDef(0.2, 0.4, 0.01, 0.015, 0.012, At);
        var solid = new IfcExtrudedAreaSolid(profile, 2.5, new IfcVector3(1, 2, 3));
        IfcGeometryScaling.Scale(solid, 1000);
        Assert.Equal((0.2, 0.4, 0.012, At), (profile.OverallWidth, profile.OverallDepth, profile.FilletRadius!.Value, profile.Position));
        Assert.Equal((2.5, new IfcVector3(1, 2, 3)), (solid.Depth, solid.Position));
    }

    // Edge radii and slopes give no geometry yet, so check them directly: radii are lengths, slopes are angles
    [Fact]
    public void Scale_AsymmetricIShapeScalesEdgeRadiiAndKeepsSlopes()
    {
        var profile = new IfcAsymmetricIShapeProfileDef
        {
            BottomFlangeWidth = 0.3, TopFlangeWidth = 0.2, OverallDepth = 0.5, WebThickness = 0.012,
            BottomFlangeThickness = 0.02, TopFlangeThickness = 0.015,
            BottomFlangeEdgeRadius = 0.004, TopFlangeEdgeRadius = 0.003, BottomFlangeSlope = 0.05, TopFlangeSlope = 0.04,
        };
        var scaled = Assert.IsType<IfcAsymmetricIShapeProfileDef>(IfcGeometryScaling.Scale(profile, 1000));
        Assert.Equal(4, scaled.BottomFlangeEdgeRadius!.Value, 9);
        Assert.Equal(3, scaled.TopFlangeEdgeRadius!.Value, 9);
        Assert.Equal((0.05, 0.04), (scaled.BottomFlangeSlope!.Value, scaled.TopFlangeSlope!.Value));
    }

    private static void AssertScaled(IfcMesh source, IfcMesh scaled, double factor, string what)
    {
        Assert.True(source.Indices.Count > 0, what);
        Assert.True(source.Indices.SequenceEqual(scaled.Indices), what + " triangles differ");
        Assert.Equal(source.Vertices.Count, scaled.Vertices.Count);
        for (int i = 0; i < source.Vertices.Count; i++)
        {
            var expected = source.Vertices[i] * factor;
            double tolerance = 1e-9 * Math.Max(1, expected.Length);
            Assert.True((scaled.Vertices[i] - expected).Length <= tolerance,
                $"{what}: vertex {i} is {scaled.Vertices[i]}, expected {expected}");
        }
    }
    private static IfcExtrudedAreaSolid Box(double x, double y, double z, IfcVector3 centre) =>
        new(new IfcRectangleProfileDef(x, y), z, centre);

    // Boolean trees as IFC files have them: a wall with an opening whose faces lie on the wall's faces, a column clipped
    // by a slanted plane through two of its edges, a revolution joined to an extrusion, nested cuts and a mesh operand
    public static TheoryData<string, double> BooleanTrees()
    {
        var data = new TheoryData<string, double>();
        foreach (string tree in new[] { "opening", "clip", "union", "nested", "mesh", "intersection" })
            foreach (double factor in new[] { 1000, 0.001, 0.3048, 1 / 0.3048 })
                data.Add(tree, factor);
        return data;
    }

    private static IfcBooleanResult Tree(string name)
    {
        var wall = Box(4, 0.2, 3, new IfcVector3(2, 0.1, 0));
        var opening = Box(0.9, 0.2, 2.1, new IfcVector3(1.5, 0.1, 0));
        var column = Box(0.4, 0.4, 3, IfcVector3.Zero);
        var slant = new IfcHalfSpaceSolid(new IfcPlane(new IfcVector3(0.2, 0.2, 2.5), new IfcVector3(0.3, 0, 1)));
        var revolved = new IfcRevolvedAreaSolid(new IfcRectangleProfileDef(0.5, 1, new IfcVector3(1, 0, 0)), Math.PI,
            IfcVector3.Zero, new IfcAxis1Placement(IfcVector3.Zero, IfcVector3.UnitY));
        return name switch
        {
            "opening" => new IfcBooleanResult { Operator = IfcBooleanOperator.Difference, FirstSolid = wall, SecondSolid = opening },
            "clip" => new IfcBooleanResult(column, slant),
            "union" => new IfcBooleanResult { Operator = IfcBooleanOperator.Union, FirstRevolved = revolved, SecondSolid = Box(0.3, 0.3, 2, new IfcVector3(1, 0, -1)) },
            "nested" => new IfcBooleanResult
            {
                Operator = IfcBooleanOperator.Difference,
                FirstBoolean = new IfcBooleanResult { Operator = IfcBooleanOperator.Difference, FirstSolid = wall, SecondSolid = opening },
                SecondHalfSpace = new IfcHalfSpaceSolid(new IfcPlane(new IfcVector3(0, 0, 2.7), new IfcVector3(0.1, 0, 1))),
            },
            "mesh" => new IfcBooleanResult { Operator = IfcBooleanOperator.Difference, FirstMesh = wall.ToMesh(), SecondSolid = opening },
            _ => new IfcBooleanResult { Operator = IfcBooleanOperator.Intersection, FirstSolid = column, SecondSolid = Box(1, 0.2, 1, new IfcVector3(0.2, 0.1, 1)) },
        };
    }

    // The scaled tree evaluates to the source's result scaled: the same volume and bounds, a closed mesh
    [Theory]
    [MemberData(nameof(BooleanTrees))]
    public void BooleanResult_ScalesEveryOperand(string tree, double factor)
    {
        var source = Tree(tree).ToMesh();
        var scaled = IfcGeometryScaling.Scale(Tree(tree), factor)!.ToMesh();

        double volume = IfcQuantityCalculator.ComputeMeshVolume(source);
        Assert.True(volume > 0, tree);
        // The operations are evaluated, not left as their first operand
        if (tree == "opening") Assert.Equal(4 * 0.2 * 3 - 0.9 * 0.2 * 2.1, volume, 9);
        if (tree == "intersection") Assert.Equal(0.4 * 0.2 * 1, volume, 9);
        Assert.Equal(1, IfcQuantityCalculator.ComputeMeshVolume(scaled) / (volume * factor * factor * factor), 9);
        var (sourceBox, scaledBox) = (IfcBoundingBox.FromPoints(source.Vertices), IfcBoundingBox.FromPoints(scaled.Vertices));
        Assert.True((scaledBox.Min - sourceBox.Min * factor).Length < 1e-9 * factor && (scaledBox.Max - sourceBox.Max * factor).Length < 1e-9 * factor,
            $"{tree}: {scaledBox} is not {sourceBox} scaled by {factor}");
        Assert.True(IsClosed(scaled), tree);
    }

    private static bool IsClosed(IfcMesh mesh)
    {
        // Every edge is shared by two triangles that run it in opposite directions; vertices are matched by position
        var positions = new Dictionary<IfcVector3, int>();
        int Key(int index) => positions.TryGetValue(mesh.Vertices[index], out int key) ? key : positions[mesh.Vertices[index]] = positions.Count;
        var edges = new Dictionary<(int, int), int>();
        for (int i = 0; i + 2 < mesh.Indices.Count; i += 3)
        {
            int a = Key(mesh.Indices[i]), b = Key(mesh.Indices[i + 1]), c = Key(mesh.Indices[i + 2]);
            foreach (var edge in new[] { (a, b), (b, c), (c, a) })
                edges[edge] = edges.GetValueOrDefault(edge) + 1;
        }
        return edges.All(e => edges.GetValueOrDefault((e.Key.Item2, e.Key.Item1)) == e.Value);
    }

    [Fact]
    public void BooleanResult_ScalesHalfSpaceBoundsAndFlags()
    {
        var tree = new IfcBooleanResult(Box(1, 1, 1, IfcVector3.Zero),
            new IfcHalfSpaceSolid(new IfcPlane(new IfcVector3(1, 2, 3), IfcVector3.UnitZ), agreementFlag: false))
        {
            SourceId = 7,
            FirstBounds = new IfcBoundingBox(new IfcVector3(-1, -1, 0), new IfcVector3(1, 1, 2)),
        };

        var scaled = IfcGeometryScaling.Scale(tree, 1000)!;
        Assert.Equal(new IfcVector3(1000, 2000, 3000), scaled.SecondHalfSpace!.BaseSurface.Location);
        Assert.Equal(IfcVector3.UnitZ, scaled.SecondHalfSpace.BaseSurface.Normal);
        Assert.False(scaled.SecondHalfSpace.AgreementFlag);
        Assert.Equal(new IfcBoundingBox(new IfcVector3(-1000, -1000, 0), new IfcVector3(1000, 1000, 2000)), scaled.FirstBounds);
        Assert.True(scaled.SecondBounds.IsEmpty);
        Assert.Equal(7, scaled.SourceId);
        Assert.Equal(1000, scaled.FirstSolid!.Depth);
        // The source is unchanged
        Assert.Equal(new IfcVector3(1, 2, 3), tree.SecondHalfSpace!.BaseSurface.Location);
    }
}
