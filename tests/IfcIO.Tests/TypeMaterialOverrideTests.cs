using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class TypeMaterialOverrideTests
{
    [Theory]
    [InlineData(-0.1, 80)]
    [InlineData(double.PositiveInfinity, 80)]
    [InlineData(double.NaN, 80)]
    [InlineData(0.1, -1)]
    [InlineData(0.1, 101)]
    public void Save_Ifc4RejectsInvalidEditedLayer(double thickness, int priority)
    {
        var model = IfcModel.Create("Layer constraints", IfcSchema.Ifc4);
        var layer = new IfcMaterialLayer(new IfcMaterial { Name = "Film" }, 0) { Priority = 80 };
        model.TypeProducts.Add(new IfcTypeProduct
        {
            IfcType = "IFCBEAMTYPE", Name = "Beam type", MaterialLayerSet = new("Membrane", [layer]),
        });
        var step = StepReader.Read(new StringReader(model.ToStepString()));
        var set = MaterialTarget(step, Assert.Single(step.OfType("IFCBEAMTYPE")).Id);
        var written = step.Find(Assert.Single(set.GetRefList(0)))!;
        Assert.Equal(0, written.GetReal(1));
        Assert.Equal("80", written.Arguments[6]);

        layer.LayerThickness = thickness;
        layer.Priority = priority;
        using var destination = new MemoryStream();
        destination.WriteByte(42);
        var failure = Assert.Throws<InvalidDataException>(() => model.Save(destination));
        Assert.Contains("Membrane", failure.Message);
        Assert.Equal(new byte[] { 42 }, destination.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_Ifc4RejectsAnInvalidMaterialProfileEvenWhenSharedWithTheSweep(bool shared)
    {
        var model = IfcModel.Create("Profile constraints", IfcSchema.Ifc4);
        var beam = model.AddExtrudedRectangle("Beam", 200, 100, 1500, ifcType: "IFCBEAM");
        var profile = shared ? Assert.IsType<IfcRectangleProfileDef>(beam.Solid!.Profile) : new IfcRectangleProfileDef(200, 100);
        beam.TypeProduct = new IfcTypeProduct
        {
            IfcType = "IFCBEAMTYPE", Name = "Beam type", MaterialProfileSet = new("Section", [new(profile, name: "Flange")]),
        };
        var step = StepReader.Read(new StringReader(model.ToStepString()));
        var set = MaterialTarget(step, Assert.Single(step.OfType("IFCBEAMTYPE")).Id);
        int definition = step.Find(Assert.Single(set.GetRefList(2)))!.GetRef(3)!.Value;
        Assert.Equal(200, step.Find(definition)!.GetReal(3));
        if (shared)
            Assert.Equal(definition, Assert.Single(step.OfType("IFCEXTRUDEDAREASOLID")).GetRef(0));

        profile.XDim = 0;
        using var destination = new MemoryStream();
        destination.WriteByte(42);
        var failure = Assert.Throws<InvalidDataException>(() => model.Save(destination));
        Assert.Contains("Flange", failure.Message);
        Assert.Equal(new byte[] { 42 }, destination.ToArray());
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Save_RejectsEmptyTypeMaterialSets(IfcSchema schema, bool profiles)
    {
        var model = IfcModel.Create("Empty sets", schema);
        var type = new IfcTypeProduct { Name = "Beam type", IfcType = "IFCBEAMTYPE" };
        if (profiles) type.MaterialProfileSet = new IfcMaterialProfileSet("Empty section");
        else type.MaterialLayerSet = new IfcMaterialLayerSet("Empty build-up");
        var beam = model.AddExtrudedRectangle("Beam", 200, 100, 1500, ifcType: "IFCBEAM");
        beam.TypeProduct = type;

        string name = profiles ? "Empty section" : "Empty build-up";
        Assert.Contains(name, Assert.Throws<InvalidDataException>(() => model.ToStepString()).Message);
        if (profiles) type.MaterialProfileSet!.AddProfile(new IfcRectangleProfileDef(200, 100));
        else type.MaterialLayerSet!.AddLayer(new IfcMaterial { Name = "Core" }, 100);
        var step = StepReader.Read(new StringReader(model.ToStepString()));
        var written = Assert.Single(step.OfType(profiles ? "IFCMATERIALPROFILESET" : "IFCMATERIALLAYERSET"));
        Assert.Single(written.GetRefList(profiles ? 2 : 0));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_RefusesAnEmptyIfc2x3ProfileSetBeforeCoalescingTypes(bool empty)
    {
        var model = IfcModel.Create("Repeated type", IfcSchema.Ifc2x3);
        string guid = IfcGuid.NewGuid();
        var first = new IfcTypeProduct { Name = "Beam type", IfcType = "IFCBEAMTYPE", GlobalId = guid };
        var set = new IfcMaterialProfileSet("Material-free section");
        if (!empty) set.AddProfile(new IfcRectangleProfileDef(200, 100));
        var second = new IfcTypeProduct { Name = first.Name, IfcType = first.IfcType, GlobalId = guid, MaterialProfileSet = set };
        model.AddExtrudedRectangle("First", 200, 100, 1500, ifcType: "IFCBEAM").TypeProduct = first;
        model.AddExtrudedRectangle("Second", 200, 100, 1500, ifcType: "IFCBEAM").TypeProduct = second;
        if (empty)
            Assert.Contains(set.Name, Assert.Throws<InvalidDataException>(() => model.ToStepString()).Message);
        else
            Assert.Single(StepReader.Read(new StringReader(model.ToStepString())).OfType("IFCBEAMTYPE"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_KeepsTheDirectMaterialOnTheExactFillingOccurrence(bool profiles)
    {
        var model = IfcModel.Create("Filling materials", IfcSchema.Ifc4);
        var host = model.AddExtrudedRectangle("Host", 1000, 200, 3000, ifcType: "IFCBUILDINGELEMENTPROXY");
        string occurrenceClass = profiles ? "IFCBEAM" : "IFCDOOR";
        var type = new IfcTypeProduct { Name = "Filling type", IfcType = occurrenceClass + "TYPE", Material = new() { Name = "Steel" } };
        var timber = new IfcMaterial { Name = "Timber" };
        var filling = new IfcElement
        {
            Id = 88, Name = "Filling", IfcType = occurrenceClass, TypeProduct = type,
            Solid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(190, 190), 980),
        };
        if (profiles)
            filling.MaterialProfileSet = new(new IfcMaterialProfileSet("Timber section", [new(filling.Solid.Profile, timber)]));
        else
            filling.MaterialLayerSet = new(new IfcMaterialLayerSet("Timber build-up", [new(timber, 100)])) { IsInventoryOnly = true };
        model.AddOpening(host, "Opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(200, 200), 1000), filling: filling);
        Assert.DoesNotContain(filling, model.AllElements);
        for (int save = 0; save < 2; save++)
        {
            string text = model.ToStepString();
            var step = StepReader.Read(new StringReader(text));
            int fillingId = Assert.Single(step.OfType(occurrenceClass)).Id;
            Assert.Equal(fillingId, Assert.Single(step.OfType("IFCRELFILLSELEMENT")).GetRef(5));
            var target = MaterialTarget(step, fillingId);
            Assert.Equal(profiles ? "IFCMATERIALPROFILESETUSAGE" : "IFCMATERIALLAYERSET", target.Type);
            var set = profiles ? step.Find(target.GetRef(0))! : target;
            var member = step.Find(Assert.Single(set.GetRefList(profiles ? 2 : 0)))!;
            Assert.Equal("Timber", step.Find(member.GetRef(profiles ? 2 : 0))!.GetString(0));
            Assert.Equal("Steel", MaterialTarget(step, Assert.Single(step.OfType(type.IfcType)).Id).GetString(0));
            model = IfcModel.Open(new StringReader(text));
        }
    }

    private static StepEntity MaterialTarget(StepFile step, int target) =>
        step.Find(Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(target)).GetRef(5))!;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_Ifc2x3RefusesToReplaceAMaterialFreeOverrideWithAnInheritedMaterial(bool fromList)
    {
        var model = IfcModel.Create("Type overrides", IfcSchema.Ifc4);
        var steel = new IfcMaterial { Name = "Steel" };
        var type = new IfcTypeProduct { Name = "Steel beam type", IfcType = "IFCBEAMTYPE" };
        if (fromList) type.RetainedMaterialList = [steel, new IfcMaterial { Name = "Wood" }];
        else type.Material = steel;
        var beam = model.AddExtrudedRectangle("Unassigned beam", 200, 100, 1500, ifcType: "IFCBEAM");
        beam.TypeProduct = type;
        var set = new IfcMaterialProfileSet("Material-free section", [new(beam.Solid!.Profile)]);
        beam.MaterialProfileSet = new(set);

        model = IfcModel.Open(new StringReader(model.ToStepString()));
        model.Schema = IfcSchema.Ifc2x3;
        using var destination = new MemoryStream();
        destination.WriteByte(42);
        var failure = Assert.Throws<InvalidDataException>(() => model.Save(destination));
        Assert.Contains("Unassigned beam", failure.Message);
        Assert.Contains("Steel", failure.Message);
        Assert.Equal(new byte[] { 42 }, destination.ToArray());

        // With no assigned type material, there is no false inheritance to guard against.
        var reopenedType = Assert.Single(model.TypeProducts);
        reopenedType.Material = null;
        reopenedType.RetainedMaterialList = null;
        var saved = StepReader.Read(new StringReader(model.ToStepString()));
        Assert.Empty(saved.OfType("IFCRELASSOCIATESMATERIAL"));
        Assert.Contains(model.SaveWarnings, w => w.Contains("Material-free section"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_Ifc2x3DoesNotDropAMaterialFreeLayerOverrideOfSteel(bool membrane)
    {
        var model = IfcModel.Create("Layer overrides", IfcSchema.Ifc4);
        var type = new IfcTypeProduct { IfcType = "IFCBEAMTYPE", Name = "Beam type", Material = new() { Name = "Steel" } };
        var beam = model.AddExtrudedRectangle("Beam", 200, 100, 1500, ifcType: "IFCBEAM");
        beam.TypeProduct = type;
        beam.MaterialLayerSet = new(new IfcMaterialLayerSet("Air build-up",
            [new(new IfcMaterial { Name = "Unassigned" }, membrane ? 0 : 10) { MaterialOmitted = true }])) { IsInventoryOnly = true };
        model = IfcModel.Open(new StringReader(model.ToStepString()));
        model.Schema = IfcSchema.Ifc2x3;

        if (membrane)
        {
            using var destination = new MemoryStream();
            destination.WriteByte(42);
            var failure = Assert.Throws<InvalidDataException>(() => model.Save(destination));
            Assert.Contains("Air build-up", failure.Message);
            Assert.Contains("Steel", failure.Message);
            Assert.Equal(new byte[] { 42 }, destination.ToArray());

            Assert.Single(model.TypeProducts).Material = null;
            var step = StepReader.Read(new StringReader(model.ToStepString()));
            Assert.Empty(step.OfType("IFCRELASSOCIATESMATERIAL"));
            Assert.Contains(model.SaveWarnings, w => w.Contains("Air build-up") && w.Contains("no material"));
        }
        else
        {
            var step = StepReader.Read(new StringReader(model.ToStepString()));
            var set = MaterialTarget(step, Assert.Single(step.OfType("IFCBEAM")).Id);
            Assert.Equal("IFCMATERIALLAYERSET", set.Type);
            Assert.Equal("$", step.Find(Assert.Single(set.GetRefList(0)))!.Arguments[0]);
            Assert.Equal("Steel", MaterialTarget(step, Assert.Single(step.OfType("IFCBEAMTYPE")).Id).GetString(0));
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void Save_Ifc2x3ChecksOnlyTheMaterialsThatSurviveOnTheType(bool airLayer, bool filmLayer)
    {
        var model = IfcModel.Create("Inherited layer materials", IfcSchema.Ifc4);
        var typeLayers = new IfcMaterialLayerSet("Type build-up");
        if (airLayer) typeLayers.Layers.Add(new(new IfcMaterial { Name = "Unassigned" }, 10) { MaterialOmitted = true });
        if (filmLayer) typeLayers.AddLayer(new IfcMaterial { Name = "Film" }, 0);
        var beam = model.AddExtrudedRectangle("Beam", 200, 100, 1500, ifcType: "IFCBEAM");
        beam.TypeProduct = new IfcTypeProduct { IfcType = "IFCBEAMTYPE", Name = "Beam type", MaterialLayerSet = typeLayers };
        beam.MaterialProfileSet = new(new IfcMaterialProfileSet("Material-free section", [new(beam.Solid!.Profile)]));
        model = IfcModel.Open(new StringReader(model.ToStepString()));
        model.Schema = IfcSchema.Ifc2x3;

        if (airLayer)
        {
            var step = StepReader.Read(new StringReader(model.ToStepString()));
            var set = MaterialTarget(step, Assert.Single(step.OfType("IFCBEAMTYPE")).Id);
            Assert.Equal("IFCMATERIALLAYERSET", set.Type);
            Assert.Equal("$", step.Find(Assert.Single(set.GetRefList(0)))!.Arguments[0]);
            int beamId = Assert.Single(step.OfType("IFCBEAM")).Id;
            Assert.DoesNotContain(step.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(beamId));
        }
        else
        {
            Assert.Contains("Film", Assert.Throws<InvalidDataException>(() => model.ToStepString()).Message);
            Assert.Single(model.AllElements).MaterialProfileSet = null;
            var step = StepReader.Read(new StringReader(model.ToStepString()));
            var fallback = MaterialTarget(step, Assert.Single(step.OfType("IFCBEAMTYPE")).Id);
            Assert.Equal("IFCMATERIAL", fallback.Type);
            Assert.Equal("Film", fallback.GetString(0));
            Assert.Contains(model.SaveWarnings, w => w.Contains("Type build-up") && w.Contains("materials are written without the set"));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Open_DecodesTypeLayerAndSetLabelsAroundPrintSeparators(bool decorate)
    {
        var model = IfcModel.Create("Layer labels", IfcSchema.Ifc4);
        var layer = new IfcMaterialLayer(new IfcMaterial { Name = "Core" }, 100, name: "Core layer")
            { Description = "Layer's description", Category = "Core category" };
        var set = new IfcMaterialLayerSet("Wall set", [layer]) { Description = "Set's description" };
        model.TypeProducts.Add(new IfcTypeProduct { Name = "Wall type", IfcType = "IFCWALLTYPE", MaterialLayerSet = set });
        string input = model.ToStepString();
        if (decorate)
            foreach (string token in new[] { "'Core layer'", "'Layer''s description'", "'Core category'", "'Wall set'", "'Set''s description'" })
                input = input.Replace(token, $"\\N\\{token}\\F\\", StringComparison.Ordinal);
        for (int save = 0; save < 2; save++)
        {
            var read = IfcModel.Open(new StringReader(input));
            var writtenSet = Assert.Single(read.TypeProducts).MaterialLayerSet!;
            Assert.Equal(("Wall set", "Set's description"), (writtenSet.LayerSetName, writtenSet.Description));
            var writtenLayer = Assert.Single(writtenSet.Layers);
            Assert.Equal(("Core layer", "Layer's description", "Core category"),
                (writtenLayer.Name, writtenLayer.Description, writtenLayer.Category));
            input = read.ToStepString();
        }
    }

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
