using System.Text.RegularExpressions;
using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

// Measures of kinds that IfcIO declares no project unit for keep their type and the unit they were read with
public class PropertyMeasureUnitTests
{
    private const string ThermalTransmittanceUnit =
        "#9001=IFCSIUNIT(*,.POWERUNIT.,$,.WATT.);\n" +
        "#9002=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);\n" +
        "#9003=IFCSIUNIT(*,.THERMODYNAMICTEMPERATUREUNIT.,$,.KELVIN.);\n" +
        "#9004=IFCDERIVEDUNITELEMENT(#9001,1);\n" +
        "#9005=IFCDERIVEDUNITELEMENT(#9002,-2);\n" +
        "#9006=IFCDERIVEDUNITELEMENT(#9003,-1);\n" +
        "#9007=IFCDERIVEDUNIT((#9004,#9005,#9006),.THERMALTRANSMITTANCEUNIT.,$);\n";

    private const string MassUnits =
        "#9010=IFCSIUNIT(*,.MASSUNIT.,.KILO.,.GRAM.);\n" +
        "#9011=IFCDIMENSIONALEXPONENTS(0,1,0,0,0,0,0);\n" +
        "#9012=IFCMEASUREWITHUNIT(IFCMASSMEASURE(0.45359237),#9010);\n" +
        "#9013=IFCCONVERSIONBASEDUNIT(#9011,.MASSUNIT.,'pound',#9012);\n" +
        "#9014=IFCSIUNIT(*,.TIMEUNIT.,.MILLI.,.SECOND.);\n" +
        "#9015=IFCSIUNIT(*,.MASSUNIT.,$,.GRAM.);\n";

    // An opened model whose one property holds the nominal value with the given unit. The project's unit assignment
    // also lists projectUnits, and records are added to the file
    private static IfcModel Opened(IfcSchema schema, string nominal, string unit = "$", string projectUnits = "", string records = "")
    {
        using var reader = new StringReader(Source(schema, nominal, unit, projectUnits, records));
        return IfcModel.Open(reader);
    }

    private static string Source(IfcSchema schema, string nominal, string unit, string projectUnits, string records, IfcModel? model = null, bool withType = false)
    {
        model ??= IfcModel.Create("Units", schema);
        var element = model.AddExtrudedRectangle("Sample", 8, 4, 2, ifcType: "IFCBUILDINGELEMENTPROXY");
        element.GetOrCreatePropertySet("Pset_Test").Add("Value", "placeholder");
        if (withType)
        {
            var type = model.GetOrCreateType("Sample type", "IFCBUILDINGELEMENTPROXYTYPE");
            type.GetOrCreatePropertySet("Pset_Type").Add("Value", "placeholder");
            element.TypeProduct = type;
        }
        string step = model.ToStepString().Replace(",IFCTEXT('placeholder'),$);", $",{nominal},{unit});", StringComparison.Ordinal);
        Assert.DoesNotContain("placeholder", step, StringComparison.Ordinal);
        if (projectUnits.Length > 0)
            step = Regex.Replace(step, @"IFCUNITASSIGNMENT\(\((.*?)\)\)", m => $"IFCUNITASSIGNMENT(({m.Groups[1].Value},{projectUnits}))");
        int end = step.LastIndexOf("ENDSEC;", StringComparison.Ordinal);
        return step[..end] + records + step[end..];
    }

    // An opened model whose one type property holds the nominal value with the given unit
    private static IfcModel OpenedType(IfcSchema schema, string nominal, string unit, string records = "",
        string? typeGlobalId = null, string wallName = "Wall A")
    {
        var model = IfcModel.Create("Units", schema);
        var wall = model.AddExtrudedRectangle(wallName, 8, 4, 2, ifcType: "IFCWALL");
        var type = model.GetOrCreateType("Sample type", "IFCWALLTYPE");
        if (typeGlobalId is not null) type.GlobalId = typeGlobalId;
        type.GetOrCreatePropertySet("Pset_Type").Add("Value", "placeholder");
        wall.TypeProduct = type;
        string step = model.ToStepString().Replace(",IFCTEXT('placeholder'),$);", $",{nominal},{unit});", StringComparison.Ordinal);
        Assert.DoesNotContain("placeholder", step, StringComparison.Ordinal);
        int end = step.LastIndexOf("ENDSEC;", StringComparison.Ordinal);
        using var reader = new StringReader(step[..end] + records + step[end..]);
        return IfcModel.Open(reader);
    }

    private static StepFile Read(string step)
    {
        using var reader = new StringReader(step);
        return StepReader.Read(reader);
    }

    private static StepEntity SavedProperty(StepFile file) => Assert.Single(file.OfType("IFCPROPERTYSINGLEVALUE"));

    // The written unit with every record it refers to, as "TYPE(args)" with references replaced by those records
    private static string Describe(StepFile file, int? id)
    {
        var entity = file.Find(id) ?? throw new Xunit.Sdk.XunitException($"#{id} is missing");
        var arguments = entity.Arguments.Select(argument =>
            argument.StartsWith('#') ? Describe(file, StepEntity.ParseRef(argument))
            : argument.StartsWith('(') ? "(" + string.Join(",", StepEntity.ParseArguments(argument[1..^1]).Select(a => Describe(file, StepEntity.ParseRef(a)))) + ")"
            : argument);
        return $"{entity.Type}({string.Join(",", arguments)})";
    }

    private static void AssertKeeps(IfcModel model, string nominal, string? unit)
    {
        // Saved twice: the unit survives a second round trip too
        for (int round = 0; round < 2; round++)
        {
            string saved = model.ToStepString();
            var property = SavedProperty(Read(saved));
            Assert.Equal(nominal, property.GetRaw(2));
            if (unit is null) Assert.True(property.IsNullParameter(3));
            else Assert.Equal(unit, Describe(Read(saved), property.GetRef(3)));
            using var reader = new StringReader(saved);
            model = IfcModel.Open(reader);
        }
    }

    private const string DescribedThermalTransmittanceUnit =
        "IFCDERIVEDUNIT((IFCDERIVEDUNITELEMENT(IFCSIUNIT(*,.POWERUNIT.,$,.WATT.),1)," +
        "IFCDERIVEDUNITELEMENT(IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.),-2)," +
        "IFCDERIVEDUNITELEMENT(IFCSIUNIT(*,.THERMODYNAMICTEMPERATUREUNIT.,$,.KELVIN.),-1)),.THERMALTRANSMITTANCEUNIT.,$)";

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Save_DistinguishesDecoratedAndDanglingProjectAssignments(IfcSchema schema, bool dangling)
    {
        string source = Source(schema, "IFCMASSMEASURE(12.5)", "$", "#9010", MassUnits);
        source = Regex.Replace(source, @"(IFCPROJECT\([^;]*,)(#\d+)(\);)",
            m => m.Groups[1].Value + (dangling ? "#9999" : m.Groups[2].Value + @"\N\") + m.Groups[3].Value);
        using var reader = new StringReader(source);
        AssertKeeps(IfcModel.Open(reader), dangling ? "IFCTEXT('12.5')" : "IFCMASSMEASURE(12.5)",
            dangling ? null : "IFCSIUNIT(*,.MASSUNIT.,.KILO.,.GRAM.)");
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4, "IFCMASSMEASURE(12.5)")]
    [InlineData(IfcSchema.Ifc2x3, "IFCTEXT('12.5')")]
    public void Save_OnlyTreatsAnOmittedAssignmentAsAbsentWhenItIsOptional(IfcSchema schema, string expected)
    {
        string source = Source(schema, "IFCMASSMEASURE(12.5)", "$", "#9010", MassUnits);
        using var reader = new StringReader(Regex.Replace(source, @"(IFCPROJECT\([^;]*,)#\d+\);", "$1$$);"));
        AssertKeeps(IfcModel.Open(reader), expected, null);
    }

    [Theory]
    [InlineData("none", false)]
    [InlineData("added", false)]
    [InlineData("imported", false)]
    [InlineData("added", true)]
    public void Save_DoesNotGiveAnImplicitlyUnitlessMeasureANewCurrency(string schedule, bool explicitUnit)
    {
        var model = Opened(IfcSchema.Ifc4, "IFCMONETARYMEASURE(8.)", explicitUnit ? "#9020" : "$",
            records: "#9020=IFCMONETARYUNIT('USD');\n");
        if (schedule == "added") model.AddCostSchedule("Estimate", "EUR");
        if (schedule == "imported")
        {
            var estimate = IfcModel.Create("Estimate", IfcSchema.Ifc4);
            estimate.AddCostSchedule("Estimate", "EUR");
            string source = Source(IfcSchema.Ifc4, "IFCMONETARYMEASURE(8.)", "$", "", "", estimate);
            int currencyId = Assert.Single(Read(source).OfType("IFCMONETARYUNIT")).Id;
            using var reader = new StringReader(source.Replace($",#{currencyId}));", "));", StringComparison.Ordinal));
            model = IfcModel.Open(reader);
            Assert.Single(model.CostSchedules);
        }

        var file = Read(model.ToStepString());
        var assignment = file.Find(Assert.Single(file.OfType("IFCPROJECT")).GetRef(8))!;
        var currencies = assignment.GetRefList(0).Select(id => file.Find(id)).Where(u => u?.Type == "IFCMONETARYUNIT").ToList();
        if (schedule == "none") Assert.Empty(currencies);
        else Assert.Equal(schedule == "added" ? "EUR" : "USD", Assert.Single(currencies)!.GetString(0));
        AssertKeeps(model, schedule == "none" || explicitUnit ? "IFCMONETARYMEASURE(8.)" : "IFCTEXT('8.')",
            explicitUnit ? "IFCMONETARYUNIT('USD')" : null);
    }

    // A list of unitless monetary values is not given the currency that the written project gains either
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_DoesNotGiveAnImplicitlyUnitlessListOfMeasuresANewCurrency(bool addCurrency)
    {
        string source = Source(IfcSchema.Ifc4, "IFCMONETARYMEASURE(8.)", "$", "", "")
            .Replace("IFCPROPERTYSINGLEVALUE('Value',$,IFCMONETARYMEASURE(8.),$)",
                "IFCPROPERTYLISTVALUE('Value',$,(IFCMONETARYMEASURE(8.),IFCMONETARYMEASURE(9.)),$)", StringComparison.Ordinal);
        Assert.Contains("IFCPROPERTYLISTVALUE", source, StringComparison.Ordinal);
        using var reader = new StringReader(source);
        var model = IfcModel.Open(reader);
        if (addCurrency) model.AddCostSchedule("Estimate", "EUR");

        var list = Assert.Single(Read(model.ToStepString()).OfType("IFCPROPERTYLISTVALUE"));
        Assert.Equal(addCurrency ? "(IFCTEXT('8.'),IFCTEXT('9.'))" : "(IFCMONETARYMEASURE(8.),IFCMONETARYMEASURE(9.))", list.GetRaw(2));
        Assert.True(list.IsNullParameter(3));
    }

    // Nor a list of unitless time values the seconds that an IFC2X3 work schedule makes the written project declare
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_DoesNotGiveAnImplicitlyUnitlessListOfTimeMeasuresTheTimeUnitOfAWorkSchedule(bool addSchedule)
    {
        string source = Source(IfcSchema.Ifc2x3, "IFCTIMEMEASURE(8.)", "$", "", "")
            .Replace("IFCPROPERTYSINGLEVALUE('Value',$,IFCTIMEMEASURE(8.),$)",
                "IFCPROPERTYLISTVALUE('Value',$,(IFCTIMEMEASURE(8.),IFCTIMEMEASURE(9.)),$)", StringComparison.Ordinal);
        Assert.Contains("IFCPROPERTYLISTVALUE", source, StringComparison.Ordinal);
        using var reader = new StringReader(source);
        var model = IfcModel.Open(reader);
        if (addSchedule) model.AddWorkSchedule("Plan");

        var list = Assert.Single(Read(model.ToStepString()).OfType("IFCPROPERTYLISTVALUE"));
        Assert.Equal(addSchedule ? "(IFCTEXT('8.'),IFCTEXT('9.'))" : "(IFCTIMEMEASURE(8.),IFCTIMEMEASURE(9.))", list.GetRaw(2));
        Assert.True(list.IsNullParameter(3));
    }

    // An IFC2X3 work schedule makes the written project declare seconds, which an unitless time measure would inherit
    [Theory]
    [InlineData(false, "$")]
    [InlineData(true, "$")]
    [InlineData(true, "#9014")]
    public void Save_DoesNotGiveAnImplicitlyUnitlessTimeMeasureTheTimeUnitOfAWorkSchedule(bool schedule, string unit)
    {
        var model = Opened(IfcSchema.Ifc2x3, "IFCTIMEMEASURE(12.5)", unit, records: MassUnits);
        if (schedule) model.AddWorkSchedule("Plan");
        var file = Read(model.ToStepString());
        var assignment = file.Find(Assert.Single(file.OfType("IFCPROJECT")).GetRef(8))!;
        Assert.Equal(schedule, assignment.GetRefList(0).Any(id => file.Find(id)?.GetRaw(1) == ".TIMEUNIT."));
        AssertKeeps(model, !schedule || unit != "$" ? "IFCTIMEMEASURE(12.5)" : "IFCTEXT('12.5')",
            unit == "$" ? null : "IFCSIUNIT(*,.TIMEUNIT.,.MILLI.,.SECOND.)");
    }

    // A derived unit labelled with the measure's kind is that kind only when its dimensions are those of the kind
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, true)]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc4, false)]
    public void Save_RejectsADerivedUnitWhoseDimensionsAreNotThoseOfItsKind(IfcSchema schema, bool explicitUnit)
    {
        string records = ThermalTransmittanceUnit.Replace("(#9002,-2)", "(#9002,-1)", StringComparison.Ordinal);
        var model = explicitUnit
            ? Opened(schema, "IFCTHERMALTRANSMITTANCEMEASURE(0.24)", "#9007", records: records)
            : Opened(schema, "IFCTHERMALTRANSMITTANCEMEASURE(0.24)", projectUnits: "#9007", records: records);
        AssertKeeps(model, "IFCTEXT('0.24')", null);
    }

    // IFC4 measures sound power in watts and sound pressure in pascals. IfcSIUnit gives those the kinds of power and
    // pressure. A sound level has no dimensions, and neither do both measures in IFC2X3.
    [Theory]
    [InlineData(IfcSchema.Ifc4, "IFCSOUNDPOWERMEASURE", "IFCSIUNIT(*,.POWERUNIT.,$,.WATT.)", true)]
    [InlineData(IfcSchema.Ifc4, "IFCSOUNDPRESSUREMEASURE", "IFCSIUNIT(*,.PRESSUREUNIT.,.MICRO.,.PASCAL.)", true)]
    [InlineData(IfcSchema.Ifc4, "IFCSOUNDPOWERMEASURE", "IFCSIUNIT(*,.PRESSUREUNIT.,$,.PASCAL.)", false)]
    [InlineData(IfcSchema.Ifc4, "IFCSOUNDPOWERLEVELMEASURE", "IFCSIUNIT(*,.POWERUNIT.,$,.WATT.)", false)]
    [InlineData(IfcSchema.Ifc4, "IFCSOUNDPRESSURELEVELMEASURE", "IFCSIUNIT(*,.PRESSUREUNIT.,$,.PASCAL.)", false)]
    [InlineData(IfcSchema.Ifc2x3, "IFCSOUNDPOWERMEASURE", "IFCSIUNIT(*,.POWERUNIT.,$,.WATT.)", false)]
    public void Save_KeepsTheSiUnitOfAnAcousticMeasure(IfcSchema schema, string measure, string unit, bool kept)
    {
        string records = $"#9030={unit};\n";
        AssertKeeps(Opened(schema, $"{measure}(0.5)", "#9030", records: records), kept ? $"{measure}(0.5)" : "IFCTEXT('0.5')", kept ? unit : null);
        // As a project unit it is the default of power or pressure, not of the acoustic measure
        AssertKeeps(Opened(schema, "IFCSOUNDPOWERMEASURE(0.5)", projectUnits: "#9030", records: records), "IFCSOUNDPOWERMEASURE(0.5)", null);
    }

    // MPa is exactly N/mm², so an explicit SI pressure unit is valid for a modulus of elasticity
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_AcceptsAnEquivalentExplicitUnitOfAnotherKindWhenItsDimensionsAgree(IfcSchema schema)
    {
        const string nominal = "IFCMODULUSOFELASTICITYMEASURE(210000.)";
        const string mpa = "IFCSIUNIT(*,.PRESSUREUNIT.,.MEGA.,.PASCAL.)";
        AssertKeeps(Opened(schema, nominal, "#9040", records: $"#9040={mpa};\n"), nominal, mpa);
        // As a project default the unit kind must still match the measure's own kind
        AssertKeeps(Opened(schema, nominal, projectUnits: "#9040", records: $"#9040={mpa};\n"), nominal, null);
        string records =
            "#9040=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);\n" +
            "#9041=IFCSIUNIT(*,.MASSUNIT.,$,.GRAM.);\n" +
            "#9042=IFCSIUNIT(*,.TIMEUNIT.,$,.SECOND.);\n" +
            "#9043=IFCDERIVEDUNITELEMENT(#9041,1);\n" +
            "#9044=IFCDERIVEDUNITELEMENT(#9040,-1);\n" +
            "#9045=IFCDERIVEDUNITELEMENT(#9042,-2);\n" +
            "#9046=IFCDERIVEDUNIT((#9043,#9044,#9045),.MODULUSOFELASTICITYUNIT.,$);\n";
        AssertKeeps(Opened(schema, nominal, "#9046", records: records), nominal,
            "IFCDERIVEDUNIT((IFCDERIVEDUNITELEMENT(IFCSIUNIT(*,.MASSUNIT.,$,.GRAM.),1)," +
            "IFCDERIVEDUNITELEMENT(IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.),-1)," +
            "IFCDERIVEDUNITELEMENT(IFCSIUNIT(*,.TIMEUNIT.,$,.SECOND.),-2)),.MODULUSOFELASTICITYUNIT.,$)");
    }

    // A monetary measure takes an IfcMonetaryUnit, which has no UnitType that a user-defined physical unit could share
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, ".EUR.")]
    [InlineData(IfcSchema.Ifc4, "'EUR'")]
    public void Save_RequiresAnIfcMonetaryUnitForAnExplicitMonetaryOverride(IfcSchema schema, string currency)
    {
        const string nominal = "IFCMONETARYMEASURE(99.5)";
        string records =
            "#9050=IFCDIMENSIONALEXPONENTS(0,1,0,0,0,0,0);\n" +
            "#9051=IFCCONTEXTDEPENDENTUNIT(#9050,.USERDEFINED.,'crates');\n" +
            $"#9052=IFCMONETARYUNIT({currency});\n";
        AssertKeeps(Opened(schema, nominal, "#9051", records: records), "IFCTEXT('99.5')", null);
        AssertKeeps(Opened(schema, nominal, "#9052", records: records), nominal, $"IFCMONETARYUNIT({currency})");
    }

    // A reader that keeps numbers as doubles gets zero or infinity from these, so the value is not the same measure
    [Theory]
    [InlineData("IFCHEATINGVALUEMEASURE", "1.E-400", false)]
    [InlineData("IFCHEATINGVALUEMEASURE", "1.E-300", true)]
    [InlineData("IFCPOWERMEASURE", "1.E+400", false)]
    [InlineData("IFCPOWERMEASURE", "-1.E-400", false)]
    [InlineData("IFCPOWERMEASURE", "0.E-400", true)]
    public void Save_KeepsOnlyMeasuresThatADoubleHolds(string measure, string value, bool kept)
    {
        foreach (var schema in new[] { IfcSchema.Ifc2x3, IfcSchema.Ifc4 })
            AssertKeeps(Opened(schema, $"{measure}({value})"), kept ? $"{measure}({value})" : $"IFCTEXT('{value}')", null);
    }

    // IfcMeasureWithUnit.UnitComponent gives the factor's unit, so its ValueComponent may be a context-dependent number
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_KeepsAConversionFactorGivenAsAContextDependentMeasure(IfcSchema schema)
    {
        const string factor = "IFCCONTEXTDEPENDENTMEASURE(0.45359237)";
        var model = Opened(schema, "IFCMASSMEASURE(3.)", "#9013", records: MassUnits.Replace("IFCMASSMEASURE(0.45359237)", factor, StringComparison.Ordinal));
        AssertKeeps(model, "IFCMASSMEASURE(3.)",
            $"IFCCONVERSIONBASEDUNIT(IFCDIMENSIONALEXPONENTS(0,1,0,0,0,0,0),.MASSUNIT.,'pound',IFCMEASUREWITHUNIT({factor},IFCSIUNIT(*,.MASSUNIT.,.KILO.,.GRAM.)))");
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_KeepsCompatibleExplicitUserDefinedUnitsButDoesNotUseThemAsDefaults(IfcSchema schema)
    {
        const string nominal = "IFCTHERMALTRANSMITTANCEMEASURE(0.24)";
        string records = ThermalTransmittanceUnit.Replace(".THERMALTRANSMITTANCEUNIT.,$", ".USERDEFINED.,'U-value'", StringComparison.Ordinal);
        string expected = DescribedThermalTransmittanceUnit.Replace(".THERMALTRANSMITTANCEUNIT.,$", ".USERDEFINED.,'U-value'", StringComparison.Ordinal);
        AssertKeeps(Opened(schema, nominal, "#9007", records: records), nominal, expected);
        AssertKeeps(Opened(schema, nominal, projectUnits: "#9007", records: records), nominal, null);
        AssertKeeps(Opened(schema, nominal, "#9007", records: records.Replace("(#9003,-1)", "(#9003,1)", StringComparison.Ordinal)),
            "IFCTEXT('0.24')", null);
        AssertKeeps(Opened(schema, nominal, "#9007", records: records.Replace("'U-value'", "$", StringComparison.Ordinal)),
            "IFCTEXT('0.24')", null);
    }

    [Theory]
    [InlineData("IFCPOSITIVEINTEGER(0)", false)]
    [InlineData("IFCPOSITIVEINTEGER(+000)", false)]
    [InlineData("IFCPOSITIVEINTEGER(2)", true)]
    [InlineData("IFCNORMALISEDRATIOMEASURE(0.45359237)", true)]
    [InlineData("IFCNORMALISEDRATIOMEASURE(1.00000000000000001)", false)]
    [InlineData("IFCRATIOMEASURE(1.E-400)", false)]
    [InlineData("IFCMASSMEASURE(1.E+400)", false)]
    public void Save_ChecksConstrainedConversionFactors(string factor, bool valid)
    {
        const string nominal = "IFCMASSMEASURE(3.)";
        var model = Opened(IfcSchema.Ifc4, nominal, "#9013", records: MassUnits.Replace("IFCMASSMEASURE(0.45359237)", factor, StringComparison.Ordinal));
        AssertKeeps(model, valid ? nominal : "IFCTEXT('3.')", valid
            ? $"IFCCONVERSIONBASEDUNIT(IFCDIMENSIONALEXPONENTS(0,1,0,0,0,0,0),.MASSUNIT.,'pound',IFCMEASUREWITHUNIT({factor},IFCSIUNIT(*,.MASSUNIT.,.KILO.,.GRAM.)))"
            : null);
    }

    // Integer and NUMBER spellings have to be held by a double too, and a conversion scale cannot be zero
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_ChecksTheMagnitudeOfIntegerAndNumberConversionFactors(IfcSchema schema)
    {
        const string nominal = "IFCMASSMEASURE(3.)";
        string huge = "1" + new string('0', 309);
        foreach (string invalid in new[] { $"IFCNUMERICMEASURE({huge})", $"IFCINTEGER({huge})", "IFCRATIOMEASURE(0.)", "IFCNUMERICMEASURE(0)", "IFCINTEGER(0)" })
        {
            var model = Opened(schema, nominal, "#9013", records: MassUnits.Replace("IFCMASSMEASURE(0.45359237)", invalid, StringComparison.Ordinal));
            AssertKeeps(model, "IFCTEXT('3.')", null);
        }
        foreach (string valid in new[] { "IFCNUMERICMEASURE(10)", "IFCINTEGER(10)" })
        {
            var model = Opened(schema, nominal, "#9013", records: MassUnits.Replace("IFCMASSMEASURE(0.45359237)", valid, StringComparison.Ordinal));
            AssertKeeps(model, nominal,
                $"IFCCONVERSIONBASEDUNIT(IFCDIMENSIONALEXPONENTS(0,1,0,0,0,0,0),.MASSUNIT.,'pound',IFCMEASUREWITHUNIT({valid},IFCSIUNIT(*,.MASSUNIT.,.KILO.,.GRAM.)))");
        }
    }

    [Theory]
    [InlineData("IFCSIUNIT(*,.MASSUNIT.,.KILO.,.SECOND.)")]
    [InlineData("IFCSIUNIT(*,.MASSUNIT.,.NOTAPREFIX.,.GRAM.)")]
    [InlineData("IFCSIUNIT(*,.MASSUNIT.,.KILO.,.NOTANAME.)")]
    [InlineData("IFCCONVERSIONBASEDUNIT(#9031,.MASSUNIT.,'pound',#9012)")]
    [InlineData("IFCCONTEXTDEPENDENTUNIT(#9031,.MASSUNIT.,'custom')")]
    [InlineData("IFCCONVERSIONBASEDUNIT(#9011,.MASSUNIT.,'pound',#9032)")]
    public void Save_RejectsNamedUnitsWithInvalidEnumsOrDimensions(string unit)
    {
        foreach (var schema in new[] { IfcSchema.Ifc2x3, IfcSchema.Ifc4 })
            AssertKeeps(Opened(schema, "IFCMASSMEASURE(12.5)", "#9030", records: MassUnits +
                $"#9030={unit};\n#9031=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0);\n" +
                "#9032=IFCMEASUREWITHUNIT(IFCRATIOMEASURE(2.),#9014);\n"), "IFCTEXT('12.5')", null);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_WritesAProjectDerivedUnitAsThePropertyUnit(IfcSchema schema)
    {
        var model = Opened(schema, "IFCTHERMALTRANSMITTANCEMEASURE(0.24)", projectUnits: "#9007", records: ThermalTransmittanceUnit);
        AssertKeeps(model, "IFCTHERMALTRANSMITTANCEMEASURE(0.24)", DescribedThermalTransmittanceUnit);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCMASSMEASURE(12.5)", "#9010", "$", "IFCSIUNIT(*,.MASSUNIT.,.KILO.,.GRAM.)")]
    [InlineData(IfcSchema.Ifc4, "IFCMASSMEASURE(12.5)", "#9010", "$", "IFCSIUNIT(*,.MASSUNIT.,.KILO.,.GRAM.)")]
    [InlineData(IfcSchema.Ifc4, "IFCMASSMEASURE(3.)", "#9010", "#9013",
        "IFCCONVERSIONBASEDUNIT(IFCDIMENSIONALEXPONENTS(0,1,0,0,0,0,0),.MASSUNIT.,'pound',IFCMEASUREWITHUNIT(IFCMASSMEASURE(0.45359237),IFCSIUNIT(*,.MASSUNIT.,.KILO.,.GRAM.)))")]
    [InlineData(IfcSchema.Ifc2x3, "IFCTIMEMEASURE(250.)", "#9010", "#9014", "IFCSIUNIT(*,.TIMEUNIT.,.MILLI.,.SECOND.)")]
    [InlineData(IfcSchema.Ifc4, "IFCTHERMALTRANSMITTANCEMEASURE(0.24)", "#9010", "#9007", DescribedThermalTransmittanceUnit)]
    [InlineData(IfcSchema.Ifc4, "IFCINTEGERCOUNTRATEMEASURE(4)", "#9010", "$", null)]
    [InlineData(IfcSchema.Ifc4, "IFCPOWERMEASURE(1500.)", "#9010", "$", null)]
    [InlineData(IfcSchema.Ifc4, "IFCHEATINGVALUEMEASURE(42.)", "#9010", "$", null)]
    [InlineData(IfcSchema.Ifc4, "IFCSOUNDPOWERLEVELMEASURE(-3.)", "#9010", "$", null)]
    public void Save_KeepsTheMeasureWithItsUnit(IfcSchema schema, string nominal, string projectUnits, string unit, string? written)
    {
        var model = Opened(schema, nominal, unit, projectUnits, ThermalTransmittanceUnit + MassUnits);
        AssertKeeps(model, nominal, written);
    }

    // IfcMonetaryUnit names its currency with an IfcLabel in IFC4 and an IfcCurrencyEnum in IFC2X3
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, ".EUR.")]
    [InlineData(IfcSchema.Ifc4, "'EUR'")]
    public void Save_WritesTheProjectCurrencyAsTheUnitOfAMonetaryMeasure(IfcSchema schema, string currency)
    {
        var model = Opened(schema, "IFCMONETARYMEASURE(99.5)", projectUnits: "#9020", records: $"#9020=IFCMONETARYUNIT({currency});\n");
        AssertKeeps(model, "IFCMONETARYMEASURE(99.5)", $"IFCMONETARYUNIT({currency})");
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ExtractAndMerge_KeepTheUnitAndWriteItOnce(IfcSchema schema)
    {
        var model = Opened(schema, "IFCTHERMALTRANSMITTANCEMEASURE(0.24)", projectUnits: "#9007", records: ThermalTransmittanceUnit);
        var extracted = IfcPatch.Extract(model, _ => true);
        var merged = IfcPatch.Merge([extracted, model]);

        var file = Read(merged.ToStepString());
        var properties = file.OfType("IFCPROPERTYSINGLEVALUE").ToList();
        Assert.Equal(2, properties.Count);
        Assert.All(properties, p => Assert.Equal(DescribedThermalTransmittanceUnit, Describe(file, p.GetRef(3))));
        Assert.Single(file.OfType("IFCDERIVEDUNIT"));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, IfcSchema.Ifc4, ".EUR.", "'EUR'")]
    [InlineData(IfcSchema.Ifc4, IfcSchema.Ifc2x3, "'EUR'", ".EUR.")]
    public void MigrateAndMerge_KeepTheMonetaryMeasureInAnotherSchema(IfcSchema schema, IfcSchema other, string from, string to)
    {
        const string nominal = "IFCMONETARYMEASURE(99.5)";
        IfcModel Source() => Opened(schema, nominal, "#9020", records: $"#9020=IFCMONETARYUNIT({from});\n");
        AssertKeeps(Source(), nominal, $"IFCMONETARYUNIT({from})");

        var migrated = Source();
        IfcPatch.MigrateSchema(migrated, other);
        AssertKeeps(migrated, nominal, $"IFCMONETARYUNIT({to})");
        AssertKeeps(IfcPatch.Merge([Source(), IfcModel.Create("Other", IfcSchema.Ifc4)]), nominal, "IFCMONETARYUNIT('EUR')");
    }

    // The target schema may have no unit with an offset or measure sound power in decibels instead of watts.
    [Theory]
    [InlineData(IfcSchema.Ifc4, "IFCTHERMODYNAMICTEMPERATUREMEASURE(99.5)", "#9020",
        "#9020=IFCCONVERSIONBASEDUNITWITHOFFSET(#9021,.THERMODYNAMICTEMPERATUREUNIT.,'fahrenheit',#9022,-459.67);\n" +
        "#9021=IFCDIMENSIONALEXPONENTS(0,0,0,0,1,0,0);\n" +
        "#9022=IFCMEASUREWITHUNIT(IFCTHERMODYNAMICTEMPERATUREMEASURE(0.5555555555555556),#9003);\n")]
    [InlineData(IfcSchema.Ifc2x3, "IFCSOUNDPOWERMEASURE(99.5)", "$", "")]
    public void MigrateAndMerge_WriteAMeasureAsTextWhenTheTargetCannotKeepItsUnit(IfcSchema schema, string nominal, string unit, string records)
    {
        IfcModel Source() => Opened(schema, nominal, unit, records: ThermalTransmittanceUnit + records);
        Assert.Equal(nominal, SavedProperty(Read(Source().ToStepString())).GetRaw(2));

        var other = schema == IfcSchema.Ifc4 ? IfcSchema.Ifc2x3 : IfcSchema.Ifc4;
        var migrated = Source();
        IfcPatch.MigrateSchema(migrated, other);
        AssertKeeps(migrated, "IFCTEXT('99.5')", null);

        // A merge with an IFC4 model is written in IFC4
        var merged = SavedProperty(Read(IfcPatch.Merge([Source(), IfcModel.Create("Other", IfcSchema.Ifc4)]).ToStepString()));
        Assert.Equal(schema == IfcSchema.Ifc4 ? nominal : "IFCTEXT('99.5')", merged.GetRaw(2));
        Assert.Equal(schema != IfcSchema.Ifc4, merged.IsNullParameter(3));
    }

    // A unit that cannot be told or copied leaves the value as text, as before
    [Theory]
    [InlineData(IfcSchema.Ifc4, "IFCMASSMEASURE(12.5)", "$", "#9010,#9015", "")]
    [InlineData(IfcSchema.Ifc4, "IFCMASSMEASURE(12.5)", "#9014", "", "")]
    [InlineData(IfcSchema.Ifc4, "IFCMASSMEASURE(12.5)", "#9999", "", "")]
    [InlineData(IfcSchema.Ifc4, "IFCMASSMEASURE(12.5)", "$", "#9999", "")]
    [InlineData(IfcSchema.Ifc2x3, "IFCMASSMEASURE(12.5)", "$", "#9030", "#9030=IFCSIUNIT(*,$,.KILO.,.GRAM.);\n")]
    [InlineData(IfcSchema.Ifc4, "IFCMASSMEASURE(12.5)", "$", "#9030", "#9030=IFCSIUNIT(*,$,.KILO.,.GRAM.);\n")]
    [InlineData(IfcSchema.Ifc4, "IFCMASSMEASURE(12.5)", "$", "#9030", "#9030=IFCSIUNIT(*,.NOTATYPE.,.KILO.,.GRAM.);\n")]
    [InlineData(IfcSchema.Ifc4, "IFCMASSMEASURE(12.5)", "#9030", "",
        "#9030=IFCCONVERSIONBASEDUNIT(#9011,.MASSUNIT.,'pound',$);\n")]
    [InlineData(IfcSchema.Ifc4, "IFCMASSMEASURE(12.5)", "#9030", "",
        "#9030=IFCCONVERSIONBASEDUNIT(#9011,.MASSUNIT.,'loop',#9031);\n#9031=IFCMEASUREWITHUNIT(IFCMASSMEASURE(1.),#9030);\n")]
    [InlineData(IfcSchema.Ifc4, "IFCMASSMEASURE(12.5)", "#9030", "",
        "#9030=IFCSIUNIT(*,.MASSUNIT.,.KILO.);\n")]
    [InlineData(IfcSchema.Ifc4, "IFCMASSMEASURE(12.5)", "#9030", "",
        "#9030=IFCSIUNIT(*,.MASSUNIT.,.kilo.,.GRAM.);\n")]
    [InlineData(IfcSchema.Ifc4, "IFCTHERMALTRANSMITTANCEMEASURE(0.24)", "$", "#9030",
        "#9030=IFCDERIVEDUNIT((#9004,#9998),.THERMALTRANSMITTANCEUNIT.,$);\n")]
    [InlineData(IfcSchema.Ifc4, "IFCTHERMALTRANSMITTANCEMEASURE(0.24)", "$", "#9030",
        "#9030=IFCDERIVEDUNIT((#9031),.THERMALTRANSMITTANCEUNIT.,$);\n#9031=IFCDERIVEDUNITELEMENT(#9007,1);\n")]
    [InlineData(IfcSchema.Ifc4, "IFCTHERMALTRANSMITTANCEMEASURE(0.24)", "$", "#9030",
        "#9030=IFCDERIVEDUNIT((),.THERMALTRANSMITTANCEUNIT.,$);\n")]
    [InlineData(IfcSchema.Ifc4, "IFCHEATINGVALUEMEASURE(0.)", "$", "", "")]
    [InlineData(IfcSchema.Ifc4, "IFCINTEGERCOUNTRATEMEASURE(4.)", "$", "", "")]
    [InlineData(IfcSchema.Ifc2x3, "IFCSOUNDPOWERLEVELMEASURE(-3.)", "$", "", "")]
    [InlineData(IfcSchema.Ifc2x3, "IFCMONETARYMEASURE(99.5)", "$", "#9030", "#9030=IFCMONETARYUNIT('EUR');\n")]
    [InlineData(IfcSchema.Ifc2x3, "IFCMONETARYMEASURE(99.5)", "$", "#9030", "#9030=IFCMONETARYUNIT(.ZZZ.);\n")]
    [InlineData(IfcSchema.Ifc4, "IFCPHMEASURE(7.)", "$", "", "")]
    public void Save_WritesTheMeasureAsTextWhenItsUnitIsUnclear(IfcSchema schema, string nominal, string unit, string projectUnits, string records)
    {
        // The thermal transmittance unit and the mass units are in the file, but only those listed are used
        var model = Opened(schema, nominal, unit, projectUnits, ThermalTransmittanceUnit + MassUnits + records);
        string decoded = Assert.IsType<IfcPropertySingleValue>(Assert.Single(Assert.Single(Assert.Single(model.AllElements).PropertySets).Properties)).Value;
        var property = SavedProperty(Read(model.ToStepString()));
        Assert.Equal($"IFCTEXT({StepWriter.Str(decoded)})", property.GetRaw(2));
        Assert.True(property.IsNullParameter(3));
    }

    // Properties that share a unit, their own or the project's, share one copy of it
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_WritesASharedUnitOnce(IfcSchema schema)
    {
        string records = MassUnits +
            "#9100=IFCPROPERTYSINGLEVALUE('Net',$,IFCMASSMEASURE(2.),#9013);\n" +
            "#9101=IFCPROPERTYSINGLEVALUE('Load',$,IFCMASSMEASURE(7.),$);\n" +
            "#9102=IFCPROPERTYSINGLEVALUE('Tare',$,IFCMASSMEASURE(1.),#9010);\n";
        string step = Source(schema, "IFCMASSMEASURE(3.)", "#9013", "#9010", records);
        step = Regex.Replace(step, @"(IFCPROPERTYSET\([^;]*,\(#\d+)\)\);", "$1,#9100,#9101,#9102));");
        using var reader = new StringReader(step);
        var file = Read(IfcModel.Open(reader).ToStepString());

        var units = file.OfType("IFCPROPERTYSINGLEVALUE").ToDictionary(p => p.GetString(0)!, p => p.GetRef(3));
        Assert.Equal(4, units.Count);
        Assert.Equal(units["Value"], units["Net"]);
        // The project default and an explicit reference to the same record share its copy too
        Assert.Equal(units["Load"], units["Tare"]);
        Assert.Equal("IFCSIUNIT(*,.MASSUNIT.,.KILO.,.GRAM.)", Describe(file, units["Load"]));
        Assert.Single(file.OfType("IFCCONVERSIONBASEDUNIT"), u => u.GetString(2) == "pound");
    }

    // Occurrences and types use the same property writer and keep their explicit units
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_KeepsTheExplicitUnitOfAnOccurrenceAndATypeProperty(IfcSchema schema)
    {
        const string nominal = "IFCMASSMEASURE(12.5)";
        using var reader = new StringReader(Source(schema, nominal, "#9010", "", MassUnits, withType: true));
        var model = IfcModel.Open(reader);
        for (int round = 0; round < 2; round++)
        {
            string saved = model.ToStepString();
            var file = Read(saved);
            var psets = file.OfType("IFCPROPERTYSET").ToDictionary(pset => pset.GetString(2)!);
            Assert.Equal(2, psets.Count);
            foreach (string psetName in new[] { "Pset_Test", "Pset_Type" })
            {
                var property = Assert.Single(psets[psetName].GetRefList(4).Select(id => file.Find(id)!));
                Assert.Equal(nominal, property.GetRaw(2));
                Assert.Equal("IFCSIUNIT(*,.MASSUNIT.,.KILO.,.GRAM.)", Describe(file, property.GetRef(3)));
            }
            Assert.Single(file.OfType("IFCSIUNIT"), unit => unit.GetRaw(1) == ".MASSUNIT.");
            using var reopened = new StringReader(saved);
            model = IfcModel.Open(reopened);
        }
    }

    // A filling that only its opening holds is an occurrence too and keeps its explicit unit
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_KeepsTheExplicitUnitOfAFillingHeldOnlyByItsOpening(IfcSchema schema)
    {
        const string nominal = "IFCMASSMEASURE(12.5)";
        var model = IfcModel.Create("Units", schema);
        var wall = model.AddExtrudedRectangle("Wall A", 8, 4, 2, ifcType: "IFCWALL");
        var door = new IfcElement
        {
            Id = 88,
            Name = "Door",
            IfcType = "IFCDOOR",
            Solid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(80.0, 980.0), depth: 2080.0),
        };
        door.GetOrCreatePropertySet("Pset_Door").Add("Value", "placeholder");
        model.AddOpening(wall, "DoorOpening",
            solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(300.0, 1000.0), depth: 2100.0), filling: door);
        Assert.DoesNotContain(door, model.AllElements);

        string step = model.ToStepString().Replace(",IFCTEXT('placeholder'),$);", $",{nominal},#9010);", StringComparison.Ordinal);
        Assert.DoesNotContain("placeholder", step, StringComparison.Ordinal);
        int end = step.LastIndexOf("ENDSEC;", StringComparison.Ordinal);
        using var reader = new StringReader(step[..end] + MassUnits + step[end..]);
        model = IfcModel.Open(reader);
        AssertKeeps(model, nominal, "IFCSIUNIT(*,.MASSUNIT.,.KILO.,.GRAM.)");
    }

    // Reopening lists such a filling as an element, so only the first save writes its sets from the opening: with the
    // imported unit, and without giving a unitless time the seconds of an IFC2X3 work schedule
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCMASSMEASURE(12.5)", "#9010", false, "IFCMASSMEASURE(12.5)", "IFCSIUNIT(*,.MASSUNIT.,.KILO.,.GRAM.)")]
    [InlineData(IfcSchema.Ifc4, "IFCMASSMEASURE(12.5)", "#9010", false, "IFCMASSMEASURE(12.5)", "IFCSIUNIT(*,.MASSUNIT.,.KILO.,.GRAM.)")]
    [InlineData(IfcSchema.Ifc2x3, "IFCTIMEMEASURE(12.5)", "$", true, "IFCTEXT('12.5')", null)]
    public void Save_WritesAnImportedMeasureOfAFillingHeldOnlyByItsOpening(IfcSchema schema, string nominal, string unit,
        bool workSchedule, string expected, string? expectedUnit)
    {
        var imported = Opened(schema, nominal, unit, records: MassUnits);
        var model = IfcModel.Create("Units", schema);
        var wall = model.AddExtrudedRectangle("Wall A", 8, 4, 2, ifcType: "IFCWALL");
        var door = new IfcElement
        {
            Id = 88,
            Name = "Door",
            IfcType = "IFCDOOR",
            Solid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(80.0, 980.0), depth: 2080.0),
        };
        door.PropertySets.Add(Assert.Single(Assert.Single(imported.AllElements).PropertySets));
        model.AddOpening(wall, "DoorOpening",
            solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(300.0, 1000.0), depth: 2100.0), filling: door);
        if (workSchedule) model.AddWorkSchedule("Plan");
        Assert.DoesNotContain(door, model.AllElements);

        AssertKeeps(model, expected, expectedUnit);
    }

    // A reference is '#' and digits. A signed one names nothing, as a dangling one does; leading zeros are legal
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "0", true)]
    [InlineData(IfcSchema.Ifc4, "0", true)]
    [InlineData(IfcSchema.Ifc2x3, "+", false)]
    [InlineData(IfcSchema.Ifc4, "+", false)]
    public void Save_ReadsOnlyDigitsAsAUnitReference(IfcSchema schema, string prefix, bool kept)
    {
        const string mass = "IFCMASSMEASURE(12.5)";
        const string transmittance = "IFCTHERMALTRANSMITTANCEMEASURE(0.24)";
        const string kilogram = "IFCSIUNIT(*,.MASSUNIT.,.KILO.,.GRAM.)";
        const string pound = "IFCCONVERSIONBASEDUNIT(IFCDIMENSIONALEXPONENTS(0,1,0,0,0,0,0),.MASSUNIT.,'pound'," +
            "IFCMEASUREWITHUNIT(IFCMASSMEASURE(0.45359237)," + kilogram + "))";
        void Check(IfcModel model, string nominal, string fallback, string unit) =>
            AssertKeeps(model, kept ? nominal : fallback, kept ? unit : null);

        // In a conversion factor, as the property's own unit and as a member of the project's units
        string factor = MassUnits.Replace("),#9010);", $"),#{prefix}9010);", StringComparison.Ordinal);
        Check(Opened(schema, mass, "#9013", records: factor), mass, "IFCTEXT('12.5')", pound);
        Check(Opened(schema, mass, $"#{prefix}9010", records: MassUnits), mass, "IFCTEXT('12.5')", kilogram);
        Check(Opened(schema, mass, projectUnits: $"#{prefix}9010", records: MassUnits), mass, "IFCTEXT('12.5')", kilogram);
        // In the elements of a derived unit
        string elements = ThermalTransmittanceUnit.Replace("((#9004,", $"((#{prefix}9004,", StringComparison.Ordinal);
        Check(Opened(schema, transmittance, "#9007", records: elements), transmittance, "IFCTEXT('0.24')",
            DescribedThermalTransmittanceUnit);
        // In the project's reference to its units
        string source = Regex.Replace(Source(schema, mass, "$", "#9010", MassUnits), @"(IFCPROJECT\([^;]*,)#(\d+\);)",
            $"$1#{prefix}$2");
        using var reader = new StringReader(source);
        Check(IfcModel.Open(reader), mass, "IFCTEXT('12.5')", kilogram);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_DoesNotGiveAnImplicitlyUnitlessTypeMeasureANewCurrency(IfcSchema schema)
    {
        var model = OpenedType(schema, "IFCMONETARYMEASURE(8.)", "$");
        model.AddCostSchedule("Estimate", "USD");
        var property = Assert.Single(Read(model.ToStepString()).OfType("IFCPROPERTYSINGLEVALUE"));
        Assert.Equal("IFCTEXT('8.')", property.GetRaw(2));
        Assert.True(property.IsNullParameter(3));
    }

    // IfcDerivedUnit.Elements is a set, so another order of its elements is the same unit
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_WritesATypeOnceWhenOnlyTheOrderOfItsUnitElementsDiffers(IfcSchema schema)
    {
        const string nominal = "IFCTHERMALTRANSMITTANCEMEASURE(0.24)";
        string reordered = ThermalTransmittanceUnit.Replace("(#9004,#9005,#9006)", "(#9006,#9004,#9005)", StringComparison.Ordinal);
        Assert.NotEqual(ThermalTransmittanceUnit, reordered);
        var first = OpenedType(schema, nominal, "#9007", ThermalTransmittanceUnit, "2O2Fr$t4X7Zf8NOew3FLOH", "Wall A");
        var second = OpenedType(schema, nominal, "#9007", reordered, "2O2Fr$t4X7Zf8NOew3FLOH", "Wall B");
        var file = Read(IfcPatch.Merge([first, second]).ToStepString());
        Assert.Single(file.OfType("IFCWALLTYPE"));
        Assert.Equal(DescribedThermalTransmittanceUnit, Describe(file, SavedProperty(file).GetRef(3)));
    }

    // Type definitions with the same GlobalId agree only when their effective units agree too
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_KeepsDifferentExplicitUnitsOfSameTypeGlobalIdAsSeparateTypes(IfcSchema schema)
    {
        var first = OpenedType(schema, "IFCMASSMEASURE(12.5)", "#9010", MassUnits, "2O2Fr$t4X7Zf8NOew3FLOH", "Wall A");
        var second = OpenedType(schema, "IFCMASSMEASURE(12.5)", "#9013", MassUnits, "2O2Fr$t4X7Zf8NOew3FLOH", "Wall B");
        var file = Read(IfcPatch.Merge([first, second]).ToStepString());
        var types = file.OfType("IFCWALLTYPE").ToList();
        Assert.Equal(2, types.Count);
        var units = types.Select(type =>
        {
            var pset = Assert.Single(type.GetRefList(5));
            var property = Assert.Single(file.Find(pset)!.GetRefList(4).Select(id => file.Find(id)!));
            return Describe(file, property.GetRef(3));
        }).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(
            "IFCCONVERSIONBASEDUNIT(IFCDIMENSIONALEXPONENTS(0,1,0,0,0,0,0),.MASSUNIT.,'pound',IFCMEASUREWITHUNIT(IFCMASSMEASURE(0.45359237),IFCSIUNIT(*,.MASSUNIT.,.KILO.,.GRAM.)))|" +
            "IFCSIUNIT(*,.MASSUNIT.,.KILO.,.GRAM.)",
            string.Join('|', units));
    }

    [Fact]
    public void Save_WritesAnEditedMeasureAsTextWithoutItsUnit()
    {
        var model = Opened(IfcSchema.Ifc4, "IFCMASSMEASURE(12.5)", projectUnits: "#9010", records: MassUnits);
        Assert.IsType<IfcPropertySingleValue>(Assert.Single(Assert.Single(Assert.Single(model.AllElements).PropertySets).Properties)).Value = "13";
        var property = SavedProperty(Read(model.ToStepString()));
        Assert.Equal("IFCTEXT('13')", property.GetRaw(2));
        Assert.True(property.IsNullParameter(3));
    }
}
