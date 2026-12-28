using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class TypeLayerPreservationTests
{
    [Fact]
    public void Save_OmitsAnIfc4MembraneInIfc2x3()
    {
        var source = IfcModel.Create("Typed membrane", IfcSchema.Ifc4);
        var layer = new IfcMaterialLayer(new IfcMaterial { Name = "Membrane" }, 0);
        source.TypeProducts.Add(new IfcTypeProduct { Name = "Wall type", IfcType = "IFCWALLTYPE",
            MaterialLayerSet = new IfcMaterialLayerSet("Membrane set", [layer, new(new IfcMaterial { Name = "Brick" }, 200)]) });
        // Keep a typed occurrence so legacy export writes the type, rather than omitting an unassignable catalogue entry.
        source.AddExtrudedRectangle("Wall", 1000, 200, 3000, ifcType: "IFCWALL").TypeProduct = source.TypeProducts[0];
        var imported = IfcModel.Open(new StringReader(source.ToStepString()));
        Assert.Equal(0, Assert.Single(imported.TypeProducts).MaterialLayerSet!.Layers[0].LayerThickness);
        imported.Schema = IfcSchema.Ifc2x3;
        string saved = imported.ToStepString();
        Assert.Contains(imported.SaveWarnings, warning => warning.Contains("Membrane set", StringComparison.Ordinal) && warning.Contains("1 zero-thickness", StringComparison.Ordinal));
        var kept = Assert.Single(Assert.Single(IfcModel.Open(new StringReader(saved)).TypeProducts).MaterialLayerSet!.Layers);
        Assert.Equal(("Brick", 200), (kept.Material.Name, kept.LayerThickness));
    }

    [Fact]
    public void Save_RefusesANegativeLayerThicknessInIfc2x3WithoutOverwritingTheDestination()
    {
        var model = IfcModel.Create("Negative layer", IfcSchema.Ifc2x3);
        model.AddMaterialLayerSet("Bad set", [new(new IfcMaterial { Name = "Brick" }, -1)]);
        using var destination = new StringWriter();
        destination.Write("existing destination");
        Assert.Contains("Bad set", Assert.Throws<InvalidDataException>(() => model.Save(destination)).Message, StringComparison.Ordinal);
        Assert.Equal("existing destination", destination.ToString());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Save_AssociatesTheMaterialsOfASetOfMembranesInIfc2x3(int count)
    {
        var source = IfcModel.Create("Membranes", IfcSchema.Ifc4);
        var set = new IfcMaterialLayerSet("Membrane set",
            Enumerable.Range(1, count).Select(i => new IfcMaterialLayer(new IfcMaterial { Name = $"Membrane {i}" }, 0)));
        var type = new IfcTypeProduct { Name = "Wall type", IfcType = "IFCWALLTYPE", MaterialLayerSet = set };
        source.TypeProducts.Add(type);
        var wall = source.AddExtrudedRectangle("Wall", 1000, 200, 3000, ifcType: "IFCWALL");
        wall.TypeProduct = type;
        source.AssignMaterialLayerSet(wall, set);
        var imported = IfcModel.Open(new StringReader(source.ToStepString()));
        imported.Schema = IfcSchema.Ifc2x3;

        using var reader = new StringReader(imported.ToStepString());
        var file = StepReader.Read(reader);
        Assert.Empty(file.OfType("IFCMATERIALLAYER"));
        Assert.Empty(file.OfType("IFCMATERIALLAYERSETUSAGE"));
        Assert.Equal(count, file.OfType("IFCMATERIAL").Count());
        var relations = file.OfType("IFCRELASSOCIATESMATERIAL").ToArray();
        Assert.Equal(2, relations.Length);
        Assert.All(relations, relation => Assert.Equal(count == 1 ? "IFCMATERIAL" : "IFCMATERIALLIST", file.Find(relation.GetRef(5))!.Type));
        Assert.Contains(imported.SaveWarnings, warning => warning.Contains("Membrane set", StringComparison.Ordinal));
    }

    [Fact]
    public void Save_WarnsAboutAProfileSetWithoutMaterialInIfc2x3()
    {
        var model = IfcModel.Create("Profile set", IfcSchema.Ifc2x3);
        var beam = model.AddExtrudedRectangle("Beam", 100, 200, 3000, ifcType: "IFCBEAM");
        beam.MaterialProfileSet = new IfcMaterialProfileSetUsage(
            new IfcMaterialProfileSet("Bare profiles", [new IfcMaterialProfile(new IfcRectangleProfileDef(100, 200))]));
        Assert.DoesNotContain("IFCRELASSOCIATESMATERIAL", model.ToStepString(), StringComparison.Ordinal);
        Assert.Contains(model.SaveWarnings, warning => warning.Contains("Bare profiles", StringComparison.Ordinal));
    }

    [Fact]
    public void OpenSaveAndMerge_KeepLayerCategoryAndPriorityAndABareSet()
    {
        var source = IfcModel.Create("Layers", IfcSchema.Ifc4);
        source.LengthUnit = IfcLengthUnit.Metre;
        var set = new IfcMaterialLayerSet("Set",
            [new(new IfcMaterial { Name = "Brick" }, 0.2) { Category = "LoadBearing", Priority = 90 }]);
        source.MaterialLayerSets.Add(set);
        source.AddExtrudedRectangle("Wall", 1, 0.2, 3, ifcType: "IFCWALL").MaterialLayerSet =
            new IfcMaterialLayerSetUsage(set) { IsInventoryOnly = true };
        var millimetres = IfcModel.Create("Base", IfcSchema.Ifc4);
        var imported = IfcModel.Open(new StringReader(source.ToStepString()));

        string merged = IfcPatch.Merge([millimetres, imported]).ToStepString();
        Assert.DoesNotContain("IFCMATERIALLAYERSETUSAGE", merged, StringComparison.Ordinal);
        foreach (string step in new[] { imported.ToStepString(), merged })
        {
            var usage = Assert.Single(IfcModel.Open(new StringReader(step)).AllElements).MaterialLayerSet!;
            var layer = Assert.Single(usage.ForLayerSet.Layers);
            Assert.Equal(("LoadBearing", 90), (layer.Category, layer.Priority));
        }
    }

    [Theory]
    [InlineData(".U.", true)]
    [InlineData("$", true)]
    [InlineData(".F.", false)]
    public void Merge_RetainsLogicalVentilationUntilTheLayerIsEdited(string logical, bool differsFromFalse)
    {
        var source = IfcModel.Create("Ventilation", IfcSchema.Ifc4);
        source.LengthUnit = IfcLengthUnit.Metre;
        var layer = new IfcMaterialLayer(new IfcMaterial { Name = "Air" }, 0.1) { MaterialOmitted = true };
        var type = new IfcTypeProduct { Name = "Wall type", IfcType = "IFCWALLTYPE", GlobalId = IfcGuid.NewGuid(),
            MaterialLayerSet = new IfcMaterialLayerSet("Cavity", [layer]) };
        source.TypeProducts.Add(type);
        string input = source.ToStepString();
        var first = IfcModel.Open(new StringReader(input));
        var second = IfcModel.Open(new StringReader(input.Replace("IFCMATERIALLAYER($,0.1,.F.,", $"IFCMATERIALLAYER($,0.1,\\N\\{logical}\\F\\,", StringComparison.Ordinal)));
        var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);

        void Check(bool distinct)
        {
            string saved = IfcPatch.Merge([target, first, second]).ToStepString();
            foreach (string output in new[] { saved, IfcModel.Open(new StringReader(saved)).ToStepString() })
            {
                var step = StepReader.Read(new StringReader(output));
                var types = step.OfType("IFCWALLTYPE").ToArray();
                Assert.Equal(distinct ? 2 : 1, types.Length);
                string? LayerLogical(StepEntity item)
                {
                    var association = Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(item.Id));
                    var writtenLayer = step.Find(Assert.Single(step.Find(association.GetRef(5))!.GetRefList(0)))!;
                    Assert.Null(writtenLayer.GetRef(0));
                    Assert.Equal(100, writtenLayer.GetReal(1));
                    return writtenLayer.GetRaw(2);
                }
                Assert.Equal(".F.", LayerLogical(types[0]));
                if (distinct) Assert.Equal(logical == "$" ? null : logical, LayerLogical(types[1]));
            }
        }
        Check(differsFromFalse);
        Assert.Single(second.TypeProducts).MaterialLayerSet!.Layers[0].IsVentilated = false;
        Check(false);
    }
}
