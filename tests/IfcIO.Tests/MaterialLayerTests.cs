using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public sealed class MaterialLayerTests
{
    [Fact]
    public void Merge_RejectsMixedUnitsForAProjectedLayerUsageWithABody()
    {
        var source = IfcModel.Create("Slab in metres", IfcSchema.Ifc4);
        source.LengthUnit = IfcLengthUnit.Metre;
        var slab = source.AddExtrudedRectangle("Layered slab", 2, 3, 0.1, ifcType: "IFCSLAB");
        slab.MaterialLayerSet = new(new IfcMaterialLayerSet("Slab layers", [new(new IfcMaterial { Name = "Concrete" }, 0.1)]),
            layerSetDirection: ".AXIS3.");
        var opened = IfcModel.Open(new StringReader(source.ToStepString()));
        var sameUnitTarget = IfcModel.Create("Target", IfcSchema.Ifc4);
        sameUnitTarget.LengthUnit = IfcLengthUnit.Metre;
        var saved = IfcPatch.Merge([sameUnitTarget, opened]).ToStepString();
        var control = Assert.Single(IfcModel.Open(new StringReader(saved)).AllElements);
        Assert.Equal(0.1, Assert.IsType<IfcExtrudedAreaSolid>(control.Solid).Depth);
        Assert.Equal(0.1, Assert.Single(control.MaterialLayerSet!.ForLayerSet.Layers).LayerThickness);

        var differentUnitTarget = IfcModel.Create("Target", IfcSchema.Ifc4);
        differentUnitTarget.LengthUnit = IfcLengthUnit.Millimetre;
        var error = Assert.Throws<InvalidDataException>(() => IfcPatch.Merge([differentUnitTarget, opened]));
        Assert.Contains("Layered slab", error.Message);
    }

    [Theory]
    [InlineData(1e308, -0.012, "thickness")]
    [InlineData(0.1, -1e308, "offset")]
    public void Merge_RejectsUnrepresentableLayerLengths(double thickness, double offset, string field)
    {
        var source = IfcModel.Create("Metres", IfcSchema.Ifc4);
        source.LengthUnit = IfcLengthUnit.Metre;
        var wall = source.AddStorey("Level", 0).AddWall("Wall");
        wall.MaterialLayerSet = new(new IfcMaterialLayerSet("Layers", [new(new IfcMaterial { Name = "Concrete" }, thickness)]), offset);
        var opened = IfcModel.Open(new StringReader(source.ToStepString()));
        var usage = Assert.Single(opened.AllElements).MaterialLayerSet!;
        Assert.Equal(thickness, Assert.Single(usage.ForLayerSet.Layers).LayerThickness);
        Assert.Equal(offset, usage.OffsetFromReferenceLine);

        var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        target.LengthUnit = IfcLengthUnit.Millimetre;
        var error = Assert.Throws<InvalidDataException>(() => IfcPatch.Merge([target, opened]));
        Assert.Contains(field, error.Message);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, ".U.")]
    [InlineData(IfcSchema.Ifc2x3, ".F.")]
    [InlineData(IfcSchema.Ifc2x3, "$")]
    [InlineData(IfcSchema.Ifc4, ".U.")]
    [InlineData(IfcSchema.Ifc4, ".F.")]
    [InlineData(IfcSchema.Ifc4, "$")]
    public void SaveAndMerge_PreserveImportedLayerVentilationUntilEdited(IfcSchema schema, string token)
    {
        var source = IfcModel.Create("Metres", schema);
        source.LengthUnit = IfcLengthUnit.Metre;
        var wall = source.AddStorey("Level", 0).AddWall("Wall");
        wall.MaterialLayerSet = new(new IfcMaterialLayerSet("Layers", [new(new IfcMaterial { Name = "Solid" }, 0.1)]));
        string originalText = source.ToStepString();
        var step = StepReader.Read(new StringReader(originalText));
        var layer = Assert.Single(step.OfType("IFCMATERIALLAYER"));
        var sourceText = originalText.Replace(
            $"#{layer.Id}=IFCMATERIALLAYER({layer.GetRaw(0)},{layer.GetRaw(1)},.F.",
            $"#{layer.Id}=IFCMATERIALLAYER($,{layer.GetRaw(1)},\\N\\{token}\\F\\", StringComparison.Ordinal);
        AssertLayer(sourceText, token);

        var opened = IfcModel.Open(new StringReader(sourceText));
        AssertLayer(opened.ToStepString(), token);
        var target = IfcModel.Create("Millimetres", schema);
        target.LengthUnit = IfcLengthUnit.Millimetre;
        var merged = IfcPatch.Merge([target, opened]);
        AssertLayer(merged.ToStepString(), token);
        var reopened = IfcModel.Open(new StringReader(merged.ToStepString()));
        var reopenedLayer = Assert.Single(Assert.Single(reopened.AllElements).MaterialLayerSet!.ForLayerSet.Layers);
        Assert.Equal(100, reopenedLayer.LayerThickness);
        Assert.False(reopenedLayer.IsVentilated);
        AssertLayer(reopened.ToStepString(), token);
        reopenedLayer.IsVentilated = false;
        AssertLayer(reopened.ToStepString(), ".F.");
        reopenedLayer.IsVentilated = true;
        AssertLayer(reopened.ToStepString(), ".T.");

        static void AssertLayer(string text, string expected)
        {
            var written = Assert.Single(StepReader.Read(new StringReader(text)).OfType("IFCMATERIALLAYER"));
            Assert.Equal("$", written.GetToken(0).ToString());
            Assert.Equal(expected, written.GetToken(2).ToString());
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4, IfcLengthUnit.Metre, IfcLengthUnit.Millimetre, 0.1, -0.012, 100, -12)]
    [InlineData(IfcSchema.Ifc2x3, IfcLengthUnit.Metre, IfcLengthUnit.Millimetre, 0.1, -0.012, 100, -12)]
    [InlineData(IfcSchema.Ifc4, IfcLengthUnit.Metre, IfcLengthUnit.Metre, 0.1, -0.012, 0.1, -0.012)]
    [InlineData(IfcSchema.Ifc4, IfcLengthUnit.Millimetre, IfcLengthUnit.Metre, 0.0001, -0.000012, 1e-7, -1.2e-8)]
    public void Merge_PreservesLayerDimensionsAndSharedSet(IfcSchema schema, IfcLengthUnit sourceUnit, IfcLengthUnit targetUnit,
        double thickness, double offset, double expectedThickness, double expectedOffset)
    {
        var source = IfcModel.Create("Source", schema);
        source.LengthUnit = sourceUnit;
        var set = new IfcMaterialLayerSet("WallLayers", [new(new IfcMaterial { Name = "Insulation" }, thickness)]);
        var storey = source.AddStorey("Level 1", 0);
        storey.AddWall("Wall A").MaterialLayerSet = new IfcMaterialLayerSetUsage(set, offset, ".AXIS2.", ".NEGATIVE.");
        storey.AddWall("Wall B").MaterialLayerSet = new IfcMaterialLayerSetUsage(set, -2 * offset);
        var opened = IfcModel.Open(new StringReader(source.ToStepString()));
        var target = IfcModel.Create("Target", schema);
        target.LengthUnit = targetUnit;
        var merged = IfcPatch.Merge([target, opened]);
        var reopened = IfcModel.Open(new StringReader(merged.ToStepString()));
        Assert.Equal(targetUnit, reopened.LengthUnit);
        foreach (var candidate in new[] { merged, reopened })
        {
            var walls = candidate.AllElements.ToDictionary(e => e.Name);
            var a = Assert.IsType<IfcMaterialLayerSetUsage>(walls["Wall A"].MaterialLayerSet);
            var b = Assert.IsType<IfcMaterialLayerSetUsage>(walls["Wall B"].MaterialLayerSet);
            Assert.Same(a.ForLayerSet, b.ForLayerSet);
            Assert.Equal(expectedThickness, Assert.Single(a.ForLayerSet.Layers).LayerThickness, 12);
            Assert.Equal(expectedOffset, a.OffsetFromReferenceLine, 12);
            Assert.Equal(-2 * expectedOffset, b.OffsetFromReferenceLine, 12);
            Assert.Equal((".AXIS2.", ".NEGATIVE."), (a.LayerSetDirection, a.DirectionSense));
        }
        var original = opened.AllElements.Single(e => e.Name == "Wall A").MaterialLayerSet!;
        Assert.Equal(offset, original.OffsetFromReferenceLine);
        Assert.Equal(thickness, Assert.Single(original.ForLayerSet.Layers).LayerThickness);
    }

    [Fact]
    public void MaterialLayerSet_CalculatesTotalThickness()
    {
        var matConcrete = new IfcMaterial { Name = "Reinforced Concrete" };
        var matInsulation = new IfcMaterial { Name = "Mineral Wool" };
        var matPlaster = new IfcMaterial { Name = "Gypsum Plaster" };

        var layerSet = new IfcMaterialLayerSet("External Insulated Wall");
        layerSet.AddLayer(matPlaster, 15);
        layerSet.AddLayer(matConcrete, 200);
        layerSet.AddLayer(matInsulation, 100);
        layerSet.AddLayer(matPlaster, 15);

        Assert.Equal(4, layerSet.Layers.Count);
        Assert.Equal(330, layerSet.TotalThickness);
    }

    [Fact]
    public void MaterialProfileSet_ManagesProfiles()
    {
        var profile = new IfcIShapeProfileDef(200, 300, 10, 15, name: "HEA 300");
        var steel = new IfcMaterial { Name = "Steel S355" };

        var profileSet = new IfcMaterialProfileSet("Structural Steel Frame");
        profileSet.AddProfile(profile, steel, "Main Girder");

        Assert.Single(profileSet.MaterialProfiles);
        Assert.Equal("Main Girder", profileSet.MaterialProfiles[0].Name);
        Assert.Equal(steel, profileSet.MaterialProfiles[0].Material);
    }

    [Fact]
    public void MaterialSystems_SaveAndLoad_RoundtripsSuccessfully()
    {
        var model = IfcModel.Create("Material System Model");
        var wall = model.AddExtrudedRectangle("CavityWall", 300, 1000, 3000);

        var mBrick = new IfcMaterial { Name = "Facing Brick" };
        var mAir = new IfcMaterial { Name = "Air Cavity" };
        var mBlock = new IfcMaterial { Name = "Concrete Block" };

        var layerSet = model.AddMaterialLayerSet("Cavity Wall Construction");
        layerSet.AddLayer(mBrick, 102.5);
        layerSet.AddLayer(mAir, 50, isVentilated: true);
        layerSet.AddLayer(mBlock, 100);

        model.AssignMaterialLayerSet(wall, layerSet, offset: 0.0);

        string stepStr = model.ToStepString();
        Assert.Contains("IFCMATERIALLAYER", stepStr);
        Assert.Contains("IFCMATERIALLAYERSET", stepStr);
        Assert.Contains("IFCMATERIALLAYERSETUSAGE", stepStr);
        Assert.Contains("IFCRELASSOCIATESMATERIAL", stepStr);

        using var reader = new StringReader(stepStr);
        var loaded = IfcModel.Open(reader);

        var loadedWall = loaded.AllElements.FirstOrDefault(e => e.Name == "CavityWall");
        Assert.NotNull(loadedWall);
        Assert.NotNull(loadedWall.MaterialLayerSet);
        Assert.Equal(3, loadedWall.MaterialLayerSet.ForLayerSet.Layers.Count);
        Assert.Equal(252.5, loadedWall.MaterialLayerSet.ForLayerSet.TotalThickness);
        Assert.True(loadedWall.MaterialLayerSet.ForLayerSet.Layers[1].IsVentilated);
    }

    [Fact]
    public void Validator_DetectsProfileAndLayerViolations()
    {
        var model = IfcModel.Create("Validation Test");

        // 1. Invalid I-Shape profile: flange thickness 100 on depth 150 (2*100 = 200 >= 150)
        var invalidI = new IfcIShapeProfileDef(overallWidth: 100, overallDepth: 150, webThickness: 10, flangeThickness: 100);
        var solid = new IfcExtrudedAreaSolid(invalidI, 1000);
        var beam = model.AddExtrudedRectangle("Beam", 10, 10, 10);
        beam.Solid = solid;

        // 2. Invalid layer thickness: <= 0
        var mat = new IfcMaterial { Name = "Concrete" };
        var layerSet = model.AddMaterialLayerSet("Invalid Layers");
        layerSet.AddLayer(mat, -5.0);

        var result = model.Validate();
        Assert.False(result.IsValid);
        Assert.Contains(result.Issues, i => i.RuleId == "IFC_PROFILE_SECTION");
        Assert.Contains(result.Issues, i => i.RuleId == "IFC_LAYER_THICKNESS");
    }
}
