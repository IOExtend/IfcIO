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
}
