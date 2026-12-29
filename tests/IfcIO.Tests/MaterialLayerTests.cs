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
    public void ScaleModel_ConvertsSharedLayerLengthsWithTheBody()
    {
        var source = IfcModel.Create("Layer lengths", IfcSchema.Ifc4);
        source.LengthUnit = IfcLengthUnit.Metre;
        var layers = new IfcMaterialLayerSet("Wall layers", [new(new IfcMaterial { Name = "Concrete" }, 0.2)
            { EdgeOffsets = (".AXIS3.", -0.05, 0.1) }]);
        source.AddExtrudedRectangle("Wall A", 2, 0.2, 3, ifcType: "IFCWALL").MaterialLayerSet =
            new(layers, -0.125) { ReferenceExtent = 3 };
        source.AddStorey("Level", 0).AddWall("Wall B").MaterialLayerSet = new(layers, 0.25) { ReferenceExtent = 2 };
        var model = IfcModel.Open(new StringReader(source.ToStepString()));
        var sibling = IfcPatch.Extract(model, _ => true);
        IfcPatch.ScaleModel(model, 1000);
        model.LengthUnit = IfcLengthUnit.Millimetre;
        Assert.Equal(0.2, Assert.Single(sibling.AllElements.First().MaterialLayerSet!.ForLayerSet.Layers).LayerThickness);

        for (int pass = 0; pass < 2; pass++)
        {
            string saved = model.ToStepString();
            Assert.Empty(model.SaveWarnings);
            var step = StepReader.Read(new StringReader(saved));
            var project = Assert.Single(step.OfType("IFCPROJECT"));
            var units = step.Find(project.GetRef(8))!;
            var length = Assert.Single(units.GetRefList(0).Select(id => step.Find(id)!), u => u.GetRaw(1) == ".LENGTHUNIT.");
            Assert.Equal(".MILLI.", length.GetRaw(2));
            var writtenSet = Assert.Single(step.OfType("IFCMATERIALLAYERSET"));
            var layer = step.Find(Assert.Single(writtenSet.GetRefList(0)))!;
            Assert.Equal("IFCMATERIALLAYERWITHOFFSETS", layer.Type);
            Assert.Equal(200, layer.GetReal(1));
            Assert.Equal("(-50.,100.)", layer.GetRaw(8));
            var walls = step.OfType("IFCWALL").ToArray();
            Assert.Equal(2, walls.Length);
            foreach (var wall in walls)
            {
                var relation = Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(wall.Id));
                var usage = step.Find(relation.GetRef(5))!;
                Assert.Equal(writtenSet.Id, usage.GetRef(0));
                bool hasBody = wall.GetString(2) == "Wall A";
                Assert.Equal(hasBody ? -125 : 250, usage.GetReal(3));
                Assert.Equal(hasBody ? 3000 : 2000, usage.GetReal(4));
            }
            model = IfcModel.Open(new StringReader(saved));
            Assert.Equal(3000, Assert.Single(model.AllElements, e => e.Name == "Wall A").Mesh!.BoundingBox.Size.Z);
        }
    }

    [Fact]
    public void ScaleModel_RefusesUnrepresentableLayerLengthsBeforeChangingTheBody()
    {
        var model = IfcModel.Create("Layer lengths", IfcSchema.Ifc4);
        var wall = model.AddExtrudedRectangle("Wall", 2, 0.2, 3, ifcType: "IFCWALL");
        wall.MaterialLayerSet = new(new IfcMaterialLayerSet("Wall layers", [new(new IfcMaterial { Name = "Concrete" }, 0.2)]))
            { ReferenceExtent = double.MaxValue };
        var usage = wall.MaterialLayerSet;
        var solid = wall.Solid;
        var error = Assert.Throws<InvalidDataException>(() => IfcPatch.ScaleModel(model, 2));
        Assert.Contains("layer reference extent", error.Message, StringComparison.Ordinal);
        Assert.Same(solid, wall.Solid);
        Assert.Same(usage, wall.MaterialLayerSet);
        Assert.Equal(double.MaxValue, usage.ReferenceExtent);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Save_WritesTheReadableLayersOfASet(IfcSchema schema, bool empty)
    {
        var model = IfcModel.Create("Layers", schema);
        model.AddExtrudedRectangle("Wall", 1000, 100, 1000, ifcType: "IFCWALL").MaterialLayerSet =
            new(new IfcMaterialLayerSet("Wall layers", [new(new IfcMaterial { Name = "Steel" }, 100)]), -50);
        string source = model.ToStepString();
        using var input = new StringReader(source);
        var set = Assert.Single(StepReader.Read(input).OfType("IFCMATERIALLAYERSET"));
        string members = set.GetRaw(0)!;
        source = source.Replace($"IFCMATERIALLAYERSET({members}", "IFCMATERIALLAYERSET(" + (empty ? "()" : members[..^1] + ",#999999)"), StringComparison.Ordinal);

        using var reader = new StringReader(source);
        var opened = IfcModel.Open(reader);
        var target = IfcModel.Create("Metres", schema);
        target.LengthUnit = IfcLengthUnit.Metre;
        foreach (var candidate in new[] { opened, IfcPatch.Extract(opened, _ => true), IfcPatch.Merge([target, opened]) })
        {
            string saved = candidate.ToStepString();
            string warning = Assert.Single(candidate.SaveWarnings);
            Assert.Contains("'Wall layers'", warning, StringComparison.Ordinal);
            if (!empty) Assert.Contains("#999999", warning, StringComparison.Ordinal);
            using var savedInput = new StringReader(saved);
            var written = StepReader.Read(savedInput);
            Assert.Equal(empty ? 0 : 1, written.OfType("IFCMATERIALLAYERSET").Count());
            Assert.Equal(empty ? 0 : 1, written.OfType("IFCRELASSOCIATESMATERIAL").Count());
            Assert.Equal(empty ? 0 : 1, written.OfType("IFCMATERIALLAYER").Count());
        }
    }

    [Theory]
    [InlineData(false, IfcLengthUnit.Millimetre, 1000)]
    [InlineData(true, IfcLengthUnit.Millimetre, 1000)]
    [InlineData(true, IfcLengthUnit.Metre, 1)]
    public void Merge_PreservesOffsetBearingLayersAndTheirReferenceExtent(bool mixed, IfcLengthUnit targetUnit, int scale)
    {
        var model = IfcModel.Create("Layer end offsets", IfcSchema.Ifc4);
        model.LengthUnit = IfcLengthUnit.Metre;
        var wall = model.AddStorey("Level", 0).AddWall("Layered wall");
        var layers = new IfcMaterialLayerSet("Wall layers", [new(new IfcMaterial { Name = "Steel" }, 0.125, name: "Offset")]);
        if (mixed) layers.AddLayer(new IfcMaterial { Name = "Brick" }, 0.25, name: "Ordinary");
        wall.MaterialLayerSet = new(layers, -0.125);
        string source = model.ToStepString();
        using var input = new StringReader(source);
        var step = StepReader.Read(input);
        var offsetLayer = Assert.Single(step.OfType("IFCMATERIALLAYER"), l => l.GetString(3) == "Offset");
        var usage = Assert.Single(step.OfType("IFCMATERIALLAYERSETUSAGE"));
        source = source.Replace($"#{offsetLayer.Id}=IFCMATERIALLAYER({offsetLayer.RawArgs});",
                $"#{offsetLayer.Id}=IFCMATERIALLAYERWITHOFFSETS({offsetLayer.RawArgs},/*axis*/.AXIS3.,(/*start*/-0.0625,0.125));", StringComparison.Ordinal)
            .Replace($"#{usage.Id}=IFCMATERIALLAYERSETUSAGE({usage.RawArgs});",
                $"#{usage.Id}=IFCMATERIALLAYERSETUSAGE({string.Join(",", usage.Arguments.Take(4))},/*extent*/3.);", StringComparison.Ordinal);

        using var reader = new StringReader(source);
        var opened = IfcModel.Open(reader);
        AssertAssignment(opened.ToStepString(), IfcLengthUnit.Metre, 1);
        AssertAssignment(IfcPatch.Extract(opened, _ => true).ToStepString(), IfcLengthUnit.Metre, 1);

        var target = IfcModel.Create("Target", IfcSchema.Ifc4);
        target.LengthUnit = targetUnit;
        string saved = IfcPatch.Merge([target, opened]).ToStepString();
        AssertAssignment(saved, targetUnit, scale);
        using var savedReader = new StringReader(saved);
        var reopened = IfcModel.Open(savedReader);
        AssertAssignment(reopened.ToStepString(), targetUnit, scale);
        reopened.Schema = IfcSchema.Ifc2x3;
        using var legacyInput = new StringReader(reopened.ToStepString());
        var legacy = StepReader.Read(legacyInput);
        Assert.Empty(legacy.OfType("IFCMATERIALLAYERWITHOFFSETS"));
        Assert.Equal(mixed ? new[] { 0.125 * scale, 0.25 * scale } : [0.125 * scale],
            legacy.OfType("IFCMATERIALLAYER").Select(layer => layer.GetReal(1)!.Value));
        Assert.Equal(4, Assert.Single(legacy.OfType("IFCMATERIALLAYERSETUSAGE")).Arguments.Count);
        Assert.Equal(2, reopened.SaveWarnings.Count);
        Assert.Contains(reopened.SaveWarnings, warning => warning.Contains("edge offsets", StringComparison.Ordinal));
        Assert.Contains(reopened.SaveWarnings, warning => warning.Contains("reference extent", StringComparison.Ordinal));

        void AssertAssignment(string text, IfcLengthUnit unit, int factor)
        {
            using var savedInput = new StringReader(text);
            var output = StepReader.Read(savedInput);
            var project = Assert.Single(output.OfType("IFCPROJECT"));
            var units = output.Find(project.GetRef(8))!;
            var length = Assert.Single(units.GetRefList(0).Select(id => output.Find(id)!), u => u.GetRaw(1) == ".LENGTHUNIT.");
            Assert.Equal(unit == IfcLengthUnit.Millimetre ? ".MILLI." : null, length.GetRaw(2));
            var occurrence = Assert.Single(output.OfType("IFCWALL"));
            var relation = Assert.Single(output.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(occurrence.Id));
            var writtenUsage = output.Find(relation.GetRef(5))!;
            Assert.Equal("IFCMATERIALLAYERSETUSAGE", writtenUsage.Type);
            var writtenSet = output.Find(writtenUsage.GetRef(0))!;
            var members = writtenSet.GetRefList(0).Select(id => output.Find(id)!).ToArray();
            Assert.Equal(mixed ? 2 : 1, members.Length);
            Assert.Equal("IFCMATERIALLAYERWITHOFFSETS", members[0].Type);
            Assert.Equal("Steel", output.Find(members[0].GetRef(0))!.GetString(0));
            Assert.Equal(0.125 * factor, members[0].GetReal(1));
            Assert.Equal(".AXIS3.", members[0].GetRaw(7));
            Assert.Equal(StepWriter.List(StepWriter.RealRoundTrip(-0.0625 * factor), StepWriter.RealRoundTrip(0.125 * factor)), members[0].GetRaw(8));
            Assert.Equal(-0.125 * factor, writtenUsage.GetReal(3));
            Assert.Equal(3 * factor, writtenUsage.GetReal(4));
            if (mixed)
            {
                Assert.Equal("IFCMATERIALLAYER", members[1].Type);
                Assert.Equal("Brick", output.Find(members[1].GetRef(0))!.GetString(0));
                Assert.Equal(0.25 * factor, members[1].GetReal(1));
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Open_KeepsSlabUsageWhenTheWrittenPlacementCannotKeepItsDirection(bool tilted)
    {
        var source = IfcModel.Create("Slab placement", IfcSchema.Ifc4);
        source.LengthUnit = IfcLengthUnit.Metre;
        var slab = source.AddExtrudedRectangle("Layered slab", 2, 3, 0.2, ifcType: "IFCSLAB");
        slab.MaterialLayerSet = new(new IfcMaterialLayerSet("Slab layers", [new(new IfcMaterial { Name = "Concrete" }, 0.2)]),
            offsetFromReferenceLine: 0.17, layerSetDirection: ".AXIS3.", directionSense: ".NEGATIVE.");
        string text = source.ToStepString();
        var step = StepReader.Read(new StringReader(text));
        var usage = Assert.Single(step.OfType("IFCMATERIALLAYERSETUSAGE"));
        text = text.Replace($"#{usage.Id}=IFCMATERIALLAYERSETUSAGE({usage.RawArgs});",
            $"#{usage.Id}=IFCMATERIALLAYERSETUSAGE({string.Join(',', usage.Arguments.Take(4))},3.);", StringComparison.Ordinal);
        if (tilted)
        {
            var occurrence = Assert.Single(step.OfType("IFCSLAB"));
            var local = step.Find(occurrence.GetRef(5))!;
            var axis = step.Find(local.GetRef(1))!;
            int id = step.Entities.Keys.Max() + 1;
            text = text.Replace($"#{local.Id}=IFCLOCALPLACEMENT({local.RawArgs});",
                $"#{id}=IFCDIRECTION((0.,3.,4.));\n#{id + 1}=IFCDIRECTION((1.,0.,0.));\n" +
                $"#{id + 2}=IFCAXIS2PLACEMENT3D({axis.GetRaw(0)},#{id},#{id + 1});\n" +
                $"#{local.Id}=IFCLOCALPLACEMENT({local.GetRaw(0)},#{id + 2});", StringComparison.Ordinal);
        }

        var opened = IfcModel.Open(new StringReader(text));
        var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        target.LengthUnit = IfcLengthUnit.Millimetre;
        Check(opened, 1);
        Check(IfcPatch.Extract(opened, _ => true), 1);
        Check(IfcPatch.Merge([target, opened]), 1000);

        void Check(IfcModel model, double factor)
        {
            var imported = Assert.Single(model.AllElements).MaterialLayerSet!;
            Assert.Equal(".AXIS3.", imported.LayerSetDirection);
            Assert.Equal(".NEGATIVE.", imported.DirectionSense);
            Assert.Equal(0.17 * factor, imported.OffsetFromReferenceLine, 10);
            Assert.Equal(3 * factor, imported.ReferenceExtent);
            string saved = model.ToStepString();
            if (tilted) Assert.Contains("swept reference plane", Assert.Single(model.SaveWarnings), StringComparison.Ordinal);
            else Assert.Empty(model.SaveWarnings);
            var reopened = IfcModel.Open(new StringReader(saved));
            foreach (string output in new[] { saved, reopened.ToStepString() })
            {
                var written = StepReader.Read(new StringReader(output));
                var occurrence = Assert.Single(written.OfType("IFCSLAB"));
                var association = Assert.Single(written.OfType("IFCRELASSOCIATESMATERIAL"));
                Assert.Equal(occurrence.Id, Assert.Single(association.GetRefList(4)));
                var assignment = written.Find(association.GetRef(5))!;
                Assert.Equal("IFCMATERIALLAYERSETUSAGE", assignment.Type);
                Assert.Equal(".AXIS3.", assignment.GetRaw(1));
                Assert.Equal(".NEGATIVE.", assignment.GetRaw(2));
                Assert.Equal(0.17 * factor, assignment.GetReal(3)!.Value, 10);
                Assert.Equal(3 * factor, assignment.GetReal(4));
            }
            if (tilted) Assert.Contains("swept reference plane", Assert.Single(reopened.SaveWarnings), StringComparison.Ordinal);
            else Assert.Empty(reopened.SaveWarnings);
            var mesh = Assert.Single(reopened.AllElements).Mesh!;
            Assert.Equal(1.2, BooleanOperandTests.Volume(mesh) / (factor * factor * factor), 1e-7);
            Assert.Equal(tilted ? 1.96 : 0.2, mesh.BoundingBox.Size.Z / factor, 1e-7);
        }
    }

    [Fact]
    public void Merge_ConvertsTheBodyAndLayersOfALayeredSlabFromAnotherLengthUnit()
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
        var converted = Assert.Single(IfcModel.Open(new StringReader(
            IfcPatch.Merge([differentUnitTarget, opened]).ToStepString())).AllElements);
        Assert.Equal(100, Assert.IsType<IfcExtrudedAreaSolid>(converted.Solid).Depth, 9);
        var layers = converted.MaterialLayerSet!;
        Assert.Equal(".AXIS3.", layers.LayerSetDirection);
        Assert.Equal(100, Assert.Single(layers.ForLayerSet.Layers).LayerThickness, 9);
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
    [InlineData("KILO", "1.E+308", "-0.125", "-0.125", "0.5", "layer")]
    [InlineData("CENTI", "5.E-324", "-0.125", "-0.125", "0.5", "layer")]
    [InlineData("KILO", "0.25", "-1.E+308", "-0.125", "0.5", "layer")]
    [InlineData("KILO", "0.25", "-0.125", "-1.E+308", "0.5", "offset")]
    [InlineData("CENTI", "0.25", "-0.125", "-5.E-324", "0.5", "offset")]
    [InlineData("KILO", "0.25", "-0.125", "-0.125", "1.E+308", "extent")]
    [InlineData("CENTI", "0.25", "-0.125", "-0.125", "5.E-324", "extent")]
    [InlineData("KILO", "0.25", "-0.125", "-0.125", "0.5", null)]
    [InlineData("CENTI", "0.", "0.", "0.", "0.5", null)]
    public void Save_ReportsLayerDimensionsLostDuringImportNormalization(string prefix,
        string thickness, string edgeOffset, string usageOffset, string extent, string? omitted)
    {
        var seed = IfcModel.Create("Layer normalization", IfcSchema.Ifc4);
        seed.LengthUnit = IfcLengthUnit.Metre;
        var slab = seed.AddStorey("Level", 0).AddSlab("Slab");
        slab.MaterialLayerSet = new(new IfcMaterialLayerSet("Layers",
            [new(new IfcMaterial { Name = "Steel" }, 0.25, name: "With edges"), new(new IfcMaterial { Name = "Concrete" }, 0.125)]),
            layerSetDirection: ".AXIS3.");
        string source = seed.ToStepString();
        using var input = new StringReader(source);
        var step = StepReader.Read(input);
        var layer = Assert.Single(step.OfType("IFCMATERIALLAYER"), l => l.GetString(3) == "With edges");
        var usage = Assert.Single(step.OfType("IFCMATERIALLAYERSETUSAGE"));
        var layerArgs = layer.Arguments.ToArray();
        layerArgs[1] = thickness;
        source = source.Replace(".LENGTHUNIT.,$,.METRE.", $".LENGTHUNIT.,.{prefix}.,.METRE.", StringComparison.Ordinal)
            .Replace($"#{layer.Id}=IFCMATERIALLAYER({layer.RawArgs});",
                $"#{layer.Id}=IFCMATERIALLAYERWITHOFFSETS({string.Join(',', layerArgs)},.AXIS1.,({edgeOffset},0.));", StringComparison.Ordinal)
            .Replace($"#{usage.Id}=IFCMATERIALLAYERSETUSAGE({usage.RawArgs});",
                $"#{usage.Id}=IFCMATERIALLAYERSETUSAGE({usage.GetRaw(0)},.AXIS3.,.POSITIVE.,{usageOffset},{extent});", StringComparison.Ordinal);

        using var sourceInput = new StringReader(source);
        var opened = IfcModel.Open(sourceInput);
        Assert.Equal(IfcLengthUnit.Metre, opened.LengthUnit);
        double scale = prefix == "KILO" ? 1000 : 0.01;
        var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        target.LengthUnit = IfcLengthUnit.Millimetre;
        foreach (var (model, factor) in new[] { (opened, scale), (IfcPatch.Extract(opened, _ => true), scale) })
            Check(model, factor);
        Check(IfcPatch.Merge([target, opened]), scale * 1000);

        void Check(IfcModel model, double factor)
        {
            string saved = model.ToStepString();
            Assert.DoesNotContain("Infinity", saved, StringComparison.Ordinal);
            if (omitted is null) Assert.Empty(model.SaveWarnings);
            else Assert.Contains($"#{(omitted == "layer" ? layer.Id : usage.Id)}", Assert.Single(model.SaveWarnings), StringComparison.Ordinal);

            using var savedInput = new StringReader(saved);
            var output = StepReader.Read(savedInput);
            var relation = Assert.Single(output.OfType("IFCRELASSOCIATESMATERIAL"));
            var assignment = output.Find(relation.GetRef(5))!;
            Assert.Equal(omitted == "offset" ? "IFCMATERIALLAYERSET" : "IFCMATERIALLAYERSETUSAGE", assignment.Type);
            var set = omitted == "offset" ? assignment : output.Find(assignment.GetRef(0))!;
            var members = set.GetRefList(0).Select(id => output.Find(id)!).ToArray();
            Assert.Equal(omitted == "layer" ? 1 : 2, members.Length);
            Assert.Equal(0.125 * factor, members[^1].GetReal(1)!.Value, 10);
            if (omitted != "layer")
            {
                Assert.Equal("IFCMATERIALLAYERWITHOFFSETS", members[0].Type);
                Assert.Equal((thickness == "0." ? 0 : 0.25) * factor, members[0].GetReal(1)!.Value, 10);
                Assert.Equal(StepWriter.List(StepWriter.RealRoundTrip((edgeOffset == "0." ? 0 : -0.125) * factor), "0."), members[0].GetRaw(8));
            }
            if (omitted != "offset")
            {
                Assert.Equal((usageOffset == "0." ? 0 : -0.125) * factor, assignment.GetReal(3)!.Value, 10);
                if (omitted == "extent") Assert.Null(assignment.GetReal(4));
                else Assert.Equal(0.5 * factor, assignment.GetReal(4)!.Value, 10);
            }
            using var reopenedInput = new StringReader(saved);
            var reopened = IfcModel.Open(reopenedInput);
            Assert.Equal(members.Length, Assert.Single(reopened.AllElements).MaterialLayerSet!.ForLayerSet.Layers.Count);
            reopened.ToStepString();
            Assert.Empty(reopened.SaveWarnings);
        }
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
