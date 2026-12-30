using System.Xml.Linq;
using IfcIO.Core;
using IfcIO.Model;
using IfcIO.Schema;
using IfcIO.Validation.Ids;
using Xunit;
using Xunit.Abstractions;

namespace IfcIO.Tests;

// IDS property facets check every kind of property as IfcTester does, with the data type and with values in SI units
public class IdsPropertyKindTests(ITestOutputHelper output)
{
    private const string Units =
        "#9001=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);\n" +
        "#9002=IFCSIUNIT(*,.POWERUNIT.,.KILO.,.WATT.);\n" +
        "#9003=IFCSIUNIT(*,.THERMODYNAMICTEMPERATUREUNIT.,$,.DEGREE_CELSIUS.);\n" +
        "#9004=IFCSIUNIT(*,.PRESSUREUNIT.,.KILO.,.PASCAL.);\n" +
        "#9005=IFCSIUNIT(*,.MASSUNIT.,.KILO.,.GRAM.);\n" +
        "#9006=IFCDIMENSIONALEXPONENTS(0,1,0,0,0,0,0);\n" +
        "#9007=IFCMEASUREWITHUNIT(IFCMASSMEASURE(0.45359237),#9005);\n" +
        "#9008=IFCCONVERSIONBASEDUNIT(#9006,.MASSUNIT.,'pound',#9007);\n" +
        "#9009=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);\n" +
        "#9011=IFCDERIVEDUNITELEMENT(#9002,1);\n" +
        "#9012=IFCDERIVEDUNITELEMENT(#9009,-2);\n" +
        "#9013=IFCSIUNIT(*,.THERMODYNAMICTEMPERATUREUNIT.,$,.KELVIN.);\n" +
        "#9014=IFCDERIVEDUNITELEMENT(#9013,-1);\n" +
        "#9015=IFCDERIVEDUNIT((#9011,#9012,#9014),.THERMALTRANSMITTANCEUNIT.,$);\n" +
        "#9020=IFCPROPERTYENUMERATION('Finish',(IFCLABEL('Matte'),IFCLABEL('Gloss')),$);\n" +
        "#9021=IFCPROPERTYENUMERATION('Power',(IFCPOWERMEASURE(1.5),IFCPOWERMEASURE(3.)),#9002);\n" +
        "#9022=IFCDIMENSIONALEXPONENTS(0,0,0,0,1,0,0);\n" +
        "#9023=IFCMEASUREWITHUNIT(IFCTHERMODYNAMICTEMPERATUREMEASURE(1.8),#9013);\n" +
        "#9024=IFCCONVERSIONBASEDUNITWITHOFFSET(#9022,.THERMODYNAMICTEMPERATUREUNIT.,'Fahrenheit',#9023,-459.67);\n" +
        "#9025=IFCCONTEXTDEPENDENTUNIT(#9022,.THERMODYNAMICTEMPERATUREUNIT.,'uncalibrated scale');\n" +
        "#9031=IFCSIUNIT(*,.TIMEUNIT.,$,.SECOND.);\n" +
        "#9032=IFCSIUNIT(*,.TIMEUNIT.,.KILO.,.SECOND.);\n" +
        "#9033=IFCDERIVEDUNITELEMENT(#9031,-1);\n" +
        "#9034=IFCDERIVEDUNITELEMENT(#9032,-1);\n" +
        "#9035=IFCDERIVEDUNIT((#9033),.INTEGERCOUNTRATEUNIT.,$);\n" +
        "#9036=IFCDERIVEDUNIT((#9034),.INTEGERCOUNTRATEUNIT.,$);\n" +
        "#9041=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0);\n" +
        "#9042=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(1.E+308),#9009);\n" +
        "#9043=IFCCONVERSIONBASEDUNIT(#9041,.LENGTHUNIT.,'large length',#9042);\n" +
        "#9044=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(1.E+15),#9043);\n" +
        "#9045=IFCCONVERSIONBASEDUNIT(#9041,.LENGTHUNIT.,'larger length',#9044);\n";

    // A wall in a model in metres whose property set Pset_Test holds the given property records, by id
    private static IfcModel Wall(string records, params int[] ids) => Wall("IFC4", records, ids);

    private static IfcModel Wall(string schema, string records, params int[] ids) => Wall(schema, records, ids, null);

    private static IfcModel Wall(string schema, string records, int[] ids, int? projectUnit, string projectUnitType = ".LENGTHUNIT.")
    {
        var model = IfcModel.Create("Ids", IfcSchema.Ifc4);
        model.LengthUnit = IfcLengthUnit.Metre;
        var element = model.AddExtrudedRectangle("Wall", 8, 4, 2, ifcType: "IFCWALL");
        element.GetOrCreatePropertySet("Pset_Test").Add("Value", "placeholder");
        string step = model.ToStepString().Replace("FILE_SCHEMA(('IFC4'));", $"FILE_SCHEMA(('{schema}'));", StringComparison.Ordinal);
        using (var reader = new StringReader(step))
        {
            var file = StepReader.Read(reader);
            var placeholder = Assert.Single(file.OfType("IFCPROPERTYSINGLEVALUE"));
            string list = "(" + string.Join(",", ids.Select(id => $"#{id}")) + ")";
            step = step.Replace($"({StepWriter.Ref(placeholder.Id)}));", $"{list});", StringComparison.Ordinal);
            if (projectUnit is int replacement)
            {
                var unit = Assert.Single(file.OfType("IFCSIUNIT"), u => u.GetRaw(1) == projectUnitType);
                var assignment = Assert.Single(file.OfType("IFCUNITASSIGNMENT"));
                string units = string.Join(",", assignment.GetRefList(0)!.Select(id => StepWriter.Ref(id == unit.Id ? replacement : id)));
                string written = $"IFCUNITASSIGNMENT({assignment.GetRaw(0)})";
                Assert.Contains(written, step);
                step = step.Replace(written, $"IFCUNITASSIGNMENT(({units}))", StringComparison.Ordinal);
            }
        }
        int end = step.LastIndexOf("ENDSEC;", StringComparison.Ordinal);
        using var opened = new StringReader(step[..end] + Units + records + step[end..]);
        return IfcModel.Open(opened);
    }

    private static bool Passes(IfcModel model, string baseName, string? value, string? dataType = null, string cardinality = "required") =>
        Validate(model, baseName, value, dataType, cardinality).Failures.Count == 0;

    private static IfcIdsValidationReport Validate(IfcModel model, string baseName, string? value, string? dataType = null,
        string cardinality = "required", string? restriction = null, bool inApplicability = false, string restrictionField = "value")
    {
        string attributes = $"cardinality=\"{cardinality}\"" + (dataType is null ? "" : $" dataType=\"{dataType}\"");
        string? constraint = restrictionField == "value" && restriction is not null
            ? restriction : value is null ? null : $"<simpleValue>{value}</simpleValue>";
        string facet = $"""
            <property {attributes}><propertySet>{(restrictionField == "propertySet" ? restriction : "<simpleValue>Pset_Test</simpleValue>")}</propertySet>
              <baseName>{(restrictionField == "baseName" ? restriction : $"<simpleValue>{baseName}</simpleValue>")}</baseName>{(constraint is null ? "" : $"<value>{constraint}</value>")}</property>
            """;
        string ids = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <ids xmlns="http://standards.buildingsmart.org/IDS" xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <info><title>Kinds</title></info>
              <specifications>
                <specification name="Walls" ifcVersion="IFC4 IFC4X3_ADD2">
                  <applicability minOccurs="1" maxOccurs="unbounded"><entity><name><simpleValue>IFCWALL</simpleValue></name></entity>{(inApplicability ? facet : "")}</applicability>
                  <requirements>{(inApplicability ? "" : facet)}</requirements>
                </specification>
              </specifications>
            </ids>
            """;
        return model.ValidateIds(XDocument.Parse(ids, LoadOptions.PreserveWhitespace));
    }

    [Theory]
    [InlineData("IFCPROPERTYSINGLEVALUE('Value',$,IFCLABEL(''),$)")]
    [InlineData("IFCPROPERTYSINGLEVALUE('Value',$,$,$)")]
    [InlineData("IFCPROPERTYTABLEVALUE('Value',$,(IFCREAL(1.)),(IFCLABEL('a')),$,$,$,$)")]
    [InlineData("IFCPROPERTYLISTVALUE('Value',$,(IFCLABEL('a')),$)")]
    public void NameOnlyProhibition_RejectsAnExistingProperty(string record)
    {
        var model = Wall($"#9101={record};\n", 9101);
        var failure = Assert.Single(Validate(model, "Value", null, cardinality: "prohibited").Failures);
        Assert.Contains("is present", failure.Message);
        Assert.True(Passes(model, "Absent", null, cardinality: "prohibited"));
    }

    [Theory]
    [InlineData("Gloss", null, true)]
    [InlineData("gloss", "ifclabel", false)]
    [InlineData("Gloss", "ifclabel", true)]
    [InlineData("Matte", null, false)]
    [InlineData(null, "IFCLABEL", true)]
    [InlineData("Gloss", "IFCTEXT", false)]
    public void EnumeratedValue_MatchesAnyOfItsValues(string? value, string? dataType, bool passes)
    {
        var model = Wall("#9101=IFCPROPERTYENUMERATEDVALUE('Finish',$,(IFCLABEL('Gloss')),#9020);\n", 9101);
        Assert.Equal(passes, Passes(model, "Finish", value, dataType));
    }

    [Fact]
    public void SharedEnumeration_IsPreparedOncePerAudit()
    {
        const int occurrences = 256;
        var small = Build(32);
        var large = Build(1024);
        Measure(small);
        Measure(large);
        long smallBytes = Measure(small);
        long largeBytes = Measure(large);
        output.WriteLine($"Audit bytes: 32 members = {smallBytes}; 1024 members = {largeBytes}");
        Assert.True(largeBytes - smallBytes < 1_000_000,
            $"Increasing the shared enumeration from 32 to 1024 members grew an audit from {smallBytes} to {largeBytes} bytes.");

        var first = Assert.IsType<IfcPropertyEnumeratedValue>(large.AllElements.First().PropertySets.Single().Find("Value"));
        first.Enumeration!.Values[^1] = IfcValue.FromInt(42);
        Assert.Equal(occurrences, Validate(large, "Value", "Option 0", "IFCLABEL").Failures.Count);
        var applicability = Validate(large, "Value", "Option 0", "IFCTEXT", inApplicability: true);
        Assert.Empty(applicability.Failures);
        Assert.Equal(occurrences, applicability.TotalApplicableElements);

        static IfcModel Build(int memberCount)
        {
            var source = IfcModel.Create("Ids", IfcSchema.Ifc4);
            var storey = source.AddStorey("Ground", 0);
            var enumeration = new IfcPropertyEnumeration { Name = "Options" };
            for (int i = 0; i < memberCount; i++) enumeration.Values.Add(IfcValue.FromText($"Option {i}"));
            for (int i = 0; i < occurrences; i++)
            {
                var property = new IfcPropertyEnumeratedValue { Name = "Value", Enumeration = enumeration };
                property.Values.Add(IfcValue.FromText("Option 0"));
                storey.AddWall($"Wall {i}").GetOrCreatePropertySet("Pset_Test").Properties.Add(property);
            }
            using var reader = new StringReader(source.ToStepString().Replace("IFCTEXT('Option", "IFCLABEL('Option", StringComparison.Ordinal));
            return IfcModel.Open(reader);
        }

        static long Measure(IfcModel model)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            var audit = Validate(model, "Value", "Option 0", "IFCLABEL");
            long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            Assert.Empty(audit.Failures);
            Assert.Equal(occurrences, audit.TotalApplicableElements);
            return bytes;
        }
    }

    [Theory]
    [InlineData("IFCPROPERTYENUMERATEDVALUE", "$")]
    [InlineData("IFCPROPERTYENUMERATEDVALUE", "#9102")]
    [InlineData("IFCPROPERTYENUMERATEDVALUE", "#9103")]
    [InlineData("IFCPROPERTYLISTVALUE", "$")]
    public void StructuredPowerWithoutAnExplicitUnit_UsesTheProjectUnit(string propertyKind, string reference)
    {
        var source = IfcModel.Create("Ids", IfcSchema.Ifc4);
        source.AddExtrudedRectangle("Wall", 8, 4, 2, ifcType: "IFCWALL").GetOrCreatePropertySet("Pset_Test").Add("Value", "placeholder");
        string step = source.ToStepString().Replace("IFCUNITASSIGNMENT((", "IFCUNITASSIGNMENT((#9002,", StringComparison.Ordinal)
            .Replace("IFCPROPERTYSINGLEVALUE('Value',$,IFCTEXT('placeholder'),$)",
                $"{propertyKind}('Value',$,(IFCPOWERMEASURE(1.5)),{reference})", StringComparison.Ordinal);
        int end = step.LastIndexOf("ENDSEC;", StringComparison.Ordinal);
        using var reader = new StringReader(step[..end] + Units +
            "#9102=IFCPROPERTYENUMERATION('Project power',(IFCPOWERMEASURE(1.5)),$);\n" +
            "#9103=IFCPROPERTYENUMERATION('Power in watts',(IFCPOWERMEASURE(1.5)),#9104);\n" +
            "#9104=IFCSIUNIT(*,.POWERUNIT.,$,.WATT.);\n" + step[end..]);
        var model = IfcModel.Open(reader);

        bool explicitlyInWatts = reference == "#9103";
        Assert.True(Passes(model, "Value", explicitlyInWatts ? "1.5" : "1500", "IFCPOWERMEASURE"));
        Assert.False(Passes(model, "Value", explicitlyInWatts ? "1500" : "1.5", "IFCPOWERMEASURE"));
        Assert.False(Passes(model, "Value", "1.5", "IFCTEXT"));
    }

    [Theory]
    [InlineData("2", "IFCINTEGER", true)]
    [InlineData(" 2 ", "IFCINTEGER", true)]
    [InlineData("3", null, true)]
    [InlineData("5", "IFCINTEGER", false)]
    [InlineData(null, "IFCREAL", false)]
    public void ListValue_MatchesAnyOfItsValues(string? value, string? dataType, bool passes)
    {
        var model = Wall("#9101=IFCPROPERTYLISTVALUE('Counts',$,(IFCINTEGER(1),IFCINTEGER(2),IFCINTEGER(3)),$);\n", 9101);
        Assert.Equal(passes, Passes(model, "Counts", value, dataType));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LabelLiteral_PreservesOuterSpaces(bool inApplicability)
    {
        var model = Wall("#9101=IFCPROPERTYLISTVALUE('Value',$,(IFCLABEL(' Gloss'),IFCLABEL('Matte')),$);\n", 9101);
        foreach (var candidate in new[] { model, Reopen(model) })
        {
            Assert.Empty(Validate(candidate, "Value", " Gloss", "IFCLABEL", inApplicability: inApplicability).Failures);
            Assert.Empty(Validate(candidate, "Value", "Matte", "IFCLABEL", inApplicability: inApplicability).Failures);
            Assert.Single(Validate(candidate, "Value", "Gloss", "IFCLABEL", inApplicability: inApplicability).Failures);
            Assert.Single(Validate(candidate, "Value", "", "IFCLABEL", inApplicability: inApplicability).Failures);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void LabelLiteral_MatchesWhitespaceWithoutMatchingEmptyText(bool list, bool inApplicability)
    {
        string Property(string name, string label) => list
            ? $"IFCPROPERTYLISTVALUE('{name}',$,(IFCLABEL('{label}')),$)"
            : $"IFCPROPERTYSINGLEVALUE('{name}',$,IFCLABEL('{label}'),$)";
        var model = Wall($"#9101={Property("Space", " ")};\n#9102={Property("Empty", "")};\n", 9101, 9102);
        foreach (var candidate in new[] { model, Reopen(model) })
        {
            Assert.Empty(Validate(candidate, "Space", " ", "IFCLABEL", inApplicability: inApplicability).Failures);
            Assert.Single(Validate(candidate, "Space", "  ", "IFCLABEL", inApplicability: inApplicability).Failures);
            Assert.Single(Validate(candidate, "Space", "", "IFCLABEL", inApplicability: inApplicability).Failures);
            Assert.Single(Validate(candidate, "Empty", "", "IFCLABEL", inApplicability: inApplicability).Failures);
        }
    }

    [Fact]
    public void EmptyList_HasNoValue()
    {
        var model = Wall("#9101=IFCPROPERTYLISTVALUE('Counts',$,$,$);\n", 9101);
        Assert.False(Passes(model, "Counts", null));
    }

    [Theory]
    [InlineData("4", true)]
    [InlineData("1", true)]
    [InlineData("2", true)]
    [InlineData("3", false)]
    public void BoundedValue_MatchesItsBoundsAndSetPoint(string value, bool passes)
    {
        var model = Wall("#9101=IFCPROPERTYBOUNDEDVALUE('Range',$,IFCREAL(4.),IFCREAL(1.),$,IFCREAL(2.));\n", 9101);
        Assert.Equal(passes, Passes(model, "Range", value));
    }

    [Theory]
    [InlineData("2", "IFCREAL", true)]
    [InlineData("b", "IFCLABEL", true)]
    [InlineData("2", "IFCLABEL", false)]
    [InlineData(null, "IFCREAL", true)]
    // A table needs the data type that selects its column
    [InlineData(null, null, false)]
    [InlineData("2", null, false)]
    public void TableValue_MatchesTheColumnOfItsDataType(string? value, string? dataType, bool passes)
    {
        var model = Wall("#9101=IFCPROPERTYTABLEVALUE('Table',$,(IFCREAL(1.),IFCREAL(2.)),(IFCLABEL('a'),IFCLABEL('b')),$,$,$,$);\n", 9101);
        Assert.Equal(passes, Passes(model, "Table", value, dataType));
    }

    [Theory]
    [InlineData("required", false)]
    [InlineData("prohibited", true)]
    public void ComplexProperty_IsNotCovered(string cardinality, bool passes)
    {
        var model = Wall("#9101=IFCCOMPLEXPROPERTY('Glazing',$,'Glazing',(#9102));\n#9102=IFCPROPERTYSINGLEVALUE('Panes',$,IFCCOUNTMEASURE(3),$);\n", 9101);
        Assert.Equal(passes, Passes(model, "Glazing", null, cardinality: cardinality));
    }

    [Theory]
    [InlineData(null, "IFCLABEL", true)]
    [InlineData(null, "IFCTEXT", false)]
    [InlineData("A", "IFCLABEL", true)]
    public void SingleValue_ChecksTheDataType(string? value, string dataType, bool passes)
    {
        var model = Wall("#9101=IFCPROPERTYSINGLEVALUE('Single',$,IFCLABEL('A'),$);\n", 9101);
        Assert.Equal(passes, Passes(model, "Single", value, dataType));
    }

    [Theory]
    // Millimetres of the property's own unit are compared as metres
    [InlineData("#9101=IFCPROPERTYLISTVALUE('Value',$,(IFCLENGTHMEASURE(100.),IFCLENGTHMEASURE(50.)),#9001);\n", "0.05", true)]
    [InlineData("#9101=IFCPROPERTYLISTVALUE('Value',$,(IFCLENGTHMEASURE(100.),IFCLENGTHMEASURE(50.)),#9001);\n", "50", false)]
    // Kilowatts as watts, also as the unit of an enumeration
    [InlineData("#9101=IFCPROPERTYSINGLEVALUE('Value',$,IFCPOWERMEASURE(1.5),#9002);\n", "1500", true)]
    [InlineData("#9101=IFCPROPERTYENUMERATEDVALUE('Value',$,(IFCPOWERMEASURE(3.)),#9021);\n", "3000", true)]
    [InlineData("#9101=IFCPROPERTYENUMERATEDVALUE('Value',$,(IFCPOWERMEASURE(3.)),#9021);\n", "3", false)]
    // Degrees Celsius as kelvin
    [InlineData("#9101=IFCPROPERTYBOUNDEDVALUE('Value',$,IFCTHERMODYNAMICTEMPERATUREMEASURE(20.),$,#9003,$);\n", "293.15", true)]
    // Kilopascals of a table column as pascals
    [InlineData("#9101=IFCPROPERTYTABLEVALUE('Value',$,(IFCREAL(1.)),(IFCPRESSUREMEASURE(2.5)),$,$,#9004,$);\n", "2500", true, "IFCPRESSUREMEASURE")]
    // A pound as kilograms, a kilogram as itself
    [InlineData("#9101=IFCPROPERTYSINGLEVALUE('Value',$,IFCMASSMEASURE(2.),#9008);\n", "0.90718474", true)]
    [InlineData("#9101=IFCPROPERTYSINGLEVALUE('Value',$,IFCMASSMEASURE(2.),#9005);\n", "2", true)]
    // Kilowatts per square metre and kelvin as watts
    [InlineData("#9101=IFCPROPERTYSINGLEVALUE('Value',$,IFCTHERMALTRANSMITTANCEMEASURE(0.0003),#9015);\n", "0.3", true)]
    public void MeasureValues_AreComparedInSiUnits(string record, string value, bool passes, string? dataType = null)
    {
        Assert.Equal(passes, Passes(Wall(record, 9101), "Value", value, dataType));
    }

    [Fact]
    public void LengthInTheProjectUnit_IsComparedInMetres()
    {
        // The project unit is the millimetre
        var model = IfcModel.Create("Ids", IfcSchema.Ifc4);
        var element = model.AddExtrudedRectangle("Wall", 8, 4, 2, ifcType: "IFCWALL");
        element.GetOrCreatePropertySet("Pset_Test").Add("Value", "placeholder");
        string step = model.ToStepString().Replace("IFCTEXT('placeholder')", "IFCLENGTHMEASURE(2500.)", StringComparison.Ordinal);
        using var reader = new StringReader(step);
        var opened = IfcModel.Open(reader);

        Assert.True(Passes(opened, "Value", "2.5"));
        Assert.False(Passes(opened, "Value", "2500"));
    }

    [Theory]
    [InlineData("IFCNUMERICMEASURE")]
    [InlineData("IFCLENGTHMEASURE")]
    public void ExplicitMillimetreUnit_IsComparedInMetresAfterImportAndResave(string type)
    {
        var model = Wall($"#9101=IFCPROPERTYSINGLEVALUE('Value',$,{type}(2500.),#9001);\n", 9101);
        foreach (var candidate in new[] { model, Reopen(model) })
        {
            Assert.Empty(Validate(candidate, "Value", "2.5", type).Failures);
            Assert.False(Passes(candidate, "Value", "2500", type));
        }
    }

    [Theory]
    [InlineData(9025)]
    [InlineData(9999)]
    public void ExplicitNumericUnit_StillDiagnosesAnUnavailableConversion(int unit)
    {
        var model = Wall($"#9101=IFCPROPERTYSINGLEVALUE('Value',$,IFCNUMERICMEASURE(2500.),#{unit});\n", 9101);
        var failure = Assert.Single(Validate(model, "Value", "2500", "IFCNUMERICMEASURE").Failures);
        Assert.Contains("cannot be converted to SI", failure.Message);
    }

    [Fact]
    public void CyclicComplexProperty_IsRejectedWithoutFormattingItsChildren()
    {
        var model = Wall("#9101=IFCCOMPLEXPROPERTY('Glazing',$,'Glazing',(#9102));\n#9102=IFCPROPERTYSINGLEVALUE('Panes',$,IFCCOUNTMEASURE(3),$);\n", 9101);
        var property = Assert.IsType<IfcComplexProperty>(model.AllElements.Single().PropertySets.Single().Find("Glazing"));
        property.Properties.Add(property);

        var failure = Assert.Single(Validate(model, "Glazing", null).Failures);
        Assert.Contains("Glazing", failure.Message);
    }

    [Theory]
    [InlineData("IFCLABEL('')", "IFCLABEL", false)]
    [InlineData("IFCLABEL('   ')", null, false)]
    [InlineData("IFCLABEL('.U.')", "IFCLABEL", true)]
    [InlineData("$", null, false)]
    [InlineData("IFCBOOLEAN(.F.)", "IFCBOOLEAN", true)]
    [InlineData("IFCLOGICAL(.F.)", "IFCLOGICAL", true)]
    [InlineData("IFCLOGICAL(.U.)", "IFCLOGICAL", false)]
    [InlineData("IFCINTEGER(0)", "IFCINTEGER", true)]
    public void ValueLessFacet_RequiresAPopulatedValue(string nominal, string? dataType, bool passes)
    {
        var model = Wall($"#9101=IFCPROPERTYSINGLEVALUE('Value',$,{nominal},$);\n", 9101);
        Assert.Equal(passes, Passes(model, "Value", null, dataType));
    }

    [Theory]
    [InlineData("$", "IFCLABEL", false)]
    [InlineData("IFCLABEL('')", "IFCLABEL", false)]
    [InlineData("IFCLOGICAL(.U.)", "IFCLOGICAL", false)]
    [InlineData("IFCLABEL('Other')", "IFCLABEL", true)]
    [InlineData("IFCINTEGER(0)", "IFCLABEL", true)]
    public void PropertyCardinality_DistinguishesUnpopulatedSlotsFromPopulatedMismatches(string nominal, string dataType, bool populated)
    {
        var model = Wall($"#9101=IFCPROPERTYSINGLEVALUE('Value',$,{nominal},$);\n", 9101);
        Assert.Equal(populated, Passes(model, "Value", null));
        Assert.False(Passes(model, "Value", null, cardinality: "prohibited"));
        Assert.Equal(!populated, Passes(model, "Value", "Target", dataType, cardinality: "optional"));
    }

    [Fact]
    public void Fahrenheit_IsComparedInKelvinAfterImportAndResave()
    {
        var model = Wall("#9101=IFCPROPERTYSINGLEVALUE('Value',$,IFCTHERMODYNAMICTEMPERATUREMEASURE(68.),#9024);\n", 9101);
        foreach (var candidate in new[] { model, Reopen(model) })
        {
            Assert.True(Passes(candidate, "Value", "293.15", "IFCTHERMODYNAMICTEMPERATUREMEASURE"));
            Assert.False(Passes(candidate, "Value", "68", "IFCTHERMODYNAMICTEMPERATUREMEASURE"));
        }
    }

    [Theory]
    [InlineData("#9025")]
    [InlineData("#9999")]
    public void AnUnconvertibleOrDanglingUnit_IsNotComparedAsSi(string unit)
    {
        var model = Wall($"#9101=IFCPROPERTYSINGLEVALUE('Value',$,IFCTHERMODYNAMICTEMPERATUREMEASURE(68.),{unit});\n", 9101);

        Assert.True(Passes(model, "Value", null, "IFCTHERMODYNAMICTEMPERATUREMEASURE"));
        var failure = Assert.Single(Validate(model, "Value", "68", "IFCTHERMODYNAMICTEMPERATUREMEASURE").Failures);
        Assert.Contains("cannot be converted to SI", failure.Message);
    }

    [Theory]
    [InlineData(9025, "", 0, "cannot be converted to SI")]
    [InlineData(9013, "", 1, "prohibited specification")]
    [InlineData(9025, "<material><value><simpleValue>Steel</simpleValue></value></material>", 0, null)]
    [InlineData(9025, "<property><propertySet><simpleValue>Pset_Test</simpleValue></propertySet><baseName><simpleValue>Missing</simpleValue></baseName></property>", 0, null)]
    public void ProhibitedSpecification_ReportsIndeterminateApplicabilityOnlyWithoutAnotherMismatch(
        int unit, string otherFilter, int applicable, string? diagnostic)
    {
        var model = Wall($"#9101=IFCPROPERTYSINGLEVALUE('Value',$,IFCTHERMODYNAMICTEMPERATUREMEASURE(68.),#{unit});\n", 9101);
        var document = XDocument.Parse($"""
            <ids xmlns="http://standards.buildingsmart.org/IDS">
              <specifications><specification name="No matching walls" ifcVersion="IFC4">
                <applicability minOccurs="0" maxOccurs="0">
                  <entity><name><simpleValue>IFCWALL</simpleValue></name></entity>
                  <property dataType="IFCTHERMODYNAMICTEMPERATUREMEASURE">
                    <propertySet><simpleValue>Pset_Test</simpleValue></propertySet>
                    <baseName><simpleValue>Value</simpleValue></baseName>
                    <value><simpleValue>68</simpleValue></value>
                  </property>
                  {otherFilter}
                </applicability>
              </specification></specifications>
            </ids>
            """);

        var report = model.ValidateIds(document);
        Assert.Equal(applicable, report.TotalApplicableElements);
        if (diagnostic is null)
        {
            Assert.Empty(report.Failures);
            Assert.Equal(1, report.PassedSpecifications);
        }
        else
        {
            var failure = Assert.Single(report.Failures);
            Assert.Equal(model.AllElements.Single().GlobalId, failure.ElementGuid);
            Assert.Contains(diagnostic, failure.Message);
            Assert.Equal(1, report.FailedSpecifications);
        }
    }

    [Theory]
    [InlineData("9007199254740993", 9035, "9007199254740993", "9007199254740992")]
    [InlineData("500", 9036, "0.5", "500")]
    [InlineData("1000", 9036, "1.0", "1000")]
    public void CountRates_KeepIdentityIntegersExactAndCompareScaledValuesAsReals(string nominal, int unit, string matching, string wrong)
    {
        var model = Wall($"#9101=IFCPROPERTYSINGLEVALUE('Value',$,IFCINTEGERCOUNTRATEMEASURE({nominal}),#{unit});\n", 9101);
        foreach (var candidate in new[] { model, Reopen(model) })
        {
            Assert.True(Passes(candidate, "Value", matching, "IFCINTEGERCOUNTRATEMEASURE"));
            Assert.False(Passes(candidate, "Value", wrong, "IFCINTEGERCOUNTRATEMEASURE"));
        }
    }

    [Theory]
    [InlineData("1.E-320", "1000", "0")]
    [InlineData("1.E-325", "0.01", "0")]
    public void AScaleOutsideDoubleRange_IsAppliedBeforeRounding(string nominal, string matching, string wrong)
    {
        var model = Wall($"#9101=IFCPROPERTYSINGLEVALUE('Value',$,IFCLENGTHMEASURE({nominal}),#9045);\n", 9101);
        foreach (var candidate in new[] { model, Reopen(model) })
        {
            Assert.True(Passes(candidate, "Value", matching, "IFCLENGTHMEASURE"));
            Assert.False(Passes(candidate, "Value", wrong, "IFCLENGTHMEASURE"));
        }
    }

    [Theory]
    [InlineData(true, "3000", "IFCTEXT")]
    [InlineData(false, "2500", "IFCREAL")]
    public void EditedLength_UsesItsOwnValueAndTypeBeforeAndAfterSave(bool editText, string matching, string dataType)
    {
        var model = Wall("#9101=IFCPROPERTYSINGLEVALUE('Value',$,IFCLENGTHMEASURE(2500.),#9001);\n", 9101);
        Assert.True(Passes(model, "Value", "2.5", "IFCLENGTHMEASURE"));
        var property = Assert.IsType<IfcPropertySingleValue>(model.AllElements.Single().PropertySets.Single().Find("Value"));
        if (editText) property.Value = "3000";
        else property.Type = "IfcReal";

        foreach (var candidate in new[] { model, Reopen(model) })
        {
            Assert.True(Passes(candidate, "Value", matching, dataType));
            Assert.False(Passes(candidate, "Value", "2.5", dataType));
            Assert.False(Passes(candidate, "Value", null, "IFCLENGTHMEASURE"));
        }
    }

    [Theory]
    [InlineData(false, "required")]
    [InlineData(false, "prohibited")]
    [InlineData(true, "required")]
    public void PropertyRestriction_IsReportedRatherThanTreatedAsAnOmittedValue(bool inApplicability, string cardinality)
    {
        var model = Wall("#9101=IFCPROPERTYLISTVALUE('Value',$,(IFCREAL(5.),IFCREAL(6.)),$);\n", 9101);
        const string bounds = "<xs:restriction base=\"xs:double\"><xs:minInclusive value=\"2\"/><xs:maxInclusive value=\"4\"/></xs:restriction>";
        Assert.True(Passes(model, "Value", null, "IFCREAL"));
        var failure = Assert.Single(Validate(model, "Value", null, "IFCREAL", cardinality, bounds, inApplicability).Failures);
        Assert.Contains("restriction", failure.Message);
    }

    [Theory]
    [InlineData("baseName", "Val.*", "wrong", false)]
    [InlineData("propertySet", "Other.*", "right", false)]
    [InlineData("baseName", "Val.*", "right", true)]
    [InlineData("propertySet", "Other.*", "right", true)]
    public void PropertyNameRestriction_IsReportedBeforeMatching(string field, string pattern, string actual, bool inApplicability)
    {
        var model = Wall($"#9101=IFCPROPERTYSINGLEVALUE('Value',$,IFCLABEL('{actual}'),$);\n", 9101);
        string restriction = $"<xs:restriction base=\"xs:string\"><xs:pattern value=\"{pattern}\"/></xs:restriction>";
        var report = Validate(model, "Value", "right", "IFCLABEL", restriction: restriction,
            inApplicability: inApplicability, restrictionField: field);
        Assert.Equal(inApplicability ? 0 : 1, report.TotalApplicableElements);
        Assert.Contains("restriction", Assert.Single(report.Failures).Message);
    }

    [Theory]
    [InlineData("IFCWALL", 1, 2)]
    [InlineData("IFCPUMP", 0, 0)]
    public void RestrictedRequirement_LeavesTheOtherRequirementsChecked(string entity, int applicable, int failures)
    {
        var model = Wall("#9101=IFCPROPERTYSINGLEVALUE('Value',$,IFCLABEL('right'),$);\n", 9101);
        model.AllElements.Single().Tag = null;
        var report = model.ValidateIds(XDocument.Parse($"""
            <ids xmlns="http://standards.buildingsmart.org/IDS" xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <specifications><specification name="Tagged" ifcVersion="IFC4">
                <applicability minOccurs="0" maxOccurs="unbounded"><entity><name><simpleValue>{entity}</simpleValue></name></entity></applicability>
                <requirements>
                  <property><propertySet><simpleValue>Pset_Test</simpleValue></propertySet><baseName><simpleValue>Value</simpleValue></baseName>
                    <value><xs:restriction base="xs:string"><xs:pattern value="r.*"/></xs:restriction></value></property>
                  <attribute><name><simpleValue>Tag</simpleValue></name></attribute>
                </requirements>
              </specification></specifications>
            </ids>
            """));

        Assert.Equal(applicable, report.TotalApplicableElements);
        Assert.Equal(failures, report.Failures.Count);
        if (failures == 0) return;
        Assert.Contains("restriction", Assert.Single(report.Failures, f => f.FacetType == "Property").Message);
        Assert.Contains("Tag", Assert.Single(report.Failures, f => f.FacetType == "Attribute").Message);
    }

    [Theory]
    [InlineData("IFCPROPERTYSINGLEVALUE('Value',$,IFCREAL(5.),#9001)", "IFCREAL", "5", "6")]
    [InlineData("IFCPROPERTYSINGLEVALUE('Value',$,IFCREAL(5.),#9999)", "IFCREAL", "5", "6")]
    [InlineData("IFCPROPERTYSINGLEVALUE('Value',$,IFCINTEGER(5),#9001)", "IFCINTEGER", "5", "6")]
    [InlineData("IFCPROPERTYSINGLEVALUE('Value',$,IFCINTEGER(5),#9025)", "IFCINTEGER", "5", "6")]
    [InlineData("IFCPROPERTYSINGLEVALUE('Value',$,IFCCOUNTMEASURE(5),#9001)", "IFCCOUNTMEASURE", "5", "6")]
    [InlineData("IFCPROPERTYSINGLEVALUE('Value',$,IFCCOUNTMEASURE(5),#9025)", "IFCCOUNTMEASURE", "5", "6")]
    [InlineData("IFCPROPERTYSINGLEVALUE('Value',$,IFCLABEL('a'),#9001)", "IFCLABEL", "a", "b")]
    [InlineData("IFCPROPERTYLISTVALUE('Value',$,(IFCREAL(5.),IFCREAL(6.)),#9001)", "IFCREAL", "6", "7")]
    [InlineData("IFCPROPERTYLISTVALUE('Value',$,(IFCLABEL('a'),IFCLABEL('b')),#9001)", "IFCLABEL", "b", "c")]
    public void ExplicitUnitOfATypeWithoutAUnit_DoesNotHideTheValue(string property, string type, string matching, string wrong)
    {
        var model = Wall($"#9101={property};\n", 9101);
        Assert.Empty(Validate(model, "Value", matching, type).Failures);
        Assert.Contains("expected", Assert.Single(Validate(model, "Value", wrong, type).Failures).Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MonetaryValue_IsComparedInItsCurrency(bool projectCurrency)
    {
        var source = IfcModel.Create("Ids", IfcSchema.Ifc4);
        source.AddExtrudedRectangle("Wall", 8, 4, 2, ifcType: "IFCWALL").GetOrCreatePropertySet("Pset_Test").Add("Value", "placeholder");
        string step = source.ToStepString().Replace("IFCTEXT('placeholder'),$", $"IFCMONETARYMEASURE(100.),{(projectCurrency ? "$" : "#9051")}", StringComparison.Ordinal);
        if (projectCurrency) step = step.Replace("IFCUNITASSIGNMENT((", "IFCUNITASSIGNMENT((#9051,", StringComparison.Ordinal);
        int end = step.LastIndexOf("ENDSEC;", StringComparison.Ordinal);
        using var reader = new StringReader(step[..end] + "#9051=IFCMONETARYUNIT('EUR');\n" + step[end..]);
        var model = IfcModel.Open(reader);

        foreach (var candidate in new[] { model, Reopen(model) })
        {
            Assert.Empty(Validate(candidate, "Value", "100", "IFCMONETARYMEASURE").Failures);
            Assert.Contains("expected", Assert.Single(Validate(candidate, "Value", "101", "IFCMONETARYMEASURE").Failures).Message);
        }
    }

    [Theory]
    [InlineData("5000", "#9001")]
    [InlineData("5", "#9009")]
    [InlineData("5.", "#9009")]
    public void NumericValueWithAUnit_IsComparedAsReal(string nominal, string unit)
    {
        var model = Wall($"#9101=IFCPROPERTYSINGLEVALUE('Value',$,IFCNUMERICMEASURE({nominal}),{unit});\n", 9101);
        foreach (var candidate in new[] { model, Reopen(model) })
        {
            Assert.True(Passes(candidate, "Value", "5.0", "IFCNUMERICMEASURE"));
            Assert.False(Passes(candidate, "Value", "5000", "IFCNUMERICMEASURE"));
        }
    }

    [Fact]
    public void SelectionMadeFromText_HasTheTypeOfItsEnumerationMember()
    {
        var model = Wall("#9101=IFCPROPERTYENUMERATEDVALUE('Value',$,(IFCLABEL('Matte')),#9020);\n", 9101);
        var property = Assert.IsType<IfcPropertyEnumeratedValue>(model.AllElements.Single().PropertySets.Single().Find("Value"));
        property.Values.Clear();
        property.Values.Add(IfcValue.FromText("Gloss"));

        foreach (var candidate in new[] { model, Reopen(model) })
        {
            Assert.True(Passes(candidate, "Value", "Gloss", "IFCLABEL"));
            Assert.False(Passes(candidate, "Value", "Gloss", "IFCTEXT"));
        }
    }

    [Theory]
    [InlineData("Pset_Test", "Value", true)]
    [InlineData("Pset_Test", "VALUE", false)]
    [InlineData("Pset_TEST", "Value", false)]
    public void PropertyOfTheType_AppliesUnlessTheElementOverridesTheExactName(string setName, string propertyName, bool overrides)
    {
        var model = Wall($"#9101=IFCPROPERTYSINGLEVALUE('{propertyName}',$,IFCLABEL('own'),$);\n", 9101);
        var element = model.AllElements.Single();
        element.PropertySets.Single().Name = setName;
        var type = model.GetOrCreateType("Wall type", "IFCWALLTYPE");
        var set = new IfcPropertySet { Name = "Pset_Test" };
        set.Add("Value", "of the type");
        set.Add("Shared", "yes");
        type.PropertySets.Add(set);
        element.TypeProduct = type;

        foreach (var candidate in new[] { model, Reopen(model) })
        {
            Assert.True(Passes(candidate, "Shared", "yes"));
            Assert.False(Passes(candidate, "Shared", null, cardinality: "prohibited"));
            Assert.Equal(overrides, Passes(candidate, "Value", "own"));
            Assert.Equal(!overrides, Passes(candidate, "Value", "of the type"));
        }
    }

    [Theory]
    [InlineData("IFCLOGICAL(.U.)", false)]
    [InlineData("IFCLOGICAL(.U.),IFCLOGICAL(.F.)", true)]
    public void LogicalList_RequiresAKnownValue(string values, bool passes)
    {
        var model = Wall($"#9101=IFCPROPERTYLISTVALUE('Value',$,({values}),$);\n", 9101);
        Assert.Equal(passes, Passes(model, "Value", null, "IFCLOGICAL"));
        Assert.False(Passes(model, "Value", ".U.", "IFCLOGICAL"));
    }

    [Fact]
    public void Ifc43Fahrenheit_UsesTheReciprocalConversionFactor()
    {
        var model = Wall("IFC4X3_ADD2", "#9101=IFCPROPERTYSINGLEVALUE('Value',$,IFCTHERMODYNAMICTEMPERATUREMEASURE(68.),#9104);\n" +
            "#9103=IFCMEASUREWITHUNIT(IFCTHERMODYNAMICTEMPERATUREMEASURE(0.5555555555555556),#9013);\n" +
            "#9104=IFCCONVERSIONBASEDUNITWITHOFFSET(#9022,.THERMODYNAMICTEMPERATUREUNIT.,'Fahrenheit',#9103,-459.67);\n", 9101);
        Assert.Equal(IfcSchema.Ifc4x3, model.Schema);
        Assert.True(Passes(model, "Value", "293.15", "IFCTHERMODYNAMICTEMPERATUREMEASURE"));
        Assert.False(Passes(model, "Value", "949.806", "IFCTHERMODYNAMICTEMPERATUREMEASURE"));
    }

    [Theory]
    [InlineData("1.E+308", "1.E+10", "1.E-300", "1.E+18")]
    [InlineData("1.E+308", "1.E-10", "1.E-300", "0.01")]
    [InlineData("1.E-308", "1.E-30", "1.E+308", "1.E-30")]
    public void CopiedPowerUnit_ComposesFactorsBeforeRounding(string inner, string outer, string nominal, string watts)
    {
        var model = Wall($"#9101=IFCPROPERTYSINGLEVALUE('Value',$,IFCPOWERMEASURE({nominal}),#9107);\n" +
            "#9102=IFCDIMENSIONALEXPONENTS(2,1,-3,0,0,0,0);\n" +
            "#9103=IFCSIUNIT(*,.POWERUNIT.,$,.WATT.);\n" +
            $"#9104=IFCMEASUREWITHUNIT(IFCPOWERMEASURE({inner}),#9103);\n" +
            "#9105=IFCCONVERSIONBASEDUNIT(#9102,.POWERUNIT.,'inner',#9104);\n" +
            $"#9106=IFCMEASUREWITHUNIT(IFCPOWERMEASURE({outer}),#9105);\n" +
            "#9107=IFCCONVERSIONBASEDUNIT(#9102,.POWERUNIT.,'outer',#9106);\n", 9101);
        foreach (var candidate in new[] { model, Reopen(model) })
        {
            Assert.True(Passes(candidate, "Value", watts, "IFCPOWERMEASURE"));
            Assert.False(Passes(candidate, "Value", nominal, "IFCPOWERMEASURE"));
        }
    }

    [Fact]
    public void EditedLengthList_KeepsTheImportedTypeAndUnitBeforeAndAfterSave()
    {
        var model = Wall("#9101=IFCPROPERTYLISTVALUE('Value',$,(IFCLENGTHMEASURE(2500.),IFCLENGTHMEASURE(5000.)),#9001);\n", 9101);
        var property = Assert.IsType<IfcPropertyListValue>(model.AllElements.Single().PropertySets.Single().Find("Value"));
        property.Values[0].Value = "3000";

        foreach (var candidate in new[] { model, Reopen(model) })
        {
            Assert.True(Passes(candidate, "Value", "3", "IFCLENGTHMEASURE"));
            Assert.False(Passes(candidate, "Value", "3000"));
            Assert.False(Passes(candidate, "Value", "2.5", "IFCLENGTHMEASURE"));
        }
    }

    [Theory]
    [InlineData("6000", true)]
    [InlineData("not a length", false)]
    public void EditingLaterListValue_DeterminesTheTypeOfTheWholeSlot(string edit, bool staysTyped)
    {
        var model = Wall("#9101=IFCPROPERTYLISTVALUE('Value',$,(IFCLENGTHMEASURE(2500.),IFCLENGTHMEASURE(5000.)),#9001);\n", 9101);
        var property = Assert.IsType<IfcPropertyListValue>(model.AllElements.Single().PropertySets.Single().Find("Value"));
        string first = property.Values[0].Value;
        property.Values[1].Value = edit;

        foreach (var candidate in new[] { model, Reopen(model) })
        {
            // The writer can change the nominal from 2500 mm to 2.5 m, but only when it keeps the slot's type.
            Assert.Equal(staysTyped, Passes(candidate, "Value", "2.5", "IFCLENGTHMEASURE"));
            Assert.Equal(staysTyped, Passes(candidate, "Value", "6", "IFCLENGTHMEASURE"));
            Assert.Equal(!staysTyped, Passes(candidate, "Value", first, "IFCTEXT"));
        }
    }

    [Theory]
    [InlineData("c", "IfcText")]
    [InlineData("42", "IfcInteger")]
    public void EditingTableColumn_LeavesTheOtherColumnTyped(string edit, string type)
    {
        var model = Wall("#9101=IFCPROPERTYTABLEVALUE('Value',$,(IFCLENGTHMEASURE(2500.),IFCLENGTHMEASURE(5000.)),(IFCLABEL('a'),IFCLABEL('b')),$,#9001,$,$);\n", 9101);
        var property = Assert.IsType<IfcPropertyTableValue>(model.AllElements.Single().PropertySets.Single().Find("Value"));
        property.DefinedValues[1].Value = edit;
        property.DefinedValues[1].Type = type;

        foreach (var candidate in new[] { model, Reopen(model) })
        {
            Assert.True(Passes(candidate, "Value", "2.5", "IFCLENGTHMEASURE"));
            Assert.True(Passes(candidate, "Value", "a", "IFCTEXT"));
            Assert.True(Passes(candidate, "Value", edit, "IFCTEXT"));
            Assert.False(Passes(candidate, "Value", "a", "IFCLABEL"));
        }
    }

    [Theory]
    [InlineData(false, "actual", "IfcReal", "IFCTEXT")]
    [InlineData(false, "2.5", "IfcReal", "IFCREAL")]
    [InlineData(true, "actual", "IfcReal", "IFCTEXT")]
    [InlineData(true, "2.5", "IfcReal", "IFCREAL")]
    [InlineData(true, "actual", "IfcLabel", "IFCTEXT")]
    public void AuthoredOrRetypedSingleValue_HasTheTypeTheWriterEmits(bool authored, string value, string type, string written)
    {
        var model = Wall($"#9101=IFCPROPERTYSINGLEVALUE('Value',$,IFCLABEL('{value}'),$);\n", 9101);
        var set = model.AllElements.Single().PropertySets.Single();
        if (authored) set.Properties[0] = new IfcPropertySingleValue { Name = "Value", Value = value, Type = type };
        else Assert.IsType<IfcPropertySingleValue>(set.Find("Value")).Type = type;

        foreach (var candidate in new[] { model, Reopen(model) })
        {
            Assert.True(Passes(candidate, "Value", null, written));
            Assert.Equal(written == "IFCREAL", Passes(candidate, "Value", null, "IFCREAL"));
        }
    }

    [Theory]
    [InlineData("Gloss", 0)]
    [InlineData("Matte", 1)]
    public void UnselectedEnumerationMember_CountsTowardsTheTypeOfTheSelection(string selection, int unselected)
    {
        var model = Wall($"#9101=IFCPROPERTYENUMERATEDVALUE('Value',$,(IFCLABEL('{selection}')),#9020);\n", 9101);
        var property = Assert.IsType<IfcPropertyEnumeratedValue>(model.AllElements.Single().PropertySets.Single().Find("Value"));
        property.Enumeration!.Values[unselected] = IfcValue.FromInt(42);

        foreach (var candidate in new[] { model, Reopen(model) })
        {
            Assert.True(Passes(candidate, "Value", selection, "IFCTEXT"));
            Assert.False(Passes(candidate, "Value", null, "IFCLABEL"));
            Assert.False(Passes(candidate, "Value", "42"));
        }
    }

    [Fact]
    public void SelectionWithoutAnEnumeration_KeepsEachValueType()
    {
        var model = Wall("#9101=IFCPROPERTYENUMERATEDVALUE('Value',$,(IFCLABEL('Gloss'),IFCINTEGER(7)),$);\n", 9101);
        foreach (var candidate in new[] { model, Reopen(model) })
        {
            Assert.True(Passes(candidate, "Value", "Gloss", "IFCLABEL"));
            Assert.True(Passes(candidate, "Value", "7", "IFCINTEGER"));
            Assert.False(Passes(candidate, "Value", "7", "IFCTEXT"));
        }
    }

    [Theory]
    [InlineData("IFCLENGTHMEASURE", "1.", "10.", "2", false)]
    [InlineData("IFCLENGTHMEASURE", "2.", "10.", "1", true)]
    [InlineData("IFCNUMERICMEASURE", "1.", "10.", "2", false)]
    [InlineData("IFCLENGTHMEASURE", "1.", "0.", "12", false)]
    [InlineData("IFCLENGTHMEASURE", "2.", "0.", "6", false)]
    [InlineData("IFCLENGTHMEASURE", "2.", "0.", "6", true)]
    [InlineData("IFCNUMERICMEASURE", "2.", "0.", "6", false)]
    [InlineData("IFCLENGTHMEASURE", "2.", "4.", "4", false)]
    [InlineData("IFCNUMERICMEASURE", "2.", "4.", "4", false)]
    public void OffsetLengthUnit_IsComparedInSi(string type, string factor, string offset, string expected, bool projectDefault)
    {
        string unit = projectDefault ? "$" : "#9103";
        var model = Wall("IFC4", $"#9101=IFCPROPERTYSINGLEVALUE('Value',$,{type}(12.),{unit});\n" +
            $"#9102=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE({factor}),#9009);\n" +
            $"#9103=IFCCONVERSIONBASEDUNITWITHOFFSET(#9041,.LENGTHUNIT.,'shifted metre',#9102,{offset});\n", [9101], projectDefault ? 9103 : null);
        using var reader = new StringReader(model.ToStepString());
        var file = StepReader.Read(reader);
        var property = Assert.Single(file.OfType("IFCPROPERTYSINGLEVALUE"));
        Assert.Equal($"{type}(12.)", property.GetRaw(2));
        var writtenUnit = file.Find(property.GetRef(3));
        Assert.NotNull(writtenUnit);
        Assert.Equal("IFCCONVERSIONBASEDUNITWITHOFFSET", writtenUnit.Type);
        Assert.Equal(offset, writtenUnit.GetRaw(4));

        foreach (var candidate in new[] { model, Reopen(model) })
        {
            Assert.True(Passes(candidate, "Value", expected, type));
            Assert.False(Passes(candidate, "Value", "24", type));
            Assert.False(Passes(candidate, "Value", expected == "12" ? "2" : "12", type));
        }
    }

    // Units a project or a property can declare that have no scale of their own: an offset unit, a derived unit, and a
    // conversion over a derived unit
    private const string OverrideUnits =
        "#9102=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.),#9009);\n" +
        "#9103=IFCCONVERSIONBASEDUNITWITHOFFSET(#9041,.LENGTHUNIT.,'doubled metre',#9102,0.);\n" +
        "#9104=IFCCONVERSIONBASEDUNITWITHOFFSET(#9041,.LENGTHUNIT.,'shifted metre',#9102,4.);\n" +
        "#9105=IFCDERIVEDUNITELEMENT(#9001,2);\n" +
        "#9106=IFCDERIVEDUNIT((#9105),.USERDEFINED.,'derived square millimetre');\n" +
        "#9107=IFCMEASUREWITHUNIT(IFCAREAMEASURE(645.16),#9106);\n" +
        "#9108=IFCCONVERSIONBASEDUNIT(#9109,.AREAUNIT.,'square inch',#9107);\n" +
        "#9109=IFCDIMENSIONALEXPONENTS(2,0,0,0,0,0,0);\n" +
        "#9110=IFCCONTEXTDEPENDENTUNIT(#9041,.LENGTHUNIT.,'pace');\n" +
        "#9111=IFCDERIVEDUNITELEMENT(#9110,2);\n" +
        "#9112=IFCDERIVEDUNIT((#9111),.USERDEFINED.,'square pace');\n" +
        "#9113=IFCMEASUREWITHUNIT(IFCREAL(2.),#9112);\n" +
        "#9114=IFCCONVERSIONBASEDUNIT(#9109,.AREAUNIT.,'two square paces',#9113);\n";

    // A selection without an enumeration reference has no place for a unit, so it is saved in the project unit
    [Theory]
    [InlineData(".LENGTHUNIT.", 9103, "IFCLENGTHMEASURE", "12.", IfcLengthUnit.Metre, "IFCLENGTHMEASURE(6.)", "6")]
    [InlineData(".LENGTHUNIT.", 9103, "IFCLENGTHMEASURE", "12.", IfcLengthUnit.Millimetre, "IFCLENGTHMEASURE(6000.)", "6")]
    [InlineData(".LENGTHUNIT.", 9104, "IFCPOSITIVELENGTHMEASURE", "12.", IfcLengthUnit.Metre, "IFCPOSITIVELENGTHMEASURE(4.)", "4")]
    [InlineData(".AREAUNIT.", 9108, "IFCAREAMEASURE", "2000.", IfcLengthUnit.Metre, "IFCAREAMEASURE(1.29032)", "1.29032")]
    public void SelectionWithoutAnEnumeration_IsSavedInTheProjectUnit(string unitType, int unit, string type, string nominal,
        IfcLengthUnit saveIn, string written, string si)
    {
        var model = Wall("IFC4", $"#9101=IFCPROPERTYENUMERATEDVALUE('Value',$,({type}({nominal})),$);\n" + OverrideUnits,
            [9101], unit, unitType);
        Assert.True(Passes(model, "Value", si, type));
        model.LengthUnit = saveIn;

        string record = $"IFCPROPERTYENUMERATEDVALUE('Value',$,({written}),$)";
        Assert.Contains(record, model.ToStepString());
        var reopened = Reopen(model);
        Assert.True(Passes(reopened, "Value", si, type));
        Assert.Contains(record, reopened.ToStepString());
    }

    // A converted value that its type cannot hold, or a unit with no conversion, is reported and written as text
    [Theory]
    [InlineData(".LENGTHUNIT.", 9104, "IFCPOSITIVELENGTHMEASURE", "1.")]
    [InlineData(".AREAUNIT.", 9114, "IFCAREAMEASURE", "5.")]
    public void SelectionThatCannotBeConverted_IsSavedAsTextWithAWarning(string unitType, int unit, string type, string nominal)
    {
        var model = Wall("IFC4", $"#9101=IFCPROPERTYENUMERATEDVALUE('Value',$,({type}({nominal})),$);\n" + OverrideUnits,
            [9101], unit, unitType);

        Assert.Contains($"IFCPROPERTYENUMERATEDVALUE('Value',$,(IFCTEXT('{nominal}')),$)", model.ToStepString());
        Assert.Contains(model.SaveWarnings, warning => warning.Contains("'Value'", StringComparison.Ordinal)
            && warning.Contains("without its unit", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConversionOverADerivedUnit_IsComparedInSiAndKeepsItsType(bool projectDefault)
    {
        var model = Wall("IFC4", $"#9101=IFCPROPERTYSINGLEVALUE('Value',$,IFCAREAMEASURE(2000.),{(projectDefault ? "$" : "#9108")});\n"
            + OverrideUnits, [9101], projectDefault ? 9108 : null, ".AREAUNIT.");

        using var reader = new StringReader(model.ToStepString());
        var file = StepReader.Read(reader);
        var property = Assert.Single(file.OfType("IFCPROPERTYSINGLEVALUE"));
        Assert.Equal("IFCAREAMEASURE(2000.)", property.GetRaw(2));
        Assert.Equal("IFCCONVERSIONBASEDUNIT", file.Find(property.GetRef(3))?.Type);

        foreach (var candidate in new[] { model, Reopen(model) })
        {
            Assert.True(Passes(candidate, "Value", "1.29032", "IFCAREAMEASURE"));
            Assert.False(Passes(candidate, "Value", "2000", "IFCAREAMEASURE"));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PropertyAndSetNames_AreComparedWithTheirSpaces(bool inApplicability)
    {
        var model = Wall("#9101=IFCPROPERTYSINGLEVALUE('Finish',$,IFCLABEL('plain'),$);\n" +
            "#9102=IFCPROPERTYSINGLEVALUE('Finish ',$,IFCLABEL('padded'),$);\n", 9101, 9102);
        model.AllElements.Single().GetOrCreatePropertySet("Pset_Test ").Add("Finish", "other");

        foreach (var candidate in new[] { model, Reopen(model) })
        {
            bool Matches(string set, string name, string value) => Validate(candidate, name, value, inApplicability: inApplicability,
                restriction: $"<simpleValue>{set}</simpleValue>", restrictionField: "propertySet").Failures.Count == 0;
            Assert.True(Matches("Pset_Test", "Finish", "plain"));
            Assert.True(Matches("Pset_Test", "Finish ", "padded"));
            Assert.False(Matches("Pset_Test", "Finish ", "plain"));
            Assert.False(Matches("Pset_Test", "Finish", "padded"));
            Assert.True(Matches("Pset_Test ", "Finish", "other"));
            Assert.False(Matches("Pset_Test ", "Finish", "plain"));
            Assert.False(Matches("Pset_Test", "Finish", "other"));
        }
    }

    [Theory]
    [InlineData("IFC4", "IFCAREAMEASURE", "#9103")]
    [InlineData("IFC2X3", "IFCAREAMEASURE", "#9103")]
    [InlineData("IFC4", "IFCNUMERICMEASURE", "#9103")]
    [InlineData("IFC4", "IFCAREAMEASURE", "#9104")]
    public void AreaInSquareMillimetres_IsComparedInSi(string schema, string type, string unit)
    {
        var model = Wall(schema, $"#9101=IFCPROPERTYSINGLEVALUE('Value',$,{type}(2500000.),{unit});\n" +
            "#9102=IFCDERIVEDUNITELEMENT(#9001,2);\n" +
            "#9103=IFCDERIVEDUNIT((#9102),.USERDEFINED.,'derived square millimetre');\n" +
            "#9104=IFCSIUNIT(*,.AREAUNIT.,.MILLI.,.SQUARE_METRE.);\n", 9101);

        Assert.True(Passes(model, "Value", "2.5", type));
        Assert.False(Passes(model, "Value", "2500000", type));
        Assert.True(Passes(Reopen(model), "Value", "2.5", type));
        if (unit != "#9103") return;

        using var reader = new StringReader(model.ToStepString());
        var file = StepReader.Read(reader);
        var property = Assert.Single(file.OfType("IFCPROPERTYSINGLEVALUE"));
        var writtenUnit = file.Find(property.GetRef(3));
        Assert.NotNull(writtenUnit);
        Assert.Equal("IFCDERIVEDUNIT", writtenUnit.Type);
        var component = file.Find(Assert.Single(writtenUnit.GetRefList(0)!));
        Assert.Equal(2, component?.GetInt(1));
        Assert.Equal(".MILLI.", file.Find(component?.GetRef(0))?.GetRaw(2));
    }

    [Theory]
    [InlineData("#9999")]
    [InlineData("#9024")]
    public void InvalidLengthUnit_IsNotComparedAsSi(string unit)
    {
        var model = Wall($"#9101=IFCPROPERTYSINGLEVALUE('Value',$,IFCLENGTHMEASURE(12.),{unit});\n", 9101);
        Assert.Contains("SI", Assert.Single(Validate(model, "Value", "12", "IFCLENGTHMEASURE").Failures).Message);
    }

    [Theory]
    [InlineData("+01", false)]
    [InlineData("3", true)]
    public void EditedTableKey_OnlyMatchingDistinctRowsAreAudited(string secondKey, bool keepsSecondRow)
    {
        var model = Wall("#9101=IFCPROPERTYTABLEVALUE('Value',$,(IFCINTEGER(1),IFCINTEGER(2)),(IFCLABEL('first'),IFCLABEL('second')),$,$,$,$);\n", 9101);
        var table = Assert.IsType<IfcPropertyTableValue>(model.AllElements.Single().PropertySets.Single().Find("Value"));
        table.DefiningValues[1].Value = secondKey;

        foreach (var candidate in new[] { model, Reopen(model) })
        {
            Assert.True(Passes(candidate, "Value", "first", "IFCLABEL"));
            Assert.Equal(keepsSecondRow, Passes(candidate, "Value", "second", "IFCLABEL"));
            Assert.True(Passes(candidate, "Value", "1", "IFCINTEGER"));
            Assert.False(Passes(candidate, "Value", "2", "IFCINTEGER"));
        }
    }

    private static IfcModel Reopen(IfcModel model)
    {
        using var reader = new StringReader(model.ToStepString());
        return IfcModel.Open(reader);
    }
}
