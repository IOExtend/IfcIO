using IfcIO.Core;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class TypeMaterialOverrideTests
{
    [Fact]
    public void Save_DiagnosesUnsupportedOccurrenceOverrideWithoutWarningOnInheritedOrDirectMaterial()
    {
        var model = IfcModel.Create("Material overrides", IfcSchema.Ifc4);
        var type = new IfcTypeProduct { Name = "Steel beam", IfcType = "IFCBEAMTYPE", Material = new() { Name = "Steel" } };
        foreach (string name in new[] { "Inherited", "Direct", "Constituents" })
        {
            var beam = model.AddExtrudedRectangle(name, 200, 100, 1500, ifcType: "IFCBEAM");
            beam.TypeProduct = type;
            if (name != "Inherited") beam.Material = new IfcMaterial { Name = "Timber" };
        }
        string source = model.ToStepString();
        var step = StepReader.Read(new StringReader(source));
        int beamId = step.OfType("IFCBEAM").Single(e => e.GetString(2) == "Constituents").Id;
        var relation = Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(beamId));
        int constituent = step.Entities.Keys.Max() + 1;
        int end = source.LastIndexOf("ENDSEC;", StringComparison.Ordinal);
        source = source.Insert(end, $"#{constituent}=IFCMATERIALCONSTITUENT('Core',$,#{relation.GetRef(5)},$,$);\n" +
            $"#{constituent + 1}=IFCMATERIALCONSTITUENTSET($,$,(#{constituent}));\n");
        string originalRelation = $"#{relation.Id}=IFCRELASSOCIATESMATERIAL({string.Join(",", relation.Arguments)});";
        source = source.Replace(originalRelation, $"#{relation.Id}=IFCRELASSOCIATESMATERIAL(" +
            $"{string.Join(",", relation.Arguments.Take(5))},#{constituent + 1});", StringComparison.Ordinal);
        var imported = IfcModel.Open(new StringReader(source));

        foreach (var candidate in new[] { imported, IfcPatch.Merge([imported]) })
        {
            var written = StepReader.Read(new StringReader(candidate.ToStepString()));
            Assert.Contains(candidate.SaveWarnings, w => w.Contains("'Constituents'") && w.Contains("IFCMATERIALCONSTITUENTSET"));
            Assert.DoesNotContain(candidate.SaveWarnings, w => w.Contains("'Direct'") || w.Contains("'Inherited'"));
            Assert.Empty(candidate.TypeProductWriteWarnings);
            foreach (string name in new[] { "Inherited", "Direct", "Constituents" })
            {
                int id = written.OfType("IFCBEAM").Single(e => e.GetString(2) == name).Id;
                var assignments = written.OfType("IFCRELASSOCIATESMATERIAL").Where(r => r.GetRefList(4).Contains(id));
                if (name == "Direct")
                    Assert.Equal("Timber", written.Find(Assert.Single(assignments).GetRef(5))!.GetString(0));
                else
                    Assert.Empty(assignments);
            }
        }
    }
}
