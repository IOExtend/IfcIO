using IfcIO.Geometry;
using IfcIO.Schema;
using IfcIO.Validation;
using Xunit;

namespace IfcIO.Tests;

public class VoidedProfileTests
{
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ProfileWithTwoHoles_RoundTripsAsAClosedExtrusion(IfcSchema schema)
    {
        var model = IfcModel.Create("Voided profiles", schema);
        var origin = new IfcVector3(20, 30, 4);
        var element = model.AddExtrudedRectangle("Two holes", 10, 8, 3, position: origin);
        element.Solid!.Profile = new IfcArbitraryProfileDefWithVoids(Rectangle(0, 0, 10, 8).Reverse(),
            [Rectangle(1, 1, 3, 4), Rectangle(7, 4, 8, 6).Reverse()], "Openings");

        string step = model.ToStepString();
        Assert.Contains("IFCARBITRARYPROFILEDEFWITHVOIDS", step);
        using var reader = new StringReader(step);
        var reopened = IfcModel.Open(reader);
        var actual = Assert.Single(reopened.AllElements);
        var profile = Assert.IsType<IfcArbitraryProfileDefWithVoids>(actual.Solid!.Profile);
        Assert.Equal("Openings", profile.ProfileName);
        Assert.Equal(2, profile.InnerBoundaries.Count);
        Assert.All(profile.InnerBoundaries, loop => Assert.Equal(4, loop.Count));
        Assert.Equal(72, IfcQuantityCalculator.ComputeProfileArea(profile), 9);
        Assert.Equal(52, IfcQuantityCalculator.ComputeProfilePerimeter(profile), 9);

        var mesh = Assert.IsType<IfcMesh>(actual.Mesh);
        Assert.Equal(origin, mesh.BoundingBox.Min);
        Assert.Equal(new IfcVector3(30, 38, 7), mesh.BoundingBox.Max);
        Assert.Equal(216, IfcQuantityCalculator.ComputeMeshVolume(mesh), 9);
        Assert.Equal(300, IfcQuantityCalculator.ComputeMeshSurfaceArea(mesh), 9);
        AssertWatertight(mesh);
        Assert.Equal(0, CapHits(mesh, 22, 32.5));
        Assert.Equal(0, CapHits(mesh, 27.5, 35));
        Assert.Equal(2, CapHits(mesh, 25, 33));
        Assert.Empty(reopened.RepresentationImportWarnings);
    }

    [Fact]
    public void VoidOutsideTheExterior_IsNotFilledOrWritten()
    {
        var profile = new IfcArbitraryProfileDefWithVoids(Rectangle(0, 0, 10, 8), [Rectangle(11, 1, 13, 3)]);
        var model = IfcModel.Create("Void outside", IfcSchema.Ifc4);
        var element = model.AddExtrudedRectangle("Invalid profile", 10, 8, 3);
        element.Solid!.Profile = profile;

        Assert.Equal(0, element.Solid.ToMesh().TriangleCount);
        Assert.Contains(IfcValidator.Validate(model).Issues, issue => issue.RuleId == "IFC_PROFILE_SECTION");
        Assert.Throws<InvalidDataException>(() => model.ToStepString());
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Open_VoidedProfileWithCurveType_IsReportedAndSkipped(IfcSchema schema)
    {
        var model = IfcModel.Create("Invalid profile type", schema);
        var element = model.AddExtrudedRectangle("Voided extrusion", 10, 8, 3, ifcType: "IFCWALL");
        element.Solid!.Profile = new IfcArbitraryProfileDefWithVoids(Rectangle(0, 0, 10, 8), [Rectangle(1, 1, 3, 4)]);
        string step = model.ToStepString().Replace("IFCARBITRARYPROFILEDEFWITHVOIDS(.AREA.,",
            "IFCARBITRARYPROFILEDEFWITHVOIDS(.CURVE.,", StringComparison.Ordinal);

        var reopened = IfcModel.Open(new StringReader(step));
        var actual = Assert.Single(reopened.AllElements);

        Assert.Null(actual.Solid);
        Assert.Null(actual.Mesh);
        Assert.Equal("IFCEXTRUDEDAREASOLID", Assert.Single(reopened.RepresentationImportWarnings).ItemType);
    }

    [Fact]
    public void Validate_VoidedRevolution_ReportsUnsupportedProfile()
    {
        var model = IfcModel.Create("Voided revolution", IfcSchema.Ifc4);
        var profile = new IfcArbitraryProfileDefWithVoids(Rectangle(1, 0, 11, 8), [Rectangle(2, 1, 4, 4)]);
        model.AddRevolvedSolid("Voided revolution", profile);

        var validation = IfcValidator.Validate(model);

        Assert.Contains(validation.Errors, issue => issue.RuleId == "IFC_REVOLVED_PROFILE");
        Assert.Throws<NotSupportedException>(() => model.ToStepString());
    }

    [Theory]
    [InlineData("IFC4", false)]
    [InlineData("IFC4", true)]
    [InlineData("IFC4X3_ADD2", false)]
    [InlineData("IFC4X3_ADD2", true)]
    public void Open_VoidedProfileWithIndexedRings_PreservesHoles(string schema, bool indexedOuter)
    {
        var model = IfcModel.Open(new StringReader(IndexedVoidFixture(indexedOuter, schema)));
        AssertIndexedVoid(model);
        if (schema == "IFC4")
            AssertIndexedVoid(IfcModel.Open(new StringReader(model.ToStepString())));
    }

    // A ring whose last point does not repeat its first is closed by it, as IfcOpenShell reads it
    [Theory]
    [InlineData(true, "((0.,0.),(10.,0.),(10.,8.),(0.,8.),(0.,0.))", "((0.,0.),(10.,0.),(10.,8.),(0.,8.))")]
    [InlineData(false, "IFCPOLYLINE((#26,#22,#23,#24,#26))", "IFCPOLYLINE((#26,#22,#23,#24))")]
    [InlineData(true, "((1.,1.),(1.,4.),(3.,4.),(3.,1.),(1.,1.))", "((1.,1.),(1.,4.),(3.,4.),(3.,1.))")]
    [InlineData(true, ",IFCLINEINDEX((3,2))),", "),")]
    public void Open_VoidedProfileWithAnOpenRing_ClosesIt(bool indexedOuter, string closed, string open)
    {
        string step = IndexedVoidFixture(indexedOuter);
        Assert.Contains(closed, step);
        var model = IfcModel.Open(new StringReader(step.Replace(closed, open, StringComparison.Ordinal)));
        AssertIndexedVoid(model);
        AssertIndexedVoid(IfcModel.Open(new StringReader(model.ToStepString())));
    }

    [Fact]
    public void Open_VoidedProfileWithIndexedArc_DoesNotFillOrDropTheHole()
    {
        string step = IndexedVoidFixture(true).Replace("IFCLINEINDEX((4,1,3))",
            "IFCARCINDEX((4,1,3))", StringComparison.Ordinal);
        AssertIndexedVoidSkipped(IfcModel.Open(new StringReader(step)));
    }

    [Theory]
    [InlineData(".T.")]
    [InlineData(".U.")]
    [InlineData("*")]
    public void Open_VoidedProfileWithInvalidOrTrueSelfIntersectionFlag_SkipsSweep(string flag)
    {
        string step = IndexedVoidFixture(true, innerSelfIntersect: flag);

        AssertIndexedVoidSkipped(IfcModel.Open(new StringReader(step)));
    }

    private static void AssertIndexedVoidSkipped(IfcModel model)
    {
        var element = Assert.Single(model.AllElements);
        Assert.Null(element.Solid);
        Assert.Null(element.Mesh);
        var warning = Assert.Single(model.RepresentationImportWarnings);
        Assert.Equal("IFCEXTRUDEDAREASOLID", warning.ItemType);
        Assert.Equal("IFCARBITRARYPROFILEDEFWITHVOIDS", warning.SweptProfileType);
    }

    private static void AssertIndexedVoid(IfcModel model)
    {
        var element = Assert.Single(model.AllElements);
        var profile = Assert.IsType<IfcArbitraryProfileDefWithVoids>(element.Solid?.Profile);
        Assert.Equal(2, profile.InnerBoundaries.Count);
        Assert.Equal(72, IfcQuantityCalculator.ComputeProfileArea(profile), 9);
        var mesh = Assert.IsType<IfcMesh>(element.Mesh);
        Assert.Equal(new IfcVector3(20, 30, 4), mesh.BoundingBox.Min);
        Assert.Equal(new IfcVector3(30, 38, 7), mesh.BoundingBox.Max);
        Assert.Equal(216, IfcQuantityCalculator.ComputeMeshVolume(mesh), 9);
        AssertWatertight(mesh);
        Assert.Equal(0, CapHits(mesh, 22, 32.5));
        Assert.Equal(0, CapHits(mesh, 27.5, 35));
        Assert.Equal(2, CapHits(mesh, 25, 33));
        Assert.Empty(model.RepresentationImportWarnings);
    }

    private static string IndexedVoidFixture(bool indexedOuter, string schema = "IFC4", string innerSelfIntersect = "$")
    {
        // One hole follows point-list order; the other uses shared line indices and ignores point 5.
        string tagList = schema == "IFC4X3_ADD2" ? ",$" : "";
        return $"""
            ISO-10303-21;
            HEADER;
            FILE_DESCRIPTION(('ViewDefinition [DesignTransferView]'),'2;1');
            FILE_NAME('indexed-voids.ifc','2026-01-01T00:00:00',(''),(''),'','','');
            FILE_SCHEMA(('{schema}'));
            ENDSEC;
            DATA;
            #1=IFCPROJECT('0YvctVUKr0kugbFTf53O9L',$,'Indexed voids',$,$,$,$,(#4),#2);
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #4=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-05,#5,$);
            #5=IFCAXIS2PLACEMENT3D(#6,$,$);
            #6=IFCCARTESIANPOINT((0.,0.,0.));
            #7=IFCLOCALPLACEMENT($,#5);
            #8=IFCAXIS2PLACEMENT3D(#9,$,$);
            #9=IFCCARTESIANPOINT((20.,30.,4.));
            #10=IFCDIRECTION((0.,0.,1.));
            #11=IFCCARTESIANPOINTLIST2D(((0.,0.),(10.,0.),(10.,8.),(0.,8.),(0.,0.)){tagList});
            #12=IFCINDEXEDPOLYCURVE(#11,$,.F.);
            #13=IFCCARTESIANPOINTLIST2D(((1.,1.),(1.,4.),(3.,4.),(3.,1.),(1.,1.)){tagList});
            #14=IFCINDEXEDPOLYCURVE(#13,$,{innerSelfIntersect});
            #15=IFCCARTESIANPOINTLIST2D(((8.,6.),(7.,4.),(7.,6.),(8.,4.),(90.,80.)){tagList});
            #16=IFCINDEXEDPOLYCURVE(#15,(IFCLINEINDEX((2,4)),IFCLINEINDEX((4,1,3)),IFCLINEINDEX((3,2))),.F.);
            #17=IFCARBITRARYPROFILEDEFWITHVOIDS(.AREA.,'Two holes',#{(indexedOuter ? 12 : 25)},(#14,#16));
            #18=IFCEXTRUDEDAREASOLID(#17,#8,#10,3.);
            #19=IFCSHAPEREPRESENTATION(#4,'Body','SweptSolid',(#18));
            #20=IFCPRODUCTDEFINITIONSHAPE($,$,(#19));
            #21=IFCBUILDINGELEMENTPROXY('1YvctVUKr0kugbFTf53O9L',$,'Prism',$,$,#7,#20,$,.NOTDEFINED.);
            #22=IFCCARTESIANPOINT((10.,0.));
            #23=IFCCARTESIANPOINT((10.,8.));
            #24=IFCCARTESIANPOINT((0.,8.));
            #25=IFCPOLYLINE((#26,#22,#23,#24,#26));
            #26=IFCCARTESIANPOINT((0.,0.));
            ENDSEC;
            END-ISO-10303-21;
            """;
    }

    private static IfcVector3[] Rectangle(double x0, double y0, double x1, double y1) =>
        [new(x0, y0, 0), new(x1, y0, 0), new(x1, y1, 0), new(x0, y1, 0)];

    private static void AssertWatertight(IfcMesh mesh)
    {
        var edges = new Dictionary<(int, int), int>();
        void Edge(int from, int to) => edges[(from, to)] = edges.GetValueOrDefault((from, to)) + 1;
        var ids = mesh.Indices;
        for (int i = 0; i < ids.Count; i += 3)
        {
            Edge(ids[i], ids[i + 1]);
            Edge(ids[i + 1], ids[i + 2]);
            Edge(ids[i + 2], ids[i]);
        }
        foreach (var (edge, count) in edges)
        {
            Assert.Equal(1, count);
            Assert.Equal(1, edges.GetValueOrDefault((edge.Item2, edge.Item1)));
        }
    }

    private static int CapHits(IfcMesh mesh, double x, double y)
    {
        var elevations = new HashSet<double>();
        var ids = mesh.Indices;
        for (int i = 0; i < ids.Count; i += 3)
        {
            var a = mesh.Vertices[ids[i]];
            var b = mesh.Vertices[ids[i + 1]];
            var c = mesh.Vertices[ids[i + 2]];
            if (a.Z != b.Z || a.Z != c.Z) continue;
            var point = new IfcVector3(x, y, a.Z);
            var d1 = IfcVector3.Cross(b - a, point - a).Z;
            var d2 = IfcVector3.Cross(c - b, point - b).Z;
            var d3 = IfcVector3.Cross(a - c, point - c).Z;
            if ((d1 >= 0 && d2 >= 0 && d3 >= 0) || (d1 <= 0 && d2 <= 0 && d3 <= 0))
                elevations.Add(a.Z);
        }
        return elevations.Count;
    }
}
