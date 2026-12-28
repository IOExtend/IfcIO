using IfcIO.Core;
using IfcIO.Model;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class TypeProductRoundTripTests
{
    // Each type entity has the attributes its schema declares (IFC2X3 TC1 and IFC4 ADD2 TC1, as IfcOpenShell lists
    // them), and a type the schema lacks is written as its IFC2X3 style or as a building element proxy type
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCWALLTYPE", "IFCWALLTYPE", 10)]
    [InlineData(IfcSchema.Ifc4, "IFCWALLTYPE", "IFCWALLTYPE", 10)]
    [InlineData(IfcSchema.Ifc2x3, "IFCDOORTYPE", "IFCDOORSTYLE", 12)]
    [InlineData(IfcSchema.Ifc4, "IFCDOORTYPE", "IFCDOORTYPE", 13)]
    [InlineData(IfcSchema.Ifc4, "IFCDOORSTYLE", "IFCDOORSTYLE", 12)]
    [InlineData(IfcSchema.Ifc2x3, "IFCFOOTINGTYPE", "IFCBUILDINGELEMENTPROXYTYPE", 10)]
    [InlineData(IfcSchema.Ifc4, "IFCFOOTINGTYPE", "IFCFOOTINGTYPE", 10)]
    [InlineData(IfcSchema.Ifc4, "IFCFURNITURETYPE", "IFCFURNITURETYPE", 11)]
    [InlineData(IfcSchema.Ifc4, "IFCNOSUCHTYPE", "IFCBUILDINGELEMENTPROXYTYPE", 10)]
    [InlineData(IfcSchema.Ifc4, "IFCTYPEPRODUCT", "IFCTYPEPRODUCT", 8)]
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

    // The predefined type and other attributes IfcIO does not model are kept when the type is saved again in its
    // file's schema and entity; in another schema the type gets the schema's defaults
    [Fact]
    public void Save_KeepsAnImportedTypesOwnAttributesInItsSchema()
    {
        var model = IfcModel.Open(new StringReader(Fixture(
            "#20=IFCWALLTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Solid 200',$,$,(#22),$,'W #200','Element #1',.SOLIDWALL.);")));
        Assert.Equal("Solid 200", Assert.Single(model.TypeProducts).Name);
        Assert.Equal("Solid 200", Assert.Single(model.AllElements).TypeProduct?.Name);
        Assert.Equal("EI60", Assert.Single(model.TypeProducts[0].PropertySets).GetValue("FireRating"));

        string saved = model.ToStepString();
        var type = Assert.Single(StepReader.Read(new StringReader(saved)).Entities.Values, e => e.Type == "IFCWALLTYPE");
        Assert.Equal(("W #200", "Element #1", ".SOLIDWALL."), (type.GetString(7), type.GetString(8), type.Arguments[9]));

        model.Schema = IfcSchema.Ifc2x3;
        var converted = Assert.Single(StepReader.Read(new StringReader(model.ToStepString())).Entities.Values, e => e.Type == "IFCWALLTYPE");
        Assert.Equal(10, converted.Arguments.Count);
        Assert.Equal(".NOTDEFINED.", converted.Arguments[9]);
    }

    // IFC4 also lets a property set be related to a type
    [Fact]
    public void Open_ReadsAPropertySetRelatedToAType()
    {
        var model = IfcModel.Open(new StringReader(Fixture(
            "#20=IFCWALLTYPE('2O2Fr$t4X7Zf8NOew3FLOH',$,'Solid 200',$,$,$,$,$,$,.SOLIDWALL.);",
            "#40=IFCRELDEFINESBYPROPERTIES('3O2Fr$t4X7Zf8NOew3FLOH',$,$,$,(#20),#22);")));
        Assert.Equal("EI60", Assert.Single(Assert.Single(model.TypeProducts).PropertySets).GetValue("FireRating"));
    }

    private static string Fixture(string type, string extra = "") => $"""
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
        #23=IFCRELDEFINESBYTYPE('AYvctVUKr0kugbFTf53O9L',$,$,$,(#14),#20);
        {extra}
        ENDSEC;
        END-ISO-10303-21;
        """;
}
