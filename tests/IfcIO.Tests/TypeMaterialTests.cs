using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class TypeMaterialTests
{
    [Theory]
    [InlineData("material", false)]
    [InlineData("layers", false)]
    [InlineData("profiles", false)]
    [InlineData("material", true)]
    [InlineData("layers", true)]
    [InlineData("profiles", true)]
    public void Save_KeepsInheritedMaterialsWhenTheTypeLinkCannotBeWritten(string form, bool compatible)
    {
        var schema = form == "profiles" ? IfcSchema.Ifc4 : IfcSchema.Ifc2x3;
        var model = IfcModel.Create("Typed wall", schema);
        var type = model.GetOrCreateType("Wall type", "IFCWALLTYPE");
        var brick = new IfcMaterial { Name = "Brick" };
        if (form == "layers") type.MaterialLayerSet = new("Layers", [new(brick, 20)]);
        else if (form == "profiles") type.MaterialProfileSet = new("Section", [new(new IfcRectangleProfileDef(20, 10), brick)]);
        else type.Material = brick;
        model.AddExtrudedRectangle("Wall", 100, 20, 300, ifcType: "IFCWALL").TypeProduct = type;
        string source = model.ToStepString();
        if (!compatible)
        {
            var wallType = Assert.Single(Read(source).OfType("IFCWALLTYPE"));
            source = ReplaceRecord(source, wallType, "IFCTYPEPRODUCT", string.Join(',', wallType.Arguments.Take(8)));
        }

        var reopened = Open(source);
        Assert.NotNull(Assert.Single(reopened.AllElements).TypeProduct);
        reopened.Schema = IfcSchema.Ifc4;
        for (int save = 0; save < 2; save++)
        {
            string output = reopened.ToStepString();
            var step = Read(output);
            int wall = Assert.Single(step.OfType("IFCWALL")).Id;
            var assignment = step.OfType("IFCRELDEFINESBYTYPE").SingleOrDefault(r => r.GetRefList(4).Contains(wall));
            Assert.Equal(compatible, assignment is not null);
            if (compatible) Assert.Null(FindMaterial(step, wall));
            else Assert.NotNull(FindMaterial(step, wall));
            var definition = FindMaterial(step, assignment?.GetRef(5) ?? wall)!;
            Assert.Equal(form switch { "layers" => "IFCMATERIALLAYERSET", "profiles" => "IFCMATERIALPROFILESET", _ => "IFCMATERIAL" }, definition.Type);
            reopened = Open(output);
            var element = Assert.Single(reopened.AllElements);
            Assert.Equal("Brick", form switch
            {
                "layers" => Assert.Single(element.MaterialLayerSet!.ForLayerSet.Layers).Material.Name,
                "profiles" => Assert.Single(element.MaterialProfileSet!.ForProfileSet.MaterialProfiles).Material!.Name,
                _ => element.AssignedMaterial?.Name,
            });
        }
    }

    private static StepEntity? FindMaterial(StepFile step, int target) => step.Find(step.OfType("IFCRELASSOCIATESMATERIAL")
        .SingleOrDefault(rel => rel.GetRefList(4).Contains(target))?.GetRef(5));

    private static StepFile Read(string text)
    {
        using var reader = new StringReader(text);
        return StepReader.Read(reader);
    }

    private static IfcModel Open(string text)
    {
        using var reader = new StringReader(text);
        return IfcModel.Open(reader);
    }

    private static string ReplaceRecord(string text, StepEntity record, string entity, string arguments) =>
        text.Replace($"#{record.Id}={record.Type}({record.RawArgs});", $"#{record.Id}={entity}({arguments});", StringComparison.Ordinal);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_Ifc2x3KeepsTheFullInventoryOfAnIncompleteProfileOverride(bool hasOrdinarySibling)
    {
        var source = IfcModel.Create("Profile override", IfcSchema.Ifc4);
        var beam = source.AddExtrudedRectangle("Beam", 200, 190, 6000, ifcType: "IFCBEAM");
        var type = source.GetOrCreateType("Beam type", "IFCBEAMTYPE");
        type.Material = new IfcMaterial { Name = "Steel" };
        beam.TypeProduct = type;
        beam.MaterialProfileSet = new(MixedSection("Copper", hasOrdinarySibling), 8);

        var model = Open(WithOffsetProfile(source.ToStepString()));
        model.Schema = IfcSchema.Ifc2x3;
        for (int save = 0; save < 2; save++)
        {
            string output = model.ToStepString();
            var step = Read(output);
            int id = Assert.Single(step.OfType("IFCBEAM")).Id;
            var relation = Assert.Single(step.OfType("IFCRELDEFINESBYTYPE"), r => r.GetRefList(4).Contains(id));
            Assert.Equal("Steel", FindMaterial(step, relation.GetRef(5)!.Value)?.GetString(0));
            Assert.Equal<string?>(hasOrdinarySibling ? ["Timber", "Copper"] : ["Copper"], InventoryNames(step, id));
            model = Open(output);
        }
    }

    private static IfcMaterialProfileSet MixedSection(string offsetMaterial, bool hasOrdinarySibling)
    {
        var set = new IfcMaterialProfileSet("Section");
        if (hasOrdinarySibling) set.AddProfile(new IfcRectangleProfileDef(200, 190), new IfcMaterial { Name = "Timber" });
        set.AddProfile(new IfcRectangleProfileDef(90, 85), new IfcMaterial { Name = offsetMaterial }, "Offset member");
        return set;
    }

    private static string WithOffsetProfile(string source)
    {
        var member = Assert.Single(Read(source).OfType("IFCMATERIALPROFILE"), p => p.GetString(0) == "Offset member");
        return ReplaceRecord(source, member, "IFCMATERIALPROFILEWITHOFFSETS", $"{member.RawArgs},(-10.,20.)");
    }

    private static IEnumerable<string?> InventoryNames(StepFile step, int target)
    {
        var material = Assert.IsType<StepEntity>(FindMaterial(step, target));
        return material.Type switch
        {
            "IFCMATERIALLIST" => material.GetRefList(0).Select(id => step.Find(id)!.GetString(0)),
            "IFCMATERIALCONSTITUENTSET" => material.GetRefList(2).Select(id => step.Find(step.Find(id)!.GetRef(2))!.GetString(0)),
            _ => throw new InvalidOperationException($"Expected material inventory, found {material.Type}."),
        };
    }

    [Theory]
    [InlineData(".CURVE.", "80", 80, false)]
    [InlineData(".CURVE.", "$", null, true)]
    [InlineData(".AREA.", "0.0", null, false)]
    [InlineData(".AREA.", "101", null, false)]
    [InlineData(".AREA.", "0", 0, false)]
    public void Save_KeepsMaterialProfileTypeAndAlignment(string profileType, string priorityToken, int? priority, bool merge)
    {
        var seed = IfcModel.Create("Section", IfcSchema.Ifc4);
        seed.LengthUnit = IfcLengthUnit.Millimetre;
        var beam = seed.AddExtrudedRectangle("Beam", 200, 100, 1500, ifcType: "IFCBEAM");
        beam.MaterialProfileSet = new(new IfcMaterialProfileSet("Section",
            [new(new IfcRectangleProfileDef(210, 90), new IfcMaterial { Name = "Timber" })]), 8) { ReferenceExtent = 1500 };
        string source = seed.ToStepString();
        var records = Read(source);
        var member = Assert.Single(records.OfType("IFCMATERIALPROFILE"));
        var profile = records.Find(member.GetRef(3))!;
        var arguments = member.Arguments.ToArray();
        arguments[4] = priorityToken;
        source = ReplaceRecord(source, member, member.Type, string.Join(',', arguments));
        source = ReplaceRecord(source, profile, profile.Type, profileType + profile.RawArgs[6..]);
        var model = Open(source);
        if (merge)
        {
            var target = IfcModel.Create("Metres", IfcSchema.Ifc4);
            target.LengthUnit = IfcLengthUnit.Metre;
            model = IfcPatch.Merge([target, model]);
        }
        double factor = merge ? 0.001 : 1;

        for (int save = 0; save < 2; save++)
        {
            string output = model.ToStepString();
            var step = Read(output);
            var occurrence = Assert.Single(step.OfType("IFCBEAM"));
            var usage = Assert.IsType<StepEntity>(FindMaterial(step, occurrence.Id));
            Assert.Equal("IFCMATERIALPROFILESETUSAGE", usage.Type);
            Assert.Equal((8, 1500 * factor), (usage.GetInt(1), usage.GetReal(2)));
            var section = step.Find(usage.GetRef(0))!;
            var written = step.Find(Assert.Single(section.GetRefList(2)))!;
            Assert.Equal("Timber", step.Find(written.GetRef(2))!.GetString(0));
            Assert.Equal(priority?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "$", written.Arguments[4]);
            var materialProfile = step.Find(written.GetRef(3))!;
            Assert.Equal(profileType, materialProfile.GetRaw(0));
            Assert.Equal(210 * factor, materialProfile.GetReal(3)!.Value, 9);
            Assert.Equal(90 * factor, materialProfile.GetReal(4)!.Value, 9);
            var sweptArea = step.Find(Assert.Single(step.OfType("IFCEXTRUDEDAREASOLID")).GetRef(0))!;
            Assert.NotEqual(materialProfile.Id, sweptArea.Id);
            Assert.Equal(".AREA.", sweptArea.GetRaw(0));
            Assert.Equal(save == 0 && priority is null && priorityToken != "$", model.SaveWarnings.Any(w =>
                w.Contains($"material profile #{member.Id}", StringComparison.Ordinal) && w.Contains("priority", StringComparison.OrdinalIgnoreCase)));
            model = Open(output);
            var mesh = Assert.Single(model.AllElements).GetEffectiveMesh()!;
            Assert.Equal(200 * factor, mesh.Vertices.Max(v => v.X) - mesh.Vertices.Min(v => v.X), 9);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4, "Bronze", null, 2)]
    [InlineData(IfcSchema.Ifc2x3, "Bronze", null, 2)]
    [InlineData(IfcSchema.Ifc4, "Copper", "Finish", 2)]
    [InlineData(IfcSchema.Ifc2x3, "Copper", "Finish", 1)]
    [InlineData(IfcSchema.Ifc4, "Copper", null, 1)]
    [InlineData(IfcSchema.Ifc2x3, "Copper", null, 1)]
    public void Merge_ComparesTheMaterialsActuallyWrittenForIncompleteProfileTypes(
        IfcSchema schema, string secondOffsetMaterial, string? secondCategory, int expectedTypeCount)
    {
        var model = IfcPatch.Merge([Input("First", "Copper", null), Input("Second", secondOffsetMaterial, secondCategory)]);
        model.Schema = schema;
        for (int save = 0; save < 2; save++)
        {
            string output = model.ToStepString();
            var step = Read(output);
            Assert.Equal(expectedTypeCount, step.OfType("IFCBEAMTYPE").Select(type => type.GetString(0)).Distinct().Count());
            Assert.Equal(save == 0 && expectedTypeCount == 2, model.TypeProductWriteWarnings.Any(w =>
                w.Contains("a type with a different definition", StringComparison.Ordinal)));
            foreach (var beam in step.OfType("IFCBEAM"))
            {
                var assignment = Assert.Single(step.OfType("IFCRELDEFINESBYTYPE"), r => r.GetRefList(4).Contains(beam.Id));
                int type = assignment.GetRef(5)!.Value;
                bool second = beam.GetString(2) == "Second";
                Assert.Null(FindMaterial(step, beam.Id));
                Assert.Equal(["Timber", second ? secondOffsetMaterial : "Copper"], InventoryNames(step, type));
                if (schema == IfcSchema.Ifc4)
                {
                    var inventory = FindMaterial(step, type)!;
                    var member = Assert.Single(inventory.GetRefList(2).Select(id => step.Find(id)), c => c?.GetString(0) == "Offset member");
                    Assert.Equal(second ? secondCategory : null, member!.GetString(4));
                }
            }
            model = Open(output);
        }

        static IfcModel Input(string name, string offsetMaterial, string? category)
        {
            var model = IfcModel.Create(name, IfcSchema.Ifc4);
            var type = model.GetOrCreateType("Beam type", "IFCBEAMTYPE");
            type.GlobalId = IfcGuid.FromKey("shared-beam-type");
            var section = MixedSection(offsetMaterial, true);
            section.MaterialProfiles[1].Category = category;
            type.MaterialProfileSet = section;
            model.AddExtrudedRectangle(name, 200, 190, 6000, ifcType: "IFCBEAM").TypeProduct = type;
            return Open(WithOffsetProfile(model.ToStepString()));
        }
    }

    [Fact]
    public void Save_OmitsSpaceAndSpaceTypeMaterialsOnlyInIfc4()
    {
        var model = IfcModel.Create("Typed space", IfcSchema.Ifc2x3);
        var brick = new IfcMaterial { Name = "Brick" };
        var room = model.AddSpace("Room");
        room.TypeProduct = model.GetOrCreateType("Room type", "IFCSPACETYPE");
        room.TypeProduct.Material = brick;
        room.MaterialLayerSet = new IfcMaterialLayerSetUsage(new IfcMaterialLayerSet("Finish",
            [new IfcMaterialLayer(brick, 20)])) { IsBareSet = true };
        var wall = model.AddExtrudedRectangle("Wall", 100, 20, 300, ifcType: "IFCWALL");
        wall.Material = brick;

        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        var legacy = StepReader.Read(new StringReader(reopened.ToStepString()));
        Assert.Equal("IFCMATERIALLAYERSET", MaterialFor(legacy, "IFCSPACE")?.Type);
        Assert.Equal("IFCMATERIAL", MaterialFor(legacy, "IFCSPACETYPE")?.Type);
        Assert.DoesNotContain(reopened.SaveWarnings, warning => warning.Contains("not associated", StringComparison.Ordinal));

        reopened.Schema = IfcSchema.Ifc4;
        for (int save = 0; save < 2; save++)
        {
            string output = reopened.ToStepString();
            var upgraded = StepReader.Read(new StringReader(output));
            Assert.Null(MaterialFor(upgraded, "IFCSPACE"));
            Assert.Null(MaterialFor(upgraded, "IFCSPACETYPE"));
            Assert.Equal("Brick", MaterialFor(upgraded, "IFCWALL")?.GetString(0));
            var assignment = Assert.Single(upgraded.OfType("IFCRELDEFINESBYTYPE"));
            Assert.Equal(Assert.Single(upgraded.OfType("IFCSPACETYPE")).Id, assignment.GetRef(5));
            Assert.Equal(Assert.Single(upgraded.OfType("IFCSPACE")).Id, Assert.Single(assignment.GetRefList(4)));
            if (save == 0)
            {
                Assert.Contains(reopened.SaveWarnings, warning => warning.Contains("IFCSPACE 'Room'", StringComparison.Ordinal));
                Assert.Contains(reopened.SaveWarnings, warning => warning.Contains("IFCSPACETYPE 'Room type'", StringComparison.Ordinal));
            }
            reopened = IfcModel.Open(new StringReader(output));
        }

        static StepEntity? MaterialFor(StepFile step, string target)
        {
            int id = Assert.Single(step.OfType(target)).Id;
            var relation = step.OfType("IFCRELASSOCIATESMATERIAL").SingleOrDefault(r => r.GetRefList(4).Contains(id));
            return step.Find(relation?.GetRef(5));
        }
    }

    // IfcSpatialZoneType is a spatial element type, not an IfcElementType, so IFC4 does not allow it a material
    [Theory]
    [InlineData("material")]
    [InlineData("layers")]
    [InlineData("profiles")]
    public void Save_OmitsSpatialZoneTypeMaterialInIfc4(string form)
    {
        var model = IfcModel.Create("Zone catalogue", IfcSchema.Ifc4);
        var brick = new IfcMaterial { Name = "Brick" };
        var zone = model.GetOrCreateType("Zone type", "IFCSPATIALZONETYPE");
        if (form == "layers")
            zone.MaterialLayerSet = new IfcMaterialLayerSet("Build-up", [new IfcMaterialLayer(brick, 20)]);
        else if (form == "profiles")
            zone.MaterialProfileSet = new IfcMaterialProfileSet("Section", [new(new IfcRectangleProfileDef(20, 10), brick)]);
        else
            zone.Material = brick;
        model.GetOrCreateType("Wall type", "IFCWALLTYPE").Material = brick;

        for (int save = 0; save < 2; save++)
        {
            string saved = model.ToStepString();
            using var reader = new StringReader(saved);
            var output = StepReader.Read(reader);
            Assert.Single(output.OfType("IFCSPATIALZONETYPE"));
            var relation = Assert.Single(output.OfType("IFCRELASSOCIATESMATERIAL"));
            Assert.Equal(Assert.Single(output.OfType("IFCWALLTYPE")).Id, Assert.Single(relation.GetRefList(4)));
            if (save == 0)
                Assert.Contains(model.SaveWarnings, warning => warning.Contains("IFCSPATIALZONETYPE 'Zone type'", StringComparison.Ordinal)
                    && warning.Contains("not associated", StringComparison.Ordinal));
            using var saveReader = new StringReader(saved);
            model = IfcModel.Open(saveReader);
        }
    }

    // IFC associates a type with its material layer set and each occurrence with a usage of the same set
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void SaveAndOpen_KeepTheLayerSetOfAWallTypeThatItsWallsUse(IfcSchema schema)
    {
        var model = IfcModel.Create("Typed layers", schema);
        var concrete = new IfcMaterial { Name = "Concrete" };
        var insulation = new IfcMaterial { Name = "Mineral wool" };
        var buildUp = new IfcMaterialLayerSet("Wall 300", [new IfcMaterialLayer(concrete, 200), new IfcMaterialLayer(insulation, 100)]);
        var type = new IfcTypeProduct { Name = "Wall 300", IfcType = "IFCWALLTYPE", MaterialLayerSet = buildUp };
        model.TypeProducts.Add(type);
        var wall = model.AddExtrudedRectangle("Wall", 1000, 300, 3000, ifcType: "IFCWALL");
        wall.TypeProduct = type;
        wall.MaterialLayerSet = new IfcMaterialLayerSetUsage(buildUp);

        string saved = model.ToStepString();
        var step = StepReader.Read(new StringReader(saved));
        var layerSet = Assert.Single(step.OfType("IFCMATERIALLAYERSET"));
        var typeEntity = Assert.Single(step.OfType("IFCWALLTYPE"));
        var typeRelation = Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(typeEntity.Id));
        Assert.Equal(layerSet.Id, typeRelation.GetRef(5));
        Assert.Equal(layerSet.Id, Assert.Single(step.OfType("IFCMATERIALLAYERSETUSAGE")).GetRef(0));

        var reopened = IfcModel.Open(new StringReader(saved));
        var readType = Assert.Single(reopened.TypeProducts);
        Assert.Equal(["Concrete", "Mineral wool"], readType.MaterialLayerSet!.Layers.Select(l => l.Material.Name));
        Assert.Equal([200.0, 100.0], readType.MaterialLayerSet.Layers.Select(l => l.LayerThickness));
        var readWall = Assert.Single(reopened.AllElements);
        Assert.Same(readType, readWall.TypeProduct);
        Assert.Same(readType.MaterialLayerSet, readWall.MaterialLayerSet?.ForLayerSet);

        var again = IfcModel.Open(new StringReader(reopened.ToStepString()));
        Assert.Equal(2, Assert.Single(again.TypeProducts).MaterialLayerSet?.Layers.Count);
        Assert.Single(StepReader.Read(new StringReader(reopened.ToStepString())).OfType("IFCMATERIALLAYERSET"));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void SaveAndOpen_KeepTheMaterialOfATypeWithoutAnOccurrenceMaterial(IfcSchema schema)
    {
        var model = IfcModel.Create("Typed material", schema);
        var steel = new IfcMaterial { Name = "Steel S355" };
        var type = new IfcTypeProduct { Name = "Column 200", IfcType = "IFCCOLUMNTYPE", Material = steel };
        model.TypeProducts.Add(type);
        model.AddExtrudedRectangle("Column", 200, 200, 3000, ifcType: "IFCCOLUMN").TypeProduct = type;

        string saved = model.ToStepString();
        Assert.Empty(model.TypeProductWriteWarnings);
        var reopened = IfcModel.Open(new StringReader(saved));
        var readType = Assert.Single(reopened.TypeProducts);
        Assert.Equal("Steel S355", readType.Material?.Name);
        Assert.Null(readType.MaterialLayerSet);
        Assert.Same(readType, Assert.Single(reopened.AllElements).TypeProduct);
    }

    [Fact]
    public void SaveAndOpen_KeepTheProfileSetOfABeamType()
    {
        var model = IfcModel.Create("Typed profiles", IfcSchema.Ifc4);
        var steel = new IfcMaterial { Name = "Steel S355" };
        var section = new IfcMaterialProfileSet("HEA 200", [new IfcMaterialProfile(new IfcRectangleProfileDef(200, 190), steel, "HEA 200")]);
        var type = new IfcTypeProduct { Name = "HEA 200", IfcType = "IFCBEAMTYPE", MaterialProfileSet = section };
        model.TypeProducts.Add(type);
        model.AddExtrudedRectangle("Beam", 200, 190, 6000, ifcType: "IFCBEAM").TypeProduct = type;

        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        var readSection = Assert.Single(reopened.TypeProducts).MaterialProfileSet;
        Assert.Equal("HEA 200", readSection?.Name);
        Assert.Equal("Steel S355", Assert.Single(readSection!.MaterialProfiles).Material?.Name);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_NormalizesDecoratedLayerMaterialAndUsageOffset(IfcSchema schema)
    {
        var model = IfcModel.Create("Layer dimensions", schema);
        var layers = new IfcMaterialLayerSet("Layers", [new IfcMaterialLayer(new IfcMaterial { Name = "Brick" }, 20, true)]);
        var wall = model.AddExtrudedRectangle("Wall", 100, 20, 300, ifcType: "IFCWALL");
        wall.MaterialLayerSet = new IfcMaterialLayerSetUsage(layers, -10);
        string input = model.ToStepString().Replace(".LENGTHUNIT.,.MILLI.,.METRE.", ".LENGTHUNIT.,.CENTI.,.METRE.");
        var original = StepReader.Read(new StringReader(input));
        var layer = Assert.Single(original.OfType("IFCMATERIALLAYER"));
        var usage = Assert.Single(original.OfType("IFCMATERIALLAYERSETUSAGE"));
        string layerRef = layer.GetRaw(0)!;
        string WithLayerRef(string token) => input.Replace($"IFCMATERIALLAYER({layerRef},", $"IFCMATERIALLAYER({token},");

        foreach (string source in new[] { input, WithLayerRef($"\\F\\{layerRef}\\N\\").Replace(",.POSITIVE.,-10.", ",.POSITIVE.,\\N\\-10.\\F\\") })
        {
            var saved = IfcModel.Open(new StringReader(source)).ToStepString();
            var step = StepReader.Read(new StringReader(saved));
            Assert.Contains(step.OfType("IFCSIUNIT"), unit => unit.GetRaw(1) == ".LENGTHUNIT." && unit.GetRaw(2) is null);
            var writtenUsage = Assert.Single(step.OfType("IFCMATERIALLAYERSETUSAGE"));
            Assert.Equal(-0.1, writtenUsage.GetReal(3));
            var writtenLayer = step.Find(Assert.Single(step.Find(writtenUsage.GetRef(0))!.GetRefList(0)))!;
            Assert.Equal("Brick", step.Find(writtenLayer.GetRef(0))!.GetString(0));
            Assert.Equal(0.2, writtenLayer.GetReal(1));
        }

        var omitted = IfcModel.Open(new StringReader(WithLayerRef("\\N\\$\\F\\")));
        var omittedStep = StepReader.Read(new StringReader(omitted.ToStepString()));
        Assert.Null(Assert.Single(omittedStep.OfType("IFCMATERIALLAYER")).GetRaw(0));
        Assert.Empty(omitted.SaveWarnings);

        foreach (string invalid in new[] { WithLayerRef("#999999"), input.Replace(",.POSITIVE.," + usage.GetRaw(3), ",.POSITIVE.,$") })
        {
            var reopened = IfcModel.Open(new StringReader(invalid));
            var step = StepReader.Read(new StringReader(reopened.ToStepString()));
            Assert.Empty(step.OfType("IFCMATERIALLAYERSETUSAGE"));
            Assert.Contains(reopened.SaveWarnings, warning => warning.Contains("incomplete layer set or usage"));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_ReducesTheEntireProfileSetWhenAMemberHasUnsupportedOffsets(bool hasOrdinarySibling)
    {
        var model = IfcModel.Create("Typed profiles", IfcSchema.Ifc4);
        var steel = new IfcMaterial { Name = "Steel" };
        var section = new IfcMaterialProfileSet("Section", [new IfcMaterialProfile(new IfcRectangleProfileDef(200, 190), steel)]);
        if (hasOrdinarySibling)
            section.AddProfile(new IfcRectangleProfileDef(90, 85), steel);
        var type = new IfcTypeProduct { Name = "Beam type", IfcType = "IFCBEAMTYPE", MaterialProfileSet = section };
        var beam = model.AddExtrudedRectangle("Beam", 200, 190, 6000, ifcType: "IFCBEAM");
        beam.TypeProduct = type;
        beam.MaterialProfileSet = new IfcMaterialProfileSetUsage(section);

        string input = model.ToStepString();
        int start = input.IndexOf("=IFCMATERIALPROFILE(", StringComparison.Ordinal);
        int end = input.IndexOf(");", start, StringComparison.Ordinal);
        string decorated = input[..start] + input[start..end].Replace("=IFCMATERIALPROFILE(", "=IFCMATERIALPROFILEWITHOFFSETS(",
            StringComparison.Ordinal) + ",(-0.01,0.01)" + input[end..];
        var reopened = IfcModel.Open(new StringReader(decorated));
        var output = StepReader.Read(new StringReader(reopened.ToStepString()));
        Assert.Empty(output.OfType("IFCMATERIALPROFILESET"));
        int typeId = Assert.Single(output.OfType("IFCBEAMTYPE")).Id;
        int beamId = Assert.Single(output.OfType("IFCBEAM")).Id;
        int? TargetId(int id) => Assert.Single(output.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(id)).GetRef(5);
        Assert.Equal(TargetId(typeId), TargetId(beamId));
        var inventory = output.Find(TargetId(typeId))!;
        Assert.Equal("IFCMATERIALCONSTITUENTSET", inventory.Type);
        Assert.All(inventory.GetRefList(2), id => Assert.Equal("Steel", output.Find(output.Find(id)!.GetRef(2))!.GetString(0)));
        Assert.Contains(reopened.SaveWarnings, warning => warning.Contains("Section") && warning.Contains("unsupported"));
    }

    // As Revit exports IFC4: the wall type has the layer set, the wall a usage of it
    [Fact]
    public void Open_ReadsTheLayerSetOfAWallTypeAndTheUsageOfItsWall()
    {
        var model = IfcModel.Open(new StringReader("""
            ISO-10303-21;
            HEADER;
            FILE_DESCRIPTION(('ViewDefinition [ReferenceView]'),'2;1');
            FILE_NAME('typed.ifc','2026-01-01T00:00:00',(''),(''),'','','');
            FILE_SCHEMA(('IFC4'));
            ENDSEC;
            DATA;
            #1=IFCPROJECT('0YvctVUKr0kugbFTf53O9L',$,'Typed',$,$,$,$,(#4),#2);
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);
            #4=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-05,#5,$);
            #5=IFCAXIS2PLACEMENT3D(#6,$,$);
            #6=IFCCARTESIANPOINT((0.,0.,0.));
            #7=IFCLOCALPLACEMENT($,#5);
            #8=IFCSITE('1YvctVUKr0kugbFTf53O9L',$,'Site',$,$,#7,$,$,.ELEMENT.,$,$,$,$,$);
            #9=IFCBUILDING('2YvctVUKr0kugbFTf53O9L',$,'Building',$,$,#7,$,$,.ELEMENT.,$,$,$);
            #10=IFCBUILDINGSTOREY('3YvctVUKr0kugbFTf53O9L',$,'Level 0',$,$,#7,$,$,.ELEMENT.,0.);
            #11=IFCRELAGGREGATES('4YvctVUKr0kugbFTf53O9L',$,$,$,#1,(#8));
            #12=IFCRELAGGREGATES('5YvctVUKr0kugbFTf53O9L',$,$,$,#8,(#9));
            #13=IFCRELAGGREGATES('6YvctVUKr0kugbFTf53O9L',$,$,$,#9,(#10));
            #14=IFCWALL('7YvctVUKr0kugbFTf53O9L',$,'Wall',$,$,#7,$,$,.STANDARD.);
            #16=IFCRELCONTAINEDINSPATIALSTRUCTURE('9YvctVUKr0kugbFTf53O9L',$,$,$,(#14),#10);
            #17=IFCWALLTYPE('CYvctVUKr0kugbFTf53O9L',$,'Basic Wall:Wall 300',$,$,$,$,$,$,.STANDARD.);
            #18=IFCRELDEFINESBYTYPE('DYvctVUKr0kugbFTf53O9L',$,$,$,(#14),#17);
            #20=IFCMATERIAL('Concrete',$,$);
            #21=IFCMATERIALLAYER(#20,300.,.F.,'Core',$,$,$);
            #22=IFCMATERIALLAYERSET((#21),'Basic Wall:Wall 300',$);
            #23=IFCMATERIALLAYERSETUSAGE(#22,.AXIS2.,.POSITIVE.,-150.,$);
            #24=IFCRELASSOCIATESMATERIAL('EYvctVUKr0kugbFTf53O9L',$,$,$,(#17),#22);
            #25=IFCRELASSOCIATESMATERIAL('FYvctVUKr0kugbFTf53O9L',$,$,$,(#14),#23);
            ENDSEC;
            END-ISO-10303-21;
            """));
        var type = Assert.Single(model.TypeProducts);
        Assert.Equal("Basic Wall:Wall 300", type.MaterialLayerSet?.LayerSetName);
        var wall = Assert.Single(model.AllElements);
        Assert.Same(type.MaterialLayerSet, wall.MaterialLayerSet?.ForLayerSet);
        Assert.Equal(-150, wall.MaterialLayerSet!.OffsetFromReferenceLine);
    }

    // IFC2X3 has no material profile sets: the profile's material is associated instead, with the type and the beam
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_Ifc2x3_KeepsTheMaterialsOfAProfileSetOnBothSaves(bool multiple)
    {
        var model = IfcModel.Create("Typed profiles", IfcSchema.Ifc2x3);
        var steel = new IfcMaterial { Name = "Steel S355" };
        var section = new IfcMaterialProfileSet("HEA 200", [new IfcMaterialProfile(new IfcRectangleProfileDef(200, 190), steel, "HEA 200")]);
        if (multiple)
            section.AddProfile(new IfcRectangleProfileDef(90, 85), new IfcMaterial { Name = "Concrete" });
        var type = new IfcTypeProduct { Name = "HEA 200", IfcType = "IFCBEAMTYPE", MaterialProfileSet = section };
        model.TypeProducts.Add(type);
        model.MaterialProfileSets.Add(section);
        var beam = model.AddExtrudedRectangle("Beam", 200, 190, 6000, ifcType: "IFCBEAM");
        beam.TypeProduct = type;
        beam.MaterialProfileSet = new IfcMaterialProfileSetUsage(section);

        string first = model.ToStepString();
        var reopened = IfcModel.Open(new StringReader(first));
        foreach (string saved in new[] { first, reopened.ToStepString() })
        {
            var step = StepReader.Read(new StringReader(saved));
            Assert.Empty(step.OfType("IFCMATERIALPROFILESET"));
            Assert.Empty(step.OfType("IFCMATERIALPROFILESETUSAGE"));
            Assert.Empty(step.OfType("IFCMATERIALPROFILE"));
            int beamId = Assert.Single(step.OfType("IFCBEAM")).Id;
            int typeId = Assert.Single(step.OfType("IFCBEAMTYPE")).Id;
            int? MaterialTarget(int id) => Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"),
                r => r.GetRefList(4).Contains(id)).GetRef(5);
            var target = step.Find(MaterialTarget(typeId))!;
            Assert.Equal(target.Id, MaterialTarget(beamId));
            if (multiple)
            {
                Assert.Equal("IFCMATERIALLIST", target.Type);
                Assert.Equal(["Steel S355", "Concrete"], target.GetRefList(0).Select(id => step.Find(id)!.GetString(0)));
            }
            else
            {
                Assert.Equal("IFCMATERIAL", target.Type);
                Assert.Equal("Steel S355", target.GetString(0));
            }
        }
        Assert.Empty(reopened.TypeProductWriteWarnings);
    }
}
