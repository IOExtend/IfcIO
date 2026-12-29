using IfcIO.Core;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class TypeLayerSetRoundTripTests
{
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_NormalizesLayerLengthsFromCentimetres(IfcSchema schema)
    {
        string input = CreateWall(schema, 20).ToStepString()
            .Replace(".LENGTHUNIT.,$,.METRE.", ".LENGTHUNIT.,.CENTI.,.METRE.", StringComparison.Ordinal);
        var reopened = IfcModel.Open(new StringReader(input));

        CheckWall(reopened, IfcLengthUnit.Metre, 0.2);
        CheckWall(IfcModel.Open(new StringReader(reopened.ToStepString())), IfcLengthUnit.Metre, 0.2);
    }

    [Theory]
    [InlineData(IfcLengthUnit.Millimetre, 200)]
    [InlineData(IfcLengthUnit.Metre, 0.2)]
    public void Merge_KeepsTypeAndOccurrenceOnTheSameLayerSet(IfcLengthUnit targetUnit, double thickness)
    {
        var source = IfcModel.Open(new StringReader(CreateWall(IfcSchema.Ifc4, 0.2).ToStepString()));
        var target = IfcModel.Create("Target", IfcSchema.Ifc4);
        target.LengthUnit = targetUnit;
        var combined = IfcPatch.Merge([target, source]);

        CheckWall(combined, targetUnit, thickness);
        CheckWall(IfcModel.Open(new StringReader(combined.ToStepString())), targetUnit, thickness);
        CheckWall(source, IfcLengthUnit.Metre, 0.2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_PreservesSupportedEdgeOffsetsInTypeLayerSet(bool withOrdinaryLayer)
    {
        var model = CreateWall(IfcSchema.Ifc4, 0.2);
        if (withOrdinaryLayer)
            model.TypeProducts[0].MaterialLayerSet!.AddLayer(new IfcMaterial { Name = "Gypsum" }, 0.01);
        string input = model.ToStepString();
        var layer = StepReader.Read(new StringReader(input)).OfType("IFCMATERIALLAYER").First();
        string record = $"#{layer.Id}=IFCMATERIALLAYER({string.Join(',', layer.Arguments)});";
        // Replace the first member without changing the parent set or its associations.
        Assert.Contains(record, input, StringComparison.Ordinal);
        input = input.Replace(record,
            $"#{layer.Id}=IFCMATERIALLAYERWITHOFFSETS({string.Join(',', layer.Arguments)},.AXIS1.,(-0.01,0.01));",
            StringComparison.Ordinal);

        var reopened = IfcModel.Open(new StringReader(input));
        var step = StepReader.Read(new StringReader(reopened.ToStepString()));
        var set = Assert.Single(step.OfType("IFCMATERIALLAYERSET"));
        Assert.Equal(withOrdinaryLayer ? 2 : 1, set.GetRefList(0).Count);
        var layerWithOffsets = step.Find(set.GetRefList(0)[0])!;
        Assert.Equal("IFCMATERIALLAYERWITHOFFSETS", layerWithOffsets.Type);
        Assert.Equal(".AXIS1.", layerWithOffsets.GetRaw(7));
        Assert.Equal("(-0.01,0.01)", layerWithOffsets.GetRaw(8));
        int type = Assert.Single(step.OfType("IFCWALLTYPE")).Id;
        Assert.Equal(set.Id, Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(type)).GetRef(5));
        Assert.Equal(set.Id, Assert.Single(step.OfType("IFCMATERIALLAYERSETUSAGE")).GetRef(0));
        Assert.Empty(reopened.TypeProductWriteWarnings);
    }

    private static IfcModel CreateWall(IfcSchema schema, double thickness)
    {
        var model = IfcModel.Create("Wall layers", schema);
        model.LengthUnit = IfcLengthUnit.Metre;
        var layers = new IfcMaterialLayerSet("Core", [new IfcMaterialLayer(new IfcMaterial { Name = "Brick" }, thickness)]);
        var type = new IfcTypeProduct { Name = "Wall type", IfcType = "IFCWALLTYPE", MaterialLayerSet = layers };
        model.TypeProducts.Add(type);
        var wall = model.AddExtrudedRectangle("Wall", 5 * thickness, thickness, 15 * thickness, ifcType: "IFCWALL");
        wall.TypeProduct = type;
        wall.MaterialLayerSet = new IfcMaterialLayerSetUsage(layers, -thickness / 2);
        return model;
    }

    private static void CheckWall(IfcModel model, IfcLengthUnit unit, double thickness)
    {
        string saved = model.ToStepString();
        var step = StepReader.Read(new StringReader(saved));
        var project = Assert.Single(step.OfType("IFCPROJECT"));
        var assignment = step.Find(project.GetRef(8))!;
        var lengthUnit = Assert.Single(assignment.GetRefList(0).Select(id => step.Find(id)), u => u?.GetRaw(1) == ".LENGTHUNIT.");
        Assert.Equal(unit == IfcLengthUnit.Metre ? null : ".MILLI.", lengthUnit!.GetRaw(2));
        var type = Assert.Single(step.OfType("IFCWALLTYPE"));
        var wall = Assert.Single(step.OfType("IFCWALL"));
        StepEntity Association(int id) => Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"), rel => rel.GetRefList(4).Contains(id));
        var set = step.Find(Association(type.Id).GetRef(5))!;
        var usage = step.Find(Association(wall.Id).GetRef(5))!;
        Assert.Single(step.OfType("IFCMATERIALLAYERSET"));
        Assert.Equal(set.Id, usage.GetRef(0));
        Assert.Equal(thickness, step.Find(Assert.Single(set.GetRefList(0)))!.GetReal(1)!.Value, 10);
        Assert.Equal(-thickness / 2, usage.GetReal(3)!.Value, 10);
        var body = Assert.Single(IfcModel.Open(new StringReader(saved)).AllElements).GetEffectiveMesh()!;
        Assert.Equal(thickness, body.BoundingBox.Size.Y, 10);
    }
}
