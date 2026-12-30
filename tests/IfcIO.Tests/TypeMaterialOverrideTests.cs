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
    [InlineData(-1)]
    [InlineData(101)]
    public void Save_Ifc4RejectsAnOutOfRangeEditedMaterialProfilePriority(int invalidPriority)
    {
        var model = IfcModel.Create("Profile priorities", IfcSchema.Ifc4);
        var member = new IfcMaterialProfile(new IfcRectangleProfileDef(200, 100), name: "Flange");
        var beam = model.AddExtrudedRectangle("Beam", 200, 100, 1500, ifcType: "IFCBEAM");
        beam.TypeProduct = new IfcTypeProduct
        {
            IfcType = "IFCBEAMTYPE", Name = "Beam type", MaterialProfileSet = new("Section", [member]),
        };

        foreach (int? priority in new int?[] { null, 0, 80, 100 })
        {
            member.Priority = priority;
            string text = model.ToStepString();
            for (int save = 0; save < 2; save++)
            {
                var step = StepReader.Read(new StringReader(text));
                var set = MaterialTarget(step, Assert.Single(step.OfType("IFCBEAMTYPE")).Id);
                var written = step.Find(Assert.Single(set.GetRefList(2)))!;
                Assert.Equal(priority, written.GetInt(4));
                if (priority is null) Assert.True(written.IsNullParameter(4));
                if (save == 0) text = IfcModel.Open(new StringReader(text)).ToStepString();
            }
        }

        member.Priority = invalidPriority;
        using var destination = new MemoryStream();
        destination.WriteByte(42);
        var failure = Assert.Throws<InvalidDataException>(() => model.Save(destination));
        Assert.Contains("Flange", failure.Message);
        Assert.Contains("priority must be between 0 and 100", failure.Message);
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
            filling.MaterialLayerSet = new(new IfcMaterialLayerSet("Timber build-up", [new(timber, 100)])) { IsBareSet = true };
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
    public void Save_PreservesBareProfileSetAndExplicitUsageAsDistinctAssociations(bool bare)
    {
        var model = IfcModel.Create("Profile assignment", IfcSchema.Ifc4);
        model.LengthUnit = IfcLengthUnit.Millimetre;
        var beam = model.AddExtrudedRectangle("Beam", 200, 100, 1500, ifcType: "IFCBEAM");
        var set = new IfcMaterialProfileSet("Section", [new(beam.Solid!.Profile, new IfcMaterial { Name = "Steel" })]);
        beam.MaterialProfileSet = new(set, 8) { ReferenceExtent = 1500 };
        string input = model.ToStepString();
        if (bare)
        {
            var step = StepReader.Read(new StringReader(input));
            var usage = Assert.Single(step.OfType("IFCMATERIALPROFILESETUSAGE"));
            input = input.Replace($",#{usage.Id});", $",#{usage.GetRef(0)});", StringComparison.Ordinal)
                .Replace($"#{usage.Id}=IFCMATERIALPROFILESETUSAGE({string.Join(",", usage.Arguments)});", "", StringComparison.Ordinal);
        }

        var imported = IfcModel.Open(new StringReader(input));
        var metre = IfcModel.Create("Metres", IfcSchema.Ifc4);
        metre.LengthUnit = IfcLengthUnit.Metre;
        foreach (var candidate in new[] { imported, imported.Extract(_ => true), IfcPatch.Merge([metre, imported]) })
        {
            double extent = candidate.LengthUnit == IfcLengthUnit.Metre ? 1.5 : 1500;
            var current = candidate;
            for (int save = 0; save < 2; save++)
            {
                string text = current.ToStepString();
                var step = StepReader.Read(new StringReader(text));
                var target = MaterialTarget(step, Assert.Single(step.OfType("IFCBEAM")).Id);
                Assert.Equal(bare ? "IFCMATERIALPROFILESET" : "IFCMATERIALPROFILESETUSAGE", target.Type);
                if (!bare)
                {
                    Assert.Equal(8, target.GetInt(1));
                    Assert.Equal(extent, target.GetReal(2));
                }
                else Assert.Empty(step.OfType("IFCMATERIALPROFILESETUSAGE"));
                Assert.Equal(Assert.Single(step.OfType("IFCMATERIALPROFILESET")).Id, bare ? target.Id : target.GetRef(0));
                current = IfcModel.Open(new StringReader(text));
            }
        }
        if (bare)
        {
            // Explicitly setting even the public default is an alignment edit.
            Assert.Single(imported.AllElements).MaterialProfileSet!.CardinalPoint = 5;
            var step = StepReader.Read(new StringReader(imported.ToStepString()));
            var target = MaterialTarget(step, Assert.Single(step.OfType("IFCBEAM")).Id);
            Assert.Equal("IFCMATERIALPROFILESETUSAGE", target.Type);
            Assert.Equal(5, target.GetInt(1));
        }
    }

    [Fact]
    public void Save_PreservesTheHoleInATypeMaterialProfileWithDecoratedInnerCurves()
    {
        var model = IfcModel.Create("Voided material profile", IfcSchema.Ifc4);
        IfcVector3[] outer = [new(0, 0, 0), new(10, 0, 0), new(10, 8, 0), new(0, 8, 0)];
        IfcVector3[] hole = [new(1, 2, 0), new(1, 5, 0), new(3, 5, 0), new(3, 2, 0)];
        var profile = new IfcArbitraryProfileDefWithVoids(outer, [hole], "Ring");
        model.AddExtrudedRectangle("Beam", 10, 8, 3, ifcType: "IFCBEAM").TypeProduct = new IfcTypeProduct
        {
            IfcType = "IFCBEAMTYPE", Name = "Beam type", MaterialProfileSet = new("Ring section", [new(profile)]),
        };
        string plain = model.ToStepString();
        var source = Assert.Single(StepReader.Read(new StringReader(plain)).OfType("IFCARBITRARYPROFILEDEFWITHVOIDS"));
        int holeId = Assert.Single(source.GetRefList(3));
        string args = $"{StepWriter.Ref(source.GetRef(2)!.Value)},(#{holeId})";
        string decorated = plain.Replace(args, $"{StepWriter.Ref(source.GetRef(2)!.Value)},(\\N\\#{holeId})", StringComparison.Ordinal);
        Assert.NotEqual(plain, decorated);
        foreach (string input in new[] { plain, decorated })
        {
            string saved = IfcModel.Open(new StringReader(input)).ToStepString();
            var step = StepReader.Read(new StringReader(saved));
            var set = MaterialTarget(step, Assert.Single(step.OfType("IFCBEAMTYPE")).Id);
            Assert.Equal("Ring section", set.GetString(0));
            var member = step.Find(Assert.Single(set.GetRefList(2)))!;
            var writtenProfile = step.Find(member.GetRef(3))!;
            Assert.Equal("IFCARBITRARYPROFILEDEFWITHVOIDS", writtenProfile.Type);
            var writtenHole = step.Find(Assert.Single(writtenProfile.GetRefList(3)))!;
            var points = writtenHole.GetRefList(0);
            Assert.Equal(5, points.Count);
            Assert.Equal(points[0], points[^1]);

            var type = Assert.Single(IfcModel.Open(new StringReader(saved)).TypeProducts);
            var reopened = Assert.IsType<IfcArbitraryProfileDefWithVoids>(Assert.Single(type.MaterialProfileSet!.MaterialProfiles).Profile);
            Assert.Equal(hole, Assert.Single(reopened.InnerBoundaries));
            Assert.Equal(74, IfcQuantityCalculator.ComputeProfileArea(reopened), 9);
        }

        string malformed = plain.Replace(args, $"{StepWriter.Ref(source.GetRef(2)!.Value)},(#{holeId},\\N\\$)", StringComparison.Ordinal);
        var incomplete = IfcModel.Open(new StringReader(malformed));
        Assert.Null(Assert.Single(incomplete.TypeProducts).MaterialProfileSet);
    }

    [Fact]
    public void Merge_CoalescesTypesWhoseProfileSetLabelsDifferOnlyInPrintSeparators()
    {
        var model = IfcModel.Create("Profile labels", IfcSchema.Ifc4);
        var set = new IfcMaterialProfileSet("Beam's section", [new(new IfcRectangleProfileDef(200, 100))])
            { Description = "Section's description" };
        var type = new IfcTypeProduct { IfcType = "IFCBEAMTYPE", Name = "Beam type", GlobalId = IfcGuid.NewGuid(), MaterialProfileSet = set };
        model.AddExtrudedRectangle("Beam", 200, 100, 1500, ifcType: "IFCBEAM").TypeProduct = type;
        string plain = model.ToStepString();
        string decorated = plain.Replace("'Beam''s section','Section''s description'",
            "\\N\\'Beam''s section'\\F\\,\\F\\'Section''s description'\\N\\", StringComparison.Ordinal);
        Assert.NotEqual(plain, decorated);
        var imported = IfcModel.Open(new StringReader(decorated));
        var written = StepReader.Read(new StringReader(imported.ToStepString()));
        var writtenSet = MaterialTarget(written, Assert.Single(written.OfType("IFCBEAMTYPE")).Id);
        Assert.Equal((set.Name, set.Description), (writtenSet.GetString(0), writtenSet.GetString(1)));

        var merged = IfcPatch.Merge([IfcModel.Open(new StringReader(plain)), imported]);
        var step = StepReader.Read(new StringReader(merged.ToStepString()));
        var writtenType = Assert.Single(step.OfType("IFCBEAMTYPE"));
        Assert.Equal(type.GlobalId, writtenType.GetString(0));
        var mergedSet = MaterialTarget(step, writtenType.Id);
        Assert.Equal((set.Name, set.Description), (mergedSet.GetString(0), mergedSet.GetString(1)));
        var beams = step.OfType("IFCBEAM").Select(e => e.Id).Order().ToArray();
        Assert.Equal(2, beams.Length);
        var assignments = step.OfType("IFCRELDEFINESBYTYPE").ToArray();
        Assert.Equal(beams, assignments.SelectMany(r => r.GetRefList(4)).Order());
        Assert.All(assignments, r => Assert.Equal(writtenType.Id, r.GetRef(5)));
    }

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
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Save_Ifc2x3ChecksMaterialFreeSpaceOverridesAgainstTheWrittenType(bool profiles, bool inheritedMaterial)
    {
        var model = IfcModel.Create("Space overrides", IfcSchema.Ifc4);
        var space = model.AddSpace("Room");
        space.TypeProduct = new IfcTypeProduct
        {
            IfcType = "IFCSPACETYPE", Name = "Room type",
            Material = inheritedMaterial ? new IfcMaterial { Name = "Steel" } : null,
        };
        const string overrideName = "Material-free override";
        if (profiles)
            space.MaterialProfileSet = new(new IfcMaterialProfileSet(overrideName, [new(new IfcRectangleProfileDef(200, 100))]));
        else
            space.MaterialLayerSet = new(new IfcMaterialLayerSet(overrideName,
                [new(new IfcMaterial { Name = "Unassigned" }, 0) { MaterialOmitted = true }])) { IsBareSet = true };

        // IFC4 cannot write these assignments. Convert the in-memory model so IFC2x3 still sees the override.
        Assert.Empty(StepReader.Read(new StringReader(model.ToStepString())).OfType("IFCRELASSOCIATESMATERIAL"));
        Assert.Contains(model.SaveWarnings, warning => warning.Contains(overrideName, StringComparison.Ordinal));
        model.Schema = IfcSchema.Ifc2x3;
        if (inheritedMaterial)
        {
            using var destination = new MemoryStream();
            destination.WriteByte(42);
            var failure = Assert.Throws<InvalidDataException>(() => model.Save(destination));
            Assert.Contains(overrideName, failure.Message);
            Assert.Contains("inherit 'Steel' from type 'Room type'", failure.Message);
            Assert.Equal(new byte[] { 42 }, destination.ToArray());
            return;
        }

        string text = model.ToStepString();
        Assert.Contains(model.SaveWarnings, warning => warning.Contains(overrideName, StringComparison.Ordinal));
        for (int save = 0; save < 2; save++)
        {
            var step = StepReader.Read(new StringReader(text));
            var assignment = Assert.Single(step.OfType("IFCRELDEFINESBYTYPE"));
            Assert.Equal(Assert.Single(step.OfType("IFCSPACE")).Id, Assert.Single(assignment.GetRefList(4)));
            Assert.Equal(Assert.Single(step.OfType("IFCSPACETYPE")).Id, assignment.GetRef(5));
            Assert.Empty(step.OfType("IFCRELASSOCIATESMATERIAL"));
            if (save == 0) text = IfcModel.Open(new StringReader(text)).ToStepString();
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_DoesNotAssociateAnOpeningWithItsMaterialSet(IfcSchema schema)
    {
        var model = IfcModel.Create("Opening materials", schema);
        var wall = new IfcElement { Id = 1, Name = "Wall", IfcType = "IFCWALL" };
        model.AddElement(wall);
        var opening = new IfcOpeningElement { Id = 2, Name = "Hole" };
        opening.MaterialLayerSet = new(new IfcMaterialLayerSet("Hole layers", [new(new IfcMaterial { Name = "Steel" }, 10)]));
        wall.Openings.Add(opening);

        var step = StepReader.Read(new StringReader(model.ToStepString()));

        Assert.Single(step.OfType("IFCOPENINGELEMENT"));
        Assert.Empty(step.OfType("IFCRELASSOCIATESMATERIAL"));
        Assert.Contains(model.SaveWarnings, warning => warning.Contains("Hole layers", StringComparison.Ordinal));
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
            [new(new IfcMaterial { Name = "Unassigned" }, membrane ? 0 : 10) { MaterialOmitted = true }])) { IsBareSet = true };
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
    [InlineData(false)]
    [InlineData(true)]
    public void Save_Ifc2x3ChecksTypeMaterialBeforeDroppingAnEmptyConstituentOverride(bool typeHasMaterial)
    {
        var model = IfcModel.Create("Empty constituent override", IfcSchema.Ifc4);
        var wall = model.AddExtrudedRectangle("Wall", 200, 100, 1500, ifcType: "IFCWALL");
        wall.TypeProduct = new IfcTypeProduct { IfcType = "IFCWALLTYPE", Name = "Wall type",
            Material = typeHasMaterial ? new() { Name = "Steel" } : null };
        wall.MaterialConstituentSet = new() { Name = "No constituents" };
        model = IfcModel.Open(new StringReader(model.ToStepString()));
        var sameSchema = StepReader.Read(new StringReader(model.ToStepString()));
        var empty = MaterialTarget(sameSchema, Assert.Single(sameSchema.OfType("IFCWALL")).Id);
        Assert.Equal("IFCMATERIALCONSTITUENTSET", empty.Type);
        Assert.True(empty.IsNullParameter(2));

        model.Schema = IfcSchema.Ifc2x3;
        if (typeHasMaterial)
        {
            using var destination = new MemoryStream();
            destination.WriteByte(42);
            var failure = Assert.Throws<InvalidDataException>(() => model.Save(destination));
            Assert.Contains("No constituents", failure.Message);
            Assert.Contains("inherit 'Steel'", failure.Message);
            Assert.Equal(new byte[] { 42 }, destination.ToArray());
            Assert.Single(model.TypeProducts).Material = null;
        }
        var step = StepReader.Read(new StringReader(model.ToStepString()));
        Assert.Single(step.OfType("IFCRELDEFINESBYTYPE"));
        Assert.Empty(step.OfType("IFCRELASSOCIATESMATERIAL"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_Ifc4KeepsAMaterialFreeProfileOverrideWhenItsProfileCannotBeWritten(bool withOffsets)
    {
        var model = IfcModel.Create("Material-free profile", IfcSchema.Ifc4);
        var beam = model.AddExtrudedRectangle("Beam", 200, 100, 1500, ifcType: "IFCBEAM");
        beam.TypeProduct = new IfcTypeProduct { IfcType = "IFCBEAMTYPE", Name = "Beam type", Material = new() { Name = "Steel" } };
        beam.MaterialProfileSet = new(new IfcMaterialProfileSet("Unassigned section", [new(beam.Solid!.Profile)])) { IsBareSet = true };
        string source = model.ToStepString();
        if (withOffsets)
        {
            var member = Assert.Single(StepReader.Read(new StringReader(source)).OfType("IFCMATERIALPROFILE"));
            source = source.Replace($"#{member.Id}=IFCMATERIALPROFILE({member.RawArgs});",
                $"#{member.Id}=IFCMATERIALPROFILEWITHOFFSETS({member.RawArgs},(0.,10.));", StringComparison.Ordinal);
        }

        for (int save = 0; save < 2; save++)
        {
            var reopened = IfcModel.Open(new StringReader(source));
            Assert.Null(Assert.Single(reopened.AllElements).AssignedMaterial);
            source = reopened.ToStepString();
            var step = StepReader.Read(new StringReader(source));
            var material = MaterialTarget(step, Assert.Single(step.OfType("IFCBEAM")).Id);
            Assert.Equal(withOffsets ? "IFCMATERIALCONSTITUENTSET" : "IFCMATERIALPROFILESET", material.Type);
            Assert.Equal("Unassigned section", material.GetString(0));
            if (withOffsets) Assert.True(material.IsNullParameter(2));
            else Assert.True(step.Find(Assert.Single(material.GetRefList(2)))!.IsNullParameter(2));
            Assert.Equal("Steel", MaterialTarget(step, Assert.Single(step.OfType("IFCBEAMTYPE")).Id).GetString(0));
            if (withOffsets && save == 0)
                Assert.Contains(reopened.SaveWarnings, w => w.Contains("Unassigned section") && w.Contains("missing or unsupported"));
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
    public void Save_PreservesOccurrenceConstituentsAlongsideTypeMaterial()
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
            Assert.DoesNotContain(candidate.SaveWarnings,
                w => w.Contains("'Constituents'") || w.Contains("'Direct'") || w.Contains("'Inherited'"));
            Assert.Empty(candidate.TypeProductWriteWarnings);
            int typeId = Assert.Single(written.OfType("IFCBEAMTYPE")).Id;
            Assert.Equal("Steel", MaterialTarget(written, typeId).GetString(0));
            foreach (string name in new[] { "Inherited", "Direct", "Constituents" })
            {
                int id = written.OfType("IFCBEAM").Single(e => e.GetString(2) == name).Id;
                Assert.Equal(typeId, Assert.Single(written.OfType("IFCRELDEFINESBYTYPE"), r => r.GetRefList(4).Contains(id)).GetRef(5));
                var assignments = written.OfType("IFCRELASSOCIATESMATERIAL").Where(r => r.GetRefList(4).Contains(id));
                if (name == "Direct")
                    Assert.Equal("Timber", written.Find(Assert.Single(assignments).GetRef(5))!.GetString(0));
                else if (name == "Constituents")
                {
                    var set = written.Find(Assert.Single(assignments).GetRef(5))!;
                    Assert.Equal("IFCMATERIALCONSTITUENTSET", set.Type);
                    var member = written.Find(Assert.Single(set.GetRefList(2)))!;
                    Assert.Equal("Core", member.GetString(0));
                    Assert.Equal("Timber", written.Find(member.GetRef(2))!.GetString(0));
                }
                else
                    Assert.Empty(assignments);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_UneditedInheritedOccurrenceFollowsEditedTypeMaterial(bool clear)
    {
        var source = IfcModel.Create("Edited type material", IfcSchema.Ifc4);
        var steel = new IfcMaterial { Name = "Steel" };
        var type = new IfcTypeProduct { IfcType = "IFCWALLTYPE", Name = "Wall type", Material = steel };
        foreach (string name in new[] { "Inherited", "Direct", "Detached", "Edited occurrence" })
        {
            var wall = source.AddExtrudedRectangle(name, 200, 100, 1500, ifcType: "IFCWALL");
            wall.TypeProduct = type;
            if (name == "Direct") wall.Material = steel;
        }
        var model = IfcModel.Open(new StringReader(source.ToStepString()));
        var walls = model.AllElements.ToDictionary(wall => wall.Name);
        Assert.Same(walls["Direct"].AssignedMaterial, walls["Inherited"].AssignedMaterial);
        walls["Detached"].TypeProduct = null;
        walls["Edited occurrence"].Material = walls["Edited occurrence"].AssignedMaterial;
        Assert.Single(model.TypeProducts).Material = clear ? null : new() { Name = "Wood" };

        foreach (var candidate in new[] { model, IfcPatch.Extract(model, _ => true), IfcPatch.Merge([model]) })
        {
            string text = candidate.ToStepString();
            for (int save = 0; save < 2; save++)
            {
                var step = StepReader.Read(new StringReader(text));
                int typeId = Assert.Single(step.OfType("IFCWALLTYPE")).Id;
                Assert.Equal(clear ? null : "Wood", DirectMaterial(typeId));
                int inherited = step.OfType("IFCWALL").Single(w => w.GetString(2) == "Inherited").Id;
                Assert.Equal(typeId, Assert.Single(step.OfType("IFCRELDEFINESBYTYPE"), r => r.GetRefList(4).Contains(inherited)).GetRef(5));
                Assert.Null(DirectMaterial(inherited));
                foreach (var wall in step.OfType("IFCWALL").Where(w => w.Id != inherited))
                    Assert.Equal("Steel", DirectMaterial(wall.Id));
                var reopened = IfcModel.Open(new StringReader(text));
                Assert.Equal(clear ? null : "Wood", reopened.AllElements.Single(w => w.Name == "Inherited").AssignedMaterial?.Name);
                if (save == 0) text = reopened.ToStepString();

                string? DirectMaterial(int id) => step.OfType("IFCRELASSOCIATESMATERIAL").SingleOrDefault(r => r.GetRefList(4).Contains(id)) is { } relation
                    ? step.Find(relation.GetRef(5))!.GetString(0) : null;
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_DoesNotBakeInheritedMaterialIntoAnUnstyledBody(bool clear)
    {
        var seed = IfcModel.Create("Type appearance", IfcSchema.Ifc4);
        var steel = new IfcMaterial { Name = "Steel", R = 1, G = 0, B = 0 };
        var paint = new IfcMaterial { Name = "Paint", R = 0, G = 1, B = 0 };
        var type = new IfcTypeProduct { IfcType = "IFCWALLTYPE", Name = "Wall type", Material = steel };
        foreach (string name in new[] { "Inherited", "Painted", "Direct", "Detached", "Incompatible" })
        {
            var wall = seed.AddExtrudedRectangle(name, 200, 100, 1500, ifcType: "IFCWALL");
            wall.TypeProduct = type;
            if (name == "Direct") wall.Material = steel;
            if (name == "Painted") wall.SurfaceMaterial = paint;
        }
        string source = seed.ToStepString();
        var input = StepReader.Read(new StringReader(source));
        // Keep Steel's material definition representation but strip its body style from the direct control.
        var directStyle = Assert.Single(input.OfType("IFCSTYLEDITEM"), s => s.GetRef(0) is not null && s.GetString(2) == "Steel");
        source = source.Replace($"#{directStyle.Id}={directStyle.Type}({directStyle.RawArgs});", "", StringComparison.Ordinal);
        var model = IfcModel.Open(new StringReader(source));
        var walls = model.AllElements.ToDictionary(wall => wall.Name);
        Assert.Null(walls["Inherited"].SurfaceMaterial);
        Assert.Equal(1, walls["Inherited"].GetEffectiveMaterial()!.R);
        walls["Detached"].TypeProduct = null;
        walls["Incompatible"].TypeProduct = new() { IfcType = "IFCBEAMTYPE", Name = "Beam type" };
        Assert.Single(model.TypeProducts).Material = clear ? null : new() { Name = "Wood", R = 0, G = 0, B = 1 };

        string saved = model.ToStepString();
        for (int save = 0; save < 2; save++)
        {
            var step = StepReader.Read(new StringReader(saved));
            var inherited = Assert.Single(step.OfType("IFCWALL"), w => w.GetString(2) == "Inherited");
            var shape = step.Find(inherited.GetRef(6))!;
            var body = step.Find(Assert.Single(shape.GetRefList(2)))!;
            int item = Assert.Single(body.GetRefList(3));
            Assert.DoesNotContain(step.OfType("IFCSTYLEDITEM"), s => s.GetRef(0) == item);
            var reopened = IfcModel.Open(new StringReader(saved));
            var actual = reopened.AllElements.ToDictionary(wall => wall.Name);
            Assert.NotNull(actual["Inherited"].TypeProduct);
            Assert.Equal(clear ? null : 1d, actual["Inherited"].GetEffectiveMaterial()?.B);
            Assert.Equal(1, actual["Painted"].SurfaceMaterial!.G);
            Assert.Equal(1, actual["Direct"].GetEffectiveMaterial()!.R);
            Assert.Equal(1, actual["Detached"].GetEffectiveMaterial()!.R);
            Assert.Null(actual["Incompatible"].TypeProduct);
            Assert.Equal(1, actual["Incompatible"].GetEffectiveMaterial()!.R);
            if (save == 0) saved = reopened.ToStepString();
        }
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    [InlineData(true, true, true, true)]
    public void Save_Ifc4KeepsDirectLayerOverrideWhenThicknessCannotBeNormalized(bool overflow, bool hasMaterial, bool typeHasMaterial, bool twoLayers = false)
    {
        var seed = IfcModel.Create("Direct layer override", IfcSchema.Ifc4);
        seed.LengthUnit = IfcLengthUnit.Metre;
        var wall = seed.AddExtrudedRectangle("Wall", 0.2, 0.1, 1.5, ifcType: "IFCWALL");
        wall.TypeProduct = new() { IfcType = "IFCWALLTYPE", Name = "Wall type", Material = typeHasMaterial ? new() { Name = "Steel" } : null };
        var layer = new IfcMaterialLayer(new() { Name = "Wood" }, 0.25, isVentilated: !hasMaterial) { MaterialOmitted = !hasMaterial };
        var layers = new IfcMaterialLayerSet("Direct layers", [layer]);
        if (twoLayers) layers.Layers.Add(new(new() { Name = "Brick" }, 0.125));
        wall.MaterialLayerSet = new(layers) { IsBareSet = true };
        string source = seed.ToStepString().Replace(".LENGTHUNIT.,$,.METRE.", ".LENGTHUNIT.,.KILO.,.METRE.", StringComparison.Ordinal);
        var inputLayers = StepReader.Read(new StringReader(source)).OfType("IFCMATERIALLAYER").ToArray();
        if (overflow)
            foreach (var inputLayer in inputLayers)
                source = source.Replace($"#{inputLayer.Id}={inputLayer.Type}({inputLayer.RawArgs});",
                    $"#{inputLayer.Id}={inputLayer.Type}({inputLayer.GetRaw(0) ?? "$"},1.E+308,{string.Join(',', inputLayer.Arguments.Skip(2))});", StringComparison.Ordinal);
        var model = IfcModel.Open(new StringReader(source));
        Assert.Equal(IfcLengthUnit.Metre, model.LengthUnit);
        Assert.Equal(overflow ? 0 : 1, Assert.Single(model.AllElements).MaterialLayerSet!.ForLayerSet.Layers.Count);
        var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        target.LengthUnit = IfcLengthUnit.Millimetre;
        foreach (var candidate in new[] { model, IfcPatch.Extract(model, _ => true), IfcPatch.Merge([target, model]) })
        {
            string saved = candidate.ToStepString();
            if (overflow) Assert.Contains(candidate.SaveWarnings, warning => inputLayers.All(layer => warning.Contains($"#{layer.Id}", StringComparison.Ordinal)));
            for (int save = 0; save < 2; save++)
            {
                var step = StepReader.Read(new StringReader(saved));
                int typeId = Assert.Single(step.OfType("IFCWALLTYPE")).Id;
                if (typeHasMaterial) Assert.Equal("Steel", MaterialTarget(step, typeId).GetString(0));
                int wallId = Assert.Single(step.OfType("IFCWALL")).Id;
                Assert.Equal(typeId, Assert.Single(step.OfType("IFCRELDEFINESBYTYPE"), r => r.GetRefList(4).Contains(wallId)).GetRef(5));
                if (overflow && !hasMaterial && !typeHasMaterial)
                    Assert.DoesNotContain(step.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(wallId));
                else
                {
                    var assignment = MaterialTarget(step, wallId);
                    if (!overflow)
                    {
                        Assert.Equal("IFCMATERIALLAYERSET", assignment.Type);
                        var writtenLayer = step.Find(Assert.Single(assignment.GetRefList(0)))!;
                        Assert.Equal(hasMaterial ? "Wood" : null, step.Find(writtenLayer.GetRef(0))?.GetString(0));
                        Assert.Equal(candidate.LengthUnit == IfcLengthUnit.Metre ? 250 : 250000, writtenLayer.GetReal(1));
                    }
                    else if (twoLayers)
                    {
                        Assert.Equal("IFCMATERIALCONSTITUENTSET", assignment.Type);
                        Assert.Equal(["Wood", "Brick"], assignment.GetRefList(2).Select(id => step.Find(step.Find(id)!.GetRef(2))!.GetString(0)));
                    }
                    else if (hasMaterial)
                    {
                        Assert.Equal("IFCMATERIAL", assignment.Type);
                        Assert.Equal("Wood", assignment.GetString(0));
                    }
                    else
                    {
                        Assert.Equal("IFCMATERIALCONSTITUENTSET", assignment.Type);
                        Assert.Null(assignment.GetRaw(2));
                    }
                }
                var reopened = IfcModel.Open(new StringReader(saved));
                Assert.Equal(overflow && hasMaterial && !twoLayers ? "Wood" : null, Assert.Single(reopened.AllElements).AssignedMaterial?.Name);
                if (save == 0) saved = reopened.ToStepString();
            }
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4, false, false)]
    [InlineData(IfcSchema.Ifc4, false, true)]
    [InlineData(IfcSchema.Ifc4, true, false)]
    [InlineData(IfcSchema.Ifc4, true, true)]
    [InlineData(IfcSchema.Ifc2x3, false, false)]
    [InlineData(IfcSchema.Ifc2x3, false, true)]
    public void Save_AnotherSetOnAnInheritedUsageOverridesOnlyThatOccurrence(IfcSchema schema, bool profiles, bool editType)
    {
        var source = IfcModel.Create("Replaced occurrence set", schema);
        source.LengthUnit = IfcLengthUnit.Metre;
        string occurrenceClass = profiles ? "IFCBEAM" : "IFCWALL";
        var type = new IfcTypeProduct { IfcType = occurrenceClass + "TYPE", Name = "Shared type" };
        SetTypeSet(type, "Steel");
        foreach (string name in new[] { "Overridden", "Inherited" })
            source.AddExtrudedRectangle(name, 0.2, 0.1, 1.5, ifcType: occurrenceClass).TypeProduct = type;
        string imported = source.ToStepString();
        string inheritedName = editType ? "Oak" : "Steel";
        Func<IfcModel, IfcModel>[] copies =
        [
            model => model,
            model => IfcPatch.Extract(model, _ => true),
            model => IfcPatch.Merge([model]),
            model =>
            {
                var target = IfcModel.Create("Millimetres", schema);
                target.LengthUnit = IfcLengthUnit.Millimetre;
                return IfcPatch.Merge([target, model]);
            },
            model =>
            {
                IfcPatch.ScaleModel(model, 1000);
                model.LengthUnit = IfcLengthUnit.Millimetre;
                return model;
            },
        ];

        // The set is replaced either before or after the model is copied or converted to another unit
        foreach (var copy in copies)
        {
            foreach (bool replaceFirst in new[] { true, false })
            {
                using var reader = new StringReader(imported);
                var model = IfcModel.Open(reader);
                if (replaceFirst) Replace(model);
                var candidate = copy(model);
                if (!replaceFirst) Replace(candidate);

                string text = candidate.ToStepString();
                for (int save = 0; save < 2; save++)
                {
                    using var writtenReader = new StringReader(text);
                    var step = StepReader.Read(writtenReader);
                    var walls = step.OfType(occurrenceClass).ToDictionary(wall => wall.GetString(2)!, wall => wall.Id);
                    Assert.Equal("Wood set", DirectSetName(step, walls["Overridden"]));
                    Assert.Null(DirectSetName(step, walls["Inherited"]));
                    Assert.Equal(inheritedName + " set", DirectSetName(step, Assert.Single(step.OfType(occurrenceClass + "TYPE")).Id));

                    using var reopenedReader = new StringReader(text);
                    var reopened = IfcModel.Open(reopenedReader);
                    var sets = reopened.AllElements.ToDictionary(element => element.Name, element => profiles
                        ? element.MaterialProfileSet!.ForProfileSet.Name : element.MaterialLayerSet!.ForLayerSet.LayerSetName);
                    Assert.Equal("Wood set", sets["Overridden"]);
                    Assert.Equal(inheritedName + " set", sets["Inherited"]);
                    if (save == 0) text = reopened.ToStepString();
                }
            }
        }

        void Replace(IfcModel model)
        {
            var overridden = model.AllElements.Single(element => element.Name == "Overridden");
            var replacement = new IfcTypeProduct { Name = "Replacement" };
            SetTypeSet(replacement, "Wood");
            if (profiles) overridden.MaterialProfileSet!.ForProfileSet = replacement.MaterialProfileSet!;
            else overridden.MaterialLayerSet!.ForLayerSet = replacement.MaterialLayerSet!;
            if (editType) SetTypeSet(overridden.TypeProduct!, "Oak");
        }

        void SetTypeSet(IfcTypeProduct target, string material)
        {
            var value = new IfcMaterial { Name = material };
            if (profiles) target.MaterialProfileSet = new(material + " set", [new(new IfcRectangleProfileDef(0.2, 0.1), value)]);
            else target.MaterialLayerSet = new(material + " set", [new(value, 0.1)]);
        }

        string? DirectSetName(StepFile step, int id) =>
            step.OfType("IFCRELASSOCIATESMATERIAL").SingleOrDefault(r => r.GetRefList(4).Contains(id)) is { } relation
                ? step.Find(relation.GetRef(5))!.GetString(profiles ? 0 : 1) : null;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_Ifc4KeepsAnImportedOrderedMaterialListOnBothTargets(bool editOccurrenceDetails)
    {
        var model = IfcModel.Create("Ordered materials", IfcSchema.Ifc4);
        var wall = model.AddExtrudedRectangle("Wall", 200, 100, 1500, ifcType: "IFCWALL");
        var set = new IfcMaterialConstituentSet();
        set.Constituents.Add(new() { Material = new() { Name = "Zinc" } });
        set.Constituents.Add(new() { Material = new() { Name = "Aluminium" } });
        wall.MaterialConstituentSet = set;
        wall.TypeProduct = new IfcTypeProduct { IfcType = "IFCWALLTYPE", Name = "Wall type", MaterialConstituentSet = set };
        string source = model.ToStepString();
        var step = StepReader.Read(new StringReader(source));
        var original = Assert.Single(step.OfType("IFCMATERIALCONSTITUENTSET"));
        var members = original.GetRefList(2).Select(id => step.Find(id)!).ToArray();
        source = source.Replace($"#{original.Id}={original.Type}({original.RawArgs});",
            $"#{original.Id}=IFCMATERIALLIST(({string.Join(',', members.Select(m => m.GetRaw(2)))}));", StringComparison.Ordinal);
        foreach (var member in members)
            source = source.Replace($"#{member.Id}={member.Type}({member.RawArgs});", "", StringComparison.Ordinal);

        var imported = IfcModel.Open(new StringReader(source));
        if (editOccurrenceDetails)
            Assert.Single(imported.AllElements).MaterialConstituentSet!.Constituents[0].Category = "Outer finish";
        foreach (var candidate in new[] { imported, IfcPatch.Merge([imported]) })
        {
            string text = candidate.ToStepString();
            for (int save = 0; save < 2; save++)
            {
                var written = StepReader.Read(new StringReader(text));
                var typeList = MaterialTarget(written, Assert.Single(written.OfType("IFCWALLTYPE")).Id);
                Assert.Equal("IFCMATERIALLIST", typeList.Type);
                Assert.Equal(["Zinc", "Aluminium"], typeList.GetRefList(0).Select(id => written.Find(id)!.GetString(0)));
                var occurrence = MaterialTarget(written, Assert.Single(written.OfType("IFCWALL")).Id);
                if (editOccurrenceDetails)
                {
                    Assert.Equal("IFCMATERIALCONSTITUENTSET", occurrence.Type);
                    var outer = Assert.Single(occurrence.GetRefList(2).Select(id => written.Find(id)), m => m?.GetString(4) == "Outer finish");
                    Assert.Equal("Zinc", written.Find(outer!.GetRef(2))!.GetString(0));
                }
                else Assert.Equal(typeList.Id, occurrence.Id);
                if (save == 0) text = IfcModel.Open(new StringReader(text)).ToStepString();
            }
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4, false, false)]
    [InlineData(IfcSchema.Ifc4, false, true)]
    [InlineData(IfcSchema.Ifc4, true, true)]
    [InlineData(IfcSchema.Ifc2x3, false, false)]
    [InlineData(IfcSchema.Ifc2x3, false, true)]
    [InlineData(IfcSchema.Ifc2x3, true, true)]
    public void Save_PreservesReadableTypeLayersWhenOneCannotBeNormalized(IfcSchema schema, bool sourceUsesUsage, bool overflow)
    {
        var seed = IfcModel.Create("Type layer normalization", IfcSchema.Ifc4);
        seed.LengthUnit = IfcLengthUnit.Metre;
        var wall = seed.AddExtrudedRectangle("Wall", 0.2, 0.1, 1.5, ifcType: "IFCWALL");
        wall.TypeProduct = new()
        {
            IfcType = "IFCWALLTYPE", Name = "Wall type",
            MaterialLayerSet = new("Type layers", [new(new() { Name = "Wood" }, 0.125), new(new() { Name = "Brick" }, 0.25)]),
        };
        string source = seed.ToStepString().Replace(".LENGTHUNIT.,$,.METRE.", ".LENGTHUNIT.,.KILO.,.METRE.", StringComparison.Ordinal);
        var input = StepReader.Read(new StringReader(source));
        var inputSet = Assert.Single(input.OfType("IFCMATERIALLAYERSET"));
        var inputLayer = input.Find(inputSet.GetRefList(0)[0])!;
        if (overflow)
            source = source.Replace($"#{inputLayer.Id}={inputLayer.Type}({inputLayer.RawArgs});",
                $"#{inputLayer.Id}={inputLayer.Type}({inputLayer.GetRaw(0)},1.E+308,{string.Join(',', inputLayer.Arguments.Skip(2))});", StringComparison.Ordinal);
        // Also accept a legacy association to a usage, but never write the usage against the type.
        if (sourceUsesUsage)
        {
            int usageId = inputSet.Id + 1000;
            var association = Assert.Single(input.OfType("IFCRELASSOCIATESMATERIAL"));
            source = source.Replace($"#{association.Id}={association.Type}({association.RawArgs});",
                $"#{usageId}=IFCMATERIALLAYERSETUSAGE(#{inputSet.Id},.AXIS2.,.POSITIVE.,0.,$);\n" +
                $"#{association.Id}={association.Type}({string.Join(',', association.Arguments.Take(5))},#{usageId});", StringComparison.Ordinal);
        }
        var model = IfcModel.Open(new StringReader(source));
        Assert.Equal(IfcLengthUnit.Metre, model.LengthUnit);
        string[] expected = overflow ? ["Brick"] : ["Wood", "Brick"];
        Assert.Equal(expected, Assert.Single(model.AllElements).MaterialLayerSet?.ForLayerSet.Layers.Select(l => l.Material.Name));
        if (schema == IfcSchema.Ifc2x3)
        {
            var target = IfcModel.Create("IFC2x3 metres", schema);
            target.LengthUnit = IfcLengthUnit.Metre;
            model = IfcPatch.Merge([target, model]);
        }
        string saved = model.ToStepString();
        if (overflow) Assert.Contains(model.SaveWarnings, warning => warning.Contains($"#{inputLayer.Id}", StringComparison.Ordinal));
        for (int save = 0; save < 2; save++)
        {
            var step = StepReader.Read(new StringReader(saved));
            var occurrence = Assert.Single(step.OfType("IFCWALL"));
            int typeId = Assert.Single(step.OfType("IFCRELDEFINESBYTYPE"), r => r.GetRefList(4).Contains(occurrence.Id)).GetRef(5)!.Value;
            Assert.Equal("IFCWALLTYPE", step.Find(typeId)!.Type);
            Assert.DoesNotContain(step.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(occurrence.Id));
            var set = MaterialTarget(step, typeId);
            Assert.Equal("IFCMATERIALLAYERSET", set.Type);
            var layers = set.GetRefList(0).Select(id => step.Find(id)!).ToArray();
            Assert.Equal(expected, layers.Select(l => step.Find(l.GetRef(0))!.GetString(0)));
            Assert.Equal(250, layers[^1].GetReal(1));
            var reopened = IfcModel.Open(new StringReader(saved));
            Assert.Equal(expected, Assert.Single(reopened.AllElements).MaterialLayerSet?.ForLayerSet.Layers.Select(l => l.Material.Name));
            if (save == 0) saved = reopened.ToStepString();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_PreservesTypeCenterlineProfileWithPrintSeparators(bool decorate)
    {
        var model = IfcModel.Create("Centerline profile", IfcSchema.Ifc4);
        var centerline = new IfcCenterLineProfileDef([new(0, 0, 0), new(100, 0, 0), new(100, 80, 0)], 5);
        var set = new IfcMaterialProfileSet("Bent strip", [new IfcMaterialProfile(centerline, new IfcMaterial { Name = "Steel" })]);
        model.TypeProducts.Add(new IfcTypeProduct { Name = "Strip type", IfcType = "IFCBEAMTYPE", MaterialProfileSet = set });
        string source = model.ToStepString();
        var step = StepReader.Read(new StringReader(source));
        var polyline = Assert.Single(step.OfType("IFCPOLYLINE"));
        if (decorate)
        {
            var points = polyline.GetRefList(0);
            string record = $"#{polyline.Id}=IFCPOLYLINE({polyline.RawArgs});";
            Assert.Contains(record, source);
            source = source.Replace(record,
                $"#{polyline.Id}=IFCPOLYLINE((#{points[0]},\\N\\#{points[1]},#{points[2]}));", StringComparison.Ordinal);
        }

        var reopened = IfcModel.Open(new StringReader(source));
        var written = StepReader.Read(new StringReader(reopened.ToStepString()));
        var writtenSet = MaterialTarget(written, Assert.Single(written.OfType("IFCBEAMTYPE")).Id);
        Assert.Equal("IFCMATERIALPROFILESET", writtenSet.Type);
        Assert.Equal("Bent strip", writtenSet.GetString(0));
        var member = written.Find(Assert.Single(writtenSet.GetRefList(2)))!;
        var profile = written.Find(member.GetRef(3))!;
        Assert.Equal("IFCCENTERLINEPROFILEDEF", profile.Type);
        Assert.Equal(5, profile.GetReal(3));
        Assert.Equal(3, written.Find(profile.GetRef(2))!.GetRefList(0).Count);
    }
}
