using System.Globalization;
using IfcIO.Core;
using IfcIO.Model;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class PropertyTypeRoundTripTests
{
    // An opened model whose property "Value" holds the given STEP nominal value
    private static IfcModel Opened(string nominal, IfcSchema schema = IfcSchema.Ifc4,
        IfcLengthUnit lengthUnit = IfcLengthUnit.Millimetre, Func<string, string>? edit = null)
    {
        var model = IfcModel.Create("Types", schema);
        model.LengthUnit = lengthUnit;
        var wall = model.AddExtrudedRectangle("Wall", 8, 4, 2, ifcType: "IFCWALL");
        wall.GetOrCreatePropertySet("Pset_Test").Add("Value", "placeholder");
        string step = model.ToStepString().Replace("IFCTEXT('placeholder')", nominal, StringComparison.Ordinal);
        Assert.DoesNotContain("placeholder", step, StringComparison.Ordinal);
        using var reader = new StringReader(edit?.Invoke(step) ?? step);
        return IfcModel.Open(reader);
    }

    private static IfcPropertySingleValue Property(IfcModel model) =>
        Assert.Single(Assert.Single(Assert.Single(model.AllElements).PropertySets).Properties);

    [Theory]
    [InlineData("IFCLABEL('Fire')")]
    [InlineData("IFCIDENTIFIER('A-1')")]
    [InlineData("IFCBOOLEAN(.T.)")]
    [InlineData("IFCLOGICAL(.U.)")]
    [InlineData("IFCPOSITIVEINTEGER(+3)")]
    [InlineData("IFCBINARY(\"0F\")")]
    [InlineData("IFCDATE('2026-01-01')")]
    [InlineData("IFCLENGTHMEASURE(3.5)")]
    [InlineData("IFCPOSITIVELENGTHMEASURE(1.E-3)")]
    [InlineData("IFCCOUNTMEASURE(12)")]
    [InlineData("IFCLABEL('It''s \\X2\\00E9\\X0\\')")]
    public void Save_KeepsTheTypeOfAnImportedProperty(string nominal)
    {
        var model = Opened(nominal);
        string saved = model.ToStepString();
        Assert.Contains($",$,{nominal},$);", saved, StringComparison.Ordinal);

        // And again from the saved file
        using var reader = new StringReader(saved);
        Assert.Contains($",$,{nominal},$);", IfcModel.Open(reader).ToStepString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCLABEL ('Fire')", "'Fire'", "Fire")]
    [InlineData(IfcSchema.Ifc4, "IFCLABEL ('Fire')", "'Fire'", "Fire")]
    [InlineData(IfcSchema.Ifc2x3, "IFCLABEL/* separator ( */('Fire')", "'Fire'", "Fire")]
    [InlineData(IfcSchema.Ifc4, "IFCLABEL/* separator ( */('Fire')", "'Fire'", "Fire")]
    [InlineData(IfcSchema.Ifc2x3, "IFCLABEL('\\S\\'')", "'\\S\\''", "§")]
    [InlineData(IfcSchema.Ifc4, "IFCLABEL('\\S\\'')", "'\\S\\''", "§")]
    public void Save_KeepsLabelWithStepSeparatorsAndEscapes(IfcSchema schema, string nominal, string literal, string decoded)
    {
        var source = Opened(nominal, schema);
        Assert.Equal(decoded, Property(source).Value);
        string saved = source.ToStepString();
        Assert.Contains($",$,IFCLABEL({literal}),$);", saved, StringComparison.Ordinal);
        using var reader = new StringReader(saved);
        Assert.Equal(decoded, Property(IfcModel.Open(reader)).Value);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCINTEGER(1,2)")]
    [InlineData(IfcSchema.Ifc4, "IFCINTEGER(1,2)")]
    [InlineData(IfcSchema.Ifc2x3, "IFCBOOLEAN('true')")]
    [InlineData(IfcSchema.Ifc4, "IFCBOOLEAN('true')")]
    [InlineData(IfcSchema.Ifc4, "IFCBOOLEAN(.U.)")]
    [InlineData(IfcSchema.Ifc4, "IFCBINARY(\"0G\")")]
    [InlineData(IfcSchema.Ifc4, "IFCLABEL('A' 'B')")]
    [InlineData(IfcSchema.Ifc4, "IFCLABEL('\\X\\ZZ')")]
    [InlineData(IfcSchema.Ifc2x3, "IFCLABEL('\\X2\\00E9')")]
    [InlineData(IfcSchema.Ifc4, "IFCINTEGER(1.5)")]
    [InlineData(IfcSchema.Ifc4, "IFCREAL(1.E+)")]
    [InlineData(IfcSchema.Ifc4, "IFCCOMPLEXNUMBER((1.,2.,))")]
    [InlineData(IfcSchema.Ifc4, "IFCCOMPLEXNUMBER((1.,'2'))")]
    [InlineData(IfcSchema.Ifc4, "IFCLENGTHMEASURE(3.5,4.5)")]
    [InlineData(IfcSchema.Ifc2x3, "IFCPOSITIVEINTEGER(3)")]
    [InlineData(IfcSchema.Ifc4, "IFCPOSITIVEINTEGER(0)")]
    [InlineData(IfcSchema.Ifc4, "IFCUNKNOWNVALUE(1)")]
    public void Save_WritesMalformedOrUnsupportedTypedValuesAsText(IfcSchema schema, string nominal)
    {
        var source = Opened(nominal, schema);
        string decoded = Property(source).Value;
        string saved = source.ToStepString();
        Assert.Contains($",$,IFCTEXT({StepWriter.Str(decoded)}),$);", saved, StringComparison.Ordinal);
        using var reader = new StringReader(saved);
        Assert.Equal(decoded, Property(IfcModel.Open(reader)).Value);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_KeepsAValidComplexNumber(IfcSchema schema)
    {
        var source = Opened("IFCCOMPLEXNUMBER((1.,2.))", schema);
        using var reader = new StringReader(source.ToStepString());
        var step = StepReader.Read(reader);
        var property = Assert.Single(step.OfType("IFCPROPERTYSINGLEVALUE"));
        Assert.Equal("IFCCOMPLEXNUMBER((1.,2.))", property.GetRaw(2));
    }

    [Fact]
    public void Save_KeepsTheTypeInIfc2x3()
    {
        var model = Opened("IFCAREAMEASURE(12.5)", IfcSchema.Ifc2x3);
        Assert.Contains(",$,IFCAREAMEASURE(12.5),$);", model.ToStepString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_KeepsAnImportedTimestamp(IfcSchema schema)
    {
        var source = Opened("IFCTIMESTAMP(1234567890)", schema);
        Assert.Contains(",$,IFCTIMESTAMP(1234567890),$);", source.ToStepString(), StringComparison.Ordinal);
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

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_KeepsPhysicalLengthFromAnExplicitMetreUnit(IfcSchema schema)
    {
        var source = Opened("IFCLENGTHMEASURE(3.5)", schema, edit: step => step
            .Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), "#9999=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);\n")
            .Replace(",IFCLENGTHMEASURE(3.5),$);", ",IFCLENGTHMEASURE(3.5),#9999);", StringComparison.Ordinal));
        Assert.Equal(3.5, ReadLengthInMetres(source.ToStepString()), 12);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_KeepsPhysicalLengthFromACentimetreProject(IfcSchema schema)
    {
        var source = Opened("IFCLENGTHMEASURE(3.5)", schema, edit: step => step
            .Replace(".MILLI.,.METRE.", ".CENTI.,.METRE.", StringComparison.Ordinal));
        Assert.Equal(IfcLengthUnit.Metre, source.LengthUnit);
        Assert.Equal(0.035, ReadLengthInMetres(source.ToStepString()), 12);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCAREAMEASURE", "SQUARE_METRE", 0.035)]
    [InlineData(IfcSchema.Ifc4, "IFCAREAMEASURE", "SQUARE_METRE", 0.035)]
    [InlineData(IfcSchema.Ifc2x3, "IFCVOLUMEMEASURE", "CUBIC_METRE", 0.00035)]
    [InlineData(IfcSchema.Ifc4, "IFCVOLUMEMEASURE", "CUBIC_METRE", 0.00035)]
    public void Save_KeepsPhysicalAreaAndVolume(IfcSchema schema, string type, string siUnit, double expected)
    {
        var source = Opened($"{type}(350.)", schema, edit: step => step
            .Replace($",$,.{siUnit}.", $",.CENTI.,.{siUnit}.", StringComparison.Ordinal));
        using var reader = new StringReader(source.ToStepString());
        var step = StepReader.Read(reader);
        var unit = Assert.Single(step.OfType("IFCSIUNIT"), entity => entity.GetRaw(3) == $".{siUnit}.");
        Assert.Null(unit.GetRaw(2));
        var property = Assert.Single(step.OfType("IFCPROPERTYSINGLEVALUE"));
        Assert.Null(property.GetRaw(3));
        Assert.Equal(expected, ReadNominalNumber(property, type), 12);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_KeepsPhysicalAngleWhenTheProjectSwitchesToRadians(IfcSchema schema)
    {
        var source = Opened("IFCPLANEANGLEMEASURE(90.)", schema);
        Assert.Equal(IfcPlaneAngleUnit.Degree, source.AngleUnit);
        source.AngleUnit = IfcPlaneAngleUnit.Radian;
        using var reader = new StringReader(source.ToStepString());
        var step = StepReader.Read(reader);
        var assignment = step.Find(Assert.Single(step.OfType("IFCPROJECT")).GetRef(8))!;
        var unit = Assert.Single(assignment.GetRefList(0).Select(id => step.Find(id)),
            entity => entity?.GetRaw(1) == ".PLANEANGLEUNIT.");
        Assert.Equal(".RADIAN.", unit?.GetRaw(3));
        Assert.Null(unit?.GetRaw(2));
        var property = Assert.Single(step.OfType("IFCPROPERTYSINGLEVALUE"));
        Assert.Null(property.GetRaw(3));
        Assert.Equal(Math.PI / 2, ReadNominalNumber(property, "IFCPLANEANGLEMEASURE"), 12);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCTHERMALTRANSMITTANCEMEASURE(0.24)", "$", "0.24")]
    [InlineData(IfcSchema.Ifc4, "IFCTHERMALTRANSMITTANCEMEASURE(0.24)", "$", "0.24")]
    [InlineData(IfcSchema.Ifc2x3, "IFCLENGTHMEASURE(3.5)", "#9999", "3.5")]
    [InlineData(IfcSchema.Ifc4, "IFCLENGTHMEASURE(3.5)", "#9999", "3.5")]
    public void Save_FallsBackToTextForAnUnsupportedUnit(IfcSchema schema, string nominal, string unit, string text)
    {
        var source = Opened(nominal, schema, edit: step => step
            .Replace($",{nominal},$);", $",{nominal},{unit});", StringComparison.Ordinal));
        Assert.Contains($",$,IFCTEXT('{text}'),$);", source.ToStepString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_KeepsPhysicalLengthFromAMetreProject(IfcSchema schema)
    {
        var destination = Opened("IFCLABEL('Destination')", schema);
        var source = Opened("IFCLENGTHMEASURE(3.5)", schema, IfcLengthUnit.Metre);
        var merged = IfcIO.Patch.IfcPatch.Merge([destination, source]);
        Assert.Equal(IfcLengthUnit.Millimetre, merged.LengthUnit);
        Assert.Equal(3.5, ReadLengthInMetres(merged.ToStepString()), 12);
    }

    private static double ReadLengthInMetres(string saved)
    {
        using var reader = new StringReader(saved);
        var step = StepReader.Read(reader);
        var property = Assert.Single(step.OfType("IFCPROPERTYSINGLEVALUE"),
            entity => entity.GetRaw(2)?.StartsWith("IFCLENGTHMEASURE(", StringComparison.Ordinal) == true);
        var project = Assert.Single(step.OfType("IFCPROJECT"));
        var assignment = step.Find(project.GetRef(8))!;
        var unit = step.Find(property.GetRef(3)) ?? Assert.Single(assignment.GetRefList(0)
            .Select(id => step.Find(id)), entity => entity?.GetRaw(1) == ".LENGTHUNIT.");
        Assert.NotNull(unit);
        Assert.Equal(".METRE.", unit.GetRaw(3));
        double metresPerUnit = unit.GetRaw(2) switch
        {
            null => 1.0,
            ".MILLI." => 0.001,
            ".CENTI." => 0.01,
            _ => throw new InvalidDataException("Unexpected length unit in test output."),
        };
        return ReadNominalNumber(property, "IFCLENGTHMEASURE") * metresPerUnit;
    }

    private static double ReadNominalNumber(StepEntity property, string type)
    {
        string? nominal = property.GetRaw(2);
        Assert.NotNull(nominal);
        Assert.StartsWith($"{type}(", nominal, StringComparison.Ordinal);
        Assert.EndsWith(")", nominal, StringComparison.Ordinal);
        return double.Parse(nominal.AsSpan()[(type.Length + 1)..^1], CultureInfo.InvariantCulture);
    }
}
