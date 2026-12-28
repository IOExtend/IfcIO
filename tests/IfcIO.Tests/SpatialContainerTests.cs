using IfcIO.Core;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

// Elements that a file contains directly in its site or building are contained there again when saved
public class SpatialContainerTests
{
    private static StepFile Read(string step)
    {
        using var reader = new StringReader(step);
        return StepReader.Read(reader);
    }

    private static IfcModel Open(string step)
    {
        using var reader = new StringReader(step);
        return IfcModel.Open(reader);
    }

    // A file with a wall in its storey and a terrain element contained directly in its site or building
    private static string Source(IfcSchema schema, string container)
    {
        var model = IfcModel.Create("Containers", schema);
        model.AddExtrudedRectangle("Wall", 8, 4, 2, ifcType: "IFCWALL");
        model.AddExtrudedRectangle("Terrain", 20, 20, 1, ifcType: "IFCBUILDINGELEMENTPROXY");
        string step = model.ToStepString();
        var file = Read(step);
        var terrain = Assert.Single(file.OfType("IFCBUILDINGELEMENTPROXY"), e => e.GetString(2) == "Terrain");
        var wall = Assert.Single(file.OfType("IFCWALL"));
        var rel = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"));
        var target = Assert.Single(file.OfType(container));
        string original = $"#{rel.Id}={rel.Type}({rel.RawArgs});";
        Assert.Contains(original, step, StringComparison.Ordinal);
        string guid = rel.GetRaw(0)!;
        string kept = $"#{rel.Id}={rel.Type}({guid},$,$,$,(#{wall.Id}),#{rel.GetRef(5)});";
        string moved = $"#9001=IFCRELCONTAINEDINSPATIALSTRUCTURE('3vB2YO$MX4xv5uCqZZG05x',$,$,$,(#{terrain.Id}),#{target.Id});";
        return step.Replace(original, kept + "\n" + moved, StringComparison.Ordinal);
    }

    // The type of the spatial structure element that contains the named element in the saved file
    private static string ContainerOf(string step, string element)
    {
        var file = Read(step);
        int id = file.Entities.Values.Single(e => e.Type is "IFCWALL" or "IFCBUILDINGELEMENTPROXY" && e.GetString(2) == element).Id;
        var rel = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), r => r.GetRefList(4).Contains(id));
        return file.Find(rel.GetRef(5))!.Type;
    }

    // The local placement that the named element's placement is relative to
    private static int? PlacementParentOf(string step, string element)
    {
        var file = Read(step);
        var product = file.Entities.Values.Single(e => e.Type is "IFCWALL" or "IFCBUILDINGELEMENTPROXY" && e.GetString(2) == element);
        return file.Find(product.GetRef(5)!)!.GetRef(0);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE")]
    [InlineData(IfcSchema.Ifc2x3, "IFCBUILDING")]
    [InlineData(IfcSchema.Ifc4, "IFCBUILDING")]
    public void Save_ContainsAnElementOfTheSiteOrBuildingThereAgain(IfcSchema schema, string container)
    {
        var model = Open(Source(schema, container));
        // The element is still listed in the first storey, as before
        Assert.Contains(model.Storeys[0].Elements, e => e.Name == "Terrain");

        for (int round = 0; round < 2; round++)
        {
            string saved = model.ToStepString();
            Assert.Equal(container, ContainerOf(saved, "Terrain"));
            Assert.Equal("IFCBUILDINGSTOREY", ContainerOf(saved, "Wall"));

            // The element's placement is relative to the same site or building, and the wall's to its storey
            var file = Read(saved);
            Assert.Equal(Assert.Single(file.OfType(container)).GetRef(5), PlacementParentOf(saved, "Terrain"));
            Assert.Equal(Assert.Single(file.OfType("IFCBUILDINGSTOREY")).GetRef(5), PlacementParentOf(saved, "Wall"));
            model = Open(saved);
        }
    }

    [Fact]
    public void Save_ContainsAnElementMovedToAnotherStoreyInThatStorey()
    {
        var model = Open(Source(IfcSchema.Ifc4, "IFCSITE"));
        var terrain = model.Storeys[0].Elements.Single(e => e.Name == "Terrain");
        model.Storeys[0].Elements.Remove(terrain);
        model.AddStorey("Level 2", 3000).Elements.Add(terrain);

        string saved = model.ToStepString();
        Assert.Equal("IFCBUILDINGSTOREY", ContainerOf(saved, "Terrain"));
        Assert.Equal("Level 2", Assert.Single(Open(saved).Storeys, s => s.Elements.Any(e => e.Name == "Terrain")).Name);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ExtractAndMerge_KeepTheSiteContainer(IfcSchema schema)
    {
        var model = Open(Source(schema, "IFCSITE"));
        var other = IfcModel.Create("Other", schema);
        other.AddExtrudedRectangle("Column", 1, 1, 3, ifcType: "IFCCOLUMN");

        Assert.Equal("IFCSITE", ContainerOf(IfcPatch.Extract(model, _ => true).ToStepString(), "Terrain"));
        string merged = IfcPatch.Merge([other, model]).ToStepString();
        Assert.Equal("IFCSITE", ContainerOf(merged, "Terrain"));
        Assert.Equal("IFCBUILDINGSTOREY", ContainerOf(merged, "Wall"));
    }
}
