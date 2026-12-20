using IfcIO.Core;
using IfcIO.Geometry;
using Xunit;

namespace IfcIO.Tests;

public partial class SweptDiskImportTests
{
    private const string DegreeUnit = """
        #50=IFCSIUNIT(*,.PLANEANGLEUNIT.,$,.RADIAN.);
        #51=IFCDIMENSIONALEXPONENTS(0,0,0,0,0,0,0);
        #52=IFCCONVERSIONBASEDUNIT(#51,.PLANEANGLEUNIT.,'DEGREE',#53);
        #53=IFCMEASUREWITHUNIT(IFCPLANEANGLEMEASURE(0.0174532925199433),#50);
        """;

    private static IfcModel Open(
        string schema, string directrix, string points, string parameters, string inner = "$", bool useFallback = false,
        bool mapped = false, string entity = "IFCSWEPTDISKSOLID", string radius = "2.", bool degrees = false,
        string placementZ = "300.", bool extraBodyItem = false, string? angleUnit = null)
    {
        string ifc = $$"""
            ISO-10303-21;
            HEADER;
            FILE_SCHEMA(('{{schema}}'));
            ENDSEC;
            DATA;
            #1=IFCPROJECT('0YvctVUKr0kugbFTf53O9L',$,'Swept disks',$,$,$,$,(#7),#2);
            #2=IFCUNITASSIGNMENT((#3{{(degrees || angleUnit is not null ? ",#52" : "")}}));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);
            #4=IFCCARTESIANPOINT((100.,200.,{{placementZ}}));
            #5=IFCAXIS2PLACEMENT3D(#4,$,$);
            #6=IFCLOCALPLACEMENT($,#5);
            #7=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-05,#16,$);
            #8={{entity}}(#20,{{radius}},{{inner}},{{parameters}});
            #9=IFCSHAPEREPRESENTATION(#7,'Body','{{(mapped ? "MappedRepresentation" : "AdvancedSweptSolid")}}',
                ({{(mapped ? "#37" : extraBodyItem ? "#8,#30" : "#8")}}));
            #10=IFCPRODUCTDEFINITIONSHAPE($,$,(#9{{(useFallback ? ",#31" : "")}}));
            #11=IFCBUILDINGELEMENTPROXY('1YvctVUKr0kugbFTf53O9L',$,'Disk',$,$,#6,#10,$,$);
            #15=IFCCARTESIANPOINT((0.,0.,0.));
            #16=IFCAXIS2PLACEMENT3D(#15,$,$);
            #20={{directrix}};
            {{points}}
            {{angleUnit ?? (degrees ? DegreeUnit : "")}}
            ENDSEC;
            END-ISO-10303-21;
            """;
        return IfcModel.Open(new StringReader(ifc));
    }

    private static IfcMesh? Mesh(IfcModel model) => Assert.Single(model.AllElements).Mesh;

    [Theory]
    [InlineData("IFCSWEPTDISKSOLID", "0.5,0.5001")]
    [InlineData("IFCSWEPTDISKSOLIDPOLYGONAL", "0.5,0.5001,2.")]
    public void Open_ShortTrimmedDisk_KeepsBothCaps(string entity, string parameters)
    {
        var model = Open("IFC4", "IFCPOLYLINE((#21,#22))", """
            #21=IFCCARTESIANPOINT((0.,0.,0.));
            #22=IFCCARTESIANPOINT((0.,0.,10.));
            """, parameters, entity: entity);
        var mesh = Required(model);
        Assert.Equal(64, mesh.TriangleCount);
        AssertBox(mesh, new(98, 198, 305), new(102, 202, 305.001));
        AssertClosed(mesh);
        AssertSameBoundsAfterExport(model, mesh);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Open_DiskCollapsedByPlacement_IsSkippedOrReplaced(bool mapped, bool fallback)
    {
        IfcModel Read(string end, bool largeTranslation, bool useFallback) => Open("IFC4", "IFCPOLYLINE((#21,#22))", $$"""
            #21=IFCCARTESIANPOINT((0.,0.,0.));
            #22=IFCCARTESIANPOINT((0.,0.,10.));
            #31=IFCSHAPEREPRESENTATION(#7,'Body-FallBack','Tessellation',(#34));
            #33=IFCCARTESIANPOINTLIST3D(((0.,0.,0.),(0.,10.,10.),(0.,20.,0.)));
            #34=IFCTRIANGULATEDFACESET(#33,$,.F.,((1,2,3)),$);
            #35=IFCSHAPEREPRESENTATION(#7,'Body','AdvancedSweptSolid',(#8));
            #36=IFCREPRESENTATIONMAP(#16,#35);
            #37=IFCMAPPEDITEM(#36,#38);
            #38=IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#39,$,$);
            #39=IFCCARTESIANPOINT((0.,0.,{{(mapped && largeTranslation ? "1.E14" : "0.")}}));
            """, $"0.5,{end}", useFallback: useFallback, mapped: mapped,
            placementZ: !mapped && largeTranslation ? "1.E14" : "0.");

        var shortUntranslated = Required(Read("0.5001", largeTranslation: false, useFallback: false));
        Assert.Equal(0.001, shortUntranslated.BoundingBox.Max.Z - shortUntranslated.BoundingBox.Min.Z, 9);

        var longTranslated = Read("0.6", largeTranslation: true, useFallback: false);
        var valid = Required(longTranslated);
        Assert.Equal(64, valid.TriangleCount);
        Assert.Equal(1, valid.BoundingBox.Max.Z - valid.BoundingBox.Min.Z);
        var rebased = IfcMesh.Create(valid.Id, "Rebased tube", valid.Vertices.Select(p => p - valid.Vertices[0]).ToArray(), valid.Indices);
        Assert.Equal(PolygonArea(Radius), GeometryItemFile.Volume(rebased), 8);
        AssertSameBoundsAfterExport(longTranslated, valid);

        var collapsed = Read("0.5001", largeTranslation: true, useFallback: fallback);
        Assert.Contains(collapsed.SkippedRepresentationItems, item => item.ItemId == 8 && item.Reason.Contains("collapsed after placement"));
        var reopened = IfcModel.Open(new StringReader(collapsed.ToStepString()));
        if (fallback)
        {
            Assert.Equal(1, Required(collapsed).TriangleCount);
            Assert.Equal(1, Required(reopened).TriangleCount);
        }
        else
        {
            Assert.Null(Mesh(collapsed));
            Assert.Null(Mesh(reopened));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Open_SharedNestedDiskMap_ValidatesEachInstance(bool firstCollapses)
    {
        var body = new StepBody();
        int line = body.Add($"IFCPOLYLINE((#5,#{body.Point(0, 0, 10)}))");
        int disk = body.Add($"IFCSWEPTDISKSOLID(#{line},2.,$,0.5,0.5001)");
        int source = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','AdvancedSweptSolid',(#{disk}))");
        int map = body.Add($"IFCREPRESENTATIONMAP(#6,#{source})");
        int identity = body.Add("IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#5,$,$)");
        int nested = body.Add($"IFCMAPPEDITEM(#{map},#{identity})");
        int nestedSource = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','MappedRepresentation',(#{nested}))");
        int nestedMap = body.Add($"IFCREPRESENTATIONMAP(#6,#{nestedSource})");
        int shifted = body.Add($"IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#{body.Point(0, 0, 1e14)},$,$)");
        int first = body.Add($"IFCMAPPEDITEM(#{nestedMap},#{(firstCollapses ? shifted : identity)})");
        int second = body.Add($"IFCMAPPEDITEM(#{nestedMap},#{(firstCollapses ? identity : shifted)})");
        int secondRep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','MappedRepresentation',(#{second}))");
        int secondShape = body.Add($"IFCPRODUCTDEFINITIONSHAPE($,$,(#{secondRep}))");
        int secondProduct = body.Add($"IFCBUILDINGELEMENTPROXY('2YvctVUKr0kugbFTf53O9L',$,'Second item',$,$,#8,#{secondShape},$,$)");

        var model = GeometryItemFile.Open("IFC4", body, "MappedRepresentation", first);
        Assert.Equal(2, model.AllElements.Count());
        Assert.Null(model.AllElements.Single(element => element.Name == (firstCollapses ? "Item" : "Second item")).Mesh);
        var valid = Assert.IsType<IfcMesh>(model.AllElements.Single(element => element.Name == (firstCollapses ? "Second item" : "Item")).Mesh);
        Assert.Equal(64, valid.TriangleCount);
        Assert.Equal(0.001, valid.BoundingBox.Max.Z - valid.BoundingBox.Min.Z, 9);
        Assert.Equal(firstCollapses ? 11 : secondProduct, Assert.Single(model.SkippedRepresentationItems, item => item.ItemId == disk).ElementId);
    }

    [Fact]
    public void Open_ManyOccurrencesOfAHollowDiskMap_ReuseTheSourceWithinTheVertexBudget()
    {
        const int occurrences = 850;
        var body = new StepBody();
        int circleAxis = body.Axis(IfcVector3.Zero, IfcVector3.UnitZ);
        int circle = body.Add($"IFCCIRCLE(#{circleAxis},10.)");
        int directrix = body.Add($"IFCTRIMMEDCURVE(#{circle},(IFCPARAMETERVALUE(0.)),(IFCPARAMETERVALUE({StepBody.Real(Math.Tau)})),.T.,.PARAMETER.)");
        int disk = body.Add($"IFCSWEPTDISKSOLID(#{directrix},2.,1.,$,$)");
        int source = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','AdvancedSweptSolid',(#{disk}))");
        int map = body.Add($"IFCREPRESENTATIONMAP(#6,#{source})");
        int shift = body.Point(10, 20, 30);
        int target = body.Add($"IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#{shift},$,$)");
        int mapped = body.Add($"IFCMAPPEDITEM(#{map},#{target})");
        for (int i = 1; i < occurrences; i++)
        {
            string id = IfcGuid.ToIfcGuid(new Guid(i, 0, 0, new byte[8]));
            body.Add($"IFCBUILDINGELEMENTPROXY('{id}',$,'Hollow ring',$,$,#8,#10,$,$)");
        }

        var model = GeometryItemFile.Open("IFC4", body, "MappedRepresentation", mapped);
        Assert.Equal(occurrences, model.AllElements.Count());
        Assert.Empty(model.SkippedRepresentationItems);
        Assert.Empty(model.GeometryImportWarnings);
        Assert.All(model.AllElements, element =>
        {
            var mesh = Assert.IsType<IfcMesh>(element.Mesh);
            Assert.Equal(768, mesh.Vertices.Count);
            Assert.Equal(1536, mesh.TriangleCount);
            Assert.Equal(28, mesh.BoundingBox.Min.Z, 9);
            Assert.Equal(32, mesh.BoundingBox.Max.Z, 9);
        });
        AssertClosed(Assert.IsType<IfcMesh>(model.AllElements.First().Mesh));
    }

    [Fact]
    public void Open_TrimmedIfc2x3Polyline_AppliesBothParametersInTheirSegmentDomain()
    {
        var model = Open("IFC2X3", "IFCPOLYLINE((#21,#22,#23))", """
            #21=IFCCARTESIANPOINT((0.,0.,0.));
            #22=IFCCARTESIANPOINT((0.,0.,10.));
            #23=IFCCARTESIANPOINT((0.,0.,30.));
            """, "0.5,1.25");
        var mesh = Mesh(model);
        Assert.NotNull(mesh);
        AssertBox(mesh, new(98, 198, 305), new(102, 202, 315));
        AssertClosed(mesh);
        AssertSameBoundsAfterExport(model, mesh);
    }

    [Fact]
    public void Open_IndexedPolyline_CreatesMiterAndHollowCaps()
    {
        var model = Open("IFC4", "IFCINDEXEDPOLYCURVE(#21,(IFCLINEINDEX((2,3)),IFCLINEINDEX((3,1))),.F.)",
            "#21=IFCCARTESIANPOINTLIST3D(((20.,0.,10.),(0.,0.,0.),(0.,0.,10.)));", "$,$", inner: "1.");
        var mesh = Mesh(model);
        Assert.NotNull(mesh);
        AssertBox(mesh, new(98, 198, 300), new(120, 202, 312));
        AssertClosed(mesh);

        // At the bend the section follows the half-angle plane x + z = 410.
        var bend = mesh.Vertices.Where(p => p.X < 110 && p.Z > 302).ToArray();
        Assert.NotEmpty(bend);
        Assert.All(bend, point => Assert.Equal(410, point.X + point.Z, 9));
        Assert.DoesNotContain(mesh.Vertices, p => p == new IfcVector3(100, 200, 300));
        AssertSameBoundsAfterExport(model, mesh);
    }

    [Theory]
    [InlineData("-1.,1.", "$")]
    [InlineData("0.,2.", "$")]
    [InlineData("0.,1.", "3.")]
    [InlineData("*,1.", "$")]
    [InlineData("0.,1.", "*")]
    public void Open_InvalidParameters_DoesNotInventGeometry(string parameters, string inner)
    {
        var mesh = Mesh(Open("IFC4", "IFCPOLYLINE((#21,#22))",
            "#21=IFCCARTESIANPOINT((0.,0.,0.)); #22=IFCCARTESIANPOINT((0.,0.,10.));", parameters, inner));
        Assert.Null(mesh);
    }

    [Fact]
    public void Open_Ifc2x3RequiresTrimParameters()
    {
        Assert.Null(Mesh(Open("IFC2X3", "IFCPOLYLINE((#21,#22))",
            "#21=IFCCARTESIANPOINT((0.,0.,0.)); #22=IFCCARTESIANPOINT((0.,0.,10.));", "$,$")));
    }

    [Theory]
    [InlineData("IFC2X3", ".F.")]
    [InlineData("IFC4", ".U.")]
    public void Open_RejectsIndexedCurvesOutsideTheirSchemaOrWithInvalidFlag(string schema, string flag)
    {
        Assert.Null(Mesh(Open(schema, $"IFCINDEXEDPOLYCURVE(#21,$,{flag})",
            "#21=IFCCARTESIANPOINTLIST3D(((0.,0.,0.),(0.,0.,10.)));", "0.,1.")));
    }

    [Fact]
    public void Open_IndexedCurveWithACollinearArc_IsReadAsThePolylineThroughItsPoints()
    {
        var mesh = Mesh(Open("IFC4", "IFCINDEXEDPOLYCURVE(#21,(IFCARCINDEX((1,2,3))),.F.)",
            "#21=IFCCARTESIANPOINTLIST3D(((0.,0.,0.),(0.,10.,10.),(0.,20.,20.)));", "$,$"));
        Assert.NotNull(mesh);
        Assert.Equal(new IfcVector3(100, 200, 300), mesh.Vertices[^2]);
        Assert.Equal(new IfcVector3(100, 220, 320), mesh.Vertices[^1]);
        AssertClosed(mesh);
    }

    [Fact]
    public void Open_RedundantCollinearVertex_DoesNotBreakMiterAfterTrimming()
    {
        var mesh = Mesh(Open("IFC4", "IFCPOLYLINE((#21,#22,#23,#24))", """
            #21=IFCCARTESIANPOINT((0.,0.,0.));
            #22=IFCCARTESIANPOINT((9.,0.,0.));
            #23=IFCCARTESIANPOINT((10.,0.,0.));
            #24=IFCCARTESIANPOINT((10.,10.,0.));
            """, "0.5,3."));
        Assert.NotNull(mesh);
        AssertBox(mesh, new(104.5, 198, 298), new(112, 210, 302));
        AssertClosed(mesh);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Open_PartialSweptDiskBody_PrefersCompleteBodyFallback(bool mapped)
    {
        var model = Open("IFC4", "IFCPOLYLINE((#21,#22))", """
            #21=IFCCARTESIANPOINT((0.,0.,0.));
            #22=IFCCARTESIANPOINT((0.,0.,10.));
            #30=IFCSWEPTDISKSOLID(#32,2.,$,$,$);
            #31=IFCSHAPEREPRESENTATION(#7,'Body-FallBack','Tessellation',(#34));
            #32=IFCCIRCLE(#16,5.);
            #33=IFCCARTESIANPOINTLIST3D(((0.,0.,0.),(0.,10.,10.),(0.,20.,0.)));
            #34=IFCTRIANGULATEDFACESET(#33,$,.F.,((1,2,3)),$);
            #35=IFCSHAPEREPRESENTATION(#7,'Body','AdvancedSweptSolid',(#8,#30));
            #36=IFCREPRESENTATIONMAP(#16,#35);
            #37=IFCMAPPEDITEM(#36,#38);
            #38=IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#15,$,$);
            """, "$,$", useFallback: true, mapped: mapped, extraBodyItem: true);
        var mesh = Mesh(model);
        Assert.NotNull(mesh);
        Assert.Equal(1, mesh.TriangleCount);
    }

    private static void AssertSameBoundsAfterExport(IfcModel model, IfcMesh before)
    {
        var after = Mesh(IfcModel.Open(new StringReader(model.ToStepString())));
        Assert.NotNull(after);
        Assert.Equal(before.TriangleCount, after.TriangleCount);
        AssertBox(after, before.BoundingBox.Min, before.BoundingBox.Max);
        AssertClosed(after);
    }

    private static void AssertBox(IfcMesh mesh, IfcVector3 min, IfcVector3 max)
    {
        Assert.True((mesh.BoundingBox.Min - min).Length < 1e-9, $"Min: {mesh.BoundingBox.Min}, expected {min}");
        Assert.True((mesh.BoundingBox.Max - max).Length < 1e-9, $"Max: {mesh.BoundingBox.Max}, expected {max}");
    }

    private static void AssertClosed(IfcMesh mesh)
    {
        var edges = new Dictionary<(int, int), (int Count, int Balance)>();
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Indices[i];
            var b = mesh.Indices[i + 1];
            var c = mesh.Indices[i + 2];
            Add(a, b);
            Add(b, c);
            Add(c, a);
        }
        Assert.All(edges.Values, edge => Assert.Equal((2, 0), edge));

        void Add(int a, int b)
        {
            var key = a < b ? (a, b) : (b, a);
            var (count, balance) = edges.GetValueOrDefault(key);
            edges[key] = (count + 1, balance + (a < b ? 1 : -1));
        }
    }
}
