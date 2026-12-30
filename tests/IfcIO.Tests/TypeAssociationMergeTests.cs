using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class TypeAssociationMergeTests
{
    [Theory]
    [InlineData(IfcLengthUnit.Metre, 1)]
    [InlineData(IfcLengthUnit.Millimetre, 1000)]
    public void Merge_ConvertsMaterialProfileDimensionsAndPositionWithTheBody(IfcLengthUnit targetUnit, double factor)
    {
        var source = IfcModel.Create("Metre profiles", IfcSchema.Ifc4);
        source.LengthUnit = IfcLengthUnit.Metre;
        var profile = new IfcRectangleProfileDef(0.2, 0.1, new IfcVector3(0.025, -0.015, 0));
        var set = new IfcMaterialProfileSet("Section", [new(profile, new IfcMaterial { Name = "Steel" })]);
        var type = new IfcTypeProduct { Name = "Beam type", IfcType = "IFCBEAMTYPE", MaterialProfileSet = set };
        source.TypeProducts.Add(type);
        var beam = source.AddExtrudedRectangle("Beam", 0.2, 0.1, 1.5, ifcType: "IFCBEAM");
        beam.TypeProduct = type;
        beam.MaterialProfileSet = new IfcMaterialProfileSetUsage(set, 8);
        var imported = IfcModel.Open(new StringReader(source.ToStepString()));
        var baseline = IfcModel.Create("Target", IfcSchema.Ifc4);
        baseline.LengthUnit = targetUnit;
        var merged = IfcPatch.Merge([baseline, imported]);
        string saved = merged.ToStepString();
        foreach (string output in new[] { saved, IfcModel.Open(new StringReader(saved)).ToStepString() })
        {
            var step = StepReader.Read(new StringReader(output));
            var beamType = Assert.Single(step.OfType("IFCBEAMTYPE"));
            int? setId = Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(beamType.Id)).GetRef(5);
            var writtenSet = step.Find(setId)!;
            var materialProfile = step.Find(Assert.Single(writtenSet.GetRefList(2)))!;
            var section = step.Find(materialProfile.GetRef(3))!;
            Assert.Equal(0.2 * factor, section.GetReal(3)!.Value, 10);
            Assert.Equal(0.1 * factor, section.GetReal(4)!.Value, 10);
            var point = step.Find(step.Find(section.GetRef(2))!.GetRef(0))!;
            Assert.Equal($"({StepWriter.RealRoundTrip(0.025 * factor)},{StepWriter.RealRoundTrip(-0.015 * factor)})", point.GetRaw(0));

            var writtenBeam = Assert.Single(step.OfType("IFCBEAM"));
            var usage = step.Find(Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(writtenBeam.Id)).GetRef(5))!;
            Assert.Equal(setId, usage.GetRef(0));
            Assert.Equal(8, usage.GetInt(1));
            var reopened = IfcModel.Open(new StringReader(output));
            Assert.Equal(targetUnit, reopened.LengthUnit);
            var box = Assert.Single(reopened.AllElements).GetEffectiveMesh()!.BoundingBox;
            Assert.Equal(0.2 * factor, box.Max.X - box.Min.X, 10);
        }
        var original = Assert.IsType<IfcRectangleProfileDef>(Assert.Single(Assert.Single(imported.TypeProducts)
            .MaterialProfileSet!.MaterialProfiles).Profile);
        Assert.Equal(0.2, original.XDim);
        Assert.Equal(profile.Position, original.Position);
    }

    [Fact]
    public void Merge_RefusesMaterialProfileConversionThatOverflowsAnOffset()
    {
        var source = IfcModel.Create("Large profile offset", IfcSchema.Ifc4);
        source.LengthUnit = IfcLengthUnit.Metre;
        var set = new IfcMaterialProfileSet("Distant section", [new(new IfcRectangleProfileDef(1, 1, new(double.MaxValue, 0, 0)))]);
        source.TypeProducts.Add(new IfcTypeProduct { Name = "Beam type", IfcType = "IFCBEAMTYPE", MaterialProfileSet = set });
        var target = IfcModel.Create("Target", IfcSchema.Ifc4);
        Assert.Contains("Distant section", Assert.Throws<InvalidDataException>(() => IfcPatch.Merge([target, source])).Message);
    }

    [Fact]
    public void Save_CoalescedTypesShareTheirUsageSetButNotIndependentOverrides()
    {
        var model = IfcModel.Create("Profiles", IfcSchema.Ifc4);
        var set = new IfcMaterialProfileSet("Section", [new(new IfcRectangleProfileDef(200, 100), new IfcMaterial { Name = "Steel" })]);
        var type = new IfcTypeProduct { Name = "Beam type", IfcType = "IFCBEAMTYPE", GlobalId = IfcGuid.NewGuid(), MaterialProfileSet = set };
        var original = model.AddExtrudedRectangle("First", 200, 100, 1000, ifcType: "IFCBEAM");
        original.TypeProduct = type;
        original.MaterialProfileSet = new IfcMaterialProfileSetUsage(set, 1);
        string input = model.ToStepString();
        model = IfcModel.Open(new StringReader(input));
        var first = Assert.Single(model.AllElements);
        var fromOtherFile = Assert.Single(IfcModel.Open(new StringReader(input)).AllElements);
        var second = model.AddExtrudedRectangle("Second", 200, 100, 1000, ifcType: "IFCBEAM");
        second.TypeProduct = fromOtherFile.TypeProduct;
        second.MaterialProfileSet = fromOtherFile.MaterialProfileSet;
        Assert.NotSame(first.MaterialProfileSet!.ForProfileSet, second.MaterialProfileSet!.ForProfileSet);

        var independent = Assert.Single(IfcModel.Open(new StringReader(input)).AllElements);
        var third = model.AddExtrudedRectangle("Override", 200, 100, 1000, ifcType: "IFCBEAM");
        third.TypeProduct = fromOtherFile.TypeProduct;
        third.MaterialProfileSet = independent.MaterialProfileSet;

        string saved = model.ToStepString();
        foreach (string output in new[] { saved, IfcModel.Open(new StringReader(saved)).ToStepString() })
        {
            var step = StepReader.Read(new StringReader(output));
            StepEntity Target(int id) => step.Find(Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"),
                r => r.GetRefList(4).Contains(id)).GetRef(5))!;
            var writtenType = Assert.Single(step.OfType("IFCBEAMTYPE"));
            Assert.Equal(writtenType.Id, Assert.Single(step.OfType("IFCRELDEFINESBYTYPE")).GetRef(5));
            int writtenSet = Target(writtenType.Id).Id;
            Assert.Equal(3, step.OfType("IFCBEAM").Count());
            foreach (var beam in step.OfType("IFCBEAM"))
            {
                var usage = Target(beam.Id);
                Assert.Equal("IFCMATERIALPROFILESETUSAGE", usage.Type);
                Assert.Equal(1, usage.GetInt(1));
                if (beam.GetString(2) == "Override") Assert.NotEqual(writtenSet, usage.GetRef(0));
                else Assert.Equal(writtenSet, usage.GetRef(0));
            }
        }
    }

    [Fact]
    public void Merge_WritesEditedMaterialInsteadOfRetainedListAndCoalescesWithSingleMaterial()
    {
        var source = IfcModel.Create("Materials", IfcSchema.Ifc2x3);
        var type = new IfcTypeProduct { Name = "Beam type", IfcType = "IFCBEAMTYPE", GlobalId = IfcGuid.NewGuid() };
        var beam = source.AddExtrudedRectangle("Beam", 200, 190, 6000, ifcType: "IFCBEAM");
        beam.TypeProduct = type;
        var section = new IfcMaterialProfileSet("Section",
            [new(new IfcRectangleProfileDef(200, 190), new IfcMaterial { Name = "Steel" }),
             new(new IfcRectangleProfileDef(100, 90), new IfcMaterial { Name = "Wood" })]);
        type.MaterialProfileSet = section;
        beam.MaterialProfileSet = new IfcMaterialProfileSetUsage(section);
        var edited = IfcModel.Open(new StringReader(source.ToStepString()));

        var aluminium = new IfcMaterial { Name = "Aluminium" };
        Assert.Single(edited.TypeProducts).Material = aluminium;
        Assert.Single(edited.AllElements).Material = aluminium;
        type.MaterialProfileSet = null;
        beam.MaterialProfileSet = null;
        type.Material = aluminium;
        beam.Material = aluminium;
        var single = IfcModel.Open(new StringReader(source.ToStepString()));

        var merged = IfcPatch.Merge([edited, single]);
        foreach (var model in new[] { edited, merged, IfcModel.Open(new StringReader(merged.ToStepString())) })
        {
            var step = StepReader.Read(new StringReader(model.ToStepString()));
            var writtenType = Assert.Single(step.OfType("IFCBEAMTYPE"));
            Assert.Empty(step.OfType("IFCMATERIALLIST"));
            foreach (var entity in step.OfType("IFCBEAM").Append(writtenType))
            {
                var relation = Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(entity.Id));
                var material = step.Find(relation.GetRef(5))!;
                Assert.Equal("IFCMATERIAL", material.Type);
                Assert.Equal("Aluminium", material.GetString(0));
            }
        }
    }

    [Theory]
    [InlineData("none", false)]
    [InlineData("classification", false)]
    [InlineData("classification source", true)]
    [InlineData("classification parent", true)]
    [InlineData("material", false)]
    [InlineData("material name", true)]
    [InlineData("material appearance", true)]
    [InlineData("layers", false)]
    [InlineData("layer thickness", true)]
    [InlineData("profiles", false)]
    [InlineData("profile placement", true)]
    [InlineData("list", false)]
    [InlineData("list order", true)]
    public void Merge_UsesWrittenTypeAssociationValues(string association, bool different)
    {
        var schema = association.StartsWith("list", StringComparison.Ordinal) ? IfcSchema.Ifc2x3 : IfcSchema.Ifc4;
        bool beam = association is "profiles" or "profile placement" or "list" or "list order";
        var model = IfcModel.Create("Type association", schema);
        string entity = beam ? "IFCBEAM" : "IFCWALL";
        var material = new IfcMaterial { Name = "Concrete" };
        var type = new IfcTypeProduct { Name = "Section", IfcType = entity + "TYPE", GlobalId = IfcGuid.NewGuid() };
        var occurrence = model.AddExtrudedRectangle("Member", 1000, 200, 3000, ifcType: entity);
        occurrence.TypeProduct = type;
        model.TypeProducts.Add(type);
        if (association.StartsWith("classification", StringComparison.Ordinal))
        {
            var system = new IfcClassification { Name = "System", Source = "Publisher", Edition = "2026" };
            system.ReferenceTokens.AddRange(["A,", "'B"]);
            type.Classifications.Add(new IfcClassificationReference { Identification = "Child",
                ParentReference = new IfcClassificationReference { Identification = "Parent", Classification = system } });
            type.Classifications.Add(new IfcClassificationReference { Identification = "Independent" });
        }
        else if (association.StartsWith("material", StringComparison.Ordinal)) type.Material = material;
        else if (association is "layers" or "layer thickness")
        {
            type.MaterialLayerSet = new IfcMaterialLayerSet("Layers", [new IfcMaterialLayer(material, 200)]);
            occurrence.MaterialLayerSet = new IfcMaterialLayerSetUsage(type.MaterialLayerSet);
        }
        else if (beam)
        {
            type.MaterialProfileSet = new IfcMaterialProfileSet("Profiles",
                [new IfcMaterialProfile(new IfcRectangleProfileDef(200, 100), material)]);
            if (schema == IfcSchema.Ifc2x3)
                type.MaterialProfileSet.AddProfile(new IfcRectangleProfileDef(100, 50), new IfcMaterial { Name = "Steel" });
        }

        string input = model.ToStepString();
        var first = IfcModel.Open(new StringReader(input));
        var second = IfcModel.Open(new StringReader(input));
        var changedType = Assert.Single(second.TypeProducts);
        var child = changedType.Classifications.SingleOrDefault(x => x.Identification == "Child");
        switch (association)
        {
            case "classification": changedType.Classifications.Reverse(); break;
            case "classification source": child!.Classification!.Source = "Another publisher"; break;
            case "classification parent": child!.ParentReference!.Identification = "Other parent"; break;
            case "material name": changedType.Material!.Name = "Steel"; break;
            case "material appearance": changedType.Material!.R = 0.4; break;
            case "layer thickness": changedType.MaterialLayerSet!.Layers[0].LayerThickness = 201; break;
            case "profile placement": Assert.IsType<IfcRectangleProfileDef>(changedType.MaterialProfileSet!.MaterialProfiles[0].Profile)
                .Position = new IfcVector3(10, 0, 0); break;
            case "list order": changedType.RetainedMaterialList = changedType.RetainedMaterialList!.Reverse().ToArray(); break;
        }
        Assert.Single(second.AllElements).Name = "Second member";

        var merged = IfcPatch.Merge([first, second]);
        string saved = merged.ToStepString();
        var step = StepReader.Read(new StringReader(saved));
        var types = step.OfType(entity + "TYPE").ToArray();
        Assert.Equal(different ? 2 : 1, types.Length);
        Assert.Equal(types.Length, types.Select(t => t.GetString(0)).Distinct().Count());
        Assert.Equal(type.GlobalId, types[0].GetString(0));
        var assignment = step.OfType("IFCRELDEFINESBYTYPE").ToArray();
        Assert.Equal(types.Length, assignment.Length);
        Assert.Equal(step.OfType(entity).Select(e => e.Id).Order(), assignment.SelectMany(r => r.GetRefList(4)).Order());
        if (association == "classification")
            Assert.Equal(2, step.OfType("IFCRELASSOCIATESCLASSIFICATION").Count(r => r.GetRefList(4).Contains(types[0].Id)));
        if (association is "layers" or "layer thickness")
        {
            StepEntity Target(int id) => step.Find(Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"),
                r => r.GetRefList(4).Contains(id)).GetRef(5))!;
            foreach (var relation in assignment)
            {
                int set = Target(relation.GetRef(5)!.Value).Id;
                Assert.All(relation.GetRefList(4), id => Assert.Equal(set, Target(id).GetRef(0)));
            }
        }
    }
}
