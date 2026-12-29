using System.Globalization;
using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

/// <summary>
/// Boolean results with solid, half-space, boxed and polygonal bounded half-space second operands, read from
/// synthetic STEP files and checked by the volume of the resulting closed mesh.
/// </summary>
public class BooleanOperandTests
{
    // A: 20 x 10 x 100 mm, x in [-10, 10], y in [-5, 5], z in [0, 100]; 20 000 mm³.
    private const double VolumeA = 20 * 10 * 100;

    private static string Model(string items, int root, string placement = "$") => $$"""
        ISO-10303-21;
        HEADER;
        FILE_SCHEMA(('IFC4'));
        ENDSEC;
        DATA;
        #1=IFCPROJECT('0YvctVUKr0kugbFTf53O9L',$,'Booleans',$,$,$,$,(#30),#2);
        #2=IFCUNITASSIGNMENT((#3));
        #3=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);
        #4=IFCCARTESIANPOINT((0.,0.,0.));
        #5=IFCCARTESIANPOINT((0.,0.));
        #6=IFCAXIS2PLACEMENT3D(#4,$,$);
        #7=IFCAXIS2PLACEMENT2D(#5,$);
        #9=IFCDIRECTION((0.,0.,1.));
        {{items}}
        #21=IFCSHAPEREPRESENTATION(#30,'Body','CSG',(#{{root}}));
        #22=IFCPRODUCTDEFINITIONSHAPE($,$,(#21));
        #23=IFCBEAM('1YvctVUKr0kugbFTf53O9L',$,'Beam',$,$,{{placement}},#22,$,.NOTDEFINED.);
        #30=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-05,#6,$);
        ENDSEC;
        END-ISO-10303-21;
        """;

    // An extruded box whose base is centred on (x, y, z); the solid is entity id + 3.
    private static string Box(int id, double x, double y, double z, double dx, double dy, double dz) => string.Join('\n',
        $"#{id}=IFCCARTESIANPOINT(({R(x)},{R(y)},{R(z)}));",
        $"#{id + 1}=IFCAXIS2PLACEMENT3D(#{id},$,$);",
        $"#{id + 2}=IFCRECTANGLEPROFILEDEF(.AREA.,$,#7,{R(dx)},{R(dy)});",
        $"#{id + 3}=IFCEXTRUDEDAREASOLID(#{id + 2},#{id + 1},#9,{R(dz)});");

    // A plane through the point with the given normal; the plane is entity id + 3.
    private static string Plane(int id, double x, double y, double z, double nx, double ny, double nz) => string.Join('\n',
        $"#{id}=IFCCARTESIANPOINT(({R(x)},{R(y)},{R(z)}));",
        $"#{id + 1}=IFCDIRECTION(({R(nx)},{R(ny)},{R(nz)}));",
        $"#{id + 2}=IFCAXIS2PLACEMENT3D(#{id},#{id + 1},$);",
        $"#{id + 3}=IFCPLANE(#{id + 2});");

    private static string R(double value) => value.ToString("0.0###########", CultureInfo.InvariantCulture);

    private static string BoxA => Box(100, 0, 0, 0, 20, 10, 100);

    [Theory]
    [InlineData("IFCCIRCLE(#101,1000.)", "$", "IFCCIRCLEPROFILEDEF", 1000, 1000)]
    [InlineData("IFCELLIPSE(#101,1000.,500.)", "$", "IFCELLIPSEPROFILEDEF", 1000, 500)]
    [InlineData("IFCELLIPSE(#101,1000.,500.)", "#110", "IFCELLIPSEPROFILEDEF", 500, 1000)]
    public void Clip_RoundTripsFullConicBoundaries(string curve, string reference, string profileType, double xRadius, double yRadius)
    {
        using var input = new StringReader(ConicClip(curve, reference));
        var model = IfcModel.Open(input);
        for (int pass = 0; pass < 2; pass++)
        {
            string saved = model.ToStepString();
            Assert.Empty(model.SaveWarnings);
            using var savedInput = new StringReader(saved);
            var step = StepReader.Read(savedInput);
            var clip = Assert.Single(step.OfType("IFCBOOLEANCLIPPINGRESULT"));
            var sweep = step.Find(clip.GetRef(1))!;
            var profile = step.Find(sweep.GetRef(0))!;
            Assert.Equal(profileType, profile.Type);
            Assert.Equal(1000, profile.GetReal(3));
            if (profileType == "IFCELLIPSEPROFILEDEF") Assert.Equal(500, profile.GetReal(4));
            (model, var mesh) = Open(saved);
            Assert.Empty(model.BooleanImportWarnings);
            var bounds = mesh.BoundingBox;
            Assert.Equal(200 - xRadius, bounds.Min.X, 8);
            Assert.Equal(200 + xRadius, bounds.Max.X, 8);
            Assert.Equal(-300 - yRadius, bounds.Min.Y, 8);
            Assert.Equal(-300 + yRadius, bounds.Max.Y, 8);
            Assert.Equal(0, bounds.Min.Z);
            Assert.Equal(1000, bounds.Max.Z);
            double analyticVolume = Math.PI * xRadius * yRadius * 1000;
            Assert.InRange(Volume(mesh), 0.95 * analyticVolume, analyticVolume);
            Assert.True(IsClosed(mesh));
        }
    }

    [Fact]
    public void Clip_KeepsAnUnreadableBoundaryOperandAndWarns()
    {
        using var input = new StringReader(ConicClip("IFCELLIPSE(#6,1000.,500.)", "$"));
        var model = IfcModel.Open(input);
        AssertUnreadableFirstOperandCanBeSaved(model);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Clip_RoundTripsAFullConicMadeOfTrimmedArcs(IfcSchema schema, bool ellipse)
    {
        string basis = ellipse ? "IFCELLIPSE(#101,1000.,500.)" : "IFCCIRCLE(#101,1000.)";
        string start = ellipse ? "IFCPARAMETERVALUE(0.)" : "#117";
        string end = ellipse ? "IFCPARAMETERVALUE(3.141592653589793)" : "#118";
        string preference = ellipse ? ".PARAMETER." : ".CARTESIAN.";
        // The second arc follows its parent backwards only for the ellipse case.
        string secondEndpoints = ellipse ? $"({start}),({end})" : $"({end}),({start})";
        string secondSense = ellipse ? ".F." : ".T.";
        string source = ConicClip("IFCCOMPOSITECURVE((#115,#116),.F.)", ellipse ? "#110" : "$")
            .Replace("#103=", $"""
                #112={basis};
                #113=IFCTRIMMEDCURVE(#112,({start}),({end}),.T.,{preference});
                #114=IFCTRIMMEDCURVE(#112,{secondEndpoints},{secondSense},{preference});
                #115=IFCCOMPOSITECURVESEGMENT(.CONTSAMEGRADIENTSAMECURVATURE.,.T.,#113);
                #116=IFCCOMPOSITECURVESEGMENT(.CONTSAMEGRADIENTSAMECURVATURE.,{secondSense},#114);
                #117=IFCCARTESIANPOINT((1200.,-300.));
                #118=IFCCARTESIANPOINT((-800.,-300.));
                #103=
                """, StringComparison.Ordinal);
        if (schema == IfcSchema.Ifc2x3)
            source = source.Replace("'IFC4'", "'IFC2X3'", StringComparison.Ordinal)
                .Replace("#22,$,.NOTDEFINED.)", "#22,$)", StringComparison.Ordinal);
        var model = IfcModel.Open(new StringReader(source));
        Assert.Equal(schema, model.Schema);
        for (int pass = 0; pass < 2; pass++)
        {
            string saved = model.ToStepString();
            var step = StepReader.Read(new StringReader(saved));
            var sweep = step.Find(Assert.Single(step.OfType("IFCBOOLEANCLIPPINGRESULT")).GetRef(1))!;
            Assert.Equal(ellipse ? "IFCELLIPSEPROFILEDEF" : "IFCCIRCLEPROFILEDEF", step.Find(sweep.GetRef(0))!.Type);
            (model, var mesh) = Open(saved);
            Assert.Empty(model.BooleanImportWarnings);
            var bounds = mesh.BoundingBox;
            double xRadius = ellipse ? 500 : 1000;
            Assert.Equal(200 - xRadius, bounds.Min.X, 8);
            Assert.Equal(200 + xRadius, bounds.Max.X, 8);
            Assert.Equal(-1300, bounds.Min.Y, 8);
            Assert.Equal(700, bounds.Max.Y, 8);
            Assert.Equal(0, bounds.Min.Z);
            Assert.Equal(1000, bounds.Max.Z);
            double volume = Math.PI * xRadius * 1_000_000;
            Assert.InRange(Volume(mesh), 0.95 * volume, volume);
            Assert.True(IsClosed(mesh));
        }

        // Repeating the same arc backwards closes the endpoints, but does not enclose the conic.
        string overlapping = source.Replace($"#114=IFCTRIMMEDCURVE(#112,{secondEndpoints},{secondSense},",
            $"#114=IFCTRIMMEDCURVE(#112,{secondEndpoints},{(ellipse ? ".T." : ".F.")},", StringComparison.Ordinal);
        Assert.NotEqual(source, overlapping);
        AssertUnreadableFirstOperandCanBeSaved(IfcModel.Open(new StringReader(overlapping)));
    }

    [Theory]
    [InlineData(false, false, 0, true)]
    [InlineData(true, false, 0, true)]
    [InlineData(true, false, 1, true)]
    [InlineData(true, false, 2, true)]
    [InlineData(true, false, 3, false)]
    [InlineData(true, false, 4, false)]
    [InlineData(true, true, 1, false)]
    public void Clip_RecognizesJoinedArcsWithEquivalentCircleBases(bool degrees, bool gap, int basisVariant, bool supported)
    {
        string source = ConicClip("IFCCOMPOSITECURVE((#115,#116),.F.)", "$")
            .Replace("#103=", $$"""
                #112=IFCCIRCLE(#101,1000.);
                #113=IFCTRIMMEDCURVE(#112,{{(degrees ? "(IFCPARAMETERVALUE(10.)),(IFCPARAMETERVALUE(190.)),.T.,.PARAMETER." : "(#117),(#118),.T.,.CARTESIAN.")}});
                #114=IFCTRIMMEDCURVE(#112,{{(degrees ? $"(IFCPARAMETERVALUE({(gap ? "200." : "190.")})),(IFCPARAMETERVALUE(370.))" : "(IFCPARAMETERVALUE(4.068887871591405)),(IFCPARAMETERVALUE(0.9272952180016122))")}},.T.,.PARAMETER.);
                #115=IFCCOMPOSITECURVESEGMENT(.CONTSAMEGRADIENTSAMECURVATURE.,.T.,#113);
                #116=IFCCOMPOSITECURVESEGMENT(.CONTSAMEGRADIENTSAMECURVATURE.,.T.,#114);
                #117=IFCCARTESIANPOINT((800.,500.));
                #118=IFCCARTESIANPOINT((-400.,-1100.));
                #103=
                """, StringComparison.Ordinal);
        if (basisVariant != 0)
        {
            string basis = basisVariant switch
            {
                1 => "IFCCIRCLE(#101,1000.)",
                2 => "IFCCIRCLE(#120,1000.)",
                3 => "IFCCIRCLE(#101,1001.)",
                _ => "IFCCIRCLE(#121,1000.)",
            };
            source = source.Replace("#114=IFCTRIMMEDCURVE(#112,", $"""
                #119={basis};
                #120=IFCAXIS2PLACEMENT2D(#100,#122);
                #121=IFCAXIS2PLACEMENT2D(#100,#123);
                #122=IFCDIRECTION((2.,0.));
                #123=IFCDIRECTION((0.,1.));
                #114=IFCTRIMMEDCURVE(#119,
                """, StringComparison.Ordinal);
        }
        if (degrees)
            source = source.Replace("#2=IFCUNITASSIGNMENT((#3));", """
                #2=IFCUNITASSIGNMENT((#3,#204));
                #201=IFCSIUNIT(*,.PLANEANGLEUNIT.,$,.RADIAN.);
                #202=IFCDIMENSIONALEXPONENTS(0,0,0,0,0,0,0);
                #203=IFCMEASUREWITHUNIT(IFCPLANEANGLEMEASURE(0.017453292519943295),#201);
                #204=IFCCONVERSIONBASEDUNIT(#202,.PLANEANGLEUNIT.,'DEGREE',#203);
                """, StringComparison.Ordinal);
        var model = IfcModel.Open(new StringReader(source));
        if (!supported)
        {
            AssertUnreadableFirstOperandCanBeSaved(model);
            return;
        }

        for (int pass = 0; pass < 2; pass++)
        {
            Assert.Empty(model.BooleanImportWarnings);
            string saved = model.ToStepString();
            var step = StepReader.Read(new StringReader(saved));
            var sweep = step.Find(Assert.Single(step.OfType("IFCBOOLEANCLIPPINGRESULT")).GetRef(1))!;
            Assert.Equal("IFCCIRCLEPROFILEDEF", step.Find(sweep.GetRef(0))!.Type);
            (model, var mesh) = Open(saved);
            Assert.Equal(new IfcVector3(-800, -1300, 0), mesh.BoundingBox.Min);
            Assert.Equal(new IfcVector3(1200, 700, 1000), mesh.BoundingBox.Max);
            Assert.InRange(Volume(mesh), 0.95 * Math.PI * 1e9, Math.PI * 1e9);
            Assert.True(IsClosed(mesh));
        }
    }

    // Print controls between the tokens of a trim are not part of its point or its parameter value.
    [Theory]
    [InlineData("(#117)", "(\\N\\#117)")]
    [InlineData("(#118)", "(#118\\F\\)")]
    [InlineData("(IFCPARAMETERVALUE(0.))", "(\\N\\IFCPARAMETERVALUE(0.))")]
    [InlineData("(IFCPARAMETERVALUE(0.))", "(IFCPARAMETERVALUE\\N\\(0.))")]
    [InlineData("(IFCPARAMETERVALUE(0.))", "(IFCPARAMETERVALUE(\\F\\0.))")]
    [InlineData("(IFCPARAMETERVALUE(0.))", "(IFCPARAMETERVALUE(0.\\N\\)\\F\\)")]
    public void Clip_ReadsConicTrimsBesidePrintControls(string trim, string separated)
    {
        string source = ConicClip("IFCCOMPOSITECURVE((#115,#116),.F.)", "$")
            .Replace("#103=", """
                #112=IFCCIRCLE(#101,1000.);
                #113=IFCTRIMMEDCURVE(#112,(#117),(#118),.T.,.CARTESIAN.);
                #114=IFCTRIMMEDCURVE(#112,(IFCPARAMETERVALUE(3.141592653589793)),(IFCPARAMETERVALUE(0.)),.T.,.PARAMETER.);
                #115=IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.,.T.,#113);
                #116=IFCCOMPOSITECURVESEGMENT(.CONTINUOUS.,.T.,#114);
                #117=IFCCARTESIANPOINT((1200.,-300.));
                #118=IFCCARTESIANPOINT((-800.,-300.));
                #103=
                """, StringComparison.Ordinal);
        Assert.Contains(trim, source, StringComparison.Ordinal);

        var (model, mesh) = Open(source.Replace(trim, separated, StringComparison.Ordinal));

        Assert.Empty(model.BooleanImportWarnings);
        Assert.Equal(new IfcVector3(-800, -1300, 0), mesh.BoundingBox.Min);
        Assert.Equal(new IfcVector3(1200, 700, 1000), mesh.BoundingBox.Max);
        (model, var saved) = Open(model.ToStepString());
        Assert.Empty(model.BooleanImportWarnings);
        Assert.Equal(mesh.BoundingBox.Min, saved.BoundingBox.Min);
        Assert.Equal(mesh.BoundingBox.Max, saved.BoundingBox.Max);
    }

    internal static void AssertUnreadableFirstOperandCanBeSaved(IfcModel model)
    {
        Assert.Contains(model.BooleanImportWarnings, w => w.Contains("skipped first operand", StringComparison.Ordinal));
        Assert.Equal(0, Assert.Single(model.AllElements).Mesh?.TriangleCount ?? 0);
        var step = StepReader.Read(new StringReader(model.ToStepString()));
        var clip = Assert.Single(step.OfType("IFCBOOLEANCLIPPINGRESULT"));
        var sweep = step.Find(clip.GetRef(1))!;
        Assert.Equal("IFCARBITRARYCLOSEDPROFILEDEF", step.Find(sweep.GetRef(0))!.Type);
    }

    private static string ConicClip(string curve, string reference) => Model($"""
        #100=IFCCARTESIANPOINT((200.,-300.));
        #101=IFCAXIS2PLACEMENT2D(#100,{reference});
        #102={curve};
        #103=IFCARBITRARYCLOSEDPROFILEDEF(.AREA.,'Section',#102);
        #104=IFCEXTRUDEDAREASOLID(#103,#6,#9,2000.);
        #105=IFCCARTESIANPOINT((0.,0.,1000.));
        #106=IFCAXIS2PLACEMENT3D(#105,$,$);
        #107=IFCPLANE(#106);
        #108=IFCHALFSPACESOLID(#107,.F.);
        #109=IFCBOOLEANCLIPPINGRESULT(.DIFFERENCE.,#104,#108);
        #110=IFCDIRECTION((0.,1.));
        """, 109).Replace("'Body','CSG'", "'Body','Clipping'", StringComparison.Ordinal);

    private static (IfcModel Model, IfcMesh Mesh) Open(string ifc)
    {
        var model = IfcModel.Open(new StringReader(ifc));
        var mesh = Assert.Single(model.AllElements).Mesh;
        Assert.NotNull(mesh);
        return (model, mesh);
    }

    [Theory]
    [InlineData("DIFFERENCE", VolumeA - 3000)]
    [InlineData("INTERSECTION", 3000)]
    [InlineData("UNION", VolumeA + 8000 - 3000)]
    public void SolidSecondOperand_IsEvaluated(string op, double expected)
    {
        // B: 20 x 20 x 20 mm, x in [-5, 15], y in [-10, 10], z in [40, 60]; it shares 15 x 10 x 20 = 3000 mm³ with A.
        string items = BoxA + "\n" + Box(110, 5, 0, 40, 20, 20, 20) + $"\n#120=IFCBOOLEANRESULT(.{op}.,#103,#113);";
        var (model, mesh) = Open(Model(items, 120));

        Assert.Empty(model.BooleanImportWarnings);
        Assert.Equal(expected, Volume(mesh), 1e-6 * expected);
        Assert.True(IsClosed(mesh));
    }

    [Theory]
    [InlineData("DIFFERENCE", VolumeA)]
    [InlineData("INTERSECTION", 0)]
    [InlineData("UNION", VolumeA + 8000)]
    public void DisjointSolidSecondOperand_IsEvaluatedWithoutWarning(string op, double expected)
    {
        string items = BoxA + "\n" + Box(110, 100, 0, 0, 20, 20, 20) + $"\n#120=IFCBOOLEANRESULT(.{op}.,#103,#113);";
        var (model, mesh) = Open(Model(items, 120));

        Assert.Empty(model.BooleanImportWarnings);
        Assert.Equal(expected, Volume(mesh), 1e-6);
    }

    [Fact]
    public void UnionOfFaceTouchingBoxes_RemovesSharedFacesAndSupportsFurtherCuts()
    {
        string items = string.Join('\n', Box(100, 0, 0, 0, 2, 2, 2), Box(110, 2, 0, 0, 2, 2, 2),
            Box(130, 2, 0, 0.5, 1, 3, 1), "#120=IFCBOOLEANRESULT(.UNION.,#103,#113);");
        var (union, mesh) = Open(Model(items, 120));
        Assert.Empty(union.BooleanImportWarnings);
        Assert.Equal(40, IfcQuantityCalculator.ComputeMeshSurfaceArea(mesh), 1e-9);
        Assert.True(IsClosed(mesh));

        var (cut, cutMesh) = Open(Model(items + "\n#121=IFCBOOLEANRESULT(.DIFFERENCE.,#120,#133);", 121));
        Assert.Empty(cut.BooleanImportWarnings);
        Assert.Equal(14, Volume(cutMesh), 1e-9);
        Assert.True(IsClosed(cutMesh));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NestedBooleanChains_AreEvaluated(bool nestSecond)
    {
        // C: 4 x 4 x 20 mm from z = 90 to 110 removes 4 x 4 x 10 = 160 mm³ more from A.
        string tree = nestSecond
            ? "#120=IFCBOOLEANRESULT(.UNION.,#113,#133);\n#121=IFCBOOLEANRESULT(.DIFFERENCE.,#103,#120);"
            : "#120=IFCBOOLEANRESULT(.DIFFERENCE.,#103,#113);\n#121=IFCBOOLEANRESULT(.DIFFERENCE.,#120,#133);";
        string items = string.Join('\n', BoxA, Box(110, 5, 0, 40, 20, 20, 20), Box(130, 0, 0, 90, 4, 4, 20), tree);
        var (model, mesh) = Open(Model(items, 121));

        Assert.Empty(model.BooleanImportWarnings);
        Assert.Equal(VolumeA - 3000 - 160, Volume(mesh), 1e-6 * VolumeA);
        Assert.True(IsClosed(mesh));
    }

    [Fact]
    public void FarFromTheOrigin_DifferenceKeepsItsVolume()
    {
        const double x = 1_000_000.25, y = 2_000_000.5;
        string items = Box(100, x, y, 0, 20, 10, 100) + "\n" + Box(110, x + 5, y, 40, 20, 20, 20)
            + "\n#120=IFCBOOLEANRESULT(.DIFFERENCE.,#103,#113);";
        var (model, mesh) = Open(Model(items, 120));

        Assert.Empty(model.BooleanImportWarnings);
        Assert.Equal(VolumeA - 3000, Volume(mesh), 1e-6 * VolumeA);
        Assert.Equal(x - 10, mesh.BoundingBox.Min.X);
        Assert.Equal(x + 10, mesh.BoundingBox.Max.X);
    }

    [Fact]
    public void OpenSecondOperand_KeepsFirstOperandAndWarns()
    {
        // A box surface without its top: not a closed solid.
        string items = BoxA + """

            #110=IFCCARTESIANPOINTLIST3D(((-5.,-10.,40.),(15.,-10.,40.),(15.,10.,40.),(-5.,10.,40.),(-5.,-10.,60.),(15.,-10.,60.),(15.,10.,60.),(-5.,10.,60.)));
            #111=IFCTRIANGULATEDFACESET(#110,$,.F.,((1,3,2),(1,4,3),(1,2,6),(1,6,5),(2,3,7),(2,7,6),(3,4,8),(3,8,7),(4,1,5),(4,5,8)),$);
            #120=IFCBOOLEANRESULT(.DIFFERENCE.,#103,#111);
            """;
        var (model, mesh) = Open(Model(items, 120));

        string warning = Assert.Single(model.BooleanImportWarnings);
        Assert.Contains("Boolean #120: Difference with this second operand is not evaluated", warning, StringComparison.Ordinal);
        Assert.Equal(VolumeA, Volume(mesh), 1e-6);
    }

    [Theory]
    [InlineData("IFCHALFSPACESOLID(#113,.T.)")]
    [InlineData("IFCBOXEDHALFSPACE(#113,.T.,#116)")]
    public void HalfSpaceClip_IsCapped(string halfSpace)
    {
        // The material lies below z = 25, so the difference keeps z in [25, 100].
        string items = string.Join('\n', BoxA, Plane(110, 0, 0, 25, 0, 0, 1),
            "#115=IFCCARTESIANPOINT((-1.,-1.,24.));", "#116=IFCBOUNDINGBOX(#115,2.,2.,2.);",
            $"#117={halfSpace};", "#120=IFCBOOLEANCLIPPINGRESULT(.DIFFERENCE.,#103,#117);");
        var (model, mesh) = Open(Model(items, 120));

        Assert.Empty(model.BooleanImportWarnings);
        Assert.Equal(20 * 10 * 75, Volume(mesh), 1e-6);
        Assert.True(IsClosed(mesh));
        Assert.Equal(new IfcVector3(-10, -5, 25), mesh.BoundingBox.Min);
    }

    [Theory]
    [InlineData("DIFFERENCE", ".F.")]
    [InlineData("INTERSECTION", ".T.")]
    public void ObliqueHalfSpace_KeepsTheExpectedVolume(string op, string flag)
    {
        // The plane y + z = 50 halves A; either way the kept part is 10 000 mm³.
        string items = string.Join('\n', BoxA, Plane(110, 0, 0, 50, 0, 1, 1),
            $"#117=IFCHALFSPACESOLID(#113,{flag});", $"#120=IFCBOOLEANRESULT(.{op}.,#103,#117);");
        var (model, mesh) = Open(Model(items, 120));

        Assert.Empty(model.BooleanImportWarnings);
        Assert.Equal(10000, Volume(mesh), 1e-6 * 10000);
        Assert.True(IsClosed(mesh));
    }

    [Fact]
    public void ChainedCuttersWithNearlyFlushFaces_StayClosed()
    {
        // Far from the origin, four 4 x 4 mm notches 20 mm deep are cut one after another into the face y = -5 of A.
        // Each notch ends a little off the previous one and off the top face, as authoring tools round coordinates.
        const double x = 70_000.25, y = 40_000.5, offset = 2e-5;
        var items = new List<string> { Box(100, x, y, 0, 20, 10, 100) };
        int previous = 103;
        for (int k = 0; k < 4; k++)
        {
            int id = 110 + 10 * k;
            double centre = x - 8 + 4 * k + 2 + k * offset;
            items.Add(Box(id, centre, y - 5, 80 + offset * (k + 1), 4, 4, 20));
            items.Add($"#{id + 5}=IFCBOOLEANRESULT(.DIFFERENCE.,#{previous},#{id + 3});");
            previous = id + 5;
        }
        var (model, mesh) = Open(Model(string.Join('\n', items), previous));

        Assert.Empty(model.BooleanImportWarnings);
        Assert.Equal(VolumeA - 4 * 2 * 20 * 4, Volume(mesh), 0.01);
        Assert.True(IsClosed(mesh));
    }

    [Fact]
    public void ChainedHalfSpaceClips_StayClosed()
    {
        string items = string.Join('\n', BoxA, Plane(110, 0, 0, 25, 0, 0, 1), "#117=IFCHALFSPACESOLID(#113,.T.);",
            Plane(130, 0, 0, 50, 0, 1, 1), "#137=IFCHALFSPACESOLID(#133,.F.);",
            "#120=IFCBOOLEANCLIPPINGRESULT(.DIFFERENCE.,#103,#117);", "#121=IFCBOOLEANCLIPPINGRESULT(.DIFFERENCE.,#120,#137);");
        var (model, mesh) = Open(Model(items, 121));

        // z in [25, 50 - y]: the height 25 - y averages 25 over y in [-5, 5].
        Assert.Empty(model.BooleanImportWarnings);
        Assert.Equal(20 * 10 * 25, Volume(mesh), 1e-6 * 5000);
        Assert.True(IsClosed(mesh));
    }

    // The base plane z = 50 is in object coordinates; the boundary lies in the Position's XY plane, whose origin is at
    // z = 1000 and whose X axis is the world Y axis. The boundary x in [0, 20], y in [-20, 20] therefore covers world
    // y in [0, 20], and the clip removes x in [-10, 10], y in [0, 5], z in [0, 50] from A: 5000 mm³.
    private const string BoundedPosition = """
        #140=IFCCARTESIANPOINT((0.,0.,1000.));
        #141=IFCDIRECTION((0.,1.,0.));
        #142=IFCAXIS2PLACEMENT3D(#140,#9,#141);
        """;

    [Theory]
    [InlineData("""
        #150=IFCCARTESIANPOINT((0.,-20.));
        #151=IFCCARTESIANPOINT((20.,-20.));
        #152=IFCCARTESIANPOINT((20.,20.));
        #153=IFCCARTESIANPOINT((0.,20.));
        #160=IFCPOLYLINE((#150,#151,#152,#153,#150));
        """)]
    [InlineData("""
        #150=IFCCARTESIANPOINTLIST2D(((0.,-20.),(20.,-20.),(20.,20.),(0.,20.)));
        #160=IFCINDEXEDPOLYCURVE(#150,(IFCLINEINDEX((1,2,3)),IFCLINEINDEX((3,4,1))),$);
        """)]
    [InlineData("""
        #150=IFCCARTESIANPOINTLIST2D(((0.,20.),(20.,20.),(20.,-20.),(0.,-20.)));
        #160=IFCINDEXEDPOLYCURVE(#150,$,$);
        """)]
    public void PolygonalBoundedHalfSpace_ClipsInsideItsBoundary(string boundary)
    {
        string items = string.Join('\n', BoxA, Plane(110, 0, 0, 50, 0, 0, 1), BoundedPosition, boundary,
            "#117=IFCPOLYGONALBOUNDEDHALFSPACE(#113,.T.,#142,#160);", "#120=IFCBOOLEANCLIPPINGRESULT(.DIFFERENCE.,#103,#117);");
        var (model, mesh) = Open(Model(items, 120));

        Assert.Empty(model.BooleanImportWarnings);
        Assert.Equal(VolumeA - 5000, Volume(mesh), 1e-6 * VolumeA);
        Assert.True(IsClosed(mesh));
    }

    [Fact]
    public void PolygonalBoundedHalfSpace_FollowsTheProductPlacement()
    {
        string items = string.Join('\n', BoxA, Plane(110, 0, 0, 50, 0, 0, 1), BoundedPosition,
            "#150=IFCCARTESIANPOINTLIST2D(((0.,-20.),(20.,-20.),(20.,20.),(0.,20.)));", "#160=IFCINDEXEDPOLYCURVE(#150,$,$);",
            "#117=IFCPOLYGONALBOUNDEDHALFSPACE(#113,.T.,#142,#160);", "#120=IFCBOOLEANCLIPPINGRESULT(.DIFFERENCE.,#103,#117);",
            "#170=IFCCARTESIANPOINT((100.,200.,300.));", "#171=IFCDIRECTION((1.,0.,0.));", "#172=IFCDIRECTION((0.,1.,0.));",
            "#173=IFCAXIS2PLACEMENT3D(#170,#171,#172);", "#174=IFCLOCALPLACEMENT($,#173);");
        var (model, mesh) = Open(Model(items, 120, "#174"));

        Assert.Equal(VolumeA - 5000, Volume(mesh), 1e-6 * VolumeA);
        // The stored tree is placed in world coordinates too and evaluates to the same body.
        var again = Assert.Single(model.AllElements).BooleanResult!.ToMesh();
        Assert.Equal(VolumeA - 5000, Volume(again), 1e-6 * VolumeA);
        Assert.Equal(mesh.BoundingBox.Min.X, again.BoundingBox.Min.X, 1e-9);
        Assert.Equal(mesh.BoundingBox.Max.Z, again.BoundingBox.Max.Z, 1e-9);
    }

    [Fact]
    public void PolygonalBoundedHalfSpace_WithUnsupportedBoundary_IsSkipped()
    {
        string items = string.Join('\n', BoxA, Plane(110, 0, 0, 50, 0, 0, 1), BoundedPosition,
            "#160=IFCCOMPOSITECURVE((),.F.);",
            "#117=IFCPOLYGONALBOUNDEDHALFSPACE(#113,.T.,#142,#160);", "#120=IFCBOOLEANCLIPPINGRESULT(.DIFFERENCE.,#103,#117);");
        var (model, mesh) = Open(Model(items, 120));

        string warning = Assert.Single(model.BooleanImportWarnings);
        Assert.Contains("Boolean #120: skipped second operand (IFCPOLYGONALBOUNDEDHALFSPACE #117)", warning, StringComparison.Ordinal);
        Assert.Equal(VolumeA, Volume(mesh), 1e-6);
    }

    internal static double Volume(IfcMesh mesh)
    {
        var origin = mesh.Vertices.Count == 0 ? IfcVector3.Zero : mesh.Vertices[0];
        double sum = 0;
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]] - origin;
            var b = mesh.Vertices[mesh.Indices[i + 1]] - origin;
            var c = mesh.Vertices[mesh.Indices[i + 2]] - origin;
            sum += IfcVector3.Dot(a, IfcVector3.Cross(b, c));
        }
        return Math.Abs(sum) / 6.0;
    }

    // Every directed edge is used once and its reverse once, after merging coincident vertices.
    internal static bool IsClosed(IfcMesh mesh)
    {
        var ids = new Dictionary<IfcVector3, int>();
        int Id(int index) => ids.TryGetValue(mesh.Vertices[index], out int id) ? id : ids[mesh.Vertices[index]] = ids.Count;
        var edges = new Dictionary<(int, int), int>();
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            for (int k = 0; k < 3; k++)
            {
                var edge = (Id(mesh.Indices[i + k]), Id(mesh.Indices[i + (k + 1) % 3]));
                edges[edge] = edges.GetValueOrDefault(edge) + 1;
            }
        }
        return edges.Count > 0 && edges.All(e => e.Value == 1 && edges.GetValueOrDefault((e.Key.Item2, e.Key.Item1)) == 1);
    }
}
