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
        var element = model.AddExtrudedRectangle("Sample", 8, 4, 2, ifcType: "IFCBUILDINGELEMENTPROXY");
        element.GetOrCreatePropertySet("Pset_Test").Add("Value", "placeholder");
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
    [InlineData("IFCDATE('2026-01-01Z')")]
    [InlineData("IFCDATE('2026-01-01+05:00')")]
    [InlineData("IFCDATE('12026-01-01-14:00')")]
    [InlineData("IFCLENGTHMEASURE(3.5)")]
    [InlineData("IFCPOSITIVELENGTHMEASURE(1.E-3)")]
    [InlineData("IFCCOUNTMEASURE(12)")]
    [InlineData("IFCLABEL('It''s \\X\\E9')")]
    [InlineData("IFCLABEL('\\X4\\0001F600\\X0\\')")]
    [InlineData("IFCDATE('2024-02-29')")]
    [InlineData("IFCDATETIME('2026-01-01T10:00:00.5+02:00')")]
    [InlineData("IFCTIME('23:59:59Z')")]
    [InlineData("IFCTIME('24:00:00')")]
    [InlineData("IFCTIME('24:00:00.000Z')")]
    [InlineData("IFCDATETIME('2026-01-01T24:00:00')")]
    [InlineData("IFCTIME('13:20:00+14:00')")]
    [InlineData("IFCDURATION('P1DT2H')")]
    [InlineData("IFCBINARY(\"31\")")]
    [InlineData("IFCBINARY(\"17\")")]
    [InlineData("IFCNORMALISEDRATIOMEASURE(1.)")]
    [InlineData("IFCNORMALISEDRATIOMEASURE(1.000000000000000000000)")]
    [InlineData("IFCNORMALISEDRATIOMEASURE(0.5)")]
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
    [InlineData(IfcSchema.Ifc2x3, "IFCLABEL('\\S\\'')", "'\\X\\A7'", "§")]
    [InlineData(IfcSchema.Ifc4, "IFCLABEL('\\S\\'')", "'\\X\\A7'", "§")]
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
    [InlineData(IfcSchema.Ifc4, "IFCCOMPLEXNUMBER((1.\\N\\5,2.))")]
    [InlineData(IfcSchema.Ifc4, "IFCBINARY(\"1\\N\\F\")")]
    [InlineData(IfcSchema.Ifc4, "IFCBINARY(\"0F\\N\\G\")")]
    [InlineData(IfcSchema.Ifc4, "IFCLENGTHMEASURE(3.5,4.5)")]
    [InlineData(IfcSchema.Ifc2x3, "IFCPOSITIVEINTEGER(3)")]
    [InlineData(IfcSchema.Ifc4, "IFCPOSITIVEINTEGER(0)")]
    [InlineData(IfcSchema.Ifc4, "IFCUNKNOWNVALUE(1)")]
    [InlineData(IfcSchema.Ifc4, "IFCDATE('2026-02-31')")]
    [InlineData(IfcSchema.Ifc4, "IFCDATE('2026-1-01')")]
    [InlineData(IfcSchema.Ifc4, "IFCDATE('02026-01-01')")]
    [InlineData(IfcSchema.Ifc4, "IFCDATETIME('02026-01-01T10:00:00')")]
    [InlineData(IfcSchema.Ifc4, "IFCDATETIME('2026-01-01ZT10:00:00')")]
    [InlineData(IfcSchema.Ifc4, "IFCDATE('2026-01-01+14:01')")]
    [InlineData(IfcSchema.Ifc4, "IFCDURATION('tomorrow')")]
    [InlineData(IfcSchema.Ifc4, "IFCTIME('25:00:00')")]
    [InlineData(IfcSchema.Ifc4, "IFCTIME('24:00:01')")]
    [InlineData(IfcSchema.Ifc4, "IFCTIME('24:00:00.00000000000000000000000000001')")]
    [InlineData(IfcSchema.Ifc4, "IFCTIME('13:20:00+14:01')")]
    [InlineData(IfcSchema.Ifc4, "IFCTIME('13:20:00-14:01')")]
    [InlineData(IfcSchema.Ifc4, "IFCDATETIME('2026-01-01 10:00:00')")]
    [InlineData(IfcSchema.Ifc4, "IFCBINARY(\"3F\")")]
    [InlineData(IfcSchema.Ifc4, "IFCBINARY(\"18\")")]
    [InlineData(IfcSchema.Ifc4, "IFCNORMALISEDRATIOMEASURE(1.00000000000000001)")]
    [InlineData(IfcSchema.Ifc2x3, "IFCNORMALISEDRATIOMEASURE(1.00000000000000001)")]
    [InlineData(IfcSchema.Ifc4, "IFCNORMALISEDRATIOMEASURE(1.00000000000000000000000000001)")]
    [InlineData(IfcSchema.Ifc2x3, "IFCNORMALISEDRATIOMEASURE(1.00000000000000000000000000001)")]
    [InlineData(IfcSchema.Ifc4, "IFCNORMALISEDRATIOMEASURE(1.1)")]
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

    [Theory]
    [InlineData("0.99999999999999999")]
    [InlineData("10.E-1")]
    public void Save_KeepsRatiosAtOrJustBelowOne(string value)
    {
        string nominal = $"IFCNORMALISEDRATIOMEASURE({value})";
        foreach (var schema in new[] { IfcSchema.Ifc2x3, IfcSchema.Ifc4 })
        {
            using var reader = new StringReader(Opened(nominal, schema).ToStepString());
            Assert.Equal(nominal, Assert.Single(StepReader.Read(reader).OfType("IFCPROPERTYSINGLEVALUE")).GetRaw(2));
        }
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
    [InlineData(IfcSchema.Ifc2x3, "*", "*")]
    [InlineData(IfcSchema.Ifc4, "*", "*")]
    [InlineData(IfcSchema.Ifc2x3, "#9998", "$")]
    [InlineData(IfcSchema.Ifc4, "#9998", "$")]
    [InlineData(IfcSchema.Ifc4, "$", "$")]
    [InlineData(IfcSchema.Ifc4, "*", "MILLI")]
    [InlineData(IfcSchema.Ifc4, "*", "..MILLI..")]
    [InlineData(IfcSchema.Ifc4, "*", ".UNKNOWN.")]
    public void Save_DoesNotKeepTheMeasureWithAMalformedSiUnit(IfcSchema schema, string dimensions, string prefix)
    {
        const string nominal = "IFCLENGTHMEASURE(3.5)";
        var source = Opened(nominal, schema, edit: step => step
            .Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
                "#9998=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0);\n" + $"#9999=IFCSIUNIT({dimensions},.LENGTHUNIT.,{prefix},.METRE.);\n")
            .Replace($",{nominal},$);", $",{nominal},#9999);", StringComparison.Ordinal));
        using var reader = new StringReader(source.ToStepString());
        Assert.Equal("IFCTEXT('3.5')", Assert.Single(StepReader.Read(reader).OfType("IFCPROPERTYSINGLEVALUE")).GetRaw(2));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Save_UsesOnlyAnExplicitMeasureUnitWhenTheProjectDefaultIsAmbiguous(IfcSchema schema, bool metreFirst)
    {
        const string nominal = "IFCLENGTHMEASURE(3.5)";
        string AddSecondProjectLengthUnit(string step)
        {
            using var reader = new StringReader(step);
            var assignment = Assert.Single(StepReader.Read(reader).OfType("IFCUNITASSIGNMENT"));
            string units = assignment.RawArgs;
            string ambiguous = metreFirst ? "(#9999," + units[1..] : units[..^1] + ",#9999)";
            return step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), "#9999=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);\n")
                .Replace($"IFCUNITASSIGNMENT({units})", $"IFCUNITASSIGNMENT({ambiguous})", StringComparison.Ordinal);
        }

        var implicitSource = Opened(nominal, schema, edit: AddSecondProjectLengthUnit);
        Assert.Contains(",$,IFCTEXT('3.5'),$);", implicitSource.ToStepString(), StringComparison.Ordinal);

        var explicitSource = Opened(nominal, schema, edit: step => AddSecondProjectLengthUnit(step)
            .Replace($",{nominal},$);", $",{nominal},#9999);", StringComparison.Ordinal));
        Assert.Equal(3.5, ReadLengthInMetres(explicitSource.ToStepString()), 12);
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

    private static string SavedNominal(IfcModel model)
    {
        using var reader = new StringReader(model.ToStepString());
        return Assert.Single(StepReader.Read(reader).OfType("IFCPROPERTYSINGLEVALUE")).GetRaw(2)!;
    }

    // Spaces and the print control directives \N\ and \F\ separate tokens, around the literal and around the value
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, @"IFCLABEL('Fire'\N\)", "IFCLABEL('Fire')")]
    [InlineData(IfcSchema.Ifc4, @"IFCLABEL('Fire'\N\)", "IFCLABEL('Fire')")]
    [InlineData(IfcSchema.Ifc4, @"IFCLABEL(\F\ 'Fire' \N\)", "IFCLABEL('Fire')")]
    [InlineData(IfcSchema.Ifc4, @"\N\IFCLABEL('Fire')\F\", "IFCLABEL('Fire')")]
    [InlineData(IfcSchema.Ifc4, @"IFCLABEL('Fi\N\re')", "IFCLABEL('Fire')")]
    [InlineData(IfcSchema.Ifc4, @"IFCBINARY(""0FF""\N\)", @"IFCBINARY(""0FF"")")]
    [InlineData(IfcSchema.Ifc2x3, @"IFCLENGTHMEASURE(3.5\N\)", "IFCLENGTHMEASURE(3.5)")]
    public void Save_KeepsTheTypeOfAValueWithPrintControlsAroundIt(IfcSchema schema, string nominal, string saved)
    {
        var source = Opened(nominal, schema);
        Assert.Equal(saved, SavedNominal(source));
    }

    // A lone surrogate decodes to no character, so it is not kept as a typed string; a pair and U+FFFD are
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, @"\X2\D83D\X0\", false)]
    [InlineData(IfcSchema.Ifc4, @"\X2\D83D\X0\", false)]
    [InlineData(IfcSchema.Ifc4, @"\X2\DE00\X0\", false)]
    [InlineData(IfcSchema.Ifc4, @"\X2\D83D0041\X0\", false)]
    [InlineData(IfcSchema.Ifc2x3, @"\X2\D83DDE00\X0\", true)]
    [InlineData(IfcSchema.Ifc4, @"\X2\D83DDE00\X0\", true)]
    [InlineData(IfcSchema.Ifc4, @"\X2\FFFD\X0\", true)]
    public void Save_KeepsAStringTypeOnlyWhenItsEscapesDecodeToUnicode(IfcSchema schema, string escapes, bool kept)
    {
        string saved = SavedNominal(Opened($"IFCLABEL('{escapes}')", schema));
        Assert.StartsWith(kept ? "IFCLABEL(" : "IFCTEXT(", saved, StringComparison.Ordinal);
    }

    // A project assignment with a member that cannot be resolved may hold a second length unit, so the default is unknown
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_FallsBackToTextWhenAProjectUnitCannotBeResolved(IfcSchema schema)
    {
        const string nominal = "IFCLENGTHMEASURE(3.5)";
        var source = Opened(nominal, schema, edit: step =>
        {
            using var reader = new StringReader(step);
            string units = Assert.Single(StepReader.Read(reader).OfType("IFCUNITASSIGNMENT")).RawArgs;
            return step.Replace($"IFCUNITASSIGNMENT({units})", $"IFCUNITASSIGNMENT({units[..^1]},#99999))", StringComparison.Ordinal);
        });
        Assert.Equal("IFCTEXT('3.5')", SavedNominal(source));
        // The same project without the unresolved member keeps the measure
        Assert.Equal(0.0035, ReadLengthInMetres(Opened(nominal, schema).ToStepString()), 12);
    }

    // A conversion factor is trusted only from records of the declared shape
    [Theory]
    [InlineData("IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.),#9001)", "'scaled'", true)]
    [InlineData("IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.),#9001,$)", "'scaled'", false)]
    [InlineData("IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.),#9001)", "$", false)]
    [InlineData("IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.),#9001)", "123", false)]
    [InlineData("IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.),#9001)", "'a' 'b'", false)]
    [InlineData("IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.\\N\\),#9001)", "'scaled'", true)]
    [InlineData("IFCMEASUREWITHUNIT(\\N\\IFCLENGTHMEASURE(2.),#9001)", "'scaled'", true)]
    [InlineData("IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.\\N\\5),#9001)", "'scaled'", false)]
    public void Save_UsesAConversionFactorOnlyFromWellFormedRecords(string measure, string name, bool kept)
    {
        const string nominal = "IFCLENGTHMEASURE(3.5)";
        foreach (var schema in new[] { IfcSchema.Ifc2x3, IfcSchema.Ifc4 })
        {
            var source = Opened(nominal, schema, edit: step => step
                .Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
                    $"#9000=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0);\n#9001=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);\n" +
                    $"#9002={measure};\n#9003=IFCCONVERSIONBASEDUNIT(#9000,.LENGTHUNIT.,{name},#9002);\n")
                .Replace($",{nominal},$);", $",{nominal},#9003);", StringComparison.Ordinal));
            if (kept) Assert.Equal(7, ReadLengthInMetres(source.ToStepString()), 12);
            else Assert.Equal("IFCTEXT('3.5')", SavedNominal(source));
        }
    }

    // Print control directives between the tokens of a complex number or a binary contribute nothing, so the value keeps its type
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCCOMPLEXNUMBER((\\F\\1.\\N\\,\\F\\2.\\N\\))", "IFCCOMPLEXNUMBER((1.,2.))")]
    [InlineData(IfcSchema.Ifc4, "IFCCOMPLEXNUMBER((\\F\\1.\\N\\,\\F\\2.\\N\\))", "IFCCOMPLEXNUMBER((1.,2.))")]
    [InlineData(IfcSchema.Ifc4, "IFCBINARY(\"0F\\N\\F\")", "IFCBINARY(\"0FF\")")]
    [InlineData(IfcSchema.Ifc4, "IFCBINARY(\"\\N\\0\\F\\FF\")", "IFCBINARY(\"0FF\")")]
    public void Save_KeepsTheTypeOfAValueWithPrintControlsBetweenItsTokens(IfcSchema schema, string nominal, string saved)
    {
        var model = Opened(nominal, schema);
        Assert.Contains($",$,{saved},$);", model.ToStepString(), StringComparison.Ordinal);
    }

    // An omitted or non-unit member of the project's unit assignment leaves no default, with or without print controls
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "$")]
    [InlineData(IfcSchema.Ifc4, "$")]
    [InlineData(IfcSchema.Ifc2x3, "#9998")]
    [InlineData(IfcSchema.Ifc4, "#9998")]
    public void Save_FallsBackToTextWhenAProjectUnitAssignmentHasANonUnitMember(IfcSchema schema, string member)
    {
        const string nominal = "IFCLENGTHMEASURE(3.5)";
        var source = Opened(nominal, schema, edit: step =>
        {
            using var reader = new StringReader(step);
            string units = Assert.Single(StepReader.Read(reader).OfType("IFCUNITASSIGNMENT")).RawArgs;
            var replaced = step.Replace($"IFCUNITASSIGNMENT({units})", $"IFCUNITASSIGNMENT({units[..^1]},\\N\\{member}))", StringComparison.Ordinal);
            return replaced.Insert(replaced.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
                "#9998=IFCCARTESIANPOINT((0.,0.,0.));\n");
        });
        Assert.Equal("IFCTEXT('3.5')", SavedNominal(source));
    }

    // IfcMeasureWithUnit takes any IfcValue, so a degree may give its factor as a ratio; a rounded degree factor is read
    // as the degree IfcIO writes, so an unedited angle keeps its number
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCRATIOMEASURE(0.017453292519943278)")]
    [InlineData(IfcSchema.Ifc4, "IFCRATIOMEASURE(0.017453292519943278)")]
    [InlineData(IfcSchema.Ifc2x3, "IFCPLANEANGLEMEASURE(0.0174532925199433)")]
    [InlineData(IfcSchema.Ifc4, "IFCPLANEANGLEMEASURE(0.0174532925199433)")]
    [InlineData(IfcSchema.Ifc4, "IFCPLANEANGLEMEASURE(0.01745329252)")]
    public void Save_KeepsAnAngleInADegreeProject(IfcSchema schema, string factor)
    {
        var source = Opened("IFCPLANEANGLEMEASURE(90.)", schema, edit: step => System.Text.RegularExpressions.Regex.Replace(step,
            @"IFCMEASUREWITHUNIT\(IFCPLANEANGLEMEASURE\([^)]*\),", $"IFCMEASUREWITHUNIT({factor},"));
        Assert.Equal(IfcPlaneAngleUnit.Degree, source.AngleUnit);
        Assert.Equal("IFCPLANEANGLEMEASURE(90.)", SavedNominal(source));
    }

    // Only the degree rounded to the factor's own precision is read as IfcIO's degree; another factor near it converts
    // as written, for the project's unit and for the same unit given on the property
    [Theory]
    [InlineData("0.017453293", "360.")]
    [InlineData("0.0174532925", "360.")]
    [InlineData("0.01745329252", "360.")]
    [InlineData("0.017453292519943295", "360.")]
    [InlineData("0.0174533099", "360.00035848940325")]
    public void Save_ConvertsADegreeAtItsDeclaredValueUnlessItIsARounding(string factor, string saved)
    {
        foreach (var schema in new[] { IfcSchema.Ifc2x3, IfcSchema.Ifc4 })
        foreach (bool explicitUnit in new[] { false, true })
        {
            var source = Opened("IFCPLANEANGLEMEASURE(360.)", schema, edit: step =>
            {
                step = System.Text.RegularExpressions.Regex.Replace(step,
                    @"IFCMEASUREWITHUNIT\(IFCPLANEANGLEMEASURE\([^)]*\),", $"IFCMEASUREWITHUNIT(IFCPLANEANGLEMEASURE({factor}),");
                if (!explicitUnit) return step;
                string unit = System.Text.RegularExpressions.Regex.Match(step,
                    @"(#\d+)\s*=\s*IFCCONVERSIONBASEDUNIT\(#\d+,\.PLANEANGLEUNIT\.").Groups[1].Value;
                Assert.NotEmpty(unit);
                return step.Replace("IFCPLANEANGLEMEASURE(360.),$);", $"IFCPLANEANGLEMEASURE(360.),{unit});", StringComparison.Ordinal);
            });
            Assert.Equal(IfcPlaneAngleUnit.Degree, source.AngleUnit);
            Assert.Equal($"IFCPLANEANGLEMEASURE({saved})", SavedNominal(source));
        }
    }

    // A conversion unit #9003 of two metres, given on a length of 3.5
    private static IfcModel OpenedWithScaledUnit(IfcSchema schema, Func<string, string> edit) =>
        Opened("IFCLENGTHMEASURE(3.5)", schema, edit: step => edit(step
            .Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
                "#9000=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0);\n#9001=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);\n" +
                "#9002=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.),#9001);\n#9003=IFCCONVERSIONBASEDUNIT(#9000,.LENGTHUNIT.,'scaled',#9002);\n")
            .Replace(",IFCLENGTHMEASURE(3.5),$);", ",IFCLENGTHMEASURE(3.5),#9003);", StringComparison.Ordinal)));

    private static string Replaced(string step, string old, string replacement)
    {
        Assert.Contains(old, step, StringComparison.Ordinal);
        return step.Replace(old, replacement, StringComparison.Ordinal);
    }

    // Print control directives separate the unit token and the tokens of each record it is read from
    [Theory]
    [InlineData(",#9003);", ",#9003);")]
    [InlineData(",#9003);", @",\F\#9003\N\);")]
    [InlineData("'scaled',#9002)", @"'scaled',#9002\N\)")]
    [InlineData(",#9001);", @",#9001\N\);")]
    [InlineData("(#9000,", @"(\N\#9000\N\,")]
    [InlineData("(1,0,0,0,0,0,0)", @"(1\N\,0,0,0,0,0,\F\0)")]
    [InlineData("*,.LENGTHUNIT.,$,.METRE.)", @"*\N\,\F\.LENGTHUNIT.,$\N\,.METRE.\N\)")]
    public void Save_ReadsAnExplicitUnitWithPrintControlsAroundItsTokens(string old, string replacement)
    {
        foreach (var schema in new[] { IfcSchema.Ifc2x3, IfcSchema.Ifc4 })
            Assert.Equal(7, ReadLengthInMetres(OpenedWithScaledUnit(schema, step => Replaced(step, old, replacement)).ToStepString()), 12);
    }

    // A missing last member is not an omitted one that the factor can be read without
    [Theory]
    [InlineData(",#9001);", ",#9001,);")]
    [InlineData(",#9001);", @",#9001,\N\);")]
    [InlineData("'scaled',#9002)", "'scaled',#9002,)")]
    [InlineData("(1,0,0,0,0,0,0)", "(1,0,0,0,0,0,0,)")]
    [InlineData("$,.METRE.)", "$,.METRE.,)")]
    public void Save_FallsBackToTextForATrailingCommaInAUnitRecord(string old, string replacement)
    {
        foreach (var schema in new[] { IfcSchema.Ifc2x3, IfcSchema.Ifc4 })
            Assert.Equal("IFCTEXT('3.5')", SavedNominal(OpenedWithScaledUnit(schema, step => Replaced(step, old, replacement))));
    }

    // {0} is the project's own list of units and {1} a second length unit
    [Theory]
    [InlineData("IFCUNITASSIGNMENT(({0}))", true)]
    [InlineData(@"IFCUNITASSIGNMENT(\N\(\F\{0}\N\)\F\)", true)]
    [InlineData("IFCUNITASSIGNMENT(({0}),)", false)]
    [InlineData("IFCUNITASSIGNMENT(({0},))", false)]
    [InlineData("IFCUNITASSIGNMENT(({0}),$)", false)]
    [InlineData("IFCUNITASSIGNMENT(({0},{1}))", false)]
    public void Save_ReadsAProjectDefaultOnlyFromAWellFormedAssignment(string assignment, bool kept)
    {
        const string nominal = "IFCLENGTHMEASURE(3.5)";
        foreach (var schema in new[] { IfcSchema.Ifc2x3, IfcSchema.Ifc4 })
        {
            var source = Opened(nominal, schema, edit: step =>
            {
                using var reader = new StringReader(step);
                string units = Assert.Single(StepReader.Read(reader).OfType("IFCUNITASSIGNMENT")).RawArgs;
                string replaced = Replaced(step, $"IFCUNITASSIGNMENT({units})",
                    string.Format(CultureInfo.InvariantCulture, assignment, units[1..^1], "#9001"));
                return replaced.Insert(replaced.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
                    "#9001=IFCSIUNIT(*,\\N\\.LENGTHUNIT.\\N\\,$,.METRE.);\n");
            });
            Assert.Equal(kept ? nominal : "IFCTEXT('3.5')", SavedNominal(source));
        }
    }

    // A unit given as '$' stays omitted, and the project's reference to its assignment stays readable
    [Theory]
    [InlineData("IFCLABEL('Fire')", @"IFCLABEL\('Fire'\),\$\);", @"IFCLABEL('Fire'),$\N\);")]
    [InlineData("IFCLENGTHMEASURE(3.5)", @"IFCLENGTHMEASURE\(3\.5\),\$\);", @"IFCLENGTHMEASURE(3.5),\F\$\N\);")]
    [InlineData("IFCLENGTHMEASURE(3.5)", @"(IFCPROJECT\(.*,#\d+)\);", @"$1\N\);")]
    public void Save_KeepsTheTypeWithPrintControlsAroundAnOmittedUnitOrTheProjectUnits(string nominal, string pattern, string replacement)
    {
        foreach (var schema in new[] { IfcSchema.Ifc2x3, IfcSchema.Ifc4 })
        {
            var source = Opened(nominal, schema, edit: step =>
            {
                Assert.Matches(pattern, step);
                return System.Text.RegularExpressions.Regex.Replace(step, pattern, replacement);
            });
            Assert.Equal(nominal, SavedNominal(source));
        }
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

    // A string is written with the writer's escapes: a raw non-ASCII character, or a supplementary character as a
    // legacy surrogate pair in \X2\, reads back the same in any reader
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCLABEL('Café')", "Café", "IFCLABEL('Caf\\X\\E9')")]
    [InlineData(IfcSchema.Ifc4, "IFCLABEL('Café')", "Café", "IFCLABEL('Caf\\X\\E9')")]
    [InlineData(IfcSchema.Ifc4, "IFCLABEL('It''s \\X2\\00E9\\X0\\')", "It's é", "IFCLABEL('It''s \\X\\E9')")]
    [InlineData(IfcSchema.Ifc4, "IFCTEXT('\\X2\\D83DDE00\\X0\\')", "\U0001F600", "IFCTEXT('\\X4\\0001F600\\X0\\')")]
    [InlineData(IfcSchema.Ifc2x3, "IFCIDENTIFIER('\\X2\\D83DDE00\\X0\\')", "\U0001F600", "IFCIDENTIFIER('\\X4\\0001F600\\X0\\')")]
    public void Save_WritesAnImportedStringWithTheWritersEscapes(IfcSchema schema, string nominal, string decoded, string written)
    {
        var source = Opened(nominal, schema);
        Assert.Equal(decoded, Property(source).Value);
        string saved = source.ToStepString();
        Assert.Contains($",$,{written},$);", saved, StringComparison.Ordinal);
        Assert.All(saved, c => Assert.True(c < 128, $"U+{(int)c:X4} written as it is"));
        using var reader = new StringReader(saved);
        var step = StepReader.Read(reader);
        var property = Assert.Single(step.OfType("IFCPROPERTYSINGLEVALUE"));
        string raw = property.GetRaw(2)!;
        Assert.Equal(decoded, StepEntity.DecodeString(raw.AsSpan(raw.IndexOf('(', StringComparison.Ordinal) + 1, raw.Length - raw.IndexOf('(', StringComparison.Ordinal) - 2)));
    }

    // A conversion factor that overflows when divided by the project's still converts a representable length
    [Theory]
    [InlineData("1.E-305", "1.E+308")]
    [InlineData("1.E-302", "1.E+305")]
    public void Save_ConvertsALengthWithAnExtremeUnitFactor(string magnitude, string metresPerUnit)
    {
        var source = Opened($"IFCLENGTHMEASURE({magnitude})", IfcSchema.Ifc4, edit: step => step
            .Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
                "#9997=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);\n#9998=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(" + metresPerUnit + "),#9997);\n" +
                "#9996=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0);\n#9999=IFCCONVERSIONBASEDUNIT(#9996,.LENGTHUNIT.,'large',#9998);\n")
            .Replace($",IFCLENGTHMEASURE({magnitude}),$);", $",IFCLENGTHMEASURE({magnitude}),#9999);", StringComparison.Ordinal));
        Assert.Equal(1000, ReadLengthInMetres(source.ToStepString()), 9);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "1.E+16", "3.E-308 1.E-16 1.E+308")]
    [InlineData(IfcSchema.Ifc4, "1.E+16", "3.E-308 1.E-16 1.E+308")]
    [InlineData(IfcSchema.Ifc2x3, "3.E-324", "1.E+308")]
    [InlineData(IfcSchema.Ifc4, "3.E-324", "1.E+308")]
    [InlineData(IfcSchema.Ifc4, "3.E-325", "1.E+308")]
    [InlineData(IfcSchema.Ifc4, "1.E-311", "1.E+308 1.E+308")]
    public void Save_ConvertsFromDecimalTokensBeforeRoundingToBinary(IfcSchema schema, string magnitude, string factors)
    {
        string[] conversion = factors.Split(' ');
        string nominal = $"IFCLENGTHMEASURE({magnitude})";
        var source = Opened(nominal, schema, edit: step => AddLengthOverride(step, nominal,
            conversion.Select(factor => $"IFCLENGTHMEASURE({factor})")));

        // These source tokens have integer significands. Multiply those and sum the exponents separately.
        int significand = 1, exponent = 0;
        foreach (string token in conversion.Prepend(magnitude))
        {
            string[] parts = token.Split(".E", StringSplitOptions.None);
            significand *= int.Parse(parts[0], CultureInfo.InvariantCulture);
            exponent += int.Parse(parts[1], CultureInfo.InvariantCulture);
        }
        double expectedMetres = double.Parse(FormattableString.Invariant($"{significand}E{exponent}"), CultureInfo.InvariantCulture);
        string saved = source.ToStepString();
        Assert.InRange(ReadLengthInMetres(saved) / expectedMetres, 1 - 1e-15, 1 + 1e-15);
        using var reader = new StringReader(saved);
        Assert.InRange(ReadLengthInMetres(IfcModel.Open(reader).ToStepString()) / expectedMetres, 1 - 1e-15, 1 + 1e-15);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCBOOLEAN(2.)")]
    [InlineData(IfcSchema.Ifc4, "IFCBOOLEAN(2.)")]
    [InlineData(IfcSchema.Ifc4, "IFCLENGTHMEASURE(2)")]
    [InlineData(IfcSchema.Ifc4, "IFCLENGTHMEASURE(2.,3.)")]
    [InlineData(IfcSchema.Ifc4, "IFCAREAMEASURE(2.)")]
    [InlineData(IfcSchema.Ifc4, "2.")]
    public void Save_DoesNotKeepTheMeasureWithAnInvalidConversionFactor(IfcSchema schema, string factor)
    {
        const string nominal = "IFCLENGTHMEASURE(3.5)";
        var source = Opened(nominal, schema, edit: step => AddLengthOverride(step, nominal, [factor]));
        using var reader = new StringReader(source.ToStepString());
        Assert.Equal("IFCTEXT('3.5')", Assert.Single(StepReader.Read(reader).OfType("IFCPROPERTYSINGLEVALUE")).GetRaw(2));
        var control = Opened(nominal, schema, edit: step => AddLengthOverride(step, nominal, ["IFCLENGTHMEASURE(2.)"]));
        Assert.Equal(7, ReadLengthInMetres(control.ToStepString()), 12);
    }

    // IfcNamedUnit.WR1: a factor is used only when the unit's dimensions are those of its type
    [Theory]
    [InlineData("IFCLENGTHMEASURE", "LENGTHUNIT", "METRE", "1,0,0,0,0,0,0", "0,1,0,0,0,0,0")]
    [InlineData("IFCAREAMEASURE", "AREAUNIT", "SQUARE_METRE", "2,0,0,0,0,0,0", "1,0,0,0,0,0,0")]
    [InlineData("IFCVOLUMEMEASURE", "VOLUMEUNIT", "CUBIC_METRE", "3,0,0,0,0,0,0", "2,0,0,0,0,0,0")]
    [InlineData("IFCPLANEANGLEMEASURE", "PLANEANGLEUNIT", "RADIAN", "0,0,0,0,0,0,0", "1,0,0,0,0,0,0")]
    public void Save_UsesAConversionFactorOnlyWithTheDimensionsOfItsType(
        string measure, string unitType, string siUnit, string dimensions, string wrongDimensions)
    {
        string nominal = $"{measure}(3.5)";
        foreach (var schema in new[] { IfcSchema.Ifc2x3, IfcSchema.Ifc4 })
        {
            string? Saved(string exponents)
            {
                var source = Opened(nominal, schema, edit: step => step
                    .Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
                        $"#9000=IFCDIMENSIONALEXPONENTS({exponents});\n#9001=IFCSIUNIT(*,.{unitType}.,$,.{siUnit}.);\n" +
                        $"#9002=IFCMEASUREWITHUNIT({measure}(2.),#9001);\n#9003=IFCCONVERSIONBASEDUNIT(#9000,.{unitType}.,'scaled',#9002);\n")
                    .Replace($",{nominal},$);", $",{nominal},#9003);", StringComparison.Ordinal));
                using var reader = new StringReader(source.ToStepString());
                return Assert.Single(StepReader.Read(reader).OfType("IFCPROPERTYSINGLEVALUE")).GetRaw(2);
            }

            Assert.StartsWith($"{measure}(", Saved(dimensions), StringComparison.Ordinal);
            Assert.Equal("IFCTEXT('3.5')", Saved(wrongDimensions));
        }
    }

    // The unit with identifier 9003 is the inner step of the chain, 9005 the unit the property names
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 9005, "$")]
    [InlineData(IfcSchema.Ifc4, 9005, "$")]
    [InlineData(IfcSchema.Ifc2x3, 9003, "$")]
    [InlineData(IfcSchema.Ifc4, 9003, "$")]
    [InlineData(IfcSchema.Ifc4, 9005, "#9999")]
    [InlineData(IfcSchema.Ifc4, 9005, "#9001")]
    [InlineData(IfcSchema.Ifc4, 9005, "#9100")]
    [InlineData(IfcSchema.Ifc4, 9005, "#9101")]
    [InlineData(IfcSchema.Ifc4, 9005, "#9102")]
    public void Save_DoesNotKeepTheMeasureThroughAUnitWithoutValidDimensions(IfcSchema schema, int unitId, string dimensions)
    {
        const string nominal = "IFCLENGTHMEASURE(3.5)";
        string[] factors = ["IFCLENGTHMEASURE(2.)", "IFCLENGTHMEASURE(1.)"];
        var source = Opened(nominal, schema, edit: step =>
        {
            string edited = AddLengthOverride(step, nominal, factors);
            string unit = FormattableString.Invariant($"#{unitId}=IFCCONVERSIONBASEDUNIT(#9000,");
            Assert.Contains(unit, edited, StringComparison.Ordinal);
            edited = edited.Replace(unit, FormattableString.Invariant($"#{unitId}=IFCCONVERSIONBASEDUNIT({dimensions},"), StringComparison.Ordinal);
            return edited.Insert(edited.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
                "#9100=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0);\n#9101=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0,0);\n" +
                "#9102=IFCDIMENSIONALEXPONENTS(1.,0,0,0,0,0,0);\n");
        });
        using var reader = new StringReader(source.ToStepString());
        Assert.Equal("IFCTEXT('3.5')", Assert.Single(StepReader.Read(reader).OfType("IFCPROPERTYSINGLEVALUE")).GetRaw(2));
        var control = Opened(nominal, schema, edit: step => AddLengthOverride(step, nominal, factors));
        Assert.Equal(7, ReadLengthInMetres(control.ToStepString()), 12);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_DoesNotKeepTheMeasureOfAProjectUnitWithWrongDimensions(IfcSchema schema)
    {
        var source = Opened("IFCLENGTHMEASURE(3.5)", schema, IfcLengthUnit.Foot, step => step.Replace(
            "IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0)", "IFCDIMENSIONALEXPONENTS(0,1,0,0,0,0,0)", StringComparison.Ordinal));
        Assert.Contains(",$,IFCTEXT('3.5'),$);", source.ToStepString(), StringComparison.Ordinal);
        var control = Opened("IFCLENGTHMEASURE(3.5)", schema, IfcLengthUnit.Foot);
        Assert.Contains(",$,IFCLENGTHMEASURE(3.5),$);", control.ToStepString(), StringComparison.Ordinal);
    }

    private static string AddLengthOverride(string step, string nominal, IEnumerable<string> factors)
    {
        var units = new System.Text.StringBuilder("#9000=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0);\n#9001=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);\n");
        int unitId = 9001;
        foreach (string factor in factors)
        {
            units.AppendLine(FormattableString.Invariant($"#{unitId + 1}=IFCMEASUREWITHUNIT({factor},#{unitId});"));
            units.AppendLine(FormattableString.Invariant($"#{unitId + 2}=IFCCONVERSIONBASEDUNIT(#9000,.LENGTHUNIT.,'scaled',#{unitId + 1});"));
            unitId += 2;
        }
        return step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), units.ToString())
            .Replace($",{nominal},$);", FormattableString.Invariant($",{nominal},#{unitId});"), StringComparison.Ordinal);
    }

    [Fact]
    public void Save_DoesNotShortenAConvertedSubnormalToADifferentDecimalMagnitude()
    {
        const string nominal = "IFCLENGTHMEASURE(4.9406564584124654E-327)";
        var source = Opened(nominal, edit: step => AddLengthOverride(step, nominal, ["IFCLENGTHMEASURE(1.)"]));
        using var reader = new StringReader(source.ToStepString());
        var property = Assert.Single(StepReader.Read(reader).OfType("IFCPROPERTYSINGLEVALUE"));
        Assert.Equal("IFCLENGTHMEASURE(4.9406564584124654E-324)", property.GetRaw(2));
        Assert.Null(property.GetRaw(3));
    }

    [Theory]
    [InlineData("3.E-327", "1.")]
    [InlineData("1.E+308", "2.")]
    public void Save_WritesTextWhenTheConvertedMagnitudeCannotBeRepresented(string value, string factor)
    {
        string nominal = $"IFCLENGTHMEASURE({value})";
        var source = Opened(nominal, edit: step => AddLengthOverride(step, nominal, [$"IFCLENGTHMEASURE({factor})"]));
        using var reader = new StringReader(source.ToStepString());
        Assert.Equal($"IFCTEXT('{value}')", Assert.Single(StepReader.Read(reader).OfType("IFCPROPERTYSINGLEVALUE")).GetRaw(2));
    }
}
