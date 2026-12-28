using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class MergeTypeMaterialTests
{
    private static IfcModel Reopen(IfcModel model) => IfcModel.Open(new StringReader(model.ToStepString()));

    // A model in metres merged into one in millimetres: its wall type's layers and its beam type's section are
    // converted with its bodies, and two walls of the type still share it
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_ConvertsTheMaterialSetsOfElementTypes(IfcSchema schema)
    {
        var first = IfcModel.Create("Millimetres", schema);
        first.AddExtrudedRectangle("Anchor", 1000, 200, 3000, ifcType: "IFCWALL");
        var second = IfcModel.Create("Metres", schema);
        second.LengthUnit = IfcLengthUnit.Metre;
        var concrete = new IfcMaterial { Name = "Concrete" };
        var steel = new IfcMaterial { Name = "Steel S355" };
        var wallType = new IfcTypeProduct
        {
            Name = "Wall 300", IfcType = "IFCWALLTYPE",
            MaterialLayerSet = new IfcMaterialLayerSet("Wall 300", [new IfcMaterialLayer(concrete, 0.2), new IfcMaterialLayer(concrete, 0.1)]),
        };
        var beamType = new IfcTypeProduct
        {
            Name = "HEA 200", IfcType = "IFCBEAMTYPE",
            MaterialProfileSet = new IfcMaterialProfileSet("HEA 200", [new IfcMaterialProfile(new IfcRectangleProfileDef(0.2, 0.19), steel, "HEA 200")]),
        };
        second.TypeProducts.Add(wallType);
        second.TypeProducts.Add(beamType);
        second.AddExtrudedRectangle("Wall A", 1, 0.3, 3, ifcType: "IFCWALL").TypeProduct = wallType;
        second.AddExtrudedRectangle("Wall B", 1, 0.3, 3, ifcType: "IFCWALL").TypeProduct = wallType;
        second.AddExtrudedRectangle("Beam", 0.2, 0.19, 6, ifcType: "IFCBEAM").TypeProduct = beamType;

        var merged = IfcPatch.Merge([Reopen(first), Reopen(second)]);
        var reopened = Reopen(merged);
        var wallA = Assert.Single(reopened.AllElements, e => e.Name == "Wall A");
        var wallB = Assert.Single(reopened.AllElements, e => e.Name == "Wall B");
        Assert.Same(wallA.TypeProduct, wallB.TypeProduct);
        Assert.Equal([200.0, 100.0], wallA.TypeProduct!.MaterialLayerSet!.Layers.Select(l => Math.Round(l.LayerThickness, 9)));
        Assert.All(wallA.TypeProduct.MaterialLayerSet.Layers, l => Assert.Equal("Concrete", l.Material.Name));
        var beam = Assert.Single(reopened.AllElements, e => e.Name == "Beam").TypeProduct!;
        if (schema == IfcSchema.Ifc4)
        {
            var section = Assert.IsType<IfcRectangleProfileDef>(Assert.Single(beam.MaterialProfileSet!.MaterialProfiles).Profile);
            Assert.Equal((200.0, 190.0), (Math.Round(section.XDim, 9), Math.Round(section.YDim, 9)));
        }
        else Assert.Equal("Steel S355", beam.Material?.Name);

        // The source model keeps its own lengths
        Assert.Equal([0.2, 0.1], wallType.MaterialLayerSet!.Layers.Select(l => l.LayerThickness));
    }

    [Fact]
    public void Merge_KeepsTheTypeOfAModelInTheSameUnit()
    {
        var first = IfcModel.Create("First", IfcSchema.Ifc4);
        first.AddExtrudedRectangle("Anchor", 1000, 200, 3000, ifcType: "IFCWALL");
        var second = IfcModel.Create("Second", IfcSchema.Ifc4);
        var type = new IfcTypeProduct
        {
            Name = "Wall 300", IfcType = "IFCWALLTYPE",
            MaterialLayerSet = new IfcMaterialLayerSet("Wall 300", [new IfcMaterialLayer(new IfcMaterial { Name = "Concrete" }, 300)]),
        };
        second.AddExtrudedRectangle("Wall", 1000, 300, 3000, ifcType: "IFCWALL").TypeProduct = type;

        var merged = IfcPatch.Merge([first, second]);
        Assert.Same(type, Assert.Single(merged.AllElements, e => e.Name == "Wall").TypeProduct);
    }
}
