using IfcIO.Core;
using IfcIO.Model;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class ClassificationTests
{
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 4, 4)]
    [InlineData(IfcSchema.Ifc4, 6, 7)]
    public void SaveAndOpen_KeepsClassificationReferences(IfcSchema schema, int referenceAttributes, int systemAttributes)
    {
        var model = IfcModel.Create("Classified", schema);
        var uniclass = new IfcClassification { Name = "Uniclass", Source = "NBS", Edition = "2015" };
        var walls = new IfcClassificationReference
        {
            Identification = "EF_25_10", Name = "Walls", Location = "https://uniclass.thenbs.com/EF_25_10",
            Description = "Wall elements", Classification = uniclass,
        };
        var omniclass = new IfcClassificationReference { Identification = "21-02 10 10", Name = "Exterior walls" };
        var a = model.AddExtrudedRectangle("Wall A", 1000, 200, 3000, ifcType: "IFCWALL");
        var b = model.AddExtrudedRectangle("Wall B", 1000, 200, 3000, ifcType: "IFCWALL");
        a.Classifications.Add(walls);
        a.Classifications.Add(omniclass);
        b.Classifications.Add(walls);
        model.AddExtrudedRectangle("Unclassified", 1000, 200, 3000, ifcType: "IFCWALL");
        var office = new IfcClassificationReference { Identification = "SL_20_15", Name = "Office spaces", Classification = uniclass };
        model.AddSpace("Room", "101", "Room 101", 20, 3).Classifications.Add(office);

        string saved = model.ToStepString();
        var step = StepReader.Read(new StringReader(saved));
        Assert.All(step.OfType("IFCCLASSIFICATIONREFERENCE"), r => Assert.Equal(referenceAttributes, r.Arguments.Count));
        Assert.Equal(systemAttributes, Assert.Single(step.OfType("IFCCLASSIFICATION")).Arguments.Count);
        Assert.Equal(3, step.OfType("IFCRELASSOCIATESCLASSIFICATION").Count());

        var reopened = IfcModel.Open(new StringReader(saved));
        var readA = Assert.Single(reopened.AllElements, e => e.Name == "Wall A");
        var readB = Assert.Single(reopened.AllElements, e => e.Name == "Wall B");
        Assert.Empty(Assert.Single(reopened.AllElements, e => e.Name == "Unclassified").Classifications);
        Assert.Equal(2, readA.Classifications.Count);
        var read = Assert.Single(readB.Classifications);
        Assert.Same(read, readA.Classifications[0]);
        Assert.Equal(("EF_25_10", "Walls", "https://uniclass.thenbs.com/EF_25_10"), (read.Identification, read.Name, read.Location));
        Assert.Equal(schema == IfcSchema.Ifc4 ? "Wall elements" : null, read.Description);
        Assert.Equal(("Uniclass", "NBS", "2015"), (read.Classification?.Name, read.Classification?.Source, read.Classification?.Edition));
        var other = readA.Classifications[1];
        Assert.Equal(("21-02 10 10", "Exterior walls"), (other.Identification, other.Name));
        Assert.Null(other.Classification);
        var room = Assert.Single(Assert.Single(reopened.AllSpaces).Classifications);
        Assert.Equal("SL_20_15", room.Identification);
        Assert.Same(read.Classification, room.Classification);
    }

    // IFC4 lets a reference refer to a broader reference, and a classification be associated without an item
    [Fact]
    public void Open_FollowsAReferenceChainToItsSystemAndReadsADirectClassification()
    {
        var model = IfcModel.Open(new StringReader("""
            ISO-10303-21;
            HEADER;
            FILE_DESCRIPTION(('ViewDefinition [DesignTransferView]'),'2;1');
            FILE_NAME('classified.ifc','2026-01-01T00:00:00',(''),(''),'','','');
            FILE_SCHEMA(('IFC4'));
            ENDSEC;
            DATA;
            #1=IFCPROJECT('0YvctVUKr0kugbFTf53O9L',$,'Classified',$,$,$,$,(#4),#2);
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
            #14=IFCWALL('7YvctVUKr0kugbFTf53O9L',$,'Wall',$,$,#7,$,$,$);
            #15=IFCSLAB('8YvctVUKr0kugbFTf53O9L',$,'Slab',$,$,#7,$,$,$);
            #16=IFCRELCONTAINEDINSPATIALSTRUCTURE('9YvctVUKr0kugbFTf53O9L',$,$,$,(#14,#15),#10);
            #20=IFCCLASSIFICATION('NBS','2015',$,'Uniclass',$,$,$);
            #21=IFCCLASSIFICATIONREFERENCE($,'EF_25',$,#20,$,$);
            #22=IFCCLASSIFICATIONREFERENCE($,'EF_25_10','Walls',#21,$,$);
            #23=IFCRELASSOCIATESCLASSIFICATION('AYvctVUKr0kugbFTf53O9L',$,$,$,(#14),#22);
            #24=IFCRELASSOCIATESCLASSIFICATION('BYvctVUKr0kugbFTf53O9L',$,$,$,(#15),#20);
            ENDSEC;
            END-ISO-10303-21;
            """));
        var wall = Assert.Single(Assert.Single(model.AllElements, e => e.Name == "Wall").Classifications);
        Assert.Equal(("EF_25_10", "Walls", "Uniclass"), (wall.Identification, wall.Name, wall.Classification?.Name));
        var slab = Assert.Single(Assert.Single(model.AllElements, e => e.Name == "Slab").Classifications);
        Assert.Null(slab.Identification);
        Assert.Same(wall.Classification, slab.Classification);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void SaveAndOpen_KeepsTheClassificationsOfAnElementType(IfcSchema schema)
    {
        var model = IfcModel.Create("Classified types", schema);
        var uniclass = new IfcClassification { Name = "Uniclass", Source = "NBS", Edition = "2015" };
        var product = new IfcClassificationReference { Identification = "Pr_20_93", Name = "Unit structure", Classification = uniclass };
        var walls = new IfcClassificationReference { Identification = "EF_25_10", Name = "Walls", Classification = uniclass };
        var type = new IfcTypeProduct { Name = "Solid 200", IfcType = "IFCWALLTYPE" };
        type.Classifications.Add(product);
        type.Classifications.Add(walls);
        var wall = model.AddExtrudedRectangle("Wall", 1000, 200, 3000, ifcType: "IFCWALL");
        wall.TypeProduct = type;
        wall.Classifications.Add(walls);
        model.TypeProducts.Add(type);

        string saved = model.ToStepString();
        var step = StepReader.Read(new StringReader(saved));
        var typeEntity = Assert.Single(step.OfType("IFCWALLTYPE"));
        var relations = step.OfType("IFCRELASSOCIATESCLASSIFICATION").ToList();
        Assert.Equal(2, relations.Count);
        Assert.All(relations, r => Assert.Contains(typeEntity.Id, r.GetRefList(4)));

        var reopened = IfcModel.Open(new StringReader(saved));
        var readType = Assert.Single(reopened.TypeProducts);
        // A classification relation relates a set of objects, so a reader does not get the order of an object's items back
        Assert.Equal(["EF_25_10", "Pr_20_93"], readType.Classifications.Select(c => c.Identification).Order());
        Assert.All(readType.Classifications, c => Assert.Equal("Uniclass", c.Classification?.Name));
        Assert.Same(readType.Classifications[0].Classification, readType.Classifications[1].Classification);
        var readWall = Assert.Single(reopened.AllElements);
        Assert.Same(readType, readWall.TypeProduct);
        Assert.Contains(Assert.Single(readWall.Classifications), readType.Classifications);

        var again = Assert.Single(IfcModel.Open(new StringReader(reopened.ToStepString())).TypeProducts);
        Assert.Equal(["EF_25_10", "Pr_20_93"], again.Classifications.Select(c => c.Identification).Order());
    }

    [Fact]
    public void Open_ReadsTheClassificationOfAnElementType()
    {
        var model = IfcModel.Open(new StringReader("""
            ISO-10303-21;
            HEADER;
            FILE_DESCRIPTION(('ViewDefinition [DesignTransferView]'),'2;1');
            FILE_NAME('classified.ifc','2026-01-01T00:00:00',(''),(''),'','','');
            FILE_SCHEMA(('IFC4'));
            ENDSEC;
            DATA;
            #1=IFCPROJECT('0YvctVUKr0kugbFTf53O9L',$,'Classified',$,$,$,$,(#4),#2);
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
            #14=IFCWALL('7YvctVUKr0kugbFTf53O9L',$,'Wall',$,$,#7,$,$,$);
            #16=IFCRELCONTAINEDINSPATIALSTRUCTURE('9YvctVUKr0kugbFTf53O9L',$,$,$,(#14),#10);
            #17=IFCWALLTYPE('CYvctVUKr0kugbFTf53O9L',$,'Solid 200',$,$,$,$,$,$,.SOLIDWALL.);
            #18=IFCRELDEFINESBYTYPE('DYvctVUKr0kugbFTf53O9L',$,$,$,(#14),#17);
            #20=IFCCLASSIFICATION('NBS','2015',$,'Uniclass',$,$,$);
            #22=IFCCLASSIFICATIONREFERENCE($,'Pr_20_93',$,#20,$,$);
            #23=IFCRELASSOCIATESCLASSIFICATION('AYvctVUKr0kugbFTf53O9L',$,$,$,(#17),#22);
            ENDSEC;
            END-ISO-10303-21;
            """));
        var reference = Assert.Single(Assert.Single(model.TypeProducts).Classifications);
        Assert.Equal(("Pr_20_93", "Uniclass"), (reference.Identification, reference.Classification?.Name));
        Assert.Empty(Assert.Single(model.AllElements).Classifications);
    }
}
