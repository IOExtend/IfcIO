using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class RevolvedSolidTests
{
    [Fact]
    public void RevolvedSolid_FullRevolution_GeneratesValidClosedMesh()
    {
        // 2D rectangle profile offset by X = 1000 (forming a hollow ring/torus)
        var profile = new IfcRectangleProfileDef(200, 400, position: new IfcVector3(1000, 0, 0));
        var solid = new IfcRevolvedAreaSolid(profile, angle: 2.0 * Math.PI);

        var mesh = solid.ToMesh(radialSegments: 16);

        Assert.NotNull(mesh);
        Assert.True(mesh.Vertices.Count > 0);
        Assert.True(mesh.Indices.Count > 0);
        Assert.Equal(0, mesh.Indices.Count % 3);

        // Verify bounding box spans around Z axis: ~[-1100, 1100] in X and Y
        Assert.True(mesh.BoundingBox.Min.X < -900);
        Assert.True(mesh.BoundingBox.Max.X > 900);
        Assert.True(mesh.BoundingBox.Min.Y < -900);
        Assert.True(mesh.BoundingBox.Max.Y > 900);
    }

    [Fact]
    public void RevolvedSolid_PartialRevolution_IncludesCaps()
    {
        var profile = new IfcRectangleProfileDef(100, 200, position: new IfcVector3(500, 0, 0));
        var solid = new IfcRevolvedAreaSolid(profile, angle: Math.PI * 0.5); // 90 degree elbow

        var mesh = solid.ToMesh(radialSegments: 8);

        Assert.NotNull(mesh);
        Assert.True(mesh.Vertices.Count > 0);
        Assert.True(mesh.Indices.Count > 0);
        Assert.Equal(0, mesh.Indices.Count % 3);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, true, false)]
    [InlineData(IfcSchema.Ifc2x3, false, true)]
    [InlineData(IfcSchema.Ifc4, true, true)]
    [InlineData(IfcSchema.Ifc4, false, false)]
    public void RevolvedSolid_ProfileEdgeOnAxis_RoundTripsAsClosedNondegenerateMesh(
        IfcSchema schema, bool fullTurn, bool reverseAxis)
    {
        var model = IfcModel.Create("Axis-touching revolution", schema);
        // The profile covers x = [0, 2] and y = [-2, 2]; the inner edge lies on the Y axis.
        var profile = new IfcRectangleProfileDef(2, 4, position: new IfcVector3(1, 0, 0));
        double angle = fullTurn ? Math.Tau : Math.PI / 2;
        var axis = new IfcAxis1Placement(IfcVector3.Zero, IfcVector3.UnitY * (reverseAxis ? -1 : 1));
        var element = model.AddRevolvedSolid("Circular sector", profile, angle: angle, axis: axis);

        AssertTopology(element.GetEffectiveMesh()!, fullTurn, angle);
        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        var imported = Assert.Single(reopened.AllElements);
        Assert.NotNull(imported.RevolvedSolid);
        AssertTopology(imported.Mesh!, fullTurn, angle, segments: 64);
    }

    [Fact]
    public void RevolvedSolid_ProfileEdgeNearAxis_IsNotWeldedToIt()
    {
        var profile = new IfcRectangleProfileDef(2, 4, position: new IfcVector3(1 + 1e-8, 0, 0));
        var solid = new IfcRevolvedAreaSolid(profile, axis: new(IfcVector3.Zero, IfcVector3.UnitY));
        var mesh = solid.ToMesh();
        Assert.Equal(96, mesh.Vertices.Count);
        Assert.Equal(192, mesh.TriangleCount);
    }

    [Fact]
    public void RevolvedSolid_ObliqueAxis_ReusesItsStationaryVertices()
    {
        var origin = new IfcVector3(7, 11, 0);
        var direction = new IfcVector3(5, 7, 0);
        var radial = new IfcVector3(7, -5, 0);
        var profile = new IfcArbitraryClosedProfileDef([origin, origin + radial, origin + radial + direction, origin + direction]);
        var solid = new IfcRevolvedAreaSolid(profile, axis: new(origin, direction));
        var mesh = solid.ToMesh();
        Assert.Equal(50, mesh.Vertices.Count);
        Assert.Equal(96, mesh.TriangleCount);
        Assert.Single(mesh.Vertices, p => p == origin);
        Assert.Single(mesh.Vertices, p => p == origin + direction);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    public void RevolvedSolid_ObliqueAxis_PreservesTopologyAcrossStepRoundTrips(IfcSchema schema, bool fullTurn)
    {
        var direction = new IfcVector3(1, 3, 0);
        var radial = new IfcVector3(3, -1, 0);
        var profile = new IfcArbitraryClosedProfileDef([IfcVector3.Zero, radial, radial + direction, direction]);
        double angle = fullTurn ? Math.Tau : Math.PI / 2;
        var model = IfcModel.Create("Oblique axis", schema);
        model.AddRevolvedSolid("Sector", profile, angle: angle, axis: new IfcAxis1Placement(IfcVector3.Zero, direction));

        double volumeFactor = 0.5 * IfcVector3.Dot(radial, radial) * direction.Length;
        for (int pass = 0; pass < 2; pass++)
        {
            model = IfcModel.Open(new StringReader(model.ToStepString()));
            Assert.Empty(model.RepresentationImportWarnings);
            var element = Assert.Single(model.AllElements);
            var solid = Assert.IsType<IfcRevolvedAreaSolid>(element.RevolvedSolid);
            Assert.Equal(1.0, solid.Axis.Axis.Length, 12);
            var mesh = Assert.IsType<IfcMesh>(element.Mesh);
            AssertTopology(mesh, fullTurn, angle, volumeFactor, segments: 64);
            Assert.Single(mesh.Vertices, point => point == direction);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, IfcPlaneAngleUnit.Degree, false)]
    [InlineData(IfcSchema.Ifc4, IfcPlaneAngleUnit.Radian, false)]
    [InlineData(IfcSchema.Ifc2x3, IfcPlaneAngleUnit.Radian, true)]
    [InlineData(IfcSchema.Ifc4, IfcPlaneAngleUnit.Degree, true)]
    public void RevolvedSolid_FullAndNearlyFullTurnsKeepTheirTopology(
        IfcSchema schema, IfcPlaneAngleUnit unit, bool fullTurn)
    {
        double angle = fullTurn ? Math.Tau : Math.Tau - 2e-8;
        var model = IfcModel.Create("Turn with measurable gap", schema);
        model.AngleUnit = unit;
        var profile = new IfcRectangleProfileDef(2, 4, position: new IfcVector3(1, 0, 0));
        var element = model.AddRevolvedSolid("Turn", profile, angle: angle,
            axis: new(IfcVector3.Zero, IfcVector3.UnitY));
        AssertTopology(element.GetEffectiveMesh()!, fullTurn, angle);

        string step = model.ToStepString();
        if (unit == IfcPlaneAngleUnit.Degree)
        {
            const string degreeFactor = "0.017453292519943278";
            Assert.Contains(degreeFactor, step, StringComparison.Ordinal);
            step = step.Replace(degreeFactor, "0.017453293", StringComparison.Ordinal);
        }
        var imported = Assert.Single(IfcModel.Open(new StringReader(step)).AllElements);
        var solid = Assert.IsType<IfcRevolvedAreaSolid>(imported.RevolvedSolid);
        Assert.InRange(Math.Abs(angle - solid.Angle), 0, 1e-14);
        AssertTopology(imported.Mesh!, fullTurn, angle, segments: 64);
        if (!fullTurn)
        {
            // A point on the second cut face must not be snapped back onto the first one.
            Assert.Contains(imported.Mesh!.Vertices, p => p.X > 1.999 && Math.Abs(p.Z - 4e-8) < 1e-12);
        }
    }

    [Theory]
    [InlineData(7, true)]
    [InlineData(8, true)]
    [InlineData(9, false)]
    public void RevolvedSolid_DegreeRoundTripPreservesFullTurnTolerance(int ulpsBelowTurn, bool fullTurn)
    {
        double angle = Math.Tau - ulpsBelowTurn * (Math.BitIncrement(Math.Tau) - Math.Tau);
        var model = IfcModel.Create("Full turn boundary", IfcSchema.Ifc4);
        model.AngleUnit = IfcPlaneAngleUnit.Degree;
        var profile = new IfcRectangleProfileDef(2, 4, position: new IfcVector3(1, 0, 0));
        var element = model.AddRevolvedSolid("Turn", profile, angle: angle,
            axis: new(IfcVector3.Zero, IfcVector3.UnitY));
        AssertTopology(element.GetEffectiveMesh()!, fullTurn, angle);

        string step = model.ToStepString();
        var imported = Assert.Single(IfcModel.Open(new StringReader(step)).AllElements);
        var solid = Assert.IsType<IfcRevolvedAreaSolid>(imported.RevolvedSolid);
        if (fullTurn) Assert.Equal(Math.Tau, solid.Angle);
        else Assert.True(solid.Angle < Math.Tau);
        AssertTopology(imported.Mesh!, fullTurn, angle, segments: 64);
    }

    [Theory]
    [InlineData("DEGREE", "360.", IfcPlaneAngleUnit.Degree)]
    [InlineData("17.4533 mrad", "359.9998457128214", IfcPlaneAngleUnit.Radian)]
    public void RevolvedSolid_FullTurnUsesAssignedAngleUnit(string name, string sweep, IfcPlaneAngleUnit expectedUnit)
    {
        var model = IfcModel.Create("Angle unit identity", IfcSchema.Ifc4);
        model.AngleUnit = IfcPlaneAngleUnit.Degree;
        var profile = new IfcRectangleProfileDef(2, 4, position: new IfcVector3(1, 0, 0));
        model.AddRevolvedSolid("Turn", profile, angle: Math.Tau,
            axis: new(IfcVector3.Zero, IfcVector3.UnitY));

        string step = model.ToStepString();
        var solid = Assert.Single(StepReader.Read(new StringReader(step)).OfType("IFCREVOLVEDAREASOLID"));
        step = step.Replace("'DEGREE'", $"'{name}'", StringComparison.Ordinal)
            .Replace("0.017453292519943278", "0.0174533", StringComparison.Ordinal)
            .Replace($",{solid.GetRaw(3)});", $",{sweep});", StringComparison.Ordinal);
        var imported = IfcModel.Open(new StringReader(step));
        var turn = Assert.Single(imported.AllElements);
        Assert.Equal(Math.Tau, turn.RevolvedSolid!.Angle);
        AssertTopology(turn.Mesh!, fullTurn: true, Math.Tau, segments: 64);
        Assert.Equal(expectedUnit, imported.AngleUnit);
    }

    [Fact]
    public void RevolvedSolid_RoundedDegreeFactorDoesNotReverseNearFullAngles()
    {
        var model = IfcModel.Create("Degree conversion continuity", IfcSchema.Ifc4);
        model.AngleUnit = IfcPlaneAngleUnit.Degree;
        var profile = new IfcRectangleProfileDef(2, 4, position: new IfcVector3(1, 0, 0));
        double smaller = 359.999639;
        double larger = 359.999641;
        model.AddRevolvedSolid("Smaller", profile, angle: smaller * (Math.PI / 180),
            axis: new(IfcVector3.Zero, IfcVector3.UnitY));
        model.AddRevolvedSolid("Larger", profile, angle: larger * (Math.PI / 180),
            axis: new(IfcVector3.Zero, IfcVector3.UnitY));

        const string degreeFactor = "0.017453292519943278";
        string step = model.ToStepString();
        Assert.Contains(degreeFactor, step, StringComparison.Ordinal);
        var reopened = IfcModel.Open(new StringReader(step.Replace(degreeFactor, "0.0174533", StringComparison.Ordinal)));
        var first = reopened.AllElements.Single(e => e.Name == "Smaller");
        var second = reopened.AllElements.Single(e => e.Name == "Larger");
        Assert.True(first.RevolvedSolid!.Angle < second.RevolvedSolid!.Angle);
        Assert.True(second.RevolvedSolid.Angle < Math.Tau);
        Assert.InRange(Math.Abs(first.RevolvedSolid.Angle - smaller * (Math.PI / 180)), 0, 1e-14);
        Assert.InRange(Math.Abs(second.RevolvedSolid.Angle - larger * (Math.PI / 180)), 0, 1e-14);
        AssertTopology(first.Mesh!, fullTurn: false, first.RevolvedSolid.Angle, segments: 64);
        AssertTopology(second.Mesh!, fullTurn: false, second.RevolvedSolid.Angle, segments: 64);
    }

    [Theory]
    [InlineData(IfcPlaneAngleUnit.Radian)]
    [InlineData(IfcPlaneAngleUnit.Degree)]
    public void RevolvedSolid_ToleratedOvershootIsAFullTurnInMeshAndStep(IfcPlaneAngleUnit unit)
    {
        var model = IfcModel.Create("Rounded-up full turn", IfcSchema.Ifc4);
        model.AngleUnit = unit;
        var profile = new IfcRectangleProfileDef(2, 4, position: new IfcVector3(1, 0, 0));
        var element = model.AddRevolvedSolid("Turn", profile, angle: 6.28319,
            axis: new(IfcVector3.Zero, IfcVector3.UnitY));
        Assert.DoesNotContain(model.Validate().Issues, x => x.RuleId == "IFC_REVOLVED_ANGLE");
        AssertTopology(element.GetEffectiveMesh()!, fullTurn: true, Math.Tau);

        var reopened = Assert.Single(IfcModel.Open(new StringReader(model.ToStepString())).AllElements);
        Assert.Equal(Math.Tau, reopened.RevolvedSolid!.Angle);
        AssertTopology(reopened.Mesh!, fullTurn: true, Math.Tau, segments: 64);
    }

    private static void AssertTopology(IfcMesh mesh, bool fullTurn, double angle, double volumeFactor = 8, int segments = 24)
    {
        Assert.Equal(2 * segments + (fullTurn ? 2 : 4), mesh.Vertices.Count);
        Assert.Equal(4 * segments + (fullTurn ? 0 : 4), mesh.TriangleCount);
        var edges = new Dictionary<(int, int), (int Uses, int Orientation)>();
        double volume = 0;
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
            var va = mesh.Vertices[a];
            var vb = mesh.Vertices[b];
            var vc = mesh.Vertices[c];
            Assert.True(IfcVector3.Cross(vb - va, vc - va).Length > 1e-8);
            volume += IfcVector3.Dot(va, IfcVector3.Cross(vb, vc)) / 6;
            AddEdge(a, b);
            AddEdge(b, c);
            AddEdge(c, a);
        }

        Assert.All(edges.Values, value => Assert.Equal((2, 0), value));
        Assert.Equal(volumeFactor * segments * Math.Sin(angle / segments), volume, 4);

        void AddEdge(int a, int b)
        {
            var key = a < b ? (a, b) : (b, a);
            var (uses, orientation) = edges.GetValueOrDefault(key);
            edges[key] = (uses + 1, orientation + (a < b ? 1 : -1));
        }
    }

    [Fact]
    public void RevolvedSolid_StepRoundtrip_PreservesGeometryAndSolid()
    {
        var model = IfcModel.Create("Revolved Roundtrip");
        var profile = new IfcCircleProfileDef(radius: 150, position: new IfcVector3(600, 0, 0));
        var axis = new IfcAxis1Placement(IfcVector3.Zero, IfcVector3.UnitY);
        var elem = model.AddRevolvedSolid("Circular Torus", profile, angle: Math.PI, axis: axis, ifcType: "IFCPIPEFITTING");

        string tempPath = Path.Combine(Path.GetTempPath(), $"rev_test_{Guid.NewGuid():N}.ifc");
        try
        {
            model.Save(tempPath);

            var loaded = IfcModel.Open(tempPath);
            var loadedElem = Assert.Single(loaded.AllElements);

            Assert.Equal("Circular Torus", loadedElem.Name);
            Assert.NotNull(loadedElem.RevolvedSolid);
            Assert.Equal(Math.PI, loadedElem.RevolvedSolid.Angle, 3);
            Assert.IsType<IfcCircleProfileDef>(loadedElem.RevolvedSolid.Profile);

            var circleProf = (IfcCircleProfileDef)loadedElem.RevolvedSolid.Profile;
            Assert.Equal(150.0, circleProf.Radius);

            var effectiveMesh = loadedElem.GetEffectiveMesh();
            Assert.NotNull(effectiveMesh);
            Assert.True(effectiveMesh.Vertices.Count > 0);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, IfcLengthUnit.Foot, 0.3048, IfcPlaneAngleUnit.Degree)]
    [InlineData(IfcSchema.Ifc2x3, IfcLengthUnit.Inch, 0.0254, IfcPlaneAngleUnit.Radian)]
    [InlineData(IfcSchema.Ifc4, IfcLengthUnit.Foot, 0.3048, IfcPlaneAngleUnit.Radian)]
    [InlineData(IfcSchema.Ifc4, IfcLengthUnit.Inch, 0.0254, IfcPlaneAngleUnit.Degree)]
    public void SaveAndOpen_PreservesImperialLengthsAndUsesTheDeclaredAngleUnit(
        IfcSchema schema, IfcLengthUnit length, double metresPerUnit, IfcPlaneAngleUnit angle)
    {
        var model = IfcModel.Create("Imperial", schema);
        model.LengthUnit = length;
        model.AngleUnit = angle;
        var storey = model.AddStorey("Raised floor", 12);
        var profile = new IfcCircleProfileDef(radius: 2, position: new IfcVector3(12, 0, 0));
        var element = model.AddRevolvedSolid("Bend", profile, angle: Math.PI / 2,
            axis: new IfcAxis1Placement(IfcVector3.Zero, IfcVector3.UnitY),
            storey: storey, ifcType: "IFCPIPEFITTING");

        string text = model.ToStepString();
        var step = StepReader.Read(new StringReader(text));
        var assignment = Assert.Single(step.OfType("IFCUNITASSIGNMENT"));
        var lengthUnit = Assert.Single(assignment.GetRefList(0).Select(id => step.Find(id)!),
            unit => unit.GetRaw(1) == ".LENGTHUNIT.");
        Assert.Equal("IFCCONVERSIONBASEDUNIT", lengthUnit.Type);
        Assert.Equal(length == IfcLengthUnit.Foot ? "FOOT" : "INCH", lengthUnit.GetString(2));
        var factor = step.Find(lengthUnit.GetRef(3))!;
        Assert.Equal(FormattableString.Invariant($"IFCLENGTHMEASURE({metresPerUnit})"), factor.GetRaw(0));
        Assert.Equal(".METRE.", step.Find(factor.GetRef(1))!.GetRaw(3));

        var angleUnit = Assert.Single(assignment.GetRefList(0).Select(id => step.Find(id)!),
            unit => unit.GetRaw(1) == ".PLANEANGLEUNIT.");
        if (angle == IfcPlaneAngleUnit.Degree)
        {
            Assert.Equal("IFCCONVERSIONBASEDUNIT", angleUnit.Type);
            Assert.Equal("DEGREE", angleUnit.GetString(2));
        }
        else
        {
            Assert.Equal("IFCSIUNIT", angleUnit.Type);
            Assert.Equal(".RADIAN.", angleUnit.GetRaw(3));
        }
        var revolution = Assert.Single(step.OfType("IFCREVOLVEDAREASOLID"));
        Assert.Equal(angle == IfcPlaneAngleUnit.Degree ? 90.0 : Math.PI / 2, revolution.GetReal(3)!.Value, 5);

        var opened = IfcModel.Open(new StringReader(text));
        Assert.Equal(length, opened.LengthUnit);
        Assert.Equal(angle, opened.AngleUnit);
        Assert.Equal(12.0, Assert.Single(opened.Storeys).Elevation);
        var reopened = Assert.Single(opened.AllElements);
        Assert.Equal(Math.PI / 2, reopened.RevolvedSolid!.Angle, 5);
        Assert.Equal(2.0, Assert.IsType<IfcCircleProfileDef>(reopened.RevolvedSolid.Profile).Radius);
        var originalBox = element.GetEffectiveMesh()!.BoundingBox;
        var reopenedBox = reopened.GetEffectiveMesh()!.BoundingBox;
        Assert.Equal(originalBox.Min.X, reopenedBox.Min.X, 4);
        Assert.Equal(originalBox.Max.Z, reopenedBox.Max.Z, 4);
    }

    [Fact]
    public void SaveAndOpen_TranslatedAuthoredRevolution_WritesAxisRelativeToPosition()
    {
        var model = IfcModel.Create("Revolution axis", IfcSchema.Ifc4);
        var absoluteAxis = new IfcVector3(11, 20, 30);
        var element = model.AddRevolvedSolid("Bend", new IfcRectangleProfileDef(2, 4, new(4, 6, 0)),
            Math.PI / 2, new(10, 20, 30), new(absoluteAxis, IfcVector3.UnitY));

        string ifc = model.ToStepString();
        var step = StepReader.Read(new StringReader(ifc));
        var revolution = Assert.Single(step.OfType("IFCREVOLVEDAREASOLID"));
        var axis = step.Find(revolution.GetRef(2))!;
        Assert.Equal("(1.,0.,0.)", step.Find(axis.GetRef(0))!.GetRaw(0));

        var reopened = Assert.Single(IfcModel.Open(new StringReader(ifc)).AllElements);
        Assert.Equal(absoluteAxis, reopened.RevolvedSolid!.Axis.Location);
        var mesh = element.RevolvedSolid!.ToMesh(64, 64);
        Assert.Equal(mesh.TriangleCount, reopened.Mesh!.TriangleCount);
        Assert.All(mesh.Vertices.Zip(reopened.Mesh.Vertices), pair =>
            Assert.True((pair.First - pair.Second).Length < 1e-5));
    }

    [Fact]
    public void SaveAndOpen_AuthoredRevolutionWithOffPlaneAxis_PreservesMeshWithoutInvalidSweep()
    {
        var model = IfcModel.Create("Off-plane revolution", IfcSchema.Ifc4);
        var element = model.AddRevolvedSolid("Bend", new IfcRectangleProfileDef(2, 4, new(4, 6, 0)),
            Math.PI / 2, new(10, 20, 30), new(new(11, 20, 0), IfcVector3.UnitY));
        string ifc = model.ToStepString();
        var step = StepReader.Read(new StringReader(ifc));
        Assert.Empty(step.OfType("IFCREVOLVEDAREASOLID"));
        Assert.Single(step.OfType("IFCTRIANGULATEDFACESET"));
        var before = element.GetEffectiveMesh()!;
        var after = Assert.Single(IfcModel.Open(new StringReader(ifc)).AllElements).Mesh!;
        Assert.Equal(before.TriangleCount, after.TriangleCount);
        Assert.Equal(before.Vertices.Count, after.Vertices.Count);
        Assert.All(before.Vertices.Zip(after.Vertices), pair => Assert.True((pair.First - pair.Second).Length < 1e-5));
    }

    [Fact]
    public void LegacyMislabeledAngle_RequiresExplicitOptInAndSavesWithCorrectUnits()
    {
        const string legacy = """
            ISO-10303-21;
            HEADER; FILE_SCHEMA(('IFC4')); ENDSEC;
            DATA;
            #1=IFCPROJECT('01vctVUKr0kugbFTf53O9L',$,'Legacy',$,$,$,$,(),#2);
            #2=IFCUNITASSIGNMENT((#3,#5));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);
            #4=IFCSIUNIT(*,.PLANEANGLEUNIT.,$,.RADIAN.);
            #5=IFCCONVERSIONBASEDUNIT(#6,.PLANEANGLEUNIT.,'DEGREE',#7);
            #6=IFCDIMENSIONALEXPONENTS(0,0,0,0,0,0,0);
            #7=IFCMEASUREWITHUNIT(IFCPLANEANGLEMEASURE(0.017453293),#4);
            #8=IFCCARTESIANPOINT((0.,0.,0.));
            #9=IFCDIRECTION((0.,1.,0.));
            #10=IFCAXIS1PLACEMENT(#8,#9);
            #11=IFCRECTANGLEPROFILEDEF(.AREA.,'Profile',$,2.,3.);
            #12=IFCREVOLVEDAREASOLID(#11,$,#10,1.570796);
            #13=IFCSHAPEREPRESENTATION($,'Body','SweptSolid',(#12));
            #14=IFCPRODUCTDEFINITIONSHAPE($,$,(#13));
            #15=IFCBUILDINGELEMENTPROXY('02vctVUKr0kugbFTf53O9L',$,'Sweep',$,$,$,#14,$,.NOTDEFINED.);
            ENDSEC;
            END-ISO-10303-21;
            """;

        var standardRead = IfcModel.Open(new StringReader(legacy));
        Assert.Equal(IfcPlaneAngleUnit.Degree, standardRead.AngleUnit);
        Assert.Equal(1.570796 * (Math.PI / 180), Assert.Single(standardRead.AllElements).RevolvedSolid!.Angle, 12);

        var repaired = IfcModel.Open(new StringReader(legacy), modelName: null,
            options: new IfcReadOptions { LegacyIfcIoRevolvedAnglesInRadians = true });
        Assert.Equal(1.570796, Assert.Single(repaired.AllElements).RevolvedSolid!.Angle);

        var reopened = IfcModel.Open(new StringReader(repaired.ToStepString()));
        Assert.Equal(IfcPlaneAngleUnit.Degree, reopened.AngleUnit);
        Assert.Equal(1.570796, Assert.Single(reopened.AllElements).RevolvedSolid!.Angle, 7);
    }

    [Fact]
    public void Save_PreservesSmallPositiveRevolutionAngles()
    {
        var model = IfcModel.Create("Small angle", IfcSchema.Ifc4);
        model.AngleUnit = IfcPlaneAngleUnit.Radian;
        model.AddRevolvedSolid("Short sweep", new IfcCircleProfileDef(2, new(5, 0, 0)), angle: 1e-8,
            axis: new(IfcVector3.Zero, IfcVector3.UnitY));

        var step = StepReader.Read(new StringReader(model.ToStepString()));

        Assert.Equal(1e-8, Assert.Single(step.OfType("IFCREVOLVEDAREASOLID")).GetReal(3));
    }

    [Fact]
    public void Validator_RevolvedAngleOutOfRange_ReportsError()
    {
        var model = IfcModel.Create("Validation Revolved");
        var profile = new IfcRectangleProfileDef(100, 100);
        var badSolid = new IfcRevolvedAreaSolid(profile, angle: 10.0); // > 2pi
        model.AddRevolvedSolid("Bad Angle", profile, angle: 10.0);

        var result = model.Validate();
        Assert.False(result.IsValid);
        Assert.Contains(result.Issues, i => i.RuleId == "IFC_REVOLVED_ANGLE");
    }
}
