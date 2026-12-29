using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

// Extract and Merge copy spaces, openings with their fillings, the ports of both, grid locations, and the groups,
// systems and zones of what they copy
public class MergeExtractModelDataTests
{
    // A wall with a door in an opening, two connected pipes in a system, and a room bounded by the wall
    private static IfcModel Source(IfcSchema schema)
    {
        var model = IfcModel.Create("Source", schema);
        var wall = model.AddExtrudedRectangle("Wall", 300, 4000, 2700, ifcType: "IFCWALL");
        wall.GridLocation = "A-1";
        var door = new IfcElement
        {
            Id = 900,
            Name = "Door",
            IfcType = "IFCDOOR",
            Solid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(80, 980), 2080),
        };
        door.GetOrCreatePropertySet("Pset_DoorCommon").Add("FireRating", "EI30");
        model.AddOpening(wall, "DoorOpening", solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(300, 1000), 2100), filling: door);


        var pipeA = model.AddExtrudedCircle("PipeA", 50, 1000, ifcType: "IFCPIPESEGMENT");
        var pipeB = model.AddExtrudedCircle("PipeB", 50, 1000, ifcType: "IFCPIPESEGMENT");
        var portA = IfcModel.AddDistributionPort(pipeA, "A-End", IfcFlowDirection.Source, new IfcVector3(0, 0, 1000));
        var portB = IfcModel.AddDistributionPort(pipeB, "B-Start", IfcFlowDirection.Sink);
        IfcModel.ConnectPorts(portA, portB);
        model.AddSystem("Water", "PLUMBING", [pipeA, pipeB]);
        model.AddGroup("Envelope", elements: [wall]);

        var room = model.AddSpace("Room", "101", grossFloorArea: 12);
        room.Boundaries.Add(new IfcSpaceBoundary { Name = "WallSide", RelatedBuildingElement = wall });
        model.AddZone("Office", "OCCUPANCY", [room]);
        return model;
    }

    private static IfcModel Reopen(IfcModel model)
    {
        using var reader = new StringReader(model.ToStepString());
        return IfcModel.Open(reader);
    }

    private static void AssertCopied(IfcModel source, IfcModel copy)
    {
        var sourceObjects = source.AllElements.Concat(source.AllSpaces).Concat(source.AllOpenings).ToHashSet(ReferenceEqualityComparer.Instance);
        var wall = Assert.Single(copy.AllElements, e => e.Name == "Wall");
        Assert.Equal("A-1", wall.GridLocation);
        var opening = Assert.Single(wall.Openings);
        Assert.Equal("DoorOpening", opening.Name);
        Assert.Equal("Door", opening.Filling?.Name);
        Assert.Equal("EI30", opening.Filling!.PropertySets.Single().GetValue("FireRating"));
        Assert.DoesNotContain(opening, sourceObjects);
        Assert.DoesNotContain(opening.Filling, sourceObjects);

        var pipeA = Assert.Single(copy.AllElements, e => e.Name == "PipeA");
        var pipeB = Assert.Single(copy.AllElements, e => e.Name == "PipeB");
        var portA = Assert.Single(pipeA.Ports);
        Assert.Same(pipeA, portA.HostElement);
        Assert.Equal(new IfcVector3(0, 0, 1000), portA.Position);
        Assert.Same(Assert.Single(pipeB.Ports), portA.ConnectedPort);
        Assert.Same(portA, pipeB.Ports[0].ConnectedPort);

        var water = Assert.Single(copy.Systems);
        Assert.Equal("PLUMBING", water.SystemType);
        Assert.Equal([pipeA, pipeB], water.Elements);
        Assert.Same(wall, Assert.Single(Assert.Single(copy.Groups).Elements));

        var room = Assert.Single(copy.AllSpaces);
        Assert.Equal("101", room.SpaceNumber);
        Assert.Equal(12, room.GrossFloorArea);
        Assert.Same(wall, Assert.Single(room.Boundaries).RelatedBuildingElement);
        Assert.Same(room, Assert.Single(Assert.Single(copy.Zones).Spaces));
        Assert.DoesNotContain(room, sourceObjects);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Extract_CopiesTheModelDataOfWhatItKeeps(IfcSchema schema)
    {
        var source = Source(schema);
        AssertCopied(source, IfcPatch.Extract(source, _ => true));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_CopiesTheModelDataOfEveryModel(IfcSchema schema)
    {
        var other = IfcModel.Create("Other", schema);
        other.AddExtrudedRectangle("Column", 400, 400, 3000, ifcType: "IFCCOLUMN");
        var source = Source(schema);
        var merged = IfcPatch.Merge([other, source]);
        AssertCopied(source, merged);
        Assert.Contains(merged.AllElements, e => e.Name == "Column");
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_ConvertsSpacesAndOpeningsInAnotherLengthUnit(IfcSchema schema)
    {
        var source = IfcModel.Create("Metre source", schema);
        source.LengthUnit = IfcLengthUnit.Metre;
        var room = source.AddSpace("Room", grossFloorArea: 12);
        room.Solid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(4, 3), 3);
        room.Boundaries.Add(new IfcSpaceBoundary
        {
            PhysicalOrVirtual = IfcPhysicalOrVirtual.Virtual,
            ConnectionGeometry = IfcMesh.Create(1, "Face", [new(0, 0, 0), new(4, 0, 0), new(4, 0, 3)], [0, 1, 2]),
        });
        var quantities = new IfcQuantitySet("Room quantities");
        quantities.AddArea("GrossFloorArea", 12);
        quantities.AddLength("ClearHeight", 2.7);
        room.QuantitySets.Add(quantities);
        var wall = source.AddExtrudedRectangle("Wall", 0.3, 4, 3, ifcType: "IFCWALL");
        var panel = new IfcElement
        {
            Id = 900,
            Name = "Panel",
            IfcType = "IFCBUILDINGELEMENTPROXY",
            Solid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(0.08, 0.98), 2.08),
        };
        var opening = source.AddOpening(wall, "Opening", solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(0.3, 1), 2.1), filling: panel);
        IfcModel.AddDistributionPort(opening, "Sleeve", position: new IfcVector3(0, 0, 1.5));

        var target = IfcModel.Create("Target", schema);
        target.LengthUnit = IfcLengthUnit.Millimetre;
        var merged = IfcModel.Merge([target, source]);
        Assert.Equal(4000, Assert.Single(Assert.Single(merged.AllSpaces).Boundaries).ConnectionGeometry!.Vertices[1].X, 6);
        Assert.Equal(1500, Assert.Single(merged.AllPorts).Position.Z, 6);
        Assert.Equal(4, ((IfcRectangleProfileDef)room.Solid.Profile).XDim);

        var saved = Reopen(merged);
        Assert.Contains(merged.SaveWarnings, warning => warning.Contains("connection geometry is not written", StringComparison.Ordinal));
        Assert.Equal(IfcLengthUnit.Millimetre, saved.LengthUnit);
        var space = Assert.Single(saved.AllSpaces);
        AssertBox(space, 4000, 3000, 3000);
        Assert.Equal(12, space.GrossFloorArea);
        Assert.Equal(2700, Assert.Single(space.QuantitySets, q => q.Name == "Room quantities").GetLength("ClearHeight")!.Value, 6);
        var savedOpening = Assert.Single(saved.AllOpenings);
        AssertBox(savedOpening, 300, 1000, 2100);
        AssertBox(savedOpening.Filling!, 80, 980, 2080);

        static void AssertBox(IfcElement element, double x, double y, double depth)
        {
            var solid = Assert.IsType<IfcExtrudedAreaSolid>(element.Solid);
            var profile = Assert.IsType<IfcRectangleProfileDef>(solid.Profile);
            Assert.Equal(x, profile.XDim, 6);
            Assert.Equal(y, profile.YDim, 6);
            Assert.Equal(depth, solid.Depth, 6);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_WritesBoundariesWithoutAnElementAsTheSchemaAllows(IfcSchema schema)
    {
        var source = IfcModel.Create("Open plan", IfcSchema.Ifc2x3);
        var room = source.AddSpace("Room");
        room.Boundaries.Add(new IfcSpaceBoundary { Name = "Open side", PhysicalOrVirtual = IfcPhysicalOrVirtual.Virtual });
        var wall = source.AddExtrudedRectangle("Partition", 100, 1500, 2700, ifcType: "IFCBUILDINGELEMENTPROXY");
        room.Boundaries.Add(new() { Name = "Partition", RelatedBuildingElement = wall });
        // Create a valid IFC2x3 boundary with an explicit NOTDEFINED and omitted element.
        var inputText = source.ToStepString().Replace("'Open side',$,", "'Unclassified',$,", StringComparison.Ordinal)
            .Replace(",$,$,.VIRTUAL.,.INTERNAL.", ",$,$,\\N\\.NOTDEFINED.\\F\\,.INTERNAL.", StringComparison.Ordinal);
        using var inputReader = new StringReader(inputText);
        var input = IfcModel.Open(inputReader);
        var importedRoom = Assert.Single(input.AllSpaces);
        Assert.Equal(IfcPhysicalOrVirtual.NotDefined, Assert.Single(importedRoom.Boundaries, b => b.Name == "Unclassified").PhysicalOrVirtual);
        importedRoom.Boundaries.Add(new() { Name = "Open side", PhysicalOrVirtual = IfcPhysicalOrVirtual.Virtual });
        importedRoom.Boundaries.Add(new() { Name = "Unknown wall" });

        var extracted = input.Extract(_ => true);
        extracted.Schema = schema;
        foreach (var copy in new[] { extracted, IfcModel.Merge([IfcModel.Create("Other", schema), input]) })
        {
            using var reader = new StringReader(copy.ToStepString());
            var step = StepReader.Read(reader);
            var boundaries = step.OfType("IFCRELSPACEBOUNDARY").ToDictionary(b => b.GetString(2)!);
            Assert.Equal("IFCBUILDINGELEMENTPROXY", step.Find(boundaries["Partition"].GetRef(5))!.Type);
            Assert.DoesNotContain("Unknown wall", boundaries.Keys);
            Assert.Contains(copy.SaveWarnings, warning => warning.Contains("'Unknown wall'", StringComparison.Ordinal));
            if (schema == IfcSchema.Ifc2x3)
            {
                Assert.Equal(".NOTDEFINED.", boundaries["Unclassified"].Arguments[7]);
                Assert.Null(boundaries["Unclassified"].GetRef(5));
                Assert.Null(boundaries["Open side"].GetRef(5));
                Assert.Single(copy.SaveWarnings);
            }
            else
            {
                Assert.DoesNotContain("Unclassified", boundaries.Keys);
                Assert.Contains(copy.SaveWarnings, warning => warning.Contains("'Unclassified'", StringComparison.Ordinal));
                Assert.Equal("IFCVIRTUALELEMENT", step.Find(boundaries["Open side"].GetRef(5))!.Type);
            }
        }
    }

    // A storey that lists a wall twice writes it twice, so the second copy needs its own GlobalId
    [Fact]
    public void Extract_GivesAnElementListedTwiceTwoCopies()
    {
        var source = Source(IfcSchema.Ifc4);
        var wall = Assert.Single(source.AllElements, e => e.Name == "Wall");
        wall.GlobalId = IfcGuid.NewGuid();
        Assert.Single(source.Storeys).Elements.Add(wall);
        var copies = source.Extract(_ => true).AllElements.Where(e => e.Name == "Wall").ToArray();
        Assert.Equal(2, copies.Length);
        Assert.Equal(wall.GlobalId, copies[0].GlobalId);
        Assert.NotEqual(copies[0].GlobalId, copies[1].GlobalId);
        Assert.All(copies, copy => Assert.Equal("DoorOpening", Assert.Single(copy.Openings).Name));
    }
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Copies_RetainLinksToAnOpeningOnlyFilling(IfcSchema schema)
    {
        var source = Source(schema);
        var door = Assert.Single(source.AllOpenings).Filling!;
        Assert.DoesNotContain(door, source.AllElements);
        source.AddGroup("Doors", elements: [door]);
        Assert.Single(source.AllSpaces).Boundaries.Add(new IfcSpaceBoundary { Name = "DoorSide", RelatedBuildingElement = door });

        foreach (var copy in new[] { source.Extract(_ => true), IfcModel.Merge([IfcModel.Create("Other", schema), source]) })
        {
            var filling = Assert.Single(copy.AllOpenings).Filling;
            Assert.Same(filling, Assert.Single(Assert.Single(copy.Groups, g => g.Name == "Doors").Elements));
            var reopened = Reopen(copy);
            var writtenDoor = Assert.Single(reopened.AllElements, e => e.Name == "Door");
            Assert.Same(writtenDoor, Assert.Single(reopened.AllOpenings).Filling);
            Assert.Same(writtenDoor, Assert.Single(Assert.Single(reopened.Groups, g => g.Name == "Doors").Elements));
            Assert.Same(writtenDoor, Assert.Single(Assert.Single(reopened.AllSpaces).Boundaries, b => b.Name == "DoorSide").RelatedBuildingElement);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Copies_KeepAnOpeningInItsGroupWithoutContainingItInTheStorey(IfcSchema schema)
    {
        var source = Source(schema);
        var opening = Assert.Single(source.AllOpenings);
        opening.Material = new IfcMaterial { Name = "Air" };
        source.AddGroup("Voids", elements: [opening]);

        foreach (var copy in new[] { source.Extract(_ => true), IfcModel.Merge([IfcModel.Create("Other", schema), source]) })
        {
            using var reader = new StringReader(copy.ToStepString());
            var step = StepReader.Read(reader);
            int openingId = Assert.Single(step.OfType("IFCRELVOIDSELEMENT")).GetRef(5)!.Value;
            int groupId = Assert.Single(step.OfType("IFCGROUP"), g => g.GetString(2) == "Voids").Id;
            var membership = Assert.Single(step.OfType("IFCRELASSIGNSTOGROUP"), rel => rel.GetRef(6) == groupId);
            Assert.Equal(openingId, Assert.Single(membership.GetRefList(4)));
            Assert.DoesNotContain(openingId, step.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE").SelectMany(rel => rel.GetRefList(4)));
            // The schemas forbid a material on an opening.
            Assert.DoesNotContain(openingId, step.OfType("IFCRELASSOCIATESMATERIAL").SelectMany(rel => rel.GetRefList(4)));

            var reopened = Reopen(copy);
            Assert.Same(Assert.Single(reopened.AllOpenings), Assert.Single(Assert.Single(reopened.Groups, g => g.Name == "Voids").Elements));
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Copies_WriteTheDefinitionsOfAnOpeningOnlyFilling(IfcSchema schema)
    {
        var source = Source(schema);
        var filling = Assert.Single(source.AllOpenings).Filling!;
        Assert.DoesNotContain(filling, source.AllElements);
        var quantities = new IfcQuantitySet("Panel quantities");
        quantities.AddLength("PanelWidth", 980);
        filling.QuantitySets.Add(quantities);

        foreach (var copy in new[] { source.Extract(_ => true), IfcModel.Merge([IfcModel.Create("Other", schema), source]) })
        {
            var saved = Reopen(copy);
            for (int i = 0; i < 2; i++, saved = Reopen(saved))
            {
                var panel = Assert.Single(saved.AllOpenings).Filling!;
                Assert.Same(panel, Assert.Single(saved.AllElements, e => e.Name == "Door"));
                Assert.Equal("EI30", Assert.Single(panel.PropertySets).GetValue("FireRating"));
                Assert.Equal(980, Assert.Single(panel.QuantitySets, q => q.Name == "Panel quantities").GetLength("PanelWidth"));
            }
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Copies_KeepPortsOwnedByAnOpeningOnlyFilling(IfcSchema schema)
    {
        var source = Source(schema);
        var filling = Assert.Single(source.AllOpenings).Filling!;
        filling.IfcType = "IFCPIPESEGMENT";
        var supply = IfcModel.AddDistributionPort(filling, "Filling port", IfcFlowDirection.Source);
        var peer = source.AddExtrudedCircle("Peer", 50, 1000, ifcType: "IFCPIPESEGMENT");
        IfcModel.ConnectPorts(supply, IfcModel.AddDistributionPort(peer, "Peer port", IfcFlowDirection.Sink));
        foreach (var copy in new[] { source.Extract(_ => true), IfcModel.Merge([IfcModel.Create("Other", schema), source]) })
        {
            var copiedPort = Assert.Single(Assert.Single(copy.AllOpenings).Filling!.Ports);
            Assert.Equal("Peer port", copiedPort.ConnectedPort?.Name);
            var reopened = Reopen(copy);
            var writtenFilling = Assert.Single(reopened.AllOpenings).Filling!;
            var writtenPort = Assert.Single(writtenFilling.Ports);
            Assert.Same(writtenFilling, writtenPort.HostElement);
            Assert.Same(Assert.Single(Assert.Single(reopened.AllElements, e => e.Name == "Peer").Ports), writtenPort.ConnectedPort);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Copies_WriteSpaceBoundariesToProductsOnLaterStoreys(IfcSchema schema)
    {
        var source = IfcModel.Create("Two levels", schema);
        var room = source.AddSpace("Lower room");
        var upper = source.AddStorey("Upper", 3000);
        var wall = source.AddExtrudedRectangle("Upper wall", 300, 4000, 2700, storey: upper, ifcType: "IFCWALL");
        room.Boundaries.Add(new IfcSpaceBoundary { RelatedBuildingElement = wall });

        foreach (var copy in new[] { source.Extract(_ => true), IfcModel.Merge([IfcModel.Create("Other", schema), source]) })
        {
            using var reader = new StringReader(copy.ToStepString());
            var step = IfcIO.Core.StepReader.Read(reader);
            var boundary = Assert.Single(step.OfType("IFCRELSPACEBOUNDARY"));
            Assert.Equal(Assert.Single(step.OfType("IFCWALL")).Id, boundary.GetRef(5));
            var reopened = Reopen(copy);
            Assert.Same(Assert.Single(reopened.AllElements), Assert.Single(Assert.Single(reopened.AllSpaces).Boundaries).RelatedBuildingElement);
        }
    }

    [Theory]
    [InlineData(".PARKING.", null)]
    [InlineData(".USERDEFINED.", "Loading vestibule")]
    public void Copies_KeepTheIfc4SpaceSubtype(string token, string? label)
    {
        var source = IfcModel.Create("Space subtypes", IfcSchema.Ifc4);
        var authored = source.AddSpace("Room");
        authored.ImportedIfc4PredefinedType = token;
        authored.ObjectType = label;
        source = Reopen(source);
        var imported = Assert.Single(source.AllSpaces);
        Assert.Equal(token, imported.ImportedIfc4PredefinedType);
        Assert.Equal(label, imported.ObjectType);
        foreach (var copy in new[] { source.Extract(_ => true), IfcModel.Merge([IfcModel.Create("Other", IfcSchema.Ifc4), source]) })
        {
            using var reader = new StringReader(copy.ToStepString());
            var space = Assert.Single(IfcIO.Core.StepReader.Read(reader).OfType("IFCSPACE"));
            Assert.Equal(token, space.GetRaw(9));
            Assert.Equal(label, space.GetString(4));
        }
    }

    // A reopened door is a storey element and its opening's filling; the copies keep both roles in one copy
    [Fact]
    public void ExtractAndMerge_KeepAReopenedFillingOnce()
    {
        var reopened = Reopen(Source(IfcSchema.Ifc4));
        foreach (var copy in new[] { IfcPatch.Extract(reopened, _ => true), IfcPatch.Merge([IfcModel.Create("Other"), reopened]) })
        {
            var door = Assert.Single(copy.AllElements, e => e.Name == "Door");
            Assert.Same(door, Assert.Single(Assert.Single(copy.AllElements, e => e.Name == "Wall").Openings).Filling);
        }
    }

    [Fact]
    public void Extract_LeavesOutTheLinksToWhatItDoesNotKeep()
    {
        var source = Reopen(Source(IfcSchema.Ifc4));
        var extracted = IfcPatch.Extract(source, e => e.Name is "Wall" or "PipeA");

        var wall = Assert.Single(extracted.AllElements, e => e.Name == "Wall");
        Assert.Null(Assert.Single(wall.Openings).Filling);
        Assert.Null(Assert.Single(Assert.Single(extracted.AllElements, e => e.Name == "PipeA").Ports).ConnectedPort);
        Assert.Equal(["PipeA"], Assert.Single(extracted.Systems).Elements.Select(e => e.Name));
        Assert.Same(wall, Assert.Single(Assert.Single(extracted.Groups).Elements));
        Assert.Empty(extracted.AllSpaces);
        Assert.Empty(extracted.Zones);
    }

    [Fact]
    public void Merge_GivesTheCopiesOfAModelMergedTwiceTheirOwnGlobalIds()
    {
        var source = Reopen(Source(IfcSchema.Ifc4));
        var merged = IfcPatch.Merge([source, source]);

        Assert.Equal(2, merged.AllSpaces.Count());
        Assert.Equal(4, merged.AllPorts.Count());
        var ids = merged.AllElements.Select(e => e.GlobalId).Concat(merged.AllSpaces.Select(s => s.GlobalId))
            .Concat(merged.AllOpenings.Select(o => o.GlobalId)).Concat(merged.AllPorts.Select(p => p.GlobalId)).ToList();
        Assert.All(ids, id => Assert.False(string.IsNullOrEmpty(id)));
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_KeepsLinksWithinEachOccurrenceOfARepeatedInput(IfcSchema schema)
    {
        var source = Reopen(Source(schema));
        var merged = IfcPatch.Merge([source, source]);
        var reopened = Reopen(merged);
        for (int i = 0; i < 2; i++)
        {
            IfcElement Locate(string name) => Assert.Single(reopened.AllElements,
                e => e.GlobalId == merged.AllElements.Where(m => m.Name == name).ElementAt(i).GlobalId);
            var wall = Locate("Wall");
            Assert.Same(Locate("Door"), Assert.Single(wall.Openings).Filling);
            var pipeA = Locate("PipeA");
            var pipeB = Locate("PipeB");
            var portA = Assert.Single(pipeA.Ports);
            var portB = Assert.Single(pipeB.Ports);
            Assert.Same(portB, portA.ConnectedPort);
            Assert.Same(portA, portB.ConnectedPort);
            var room = Assert.Single(reopened.AllSpaces, s => s.GlobalId == merged.AllSpaces.ElementAt(i).GlobalId);
            Assert.Same(wall, Assert.Single(room.Boundaries).RelatedBuildingElement);
            Assert.Same(wall, Assert.Single(reopened.Groups[i].Elements));
            Assert.Equal([pipeA, pipeB], reopened.Systems[i].Elements.OrderBy(e => e.Name));
            Assert.Same(room, Assert.Single(reopened.Zones[i].Spaces));
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_WritesUniqueRootIdsForSeparatelyOpenedCopies(IfcSchema schema)
    {
        var text = Source(schema).ToStepString();
        using var first = new StringReader(text);
        using var second = new StringReader(text);
        var left = IfcModel.Open(first);
        var right = IfcModel.Open(second);
        right.Groups[0].GlobalId = left.AllElements.First().GlobalId!;
        var merged = IfcPatch.Merge([left, right]);
        using var reader = new StringReader(merged.ToStepString());
        // No non-root in this fixture has a compressed GUID as its first attribute.
        var ids = IfcIO.Core.StepReader.Read(reader).Entities.Values.Select(entity => entity.GetString(0))
            .OfType<string>().Where(id => id.Length == 22).ToArray();
        Assert.True(ids.Length > 20);
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(left.Systems[0].GlobalId, merged.Systems[0].GlobalId);
        Assert.Equal(left.Zones[0].GlobalId, merged.Zones[0].GlobalId);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_SavesTheCopiedModelData(IfcSchema schema)
    {
        var other = IfcModel.Create("Other", schema);
        other.AddExtrudedRectangle("Column", 400, 400, 3000, ifcType: "IFCCOLUMN");
        var reopened = Reopen(IfcPatch.Merge([other, Source(schema)]));

        var wall = Assert.Single(reopened.AllElements, e => e.Name == "Wall");
        Assert.Equal("Door", Assert.Single(wall.Openings).Filling?.Name);
        var pipeA = Assert.Single(reopened.AllElements, e => e.Name == "PipeA");
        Assert.Equal("PipeB", Assert.Single(pipeA.Ports).ConnectedPort?.HostElement?.Name);
        Assert.Equal(["PipeA", "PipeB"], Assert.Single(reopened.Systems).Elements.Select(e => e.Name).Order());
        var room = Assert.Single(reopened.AllSpaces);
        Assert.Equal("Room", Assert.Single(Assert.Single(reopened.Zones).Spaces).Name);
        Assert.Equal("Wall", Assert.Single(room.Boundaries).RelatedBuildingElement?.Name);
    }
}
