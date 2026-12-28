using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public sealed class MaterialProfileSchemaTests
{
    [Fact]
    public void Save_Ifc2x3_RejectsMergedMaterialProfileBeforeWriting()
    {
        var model = IfcModel.Create("Profiles", IfcSchema.Ifc4);
        var beam = model.AddExtrudedRectangle("Beam", 200, 300, 1000, ifcType: "IFCBEAM");
        beam.MaterialProfileSet = new IfcMaterialProfileSetUsage(
            new IfcMaterialProfileSet("Profile", [new(beam.Solid!.Profile, new IfcMaterial { Name = "Steel" })]), 8);
        var opened = IfcModel.Open(new StringReader(model.ToStepString()));
        var merged = IfcPatch.Merge([IfcModel.Create("Target", IfcSchema.Ifc4), opened]);
        Assert.Contains("IFCMATERIALPROFILESETUSAGE", merged.ToStepString(), StringComparison.Ordinal);

        merged.Schema = IfcSchema.Ifc2x3;
        using var destination = new StringWriter();
        destination.Write("Existing content");
        var error = Assert.Throws<InvalidDataException>(() => merged.Save(destination));
        Assert.Contains("IFC2X3", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("profile", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Existing content", destination.ToString());

        using var stream = new MemoryStream();
        Assert.Throws<InvalidDataException>(() => merged.Save(stream));
        Assert.Equal(0, stream.Length);

        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".ifc");
        try
        {
            File.WriteAllText(path, "Existing content");
            Assert.Throws<InvalidDataException>(() => merged.Save(path));
            Assert.Equal("Existing content", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Save_Ifc2x3_RejectsRegisteredMaterialProfileSetBeforeWriting()
    {
        var model = IfcModel.Create("Profiles", IfcSchema.Ifc2x3);
        model.AddMaterialProfileSet("Unused",
            [new(new IfcRectangleProfileDef(100, 200), new IfcMaterial { Name = "Steel" })]);

        var error = Assert.Throws<InvalidDataException>(() => model.ToStepString());
        Assert.Contains("IFC2X3", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("profile", error.Message, StringComparison.OrdinalIgnoreCase);
    }
}
