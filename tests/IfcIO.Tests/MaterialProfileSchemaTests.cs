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
}
