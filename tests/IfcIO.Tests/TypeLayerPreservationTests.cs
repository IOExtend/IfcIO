using IfcIO.Core;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class TypeLayerPreservationTests
{
    [Fact]
    public void Save_RefusesAnIfc4MembraneInIfc2x3WithoutOverwritingTheDestination()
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
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "existing destination");
            Assert.Contains("Membrane set", Assert.Throws<InvalidDataException>(() => imported.Save(path)).Message);
            Assert.Equal("existing destination", File.ReadAllText(path));
            foreach (var set in imported.MaterialLayerSets) set.Layers[0].LayerThickness = 0.1;
            imported.Save(path);
            var written = IfcModel.Open(path);
            Assert.Equal(0.1, Assert.Single(written.TypeProducts).MaterialLayerSet!.Layers[0].LayerThickness);
        }
        finally { File.Delete(path); }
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
