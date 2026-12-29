using System.Xml.Linq;
using IfcIO.Core;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class TypeProductRoundTripTests
{
    [Theory]
    [InlineData("Description", "Occurrence description", "Catalogue description")]
    [InlineData("ObjectType", "Occurrence label", "Catalogue name")]
    public void TypedWallUsesOccurrenceAttributesInSelectorsAndIds(string attribute, string occurrence, string catalogue)
    {
        string source = Fixture("#20=IFCWALLTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Catalogue name','Catalogue description',$,$,$,$,$,.SOLIDWALL.);")
            .Replace("'Wall',$,$,#7,$,$,.SOLIDWALL.", "'Wall','Occurrence description' \\N\\ ,'Occurrence label' \\F\\ ,#7,$,$,$");

        bool PassesIds(IfcModel model, string expected) => model.ValidateIds(XDocument.Parse($"""
            <ids xmlns="http://standards.buildingsmart.org/IDS">
              <specifications><specification name="Wall attribute">
                <applicability><entity><name><simpleValue>IFCWALL</simpleValue></name></entity></applicability>
                <requirements><attribute>
                  <name><simpleValue>{attribute}</simpleValue></name>
                  <value><simpleValue>{expected}</simpleValue></value>
                </attribute></requirements>
              </specification></specifications>
            </ids>
            """)).IsPassed;

        for (int i = 0; i < 2; i++)
        {
            var model = IfcModel.Open(new StringReader(source));
            var wall = Assert.Single(model.AllElements);
            Assert.Equal("Catalogue name", wall.TypeProduct?.Name);
            Assert.False(PassesIds(model, catalogue));
            Assert.True(PassesIds(model, occurrence));
            Assert.Empty(model.Select($"IfcWall[{attribute}='{catalogue}']"));
            Assert.Same(wall, Assert.Single(model.Select($"IfcWall[{attribute}='{occurrence}']")));
            source = model.ToStepString();
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, IfcSchema.Ifc4)]
    [InlineData(IfcSchema.Ifc4, IfcSchema.Ifc2x3)]
    public void MigrateSchema_KeepsCompatibleTypePropertyDatatypesAndUnits(IfcSchema from, IfcSchema to)
    {
        var authored = IfcModel.Create("Types", from);
        authored.GetOrCreateType("Wall type", "IFCWALLTYPE").GetOrCreatePropertySet("Pset_Example").Add("Rating", "EI60");
        string source = authored.ToStepString().Replace("IFCTEXT('EI60')", "IFCLABEL('EI60')");
        var input = StepReader.Read(new StringReader(source));
        string pset = Assert.Single(input.OfType("IFCPROPERTYSET")).GetRaw(4)!;
        source = source.Replace($",{pset});", $",{pset[..^1]},#1001,#1002,#1003,#1004));", StringComparison.Ordinal);
        source = source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
            #1000=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #1001=IFCPROPERTYSINGLEVALUE('Code',$,IFCIDENTIFIER('W-01'),$);
            #1002=IFCPROPERTYSINGLEVALUE('Count',$,IFCINTEGER(2),$);
            #1003=IFCPROPERTYSINGLEVALUE('Length',$,IFCLENGTHMEASURE(2.5),#1000);
            #1004=IFCPROPERTYSINGLEVALUE('Other',$,{(from == IfcSchema.Ifc4 ? "IFCDATE('2026-01-01')" : $"IFCLABEL('{new string('x', 256)}')")},$);

            """);

        var model = IfcModel.Open(new StringReader(source));
        IfcPatch.MigrateSchema(model, to);
        string saved = model.ToStepString();
        var properties = Assert.Single(Assert.Single(IfcModel.Open(new StringReader(saved)).TypeProducts).PropertySets)
            .Properties.OfType<IfcPropertySingleValue>().ToDictionary(property => property.Name);
        Assert.Equal(("IFCLABEL", "EI60"), (properties["Rating"].ImportedNominalType, properties["Rating"].Value));
        Assert.Equal(("IFCIDENTIFIER", "W-01"), (properties["Code"].ImportedNominalType, properties["Code"].Value));
        Assert.Equal(("IFCINTEGER", "2"), (properties["Count"].ImportedNominalType, properties["Count"].Value));
        Assert.Equal(("IFCLENGTHMEASURE", "2500."), (properties["Length"].ImportedNominalType, properties["Length"].Value));
        Assert.Equal("IFCTEXT", properties["Other"].ImportedNominalType);
        Assert.Contains("'Other'", Assert.Single(model.TypeProductWriteWarnings), StringComparison.Ordinal);
        var output = StepReader.Read(new StringReader(saved));
        var units = output.Find(Assert.Single(output.OfType("IFCPROJECT")).GetRef(8))!;
        Assert.Contains(units.GetRefList(0).Select(id => output.Find(id)!),
            unit => unit.GetRaw(1) == ".LENGTHUNIT." && unit.GetRaw(2) == ".MILLI." && unit.GetRaw(3) == ".METRE.");
        Assert.True(Assert.Single(output.OfType("IFCPROPERTYSINGLEVALUE"), value => value.GetString(0) == "Length").IsNullParameter(3));
    }

    [Fact]
    public void Save_ReportsOmittedProjectLibraryDeclarationButKeepsDirectProjectDeclaration()
    {
        var model = IfcModel.Open(new StringReader(Fixture(
            "#20=IFCWALLTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Direct wall type',$,$,$,$,$,$,.SOLIDWALL.);",
            """
            #30=IFCPROJECTLIBRARY('1O2Fr$t4X7Zf8NOew3FLOH',$,'Wall library',$,$,$,$,$,$);
            #31=IFCWALLTYPE('1O2Fr$t4X7Zf8NOew3FLOI',$,'Library wall type',$,$,$,$,$,$,.SOLIDWALL.);
            #32=IFCRELDECLARES('1O2Fr$t4X7Zf8NOew3FLOJ',$,$,$,#1,(#20,#30));
            #33=IFCRELDECLARES('1O2Fr$t4X7Zf8NOew3FLOK',$,$,$,#30 \N\ ,(#31 \F\ ));
            """, relatedObjects: null)));

        var saved = StepReader.Read(new StringReader(model.ToStepString()));
        var types = saved.OfType("IFCWALLTYPE").ToDictionary(type => type.GetString(2)!);
        Assert.Equal(2, types.Count);
        var declaration = Assert.Single(saved.OfType("IFCRELDECLARES"));
        Assert.Equal(Assert.Single(saved.OfType("IFCPROJECT")).Id, declaration.GetRef(4));
        Assert.Equal(types["Direct wall type"].Id, Assert.Single(declaration.GetRefList(5)));
        var warning = Assert.Single(model.TypeProductWriteWarnings);
        Assert.Contains("Library wall type", warning, StringComparison.Ordinal);
        Assert.Contains("IFCPROJECTLIBRARY #30", warning, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_ReportsOmittedClassificationOnDeclaredType(bool classified)
    {
        var model = IfcModel.Open(new StringReader(Fixture(
            "#20=IFCWALLTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Classified type',$,$,$,$,$,$,.SOLIDWALL.);",
            "#30=IFCRELDECLARES('1O2Fr$t4X7Zf8NOew3FLOH',$,$,$,#1,(#20));" + (classified ? """
            #31=IFCCLASSIFICATION($,$,$,'Example system',$,$,$);
            #32=IFCCLASSIFICATIONREFERENCE($,'W-01',$,#31,$,$);
            #33=IFCRELASSOCIATESCLASSIFICATION('1O2Fr$t4X7Zf8NOew3FLOI',$,$,$,(#20 \N\ ) \F\ ,#32);
            """ : ""), relatedObjects: null)));

        var saved = StepReader.Read(new StringReader(model.ToStepString()));
        var type = Assert.Single(saved.OfType("IFCWALLTYPE"));
        Assert.Equal(type.Id, Assert.Single(Assert.Single(saved.OfType("IFCRELDECLARES")).GetRefList(5)));
        Assert.DoesNotContain(saved.OfType("IFCRELASSOCIATESCLASSIFICATION"), association => association.GetRefList(4).Contains(type.Id));
        if (classified)
        {
            var warning = Assert.Single(model.TypeProductWriteWarnings);
            Assert.Contains("Classified type", warning, StringComparison.Ordinal);
            Assert.Contains("classification association #33", warning, StringComparison.Ordinal);
        }
        else Assert.Empty(model.TypeProductWriteWarnings);
    }

    // Each type entity has the attributes its schema declares (IFC2X3 TC1 and IFC4 ADD2 TC1, as IfcOpenShell lists
    // them), and a type the schema lacks is written as its IFC2X3 style or as a building element proxy type
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCWALLTYPE", "IFCWALLTYPE", 10)]
    [InlineData(IfcSchema.Ifc4, "IFCWALLTYPE", "IFCWALLTYPE", 10)]
    [InlineData(IfcSchema.Ifc2x3, "IFCDOORTYPE", "IFCDOORSTYLE", 12)]
    [InlineData(IfcSchema.Ifc4, "IFCDOORTYPE", "IFCDOORTYPE", 13)]
    [InlineData(IfcSchema.Ifc4, "IFCDOORSTYLE", "IFCDOORTYPE", 13)]
    [InlineData(IfcSchema.Ifc2x3, "IFCFOOTINGTYPE", "IFCBUILDINGELEMENTPROXYTYPE", 10)]
    [InlineData(IfcSchema.Ifc4, "IFCFOOTINGTYPE", "IFCFOOTINGTYPE", 10)]
    [InlineData(IfcSchema.Ifc4, "IFCFURNITURETYPE", "IFCFURNITURETYPE", 11)]
    [InlineData(IfcSchema.Ifc4, "IFCNOSUCHTYPE", "IFCBUILDINGELEMENTPROXYTYPE", 10)]
    [InlineData(IfcSchema.Ifc2x3, "IFCTYPEPRODUCT", "IFCTYPEPRODUCT", 8)]
    [InlineData(IfcSchema.Ifc4, "IFCTYPEPRODUCT", "IFCBUILDINGELEMENTPROXYTYPE", 10)]
    public void Save_WritesATypeWithItsSchemaAttributesAndPropertySets(IfcSchema schema, string ifcType, string written, int attributes)
    {
        var model = IfcModel.Create("Types", schema);
        var wall = model.AddExtrudedRectangle("Wall", 1000, 200, 3000, ifcType: "IFCWALL");
        var type = model.GetOrCreateType("Type 200", ifcType);
        type.Description = "Two hundred";
        type.GetOrCreatePropertySet("Pset_Common").Add("FireRating", "EI60");
        wall.TypeProduct = type;

        var step = StepReader.Read(new StringReader(model.ToStepString()));
        var entity = Assert.Single(step.Entities.Values, e => e.Type.Equals(written, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(attributes, entity.Arguments.Count);
        Assert.Equal(("Type 200", "Two hundred"), (entity.GetString(2), entity.GetString(3)));
        var pset = Assert.Single(entity.GetRefList(5));
        Assert.Equal("Pset_Common", step.Find(pset)!.GetString(2));
        Assert.True(IfcTypeAttributes.TryGetTail(schema, written, out _));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Open_ReadsTypesAndTheirPropertySets(IfcSchema schema)
    {
        var model = IfcModel.Create("Types", schema);
        var type = model.GetOrCreateType("Type 200", "IFCWALLTYPE");
        type.GlobalId = "2O2Fr$t4X7Zf8NOew3FLOH";
        type.Description = "Two hundred";
        type.Tag = "W-200";
        type.GetOrCreatePropertySet("Pset_WallCommon").Add("FireRating", "EI60");
        foreach (var name in new[] { "Wall A", "Wall B" })
            model.AddExtrudedRectangle(name, 1000, 200, 3000, ifcType: "IFCWALL").TypeProduct = type;
        model.AddExtrudedRectangle("Untyped", 1000, 200, 3000, ifcType: "IFCWALL");

        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        var read = Assert.Single(reopened.TypeProducts);
        Assert.Equal(("Type 200", "IFCWALLTYPE", "2O2Fr$t4X7Zf8NOew3FLOH", "Two hundred", "W-200"),
            (read.Name, read.IfcType, read.GlobalId, read.Description, read.Tag));
        Assert.Equal("EI60", Assert.Single(read.PropertySets).GetValue("FireRating"));
        Assert.All(reopened.AllElements.Where(e => e.Name.StartsWith("Wall", StringComparison.Ordinal)), e => Assert.Same(read, e.TypeProduct));
        Assert.Null(Assert.Single(reopened.AllElements, e => e.Name == "Untyped").TypeProduct);

        // And again after a second save
        var again = Assert.Single(IfcModel.Open(new StringReader(reopened.ToStepString())).TypeProducts);
        Assert.Equal(("Type 200", "2O2Fr$t4X7Zf8NOew3FLOH"), (again.Name, again.GlobalId));
        Assert.Equal("EI60", Assert.Single(again.PropertySets).GetValue("FireRating"));
    }

    [Fact]
    public void Save_WritesATypeThatIsOnlyOnAnElement()
    {
        var model = IfcModel.Create("Types", IfcSchema.Ifc4);
        var wall = model.AddExtrudedRectangle("Wall", 1000, 200, 3000, ifcType: "IFCWALL");
        wall.TypeProduct = new IfcTypeProduct { Name = "Loose", IfcType = "IFCWALLTYPE" };

        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        Assert.Equal("Loose", Assert.Single(reopened.AllElements).TypeProduct?.Name);
    }

    // Compatible type attributes also survive a change of schema.
    [Theory]
    [InlineData(".STANDARD.", ".STANDARD.")]
    [InlineData(".SOLIDWALL.", ".NOTDEFINED.")]
    public void Save_KeepsAnImportedTypesOwnAttributesInItsSchema(string predefined, string convertedPredefined)
    {
        var model = IfcModel.Open(new StringReader(Fixture(
            $"#20=IFCWALLTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Solid 200',$,$,(#22),$,'W #200','Element #1',{predefined});")));
        Assert.Equal("Solid 200", Assert.Single(model.TypeProducts).Name);
        Assert.Equal("Solid 200", Assert.Single(model.AllElements).TypeProduct?.Name);
        Assert.Equal("EI60", Assert.Single(model.TypeProducts[0].PropertySets).GetValue("FireRating"));

        string saved = model.ToStepString();
        var type = Assert.Single(StepReader.Read(new StringReader(saved)).Entities.Values, e => e.Type == "IFCWALLTYPE");
        Assert.Equal(("W #200", "Element #1", predefined), (type.GetString(7), type.GetString(8), type.Arguments[9]));

        model.Schema = IfcSchema.Ifc2x3;
        var converted = Assert.Single(StepReader.Read(new StringReader(model.ToStepString())).Entities.Values, e => e.Type == "IFCWALLTYPE");
        Assert.Equal(10, converted.Arguments.Count);
        Assert.Equal(("Element #1", convertedPredefined), (converted.GetString(8), converted.Arguments[9]));
        // SOLIDWALL is IFC4-only; the IFC2X3 TC1 wall enum cannot encode it.
        if (predefined == convertedPredefined) Assert.Empty(model.TypeProductWriteWarnings);
        else Assert.Contains("PredefinedType", Assert.Single(model.TypeProductWriteWarnings), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("IFCWALLTYPE", "$", ".NOTDEFINED.")]
    [InlineData("IFCWALLTYPE", "'Custom masonry'", ".USERDEFINED.")]
    [InlineData("IFCSPACETYPE", "$", ".NOTDEFINED.")]
    [InlineData("IFCSPACETYPE", "'Custom room'", ".USERDEFINED.")]
    public void MigrateSchema_RequiresElementTypeForUserDefinedPredefinedType(string entity, string label, string expected)
    {
        string source = Fixture($"#20={entity}('2O2Fr$t4X7Zf8NOew3FLOH',$,'Custom type',$,$,$,$,$,{label},.USERDEFINED.);",
            relatedObjects: null).Replace("'IFC4'", "'IFC2X3'").Replace(",#7,$,$,.SOLIDWALL.);", ",#7,$,$);");
        var model = IfcModel.Open(new StringReader(source));
        var legacy = Assert.Single(StepReader.Read(new StringReader(model.ToStepString())).OfType(entity));
        Assert.Equal(".USERDEFINED.", legacy.GetRaw(9));
        IfcPatch.MigrateSchema(model, IfcSchema.Ifc4);
        var type = Assert.Single(StepReader.Read(new StringReader(model.ToStepString())).OfType(entity));
        Assert.Equal((label, expected), (type.Arguments[8], type.Arguments[9]));
        if (label == "$")
            Assert.Contains("ElementType", Assert.Single(model.TypeProductWriteWarnings), StringComparison.Ordinal);
        else
            Assert.Empty(model.TypeProductWriteWarnings);
    }

    [Theory]
    [InlineData("SoundRating", "$", "42 dB", false)]
    [InlineData("FireRating", "$", "EI60", false)]
    [InlineData("FireRating", "$", "EI90", true)]
    [InlineData("SoundRating", "'Acoustic requirements'", "42 dB", true)]
    public void MigrateSchema_ReconcilesDuplicateTypePropertySetNames(string property, string description, string value, bool conflict)
    {
        string source = Fixture("#20=IFCWALLTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Wall type',$,$,(#22,#31,#33),$,$,$,.STANDARD.);",
            $"""
            #30=IFCPROPERTYSINGLEVALUE('{property}',$,IFCLABEL('{value}'),$);
            #31=IFCPROPERTYSET('2O2Fr$t4X7Zf8NOew3FLOI',$,'Performance',{description},(#30));
            #32=IFCPROPERTYSINGLEVALUE('Unrelated',$,IFCLABEL('Control'),$);
            #33=IFCPROPERTYSET('2O2Fr$t4X7Zf8NOew3FLOJ',$,'IfcIO_TypePropertySet_1',$,(#32));
            """).Replace("'Pset_WallCommon'", "'Performance'").Replace("'IFC4'", "'IFC2X3'")
            .Replace(",#7,$,$,.SOLIDWALL.);", ",#7,$,$);");
        var model = IfcModel.Open(new StringReader(source));
        var legacy = Assert.Single(IfcModel.Open(new StringReader(model.ToStepString())).TypeProducts);
        Assert.Equal(2, legacy.PropertySets.Count(set => set.Name == "Performance"));
        IfcPatch.MigrateSchema(model, IfcSchema.Ifc4);
        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        var sets = Assert.Single(reopened.AllElements).TypeProduct!.PropertySets;
        Assert.Equal(conflict ? 3 : 2, sets.Count);
        var primary = Assert.Single(sets, set => set.Name == "Performance");
        Assert.Equal("EI60", primary.GetValue("FireRating"));
        Assert.Equal("Control", Assert.Single(sets, set => set.Name == "IfcIO_TypePropertySet_1").GetValue("Unrelated"));
        if (conflict)
        {
            var renamed = Assert.Single(sets, set => set.Name == "IfcIO_TypePropertySet_2");
            Assert.Equal(value, renamed.GetValue(property));
            Assert.Equal(description == "$" ? null : "Acoustic requirements", renamed.Description);
            Assert.Contains("renamed", Assert.Single(model.TypeProductWriteWarnings), StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(property == "FireRating" ? 1 : 2, primary.Properties.Count);
            Assert.Equal(value, primary.GetValue(property));
            Assert.Empty(model.TypeProductWriteWarnings);
        }
        Assert.Equal(2, Assert.Single(model.TypeProducts).PropertySets.Count(set => set.Name == "Performance"));
        var savedAgain = Assert.Single(IfcModel.Open(new StringReader(reopened.ToStepString())).TypeProducts);
        Assert.Equal(sets.Select(set => set.Name), savedAgain.PropertySets.Select(set => set.Name));
        Assert.Empty(reopened.TypeProductWriteWarnings);
    }

    // IFC4 forbids relating a property set to a type (NoRelatedTypeObject). The reader accepts it, and the set is saved
    // where it belongs, among the type's own ones
    [Fact]
    public void Open_ReadsAPropertySetRelatedToAType()
    {
        var model = IfcModel.Open(new StringReader(Fixture(
            "#20=IFCWALLTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Solid 200',$,$,$,$,$,$,.SOLIDWALL.);",
            "#40=IFCRELDEFINESBYPROPERTIES('3O2Fr$t4X7Zf8NOew3FLOH',$,$,$,(#20),#22);")));
        Assert.Equal("EI60", Assert.Single(Assert.Single(model.TypeProducts).PropertySets).GetValue("FireRating"));

        var step = StepReader.Read(new StringReader(model.ToStepString()));
        var set = Assert.Single(Assert.Single(step.OfType("IFCWALLTYPE")).GetRefList(5));
        Assert.Equal("Pset_WallCommon", step.Find(set)!.GetString(2));
        Assert.DoesNotContain(step.OfType("IFCRELDEFINESBYPROPERTIES"), rel => rel.GetRef(5) == set);
    }

    [Fact]
    public void Open_KeepsAnUnassignedProjectDeclaredSlabType()
    {
        string source = Fixture("#20=IFCSLABTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Catalogue slab',$,$,(#22),$,$,'Slab family',.FLOOR.);",
            "#40=IFCRELDECLARES('3O2Fr$t4X7Zf8NOew3FLOH',$,$,$,#1,(#20));", relatedObjects: null);
        var model = IfcModel.Open(new StringReader(source));
        var type = Assert.Single(model.TypeProducts);
        Assert.Null(Assert.Single(model.AllElements).TypeProduct);
        Assert.Equal("EI60", Assert.Single(type.PropertySets).GetValue("FireRating"));
        var saved = StepReader.Read(new StringReader(model.ToStepString()));
        var slab = Assert.Single(saved.OfType("IFCSLABTYPE"));
        Assert.Contains(slab.Id, Assert.Single(saved.OfType("IFCRELDECLARES")).GetRefList(5));
        Assert.Equal("Catalogue slab", Assert.Single(IfcModel.Open(new StringReader(model.ToStepString())).TypeProducts).Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \\N\\ ")]
    public void Save_KeepsTypeReferencesWithPrintSeparators(string separator)
    {
        string source = Fixture(
            $"#20=IFCWALLTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Wall type',$,$,(#22{separator}){separator},$,$,$,.SOLIDWALL.);",
            $"""
            #23=IFCRELDEFINESBYTYPE('AYvctVUKr0kugbFTf53O9L',$,$,$,(#14{separator}){separator},#20{separator});
            #40=IFCRELDECLARES('3O2Fr$t4X7Zf8NOew3FLOH',$,$,$,#1{separator},(#41{separator}){separator});
            #41=IFCSLABTYPE('2O2Fr$t4X7Zf8NOew3FLOI',$,'Catalogue slab',$,$,$,$,$,$,.FLOOR.);
            """, relatedObjects: null);
        var model = IfcModel.Open(new StringReader(source));
        var step = StepReader.Read(new StringReader(model.ToStepString()));
        var assignment = Assert.Single(step.OfType("IFCRELDEFINESBYTYPE"));
        Assert.Equal(Assert.Single(step.OfType("IFCWALL")).Id, Assert.Single(assignment.GetRefList(4)));
        var type = Assert.Single(step.OfType("IFCWALLTYPE"));
        Assert.Equal(type.Id, assignment.GetRef(5));
        Assert.Equal("Pset_WallCommon", step.Find(Assert.Single(type.GetRefList(5)))!.GetString(2));
        var declaration = Assert.Single(step.OfType("IFCRELDECLARES"));
        Assert.Equal(Assert.Single(step.OfType("IFCPROJECT")).Id, declaration.GetRef(4));
        Assert.Equal(Assert.Single(step.OfType("IFCSLABTYPE")).Id, Assert.Single(declaration.GetRefList(5)));
        Assert.Empty(model.TypeProductWriteWarnings);
    }

    [Theory]
    [InlineData("'FireRating',", "'FireRating' \\N\\ ,")]
    [InlineData("'Pset_WallCommon',", "'Pset_WallCommon' \\N\\ ,")]
    [InlineData("(#21)", "(#21 \\N\\ )")]
    [InlineData("(#21)", "(#21) \\N\\ ")]
    public void Save_KeepsTypePropertySetMembersAndNamesWithPrintSeparators(string plain, string decorated)
    {
        string source = Fixture("#20=IFCWALLTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Wall type',$,$,(#22),$,$,$,.STANDARD.);")
            .Replace(plain, decorated, StringComparison.Ordinal);
        var model = IfcModel.Open(new StringReader(source));
        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        var set = Assert.Single(Assert.Single(reopened.AllElements).TypeProduct!.PropertySets);
        Assert.Equal("Pset_WallCommon", set.Name);
        Assert.Equal("EI60", set.GetValue("FireRating"));
        Assert.Empty(model.TypeProductWriteWarnings);
    }

    [Fact]
    public void Open_KeepsAnUnassignedIfc2x3WallTypeBesideAnAssignedOne()
    {
        var model = IfcModel.Create("Types", IfcSchema.Ifc2x3);
        model.AddExtrudedRectangle("Wall", 1000, 200, 3000, ifcType: "IFCWALL").TypeProduct =
            model.GetOrCreateType("Used", "IFCWALLTYPE");
        model.GetOrCreateType("Catalogue", "IFCWALLTYPE");
        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        Assert.Collection(reopened.TypeProducts.OrderBy(t => t.Name, StringComparer.Ordinal),
            t => Assert.Equal("Catalogue", t.Name), t => Assert.Equal("Used", t.Name));
        Assert.Equal("Used", Assert.Single(reopened.AllElements).TypeProduct?.Name);
    }

    [Fact]
    public void Open_DoesNotClassifyProcessAndResourceTypesAsProductTypes()
    {
        var model = IfcModel.Open(new StringReader(Fixture(
            "#20=IFCTASKTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Task type',$,$,$,$,$,$,.NOTDEFINED.,$);",
            """
            #40=IFCTASK('3O2Fr$t4X7Zf8NOew3FLOH',$,'Task',$,$,$,$,$,.F.,$,$,.NOTDEFINED.);
            #41=IFCCONSTRUCTIONEQUIPMENTRESOURCETYPE('1O2Fr$t4X7Zf8NOew3FLOH',$,'Resource type',$,$,$,$,$,$,$,$,.NOTDEFINED.);
            #42=IFCCONSTRUCTIONEQUIPMENTRESOURCE('0O2Fr$t4X7Zf8NOew3FLOH',$,'Resource',$,$,$,$,$,$,$,.NOTDEFINED.);
            #43=IFCRELDEFINESBYTYPE('0YvctVUKr0kugbFTf53O9M',$,$,$,(#42),#41);
            """, relatedObjects: "#40")));
        Assert.Empty(model.TypeProducts);
        var step = StepReader.Read(new StringReader(model.ToStepString()));
        Assert.Empty(step.OfType("IFCBUILDINGELEMENTPROXYTYPE"));
    }

    [Fact]
    public void Save_PreservesTypeApplicabilityAndAnImportedOmittedTag()
    {
        var model = IfcModel.Open(new StringReader(Fixture(
            "#20=IFCSLABTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Slab type',$,'IfcSlab/FLOOR',(#22),$,$,'Slab family',.FLOOR.);")
            .Replace("=IFCWALL(", "=IFCSLAB(").Replace(".SOLIDWALL.", ".FLOOR.")));
        model.GetOrCreateType("Authored", "IFCSLABTYPE");
        for (int save = 0; save < 2; save++)
        {
            string text = model.ToStepString();
            var types = StepReader.Read(new StringReader(text)).OfType("IFCSLABTYPE").ToList();
            var imported = Assert.Single(types, t => t.GetString(2) == "Slab type");
            Assert.Equal(("IfcSlab/FLOOR", "$", "Slab family"), (imported.GetString(4), imported.Arguments[7], imported.GetString(8)));
            Assert.Equal("Authored", Assert.Single(types, t => t.GetString(2) == "Authored").GetString(7));
            model = IfcModel.Open(new StringReader(text));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_AssignsTheCoveringTypeOnlyToACompatibleOccurrence(bool covering)
    {
        var model = IfcModel.Open(new StringReader(Fixture(
            "#20=IFCCOVERINGTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Cladding type',$,$,$,$,$,$,.CLADDING.);")
            .Replace("IFCWALL", covering ? "IFCCOVERING" : "IFCWALL")
            .Replace(".SOLIDWALL.", covering ? ".CLADDING." : ".SOLIDWALL.")));
        Assert.Equal("IFCCOVERINGTYPE", Assert.Single(model.AllElements).TypeProduct?.IfcType);
        var step = StepReader.Read(new StringReader(model.ToStepString()));
        var product = Assert.Single(step.OfType(covering ? "IFCCOVERING" : "IFCWALL"));
        var type = Assert.Single(step.OfType("IFCCOVERINGTYPE"));
        if (covering)
        {
            var assignment = Assert.Single(step.OfType("IFCRELDEFINESBYTYPE"));
            Assert.Equal(product.Id, Assert.Single(assignment.GetRefList(4)));
            Assert.Equal(type.Id, assignment.GetRef(5));
            Assert.Empty(model.TypeProductWriteWarnings);
        }
        else
        {
            Assert.Empty(step.OfType("IFCRELDEFINESBYTYPE"));
            Assert.Contains("IFCCOVERINGTYPE", Assert.Single(model.TypeProductWriteWarnings), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Save_PreservesTheSpaceTypeRelationshipOnBothWrites()
    {
        var model = IfcModel.Open(new StringReader(Fixture(
            "#20=IFCSPACETYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'External space type',$,$,$,$,$,$,.EXTERNAL.,$);")
            .Replace("=IFCWALL(", "=IFCSPACE(").Replace("#7,$,$,.SOLIDWALL.", "#7,$,$,.ELEMENT.,.EXTERNAL.,$")
            .Replace("IFCRELCONTAINEDINSPATIALSTRUCTURE('8YvctVUKr0kugbFTf53O9L',$,$,$,(#14),#10)",
                "IFCRELAGGREGATES('8YvctVUKr0kugbFTf53O9L',$,$,$,#10,(#14))")));
        for (int save = 0; save < 2; save++)
        {
            var space = Assert.Single(Assert.Single(model.Storeys).Spaces);
            Assert.Same(Assert.Single(model.TypeProducts), space.TypeProduct);
            string saved = model.ToStepString();
            var step = StepReader.Read(new StringReader(saved));
            var entity = Assert.Single(step.OfType("IFCSPACE"));
            var assignment = Assert.Single(step.OfType("IFCRELDEFINESBYTYPE"));
            Assert.Equal(entity.Id, Assert.Single(assignment.GetRefList(4)));
            Assert.Equal(Assert.Single(step.OfType("IFCSPACETYPE")).Id, assignment.GetRef(5));
            Assert.Equal((".ELEMENT.", ".EXTERNAL."), (entity.Arguments[8], entity.Arguments[9]));
            Assert.Empty(model.TypeProductWriteWarnings);
            model = IfcModel.Open(new StringReader(saved));
        }
    }

    [Fact]
    public void Save_PreservesTheIfc2x3PipeTypeOnTheEmittedFlowSegment()
    {
        var model = IfcModel.Create("Pipe", IfcSchema.Ifc2x3);
        var pipe = model.AddExtrudedRectangle("Pipe", 200, 200, 3000, ifcType: "IFCPIPESEGMENT");
        pipe.TypeProduct = model.GetOrCreateType("Pipe type", "IFCPIPESEGMENTTYPE");
        var step = StepReader.Read(new StringReader(model.ToStepString()));
        var segment = Assert.Single(step.OfType("IFCFLOWSEGMENT"));
        var assignment = Assert.Single(step.OfType("IFCRELDEFINESBYTYPE"));
        Assert.Equal(segment.Id, Assert.Single(assignment.GetRefList(4)));
        Assert.Equal("IFCPIPESEGMENTTYPE", step.Find(assignment.GetRef(5))?.Type);
        Assert.Empty(model.TypeProductWriteWarnings);
    }

    [Fact]
    public void Save_OmitsEmptyTypeSetsButKeepsSupportedMembersOfMixedSets()
    {
        var model = IfcModel.Open(new StringReader(Fixture(
            "#20=IFCWALLTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Solid 200',$,$,(#22,#31,#32),$,$,$,.SOLIDWALL.);",
            """
            #30=IFCPROPERTYREFERENCEVALUE('Finish',$,$,$);
            #31=IFCPROPERTYSET('0O2Fr$t4X7Zf8NOew3FLOH',$,'Only reference',$,(#30));
            #32=IFCPROPERTYSET('1O2Fr$t4X7Zf8NOew3FLOH',$,'Mixed',$,(#30,#21));
            """)));
        var step = StepReader.Read(new StringReader(model.ToStepString()));
        var type = Assert.Single(step.OfType("IFCWALLTYPE"));
        var psets = type.GetRefList(5).Select(id => step.Find(id)!).ToList();
        Assert.Equal(2, psets.Count);
        Assert.DoesNotContain(step.OfType("IFCPROPERTYSET"), pset => pset.GetRefList(4).Count == 0);
        foreach (var pset in psets)
            Assert.Equal("FireRating", step.Find(Assert.Single(pset.GetRefList(4)))?.GetString(0));
        Assert.Equal(2, model.TypeProductWriteWarnings.Count);
        Assert.All(model.TypeProductWriteWarnings, warning => Assert.Contains("IFCPROPERTYREFERENCEVALUE 'Finish'", warning, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_ReportsAnUnsupportedChildOfASharedComplexTypeProperty(bool pruneCycle)
    {
        string cycle = pruneCycle ? ",#35" : "";
        using var source = new StringReader(Fixture(
            "#20=IFCWALLTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Solid 200',$,$,(#31,#32),$,$,$,.SOLIDWALL.);",
            $"""
            #30=IFCPROPERTYREFERENCEVALUE('Finish',$,$,#38);
            #31=IFCPROPERTYSET('0O2Fr$t4X7Zf8NOew3FLOH',$,'Mixed',$,(#33,#34));
            #32=IFCPROPERTYSET('1O2Fr$t4X7Zf8NOew3FLOH',$,'Reuse',$,(#35));
            #33=IFCCOMPLEXPROPERTY('First',$,'Group',(#35));
            #34=IFCCOMPLEXPROPERTY('Second',$,'Group',(#35));
            #35=IFCCOMPLEXPROPERTY('Shared',$,'Group',(#21,#30{cycle}));
            #38=IFCMATERIAL('Paint',$,$);
            """));
        var model = IfcModel.Open(source);
        using var output = new StringReader(model.ToStepString());
        var step = StepReader.Read(output);
        var shared = Assert.Single(step.OfType("IFCCOMPLEXPROPERTY"), e => e.GetString(0) == "Shared");
        Assert.Equal("FireRating", step.Find(Assert.Single(shared.GetRefList(3)))?.GetString(0));
        Assert.Equal(2, step.OfType("IFCCOMPLEXPROPERTY").Count(e => e.GetRefList(3).Contains(shared.Id)));
        var reuse = Assert.Single(step.OfType("IFCPROPERTYSET"), e => e.GetString(2) == "Reuse");
        Assert.Equal(shared.Id, Assert.Single(reuse.GetRefList(4)));
        Assert.Equal(2, model.TypeProductWriteWarnings.Count);
        foreach (string set in new[] { "Mixed", "Reuse" })
        {
            var warning = Assert.Single(model.TypeProductWriteWarnings, w => w.Contains($"'{set}'", StringComparison.Ordinal));
            Assert.Contains("'Solid 200'", warning, StringComparison.Ordinal);
            Assert.Contains("'Shared'", warning, StringComparison.Ordinal);
            Assert.Contains("IFCPROPERTYREFERENCEVALUE 'Finish' (#30)", warning, StringComparison.Ordinal);
        }
    }

    // A type's properties of every kind are written, as an element's are
    [Fact]
    public void Save_KeepsEnumeratedPropertiesOfTypes()
    {
        var model = IfcModel.Open(new StringReader(Fixture(
            "#20=IFCWALLTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Solid 200',$,$,(#31),$,$,$,.SOLIDWALL.);",
            """
            #30=IFCPROPERTYENUMERATEDVALUE('Finish',$,(IFCLABEL('Matte')),$);
            #31=IFCPROPERTYSET('0O2Fr$t4X7Zf8NOew3FLOH',$,'Finishes',$,(#30,#21));
            """)));
        var step = StepReader.Read(new StringReader(model.ToStepString()));
        var pset = step.Find(Assert.Single(Assert.Single(step.OfType("IFCWALLTYPE")).GetRefList(5)))!;
        var members = pset.GetRefList(4).Select(id => step.Find(id)!).ToList();
        Assert.Equal(["FireRating", "Finish"], members.Select(m => m.GetString(0)).Order(StringComparer.Ordinal).Reverse());
        Assert.Equal("(IFCLABEL('Matte'))", Assert.Single(members, m => m.Type == "IFCPROPERTYENUMERATEDVALUE").GetRaw(2));
        Assert.Empty(model.TypeProductWriteWarnings);
    }

    [Theory]
    [InlineData(".CENTI.", 0.02, 0.05)]
    [InlineData("$", 2, 5)]
    public void Save_WritesFastenerTypeDimensionsInTheOutputProjectLengthUnit(string prefix, double diameter, double length)
    {
        var model = IfcModel.Open(new StringReader(Fixture(
            "#20=IFCMECHANICALFASTENERTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Fastener type',$,$,$,$,$,$,.BOLT.,2.,5.);",
            relatedObjects: null).Replace(".MILLI.", prefix)));
        for (int save = 0; save < 2; save++)
        {
            string text = model.ToStepString();
            var step = StepReader.Read(new StringReader(text));
            var unit = Assert.Single(step.OfType("IFCSIUNIT"), e => e.GetRaw(1) == ".LENGTHUNIT.");
            Assert.True(unit.IsNullParameter(2));
            var type = Assert.Single(step.OfType("IFCMECHANICALFASTENERTYPE"));
            Assert.Equal((diameter, length, ".BOLT."), (type.GetReal(10), type.GetReal(11), type.Arguments[9]));
            model = IfcModel.Open(new StringReader(text));
        }
        model.LengthUnit = IfcLengthUnit.Millimetre;
        var converted = Assert.Single(StepReader.Read(new StringReader(model.ToStepString())).OfType("IFCMECHANICALFASTENERTYPE"));
        Assert.Equal((diameter * 1000, length * 1000), (converted.GetReal(10), converted.GetReal(11)));
    }

    [Fact]
    public void Save_ConvertsSeparateAreaAndLengthUnitsOnAReinforcementType()
    {
        var model = IfcModel.Open(new StringReader(Fixture(
            """#20=IFCREINFORCINGBARTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Bar type',$,$,$,$,$,$,.MAIN.,\N\2.,5.,3.,.TEXTURED.,'01',(\F\IFCLENGTHMEASURE(4.\N\),IFCPLANEANGLEMEASURE(1.)));""",
            "#40=IFCSIUNIT(*,.AREAUNIT.,.CENTI.,.SQUARE_METRE.); #41=IFCSIUNIT(*,.PLANEANGLEUNIT.,$,.RADIAN.);", relatedObjects: null)
            .Replace("((#3))", "((#3,#40,#41))").Replace(".MILLI.", ".CENTI.")));
        var type = Assert.Single(StepReader.Read(new StringReader(model.ToStepString())).OfType("IFCREINFORCINGBARTYPE"));
        Assert.Equal((0.02, 0.0005, 0.03), (type.GetReal(10), type.GetReal(11), type.GetReal(12)));
        Assert.Equal("01", type.GetString(14));
        Assert.Equal("(IFCLENGTHMEASURE(0.04),IFCPLANEANGLEMEASURE(1.))", type.GetRaw(15));
    }

    [Fact]
    public void Save_DoesNotAssumeUnitsForAnImportedDimensionWithNoKnownFactor()
    {
        var model = IfcModel.Open(new StringReader(Fixture(
            "#20=IFCMECHANICALFASTENERTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Fastener type',$,$,$,$,$,$,.BOLT.,2.,$);",
            relatedObjects: null).Replace(".LENGTHUNIT.,.MILLI.,.METRE.", ".AREAUNIT.,$,.SQUARE_METRE.")));
        var type = Assert.Single(StepReader.Read(new StringReader(model.ToStepString())).OfType("IFCMECHANICALFASTENERTYPE"));
        Assert.True(type.IsNullParameter(10));
        Assert.Equal(".BOLT.", type.GetRaw(9));
        Assert.Contains("NominalDiameter", Assert.Single(model.TypeProductWriteWarnings), StringComparison.Ordinal);
    }

    [Fact]
    public void Save_MergedOccurrencesShareTheSingleTypeWithTheirGlobalId()
    {
        var first = SharedWallTypeModel("Wall A", "EI60");
        var second = SharedWallTypeModel("Wall B", "EI60");
        Assert.NotSame(Assert.Single(first.TypeProducts), Assert.Single(second.TypeProducts));
        Assert.Single(second.TypeProducts).PropertySets.Reverse();
        second.GetOrCreateType("Unassigned catalogue type", "IFCSLABTYPE");
        var merged = IfcPatch.Merge([first, second]);
        string text = merged.ToStepString();
        var step = StepReader.Read(new StringReader(text));
        var type = Assert.Single(step.OfType("IFCWALLTYPE"));
        Assert.Equal("2O2Fr$t4X7Zf8NOew3FLOH", type.GetString(0));
        var assignment = Assert.Single(step.OfType("IFCRELDEFINESBYTYPE"));
        Assert.Equal(type.Id, assignment.GetRef(5));
        Assert.Equal(step.OfType("IFCWALL").Select(wall => wall.Id).Order(), assignment.GetRefList(4).Order());
        var reopened = IfcModel.Open(new StringReader(text));
        Assert.Equal(2, reopened.AllElements.Count());
        Assert.Single(reopened.TypeProducts, t => t.Name == "Unassigned catalogue type");
        var shared = Assert.Single(reopened.TypeProducts, t => t.GlobalId == type.GetString(0));
        Assert.All(reopened.AllElements, wall => Assert.Same(shared, wall.TypeProduct));
    }

    // Occurrences keep their own definition: the first type keeps the GlobalId, each other definition gets a new one
    [Fact]
    public void Save_WritesDifferentDefinitionsOfOneTypeGlobalIdAsSeparateTypes()
    {
        var second = SharedWallTypeModel("Wall B", "EI90");
        var merged = IfcPatch.Merge([SharedWallTypeModel("Wall A", "EI60"), second, SharedWallTypeModel("Wall C", "EI90")]);
        var reopened = IfcModel.Open(new StringReader(merged.ToStepString()));
        Assert.Equal(2, reopened.TypeProducts.Count);
        string Rating(string wall) => Assert.Single(reopened.AllElements, e => e.Name == wall).TypeProduct!
            .PropertySets.Single(pset => pset.Name == "Pset_WallCommon").GetValue("FireRating")!;
        Assert.Equal(("EI60", "EI90", "EI90"), (Rating("Wall A"), Rating("Wall B"), Rating("Wall C")));
        Assert.Equal("2O2Fr$t4X7Zf8NOew3FLOH", Assert.Single(reopened.AllElements, e => e.Name == "Wall A").TypeProduct!.GlobalId);
        Assert.NotEqual(reopened.TypeProducts[0].GlobalId, reopened.TypeProducts[1].GlobalId);
        Assert.Contains("2O2Fr$t4X7Zf8NOew3FLOH", Assert.Single(merged.TypeProductWriteWarnings), StringComparison.Ordinal);
        var savedAgain = IfcModel.Open(new StringReader(merged.ToStepString()));
        Assert.Equal(reopened.AllElements.Select(e => (e.Name, e.TypeProduct?.GlobalId)),
            savedAgain.AllElements.Select(e => (e.Name, e.TypeProduct?.GlobalId)));
        Assert.Equal("2O2Fr$t4X7Zf8NOew3FLOH", Assert.Single(second.TypeProducts).GlobalId);

        // A later catalogue type with its own authored GlobalId takes priority over a replacement.
        string replacement = Assert.Single(reopened.AllElements, e => e.Name == "Wall B").TypeProduct!.GlobalId!;
        merged.GetOrCreateType("Reserved identity", "IFCWALLTYPE").GlobalId = replacement;
        var withReservation = IfcModel.Open(new StringReader(merged.ToStepString()));
        Assert.Equal(replacement, Assert.Single(withReservation.TypeProducts, t => t.Name == "Reserved identity").GlobalId);
        Assert.NotEqual(replacement, Assert.Single(withReservation.AllElements, e => e.Name == "Wall B").TypeProduct!.GlobalId);
    }

    [Fact]
    public void Save_MergedTypesIgnoreNestedSetOrderButKeepListOrder()
    {
        IfcModel Model(string wallName, bool reverseChildren, bool reverseValues)
        {
            var model = IfcModel.Create("Nested type", IfcSchema.Ifc4);
            var wall = model.AddExtrudedRectangle(wallName, 1000, 200, 3000, ifcType: "IFCWALL");
            wall.GlobalId = IfcGuid.FromKey(wallName);
            var type = model.GetOrCreateType("Shared wall type", "IFCWALLTYPE");
            type.GlobalId = IfcGuid.FromKey("Shared nested type");
            wall.TypeProduct = type;
            var ordered = new IfcPropertyListValue { Name = "Ordered", Values = { IfcValue.FromInt(1), IfcValue.FromInt(2) } };
            if (reverseValues) ordered.Values.Reverse();
            var inner = new IfcComplexProperty { Name = "Inner", UsageName = "Inner",
                Properties = { ordered, IfcPropertySingleValue.FromText("Quoted (,#)", "Don't change") } };
            var outer = new IfcComplexProperty { Name = "Outer", UsageName = "Outer",
                Properties = { inner, IfcPropertySingleValue.FromText("Control", "Same") } };
            if (reverseChildren)
            {
                inner.Properties.Reverse();
                outer.Properties.Reverse();
            }
            type.GetOrCreatePropertySet("Pset_Nested").Properties.Add(outer);
            return IfcModel.Open(new StringReader(model.ToStepString()));
        }

        var merged = IfcPatch.Merge([Model("A", false, false), Model("B", true, false), Model("C", true, true)]);
        var reopened = IfcModel.Open(new StringReader(merged.ToStepString()));
        var types = reopened.AllElements.ToDictionary(e => e.Name, e => e.TypeProduct);
        Assert.Equal(2, reopened.TypeProducts.Count);
        Assert.NotNull(types["A"]);
        Assert.Same(types["A"], types["B"]);
        Assert.NotSame(types["A"], types["C"]);
    }

    [Fact]
    public void Save_ComparingSharedTypePropertyGraphsDoesNotExpandTheirPaths()
    {
        const int depth = 14;
        var merged = IfcPatch.Merge([Model("A", false), Model("B", true)]);
        long before = GC.GetAllocatedBytesForCurrentThread();
        string text = merged.ToStepString();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 8_000_000, $"Saving two equivalent shared graphs allocated {allocated:N0} bytes.");

        using var reader = new StringReader(text);
        var step = StepReader.Read(reader);
        var type = Assert.Single(step.OfType("IFCWALLTYPE"));
        var assignment = Assert.Single(step.OfType("IFCRELDEFINESBYTYPE"));
        Assert.Equal(type.Id, assignment.GetRef(5));
        Assert.Equal(2, assignment.GetRefList(4).Count);
        Assert.Equal(2 * depth, step.OfType("IFCCOMPLEXPROPERTY").Count());

        static IfcModel Model(string wallName, bool reverse)
        {
            var model = IfcModel.Create("Nested type", IfcSchema.Ifc4);
            var wall = model.AddExtrudedRectangle(wallName, 1000, 200, 3000, ifcType: "IFCWALL");
            wall.GlobalId = IfcGuid.FromKey(wallName);
            var type = model.GetOrCreateType("Shared type", "IFCWALLTYPE");
            type.GlobalId = IfcGuid.FromKey("Shared graph test");
            wall.TypeProduct = type;
            IfcProperty first = IfcPropertySingleValue.FromText("A", "'(#)'");
            IfcProperty second = IfcPropertySingleValue.FromInt("B", 9);
            for (int i = 0; i < depth; i++)
            {
                var a = new IfcComplexProperty { Name = "A", UsageName = "Nested", Properties = { first, second } };
                var b = new IfcComplexProperty { Name = "B", UsageName = "Nested", Properties = { first, second } };
                if (reverse)
                {
                    a.Properties.Reverse();
                    b.Properties.Reverse();
                }
                (first, second) = (a, b);
            }
            type.GetOrCreatePropertySet("Pset_Nested").Properties.AddRange(reverse ? [second, first] : [first, second]);
            return model;
        }
    }

    [Fact]
    public void Save_MergedTypesWithDataThatIsNotWrittenShareOneType()
    {
        string source = Fixture("#20=IFCWALLTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Solid 200',$,$,(#22),(#50),$,$,.SOLIDWALL.);",
            "#50=IFCREPRESENTATIONMAP(#5,#51); #51=IFCSHAPEREPRESENTATION(#4,'Body','Brep',());");
        var merged = IfcPatch.Merge([IfcModel.Open(new StringReader(source)),
            IfcModel.Open(new StringReader(source.Replace("7YvctVUKr0kugbFTf53O9L", "7YvctVUKr0kugbFTf53O9M")))]);
        var reopened = IfcModel.Open(new StringReader(merged.ToStepString()));
        var type = Assert.Single(reopened.TypeProducts);
        Assert.Equal(2, reopened.AllElements.Count(e => e.TypeProduct == type));
        Assert.Contains("representation maps", Assert.Single(merged.TypeProductWriteWarnings), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCFLOWSEGMENT", "IFCCABLECARRIERSEGMENTTYPE")]
    [InlineData(IfcSchema.Ifc2x3, "IFCMEMBER", "IFCMEMBERTYPE")]
    [InlineData(IfcSchema.Ifc4, "IFCFLOWSEGMENT", "IFCPIPESEGMENTTYPE")]
    [InlineData(IfcSchema.Ifc4, "IFCFLOWTERMINAL", "IFCAIRTERMINALTYPE")]
    [InlineData(IfcSchema.Ifc4, "IFCDISTRIBUTIONCONTROLELEMENT", "IFCSENSORTYPE")]
    [InlineData(IfcSchema.Ifc4, "IFCFURNISHINGELEMENT", "IFCFURNITURETYPE")]
    public void Save_KeepsATypeTheSchemaAllowsOnTheWrittenOccurrence(IfcSchema schema, string occurrence, string typeClass)
    {
        var model = IfcModel.Create("Types", schema);
        model.AddExtrudedRectangle("Part", 100, 100, 3000, ifcType: occurrence).TypeProduct = model.GetOrCreateType("Part type", typeClass);
        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        Assert.Equal(("Part type", typeClass), (Assert.Single(reopened.AllElements).TypeProduct?.Name, reopened.TypeProducts[0].IfcType));
        Assert.Empty(model.TypeProductWriteWarnings);
    }

    // IFC4 keeps the IFC2X3 door and window styles, but a door or window may only have a door or window type
    [Theory]
    [InlineData("Door 900", "IFCDOOR", "IFCDOORTYPE")]
    [InlineData("Window 900", "IFCWINDOW", "IFCWINDOWTYPE")]
    public void Save_WritesAStyleOfAnIfc4DoorOrWindowAsItsType(string name, string occurrence, string typeClass)
    {
        var model = IfcModel.Create("Types", IfcSchema.Ifc4);
        model.AddExtrudedRectangle(name, 900, 100, 2100, ifcType: occurrence).TypeProduct = model.GetOrCreateType(name);
        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        Assert.Equal((name, typeClass), (Assert.Single(reopened.AllElements).TypeProduct?.Name, Assert.Single(reopened.TypeProducts).IfcType));
        Assert.Empty(model.TypeProductWriteWarnings);
    }

    [Theory]
    [InlineData("IFCDOOR", "IFCDOORSTYLE", ".SINGLE_SWING_LEFT.,.WOOD.,.T.,.T.", "IFCDOORTYPE", ".SINGLE_SWING_LEFT.")]
    [InlineData("IFCWINDOW", "IFCWINDOWSTYLE", ".WOOD.,.DOUBLE_PANEL_VERTICAL.,.T.,.T.", "IFCWINDOWTYPE", ".DOUBLE_PANEL_VERTICAL.")]
    public void MigrateSchema_KeepsTheOperationOfAnIfc2x3Style(string occurrence, string style, string attributes, string typeClass, string operation)
    {
        var authored = IfcModel.Create("Types", IfcSchema.Ifc2x3);
        authored.AddExtrudedRectangle("Unit", 900, 100, 2100, ifcType: occurrence).TypeProduct = authored.GetOrCreateType("Unit type", style);
        string ifc2x3 = authored.ToStepString().Replace(".NOTDEFINED.,.NOTDEFINED.,.F.,.F.", attributes);
        Assert.Contains(attributes, ifc2x3, StringComparison.Ordinal);
        var model = IfcModel.Open(new StringReader(ifc2x3));
        IfcPatch.MigrateSchema(model, IfcSchema.Ifc4);

        string saved = model.ToStepString();
        var type = Assert.Single(StepReader.Read(new StringReader(saved)).OfType(typeClass));
        Assert.Equal(["$", ".NOTDEFINED.", operation, ".T.", "$"], type.Arguments.Skip(8));
        Assert.Equal("Unit type", Assert.Single(IfcModel.Open(new StringReader(saved)).AllElements).TypeProduct?.Name);
        Assert.Collection(model.TypeProductWriteWarnings,
            warning => Assert.Contains("ConstructionType", warning, StringComparison.Ordinal),
            warning => Assert.Contains("Sizeable", warning, StringComparison.Ordinal));
    }

    [Fact]
    public void Save_ConvertsAProjectDeclaredIfc4DoorStyle()
    {
        var model = IfcModel.Open(new StringReader(Fixture(
            "#20=IFCDOORSTYLE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Catalogue door',$,$,$,$,$,.REVOLVING.,.WOOD.,.F.,.T.);",
            "#40=IFCRELDECLARES('3O2Fr$t4X7Zf8NOew3FLOH',$,$,$,#1,(#20));", relatedObjects: null)));
        var step = StepReader.Read(new StringReader(model.ToStepString()));
        Assert.Empty(step.OfType("IFCDOORSTYLE"));
        var type = Assert.Single(step.OfType("IFCDOORTYPE"));
        Assert.Equal(["$", ".NOTDEFINED.", ".REVOLVING.", ".F.", "$"], type.Arguments.Skip(8));
        Assert.Equal(type.Id, Assert.Single(Assert.Single(step.OfType("IFCRELDECLARES")).GetRefList(5)));
        Assert.Collection(model.TypeProductWriteWarnings,
            warning => Assert.Contains("ConstructionType", warning, StringComparison.Ordinal),
            warning => Assert.Contains("Sizeable", warning, StringComparison.Ordinal));
    }

    [Fact]
    public void Save_WritesNoGlobalIdTwiceForATypeAndAnotherObject()
    {
        var model = IfcModel.Create("Types", IfcSchema.Ifc4);
        var wall = model.AddExtrudedRectangle("Wall", 1000, 200, 3000, ifcType: "IFCWALL");
        var slab = model.AddExtrudedRectangle("Slab", 1000, 1000, 200, ifcType: "IFCSLAB");
        wall.GlobalId = "2O2Fr$t4X7Zf8NOew3FLOH";
        wall.TypeProduct = model.GetOrCreateType("Same as the wall", "IFCWALLTYPE");
        wall.TypeProduct.GlobalId = wall.GlobalId;
        // Only the slab refers to this type, whose GlobalId is the one the slab would get
        slab.TypeProduct = new IfcTypeProduct { Name = "Loose", IfcType = "IFCSLABTYPE", GlobalId = IfcGuid.FromElementId(slab.Id, "IfcIO") };

        var step = StepReader.Read(new StringReader(model.ToStepString()));
        string? Written(string entity) => Assert.Single(step.OfType(entity)).GetString(0);
        Assert.Equal((wall.GlobalId, slab.TypeProduct.GlobalId), (Written("IFCWALL"), Written("IFCSLABTYPE")));
        Assert.NotEqual(wall.GlobalId, Written("IFCWALLTYPE"));
        Assert.NotEqual(slab.TypeProduct.GlobalId, Written("IFCSLAB"));
        Assert.Contains("Same as the wall", Assert.Single(model.TypeProductWriteWarnings), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \\N\\ ")]
    public void Save_EncodesAnImportedTypesStringsAgain(string separator)
    {
        var model = IfcModel.Open(new StringReader(Fixture(
            $$"""#20=IFCWALLTYPE('2O2Fr$t4X7Zf8NOew3FLOH'{{separator}},$,'Solid 200'{{separator}},'Description'{{separator}},$ {{separator}},$,$,'W-200'{{separator}},'M\X2\00FC\X0\ller''s #1'{{separator}},.SOLIDWALL.);""")));
        var type = Assert.Single(StepReader.Read(new StringReader(model.ToStepString())).OfType("IFCWALLTYPE"));
        Assert.Equal(("2O2Fr$t4X7Zf8NOew3FLOH", "Solid 200", "Description", null, "W-200", "Müller's #1"),
            (type.GetString(0), type.GetString(2), type.GetString(3), type.GetString(4), type.GetString(7), type.GetString(8)));
    }

    [Theory]
    [InlineData("IFCDOORTYPE", ".DOOR.,.SINGLE_SWING_LEFT.,.T.,$", "IFCDOORSTYLE", ".SINGLE_SWING_LEFT.,.NOTDEFINED.,.T.,.F.")]
    [InlineData("IFCWINDOWTYPE", ".WINDOW.,.DOUBLE_PANEL_VERTICAL.,.T.,$", "IFCWINDOWSTYLE", ".NOTDEFINED.,.DOUBLE_PANEL_VERTICAL.,.T.,.F.")]
    [InlineData("IFCDOORTYPE", ".DOOR.,.SWING_FIXED_LEFT.,.T.,$", "IFCDOORSTYLE", ".NOTDEFINED.,.NOTDEFINED.,.T.,.F.")]
    public void MigrateSchema_WritesCompatibleDoorAndWindowTypeAttributes(string entity, string fields, string style, string expected)
    {
        var model = IfcModel.Open(new StringReader(Fixture(
            $"#20={entity}('2O2Fr$t4X7Zf8NOew3FLOH',$,'Catalogue unit',$,$,$,$,$,'Custom unit',{fields});", relatedObjects: null)));
        IfcPatch.MigrateSchema(model, IfcSchema.Ifc2x3);
        var step = StepReader.Read(new StringReader(model.ToStepString()));
        Assert.Equal(expected, string.Join(',', Assert.Single(step.OfType(style)).Arguments.Skip(8)));
        Assert.Contains(model.TypeProductWriteWarnings, warning => warning.Contains("ElementType", StringComparison.Ordinal));
        Assert.Contains(model.TypeProductWriteWarnings, warning => warning.Contains("PredefinedType", StringComparison.Ordinal));
        Assert.Equal(fields.Contains("SWING_FIXED", StringComparison.Ordinal),
            model.TypeProductWriteWarnings.Any(warning => warning.Contains("OperationType", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("IFC2X3", "IFCWALL", false)]
    [InlineData("IFC2X3", "IFCBUILDINGELEMENTPROXY", true)]
    [InlineData("IFC4", "IFCWALL", false)]
    public void Save_WritesLegacyBareProductTypeAsProxyAndKeepsOnlyCompatibleAssignments(string schema, string occurrence, bool retainsLink)
    {
        string source = Fixture("#20=IFCTYPEPRODUCT('2O2Fr$t4X7Zf8NOew3FLOH',$,'Generic catalogue type',$,$,(#22),$,'T-1');")
            .Replace("=IFCWALL(", $"={occurrence}(", StringComparison.Ordinal);
        if (schema == "IFC2X3")
            source = source.Replace("'IFC4'", "'IFC2X3'").Replace(",#7,$,$,.SOLIDWALL.);",
                occurrence == "IFCWALL" ? ",#7,$,$);" : ",#7,$,$,.ELEMENT.);");
        var model = IfcModel.Open(new StringReader(source));
        Assert.Equal("IFCTYPEPRODUCT", Assert.Single(model.TypeProducts).IfcType);
        Assert.Same(Assert.Single(model.TypeProducts), Assert.Single(model.AllElements).TypeProduct);
        IfcPatch.MigrateSchema(model, IfcSchema.Ifc4);
        var step = StepReader.Read(new StringReader(model.ToStepString()));
        Assert.Empty(step.OfType("IFCTYPEPRODUCT"));
        var type = Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXYTYPE"));
        Assert.Equal(("2O2Fr$t4X7Zf8NOew3FLOH", "Generic catalogue type", "T-1"), (type.GetString(0), type.GetString(2), type.GetString(7)));
        Assert.Equal("Pset_WallCommon", step.Find(Assert.Single(type.GetRefList(5)))!.GetString(2));
        Assert.Contains(model.TypeProductWriteWarnings, warning => warning.Contains("IFCTYPEPRODUCT", StringComparison.Ordinal) &&
            warning.Contains("written as IFCBUILDINGELEMENTPROXYTYPE", StringComparison.Ordinal));
        Assert.Equal(!retainsLink, model.TypeProductWriteWarnings.Any(warning => warning.Contains("Omitted type assignment", StringComparison.Ordinal)));
        if (retainsLink)
        {
            var rel = Assert.Single(step.OfType("IFCRELDEFINESBYTYPE"));
            Assert.Equal(type.Id, rel.GetRef(5));
            Assert.Equal(Assert.Single(step.OfType(occurrence)).Id, Assert.Single(rel.GetRefList(4)));
        }
        else Assert.Empty(step.OfType("IFCRELDEFINESBYTYPE"));
    }

    [Fact]
    public void MigrateSchema_ReportsTheUnrepresentableClassAndFieldsOfAProxyType()
    {
        var model = IfcModel.Open(new StringReader(Fixture(
            "#20=IFCFOOTINGTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Catalogue footing',$,$,$,$,$,'Pad footing',.PAD_FOOTING.);",
            relatedObjects: null)));
        IfcPatch.MigrateSchema(model, IfcSchema.Ifc2x3);
        var type = Assert.Single(StepReader.Read(new StringReader(model.ToStepString())).OfType("IFCBUILDINGELEMENTPROXYTYPE"));
        Assert.Equal(("Pad footing", ".NOTDEFINED."), (type.GetString(8), type.GetRaw(9)));
        Assert.Collection(model.TypeProductWriteWarnings,
            warning => Assert.Contains("written as IFCBUILDINGELEMENTPROXYTYPE", warning, StringComparison.Ordinal),
            warning => Assert.Contains("PredefinedType", warning, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(".PROVISIONFORVOID.", "$", false)]
    [InlineData(".PROVISIONFORVOID.", "$", true)]
    [InlineData(".NOTDEFINED.", ".NOTDEFINED.", false)]
    public void Save_LeavesTheWrittenProxysClassificationToItsType(string predefined, string expected, bool fallback)
    {
        var model = IfcModel.Open(new StringReader(Fixture(
            $"#20=IFCBUILDINGELEMENTPROXYTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Proxy type',$,$,$,$,$,$,{predefined});")
            .Replace("=IFCWALL(", "=IFCBUILDINGELEMENTPROXY(").Replace("$,$,.SOLIDWALL.", "$,$,$")));
        var typeProduct = Assert.Single(model.TypeProducts);
        Assert.Single(model.Storeys).Elements.Clear();
        var authored = model.AddExtrudedRectangle("Proxy", 1, 1, 1, ifcType: fallback ? "IFCNOSUCHELEMENT" : "IFCBUILDINGELEMENTPROXY");
        authored.TypeProduct = typeProduct;
        var step = StepReader.Read(new StringReader(model.ToStepString()));
        var proxy = Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXY"));
        Assert.Equal(expected, proxy.Arguments[8]);
        var assignment = Assert.Single(step.OfType("IFCRELDEFINESBYTYPE"));
        Assert.Equal(proxy.Id, Assert.Single(assignment.GetRefList(4)));
        var type = step.Find(assignment.GetRef(5))!;
        Assert.Equal("IFCBUILDINGELEMENTPROXYTYPE", type.Type);
        Assert.Equal(predefined, type.GetRaw(9));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4)]
    [InlineData(IfcSchema.Ifc2x3)]
    public void Save_KeepsDescriptionsOfTypePropertySetsAndValues(IfcSchema schema)
    {
        string source = Fixture("#20=IFCWALLTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Wall type',$,$,(#22),$,$,$,.STANDARD.);")
            .Replace("'FireRating',$,", "'FireRating','Rated for 60 minutes' \\N\\ ,")
            .Replace("'Pset_WallCommon',$,", "'Pset_WallCommon','Wall type requirements' \\N\\ ,");
        if (schema == IfcSchema.Ifc2x3)
            source = source.Replace("'IFC4'", "'IFC2X3'").Replace(",#7,$,$,.SOLIDWALL.);", ",#7,$,$);");
        for (int i = 0; i < 2; i++)
            source = IfcModel.Open(new StringReader(source)).ToStepString();
        var step = StepReader.Read(new StringReader(source));
        var type = Assert.Single(step.OfType("IFCWALLTYPE"));
        var set = step.Find(Assert.Single(type.GetRefList(5)))!;
        Assert.Equal("Wall type requirements", set.GetString(3));
        var property = step.Find(Assert.Single(set.GetRefList(4)))!;
        Assert.Equal(("Rated for 60 minutes", "IFCLABEL('EI60')"), (property.GetString(1), property.GetRaw(2)));
    }

    [Theory]
    [InlineData(true, false, "")]
    [InlineData(true, true, " \\N\\ ")]
    [InlineData(false, true, "")]
    public void Save_ReportsOmittedTypeMaterialButKeepsMaterialOnOccurrence(bool typeMaterial, bool occurrenceMaterial, string separator)
    {
        string source = Fixture("#20=IFCWALLTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Masonry type',$,$,$,$,$,$,.SOLIDWALL.);",
            $"""
            #30=IFCMATERIAL('Brick',$,$);
            #32=IFCMATERIAL('Stone',$,$);
            {(typeMaterial ? $"#31=IFCRELASSOCIATESMATERIAL('1O2Fr$t4X7Zf8NOew3FLOH',$,$,$,(#20{separator}){separator},#30{separator});" : "")}
            {(occurrenceMaterial ? "#33=IFCRELASSOCIATESMATERIAL('1O2Fr$t4X7Zf8NOew3FLOI',$,$,$,(#14),#32);" : "")}
            """);
        var model = IfcModel.Open(new StringReader(source));
        var step = StepReader.Read(new StringReader(model.ToStepString()));
        var wall = Assert.Single(step.OfType("IFCWALL"));
        var type = Assert.Single(step.OfType("IFCWALLTYPE"));
        Assert.Equal(type.Id, Assert.Single(step.OfType("IFCRELDEFINESBYTYPE")).GetRef(5));
        if (typeMaterial)
        {
            var warning = Assert.Single(model.TypeProductWriteWarnings);
            Assert.Contains("Masonry type", warning, StringComparison.Ordinal);
            Assert.Contains("material association", warning, StringComparison.Ordinal);
        }
        else Assert.Empty(model.TypeProductWriteWarnings);

        if (occurrenceMaterial || typeMaterial)
        {
            var relation = Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"));
            Assert.Equal(wall.Id, Assert.Single(relation.GetRefList(4)));
            Assert.Equal(occurrenceMaterial ? "Stone" : "Brick", step.Find(relation.GetRef(5))!.GetString(0));
        }
        else Assert.Empty(step.OfType("IFCRELASSOCIATESMATERIAL"));
    }

    [Fact]
    public void Save_ReportsImportedTypePropertiesWrittenAsText()
    {
        var model = IfcModel.Open(new StringReader(Fixture(
            "#20=IFCWALLTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Solid 200',$,$,(#30),$,$,$,.SOLIDWALL.);",
            """
            #30=IFCPROPERTYSET('0O2Fr$t4X7Zf8NOew3FLOH',$,'Mixed',$,(#21,#31,#32));
            #31=IFCPROPERTYSINGLEVALUE('Empty',$,$,$);
            #32=IFCPROPERTYSINGLEVALUE('Area',$,IFCAREAMEASURE(2.),$);
            """)));
        model.ToStepString();
        Assert.Collection(model.TypeProductWriteWarnings,
            warning => Assert.Contains("'Empty'", warning, StringComparison.Ordinal),
            warning => Assert.Contains("'Area'", warning, StringComparison.Ordinal));
    }

    // In IFC4 the type's predefined type is the occurrence's too, so the occurrence states none of its own
    [Theory]
    [InlineData(".BASESLAB.", "$")]
    [InlineData(".NOTDEFINED.", ".FLOOR.")]
    public void Save_LeavesTheSlabsPredefinedTypeToItsType(string typePredefined, string slabPredefined)
    {
        var model = IfcModel.Open(new StringReader(Fixture(
            $"#20=IFCSLABTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Slab type',$,$,$,$,$,$,{typePredefined});")
            .Replace("=IFCWALL(", "=IFCSLAB(").Replace("$,$,.SOLIDWALL.", "$,$,$")));
        model.AddExtrudedRectangle("Authored slab", 1, 1, 1, ifcType: "IFCSLAB").TypeProduct = Assert.Single(model.TypeProducts);
        var slabs = StepReader.Read(new StringReader(model.ToStepString())).OfType("IFCSLAB").ToArray();
        var slab = Assert.Single(slabs, s => s.GetString(2) == "Authored slab");
        Assert.Equal(slabPredefined, slab.Arguments[8]);
        Assert.Equal("$", Assert.Single(slabs, s => s.Id != slab.Id).Arguments[8]);
        Assert.Empty(model.TypeProductWriteWarnings);
    }
    private static IfcModel SharedWallTypeModel(string wallName, string fireRating)
    {
        var model = IfcModel.Create("Shared type", IfcSchema.Ifc2x3);
        var wall = model.AddExtrudedRectangle(wallName, 1000, 200, 3000, ifcType: "IFCWALL");
        wall.GlobalId = IfcGuid.FromKey(wallName);
        var type = model.GetOrCreateType("Shared wall type", "IFCWALLTYPE");
        type.GlobalId = "2O2Fr$t4X7Zf8NOew3FLOH";
        type.GetOrCreatePropertySet("Pset_WallCommon").Add("FireRating", fireRating);
        type.GetOrCreatePropertySet("Pset_Example").Add("Description", "Shared");
        wall.TypeProduct = type;
        return IfcModel.Open(new StringReader(model.ToStepString()));
    }

    private static string Fixture(string type, string extra = "", string? relatedObjects = "#14") => $"""
        ISO-10303-21;
        HEADER;
        FILE_DESCRIPTION(('ViewDefinition [DesignTransferView]'),'2;1');
        FILE_NAME('types.ifc','2026-01-01T00:00:00',(''),(''),'','','');
        FILE_SCHEMA(('IFC4'));
        ENDSEC;
        DATA;
        #1=IFCPROJECT('0YvctVUKr0kugbFTf53O9L',$,'Types',$,$,$,$,(#4),#2);
        #2=IFCUNITASSIGNMENT((#3));
        #3=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);
        #4=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-05,#5,$);
        #5=IFCAXIS2PLACEMENT3D(#6,$,$);
        #6=IFCCARTESIANPOINT((0.,0.,0.));
        #7=IFCLOCALPLACEMENT($,#5);
        #8=IFCSITE('1YvctVUKr0kugbFTf53O9L',$,'Site',$,$,#7,$,$,.ELEMENT.,$,$,$,$,$);
        #9=IFCBUILDING('2YvctVUKr0kugbFTf53O9L',$,'Building',$,$,#7,$,$,.ELEMENT.,$,$,$);
        #10=IFCBUILDINGSTOREY('3YvctVUKr0kugbFTf53O9L',$,'Level 0',$,$,#7,$,$,.ELEMENT.,0.);
        #11=IFCRELAGGREGATES('4YvctVUKr0kugbFTf53O9L',$,$,$,#1,(#8));
        #12=IFCRELAGGREGATES('5YvctVUKr0kugbFTf53O9L',$,$,$,#8,(#9));
        #13=IFCRELAGGREGATES('6YvctVUKr0kugbFTf53O9L',$,$,$,#9,(#10));
        #14=IFCWALL('7YvctVUKr0kugbFTf53O9L',$,'Wall',$,$,#7,$,$,.SOLIDWALL.);
        #15=IFCRELCONTAINEDINSPATIALSTRUCTURE('8YvctVUKr0kugbFTf53O9L',$,$,$,(#14),#10);
        {type}
        #21=IFCPROPERTYSINGLEVALUE('FireRating',$,IFCLABEL('EI60'),$);
        #22=IFCPROPERTYSET('9YvctVUKr0kugbFTf53O9L',$,'Pset_WallCommon',$,(#21));
        {(relatedObjects is null ? "" : $"#23=IFCRELDEFINESBYTYPE('AYvctVUKr0kugbFTf53O9L',$,$,$,({relatedObjects}),#20);")}
        {extra}
        ENDSEC;
        END-ISO-10303-21;
        """;
}
