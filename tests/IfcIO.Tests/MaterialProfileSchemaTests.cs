using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public sealed class MaterialProfileSchemaTests
{
    [Fact]
    public void Save_Ifc2x3_WritesTheMaterialsOfAMergedProfileSetAsAList()
    {
        var model = IfcModel.Create("Profiles", IfcSchema.Ifc4);
        var beam = model.AddExtrudedRectangle("Beam", 200, 300, 1000, ifcType: "IFCBEAM");
        beam.MaterialProfileSet = new IfcMaterialProfileSetUsage(
            new IfcMaterialProfileSet("Profile", [new(beam.Solid!.Profile, new IfcMaterial { Name = "Steel" })]), 8);
        var opened = IfcModel.Open(new StringReader(model.ToStepString()));
        var merged = IfcPatch.Merge([IfcModel.Create("Target", IfcSchema.Ifc4), opened]);
        Assert.Contains("IFCMATERIALPROFILESETUSAGE", merged.ToStepString(), StringComparison.Ordinal);

        merged.Schema = IfcSchema.Ifc2x3;
        string saved = merged.ToStepString();
        Assert.DoesNotContain("IFCMATERIALPROFILE", saved, StringComparison.Ordinal);
        Assert.Contains("IFCMATERIALLIST", saved, StringComparison.Ordinal);
        Assert.Contains("'Profile'", Assert.Single(merged.SaveWarnings), StringComparison.Ordinal);
        var written = Assert.Single(IfcModel.Open(new StringReader(saved)).AllElements);
        Assert.Null(written.MaterialProfileSet);
        Assert.Equal("Steel", Assert.Single(written.MaterialConstituentSet!.Constituents).Material.Name);

        // The model itself still has the profiles for a later IFC4 save.
        merged.Schema = IfcSchema.Ifc4;
        Assert.Contains("IFCMATERIALPROFILESETUSAGE", merged.ToStepString(), StringComparison.Ordinal);
        Assert.Empty(merged.SaveWarnings);
    }

    [Fact]
    public void Merge_ConvertsMaterialProfilesFromAnotherLengthUnit()
    {
        var model = IfcModel.Create("Metres", IfcSchema.Ifc4);
        model.LengthUnit = IfcLengthUnit.Metre;
        var profile = new IfcRectangleProfileDef(0.2, 0.3) { Position = new IfcVector3(0.025, 0.05, 0) };
        var set = new IfcMaterialProfileSet("Profile", [new(profile, new IfcMaterial { Name = "Steel" }, "Web") { Category = "Load" }]);
        foreach (string name in new[] { "Beam A", "Beam B" })
            model.AddExtrudedRectangle(name, 0.2, 0.3, 1.5, ifcType: "IFCBEAM").MaterialProfileSet = new IfcMaterialProfileSetUsage(set, 8);
        string source = model.ToStepString();
        Assert.Contains(",8,$);", source, StringComparison.Ordinal);
        var opened = IfcModel.Open(new StringReader(source.Replace(",8,$);", ",8,1.5);", StringComparison.Ordinal)));
        var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        target.LengthUnit = IfcLengthUnit.Millimetre;

        string saved = IfcPatch.Merge([target, opened]).ToStepString();
        Assert.All(StepReader.Read(new StringReader(saved)).OfType("IFCMATERIALPROFILESETUSAGE"),
            usage => Assert.Equal((8, 1500.0), (usage.GetInt(1), usage.GetReal(2))));
        var usages = IfcModel.Open(new StringReader(saved)).AllElements.Select(element => element.MaterialProfileSet!).ToArray();
        Assert.Equal(2, usages.Length);
        Assert.Same(usages[0].ForProfileSet, usages[1].ForProfileSet);
        var member = Assert.Single(usages[0].ForProfileSet.MaterialProfiles);
        Assert.Equal(("Web", "Load", "Steel"), (member.Name, member.Category, member.Material!.Name));
        var converted = Assert.IsType<IfcRectangleProfileDef>(member.Profile);
        Assert.Equal((200.0, 300.0), (converted.XDim, converted.YDim));
        Assert.Equal(new IfcVector3(25, 50, 0), converted.Position);

        var original = Assert.Single(opened.AllElements.First().MaterialProfileSet!.ForProfileSet.MaterialProfiles);
        Assert.Equal(0.2, Assert.IsType<IfcRectangleProfileDef>(original.Profile).XDim);
    }

    [Theory]
    [InlineData(IfcLengthUnit.Metre, IfcLengthUnit.Millimetre, 1e308, 0, null)]
    [InlineData(IfcLengthUnit.Millimetre, IfcLengthUnit.Metre, double.Epsilon, 0, null)]
    [InlineData(IfcLengthUnit.Metre, IfcLengthUnit.Millimetre, 1, 1e308, null)]
    [InlineData(IfcLengthUnit.Millimetre, IfcLengthUnit.Metre, 1, double.Epsilon, null)]
    [InlineData(IfcLengthUnit.Metre, IfcLengthUnit.Millimetre, 1e304, 0, 1e307)]
    public void Merge_ChecksMaterialProfileLengthsEvenWithoutABody(
        IfcLengthUnit sourceUnit, IfcLengthUnit targetUnit, double width, double offset, double? expectedWidth)
    {
        var source = IfcModel.Create("Source", IfcSchema.Ifc4);
        source.LengthUnit = sourceUnit;
        var beam = source.AddStorey("Level").AddBeam("Beam");
        beam.MaterialProfileSet = new IfcMaterialProfileSetUsage(new IfcMaterialProfileSet("Section",
            [new(new IfcRectangleProfileDef(width, 1, new IfcVector3(offset, 0, 0)), new IfcMaterial { Name = "Steel" }, "Web")]));
        var opened = IfcModel.Open(new StringReader(source.ToStepString()));
        var imported = Assert.Single(opened.AllElements);
        Assert.Null(imported.GetEffectiveMesh());
        var profile = Assert.IsType<IfcRectangleProfileDef>(Assert.Single(imported.MaterialProfileSet!.ForProfileSet.MaterialProfiles).Profile);
        Assert.Equal(width, profile.XDim);
        Assert.Equal(offset, profile.Position.X);
        var target = IfcModel.Create("Target", IfcSchema.Ifc4);
        target.LengthUnit = targetUnit;

        if (expectedWidth is double expected)
        {
            var merged = IfcPatch.Merge([target, opened]);
            var saved = StepReader.Read(new StringReader(merged.ToStepString()));
            var materialProfile = Assert.Single(saved.OfType("IFCMATERIALPROFILE"));
            Assert.Equal(expected, saved.Find(materialProfile.GetRef(3))!.GetReal(3));
            Assert.Empty(merged.SaveWarnings);
        }
        else
        {
            var error = Assert.Throws<InvalidDataException>(() => IfcPatch.Merge([target, opened]));
            Assert.Contains("'Web'", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Save_Ifc2x3_LeavesOutAnUnusedProfileSetWithAWarning()
    {
        var model = IfcModel.Create("Profiles", IfcSchema.Ifc2x3);
        model.AddMaterialProfileSet("Unused",
            [new(new IfcRectangleProfileDef(100, 200), new IfcMaterial { Name = "Steel" })]);

        Assert.DoesNotContain("IFCMATERIALPROFILE", model.ToStepString(), StringComparison.Ordinal);
        string warning = Assert.Single(model.SaveWarnings);
        Assert.Contains("'Unused'", warning, StringComparison.Ordinal);
        Assert.Contains("IFC2X3", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Save_Ifc2x3_WritesNoAssociationForAProfileSetWithoutMaterials()
    {
        var model = IfcModel.Create("Profiles", IfcSchema.Ifc2x3);
        var beam = model.AddExtrudedRectangle("Beam", 200, 300, 1000, ifcType: "IFCBEAM");
        beam.MaterialProfileSet = new IfcMaterialProfileSetUsage(new IfcMaterialProfileSet("Bare", [new(beam.Solid!.Profile)]));

        Assert.DoesNotContain("IFCRELASSOCIATESMATERIAL", model.ToStepString(), StringComparison.Ordinal);
        Assert.Single(model.SaveWarnings);
    }

    [Fact]
    public void Save_RejectsAnAuthoredProfileSetWithoutProfiles()
    {
        var model = IfcModel.Create("Profiles", IfcSchema.Ifc4);
        model.AddMaterialProfileSet("Empty");
        Assert.Throws<InvalidDataException>(() => model.ToStepString());
    }

    [Theory]
    [InlineData("0.")]
    [InlineData("-2.")]
    public void Save_OmitsAnImportedProfileReferenceExtentThatIsNotPositive(string extent)
    {
        var model = IfcModel.Create("Profiles", IfcSchema.Ifc4);
        var beam = model.AddExtrudedRectangle("Beam", 200, 300, 1000, ifcType: "IFCBEAM");
        beam.MaterialProfileSet = new IfcMaterialProfileSetUsage(
            new IfcMaterialProfileSet("Profile", [new(beam.Solid!.Profile, new IfcMaterial { Name = "Steel" })]), 8);
        string source = model.ToStepString();
        string changed = source.Replace(",8,$);", $",8,{extent});", StringComparison.Ordinal);
        Assert.NotEqual(source, changed);

        var opened = IfcModel.Open(new StringReader(changed));
        Assert.Contains(",8,$);", opened.ToStepString(), StringComparison.Ordinal);
        Assert.Contains("'Beam'", Assert.Single(opened.SaveWarnings), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0.")]
    [InlineData("-1.")]
    public void Save_OmitsAnImportedLayerReferenceExtentThatIsNotPositive(string extent)
    {
        var model = IfcModel.Create("Layers", IfcSchema.Ifc4);
        var layers = new IfcMaterialLayerSet("Wall layers", [new(new IfcMaterial { Name = "Steel" }, 100)]);
        foreach (string name in new[] { "Wall A", "Wall B" })
            model.AddExtrudedRectangle(name, 1000, 100, 1000, ifcType: "IFCWALL").MaterialLayerSet = new IfcMaterialLayerSetUsage(layers, -50);
        string source = model.ToStepString();
        string changed = source.Replace(",-50.,$);", $",-50.,{extent});", StringComparison.Ordinal);
        Assert.NotEqual(source, changed);

        var opened = IfcModel.Open(new StringReader(changed));
        Assert.Contains(",-50.,$);", opened.ToStepString(), StringComparison.Ordinal);
        Assert.Contains("'Wall layers'", Assert.Single(opened.SaveWarnings), StringComparison.Ordinal);
    }
}
