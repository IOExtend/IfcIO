using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

// Extract and Merge copy spaces, openings with their fillings, ports with their connections, material sets, grid
// locations, and the groups, systems and zones of what they copy
public class MergeExtractModelDataTests
{
    // A wall with a door in an opening and a layer set, two connected pipes in a system, and a room bounded by the wall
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
        var concrete = new IfcMaterial { Name = "Concrete" };
        model.AssignMaterialLayerSet(wall, model.AddMaterialLayerSet("Wall 300",
            [new IfcMaterialLayer { Material = concrete, LayerThickness = 300 }]));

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
        Assert.Equal("Wall 300", wall.MaterialLayerSet?.ForLayerSet.LayerSetName);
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
    [InlineData("port")]
    [InlineData("layer set")]
    [InlineData("profile set")]
    public void Merge_RefusesUnconvertedPortAndMaterialLengths(string data)
    {
        var source = IfcModel.Create("Metre source", IfcSchema.Ifc4);
        source.LengthUnit = IfcLengthUnit.Metre;
        var element = source.AddExtrudedRectangle("Product", 0.3, 4, 3, ifcType: "IFCPIPESEGMENT");
        switch (data)
        {
            case "port":
                IfcModel.AddDistributionPort(element, "Outlet", position: new IfcVector3(0, 0, 3));
                break;
            case "layer set":
                source.AssignMaterialLayerSet(element, source.AddMaterialLayerSet("Layers",
                    [new IfcMaterialLayer(new IfcMaterial { Name = "Concrete" }, 0.1)]), offset: 0.012);
                break;
            case "profile set":
                source.AssignMaterialProfileSet(element, source.AddMaterialProfileSet("Profiles",
                    [new IfcMaterialProfile(new IfcRectangleProfileDef(0.1, 0.2))]));
                break;
        }

        var millimetres = IfcModel.Create("Millimetre target", IfcSchema.Ifc4);
        millimetres.LengthUnit = IfcLengthUnit.Millimetre;
        var error = Assert.Throws<NotSupportedException>(() => IfcModel.Merge([millimetres, source]));
        Assert.Contains("length unit", error.Message, StringComparison.OrdinalIgnoreCase);
        millimetres.LengthUnit = IfcLengthUnit.Metre;
        var retained = Assert.Single(IfcModel.Merge([millimetres, source]).AllElements);
        switch (data)
        {
            case "port": Assert.Equal(3, Assert.Single(retained.Ports).Position.Z); break;
            case "layer set":
                var usage = retained.MaterialLayerSet!;
                Assert.Equal(0.1, Assert.Single(usage.ForLayerSet.Layers).LayerThickness);
                Assert.Equal(0.012, usage.OffsetFromReferenceLine);
                break;
            case "profile set":
                var profile = Assert.Single(retained.MaterialProfileSet!.ForProfileSet.MaterialProfiles);
                Assert.Equal(0.1, Assert.IsType<IfcRectangleProfileDef>(profile.Profile).XDim);
                break;
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    public void Merge_RefusesUnconvertedSpaceOrOpeningLengths(IfcSchema schema, bool space)
    {
        var source = IfcModel.Create("Metre source", schema);
        source.LengthUnit = IfcLengthUnit.Metre;
        if (space)
        {
            var room = source.AddSpace("Room");
            room.Solid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(4, 3), 3);
            var area = new IfcQuantitySet("Room quantities");
            area.AddArea("GrossFloorArea", 12);
            room.QuantitySets.Add(area);
        }
        else
        {
            var wall = source.AddExtrudedRectangle("Wall", 0.3, 4, 3, ifcType: "IFCWALL");
            var panel = new IfcElement
            {
                Id = 900,
                Name = "Panel",
                IfcType = "IFCBUILDINGELEMENTPROXY",
                Solid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(0.08, 0.98), 2.08),
            };
            source.AddOpening(wall, "Opening", solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(0.3, 1), 2.1), filling: panel);
        }

        var target = IfcModel.Create("Target", schema);
        target.LengthUnit = IfcLengthUnit.Millimetre;
        var error = Assert.Throws<NotSupportedException>(() => IfcModel.Merge([target, source]));
        Assert.Contains("length unit", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(space ? "Room" : "Opening", error.Message, StringComparison.Ordinal);

        target.LengthUnit = IfcLengthUnit.Metre;
        var saved = Reopen(IfcModel.Merge([target, source]));
        Assert.Equal(IfcLengthUnit.Metre, saved.LengthUnit);
        if (space)
        {
            var room = Assert.Single(saved.AllSpaces);
            Assert.Equal(12, room.GrossFloorArea);
            Assert.Equal(4, Assert.IsType<IfcRectangleProfileDef>(Assert.IsType<IfcExtrudedAreaSolid>(room.Solid).Profile).XDim);
        }
        else
        {
            var opening = Assert.Single(saved.AllOpenings);
            Assert.Equal(1, Assert.IsType<IfcRectangleProfileDef>(Assert.IsType<IfcExtrudedAreaSolid>(opening.Solid).Profile).YDim);
            Assert.Equal(0.98, Assert.IsType<IfcRectangleProfileDef>(Assert.IsType<IfcExtrudedAreaSolid>(opening.Filling!.Solid).Profile).YDim);
        }
    }

    [Fact]
    public void Copies_RegisterEachAttachedMaterialSetOnceForValidation()
    {
        var source = Source(IfcSchema.Ifc4);
        var wall = Assert.Single(source.AllElements, e => e.Name == "Wall");
        var layerSet = wall.MaterialLayerSet!.ForLayerSet;
        layerSet.Layers[0].LayerThickness = -1;
        var profileSet = source.AddMaterialProfileSet("Steel section", [new IfcMaterialProfile(new IfcRectangleProfileDef(100, 200))]);
        foreach (var pipe in source.AllElements.Where(e => e.Name.StartsWith("Pipe", StringComparison.Ordinal)))
        {
            source.AssignMaterialLayerSet(pipe, layerSet);
            source.AssignMaterialProfileSet(pipe, profileSet);
        }
        foreach (var copy in new[] { source.Extract(_ => true), IfcModel.Merge([source, source]) })
        {
            var retainedLayers = Assert.Single(copy.MaterialLayerSets);
            var retainedProfiles = Assert.Single(copy.MaterialProfileSets);
            Assert.All(copy.AllElements, e => Assert.Same(retainedLayers, e.MaterialLayerSet?.ForLayerSet));
            Assert.All(copy.AllElements.Where(e => e.Name != "Wall"), e => Assert.Same(retainedProfiles, e.MaterialProfileSet?.ForProfileSet));
            Assert.Single(copy.Validate().Issues, issue => issue.RuleId == "IFC_LAYER_THICKNESS");
        }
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
        source.AddGroup("Voids", elements: [Assert.Single(source.AllOpenings)]);

        foreach (var copy in new[] { source.Extract(_ => true), IfcModel.Merge([IfcModel.Create("Other", schema), source]) })
        {
            using var reader = new StringReader(copy.ToStepString());
            var step = StepReader.Read(reader);
            int openingId = Assert.Single(step.OfType("IFCRELVOIDSELEMENT")).GetRef(5)!.Value;
            int groupId = Assert.Single(step.OfType("IFCGROUP"), g => g.GetString(2) == "Voids").Id;
            var membership = Assert.Single(step.OfType("IFCRELASSIGNSTOGROUP"), rel => rel.GetRef(6) == groupId);
            Assert.Equal(openingId, Assert.Single(membership.GetRefList(4)));
            Assert.DoesNotContain(openingId, step.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE").SelectMany(rel => rel.GetRefList(4)));

            var reopened = Reopen(copy);
            Assert.Same(Assert.Single(reopened.AllOpenings), Assert.Single(Assert.Single(reopened.Groups, g => g.Name == "Voids").Elements));
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Copies_WriteOpeningOnlyFillingMaterialAndDefinitions(IfcSchema schema)
    {
        var source = Source(schema);
        var filling = Assert.Single(source.AllOpenings).Filling!;
        Assert.DoesNotContain(filling, source.AllElements);
        source.AssignMaterialLayerSet(filling, source.AddMaterialLayerSet("Panel layers",
            [new IfcMaterialLayer(new IfcMaterial { Name = "Timber" }, 80)]), offset: 4);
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
                var usage = Assert.IsType<IfcMaterialLayerSetUsage>(panel.MaterialLayerSet);
                Assert.Equal("Panel layers", usage.ForLayerSet.LayerSetName);
                Assert.Equal(80, Assert.Single(usage.ForLayerSet.Layers).LayerThickness);
                Assert.Equal(4, usage.OffsetFromReferenceLine);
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
    public void Copies_WriteThePortAttributesDeclaredByTheSchema(IfcSchema schema)
    {
        var model = IfcModel.Create("Port attributes", schema);
        var inlet = model.AddExtrudedCircle("Inlet", 50, 1000, ifcType: "IFCPIPESEGMENT");
        var outlet = model.AddExtrudedCircle("Outlet", 50, 1000, ifcType: "IFCPIPESEGMENT");
        var sourcePort = IfcModel.AddDistributionPort(inlet, "Supply", IfcFlowDirection.Source, systemType: "Legacy water loop");
        var sinkPort = IfcModel.AddDistributionPort(outlet, "Return", IfcFlowDirection.Sink, systemType: "Legacy water loop");
        IfcModel.ConnectPorts(sourcePort, sinkPort);
        string text = model.ToStepString();
        if (schema == IfcSchema.Ifc4)
        {
            using var original = new StringReader(text);
            foreach (var port in IfcIO.Core.StepReader.Read(original).OfType("IFCDISTRIBUTIONPORT"))
            {
                var args = port.Arguments.Take(8).ToArray();
                args[4] = "'Water connection'";
                text = text.Replace(port.RawArgs, string.Join(',', args) + ",.PIPE.,.DOMESTICCOLDWATER.", StringComparison.Ordinal);
            }
        }
        using var input = new StringReader(text);
        var source = IfcModel.Open(input);
        Assert.Equal(2, source.AllPorts.Count());

        foreach (var copy in new[] { source.Extract(_ => true), IfcModel.Merge([IfcModel.Create("Other", schema), source]) })
        {
            using var output = new StringReader(copy.ToStepString());
            var step = IfcIO.Core.StepReader.Read(output);
            var ports = step.OfType("IFCDISTRIBUTIONPORT").ToArray();
            Assert.Equal(2, ports.Length);
            foreach (var port in ports)
            {
                Assert.Equal(schema == IfcSchema.Ifc4 ? 10 : 8, port.Arguments.Count);
                Assert.Equal(schema == IfcSchema.Ifc4 ? "Water connection" : "Legacy water loop", port.GetString(4));
                if (schema == IfcSchema.Ifc4)
                {
                    Assert.Equal(".PIPE.", port.GetRaw(8));
                    Assert.Equal(".DOMESTICCOLDWATER.", port.GetRaw(9));
                }
                var attachment = Assert.Single(step.OfType("IFCRELCONNECTSPORTTOELEMENT"), rel => rel.GetRef(4) == port.Id);
                Assert.Equal(port.GetString(2) == "Supply" ? "Inlet" : "Outlet", step.Find(attachment.GetRef(5))?.GetString(2));
            }
            var link = Assert.Single(step.OfType("IFCRELCONNECTSPORTS"));
            Assert.Equal("Supply", step.Find(link.GetRef(4))?.GetString(2));
            Assert.Equal("Return", step.Find(link.GetRef(5))?.GetString(2));
        }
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
        Assert.Equal("Wall 300", wall.MaterialLayerSet?.ForLayerSet.LayerSetName);
        var pipeA = Assert.Single(reopened.AllElements, e => e.Name == "PipeA");
        Assert.Equal("PipeB", Assert.Single(pipeA.Ports).ConnectedPort?.HostElement?.Name);
        Assert.Equal(["PipeA", "PipeB"], Assert.Single(reopened.Systems).Elements.Select(e => e.Name).Order());
        var room = Assert.Single(reopened.AllSpaces);
        Assert.Equal("Room", Assert.Single(Assert.Single(reopened.Zones).Spaces).Name);
        Assert.Equal("Wall", Assert.Single(room.Boundaries).RelatedBuildingElement?.Name);
    }
}
