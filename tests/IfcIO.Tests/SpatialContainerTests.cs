using IfcIO.Api;
using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

// Elements that a file contains directly in its site or building are contained there again when saved
public class SpatialContainerTests
{
    private static StepFile Read(string step)
    {
        using var reader = new StringReader(step);
        return StepReader.Read(reader);
    }

    private static IfcModel Open(string step)
    {
        using var reader = new StringReader(step);
        return IfcModel.Open(reader);
    }

    // A file with a wall in its storey and a terrain element contained directly in its site or building
    private static string Source(IfcSchema schema, string container)
    {
        var model = IfcModel.Create("Containers", schema);
        model.AddExtrudedRectangle("Wall", 8, 4, 2, ifcType: "IFCWALL");
        model.AddExtrudedRectangle("Terrain", 20, 20, 1, ifcType: "IFCBUILDINGELEMENTPROXY");
        string step = model.ToStepString();
        var file = Read(step);
        var terrain = Assert.Single(file.OfType("IFCBUILDINGELEMENTPROXY"), e => e.GetString(2) == "Terrain");
        var wall = Assert.Single(file.OfType("IFCWALL"));
        var rel = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"));
        var target = Assert.Single(file.OfType(container));
        string original = $"#{rel.Id}={rel.Type}({rel.RawArgs});";
        Assert.Contains(original, step, StringComparison.Ordinal);
        string guid = rel.GetRaw(0)!;
        string history = rel.GetRaw(1) ?? "$";
        string kept = $"#{rel.Id}={rel.Type}({guid},{history},$,$,(#{wall.Id}),#{rel.GetRef(5)});";
        string moved = $"#9001=IFCRELCONTAINEDINSPATIALSTRUCTURE('3vB2YO$MX4xv5uCqZZG05x',{history},$,$,(#{terrain.Id}),#{target.Id});";
        return step.Replace(original, kept + "\n" + moved, StringComparison.Ordinal);
    }

    // A file with a second building under the same site, where the terrain element is contained
    private static string SourceWithSecondBuilding(IfcSchema schema)
    {
        string step = Source(schema, "IFCBUILDING");
        var file = Read(step);
        var terrain = Assert.Single(file.OfType("IFCBUILDINGELEMENTPROXY"), e => e.GetString(2) == "Terrain");
        var firstBuilding = Assert.Single(file.OfType("IFCBUILDING"));
        var firstPlacement = file.Find(firstBuilding.GetRef(5)!)!;
        var terrainRel = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), r => r.GetRefList(4).Contains(terrain.Id));
        string original = $"#{terrainRel.Id}={terrainRel.Type}({terrainRel.RawArgs});";
        string moved = $"#{terrainRel.Id}={terrainRel.Type}({terrainRel.RawArgs});"
            .Replace($",#{firstBuilding.Id}", ",#9002", StringComparison.Ordinal);
        const int secondPlacementId = 9003;
        string secondPlacement = $"#{secondPlacementId}=IFCLOCALPLACEMENT(#{firstPlacement.GetRef(0)},#{firstPlacement.GetRef(1)});";
        string secondBuilding = $"#9002=IFCBUILDING('3vB2YO$MX4xv5uCqZZG05y',{firstBuilding.GetRaw(1) ?? "$"},'Second Building',$,$,#{secondPlacementId},$,$,.ELEMENT.,$,$,$);";
        var site = Assert.Single(file.OfType("IFCSITE"));
        var siteParts = Assert.Single(file.OfType("IFCRELAGGREGATES"), r => r.GetRef(4) == site.Id);
        Assert.Equal([firstBuilding.Id], siteParts.GetRefList(5));
        string parts = $"#{siteParts.Id}={siteParts.Type}({siteParts.RawArgs});";
        Assert.Contains(parts, step, StringComparison.Ordinal);
        step = step.Replace(original, moved, StringComparison.Ordinal)
            .Replace(parts, parts.Replace($"(#{firstBuilding.Id})", $"(#{firstBuilding.Id},#9002)", StringComparison.Ordinal), StringComparison.Ordinal);
        int end = step.LastIndexOf("ENDSEC;", StringComparison.Ordinal);
        return step[..end] + secondPlacement + "\n" + secondBuilding + "\n" + step[end..];
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE", false)]
    [InlineData(IfcSchema.Ifc2x3, "IFCBUILDING", true)]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", true)]
    [InlineData(IfcSchema.Ifc4, "IFCBUILDING", false)]
    public void Save_AFillingWithoutItsOwnContainerUsesThatOfItsHost(IfcSchema schema, string container, bool wallMoves)
    {
        var model = IfcModel.Create("Fillings", schema);
        var wall = model.AddExtrudedRectangle("Wall", 8, 4, 2, ifcType: "IFCWALL");
        var door = model.AddExtrudedRectangle("Door", 1, 4, 2, ifcType: "IFCDOOR");
        model.AddOpening(wall, "Opening", solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(1, 4), 2), filling: door);
        model.AddStorey("Upper", 3000);
        string step = model.ToStepString();
        var file = Read(step);
        var contained = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"));
        string members = $"({string.Join(',', contained.GetRefList(4).Select(id => $"#{id}"))}),#{contained.GetRef(5)}";
        Assert.Contains(members, step, StringComparison.Ordinal);
        step = step.Replace(members, $"(#{Assert.Single(file.OfType("IFCWALL")).Id}),#{Assert.Single(file.OfType(container)).Id}",
            StringComparison.Ordinal);

        var opened = Open(step);
        var hostWall = opened.AllElements.Single(e => e.Name == "Wall");
        if (wallMoves) IfcApi.Spatial.AssignContainer(opened.Storeys.Single(s => s.Name == "Upper"), hostWall);
        string saved = opened.ToStepString();

        string expected = wallMoves ? "IFCBUILDINGSTOREY" : container;
        Assert.Equal(expected, ContainerOf(saved, "Wall"));
        Assert.Equal(expected, ContainerOf(saved, "Door"));
        var written = Read(saved);
        var opening = Assert.Single(written.OfType("IFCOPENINGELEMENT"));
        Assert.Equal(opening.GetRef(5), written.Find(Assert.Single(written.OfType("IFCDOOR")).GetRef(5))!.GetRef(0));
        var reopened = Open(saved);
        Assert.Contains(reopened.Storeys.Single(s => s.Name == (wallMoves ? "Upper" : "Level 1")).Elements, e => e.Name == "Door");
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE", false)]
    [InlineData(IfcSchema.Ifc2x3, "IFCBUILDING", false)]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", false)]
    [InlineData(IfcSchema.Ifc4, "IFCBUILDING", false)]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE", true)]
    [InlineData(IfcSchema.Ifc4, "IFCBUILDING", true)]
    public void Save_OpeningOnlyFillingUsesTheHostsResolvedContainer(IfcSchema schema, string container, bool listed)
    {
        string source = Source(schema, container);
        var file = Read(source);
        var wall = Assert.Single(file.OfType("IFCWALL"));
        var relation = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), r => r.GetRefList(4).Contains(wall.Id));
        string record = $"#{relation.Id}={relation.Type}({relation.RawArgs});";
        var model = Open(source.Replace(record, record.Replace($",#{relation.GetRef(5)});",
            $",#{Assert.Single(file.OfType(container)).Id});", StringComparison.Ordinal), StringComparison.Ordinal));
        var host = Assert.Single(model.AllElements, e => e.Name == "Wall");
        var door = new IfcElement
        {
            Id = 9002,
            GlobalId = "3vB2YO$MX4xv5uCqZZG05z",
            Name = "Door",
            IfcType = "IFCDOOR",
            Solid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(1, 2), 1),
        };
        model.AddOpening(host, "Opening", solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(1, 2), 2), filling: door);
        if (listed) model.AddElement(door, model.AddStorey("Upper", 3000));

        for (int save = 0; save < 2; save++)
        {
            string saved = model.ToStepString();
            var written = Read(saved);
            var writtenWall = Assert.Single(written.OfType("IFCWALL"));
            var writtenDoor = Assert.Single(written.OfType("IFCDOOR"));
            Assert.Equal(door.GlobalId, writtenDoor.GetString(0));
            var hostContainer = Assert.Single(written.OfType(container));
            var doorContainer = listed ? Assert.Single(written.OfType("IFCBUILDINGSTOREY"), e => e.GetString(2) == "Upper") : hostContainer;
            var containments = written.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE");
            Assert.Equal(hostContainer.Id, Assert.Single(containments, r => r.GetRefList(4).Contains(writtenWall.Id)).GetRef(5));
            Assert.Equal(doorContainer.Id, Assert.Single(containments, r => r.GetRefList(4).Contains(writtenDoor.Id)).GetRef(5));
            var opening = Assert.Single(written.OfType("IFCOPENINGELEMENT"));
            var fill = Assert.Single(written.OfType("IFCRELFILLSELEMENT"));
            Assert.Equal(opening.Id, fill.GetRef(4));
            Assert.Equal(writtenDoor.Id, fill.GetRef(5));
            Assert.Equal(opening.GetRef(5), written.Find(writtenDoor.GetRef(5))!.GetRef(0));
            model = Open(saved);
        }
    }

    // The type of the spatial structure element that contains the named element in the saved file
    private static string ContainerOf(string step, string element)
    {
        var file = Read(step);
        int id = file.Entities.Values.Single(e => e.Type is "IFCWALL" or "IFCDOOR" or "IFCWINDOW" or "IFCBUILDINGELEMENTPROXY" && e.GetString(2) == element).Id;
        var rel = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), r => r.GetRefList(4).Contains(id));
        return file.Find(rel.GetRef(5))!.Type;
    }

    // The local placement that the named element's placement is relative to
    private static int? PlacementParentOf(string step, string element)
    {
        var file = Read(step);
        var product = file.Entities.Values.Single(e => e.Type is "IFCWALL" or "IFCDOOR" or "IFCBUILDINGELEMENTPROXY" && e.GetString(2) == element);
        return file.Find(product.GetRef(5)!)!.GetRef(0);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE")]
    [InlineData(IfcSchema.Ifc2x3, "IFCBUILDING")]
    [InlineData(IfcSchema.Ifc4, "IFCBUILDING")]
    public void Save_ContainsAnElementOfTheSiteOrBuildingThereAgain(IfcSchema schema, string container)
    {
        var model = Open(Source(schema, container));
        // The element is still listed in the first storey, as before
        Assert.Contains(model.Storeys[0].Elements, e => e.Name == "Terrain");

        for (int round = 0; round < 2; round++)
        {
            string saved = model.ToStepString();
            Assert.Equal(container, ContainerOf(saved, "Terrain"));
            Assert.Equal("IFCBUILDINGSTOREY", ContainerOf(saved, "Wall"));

            // The element's placement is relative to the same site or building, and the wall's to its storey
            var file = Read(saved);
            Assert.Equal(Assert.Single(file.OfType(container)).GetRef(5), PlacementParentOf(saved, "Terrain"));
            Assert.Equal(Assert.Single(file.OfType("IFCBUILDINGSTOREY")).GetRef(5), PlacementParentOf(saved, "Wall"));
            model = Open(saved);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    public void Save_PreservesContainmentWithStepPrintSeparators(IfcSchema schema, bool wrapElements)
    {
        const string container = "IFCSITE";
        string step = Source(schema, container);
        var file = Read(step);
        var site = Assert.Single(file.OfType(container));
        var relation = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), r => r.GetRef(5) == site.Id);
        string original = $"#{relation.Id}={relation.Type}({relation.RawArgs});";
        string decorated = wrapElements
            ? original.Replace($"{relation.GetRaw(4)},", $@"\N\{relation.GetRaw(4)}\F\,", StringComparison.Ordinal)
            : original.Replace($"#{site.Id});", $@"\N\#{site.Id}\F\);", StringComparison.Ordinal);
        Assert.NotEqual(original, decorated);
        Assert.Equal(container, ContainerOf(Open(step.Replace(original, decorated, StringComparison.Ordinal)).ToStepString(), "Terrain"));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_DoesNotContainAnElementOfASecondBuildingInTheFirst(IfcSchema schema)
    {
        var model = Open(SourceWithSecondBuilding(schema));
        string saved = model.ToStepString();

        // The model writes one building, so the element is saved in its storey instead of the first building
        Assert.Equal("IFCBUILDINGSTOREY", ContainerOf(saved, "Terrain"));
        var file = Read(saved);
        Assert.Equal(Assert.Single(file.OfType("IFCBUILDINGSTOREY")).GetRef(5), PlacementParentOf(saved, "Terrain"));
        Assert.Contains(model.SaveWarnings, w => w.Contains("Terrain", StringComparison.Ordinal));

        var extracted = IfcPatch.Extract(model, e => e.Name == "Terrain");
        Assert.Equal("IFCBUILDINGSTOREY", ContainerOf(extracted.ToStepString(), "Terrain"));
        Assert.Contains(extracted.SaveWarnings, w => w.Contains("Terrain", StringComparison.Ordinal));
    }

    [Fact]
    public void Save_ContainsAnElementMovedToAnotherStoreyInThatStorey()
    {
        var model = Open(Source(IfcSchema.Ifc4, "IFCSITE"));
        var terrain = model.Storeys[0].Elements.Single(e => e.Name == "Terrain");
        model.Storeys[0].Elements.Remove(terrain);
        model.AddStorey("Level 2", 3000).Elements.Add(terrain);

        string saved = model.ToStepString();
        Assert.Equal("IFCBUILDINGSTOREY", ContainerOf(saved, "Terrain"));
        Assert.Equal("Level 2", Assert.Single(Open(saved).Storeys, s => s.Elements.Any(e => e.Name == "Terrain")).Name);
    }

    // The storey that already lists the element is a choice too when the caller names it
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "assign")]
    [InlineData(IfcSchema.Ifc4, "assign")]
    [InlineData(IfcSchema.Ifc4, "remove and add")]
    [InlineData(IfcSchema.Ifc4, "move away and back")]
    public void Save_ContainsAnElementAssignedToItsFirstStoreyInThatStorey(IfcSchema schema, string how)
    {
        var model = Open(Source(schema, "IFCSITE"));
        var ground = model.Storeys[0];
        var terrain = ground.Elements.Single(e => e.Name == "Terrain");
        switch (how)
        {
            case "remove and add":
                ground.Elements.Remove(terrain);
                model.AddElement(terrain, ground);
                break;
            case "move away and back":
                var upper = model.AddStorey("Level 2", 3000);
                ground.Elements.Remove(terrain);
                IfcApi.Spatial.AssignContainer(upper, terrain);
                upper.Elements.Remove(terrain);
                IfcApi.Spatial.AssignContainer(ground, terrain);
                break;
            default:
                IfcApi.Spatial.AssignContainer(ground, terrain);
                break;
        }

        Assert.Single(ground.Elements, e => ReferenceEquals(e, terrain));
        Assert.Equal("IFCBUILDINGSTOREY", ContainerOf(model.ToStepString(), "Terrain"));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false, false)]
    [InlineData(IfcSchema.Ifc2x3, false, true)]
    [InlineData(IfcSchema.Ifc2x3, true, false)]
    [InlineData(IfcSchema.Ifc2x3, true, true)]
    [InlineData(IfcSchema.Ifc4, false, false)]
    [InlineData(IfcSchema.Ifc4, false, true)]
    [InlineData(IfcSchema.Ifc4, true, false)]
    [InlineData(IfcSchema.Ifc4, true, true)]
    public void Save_WritesOneOccurrenceAfterExplicitStoreyAssignment(IfcSchema schema, bool useApi, bool moveUp)
    {
        var model = Open(Source(schema, "IFCSITE"));
        var ground = model.Storeys[0];
        var terrain = Assert.Single(ground.Elements, e => e.Name == "Terrain");
        var target = moveUp ? model.AddStorey("Level 2", 3000) : ground;
        if (useApi)
            IfcApi.Spatial.AssignContainer(target, terrain);
        else
            model.AddElement(terrain, target);

        var file = Read(model.ToStepString());
        var written = Assert.Single(file.OfType("IFCBUILDINGELEMENTPROXY"), e => e.GetString(2) == "Terrain");
        Assert.Equal(terrain.GlobalId, written.GetString(0));
        var relation = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), r => r.GetRefList(4).Contains(written.Id));
        Assert.Equal(Assert.Single(file.OfType("IFCBUILDINGSTOREY"), e => e.GetString(2) == target.Name).Id, relation.GetRef(5));
        Assert.Single(relation.GetRefList(4), id => id == written.Id);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Save_AnElementAlsoAddedToAnotherModelStaysInItsOwnSite(IfcSchema schema, bool useApi)
    {
        var source = Open(Source(schema, "IFCSITE"));
        var terrain = source.Storeys[0].Elements.Single(e => e.Name == "Terrain");
        var destination = IfcModel.Create("Destination", schema);
        if (useApi)
        {
            IfcApi.Spatial.AssignContainer(destination.Storeys[0], terrain);
            IfcApi.Spatial.AssignContainer(destination.Storeys[0], terrain);
        }
        else destination.AddElement(terrain, destination.Storeys[0]);

        Assert.Single(destination.Storeys[0].Elements);
        Assert.Equal("IFCBUILDINGSTOREY", ContainerOf(destination.ToStepString(), "Terrain"));
        Assert.Empty(destination.SaveWarnings);
        Assert.Equal("IFCSITE", ContainerOf(source.ToStepString(), "Terrain"));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void AssignContainer_ChecksMembershipOfStoreysAddedThroughThePublicList(IfcSchema schema, bool sameModel)
    {
        var source = Open(Source(schema, "IFCSITE"));
        var terrain = source.AllElements.Single(e => e.Name == "Terrain");
        var destination = sameModel ? source : IfcModel.Create("Destination", schema);
        var upper = new IfcBuildingStorey { Name = "Upper", Elevation = 3000 };
        destination.Storeys.Add(upper);
        IfcApi.Spatial.AssignContainer(upper, terrain);
        IfcApi.Spatial.AssignContainer(upper, terrain);

        string saved = destination.ToStepString();
        Assert.Equal("IFCBUILDINGSTOREY", ContainerOf(saved, "Terrain"));
        Assert.Equal("Upper", Assert.Single(Open(saved).Storeys, s => s.Elements.Any(e => e.GlobalId == terrain.GlobalId)).Name);
        Assert.Equal(sameModel ? "IFCBUILDINGSTOREY" : "IFCSITE", ContainerOf(source.ToStepString(), "Terrain"));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Save_ANestedElementKeepsItsHostsContainerUnlessItHasItsOwn(IfcSchema schema, bool ownStorey)
    {
        string step = Source(schema, "IFCSITE");
        var file = Read(step);
        int host = Assert.Single(file.OfType("IFCBUILDINGELEMENTPROXY")).Id;
        int nested = Assert.Single(file.OfType("IFCWALL")).Id;
        var rel = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), r => r.GetRefList(4).Contains(nested));
        string contained = $"#{rel.Id}={rel.Type}({rel.RawArgs});";
        string nests = $"#9002=IFCRELNESTS('3vB2YO$MX4xv5uCqZZG05y',{rel.GetRaw(1) ?? "$"},$,$,#{host},(#{nested}));";
        var model = Open(step.Replace(contained, ownStorey ? contained + "\n" + nests : nests, StringComparison.Ordinal));

        string saved = model.ToStepString();
        Assert.Equal("IFCSITE", ContainerOf(saved, "Terrain"));
        Assert.Equal(ownStorey ? "IFCBUILDINGSTOREY" : "IFCSITE", ContainerOf(saved, "Wall"));
    }

    // Only a storey, site or building is a container here, and a storey comes first
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Save_AnElementOfAnUpperStoreyStaysThere(IfcSchema schema, bool alsoInBuilding)
    {
        var source = IfcModel.Create("Upper", schema);
        source.AddExtrudedRectangle("Column", 1, 1, 3, ifcType: "IFCCOLUMN");
        var upper = source.AddStorey("Upper", 3000);
        source.AddExtrudedRectangle("Wall", 8, 4, 2, storey: upper, ifcType: "IFCWALL");
        source.AddExtrudedRectangle("Terrain", 1, 1, 1, storey: upper, ifcType: "IFCBUILDINGELEMENTPROXY");
        source.AddSpace("Room", storey: upper);
        string step = source.ToStepString();
        var file = Read(step);
        int host = Assert.Single(file.OfType("IFCWALL")).Id;
        int part = Assert.Single(file.OfType("IFCBUILDINGELEMENTPROXY")).Id;
        var rel = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), r => r.GetRefList(4).Contains(host));
        string history = rel.GetRaw(1) ?? "$";
        string Contain(int id, string guid, string elements, int container) => $"#{id}={rel.Type}({guid},{history},$,$,({elements}),#{container});\n";
        string storey = Contain(rel.Id, rel.GetRaw(0)!, alsoInBuilding ? $"#{host},#{part}" : $"#{host}", rel.GetRef(5)!.Value);
        string other = Contain(9001, "'3vB2YO$MX4xv5uCqZZG05x'", $"#{part}", Assert.Single(file.OfType(alsoInBuilding ? "IFCBUILDING" : "IFCSPACE")).Id);
        string aggregate = $"#9002=IFCRELAGGREGATES('3vB2YO$MX4xv5uCqZZG05y',{history},$,$,#{host},(#{part}));";
        var model = Open(step.Replace($"#{rel.Id}={rel.Type}({rel.RawArgs});", other + storey + aggregate, StringComparison.Ordinal));

        Assert.Contains(Assert.Single(model.Storeys, s => s.Name == "Upper").Elements, e => e.Name == "Terrain");
        string saved = model.ToStepString();
        Assert.Equal("IFCBUILDINGSTOREY", ContainerOf(saved, "Terrain"));
        Assert.Contains(Assert.Single(Open(saved).Storeys, s => s.Name == "Upper").Elements, e => e.Name == "Terrain");
    }

    // A door in a wall opening returns to the site or building like its host, and stays placed on the opening
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCBUILDING", true, true)]
    [InlineData(IfcSchema.Ifc4, "IFCBUILDING", true, true)]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", true, false)]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", false, true)]
    public void Save_ContainsAFillingWhereItWas(IfcSchema schema, string container, bool wallMoves, bool doorMoves)
    {
        var source = IfcModel.Create("Fillings", schema);
        var wall = source.AddExtrudedRectangle("Wall", 8, 4, 3, ifcType: "IFCWALL");
        var door = source.AddExtrudedRectangle("Door", 1, 4, 2, ifcType: "IFCDOOR");
        source.AddExtrudedRectangle("Column", 1, 1, 3, ifcType: "IFCCOLUMN");
        source.AddOpening(wall, "Opening", solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(1, 4), 2), filling: door);
        string step = source.ToStepString();
        var file = Read(step);
        var rel = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"));
        var moved = file.Entities.Values.Where(e => (wallMoves && e.Type == "IFCWALL") || (doorMoves && e.Type == "IFCDOOR"))
            .Select(e => e.Id).ToList();
        string List(IEnumerable<int> ids) => $"({string.Join(',', ids.Select(id => $"#{id}"))})";
        string history = rel.GetRaw(1) ?? "$";
        step = step.Replace($"#{rel.Id}={rel.Type}({rel.RawArgs});",
            $"#{rel.Id}={rel.Type}({rel.GetRaw(0)},{history},$,$,{List(rel.GetRefList(4).Except(moved))},#{rel.GetRef(5)});\n" +
            $"#9001={rel.Type}('3vB2YO$MX4xv5uCqZZG05x',{history},$,$,{List(moved)},#{Assert.Single(file.OfType(container)).Id});", StringComparison.Ordinal);

        var model = Open(step);
        string saved = model.ToStepString();
        Assert.Equal(wallMoves ? container : "IFCBUILDINGSTOREY", ContainerOf(saved, "Wall"));
        Assert.Equal(doorMoves ? container : "IFCBUILDINGSTOREY", ContainerOf(saved, "Door"));
        Assert.Equal(Assert.Single(Read(saved).OfType("IFCOPENINGELEMENT")).GetRef(5), PlacementParentOf(saved, "Door"));
        Assert.Empty(model.SaveWarnings);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE", null)]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", null)]
    [InlineData(IfcSchema.Ifc2x3, "IFCBUILDING", null)]
    [InlineData(IfcSchema.Ifc4, "IFCBUILDING", null)]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE", "IFCBUILDINGSTOREY")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", "IFCBUILDINGSTOREY")]
    [InlineData(IfcSchema.Ifc2x3, "IFCBUILDINGSTOREY", "IFCBUILDING")]
    [InlineData(IfcSchema.Ifc4, "IFCBUILDINGSTOREY", "IFCBUILDING")]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE", null, "IFCRELAGGREGATES", "same")]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE", null, "IFCRELNESTS", "same")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", null, "IFCRELAGGREGATES", "upper")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", null, "IFCRELNESTS", "same")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", "IFCSPACE")]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE", "IFCSPACE")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", "IFCEXTERNALSPATIALELEMENT", "IFCRELAGGREGATES", "upper")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", "IFCBUILDING", "IFCRELNESTS", "upper")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", null, "IFCRELNESTS", "part")]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE", null, "IFCRELAGGREGATES", "public list")]
    public void Save_FlattenedPartsKeepTheNearestSpatialContainer(IfcSchema schema, string hostContainer, string? partContainer,
        string decomposition = "IFCRELAGGREGATES", string? move = null)
    {
        var source = IfcModel.Create("Assembly containment", schema);
        source.AddExtrudedRectangle("Wall", 8, 4, 2, ifcType: "IFCWALL");
        source.AddExtrudedRectangle("Part", 2, 2, 1, ifcType: "IFCBUILDINGELEMENTPROXY");
        source.AddExtrudedRectangle("Nested part", 1, 1, 1, ifcType: "IFCBUILDINGELEMENTPROXY");
        if (partContainer == "IFCSPACE") source.AddSpace("Office", storey: source.AddStorey("Upper", 3000));
        string step = source.ToStepString();
        var file = Read(step);
        int wall = Assert.Single(file.OfType("IFCWALL")).Id;
        int part = Assert.Single(file.OfType("IFCBUILDINGELEMENTPROXY"), e => e.GetString(2) == "Part").Id;
        int nested = Assert.Single(file.OfType("IFCBUILDINGELEMENTPROXY"), e => e.GetString(2) == "Nested part").Id;
        var relation = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"));
        string history = relation.GetRaw(1) ?? "$";
        bool external = partContainer == "IFCEXTERNALSPATIALELEMENT";
        string externalSpace = external ? $"#9004=IFCEXTERNALSPATIALELEMENT('3vB2YO$MX4xv5uCqZZG05w',{history},'Exterior',$,$,$,$,$,.EXTERNAL.);\n" : "";
        string host = $"#{relation.Id}={relation.Type}({relation.GetRaw(0)},{history},$,$,(#{wall}),#{Assert.Single(file.OfType(hostContainer)).Id});";
        string child = partContainer is null ? "" :
            $"#9001={relation.Type}('3vB2YO$MX4xv5uCqZZG05x',{history},$,$,(#{part}),#{(external ? 9004 : Assert.Single(file.OfType(partContainer)).Id)});\n";
        string aggregates =
            $"#9002={decomposition}('3vB2YO$MX4xv5uCqZZG05y',{history},$,$,#{part},(#{nested}));\n" +
            $"#9003={decomposition}('3vB2YO$MX4xv5uCqZZG05z',{history},$,$,#{wall},(#{part}));";
        step = step.Replace($"#{relation.Id}={relation.Type}({relation.RawArgs});", host + "\n" + externalSpace + child + aggregates,
            StringComparison.Ordinal);

        var imported = Open(step);
        if (external) CheckExternalFallback(imported);
        bool moveHost = move is "same" or "upper" or "public list";
        if (moveHost)
        {
            var target = move == "same" ? imported.Storeys[0] : imported.AddStorey("Upper", 3000);
            var hostElement = imported.AllElements.Single(e => e.Name == "Wall");
            if (move == "public list")
            {
                imported.Storeys[0].Elements.Remove(hostElement);
                target.Elements.Add(hostElement);
            }
            else IfcApi.Spatial.AssignContainer(target, hostElement);
        }
        if (move == "part")
            imported.AddElement(imported.AllElements.Single(e => e.Name == "Part"), imported.AddStorey("Upper", 3000));

        string saved = CheckExternalFallback(imported);
        Check(saved);
        Check(Open(saved).ToStepString());
        Check(CheckExternalFallback(IfcPatch.Extract(imported, _ => true)));
        Check(CheckExternalFallback(IfcPatch.Merge([imported, IfcModel.Create("Other", schema)])));

        string CheckExternalFallback(IfcModel model)
        {
            string written = model.ToStepString();
            if (external)
            {
                Assert.Equal("IFCBUILDINGSTOREY", ContainerOf(written, "Part"));
                Assert.Contains(model.SaveWarnings, w => w.Contains("Element 'Part'", StringComparison.Ordinal)
                    && w.Contains("storey 'Level 1'", StringComparison.Ordinal));
            }
            return written;
        }

        void Check(string written)
        {
            Assert.Equal(moveHost ? "IFCBUILDINGSTOREY" : hostContainer, ContainerOf(written, "Wall"));
            var reopened = Read(written);
            foreach (string name in new[] { "Part", "Nested part" })
            {
                string expected = external || partContainer == "IFCSPACE" || move == "part" || (partContainer is null && moveHost)
                    ? "IFCBUILDINGSTOREY" : partContainer ?? hostContainer;
                Assert.Equal(expected, ContainerOf(written, name));
                string storey = !external && (partContainer == "IFCSPACE" || move is "upper" or "part" or "public list") ? "Upper" : imported.Storeys[0].Name;
                Assert.Equal(Assert.Single(reopened.OfType(expected), e => expected != "IFCBUILDINGSTOREY" || e.GetString(2) == storey).GetRef(5),
                    PlacementParentOf(written, name));
            }
        }
    }

    // Parts without containment of their own go where their host is moved, in a copy too, and also when the file
    // contains neither of them
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE", "IFCRELAGGREGATES", "extract")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", "IFCRELNESTS", "extract")]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE", "IFCRELNESTS", "merge")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", "IFCRELAGGREGATES", "merge")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", "IFCRELAGGREGATES", "extract, then merge")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", "IFCRELAGGREGATES", "extract without the middle part")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", "IFCRELAGGREGATES", "merge", "IFCSITE")]
    [InlineData(IfcSchema.Ifc4, "IFCBUILDINGSTOREY", "IFCRELAGGREGATES", "extract")]
    [InlineData(IfcSchema.Ifc2x3, null, "IFCRELAGGREGATES", "none")]
    [InlineData(IfcSchema.Ifc4, null, "IFCRELNESTS", "none")]
    [InlineData(IfcSchema.Ifc2x3, null, "IFCRELNESTS", "extract")]
    [InlineData(IfcSchema.Ifc4, null, "IFCRELAGGREGATES", "merge")]
    public void Save_PartsFollowTheirMovedHost(IfcSchema schema, string? hostContainer, string decomposition, string patch,
        string? partContainer = null)
    {
        var source = IfcModel.Create("Moved assembly", schema);
        source.AddExtrudedRectangle("Wall", 8, 4, 2, ifcType: "IFCWALL");
        source.AddExtrudedRectangle("Part", 2, 2, 1, ifcType: "IFCBUILDINGELEMENTPROXY");
        source.AddExtrudedRectangle("Nested part", 1, 1, 1, ifcType: "IFCBUILDINGELEMENTPROXY");
        string step = source.ToStepString();
        var file = Read(step);
        int wall = Assert.Single(file.OfType("IFCWALL")).Id;
        int part = Assert.Single(file.OfType("IFCBUILDINGELEMENTPROXY"), e => e.GetString(2) == "Part").Id;
        int nested = Assert.Single(file.OfType("IFCBUILDINGELEMENTPROXY"), e => e.GetString(2) == "Nested part").Id;
        var relation = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"));
        string history = relation.GetRaw(1) ?? "$";
        string Contain(string id, string guid, int element, string container) =>
            $"#{id}={relation.Type}({guid},{history},$,$,(#{element}),#{Assert.Single(file.OfType(container)).Id});\n";
        string containment = hostContainer is null ? ""
            : Contain($"{relation.Id}", relation.GetRaw(0)!, wall, hostContainer);
        if (partContainer is not null) containment += Contain("9001", "'3vB2YO$MX4xv5uCqZZG05x'", part, partContainer);
        string decompositions =
            $"#9002={decomposition}('3vB2YO$MX4xv5uCqZZG05y',{history},$,$,#{part},(#{nested}));\n" +
            $"#9003={decomposition}('3vB2YO$MX4xv5uCqZZG05z',{history},$,$,#{wall},(#{part}));";
        var model = Open(step.Replace($"#{relation.Id}={relation.Type}({relation.RawArgs});", containment + decompositions,
            StringComparison.Ordinal));

        static bool Kept(IfcElement element) => element.Name != "Part";
        model = patch switch
        {
            "extract" => IfcPatch.Extract(model, _ => true),
            "merge" => IfcPatch.Merge([model, IfcModel.Create("Other", schema)]),
            "extract, then merge" => IfcPatch.Merge([IfcPatch.Extract(model, _ => true), IfcModel.Create("Other", schema)]),
            "extract without the middle part" => IfcPatch.Extract(model, Kept),
            _ => model,
        };
        var host = model.AllElements.Single(e => e.Name == "Wall");
        var upper = model.AddStorey("Upper", 3000);
        // An element that the file did not contain in a site or building is taken off its storey before it is moved
        if (hostContainer != "IFCSITE") model.Storeys[0].Elements.Remove(host);
        IfcApi.Spatial.AssignContainer(upper, host);

        string saved = model.ToStepString();
        Check(saved);
        Check(Open(saved).ToStepString());

        void Check(string written)
        {
            var reopened = Read(written);
            var storey = Assert.Single(reopened.OfType("IFCBUILDINGSTOREY"), e => e.GetString(2) == "Upper");
            string[] names = patch == "extract without the middle part" ? ["Wall", "Nested part"] : ["Wall", "Part", "Nested part"];
            foreach (string name in names)
            {
                string expected = name == "Wall" ? "IFCBUILDINGSTOREY" : partContainer ?? "IFCBUILDINGSTOREY";
                Assert.Equal(expected, ContainerOf(written, name));
                var container = expected == "IFCBUILDINGSTOREY" ? storey : Assert.Single(reopened.OfType(expected));
                Assert.Equal(container.GetRef(5), PlacementParentOf(written, name));
            }
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE", -3000)]
    [InlineData(IfcSchema.Ifc2x3, "IFCBUILDING", 3000)]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", 3000)]
    [InlineData(IfcSchema.Ifc4, "IFCBUILDING", -3000)]
    public void Merge_UsesTheSameFallbackStoreyBeforeAndAfterSave(IfcSchema schema, string container, int elevation)
    {
        var model = Open(Source(schema, container));
        var other = IfcModel.Create("Other", schema);
        other.AddStorey("Other storey", elevation);
        var merged = IfcPatch.Merge([model, other]);
        var terrain = model.AllElements.Single(e => e.Name == "Terrain");
        string expected = elevation < 0 ? "Other storey" : model.Storeys[0].Name;
        for (int round = 0; round < 2; round++)
        {
            Assert.Equal(expected, Assert.Single(merged.Storeys, s => s.Elements.Any(e => e.GlobalId == terrain.GlobalId)).Name);
            string saved = merged.ToStepString();
            Assert.Equal(container, ContainerOf(saved, "Terrain"));
            merged = Open(saved);
            Assert.Equal(terrain.GetEffectiveMesh()!.BoundingBox, merged.AllElements.Single(e => e.GlobalId == terrain.GlobalId).GetEffectiveMesh()!.BoundingBox);
        }
    }

    // A file with a wall in its storey and a door without containment of its own, which fills the wall's opening or
    // is aggregated in the wall
    private static string SourceWithInheritedDoor(IfcSchema schema, string link)
    {
        var model = IfcModel.Create("Inherited door", schema);
        var wall = model.AddExtrudedRectangle("Wall", 8, 4, 3, ifcType: "IFCWALL");
        var door = model.AddExtrudedRectangle("Door", 1, 4, 2, ifcType: "IFCDOOR");
        if (link == "filling")
            model.AddOpening(wall, "Opening", solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(1, 4), 2), filling: door);
        string step = model.ToStepString();
        var file = Read(step);
        int wallId = Assert.Single(file.OfType("IFCWALL")).Id;
        int doorId = Assert.Single(file.OfType("IFCDOOR")).Id;
        var rel = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"));
        string history = rel.GetRaw(1) ?? "$";
        string kept = $"#{rel.Id}={rel.Type}({rel.GetRaw(0)},{history},$,$,(#{wallId}),#{rel.GetRef(5)});";
        if (link == "part")
            kept += $"\n#9002=IFCRELAGGREGATES('3vB2YO$MX4xv5uCqZZG05y',{history},$,$,#{wallId},(#{doorId}));";
        return step.Replace($"#{rel.Id}={rel.Type}({rel.RawArgs});", kept, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Save_FirstAttachmentInheritsContainmentOnlyForAnUnassignedImportedDoor(IfcSchema schema, bool assigned)
    {
        var source = IfcModel.Create("First attachment", schema);
        source.AddExtrudedRectangle("Wall", 8, 4, 3, ifcType: "IFCWALL");
        source.AddExtrudedRectangle("Door", 1, 4, 2, ifcType: "IFCDOOR");
        string step = source.ToStepString();
        var file = Read(step);
        var writtenWall = Assert.Single(file.OfType("IFCWALL"));
        var door = Assert.Single(file.OfType("IFCDOOR"));
        var site = Assert.Single(file.OfType("IFCSITE"));
        var rel = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"));
        string history = rel.GetRaw(1) ?? "$";
        string containment = $"#{rel.Id}={rel.Type}({rel.GetRaw(0)},{history},$,$,(#{writtenWall.Id}),#{site.Id});";
        if (assigned)
            containment += $"\n#9001={rel.Type}('3vB2YO$MX4xv5uCqZZG05x',{history},$,$,(#{door.Id}),#{rel.GetRef(5)});";
        var model = Open(step.Replace($"#{rel.Id}={rel.Type}({rel.RawArgs});", containment, StringComparison.Ordinal));
        var host = Assert.Single(model.Storeys[0].Elements, e => e.GlobalId == writtenWall.GetString(0));
        var filling = Assert.Single(model.Storeys[0].Elements, e => e.GlobalId == door.GetString(0));
        Assert.Empty(host.Openings);

        model.AddOpening(host, "New opening", solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(1, 4), 2), filling: filling);
        for (int save = 0; save < 2; save++)
        {
            string saved = model.ToStepString();
            var result = Read(saved);
            Assert.Equal("IFCSITE", ContainerOf(saved, "Wall"));
            Assert.Equal(assigned ? "IFCBUILDINGSTOREY" : "IFCSITE", ContainerOf(saved, "Door"));
            var opening = Assert.Single(result.OfType("IFCOPENINGELEMENT"));
            var fill = Assert.Single(result.OfType("IFCRELFILLSELEMENT"));
            Assert.Equal(opening.Id, fill.GetRef(4));
            Assert.Equal(Assert.Single(result.OfType("IFCDOOR"), e => e.GetString(0) == filling.GlobalId).Id, fill.GetRef(5));
            Assert.Equal(opening.GetRef(5), PlacementParentOf(saved, "Door"));
            model = Open(saved);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE", "detach")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", "detach")]
    [InlineData(IfcSchema.Ifc4, "IFCBUILDING", "detach")]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE", "attach")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", "attach")]
    [InlineData(IfcSchema.Ifc4, "IFCBUILDING", "attach")]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE", "move the opening")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", "assign, then attach")]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE", "attach", "extract")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", "attach", "extract")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", "attach", "merge")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", "attach", "extract the door alone, then add walls")]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE", "attach, then detach", "extract")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", "attach, then detach", "extract")]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE", "attach, then detach", "merge")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", "attach, then detach", "merge")]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE", "attach, then detach", "extract the door alone, then add walls")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", "attach, then detach", "extract the door alone, then add walls")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", "detach before saving", "extract")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", "attach, then detach", "extract the door twice")]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE", "detach", "extract")]
    [InlineData(IfcSchema.Ifc4, "IFCBUILDING", "detach", "merge")]
    public void Save_AFillingFollowsTheOpeningItIsInNow(IfcSchema schema, string container, string change, string? patch = null)
    {
        var source = IfcModel.Create("Refilled", schema);
        var wall = source.AddExtrudedRectangle("Wall", 8, 4, 3, ifcType: "IFCWALL");
        var door = source.AddExtrudedRectangle("Door", 1, 4, 2, ifcType: "IFCDOOR");
        source.AddExtrudedRectangle("Other wall", 8, 4, 3, storey: source.AddStorey("Upper", 3000), ifcType: "IFCWALL");
        source.AddOpening(wall, "Opening", solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(1, 4), 2), filling: door);
        string step = source.ToStepString();
        var file = Read(step);
        int wallId = Assert.Single(file.OfType("IFCWALL"), e => e.GetString(2) == "Wall").Id;
        var rel = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), r => r.GetRefList(4).Contains(wallId));
        // Only the wall is contained in the site or building; the door has no container of its own
        var model = Open(step.Replace($"#{rel.Id}={rel.Type}({rel.RawArgs});",
            $"#{rel.Id}={rel.Type}({rel.GetRaw(0)},{rel.GetRaw(1) ?? "$"},$,$,(#{wallId}),#{Assert.Single(file.OfType(container)).Id});",
            StringComparison.Ordinal));
        if (patch == "extract") model = IfcPatch.Extract(model, _ => true);
        if (patch == "merge") model = IfcPatch.Merge([model, IfcModel.Create("Other", schema)]);
        if (patch is "extract the door alone, then add walls" or "extract the door twice")
        {
            model = IfcPatch.Extract(model, e => e.Name == "Door");
            if (patch == "extract the door twice") model = IfcPatch.Extract(model, _ => true);
            model.AddExtrudedRectangle("Wall", 8, 4, 3, ifcType: "IFCWALL");
            model.AddExtrudedRectangle("Other wall", 8, 4, 3, storey: model.AddStorey("Upper", 3000), ifcType: "IFCWALL");
        }

        var host = model.AllElements.Single(e => e.Name == "Wall");
        var otherHost = model.AllElements.Single(e => e.Name == "Other wall");
        var filling = model.AllElements.Single(e => e.Name == "Door");
        // Extract and Merge copy no openings, so there the door follows the copy of its wall until it is put in one
        if (patch is null) Assert.Same(filling, Assert.Single(host.Openings).Filling);
        if (patch is not null) Assert.Equal(container, ContainerOf(model.ToStepString(), "Door"));

        if (change == "assign, then attach") IfcApi.Spatial.AssignContainer(model.Storeys[0], filling);
        if (change == "move the opening")
        {
            var opening = Assert.Single(host.Openings);
            host.Openings.Remove(opening);
            otherHost.Openings.Add(opening);
        }
        else
        {
            foreach (var opening in host.Openings) opening.Filling = null;
            if (change != "detach")
            {
                var opening = model.AddOpening(otherHost, "New opening", solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(1, 4), 2),
                    filling: change == "detach before saving" ? null : filling);
                if (change == "detach before saving") opening.Filling = filling;
                if (change == "attach, then detach") Check(model.ToStepString(), "Upper", attached: true);
                if (change is "attach, then detach" or "detach before saving") opening.Filling = null;
            }
        }

        string expected = change is "attach" or "move the opening" ? "Upper" : model.Storeys[0].Name;
        string saved = model.ToStepString();
        bool attached = change is "attach" or "move the opening" or "assign, then attach";
        Check(saved, expected, attached);
        Check(Open(saved).ToStepString(), expected, attached);

        void Check(string written, string expectedStorey, bool attached)
        {
            Assert.Equal("IFCBUILDINGSTOREY", ContainerOf(written, "Door"));
            Assert.Equal(expectedStorey, ContainerNameOf(written, "Door"));
            var result = Read(written);
            var parent = !attached
                ? Assert.Single(result.OfType("IFCBUILDINGSTOREY"), e => e.GetString(2) == expectedStorey)
                : Assert.Single(result.OfType("IFCOPENINGELEMENT"), e => e.GetString(2) != "Opening" || change == "move the opening");
            Assert.Equal(parent.GetRef(5), PlacementParentOf(written, "Door"));
            if (attached)
            {
                var fill = Assert.Single(result.OfType("IFCRELFILLSELEMENT"));
                Assert.Equal(parent.Id, fill.GetRef(4));
                Assert.Equal(Assert.Single(result.OfType("IFCDOOR"), e => e.GetString(0) == filling.GlobalId).Id, fill.GetRef(5));
            }
            else Assert.Empty(result.OfType("IFCRELFILLSELEMENT"));
        }
    }

    // A wall contained directly in the site or building, with a window that has no containment of its own if asked for
    private static IfcModel OpenWallOfTheSiteOrBuilding(IfcSchema schema, string container, string? unassigned)
    {
        var source = IfcModel.Create("Nested fillings", schema);
        source.AddExtrudedRectangle("Wall", 8, 4, 3, ifcType: "IFCWALL");
        if (unassigned is not null) source.AddExtrudedRectangle("Unassigned", 1, 1, 1, ifcType: unassigned);
        string step = source.ToStepString();
        var file = Read(step);
        var rel = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"));
        return Open(step.Replace($"#{rel.Id}={rel.Type}({rel.RawArgs});",
            $"#{rel.Id}={rel.Type}({rel.GetRaw(0)},{rel.GetRaw(1) ?? "$"},$,$,(#{Assert.Single(file.OfType("IFCWALL")).Id}),#{Assert.Single(file.OfType(container)).Id});",
            StringComparison.Ordinal));
    }

    private static IfcElement Unlisted(int id, string name, string type) => new()
    {
        Id = id,
        Name = name,
        IfcType = type,
        Solid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(1, 2), 1),
    };

    private static void Fill(IfcModel model, IfcElement host, IfcElement filling) =>
        model.AddOpening(host, $"Opening of {host.Name}", solid: new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(1, 2), 2),
            filling: filling);

    // Follows each wall of the file through its openings and fillings. Each occurrence has one containment, that of its
    // wall, and each is placed relative to what holds it. Returns the container and name of each wall's container.
    private static List<(string Type, string? Name)> CheckFillingChains(string step, int depth)
    {
        var file = Read(step);
        var containments = file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE").ToList();
        var walls = file.OfType("IFCWALL").ToList();
        Assert.Equal(walls.Count * depth, file.OfType("IFCOPENINGELEMENT").Count());
        Assert.Equal(walls.Count * depth, file.OfType("IFCRELFILLSELEMENT").Count());
        Assert.Equal(walls.Count * depth, file.OfType("IFCDOOR").Count() + file.OfType("IFCWINDOW").Count());
        return walls.Select(wall =>
        {
            int containerId = Assert.Single(containments, r => r.GetRefList(4).Contains(wall.Id)).GetRef(5)!.Value;
            var container = file.Find(containerId)!;
            var host = wall;
            Assert.Equal(container.GetRef(5), file.Find(wall.GetRef(5)!)!.GetRef(0));
            for (int level = 0; level < depth; level++)
            {
                var voids = Assert.Single(file.OfType("IFCRELVOIDSELEMENT"), r => r.GetRef(4) == host.Id);
                var opening = file.Find(voids.GetRef(5))!;
                Assert.Equal(host.GetRef(5), file.Find(opening.GetRef(5)!)!.GetRef(0));
                var fills = Assert.Single(file.OfType("IFCRELFILLSELEMENT"), r => r.GetRef(4) == opening.Id);
                host = file.Find(fills.GetRef(5))!;
                Assert.Equal(opening.GetRef(5), file.Find(host.GetRef(5)!)!.GetRef(0));
                Assert.Equal(containerId, Assert.Single(containments, r => r.GetRefList(4).Contains(host.Id)).GetRef(5));
            }
            return (container.Type, container.GetString(2));
        }).ToList();
    }

    // A filling that no storey lists is contained with the listed element above it, and so is what fills its openings,
    // whether only its opening holds that too or a storey lists it without containment of its own
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE", false)]
    [InlineData(IfcSchema.Ifc2x3, "IFCBUILDING", true)]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", true)]
    [InlineData(IfcSchema.Ifc4, "IFCBUILDING", false)]
    public void Save_ContainsNestedFillingsWithTheListedElementAboveThem(IfcSchema schema, string container, bool listedWindow)
    {
        var model = OpenWallOfTheSiteOrBuilding(schema, container, listedWindow ? "IFCWINDOW" : null);
        var wall = Assert.Single(model.AllElements, e => e.Name == "Wall");
        var door = Unlisted(9001, "Door", "IFCDOOR");
        Fill(model, wall, door);
        Fill(model, door, listedWindow ? Assert.Single(model.AllElements, e => e.Name == "Unassigned") : Unlisted(9002, "Window", "IFCWINDOW"));
        Assert.DoesNotContain(door, model.AllElements);
        // A listed window before its wall is placed first, from the wall's container through the door
        model.Storeys[0].Elements.Reverse();

        string saved = model.ToStepString();
        Assert.Equal(container, Assert.Single(CheckFillingChains(saved, 2)).Type);
        Assert.Equal(container, Assert.Single(CheckFillingChains(Open(saved).ToStepString(), 2)).Type);
        Assert.Equal(container, Assert.Single(CheckFillingChains(IfcPatch.Extract(model, _ => true).ToStepString(), 2)).Type);
        var merged = IfcPatch.Merge([model, model]);
        Assert.Equal([container, container], CheckFillingChains(merged.ToStepString(), 2).Select(c => c.Type));
        // A window extracted without the elements above it keeps their container
        if (listedWindow)
            Assert.Equal(container, ContainerOf(IfcPatch.Extract(model, e => e.Name == "Unassigned").ToStepString(), "Unassigned"));

        // The fillings go with their host, and only with their own copy of it
        var moved = merged.AllElements.First(e => e.Name == "Wall");
        IfcApi.Spatial.AssignContainer(merged.AddStorey("Upper", 3000), moved);
        Assert.Equal(new[] { "IFCBUILDINGSTOREY", container }.Order(StringComparer.Ordinal),
            CheckFillingChains(merged.ToStepString(), 2).Select(c => c.Type).Order(StringComparer.Ordinal));
        IfcApi.Spatial.AssignContainer(model.AddStorey("Upper", 3000), wall);
        Assert.Equal(("IFCBUILDINGSTOREY", "Upper"), Assert.Single(CheckFillingChains(model.ToStepString(), 2)));
    }

    // Each copy of a host gets its own copy of the filling a storey lists, contained with that host
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCSITE", "extract")]
    [InlineData(IfcSchema.Ifc4, "IFCBUILDING", "extract")]
    [InlineData(IfcSchema.Ifc2x3, "IFCBUILDING", "merge")]
    [InlineData(IfcSchema.Ifc4, "IFCSITE", "merge")]
    public void Copy_AFillingOfAHostListedTwiceFollowsItsOwnHost(IfcSchema schema, string container, string patch)
    {
        var source = OpenWallOfTheSiteOrBuilding(schema, container, "IFCDOOR");
        var wall = Assert.Single(source.AllElements, e => e.Name == "Wall");
        Fill(source, wall, Assert.Single(source.AllElements, e => e.Name == "Unassigned"));
        source.Storeys[0].Elements.Add(wall);
        var other = IfcModel.Create("Other", schema);
        other.AddStorey("Below", -3000);

        var copy = patch == "extract" ? IfcPatch.Extract(source, _ => true) : IfcPatch.Merge([source, other]);
        Assert.Equal([container, container], CheckFillingChains(copy.ToStepString(), 1).Select(c => c.Type));

        var upper = copy.AddStorey("Upper", 3000);
        foreach (var (moved, index) in copy.AllElements.Where(e => e.Name == "Wall").ToList().Select((e, i) => (e, i)))
        {
            IfcApi.Spatial.AssignContainer(upper, moved);
            var expected = Enumerable.Repeat("IFCBUILDINGSTOREY", index + 1).Concat(Enumerable.Repeat(container, 1 - index));
            Assert.Equal(expected.Order(StringComparer.Ordinal),
                CheckFillingChains(copy.ToStepString(), 1).Select(c => c.Type).Order(StringComparer.Ordinal));
        }
    }

    private static string? ContainerNameOf(string step, string element)
    {
        var file = Read(step);
        int id = file.Entities.Values.Single(e => e.Type is "IFCWALL" or "IFCDOOR" or "IFCBUILDINGELEMENTPROXY" && e.GetString(2) == element).Id;
        var rel = Assert.Single(file.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), r => r.GetRefList(4).Contains(id));
        return file.Find(rel.GetRef(5))!.GetString(2);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("filling")]
    [InlineData("part")]
    public void Extract_SingleOccurrenceDoesNotAllocateWithTheSizeOfAFlatModel(string? link)
    {
        // The unselected door really follows its wall
        if (link is not null)
        {
            var linked = Open(SourceWithInheritedDoor(IfcSchema.Ifc4, link));
            var upper = linked.AddStorey("Upper", 3000);
            var wall = linked.AllElements.Single(e => e.Name == "Wall");
            linked.Storeys[0].Elements.Remove(wall);
            IfcApi.Spatial.AssignContainer(upper, wall);
            Assert.Equal("Upper", ContainerNameOf(linked.ToStepString(), "Door"));
        }

        long AllocatedByExtracting(int count)
        {
            var source = link is null ? IfcModel.Create("Flat model") : Open(SourceWithInheritedDoor(IfcSchema.Ifc4, link));
            var storey = Assert.Single(source.Storeys);
            var selected = new IfcElement { Id = 1000, Name = "Selected" };
            storey.Elements.Add(selected);
            for (int i = 1; i < count; i++)
                storey.Elements.Add(new IfcElement { Id = 1000 + i, Name = "Proxy" });
            Func<IfcElement, bool> keep = element => ReferenceEquals(element, selected);
            IfcPatch.Extract(source, keep);

            long before = GC.GetAllocatedBytesForCurrentThread();
            var extracted = IfcPatch.Extract(source, keep);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(selected.Name, Assert.Single(extracted.AllElements).Name);
            return bytes;
        }

        long small = AllocatedByExtracting(1_000);
        long large = AllocatedByExtracting(150_000);
        Assert.True(large <= small + 64 * 1024, $"Extraction allocated {small:N0} bytes on the small model and {large:N0} on the large model.");
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ExtractAndMerge_KeepTheSiteContainer(IfcSchema schema)
    {
        var model = Open(Source(schema, "IFCSITE"));
        var other = IfcModel.Create("Other", schema);
        other.AddExtrudedRectangle("Column", 1, 1, 3, ifcType: "IFCCOLUMN");

        Assert.Equal("IFCSITE", ContainerOf(IfcPatch.Extract(model, _ => true).ToStepString(), "Terrain"));
        string merged = IfcPatch.Merge([other, model]).ToStepString();
        Assert.Equal("IFCSITE", ContainerOf(merged, "Terrain"));
        Assert.Equal("IFCBUILDINGSTOREY", ContainerOf(merged, "Wall"));
    }
}
