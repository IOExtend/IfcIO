using IfcIO.Cli;
using IfcIO.Geometry;
using IfcIO.Schema;
using IfcIO.Validation;
using System.Text.RegularExpressions;
using Xunit;
using static IfcIO.Tests.GeometryItemFile;

namespace IfcIO.Tests;

/// <summary>
/// Keeps the tests that replace <see cref="Console.Error"/>, and the tests that run the command-line tool, which writes
/// to it, from running at the same time.
/// </summary>
[CollectionDefinition(Name)]
public sealed class ConsoleErrorGroup
{
    public const string Name = "Console.Error";
}

/// <summary>
/// Opens the small synthetic IFC files in <c>Fixtures/Representations</c> from disk, one per kind of geometry that
/// import reads besides plain extrusions, and checks the meshes (bounding box, vertex and triangle counts, volume and
/// winding) and the import diagnostics. The expected values follow from the geometry written in each file.
/// </summary>
public sealed class RepresentationSampleTests
{
    // Area of the 16-sided polygon that circles and swept disks of radius 1 are meshed with.
    private static readonly double Polygon16 = 8 * Math.Sin(Math.PI / 8);

    internal static string SamplePath(string name) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "Representations", name + ".ifc");

    private static IfcModel OpenSample(string name) => IfcModel.Open(SamplePath(name));

    private static IfcMesh MeshOf(IfcModel model, string elementName)
    {
        var element = Assert.Single(model.AllElements, e => e.Name == elementName);
        Assert.NotNull(element.Mesh);
        return element.Mesh;
    }

    /// <summary>The distinct vertices of the mesh are exactly the expected points.</summary>
    private static void AssertVertices(IfcMesh mesh, params IfcVector3[] expected)
    {
        var distinct = new List<IfcVector3>();
        foreach (var vertex in mesh.Vertices)
        {
            if (!distinct.Any(known => (known - vertex).Length < 1e-9)) distinct.Add(vertex);
        }
        Assert.Equal(expected.Length, distinct.Count);
        Assert.All(expected, point => Assert.Contains(distinct, vertex => (vertex - point).Length < 1e-9));
    }

    private static void AssertNothingSkipped(IfcModel model)
    {
        Assert.Empty(model.SkippedRepresentationItems);
        Assert.Empty(model.RepresentationImportWarnings);
        Assert.Empty(model.GeometryImportWarnings);
        Assert.True(model.RepresentationImportSummary.IsClean);
    }

    [Fact]
    public void MappedItem_TwoInstancesOfOneMap_LandAtTheirOwnTransforms()
    {
        var model = OpenSample("mapped-item");
        Assert.Equal(IfcSchema.Ifc4, model.Schema);
        Assert.Equal(2, model.AllElements.Count());

        // Instance A is the map moved by (5, 0, 0): an L with area 4, 1 thick.
        var a = MeshOf(model, "Bracket A");
        AssertBox(a, new(5, 0, 0), new(7, 3, 1));
        Assert.Equal(12, a.Vertices.Count);
        Assert.Equal(20, a.TriangleCount); // two hexagons of 4 triangles each and six side quads
        Assert.Equal(4.0, Volume(a), 9);
        Assert.Equal(4.0, SignedVolume(a), 9);
        AssertClosed(a);
        AssertVertices(a,
            new(5, 0, 0), new(7, 0, 0), new(7, 1, 0), new(6, 1, 0), new(6, 3, 0), new(5, 3, 0),
            new(5, 0, 1), new(7, 0, 1), new(7, 1, 1), new(6, 1, 1), new(6, 3, 1), new(5, 3, 1));

        // Instance B turns the map a quarter turn about Z (x -> +Y, y -> -X), doubles it and moves it to (10, 10, 0), and its
        // element sits 3 higher: (x, y, z) -> (10 - 2y, 10 + 2x, 3 + 2z). A turn keeps the faces pointing outwards.
        var b = MeshOf(model, "Bracket B");
        AssertBox(b, new(4, 10, 3), new(10, 14, 5));
        Assert.Equal(12, b.Vertices.Count);
        Assert.Equal(20, b.TriangleCount);
        Assert.Equal(4.0 * 8, Volume(b), 9);
        Assert.Equal(4.0 * 8, SignedVolume(b), 9);
        AssertClosed(b);
        AssertVertices(b,
            new(10, 10, 3), new(10, 14, 3), new(8, 14, 3), new(8, 12, 3), new(4, 12, 3), new(4, 10, 3),
            new(10, 10, 5), new(10, 14, 5), new(8, 14, 5), new(8, 12, 5), new(4, 12, 5), new(4, 10, 5));

        // Both elements share one map; each counts its items once.
        AssertNothingSkipped(model);
        Assert.Equal(2, model.RepresentationImportSummary.ElementsWithGeometry);
        Assert.Equal(2, model.RepresentationImportSummary.ImportedItems);
    }

    [Fact]
    public void PolygonalFaceSet_KeepsTheOpeningInTheTopAndBottomFaces()
    {
        var model = OpenSample("polygonal-face-set");
        Assert.Equal(IfcSchema.Ifc4, model.Schema);
        var mesh = MeshOf(model, "Slab with opening");

        AssertBox(mesh, new(0, 0, 0), new(4, 4, 1));
        Assert.Equal(16, mesh.Vertices.Count);
        // Top and bottom: 8 triangles each around the opening; four outer and four inner side faces: 2 each.
        Assert.Equal(8 + 8 + 8 * 2, mesh.TriangleCount);
        Assert.Equal(4.0 * 4 * 1 - 2 * 2 * 1, Volume(mesh), 9);
        Assert.Equal(12.0, SignedVolume(mesh), 9);
        AssertClosed(mesh);

        // The faces in z = 1 cover the 4 x 4 square without the 2 x 2 opening, and none lies inside it.
        double topArea = 0;
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]];
            var b = mesh.Vertices[mesh.Indices[i + 1]];
            var c = mesh.Vertices[mesh.Indices[i + 2]];
            if (a.Z != 1 || b.Z != 1 || c.Z != 1) continue;
            topArea += 0.5 * IfcVector3.Cross(b - a, c - a).Length;
            var centroid = (a + b + c) * (1.0 / 3.0);
            Assert.False(centroid.X is > 1 and < 3 && centroid.Y is > 1 and < 3, $"A top triangle covers the opening at {centroid}.");
        }
        Assert.Equal(12.0, topArea, 9);
        AssertNothingSkipped(model);
    }

    [Fact]
    public void FacetedBrepWithVoids_SubtractsTheCavityAndFacesItAwayFromTheMaterial()
    {
        var model = OpenSample("faceted-brep-with-voids");
        Assert.Equal(IfcSchema.Ifc2x3, model.Schema);
        var mesh = MeshOf(model, "Hollow block");

        AssertBox(mesh, new(0, 0, 0), new(10, 10, 10));
        Assert.Equal(8 + 8, mesh.Vertices.Count);
        Assert.Equal(12 + 12, mesh.TriangleCount);
        Assert.Equal(1000.0 - 64.0, Volume(mesh), 9);
        Assert.Equal(1000.0 - 64.0, SignedVolume(mesh), 9);
        AssertClosed(mesh);

        // The outer shell encloses +1000 and the cavity shell -64: its triangles turn away from the material. The triangles
        // of the cavity lie on its faces, so their centroids satisfy the closed bounds and those of the outer shell never do.
        static bool InCavity(IfcVector3 p) => p.X is >= 2 and <= 6 && p.Y is >= 2 and <= 6 && p.Z is >= 2 and <= 6;
        Assert.Equal(-64.0, SignedVolume(mesh, InCavity), 9);
        Assert.Equal(1000.0, SignedVolume(mesh, p => !InCavity(p)), 9);
        AssertNothingSkipped(model);
    }

    [Fact]
    public void SweptDisk_FollowsAPolylineWithAMiteredBend()
    {
        var model = OpenSample("swept-disk");
        Assert.Equal(IfcSchema.Ifc4, model.Schema);
        Assert.Equal(2, model.AllElements.Count());
        var mesh = MeshOf(model, "Pipe with bend");

        // Up 10 along Z, then 10 along X; the leg along X is centred on z = 10, so its top reaches 11 at the outer corner.
        AssertBox(mesh, new(-1, -1, 0), new(10, 1, 11));
        // Three rings of 16 vertices and a centre for each end cap; 2 x 32 triangles on the sides, 2 x 16 on the caps.
        Assert.Equal(3 * 16 + 2, mesh.Vertices.Count);
        Assert.Equal(2 * 32 + 2 * 16, mesh.TriangleCount);
        // A mitered bend cuts both legs through the centreline, so the volume is the section area times 10 + 10.
        Assert.Equal(Polygon16 * 20, Volume(mesh), 9);
        Assert.Equal(Polygon16 * 20, SignedVolume(mesh), 9);
        AssertClosed(mesh);
        AssertNothingSkipped(model);
    }

    [Fact]
    public void SweptDisk_FollowsAnIndexedPolyCurveThroughAQuarterCircle()
    {
        var model = OpenSample("swept-disk");
        var mesh = MeshOf(model, "Rounded pipe");

        AssertBox(mesh, new(19, -1, 0), new(30, 1, 11));
        // The centreline is 5 along Z, the quarter circle of radius 5 as six chords of 15 degrees, and 5 along X.
        double chord = 2 * 5 * Math.Sin(Math.PI / 24);
        double volume = Polygon16 * (5 + 6 * chord + 5);
        Assert.Equal(volume, Volume(mesh), 9);
        Assert.Equal(volume, SignedVolume(mesh), 9);
        // The same pipe with a sharp corner would be 20 long; the rounded bend is shorter.
        Assert.True(volume < Polygon16 * 20);
        // Eight legs and chords give nine rings of 16 vertices, plus a centre for each end cap.
        Assert.Equal(9 * 16 + 2, mesh.Vertices.Count);
        Assert.Equal(8 * 32 + 2 * 16, mesh.TriangleCount);
        AssertClosed(mesh);
        AssertNothingSkipped(model);
    }

    [Fact]
    public void TaperedExtrusion_MovesEachStartVertexToTheMatchingEndVertex()
    {
        var model = OpenSample("tapered-extrusion");
        Assert.Equal(IfcSchema.Ifc4, model.Schema); // IfcExtrudedAreaSolidTapered does not exist in IFC2X3
        Assert.Equal(2, model.AllElements.Count());

        // A 6 x 4 rectangle narrows to 3 x 2 over 5, around (2, 3) from z = 1: a frustum of 5/3 (24 + 6 + sqrt(24 * 6)).
        var block = MeshOf(model, "Tapered block");
        AssertBox(block, new(-1, 1, 1), new(5, 5, 6));
        Assert.Equal(8, block.Vertices.Count);
        Assert.Equal(12, block.TriangleCount);
        Assert.Equal(5.0 / 3 * (24 + 6 + 12), Volume(block), 9);
        Assert.Equal(70.0, SignedVolume(block), 9);
        AssertClosed(block);
        AssertVertices(block,
            new(-1, 1, 1), new(5, 1, 1), new(5, 5, 1), new(-1, 5, 1),
            new(0.5, 2, 6), new(3.5, 2, 6), new(3.5, 4, 6), new(0.5, 4, 6));

        // A circle of radius 2 narrows to radius 1 over 3 at (20, 0, 0). Both are 16-gons, so the volume is that of the
        // frustum of those polygons: 3/3 (4 + 1 + sqrt(4 x 1)) times the unit polygon's area.
        var post = MeshOf(model, "Tapered post");
        AssertBox(post, new(18, -2, 0), new(22, 2, 3));
        Assert.Equal(2 * 16, post.Vertices.Count);
        Assert.Equal(2 * 16 + 2 * 14, post.TriangleCount); // 32 on the sides and two caps ear-clipped from 16 vertices
        Assert.Equal(7 * Polygon16, Volume(post), 9);
        Assert.Equal(7 * Polygon16, SignedVolume(post), 9);
        AssertClosed(post);
        Assert.All(post.Vertices, v =>
        {
            Assert.True(v.Z is 0 or 3, $"Vertex {v} is not on an end ring.");
            Assert.Equal(v.Z == 0 ? 2.0 : 1.0, Math.Sqrt((v.X - 20) * (v.X - 20) + v.Y * v.Y), 9);
        });
        AssertNothingSkipped(model);
    }

    [Fact]
    public void AdvancedBrep_TessellatesACylinderOnItsPlanesAndSurface()
    {
        var model = OpenSample("advanced-brep");
        Assert.Equal(IfcSchema.Ifc4, model.Schema);
        var mesh = MeshOf(model, "Cylinder");

        AssertBox(mesh, new(-2, -2, 0), new(2, 2, 5));
        // The bounds hold 24 vertices per circle (15 degrees each). The side joins neighbouring ones, 2 x 24 triangles,
        // and each end plane is a polygon of 24 vertices: 22 triangles.
        Assert.Equal(2 * 24, mesh.Vertices.Count);
        Assert.Equal(2 * 24 + 2 * 22, mesh.TriangleCount);
        double prism = 0.5 * 24 * 2 * 2 * Math.Sin(2 * Math.PI / 24) * 5;
        Assert.Equal(prism, Volume(mesh), 9);
        Assert.Equal(prism, SignedVolume(mesh), 9);
        Assert.True(prism < Math.PI * 2 * 2 * 5); // inscribed in the true cylinder
        AssertClosed(mesh);
        // Planes and a cylinder are fully supported, so nothing is reported as approximate.
        AssertNothingSkipped(model);
    }

    [Fact]
    public void MultipleItems_AreMergedIntoOneMeshInsteadOfKeepingTheFirst()
    {
        var model = OpenSample("multiple-items");
        var mesh = MeshOf(model, "Assembly");

        // An extruded box (8 vertices, 12 triangles), a cube from a polygonal face set (8, 12) and a rod with two rings
        // and two cap centres (34, 64).
        AssertBox(mesh, new(-1, -1.5, 0), new(21, 1.5, 10));
        Assert.Equal(8 + 8 + 34, mesh.Vertices.Count);
        Assert.Equal(12 + 12 + 64, mesh.TriangleCount);
        double rod = Polygon16 * 10;
        Assert.Equal(24.0 + 1.0 + rod, Volume(mesh), 9);
        Assert.Equal(24.0 + 1.0 + rod, SignedVolume(mesh), 9);

        // Each item keeps its own place: the box around x = 0, the cube at x = 10..11, the rod at x = 20.
        Assert.Equal(24.0, SignedVolume(mesh, p => p.X < 5), 9);
        Assert.Equal(1.0, SignedVolume(mesh, p => p.X is > 5 and < 15), 9);
        Assert.Equal(rod, SignedVolume(mesh, p => p.X > 15), 9);

        AssertNothingSkipped(model);
        Assert.Equal(1, model.RepresentationImportSummary.ElementsWithGeometry);
        Assert.Equal(3, model.RepresentationImportSummary.ImportedItems);
    }

    [Fact]
    public void UnsupportedRepresentation_ImportsTheReadableItemsAndListsTheCsgSolidsPerElement()
    {
        var model = OpenSample("unsupported-representation");
        Assert.Equal(IfcSchema.Ifc4, model.Schema);
        Assert.Equal(3, model.AllElements.Count());

        // The wall keeps its box (2 x 3 x 4) and loses the CSG solid next to it.
        var wall = MeshOf(model, "Wall with CSG insert");
        AssertBox(wall, new(-1, -1.5, 0), new(1, 1.5, 4));
        Assert.Equal(8, wall.Vertices.Count);
        Assert.Equal(12, wall.TriangleCount);
        Assert.Equal(24.0, Volume(wall), 9);
        // The proxy has nothing but a CSG solid, so it ends up without geometry.
        Assert.Null(Assert.Single(model.AllElements, e => e.Name == "Lone CSG block").Mesh);
        // The plain wall is read in full (2 x 3 x 2 at x = 10).
        var plain = MeshOf(model, "Plain box");
        AssertBox(plain, new(9, -1.5, 0), new(11, 1.5, 2));
        Assert.Equal(12.0, Volume(plain), 9);

        // One entry per element and skipped item. The wall's separate Box representation is never attempted, so its
        // bounding box is not listed.
        Assert.Equal(
            [
                new IfcSkippedRepresentationItem(
                    200, "0SmpUN0000000000000009", "Wall with CSG insert", "IFCWALL", 204, 111, "IFCCSGSOLID",
                    "unsupported representation item type IFCCSGSOLID")
                {
                    RepresentationIdentifier = "Body", RepresentationType = "SolidModel", SourceName = "unsupported-representation",
                },
                new IfcSkippedRepresentationItem(
                    210, "0SmpUN0000000000000010", "Lone CSG block", "IFCBUILDINGELEMENTPROXY", 214, 112, "IFCCSGSOLID",
                    "unsupported representation item type IFCCSGSOLID")
                {
                    RepresentationIdentifier = "Body", RepresentationType = "CSG", SourceName = "unsupported-representation",
                },
            ],
            model.SkippedRepresentationItems);
        Assert.Equal(
            "Element #200 'Wall with CSG insert' (IFCWALL, GlobalId 0SmpUN0000000000000009): representation #204 (Body, SolidModel), "
            + "skipped item #111 (IFCCSGSOLID): unsupported representation item type IFCCSGSOLID. Source: unsupported-representation",
            model.SkippedRepresentationItems[0].ToString());

        // The per-item warnings of earlier versions are still there, and nothing is only approximate.
        Assert.Equal(
            [(204, 111, "IFCCSGSOLID"), (214, 112, "IFCCSGSOLID")],
            model.RepresentationImportWarnings.Select(warning => (warning.RepresentationId, warning.ItemId, warning.ItemType)));
        Assert.Empty(model.GeometryImportWarnings);

        var summary = model.RepresentationImportSummary;
        Assert.False(summary.IsClean);
        Assert.Equal(2, summary.ElementsWithGeometry);
        Assert.Equal(2, summary.ElementsWithSkippedItems);
        Assert.Equal(2, summary.ImportedItems);
        Assert.Equal(2, summary.SkippedItems);
        Assert.Equal(0, summary.MissingRepresentations);
        Assert.Equal([("IFCCSGSOLID", 2)], summary.SkippedItemsByType.Select(pair => (pair.Key, pair.Value)));
        Assert.Equal(
            "2 representation item(s) skipped (IFCCSGSOLID: 2) on 2 element(s); 2 item(s) imported into 2 element(s) with geometry.",
            summary.ToString());

        // Validation reports each skipped item as a warning and finds no error.
        var validation = model.Validate();
        Assert.Empty(validation.Errors);
        var issues = validation.Issues.Where(issue => issue.RuleId == "IFC_GEOMETRY_IMPORT").ToArray();
        Assert.Equal(2, issues.Length);
        Assert.All(issues, issue => Assert.Equal(IfcIssueSeverity.Warning, issue.Severity));
        Assert.Contains("Representation #204: skipped item #111 (IFCCSGSOLID)", issues[0].Message, StringComparison.Ordinal);
        Assert.Contains("Representation #214: skipped item #112 (IFCCSGSOLID)", issues[1].Message, StringComparison.Ordinal);
    }

    public static TheoryData<string, int> SupportedSamples => new()
    {
        { "mapped-item", 2 },
        { "polygonal-face-set", 1 },
        { "faceted-brep-with-voids", 1 },
        { "swept-disk", 2 },
        { "tapered-extrusion", 2 },
        { "advanced-brep", 1 },
        { "multiple-items", 1 },
    };

    [Theory]
    [MemberData(nameof(SupportedSamples))]
    public void SupportedSample_GivesEveryElementOutwardGeometryAndNoDiagnostics(string name, int elementCount)
    {
        var model = OpenSample(name);

        Assert.Equal(elementCount, model.AllElements.Count());
        Assert.All(model.AllElements, element =>
        {
            var mesh = element.Mesh;
            Assert.NotNull(mesh);
            Assert.True(mesh.TriangleCount > 0, $"{element.Name} has no triangles.");
            Assert.All(mesh.Indices, index => Assert.InRange(index, 0, mesh.Vertices.Count - 1));
            Assert.All(mesh.Vertices, v => Assert.True(double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z)));
            // Outward winding: the signed volume is the positive volume.
            Assert.True(Volume(mesh) > 0);
            Assert.Equal(Volume(mesh), SignedVolume(mesh), 9);
        });

        AssertNothingSkipped(model);
        Assert.Equal(elementCount, model.RepresentationImportSummary.ElementsWithGeometry);
        var validation = model.Validate();
        Assert.Empty(validation.Errors);
        Assert.DoesNotContain(validation.Issues, issue => issue.RuleId == "IFC_GEOMETRY_IMPORT");
    }

    [Fact]
    public void SampleDirectory_HoldsExactlyTheSamplesThatAreTested()
    {
        string[] expected = [.. SupportedSamples.Select(row => (string)row[0]), "unsupported-representation"];
        string[] found = Directory.GetFiles(Path.GetDirectoryName(SamplePath("any"))!, "*.ifc")
            .Select(Path.GetFileNameWithoutExtension).OfType<string>().Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(expected.Order(StringComparer.Ordinal), found);
    }

    // The RepresentationType of a shape representation must suit its items (IfcShapeRepresentation.CorrectItemsForType),
    // and tapered extrusions exist only in IFC4. The reader ignores both, so only a check of the files catches a wrong
    // one. The files pass `python -m ifcopenshell.validate --rules`; CI has no IfcOpenShell, so the declared schema and
    // types are pinned here.
    public static TheoryData<string, string, string> DeclaredSchemaAndRepresentationTypes => new()
    {
        { "mapped-item", "IFC4", "SweptSolid MappedRepresentation MappedRepresentation" },
        { "polygonal-face-set", "IFC4", "Tessellation" },
        { "faceted-brep-with-voids", "IFC2X3", "Brep" },
        { "swept-disk", "IFC4", "AdvancedSweptSolid AdvancedSweptSolid" },
        { "tapered-extrusion", "IFC4", "AdvancedSweptSolid AdvancedSweptSolid" },
        { "advanced-brep", "IFC4", "AdvancedBrep" },
        { "multiple-items", "IFC4", "SurfaceOrSolidModel" }, // an extrusion, a polygonal face set and a swept disk
        { "unsupported-representation", "IFC4", "SolidModel BoundingBox CSG SweptSolid" }, // extrusion plus CSG solid, box, CSG, extrusion
    };

    [Theory]
    [MemberData(nameof(DeclaredSchemaAndRepresentationTypes))]
    public void Sample_DeclaresTheSchemaAndRepresentationTypesItsItemsRequire(string name, string schema, string types)
    {
        string step = File.ReadAllText(SamplePath(name));

        Assert.Equal(schema, Regex.Match(step, @"FILE_SCHEMA\(\('([^']+)'\)\)").Groups[1].Value);
        Assert.Equal(
            types,
            string.Join(' ', Regex.Matches(step, @"IFCSHAPEREPRESENTATION\(#\d+,'[^']*','([^']*)'").Select(m => m.Groups[1].Value)));
    }
}

/// <summary>The command line prints the same diagnostics for the sample files.</summary>
[Collection(ConsoleErrorGroup.Name)]
public sealed class RepresentationSampleCliTests
{
    private static string Info(string sample)
    {
        var original = Console.Error;
        var error = new StringWriter();
        try
        {
            Console.SetError(error);
            Assert.Equal(0, Program.Main(["info", RepresentationSampleTests.SamplePath(sample)]));
        }
        finally
        {
            Console.SetError(original);
        }
        return error.ToString();
    }

    [Fact]
    public void Cli_Info_ListsEachSkippedCsgSolidWithItsElementAndTotalsThem()
    {
        string error = Info("unsupported-representation");

        Assert.Contains(
            "Warning: Element #200 'Wall with CSG insert' (IFCWALL, GlobalId 0SmpUN0000000000000009): representation #204 (Body, SolidModel), "
            + "skipped item #111 (IFCCSGSOLID): unsupported representation item type IFCCSGSOLID.",
            error, StringComparison.Ordinal);
        Assert.Contains(
            "Warning: Element #210 'Lone CSG block' (IFCBUILDINGELEMENTPROXY, GlobalId 0SmpUN0000000000000010): representation #214 (Body, CSG), "
            + "skipped item #112 (IFCCSGSOLID): unsupported representation item type IFCCSGSOLID.",
            error, StringComparison.Ordinal);
        Assert.Contains(
            "Warning: 2 representation item(s) skipped (IFCCSGSOLID: 2) on 2 element(s); 2 item(s) imported into 2 element(s) with geometry.",
            error, StringComparison.Ordinal);
        Assert.DoesNotContain("IFCBOUNDINGBOX", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("mapped-item")]
    [InlineData("polygonal-face-set")]
    [InlineData("faceted-brep-with-voids")]
    [InlineData("swept-disk")]
    [InlineData("tapered-extrusion")]
    [InlineData("advanced-brep")]
    [InlineData("multiple-items")]
    public void Cli_Info_SaysNothingAboutTheSupportedSamples(string sample)
    {
        string error = Info(sample);

        Assert.DoesNotContain("skipped", error, StringComparison.Ordinal);
        Assert.DoesNotContain("Warning", error, StringComparison.Ordinal);
    }
}
