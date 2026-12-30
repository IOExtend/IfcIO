using IfcIO.Diff;
using IfcIO.Core;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

// Enumerated, list, bounded, table and complex properties are read, kept on re-save with their value types, units,
// nesting and order, and can be edited and created through the API
public class PropertyKindTests
{
    private const string Units =
        "#9001=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);\n" +
        "#9002=IFCSIUNIT(*,.POWERUNIT.,.KILO.,.WATT.);\n" +
        "#9003=IFCSIUNIT(*,.THERMODYNAMICTEMPERATUREUNIT.,$,.KELVIN.);\n" +
        "#9004=IFCSIUNIT(*,.PRESSUREUNIT.,.KILO.,.PASCAL.);\n";

    private const string Finish = "#9010=IFCPROPERTYENUMERATION('Finish',(IFCLABEL('Matte'),IFCLABEL('Gloss'),IFCLABEL('Satin')),$);\n";

    // An opened model whose one element has one property set holding the given property records, in order, by id.
    // The records are added to the file with the units and the Finish enumeration
    private static IfcModel Opened(IfcSchema schema, string records, params int[] ids)
    {
        using var reader = new StringReader(Source(schema, records, ids));
        return IfcModel.Open(reader);
    }

    private static string Source(IfcSchema schema, string records, int[] ids, string? currency = null)
    {
        var model = IfcModel.Create("Kinds", schema);
        if (currency is not null) model.AddCostSchedule("Budget", currency).AddCostItem("Item", unitRate: 1, quantity: 2);
        var element = model.AddExtrudedRectangle("Sample", 8, 4, 2, ifcType: "IFCBUILDINGELEMENTPROXY");
        element.GetOrCreatePropertySet("Pset_Test").Add("Value", "placeholder");
        string step = model.ToStepString();
        var file = Read(step);
        var placeholder = Assert.Single(file.OfType("IFCPROPERTYSINGLEVALUE"));
        string list = "(" + string.Join(",", ids.Select(id => $"#{id}")) + ")";
        step = step.Replace($"({StepWriter.Ref(placeholder.Id)}));", $"{list});", StringComparison.Ordinal);
        Assert.Contains(list, step, StringComparison.Ordinal);
        int end = step.LastIndexOf("ENDSEC;", StringComparison.Ordinal);
        return step[..end] + Units + Finish + records + step[end..];
    }

    private static StepFile Read(string step)
    {
        using var reader = new StringReader(step);
        return StepReader.Read(reader);
    }

    private static IfcModel Reopened(IfcModel model)
    {
        using var reader = new StringReader(model.ToStepString());
        return IfcModel.Open(reader);
    }

    private static List<IfcProperty> Properties(IfcModel model) =>
        Assert.Single(Assert.Single(model.AllElements).PropertySets).Properties;

    private static string Raw(StepFile file, string type, int index = 0) => Assert.Single(file.OfType(type)).GetRaw(index) ?? "$";

    private static IfcPropertySet NewSet(IfcModel model) =>
        model.AddExtrudedRectangle("New", 8, 4, 2, ifcType: "IFCBUILDINGELEMENTPROXY").GetOrCreatePropertySet("Pset_New");

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Open_ReadsEveryKindWithItsValues(IfcSchema schema)
    {
        string setPoint = schema == IfcSchema.Ifc4 ? ",IFCTHERMODYNAMICTEMPERATUREMEASURE(293.)" : "";
        string interpolation = schema == IfcSchema.Ifc4 ? ",.LOG_LINEAR." : "";
        var model = Opened(schema,
            "#9101=IFCPROPERTYENUMERATEDVALUE('Finish','chosen',(IFCLABEL('Gloss')),#9010);\n" +
            "#9102=IFCPROPERTYLISTVALUE('Layers',$,(IFCLENGTHMEASURE(0.1),IFCLENGTHMEASURE(0.05)),#9001);\n" +
            $"#9103=IFCPROPERTYBOUNDEDVALUE('Temp',$,IFCTHERMODYNAMICTEMPERATUREMEASURE(303.),IFCTHERMODYNAMICTEMPERATUREMEASURE(263.),#9003{setPoint});\n" +
            $"#9104=IFCPROPERTYTABLEVALUE('Curve',$,(IFCREAL(1.),IFCREAL(2.)),(IFCPRESSUREMEASURE(1.),IFCPRESSUREMEASURE(2.5)),'p(x)',$,#9004{interpolation});\n" +
            "#9105=IFCPROPERTYSINGLEVALUE('Panes',$,IFCCOUNTMEASURE(3),$);\n" +
            "#9106=IFCCOMPLEXPROPERTY('Glazing','unit','Glazing',(#9105,#9107));\n" +
            "#9107=IFCPROPERTYENUMERATEDVALUE('PaneFinish',$,(IFCLABEL('Matte')),#9010);\n",
            9101, 9102, 9103, 9104, 9106);

        var properties = Properties(model);
        Assert.Equal(["Finish", "Layers", "Temp", "Curve", "Glazing"], properties.Select(p => p.Name));

        var finish = Assert.IsType<IfcPropertyEnumeratedValue>(properties[0]);
        Assert.Equal("chosen", finish.Description);
        Assert.Equal("Gloss", Assert.Single(finish.Values).Value);
        Assert.Equal("Finish", finish.Enumeration?.Name);
        Assert.Equal(["Matte", "Gloss", "Satin"], finish.Enumeration!.Values.Select(v => v.Value));

        var layers = Assert.IsType<IfcPropertyListValue>(properties[1]);
        Assert.Equal(["0.1", "0.05"], layers.Values.Select(v => v.Value));

        var temp = Assert.IsType<IfcPropertyBoundedValue>(properties[2]);
        Assert.Equal("303.", temp.UpperBound?.Value);
        Assert.Equal("263.", temp.LowerBound?.Value);
        Assert.Equal(schema == IfcSchema.Ifc4 ? "293." : null, temp.SetPoint?.Value);

        var curve = Assert.IsType<IfcPropertyTableValue>(properties[3]);
        Assert.Equal(["1.", "2."], curve.DefiningValues.Select(v => v.Value));
        Assert.Equal(["1.", "2.5"], curve.DefinedValues.Select(v => v.Value));
        Assert.Equal("p(x)", curve.Expression);
        Assert.Equal(schema == IfcSchema.Ifc4 ? "LOG_LINEAR" : null, curve.CurveInterpolation);
        Assert.Equal("1.: 1.; 2.: 2.5", curve.ToString());

        var glazing = Assert.IsType<IfcComplexProperty>(properties[4]);
        Assert.Equal("Glazing", glazing.UsageName);
        Assert.Equal("unit", glazing.Description);
        Assert.Equal(["Panes", "PaneFinish"], glazing.Properties.Select(p => p.Name));
        // Both enumerated values refer to one enumeration
        Assert.Same(finish.Enumeration, Assert.IsType<IfcPropertyEnumeratedValue>(glazing.Properties[1]).Enumeration);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_KeepsEveryKindAsRead(IfcSchema schema)
    {
        string setPoint = schema == IfcSchema.Ifc4 ? ",IFCTHERMODYNAMICTEMPERATUREMEASURE(293.)" : "";
        string interpolation = schema == IfcSchema.Ifc4 ? ",.LINEAR." : "";
        var model = Opened(schema,
            "#9101=IFCPROPERTYENUMERATEDVALUE('Finish','chosen',(IFCLABEL('Gloss')),#9010);\n" +
            "#9102=IFCPROPERTYLISTVALUE('Counts',$,(IFCINTEGER(1),IFCINTEGER(2),IFCINTEGER(3)),$);\n" +
            $"#9103=IFCPROPERTYBOUNDEDVALUE('Temp','range',IFCTHERMODYNAMICTEMPERATUREMEASURE(303.),IFCTHERMODYNAMICTEMPERATUREMEASURE(263.),#9003{setPoint});\n" +
            $"#9104=IFCPROPERTYTABLEVALUE('Curve',$,(IFCREAL(1.),IFCREAL(2.)),(IFCPRESSUREMEASURE(1.),IFCPRESSUREMEASURE(2.5)),'p(x)',$,#9004{interpolation});\n" +
            "#9105=IFCPROPERTYSINGLEVALUE('Panes',$,IFCCOUNTMEASURE(3),$);\n" +
            "#9106=IFCCOMPLEXPROPERTY('Glazing',$,'Glazing',(#9105,#9107));\n" +
            "#9107=IFCCOMPLEXPROPERTY('Pane',$,'Pane',(#9108));\n" +
            "#9108=IFCPROPERTYENUMERATEDVALUE('Finish',$,(IFCLABEL('Matte')),#9010);\n",
            9101, 9102, 9103, 9104, 9106);

        // Saved twice: the second round trip writes the same records
        for (int round = 0; round < 2; round++)
        {
            var file = Read(model.ToStepString());
            var enumeration = Assert.Single(file.OfType("IFCPROPERTYENUMERATION"));
            Assert.Equal("'Finish',(IFCLABEL('Matte'),IFCLABEL('Gloss'),IFCLABEL('Satin')),$", enumeration.RawArgs);
            var enumerated = file.OfType("IFCPROPERTYENUMERATEDVALUE").ToList();
            Assert.Equal(2, enumerated.Count);
            Assert.All(enumerated, e => Assert.Equal(enumeration.Id, e.GetRef(3)));
            Assert.Contains(enumerated, e => e.RawArgs == $"'Finish','chosen',(IFCLABEL('Gloss')),#{enumeration.Id}");

            Assert.Equal("'Counts',$,(IFCINTEGER(1),IFCINTEGER(2),IFCINTEGER(3)),$", Assert.Single(file.OfType("IFCPROPERTYLISTVALUE")).RawArgs);

            var temp = Assert.Single(file.OfType("IFCPROPERTYBOUNDEDVALUE"));
            Assert.Equal("'range'", temp.GetRaw(1));
            Assert.Equal("IFCTHERMODYNAMICTEMPERATUREMEASURE(303.)", temp.GetRaw(2));
            Assert.Equal("IFCTHERMODYNAMICTEMPERATUREMEASURE(263.)", temp.GetRaw(3));
            Assert.Equal("IFCSIUNIT(*,.THERMODYNAMICTEMPERATUREUNIT.,$,.KELVIN.)", Describe(file, temp.GetRef(4)));
            if (schema == IfcSchema.Ifc4) Assert.Equal("IFCTHERMODYNAMICTEMPERATUREMEASURE(293.)", temp.GetRaw(5));
            Assert.Equal(schema == IfcSchema.Ifc4 ? 6 : 5, temp.Arguments.Count);

            var curve = Assert.Single(file.OfType("IFCPROPERTYTABLEVALUE"));
            Assert.Equal("(IFCREAL(1.),IFCREAL(2.))", curve.GetRaw(2));
            Assert.Equal("(IFCPRESSUREMEASURE(1.),IFCPRESSUREMEASURE(2.5))", curve.GetRaw(3));
            Assert.Equal("'p(x)'", curve.GetRaw(4));
            Assert.True(curve.IsNullParameter(5));
            Assert.Equal("IFCSIUNIT(*,.PRESSUREUNIT.,.KILO.,.PASCAL.)", Describe(file, curve.GetRef(6)));
            if (schema == IfcSchema.Ifc4) Assert.Equal(".LINEAR.", curve.GetRaw(7));
            Assert.Equal(schema == IfcSchema.Ifc4 ? 8 : 7, curve.Arguments.Count);

            var complexes = file.OfType("IFCCOMPLEXPROPERTY").ToList();
            var glazing = Assert.Single(complexes, c => c.GetString(0) == "Glazing");
            var nested = glazing.GetRefList(3).Select(id => file.Find(id)!).ToList();
            Assert.Equal(["IFCPROPERTYSINGLEVALUE", "IFCCOMPLEXPROPERTY"], nested.Select(n => n.Type));
            Assert.Equal("IFCCOUNTMEASURE(3)", nested[0].GetRaw(2));
            Assert.Equal("IFCPROPERTYENUMERATEDVALUE", file.Find(Assert.Single(nested[1].GetRefList(3)))!.Type);

            var pset = Assert.Single(file.OfType("IFCPROPERTYSET"));
            Assert.Equal(["IFCPROPERTYENUMERATEDVALUE", "IFCPROPERTYLISTVALUE", "IFCPROPERTYBOUNDEDVALUE", "IFCPROPERTYTABLEVALUE", "IFCCOMPLEXPROPERTY"],
                pset.GetRefList(4).Select(id => file.Find(id)!.Type));
            model = Reopened(model);
        }
    }

    // The written unit with every record it refers to, as "TYPE(args)" with references replaced by those records
    private static string Describe(StepFile file, int? id)
    {
        var entity = file.Find(id) ?? throw new Xunit.Sdk.XunitException($"#{id} is missing");
        var arguments = entity.Arguments.Select(argument =>
            argument.StartsWith('#') ? Describe(file, StepEntity.ParseRef(argument)) : argument);
        return $"{entity.Type}({string.Join(",", arguments)})";
    }

    [Fact]
    public void Save_ConvertsLengthsOfAListToTheWrittenProjectUnit()
    {
        // The list's own unit is the metre; the model is written in millimetres, with no unit of its own
        var model = Opened(IfcSchema.Ifc4, "#9101=IFCPROPERTYLISTVALUE('Layers',$,(IFCLENGTHMEASURE(0.1),IFCLENGTHMEASURE(0.05)),#9001);\n", 9101);
        Assert.Equal(IfcLengthUnit.Millimetre, model.LengthUnit);

        var file = Read(model.ToStepString());
        Assert.Equal("'Layers',$,(IFCLENGTHMEASURE(100.),IFCLENGTHMEASURE(50.)),$", Assert.Single(file.OfType("IFCPROPERTYLISTVALUE")).RawArgs);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "3.")]
    [InlineData(IfcSchema.Ifc2x3, "3.0")]
    [InlineData(IfcSchema.Ifc4, "3.")]
    [InlineData(IfcSchema.Ifc4, "+30.E-1")]
    public void Save_KeepsTheUnitOfAnEnumerationWithAnEquivalentSelection(IfcSchema schema, string selection)
    {
        var model = Opened(schema,
            "#9011=IFCPROPERTYENUMERATION('Power',(IFCPOWERMEASURE(1.5),IFCPOWERMEASURE(3.)),#9002);\n" +
            $"#9101=IFCPROPERTYENUMERATEDVALUE('Rated',$,(IFCPOWERMEASURE({selection})),#9011);\n", 9101);

        var file = Read(model.ToStepString());
        var enumeration = Assert.Single(file.OfType("IFCPROPERTYENUMERATION"));
        Assert.Equal("(IFCPOWERMEASURE(1.5),IFCPOWERMEASURE(3.))", enumeration.GetRaw(1));
        Assert.Equal("IFCSIUNIT(*,.POWERUNIT.,.KILO.,.WATT.)", Describe(file, enumeration.GetRef(2)));
        Assert.Equal($"'Rated',$,(IFCPOWERMEASURE(3.)),#{enumeration.Id}", Assert.Single(file.OfType("IFCPROPERTYENUMERATEDVALUE")).RawArgs);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCCONTEXTDEPENDENTMEASURE", true)]
    [InlineData(IfcSchema.Ifc4, "IFCCONTEXTDEPENDENTMEASURE", true)]
    [InlineData(IfcSchema.Ifc2x3, "IFCCOUNTMEASURE", true)]
    [InlineData(IfcSchema.Ifc4, "IFCCOUNTMEASURE", true)]
    [InlineData(IfcSchema.Ifc2x3, "IFCREAL", false)]
    [InlineData(IfcSchema.Ifc4, "IFCREAL", false)]
    [InlineData(IfcSchema.Ifc2x3, "IFCINTEGER", false)]
    [InlineData(IfcSchema.Ifc4, "IFCINTEGER", false)]
    [InlineData(IfcSchema.Ifc2x3, "IFCNUMERICMEASURE", false)]
    [InlineData(IfcSchema.Ifc4, "IFCNUMERICMEASURE", false)]
    public void Save_KeepsGenericNumericListAndEnumerationUnits(IfcSchema schema, string type, bool contextUnit)
    {
        const string carton = "#9005=IFCDIMENSIONALEXPONENTS(0,0,0,0,0,0,0);\n" +
            "#9006=IFCCONTEXTDEPENDENTUNIT(#9005,.USERDEFINED.,'carton');\n";
        int unitId = contextUnit ? 9006 : 9002;
        string expectedUnit = contextUnit
            ? "IFCCONTEXTDEPENDENTUNIT(IFCDIMENSIONALEXPONENTS(0,0,0,0,0,0,0),.USERDEFINED.,'carton')"
            : "IFCSIUNIT(*,.POWERUNIT.,.KILO.,.WATT.)";
        string three = type == "IFCINTEGER" ? "3" : "3.";
        string four = type == "IFCINTEGER" ? "4" : "4.";
        string selection = type == "IFCINTEGER" ? "+03" : "3.0";
        string options = $"({type}({three}),{type}({four}))";
        var model = Opened(schema, carton +
            $"#9011=IFCPROPERTYENUMERATION('Options',{options},#{unitId});\n" +
            $"#9101=IFCPROPERTYENUMERATEDVALUE('Chosen',$,({type}({selection})),#9011);\n" +
            $"#9102=IFCPROPERTYLISTVALUE('Values',$,{options},#{unitId});\n" +
            $"#9103=IFCPROPERTYLISTVALUE('BadLiteral',$,({type}(3.,4.)),#{unitId});\n" +
            $"#9104=IFCPROPERTYLISTVALUE('BadUnit',$,({type}({three})),#9999);\n", 9101, 9102, 9103, 9104);

        for (int round = 0; round < 2; round++)
        {
            var file = Read(model.ToStepString());
            var lists = file.OfType("IFCPROPERTYLISTVALUE").ToDictionary(e => e.GetString(0)!);
            Assert.Equal(options, lists["Values"].GetRaw(2));
            Assert.Equal(expectedUnit, Describe(file, lists["Values"].GetRef(3)));
            foreach (string name in new[] { "BadLiteral", "BadUnit" })
            {
                Assert.StartsWith("(IFCTEXT(", lists[name].GetRaw(2), StringComparison.Ordinal);
                Assert.True(lists[name].IsNullParameter(3));
            }
            var choice = Assert.Single(file.OfType("IFCPROPERTYENUMERATEDVALUE"));
            var enumeration = Assert.Single(file.OfType("IFCPROPERTYENUMERATION"));
            Assert.Equal(enumeration.Id, choice.GetRef(3));
            Assert.Equal($"({type}({three}))", choice.GetRaw(2));
            Assert.Equal(options, enumeration.GetRaw(1));
            Assert.Equal(expectedUnit, Describe(file, enumeration.GetRef(2)));
            model = Reopened(model);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, IfcSchema.Ifc4, true)]
    [InlineData(IfcSchema.Ifc4, IfcSchema.Ifc2x3, true)]
    public void MigrateSchema_KeepsPowerEnumerationAndItsUnit(IfcSchema source, IfcSchema target, bool conversion)
    {
        const string siUnit = "IFCSIUNIT(*,.POWERUNIT.,.KILO.,.WATT.)";
        const string dimensions = "IFCDIMENSIONALEXPONENTS(2,1,-3,0,0,0,0)";
        string records = conversion
            ? $"#9005={dimensions};\n#9006=IFCMEASUREWITHUNIT(IFCPOWERMEASURE(0.5),#9002);\n" +
                "#9007=IFCCONVERSIONBASEDUNIT(#9005,.POWERUNIT.,'half kilowatt',#9006);\n"
            : string.Empty;
        var model = Opened(source, records +
            $"#9011=IFCPROPERTYENUMERATION('Power',(IFCPOWERMEASURE(3.),IFCPOWERMEASURE(4.)),#{(conversion ? 9007 : 9002)});\n" +
            "#9101=IFCPROPERTYENUMERATEDVALUE('Rated',$,(IFCPOWERMEASURE(3.)),#9011);\n" +
            "#9102=IFCPROPERTYENUMERATEDVALUE('Finish',$,(IFCLABEL('Matte')),#9010);\n", 9101, 9102);

        IfcPatch.MigrateSchema(model, target);
        for (int round = 0; round < 2; round++)
        {
            var file = Read(model.ToStepString());
            var choices = file.OfType("IFCPROPERTYENUMERATEDVALUE").ToDictionary(e => e.GetString(0)!);
            var power = file.Find(choices["Rated"].GetRef(3));
            Assert.NotNull(power);
            Assert.Equal("(IFCPOWERMEASURE(3.))", choices["Rated"].GetRaw(2));
            Assert.Equal("(IFCPOWERMEASURE(3.),IFCPOWERMEASURE(4.))", power.GetRaw(1));
            Assert.Equal(conversion
                ? $"IFCCONVERSIONBASEDUNIT({dimensions},.POWERUNIT.,'half kilowatt',IFCMEASUREWITHUNIT(IFCPOWERMEASURE(0.5),{siUnit}))"
                : siUnit, Describe(file, power.GetRef(2)));
            Assert.Equal("IFCPROPERTYENUMERATION('Finish',(IFCLABEL('Matte'),IFCLABEL('Gloss'),IFCLABEL('Satin')),$)",
                Describe(file, choices["Finish"].GetRef(3)));
            model = Reopened(model);
            Assert.Equal(target, model.Schema);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, IfcSchema.Ifc4, ".USD.", "'USD'")]
    [InlineData(IfcSchema.Ifc4, IfcSchema.Ifc2x3, "'USD'", ".USD.")]
    public void MigrateSchema_KeepsMonetaryListAndEnumerationUnits(IfcSchema source, IfcSchema target, string from, string to)
    {
        const string options = "(IFCMONETARYMEASURE(3.),IFCMONETARYMEASURE(4.))";
        const string selection = "(IFCMONETARYMEASURE(3.))";
        var model = Opened(source, $"#9007=IFCMONETARYUNIT({from});\n" +
            $"#9011=IFCPROPERTYENUMERATION('Currencies',{options},#9007);\n" +
            $"#9101=IFCPROPERTYENUMERATEDVALUE('Chosen',$,{selection},#9011);\n" +
            $"#9102=IFCPROPERTYLISTVALUE('Prices',$,{options},#9007);\n", 9101, 9102);

        IfcPatch.MigrateSchema(model, target);
        for (int round = 0; round < 2; round++)
        {
            var file = Read(model.ToStepString());
            var chosen = Assert.Single(file.OfType("IFCPROPERTYENUMERATEDVALUE"));
            var enumeration = Assert.Single(file.OfType("IFCPROPERTYENUMERATION"));
            Assert.Equal(enumeration.Id, chosen.GetRef(3));
            Assert.Equal(selection, chosen.GetRaw(2));
            Assert.Equal(options, enumeration.GetRaw(1));
            Assert.Equal($"IFCMONETARYUNIT({to})", Describe(file, enumeration.GetRef(2)));
            var list = Assert.Single(file.OfType("IFCPROPERTYLISTVALUE"));
            Assert.Equal(options, list.GetRaw(2));
            Assert.Equal(enumeration.GetRef(2), list.GetRef(3));
            Assert.Empty(model.SaveWarnings);
            model = Reopened(model);
            Assert.Equal(target, model.Schema);
        }
    }

    [Theory]
    [InlineData("IFCMONETARYMEASURE", "XTS")]
    [InlineData("IFCREAL", "XTS")]
    [InlineData("IFCREAL", "USD")]
    public void MigrateSchema_WarnsWhenAnEnumerationCannotKeepItsCurrency(string type, string currency)
    {
        string options = $"({type}(3.),{type}(4.))";
        string selection = $"({type}(3.))";
        var model = Opened(IfcSchema.Ifc4, $"#9007=IFCMONETARYUNIT('{currency}');\n" +
            $"#9011=IFCPROPERTYENUMERATION('Prices',{options},#9007);\n" +
            $"#9101=IFCPROPERTYENUMERATEDVALUE('Chosen',$,{selection},#9011);\n", 9101);
        CheckCurrency($"'{currency}'");
        IfcPatch.MigrateSchema(model, IfcSchema.Ifc2x3);

        if (currency == "XTS")
            CheckEnumerationTextFallback(model, "(IFCTEXT('3.'),IFCTEXT('4.'))", "(IFCTEXT('3.'))",
                $"Property enumeration 'Prices': wrote its values as IFCTEXT instead of {type}, without their unit.");
        else
        {
            CheckCurrency(".USD.");
            model = Reopened(model);
            CheckCurrency(".USD.");
        }

        void CheckCurrency(string writtenCurrency)
        {
            var file = Read(model.ToStepString());
            var chosen = Assert.Single(file.OfType("IFCPROPERTYENUMERATEDVALUE"));
            var enumeration = Assert.Single(file.OfType("IFCPROPERTYENUMERATION"));
            Assert.Equal(enumeration.Id, chosen.GetRef(3));
            Assert.Equal(selection, chosen.GetRaw(2));
            Assert.Equal(options, enumeration.GetRaw(1));
            Assert.Equal($"IFCMONETARYUNIT({writtenCurrency})", Describe(file, enumeration.GetRef(2)));
            Assert.Empty(model.SaveWarnings);
        }
    }

    [Fact]
    public void MigrateSchema_WritesEnumerationAsTextWhenItsUnitCannotBeWritten()
    {
        var model = Opened(IfcSchema.Ifc4,
            "#9005=IFCDIMENSIONALEXPONENTS(0,0,0,0,1,0,0);\n" +
            "#9006=IFCMEASUREWITHUNIT(IFCTHERMODYNAMICTEMPERATUREMEASURE(1.),#9003);\n" +
            "#9007=IFCCONVERSIONBASEDUNITWITHOFFSET(#9005,.THERMODYNAMICTEMPERATUREUNIT.,'Custom temperature',#9006,12.);\n" +
            "#9011=IFCPROPERTYENUMERATION('Temperature',(IFCTHERMODYNAMICTEMPERATUREMEASURE(3.)),#9007);\n" +
            "#9101=IFCPROPERTYENUMERATEDVALUE('Chosen',$,(IFCTHERMODYNAMICTEMPERATUREMEASURE(3.)),#9011);\n", 9101);
        var before = Read(model.ToStepString());
        Assert.Equal("IFCCONVERSIONBASEDUNITWITHOFFSET",
            before.Find(Assert.Single(before.OfType("IFCPROPERTYENUMERATION")).GetRef(2))?.Type);

        IfcPatch.MigrateSchema(model, IfcSchema.Ifc2x3);
        CheckEnumerationTextFallback(model, "(IFCTEXT('3.'))", "(IFCTEXT('3.'))",
            "Property enumeration 'Temperature': wrote its values as IFCTEXT instead of IFCTHERMODYNAMICTEMPERATUREMEASURE, without their unit.");
    }

    [Fact]
    public void Save_DoesNotMatchEqualDisplayTextOfDifferentValueTypes()
    {
        var model = Opened(IfcSchema.Ifc4,
            "#9011=IFCPROPERTYENUMERATION('Power',(IFCPOWERMEASURE(3.)),#9002);\n" +
            "#9101=IFCPROPERTYENUMERATEDVALUE('Rated',$,(IFCTEXT('3.')),#9011);\n", 9101);

        var file = Read(model.ToStepString());
        Assert.Empty(file.OfType("IFCPROPERTYENUMERATION"));
        Assert.Equal("'Rated',$,(IFCTEXT('3.')),$", Assert.Single(file.OfType("IFCPROPERTYENUMERATEDVALUE")).RawArgs);
    }

    [Fact]
    public void Save_DropsTheReferenceWhenAValueIsNotInTheEnumeration()
    {
        var model = Opened(IfcSchema.Ifc4, "#9101=IFCPROPERTYENUMERATEDVALUE('Finish',$,(IFCLABEL('Gloss')),#9010);\n", 9101);
        var finish = Assert.IsType<IfcPropertyEnumeratedValue>(Assert.Single(Properties(model)));

        // Another member keeps the reference and takes the member's type
        finish.Values[0] = IfcValue.FromText("Satin");
        var file = Read(model.ToStepString());
        int enumerationId = Assert.Single(file.OfType("IFCPROPERTYENUMERATION")).Id;
        Assert.Equal($"'Finish',$,(IFCLABEL('Satin')),#{enumerationId}", Assert.Single(file.OfType("IFCPROPERTYENUMERATEDVALUE")).RawArgs);

        // A value that is not a member drops it, and the enumeration is no longer written
        finish.Values.Add(IfcValue.FromText("Chrome"));
        file = Read(model.ToStepString());
        Assert.Empty(file.OfType("IFCPROPERTYENUMERATION"));
        Assert.Equal("'Finish',$,(IFCTEXT('Satin'),IFCTEXT('Chrome')),$", Assert.Single(file.OfType("IFCPROPERTYENUMERATEDVALUE")).RawArgs);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_WritesValuesOfOneListWithOneType(IfcSchema schema)
    {
        var model = Opened(schema, "#9101=IFCPROPERTYLISTVALUE('Counts',$,(IFCINTEGER(1),IFCINTEGER(2)),$);\n", 9101);
        var counts = Assert.IsType<IfcPropertyListValue>(Assert.Single(Properties(model)));

        Assert.All(counts.Values, v => Assert.Equal("IfcInteger", v.Type));
        counts.Values[1].Value = "5";
        Assert.Equal("(IFCINTEGER(1),IFCINTEGER(5))", Raw(Read(model.ToStepString()), "IFCPROPERTYLISTVALUE", 2));
        counts.Values[1].Value = "1,2";
        Assert.Equal("(IFCTEXT('1'),IFCTEXT('1,2'))", Raw(Read(model.ToStepString()), "IFCPROPERTYLISTVALUE", 2));
        counts.Values[1].Value = "5";

        // Values whose Types differ are all written as text
        counts.Values.Add(IfcValue.FromReal(2.5));
        Assert.Equal("(IFCTEXT('1'),IFCTEXT('5'),IFCTEXT('2.5'))", Raw(Read(model.ToStepString()), "IFCPROPERTYLISTVALUE", 2));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_KeepsAValidatedExplicitUnitOfANumericTable(IfcSchema schema)
    {
        string interpolation = schema == IfcSchema.Ifc4 ? ",.LINEAR." : "";
        var model = Opened(schema,
            "#9005=IFCDIMENSIONALEXPONENTS(0,0,0,0,0,0,0);\n" +
            "#9006=IFCCONTEXTDEPENDENTUNIT(#9005,.USERDEFINED.,'dB');\n" +
            "#9007=IFCCONTEXTDEPENDENTUNIT(#9005,.LENGTHUNIT.,'bad');\n" +
            "#9008=IFCSIUNIT(*,.FREQUENCYUNIT.,$,.HERTZ.);\n" +
            "#9101=IFCPROPERTYTABLEVALUE('Sound',$,(IFCFREQUENCYMEASURE(100.),IFCFREQUENCYMEASURE(200.))," +
            $"(IFCNUMERICMEASURE(20.),IFCNUMERICMEASURE(42.)),$,#9008,#9006{interpolation});\n" +
            "#9102=IFCPROPERTYLISTVALUE('Invalid',$,(IFCNUMERICMEASURE(20.)),#9007);\n", 9101, 9102);
        for (int round = 0; round < 2; round++)
        {
            var values = Assert.IsType<IfcPropertyTableValue>(Properties(model)[0]).DefinedValues;
            Assert.All(values, v => Assert.Equal("IfcNumericMeasure", v.Type));
            if (round == 1) values[1].Value = "44.0";
            var file = Read(model.ToStepString());
            var table = Assert.Single(file.OfType("IFCPROPERTYTABLEVALUE"));
            Assert.Equal("(IFCFREQUENCYMEASURE(100.),IFCFREQUENCYMEASURE(200.))", table.GetRaw(2));
            Assert.Equal($"(IFCNUMERICMEASURE(20.),IFCNUMERICMEASURE({(round == 0 ? "42." : "44.0")}))", table.GetRaw(3));
            Assert.Equal("IFCCONTEXTDEPENDENTUNIT(IFCDIMENSIONALEXPONENTS(0,0,0,0,0,0,0),.USERDEFINED.,'dB')", Describe(file, table.GetRef(6)));
            Assert.Equal("'Invalid',$,(IFCTEXT('20.')),$", Assert.Single(file.OfType("IFCPROPERTYLISTVALUE")).RawArgs);
            model = Reopened(model);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void OpenAndSave_UseTokensForDecoratedPropertyFields(IfcSchema schema)
    {
        string setPoint = schema == IfcSchema.Ifc4 ? @",$\F\" : "";
        string interpolation = schema == IfcSchema.Ifc4 ? @",.LINEAR.\N\" : "";
        var model = Opened(schema,
            """
            #9011=IFCPROPERTYENUMERATION('Choice'\N\,\F\(IFCLABEL('A')\N\),$\F\);
            #9101=IFCCOMPLEXPROPERTY('Group'\N\,$\F\,'use'\N\,\F\(#9102\N\,#9103\F\,#9104\N\)\F\);
            #9102=IFCPROPERTYENUMERATEDVALUE('Choice',$,(IFCLABEL('A')),#9011\N\);
            """ + "\n" +
            $"#9103=IFCPROPERTYBOUNDEDVALUE('Range',$,IFCREAL(3.)\\N\\,$\\N\\,$\\F\\{setPoint});\n" +
            $"#9104=IFCPROPERTYTABLEVALUE('Curve',$,(IFCREAL(1.)),(IFCREAL(2.)),'p(x)'\\N\\,$,${interpolation});\n", 9101);

        var group = Assert.IsType<IfcComplexProperty>(Assert.Single(Properties(model)));
        Assert.Equal("use", group.UsageName);
        Assert.Equal("Choice", Assert.IsType<IfcPropertyEnumeratedValue>(group.Properties[0]).Enumeration?.Name);
        var range = Assert.IsType<IfcPropertyBoundedValue>(group.Properties[1]);
        Assert.Null(range.LowerBound);
        Assert.Null(range.SetPoint);
        Assert.Equal("p(x)", Assert.IsType<IfcPropertyTableValue>(group.Properties[2]).Expression);
        var file = Read(model.ToStepString());
        Assert.Equal("IFCREAL(3.)", Raw(file, "IFCPROPERTYBOUNDEDVALUE", 2));
        Assert.Equal("$", Raw(file, "IFCPROPERTYBOUNDEDVALUE", 3));
        Assert.Equal(3, Assert.Single(file.OfType("IFCCOMPLEXPROPERTY")).GetRefList(3).Count);
    }

    [Fact]
    public void Save_WritesAValueThatLostItsUnitAsTextWithTheOthers()
    {
        // The list and an added value without a unit cannot share the kilopascal, so the list is written as text
        var model = Opened(IfcSchema.Ifc4, "#9101=IFCPROPERTYLISTVALUE('Pressures',$,(IFCPRESSUREMEASURE(1.),IFCPRESSUREMEASURE(2.)),#9004);\n", 9101);
        var list = Assert.IsType<IfcPropertyListValue>(Assert.Single(Properties(model)));
        Assert.Equal("IFCSIUNIT(*,.PRESSUREUNIT.,.KILO.,.PASCAL.)", Describe(Read(model.ToStepString()), Assert.Single(Read(model.ToStepString()).OfType("IFCPROPERTYLISTVALUE")).GetRef(3)));

        list.Values.Add(IfcValue.FromText("3"));
        var saved = Assert.Single(Read(model.ToStepString()).OfType("IFCPROPERTYLISTVALUE"));
        Assert.Equal("'Pressures',$,(IFCTEXT('1.'),IFCTEXT('2.'),IFCTEXT('3')),$", saved.RawArgs);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_WritesNewPropertiesOfEveryKind(IfcSchema schema)
    {
        var model = IfcModel.Create("New", schema);
        var pset = NewSet(model);
        var enumeration = new IfcPropertyEnumeration { Name = "Grade", Values = { IfcValue.FromText("A"), IfcValue.FromText("B") } };
        var grade = new IfcPropertyEnumeratedValue { Name = "Grade", Enumeration = enumeration, Values = { IfcValue.FromText("B") } };
        var sizes = new IfcPropertyListValue { Name = "Sizes", Values = { IfcValue.FromInt(1), IfcValue.FromInt(2) } };
        var range = new IfcPropertyBoundedValue { Name = "Range", Description = "limits", LowerBound = IfcValue.FromReal(1), UpperBound = IfcValue.FromReal(4), SetPoint = IfcValue.FromReal(2) };
        var table = new IfcPropertyTableValue
        {
            Name = "Table",
            DefiningValues = { IfcValue.FromInt(1), IfcValue.FromInt(2) },
            DefinedValues = { IfcValue.FromText("one"), IfcValue.FromText("two") },
            CurveInterpolation = "linear",
        };
        var complex = new IfcComplexProperty { Name = "Group", UsageName = "Usage", Properties = { IfcPropertySingleValue.FromBool("Flag", true), grade } };
        pset.Properties.AddRange([sizes, range, table, complex]);

        var file = Read(model.ToStepString());
        int enumerationId = Assert.Single(file.OfType("IFCPROPERTYENUMERATION")).Id;
        Assert.Equal("'Grade',(IFCTEXT('A'),IFCTEXT('B')),$", file.Find(enumerationId)!.RawArgs);
        Assert.Equal($"'Grade',$,(IFCTEXT('B')),#{enumerationId}", Assert.Single(file.OfType("IFCPROPERTYENUMERATEDVALUE")).RawArgs);
        Assert.Equal("'Sizes',$,(IFCINTEGER(1),IFCINTEGER(2)),$", Assert.Single(file.OfType("IFCPROPERTYLISTVALUE")).RawArgs);
        Assert.Equal(schema == IfcSchema.Ifc4 ? "'Range','limits',IFCREAL(4.),IFCREAL(1.),$,IFCREAL(2.)" : "'Range','limits',IFCREAL(4.),IFCREAL(1.),$",
            Assert.Single(file.OfType("IFCPROPERTYBOUNDEDVALUE")).RawArgs);
        Assert.Equal("'Table',$,(IFCINTEGER(1),IFCINTEGER(2)),(IFCTEXT('one'),IFCTEXT('two')),$,$,$" + (schema == IfcSchema.Ifc4 ? ",.LINEAR." : ""),
            Assert.Single(file.OfType("IFCPROPERTYTABLEVALUE")).RawArgs);
        var group = Assert.Single(file.OfType("IFCCOMPLEXPROPERTY"));
        Assert.Equal("'Usage'", group.GetRaw(2));
        Assert.Equal(["IFCPROPERTYSINGLEVALUE", "IFCPROPERTYENUMERATEDVALUE"], group.GetRefList(3).Select(id => file.Find(id)!.Type));

        // Read back as written
        var reopened = Reopened(model);
        var properties = reopened.AllElements.Single(e => e.Name == "New").PropertySets.Single().Properties;
        Assert.Equal(["Sizes", "Range", "Table", "Group"], properties.Select(p => p.Name));
        var readRange = Assert.IsType<IfcPropertyBoundedValue>(properties[1]);
        Assert.Equal(("1.", "4.", schema == IfcSchema.Ifc4 ? "2." : null), (readRange.LowerBound?.Value, readRange.UpperBound?.Value, readRange.SetPoint?.Value));
        Assert.Equal("Grade", Assert.IsType<IfcPropertyEnumeratedValue>(Assert.IsType<IfcComplexProperty>(properties[3]).Properties[1]).Enumeration?.Name);
    }

    [Fact]
    public void Save_LeavesOutWhatIfc2x3CannotHold()
    {
        var model = IfcModel.Create("Empty", IfcSchema.Ifc2x3);
        var pset = NewSet(model);
        pset.Properties.AddRange([
            new IfcPropertyListValue { Name = "NoValues" },
            new IfcPropertyEnumeratedValue { Name = "NoChoice" },
            new IfcPropertyBoundedValue { Name = "OnlySetPoint", SetPoint = IfcValue.FromReal(2) },
            new IfcPropertyTableValue { Name = "NoRows" },
            new IfcComplexProperty { Name = "NoMembers", UsageName = "Empty" },
        ]);

        // No property is left, so neither is the set
        var file = Read(model.ToStepString());
        Assert.Empty(file.OfType("IFCPROPERTYSET"));
        Assert.Empty(file.OfType("IFCPROPERTYLISTVALUE"));
        Assert.Empty(file.OfType("IFCPROPERTYBOUNDEDVALUE"));

        // IFC4 holds all of them but the empty complex property
        model.Schema = IfcSchema.Ifc4;
        file = Read(model.ToStepString());
        Assert.Equal("'NoValues',$,$,$", Assert.Single(file.OfType("IFCPROPERTYLISTVALUE")).RawArgs);
        Assert.Equal("'NoChoice',$,$,$", Assert.Single(file.OfType("IFCPROPERTYENUMERATEDVALUE")).RawArgs);
        Assert.Equal("'OnlySetPoint',$,$,$,$,IFCREAL(2.)", Assert.Single(file.OfType("IFCPROPERTYBOUNDEDVALUE")).RawArgs);
        Assert.Equal("'NoRows',$,$,$,$,$,$,$", Assert.Single(file.OfType("IFCPROPERTYTABLEVALUE")).RawArgs);
        Assert.Empty(file.OfType("IFCCOMPLEXPROPERTY"));
        Assert.Equal(4, Assert.Single(file.OfType("IFCPROPERTYSET")).GetRefList(4).Count);
    }

    [Fact]
    public void Save_WritesTablePairsWithUniqueDefiningValues()
    {
        var model = IfcModel.Create("Table", IfcSchema.Ifc4);
        NewSet(model).Properties.Add(new IfcPropertyTableValue
        {
            Name = "Pairs",
            // The third defining value has no defined value; the second repeats the first
            DefiningValues = { new IfcValue("IfcReal", "1.0"), new IfcValue("IfcReal", "1.00"), IfcValue.FromReal(3) },
            DefinedValues = { IfcValue.FromText("a"), IfcValue.FromText("b") },
        });

        var table = Assert.Single(Read(model.ToStepString()).OfType("IFCPROPERTYTABLEVALUE"));
        Assert.Equal("(IFCREAL(1.0))", table.GetRaw(2));
        Assert.Equal("(IFCTEXT('a'))", table.GetRaw(3));
    }

    [Fact]
    public void Save_WritesEnumerationMembersOnceByExactDecimalValue()
    {
        var model = IfcModel.Create("Values");
        var enumeration = new IfcPropertyEnumeration
        {
            Name = "Numbers",
            Values = { new("IfcReal", "1.0"), new("IfcReal", "1.00"), new("IfcReal", "1.00000000000000001") },
        };
        NewSet(model).Properties.Add(new IfcPropertyEnumeratedValue
        {
            Name = "Number", Enumeration = enumeration, Values = { new("IfcReal", "1.00"), new("IfcReal", "1.00000000000000001") },
        });
        var file = Read(model.ToStepString());
        Assert.Equal("(IFCREAL(1.0),IFCREAL(1.00000000000000001))", Raw(file, "IFCPROPERTYENUMERATION", 1));
        Assert.Equal("(IFCREAL(1.0),IFCREAL(1.00000000000000001))", Raw(file, "IFCPROPERTYENUMERATEDVALUE", 2));
    }

    [Fact]
    public void Save_WritesEnumerationsWithUniqueNames()
    {
        var model = IfcModel.Create("Names", IfcSchema.Ifc4);
        var pset = NewSet(model);
        var first = new IfcPropertyEnumeration { Name = "Finish", Values = { IfcValue.FromText("A") } };
        var same = new IfcPropertyEnumeration { Name = "Finish", Values = { IfcValue.FromText("A") } };
        var other = new IfcPropertyEnumeration { Name = "Finish", Values = { IfcValue.FromText("B") } };
        pset.Properties.AddRange([
            new IfcPropertyEnumeratedValue { Name = "One", Enumeration = first, Values = { IfcValue.FromText("A") } },
            new IfcPropertyEnumeratedValue { Name = "Two", Enumeration = same, Values = { IfcValue.FromText("A") } },
            new IfcPropertyEnumeratedValue { Name = "Three", Enumeration = other, Values = { IfcValue.FromText("B") } },
        ]);

        // An enumeration with the same values is written once; one with other values takes another name
        var file = Read(model.ToStepString());
        var enumerations = file.OfType("IFCPROPERTYENUMERATION").ToList();
        Assert.Equal(["Finish", "Finish (2)"], enumerations.Select(e => e.GetString(0)));
        var references = file.OfType("IFCPROPERTYENUMERATEDVALUE").Select(e => e.GetRef(3)).ToList();
        Assert.Equal([enumerations[0].Id, enumerations[0].Id, enumerations[1].Id], references);
    }

    [Fact]
    public void MigrateSchema_ShortensOversizedEnumerationNamesBeforeCheckingUniqueness()
    {
        string prefix = new('n', 254);
        string boundary = prefix + "\U0001D5A0";
        string longer = boundary + "x";
        string numbered = prefix[..251] + " (2)";
        var model = Opened(IfcSchema.Ifc2x3,
            $"#9011=IFCPROPERTYENUMERATION({StepWriter.Str(boundary)},(IFCINTEGER(1)),$);\n" +
            $"#9012=IFCPROPERTYENUMERATION({StepWriter.Str(longer)},(IFCINTEGER(2)),$);\n" +
            $"#9101=IFCPROPERTYENUMERATEDVALUE('First',$,(IFCINTEGER(1)),#9011);\n" +
            $"#9102=IFCPROPERTYENUMERATEDVALUE('Second',$,(IFCINTEGER(2)),#9012);\n", 9101, 9102);

        Assert.Equal([boundary, longer], Read(model.ToStepString()).OfType("IFCPROPERTYENUMERATION").Select(e => e.GetString(0)));
        IfcPatch.MigrateSchema(model, IfcSchema.Ifc4);
        for (int i = 0; i < 2; i++)
        {
            var file = Read(model.ToStepString());
            var selections = file.OfType("IFCPROPERTYENUMERATEDVALUE").ToList();
            Assert.Equal([boundary, numbered], selections.Select(e => file.Find(e.GetRef(3))!.GetString(0)));
            if (i == 0)
            {
                string warning = Assert.Single(model.SaveWarnings);
                Assert.Contains(longer, warning, StringComparison.Ordinal);
                Assert.Contains(numbered, warning, StringComparison.Ordinal);
            }
            else Assert.Empty(model.SaveWarnings);
            model = Reopened(model);
        }
    }

    [Fact]
    public void MigrateSchema_ShortensAnUnusedOversizedEnumerationName()
    {
        string shortened = new string('n', 254) + "\U0001D5A0";
        var model = Opened(IfcSchema.Ifc2x3,
            $"#9011=IFCPROPERTYENUMERATION({StepWriter.Str(shortened + "x")},(IFCINTEGER(1)),$);\n" +
            "#9101=IFCPROPERTYENUMERATEDVALUE('Chosen',$,(IFCINTEGER(1)),#9011);\n", 9101);
        IfcPatch.MigrateSchema(model, IfcSchema.Ifc4);
        var file = Read(model.ToStepString());
        var chosen = Assert.Single(file.OfType("IFCPROPERTYENUMERATEDVALUE"));
        Assert.Equal(shortened, file.Find(chosen.GetRef(3))!.GetString(0));
        Assert.Contains(shortened + "x", Assert.Single(model.SaveWarnings), StringComparison.Ordinal);
    }

    // One character of the second name takes two UTF-16 units
    [Theory]
    [InlineData("n")]
    [InlineData("\U0001D5A0")]
    public void Save_KeepsNumberedEnumerationNamesWithinALabel(string character)
    {
        string Repeated(int count) => string.Concat(Enumerable.Repeat(character, count));
        string name = Repeated(255);
        // Already holds the name that the second enumeration would get
        string taken = Repeated(251) + " (2)";
        var model = IfcModel.Create("Names", IfcSchema.Ifc4);
        var pset = NewSet(model);
        foreach (var (enumerationName, value) in new[] { (taken, "A"), (name, "B"), (name, "C"), (name, "D") })
            pset.Properties.Add(new IfcPropertyEnumeratedValue
            {
                Name = value,
                Enumeration = new IfcPropertyEnumeration { Name = enumerationName, Values = { IfcValue.FromText(value) } },
                Values = { IfcValue.FromText(value) },
            });

        for (int i = 0; i < 2; i++)
        {
            var file = Read(model.ToStepString());
            var names = file.OfType("IFCPROPERTYENUMERATION").Select(e => e.GetString(0)).ToList();
            Assert.Equal([taken, name, Repeated(251) + " (3)", Repeated(251) + " (4)"], names);
            model = Reopened(model);
        }
    }

    [Fact]
    public void Save_ReusesOccupiedNumberedNamesWithTheSameDefinition()
    {
        string stem = new('n', 251);
        string first = stem + "0001";
        string second = stem + "0002";
        string occupied = stem + " (2)";
        var model = IfcModel.Create("Names", IfcSchema.Ifc4);
        var pset = NewSet(model);
        foreach (var (name, value) in new[] { (occupied, 1), (first, 2), (second, 3), (first, 4), (second, 1), (second, 4) })
            AddEnumeration(pset, name, value);

        var file = Read(model.ToStepString());
        Assert.Equal([occupied, first, second, stem + " (3)"], file.OfType("IFCPROPERTYENUMERATION").Select(e => e.GetString(0)));
        Assert.Equal([occupied, first, second, stem + " (3)", occupied, stem + " (3)"],
            file.OfType("IFCPROPERTYENUMERATEDVALUE").Select(e => file.Find(e.GetRef(3))!.GetString(0)));
    }

    [Fact]
    public void Save_ReusesSuffixSearchAcrossDistinctLongNames()
    {
        const int count = 500;
        string stem = new('n', 251);
        long AllocatedBySaving(bool sharedStem)
        {
            IfcModel Input(int start)
            {
                var model = IfcModel.Create("Names", IfcSchema.Ifc4);
                var pset = NewSet(model);
                for (int i = 0; i < count; i++)
                {
                    string digits = FormattableString.Invariant($"{i:D4}");
                    AddEnumeration(pset, sharedStem ? stem + digits : digits + stem, start + i);
                }
                return Reopened(model);
            }

            var merged = IfcPatch.Merge([Input(0), Input(count)]);
            merged.ToStepString();
            long before = GC.GetAllocatedBytesForCurrentThread();
            string step = merged.ToStepString();
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;

            var file = Read(step);
            var names = file.OfType("IFCPROPERTYENUMERATION").Select(e => e.GetString(0)).ToHashSet();
            Assert.Equal(2 * count, names.Count);
            if (sharedStem)
            {
                Assert.Contains(stem + " (9)", names);
                Assert.Contains(stem[..250] + " (10)", names);
                Assert.Contains(stem[..249] + " (501)", names);
            }
            var selections = file.OfType("IFCPROPERTYENUMERATEDVALUE").ToList();
            Assert.Equal(2 * count, selections.Count);
            foreach (var selection in selections)
            {
                string value = selection.GetString(0)!;
                string expected = $"(IFCINTEGER({value}))";
                Assert.Equal(expected, selection.GetRaw(2));
                Assert.Equal(expected, file.Find(selection.GetRef(3))!.GetRaw(1));
            }
            return bytes;
        }

        long distinct = AllocatedBySaving(false);
        long shared = AllocatedBySaving(true);
        Assert.True(shared <= distinct + 8 * 1024 * 1024,
            $"Saving allocated {shared:N0} bytes with overlapping stems and {distinct:N0} with distinct stems.");
    }

    private static void AddEnumeration(IfcPropertySet pset, string name, int value)
    {
        pset.Properties.Add(new IfcPropertyEnumeratedValue
        {
            Name = FormattableString.Invariant($"{value}"),
            Enumeration = new IfcPropertyEnumeration { Name = name, Values = { IfcValue.FromInt(value) } },
            Values = { IfcValue.FromInt(value) },
        });
    }

    [Fact]
    public void Save_PreparesASharedEnumerationOnce()
    {
        static long AllocatedBySaving(int options)
        {
            var model = IfcModel.Create("Options", IfcSchema.Ifc4);
            var pset = NewSet(model);
            var enumeration = new IfcPropertyEnumeration { Name = "Options" };
            enumeration.Values.AddRange(Enumerable.Range(0, options).Select(IfcValue.FromInt));
            for (int i = 0; i < 1_000; i++)
                pset.Properties.Add(new IfcPropertyEnumeratedValue
                {
                    Name = FormattableString.Invariant($"Choice {i}"), Enumeration = enumeration, Values = { IfcValue.FromInt(0) },
                });
            model.ToStepString();

            long before = GC.GetAllocatedBytesForCurrentThread();
            string step = model.ToStepString();
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Single(Read(step).OfType("IFCPROPERTYENUMERATION"));
            return bytes;
        }

        long one = AllocatedBySaving(1);
        long many = AllocatedBySaving(1_000);
        Assert.True(many <= one + 4 * 1024 * 1024, $"Saving allocated {one:N0} bytes with one option and {many:N0} with a thousand.");
    }

    [Fact]
    public void Save_WarnsOnceForEachEnumerationWhoseMeasuresAreWrittenAsText()
    {
        var model = Opened(IfcSchema.Ifc4,
            "#9012=IFCPROPERTYENUMERATION('Ratios',(IFCRATIOMEASURE(0.5)),$);\n" +
            "#9013=IFCPROPERTYENUMERATION('Ratios',(IFCRATIOMEASURE(0.5)),$);\n" +
            "#9103=IFCPROPERTYENUMERATEDVALUE('Share',$,(IFCRATIOMEASURE(0.5)),#9012);\n" +
            "#9104=IFCPROPERTYENUMERATEDVALUE('Other share',$,(IFCRATIOMEASURE(0.5)),#9013);\n", 9103, 9104);
        var element = Assert.Single(model.AllElements);
        var shares = Properties(model).Cast<IfcPropertyEnumeratedValue>().ToList();
        model.ToStepString();
        Assert.Empty(model.SaveWarnings);

        // Mixed types are written as text. Enumerations written the same way are one entity, named in one warning
        foreach (var enumeration in shares.Select(p => p.Enumeration!))
            enumeration.Values.Add(IfcValue.FromText("n/a"));
        Properties(model).Insert(0, new IfcPropertyEnumeratedValue
        {
            Name = "Authored",
            Enumeration = new IfcPropertyEnumeration { Name = "Ratios", Values = { IfcValue.FromText("0.5"), IfcValue.FromText("n/a") } },
            Values = { IfcValue.FromText("0.5") },
        });
        // Comparing a type's same-named sets writes their values again, which is not reported again
        var type = model.GetOrCreateType("Shared type");
        foreach (string name in new[] { "First", "Second" })
        {
            var pset = new IfcPropertySet("Pset_Type");
            pset.Add("Order", name);
            pset.Properties.Add(shares[0]);
            type.PropertySets.Add(pset);
        }
        element.TypeProduct = type;

        for (int i = 0; i < 2; i++)
        {
            Assert.Single(Read(model.ToStepString()).OfType("IFCPROPERTYENUMERATION"));
            Assert.Equal("Property enumeration 'Ratios': wrote its values as IFCTEXT instead of IFCRATIOMEASURE.",
                Assert.Single(model.SaveWarnings));
        }
    }

    [Fact]
    public void Save_WritesAComplexPropertyThatContainsItselfOnce()
    {
        var model = IfcModel.Create("Cycle", IfcSchema.Ifc4);
        var complex = new IfcComplexProperty { Name = "Loop", UsageName = "Loop", Properties = { IfcPropertySingleValue.FromInt("Count", 1) } };
        complex.Properties.Add(complex);
        NewSet(model).Properties.Add(complex);

        var written = Assert.Single(Read(model.ToStepString()).OfType("IFCCOMPLEXPROPERTY"));
        Assert.Single(written.GetRefList(3));
    }

    [Fact]
    public void ComplexPropertyTraversal_SkipsBackEdgesButNotSharedChildren()
    {
        var model = IfcModel.Create("Cycle");
        var outer = new IfcComplexProperty { Name = "Outer", UsageName = "Outer" };
        var inner = new IfcComplexProperty { Name = "Inner", UsageName = "Inner" };
        var sibling = new IfcComplexProperty { Name = "Sibling", UsageName = "Sibling" };
        var leaf = IfcPropertySingleValue.FromInt("Count", 1);
        outer.Properties.AddRange([inner, sibling, outer]);
        inner.Properties.AddRange([leaf, outer]);
        sibling.Properties.Add(inner);
        NewSet(model).Properties.Add(outer);

        const string expected = "Inner: Count: 1; Sibling: Inner: Count: 1";
        Assert.Equal(expected, outer.ToString());
        var extracted = IfcPatch.Extract(model, _ => true);
        var copy = Assert.IsType<IfcComplexProperty>(Assert.Single(Properties(extracted)));
        Assert.Equal(expected, copy.ToString());
        Assert.Equal(2, copy.Properties.Count);
        var copiedInner = Assert.IsType<IfcComplexProperty>(copy.Properties[0]);
        Assert.NotSame(leaf, Assert.Single(copiedInner.Properties));
        Assert.Equal(3, outer.Properties.Count);
        var merged = Reopened(IfcPatch.Merge([model, extracted]));
        Assert.Equal(2, merged.AllElements.Count());
        Assert.All(merged.AllElements, e => Assert.Equal(expected, Assert.Single(Assert.Single(e.PropertySets).Properties).ToString()));
    }

    [Fact]
    public void Open_StopsAtAComplexPropertyThatContainsItself()
    {
        var model = Opened(IfcSchema.Ifc4,
            "#9101=IFCCOMPLEXPROPERTY('Outer',$,'Loop',(#9102,#9103));\n" +
            "#9102=IFCPROPERTYSINGLEVALUE('Count',$,IFCINTEGER(1),$);\n" +
            "#9103=IFCCOMPLEXPROPERTY('Inner',$,'Loop',(#9101));\n", 9101);

        var outer = Assert.IsType<IfcComplexProperty>(Assert.Single(Properties(model)));
        var inner = Assert.IsType<IfcComplexProperty>(outer.Properties[1]);
        Assert.Empty(inner.Properties);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void MergeAndExtract_KeepEveryKind(IfcSchema schema)
    {
        var model = Opened(schema,
            "#9101=IFCPROPERTYENUMERATEDVALUE('Finish',$,(IFCLABEL('Gloss')),#9010);\n" +
            "#9102=IFCPROPERTYLISTVALUE('Layers',$,(IFCLENGTHMEASURE(0.1),IFCLENGTHMEASURE(0.05)),#9001);\n" +
            "#9103=IFCPROPERTYBOUNDEDVALUE('Temp',$,IFCTHERMODYNAMICTEMPERATUREMEASURE(303.),$,#9003" + (schema == IfcSchema.Ifc4 ? ",$" : "") + ");\n" +
            "#9104=IFCCOMPLEXPROPERTY('Glazing',$,'Glazing',(#9105));\n" +
            "#9105=IFCPROPERTYSINGLEVALUE('Panes',$,IFCCOUNTMEASURE(3),$);\n", 9101, 9102, 9103, 9104);
        string expected = OwnRecords(Read(model.ToStepString()));

        var extracted = IfcPatch.Extract(model, _ => true);
        Assert.Equal(expected, OwnRecords(Read(extracted.ToStepString())));

        // The copies do not share values with the source
        var copy = Assert.IsType<IfcPropertyListValue>(Properties(extracted)[1]);
        copy.Values[0].Value = "9";
        Assert.Equal("0.1", Assert.IsType<IfcPropertyListValue>(Properties(model)[1]).Values[0].Value);
        copy.Values[0].Value = "0.1";

        var merged = IfcPatch.Merge([extracted, model]);
        var file = Read(merged.ToStepString());
        Assert.Single(file.OfType("IFCPROPERTYENUMERATION"));
        Assert.Equal(2, file.OfType("IFCPROPERTYSET").Count());
        Assert.All(file.OfType("IFCPROPERTYLISTVALUE"), list => Assert.Equal("'Layers',$,(IFCLENGTHMEASURE(100.),IFCLENGTHMEASURE(50.)),$", list.RawArgs));
        Assert.Equal(2, file.OfType("IFCCOMPLEXPROPERTY").Count());
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_RefusesToDropADefaultUnitFromAReferenceFreeEnumeration(IfcSchema schema)
    {
        const string records = "#9101=IFCPROPERTYENUMERATEDVALUE('Rated',$,(IFCPOWERMEASURE(3.)),$);\n";
        string source = Source(schema, records, [9101]);
        var assignment = Assert.Single(Read(source).OfType("IFCUNITASSIGNMENT"));
        using var reader = new StringReader(source.Replace($"IFCUNITASSIGNMENT({assignment.RawArgs});",
            $"IFCUNITASSIGNMENT({assignment.RawArgs[..^1]},#9002));", StringComparison.Ordinal));
        var model = IfcModel.Open(reader);
        using var target = new StringWriter();
        target.Write("unchanged");
        var error = Assert.Throws<InvalidOperationException>(() => model.Save(target));
        Assert.Contains("Rated", error.Message, StringComparison.Ordinal);
        Assert.Contains("unit", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("unchanged", target.ToString());

        var unitless = Opened(schema, records, 9101);
        Assert.Equal("'Rated',$,(IFCPOWERMEASURE(3.)),$",
            Assert.Single(Read(unitless.ToStepString()).OfType("IFCPROPERTYENUMERATEDVALUE")).RawArgs);
        var length = Opened(schema, "#9101=IFCPROPERTYENUMERATEDVALUE('Span',$,(IFCLENGTHMEASURE(3.)),$);\n", 9101);
        length.LengthUnit = IfcLengthUnit.Metre;
        Assert.Equal("'Span',$,(IFCLENGTHMEASURE(0.003)),$",
            Assert.Single(Read(length.ToStepString()).OfType("IFCPROPERTYENUMERATEDVALUE")).RawArgs);
    }

    [Theory]
    [InlineData("1.", true)]
    [InlineData("1.0", true)]
    [InlineData("2.,0.5", true)]
    [InlineData("60.", false)]
    public void Save_ComparesConversionChainsOfReferenceFreeTimeSelectionsToTheWrittenSeconds(string factors, bool saved)
    {
        string[] parts = factors.Split(',');
        string records = "#9020=IFCDIMENSIONALEXPONENTS(0,0,1,0,0,0,0);\n" +
            $"#9021=IFCMEASUREWITHUNIT(IFCTIMEMEASURE({parts[0]}),{(parts.Length == 1 ? "#9022" : "#9024")});\n" +
            "#9022=IFCSIUNIT(*,.TIMEUNIT.,$,.SECOND.);\n";
        if (parts.Length == 2)
            records += $"#9023=IFCMEASUREWITHUNIT(IFCTIMEMEASURE({parts[1]}),#9022);\n" +
                "#9024=IFCCONVERSIONBASEDUNIT(#9020,.TIMEUNIT.,'inner',#9023);\n";
        records += "#9025=IFCCONVERSIONBASEDUNIT(#9020,.TIMEUNIT.,'scaled',#9021);\n" +
            "#9101=IFCPROPERTYENUMERATEDVALUE('Duration',$,(IFCTIMEMEASURE(3.)),$);\n";
        string source = Source(IfcSchema.Ifc2x3, records, [9101]);
        var assignment = Assert.Single(Read(source).OfType("IFCUNITASSIGNMENT"));
        source = source.Replace($"IFCUNITASSIGNMENT({assignment.RawArgs});",
            $"IFCUNITASSIGNMENT({assignment.RawArgs[..^1]},#9025));", StringComparison.Ordinal);
        using var reader = new StringReader(source);
        var model = IfcModel.Open(reader);
        model.AddWorkSchedule("Plan");
        if (!saved)
        {
            using var target = new StringWriter();
            target.Write("unchanged");
            Assert.Contains("Duration", Assert.Throws<InvalidOperationException>(() => model.Save(target)).Message, StringComparison.Ordinal);
            Assert.Equal("unchanged", target.ToString());
            return;
        }

        var file = Read(model.ToStepString());
        Assert.Equal("'Duration',$,(IFCTIMEMEASURE(3.)),$", Assert.Single(file.OfType("IFCPROPERTYENUMERATEDVALUE")).RawArgs);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_KeepsMixedTypesInAnEnumerationWithoutAReference(IfcSchema schema)
    {
        var model = Opened(schema, "#9101=IFCPROPERTYENUMERATEDVALUE('Mixed',$,(IFCLABEL('A'),IFCINTEGER(7)),$);\n", 9101);
        var reopened = Assert.IsType<IfcPropertyEnumeratedValue>(Assert.Single(Properties(Reopened(model))));
        Assert.Null(reopened.Enumeration);
        Assert.Equal(["IFCLABEL", "IFCINTEGER"], reopened.Values.Select(v => v.Type.ToUpperInvariant()));
        Assert.Equal(["A", "7"], reopened.Values.Select(v => v.Value));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, ".USD.")]
    [InlineData(IfcSchema.Ifc4, "'USD'")]
    public void Save_KeepsReferenceFreeMonetarySelectionWithTheWrittenCurrency(IfcSchema schema, string currencyToken)
    {
        const string choice = "'Quote',$,(IFCMONETARYMEASURE(3.)),$";
        using var source = new StringReader(Source(schema, $"#9101=IFCPROPERTYENUMERATEDVALUE({choice});\n", [9101], "USD"));
        var model = IfcModel.Open(source);
        for (int round = 0; round < 2; round++)
        {
            string text = model.ToStepString();
            var file = Read(text);
            var assignment = file.Find(Assert.Single(file.OfType("IFCPROJECT")).GetRef(8));
            Assert.NotNull(assignment);
            Assert.Contains($"IFCMONETARYUNIT({currencyToken})", assignment.GetRefList(0).Select(id => Describe(file, id)));
            Assert.Equal(choice, Assert.Single(file.OfType("IFCPROPERTYENUMERATEDVALUE")).RawArgs);
            using var saved = new StringReader(text);
            model = IfcModel.Open(saved);
        }

        Assert.Single(model.CostSchedules).Currency = "GBP";
        AssertRefusal();
        model.CostSchedules.Clear();
        AssertRefusal();

        void AssertRefusal()
        {
            using var target = new StringWriter();
            target.Write("unchanged");
            Assert.Contains("Quote", Assert.Throws<InvalidOperationException>(() => model.Save(target)).Message, StringComparison.Ordinal);
            Assert.Equal("unchanged", target.ToString());
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_MatchesEnumerationSelectionsByPhysicalMagnitude(IfcSchema schema)
    {
        var model = Opened(schema,
            "#9011=IFCPROPERTYENUMERATION('Power',(IFCPOWERMEASURE(3.)),#9002);\n" +
            "#9008=IFCSIUNIT(*,.POWERUNIT.,$,.WATT.);\n" +
            "#9101=IFCPROPERTYENUMERATEDVALUE('Rated',$,(IFCPOWERMEASURE(3.)),#9011);\n" +
            "#9102=IFCPROPERTYLISTVALUE('Watts',$,(IFCPOWERMEASURE(3.),IFCPOWERMEASURE(3000.)),#9008);\n", 9101, 9102);
        var rated = Assert.IsType<IfcPropertyEnumeratedValue>(Properties(model)[0]);
        var watts = Assert.IsType<IfcPropertyListValue>(Properties(model)[1]);
        rated.Values[0] = watts.Values[0];
        Assert.Contains("Rated", Assert.Throws<InvalidOperationException>(() => model.ToStepString()).Message, StringComparison.Ordinal);

        rated.Values[0] = watts.Values[1];
        var file = Read(model.ToStepString());
        var enumeration = Assert.Single(file.OfType("IFCPROPERTYENUMERATION"));
        Assert.Equal("IFCSIUNIT(*,.POWERUNIT.,.KILO.,.WATT.)", Describe(file, enumeration.GetRef(2)));
        Assert.Equal($"'Rated',$,(IFCPOWERMEASURE(3.)),#{enumeration.Id}", Assert.Single(file.OfType("IFCPROPERTYENUMERATEDVALUE")).RawArgs);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_WritesMeasuredEnumerationAsTextWhenConversionOverflows(IfcSchema schema)
    {
        IfcModel Lengths(string large, string selected) => Opened(schema,
            $"#9011=IFCPROPERTYENUMERATION('Lengths',(IFCLENGTHMEASURE(2.),IFCLENGTHMEASURE({large})),#9001);\n" +
            $"#9101=IFCPROPERTYENUMERATEDVALUE('Span',$,(IFCLENGTHMEASURE({selected})),#9011);\n", 9101);
        foreach (string selected in new[] { "1.E+306", "2." })
        {
            var model = Lengths("1.E+306", selected);
            Assert.Equal(IfcLengthUnit.Millimetre, model.LengthUnit);
            CheckEnumerationTextFallback(model, "(IFCTEXT('2.'),IFCTEXT('1.E+306'))", $"(IFCTEXT('{selected}'))",
                "Property enumeration 'Lengths': wrote its values as IFCTEXT instead of IFCLENGTHMEASURE, without their unit.");
            model.LengthUnit = IfcLengthUnit.Metre;
            Check(model, "2.", "1.E+306", selected);
        }

        Check(Lengths("3.", "3."), "2000.", "3000.", "3000.");

        static void Check(IfcModel model, string first, string second, string selected)
        {
            var file = Read(model.ToStepString());
            var value = Assert.Single(file.OfType("IFCPROPERTYENUMERATEDVALUE"));
            var allowed = Assert.IsType<StepEntity>(file.Find(value.GetRef(3)));
            Assert.Equal($"(IFCLENGTHMEASURE({first}),IFCLENGTHMEASURE({second}))", allowed.GetRaw(1));
            Assert.Equal($"(IFCLENGTHMEASURE({selected}))", value.GetRaw(2));
            Assert.True(allowed.IsNullParameter(2));
            var assignment = Assert.Single(file.OfType("IFCUNITASSIGNMENT"));
            var unit = Assert.Single(assignment.GetRefList(0).Select(id => file.Find(id)), e => e?.GetRaw(1) == ".LENGTHUNIT.");
            Assert.Equal(model.LengthUnit == IfcLengthUnit.Metre ? "$" : ".MILLI.", unit!.GetToken(2).ToString());
        }
    }

    // The first save names the measures it loses; the reopened model holds text
    private static void CheckEnumerationTextFallback(IfcModel model, string allowed, string selection, string warning)
    {
        for (int i = 0; i < 2; i++)
        {
            var file = Read(model.ToStepString());
            if (i == 0) Assert.Equal(warning, Assert.Single(model.SaveWarnings));
            else Assert.Empty(model.SaveWarnings);
            var chosen = Assert.Single(file.OfType("IFCPROPERTYENUMERATEDVALUE"));
            var enumeration = Assert.Single(file.OfType("IFCPROPERTYENUMERATION"));
            Assert.Equal(enumeration.Id, chosen.GetRef(3));
            Assert.Equal(selection, chosen.GetRaw(2));
            Assert.Equal(allowed, enumeration.GetRaw(1));
            Assert.True(enumeration.IsNullParameter(2));
            model = Reopened(model);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_RefusesToCollapseDistinctBoundsWhenConvertingUnits(IfcSchema schema)
    {
        string setPoint = schema == IfcSchema.Ifc4 ? ",$" : "";
        IfcModel Range(string upper) => Opened(schema,
            $"#9101=IFCPROPERTYBOUNDEDVALUE('Span',$,IFCLENGTHMEASURE({upper}),IFCLENGTHMEASURE(1.025),#9001{setPoint});\n", 9101);
        var narrow = Range("1.0250000000000001");
        Assert.Equal(IfcLengthUnit.Millimetre, narrow.LengthUnit);
        using var target = new StringWriter();
        target.Write("unchanged");
        Assert.Contains("Span", Assert.Throws<InvalidOperationException>(() => narrow.Save(target)).Message, StringComparison.Ordinal);
        Assert.Equal("unchanged", target.ToString());

        narrow.LengthUnit = IfcLengthUnit.Metre;
        var retained = Assert.IsType<IfcPropertyBoundedValue>(Assert.Single(Properties(Reopened(narrow))));
        Assert.Equal("1.0250000000000001", retained.UpperBound?.Value);
        Assert.Equal("1.025", retained.LowerBound?.Value);

        var wider = Assert.IsType<IfcPropertyBoundedValue>(Assert.Single(Properties(Reopened(Range("1.026")))));
        Assert.Equal("1026.", wider.UpperBound?.Value);
        Assert.Equal("1025.", wider.LowerBound?.Value);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_RefusesToCollapseDistinctTableKeysWhenConvertingUnits(IfcSchema schema)
    {
        string interpolation = schema == IfcSchema.Ifc4 ? ",$" : "";
        var model = Opened(schema,
            "#9101=IFCPROPERTYTABLEVALUE('Curve',$,(IFCLENGTHMEASURE(1.025),IFCLENGTHMEASURE(1.0250000000000001))," +
            $"(IFCREAL(10.),IFCREAL(20.)),$,#9001,${interpolation});\n", 9101);
        Assert.Equal(IfcLengthUnit.Millimetre, model.LengthUnit);
        Assert.Contains("Curve", Assert.Throws<InvalidOperationException>(() => model.ToStepString()).Message, StringComparison.Ordinal);

        model.LengthUnit = IfcLengthUnit.Metre;
        model = Reopened(model);
        var table = Assert.IsType<IfcPropertyTableValue>(Assert.Single(Properties(model)));
        Assert.Equal(["1.025", "1.0250000000000001"], table.DefiningValues.Select(v => v.Value));
        Assert.Equal(["10.", "20."], table.DefinedValues.Select(v => v.Value));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ComplexProperties_RoundTripDeepChainsAndRefuseExcessiveDepth(IfcSchema schema)
    {
        var model = IfcModel.Create("Nested", schema);
        var set = NewSet(model);
        IfcProperty root = IfcPropertySingleValue.FromInt("Leaf", 42);
        for (int i = 0; i < 17; i++)
            root = new IfcComplexProperty { Name = "Branch", UsageName = "Branch", Properties = { root } };
        set.Properties.Add(root);
        var reopened = Reopened(Reopened(model));
        var branch = Assert.Single(Properties(reopened));
        for (int i = 0; i < 17; i++) branch = Assert.Single(Assert.IsType<IfcComplexProperty>(branch).Properties);
        Assert.Equal("42", Assert.IsType<IfcPropertySingleValue>(branch).Value);

        for (int i = 17; i < 33; i++)
            root = new IfcComplexProperty { Name = "Branch", UsageName = "Branch", Properties = { root } };
        root.Name = "Deep branch";
        // Write the shallow subtree first. An IFC4 writer must still enforce the limit at the deeper occurrence.
        set.Properties.Add(root);
        using var target = new StringWriter();
        target.Write("unchanged");
        Assert.Contains("depth", Assert.Throws<InvalidOperationException>(() => model.Save(target)).Message, StringComparison.Ordinal);
        Assert.Equal("unchanged", target.ToString());

        string records = "#9101=IFCCOMPLEXPROPERTY('Deep branch',$,'Branch',(#9102));\n"
            + string.Concat(Enumerable.Range(9102, 32).Select(id => $"#{id}=IFCCOMPLEXPROPERTY('Branch',$,'Branch',(#{id + 1}));\n"))
            + "#9134=IFCPROPERTYSINGLEVALUE('Leaf',$,IFCINTEGER(42),$);\n";
        Assert.Contains("depth", Assert.Throws<InvalidDataException>(() => Opened(schema, records, 9101)).Message, StringComparison.Ordinal);
        if (schema == IfcSchema.Ifc4)
            Assert.Contains("depth", Assert.Throws<InvalidDataException>(() => Opened(schema, records, 9117, 9101)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyIfc4List_KeepsItsDeclaredUnitAcrossCopiesAndSaves()
    {
        var source = Opened(IfcSchema.Ifc4,
            "#9101=IFCPROPERTYLISTVALUE('Empty',$,$,#9002\\N\\);\n" +
            "#9102=IFCPROPERTYLISTVALUE('Filled',$,(IFCPOWERMEASURE(3.)),#9002);\n" +
            "#9103=IFCPROPERTYLISTVALUE('No unit',$,$,$);\n", 9101, 9102, 9103);
        var extracted = IfcPatch.Extract(source, _ => true);
        var merged = IfcPatch.Merge([source, IfcModel.Create("Empty", IfcSchema.Ifc4)]);
        foreach (var model in new[] { source, extracted, merged })
        {
            var current = model;
            for (int save = 0; save < 2; save++)
            {
                var file = Read(current.ToStepString());
                var lists = file.OfType("IFCPROPERTYLISTVALUE").ToDictionary(e => e.GetString(0)!);
                Assert.True(lists["Empty"].IsNullParameter(2));
                Assert.Equal("IFCSIUNIT(*,.POWERUNIT.,.KILO.,.WATT.)", Describe(file, lists["Empty"].GetRef(3)));
                Assert.Equal("(IFCPOWERMEASURE(3.))", lists["Filled"].GetRaw(2));
                Assert.Equal("IFCSIUNIT(*,.POWERUNIT.,.KILO.,.WATT.)", Describe(file, lists["Filled"].GetRef(3)));
                Assert.True(lists["No unit"].IsNullParameter(3));
                current = Reopened(current);
            }
        }
    }

    [Fact]
    public void EmptyIfc4RangeAndTable_KeepTheirDeclaredUnitsAcrossCopiesAndSaves()
    {
        var source = Opened(IfcSchema.Ifc4,
            "#9101=IFCPROPERTYBOUNDEDVALUE('Empty range',$,$,$,#9001\\N\\,$);\n" +
            "#9102=IFCPROPERTYTABLEVALUE('Empty table',$,$,$,$,#9002,#9003\\F\\,$);\n", 9101, 9102);
        var extracted = IfcPatch.Extract(source, _ => true);
        var merged = IfcPatch.Merge([source, IfcModel.Create("Empty", IfcSchema.Ifc4)]);
        foreach (var model in new[] { source, extracted, merged })
        {
            var current = model;
            for (int i = 0; i < 2; i++)
            {
                var file = Read(current.ToStepString());
                var range = Assert.Single(file.OfType("IFCPROPERTYBOUNDEDVALUE"));
                Assert.True(range.GetToken(2).SequenceEqual("$"));
                Assert.True(range.GetToken(3).SequenceEqual("$"));
                Assert.True(range.GetToken(5).SequenceEqual("$"));
                Assert.Equal("IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.)", Describe(file, range.GetRef(4)));
                var table = Assert.Single(file.OfType("IFCPROPERTYTABLEVALUE"));
                Assert.True(table.GetToken(2).SequenceEqual("$"));
                Assert.True(table.GetToken(3).SequenceEqual("$"));
                Assert.Equal("IFCSIUNIT(*,.POWERUNIT.,.KILO.,.WATT.)", Describe(file, table.GetRef(5)));
                Assert.Equal("IFCSIUNIT(*,.THERMODYNAMICTEMPERATUREUNIT.,$,.KELVIN.)", Describe(file, table.GetRef(6)));
                current = Reopened(current);
            }
        }
    }

    [Fact]
    public void ComplexProperties_KeepSharedChildrenByReferenceAcrossSaves()
    {
        var model = Opened(IfcSchema.Ifc4,
            "#9101=IFCCOMPLEXPROPERTY('First',$,'Usage',(#9103,#9105));\n" +
            "#9102=IFCCOMPLEXPROPERTY('Second',$,'Usage',(#9103,#9105));\n" +
            "#9103=IFCCOMPLEXPROPERTY('Shared',$,'Usage',(#9104));\n" +
            "#9104=IFCPROPERTYSINGLEVALUE('Leaf',$,IFCLABEL('Original'),$);\n" +
            "#9105=IFCPROPERTYSINGLEVALUE('Direct',$,IFCLABEL('Original'),$);\n", 9101, 9102);
        var first = Assert.IsType<IfcComplexProperty>(Properties(model)[0]);
        var second = Assert.IsType<IfcComplexProperty>(Properties(model)[1]);
        var shared = Assert.IsType<IfcComplexProperty>(first.Properties[0]);
        Assert.Same(shared, second.Properties[0]);
        Assert.Same(first.Properties[1], second.Properties[1]);
        shared.Properties[0] = IfcPropertySingleValue.FromText("Leaf", "Edited");
        Assert.IsType<IfcPropertySingleValue>(first.Properties[1]).Value = "Changed";
        for (int i = 0; i < 2; i++)
        {
            var file = Read(model.ToStepString());
            var complexes = file.OfType("IFCCOMPLEXPROPERTY").ToDictionary(e => e.GetString(0)!);
            var direct = Assert.Single(file.OfType("IFCPROPERTYSINGLEVALUE"), e => e.GetString(0) == "Direct");
            Assert.Equal(new[] { complexes["Shared"].Id, direct.Id }, complexes["First"].GetRefList(3));
            Assert.Equal(complexes["First"].GetRefList(3), complexes["Second"].GetRefList(3));
            Assert.Equal(2, file.OfType("IFCPROPERTYSINGLEVALUE").Count());
            model = Reopened(model);
            Assert.All(Properties(model), p => Assert.Equal("Shared: Leaf: Edited; Direct: Changed", p.ToString()));
        }

        model.Schema = IfcSchema.Ifc2x3;
        var converted = Read(model.ToStepString()).OfType("IFCCOMPLEXPROPERTY").ToList();
        Assert.Equal(2, converted.Count(e => e.GetString(0) == "Shared"));
        var convertedFirst = Assert.Single(converted, e => e.GetString(0) == "First");
        var convertedSecond = Assert.Single(converted, e => e.GetString(0) == "Second");
        Assert.Empty(convertedFirst.GetRefList(3).Intersect(convertedSecond.GetRefList(3)));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_KeepsDistinctComplexChildrenWithTheSameName(IfcSchema schema)
    {
        var model = Opened(schema,
            "#9101=IFCCOMPLEXPROPERTY('Glazing',$,'Glazing',(#9102,#9103));\n" +
            "#9102=IFCPROPERTYSINGLEVALUE('Gas',$,IFCLABEL('Argon'),$);\n" +
            "#9103=IFCPROPERTYSINGLEVALUE('Gas',$,IFCLABEL('Air'),$);\n", 9101);
        var saved = Assert.IsType<IfcComplexProperty>(Assert.Single(Properties(Reopened(model))));
        Assert.Equal(["Gas", "Gas"], saved.Properties.Select(p => p.Name));
        Assert.Equal(["Argon", "Air"], saved.Properties.Cast<IfcPropertySingleValue>().Select(p => p.Value));
        Assert.Contains(model.SaveWarnings, warning => warning.Contains("Glazing", StringComparison.Ordinal)
            && warning.Contains("Gas", StringComparison.Ordinal) && warning.Contains("WR22", StringComparison.Ordinal));

        var complex = Assert.IsType<IfcComplexProperty>(Assert.Single(Properties(model)));
        complex.Properties.Add(complex.Properties[0]); // Repeated references denote one member of the SET.
        saved = Assert.IsType<IfcComplexProperty>(Assert.Single(Properties(Reopened(model))));
        Assert.Equal(["Gas", "Gas"], saved.Properties.Select(p => p.Name));
        Assert.Equal(["Argon", "Air"], saved.Properties.Cast<IfcPropertySingleValue>().Select(p => p.Value));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_KeepsTheUnitOfValuesWhoseSourcesDeclaredItTwice(IfcSchema schema)
    {
        var model = Opened(schema,
            "#9101=IFCPROPERTYLISTVALUE('First',$,(IFCPOWERMEASURE(3.)),#9002);\n" +
            "#9102=IFCPROPERTYLISTVALUE('Second',$,(IFCPOWERMEASURE(4.)),#9103);\n" +
            "#9103=IFCSIUNIT(*,.POWERUNIT.,.KILO.,.WATT.);\n" +
            "#9104=IFCPROPERTYLISTVALUE('Watts',$,(IFCPOWERMEASURE(5.)),#9105);\n" +
            "#9105=IFCSIUNIT(*,.POWERUNIT.,$,.WATT.);\n", 9101, 9102, 9104);
        var lists = Properties(model).Cast<IfcPropertyListValue>().ToArray();
        lists[0].Values.Add(lists[1].Values[0]);
        var file = Read(model.ToStepString());
        var first = Assert.Single(file.OfType("IFCPROPERTYLISTVALUE"), e => e.GetString(0) == "First");
        Assert.Equal("(IFCPOWERMEASURE(3.),IFCPOWERMEASURE(4.))", first.GetRaw(2));
        Assert.Equal("IFCSIUNIT(*,.POWERUNIT.,.KILO.,.WATT.)", Describe(file, first.GetRef(3)));

        lists[0].Values.Add(lists[2].Values[0]);
        first = Assert.Single(Read(model.ToStepString()).OfType("IFCPROPERTYLISTVALUE"), e => e.GetString(0) == "First");
        Assert.Equal("(IFCTEXT('3.'),IFCTEXT('4.'),IFCTEXT('5.'))", first.GetRaw(2));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "set")]
    [InlineData(IfcSchema.Ifc2x3, "set many")]
    [InlineData(IfcSchema.Ifc2x3, "csv")]
    [InlineData(IfcSchema.Ifc4, "set")]
    [InlineData(IfcSchema.Ifc4, "set many")]
    [InlineData(IfcSchema.Ifc4, "csv")]
    public void Edit_ChangesOnlySelectedElementsOfAnImportedSharedSet(IfcSchema schema, string how)
    {
        var authored = IfcModel.Create("Shared set", schema);
        var first = authored.AddExtrudedRectangle("First", 8, 4, 2, ifcType: "IFCBUILDINGELEMENTPROXY");
        var second = authored.AddExtrudedRectangle("Second", 8, 4, 2, ifcType: "IFCBUILDINGELEMENTPROXY");
        var set = first.GetOrCreatePropertySet("Pset_Test");
        set.Description = "Shared description";
        set.Properties.Add(new IfcPropertyListValue { Name = "Layers", Description = "Layer counts", Values = { IfcValue.FromInt(3) } });
        set.Add("Other", "Unchanged");
        string text = authored.ToStepString();
        var file = Read(text);
        var assignment = Assert.Single(file.OfType("IFCRELDEFINESBYPROPERTIES"));
        var related = file.OfType("IFCBUILDINGELEMENTPROXY").Select(e => StepWriter.Ref(e.Id));
        string oldLine = $"#{assignment.Id}={assignment.Type}({string.Join(',', assignment.Arguments)});";
        var args = assignment.Arguments.ToArray();
        args[4] = StepWriter.List(related);
        Assert.Contains(oldLine, text, StringComparison.Ordinal);
        using var source = new StringReader(text.Replace(oldLine, $"#{assignment.Id}={assignment.Type}({string.Join(',', args)});", StringComparison.Ordinal));
        var model = IfcModel.Open(source);
        first = model.AllElements.Single(e => e.Name == "First");
        second = model.AllElements.Single(e => e.Name == "Second");
        Assert.Same(Assert.Single(first.PropertySets), Assert.Single(second.PropertySets));
        const string selector = "IfcBuildingElementProxy[Name=First]";
        if (how == "csv") Assert.Equal((1, 1), model.ImportCsv(new StringReader($"Id;Pset_Test.layers\n{first.Id};flat\n"), ";"));
        else if (how == "set") Assert.Equal(1, IfcPatch.SetProperties(model, selector, "Pset_Test", "layers", "flat"));
        else Assert.Equal(1, IfcPatch.SetProperties(model, selector, "Pset_Test", new Dictionary<string, string> { ["layers"] = "flat" }));

        var reopened = Reopened(model);
        var edited = Assert.Single(reopened.AllElements.Single(e => e.Name == "First").PropertySets);
        var untouched = Assert.Single(reopened.AllElements.Single(e => e.Name == "Second").PropertySets);
        Assert.Equal("flat", Assert.IsType<IfcPropertySingleValue>(edited.Properties[0]).Value);
        Assert.Equal("3", Assert.Single(Assert.IsType<IfcPropertyListValue>(untouched.Properties[0]).Values).Value);
        Assert.All(new[] { edited.Properties[0], untouched.Properties[0] }, property =>
        {
            Assert.Equal("Layer counts", property.Description);
            Assert.Equal("Layers", property.Name);
        });
        Assert.All(new[] { edited, untouched }, item =>
        {
            Assert.Equal("Shared description", item.Description);
            Assert.Equal("Unchanged", item.GetValue("Other"));
        });
    }

    [Theory]
    [InlineData("set", false)]
    [InlineData("set", true)]
    [InlineData("set many", false)]
    [InlineData("csv", false)]
    [InlineData("csv", true)]
    public void Edit_ChangesOnlyTheSelectedElementsOfASharedProperty(string how, bool extracted)
    {
        var model = IfcModel.Create("Shared", IfcSchema.Ifc4);
        var shared = IfcPropertySingleValue.FromText("FireRating", "EI 30");
        foreach (string name in new[] { "First", "Second" })
            model.AddExtrudedRectangle(name, 8, 4, 2, ifcType: "IFCWALL").GetOrCreatePropertySet("Pset_Wall").Properties.Add(shared);
        if (extracted) model = IfcPatch.Extract(model, _ => true);
        var first = model.AllElements.Single(e => e.Name == "First");

        if (how == "csv") model.ImportCsv(new StringReader($"Id;Pset_Wall.FireRating\n{first.Id};EI 60\n"), ";");
        else if (how == "set") Assert.Equal(1, IfcPatch.SetProperties(model, "IfcWall[Name=First]", "Pset_Wall", "FireRating", "EI 60"));
        else Assert.Equal(1, IfcPatch.SetProperties(model, "IfcWall[Name=First]", "Pset_Wall",
            new Dictionary<string, string> { ["FireRating"] = "EI 60" }));

        Assert.Equal("EI 60", Assert.Single(first.PropertySets).GetValue("FireRating"));
        Assert.Equal("EI 30", Assert.Single(model.AllElements.Single(e => e.Name == "Second").PropertySets).GetValue("FireRating"));
        Assert.Equal("EI 30", shared.Value);
    }

    [Theory]
    [InlineData(false, IfcLengthUnit.Millimetre)]
    [InlineData(true, IfcLengthUnit.Millimetre)]
    [InlineData(true, IfcLengthUnit.Metre)]
    public void Patch_KeepsSharedIfc4ChildrenWithinEachInputCopy(bool merge, IfcLengthUnit outputUnit)
    {
        var source = Opened(IfcSchema.Ifc4,
            "#9101=IFCCOMPLEXPROPERTY('First',$,'Usage',(#9103));\n" +
            "#9102=IFCCOMPLEXPROPERTY('Second',$,'Usage',(#9103));\n" +
            "#9103=IFCPROPERTYSINGLEVALUE('Shared',$,IFCINTEGER(1),$);\n", 9101, 9102);
        var original = Assert.IsType<IfcPropertySingleValue>(Child(Properties(source)[0]));
        NewSet(source).Properties.Add(new IfcComplexProperty { Name = "Third", UsageName = "Usage", Properties = { original } });
        var firstInput = IfcModel.Create("Merge units", IfcSchema.Ifc4);
        firstInput.LengthUnit = outputUnit;
        var result = merge ? IfcPatch.Merge([firstInput, source, source]) : IfcPatch.Extract(source, _ => true);
        Assert.Equal(outputUnit, result.LengthUnit);
        var copies = result.AllElements.SelectMany(e => e.PropertySets).SelectMany(p => p.Properties).ToArray();
        Assert.Equal(merge ? 6 : 3, copies.Length);
        var edited = Assert.IsType<IfcPropertySingleValue>(Child(copies[0]));
        Assert.NotSame(original, edited);
        Assert.Same(edited, Child(copies[1]));
        Assert.Same(edited, Child(copies[2]));
        edited.Value = "Edited";
        Assert.Equal("1", original.Value);
        if (merge)
        {
            var second = Assert.IsType<IfcPropertySingleValue>(Child(copies[3]));
            Assert.NotSame(edited, second);
            Assert.Same(second, Child(copies[4]));
            Assert.Same(second, Child(copies[5]));
            Assert.Equal("1", second.Value);
        }

        var file = Read(result.ToStepString());
        var uses = file.OfType("IFCCOMPLEXPROPERTY").GroupBy(e => Assert.Single(e.GetRefList(3))).ToArray();
        Assert.Equal(merge ? 2 : 1, uses.Length);
        Assert.All(uses, use => Assert.Equal(["First", "Second", "Third"], use.Select(e => e.GetString(0)).Order()));
        Assert.Single(uses, use => file.Find(use.Key)?.GetRaw(2) == "IFCTEXT('Edited')");

        static IfcProperty Child(IfcProperty parent) => Assert.Single(Assert.IsType<IfcComplexProperty>(parent).Properties);
    }

    // The property records of the file and the units they refer to, without entity numbers
    private static string OwnRecords(StepFile file) => string.Join("\n", PropertyTypes.SelectMany(file.OfType).Select(e => Describe(file, e.Id)));

    private static readonly string[] PropertyTypes =
        ["IFCPROPERTYENUMERATION", "IFCPROPERTYENUMERATEDVALUE", "IFCPROPERTYLISTVALUE", "IFCPROPERTYBOUNDEDVALUE", "IFCCOMPLEXPROPERTY", "IFCPROPERTYSINGLEVALUE"];

    [Fact]
    public void MigrateSchema_WarnsAboutSetPointsAndCurveInterpolationOmittedInIfc2x3()
    {
        var model = Opened(IfcSchema.Ifc4,
            "#9101=IFCPROPERTYBOUNDEDVALUE('Temperature',$,IFCREAL(25.),IFCREAL(15.),$,IFCREAL(22.));\n" +
            "#9102=IFCPROPERTYBOUNDEDVALUE('Target',$,$,$,$,IFCREAL(22.));\n" +
            "#9103=IFCPROPERTYTABLEVALUE('Curve',$,(IFCREAL(1.),IFCREAL(2.)),(IFCREAL(2.),IFCREAL(4.)),$,$,$,.LOG_LOG.);\n" +
            "#9104=IFCPROPERTYBOUNDEDVALUE('Plain range',$,IFCREAL(25.),IFCREAL(15.),$,$);\n", 9101, 9102, 9103, 9104);

        var sameSchema = Reopened(model);
        Assert.Empty(model.SaveWarnings);
        Assert.Equal("22.", Assert.IsType<IfcPropertyBoundedValue>(Properties(sameSchema)[1]).SetPoint?.Value);
        Assert.Equal("LOG_LOG", Assert.IsType<IfcPropertyTableValue>(Properties(sameSchema)[2]).CurveInterpolation);

        IfcPatch.MigrateSchema(model, IfcSchema.Ifc2x3);
        var file = Read(model.ToStepString());
        var ranges = file.OfType("IFCPROPERTYBOUNDEDVALUE").ToDictionary(e => e.GetString(0)!);
        Assert.Equal("'Temperature',$,IFCREAL(25.),IFCREAL(15.),$", ranges["Temperature"].RawArgs);
        Assert.False(ranges.ContainsKey("Target"));
        Assert.Equal("'Curve',$,(IFCREAL(1.),IFCREAL(2.)),(IFCREAL(2.),IFCREAL(4.)),$,$,$",
            Assert.Single(file.OfType("IFCPROPERTYTABLEVALUE")).RawArgs);
        Assert.Contains(model.SaveWarnings, w => w.Contains("'Temperature'", StringComparison.Ordinal) && w.Contains("SetPointValue", StringComparison.Ordinal));
        Assert.Contains(model.SaveWarnings, w => w.Contains("'Target'", StringComparison.Ordinal) && w.Contains("SetPointValue", StringComparison.Ordinal));
        Assert.Contains(model.SaveWarnings, w => w.Contains("'Curve'", StringComparison.Ordinal) && w.Contains("CurveInterpolation", StringComparison.Ordinal));
        Assert.DoesNotContain(model.SaveWarnings, w => w.Contains("'Plain range'", StringComparison.Ordinal));
    }

    [Fact]
    public void Diff_ComparesPropertiesOfOtherKindsByTheirText()
    {
        string source = Source(IfcSchema.Ifc4,
            "#9101=IFCCOMPLEXPROPERTY('Glazing',$,'Glazing',(#9102));\n#9102=IFCPROPERTYSINGLEVALUE('Panes',$,IFCCOUNTMEASURE(3),$);\n", [9101]);
        using var beforeReader = new StringReader(source);
        using var afterReader = new StringReader(source.Replace("IFCCOUNTMEASURE(3)", "IFCCOUNTMEASURE(2)", StringComparison.Ordinal));

        var report = IfcDiffEngine.Compare(IfcModel.Open(beforeReader), IfcModel.Open(afterReader));
        var change = Assert.Single(Assert.Single(report.Modified).PropertyChanges);
        Assert.Equal(("Pset_Test", "Glazing", "Panes: 3", "Panes: 2"), (change.PropertySet, change.PropertyName, change.OldValue, change.NewValue));
    }

    [Fact]
    public void Diff_ComparesTableCurveInterpolation()
    {
        const string table = "#9101=IFCPROPERTYTABLEVALUE('Curve',$,(IFCREAL(1.),IFCREAL(100.)),(IFCREAL(1.),IFCREAL(10.)),$,$,$,.LINEAR.);\n";
        string source = Source(IfcSchema.Ifc4, table, [9101]);
        using var baselineReader = new StringReader(source);
        var baseline = IfcModel.Open(baselineReader);

        using var sameReader = new StringReader(source);
        Assert.Empty(IfcDiffEngine.Compare(baseline, IfcModel.Open(sameReader)).Modified);

        using var reader = new StringReader(source.Replace(".LINEAR.", ".LOG_LOG.", StringComparison.Ordinal));
        var report = IfcDiffEngine.Compare(baseline, IfcModel.Open(reader));
        var change = Assert.Single(Assert.Single(report.Modified).PropertyChanges);
        Assert.Equal(("Pset_Test", "Curve"), (change.PropertySet, change.PropertyName));
    }

    [Fact]
    public void Diff_IgnoresComplexChildOrderButKeepsListOrderAndDuplicateNames()
    {
        string source = Source(IfcSchema.Ifc4,
            "#9101=IFCCOMPLEXPROPERTY('Glazing',$,'Glazing',(#9102,#9103,#9104));\n" +
            "#9102=IFCPROPERTYSINGLEVALUE('Gas',$,IFCLABEL('Argon'),$);\n" +
            "#9103=IFCPROPERTYLISTVALUE('Layers',$,(IFCINTEGER(1),IFCINTEGER(2)),$);\n" +
            "#9104=IFCPROPERTYSINGLEVALUE('Gas',$,IFCLABEL('Air'),$);\n", [9101]);
        string reordered = source.Replace("(#9102,#9103,#9104)", "(#9103,#9102,#9104)", StringComparison.Ordinal);
        using var before = new StringReader(source);
        var baseline = IfcModel.Open(before);

        Compare(reordered, changed: false);
        Compare(reordered.Replace("IFCINTEGER(1),IFCINTEGER(2)", "IFCINTEGER(2),IFCINTEGER(1)", StringComparison.Ordinal), changed: true);
        Compare(reordered.Replace("IFCLABEL('Argon')", "IFCLABEL('Krypton')", StringComparison.Ordinal), changed: true);
        Compare(reordered.Replace("IFCLABEL('Air')", "IFCLABEL('Krypton')", StringComparison.Ordinal), changed: true);

        void Compare(string step, bool changed)
        {
            using var reader = new StringReader(step);
            var report = IfcDiffEngine.Compare(baseline, IfcModel.Open(reader));
            if (changed) Assert.Equal("Glazing", Assert.Single(Assert.Single(report.Modified).PropertyChanges).PropertyName);
            else Assert.Empty(report.Modified);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Diff_ComparesListTypesAndPhysicalMagnitudes(IfcSchema schema)
    {
        const string original = "(IFCPOWERMEASURE(3.)),#9002";
        string source = Source(schema,
            "#9008=IFCSIUNIT(*,.POWERUNIT.,$,.WATT.);\n" +
            $"#9101=IFCPROPERTYLISTVALUE('Power',$,{original});\n", [9101]);
        using var baselineReader = new StringReader(source);
        var baseline = IfcModel.Open(baselineReader);

        Compare("(IFCPOWERMEASURE(3.)),#9008", changed: true);
        Compare("(IFCPOWERMEASURE(4.)),#9002", changed: true);
        Compare("(IFCREAL(3.)),#9002", changed: true);
        Compare("(IFCPOWERMEASURE(3000.)),#9008", changed: false);
        Compare("(IFCPOWERMEASURE(+30.E-1)),#9002", changed: false);

        void Compare(string valueAndUnit, bool changed)
        {
            using var reader = new StringReader(source.Replace(original, valueAndUnit, StringComparison.Ordinal));
            var report = IfcDiffEngine.Compare(baseline, IfcModel.Open(reader));
            if (changed) Assert.Equal("Power", Assert.Single(Assert.Single(report.Modified).PropertyChanges).PropertyName);
            else Assert.Empty(report.Modified);
        }
    }

    [Fact]
    public void ImportCsv_ReplacesAPropertyOfAnotherKindInPlace()
    {
        var model = IfcModel.Create("Csv", IfcSchema.Ifc4);
        var element = model.AddExtrudedRectangle("Wall", 8, 4, 2, ifcType: "IFCWALL");
        element.GlobalId = "0123456789abcdefghijkl";
        var pset = element.GetOrCreatePropertySet("Pset_Test");
        pset.Properties.Add(new IfcPropertyListValue { Name = "Layers", Values = { IfcValue.FromInt(1) } });
        pset.Add("After", "kept");

        using var csv = new StringReader("GlobalId;Pset_Test.Layers\n0123456789abcdefghijkl;flat\n");
        model.ImportCsv(csv, ";");

        Assert.Equal(["Layers", "After"], pset.Properties.Select(p => p.Name));
        Assert.Equal("flat", pset.GetValue("Layers"));
        Assert.Equal("kept", pset.GetValue("After"));
    }

    [Fact]
    public void SetProperty_ReplacesAPropertyOfAnotherKindWithTheText()
    {
        var model = Opened(IfcSchema.Ifc4, "#9101=IFCPROPERTYLISTVALUE('Layers',$,(IFCINTEGER(1)),$);\n", 9101);
        IfcPatch.SetProperties(model, "IfcBuildingElementProxy", "Pset_Test", "Layers", "flat");

        var single = Assert.IsType<IfcPropertySingleValue>(Assert.Single(Properties(model)));
        Assert.Equal("flat", single.Value);
    }

    [Fact]
    public void Save_BoundsSharedComplexPropertyExpansionInIfc2x3Only()
    {
        var small = SharedGraph(5);
        IfcPatch.MigrateSchema(small, IfcSchema.Ifc2x3);
        var children = Read(small.ToStepString()).OfType("IFCCOMPLEXPROPERTY").SelectMany(e => e.GetRefList(3)).ToList();
        Assert.Equal(92, children.Count);
        Assert.Equal(children.Count, children.Distinct().Count());

        // Each root fits the budget on its own, but their combined expansion does not.
        var twoRoots = SharedGraph(13);
        IfcPatch.MigrateSchema(twoRoots, IfcSchema.Ifc2x3);
        Assert.Equal(16_382, Read(twoRoots.ToStepString()).OfType("IFCCOMPLEXPROPERTY").Count());

        var large = SharedGraph(15);
        var complex = Read(large.ToStepString()).OfType("IFCCOMPLEXPROPERTY").ToList();
        Assert.Equal(30, complex.Count);
        Assert.Equal(complex.Single(p => p.GetString(0) == "A14").GetRefList(3), complex.Single(p => p.GetString(0) == "B14").GetRefList(3));
        IfcPatch.MigrateSchema(large, IfcSchema.Ifc2x3);
        using var target = new StringWriter();
        target.Write("unchanged");
        var error = Assert.Throws<InvalidOperationException>(() => large.Save(target));
        Assert.Contains("IFC2X3", error.Message, StringComparison.Ordinal);
        Assert.Contains("expansion", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("unchanged", target.ToString());

        static IfcModel SharedGraph(int depth)
        {
            var model = IfcModel.Create("Shared branches", IfcSchema.Ifc4);
            IfcProperty[] level = [IfcPropertySingleValue.FromInt("Leaf", 1)];
            for (int i = 0; i < depth; i++)
            {
                var left = new IfcComplexProperty { Name = $"A{i}", UsageName = "Branch" };
                var right = new IfcComplexProperty { Name = $"B{i}", UsageName = "Branch" };
                left.Properties.AddRange(level);
                right.Properties.AddRange(level);
                level = [left, right];
            }
            NewSet(model).Properties.AddRange(level);
            return Reopened(model);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    public void Save_Ifc2x3WritesSharedShallowComplexPropertiesOnManyOccurrences(IfcSchema sourceSchema, bool extract)
    {
        const int wallCount = 2_000;
        const int childCount = 10;
        var model = IfcModel.Create("Shared property set", sourceSchema);
        var storey = model.AddStorey("Level");
        var set = new IfcPropertySet { Name = "Pset_Shared" };
        var root = new IfcComplexProperty { Name = "Root", UsageName = "Shared" };
        for (int i = 0; i < childCount; i++)
            root.Properties.Add(IfcPropertySingleValue.FromInt($"Child{i}", i));
        set.Properties.Add(root);
        for (int i = 0; i < wallCount; i++)
            storey.AddWall($"Wall {i}").PropertySets.Add(set);

        if (extract) model = IfcPatch.Extract(model, _ => true);
        if (sourceSchema == IfcSchema.Ifc4)
        {
            model = Reopened(model);
            IfcPatch.MigrateSchema(model, IfcSchema.Ifc2x3);
        }

        string step = model.ToStepString();
        var roots = Read(step).OfType("IFCCOMPLEXPROPERTY").ToList();
        Assert.Equal(wallCount, roots.Count);
        var childIds = new HashSet<int>();
        foreach (var record in roots)
        {
            var ids = record.GetRefList(3);
            Assert.Equal(childCount, ids.Count);
            Assert.All(ids, id => Assert.True(childIds.Add(id), $"Child #{id} has more than one complex parent."));
        }

        using var reader = new StringReader(step);
        var reopened = IfcModel.Open(reader);
        Assert.Equal(IfcSchema.Ifc2x3, reopened.Schema);
        Assert.Equal(wallCount, reopened.AllElements.Count());
        Assert.All(reopened.AllElements, wall =>
        {
            var reopenedSet = Assert.Single(wall.PropertySets, p => p.Name == set.Name);
            var complex = Assert.IsType<IfcComplexProperty>(Assert.Single(reopenedSet.Properties));
            Assert.Equal(root.Name, complex.Name);
            Assert.Equal(childCount, complex.Properties.Count);
            for (int i = 0; i < childCount; i++)
            {
                var child = Assert.IsType<IfcPropertySingleValue>(complex.Properties[i]);
                var original = (IfcPropertySingleValue)root.Properties[i];
                Assert.Equal((original.Name, original.Value), (child.Name, child.Value));
            }
        });
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void MergeAndExtract_KeepStructuredPropertiesOfSpacesAndGroups(IfcSchema schema)
    {
        var model = IfcModel.Create("Groups", schema);
        var element = model.AddExtrudedRectangle("Member", 8, 4, 2, ifcType: "IFCBUILDINGELEMENTPROXY");
        var layers = new IfcPropertyListValue { Name = "Layers", Values = { IfcValue.FromInt(1), IfcValue.FromInt(2) } };
        var shared = new IfcComplexProperty { Name = "Shared", UsageName = "Usage", Properties = { layers } };
        var room = model.AddSpace("Room", "101", grossFloorArea: 12);
        foreach (var set in new[]
        {
            element.GetOrCreatePropertySet("Pset_Element"),
            room.GetOrCreatePropertySet("Pset_Space"),
            model.AddGroup("Group", elements: [element]).GetOrCreatePropertySet("Pset_Group"),
            model.AddSystem("System", "PLUMBING", [element]).GetOrCreatePropertySet("Pset_System"),
            model.AddZone("Zone", "OCCUPANCY", [room]).GetOrCreatePropertySet("Pset_Zone"),
        })
            set.Properties.Add(shared);

        static IfcProperty[] Held(IfcModel model) => new[]
        {
            Assert.Single(model.AllElements).PropertySets,
            Assert.Single(model.AllSpaces).PropertySets,
            Assert.Single(model.Groups).PropertySets,
            Assert.Single(model.Systems).PropertySets,
            Assert.Single(model.Zones).PropertySets,
        }.Select(sets => Assert.Single(Assert.Single(sets, s => s.Name != "Qto_SpaceBaseQuantities").Properties)).ToArray();

        foreach (var copy in new[] { IfcPatch.Extract(model, _ => true), IfcPatch.Merge([model, IfcModel.Create("Empty", schema)]) })
        {
            var held = Held(copy);
            var copied = Assert.IsType<IfcComplexProperty>(held[0]);
            Assert.NotSame(shared, copied);
            Assert.NotSame(layers, Assert.Single(copied.Properties));
            Assert.All(held, property => Assert.Same(copied, property));
            Assert.All(Held(Reopened(copy)), property => Assert.Equal("Layers: 1; 2", property.ToString()));
        }
    }

    private static readonly string[] GroupTypes = ["IFCGROUP", "IFCSYSTEM", "IFCDISTRIBUTIONSYSTEM", "IFCZONE"];

    [Theory]
    [InlineData("group", "set")]
    [InlineData("group", "set many")]
    [InlineData("group", "csv")]
    [InlineData("system", "set")]
    [InlineData("system", "set many")]
    [InlineData("system", "csv")]
    [InlineData("zone", "set")]
    [InlineData("zone", "set many")]
    [InlineData("zone", "csv")]
    public void SetProperty_LeavesASetThatTheFileAlsoGivesAGroup(string kind, string how)
    {
        var model = IfcModel.Create("Shared", IfcSchema.Ifc4);
        var element = model.AddExtrudedRectangle("Member", 8, 4, 2, ifcType: "IFCBUILDINGELEMENTPROXY");
        element.GetOrCreatePropertySet("Pset_Shared").Properties.Add(
            new IfcPropertyEnumeratedValue { Name = "Value", Values = { IfcValue.FromText("Original") } });
        IfcGroup holder = kind switch
        {
            "group" => model.AddGroup("Holder", elements: [element]),
            "system" => model.AddSystem("Holder", "PLUMBING", [element]),
            _ => model.AddZone("Holder", "OCCUPANCY", [model.AddSpace("Room", "101")]),
        };

        // One relation gives the set to the element and to the group, system or zone
        string step = model.ToStepString();
        var file = Read(step);
        var relation = Assert.Single(file.OfType("IFCRELDEFINESBYPROPERTIES"), r => r.GetRaw(5) ==
            StepWriter.Ref(Assert.Single(file.OfType("IFCPROPERTYSET"), s => s.GetString(2) == "Pset_Shared").Id));
        var written = Assert.Single(GroupTypes.SelectMany(file.OfType));
        string objects = relation.GetRaw(4)!;
        step = step.Replace(relation.RawArgs,
            relation.RawArgs.Replace(objects, $"{objects[..^1]},{StepWriter.Ref(written.Id)})", StringComparison.Ordinal),
            StringComparison.Ordinal);
        using var reader = new StringReader(step);
        var opened = IfcModel.Open(reader);
        var held = Assert.Single(opened.Groups.Concat(opened.Systems).Concat(opened.Zones));
        Assert.Equal(holder.Name, held.Name);
        var edited = Assert.Single(opened.AllElements);
        Assert.Same(Assert.Single(edited.PropertySets), Assert.Single(held.PropertySets));

        if (how == "set") Assert.Equal(1, IfcPatch.SetProperties(opened, "IfcBuildingElementProxy", "Pset_Shared", "Value", "Edited"));
        else if (how == "set many") Assert.Equal(1, IfcPatch.SetProperties(opened, "IfcBuildingElementProxy", "Pset_Shared",
            new Dictionary<string, string> { ["Value"] = "Edited" }));
        else
        {
            using var csv = new StringReader($"Id;Pset_Shared.Value\n{edited.Id};Edited\n");
            Assert.Equal((1, 1), opened.ImportCsv(csv, ";"));
        }

        Assert.Equal("Edited", Assert.Single(edited.PropertySets).GetValue("Value"));
        Assert.Equal("Original", Assert.IsType<IfcPropertyEnumeratedValue>(Assert.Single(held.PropertySets).Find("Value")).ToString());
    }
}
