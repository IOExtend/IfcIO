using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class TypeProfilePreservationTests
{
    [Fact]
    public void ScaleModel_WarnsAboutUnscaledMaterialLengths_WhileMergeConvertsThem()
    {
        var source = IfcModel.Create("Millimetre sections", IfcSchema.Ifc4);
        var beam = source.AddExtrudedRectangle("Beam", 200, 100, 1500, ifcType: "IFCBEAM");
        var type = source.GetOrCreateType("Beam type", "IFCBEAMTYPE");
        type.MaterialProfileSet = new IfcMaterialProfileSet("Section", [new(beam.Solid!.Profile, new() { Name = "Steel" })]);
        beam.TypeProduct = type;
        string input = source.ToStepString();
        var model = Open(input);

        var metreTarget = IfcModel.Create("Metre sections", IfcSchema.Ifc4);
        metreTarget.LengthUnit = IfcLengthUnit.Metre;
        var merged = IfcPatch.Merge([metreTarget, model]);
        foreach (var output in Twice(merged))
        {
            var project = Assert.Single(output.OfType("IFCPROJECT"));
            var units = output.Find(project.GetRef(8))!;
            var length = Assert.Single(units.GetRefList(0).Select(id => output.Find(id)!), unit => unit.GetRaw(1) == ".LENGTHUNIT.");
            Assert.Equal(".METRE.", length.GetRaw(3));
            Assert.Null(length.GetRaw(2));
            var profile = AssignedProfile(output, Assert.Single(output.OfType("IFCBEAMTYPE")));
            Assert.Equal(profile.Id, Assert.Single(output.OfType("IFCEXTRUDEDAREASOLID")).GetRef(0));
            Assert.Equal((0.2, 0.1), (profile.GetReal(3), profile.GetReal(4)));
        }
        Assert.DoesNotContain(merged.SaveWarnings, warning => warning.Contains("ScaleModel", StringComparison.Ordinal));

        IfcPatch.ScaleModel(model, 0.001);
        model.LengthUnit = IfcLengthUnit.Metre;
        var scaled = Parse(model.ToStepString());
        var retained = AssignedProfile(scaled, Assert.Single(scaled.OfType("IFCBEAMTYPE")));
        var body = scaled.Find(Assert.Single(scaled.OfType("IFCEXTRUDEDAREASOLID")).GetRef(0))!;
        Assert.Equal((200.0, 100.0), (retained.GetReal(3), retained.GetReal(4)));
        Assert.Equal((0.2, 0.1), (body.GetReal(3), body.GetReal(4)));
        Assert.Contains(model.SaveWarnings, warning => warning.Contains("ScaleModel", StringComparison.Ordinal)
            && warning.Contains("material", StringComparison.Ordinal) && warning.Contains("Merge", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("type profile set")]
    [InlineData("type layer set")]
    [InlineData("occurrence profile set")]
    [InlineData("occurrence layer set")]
    public void ExtractAndMerge_KeepTheScaleWarningWithTheMaterialLengths(string assignment)
    {
        var model = IfcModel.Create("Millimetre sections", IfcSchema.Ifc4);
        var beam = model.AddExtrudedRectangle("Beam", 200, 100, 1500, ifcType: "IFCBEAM");
        model.AddExtrudedRectangle("Plain", 200, 100, 1500, ifcType: "IFCBEAM");
        var steel = new IfcMaterial { Name = "Steel" };
        var profiles = new IfcMaterialProfileSet("Section", [new(beam.Solid!.Profile, steel)]);
        var layers = new IfcMaterialLayerSet("Build-up", [new IfcMaterialLayer(steel, 20)]);
        if (assignment.StartsWith("type", StringComparison.Ordinal))
        {
            var type = model.GetOrCreateType("Beam type", "IFCBEAMTYPE");
            if (assignment == "type profile set") type.MaterialProfileSet = profiles;
            else type.MaterialLayerSet = layers;
            beam.TypeProduct = type;
        }
        else if (assignment == "occurrence profile set") beam.MaterialProfileSet = new IfcMaterialProfileSetUsage(profiles);
        else beam.MaterialLayerSet = new IfcMaterialLayerSetUsage(layers);
        var unscaled = IfcPatch.Extract(model, element => element.Name == "Beam");
        unscaled.ToStepString();
        Assert.DoesNotContain(unscaled.SaveWarnings, warning => warning.Contains("ScaleModel", StringComparison.Ordinal));
        IfcPatch.ScaleModel(model, 0.001);
        model.LengthUnit = IfcLengthUnit.Metre;

        var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        var extracted = IfcPatch.Extract(model, element => element.Name == "Beam");
        foreach (var copy in new[]
        {
            extracted,
            IfcPatch.Merge([target, model]),
            IfcPatch.Merge([model, target]),
            IfcPatch.Extract(extracted, _ => true),
            IfcPatch.Merge([target, extracted]),
        })
        {
            var step = Parse(copy.ToStepString());
            if (assignment.EndsWith("profile set", StringComparison.Ordinal))
                Assert.Single(copy.SaveWarnings, warning => warning.Contains("ScaleModel", StringComparison.Ordinal));
            else
            {
                Assert.DoesNotContain(copy.SaveWarnings, warning => warning.Contains("ScaleModel", StringComparison.Ordinal));
                Assert.Equal(copy.LengthUnit == IfcLengthUnit.Metre ? 0.02 : 20,
                    Assert.Single(step.OfType("IFCMATERIALLAYER")).GetReal(1));
            }
        }

        var plain = IfcPatch.Extract(model, element => element.Name == "Plain");
        plain.ToStepString();
        Assert.DoesNotContain(plain.SaveWarnings, warning => warning.Contains("ScaleModel", StringComparison.Ordinal));
    }

    [Fact]
    public void Merge_KeepsTheScaleWarningOnlyForTheCatalogueItKeeps()
    {
        var steel = new IfcMaterial { Name = "Steel" };
        // A merge keeps unused types, but not the model's own list of sets.
        var profiles = new IfcMaterialProfileSet("Section", [new(new IfcRectangleProfileDef(200, 100), steel)]);
        var typed = IfcModel.Create("Catalogue types", IfcSchema.Ifc4);
        typed.GetOrCreateType("Beam type", "IFCBEAMTYPE").MaterialProfileSet = profiles;
        var untyped = IfcModel.Create("Catalogue sets", IfcSchema.Ifc4);
        untyped.MaterialProfileSets.Add(profiles);
        untyped.AddExtrudedRectangle("Beam", 200, 100, 1500, ifcType: "IFCBEAM");
        IfcPatch.ScaleModel(typed, 0.001);
        IfcPatch.ScaleModel(untyped, 0.001);

        var kept = IfcPatch.Merge([IfcModel.Create("Millimetres", IfcSchema.Ifc4), typed]);
        kept.ToStepString();
        Assert.Single(kept.SaveWarnings, warning => warning.Contains("ScaleModel", StringComparison.Ordinal));

        var other = IfcModel.Create("Unscaled", IfcSchema.Ifc4);
        var type = other.GetOrCreateType("Wall type", "IFCWALLTYPE");
        type.MaterialProfileSet = profiles;
        other.AddExtrudedRectangle("Wall", 1000, 20, 300, ifcType: "IFCWALL").TypeProduct = type;
        var dropped = IfcPatch.Merge([untyped, other]);
        dropped.ToStepString();
        Assert.DoesNotContain(dropped.SaveWarnings, warning => warning.Contains("ScaleModel", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Save_SharesOnlyTheOriginalUnchangedSweptProfile(bool merge, bool shared)
    {
        string source = Source();
        var step = Parse(source);
        var sweep = Assert.Single(step.OfType("IFCEXTRUDEDAREASOLID"));
        var materialProfile = AssignedProfile(step, Assert.Single(step.OfType("IFCBEAMTYPE")));
        var bodyProfile = step.Find(sweep.GetRef(0))!;
        if (!shared)
            source = Replace(source, bodyProfile, materialProfile.Type, materialProfile.RawArgs);
        else
        {
            var member = Assert.Single(step.OfType("IFCMATERIALPROFILE"));
            if (bodyProfile.Id != materialProfile.Id)
            {
                source = Replace(source, bodyProfile, materialProfile.Type, materialProfile.RawArgs);
                source = Replace(source, member, member.Type, string.Join(",", member.Arguments.Select(
                    (argument, index) => index == 3 ? $"#{bodyProfile.Id}" : argument)));
            }
        }
        var model = Open(source);
        IfcModel Candidate() => merge ? IfcPatch.Merge([IfcModel.Create("Millimetres", IfcSchema.Ifc4), model]) : model;
        foreach (var output in Twice(Candidate()))
        {
            var section = AssignedProfile(output, Assert.Single(output.OfType("IFCBEAMTYPE")));
            Assert.Equal(shared, section.Id == Assert.Single(output.OfType("IFCEXTRUDEDAREASOLID")).GetRef(0));
            CheckRectangle(output, Assert.Single(output.OfType("IFCBEAMTYPE")), merge ? 1000 : 1, rotated: false);
        }
        if (shared)
        {
            if (merge)
            {
                var repeated = IfcPatch.Merge([IfcModel.Create("Millimetres", IfcSchema.Ifc4), model, Open(source)]);
                var output = Parse(repeated.ToStepString());
                int profileId = AssignedProfile(output, Assert.Single(output.OfType("IFCBEAMTYPE"))).Id;
                var sweeps = output.OfType("IFCEXTRUDEDAREASOLID").ToArray();
                Assert.Equal(2, sweeps.Length);
                Assert.All(sweeps, sweep => Assert.Equal(profileId, sweep.GetRef(0)));
            }
            Assert.IsType<IfcRectangleProfileDef>(Assert.Single(model.AllElements).Solid!.Profile).XDim = 0.25;
            var resized = Candidate();
            var saved = Parse(resized.ToStepString());
            Assert.Contains(resized.SaveWarnings, warning => warning.Contains("without a shared swept profile"));
            Assert.NotEqual(AssignedProfile(saved, Assert.Single(saved.OfType("IFCBEAMTYPE"))).Id,
                Assert.Single(saved.OfType("IFCEXTRUDEDAREASOLID")).GetRef(0));
            Assert.Single(model.AllElements).Solid!.Profile = new IfcRectangleProfileDef(0.3, 0.1);
            var edited = Parse(Candidate().ToStepString());
            var writtenSweep = Assert.Single(edited.OfType("IFCEXTRUDEDAREASOLID"));
            Assert.NotEqual(AssignedProfile(edited, Assert.Single(edited.OfType("IFCBEAMTYPE"))).Id, writtenSweep.GetRef(0));
            Assert.Equal(merge ? 300 : 0.3, edited.Find(writtenSweep.GetRef(0))!.GetReal(3));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_KeepsCompositeTypeProfileMembersAndReportsTheMeshedBody(bool merge)
    {
        string input = Source(withSibling: true);
        var step = Parse(input);
        var type = Assert.Single(step.OfType("IFCBEAMTYPE"));
        var set = Target(step, type);
        var sweep = Assert.Single(step.OfType("IFCEXTRUDEDAREASOLID"));
        int id = step.Entities.Keys.Max() + 1;
        var profiles = set.GetRefList(2).Select(member => step.Find(member)!.GetRef(3)).ToArray();
        input = Replace(input, set, set.Type, $"{string.Join(",", set.Arguments.Take(3))},#{id}");
        input = Replace(input, sweep, sweep.Type, $"#{id},{string.Join(",", sweep.Arguments.Skip(1))}");
        input = Append(input, $"#{id}=IFCCOMPOSITEPROFILEDEF(.AREA.,'Twin section',(#{profiles[0]},#{profiles[1]}),'Twin');");

        var source = Open(input);
        var bounds = Assert.Single(source.AllElements).Mesh!.BoundingBox;
        var model = merge ? IfcPatch.Merge([IfcModel.Create("Millimetres", IfcSchema.Ifc4), source]) : source;
        double scale = merge ? 1000 : 1;
        for (int save = 0; save < 2; save++)
        {
            string output = model.ToStepString();
            var saved = Parse(output);
            var writtenSet = Target(saved, Assert.Single(saved.OfType("IFCBEAMTYPE")));
            var composite = saved.Find(writtenSet.GetRef(3));
            Assert.NotNull(composite);
            Assert.Equal("IFCCOMPOSITEPROFILEDEF", composite.Type);
            Assert.Equal(("Twin section", "Twin"), (composite.GetString(1), composite.GetString(3)));
            Assert.Equal(writtenSet.GetRefList(2).Select(member => saved.Find(member)!.GetRef(3)!.Value), composite.GetRefList(2));
            Assert.Equal(writtenSet.Id, Target(saved, Assert.Single(saved.OfType("IFCBEAM"))).GetRef(0));
            Assert.Contains(model.SaveWarnings, w => w.Contains("'Beam'") && w.Contains("composite profile") && w.Contains("mesh"));
            model = Open(output);
            var actual = Assert.Single(model.AllElements).Mesh!.BoundingBox;
            Assert.Equal(bounds.Min * scale, actual.Min);
            Assert.Equal(bounds.Max * scale, actual.Max);
        }
    }

    [Theory]
    [InlineData("unsupported boundary")]
    [InlineData("zero width")]
    public void Save_ReducesAnIncompleteMaterialProfileSetIncludingItsWritableSibling(string defect)
    {
        string input = Source(withSibling: true);
        var step = Parse(input);
        var profile = AssignedProfile(step, Assert.Single(step.OfType("IFCBEAMTYPE")));
        int pos = profile.GetRef(2)!.Value;
        int extra = step.Entities.Keys.Max() + 1;
        if (defect == "unsupported boundary")
        {
            input = Replace(input, profile, "IFCARBITRARYCLOSEDPROFILEDEF", $".AREA.,'Unsupported outline',#{extra}");
            input = Append(input, $"#{extra}=IFCBEZIERCURVE(2,(#{extra + 1},#{extra + 2},#{extra + 1}),.UNSPECIFIED.,.T.,.F.);\n" +
                $"#{extra + 1}=IFCCARTESIANPOINT((0.,0.));\n#{extra + 2}=IFCCARTESIANPOINT((1.,0.));");
        }
        else
            input = Replace(input, profile, profile.Type, $".AREA.,'Zero width',#{pos},0.,0.1");

        var imported = Open(input);
        var output = Parse(imported.ToStepString());
        Assert.Empty(output.OfType("IFCMATERIALPROFILESET"));
        var typeInventory = Target(output, Assert.Single(output.OfType("IFCBEAMTYPE")));
        Assert.Equal("IFCMATERIALCONSTITUENTSET", typeInventory.Type);
        Assert.Equal(2, typeInventory.GetRefList(2).Count);
        Assert.Equal(typeInventory.Id, Target(output, Assert.Single(output.OfType("IFCBEAM"))).Id);
        Assert.Contains(imported.SaveWarnings, w => w.Contains("Cross section") && w.Contains("unsupported"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_Ifc2x3RefusesToReplaceAMaterialFreeOverrideWithAnUnsupportedTypeMembersMaterial(bool layerOverride)
    {
        var model = IfcModel.Create("Type overrides", IfcSchema.Ifc4);
        var beam = model.AddExtrudedRectangle("Unassigned beam", 200, 100, 1500, ifcType: "IFCBEAM");
        beam.TypeProduct = new IfcTypeProduct
        {
            IfcType = "IFCBEAMTYPE", Name = "Copper beam type",
            MaterialProfileSet = new("Copper section", [new(new IfcRectangleProfileDef(200, 100), new IfcMaterial { Name = "Copper" })]),
        };
        if (layerOverride)
            beam.MaterialLayerSet = new(new IfcMaterialLayerSet("Material-free build-up",
                [new(new IfcMaterial { Name = "Unassigned" }, 0) { MaterialOmitted = true }])) { IsBareSet = true };
        else
            beam.MaterialProfileSet = new(new IfcMaterialProfileSet("Material-free section", [new(beam.Solid!.Profile)]));
        string input = model.ToStepString();
        var member = Assert.Single(Parse(input).OfType("IFCMATERIALPROFILE"), m => m.GetRef(2) is not null);
        var imported = Open(Replace(input, member, "IFCMATERIALPROFILEWITHOFFSETS", member.RawArgs + ",(0.,0.)"));
        imported.Schema = IfcSchema.Ifc2x3;
        using var destination = new MemoryStream();
        destination.WriteByte(42);

        var failure = Assert.Throws<InvalidDataException>(() => imported.Save(destination));

        Assert.Contains("Unassigned beam", failure.Message);
        Assert.Contains("inherit 'Copper' from type 'Copper beam type'", failure.Message);
        Assert.Equal(new byte[] { 42 }, destination.ToArray());
    }

    [Fact]
    public void Save_RetainsDecoratedRectangleDimensionsAndPlacement()
    {
        string source = Source();
        var step = Parse(source);
        var profile = AssignedProfile(step, Assert.Single(step.OfType("IFCBEAMTYPE")));
        var pos = step.Find(profile.GetRef(2))!;
        var point = step.Find(pos.GetRef(0))!;
        int direction = step.Entities.Keys.Max() + 1;
        string input = Replace(source, profile, profile.Type, $"\\N\\.AREA.,'Profile',\\F\\#{pos.Id}\\N\\,\\N\\0.2\\F\\,0.1");
        input = Replace(input, pos, pos.Type, $"\\N\\#{point.Id}\\F\\,\\F\\#{direction}\\N\\");
        input = Replace(input, point, point.Type, "\\F\\(\\N\\0.025\\F\\,-0.015)\\N\\");
        input = Append(input, $"#{direction}=IFCDIRECTION(\\F\\(0.,\\N\\1.\\F\\)\\N\\);");
        foreach (var output in Twice(Open(input)))
            CheckRectangle(output, Assert.Single(output.OfType("IFCBEAMTYPE")), 1, rotated: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_KeepsDecoratedClosedMaterialProfileAsAnExplicitPolyline(bool indexed)
    {
        string input = Source();
        var step = Parse(input);
        var profile = AssignedProfile(step, Assert.Single(step.OfType("IFCBEAMTYPE")));
        int id = step.Entities.Keys.Max() + 1;
        input = Replace(input, profile, "IFCARBITRARYCLOSEDPROFILEDEF", $".AREA.,$,{Decorate($"#{id}")}");
        input = indexed
            ? Append(input, $"#{id}=IFCINDEXEDPOLYCURVE({Decorate($"#{id + 1}")},({Decorate("IFCLINEINDEX((1,2,3,1))")}),{Decorate("$")});\n" +
                $"#{id + 1}=IFCCARTESIANPOINTLIST2D(({Decorate("(-0.1,0.)")},(0.1,0.),(0.,{Decorate("0.1")})));")
            : Append(input, $"#{id}=IFCPOLYLINE({Decorate($"(#{id + 1},{Decorate($"#{id + 2}")},#{id + 3},#{id + 1})")});\n" +
                $"#{id + 1}=IFCCARTESIANPOINT(({Decorate("-0.1")},0.));\n" +
                $"#{id + 2}=IFCCARTESIANPOINT((0.1,0.));\n#{id + 3}=IFCCARTESIANPOINT((0.,0.1));");
        foreach (var output in Twice(Open(input)))
        {
            var written = AssignedProfile(output, Assert.Single(output.OfType("IFCBEAMTYPE")));
            var boundary = output.Find(written.GetRef(2))!;
            Assert.Equal("IFCPOLYLINE", boundary.Type);
            var refs = boundary.GetRefList(0);
            Assert.Equal(refs[0], refs[^1]);
            Assert.Equal(["(-0.1,0.)", "(0.1,0.)", "(0.,0.1)", "(-0.1,0.)"], refs.Select(i => output.Find(i)!.GetRaw(0)));
        }

        static string Decorate(string token) => $"\\N\\{token}\\F\\";
    }

    [Fact]
    public void Merge_DoesNotCoalesceRotatedAndUnrotatedSectionsOfTheSameType()
    {
        string input = Source();
        var step = Parse(input);
        var profile = AssignedProfile(step, Assert.Single(step.OfType("IFCBEAMTYPE")));
        var pos = step.Find(profile.GetRef(2))!;
        int direction = step.Entities.Keys.Max() + 1;
        string rotated = Replace(input, pos, pos.Type, $"#{pos.GetRef(0)},#{direction}");
        rotated = Append(rotated, $"#{direction}=IFCDIRECTION((0.,1.));");
        var first = Open(input);
        var second = Open(rotated);
        Assert.Single(second.AllElements).Name = "Rotated beam";
        var target = IfcModel.Create("Millimetre target", IfcSchema.Ifc4);
        foreach (var output in Twice(IfcPatch.Merge([target, first, second])))
        {
            Assert.Equal(2, output.OfType("IFCBEAMTYPE").Count());
            foreach (var beam in output.OfType("IFCBEAM"))
            {
                var assignment = Assert.Single(output.OfType("IFCRELDEFINESBYTYPE"), r => r.GetRefList(4).Contains(beam.Id));
                var type = output.Find(assignment.GetRef(5))!;
                CheckRectangle(output, type, 1000, beam.GetString(2) == "Rotated beam");
                Assert.Equal(Target(output, type).Id, Target(output, beam).GetRef(0));
            }
        }
    }

    [Theory]
    [InlineData("$", null)]
    [InlineData("5", 5)]
    [InlineData("8", 8)]
    public void Merge_ConvertsProfileUsageExtentWithoutInventingCardinalAlignment(string cardinalToken, int? cardinal)
    {
        string input = Source();
        var usage = Assert.Single(Parse(input).OfType("IFCMATERIALPROFILESETUSAGE"));
        input = Replace(input, usage, usage.Type, $"#{usage.GetRef(0)},\\N\\{cardinalToken}\\F\\,\\F\\1.5\\N\\");
        var imported = Open(input);
        var target = IfcModel.Create("Millimetre target", IfcSchema.Ifc4);
        foreach (var output in Twice(IfcPatch.Merge([target, imported])))
        {
            var written = Target(output, Assert.Single(output.OfType("IFCBEAM")));
            Assert.Equal("IFCMATERIALPROFILESETUSAGE", written.Type);
            Assert.Equal(cardinal, written.GetInt(1));
            Assert.Equal(1500, written.GetReal(2));
        }
        Assert.Single(imported.AllElements).MaterialProfileSet!.CardinalPoint = 5;
        Assert.Equal(5, Assert.Single(Parse(imported.ToStepString()).OfType("IFCMATERIALPROFILESETUSAGE")).GetInt(1));
        // The unedited authored source has no reference extent.
        Assert.Null(Assert.Single(Parse(Open(Source()).ToStepString()).OfType("IFCMATERIALPROFILESETUSAGE")).GetReal(2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Merge_KeepsDistinctIfc4ProfileMemberAndMaterialMetadata(bool changeMaterial)
    {
        string input = Source();
        var step = Parse(input);
        var member = Assert.Single(step.OfType("IFCMATERIALPROFILE"));
        var material = step.Find(member.GetRef(2))!;
        input = Replace(input, member, member.Type, $"'Section','Member description',#{material.Id},#{member.GetRef(3)},90,'Load Bearing'");
        input = Replace(input, material, material.Type, "'Steel','Material description','Metal'");
        string other = changeMaterial ? input.Replace("'Metal'", "'Alloy'", StringComparison.Ordinal)
            : input.Replace("'Load Bearing'", "'Secondary'", StringComparison.Ordinal);
        var target = IfcModel.Create("Millimetre target", IfcSchema.Ifc4);
        foreach (var output in Twice(IfcPatch.Merge([target, Open(input), Open(other)])))
        {
            var types = output.OfType("IFCBEAMTYPE").ToArray();
            Assert.Equal(2, types.Length);
            foreach (var type in types)
            {
                var written = output.Find(Assert.Single(Target(output, type).GetRefList(2)))!;
                var writtenMaterial = output.Find(written.GetRef(2))!;
                Assert.Equal("Member description", written.GetString(1));
                Assert.Equal(90, written.GetInt(4));
                Assert.Equal("Material description", writtenMaterial.GetString(1));
                bool first = type.Id == types[0].Id;
                Assert.Equal(first || changeMaterial ? "Load Bearing" : "Secondary", written.GetString(5));
                Assert.Equal(first || !changeMaterial ? "Metal" : "Alloy", writtenMaterial.GetString(2));
            }
        }
    }

    private static string Source(bool withSibling = false)
    {
        var model = IfcModel.Create("Sections", IfcSchema.Ifc4);
        model.LengthUnit = IfcLengthUnit.Metre;
        var set = new IfcMaterialProfileSet("Cross section", [new(new IfcRectangleProfileDef(0.2, 0.1, new(0.025, -0.015, 0)), new() { Name = "Steel" }, "Section")]);
        if (withSibling) set.AddProfile(new IfcRectangleProfileDef(0.05, 0.05, new(0.4, 0, 0)), new IfcMaterial { Name = "Wood" });
        var type = new IfcTypeProduct { Name = "Beam type", IfcType = "IFCBEAMTYPE", GlobalId = IfcGuid.NewGuid(), MaterialProfileSet = set };
        var beam = model.AddExtrudedRectangle("Beam", 0.2, 0.1, 1.5, ifcType: "IFCBEAM");
        model.TypeProducts.Add(type);
        beam.TypeProduct = type;
        beam.MaterialProfileSet = new IfcMaterialProfileSetUsage(set, 8);
        return model.ToStepString();
    }

    private static void CheckRectangle(StepFile step, StepEntity type, double factor, bool rotated)
    {
        var profile = AssignedProfile(step, type);
        Assert.Equal("IFCRECTANGLEPROFILEDEF", profile.Type);
        Assert.Equal(0.2 * factor, profile.GetReal(3)!.Value, 12);
        Assert.Equal(0.1 * factor, profile.GetReal(4)!.Value, 12);
        var pos = step.Find(profile.GetRef(2))!;
        Assert.Equal($"({StepWriter.RealRoundTrip(0.025 * factor)},{StepWriter.RealRoundTrip(-0.015 * factor)})", step.Find(pos.GetRef(0))!.GetRaw(0));
        if (!rotated) Assert.Null(pos.GetRef(1));
        else Assert.Equal("(0.,1.)", step.Find(pos.GetRef(1))!.GetRaw(0));
    }

    private static StepEntity Target(StepFile step, StepEntity product) => step.Find(Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"),
        r => r.GetRefList(4).Contains(product.Id)).GetRef(5))!;
    private static StepEntity AssignedProfile(StepFile step, StepEntity type) =>
        step.Find(step.Find(Target(step, type).GetRefList(2)[0])!.GetRef(3))!;
    private static string Replace(string input, StepEntity record, string type, string args) =>
        input.Replace($"#{record.Id}={record.Type}({record.RawArgs});", $"#{record.Id}={type}({args});", StringComparison.Ordinal);
    private static string Append(string input, string record) => input.Insert(input.LastIndexOf("ENDSEC;", StringComparison.Ordinal), record + "\n");
    private static IfcModel Open(string input) => IfcModel.Open(new StringReader(input));
    private static StepFile Parse(string input) => StepReader.Read(new StringReader(input));
    private static IEnumerable<StepFile> Twice(IfcModel model)
    {
        string saved = model.ToStepString();
        yield return Parse(saved);
        yield return Parse(Open(saved).ToStepString());
    }
}
