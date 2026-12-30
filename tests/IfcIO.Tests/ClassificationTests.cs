using IfcIO.Core;
using IfcIO.Geometry;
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
        a.Classifications.Add(walls);
        b.Classifications.Add(walls);
        model.AddExtrudedRectangle("Unclassified", 1000, 200, 3000, ifcType: "IFCWALL");
        var office = new IfcClassificationReference { Identification = "SL_20_15", Name = "Office spaces", Classification = uniclass };
        model.AddSpace("Room", "101", "Room 101", 20, 3).Classifications.Add(office);

        string saved = model.ToStepString();
        var step = StepReader.Read(new StringReader(saved));
        if (schema == IfcSchema.Ifc2x3)
            Assert.Equal("ViewDefinition [CoordinationView_V2.0]", Assert.Single(step.Descriptions));
        Assert.All(step.OfType("IFCCLASSIFICATIONREFERENCE"), r => Assert.Equal(referenceAttributes, r.Arguments.Count));
        Assert.Equal(systemAttributes, Assert.Single(step.OfType("IFCCLASSIFICATION")).Arguments.Count);
        Assert.Equal(3, step.OfType("IFCRELASSOCIATESCLASSIFICATION").Count());
        var shared = Assert.Single(step.OfType("IFCRELASSOCIATESCLASSIFICATION"), r => r.GetRefList(4).Count == 2);
        Assert.Equal(["Wall A", "Wall B"], shared.GetRefList(4).Select(id => step.Find(id)!.GetString(2)));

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

    [Fact]
    public void Open_DeduplicatesByTargetIdAndKeepsFirstAssociationOrder()
    {
        var source = Source(IfcSchema.Ifc4, """
            #9000=IFCCLASSIFICATIONREFERENCE($,'Same code',$,$,$,$);
            #9001=IFCCLASSIFICATIONREFERENCE($,'Other code',$,$,$,$);
            #9002=IFCCLASSIFICATIONREFERENCE($,'Same code',$,$,$,$);
            """, 9000, 9000);
        var step = ReadStep(source);
        int owner = Assert.Single(step.OfType("IFCOWNERHISTORY")).Id;
        int first = Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXY"), e => e.GetString(2) == "First").Id;
        int second = Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXY"), e => e.GetString(2) == "Second").Id;
        source = InsertRecords(source, $"""
            #9040=IFCRELASSOCIATESCLASSIFICATION('2YvctVUKr0kugbFTf53O9L',#{owner},$,$,(#{first},#{second}),#9001);
            #9030=IFCRELASSOCIATESCLASSIFICATION('3YvctVUKr0kugbFTf53O9L',#{owner},$,$,(#{first}),#9000);
            #9020=IFCRELASSOCIATESCLASSIFICATION('0AvctVUKr0kugbFTf53O9L',#{owner},$,$,(#{first}),#9002);
            """);
        var model = IfcModel.Open(new StringReader(source));
        var codes = Assert.Single(model.AllElements, e => e.Name == "First").Classifications;
        var other = Assert.Single(model.AllElements, e => e.Name == "Second").Classifications;
        Assert.Equal(["Same code", "Other code", "Same code"], codes.Select(r => r.Identification));
        Assert.Equal(2, other.Count);
        Assert.Same(codes[0], other[0]);
        Assert.Same(codes[1], other[1]);
        Assert.NotSame(codes[0], codes[2]);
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
        Assert.Equal("EF_25", wall.ParentReference?.Identification);
        var slab = Assert.Single(Assert.Single(model.AllElements, e => e.Name == "Slab").Classifications);
        Assert.Null(slab.Identification);
        Assert.True(slab.IsSystemAssociation);
        Assert.Same(wall.Classification, slab.Classification);

        var saved = ReadStep(model.ToStepString());
        var system = Assert.Single(saved.OfType("IFCCLASSIFICATION"));
        Assert.Equal(system.Id, Target(saved, "Slab").Id);
        Assert.Equal(2, saved.OfType("IFCCLASSIFICATIONREFERENCE").Count());
        var leaf = Target(saved, "Wall");
        var parent = Assert.Single(saved.OfType("IFCCLASSIFICATIONREFERENCE"), r => r.GetString(1) == "EF_25");
        Assert.Equal(parent.Id, leaf.GetRef(3));
        Assert.Equal(system.Id, parent.GetRef(3));
    }

    [Fact]
    public void Save_KeepsSharedParentsEvenWithoutASystem()
    {
        string source = Source(IfcSchema.Ifc4, """
            #9000=IFCCLASSIFICATIONREFERENCE($,'Parent',$,$,$,$);
            #9001=IFCCLASSIFICATIONREFERENCE($,'First',$,#9000,$,$);
            #9002=IFCCLASSIFICATIONREFERENCE($,'Second',$,#9000,$,$);
            """, 9001, 9002);
        var model = IfcModel.Open(new StringReader(source));
        var saved = ReadStep(model.ToStepString());
        var parent = Assert.Single(saved.OfType("IFCCLASSIFICATIONREFERENCE"), r => r.GetString(1) == "Parent");
        Assert.Null(parent.GetRef(3));
        Assert.Equal(parent.Id, Target(saved, "First").GetRef(3));
        Assert.Equal(parent.Id, Target(saved, "Second").GetRef(3));
        Assert.Empty(saved.OfType("IFCCLASSIFICATION"));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_KeepsEditionDateAndSchemaSpecificMetadata(IfcSchema schema)
    {
        string records = schema == IfcSchema.Ifc4 ? """
            #9000=IfcClassification('NBS','2015','2025-04-02','Uniclass','System description','https://example.org/system',('_','A,B','L''é'));
            #9001=IFCCLASSIFICATIONREFERENCE($,'EF_25',$,#9000,'Item description','0025');
            """ : """
            #9000=IFCCLASSIFICATION('NBS','2015',#9002,'Uniclass');
            #9001=IFCCLASSIFICATIONREFERENCE($,'EF_25',$,#9000);
            #9002=IfcCalendarDate(2,4,2025);
            """;
        var model = IfcModel.Open(new StringReader(Source(schema, records, 9001)));
        var saved = ReadStep(model.ToStepString());
        var item = Target(saved, "First");
        var system = Assert.Single(saved.OfType("IFCCLASSIFICATION"));
        Assert.Equal(system.Id, item.GetRef(3));
        if (schema == IfcSchema.Ifc4)
        {
            Assert.Equal("2025-04-02", system.GetString(2));
            Assert.Equal("System description", system.GetString(4));
            Assert.Equal("https://example.org/system", system.GetString(5));
            var tokens = system.GetRaw(6);
            Assert.NotNull(tokens);
            Assert.Equal(["_", "A,B", "L'é"], StepEntity.ParseArguments(tokens[1..^1]).Select(token => StepEntity.DecodeString(token)));
            Assert.Equal("Item description", item.GetString(4));
            Assert.Equal("0025", item.GetString(5));
        }
        else
        {
            Assert.DoesNotContain(saved.Descriptions, d => d.Contains("ViewDefinition", StringComparison.OrdinalIgnoreCase));
            var date = Assert.Single(saved.OfType("IFCCALENDARDATE"));
            Assert.Equal(date.Id, system.GetRef(2));
            Assert.Equal((2, 4, 2025), (date.GetInt(0), date.GetInt(1), date.GetInt(2)));
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_KeepsOpeningInItsHostsClassificationGroup(IfcSchema schema)
    {
        var model = IfcModel.Create("Classified opening", schema);
        var host = model.AddExtrudedRectangle("Host", 1000, 200, 3000, ifcType: "IFCWALL");
        model.AddOpening(host, "Opening", solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(200, 200), depth: 1000));
        string source = model.ToStepString();
        var step = ReadStep(source);
        int hostId = Assert.Single(step.OfType("IFCWALL")).Id;
        int openingId = Assert.Single(step.OfType("IFCOPENINGELEMENT")).Id;
        int ownerId = Assert.Single(step.OfType("IFCOWNERHISTORY")).Id;
        string tail = schema == IfcSchema.Ifc4 ? ",$,$" : "";
        source = InsertRecords(source, $"""
            #9000=IFCCLASSIFICATIONREFERENCE($,'EF_25',$,${tail});
            #9001=IFCRELASSOCIATESCLASSIFICATION('0YvctVUKr0kugbFTf53O9L',#{ownerId},$,$,(#{hostId},#{openingId}),#9000);
            """);
        var imported = IfcModel.Open(new StringReader(source));
        var importedHost = Assert.Single(imported.AllElements, e => e.Name == "Host");
        Assert.Same(Assert.Single(importedHost.Classifications), Assert.Single(Assert.Single(importedHost.Openings).Classifications));
        var saved = ReadStep(imported.ToStepString());
        var voids = Assert.Single(saved.OfType("IFCRELVOIDSELEMENT"));
        var relationship = Assert.Single(saved.OfType("IFCRELASSOCIATESCLASSIFICATION"));
        Assert.Equal(new[] { voids.GetRef(4)!.Value, voids.GetRef(5)!.Value }.Order(), relationship.GetRefList(4).Order());
        Assert.Equal("EF_25", saved.Find(relationship.GetRef(5))?.GetString(1));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Save_ClassifiesTheSingleDoorThatFillsTheOpening(IfcSchema schema, bool fillingFirst)
    {
        var model = IfcModel.Create("Classified filling", schema);
        var host = model.AddExtrudedRectangle("Host", 1000, 200, 3000, ifcType: "IFCBUILDINGELEMENTPROXY");
        var door = new IfcElement
        {
            Id = 88, Name = "Door", IfcType = "IFCDOOR",
            Description = "Installed door", ObjectType = "Entrance door",
            TypeProduct = model.GetOrCreateType("Door catalogue entry"),
            Solid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(190, 190), depth: 980),
        };
        door.Classifications.Add(new IfcClassificationReference { Identification = "Doors" });
        model.AddOpening(host, "Opening", solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(200, 200), depth: 1000), filling: door);
        string saved = model.ToStepString();
        string? globalId = null;
        for (int i = 0; i < 3; i++)
        {
            var step = ReadStep(saved);
            var fills = Assert.Single(step.OfType("IFCRELFILLSELEMENT"));
            var relationship = Assert.Single(step.OfType("IFCRELASSOCIATESCLASSIFICATION"));
            Assert.Equal(fills.GetRef(5), Assert.Single(relationship.GetRefList(4)));
            Assert.Equal("Doors", step.Find(relationship.GetRef(5))?.GetString(1));
            var writtenDoor = Assert.Single(step.OfType("IFCDOOR"));
            Assert.Equal(writtenDoor.Id, fills.GetRef(5));
            Assert.Equal(("Installed door", "Entrance door"), (writtenDoor.GetString(3), writtenDoor.GetString(4)));
            var typeAssignment = Assert.Single(step.OfType("IFCRELDEFINESBYTYPE"));
            Assert.Equal(writtenDoor.Id, Assert.Single(typeAssignment.GetRefList(4)));
            Assert.Equal("Door catalogue entry", step.Find(typeAssignment.GetRef(5))?.GetString(2));
            globalId ??= writtenDoor.GetString(0);
            Assert.Equal(globalId, writtenDoor.GetString(0));
            Assert.Equal(step.Find(fills.GetRef(4))?.GetRef(5), step.Find(writtenDoor.GetRef(5))?.GetRef(0));
            Assert.Equal(1, step.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE").SelectMany(r => r.GetRefList(4)).Count(id => id == writtenDoor.Id));

            var reopened = IfcModel.Open(new StringReader(saved));
            var elements = Assert.Single(reopened.Storeys).Elements;
            var filling = Assert.Single(reopened.AllElements, e => e.Name == "Door");
            Assert.Same(filling, Assert.Single(Assert.Single(elements, e => e.Name == "Host").Openings).Filling);
            Assert.Equal("Doors", Assert.Single(filling.Classifications).Identification);
            if (fillingFirst)
            {
                elements.Remove(filling);
                elements.Insert(0, filling);
            }
            if (i < 2) saved = reopened.ToStepString();
        }
    }

    [Fact]
    public void Save_KeepsIfc2x3ClassificationNotationFacets()
    {
        var model = IfcModel.Open(new StringReader(Source(IfcSchema.Ifc2x3, """
            #9000=IFCCLASSIFICATIONNOTATIONFACET('A_1');
            #9001=IFCCLASSIFICATIONNOTATIONFACET('B_2');
            #9002=IFCCLASSIFICATIONNOTATION((#9000,#9001));
            """, 9002, 9002)));
        var saved = ReadStep(model.ToStepString());
        var notation = Target(saved, "First");
        Assert.DoesNotContain(saved.Descriptions, d => d.Contains("ViewDefinition", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("IFCCLASSIFICATIONNOTATION", notation.Type);
        Assert.Equal(notation.Id, Target(saved, "Second").Id);
        Assert.Equal(["A_1", "B_2"], notation.GetRefList(0).Select(id => saved.Find(id)!.GetString(0)));
        Assert.Empty(saved.OfType("IFCCLASSIFICATIONREFERENCE"));
    }

    [Fact]
    public void Save_RefusesIfc2x3NotationLinkedToAnInModelClassificationHierarchy()
    {
        var source = Source(IfcSchema.Ifc2x3, """
            #9000=IFCCLASSIFICATIONNOTATIONFACET('A1');
            #9001=IFCCLASSIFICATIONNOTATION((#9000));
            #9002=IFCCLASSIFICATIONITEM(#9000,$,'Child title');
            #9003=IFCCLASSIFICATIONNOTATIONFACET('A');
            #9004=IFCCLASSIFICATIONITEM(#9003,#9006,'Parent title');
            #9005=IFCCLASSIFICATIONITEMRELATIONSHIP(#9004,(#9002));
            #9006=IFCCLASSIFICATION('Source','Edition',$,'System');
            #9007=IFCCLASSIFICATIONNOTATIONFACET('A1');
            #9008=IFCCLASSIFICATIONNOTATION((#9007));
            """, 9001, 9008);
        var model = IfcModel.Open(new StringReader(source));
        var first = Assert.Single(model.AllElements, e => e.Name == "First");
        Assert.Equal(["A1"], Assert.Single(first.Classifications).NotationFacets);
        using var destination = new MemoryStream();
        destination.WriteByte(42);
        var error = Assert.Throws<InvalidOperationException>(() => model.Save(destination));
        Assert.Contains("classification item hierarchy", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(new byte[] { 42 }, destination.ToArray());

        // The other 'A1' facet is an independent STEP entity, not connected to the hierarchy.
        first.Classifications.Clear();
        var saved = ReadStep(model.ToStepString());
        Assert.Equal("A1", saved.Find(Assert.Single(Target(saved, "Second").GetRefList(0)))?.GetString(0));
    }

    [Fact]
    public void Open_RejectsClassificationSourceCycle()
    {
        string source = Source(IfcSchema.Ifc4, """
            #9000=IFCCLASSIFICATIONREFERENCE($,'First',$,#9001,$,$);
            #9001=IFCCLASSIFICATIONREFERENCE($,'Second',$,#9000,$,$);
            """, 9000);
        Assert.Contains("cycle", Assert.Throws<InvalidDataException>(() => IfcModel.Open(new StringReader(source))).Message,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Save_RejectsClassificationSourceCycle()
    {
        var model = IfcModel.Create("Classified", IfcSchema.Ifc4);
        var first = new IfcClassificationReference { Identification = "First" };
        var second = new IfcClassificationReference { Identification = "Second", ParentReference = first };
        first.ParentReference = second;
        model.AddExtrudedRectangle("First", 1000, 200, 3000).Classifications.Add(first);
        Assert.Contains("cycle", Assert.Throws<InvalidOperationException>(() => model.ToStepString()).Message,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Save_KeepsClassificationChainsBeyond64Items()
    {
        const int bottom = 9100, top = 9170;
        string records = string.Join('\n', Enumerable.Range(bottom, top - bottom)
            .Select(id => $"#{id}=IFCCLASSIFICATIONREFERENCE($,'Item',$,#{id + 1},$,$);"));
        records += $"\n#{top}=IFCCLASSIFICATION($,$,$,'System',$,$,$);";
        var model = IfcModel.Open(new StringReader(Source(IfcSchema.Ifc4, records, bottom)));
        Assert.Equal("System", Assert.Single(Assert.Single(model.AllElements, e => e.Name == "First").Classifications).Classification?.Name);
        var saved = ReadStep(model.ToStepString());
        var source = Target(saved, "First");
        for (int i = bottom; i < top; i++)
        {
            Assert.Equal("IFCCLASSIFICATIONREFERENCE", source.Type);
            source = saved.Find(source.GetRef(3))!;
        }
        Assert.Equal("IFCCLASSIFICATION", source.Type);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_RejectsItemWithoutAnyExternalReferenceAttribute(IfcSchema schema)
    {
        var model = IfcModel.Create("Classified", schema);
        model.AddExtrudedRectangle("First", 1000, 200, 3000).Classifications.Add(new IfcClassificationReference
        {
            Classification = new IfcClassification { Name = "Uniclass" },
        });
        Assert.Throws<InvalidOperationException>(() => model.ToStepString());
    }

    private static StepFile ReadStep(string text) => StepReader.Read(new StringReader(text));

    private static StepEntity Target(StepFile step, string name)
    {
        int product = Assert.Single(step.Entities.Values,
            e => (e.Type is "IFCBUILDINGELEMENTPROXY" or "IFCWALL" or "IFCSLAB") && e.GetString(2) == name).Id;
        return step.Find(Assert.Single(step.OfType("IFCRELASSOCIATESCLASSIFICATION"), r => r.GetRefList(4).Contains(product)).GetRef(5))!;
    }

    private static string InsertRecords(string source, string records) =>
        source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal), records + Environment.NewLine);

    private static string Source(IfcSchema schema, string records, int firstTarget, int? secondTarget = null)
    {
        var model = IfcModel.Create("Classified", schema);
        model.AddExtrudedRectangle("First", 1000, 200, 3000, ifcType: "IFCBUILDINGELEMENTPROXY");
        model.AddExtrudedRectangle("Second", 1000, 200, 3000, ifcType: "IFCBUILDINGELEMENTPROXY");
        string source = model.ToStepString();
        var step = ReadStep(source);
        int owner = Assert.Single(step.OfType("IFCOWNERHISTORY")).Id;
        int first = Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXY"), e => e.GetString(2) == "First").Id;
        int second = Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXY"), e => e.GetString(2) == "Second").Id;
        records += $"\n#9010=IFCRELASSOCIATESCLASSIFICATION('0YvctVUKr0kugbFTf53O9L',#{owner},$,$,(#{first}),#{firstTarget});";
        if (secondTarget is int target)
            records += $"\n#9011=IFCRELASSOCIATESCLASSIFICATION('1YvctVUKr0kugbFTf53O9L',#{owner},$,$,(#{second}),#{target});";
        return InsertRecords(source, records);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "")]
    [InlineData(IfcSchema.Ifc4, "")]
    [InlineData(IfcSchema.Ifc2x3, @"\N\")]
    [InlineData(IfcSchema.Ifc4, @"\N\")]
    public void SaveAndOpen_KeepsTheClassificationsOfAnElementType(IfcSchema schema, string separator)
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

        foreach (var relation in relations)
            saved = saved.Replace($"),{StepWriter.Ref(relation.GetRef(5)!.Value)});",
                $"),{separator}{StepWriter.Ref(relation.GetRef(5)!.Value)});", StringComparison.Ordinal);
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

        if (separator.Length != 0)
        {
            foreach (var relation in relations)
                saved = saved.Replace($"),{separator}{StepWriter.Ref(relation.GetRef(5)!.Value)});", $"),{separator}$);", StringComparison.Ordinal);
            var missing = IfcModel.Open(new StringReader(saved));
            missing.ToStepString();
            Assert.Contains(missing.TypeProductWriteWarnings, warning => warning.Contains("type classification association", StringComparison.Ordinal));
        }
    }

    // Types that share a GlobalId are written as one entity only when they agree, classifications and material included
    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(true, false, 2)]
    [InlineData(false, true, 2)]
    public void Save_WritesTypesThatShareAGlobalIdOnceOnlyWhenTheirClassificationAndMaterialAgree(
        bool otherClassification, bool otherMaterial, int written)
    {
        var model = IfcModel.Create("Shared types", IfcSchema.Ifc4);
        var walls = new IfcClassificationReference { Identification = "EF_25_10", Classification = new IfcClassification { Name = "Uniclass" } };
        var brick = new IfcMaterial { Name = "Brick" };
        IfcTypeProduct Type(bool other, bool otherMat)
        {
            var type = new IfcTypeProduct { Name = "Solid 200", IfcType = "IFCWALLTYPE", GlobalId = "2O2Fr$t4X7Zf8NOew3FLOH",
                Material = otherMat ? new IfcMaterial { Name = "Stone" } : brick };
            if (!other) type.Classifications.Add(walls);
            model.TypeProducts.Add(type);
            model.AddExtrudedRectangle("Wall", 1000, 200, 3000, ifcType: "IFCWALL").TypeProduct = type;
            return type;
        }
        Type(false, false);
        Type(otherClassification, otherMaterial);

        var step = StepReader.Read(new StringReader(model.ToStepString()));
        var types = step.OfType("IFCWALLTYPE").ToList();
        Assert.Equal(written, types.Count);
        foreach (var type in types)
        {
            Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(type.Id));
            Assert.True(step.OfType("IFCRELASSOCIATESCLASSIFICATION").Count(r => r.GetRefList(4).Contains(type.Id)) <= 1);
        }
        int classified = types.Count(t => step.OfType("IFCRELASSOCIATESCLASSIFICATION").Any(r => r.GetRefList(4).Contains(t.Id)));
        Assert.Equal(otherClassification ? 1 : written, classified);
    }

    [Theory]
    [InlineData("", "", "")]
    [InlineData("\\N\\", "", "")]
    [InlineData("", "\\F\\", "")]
    [InlineData("", "", "\\N\\")]
    public void Open_ReadsTheClassificationOfAnElementType(string labelSeparator, string sourceSeparator, string listSeparator)
    {
        var model = IfcModel.Open(new StringReader($$"""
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
            #20=IFCCLASSIFICATION('NBS','2015',$,{{labelSeparator}}'Uniclass',$,$,{{listSeparator}}({{listSeparator}}'A,B',{{listSeparator}}'C''D'{{listSeparator}}){{listSeparator}});
            #22=IFCCLASSIFICATIONREFERENCE({{labelSeparator}}$,{{labelSeparator}}'Pr_20_93',$,{{sourceSeparator}}#24,$,$);
            #23=IFCRELASSOCIATESCLASSIFICATION('AYvctVUKr0kugbFTf53O9L',$,$,$,(#17),#22);
            #24=IFCCLASSIFICATIONREFERENCE($,'Parent',$,{{sourceSeparator}}#20,$,$);
            ENDSEC;
            END-ISO-10303-21;
            """));
        for (int save = 0; save < 2; save++)
        {
            var reference = Assert.Single(Assert.Single(model.TypeProducts).Classifications);
            Assert.Equal("Pr_20_93", reference.Identification);
            Assert.Null(reference.Location);
            Assert.Equal("Parent", reference.ParentReference?.Identification);
            var system = Assert.IsType<IfcClassification>(reference.ParentReference?.Classification);
            Assert.Equal("Uniclass", system.Name);
            Assert.Equal(["A,B", "C'D"], system.ReferenceTokens);
            Assert.Empty(Assert.Single(model.AllElements).Classifications);
            model = IfcModel.Open(new StringReader(model.ToStepString()));
        }
    }
}
