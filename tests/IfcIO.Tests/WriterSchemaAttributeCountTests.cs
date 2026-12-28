using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

// Each entity the writer emits has the number of attributes its schema declares (IFC2X3 TC1 and IFC4 ADD2 TC1, as
// IfcOpenShell lists them); -1 marks an entity the schema does not have. Other readers reject or misread an entity
// with one attribute too many or too few.
public class WriterSchemaAttributeCountTests
{
    private static readonly Dictionary<string, (int Ifc2x3, int Ifc4)> AttributeCounts = new(StringComparer.Ordinal)
    {
        ["IFCAPPLICATION"] = (4, 4),
        ["IFCAXIS2PLACEMENT2D"] = (2, 2),
        ["IFCAXIS2PLACEMENT3D"] = (3, 3),
        ["IFCBEAM"] = (8, 9),
        ["IFCBUILDING"] = (12, 12),
        ["IFCBUILDINGELEMENTPROXY"] = (9, 9),
        ["IFCBUILDINGSTOREY"] = (10, 10),
        ["IFCCARTESIANPOINT"] = (1, 1),
        ["IFCCARTESIANPOINTLIST3D"] = (-1, 1),
        ["IFCCIRCLEPROFILEDEF"] = (4, 4),
        ["IFCCOLOURRGB"] = (4, 4),
        ["IFCCOLUMN"] = (8, 9),
        ["IFCCONVERSIONBASEDUNIT"] = (4, 4),
        ["IFCDIMENSIONALEXPONENTS"] = (7, 7),
        ["IFCDIRECTION"] = (1, 1),
        ["IFCDISTRIBUTIONSYSTEM"] = (-1, 7),
        ["IFCDOOR"] = (10, 13),
        ["IFCDUCTSEGMENT"] = (-1, 9),
        ["IFCELEMENTQUANTITY"] = (6, 6),
        ["IFCEXTRUDEDAREASOLID"] = (4, 4),
        ["IFCFACE"] = (1, 1),
        ["IFCFACEOUTERBOUND"] = (2, 2),
        ["IFCFLOWSEGMENT"] = (8, 8),
        ["IFCFOOTING"] = (9, 9),
        ["IFCGEOMETRICREPRESENTATIONCONTEXT"] = (6, 6),
        ["IFCGEOMETRICREPRESENTATIONSUBCONTEXT"] = (10, 10),
        ["IFCGROUP"] = (5, 5),
        ["IFCLOCALPLACEMENT"] = (2, 2),
        ["IFCMATERIAL"] = (1, 3),
        ["IFCMATERIALDEFINITIONREPRESENTATION"] = (4, 4),
        ["IFCMATERIALLAYER"] = (3, 7),
        ["IFCMATERIALLAYERSET"] = (2, 3),
        ["IFCMATERIALLAYERSETUSAGE"] = (4, 5),
        ["IFCMEASUREWITHUNIT"] = (2, 2),
        ["IFCMEMBER"] = (8, 9),
        ["IFCOPENINGELEMENT"] = (8, 9),
        ["IFCOPENSHELL"] = (1, 1),
        ["IFCORGANIZATION"] = (5, 5),
        ["IFCOWNERHISTORY"] = (8, 8),
        ["IFCPERSON"] = (8, 8),
        ["IFCPERSONANDORGANIZATION"] = (3, 3),
        ["IFCPIPESEGMENT"] = (-1, 9),
        ["IFCPOLYLOOP"] = (1, 1),
        ["IFCPRESENTATIONSTYLEASSIGNMENT"] = (1, 1),
        ["IFCPRODUCTDEFINITIONSHAPE"] = (3, 3),
        ["IFCPROJECT"] = (9, 9),
        ["IFCPROPERTYSET"] = (5, 5),
        ["IFCPROPERTYSINGLEVALUE"] = (4, 4),
        ["IFCQUANTITYAREA"] = (4, 5),
        ["IFCQUANTITYCOUNT"] = (4, 5),
        ["IFCQUANTITYLENGTH"] = (4, 5),
        ["IFCQUANTITYVOLUME"] = (4, 5),
        ["IFCQUANTITYWEIGHT"] = (4, 5),
        ["IFCRAILING"] = (9, 9),
        ["IFCRECTANGLEPROFILEDEF"] = (5, 5),
        ["IFCREINFORCINGBAR"] = (14, 14),
        ["IFCRELAGGREGATES"] = (6, 6),
        ["IFCRELASSIGNSTOGROUP"] = (7, 7),
        ["IFCRELASSOCIATESMATERIAL"] = (6, 6),
        ["IFCRELCONTAINEDINSPATIALSTRUCTURE"] = (6, 6),
        ["IFCRELDEFINESBYPROPERTIES"] = (6, 6),
        ["IFCRELFILLSELEMENT"] = (6, 6),
        ["IFCRELVOIDSELEMENT"] = (6, 6),
        ["IFCROOF"] = (9, 9),
        ["IFCSHAPEREPRESENTATION"] = (4, 4),
        ["IFCSHELLBASEDSURFACEMODEL"] = (1, 1),
        ["IFCSITE"] = (14, 14),
        ["IFCSIUNIT"] = (4, 4),
        ["IFCSLAB"] = (9, 9),
        ["IFCSPACE"] = (11, 11),
        ["IFCSTAIR"] = (9, 9),
        ["IFCSTYLEDITEM"] = (3, 3),
        ["IFCSTYLEDREPRESENTATION"] = (4, 4),
        ["IFCSURFACESTYLE"] = (3, 3),
        ["IFCSURFACESTYLESHADING"] = (1, 2),
        ["IFCSYSTEM"] = (5, 5),
        ["IFCTRIANGULATEDFACESET"] = (-1, 5),
        ["IFCUNITASSIGNMENT"] = (1, 1),
        ["IFCWALL"] = (8, 9),
        ["IFCWINDOW"] = (10, 13),
        ["IFCZONE"] = (5, 6),
    };

    private static IfcModel Model(IfcSchema schema, bool tessellation)
    {
        var model = IfcModel.Create("Counts", schema);
        model.UseTessellationInIfc4 = tessellation;
        var material = new IfcMaterial { Name = "Concrete", R = 0.5, G = 0.5, B = 0.5 };
        string[] types =
        [
            "IFCWALL", "IFCSLAB", "IFCCOLUMN", "IFCBEAM", "IFCREINFORCINGBAR", "IFCWINDOW", "IFCDOOR", "IFCFOOTING",
            "IFCRAILING", "IFCSTAIR", "IFCROOF", "IFCPIPESEGMENT", "IFCDUCTSEGMENT", "IFCOPENINGELEMENT", "IFCMEMBER",
        ];
        var elements = new List<IfcElement>();
        double x = 0;
        foreach (string type in types)
        {
            var element = model.AddExtrudedRectangle(type, 1, 0.3, 3, position: new IfcVector3(x += 2, 0, 0), material: material, ifcType: type);
            var pset = element.GetOrCreatePropertySet("Pset_Counts");
            pset.Add("Text", "a");
            pset.Add("Int", 3);
            pset.Add("Real", 2.5);
            pset.Add("Bool", true);
            var qset = new IfcQuantitySet("Qto_Counts");
            qset.AddLength("L", 1);
            qset.AddArea("A", 2);
            qset.AddVolume("V", 3);
            qset.AddCount("C", 4);
            qset.AddWeight("W", 5);
            element.QuantitySets.Add(qset);
            elements.Add(element);
        }

        var door = model.AddExtrudedRectangle("Door", 0.9, 0.3, 2.1, ifcType: "IFCDOOR");
        model.AddOpening(elements[0], "Opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(1, 0.5), 2.2), filling: door);
        model.AddExtrudedCircle("Round column", 0.2, 3, ifcType: "IFCCOLUMN");
        model.AddMesh("Mesh", [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0), new(0, 0, 1)], [0, 1, 2, 0, 1, 3, 0, 2, 3, 1, 2, 3], ifcType: "IFCBUILDINGELEMENTPROXY");
        var space = model.AddSpace("Room", "101", "Room 101", 20, 3);
        model.AddZone("Zone", "Office", [space]);
        model.AddSystem("System", "HVAC", elements.Take(2));
        model.AddGroup("Group", "Grouped", elements.Skip(2).Take(2));
        var layers = model.AddMaterialLayerSet("Wall layers");
        layers.AddLayer(material, 0.2, name: "Core");
        layers.AddLayer(new IfcMaterial { Name = "Insulation" }, 0.1);
        elements[0].MaterialLayerSet = new IfcMaterialLayerSetUsage(layers);
        return model;
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Save_WritesTheAttributesTheSchemaDeclares(IfcSchema schema, bool tessellation)
    {
        using var text = new StringReader(Model(schema, tessellation).ToStepString());
        var step = StepReader.Read(text);
        var wrong = new List<string>();
        foreach (var entity in step.Entities.Values)
        {
            Assert.True(AttributeCounts.TryGetValue(entity.Type, out var counts), $"{entity.Type} has no expected count");
            int expected = schema == IfcSchema.Ifc4 ? counts.Ifc4 : counts.Ifc2x3;
            if (entity.Arguments.Count != expected) wrong.Add($"#{entity.Id}={entity.Type} has {entity.Arguments.Count}, {schema} declares {(expected < 0 ? "no such entity" : expected.ToString(System.Globalization.CultureInfo.InvariantCulture))}");
        }

        Assert.Empty(wrong.Distinct());
        Assert.Contains(step.Entities.Values, e => e.Type == "IFCZONE");

        // The classes this writer picks where a schema has no other: IFC2X3 has no pipe or duct segment and no
        // distribution system, and IFC4 takes a surface style directly
        var types = step.Entities.Values.Select(e => e.Type).ToHashSet(StringComparer.Ordinal);
        if (schema == IfcSchema.Ifc4)
        {
            Assert.Contains("IFCPIPESEGMENT", types);
            Assert.Contains("IFCDISTRIBUTIONSYSTEM", types);
            Assert.DoesNotContain("IFCPRESENTATIONSTYLEASSIGNMENT", types);
        }
        else
        {
            Assert.Contains("IFCFLOWSEGMENT", types);
            Assert.Contains("IFCSYSTEM", types);
            Assert.DoesNotContain("IFCPIPESEGMENT", types);
            Assert.DoesNotContain("IFCDUCTSEGMENT", types);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCFLOWSEGMENT")]
    [InlineData(IfcSchema.Ifc4, "IFCPIPESEGMENT")]
    public void SaveOpenSave_KeepsAPipeSegmentClass(IfcSchema schema, string written)
    {
        var model = IfcModel.Create("Segments", schema);
        model.AddExtrudedCircle("Pipe", 0.05, 2, ifcType: "IFCPIPESEGMENT");
        string first = model.ToStepString();
        Assert.Contains($"={written}(", first, StringComparison.Ordinal);

        using var reader = new StringReader(first);
        var reopened = IfcModel.Open(reader);
        string second = reopened.ToStepString();
        Assert.Contains($"={written}(", second, StringComparison.Ordinal);
        Assert.DoesNotContain("=IFCBUILDINGELEMENTPROXY(", second, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_WritesTheSpaceCompositionBeforeInteriorOrExterior(IfcSchema schema)
    {
        using var text = new StringReader(Model(schema, false).ToStepString());
        var step = StepReader.Read(text);
        var space = Assert.Single(step.Entities.Values, e => e.Type == "IFCSPACE");
        Assert.Equal(".ELEMENT.", space.Arguments[8]);
        Assert.Equal(".INTERNAL.", space.Arguments[9]);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, IfcInternalOrExternal.Internal, ".INTERNAL.")]
    [InlineData(IfcSchema.Ifc2x3, IfcInternalOrExternal.External, ".EXTERNAL.")]
    [InlineData(IfcSchema.Ifc2x3, IfcInternalOrExternal.NotDefined, ".NOTDEFINED.")]
    [InlineData(IfcSchema.Ifc4, IfcInternalOrExternal.Internal, ".INTERNAL.")]
    [InlineData(IfcSchema.Ifc4, IfcInternalOrExternal.External, ".EXTERNAL.")]
    [InlineData(IfcSchema.Ifc4, IfcInternalOrExternal.NotDefined, ".NOTDEFINED.")]
    public void SaveAndOpen_KeepTheSpaceClassification(IfcSchema schema, IfcInternalOrExternal value, string written)
    {
        var model = IfcModel.Create("Spaces", schema);
        model.AddSpace("Terrace").InteriorOrExteriorSpace = value;
        string first = model.ToStepString();
        Assert.Contains($",.ELEMENT.,{written},", first, StringComparison.Ordinal);

        using var reader = new StringReader(first);
        var reopened = IfcModel.Open(reader);
        Assert.Equal(value, Assert.Single(reopened.Storeys.SelectMany(s => s.Spaces)).InteriorOrExteriorSpace);
        Assert.Contains($",.ELEMENT.,{written},", reopened.ToStepString(), StringComparison.Ordinal);
    }

    // A space saved with its composition and classification arguments given as the file has them
    private static IfcModel OpenSpace(IfcSchema schema, string composition, string classification)
    {
        var model = IfcModel.Create("Spaces", schema);
        model.AddSpace("Terrace");
        string text = model.ToStepString();
        Assert.Contains(",.ELEMENT.,.INTERNAL.,", text, StringComparison.Ordinal);
        using var reader = new StringReader(text.Replace(",.ELEMENT.,.INTERNAL.,", $",{composition},{classification},", StringComparison.Ordinal));
        return IfcModel.Open(reader);
    }

    // Earlier IfcIO versions wrote the classification before the composition
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, ".INTERNAL.", IfcInternalOrExternal.Internal)]
    [InlineData(IfcSchema.Ifc2x3, ".EXTERNAL.", IfcInternalOrExternal.External)]
    [InlineData(IfcSchema.Ifc4, ".INTERNAL.", IfcInternalOrExternal.Internal)]
    [InlineData(IfcSchema.Ifc4, ".EXTERNAL.", IfcInternalOrExternal.External)]
    public void Open_ReadsTheClassificationOfSpacesFromEarlierIfcIOVersions(IfcSchema schema, string written, IfcInternalOrExternal value)
    {
        var reopened = OpenSpace(schema, written, ".ELEMENT.");
        Assert.Equal(value, Assert.Single(reopened.Storeys.SelectMany(s => s.Spaces)).InteriorOrExteriorSpace);
        Assert.Contains($",.ELEMENT.,{written},", reopened.ToStepString(), StringComparison.Ordinal);
    }

    // An IFC4 space keeps a type the three classifications cannot express, an omitted one included, until it is changed
    [Theory]
    [InlineData("$", IfcInternalOrExternal.NotDefined)]
    [InlineData(".GFA.", IfcInternalOrExternal.NotDefined)]
    [InlineData(".PARKING.", IfcInternalOrExternal.NotDefined)]
    [InlineData(".NOTDEFINED.", IfcInternalOrExternal.NotDefined)]
    [InlineData(".EXTERNAL.", IfcInternalOrExternal.External)]
    public void SaveAndOpen_KeepAnIfc4SpaceType(string written, IfcInternalOrExternal value)
    {
        var reopened = OpenSpace(IfcSchema.Ifc4, ".ELEMENT.", written);
        var space = Assert.Single(reopened.Storeys.SelectMany(s => s.Spaces));
        Assert.Equal(value, space.InteriorOrExteriorSpace);
        Assert.Contains($",.ELEMENT.,{written},", reopened.ToStepString(), StringComparison.Ordinal);

        space.InteriorOrExteriorSpace = IfcInternalOrExternal.Internal;
        Assert.Contains(",.ELEMENT.,.INTERNAL.,", reopened.ToStepString(), StringComparison.Ordinal);
    }

    // Setting the classification replaces the type read, even when the value set is the one read
    [Theory]
    [InlineData(".GFA.", IfcInternalOrExternal.NotDefined, ".NOTDEFINED.")]
    [InlineData("$", IfcInternalOrExternal.NotDefined, ".NOTDEFINED.")]
    [InlineData(".GFA.", IfcInternalOrExternal.External, ".EXTERNAL.")]
    public void Save_WritesAClassificationThatWasSet(string written, IfcInternalOrExternal value, string saved)
    {
        var reopened = OpenSpace(IfcSchema.Ifc4, ".ELEMENT.", written);
        var space = Assert.Single(reopened.Storeys.SelectMany(s => s.Spaces));
        space.InteriorOrExteriorSpace = value;
        Assert.Contains($",.ELEMENT.,{saved},", reopened.ToStepString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Save_WritesTheClassificationAfterItIsChangedAndSetBack()
    {
        var reopened = OpenSpace(IfcSchema.Ifc4, ".ELEMENT.", ".GFA.");
        var space = Assert.Single(reopened.Storeys.SelectMany(s => s.Spaces));
        space.InteriorOrExteriorSpace = IfcInternalOrExternal.External;
        Assert.Contains(",.ELEMENT.,.EXTERNAL.,", reopened.ToStepString(), StringComparison.Ordinal);

        space.InteriorOrExteriorSpace = IfcInternalOrExternal.NotDefined;
        Assert.Contains(",.ELEMENT.,.NOTDEFINED.,", reopened.ToStepString(), StringComparison.Ordinal);
    }

    // A value IfcSpaceTypeEnum does not declare, or a reference, is not written again
    [Theory]
    [InlineData(".WRONG.")]
    [InlineData("#5")]
    [InlineData(".USERDEFINED.")]
    public void Save_WritesAnUndeclaredIfc4SpaceTypeAsNotDefined(string written)
    {
        var reopened = OpenSpace(IfcSchema.Ifc4, ".ELEMENT.", written);
        Assert.Equal(IfcInternalOrExternal.NotDefined, Assert.Single(reopened.Storeys.SelectMany(s => s.Spaces)).InteriorOrExteriorSpace);
        string saved = reopened.ToStepString();
        Assert.Contains(",.ELEMENT.,.NOTDEFINED.,", saved, StringComparison.Ordinal);
        Assert.DoesNotContain($",.ELEMENT.,{written},", saved, StringComparison.Ordinal);
    }

    [Fact]
    public void SaveAndOpen_KeepAUserDefinedIfc4SpaceTypeWithItsName()
    {
        var model = IfcModel.Create("Spaces", IfcSchema.Ifc4);
        model.AddSpace("Lab");
        string text = model.ToStepString();
        int start = text.IndexOf("=IFCSPACE(", StringComparison.Ordinal);
        string line = text[start..text.IndexOf('\n', start)];
        var args = line.Split(',');
        args[4] = "'Laboratory'";
        string edited = text.Replace(line, string.Join(',', args).Replace(",.ELEMENT.,.INTERNAL.,", ",.ELEMENT.,.USERDEFINED.,", StringComparison.Ordinal), StringComparison.Ordinal);
        using var reader = new StringReader(edited);
        var reopened = IfcModel.Open(reader);
        string saved = reopened.ToStepString();
        Assert.Contains(",'Laboratory',", saved, StringComparison.Ordinal);
        Assert.Contains(",.ELEMENT.,.USERDEFINED.,", saved, StringComparison.Ordinal);
    }

    // A user-defined space type keeps an ObjectType that is one STEP string, empty or not, with only token separators
    // around it and every escape decoding to Unicode; a reference, a number or two strings are not a label
    [Theory]
    [InlineData("''", "")]
    [InlineData("'#24'", "#24")]
    [InlineData("'Lab''s Office'", "Lab's Office")]
    [InlineData(@"'\S\' 4'", "\u00A7 4")] // the apostrophe after \S\ does not end the string
    [InlineData("#24", null)]
    [InlineData("42", null)]
    [InlineData("'Lab' 'Office'", null)]
    [InlineData(@"'Lab'\N\", "Lab")] // print control directives and spaces after the literal separate tokens
    [InlineData(@"'Lab' \N\", "Lab")]
    [InlineData(@"'Lab'\F\ ", "Lab")]
    [InlineData(@"'\X2\00E9\X0\'", "\u00E9")]
    [InlineData(@"'\X2\00E9\N\0062\X0\'", "\u00E9b")]
    [InlineData(@"'\X2\D83D\F\DE00\X0\'", "\U0001F600")]
    [InlineData(@"'\X4\0001\N\F600\F\00000062\X0\'", "\U0001F600b")]
    [InlineData(@"'\X2\00E9\N\00ZZ\X0\'", null)]
    [InlineData(@"'\X2\00E9\F\062\X0\'", null)]
    [InlineData(@"'\X2\\N\\X0\'", null)]
    [InlineData(@"'\X4\0001F600\N\000D800\X0\'", null)]
    [InlineData(@"'\X2\FFFD\X0\'", "\uFFFD")] // a genuine replacement character
    [InlineData(@"'\X2\D83DDE00\X0\'", "\U0001F600")] // a surrogate pair, as earlier writers gave it
    [InlineData(@"'\X4\0001F600\X0\'", "\U0001F600")]
    [InlineData(@"'a\\b'", @"a\b")]
    [InlineData(@"'\X2\00ZZ\X0\'", null)] // not hexadecimal digits
    [InlineData(@"'\X2\00E\X0\'", null)] // not a whole group of four
    [InlineData(@"'\X2\D800\X0\'", null)] // a lone surrogate
    [InlineData(@"'\X4\00110000\X0\'", null)] // above U+10FFFF
    [InlineData(@"'\X\G1'", null)]
    [InlineData(@"'\PC\\S\&'", "\u0124")] // ISO 8859-3 byte A6
    [InlineData(@"'\X2\F7F5\X0\'", "\uF7F5")] // a private-use character encoded directly
    [InlineData(@"'\PC\\S\%'", null)] // ISO 8859-3 leaves byte A5 unassigned
    [InlineData(@"'\PH\\S\!'", null)] // ISO 8859-8 leaves byte A1 unassigned
    [InlineData(@"'A\PH\\S\}B'", null)] // byte FD was unassigned in the older Hebrew table
    [InlineData(@"'\PH\\S\/'", "\u203E")]
    [InlineData(@"'\PG\\S\$'", null)]
    [InlineData(@"'\PG\\S\$'", null, "3;1")]
    [InlineData(@"'\PG\\S\$'", null, @"3;\F\1")] // the level is 3;1 once decoded
    [InlineData(@"'A\PH\\S\}B'", "A\u200EB", "3;1")] // ISO 8859-8:1999 gives byte FD U+200E
    [InlineData(@"'\PH\\S\/'", "\u00AF", "3;1")]
    [InlineData(@"'\PG\\S\!\S\""'", "\u2018\u2019", "3;1")] // the corrected 1987 Greek table for A1 and A2
    [InlineData(@"'\PG\\S\!\S\""'", "\u2018\u2019", "2;1")]
    [InlineData(@"'A\PH\\S\}B'", "A\u200EB", "4;1")]
    [InlineData(@"'\PH\\S\/'", "\u00AF", "4;1")]
    [InlineData(@"'\PG\\S\$'", "\u20AC", "4;1")]
    [InlineData("'La\tb'", "Lab")] // a raw tab is ignored like a line break
    [InlineData(@"'La\X\09b'", "La\tb")] // an encoded one belongs to the label
    [InlineData(@"'Lab\Office'", null)] // a backslash that starts no directive
    public void SaveAndOpen_KeepAUserDefinedIfc4SpaceTypeOnlyWithAStringLabel(string objectType, string? label, string implementationLevel = "2;1")
    {
        string saved = SaveUserDefinedSpace(objectType, implementationLevel);
        using var reader = new StringReader(saved);
        var space = Assert.Single(StepReader.Read(reader).Entities.Values, e => e.Type == "IFCSPACE");
        if (label is not null)
        {
            Assert.Equal(label, space.GetString(4));
            Assert.Equal(".USERDEFINED.", space.Arguments[9]);
        }
        else
        {
            Assert.Equal(("$", ".NOTDEFINED."), (space.Arguments[4], space.Arguments[9]));
        }
    }


    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "2;1", "\\X2\\203E\\X0\\", "A\u203EB")]
    [InlineData(IfcSchema.Ifc2x3, "4;1", "\\X\\AF", "A\u00AFB")]
    [InlineData(IfcSchema.Ifc4, "2;1", "\\X2\\203E\\X0\\", "A\u203EB")]
    [InlineData(IfcSchema.Ifc4, "4;1", "\\X\\AF", "A\u00AFB")]
    [InlineData(IfcSchema.Ifc4, "3;1", "\\X\\AF", "A\u00AFB")]
    [InlineData(IfcSchema.Ifc2x3, "3;1", "\\X\\AF", "A\u00AFB")]
    [InlineData(IfcSchema.Ifc2x3, @"2;\N\1", "\\X2\\203E\\X0\\", "A\u203EB")]
    [InlineData(IfcSchema.Ifc4, @"2;\N\1", "\\X2\\203E\\X0\\", "A\u203EB")]
    [InlineData(IfcSchema.Ifc2x3, @"\X\32;1", "\\X2\\203E\\X0\\", "A\u203EB")]
    [InlineData(IfcSchema.Ifc4, @"\X\32;1", "\\X2\\203E\\X0\\", "A\u203EB")]
    public void SaveAndOpen_DecodesWallNamesUsingTheDeclaredStepEdition(IfcSchema schema, string level, string unicode, string expected)
    {
        var model = IfcModel.Create("Walls", schema);
        var storey = model.AddStorey("Storey", 0);
        storey.AddWall("Shifted");
        storey.AddWall("Explicit");
        string source = model.ToStepString()
            .Replace("'),'2;1');", $"'),'{level}');", StringComparison.Ordinal)
            .Replace("'Shifted'", @"'A\PH\\S\/B'", StringComparison.Ordinal)
            .Replace("'Explicit'", $"'A{unicode}B'", StringComparison.Ordinal);
        using var reader = new StringReader(source);
        var opened = IfcModel.Open(reader);
        using var saved = new StringReader(opened.ToStepString());
        var reopened = IfcModel.Open(saved);
        Assert.Collection(reopened.AllElements, wall => Assert.Equal(expected, wall.Name), wall => Assert.Equal(expected, wall.Name));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, @"\N\FILE_DESCRIPTION", ")")]
    [InlineData(IfcSchema.Ifc2x3, @"FILE_DESCRIPTION\N\", ")")]
    [InlineData(IfcSchema.Ifc2x3, "FILE_DESCRIPTION", @")\F\")]
    [InlineData(IfcSchema.Ifc4, @"\N\FILE_DESCRIPTION", ")")]
    [InlineData(IfcSchema.Ifc4, @"FILE_DESCRIPTION\N\", ")")]
    [InlineData(IfcSchema.Ifc4, "FILE_DESCRIPTION", @")\F\")]
    public void SaveAndOpen_AcceptsPrintSeparatorsAroundFileDescription(IfcSchema schema, string keyword, string end)
    {
        var model = IfcModel.Create("Walls", schema);
        model.AddStorey("Storey", 0).AddWall("Shifted");
        string source = model.ToStepString()
            .Replace("FILE_DESCRIPTION(", keyword + "(", StringComparison.Ordinal)
            .Replace("'2;1');", "'2;1'" + end + ";", StringComparison.Ordinal)
            .Replace("'Shifted'", @"'A\PH\\S\/B'", StringComparison.Ordinal);

        using var header = new StringReader(source);
        Assert.Equal("2;1", StepReader.Read(header).ImplementationLevel);
        using var reader = new StringReader(source);
        using var saved = new StringReader(IfcModel.Open(reader).ToStepString());
        Assert.Equal("A\u203EB", Assert.Single(IfcModel.Open(saved).AllElements).Name);
    }

    // IfcLabel is STRING(255), counted in characters rather than in escape sequences or UTF-16 units
    [Theory]
    [InlineData("a", 255, true)]
    [InlineData("a", 256, false)]
    [InlineData("'", 255, true)]
    [InlineData("\U0001F600", 255, true)]
    [InlineData("\U0001F600", 256, false)]
    public void SaveAndOpen_KeepAUserDefinedIfc4SpaceTypeOnlyWithALabelOfUpTo255Characters(string character, int count, bool kept)
    {
        string objectType = StepWriter.Str(string.Concat(Enumerable.Repeat(character, count)));
        string saved = SaveUserDefinedSpace(objectType);
        Assert.Equal(kept, saved.Contains($",{objectType},", StringComparison.Ordinal));
        Assert.Contains(kept ? ",.ELEMENT.,.USERDEFINED.," : ",.ELEMENT.,.NOTDEFINED.,", saved, StringComparison.Ordinal);
    }

    // Saves a new IFC4 space, makes it user-defined with the given ObjectType argument, opens it and saves it again
    private static string SaveUserDefinedSpace(string objectType, string implementationLevel = "2;1")
    {
        var model = IfcModel.Create("Spaces", IfcSchema.Ifc4);
        model.AddSpace("Lab");
        string text = model.ToStepString().Replace("'),'2;1');", $"'),'{implementationLevel}');", StringComparison.Ordinal);
        int start = text.IndexOf("=IFCSPACE(", StringComparison.Ordinal);
        string line = text[start..text.IndexOf('\n', start)];
        var args = line.Split(',');
        args[4] = objectType;
        string edited = text.Replace(line, string.Join(',', args).Replace(",.ELEMENT.,.INTERNAL.,", ",.ELEMENT.,.USERDEFINED.,", StringComparison.Ordinal), StringComparison.Ordinal);
        using var reader = new StringReader(edited);
        return IfcModel.Open(reader).ToStepString();
    }

    // The print control directives \N\ and \F\ around an enumeration or an omitted value only separate tokens
    [Theory]
    [InlineData(IfcSchema.Ifc4, ".ELEMENT.", @".EXTERNAL.\N\", IfcInternalOrExternal.External, ".EXTERNAL.")]
    [InlineData(IfcSchema.Ifc4, ".ELEMENT.", @"\F\ .EXTERNAL.", IfcInternalOrExternal.External, ".EXTERNAL.")]
    [InlineData(IfcSchema.Ifc4, ".ELEMENT.", @"$\F\", IfcInternalOrExternal.NotDefined, "$")]
    [InlineData(IfcSchema.Ifc4, @".ELEMENT.\N\", ".GFA.", IfcInternalOrExternal.NotDefined, ".GFA.")]
    [InlineData(IfcSchema.Ifc2x3, @".ELEMENT.\N\", @".EXTERNAL.\F\", IfcInternalOrExternal.External, ".EXTERNAL.")]
    [InlineData(IfcSchema.Ifc4, @"\N\.EXTERNAL.", ".ELEMENT.", IfcInternalOrExternal.External, ".EXTERNAL.")] // an earlier IfcIO version's order
    public void SaveAndOpen_ReadSpaceEnumerationsBetweenPrintControlDirectives(IfcSchema schema, string composition, string classification, IfcInternalOrExternal value, string saved)
    {
        var reopened = OpenSpace(schema, composition, classification);
        Assert.Equal(value, Assert.Single(reopened.Storeys.SelectMany(s => s.Spaces)).InteriorOrExteriorSpace);
        Assert.Contains($",.ELEMENT.,{saved},", reopened.ToStepString(), StringComparison.Ordinal);
    }

    // A raw control character inside a token is ignored, so the token reads whole
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void SaveAndOpen_ReadSpaceEnumerationsSplitByARawTab(IfcSchema schema)
    {
        var reopened = OpenSpace(schema, ".ELE\tMENT.", ".EXTER\tNAL.");
        Assert.Equal(IfcInternalOrExternal.External, Assert.Single(reopened.Storeys.SelectMany(s => s.Spaces)).InteriorOrExteriorSpace);
        Assert.Contains(",.ELEMENT.,.EXTERNAL.,", reopened.ToStepString(), StringComparison.Ordinal);
    }

    // A directive inside a token does not join its parts
    [Fact]
    public void Open_DoesNotJoinAnEnumerationSplitByAPrintControlDirective()
    {
        var reopened = OpenSpace(IfcSchema.Ifc4, ".ELEMENT.", @".EXT\N\ERNAL.");
        Assert.Equal(IfcInternalOrExternal.NotDefined, Assert.Single(reopened.Storeys.SelectMany(s => s.Spaces)).InteriorOrExteriorSpace);
        Assert.Contains(",.ELEMENT.,.NOTDEFINED.,", reopened.ToStepString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Save_WritesAnIfc4SpaceTypeAsTheIfc2x3Classification()
    {
        var reopened = OpenSpace(IfcSchema.Ifc4, ".ELEMENT.", ".GFA.");
        reopened.Schema = IfcSchema.Ifc2x3;
        Assert.Contains(",.ELEMENT.,.NOTDEFINED.,", reopened.ToStepString(), StringComparison.Ordinal);
    }
}
