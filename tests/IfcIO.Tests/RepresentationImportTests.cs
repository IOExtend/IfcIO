using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Patch;
using IfcIO.Schema;
using IfcIO.Validation;
using Xunit;

namespace IfcIO.Tests;

public class RepresentationImportTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Open_RetainsUnevaluatedBooleanBodyAheadOfFallback(bool mapped)
    {
        var body = new StepBody();
        int host = Extrude("10000.", "2.", 0, 2);
        int cutter = Extrude("0.0005", "4.", -1, 4);
        int item = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{host},#{cutter})");
        int fallback = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','SweptSolid',(#{Extrude("1.", "1.", 0, 1)}))");
        if (mapped)
        {
            int representation = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','CSG',(#{item}))");
            int source = body.Add($"IFCREPRESENTATIONMAP(#6,#{representation})");
            int target = body.Add("IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#5,$,$)");
            item = body.Add($"IFCMAPPEDITEM(#{source},#{target})");
        }
        var model = GeometryItemFile.OpenWithFallback("IFC4", body, mapped ? "MappedRepresentation" : "CSG", fallback, item);
        var element = Assert.Single(model.AllElements);
        Assert.Equal(40_000, GeometryItemFile.SignedVolume(Assert.IsType<IfcMesh>(element.Mesh)), 6);
        Assert.Empty(model.SkippedRepresentationItems);
        Assert.Contains("not evaluated", Assert.Single(model.BooleanImportWarnings));
        var saved = StepReader.Read(new StringReader(model.ToStepString()));
        var merge = () => IfcPatch.Merge([IfcModel.Create("Millimetres", IfcSchema.Ifc4), model]);
        if (mapped)
        {
            Assert.Empty(saved.OfType("IFCBOOLEANRESULT")); // The map was already flattened by import.
            Assert.Throws<InvalidDataException>(merge);
        }
        else
        {
            Assert.NotNull(element.BooleanResult);
            Assert.Single(saved.OfType("IFCBOOLEANRESULT"));
            Assert.Single(StepReader.Read(new StringReader(merge().ToStepString())).OfType("IFCBOOLEANRESULT"));
        }

        int Extrude(string x, string y, int z, int height)
        {
            int profile = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,$,{x},{y})");
            int placement = body.Axis(new(0, 0, z), IfcVector3.UnitZ);
            return body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{placement},#{body.Direction(0, 0, 1)},{height}.)");
        }
    }

    private static IfcModel Read(string bodyItems, string additional = "", string representations = "#10", string? sourceName = null) =>
        IfcModel.Open(new StringReader($$"""
            ISO-10303-21;
            HEADER;
            FILE_DESCRIPTION(('Synthetic geometry diagnostics'),'2;1');
            FILE_NAME('body.ifc','2026-11-25T00:00:00',(''),(''),'','','');
            FILE_SCHEMA(('IFC4'));
            ENDSEC;
            DATA;
            #1=IFCPROJECT('0YvctVUKr0kugbFTf53O9L',$,'Geometry diagnostics',$,$,$,$,(#7),#2);
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);
            #4=IFCCARTESIANPOINT((0.,0.,0.));
            #5=IFCAXIS2PLACEMENT3D(#4,$,$);
            #7=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-05,#5,$);
            #9=IFCCARTESIANPOINTLIST3D(((0.,0.,0.),(10.,0.,0.),(0.,10.,0.)));
            #10=IFCSHAPEREPRESENTATION(#7,'Body',$,({{bodyItems}}));
            #11=IFCPRODUCTDEFINITIONSHAPE($,$,({{representations}}));
            #12=IFCWALL('1YvctVUKr0kugbFTf53O9L',$,'Wall',$,$,$,#11,$,$);
            #13=IFCTRIANGULATEDFACESET(#9,$,.F.,((1,2,3)),$);
            #14=IFCBOUNDINGBOX(#4,10.,10.,10.);
            {{additional}}
            ENDSEC;
            END-ISO-10303-21;
            """), sourceName);

    [Fact]
    public void Open_PartiallyReadBody_IdentifiesMissingAndUnsupportedItems()
    {
        var model = Read("#13,#14,#999");
        Assert.Equal(1, Assert.Single(model.AllElements).Mesh!.TriangleCount);
        Assert.Collection(model.RepresentationImportWarnings,
            first =>
            {
                Assert.Equal(10, first.RepresentationId);
                Assert.Equal(14, first.ItemId);
                Assert.Equal("IFCBOUNDINGBOX", first.ItemType);
                Assert.Equal("body.ifc", first.SourceName);
            },
            second =>
            {
                Assert.Equal(10, second.RepresentationId);
                Assert.Equal(999, second.ItemId);
                Assert.Null(second.ItemType);
            });
        var issues = model.Validate().Issues.Where(issue => issue.RuleId == "IFC_GEOMETRY_IMPORT");
        Assert.Equal(2, issues.Count());
        Assert.All(issues, issue => Assert.Equal(IfcIssueSeverity.Warning, issue.Severity));
    }

    [Fact]
    public void Open_SkippedAreaSweepsExposeTheReferencedProfile()
    {
        // The child rectangles touch, so the composite remains unsupported.
        var model = Read("#13,#20,#25,#26,#27,#14", """
            #20=IFCEXTRUDEDAREASOLID(#21,#5,#24,3.);
            #21=IfcCompositeProfileDef(.AREA.,'Twin',(#22,#23),$);
            #22=IFCRECTANGLEPROFILEDEF(.AREA.,'Left',#31,2.,2.);
            #23=IFCRECTANGLEPROFILEDEF(.AREA.,'Right',#32,2.,4.);
            #24=IFCDIRECTION((0.,0.,1.));
            #25=ifcextrudedareasolid(#21,#5,#24,3.);
            #26=IFCREVOLVEDAREASOLID(#21,#5,#30,1.5);
            #27=IFCEXTRUDEDAREASOLID(#29,#5,#24,3.);
            #29=IFCRECTANGLEPROFILEDEF(.AREA.,$,$,2.,2.);
            #30=IFCAXIS1PLACEMENT(#4,#24);
            #31=IFCAXIS2PLACEMENT2D(#33,$);
            #32=IFCAXIS2PLACEMENT2D(#34,$);
            #33=IFCCARTESIANPOINT((-3.,0.));
            #34=IFCCARTESIANPOINT((-1.,0.));
            """);
        Assert.Equal(13, Assert.Single(model.AllElements).Mesh!.TriangleCount);
        var warnings = model.RepresentationImportWarnings;
        Assert.Equal([14, 20, 25, 26], warnings.Select(w => w.ItemId));
        Assert.Null(warnings[0].SweptProfileId);
        Assert.Null(warnings[0].SweptProfileType);
        Assert.All(warnings.Skip(1), warning =>
        {
            Assert.Equal(21, warning.SweptProfileId);
            Assert.Equal("IFCCOMPOSITEPROFILEDEF", warning.SweptProfileType);
            Assert.Contains("Swept profile #21 (IFCCOMPOSITEPROFILEDEF).", warning.ToString(), StringComparison.Ordinal);
        });
        Assert.Contains(model.Validate().Issues, issue =>
            issue.RuleId == "IFC_GEOMETRY_IMPORT" && issue.Message.Contains("IFCCOMPOSITEPROFILEDEF", StringComparison.Ordinal));
    }

    [Fact]
    public void Open_SkippedAreaSweepRetainsTheIdOfAMissingProfile()
    {
        var model = Read("#13,#20", "#20=IFCEXTRUDEDAREASOLID(#21,#5,#22,3.); #22=IFCDIRECTION((0.,0.,1.));");
        var warning = Assert.Single(model.RepresentationImportWarnings);
        Assert.Equal(21, warning.SweptProfileId);
        Assert.Null(warning.SweptProfileType);
        Assert.Contains("Missing swept profile #21.", warning.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("IFCCARTESIANPOINT((1.,2.,3.))")]
    [InlineData("IFCUNKNOWNPROFILEDEF(.AREA.,$)")]
    public void Open_SkippedAreaSweepReportsWrongProfileReferenceWithoutAProfileType(string referencedEntity)
    {
        var model = Read("#13,#20", $"""
            #20=IFCEXTRUDEDAREASOLID(#21,#5,#22,3.);
            #21={referencedEntity};
            #22=IFCDIRECTION((0.,0.,1.));
            """);

        var warning = Assert.Single(model.RepresentationImportWarnings);
        Assert.Equal(21, warning.SweptProfileId);
        Assert.Null(warning.SweptProfileType);
        Assert.Contains("Invalid swept profile reference #21. Expected an IfcProfileDef.", warning.ToString());
    }

    [Theory]
    [InlineData("IFCEXTRUDEDAREASOLIDTAPERED", "#24,3.")]
    [InlineData("ifcrevolvedareasolidtapered", "#25,1.5")]
    public void Open_SkippedTaperedSweepReportsItsStartProfile(string itemType, string sweepParameters)
    {
        // The end circle has 16 vertices against the 4 of the start rectangle, so the extrusion cannot be interpolated.
        var model = Read("#13,#20", $"""
            #20={itemType}(#21,#5,{sweepParameters},#23);
            #21=IFCRECTANGLEPROFILEDEF(.AREA.,'Start',#26,2.,2.);
            #23=IFCCIRCLEPROFILEDEF(.AREA.,'End',#26,1.);
            #24=IFCDIRECTION((0.,0.,1.));
            #25=IFCAXIS1PLACEMENT(#4,#28);
            #26=IFCAXIS2PLACEMENT2D(#27,$);
            #27=IFCCARTESIANPOINT((4.,0.));
            #28=IFCDIRECTION((0.,1.,0.));
            """);

        var warning = Assert.Single(model.RepresentationImportWarnings);
        Assert.Equal(21, warning.SweptProfileId);
        Assert.Equal("IFCRECTANGLEPROFILEDEF", warning.SweptProfileType);
        Assert.Contains("Swept profile #21 (IFCRECTANGLEPROFILEDEF).", warning.ToString());
    }

    [Fact]
    public void Open_InstancedPartialBody_ReportsSourceItemOnce()
    {
        var model = Read("#23,#24", """
            #20=IFCSHAPEREPRESENTATION(#7,'Body',$,(#13,#14));
            #21=IFCREPRESENTATIONMAP(#5,#20);
            #22=IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#4,$,$);
            #23=IFCMAPPEDITEM(#21,#22);
            #24=IFCMAPPEDITEM(#21,#22);
            """);
        Assert.Equal(2, Assert.Single(model.AllElements).Mesh!.TriangleCount);
        var skipped = Assert.Single(model.RepresentationImportWarnings);
        Assert.Equal(20, skipped.RepresentationId);
        Assert.Equal(14, skipped.ItemId);
    }

    [Fact]
    public void Open_AlternativeRepresentationNotAttempted_IsNotReported()
    {
        var model = Read("#13", "#20=IFCSHAPEREPRESENTATION(#7,'Box','BoundingBox',(#14));", "#10,#20");
        Assert.Empty(model.RepresentationImportWarnings);
    }

    [Fact]
    public void Open_ExplicitFallbackPreservesGeometryAndWarningAboutPrimaryItem()
    {
        var model = Read("#14", "#20=IFCSHAPEREPRESENTATION(#7,'Body-FallBack','Tessellation',(#13));", "#10,#20");
        Assert.Equal(1, Assert.Single(model.AllElements).Mesh!.TriangleCount);
        Assert.Equal(new IfcRepresentationImportWarning(10, 14, "IFCBOUNDINGBOX") { SourceName = "body.ifc" },
            Assert.Single(model.RepresentationImportWarnings));
    }

    [Fact]
    public void Open_MissingRepresentation_IsReportedWithItsStepId()
    {
        var model = Read("#13", representations: "#999,#10");
        Assert.NotNull(Assert.Single(model.AllElements).Mesh);
        Assert.Equal(new IfcRepresentationImportWarning(999, null, null) { SourceName = "body.ifc" },
            Assert.Single(model.RepresentationImportWarnings));
    }

    [Fact]
    public void Open_BooleanWithoutReadableBase_ReportsTheItemInAPartialBody()
    {
        var model = Read("#13,#20", """
            #20=IFCBOOLEANRESULT(.DIFFERENCE.,#21,#13);
            #21=IFCBLOCK(#5,1.,1.,1.);
            """);
        Assert.Equal(1, Assert.Single(model.AllElements).Mesh!.TriangleCount);
        Assert.Equal(new IfcRepresentationImportWarning(10, 20, "IFCBOOLEANRESULT") { SourceName = "body.ifc" },
            Assert.Single(model.RepresentationImportWarnings));
    }

    [Fact]
    public void Merge_RetainsSourceLabelsWhenStepIdsAreReused()
    {
        var a = Read("#14", sourceName: "A.ifc");
        var b = Read("#14", sourceName: "B.ifc");
        var merged = IfcIO.Patch.IfcPatch.Merge([a, b]);
        Assert.Equal(["A.ifc", "B.ifc"], merged.RepresentationImportWarnings.Select(warning => warning.SourceName));
    }
}
