using IfcIO.Model;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class PropertyTypeRoundTripTests
{
    // An opened model whose property "Value" holds the given STEP nominal value
    private static IfcModel Opened(string nominal, IfcSchema schema = IfcSchema.Ifc4)
    {
        var model = IfcModel.Create("Types", schema);
        var wall = model.AddExtrudedRectangle("Wall", 8, 4, 2, ifcType: "IFCWALL");
        wall.GetOrCreatePropertySet("Pset_Test").Add("Value", "placeholder");
        string step = model.ToStepString().Replace("IFCTEXT('placeholder')", nominal, StringComparison.Ordinal);
        Assert.DoesNotContain("placeholder", step, StringComparison.Ordinal);
        return IfcModel.Open(new StringReader(step));
    }

    private static IfcPropertySingleValue Property(IfcModel model) =>
        Assert.Single(Assert.Single(Assert.Single(model.AllElements).PropertySets).Properties);

    [Theory]
    [InlineData("IFCLABEL('Fire')")]
    [InlineData("IFCIDENTIFIER('A-1')")]
    [InlineData("IFCBOOLEAN(.T.)")]
    [InlineData("IFCLOGICAL(.U.)")]
    [InlineData("IFCLENGTHMEASURE(3.5)")]
    [InlineData("IFCPOSITIVELENGTHMEASURE(1.E-3)")]
    [InlineData("IFCCOUNTMEASURE(12)")]
    [InlineData("IFCTHERMALTRANSMITTANCEMEASURE(0.24)")]
    [InlineData("IFCLABEL('It''s \\X2\\00E9\\X0\\')")]
    public void Save_KeepsTheTypeOfAnImportedProperty(string nominal)
    {
        var model = Opened(nominal);
        string saved = model.ToStepString();
        Assert.Contains($",$,{nominal},$);", saved, StringComparison.Ordinal);

        // And again from the saved file
        Assert.Contains($",$,{nominal},$);", IfcModel.Open(new StringReader(saved)).ToStepString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Save_KeepsTheTypeInIfc2x3()
    {
        var model = Opened("IFCAREAMEASURE(12.5)", IfcSchema.Ifc2x3);
        Assert.Contains(",$,IFCAREAMEASURE(12.5),$);", model.ToStepString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Save_WritesAnEditedValueAsText()
    {
        var model = Opened("IFCLENGTHMEASURE(3.5)");
        Property(model).Value = "4.0";
        string saved = model.ToStepString();
        Assert.Contains(",$,IFCTEXT('4.0'),$);", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("IFCLENGTHMEASURE", saved, StringComparison.Ordinal);
    }

    [Fact]
    public void Save_WritesTheTypeThatWasSet()
    {
        var model = Opened("IFCLABEL('5')");
        Property(model).Type = "IfcInteger";
        Assert.Contains(",$,IFCINTEGER(5),$);", model.ToStepString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Save_InAnotherSchemaWritesText()
    {
        // A type of one schema may not exist in the other
        var model = Opened("IFCPOSITIVEINTEGER(3)");
        model.Schema = IfcSchema.Ifc2x3;
        string saved = model.ToStepString();
        Assert.Contains(",$,IFCTEXT('3'),$);", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("IFCPOSITIVEINTEGER", saved, StringComparison.Ordinal);
    }

    [Fact]
    public void ExtractAndMerge_KeepTheImportedType()
    {
        var source = Opened("IFCLENGTHMEASURE(3.5)");
        var extracted = IfcIO.Patch.IfcPatch.Extract(source, _ => true);
        Assert.Contains(",$,IFCLENGTHMEASURE(3.5),$);", extracted.ToStepString(), StringComparison.Ordinal);
        var merged = IfcIO.Patch.IfcPatch.Merge([source, Opened("IFCLABEL('B')")]);
        string saved = merged.ToStepString();
        Assert.Contains(",$,IFCLENGTHMEASURE(3.5),$);", saved, StringComparison.Ordinal);
        Assert.Contains(",$,IFCLABEL('B'),$);", saved, StringComparison.Ordinal);
    }
}
