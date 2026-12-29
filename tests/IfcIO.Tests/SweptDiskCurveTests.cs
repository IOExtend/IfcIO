using IfcIO.Geometry;
using Xunit;

namespace IfcIO.Tests;

public partial class SweptDiskImportTests
{
    private const double Radius = 2;
    private static readonly IfcVector3 Placement = new(100, 200, 300);

    // A quarter turn of a radius 10 circle in the XY plane, counter-clockwise from (10,0,0) to (0,10,0).
    private const string XyCircle = "#40=IFCCIRCLE(#16,10.);";
    private const string QuarterByAngle = "IFCTRIMMEDCURVE(#40,(IFCPARAMETERVALUE(0.)),(IFCPARAMETERVALUE(90.)),.T.,.PARAMETER.)";

    // A circle of radius 10 in the XZ plane (local Y points along +Z), plus the connected lines of a composite path.
    private const string XzCircle = """
        #41=IFCDIRECTION((0.,-1.,0.));
        #42=IFCDIRECTION((1.,0.,0.));
        #43=IFCAXIS2PLACEMENT3D(#15,#41,#42);
        #44=IFCCIRCLE(#43,10.);
        #45=IFCCARTESIANPOINT((10.,0.,-20.));
        #46=IFCCARTESIANPOINT((10.,0.,0.));
        #47=IFCCARTESIANPOINT((0.,0.,10.));
        #48=IFCCARTESIANPOINT((-15.,0.,10.));
        #49=IFCPOLYLINE((#45,#46));
        #60=IFCTRIMMEDCURVE(#44,(IFCPARAMETERVALUE(0.)),(IFCPARAMETERVALUE(90.)),.T.,.PARAMETER.);
        #61=IFCDIRECTION((-1.,0.,0.));
        #62=IFCVECTOR(#61,1.);
        #63=IFCLINE(#47,#62);
        #64=IFCTRIMMEDCURVE(#63,(IFCPARAMETERVALUE(0.)),(IFCPARAMETERVALUE(15.)),.T.,.PARAMETER.);
        #65=IFCPOLYLINE((#48,#47));
        """;

    private static double PolygonArea(double radius) => 8 * radius * radius * Math.Sin(Math.PI / 8); // 16-sided section.

    private static double Volume(IfcMesh mesh)
    {
        double volume = 0;
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]];
            var b = mesh.Vertices[mesh.Indices[i + 1]];
            var c = mesh.Vertices[mesh.Indices[i + 2]];
            volume += IfcVector3.Dot(a, IfcVector3.Cross(b, c)) / 6;
        }
        return volume;
    }

    private static void AssertNear(IfcVector3 expected, IfcVector3 actual, double tolerance = 1e-9) =>
        Assert.True((expected - actual).Length <= tolerance, $"Expected {expected}, got {actual}");

    // The section vertices (everything but the two cap centres of a solid tube).
    private static IEnumerable<IfcVector3> Section(IfcMesh mesh, bool solid) => solid ? mesh.Vertices.Take(mesh.Vertices.Count - 2) : mesh.Vertices;

    private static IfcMesh Required(IfcModel model) => Mesh(model) ?? throw new Xunit.Sdk.XunitException("No mesh was imported.");

    [Fact]
    public void Open_StraightTube_HasTheDirectrixLengthAndTheDiskRadius()
    {
        var mesh = Required(Open("IFC4", "IFCPOLYLINE((#21,#22))", """
            #21=IFCCARTESIANPOINT((0.,0.,0.));
            #22=IFCCARTESIANPOINT((0.,0.,50.));
            """, "$,$"));

        AssertBox(mesh, new(98, 198, 300), new(102, 202, 350));
        AssertClosed(mesh);
        // Two rings of the 16-sided section and the centres of the two caps.
        Assert.Equal(34, mesh.Vertices.Count);
        Assert.All(Section(mesh, solid: true), p =>
        {
            Assert.Equal(Radius, Math.Sqrt(Math.Pow(p.X - Placement.X, 2) + Math.Pow(p.Y - Placement.Y, 2)), 9);
            Assert.True(Math.Abs(p.Z - 300) < 1e-9 || Math.Abs(p.Z - 350) < 1e-9, $"Ring vertex at z = {p.Z}");
        });
        AssertNear(new(100, 200, 300), mesh.Vertices[^2]);
        AssertNear(new(100, 200, 350), mesh.Vertices[^1]);
        // Outward-facing triangles enclose the prism: section area times length.
        Assert.Equal(PolygonArea(Radius) * 50, Volume(mesh), 6);
    }

    [Fact]
    public void Open_BentPolylineTube_KeepsTheLengthAndTheSectionAcrossTheBend()
    {
        var mesh = Required(Open("IFC4", "IFCPOLYLINE((#21,#22,#23))", """
            #21=IFCCARTESIANPOINT((0.,0.,0.));
            #22=IFCCARTESIANPOINT((0.,0.,30.));
            #23=IFCCARTESIANPOINT((30.,0.,30.));
            """, "$,$"));

        AssertBox(mesh, new(98, 198, 300), new(130, 202, 332));
        AssertClosed(mesh);
        // Each leg is cut by the plane that bisects the bend, so the volume is the section area times the path length.
        Assert.Equal(PolygonArea(Radius) * 60, Volume(mesh), 6);

        // The section at the bend lies in the half-angle plane x + z = 430 and fits the 90 degree miter.
        var bend = mesh.Vertices.Where(p => Math.Abs(p.X + p.Z - 430) < 1e-9).ToArray();
        Assert.Equal(16, bend.Length);
        Assert.All(bend, p => Assert.InRange((p - new IfcVector3(100, 200, 330)).Length, Radius - 1e-9, Radius * Math.Sqrt(2) + 1e-9));
    }

    [Fact]
    public void Open_HollowTube_HasTheOuterAndInnerRadiusAndAnAnnularEnd()
    {
        var mesh = Required(Open("IFC4", "IFCPOLYLINE((#21,#22))", """
            #21=IFCCARTESIANPOINT((0.,0.,0.));
            #22=IFCCARTESIANPOINT((0.,0.,50.));
            """, "$,$", inner: "1."));

        AssertBox(mesh, new(98, 198, 300), new(102, 202, 350));
        AssertClosed(mesh);
        // Four rings (outer and inner at each end) and no cap centres.
        Assert.Equal(64, mesh.Vertices.Count);
        var radii = mesh.Vertices.Select(p => Math.Sqrt(Math.Pow(p.X - Placement.X, 2) + Math.Pow(p.Y - Placement.Y, 2))).ToArray();
        Assert.Equal(32, radii.Count(r => Math.Abs(r - 2) < 1e-9));
        Assert.Equal(32, radii.Count(r => Math.Abs(r - 1) < 1e-9));
        Assert.Equal((PolygonArea(2) - PolygonArea(1)) * 50, Volume(mesh), 6);
    }

    [Fact]
    public void Open_HollowBentTube_KeepsTheWallThicknessAcrossTheBend()
    {
        var mesh = Required(Open("IFC4", "IFCPOLYLINE((#21,#22,#23))", """
            #21=IFCCARTESIANPOINT((0.,0.,0.));
            #22=IFCCARTESIANPOINT((0.,0.,30.));
            #23=IFCCARTESIANPOINT((30.,0.,30.));
            """, "$,$", inner: "1."));

        AssertClosed(mesh);
        Assert.Equal((PolygonArea(2) - PolygonArea(1)) * 60, Volume(mesh), 6);
    }

    [Fact]
    public void Open_IndexedArc_SweepsTheDiskAlongACircularBend()
    {
        // A quarter circle of radius 10 about the Y axis, from (10,0,0) through the middle to (0,0,10).
        var mesh = Required(Open("IFC4", "IFCINDEXEDPOLYCURVE(#21,(IFCARCINDEX((1,2,3))),.F.)",
            "#21=IFCCARTESIANPOINTLIST3D(((10.,0.,0.),(7.0710678118654755,0.,7.0710678118654755),(0.,0.,10.)));", "$,$"));

        AssertClosed(mesh);
        // Both ends are cut square to the arc, not to its first and last chord. The cut of the chord's cylinder is
        // slightly oval: its long half-axis is the tube radius over the cosine of the half-step of the flattening.
        double oval = Radius / Math.Cos(Math.PI / 24) + 1e-9;
        var start = mesh.Vertices.Where(p => Math.Abs(p.Z - 300) < 1e-9).ToArray();
        var end = mesh.Vertices.Where(p => Math.Abs(p.X - 100) < 1e-9).ToArray();
        Assert.Equal(17, start.Length);
        Assert.Equal(17, end.Length);
        Assert.All(start, p => Assert.True((p - new IfcVector3(110, 200, 300)).Length <= oval));
        Assert.All(end, p => Assert.True((p - new IfcVector3(100, 200, 310)).Length <= oval));
        AssertNear(new(110, 200, 300), mesh.Vertices[^2]);
        AssertNear(new(100, 200, 310), mesh.Vertices[^1]);

        // Every section vertex stays one tube radius from the arc, up to the miter of the flattened bend.
        Assert.All(Section(mesh, solid: true), p =>
        {
            double rho = Math.Sqrt(Math.Pow(p.X - Placement.X, 2) + Math.Pow(p.Z - Placement.Z, 2));
            double distance = Math.Sqrt(Math.Pow(rho - 10, 2) + Math.Pow(p.Y - Placement.Y, 2));
            Assert.InRange(distance, Radius - 1e-9, Radius * 1.02);
        });
        double arcLength = Math.PI * 10 / 2;
        Assert.InRange(Volume(mesh) / (PolygonArea(Radius) * arcLength), 0.99, 1.0);
    }

    [Fact]
    public void Open_IndexedCurveOfLinesAndAnArc_KeepsEveryLegAndTheBend()
    {
        // Line up, quarter circle, line across: (0,0,-20) - (10,0,0), arc to (0,0,10), then (-15,0,10).
        var mesh = Required(Open("IFC4", "IFCINDEXEDPOLYCURVE(#21,(IFCLINEINDEX((1,2)),IFCARCINDEX((2,3,4)),IFCLINEINDEX((4,5))),.F.)",
            "#21=IFCCARTESIANPOINTLIST3D(((10.,0.,-20.),(10.,0.,0.),(7.0710678118654755,0.,7.0710678118654755),(0.,0.,10.),(-15.,0.,10.)));",
            "$,$"));

        AssertClosed(mesh);
        AssertNear(new(110, 200, 280), mesh.Vertices[^2]);
        AssertNear(new(85, 200, 310), mesh.Vertices[^1]);
        Assert.InRange(Volume(mesh) / (PolygonArea(Radius) * (20 + Math.PI * 5 + 15)), 0.995, 1.0);
    }

    [Fact]
    public void Open_IndexedArc_ReadsTheParameterRangeOneUnitPerSegment()
    {
        // Parameter 1.5 is the middle of the arc, 45 degrees from the start of the quarter circle.
        var mesh = Required(Open("IFC4", "IFCINDEXEDPOLYCURVE(#21,(IFCLINEINDEX((1,2)),IFCARCINDEX((2,3,4))),.F.)",
            "#21=IFCCARTESIANPOINTLIST3D(((10.,0.,-20.),(10.,0.,0.),(7.0710678118654755,0.,7.0710678118654755),(0.,0.,10.)));",
            "0.5,1.5"));

        AssertNear(new(110, 200, 290), mesh.Vertices[^2]);
        AssertNear(new(100 + 10 * Math.Cos(Math.PI / 4), 200, 300 + 10 * Math.Sin(Math.PI / 4)), mesh.Vertices[^1], 1e-9);
    }

    [Fact]
    public void Open_TrimmedCircle_FollowsTheArcInProjectAngleUnits()
    {
        var mesh = Required(Open("IFC4", QuarterByAngle, XyCircle, "$,$", degrees: true));

        AssertClosed(mesh);
        AssertNear(new(110, 200, 300), mesh.Vertices[^2]);
        AssertNear(new(100, 210, 300), mesh.Vertices[^1]);
        // Caps are square to the circle: x = 110 side is cut by the plane y = 200, and the far end by x = 100.
        Assert.Equal(17, mesh.Vertices.Count(p => Math.Abs(p.Y - 200) < 1e-9));
        Assert.Equal(17, mesh.Vertices.Count(p => Math.Abs(p.X - 100) < 1e-9));
        Assert.InRange(Volume(mesh) / (PolygonArea(Radius) * Math.PI * 5), 0.99, 1.0);
    }

    [Fact]
    public void Open_TrimmedCircle_ReadsRadiansWhenTheProjectHasNoAngleUnit()
    {
        var mesh = Required(Open("IFC4",
            "IFCTRIMMEDCURVE(#40,(IFCPARAMETERVALUE(0.)),(IFCPARAMETERVALUE(1.5707963267948966)),.T.,.PARAMETER.)", XyCircle, "$,$"));

        AssertNear(new(110, 200, 300), mesh.Vertices[^2]);
        AssertNear(new(100, 210, 300), mesh.Vertices[^1], 1e-9);
    }

    [Theory]
    [InlineData("0.", "400.", ".T.", "$,$", 384, 768)]
    [InlineData("0.", "400.", ".F.", "$,$", 384, 768)]
    [InlineData("1000000.", "1000400.", ".T.", "0.,400.", 384, 768)]
    [InlineData("0.", "399.999", ".T.", "$,$", 402, 800)]
    public void Open_GradTrimmedCircle_WeldsOnlyAFullTurn(string first, string last, string sense, string parameters, int vertices, int triangles)
    {
        const string GradUnit = """
            #50=IFCSIUNIT(*,.PLANEANGLEUNIT.,$,.RADIAN.);
            #51=IFCDIMENSIONALEXPONENTS(0,0,0,0,0,0,0);
            #52=IFCCONVERSIONBASEDUNIT(#51,.PLANEANGLEUNIT.,'GRAD',#53);
            #53=IFCMEASUREWITHUNIT(IFCPLANEANGLEMEASURE(0.01570796326794896),#50);
            """;
        var model = Open("IFC4", $"IFCTRIMMEDCURVE(#40,(IFCPARAMETERVALUE({first})),(IFCPARAMETERVALUE({last})),{sense},.PARAMETER.)",
            XyCircle, parameters, angleUnit: GradUnit);
        var mesh = Required(model);
        Assert.Equal(vertices, mesh.Vertices.Count);
        Assert.Equal(triangles, mesh.TriangleCount);
        if (last == "399.999") Assert.InRange((mesh.Vertices[^1] - mesh.Vertices[^2]).Length, 0.00015, 0.00017);
        AssertClosed(mesh);
        AssertSameBoundsAfterExport(model, mesh);
    }

    [Fact]
    public void Open_NearlyFullSweptCircle_KeepsDistinctTrimEndsInsteadOfWeldingThem()
    {
        var mesh = Required(Open("IFC4",
            "IFCTRIMMEDCURVE(#40,(IFCPARAMETERVALUE(0.)),(IFCPARAMETERVALUE(360.)),.T.,.PARAMETER.)",
            XyCircle, "0.,359.999", degrees: true));
        AssertNear(new(110, 200, 300), mesh.Vertices[^2]);
        double angle = -Math.PI / 180_000;
        AssertNear(new(100 + 10 * Math.Cos(angle), 200 + 10 * Math.Sin(angle), 300), mesh.Vertices[^1]);
        AssertClosed(mesh);
    }

    [Theory]
    [InlineData("0.", "-720.", true)]
    [InlineData("0.", "-1.E100", false)]
    [InlineData("1.E308", "-1.E308", false)]
    public void Open_CircleTrimSpanningMultipleTurns_IsRejected(string first, string last, bool degrees)
    {
        var model = Open("IFC4",
            $"IFCTRIMMEDCURVE(#40,(IFCPARAMETERVALUE({first})),(IFCPARAMETERVALUE({last})),.T.,.PARAMETER.)",
            XyCircle, "$,$", degrees: degrees);
        Assert.Null(Mesh(model));
        Assert.Contains("cannot be read", Assert.Single(model.SkippedRepresentationItems).Reason);
    }

    [Theory]
    [InlineData("1.E200")]
    [InlineData("1.E-200")]
    public void Open_CartesianLineTrims_DoNotSquareTheVectorMagnitude(string magnitude)
    {
        var mesh = Required(Open("IFC4", "IFCTRIMMEDCURVE(#40,(#15),(#43),.T.,.CARTESIAN.)", $$"""
            #40=IFCLINE(#15,#41);
            #41=IFCVECTOR(#42,{{magnitude}});
            #42=IFCDIRECTION((0.,0.,1.));
            #43=IFCCARTESIANPOINT((0.,0.,10.));
            """, "$,$"));
        AssertBox(mesh, new(98, 198, 300), new(102, 202, 310));
    }

    [Fact]
    public void Open_CompositeDirectrixWithExcessiveExpandedPieces_IsRejectedEvenWhenTrimmedShort()
    {
        var curves = XyCircle + """
            #41=IFCTRIMMEDCURVE(#40,(IFCPARAMETERVALUE(0.)),(IFCPARAMETERVALUE(360.)),.T.,.PARAMETER.);
            #42=IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.,.T.,#41);
            """ + $"#43=IFCCOMPOSITECURVE(({string.Join(",", Enumerable.Repeat("#42", 512))}),.F.);"
            + "#44=IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.,.T.,#43);";
        string Curve(int repeats) => $"IFCCOMPOSITECURVE(({string.Join(",", Enumerable.Repeat("#44", repeats))}),.F.)";

        Assert.Equal(64, Required(Open("IFC4", Curve(128), curves, "0.,1.", degrees: true)).TriangleCount);
        var overBudget = Open("IFC4", Curve(129), curves, "0.,1.", degrees: true);
        Assert.Null(Mesh(overBudget));
        Assert.Contains("cannot be read", Assert.Single(overBudget.SkippedRepresentationItems).Reason);
    }

    [Theory]
    [InlineData("(#41)", "10.,0.,0.")]
    [InlineData("(\\N\\#41)", "10.,0.,0.")]
    [InlineData("\\N\\(#41)\\F\\", "10.,0.,0.")]
    [InlineData("(#41)", "\\F\\10.,0.,0.")]
    public void Open_TrimmedCircleGivenByPoints_MatchesTheParameterForm(string firstTrim, string coordinates)
    {
        var model = Open("IFC4", $"IFCTRIMMEDCURVE(#40,{firstTrim},(#42),.T.,.CARTESIAN.)", XyCircle + $"""
            #41=IFCCARTESIANPOINT(({coordinates}));
            #42=IFCCARTESIANPOINT((0.,10.,0.));
            """, "$,$", degrees: true);
        var byPoints = Required(model);
        var byAngle = Required(Open("IFC4", QuarterByAngle, XyCircle, "$,$", degrees: true));

        Assert.Equal(byAngle.Vertices.Count, byPoints.Vertices.Count);
        for (int i = 0; i < byAngle.Vertices.Count; i++) AssertNear(byAngle.Vertices[i], byPoints.Vertices[i], 1e-9);
        AssertSameBoundsAfterExport(model, byPoints);
    }

    [Theory]
    [InlineData("10.,0.")]
    [InlineData("10.,0.,1.E999")]
    public void Open_TrimmedDiskRejectsCartesianTrimsWithoutThreeFiniteCoordinates(string coordinates)
    {
        var model = Open("IFC4", "IFCTRIMMEDCURVE(#40,(#41),(#42),.T.,.CARTESIAN.)", XyCircle + $"""
            #41=IFCCARTESIANPOINT(({coordinates}));
            #42=IFCCARTESIANPOINT((0.,10.,0.));
            """, "$,$");
        Assert.Null(Mesh(model));
        Assert.Single(model.SkippedRepresentationItems);
    }

    [Fact]
    public void Open_TrimmedCircle_ReadsTrimsBesidePrintControls()
    {
        var separated = Required(Open("IFC4",
            "IFCTRIMMEDCURVE(#40,(\\N\\IFCPARAMETERVALUE(0.)),(IFCPARAMETERVALUE\\N\\(\\F\\90.)),.T.,.PARAMETER.)",
            XyCircle, "$,$", degrees: true));
        var plain = Required(Open("IFC4", QuarterByAngle, XyCircle, "$,$", degrees: true));

        Assert.Equal(plain.Vertices, separated.Vertices);
    }

    [Fact]
    public void Open_TrimmedCircleWithBothFormsAndTheMasterRepresentation_UsesTheMaster()
    {
        // The parameters say 0 to 90 degrees, the points say 0 to 180: the master representation decides.
        string trims = "(#41,IFCPARAMETERVALUE(90.))";
        var byPoints = Required(Open("IFC4", $"IFCTRIMMEDCURVE(#40,(#42),{trims},.T.,.CARTESIAN.)", XyCircle + """
            #41=IFCCARTESIANPOINT((-10.,0.,0.));
            #42=IFCCARTESIANPOINT((10.,0.,0.));
            """, "$,$", degrees: true));
        var byAngle = Required(Open("IFC4", $"IFCTRIMMEDCURVE(#40,(IFCPARAMETERVALUE(0.)),{trims},.T.,.PARAMETER.)", XyCircle + """
            #41=IFCCARTESIANPOINT((-10.,0.,0.));
            """, "$,$", degrees: true));

        AssertNear(new(90, 200, 300), byPoints.Vertices[^1]);
        AssertNear(new(100, 210, 300), byAngle.Vertices[^1]);
    }

    [Fact]
    public void Open_ClockwiseTrimmedCircle_WalksTheOtherWayRound()
    {
        // From 90 to 0 degrees against the circle's direction: the same quarter, travelled from (0,10,0) to (10,0,0).
        var mesh = Required(Open("IFC4",
            "IFCTRIMMEDCURVE(#40,(IFCPARAMETERVALUE(90.)),(IFCPARAMETERVALUE(0.)),.F.,.PARAMETER.)", XyCircle, "$,$", degrees: true));

        AssertClosed(mesh);
        AssertNear(new(100, 210, 300), mesh.Vertices[^2]);
        AssertNear(new(110, 200, 300), mesh.Vertices[^1]);
        Assert.InRange(Volume(mesh) / (PolygonArea(Radius) * Math.PI * 5), 0.99, 1.0);
    }

    [Fact]
    public void Open_TrimmedCircleCrossingZeroDegrees_TakesTheShortArcInTheSenseGiven()
    {
        // 350 to 10 degrees counter-clockwise is the 20 degree arc across the start of the circle.
        var mesh = Required(Open("IFC4",
            "IFCTRIMMEDCURVE(#40,(IFCPARAMETERVALUE(350.)),(IFCPARAMETERVALUE(10.)),.T.,.PARAMETER.)", XyCircle, "$,$", degrees: true));

        AssertNear(new(100 + 10 * Math.Cos(-Math.PI / 18), 200 + 10 * Math.Sin(-Math.PI / 18), 300), mesh.Vertices[^2]);
        AssertNear(new(100 + 10 * Math.Cos(Math.PI / 18), 200 + 10 * Math.Sin(Math.PI / 18), 300), mesh.Vertices[^1]);
    }

    [Fact]
    public void Open_TrimmedCircle_HonoursTheSweptDiskParameterRange()
    {
        // The trimmed curve's parameter is the circle's angle in degrees: 0 to 45 of the 0 to 90 arc.
        var mesh = Required(Open("IFC4", QuarterByAngle, XyCircle, "0.,45.", degrees: true));

        AssertNear(new(110, 200, 300), mesh.Vertices[^2]);
        AssertNear(new(100 + 10 * Math.Cos(Math.PI / 4), 200 + 10 * Math.Sin(Math.PI / 4), 300), mesh.Vertices[^1]);
    }

    [Fact]
    public void Open_TrimmedCircle_StartsItsParameterAtTheFirstTrim()
    {
        // 90 to 180 degrees: the parameter runs from 0 at (0,10,0) to 90 at (-10,0,0).
        var mesh = Required(Open("IFC4",
            "IFCTRIMMEDCURVE(#40,(IFCPARAMETERVALUE(90.)),(IFCPARAMETERVALUE(180.)),.T.,.PARAMETER.)", XyCircle, "0.,45.", degrees: true));

        AssertNear(new(100, 210, 300), mesh.Vertices[^2]);
        AssertNear(new(100 + 10 * Math.Cos(Math.PI * 3 / 4), 200 + 10 * Math.Sin(Math.PI * 3 / 4), 300), mesh.Vertices[^1]);
    }

    [Fact]
    public void Open_ClockwiseTrimmedCircle_CountsItsParameterFromTheFirstTrim()
    {
        var mesh = Required(Open("IFC4",
            "IFCTRIMMEDCURVE(#40,(IFCPARAMETERVALUE(90.)),(IFCPARAMETERVALUE(0.)),.F.,.PARAMETER.)", XyCircle, "0.,45.", degrees: true));

        AssertNear(new(100, 210, 300), mesh.Vertices[^2]);
        AssertNear(new(100 + 10 * Math.Cos(Math.PI / 4), 200 + 10 * Math.Sin(Math.PI / 4), 300), mesh.Vertices[^1]);
    }

    [Theory]
    [InlineData("-1.,45.")]
    [InlineData("0.,91.")]
    [InlineData("45.,45.")]
    public void Open_TrimmedCircleWithParametersOutsideItsRange_DoesNotInventGeometry(string parameters) =>
        Assert.Null(Mesh(Open("IFC4", QuarterByAngle, XyCircle, parameters, degrees: true)));

    [Fact]
    public void Open_TrimmedLine_RunsAlongTheLineBetweenItsTrims()
    {
        // The vector's magnitude scales the line parameter: 2 and 7 span 25 units along +X from (1,0,0).
        const string Line = """
            #21=IFCCARTESIANPOINT((1.,0.,0.));
            #22=IFCDIRECTION((2.,0.,0.));
            #23=IFCVECTOR(#22,5.);
            #41=IFCLINE(#21,#23);
            """;
        const string Trimmed = "IFCTRIMMEDCURVE(#41,(IFCPARAMETERVALUE(2.)),(IFCPARAMETERVALUE(7.)),.T.,.PARAMETER.)";
        var mesh = Required(Open("IFC4", Trimmed, Line, "$,$"));

        AssertBox(mesh, new(111, 198, 298), new(136, 202, 302));
        AssertClosed(mesh);
        Assert.Equal(PolygonArea(Radius) * 25, Volume(mesh), 6);

        // The swept disk's parameter counts from the first trim: 2.5 more of the 5 units reach x = 23.5.
        var half = Required(Open("IFC4", Trimmed, Line, "0.,2.5"));
        AssertNear(new(111, 200, 300), half.Vertices[^2]);
        AssertNear(new(123.5, 200, 300), half.Vertices[^1]);
    }

    [Fact]
    public void Open_TrimmedLineGivenByPoints_RunsFromTheFirstToTheSecondPoint()
    {
        var mesh = Required(Open("IFC4", "IFCTRIMMEDCURVE(#41,(#24),(#25),.T.,.CARTESIAN.)", """
            #21=IFCCARTESIANPOINT((0.,0.,0.));
            #22=IFCDIRECTION((0.,0.,1.));
            #23=IFCVECTOR(#22,1.);
            #41=IFCLINE(#21,#23);
            #24=IFCCARTESIANPOINT((3.,5.,5.));
            #25=IFCCARTESIANPOINT((0.,0.,40.));
            """, "$,$"));

        // The points are projected onto the line, so the tube runs along Z from 5 to 40.
        AssertNear(new(100, 200, 305), mesh.Vertices[^2]);
        AssertNear(new(100, 200, 340), mesh.Vertices[^1]);
    }

    [Fact]
    public void Open_CompositeCurve_JoinsLineArcAndLineSegments()
    {
        var mesh = Required(Open("IFC4", "IFCCOMPOSITECURVE((#70,#71,#72),.F.)", XzCircle + """
            #70=IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.,.T.,#49);
            #71=IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.,.T.,#60);
            #72=IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.,.T.,#64);
            """, "$,$", degrees: true));

        AssertClosed(mesh);
        AssertNear(new(110, 200, 280), mesh.Vertices[^2]);
        AssertNear(new(85, 200, 310), mesh.Vertices[^1]);
        Assert.InRange(Volume(mesh) / (PolygonArea(Radius) * (20 + Math.PI * 5 + 15)), 0.995, 1.0);
        // The path stays in the XZ plane, so the tube is two radii thick in Y and no more.
        Assert.InRange(mesh.BoundingBox.Min.Y, 198 - 1e-9, 198 + 1e-9);
        Assert.InRange(mesh.BoundingBox.Max.Y, 202 - 1e-9, 202 + 1e-9);
    }

    [Fact]
    public void Open_CompositeCurveWithAReversedSegment_FollowsTheSegmentBackwards()
    {
        // The line comes in from (-15,0,10), the quarter circle is walked from its end to its start, then the line down.
        var mesh = Required(Open("IFC4", "IFCCOMPOSITECURVE((#70,#71,#72),.F.)", XzCircle + """
            #70=IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.,.T.,#65);
            #71=IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.,.F.,#60);
            #72=IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.,.T.,#73);
            #73=IFCPOLYLINE((#46,#45));
            """, "$,$", degrees: true));

        AssertClosed(mesh);
        AssertNear(new(85, 200, 310), mesh.Vertices[^2]);
        AssertNear(new(110, 200, 280), mesh.Vertices[^1]);
        Assert.InRange(Volume(mesh) / (PolygonArea(Radius) * (20 + Math.PI * 5 + 15)), 0.995, 1.0);
    }

    [Fact]
    public void Open_CompositeCurve_ReadsTheParameterRangeAsTheSumOfTheSegmentLengths()
    {
        // The line has parametric length 1, the arc 90 (degrees) and the closing line 15: 0.5 to 98.5 starts
        // in the middle of the first segment and ends 7.5 units into the last.
        var mesh = Required(Open("IFC4", "IFCCOMPOSITECURVE((#70,#71,#72),.F.)", XzCircle + """
            #70=IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.,.T.,#49);
            #71=IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.,.T.,#60);
            #72=IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.,.T.,#64);
            """, "0.5,98.5", degrees: true));

        AssertNear(new(110, 200, 290), mesh.Vertices[^2]);
        AssertNear(new(92.5, 200, 310), mesh.Vertices[^1]);

        // 46 is 45 degrees into the arc.
        var arc = Required(Open("IFC4", "IFCCOMPOSITECURVE((#70,#71,#72),.F.)", XzCircle + """
            #70=IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.,.T.,#49);
            #71=IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.,.T.,#60);
            #72=IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.,.T.,#64);
            """, "1.,46.", degrees: true));
        AssertNear(new(110, 200, 300), arc.Vertices[^2]);
        AssertNear(new(100 + 10 * Math.Cos(Math.PI / 4), 200, 300 + 10 * Math.Sin(Math.PI / 4)), arc.Vertices[^1]);
    }

    [Fact]
    public void Open_Ifc2x3TrimmedCurve_ReadsALineAndAnArcWithBothParameters()
    {
        var mesh = Required(Open("IFC2X3", "IFCCOMPOSITECURVE((#70,#71),.F.)", XzCircle + """
            #70=IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.,.T.,#49);
            #71=IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.,.T.,#60);
            """, "0.,91.", degrees: true));

        AssertNear(new(110, 200, 280), mesh.Vertices[^2]);
        AssertNear(new(100, 200, 310), mesh.Vertices[^1]);
        Assert.Null(Mesh(Open("IFC2X3", "IFCCOMPOSITECURVE((#70,#71),.F.)", XzCircle + """
            #70=IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.,.T.,#49);
            #71=IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.,.T.,#60);
            """, "$,$", degrees: true)));
    }

    [Fact]
    public void Open_FilletedPolygonalSweptDisk_RoundsTheBendWithTheFilletRadius()
    {
        var mesh = Required(Open("IFC4", "IFCPOLYLINE((#21,#22,#23))", """
            #21=IFCCARTESIANPOINT((0.,0.,0.));
            #22=IFCCARTESIANPOINT((30.,0.,0.));
            #23=IFCCARTESIANPOINT((30.,30.,0.));
            """, "$,$,5.", entity: "IFCSWEPTDISKSOLIDPOLYGONAL"));

        AssertClosed(mesh);
        AssertNear(new(100, 200, 300), mesh.Vertices[^2]);
        AssertNear(new(130, 230, 300), mesh.Vertices[^1]);
        // 25 + a quarter turn of radius 5 + 25, flattened. The sharp outer corner of a mitered bend is gone.
        Assert.InRange(Volume(mesh) / PolygonArea(Radius), 57.7, 57.86);
        Assert.DoesNotContain(mesh.Vertices, p => Math.Abs(p.X - 132) < 0.05 && Math.Abs(p.Y - 198) < 0.05);
        Assert.InRange(mesh.BoundingBox.Max.X, 131.99, 132.03);
        Assert.Equal(198, mesh.BoundingBox.Min.Y, 9);
    }

    [Theory]
    [InlineData("$,$,35.")] // Wider than the legs allow.
    [InlineData("$,$,1.")] // Narrower than the disk.
    [InlineData("$,$,*")]
    public void Open_FilletThatDoesNotFit_DoesNotInventGeometry(string parameters) =>
        Assert.Null(Mesh(Open("IFC4", "IFCPOLYLINE((#21,#22,#23))", """
            #21=IFCCARTESIANPOINT((0.,0.,0.));
            #22=IFCCARTESIANPOINT((30.,0.,0.));
            #23=IFCCARTESIANPOINT((30.,30.,0.));
            """, parameters, entity: "IFCSWEPTDISKSOLIDPOLYGONAL")));

    [Theory]
    [InlineData("$,$,$")]
    [InlineData("$,$,0.")]
    public void Open_PolygonalSweptDiskWithoutFillet_StaysAMiteredPolyline(string parameters)
    {
        var mesh = Required(Open("IFC4", "IFCPOLYLINE((#21,#22,#23))", """
            #21=IFCCARTESIANPOINT((0.,0.,0.));
            #22=IFCCARTESIANPOINT((30.,0.,0.));
            #23=IFCCARTESIANPOINT((30.,30.,0.));
            """, parameters, entity: "IFCSWEPTDISKSOLIDPOLYGONAL"));

        Assert.Equal(PolygonArea(Radius) * 60, Volume(mesh), 6);
    }

    [Fact]
    public void Open_ClosedCircle_IsAWeldedRingWithoutCaps()
    {
        var mesh = Required(Open("IFC4",
            "IFCTRIMMEDCURVE(#40,(IFCPARAMETERVALUE(0.)),(IFCPARAMETERVALUE(360.)),.T.,.PARAMETER.)", XyCircle, "$,$", degrees: true));

        AssertClosed(mesh);
        // No cap centres: the section vertices are all there is, and every one is a tube radius from the circle.
        Assert.Equal(0, mesh.Vertices.Count % 16);
        Assert.All(mesh.Vertices, p =>
        {
            double rho = Math.Sqrt(Math.Pow(p.X - Placement.X, 2) + Math.Pow(p.Y - Placement.Y, 2));
            Assert.InRange(Math.Sqrt(Math.Pow(rho - 10, 2) + Math.Pow(p.Z - Placement.Z, 2)), Radius - 1e-9, Radius * 1.02);
        });
        Assert.InRange(Volume(mesh) / (PolygonArea(Radius) * Math.PI * 20), 0.99, 1.0);
        AssertSameBoundsAfterExport(Open("IFC4",
            "IFCTRIMMEDCURVE(#40,(IFCPARAMETERVALUE(0.)),(IFCPARAMETERVALUE(360.)),.T.,.PARAMETER.)", XyCircle, "$,$", degrees: true), mesh);
    }

    [Fact]
    public void Open_ClosedCompositeCircle_WeldsTheNumericalSeam()
    {
        var mesh = Required(Open("IFC4", "IFCCOMPOSITECURVE((#43,#44),.F.)", XyCircle + """
            #41=IFCTRIMMEDCURVE(#40,(IFCPARAMETERVALUE(0.)),(IFCPARAMETERVALUE(180.)),.T.,.PARAMETER.);
            #42=IFCTRIMMEDCURVE(#40,(IFCPARAMETERVALUE(180.)),(IFCPARAMETERVALUE(360.)),.T.,.PARAMETER.);
            #43=IFCCOMPOSITECURVESEGMENT(.CONTSAMEGRADIENT.,.T.,#41);
            #44=IFCCOMPOSITECURVESEGMENT(.CONTSAMEGRADIENT.,.T.,#42);
            """, "$,$", degrees: true));
        Assert.Equal(24 * 16, mesh.Vertices.Count);
        AssertClosed(mesh);
    }

    [Fact]
    public void Open_ClosedHollowRing_KeepsBothWallsAndTheSeamWelded()
    {
        var mesh = Required(Open("IFC4",
            "IFCTRIMMEDCURVE(#40,(IFCPARAMETERVALUE(0.)),(IFCPARAMETERVALUE(360.)),.T.,.PARAMETER.)", XyCircle, "$,$", inner: "1.",
            degrees: true));

        AssertClosed(mesh);
        Assert.Equal(0, mesh.Vertices.Count % 32);
        Assert.InRange(Volume(mesh) / ((PolygonArea(2) - PolygonArea(1)) * Math.PI * 20), 0.99, 1.0);
    }

    [Fact]
    public void Open_ClosedPolyline_IsMiteredAtTheSeamToo()
    {
        // The loop starts in the middle of a leg, so the seam is a straight joint.
        var mesh = Required(Open("IFC4", "IFCPOLYLINE((#21,#22,#23,#24,#25,#21))", """
            #21=IFCCARTESIANPOINT((10.,0.,0.));
            #22=IFCCARTESIANPOINT((20.,0.,0.));
            #23=IFCCARTESIANPOINT((20.,20.,0.));
            #24=IFCCARTESIANPOINT((0.,20.,0.));
            #25=IFCCARTESIANPOINT((0.,0.,0.));
            """, "0.,5."));

        AssertClosed(mesh);
        Assert.Equal(5 * 16, mesh.Vertices.Count);
        Assert.Equal(PolygonArea(Radius) * 80, Volume(mesh), 6);
        AssertBox(mesh, new(98, 198, 298), new(122, 222, 302));
    }

    private static IfcModel OpenNearlyClosedPolyline(string parameters) =>
        Open("IFC4", "IFCPOLYLINE((#21,#22,#23,#24,#25))", """
            #21=IFCCARTESIANPOINT((0.,0.,0.));
            #22=IFCCARTESIANPOINT((10.,0.,0.));
            #23=IFCCARTESIANPOINT((10.,10.,0.));
            #24=IFCCARTESIANPOINT((0.,10.,0.));
            #25=IFCCARTESIANPOINT((0.,1.E-06,0.));
            """, parameters, radius: "0.1");

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Open_PolylineWithExtraPointAtSeam_WeldsTheFullSweep(bool indexed, bool exactEnd)
    {
        var model = indexed
            ? Open("IFC4", "IFCINDEXEDPOLYCURVE(#21,$,.F.)",
                "#21=IFCCARTESIANPOINTLIST3D(((0.,0.,0.),(10.,0.,0.),(10.,10.,0.),(0.,10.,0.),(0.,5.E-05,0.),(1.E-05,5.E-05,0.)));",
                "$,$", radius: "0.1")
            : Open("IFC4", exactEnd ? "IFCPOLYLINE((#21,#22,#23,#24,#26,#21))" : "IFCPOLYLINE((#21,#22,#23,#24,#25,#26))", """
                #21=IFCCARTESIANPOINT((0.,0.,0.));
                #22=IFCCARTESIANPOINT((10.,0.,0.));
                #23=IFCCARTESIANPOINT((10.,10.,0.));
                #24=IFCCARTESIANPOINT((0.,10.,0.));
                #25=IFCCARTESIANPOINT((0.,5.E-05,0.));
                #26=IFCCARTESIANPOINT((1.E-05,5.E-05,0.));
                """, "$,$", radius: "0.1");

        var mesh = Required(model);
        Assert.Equal(64, mesh.Vertices.Count);
        Assert.Equal(128, mesh.TriangleCount);
        AssertClosed(mesh);
        AssertBox(mesh, new(99.9, 199.9, 299.9), new(110.1, 210.1, 300.1));
    }

    [Fact]
    public void Open_BentPolylineWithShortLastLeg_KeepsTheExactEnd()
    {
        var mesh = Required(Open("IFC4", "IFCPOLYLINE((#21,#22,#23,#24))", """
            #21=IFCCARTESIANPOINT((0.,0.,0.));
            #22=IFCCARTESIANPOINT((10.,0.,0.));
            #23=IFCCARTESIANPOINT((10.,10.,0.));
            #24=IFCCARTESIANPOINT((10.00005,10.,0.));
            """, "$,$", radius: "0.1"));

        Assert.Equal(96, mesh.TriangleCount);
        AssertClosed(mesh);
        AssertNear(new(110.00005, 210, 300), mesh.Vertices[^1]);
    }

    [Theory]
    [InlineData("$,$")]
    [InlineData("0.,4.")]
    public void Open_NearlyClosedPolyline_WeldsTheFullSweep(string parameters)
    {
        var model = OpenNearlyClosedPolyline(parameters);
        var mesh = Required(model);
        Assert.Equal(64, mesh.Vertices.Count);
        Assert.Equal(128, mesh.TriangleCount);
        AssertClosed(mesh);
        Assert.Equal(PolygonArea(0.1) * 40, Volume(mesh), 8);
        AssertSameBoundsAfterExport(model, mesh);
    }

    [Fact]
    public void Open_NearlyFullPolylineSweep_KeepsDistinctTrimEnds()
    {
        var model = OpenNearlyClosedPolyline("0.,3.999999");
        var mesh = Required(model);
        Assert.Equal(82, mesh.Vertices.Count);
        Assert.Equal(160, mesh.TriangleCount);
        AssertClosed(mesh);
        AssertSameBoundsAfterExport(model, mesh);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Open_ShortSweep_KeepsBothCaps(bool trimmed)
    {
        var model = trimmed ? OpenNearlyClosedPolyline("0.5,0.500001") : Open("IFC4", "IFCPOLYLINE((#21,#22))", """
            #21=IFCCARTESIANPOINT((0.,0.,0.));
            #22=IFCCARTESIANPOINT((1.E-05,0.,0.));
            """, "$,$", radius: "0.1");

        var mesh = Required(model);
        Assert.Equal(34, mesh.Vertices.Count);
        Assert.Equal(64, mesh.TriangleCount);
        Assert.Equal(0.00001, mesh.BoundingBox.Max.X - mesh.BoundingBox.Min.X, 9);
        AssertClosed(mesh);
        AssertSameBoundsAfterExport(model, mesh);
    }

    [Fact]
    public void Open_ClosedSkewLoop_SpreadsTheFrameTwistAlongTheLoop()
    {
        // A non-planar loop: parallel transport around it brings the frame back turned. The turn is spread along the
        // loop, so matching vertices of neighbouring rings stay on one generator of the tube, including across the seam.
        double[][] corners = [[50, 0, 0], [30, 40, 30], [-30, 40, -30], [-50, 0, 0], [-30, -40, 30], [30, -40, -30]];
        string points = string.Concat(corners.Select((c, i) => FormattableString.Invariant($"#{21 + i}=IFCCARTESIANPOINT(({c[0]:0.0},{c[1]:0.0},{c[2]:0.0}));\n")));
        string refs = string.Join(",", Enumerable.Range(21, corners.Length).Select(i => $"#{i}")) + ",#21";
        var mesh = Required(Open("IFC4", $"IFCPOLYLINE(({refs}))", points, "0.,6.", radius: "3."));

        AssertClosed(mesh);
        Assert.Equal(6 * 16, mesh.Vertices.Count);
        var centres = Enumerable.Range(0, 6).Select(ring => Centre(mesh, ring)).ToArray();
        for (int ring = 0; ring < 6; ring++)
        {
            int next = (ring + 1) % 6;
            var leg = (centres[next] - centres[ring]).Normalized();
            for (int side = 0; side < 16; side++)
            {
                var step = mesh.Vertices[next * 16 + side] - mesh.Vertices[ring * 16 + side];
                // Without the correction the closing leg alone is 1.4 off.
                Assert.True((step - leg * IfcVector3.Dot(step, leg)).Length < 0.6, $"Ring {ring}, side {side} drifts sideways.");
            }
        }

        double perimeter = 0;
        for (int i = 0; i < 6; i++) perimeter += (centres[(i + 1) % 6] - centres[i]).Length;
        // Spreading the twist bends the quads of the surface a little, so the volume is the prism's to within a percent or so.
        Assert.InRange(Volume(mesh) / (PolygonArea(3) * perimeter), 0.98, 1.02);
    }

    private static IfcVector3 Centre(IfcMesh mesh, int ring)
    {
        var sum = IfcVector3.Zero;
        for (int side = 0; side < 16; side++) sum += mesh.Vertices[ring * 16 + side];
        return sum * (1.0 / 16);
    }

    [Theory]
    [InlineData("IFCCIRCLE(#16,5.)")] // Unbounded.
    [InlineData("IFCTRIMMEDCURVE(#40,(IFCPARAMETERVALUE(0.)),(IFCPARAMETERVALUE(90.)),.T.,.PARAMETER.)", false)] // 2D circle placement.
    [InlineData("IFCTRIMMEDCURVE(#21,(IFCPARAMETERVALUE(0.)),(IFCPARAMETERVALUE(90.)),.T.,.PARAMETER.)")] // Ellipse basis.
    [InlineData("IFCTRIMMEDCURVE(#40,(IFCPARAMETERVALUE(0.)),(IFCPARAMETERVALUE(720.)),.T.,.PARAMETER.)")] // More than a turn.
    [InlineData("IFCTRIMMEDCURVE(#40,(IFCPARAMETERVALUE(0.)),$,.T.,.PARAMETER.)")] // Missing trim.
    [InlineData("IFCTRIMMEDCURVE(#40,(IFCPARAMETERVALUE(0.),IFCPARAMETERVALUE(5.)),(IFCPARAMETERVALUE(9.)),.T.,.PARAMETER.)")] // Two parameters.
    [InlineData("IFCTRIMMEDCURVE(#40,(#26),(IFCPARAMETERVALUE(90.)),.T.,.CARTESIAN.)")] // Not a point.
    [InlineData("IFCCOMPOSITECURVE((#70),.F.)")] // A segment that is not one.
    [InlineData("IFCCOMPOSITECURVE((#72),.F.)")] // A segment that contains its own composite curve.
    [InlineData("IFCCOMPOSITECURVE((#71,#73),.F.)")] // A gap between segments.
    [InlineData("IFCCOMPOSITECURVE((),.F.)")]
    public void Open_UnsupportedOrBrokenDirectrix_ImportsNoGeometryAndDoesNotThrow(string directrix, bool circle3D = true)
    {
        string circle = circle3D ? XyCircle : "#40=IFCCIRCLE(#41,10.);#41=IFCAXIS2PLACEMENT2D(#42,$);#42=IFCCARTESIANPOINT((0.,0.));";
        var model = Open("IFC4", directrix, circle + """
            #21=IFCELLIPSE(#16,10.,5.);
            #26=IFCCARTESIANPOINT((10.,0.));
            #45=IFCCARTESIANPOINT((0.,0.,0.));
            #46=IFCCARTESIANPOINT((10.,0.,0.));
            #47=IFCCARTESIANPOINT((10.,5.,0.));
            #48=IFCCARTESIANPOINT((10.,5.,10.));
            #49=IFCPOLYLINE((#45,#46));
            #50=IFCPOLYLINE((#47,#48));
            #70=IFCCARTESIANPOINT((1.,1.,1.));
            #71=IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.,.T.,#49);
            #72=IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.,.T.,#74);
            #73=IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.,.T.,#50);
            #74=IFCCOMPOSITECURVE((#72),.F.);
            """, "$,$", degrees: true);

        Assert.Null(Mesh(model));
    }

    [Fact]
    public void Open_ArcTighterThanTheTubeRadius_DoesNotInventSelfIntersectingGeometry()
    {
        // The tube radius is 2, the bend radius 1: the inner side of the bend would fold over itself.
        var mesh = Mesh(Open("IFC4", "IFCINDEXEDPOLYCURVE(#21,(IFCARCINDEX((1,2,3))),.F.)",
            "#21=IFCCARTESIANPOINTLIST3D(((1.,0.,0.),(0.7071067811865476,0.,0.7071067811865476),(0.,0.,1.)));", "$,$"));
        Assert.Null(mesh);
    }

    [Fact]
    public void Open_PathThatDoublesBackOnItself_ImportsNoGeometry()
    {
        Assert.Null(Mesh(Open("IFC4", "IFCPOLYLINE((#21,#22,#21))", """
            #21=IFCCARTESIANPOINT((0.,0.,0.));
            #22=IFCCARTESIANPOINT((0.,0.,10.));
            """, "0.,2.")));
    }
}
