using IfcIO.Geometry;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

/// <summary>
/// The product placement is composed into each extrusion before its section vertices are formed,
/// so offsets that cancel in exact arithmetic do not round away part of the section.
/// </summary>
public class SweptSolidProductPlacementTests
{
    private const double Offset = 9007199254740992; // 2^53
    private const string Straight = "(1.,0.,0.)";

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ObliqueSweep_ComposesTheProductPlacementBeforeRounding(IfcSchema schema)
    {
        var reference = ReadObliqueSweep(schema, 0, 0);
        var placed = ReadObliqueSweep(schema, Offset, -Offset);

        Assert.Equal(72, IfcQuantityCalculator.ComputeMeshVolume(reference), 9);
        Assert.Equal(72, IfcQuantityCalculator.ComputeMeshVolume(placed), 9);
        Assert.Equal(reference.Vertices, placed.Vertices);
        Assert.Equal(reference.Indices, placed.Indices);
        Assert.Equal(0, CountZeroAreaTriangles(placed));
        FullBox(placed, new(-3, -5, 0), new(4.8, 5, 2.4));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void SeveralSweeps_ComposeTheProductPlacementIntoEachItemOnce(IfcSchema schema)
    {
        var reference = ReadSweepWithBox(schema, 0, 0);
        var placed = ReadSweepWithBox(schema, Offset, -Offset);

        // The section is 30 and the 8-by-4 box adds 96, both swept 3 deep.
        Assert.Equal(186, IfcQuantityCalculator.ComputeMeshVolume(reference), 9);
        Assert.Equal(186, IfcQuantityCalculator.ComputeMeshVolume(placed), 9);
        Assert.Equal(reference.Vertices, placed.Vertices);
        Assert.Equal(reference.Indices, placed.Indices);
        Assert.Equal(0, CountZeroAreaTriangles(placed));
        FullBox(placed, new(-3, -5, 0), new(24, 5, 3));
    }

    [Fact]
    public void ProductPlacementIsAppliedOnceToSweepsAndOtherItems()
    {
        // A translated product with a sweep and a polygonal face set: neither item may be placed twice or not at all.
        var body = new StepBody();
        int sweep = ExtrudedRectangle(body, 6, 10, 0, 3);
        int points = body.Add("IFCCARTESIANPOINTLIST3D(((0.,0.,0.),(1.,0.,0.),(0.,1.,0.),(0.,0.,1.)))");
        int faces = body.Add($"IFCTRIANGULATEDFACESET(#{points},$,.T.,((1,3,2),(1,2,4),(2,3,4),(1,4,3)),$)");
        var model = Open(IfcSchema.Ifc4, "(100.,200.,300.)", Straight, body, sweep, faces);

        var mesh = Mesh(model);
        FullBox(mesh, new(97, 195, 300), new(103, 205, 303));
        Assert.Contains(mesh.Vertices, v => v == new IfcVector3(100, 200, 301));
        Assert.Contains(mesh.Vertices, v => v == new IfcVector3(101, 200, 300));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public void NearIdentityProductRotation_KeepsExtrusionAndBrepSharedCornersCoincident(int productX)
    {
        const double x = 6_400_000;
        var body = new StepBody();
        int sweep = ExtrudedRectangle(body, 6, 10, 0, 3, solidX: x);
        int[] corners = [
            body.Point(x - 3, -5, 3), body.Point(x + 3, -5, 3), body.Point(x + 3, 5, 3), body.Point(x - 3, 5, 3),
            body.Point(x - 3, -5, 6), body.Point(x + 3, -5, 6), body.Point(x + 3, 5, 6), body.Point(x - 3, 5, 6)];
        int[] faces = [Face(0, 3, 2, 1), Face(4, 5, 6, 7), Face(0, 1, 5, 4),
            Face(1, 2, 6, 5), Face(2, 3, 7, 6), Face(3, 0, 4, 7)];
        int shell = body.Add($"IFCCLOSEDSHELL(({References(faces)}))");
        int brep = body.Add($"IFCFACETEDBREP(#{shell})");
        var model = Open(IfcSchema.Ifc4, $"({StepBody.Real(productX)},0.,0.)", "(1.,5.E-10,0.)", body, "SolidModel", sweep, brep);

        var mesh = Mesh(model);
        var sweepCorners = mesh.Vertices.Take(8).Where(v => v.Z == 3).ToArray();
        var brepCorners = mesh.Vertices.Skip(8).Where(v => v.Z == 3).Distinct().ToArray();
        Assert.Equal(4, sweepCorners.Length);
        Assert.Equal(4, brepCorners.Length);
        Assert.Equal(-4.9968, sweepCorners.Min(v => v.Y), 4);
        Assert.All(sweepCorners, corner => Assert.Contains(brepCorners, other => (corner - other).Length < 1e-8));

        int Face(params int[] indices)
        {
            int loop = body.Add($"IFCPOLYLOOP(({References(indices.Select(i => corners[i]))}))");
            int bound = body.Add($"IFCFACEOUTERBOUND(#{loop},.T.)");
            return body.Add($"IFCFACE((#{bound}))");
        }

        static string References(IEnumerable<int> ids) => string.Join(",", ids.Select(id => "#" + id));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void RotationBelowTheTranslationTolerance_IsNotRetainedAsATranslationOnlySolid(IfcSchema schema)
    {
        // Rotating a solid 6.4 million units from the product origin by 5e-10 radians moves it by 3.2 mm.
        var rotated = ReadRectangle(schema, "(1.,5.E-10,0.)");
        var rotatedElement = Assert.Single(rotated.AllElements);
        var mesh = Assert.IsType<IfcMesh>(rotatedElement.Mesh);
        Assert.Equal(-4.9968, mesh.BoundingBox.Min.Y, 4);
        Assert.Equal(5.0032, mesh.BoundingBox.Max.Y, 4);
        Assert.Null(rotatedElement.Solid);

        var saved = Assert.IsType<IfcMesh>(Assert.Single(IfcModel.Open(new StringReader(rotated.ToStepString())).AllElements).Mesh);
        Assert.Equal(mesh.BoundingBox.Min.Y, saved.BoundingBox.Min.Y, 6);
        Assert.Equal(mesh.BoundingBox.Max.Y, saved.BoundingBox.Max.Y, 6);

        // Without rotation the solid stands for the body exactly: the mesh, the solid and the saved file agree.
        var straight = ReadRectangle(schema, "(1.,0.,0.)");
        var straightElement = Assert.Single(straight.AllElements);
        var straightMesh = Assert.IsType<IfcMesh>(straightElement.Mesh);
        var retained = straightElement.Solid ?? throw new Xunit.Sdk.XunitException("The translation-only solid was not retained.");
        Assert.Equal(-5, straightMesh.BoundingBox.Min.Y, 9);
        Assert.Equal(5, straightMesh.BoundingBox.Max.Y, 9);
        Assert.Equal(straightMesh.Vertices, retained.ToMesh().Vertices);
        var straightSaved = Assert.IsType<IfcMesh>(Assert.Single(IfcModel.Open(new StringReader(straight.ToStepString())).AllElements).Mesh);
        Assert.Equal(straightMesh.Vertices, straightSaved.Vertices);
    }

    [Theory]
    [InlineData(0, 5e-10)]
    [InlineData(10, 5e-10)]
    [InlineData(10, 0)]
    public void RevolvedSolid_UsesTheFullPlacementAndIsRetainedOnlyForAnExactTranslation(int productX, double rotation)
    {
        var body = new StepBody();
        int point = body.Add("IFCCARTESIANPOINT((5.,0.))");
        int placement2D = body.Add($"IFCAXIS2PLACEMENT2D(#{point},$)");
        int profile = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,'R',#{placement2D},2.,4.)");
        int origin = body.Add("IFCCARTESIANPOINT((0.,0.,0.))");
        int position = body.Add($"IFCAXIS2PLACEMENT3D(#{origin},$,$)");
        int axisPoint = body.Add("IFCCARTESIANPOINT((0.,0.,0.))");
        int axisDirection = body.Add("IFCDIRECTION((0.,1.,0.))");
        int axis = body.Add($"IFCAXIS1PLACEMENT(#{axisPoint},#{axisDirection})");
        int revolved = body.Add($"IFCREVOLVEDAREASOLID(#{profile},#{position},#{axis},6.283185307179586)");
        var model = Open(IfcSchema.Ifc4, $"({StepBody.Real(productX)},0.,0.)", $"(1.,{StepBody.Real(rotation)},0.)", body, revolved);

        var element = Assert.Single(model.AllElements);
        var mesh = Assert.IsType<IfcMesh>(element.Mesh);
        var corner = new IfcVector3(productX + 6 - 2 * rotation, 2 + 6 * rotation, 0);
        Assert.Contains(mesh.Vertices, vertex => (vertex - corner).Length < 1e-10);
        Assert.Equal(rotation == 0, element.RevolvedSolid is not null);
    }

    [Theory]
    [InlineData("MappedRepresentation", 0.0, 90)]
    [InlineData("MappedRepresentation", 18014398509481984.0, 0)] // 2^54
    [InlineData("CSG", 0.0, 270)]
    [InlineData("CSG", 18014398509481984.0, 0)]
    [InlineData("CSG", 18014398509481984.0, 0, true)]
    [InlineData("SweptSolid", 18014398509481984.0, 90)]
    public void WrappedAsymmetricSweep_DoesNotImportCollapsedTriangles(string type, double offset, double expectedVolume, bool swap = false)
    {
        const IfcSchema schema = IfcSchema.Ifc4;
        var body = new StepBody();
        int sweep = AsymmetricSweep(schema, body, offset, "(0.,0.,1.)");
        int item;
        if (type == "CSG")
        {
            int box = ExtrudedRectangle(body, 6, 10, offset + 20, 3);
            item = body.Add($"IFCBOOLEANRESULT(.UNION.,#{(swap ? box : sweep)},#{(swap ? sweep : box)})");
        }
        else if (type == "MappedRepresentation")
        {
            item = MappedSweep(body, sweep);
        }
        else
        {
            item = sweep;
        }

        var model = Open(schema, $"({StepBody.Real(-offset)},0.,0.)", Straight, body, type, item);
        if (expectedVolume == 0)
        {
            Assert.Null(Assert.Single(model.AllElements).Mesh);
            Assert.Contains(model.GeometryImportWarnings, warning => warning.Contains($" #{sweep}: ") && warning.Contains("collapsed"));
            Assert.Contains(model.SkippedRepresentationItems, skipped => skipped.ItemId == (type == "CSG" ? item : sweep)
                && skipped.Reason.Contains("collapsed"));
        }
        else
        {
            var mesh = Mesh(model);
            Assert.Empty(model.GeometryImportWarnings);
            Assert.Equal(expectedVolume, GeometryItemFile.SignedVolume(mesh), 9);
            Assert.Equal(0, CountZeroAreaTriangles(mesh));
            var reopened = Mesh(IfcModel.Open(new StringReader(model.ToStepString())));
            Assert.Equal(expectedVolume, GeometryItemFile.SignedVolume(reopened), 9);
            Assert.Equal(0, CountZeroAreaTriangles(reopened));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MappedAsymmetricSweep_ChecksEachInstanceWithoutReusingPlacementDiagnostics(bool collapsedFirst)
    {
        var body = new StepBody();
        int sweep = AsymmetricSweep(IfcSchema.Ifc4, body, 0, "(0.,0.,1.)");
        int mapped = MappedSweep(body, sweep);
        var far = $"({StepBody.Real(2 * Offset)},0.,0.)";
        const string near = "(0.,0.,0.)";
        int otherOrigin = body.Add($"IFCCARTESIANPOINT({(collapsedFirst ? near : far)})");
        int otherFrame = body.Add($"IFCAXIS2PLACEMENT3D(#{otherOrigin},$,$)");
        int otherPlacement = body.Add($"IFCLOCALPLACEMENT($,#{otherFrame})");
        int otherRep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','MappedRepresentation',(#{mapped}))");
        int otherShape = body.Add($"IFCPRODUCTDEFINITIONSHAPE($,$,(#{otherRep}))");
        body.Add($"IFCBUILDINGELEMENTPROXY('2YvctVUKr0kugbFTf53O9L',$,'Other',$,$,#{otherPlacement},#{otherShape},$,$)");
        var model = Open(IfcSchema.Ifc4, collapsedFirst ? far : near, Straight, body, "MappedRepresentation", mapped);

        var valid = Assert.Single(model.AllElements, e => e.Name == (collapsedFirst ? "Other" : "Item"));
        var collapsed = Assert.Single(model.AllElements, e => e.Name != valid.Name);
        var mesh = Assert.IsType<IfcMesh>(valid.Mesh);
        Assert.Equal(90, GeometryItemFile.SignedVolume(mesh), 9);
        Assert.Equal(0, CountZeroAreaTriangles(mesh));
        Assert.Null(collapsed.Mesh);
        var skipped = Assert.Single(model.SkippedRepresentationItems, skipped => skipped.ItemId == sweep);
        Assert.Equal(collapsed.Name, skipped.ElementName);
        Assert.Contains("collapsed", skipped.Reason);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, false, true)]
    [InlineData(false, false, true, true)]
    [InlineData(true, false, true, true)]
    [InlineData(false, false, false, true, true)]
    [InlineData(true, false, false, true, true)]
    [InlineData(false, false, true, true, true)]
    [InlineData(true, false, true, true, true)]
    [InlineData(false, false, false, true, true, true)]
    [InlineData(true, false, false, true, true, true)]
    public void MappedSensitiveComposite_ChecksEachInstanceWithoutReusingDiagnostics(bool collapsedFirst, bool asymmetric,
        bool largeAsymmetric = false, bool derived = false, bool mirrored = false, bool standalone = false)
    {
        var body = new StepBody();
        int strip;
        if (derived)
        {
            int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(mirrored ? -4 : 4, 0)},$)");
            string dimensions = largeAsymmetric ? "16.,2.,0.25,4." : "0.5,2.,0.25,0.1";
            int parent = body.Add($"IFCUSHAPEPROFILEDEF(.AREA.,$,#{placement},{dimensions},$,$,$)");
            int op = body.Add($"IFCCARTESIANTRANSFORMATIONOPERATOR2D($,$,#{body.Point(0, 0)},1.)");
            strip = mirrored
                ? body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)")
                : body.Add($"IFCDERIVEDPROFILEDEF(.AREA.,$,#{parent},#{op},$)");
        }
        else if (asymmetric)
        {
            int placement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(4, 0)},$)");
            string dimensions = largeAsymmetric ? "2.,16.,0.25,4.,$,1.5,4.,$,$,$,$,$" : "2.,0.5,0.25,0.1,$,1.5,0.15,$,$,$,$,$";
            strip = body.Add($"IFCASYMMETRICISHAPEPROFILEDEF(.AREA.,$,#{placement},{dimensions})");
        }
        else
        {
            int curve = body.Add($"IFCPOLYLINE((#{body.Point(2, 0)},#{body.Point(6, 0)}))");
            strip = body.Add($"IFCCENTERLINEPROFILEDEF(.AREA.,$,#{curve},0.25)");
        }
        int rectanglePlacement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(-3, 0)},$)");
        int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{rectanglePlacement},2.,2.)");
        int composite = body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{rectangle},#{strip}),$)");
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{(standalone ? strip : composite)},#6,#15,3.)");
        int mapped = MappedSweep(body, sweep);

        var far = $"(0.,{StepBody.Real(2 * Offset)},0.)";
        const string near = "(0.,0.,0.)";
        int otherOrigin = body.Add($"IFCCARTESIANPOINT({(collapsedFirst ? near : far)})");
        int otherFrame = body.Add($"IFCAXIS2PLACEMENT3D(#{otherOrigin},$,$)");
        int otherPlacement = body.Add($"IFCLOCALPLACEMENT($,#{otherFrame})");
        int otherRep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','MappedRepresentation',(#{mapped}))");
        int otherShape = body.Add($"IFCPRODUCTDEFINITIONSHAPE($,$,(#{otherRep}))");
        body.Add($"IFCBUILDINGELEMENTPROXY('2YvctVUKr0kugbFTf53O9L',$,'Other',$,$,#{otherPlacement},#{otherShape},$,$)");

        var model = Open(IfcSchema.Ifc4, collapsedFirst ? far : near, Straight, body, "MappedRepresentation", mapped);
        var valid = Assert.Single(model.AllElements, e => e.Name == (collapsedFirst ? "Other" : "Item"));
        var collapsed = Assert.Single(model.AllElements, e => e.Name != valid.Name);
        var mesh = Assert.IsType<IfcMesh>(valid.Mesh);
        Assert.Equal(standalone ? 1.425 : derived ? (largeAsymmetric ? 66 : 13.425) : largeAsymmetric ? 60 : asymmetric ? 13.4625 : 15,
            GeometryItemFile.SignedVolume(mesh), 9);
        Assert.Equal(0, CountZeroAreaTriangles(mesh));
        GeometryItemFile.AssertClosed(mesh);
        Assert.Null(collapsed.Mesh);
        var skipped = Assert.Single(model.SkippedRepresentationItems, skipped => skipped.ItemId == sweep);
        Assert.Equal(collapsed.Name, skipped.ElementName);
        Assert.Contains("collapsed", skipped.Reason);
    }

    [Fact]
    public void MirroredChannel_DirectCollapsedPlacementIsReported()
    {
        var body = new StepBody();
        int parentPlacement = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(4, 0)},$)");
        int parent = body.Add($"IFCUSHAPEPROFILEDEF(.AREA.,$,#{parentPlacement},0.5,2.,0.25,0.1,$,$,$)");
        int mirrored = body.Add($"IFCMIRROREDPROFILEDEF(.AREA.,$,#{parent},*,$)");
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{mirrored},#6,#15,3.)");
        var model = Open(IfcSchema.Ifc4, $"(0.,{StepBody.Real(2 * Offset)},0.)", Straight, body, sweep);
        Assert.Null(Assert.Single(model.AllElements).Mesh);
        var skipped = Assert.Single(model.SkippedRepresentationItems, item => item.ItemId == sweep);
        Assert.Contains("mirrored channel extrusion collapsed", skipped.Reason);
    }

    private static int MappedSweep(StepBody body, int sweep)
    {
        int rep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','SweptSolid',(#{sweep}))");
        int map = body.Add($"IFCREPRESENTATIONMAP(#6,#{rep})");
        int target = body.Add("IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#5,1.,$)");
        return body.Add($"IFCMAPPEDITEM(#{map},#{target})");
    }

    private static IfcMesh ReadObliqueSweep(IfcSchema schema, double profileX, double productX)
    {
        var body = new StepBody();
        int sweep = AsymmetricSweep(schema, body, profileX, "(3.,0.,4.)");
        return Mesh(Open(schema, $"({StepBody.Real(productX)},0.,0.)", Straight, body, sweep));
    }

    private static IfcMesh ReadSweepWithBox(IfcSchema schema, double profileX, double productX)
    {
        var body = new StepBody();
        int sweep = AsymmetricSweep(schema, body, profileX, "(0.,0.,1.)");
        int box = ExtrudedRectangle(body, 8, 4, profileX + 20, 3);
        return Mesh(Open(schema, $"({StepBody.Real(productX)},0.,0.)", Straight, body, sweep, box));
    }

    private static IfcModel ReadRectangle(IfcSchema schema, string refDirection)
    {
        var body = new StepBody();
        int sweep = ExtrudedRectangle(body, 6, 10, 0, 3, solidX: 6_400_000);
        return Open(schema, "(0.,0.,0.)", refDirection, body, sweep);
    }

    private static IfcMesh Mesh(IfcModel model)
    {
        Assert.Empty(model.RepresentationImportWarnings);
        return Assert.IsType<IfcMesh>(Assert.Single(model.AllElements).Mesh);
    }

    /// <summary>The asymmetric I-section of the other tests (flanges 6 and 4 wide, 2 and 1 thick, web 2) swept 3 deep.</summary>
    private static int AsymmetricSweep(IfcSchema schema, StepBody body, double profileX, string direction)
    {
        int point = body.Add($"IFCCARTESIANPOINT(({StepBody.Real(profileX)},0.))");
        int placement2D = body.Add($"IFCAXIS2PLACEMENT2D(#{point},$)");
        string parameters = schema == IfcSchema.Ifc2x3 ? "6.,10.,2.,2.,$,4.,1.,$,$" : "6.,10.,2.,2.,0.,4.,1.,0.,0.,0.,0.,0.";
        int profile = body.Add($"IFCASYMMETRICISHAPEPROFILEDEF(.AREA.,'I60/40',#{placement2D},{parameters})");
        return Sweep(body, profile, 0, direction, 3);
    }

    private static int ExtrudedRectangle(StepBody body, double width, double height, double profileX, double depth, double solidX = 0)
    {
        int point = body.Add($"IFCCARTESIANPOINT(({StepBody.Real(profileX)},0.))");
        int placement2D = body.Add($"IFCAXIS2PLACEMENT2D(#{point},$)");
        int profile = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,'R',#{placement2D},{StepBody.Real(width)},{StepBody.Real(height)})");
        return Sweep(body, profile, solidX, "(0.,0.,1.)", depth);
    }

    private static int Sweep(StepBody body, int profile, double solidX, string direction, double depth)
    {
        int origin = body.Add($"IFCCARTESIANPOINT(({StepBody.Real(solidX)},0.,0.))");
        int position = body.Add($"IFCAXIS2PLACEMENT3D(#{origin},$,$)");
        int extrusion = body.Add($"IFCDIRECTION({direction})");
        return body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{position},#{extrusion},{StepBody.Real(depth)})");
    }

    /// <summary>Opens a one-element file whose product is placed at <paramref name="productOrigin"/> with the given reference direction.</summary>
    private static IfcModel Open(IfcSchema schema, string productOrigin, string refDirection, StepBody body, params int[] items) =>
        Open(schema, productOrigin, refDirection, body, "SweptSolid", items);

    private static IfcModel Open(IfcSchema schema, string productOrigin, string refDirection, StepBody body, string representationType, params int[] items)
    {
        string fileSchema = schema == IfcSchema.Ifc2x3 ? "IFC2X3" : "IFC4";
        string ifc = $$"""
            ISO-10303-21;
            HEADER;
            FILE_SCHEMA(('{{fileSchema}}'));
            ENDSEC;
            DATA;
            #1=IFCPROJECT('0YvctVUKr0kugbFTf53O9L',$,'Placement',$,$,$,$,(#7),#2);
            #2=IFCUNITASSIGNMENT((#3,#4));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #4=IFCSIUNIT(*,.PLANEANGLEUNIT.,$,.RADIAN.);
            #5=IFCCARTESIANPOINT((0.,0.,0.));
            #6=IFCAXIS2PLACEMENT3D(#5,$,$);
            #7=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-05,#6,$);
            #8=IFCLOCALPLACEMENT($,#14);
            #9=IFCSHAPEREPRESENTATION(#7,'Body','{{representationType}}',({{string.Join(",", items.Select(id => "#" + id))}}));
            #10=IFCPRODUCTDEFINITIONSHAPE($,$,(#9));
            #11=IFCBUILDINGELEMENTPROXY('1YvctVUKr0kugbFTf53O9L',$,'Item',$,$,#8,#10,$,$);
            #12=IFCCARTESIANPOINT({{productOrigin}});
            #13=IFCDIRECTION({{refDirection}});
            #14=IFCAXIS2PLACEMENT3D(#12,#15,#13);
            #15=IFCDIRECTION((0.,0.,1.));
            {{body}}
            ENDSEC;
            END-ISO-10303-21;
            """;
        return IfcModel.Open(new StringReader(ifc));
    }

    private static int CountZeroAreaTriangles(IfcMesh mesh)
    {
        int count = 0;
        for (int i = 0; i + 2 < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]];
            var b = mesh.Vertices[mesh.Indices[i + 1]];
            var c = mesh.Vertices[mesh.Indices[i + 2]];
            if (IfcVector3.Cross(b - a, c - a).Length < 1e-9) count++;
        }
        return count;
    }

    private static void FullBox(IfcMesh mesh, IfcVector3 min, IfcVector3 max) =>
        GeometryItemFile.AssertBox(mesh, min, max, 1e-9);
}
