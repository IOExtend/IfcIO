using System.Xml.Linq;
using IfcIO.Core;
using IfcIO.Model;
using IfcIO.Schema;
using IfcIO.Validation.Ids;
using Xunit;

namespace IfcIO.Tests;

// IDS property facets check every kind of property as IfcTester does, with the data type and with values in SI units
public class IdsPropertyKindTests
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
        "#9021=IFCPROPERTYENUMERATION('Power',(IFCPOWERMEASURE(1.5),IFCPOWERMEASURE(3.)),#9002);\n";

    // A wall in a model in metres whose property set Pset_Test holds the given property records, by id
    private static IfcModel Wall(string records, params int[] ids)
    {
        var model = IfcModel.Create("Ids", IfcSchema.Ifc4);
        model.LengthUnit = IfcLengthUnit.Metre;
        var element = model.AddExtrudedRectangle("Wall", 8, 4, 2, ifcType: "IFCWALL");
        element.GetOrCreatePropertySet("Pset_Test").Add("Value", "placeholder");
        string step = model.ToStepString();
        using (var reader = new StringReader(step))
        {
            var placeholder = Assert.Single(StepReader.Read(reader).OfType("IFCPROPERTYSINGLEVALUE"));
            string list = "(" + string.Join(",", ids.Select(id => $"#{id}")) + ")";
            step = step.Replace($"({StepWriter.Ref(placeholder.Id)}));", $"{list});", StringComparison.Ordinal);
        }
        int end = step.LastIndexOf("ENDSEC;", StringComparison.Ordinal);
        using var opened = new StringReader(step[..end] + Units + records + step[end..]);
        return IfcModel.Open(opened);
    }

    private static bool Passes(IfcModel model, string baseName, string? value, string? dataType = null, string cardinality = "required")
    {
        string attributes = $"cardinality=\"{cardinality}\"" + (dataType is null ? "" : $" dataType=\"{dataType}\"");
        string ids = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <ids xmlns="http://standards.buildingsmart.org/IDS">
              <info><title>Kinds</title></info>
              <specifications>
                <specification name="Walls" ifcVersion="IFC4">
                  <applicability minOccurs="1" maxOccurs="unbounded"><entity><name><simpleValue>IFCWALL</simpleValue></name></entity></applicability>
                  <requirements>
                    <property {attributes}><propertySet><simpleValue>Pset_Test</simpleValue></propertySet>
                      <baseName><simpleValue>{baseName}</simpleValue></baseName>{(value is null ? "" : $"<value><simpleValue>{value}</simpleValue></value>")}</property>
                  </requirements>
                </specification>
              </specifications>
            </ids>
            """;
        return model.ValidateIds(XDocument.Parse(ids)).Failures.Count == 0;
    }

    [Theory]
    [InlineData("Gloss", null, true)]
    [InlineData("Matte", null, false)]
    [InlineData(null, "IFCLABEL", true)]
    [InlineData("Gloss", "IFCTEXT", false)]
    public void EnumeratedValue_MatchesAnyOfItsValues(string? value, string? dataType, bool passes)
    {
        var model = Wall("#9101=IFCPROPERTYENUMERATEDVALUE('Finish',$,(IFCLABEL('Gloss')),#9020);\n", 9101);
        Assert.Equal(passes, Passes(model, "Finish", value, dataType));
    }

    [Theory]
    [InlineData("2", "IFCINTEGER", true)]
    [InlineData("3", null, true)]
    [InlineData("5", "IFCINTEGER", false)]
    [InlineData(null, "IFCREAL", false)]
    public void ListValue_MatchesAnyOfItsValues(string? value, string? dataType, bool passes)
    {
        var model = Wall("#9101=IFCPROPERTYLISTVALUE('Counts',$,(IFCINTEGER(1),IFCINTEGER(2),IFCINTEGER(3)),$);\n", 9101);
        Assert.Equal(passes, Passes(model, "Counts", value, dataType));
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
}
