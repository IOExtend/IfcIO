using System.Text;
using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public sealed class SweepImportBudgetTests
{
    private const string Header = """
        ISO-10303-21;
        HEADER;
        FILE_SCHEMA(('IFC4'));
        ENDSEC;
        DATA;
        #1=IFCPROJECT('0YvctVUKr0kugbFTf53O9L',$,'Geometry items',$,$,$,$,(#7),#2);
        #2=IFCUNITASSIGNMENT((#3));
        #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
        #5=IFCCARTESIANPOINT((0.,0.,0.));
        #6=IFCAXIS2PLACEMENT3D(#5,$,$);
        #7=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-05,#6,$);
        #8=IFCLOCALPLACEMENT($,#6);
        """;

    // A cut needs matching facets on the host and its openings, and its cost grows with their number.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Open_KeepsTheBaseResolutionOfOpeningsAndTheirHosts(bool mapped)
    {
        var body = new StepBody();
        int up = body.Direction(0, 0, 1);
        int Product(string type, string name, double radius, int placement, bool map)
        {
            int profile = body.Add($"IFCCIRCLEPROFILEDEF(.AREA.,$,$,{StepBody.Real(radius)})");
            int item = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{placement},#{up},3.)");
            string kind = "SweptSolid";
            if (map)
            {
                int source = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','SweptSolid',(#{item}))");
                item = body.Add($"IFCMAPPEDITEM(#{body.Add($"IFCREPRESENTATIONMAP(#6,#{source})")}," +
                    $"#{body.Add("IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#5,$,$)")})");
                kind = "MappedRepresentation";
            }
            int rep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','{kind}',(#{item}))");
            int shape = body.Add($"IFCPRODUCTDEFINITIONSHAPE($,$,(#{rep}))");
            return body.Add($"{type}('{IfcGuid.NewGuid()}',$,'{name}',$,$,#8,#{shape},$,$)");
        }

        int host = Product("IFCBUILDINGELEMENTPROXY", "Host", 0.5, 6, false);
        int opening = Product("IFCOPENINGELEMENT", "Opening", 0.25, body.Axis(new IfcVector3(0, 0, 1), IfcVector3.UnitZ), mapped);
        Product("IFCBUILDINGELEMENTPROXY", "Column", 0.5, 6, false);
        body.Add($"IFCRELVOIDSELEMENT('{IfcGuid.NewGuid()}',$,$,$,#{host},#{opening})");

        var opened = IfcModel.Open(new StringReader($"{Header}\n{body}ENDSEC;\nEND-ISO-10303-21;\n"));
        var column = opened.AllElements.Single(e => e.Name == "Column");
        var wall = opened.AllElements.Single(e => e.Name == "Host");
        Assert.Equal(2 * 64, column.Mesh!.Vertices.Count);
        Assert.Equal(2 * 16, wall.Mesh!.Vertices.Count);
        Assert.Equal(2 * 16, Assert.Single(wall.Openings).Mesh!.Vertices.Count);
        double area = 8 * Math.Sin(Math.Tau / 16);
        double cut = GeometryItemFile.SignedVolume(wall.GetCutMesh(out int uncut)!);
        Assert.Equal(0, uncut);
        Assert.Equal(area * (0.25 * 3 - 0.0625 * 2), cut, 9);
    }

    [Theory]
    [InlineData(100, false, true)]
    [InlineData(249, false, false)]
    [InlineData(250, true, false)]
    public void Open_SharedCylinderItemsKeepTheGeometryExpansionLimit(int sharedBodies, bool exceedsLimit, bool allSinglesRefine)
    {
        const int itemCount = 160;
        var body = new StepBody();
        int profile = body.Add("IFCCIRCLEPROFILEDEF(.AREA.,$,$,0.5)");
        int direction = body.Direction(0, 0, 1);
        var items = Enumerable.Range(0, itemCount)
            .Select(i => body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#6,#{direction},{i + 1}.)"))
            .Select(id => $"#{id}").ToArray();
        var sharedItems = string.Join(',', items);
        var step = new StringBuilder(Header).AppendLine();
        for (int i = 0; i < sharedBodies + 60; i++)
        {
            bool shared = i < sharedBodies;
            int rep = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','SweptSolid',({(shared ? sharedItems : items[i - sharedBodies])}))");
            int shape = body.Add($"IFCPRODUCTDEFINITIONSHAPE($,$,(#{rep}))");
            body.Add($"IFCBUILDINGELEMENTPROXY('{IfcGuid.NewGuid()}',$,'{(shared ? "Shared" : "Single")}',$,$,#8,#{shape},$,$)");
        }
        string file = step.Append(body).AppendLine("ENDSEC;").AppendLine("END-ISO-10303-21;").ToString();
        if (exceedsLimit)
        {
            var error = Assert.Throws<InvalidDataException>(() => IfcModel.Open(new StringReader(file)));
            Assert.Contains("vertices (limit", error.Message, StringComparison.Ordinal);
            return;
        }

        var opened = IfcModel.Open(new StringReader(file));
        Assert.Equal(sharedBodies + 60, opened.AllElements.Count());
        Assert.All(opened.AllElements.Where(e => e.Name == "Shared"), e => Assert.Equal(itemCount * 32, e.Mesh!.Vertices.Count));
        var counts = opened.AllElements.Where(e => e.Name == "Single").Select(e => e.Mesh!.Vertices.Count).ToArray();
        Assert.Contains(128, counts);
        Assert.All(counts, count => Assert.True(count is 32 or 128));
        Assert.Equal(allSinglesRefine, !counts.Contains(32));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_RoundTripsCurvedSweepMeshAccuracy(IfcSchema schema)
    {
        var first = IfcModel.Create("Metres", schema);
        first.LengthUnit = IfcLengthUnit.Metre;
        var second = IfcModel.Create("Millimetres", schema);
        second.AddExtrudedRectangle("Ellipse", 1, 1, 1, ifcType: "IfcBuildingElementProxy").Solid =
            new IfcExtrudedAreaSolid(new IfcEllipseProfileDef(500, 250), 2000);
        second.AddRevolvedSolid("Ring", new IfcRectangleProfileDef(200, 20, new IfcVector3(1000, 0, 0)), Math.Tau,
            axis: new IfcAxis1Placement(IfcVector3.Zero, IfcVector3.UnitY), ifcType: "IfcBuildingElementProxy");

        var merged = IfcPatch.Merge([first, second]);
        var reopened = IfcModel.Open(new StringReader(merged.ToStepString()));
        var ellipse = Assert.Single(reopened.AllElements, e => e.Name == "Ellipse");
        var ring = Assert.Single(reopened.AllElements, e => e.Name == "Ring");
        Assert.NotNull(ellipse.Solid);
        Assert.NotNull(ring.RevolvedSolid);
        const int slices = 64;
        double step = Math.Tau / slices;
        AssertVolume(ellipse.GetEffectiveMesh()!, 2 * slices, slices * Math.Sin(step) * 0.5 * 0.25);
        AssertVolume(ring.GetEffectiveMesh()!, 4 * slices, slices * Math.Sin(step) * 0.2 * 0.02);

        static void AssertVolume(IfcMesh mesh, int expectedVertices, double expectedVolume)
        {
            Assert.Equal(expectedVertices, mesh.Vertices.Count);
            Assert.InRange(GeometryItemFile.SignedVolume(mesh) / expectedVolume, 0.999999, 1.000001);
        }
    }
}
