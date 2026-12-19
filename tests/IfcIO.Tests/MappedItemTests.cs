using System.Globalization;
using System.Text;
using IfcIO.Geometry;
using Xunit;

namespace IfcIO.Tests;

/// <summary>
/// <c>IfcMappedItem</c> import: the composed <c>MappingTarget * MappingOrigin</c> transform (including
/// non-uniform scale), nested representation maps, reuse of one map by several items, and the way malformed maps
/// are reported. All files are built synthetically.
/// </summary>
public class MappedItemTests
{
    // Shared entities: #8 holds the triangle (0,0,0), (1,0,0), (0,1,0); #9 is the triangulated face set and #20 the
    // representation that the maps below wrap. #40.. are placements and operators the tests refer to.
    private const string Common = """
        #4=IFCCARTESIANPOINT((0.,0.,0.));
        #5=IFCAXIS2PLACEMENT3D(#4,$,$);
        #8=IFCCARTESIANPOINTLIST3D(((0.,0.,0.),(1.,0.,0.),(0.,1.,0.)));
        #9=IFCTRIANGULATEDFACESET(#8,$,.F.,((1,2,3)),$);
        #20=IFCSHAPEREPRESENTATION(#7,'Body','Tessellation',(#9));
        #40=IFCDIRECTION((0.,1.,0.));
        #41=IFCDIRECTION((-1.,0.,0.));
        """;

    private static string Wrap(string data) => $$"""
        ISO-10303-21;
        HEADER;
        FILE_DESCRIPTION(('Synthetic mapped items'),'2;1');
        FILE_NAME('mapped.ifc','2026-12-18T00:00:00',(''),(''),'','','');
        FILE_SCHEMA(('IFC4'));
        ENDSEC;
        DATA;
        #1=IFCPROJECT('0YvctVUKr0kugbFTf53O9L',$,'Mapped items',$,$,$,$,(#7),#2);
        #2=IFCUNITASSIGNMENT((#3));
        #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
        #7=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-05,#5,$);
        {{Common}}
        {{data}}
        ENDSEC;
        END-ISO-10303-21;
        """;

    /// <summary>
    /// A building element (<paramref name="id"/> is the first of four consecutive STEP ids) whose body is one
    /// representation made of <paramref name="items"/>.
    /// </summary>
    private static string Element(int id, string name, string items, string placement = "$", string guid = "1YvctVUKr0kugbFTf53O9L") => $"""
        #{id}=IFCWALL('{guid}',$,'{name}',$,$,{placement},#{id + 1},$,$);
        #{id + 1}=IFCPRODUCTDEFINITIONSHAPE($,$,(#{id + 2}));
        #{id + 2}=IFCSHAPEREPRESENTATION(#7,'Body','MappedRepresentation',({items}));
        """;

    private static IfcModel Open(string data) => IfcModel.Open(new StringReader(Wrap(data)));

    private static IfcMesh MeshOf(IfcModel model, string name) =>
        Assert.Single(model.AllElements, element => element.Name == name).Mesh!;

    private static void AssertPoints(IfcVector3[] expected, IReadOnlyList<IfcVector3> actual)
    {
        Assert.Equal(expected.Length, actual.Count);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.True((expected[i] - actual[i]).Length <= 1e-9, $"Vertex {i}: expected {expected[i]}, actual {actual[i]}");
        }
    }

    [Fact]
    public void Open_NonUniformScaleOperator_ScalesEachAxisAfterTheMappingOrigin()
    {
        // MappingOrigin lifts the source by 10 along Z; the operator then scales (2, 3, 4) and moves to (100, 200, 300).
        var model = Open($"""
            #21=IFCAXIS2PLACEMENT3D(#22,$,$);
            #22=IFCCARTESIANPOINT((0.,0.,10.));
            #23=IFCREPRESENTATIONMAP(#21,#20);
            #24=IFCCARTESIANPOINT((100.,200.,300.));
            #25=IFCCARTESIANTRANSFORMATIONOPERATOR3DNONUNIFORM($,$,#24,2.,$,3.,4.);
            #26=IFCMAPPEDITEM(#23,#25);
            {Element(100, "Scaled", "#26")}
            """);

        var mesh = MeshOf(model, "Scaled");
        AssertPoints([new(100, 200, 340), new(102, 200, 340), new(100, 203, 340)], mesh.Vertices);
        Assert.Equal([0, 1, 2], mesh.Indices);
    }

    [Fact]
    public void Open_NonUniformScaleOperator_ScalesAlongTheOperatorAxes()
    {
        // Axis1 = +Y and Axis2 = -X turn the operator a quarter turn about Z, so its first scale (2) acts along world Y.
        var model = Open($"""
            #23=IFCREPRESENTATIONMAP(#5,#20);
            #24=IFCCARTESIANPOINT((100.,200.,300.));
            #25=IFCCARTESIANTRANSFORMATIONOPERATOR3DNONUNIFORM(#40,#41,#24,2.,$,3.,4.);
            #26=IFCMAPPEDITEM(#23,#25);
            {Element(100, "Turned", "#26")}
            """);

        AssertPoints([new(100, 200, 300), new(100, 202, 300), new(97, 200, 300)], MeshOf(model, "Turned").Vertices);
    }

    [Fact]
    public void Open_NonUniformScaleOperatorWithOmittedScales_UsesTheUniformScaleForEveryAxis()
    {
        var model = Open($"""
            #23=IFCREPRESENTATIONMAP(#5,#20);
            #25=IFCCARTESIANTRANSFORMATIONOPERATOR3DNONUNIFORM($,$,#4,5.,$,$,$);
            #26=IFCMAPPEDITEM(#23,#25);
            {Element(100, "Uniform", "#26")}
            """);

        AssertPoints([new(0, 0, 0), new(5, 0, 0), new(0, 5, 0)], MeshOf(model, "Uniform").Vertices);
    }

    [Fact]
    public void Open_MirroringNonUniformScale_KeepsFacesOutward()
    {
        // Axis2 = -Y turns the operator's Y axis around: the map is mirrored through the XZ plane (and scaled by 3 along
        // it), so the winding of every triangle is reversed.
        var model = Open($"""
            #23=IFCREPRESENTATIONMAP(#5,#20);
            #42=IFCDIRECTION((0.,-1.,0.));
            #25=IFCCARTESIANTRANSFORMATIONOPERATOR3DNONUNIFORM($,#42,#4,2.,$,3.,1.);
            #26=IFCMAPPEDITEM(#23,#25);
            {Element(100, "Mirrored", "#26")}
            """);

        var mesh = MeshOf(model, "Mirrored");
        AssertPoints([new(0, 0, 0), new(2, 0, 0), new(0, -3, 0)], mesh.Vertices);
        Assert.Equal([0, 2, 1], mesh.Indices);
    }

    [Fact]
    public void Open_NestedMaps_ComposeEveryLevelInOrder()
    {
        // Map A wraps the triangle and lifts it 10 along Z. Map B holds a mapped item of A (scale (2, 3, 4) then move
        // (5, 0, 0)) and lifts the result 100 along Z. The element maps B with a quarter turn about Z and a move of 1000
        // along X. Scaling and turning do not commute, so only the right order gives these points.
        var model = Open($"""
            #21=IFCAXIS2PLACEMENT3D(#22,$,$);
            #22=IFCCARTESIANPOINT((0.,0.,10.));
            #23=IFCREPRESENTATIONMAP(#21,#20);
            #24=IFCCARTESIANPOINT((5.,0.,0.));
            #25=IFCCARTESIANTRANSFORMATIONOPERATOR3DNONUNIFORM($,$,#24,2.,$,3.,4.);
            #26=IFCMAPPEDITEM(#23,#25);
            #27=IFCSHAPEREPRESENTATION(#7,'Body','MappedRepresentation',(#26));
            #28=IFCAXIS2PLACEMENT3D(#29,$,$);
            #29=IFCCARTESIANPOINT((0.,0.,100.));
            #30=IFCREPRESENTATIONMAP(#28,#27);
            #31=IFCCARTESIANPOINT((1000.,0.,0.));
            #32=IFCCARTESIANTRANSFORMATIONOPERATOR3D(#40,#41,#31,$,$);
            #33=IFCMAPPEDITEM(#30,#32);
            {Element(100, "Nested", "#33")}
            """);

        var mesh = MeshOf(model, "Nested");
        AssertPoints([new(1000, 5, 140), new(1000, 7, 140), new(997, 5, 140)], mesh.Vertices);
        Assert.Equal([0, 1, 2], mesh.Indices);
    }

    [Fact]
    public void Open_NestedMaps_PlaceTheElementAfterTheMappedGeometry()
    {
        var model = Open($"""
            #23=IFCREPRESENTATIONMAP(#5,#20);
            #24=IFCCARTESIANPOINT((1.,0.,0.));
            #25=IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#24,$,$);
            #26=IFCMAPPEDITEM(#23,#25);
            #27=IFCSHAPEREPRESENTATION(#7,'Body','MappedRepresentation',(#26));
            #30=IFCREPRESENTATIONMAP(#5,#27);
            #33=IFCMAPPEDITEM(#30,#25);
            #50=IFCLOCALPLACEMENT($,#51);
            #51=IFCAXIS2PLACEMENT3D(#52,$,#40);
            #52=IFCCARTESIANPOINT((0.,0.,7.));
            {Element(100, "Placed", "#33", "#50")}
            """);

        // Each level moves the triangle by (1, 0, 0); the placement then turns it a quarter turn and lifts it by 7.
        AssertPoints([new(0, 2, 7), new(0, 3, 7), new(-1, 2, 7)], MeshOf(model, "Placed").Vertices);
    }

    [Fact]
    public void Open_OneMapUsedTwiceInOneRepresentation_PlacesBothCopies()
    {
        var model = Open($"""
            #23=IFCREPRESENTATIONMAP(#5,#20);
            #24=IFCCARTESIANPOINT((10.,0.,0.));
            #25=IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#24,$,$);
            #26=IFCMAPPEDITEM(#23,#25);
            #27=IFCMAPPEDITEM(#23,#28);
            #28=IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#4,2.,$);
            {Element(100, "Pair", "#26,#27")}
            """);

        var mesh = MeshOf(model, "Pair");
        Assert.Equal(2, mesh.TriangleCount);
        AssertPoints(
            [new(10, 0, 0), new(11, 0, 0), new(10, 1, 0), new(0, 0, 0), new(2, 0, 0), new(0, 2, 0)],
            mesh.Vertices);
    }

    [Fact]
    public void Open_OneMapUsedByTwoElements_KeepsEachPlacementIndependent()
    {
        // The first element uses an identity operator, which hands out the parsed map itself; the second must not see
        // any change made to the first, and each element keeps its own name and placement.
        var model = Open($"""
            #23=IFCREPRESENTATIONMAP(#5,#20);
            #25=IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#4,$,$);
            #26=IFCMAPPEDITEM(#23,#25);
            #27=IFCCARTESIANPOINT((50.,0.,0.));
            #28=IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#27,3.,$);
            #29=IFCMAPPEDITEM(#23,#28);
            #50=IFCLOCALPLACEMENT($,#51);
            #51=IFCAXIS2PLACEMENT3D(#52,$,$);
            #52=IFCCARTESIANPOINT((0.,0.,8.));
            {Element(100, "First", "#26", "$", "1YvctVUKr0kugbFTf53O9L")}
            {Element(110, "Second", "#29", "#50", "2YvctVUKr0kugbFTf53O9L")}
            {Element(120, "Third", "#26", "#50", "3YvctVUKr0kugbFTf53O9L")}
            """);

        AssertPoints([new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)], MeshOf(model, "First").Vertices);
        AssertPoints([new(50, 0, 8), new(53, 0, 8), new(50, 3, 8)], MeshOf(model, "Second").Vertices);
        AssertPoints([new(0, 0, 8), new(1, 0, 8), new(0, 1, 8)], MeshOf(model, "Third").Vertices);
        Assert.Empty(model.RepresentationImportWarnings);
    }

    [Fact]
    public void Open_MappedPolygonalFaceSet_AppliesPointNumbersVoidsAndScale()
    {
        // A 4 x 4 square with a 2 x 2 hole, indexed through PnIndex, mapped with scale (2, 3, 1): area (16 - 4) * 6.
        var model = Open($"""
            #60=IFCCARTESIANPOINTLIST3D(((9.,9.,9.),(0.,0.,0.),(4.,0.,0.),(4.,4.,0.),(0.,4.,0.),(1.,1.,0.),(1.,3.,0.),(3.,3.,0.),(3.,1.,0.)));
            #61=IFCINDEXEDPOLYGONALFACEWITHVOIDS((1,2,3,4),((5,6,7,8)));
            #62=IFCPOLYGONALFACESET(#60,.F.,(#61),(2,3,4,5,6,7,8,9));
            #63=IFCSHAPEREPRESENTATION(#7,'Body','Tessellation',(#62));
            #64=IFCREPRESENTATIONMAP(#5,#63);
            #65=IFCCARTESIANTRANSFORMATIONOPERATOR3DNONUNIFORM($,$,#4,2.,$,3.,1.);
            #66=IFCMAPPEDITEM(#64,#65);
            {Element(100, "Frame", "#66")}
            """);

        var mesh = MeshOf(model, "Frame");
        Assert.Equal(8, mesh.Vertices.Count);
        Assert.Equal(8, mesh.TriangleCount);
        Assert.Equal(new IfcBoundingBox(new(0, 0, 0), new(8, 12, 0)), mesh.BoundingBox);
        Assert.Equal(72, Area(mesh), 9);
    }

    [Fact]
    public void Open_MapWithoutReadableItems_ReportsTheMappedItemAndKeepsTheRest()
    {
        var model = Open($"""
            #21=IFCBOUNDINGBOX(#4,1.,1.,1.);
            #22=IFCSHAPEREPRESENTATION(#7,'Box','BoundingBox',(#21));
            #23=IFCREPRESENTATIONMAP(#5,#22);
            #25=IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#4,$,$);
            #26=IFCMAPPEDITEM(#23,#25);
            {Element(100, "Partial", "#9,#26")}
            """);

        Assert.Equal(1, MeshOf(model, "Partial").TriangleCount);
        Assert.Collection(model.RepresentationImportWarnings,
            nested =>
            {
                Assert.Equal(22, nested.RepresentationId);
                Assert.Equal("IFCBOUNDINGBOX", nested.ItemType);
            },
            mapped =>
            {
                Assert.Equal(102, mapped.RepresentationId);
                Assert.Equal(26, mapped.ItemId);
                Assert.Equal("IFCMAPPEDITEM", mapped.ItemType);
            });
    }

    [Theory]
    [InlineData("#999")]
    [InlineData("#9")]
    [InlineData("$")]
    public void Open_MappedItemWithoutARepresentationMap_IsReportedNotThrown(string mappingSource)
    {
        var model = Open($"""
            #25=IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#4,$,$);
            #26=IFCMAPPEDITEM({mappingSource},#25);
            {Element(100, "Broken", "#9,#26")}
            """);

        Assert.Equal(1, MeshOf(model, "Broken").TriangleCount);
        var warning = Assert.Single(model.RepresentationImportWarnings);
        Assert.Equal(26, warning.ItemId);
        Assert.Equal("IFCMAPPEDITEM", warning.ItemType);
    }

    [Fact]
    public void Open_MapThatContainsItself_ThrowsInvalidData()
    {
        var ex = Assert.Throws<InvalidDataException>(() => Open($"""
            #23=IFCREPRESENTATIONMAP(#5,#27);
            #25=IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#4,$,$);
            #26=IFCMAPPEDITEM(#23,#25);
            #27=IFCSHAPEREPRESENTATION(#7,'Body','MappedRepresentation',(#9,#26));
            {Element(100, "Loop", "#26")}
            """));

        Assert.Contains("maps itself", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Open_TwoMapsThatContainEachOther_ThrowsInvalidData()
    {
        var ex = Assert.Throws<InvalidDataException>(() => Open($"""
            #23=IFCREPRESENTATIONMAP(#5,#27);
            #24=IFCREPRESENTATIONMAP(#5,#28);
            #25=IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#4,$,$);
            #26=IFCMAPPEDITEM(#24,#25);
            #29=IFCMAPPEDITEM(#23,#25);
            #27=IFCSHAPEREPRESENTATION(#7,'Body','MappedRepresentation',(#9,#26));
            #28=IFCSHAPEREPRESENTATION(#7,'Body','MappedRepresentation',(#29));
            {Element(100, "Loop", "#29")}
            """));

        Assert.Contains("maps itself", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Open_MapsNestedDeeperThanTheLimit_ThrowsInvalidData()
    {
        // Map n holds one mapped item of map n - 1; the chain is 70 maps long and the limit is 64.
        var data = new StringBuilder("#25=IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#4,$,$);\n#200=IFCREPRESENTATIONMAP(#5,#20);\n");
        for (int level = 1; level < 70; level++)
        {
            int map = 200 + (level * 10);
            data.AppendLine(CultureInfo.InvariantCulture, $"#{map - 9}=IFCMAPPEDITEM(#{map - 10},#25);");
            data.AppendLine(CultureInfo.InvariantCulture, $"#{map - 8}=IFCSHAPEREPRESENTATION(#7,'Body','MappedRepresentation',(#{map - 9}));");
            data.AppendLine(CultureInfo.InvariantCulture, $"#{map}=IFCREPRESENTATIONMAP(#5,#{map - 8});");
        }
        data.AppendLine(CultureInfo.InvariantCulture, $"#5000=IFCMAPPEDITEM(#{200 + (69 * 10)},#25);");
        data.AppendLine(Element(5010, "Deep", "#5000"));

        var ex = Assert.Throws<InvalidDataException>(() => Open(data.ToString()));
        Assert.Contains("nested more than 64 levels", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Open_MapsNestedWithinTheLimit_AreRead()
    {
        var data = new StringBuilder("#25=IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#4,$,$);\n#200=IFCREPRESENTATIONMAP(#5,#20);\n");
        for (int level = 1; level < 60; level++)
        {
            int map = 200 + (level * 10);
            data.AppendLine(CultureInfo.InvariantCulture, $"#{map - 9}=IFCMAPPEDITEM(#{map - 10},#25);");
            data.AppendLine(CultureInfo.InvariantCulture, $"#{map - 8}=IFCSHAPEREPRESENTATION(#7,'Body','MappedRepresentation',(#{map - 9}));");
            data.AppendLine(CultureInfo.InvariantCulture, $"#{map}=IFCREPRESENTATIONMAP(#5,#{map - 8});");
        }
        data.AppendLine(CultureInfo.InvariantCulture, $"#5000=IFCMAPPEDITEM(#{200 + (59 * 10)},#25);");
        data.AppendLine(Element(5010, "Deep", "#5000"));

        var model = Open(data.ToString());

        Assert.Equal(1, MeshOf(model, "Deep").TriangleCount);
        Assert.Empty(model.RepresentationImportWarnings);
    }

    private static double Area(IfcMesh mesh)
    {
        double sum = 0;
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]];
            var b = mesh.Vertices[mesh.Indices[i + 1]];
            var c = mesh.Vertices[mesh.Indices[i + 2]];
            sum += IfcVector3.Cross(b - a, c - a).Length * 0.5;
        }
        return sum;
    }
}
