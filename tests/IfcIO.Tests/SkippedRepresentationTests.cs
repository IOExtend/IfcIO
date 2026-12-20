using System.Text;
using IfcIO.Cli;
using IfcIO.Geometry;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;
using static IfcIO.Tests.GeometryItemFile;

namespace IfcIO.Tests;

/// <summary>
/// Elements with several representation items import every readable item into one mesh, and the items that
/// cannot be read are listed per element with a reason while the rest still imports.
/// </summary>
[Collection(ConsoleErrorGroup.Name)]
public sealed class SkippedRepresentationTests
{
    private const string Guid1 = "1YvctVUKr0kugbFTf53O9L";
    private const string Guid2 = "2YvctVUKr0kugbFTf53O9L";
    private const string Guid3 = "3YvctVUKr0kugbFTf53O9L";
    private const string Guid4 = "4YvctVUKr0kugbFTf53O9L";

    // Items shared by the tests: #30 is a 2 x 3 x 4 box around the Z axis, #33 a 2 x 3 x 2 box at x = 10,
    // #41 a tetrahedron at x = 20 and #51 a CSG solid, which the importer does not read.
    private const string Items = """
        #20=IFCRECTANGLEPROFILEDEF(.AREA.,$,#21,2.,3.);
        #21=IFCAXIS2PLACEMENT2D(#22,$);
        #22=IFCCARTESIANPOINT((0.,0.));
        #24=IFCDIRECTION((0.,0.,1.));
        #30=IFCEXTRUDEDAREASOLID(#20,#6,#24,4.);
        #31=IFCAXIS2PLACEMENT3D(#32,$,$);
        #32=IFCCARTESIANPOINT((10.,0.,0.));
        #33=IFCEXTRUDEDAREASOLID(#20,#31,#24,2.);
        #40=IFCCARTESIANPOINTLIST3D(((20.,0.,0.),(21.,0.,0.),(20.,1.,0.),(20.,0.,1.)));
        #41=IFCTRIANGULATEDFACESET(#40,$,.F.,((1,3,2),(1,2,4),(1,4,3),(2,3,4)),$);
        #50=IFCBLOCK(#6,1.,1.,1.);
        #51=IFCCSGSOLID(#50);
        """;

    private static IfcModel Open(string products, string extra = "", string sourceName = "diag.ifc") =>
        IfcModel.Open(new StringReader(Source(products, extra)), sourceName);

    private static string Source(string products, string extra = "") => $$"""
        ISO-10303-21;
        HEADER;
        FILE_SCHEMA(('IFC4'));
        ENDSEC;
        DATA;
        #1=IFCPROJECT('0YvctVUKr0kugbFTf53O9L',$,'Diagnostics',$,$,$,$,(#7),#2);
        #2=IFCUNITASSIGNMENT((#3,#4));
        #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
        #4=IFCSIUNIT(*,.PLANEANGLEUNIT.,$,.RADIAN.);
        #5=IFCCARTESIANPOINT((0.,0.,0.));
        #6=IFCAXIS2PLACEMENT3D(#5,$,$);
        #7=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-05,#6,$);
        #8=IFCLOCALPLACEMENT($,#6);
        {{Items}}
        {{extra}}
        {{products}}
        ENDSEC;
        END-ISO-10303-21;
        """;

    /// <summary>A wall with one shape representation per (identifier, items) pair, numbered from <paramref name="id"/>.</summary>
    private static string Wall(int id, string globalId, string name, params (string Identifier, string Items)[] representations)
    {
        var text = new StringBuilder();
        var ids = representations.Select((_, index) => id + 2 + index).ToArray();
        text.Append(FormattableString.Invariant($"#{id}=IFCWALL('{globalId}',$,'{name}',$,$,#8,#{id + 1},$,$);\n"));
        text.Append(FormattableString.Invariant($"#{id + 1}=IFCPRODUCTDEFINITIONSHAPE($,$,({string.Join(",", ids.Select(repId => "#" + repId))}));\n"));
        for (int i = 0; i < representations.Length; i++)
            text.Append(FormattableString.Invariant($"#{ids[i]}=IFCSHAPEREPRESENTATION(#7,'{representations[i].Identifier}','SweptSolid',({representations[i].Items}));\n"));
        return text.ToString();
    }

    private static string Wall(int id, string globalId, string name, string bodyItems) =>
        Wall(id, globalId, name, ("Body", bodyItems));

    [Fact]
    public void Open_ElementWithTwoItems_ImportsOneMergedMesh()
    {
        var merged = Mesh(Open(Wall(100, Guid1, "Two boxes", "#30,#33")));
        var first = Mesh(Open(Wall(100, Guid1, "Box A", "#30")))!;
        var second = Mesh(Open(Wall(100, Guid1, "Box B", "#33")))!;

        Assert.NotNull(merged);
        Assert.Equal(first.TriangleCount + second.TriangleCount, merged.TriangleCount);
        Assert.Equal(first.Vertices.Count + second.Vertices.Count, merged.Vertices.Count);
        Assert.Equal(24.0 + 12.0, Volume(merged), 9);
        // The second box keeps its own placement at x = 10.
        AssertBox(merged, new(-1, -1.5, 0), new(11, 1.5, 4));
    }

    [Fact]
    public void Open_ItemsOfDifferentKinds_AreMergedWithoutReportingAnything()
    {
        var model = Open(Wall(100, Guid1, "Mixed", "#30,#41,#33"));
        var mesh = Mesh(model)!;

        Assert.Equal(24.0 + 12.0 + 1.0 / 6.0, Volume(mesh), 9);
        AssertBox(mesh, new(-1, -1.5, 0), new(21, 1.5, 4));
        Assert.Empty(model.SkippedRepresentationItems);
        Assert.Empty(model.RepresentationImportWarnings);
        Assert.True(model.RepresentationImportSummary.IsClean);
        Assert.Equal(string.Empty, model.RepresentationImportSummary.ToString());
        Assert.Equal(1, model.RepresentationImportSummary.ElementsWithGeometry);
        Assert.Equal(3, model.RepresentationImportSummary.ImportedItems);
    }

    [Fact]
    public void Open_UnsupportedItem_IsListedWithItsElementAndReasonWhileTheRestImports()
    {
        var model = Open(Wall(100, Guid1, "Wall with a CSG item", "#30,#51,#33"));

        // Both boxes import; the CSG solid between them is left out.
        Assert.Equal(24.0 + 12.0, Volume(Mesh(model)!), 9);

        var skipped = Assert.Single(model.SkippedRepresentationItems);
        Assert.Equal(100, skipped.ElementId);
        Assert.Equal(Guid1, skipped.ElementGlobalId);
        Assert.Equal("Wall with a CSG item", skipped.ElementName);
        Assert.Equal("IFCWALL", skipped.ElementType);
        Assert.Equal(102, skipped.RepresentationId);
        Assert.Equal("Body", skipped.RepresentationIdentifier);
        Assert.Equal("SweptSolid", skipped.RepresentationType);
        Assert.Equal(51, skipped.ItemId);
        Assert.Equal("IFCCSGSOLID", skipped.ItemType);
        Assert.Equal("unsupported representation item type IFCCSGSOLID", skipped.Reason);
        Assert.Equal("diag.ifc", skipped.SourceName);
        Assert.Equal(
            $"Element #100 'Wall with a CSG item' (IFCWALL, GlobalId {Guid1}): representation #102 (Body, SweptSolid), "
            + "skipped item #51 (IFCCSGSOLID): unsupported representation item type IFCCSGSOLID. Source: diag.ifc",
            skipped.ToString());

        // The per-item warning of earlier versions is still there.
        var warning = Assert.Single(model.RepresentationImportWarnings);
        Assert.Equal((102, 51, "IFCCSGSOLID"), (warning.RepresentationId, warning.ItemId, warning.ItemType));
    }

    // Wall 4 also lists a representation that is not in the file.
    private static IfcModel OpenSeveralElements() => Open(
        Wall(100, Guid1, "Wall 1", "#30,#51")
        + Wall(110, Guid2, "Wall 2", "#33")
        + Wall(120, Guid3, "Wall 3", "#51,#41,#998")
        + Wall(130, Guid4, "Wall 4", ("Body", "#30,#150")).Replace("(#132)", "(#999,#132)"),
        "#150=IFCBOUNDINGBOX(#5,1.,1.,1.);");

    [Fact]
    public void Open_SkippedItems_AreListedPerElementInReadingOrder()
    {
        var model = OpenSeveralElements();

        Assert.Equal(
            [
                ("Wall 1", 102, 51, "IFCCSGSOLID", "unsupported representation item type IFCCSGSOLID"),
                ("Wall 3", 122, 51, "IFCCSGSOLID", "unsupported representation item type IFCCSGSOLID"),
                ("Wall 3", 122, 998, null, "the item does not exist in the file"),
                ("Wall 4", 999, null, null, "the representation does not exist in the file"),
                ("Wall 4", 132, 150, "IFCBOUNDINGBOX", "unsupported representation item type IFCBOUNDINGBOX"),
            ],
            model.SkippedRepresentationItems.Select(item =>
                (item.ElementName, item.RepresentationId, item.ItemId, item.ItemType, item.Reason)));
        Assert.Equal([100, 120, 120, 130, 130], model.SkippedRepresentationItems.Select(item => item.ElementId));
        Assert.Equal(
            $"Element #130 'Wall 4' (IFCWALL, GlobalId {Guid4}): representation #999, skipped: the representation does not exist in the file. Source: diag.ifc",
            model.SkippedRepresentationItems[3].ToString());
        Assert.Equal(
            $"Element #120 'Wall 3' (IFCWALL, GlobalId {Guid3}): representation #122 (Body, SweptSolid), skipped item #998: the item does not exist in the file. Source: diag.ifc",
            model.SkippedRepresentationItems[2].ToString());
    }

    [Fact]
    public void Open_SkippedItems_AreSummarisedForTheWholeImport()
    {
        var summary = OpenSeveralElements().RepresentationImportSummary;

        Assert.Equal(4, summary.ElementsWithGeometry);
        Assert.Equal(3, summary.ElementsWithSkippedItems);
        Assert.Equal(4, summary.ImportedItems); // one readable item in each wall
        Assert.Equal(4, summary.SkippedItems);
        Assert.Equal(1, summary.MissingRepresentations);
        Assert.False(summary.IsClean);
        Assert.Equal(
            [("IFCBOUNDINGBOX", 1), ("IFCCSGSOLID", 2), ("missing entity", 1)],
            summary.SkippedItemsByType.Select(pair => (pair.Key, pair.Value)));
        Assert.Equal(
            "4 representation item(s) skipped (IFCBOUNDINGBOX: 1, IFCCSGSOLID: 2, missing entity: 1), 1 missing representation(s) "
            + "on 3 element(s); 4 item(s) imported into 4 element(s) with geometry.",
            summary.ToString());
    }

    [Theory]
    // The swept area is not a profile at all, or is missing, or is a profile the importer cannot build.
    [InlineData("IFCEXTRUDEDAREASOLID(#71,#6,#24,3.)", "#71=IFCCARTESIANPOINT((1.,2.,3.));",
        "the swept area #71 is not an IfcProfileDef")]
    [InlineData("IFCEXTRUDEDAREASOLID(#71,#6,#24,3.)", "",
        "the swept area #71 does not exist in the file")]
    [InlineData("IFCEXTRUDEDAREASOLID(#71,#6,#24,3.)",
        "#71=IFCCOMPOSITEPROFILEDEF(.AREA.,'Twin',(#72,#73),$);"
        + "#72=IFCRECTANGLEPROFILEDEF(.AREA.,'Left',#74,2.,2.);#73=IFCRECTANGLEPROFILEDEF(.AREA.,'Right',#75,2.,4.);"
        + "#74=IFCAXIS2PLACEMENT2D(#76,$);#75=IFCAXIS2PLACEMENT2D(#77,$);"
        + "#76=IFCCARTESIANPOINT((-3.,0.));#77=IFCCARTESIANPOINT((-1.,0.));",
        "the swept area #71 (IFCCOMPOSITEPROFILEDEF) is an unsupported or invalid profile")]
    // Readers that know their own reason report it.
    [InlineData("IFCEXTRUDEDAREASOLIDTAPERED(#20,#6,#24,3.,#71)", "#71=IFCCIRCLEPROFILEDEF(.AREA.,$,#21,1.);",
        "the swept area has 4 vertices but the end swept area has 16; only matching vertex counts are interpolated")]
    [InlineData("IFCSWEPTDISKSOLID(#71,0.,$,$,$)", "#71=IFCPOLYLINE((#5,#72));#72=IFCCARTESIANPOINT((0.,0.,5.));",
        "the radius is not a positive number")]
    [InlineData("IFCSWEPTDISKSOLID(#71,0.1,$,$,$)", "#71=IFCELLIPSE(#6,2.,1.);",
        "the directrix IFCELLIPSE #71 cannot be read (unsupported curve or invalid path)")]
    [InlineData("IFCFACETEDBREPWITHVOIDS(#999,())", "", "the outer shell is missing")]
    [InlineData("IFCADVANCEDBREP(#999)", "", "the outer shell is missing")]
    [InlineData("IFCMAPPEDITEM(#999,#71)", "#71=IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#5,$,$);",
        "the representation map #999 is missing, not an IfcRepresentationMap, or has no readable items")]
    // Types without a reader, however closely related to one that has.
    [InlineData("IFCREVOLVEDAREASOLIDTAPERED(#20,#6,#72,1.5,#20)", "#72=IFCAXIS1PLACEMENT(#5,#24);",
        "unsupported representation item type IFCREVOLVEDAREASOLIDTAPERED")]
    // An item that is readable in principle but has no data, or yields an empty mesh.
    [InlineData("IFCTRIANGULATEDFACESET(#40,$,.F.,(),$)", "",
        "the item has no readable geometry (its data is missing, invalid or unsupported)")]
    [InlineData("IFCBOOLEANRESULT(.DIFFERENCE.,#999,#30)", "",
        "the item produced no triangles")]
    public void Open_SkippedItem_GivesTheReasonOfItsReader(string item, string extra, string expectedReason)
    {
        var model = Open(Wall(100, Guid1, "Wall", "#30,#70"), $"#70={item};\n{extra}");

        Assert.Equal(24.0, Volume(Mesh(model)!), 9); // The readable item is imported regardless.
        var skipped = Assert.Single(model.SkippedRepresentationItems);
        Assert.Equal(70, skipped.ItemId);
        Assert.Equal(expectedReason, skipped.Reason);
    }

    [Theory]
    [InlineData("IFCTRIANGULATEDFACESET(#40,$,.F.,((1,2,99)),$)", "")] // index past the last point
    [InlineData("IFCTRIANGULATEDFACESET(#40,$,.F.,((0,0,0)),$)", "")]
    [InlineData("IFCTRIANGULATEDFACESET(#40,$,.F.,((-1,2,3)),$)", "")]
    [InlineData("IFCTRIANGULATEDFACESET(#999,$,.F.,((1,2,3)),$)", "")] // missing point list
    [InlineData("IFCTRIANGULATEDFACESET(#40,$,.F.,((1,2,3)),(7,8,9))", "")] // PnIndex past the last point
    [InlineData("IFCPOLYGONALFACESET(#40,.T.,(#71),$)", "#71=IFCINDEXEDPOLYGONALFACE((1,2,99));")]
    [InlineData("IFCPOLYGONALFACESET(#40,.T.,(#71),$)", "#71=IFCCARTESIANPOINT((1.,2.,3.));")] // not a face
    [InlineData("IFCFACETEDBREP(#71)", "#71=IFCCLOSEDSHELL((#72));#72=IFCFACE((#73));#73=IFCFACEOUTERBOUND(#74,.T.);#74=IFCPOLYLOOP((#5,#5,#5));")]
    [InlineData("IFCFACETEDBREP(#71)", "#71=IFCCLOSEDSHELL((#71));")] // a shell that lists itself
    [InlineData("IFCSHELLBASEDSURFACEMODEL((#71))", "#71=IFCOPENSHELL((#72));#72=IFCFACE(());")]
    [InlineData("IFCADVANCEDBREP(#71)", "#71=IFCCLOSEDSHELL((#72));#72=IFCADVANCEDFACE((#73),#72,.T.);#73=IFCFACEOUTERBOUND(#73,.T.);")]
    [InlineData("IFCSWEPTDISKSOLID(#71,1.,$,$,$)", "#71=IFCPOLYLINE((#5));")] // a directrix of one point
    public void Open_MalformedItem_IsSkippedAndTheElementKeepsItsOtherItems(string item, string extra)
    {
        var model = Open(Wall(100, Guid1, "Wall", "#30,#70"), $"#70={item};\n{extra}");

        Assert.Equal(24.0, Volume(Mesh(model)!), 9);
        var skipped = Assert.Single(model.SkippedRepresentationItems);
        Assert.Equal((100, 70), (skipped.ElementId, skipped.ItemId));
        Assert.False(string.IsNullOrWhiteSpace(skipped.Reason));
        Assert.Equal(1, model.RepresentationImportSummary.ImportedItems);
    }

    // #80 holds a readable and an unreadable item; #83 and #86 use it at the origin and 50 along Y.
    private const string SharedMap = """
        #80=IFCSHAPEREPRESENTATION(#7,'Body','SweptSolid',(#30,#51));
        #81=IFCREPRESENTATIONMAP(#6,#80);
        #82=IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#5,$,$);
        #83=IFCMAPPEDITEM(#81,#82);
        #84=IFCCARTESIANPOINT((0.,50.,0.));
        #85=IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#84,$,$);
        #86=IFCMAPPEDITEM(#81,#85);
        """;

    [Fact]
    public void Open_SkippedItemOfASharedMap_IsListedForEveryElementThatUsesIt()
    {
        var model = Open(
            Wall(100, Guid1, "First user", "#83") + Wall(110, Guid2, "Second user", "#86") + Wall(120, Guid3, "Both", "#83,#86"),
            SharedMap);

        var meshes = model.AllElements.OrderBy(e => e.Id).Select(e => e.Mesh!).ToArray();
        Assert.Equal([24.0, 24.0, 48.0], meshes.Select(Volume).Select(volume => Math.Round(volume, 9)));
        AssertBox(meshes[1], new(-1, 48.5, 0), new(1, 51.5, 4)); // The operator moved the second use.

        // The map is read once, so the earlier warnings name its item once...
        var warning = Assert.Single(model.RepresentationImportWarnings);
        Assert.Equal((80, 51), (warning.RepresentationId, warning.ItemId));
        // ...but each element lists it, once however often it uses the map.
        Assert.Equal([100, 110, 120], model.SkippedRepresentationItems.Select(item => item.ElementId));
        Assert.All(model.SkippedRepresentationItems, item =>
        {
            Assert.Equal((80, 51, "IFCCSGSOLID"), (item.RepresentationId, item.ItemId, item.ItemType));
        });

        var summary = model.RepresentationImportSummary;
        Assert.Equal(3, summary.ElementsWithSkippedItems);
        Assert.Equal(3, summary.SkippedItems);
        Assert.Equal(1 + 1 + 2, summary.ImportedItems); // A map counts its items once for each use.
    }

    [Fact]
    public void Open_IncompleteBodyReplacedByItsFallback_StillListsTheItemsItSkipped()
    {
        var model = Open(Wall(100, Guid1, "With fallback", ("Body", "#30,#51"), ("Body-FallBack", "#33")));

        Assert.Equal(12.0, Volume(Mesh(model)!), 9); // The complete fallback supplies the mesh.
        var skipped = Assert.Single(model.SkippedRepresentationItems);
        Assert.Equal((102, "Body", 51), (skipped.RepresentationId, skipped.RepresentationIdentifier, skipped.ItemId));
        Assert.Equal(1, model.RepresentationImportSummary.ImportedItems); // The incomplete body supplied no mesh.
    }

    [Fact]
    public void Open_RepresentationThatIsNotAttempted_IsNotListed()
    {
        var model = Open(Wall(100, Guid1, "Wall", ("Body", "#30"), ("Box", "#150")), "#150=IFCBOUNDINGBOX(#5,1.,1.,1.);");

        Assert.Equal(24.0, Volume(Mesh(model)!), 9);
        Assert.Empty(model.SkippedRepresentationItems);
        Assert.True(model.RepresentationImportSummary.IsClean);
    }

    [Fact]
    public void Open_EveryItemOfAnElementUnreadable_ListsThemAndLeavesTheElementWithoutAMesh()
    {
        var model = Open(Wall(100, Guid1, "Empty", "#51,#150"), "#150=IFCBOUNDINGBOX(#5,1.,1.,1.);");

        Assert.Null(Assert.Single(model.AllElements).Mesh);
        Assert.Equal([51, 150], model.SkippedRepresentationItems.Select(item => item.ItemId));
        Assert.Equal(0, model.RepresentationImportSummary.ElementsWithGeometry);
        Assert.Equal(1, model.RepresentationImportSummary.ElementsWithSkippedItems);
        Assert.Equal(0, model.RepresentationImportSummary.ImportedItems);
    }

    [Fact]
    public void Open_ItemsFromEveryGeometryReader_AreMergedIntoOneMesh()
    {
        // One body with an item of each kind the importer reads besides plain extrusions, side by side along X.
        var body = new StepBody();
        int map = MappedBox(body, new(100, 0, 0));
        int polygonal = PolygonalCube(body, 20);
        int withVoids = BrepWithCavity(body);
        int disk = SweptDisk(body, 60, radius: 1, length: 10);
        int tapered = TaperedBox(body, 80);
        int advanced = AdvancedBox(body, new(120, 0, 0), new(122, 2, 2));
        var model = GeometryItemFile.Open("IFC4", body, "Brep", map, polygonal, withVoids, disk, tapered, advanced);
        var mesh = Mesh(model)!;

        double diskArea = 0.5 * 16 * Math.Sin(2 * Math.PI / 16);
        Assert.Equal(12.0 + 1.0 + (1000.0 - 64.0) + diskArea * 10 + 28.0 + 8.0, Volume(mesh), 6);
        AssertBox(mesh, new(20, -2, 0), new(122, 10, 10), 1e-6);
        Assert.Empty(model.SkippedRepresentationItems);
        Assert.Empty(model.RepresentationImportWarnings);
        Assert.Empty(model.GeometryImportWarnings);
        Assert.Equal(6, model.RepresentationImportSummary.ImportedItems);
    }

    private static int MappedBox(StepBody body, IfcVector3 offset)
    {
        int profile = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(0, 0)},$)")},2.,2.)");
        int origin = body.Axis(IfcVector3.Zero, IfcVector3.UnitZ);
        int solid = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{origin},#{body.Direction(0, 0, 1)},3.)");
        int representation = body.Add($"IFCSHAPEREPRESENTATION($,'Body','SweptSolid',(#{solid}))");
        int map = body.Add($"IFCREPRESENTATIONMAP(#{origin},#{representation})");
        int target = body.Add($"IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#{body.Point(offset.X, offset.Y, offset.Z)},$,$)");
        return body.Add($"IFCMAPPEDITEM(#{map},#{target})");
    }

    // Faces of the unit cube at x = <x>, as corner indices that point outwards.
    private static readonly int[][] CubeFaces = [[1, 4, 3, 2], [5, 6, 7, 8], [1, 2, 6, 5], [2, 3, 7, 6], [3, 4, 8, 7], [4, 1, 5, 8]];

    private static int PolygonalCube(StepBody body, double x)
    {
        var corners = new (double X, double Y, double Z)[]
        {
            (x, 0, 0), (x + 1, 0, 0), (x + 1, 1, 0), (x, 1, 0), (x, 0, 1), (x + 1, 0, 1), (x + 1, 1, 1), (x, 1, 1),
        };
        int points = body.Add("IFCCARTESIANPOINTLIST3D((" + string.Join(",", corners.Select(c =>
            $"({StepBody.Real(c.X)},{StepBody.Real(c.Y)},{StepBody.Real(c.Z)})")) + "))");
        var faces = CubeFaces.Select(face => "#" + body.Add($"IFCINDEXEDPOLYGONALFACE(({string.Join(",", face)}))"));
        return body.Add($"IFCPOLYGONALFACESET(#{points},.T.,({string.Join(",", faces)}),$)");
    }

    // Corner loops of a box whose faces point outwards when read in this vertex order.
    private static readonly int[][] BoxFaces = [[0, 3, 2, 1], [4, 5, 6, 7], [0, 1, 5, 4], [3, 7, 6, 2], [0, 4, 7, 3], [1, 2, 6, 5]];

    private static int[] BoxCorners(StepBody body, IfcVector3 min, IfcVector3 max)
    {
        var corners = new int[8];
        for (int i = 0; i < 8; i++)
            corners[i] = body.Point((i & 1) != ((i >> 1) & 1) ? max.X : min.X, (i & 2) != 0 ? max.Y : min.Y, i >= 4 ? max.Z : min.Z);
        return corners;
    }

    private static int FacetedShell(StepBody body, IfcVector3 min, IfcVector3 max, bool pointsOutwards)
    {
        var corners = BoxCorners(body, min, max);
        var faces = new List<string>();
        foreach (var face in BoxFaces)
        {
            var loop = pointsOutwards ? face : face.Reverse().ToArray();
            int polyLoop = body.Add($"IFCPOLYLOOP(({string.Join(",", loop.Select(c => "#" + corners[c]))}))");
            faces.Add("#" + body.Add($"IFCFACE((#{body.Add($"IFCFACEOUTERBOUND(#{polyLoop},.T.)")}))"));
        }
        return body.Add($"IFCCLOSEDSHELL(({string.Join(",", faces)}))");
    }

    private static int BrepWithCavity(StepBody body)
    {
        int outer = FacetedShell(body, new(40, 0, 0), new(50, 10, 10), pointsOutwards: true);
        int cavity = FacetedShell(body, new(42, 2, 2), new(46, 6, 6), pointsOutwards: false);
        return body.Add($"IFCFACETEDBREPWITHVOIDS(#{outer},(#{cavity}))");
    }

    private static int AdvancedBox(StepBody body, IfcVector3 min, IfcVector3 max)
    {
        var corners = BoxCorners(body, min, max);
        IfcVector3[] normals = [new(0, 0, -1), new(0, 0, 1), new(0, -1, 0), new(0, 1, 0), new(-1, 0, 0), new(1, 0, 0)];
        var faces = new List<string>();
        for (int f = 0; f < BoxFaces.Length; f++)
        {
            int polyLoop = body.Add($"IFCPOLYLOOP(({string.Join(",", BoxFaces[f].Select(c => "#" + corners[c]))}))");
            int bound = body.Add($"IFCFACEOUTERBOUND(#{polyLoop},.T.)");
            // The plane passes through the first corner of the face.
            int first = BoxFaces[f][0];
            var origin = new IfcVector3((first & 1) != ((first >> 1) & 1) ? max.X : min.X, (first & 2) != 0 ? max.Y : min.Y, first >= 4 ? max.Z : min.Z);
            int plane = body.Add($"IFCPLANE(#{body.Axis(origin, normals[f])})");
            faces.Add("#" + body.Add($"IFCADVANCEDFACE((#{bound}),#{plane},.T.)"));
        }
        return body.Add($"IFCADVANCEDBREP(#{body.Add($"IFCCLOSEDSHELL(({string.Join(",", faces)}))")})");
    }

    private static int SweptDisk(StepBody body, double x, double radius, double length)
    {
        int curve = body.Add($"IFCPOLYLINE((#{body.Point(x, 0, 0)},#{body.Point(x, 0, length)}))");
        return body.Add($"IFCSWEPTDISKSOLID(#{curve},{StepBody.Real(radius)},$,$,$)");
    }

    private static int TaperedBox(StepBody body, double x)
    {
        int Rectangle(double size) =>
            body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(0, 0)},$)")},{StepBody.Real(size)},{StepBody.Real(size)})");
        int placement = body.Axis(new(x, 0, 0), IfcVector3.UnitZ);
        return body.Add($"IFCEXTRUDEDAREASOLIDTAPERED(#{Rectangle(4)},#{placement},#{body.Direction(0, 0, 1)},3.,#{Rectangle(2)})");
    }

    [Fact]
    public void Merge_And_Extract_KeepTheDiagnostics()
    {
        var a = Open(Wall(100, Guid1, "Wall A", "#30,#51"), sourceName: "A.ifc");
        var b = Open(Wall(100, Guid2, "Wall B", "#33,#51"), sourceName: "B.ifc");

        var merged = IfcPatch.Merge([a, b]);
        Assert.Equal(["A.ifc", "B.ifc"], merged.SkippedRepresentationItems.Select(item => item.SourceName));
        Assert.Equal(["Wall A", "Wall B"], merged.SkippedRepresentationItems.Select(item => item.ElementName));
        Assert.Equal(2, merged.RepresentationImportSummary.SkippedItems);
        Assert.Equal(2, merged.RepresentationImportSummary.ImportedItems);
        Assert.Equal(2, merged.RepresentationImportSummary.ElementsWithGeometry);
        Assert.Equal([("IFCCSGSOLID", 2)], merged.RepresentationImportSummary.SkippedItemsByType.Select(pair => (pair.Key, pair.Value)));

        var extracted = IfcPatch.Extract(a, _ => true);
        Assert.Equal(a.SkippedRepresentationItems, extracted.SkippedRepresentationItems);
        Assert.Same(a.RepresentationImportSummary, extracted.RepresentationImportSummary);
    }

    [Fact]
    public void ModelNotReadFromAFile_HasNoDiagnostics()
    {
        var model = IfcModel.Create("Created", IfcSchema.Ifc4);

        Assert.Empty(model.SkippedRepresentationItems);
        Assert.True(model.RepresentationImportSummary.IsClean);
        Assert.Equal(0, model.RepresentationImportSummary.ImportedItems);
    }

    [Fact]
    public void ToString_KeepsADiagnosticOnOneLine()
    {
        var item = new IfcSkippedRepresentationItem(12, "G", "Wall\r\nWarning: forged", "IFCWALL", 10, 14, "IFCBOUNDINGBOX", "no\ngeometry")
        {
            SourceName = "a\tb.ifc",
        };

        Assert.DoesNotContain('\n', item.ToString());
        Assert.DoesNotContain('\r', item.ToString());
        Assert.DoesNotContain('\t', item.ToString());
        Assert.Equal(
            "Element #12 'Wall  Warning: forged' (IFCWALL, GlobalId G): representation #10, skipped item #14 (IFCBOUNDINGBOX): no geometry. Source: a b.ifc",
            item.ToString());
    }

    private static string Info(string ifc)
    {
        string path = Path.Combine(Path.GetTempPath(), $"skipped_{Guid.NewGuid():N}.ifc");
        var original = Console.Error;
        var error = new StringWriter();
        try
        {
            System.IO.File.WriteAllText(path, ifc);
            Console.SetError(error);
            Assert.Equal(0, Program.Main(["info", path]));
        }
        finally
        {
            Console.SetError(original);
            if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
        }
        return error.ToString();
    }

    [Fact]
    public void Cli_Info_ListsSkippedItemsPerElementAndTheTotals()
    {
        string error = Info(Source(Wall(100, Guid1, "Wall 1", "#30,#51")));

        Assert.Contains(
            $"Warning: Element #100 'Wall 1' (IFCWALL, GlobalId {Guid1}): representation #102 (Body, SweptSolid), skipped item #51 (IFCCSGSOLID): "
            + "unsupported representation item type IFCCSGSOLID.",
            error, StringComparison.Ordinal);
        Assert.Contains(
            "Warning: 1 representation item(s) skipped (IFCCSGSOLID: 1) on 1 element(s); 1 item(s) imported into 1 element(s) with geometry.",
            error, StringComparison.Ordinal);
        // The element line replaces the item line of earlier versions instead of repeating it.
        Assert.DoesNotContain("Warning: Representation #102", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_Info_LimitsHowManySkippedItemsItPrints()
    {
        var products = new StringBuilder();
        for (int i = 0; i < 120; i++) products.Append(Wall(1000 + 10 * i, Guid1, $"Wall {i}", "#30,#51"));
        string error = Info(Source(products.ToString()));

        Assert.Equal(100, error.Split('\n').Count(line => line.StartsWith("Warning: Element #", StringComparison.Ordinal)));
        Assert.Contains("Warning: 20 more skipped representation items are not listed.", error, StringComparison.Ordinal);
        Assert.Contains(
            "Warning: 120 representation item(s) skipped (IFCCSGSOLID: 120) on 120 element(s); 120 item(s) imported into 120 element(s) with geometry.",
            error, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_Info_SaysNothingAboutAModelWithoutSkippedItems()
    {
        string error = Info(Source(Wall(100, Guid1, "Wall 1", "#30,#33")));

        Assert.DoesNotContain("skipped", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_Info_CapsDistinctReaderRejectionsWithoutPrintingThemAgain()
    {
        var products = new StringBuilder();
        var items = new StringBuilder();
        for (int i = 0; i < 120; i++)
        {
            int id = 3000 + i;
            products.Append(Wall(1000 + 10 * i, Guid1, $"Wall {i}", $"#30,#{id}"));
            items.AppendLine(FormattableString.Invariant($"#{id}=IFCSWEPTDISKSOLID($,2.,$,$,$);"));
        }

        string error = Info(Source(products.ToString(), items.ToString()));
        Assert.Equal(100, error.Split('\n').Count(line => line.Contains("the directrix is missing", StringComparison.Ordinal)));
        Assert.DoesNotContain("Warning: IFCSWEPTDISKSOLID #", error, StringComparison.Ordinal);
        Assert.Contains("Warning: 20 more skipped representation items are not listed.", error, StringComparison.Ordinal);
        Assert.Contains("Warning: 120 representation item(s) skipped (IFCSWEPTDISKSOLID: 120)", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_Info_KeepsReaderRejectionsWithoutASkippedElementItem()
    {
        // The Boolean item survives using its first operand; there is no element-level skip for the cutter.
        string error = Info(Source(Wall(100, Guid1, "Wall 1", "#52"), """
            #52=IFCBOOLEANRESULT(.DIFFERENCE.,#30,#53);
            #53=IFCSWEPTDISKSOLID($,2.,$,$,$);
            """));
        Assert.Contains("Warning: IFCSWEPTDISKSOLID #53: not imported, the directrix is missing.", error, StringComparison.Ordinal);
        Assert.DoesNotContain("skipped item #53", error, StringComparison.Ordinal);
    }
}
