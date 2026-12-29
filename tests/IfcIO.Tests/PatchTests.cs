using IfcIO.Core;
using IfcIO.Diff;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class PatchTests
{
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, -1e308, false, true)]
    [InlineData(IfcSchema.Ifc2x3, -1e307, true, true)]
    [InlineData(IfcSchema.Ifc2x3, -1e308, false, false)]
    [InlineData(IfcSchema.Ifc2x3, -1e307, true, false)]
    [InlineData(IfcSchema.Ifc4, -1e308, false, true)]
    [InlineData(IfcSchema.Ifc4, -1e307, true, true)]
    [InlineData(IfcSchema.Ifc4, -1e308, false, false)]
    [InlineData(IfcSchema.Ifc4, -1e307, true, false)]
    [InlineData(IfcSchema.Ifc2x3, -1e308, false, false, true)]
    [InlineData(IfcSchema.Ifc2x3, -1e307, true, false, true)]
    [InlineData(IfcSchema.Ifc4, -1e308, false, false, true)]
    [InlineData(IfcSchema.Ifc4, -1e307, true, false, true)]
    public void ResetCoordinates_DoesNotMoveBodiesWhenAPlacedPortWouldOverflow(
        IfcSchema schema, double portX, bool canReset, bool withSite, bool synthesizedSite = false)
    {
        const double bodyX = 8e307;
        var source = IfcModel.Create("Port reset", schema);
        source.LengthUnit = IfcLengthUnit.Metre;
        source.UseTessellationInIfc4 = true;
        if (!synthesizedSite)
        {
            source.SiteOrigin = new IfcVector3(12000, 40, 5);
            source.SiteOmitted = !withSite;
            source.BuildingOutsideSite = !withSite;
        }
        source.AddMesh("Panel", [new(bodyX, 0, 0), new(bodyX, 2, 0), new(bodyX, 0, 3)], [0, 1, 2],
            ifcType: "IFCBUILDINGELEMENTPROXY");
        var host = new IfcElement { Id = 90, Name = "Duct", IfcType = schema == IfcSchema.Ifc4 ? "IFCDUCTSEGMENT" : "IFCFLOWSEGMENT" };
        source.AddElement(host);
        IfcModel.AddDistributionPort(host, "Outlet", IfcFlowDirection.Source, new IfcVector3(portX, 2, 3));

        var model = synthesizedSite ? source : Reopen(source);
        var panel = Assert.Single(model.AllElements, e => e.Name == "Panel");
        var before = panel.GetEffectiveMesh()!.Vertices.ToArray();
        Assert.Equal(bodyX, before[0].X);
        Assert.Equal(portX, Assert.Single(model.AllPorts).Position.X);
        var site = model.SiteOrigin;

        Assert.Equal(canReset, model.ResetCoordinates(out var offset));
        Assert.Equal(canReset ? new IfcVector3(-bodyX, -1, 0) : IfcVector3.Zero, offset);
        var expectedPort = new IfcVector3(portX, 2, 3) + offset;
        Assert.Equal(expectedPort, Assert.Single(model.AllPorts).Position);
        Assert.Equal(before.Select(v => v + offset), panel.GetEffectiveMesh()!.Vertices);
        Assert.Equal(withSite ? site + offset : site, model.SiteOrigin);

        var reopened = Reopen(model);
        Assert.Equal(expectedPort, Assert.Single(reopened.AllPorts).Position);
        Assert.Equal(before.Select(v => v + offset), Assert.Single(reopened.AllElements, e => e.Name == "Panel").GetEffectiveMesh()!.Vertices);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_RoundTripsSubMicrometreElevationAndLength(IfcSchema schema)
    {
        var target = IfcModel.Create("Metres", schema);
        target.LengthUnit = IfcLengthUnit.Metre;
        target.Storeys.Clear();
        var source = IfcModel.Create("Millimetres", schema);
        var level = source.AddStorey("Detail", 0.0004);
        var proxy = new IfcElement { Id = 1, Name = "Detail", IfcType = "IfcBuildingElementProxy" };
        var dimensions = new IfcQuantitySet("Dimensions");
        dimensions.AddLength("Length", 0.0004);
        proxy.QuantitySets.Add(dimensions);
        level.Elements.Add(proxy);

        var merged = IfcPatch.Merge([target, source]);
        var reopened = Reopen(merged);
        Assert.Equal(4e-7, Assert.Single(reopened.Storeys, s => s.Name == "Detail").Elevation, 15);
        var proxyAfter = Assert.Single(reopened.AllElements);
        var length = Assert.IsType<IfcQuantityLength>(Assert.Single(Assert.Single(proxyAfter.QuantitySets).Quantities));
        Assert.Equal(4e-7, length.LengthValue, 15);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Merge_RejectsOverflowingConvertedLengths(IfcSchema schema, bool elevation)
    {
        var target = IfcModel.Create("Millimetres", schema);
        var source = IfcModel.Create("Metres", schema);
        source.LengthUnit = IfcLengthUnit.Metre;
        var level = source.AddStorey("Detail", elevation ? 1e306 : 1);
        var proxy = new IfcElement { Id = 1, Name = "Detail", IfcType = "IfcBuildingElementProxy" };
        var dimensions = new IfcQuantitySet("Dimensions");
        dimensions.AddLength("Length", elevation ? 1 : 1e306);
        proxy.QuantitySets.Add(dimensions);
        level.Elements.Add(proxy);

        var exception = Assert.Throws<InvalidDataException>(() => IfcPatch.Merge([target, source]));
        Assert.Contains(elevation ? "elevation" : "length quantity", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(elevation ? 1e306 : 1, level.Elevation);
        Assert.Equal(elevation ? 1 : 1e306, Assert.IsType<IfcQuantityLength>(Assert.Single(dimensions.Quantities)).LengthValue);
    }

    [Fact]
    public void Purge_RemovesEmptyPropertySetsAndEmptyStoreys()
    {
        var model = IfcModel.Create("Purge Test", IfcSchema.Ifc4);
        var activeStorey = model.AddStorey("Level 1", 0.0);
        var emptyStorey = model.AddStorey("Unused Level", 3000.0);

        var wall = new IfcElement { Id = 1, Name = "Wall", IfcType = "IfcWall" };

        // Valid pset
        var validPset = new IfcPropertySet { Name = "Pset_WallCommon" };
        validPset.Add("LoadBearing", true);
        wall.PropertySets.Add(validPset);

        // Empty pset
        var emptyPset = new IfcPropertySet { Name = "Pset_Empty" };
        wall.PropertySets.Add(emptyPset);

        // Duplicate pset
        var dupPset = new IfcPropertySet { Name = "Pset_WallCommon" };
        dupPset.Add("LoadBearing", true);
        wall.PropertySets.Add(dupPset);

        activeStorey.Elements.Add(wall);

        var stats = model.Purge();

        Assert.Equal(2, stats.RemovedPropertySets);
        Assert.Equal(1, stats.RemovedEmptyStoreys);
        Assert.Single(wall.PropertySets);
        Assert.Equal("Pset_WallCommon", wall.PropertySets[0].Name);
        Assert.DoesNotContain(model.Storeys, s => s.Name == "Unused Level");
    }

    [Fact]
    public void ResetCoordinates_RecentersUTMCoordinatesAndPreservesZ()
    {
        var model = IfcModel.Create("Civil Model", IfcSchema.Ifc4);
        model.LengthUnit = IfcLengthUnit.Metre;
        var storey = model.AddStorey("Level 1", 0.0);

        // UTM coordinates around (500,000, 6,000,000)
        var mat = new IfcMaterial { Name = "Concrete" };
        var vertices = new List<IfcVector3>
        {
            new(500000.0, 6000000.0, 15.0),
            new(500010.0, 6000000.0, 15.0),
            new(500010.0, 6000020.0, 15.0),
        };
        var mesh = IfcMesh.Create(1, "Mesh", vertices, [0, 1, 2]);
        var elem = new IfcElement { Id = 1, Name = "Road Segment", IfcType = "IfcCivilElement", Mesh = mesh };
        storey.Elements.Add(elem);

        bool recentered = model.ResetCoordinates(out var offset);

        Assert.True(recentered);
        Assert.True(Math.Abs(offset.X + 500005.0) < 1.0);
        Assert.True(Math.Abs(offset.Y + 6000010.0) < 1.0);
        Assert.Equal(0.0, offset.Z);

        // Verify element coordinates are now centered around (0, 0)
        var updatedVerts = elem.Mesh!.Vertices;
        Assert.True(Math.Abs(updatedVerts[0].X) < 20.0);
        Assert.True(Math.Abs(updatedVerts[0].Y) < 20.0);
        Assert.Equal(15.0, updatedVerts[0].Z);

        // Second call should detect model is already near origin
        bool secondCall = model.ResetCoordinates(out _);
        Assert.False(secondCall);
    }

    [Fact]
    public void OffsetCoordinates_TranslatesAllVertices()
    {
        var model = IfcModel.Create("Offset Test", IfcSchema.Ifc4);
        var storey = model.AddStorey("Level 1", 0.0);

        var mesh = IfcMesh.Create(1, "Box", [new(10, 20, 30), new(40, 50, 60)], [0, 1]);
        var elem = new IfcElement { Id = 1, Name = "Box Element", IfcType = "IfcBuildingElementProxy", Mesh = mesh };
        storey.Elements.Add(elem);

        model.OffsetCoordinates(new IfcVector3(5, -10, 15));

        var v = elem.Mesh!.Vertices;
        Assert.Equal(15.0, v[0].X);
        Assert.Equal(10.0, v[0].Y);
        Assert.Equal(45.0, v[0].Z);
        Assert.Equal(45.0, v[1].X);
        Assert.Equal(40.0, v[1].Y);
        Assert.Equal(75.0, v[1].Z);
    }

    [Fact]
    public void OffsetCoordinates_DistinguishesEqualElementsButMovesRepeatedReferencesOnce()
    {
        var model = IfcModel.Create("Equal elements", IfcSchema.Ifc4);
        var a = new EqualElement { Id = 1, Name = "First", Mesh = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(2, 2), 1).ToMesh() };
        var b = new EqualElement { Id = 2, Name = "Second", Mesh = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(2, 2), 1, new(10, 0, 0)).ToMesh() };
        model.Storeys[0].Elements.AddRange([a, b, a]);

        model.OffsetCoordinates(new(5, 0, 0));

        Assert.Equal(4, a.Mesh.BoundingBox.Min.X);
        Assert.Equal(14, b.Mesh.BoundingBox.Min.X);
    }

    private sealed class EqualElement : IfcElement
    {
        public override bool Equals(object? obj) => obj is EqualElement;
        public override int GetHashCode() => 0;
    }

    [Fact]
    public void Extract_CreatesIsolatedSubModel()
    {
        var model = IfcModel.Create("Full Model", IfcSchema.Ifc4);
        var lvl1 = model.AddStorey("Level 1", 0.0);
        var lvl2 = model.AddStorey("Level 2", 3000.0);

        lvl1.Elements.Add(new IfcElement { Id = 1, Name = "Wall L1", IfcType = "IfcWall" });
        lvl1.Elements.Add(new IfcElement { Id = 2, Name = "Col L1", IfcType = "IfcColumn" });
        lvl2.Elements.Add(new IfcElement { Id = 3, Name = "Wall L2", IfcType = "IfcWall" });

        var wallsOnly = model.Extract("IfcWall", "Walls Package");

        Assert.Equal("Walls Package", wallsOnly.ProjectName);
        Assert.Equal(2, wallsOnly.Storeys.Count);
        Assert.Equal(2, wallsOnly.AllElements.Count());
        Assert.All(wallsOnly.AllElements, e => Assert.Equal("IfcWall", e.IfcType));
    }

    [Fact]
    public void Merge_CombinesModelsAndReconcilesStoreys()
    {
        var modelArch = IfcModel.Create("Architecture", IfcSchema.Ifc4);
        var archL1 = modelArch.AddStorey("Ground Floor", 0.0);
        archL1.Elements.Add(new IfcElement { Id = 10, Name = "Exterior Wall", IfcType = "IfcWall" });

        var modelStruct = IfcModel.Create("Structure", IfcSchema.Ifc4);
        var structL1 = modelStruct.AddStorey("Ground Floor", 0.0);
        structL1.Elements.Add(new IfcElement { Id = 10, Name = "Concrete Column", IfcType = "IfcColumn" });
        var structL2 = modelStruct.AddStorey("Second Floor", 4000.0);
        structL2.Elements.Add(new IfcElement { Id = 20, Name = "Roof Slab", IfcType = "IfcSlab" });

        var merged = IfcPatch.Merge([modelArch, modelStruct], "Combined Campus");

        Assert.Equal("Combined Campus", merged.ProjectName);
        Assert.Equal(2, merged.Storeys.Count);

        var groundStorey = merged.Storeys.FirstOrDefault(s => s.Name == "Ground Floor");
        Assert.NotNull(groundStorey);
        Assert.Equal(2, groundStorey.Elements.Count);

        // Check IDs are sequential and unique
        var allIds = merged.AllElements.Select(e => e.Id).ToList();
        Assert.Equal(3, allIds.Count);
        Assert.Equal(allIds.Distinct().Count(), allIds.Count);
        Assert.Equal([1, 2, 3], allIds);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_GivesEachElementItsOwnGlobalId(IfcSchema schema)
    {
        const string shared = "2O2Fr$t4X7Zf8NOew3FLOH";
        const string unique = "2O2Fr$t4X7Zf8NOew3FLOI";
        var first = IfcModel.Create("First", schema);
        first.Storeys[0].AddWall("Wall").GlobalId = shared;
        var second = IfcModel.Create("Second", schema);
        var copy = second.Storeys[0].AddWall("Copy of wall");
        copy.GlobalId = shared;
        var missing = second.Storeys[0].AddWall("Missing id");
        missing.GlobalId = null;
        var empty = second.Storeys[0].AddWall("Empty id");
        empty.GlobalId = string.Empty;
        second.Storeys[0].AddWall("Unique wall").GlobalId = unique;

        var merged = IfcPatch.Merge([first, second]);
        var ids = Reopen(merged).AllElements.ToDictionary(e => e.Name, e => e.GlobalId);
        Assert.Equal(5, ids.Count);
        Assert.Equal(ids.Count, ids.Values.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(shared, ids["Wall"]);
        Assert.Equal(unique, ids["Unique wall"]);
        Assert.All(ids.Values, id => Assert.Matches("^[0-3][0-9A-Za-z_$]{21}$", id ?? string.Empty));
        Assert.All(merged.AllElements, element => Assert.Equal(ids[element.Name], element.GlobalId));
        Assert.Equal(shared, copy.GlobalId);
        Assert.Null(missing.GlobalId);
        Assert.Empty(empty.GlobalId!);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_IndependentOutputsDoNotReuseReplacementGlobalIds(IfcSchema schema)
    {
        const string shared = "2O2Fr$t4X7Zf8NOew3FLOH";
        var common = IfcModel.Create("Common model", schema);
        common.Storeys[0].AddWall("Original wall").GlobalId = shared;
        var first = IfcModel.Create("First", schema);
        first.Storeys[0].AddWall("First copy").GlobalId = shared;
        var second = IfcModel.Create("Second", schema);
        second.Storeys[0].AddWall("Second copy").GlobalId = shared;

        var baseline = Reopen(IfcPatch.Merge([common, first]));
        var revision = Reopen(IfcPatch.Merge([common, second]));
        var diff = IfcDiffEngine.Compare(baseline, revision);
        Assert.Equal("First copy", Assert.Single(diff.Deleted).Name);
        Assert.Equal("Second copy", Assert.Single(diff.Added).Name);
        Assert.Equal(shared, Assert.Single(diff.Unchanged).GlobalId);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_SingleInputReturnsOriginalModelWithoutChangingGlobalIds(IfcSchema schema)
    {
        const string shared = "2O2Fr$t4X7Zf8NOew3FLOH";
        var model = IfcModel.Create("Single model", schema);
        model.Storeys[0].AddWall("First wall").GlobalId = shared;
        model.Storeys[0].AddWall("Second wall").GlobalId = shared;

        Assert.Same(model, IfcModel.Merge([model]));
        Assert.All(model.AllElements, element => Assert.Equal(shared, element.GlobalId));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Extract_DifferentWallsWithoutGlobalIdsStayDistinctAfterReopen(IfcSchema schema)
    {
        var source = IfcModel.Create("Source", schema);
        var first = source.Storeys[0].AddWall("First wall");
        var second = source.Storeys[0].AddWall("Second wall");
        first.GlobalId = second.GlobalId = null;

        var firstExtract = source.Extract(e => e == first);
        var secondExtract = source.Extract(e => e == second);
        var baseline = Reopen(firstExtract);
        var revision = Reopen(secondExtract);

        var diff = IfcDiffEngine.Compare(baseline, revision);
        Assert.Equal("First wall", Assert.Single(diff.Deleted).Name);
        Assert.Equal("Second wall", Assert.Single(diff.Added).Name);
        Assert.Empty(diff.Unchanged);
        Assert.NotEqual(Assert.Single(baseline.AllElements).GlobalId, Assert.Single(revision.AllElements).GlobalId);
        Assert.Equal(Assert.Single(baseline.AllElements).GlobalId, Assert.Single(firstExtract.AllElements).GlobalId);
        Assert.Equal(Assert.Single(revision.AllElements).GlobalId, Assert.Single(secondExtract.AllElements).GlobalId);
        Assert.All(source.AllElements, element => Assert.Null(element.GlobalId));
    }

    private static IfcModel Reopen(IfcModel model)
    {
        using var stream = new MemoryStream();
        model.Save(stream);
        stream.Position = 0;
        return IfcModel.Open(stream);
    }

    [Fact]
    public void MigrateSchema_UpdatesVersionAndTessellation()
    {
        var model = IfcModel.Create("Legacy Model", IfcSchema.Ifc2x3);
        model.UseTessellationInIfc4 = false;
        Assert.Equal(IfcSchema.Ifc2x3, model.Schema);
        Assert.False(model.UseTessellationInIfc4);

        IfcPatch.MigrateSchema(model, IfcSchema.Ifc4);

        Assert.Equal(IfcSchema.Ifc4, model.Schema);
        Assert.True(model.UseTessellationInIfc4);
    }

    [Fact]
    public void ScaleModel_ScalesAllVertices()
    {
        var model = IfcModel.Create("Scale Test");
        var storey = model.AddStorey("Level 1", 0.0);
        var mesh = IfcMesh.Create(1, "Mesh", [new IfcVector3(1000, 2000, 3000)], [0]);
        var elem = new IfcElement { Id = 1, Name = "Item", IfcType = "IfcBuildingElementProxy", Mesh = mesh };
        storey.Elements.Add(elem);

        IfcPatch.ScaleModel(model, 0.001); // mm to m

        Assert.Equal(1.0, elem.Mesh!.Vertices[0].X, 3);
        Assert.Equal(2.0, elem.Mesh!.Vertices[0].Y, 3);
        Assert.Equal(3.0, elem.Mesh!.Vertices[0].Z, 3);
    }

    [Fact]
    public void SetProperties_AppliesPropertiesToMatchingElements()
    {
        var model = IfcModel.Create("Prop Test");
        var storey = model.AddStorey("Level 1", 0.0);
        var wall = new IfcElement { Id = 1, Name = "Exterior Wall", IfcType = "IfcWall" };
        var col = new IfcElement { Id = 2, Name = "Column", IfcType = "IfcColumn" };
        storey.Elements.Add(wall);
        storey.Elements.Add(col);

        int modified = IfcPatch.SetProperties(model, "IfcWall", "Pset_Custom", new Dictionary<string, string>
        {
            ["Manufacturer"] = "Acme Corp",
            ["FireRating"] = "120"
        });

        Assert.Equal(1, modified);
        var pset = wall.PropertySets.FirstOrDefault(p => p.Name == "Pset_Custom");
        Assert.NotNull(pset);
        Assert.Equal("Acme Corp", pset.GetValue("Manufacturer"));
        Assert.Null(col.PropertySets.FirstOrDefault(p => p.Name == "Pset_Custom"));
    }

    // Elements of a model in another length unit are converted to the merged model's: geometry, storey elevations and
    // length quantities; areas and volumes are in square and cubic metres in both
    [Theory]
    [InlineData(IfcLengthUnit.Metre, 1.0, 3.0)]
    [InlineData(IfcLengthUnit.Foot, 1 / 0.3048, 3 / 0.3048)]
    [InlineData(IfcLengthUnit.Millimetre, 1000.0, 3000.0)]
    public void Merge_ConvertsAModelInAnotherLengthUnit(IfcLengthUnit unit, double metre, double storeyElevation)
    {
        var first = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        first.Storeys.Clear();
        first.AddStorey("Level 2", 3000).Elements.Add(new IfcElement { Id = 1, Name = "Anchor", IfcType = "IfcWall" });

        var second = IfcModel.Create("Other", IfcSchema.Ifc4);
        second.LengthUnit = unit;
        second.Storeys.Clear();
        var storey = second.AddStorey("Floor 2", storeyElevation);
        var box = second.AddExtrudedRectangle("Box", metre, 2 * metre, 3 * metre, storey: storey);
        var qto = new IfcQuantitySet("Qto_Box");
        qto.AddLength("Height", 3 * metre);
        qto.AddArea("Area", 2);
        qto.AddVolume("Volume", 6);
        box.QuantitySets.Add(qto);

        var merged = IfcPatch.Merge([first, second]);
        Assert.Equal(IfcLengthUnit.Millimetre, merged.LengthUnit);
        var level = Assert.Single(merged.Storeys);
        Assert.Equal(3000, level.Elevation, 9);
        var copy = Assert.Single(merged.AllElements, e => e.Name == "Box");
        var bounds = copy.GetEffectiveMesh()!.Vertices;
        Assert.Equal(1000, bounds.Max(v => v.X) - bounds.Min(v => v.X), 6);
        Assert.Equal(2000, bounds.Max(v => v.Y) - bounds.Min(v => v.Y), 6);
        Assert.Equal(3000, bounds.Max(v => v.Z) - bounds.Min(v => v.Z), 6);
        var quantities = Assert.Single(copy.QuantitySets);
        Assert.Equal(3000, quantities.Quantities.OfType<IfcQuantityLength>().Single().LengthValue, 6);
        Assert.Equal((2.0, 6.0), (quantities.GetArea("Area")!.Value, quantities.GetVolume("Volume")!.Value));
        // The extrusion stays parametric, in millimetres
        var solid = Assert.IsType<IfcRectangleProfileDef>(copy.Solid!.Profile);
        Assert.Equal((1000, 2000, 3000), (solid.XDim, solid.YDim, copy.Solid.Depth), new ToleranceComparer(1e-6));
        Assert.Equal(unit != IfcLengthUnit.Millimetre, copy.Mesh is not null);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 3.02, true)]
    [InlineData(IfcSchema.Ifc2x3, 3.06, false)]
    [InlineData(IfcSchema.Ifc4, 3.02, true)]
    [InlineData(IfcSchema.Ifc4, 3.06, false)]
    public void Merge_ReconcilesConvertedStoreysWithin50Millimetres(IfcSchema schema, double elevation, bool matches)
    {
        var first = IfcModel.Create("Millimetres", schema);
        first.Storeys.Clear();
        first.AddStorey("Level 2", 3000).Elements.Add(new IfcElement { Id = 1, Name = "Anchor", IfcType = "IfcWall" });
        var second = IfcModel.Create("Metres", schema);
        second.LengthUnit = IfcLengthUnit.Metre;
        second.Storeys.Clear();
        var floor = second.AddStorey("Floor 2", elevation);
        second.AddExtrudedRectangle("Box", 1, 2, 3, storey: floor);

        var reopened = Reopen(IfcPatch.Merge([Reopen(first), Reopen(second)]));
        Assert.Equal(matches ? 1 : 2, reopened.Storeys.Count);
        Assert.Equal(2, reopened.AllElements.Count());
        var target = Assert.Single(reopened.Storeys, s => s.Elements.Any(e => e.Name == "Box"));
        Assert.Equal(matches ? "Level 2" : "Floor 2", target.Name);
        Assert.Equal(matches ? 3000 : elevation * 1000, target.Elevation, 6);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 0.0005)]
    [InlineData(IfcSchema.Ifc2x3, 1)]
    [InlineData(IfcSchema.Ifc4, 0.0005)]
    [InlineData(IfcSchema.Ifc4, 1)]
    public void Merge_KeepsASlotOfAnyWidth(IfcSchema schema, double slotWidth)
    {
        var first = IfcModel.Create("Millimetres", schema);
        var second = IfcModel.Create("Metres", schema);
        second.LengthUnit = IfcLengthUnit.Metre;
        second.Storeys[0].Elements.Add(new IfcElement
        {
            Id = 1,
            Name = "Slotted box",
            IfcType = "IfcBuildingElementProxy",
            BooleanResult = new IfcBooleanResult
            {
                FirstSolid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(10_000, 2), 2),
                SecondSolid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(slotWidth, 4), 4)
                {
                    Position = new IfcVector3(0, 0, -1),
                },
            },
        });
        second = Reopen(second);
        var box = Assert.Single(second.AllElements);
        Assert.NotNull(box.BooleanResult);
        Assert.NotNull(box.Mesh);

        if (slotWidth < 1)
        {
            // Too narrow to show, but the operands are saved and the slot is reported again when they are opened.
            Assert.Contains("not evaluated", Assert.Single(second.BooleanImportWarnings), StringComparison.Ordinal);
            var merged = Reopen(IfcPatch.Merge([first, second]));
            AssertOperands(box.BooleanResult, Assert.Single(merged.AllElements).BooleanResult, 1000);
            Assert.Contains("not evaluated", Assert.Single(merged.BooleanImportWarnings), StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(second.BooleanImportWarnings);
            var merged = Reopen(IfcPatch.Merge([first, second]));
            var mesh = Assert.Single(merged.AllElements).GetEffectiveMesh()!;
            Assert.Equal((10_000 - slotWidth) * 4, Math.Abs(SignedVolume(mesh)) / 1e9, 6);
            Assert.Equal(-500, mesh.Vertices.Where(v => v.X < 0).Max(v => v.X), 6);
            Assert.Equal(500, mesh.Vertices.Where(v => v.X > 0).Min(v => v.X), 6);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ScaleModel_SavesTheScaledMeshesOfMergedSweeps(IfcSchema schema)
    {
        var first = IfcModel.Create("Metres", schema);
        first.LengthUnit = IfcLengthUnit.Metre;
        var second = IfcModel.Create("Millimetres", schema);
        second.AddExtrudedRectangle("Stock", 1000, 500, 2000, ifcType: "IfcBuildingElementProxy");
        second.AddRevolvedSolid("Ring", new IfcRectangleProfileDef(200, 400, new IfcVector3(1000, 0, 0)), Math.PI,
            axis: new IfcAxis1Placement(IfcVector3.Zero, IfcVector3.UnitY), ifcType: "IfcBuildingElementProxy");

        var merged = IfcPatch.Merge([first, second]);
        double ringVolume = GeometryItemFile.SignedVolume(merged.AllElements.Single(e => e.Name == "Ring").GetEffectiveMesh()!);
        IfcPatch.ScaleModel(merged, 2);
        var reopened = Reopen(merged);
        var stock = reopened.AllElements.Single(e => e.Name == "Stock").GetEffectiveMesh()!;
        Assert.Equal(4, stock.BoundingBox.Max.Z - stock.BoundingBox.Min.Z);
        Assert.Equal(8, GeometryItemFile.SignedVolume(stock), 12);
        var ring = reopened.AllElements.Single(e => e.Name == "Ring").GetEffectiveMesh()!;
        Assert.Equal(8 * ringVolume, GeometryItemFile.SignedVolume(ring), 12);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ResetCoordinates_RecentersASpaceOnlyModel(IfcSchema schema)
    {
        var source = IfcModel.Create("Rooms", schema);
        source.LengthUnit = IfcLengthUnit.Metre;
        source.AddSpace("Room").Solid = new IfcExtrudedAreaSolid(
            new IfcRectangleProfileDef(4, 6), 3, new IfcVector3(500_000, 0, 10));
        var model = Reopen(source);
        Assert.Empty(model.AllElements);

        Assert.True(model.ResetCoordinates(out var offset));
        Assert.Equal(new IfcVector3(-500_000, 0, 0), offset);
        var saved = Reopen(model);
        var room = Assert.Single(saved.AllSpaces).GetEffectiveMesh()!;
        Assert.Equal(new IfcVector3(-2, -3, 10), room.BoundingBox.Min);
        Assert.Equal(new IfcVector3(2, 3, 13), room.BoundingBox.Max);
        Assert.False(saved.ResetCoordinates(out _));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ResetCoordinates_IgnoresStaleDisplayBoundsAfterEditingAnExtrusion(IfcSchema schema)
    {
        var source = IfcModel.Create("Wall", schema);
        source.LengthUnit = IfcLengthUnit.Metre;
        source.AddExtrudedRectangle("Wall", 4, 2, 3, position: new(20_000, 0, 5), ifcType: "IfcWall");

        var edited = Reopen(source);
        var wall = Assert.Single(edited.AllElements);
        Assert.Equal(19_998, wall.Mesh!.BoundingBox.Min.X);
        Assert.IsType<IfcExtrudedAreaSolid>(wall.Solid).Position = new(0, 0, 5);
        Assert.False(edited.ResetCoordinates(out var editedOffset));
        Assert.Equal(IfcVector3.Zero, editedOffset);
        AssertAtOrigin(edited);

        var unedited = Reopen(source);
        Assert.True(unedited.ResetCoordinates(out var originalOffset));
        Assert.Equal(new IfcVector3(-20_000, 0, 0), originalOffset);
        AssertAtOrigin(unedited);

        static void AssertAtOrigin(IfcModel model)
        {
            var saved = Assert.Single(Reopen(model).AllElements);
            Assert.NotNull(saved.Solid);
            GeometryItemFile.AssertBox(saved.Mesh!, new(-2, -1, 5), new(2, 1, 8));
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void ResetCoordinates_UsesTheRetainedRevolutionOrBooleanAfterEdits(IfcSchema schema, bool boolean)
    {
        var source = boolean ? CreateBooleanBox(schema, throughSlot: true) : IfcModel.Create("Revolution", schema);
        source.LengthUnit = IfcLengthUnit.Metre;
        if (!boolean)
            source.AddRevolvedSolid("Ring", new IfcRectangleProfileDef(2, 1, new(3, 0, 0)), Math.Tau,
                axis: new IfcAxis1Placement(IfcVector3.Zero, IfcVector3.UnitY), ifcType: "IfcBuildingElementProxy");

        var expected = Assert.Single(Reopen(source).AllElements).Mesh!;
        var shift = new IfcVector3(20_000, 0, 0);
        source.OffsetCoordinates(shift);
        var edited = Reopen(source);
        var item = Assert.Single(edited.AllElements);
        Assert.True(item.Mesh!.BoundingBox.Min.X > 10_000);
        if (boolean)
        {
            var cut = Assert.IsType<IfcBooleanResult>(item.BooleanResult);
            cut.FirstSolid!.Position -= shift;
            cut.SecondSolid!.Position -= shift;
        }
        else
        {
            var ring = Assert.IsType<IfcRevolvedAreaSolid>(item.RevolvedSolid);
            ring.Position -= shift;
            ring.Axis.Location -= shift;
        }

        Assert.False(edited.ResetCoordinates(out var offset));
        Assert.Equal(IfcVector3.Zero, offset);
        var saved = Assert.Single(Reopen(edited).AllElements);
        Assert.True(boolean ? saved.BooleanResult is not null : saved.RevolvedSolid is not null);
        AssertSameBounds(expected, saved.Mesh!, saved.Name);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "Extrusion")]
    [InlineData(IfcSchema.Ifc4, "Extrusion")]
    [InlineData(IfcSchema.Ifc2x3, "Revolution")]
    [InlineData(IfcSchema.Ifc4, "Revolution")]
    [InlineData(IfcSchema.Ifc2x3, "Boolean")]
    [InlineData(IfcSchema.Ifc4, "Boolean")]
    public void ResetCoordinates_RefreshesTheDisplayMeshOfAnEditedBody(IfcSchema schema, string kind)
    {
        var source = kind == "Boolean" ? CreateBooleanBox(schema, throughSlot: true) : IfcModel.Create(kind, schema);
        source.LengthUnit = IfcLengthUnit.Metre;
        if (kind == "Extrusion")
            source.AddExtrudedRectangle("Wall", 4, 2, 3, ifcType: "IfcWall");
        if (kind == "Revolution")
            source.AddRevolvedSolid("Ring", new IfcRectangleProfileDef(2, 1, new(3, 0, 0)), Math.Tau,
                axis: new IfcAxis1Placement(IfcVector3.Zero, IfcVector3.UnitY), ifcType: "IfcBuildingElementProxy");
        source.OffsetCoordinates(new(20_000, 0, 0));

        var edited = Reopen(source);
        var item = Assert.Single(edited.AllElements);
        var display = item.Mesh!;
        var shift = new IfcVector3(20_000, 0, 0);
        if (kind == "Extrusion") item.Solid!.Position += shift;
        if (kind == "Revolution")
        {
            item.RevolvedSolid!.Position += shift;
            item.RevolvedSolid.Axis.Location += shift;
        }
        if (kind == "Boolean")
        {
            // The cutter also moves within its host, which leaves the bounds unchanged.
            item.BooleanResult!.FirstSolid!.Position += shift;
            item.BooleanResult.SecondSolid!.Position += shift + IfcVector3.UnitX;
        }

        Assert.True(edited.ResetCoordinates(out _));
        var shown = item.GetEffectiveMesh()!;
        var saved = Assert.Single(Reopen(edited).AllElements).GetEffectiveMesh()!;
        AssertSameBounds(saved, shown, item.Name);
        Assert.InRange(shown.BoundingBox.Max.X, -10, 10);
        Assert.Equal(SignedVolume(saved), SignedVolume(shown), 6);
        Assert.Equal((display.Id, display.Name), (shown.Id, shown.Name));
        if (kind == "Boolean")
            Assert.Equal([-4, 0.5, 1.5, 4], shown.Vertices.Select(v => Math.Round(v.X, 6)).Distinct().Order());
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 9.995)]
    [InlineData(IfcSchema.Ifc4, 9.995)]
    [InlineData(IfcSchema.Ifc4, 9.6)]
    public void ResetCoordinates_PreservesACurrentFineBooleanMesh(IfcSchema schema, double radius)
    {
        var datum = new IfcVector3(20_000, 0, 0);
        var hole = new IfcVector3(radius * Math.Cos(Math.PI / 16), radius * Math.Sin(Math.PI / 16), -1);
        var model = CreateCylinderCut(schema, hole + datum, 0.002);
        var item = Assert.Single(model.AllElements);
        var tree = item.BooleanResult!;
        tree.FirstSolid!.Position = datum;
        var fine = Assert.IsType<IfcMesh>(IfcMeshBoolean.Combine(tree.FirstSolid.ToMesh(1024),
            tree.SecondSolid!.ToMesh(), tree.Operator));
        item.Mesh = fine;

        Assert.True(model.ResetCoordinates(out var offset));
        Assert.Equal(-datum, offset);
        var shown = Assert.IsType<IfcMesh>(item.GetEffectiveMesh());
        Assert.Equal(fine.Indices, shown.Indices);
        Assert.Equal(fine.Vertices.Select(v => v + offset), shown.Vertices);
        // Each inward wall of the 2 mm through-hole has 0.004 m² of area.
        foreach (var normal in new[] { IfcVector3.UnitX, -IfcVector3.UnitX, IfcVector3.UnitY, -IfcVector3.UnitY })
        {
            var wall = hole - normal * 0.001;
            double area = 0;
            for (int i = 0; i < shown.Indices.Count; i += 3)
            {
                var a = shown.Vertices[shown.Indices[i]];
                var b = shown.Vertices[shown.Indices[i + 1]];
                var c = shown.Vertices[shown.Indices[i + 2]];
                if (OnWall(a) && OnWall(b) && OnWall(c))
                    area += IfcVector3.Dot(IfcVector3.Cross(b - a, c - a), normal) / 2;
            }
            Assert.Equal(0.004, area, 9);

            bool OnWall(IfcVector3 v) => Math.Abs(IfcVector3.Dot(v - wall, normal)) < 1e-10 &&
                Math.Abs(v.X - hole.X) < 0.001000001 && Math.Abs(v.Y - hole.Y) < 0.001000001;
        }
        AssertOperands(tree.Translated(offset)!, Assert.Single(Reopen(model).AllElements).BooleanResult, 1);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, true, 0.0005, true)]
    [InlineData(IfcSchema.Ifc4, true, 0.0005, true)]
    [InlineData(IfcSchema.Ifc2x3, false, 0.0005, true)]
    [InlineData(IfcSchema.Ifc4, false, 0.0005, true)]
    [InlineData(IfcSchema.Ifc4, true, 0.0005, false)]
    [InlineData(IfcSchema.Ifc4, true, 1, true)]
    [InlineData(IfcSchema.Ifc4, false, 1, true)]
    public void ScaleBoolean_DoesNotReuseAnOldMeshAfterAnOperandEdit(IfcSchema schema, bool merge, double width, bool move)
    {
        var source = CreateBooleanBox(schema, throughSlot: true);
        var tree = Assert.Single(source.AllElements).BooleanResult!;
        tree.FirstSolid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(10_000, 2), 2);
        tree.SecondSolid!.Profile = new IfcRectangleProfileDef(1, 4);
        var datum = new IfcVector3(20_000, 0, 0);
        tree.FirstSolid.Position = datum;
        tree.SecondSolid.Position = datum - IfcVector3.UnitZ;
        source = Reopen(source);
        Assert.Empty(source.BooleanImportWarnings);
        var edited = Assert.Single(source.AllElements);
        Assert.Equal(15_000, edited.Mesh!.BoundingBox.Min.X);
        tree = edited.BooleanResult!;
        var shift = move ? datum : IfcVector3.Zero;
        tree.FirstSolid!.Position += shift;
        tree.SecondSolid!.Position += shift;
        ((IfcRectangleProfileDef)tree.SecondSolid.Profile).XDim = width;

        double factor = merge ? 1000 : 2;
        IfcModel result;
        if (merge) result = IfcPatch.Merge([IfcModel.Create("Millimetres", schema), source]);
        else
        {
            IfcPatch.ScaleModel(source, factor);
            result = source;
        }
        var patched = Assert.Single(result.AllElements);
        var shown = Assert.IsType<IfcMesh>(patched.GetEffectiveMesh());
        Assert.Equal((15_000 + shift.X) * factor, shown.BoundingBox.Min.X);
        Assert.Equal((25_000 + shift.X) * factor, shown.BoundingBox.Max.X);
        var saved = Reopen(result);
        AssertOperands(tree, Assert.Single(saved.AllElements).BooleanResult, factor);
        Assert.Equal(width < 1, saved.BooleanImportWarnings.Count > 0);
        if (width == 1)
        {
            Assert.Null(patched.BooleanPreviewWarning);
            Assert.Equal(10_000 * 4 - 4, SignedVolume(shown, (datum + shift) * factor) / Math.Pow(factor, 3), 6);
        }
        else
        {
            Assert.Contains("not evaluated", patched.BooleanPreviewWarning, StringComparison.Ordinal);
            Assert.Equal(10_000 * 4, SignedVolume(shown, (datum + shift) * factor) / Math.Pow(factor, 3), 6);
        }
    }

    [Fact]
    public void ScaleBoolean_CanKeepACurrentThinSlotThatThePreviewCannotEvaluate()
    {
        var source = CreateBooleanBox(IfcSchema.Ifc4, throughSlot: true);
        var item = Assert.Single(source.AllElements);
        var tree = item.BooleanResult!;
        const double centre = 40_000;
        const double halfSlot = 0.00025;
        tree.FirstSolid = new(new IfcRectangleProfileDef(10_000, 2), 2, new(centre, 0, 0));
        tree.SecondSolid = new(new IfcRectangleProfileDef(2 * halfSlot, 4), 4, new(centre, 0, -1));
        var left = Box(new(centre - 5000, -1, 0), new(centre - halfSlot, 1, 2));
        var right = Box(new(centre + halfSlot, -1, 0), new(centre + 5000, 1, 2));
        item.Mesh = IfcMesh.Create(item.Id, item.Name, [.. left.Vertices, .. right.Vertices],
            [.. left.Indices, .. right.Indices.Select(i => i + left.Vertices.Count)]);

        IfcPatch.ScaleModel(source, 2);
        Assert.Contains("Kept the current source mesh", item.BooleanPreviewWarning, StringComparison.Ordinal);
        var shown = Assert.IsType<IfcMesh>(item.GetEffectiveMesh());
        Assert.Equal(2 * (centre - halfSlot), shown.Vertices.Where(v => v.X < centre * 2).Max(v => v.X));
        Assert.Equal(2 * (centre + halfSlot), shown.Vertices.Where(v => v.X > centre * 2).Min(v => v.X));
        AssertOperands(tree, Assert.Single(Reopen(source).AllElements).BooleanResult, 2);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ResetCoordinates_AppliesTheSamePhysicalThresholdInMetresAndMillimetres(IfcSchema schema)
    {
        foreach (double metres in new[] { 20.0, 20_000.0 })
        {
            Check(IfcLengthUnit.Metre, 1, metres, metres > 10_000);
            Check(IfcLengthUnit.Millimetre, 1000, metres, metres > 10_000);
        }

        void Check(IfcLengthUnit unit, double unitsPerMetre, double metres, bool shift)
        {
            var source = IfcModel.Create("Wall", schema);
            source.LengthUnit = unit;
            double x = metres * unitsPerMetre;
            source.AddExtrudedRectangle("Wall", 4 * unitsPerMetre, 2 * unitsPerMetre, 3 * unitsPerMetre,
                position: new(x, 0, 5 * unitsPerMetre), ifcType: "IfcWall");

            var model = Reopen(source);
            Assert.Equal(unit, model.LengthUnit);
            Assert.Equal(shift, model.ResetCoordinates(out var offset));
            Assert.Equal(new IfcVector3(shift ? -x : 0, 0, 0), offset);
            var saved = Reopen(model);
            var bounds = Assert.Single(saved.AllElements).Mesh!.BoundingBox;
            double expectedX = shift ? 0 : metres;
            Assert.Equal(new IfcVector3(expectedX - 2, -1, 5), bounds.Min * (1 / unitsPerMetre));
            Assert.Equal(new IfcVector3(expectedX + 2, 1, 8), bounds.Max * (1 / unitsPerMetre));
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ResetCoordinates_MovesTheSavedSweepsOfAMergedModel(IfcSchema schema)
    {
        var first = IfcModel.Create("Metres", schema);
        first.LengthUnit = IfcLengthUnit.Metre;
        var second = IfcModel.Create("Millimetres", schema);
        var far = new IfcVector3(500_000_000, 0, 0);
        second.AddExtrudedRectangle("Stock", 1000, 500, 2000, position: far, ifcType: "IfcBuildingElementProxy");
        second.AddRevolvedSolid("Ring", new IfcRectangleProfileDef(200, 400, new IfcVector3(1000, 0, 0)), Math.PI, position: far,
            axis: new IfcAxis1Placement(far, IfcVector3.UnitY), ifcType: "IfcBuildingElementProxy");

        var merged = IfcPatch.Merge([first, second]);
        Assert.True(merged.ResetCoordinates(out _));
        var moved = merged.AllElements.ToDictionary(e => e.Name, e => e.GetEffectiveMesh()!);
        var reopened = Reopen(merged);
        Assert.NotNull(reopened.AllElements.Single(e => e.Name == "Stock").Solid);
        Assert.NotNull(reopened.AllElements.Single(e => e.Name == "Ring").RevolvedSolid);
        foreach (var element in reopened.AllElements)
        {
            AssertSameBounds(moved[element.Name], element.GetEffectiveMesh()!, element.Name);
            Assert.InRange(element.GetEffectiveMesh()!.BoundingBox.Max.X, -2, 2);
        }
        Assert.False(reopened.ResetCoordinates(out _));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void OffsetCoordinates_PreservesThicknessIndependentlyOfTheOtherAxes(IfcSchema schema)
    {
        double far = Math.ScaleB(1, 49);
        var model = IfcModel.Create("Plate", schema);
        model.LengthUnit = IfcLengthUnit.Metre;
        var plate = model.AddExtrudedRectangle("Plate", 2, 2, 0.03125, position: new(far, 0, 0),
            ifcType: "IfcBuildingElementProxy");
        var solid = plate.Solid;

        Assert.Throws<InvalidDataException>(() => model.OffsetCoordinates(new(0, 0, far)));
        Assert.Same(solid, plate.Solid);

        model.OffsetCoordinates(new(0, 0, 10));
        var saved = Assert.IsType<IfcMesh>(Assert.Single(Reopen(model).AllElements).Mesh);
        GeometryItemFile.AssertBox(saved, new(far - 1, -1, 10), new(far + 1, 1, 10.03125));
        AssertNondegenerate(saved);
        Assert.Equal(0.125, SignedVolume(saved, new(far, 0, 10)), 12);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void OffsetCoordinates_RejectsCollapsedRevolutionRings(IfcSchema schema)
    {
        var model = IfcModel.Create("Revolution", schema);
        model.LengthUnit = IfcLengthUnit.Metre;
        var control = model.AddExtrudedRectangle("Stock", 4, 2, 2, ifcType: "IfcBuildingElementProxy");
        var stock = control.Solid;
        var item = model.AddRevolvedSolid("Sector", new IfcRectangleProfileDef(2, 2, new(2, 0, 0)), 0.2,
            axis: new IfcAxis1Placement(IfcVector3.Zero, IfcVector3.UnitY), ifcType: "IfcBuildingElementProxy");
        var sweep = item.RevolvedSolid;

        var exception = Assert.Throws<InvalidDataException>(() => model.OffsetCoordinates(new(0, 0, Math.ScaleB(1, 53))));
        Assert.Contains("Sector", exception.Message, StringComparison.Ordinal);
        Assert.Same(stock, control.Solid);
        Assert.Same(sweep, item.RevolvedSolid);

        model.OffsetCoordinates(new(0, 0, 10));
        var reopened = Reopen(model).AllElements.Single(e => e.Name == "Sector");
        Assert.NotNull(reopened.RevolvedSolid);
        var mesh = Assert.IsType<IfcMesh>(reopened.Mesh);
        AssertNondegenerate(mesh);
        GeometryItemFile.AssertClosed(mesh);
        Assert.InRange(Math.Abs(SignedVolume(mesh, new(0, 0, 10))), 1.599, 1.601);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void OffsetCoordinates_KeepsTheGeometryOfARevolutionTouchingAnObliqueAxis(IfcSchema schema, bool fractional)
    {
        var millimetres = IfcModel.Create("Millimetres", schema);
        var metres = IfcModel.Create("Metres", schema);
        metres.LengthUnit = IfcLengthUnit.Metre;
        metres.AddRevolvedSolid("Sector", new IfcArbitraryClosedProfileDef([
            new(0.125, 0.375, 0), new(0.25, 0.75, 0), new(0.375, 0.75, 0), new(0.25, 0.375, 0),
        ]), Math.PI, axis: new IfcAxis1Placement(IfcVector3.Zero, new IfcVector3(3, 9, 0)),
            ifcType: "IfcBuildingElementProxy");

        var model = Reopen(IfcPatch.Merge([millimetres, metres]));
        var original = Assert.Single(model.AllElements);
        Assert.NotNull(original.RevolvedSolid);
        var mesh = Assert.IsType<IfcMesh>(original.Mesh);
        AssertNondegenerate(mesh);
        var offset = fractional ? new IfcVector3(370.0 / 123, -370.0 / 223, 0) : new IfcVector3(3, -2, 0);
        model.OffsetCoordinates(offset);

        var reopened = Assert.Single(Reopen(model).AllElements);
        var saved = Assert.IsType<IfcMesh>(reopened.Mesh);
        AssertNondegenerate(saved);
        AssertSameBounds(IfcTransform.Translation(offset).ApplyTo(mesh), saved, reopened.Name);
        Assert.InRange(SignedVolume(saved) / SignedVolume(mesh), 0.999999, 1.000001);
        if (!fractional) Assert.NotNull(reopened.RevolvedSolid);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false, 0.5)]
    [InlineData(IfcSchema.Ifc2x3, true, 0.5)]
    [InlineData(IfcSchema.Ifc4, false, 0.5)]
    [InlineData(IfcSchema.Ifc4, true, 0.5)]
    [InlineData(IfcSchema.Ifc4, true, 0.000125)]
    public void OffsetCoordinates_PreservesTranslationAcrossCancellingExtrusionPlacements(IfcSchema schema, bool cancels, double dx)
    {
        var metres = IfcModel.Create("Metres", schema);
        metres.LengthUnit = IfcLengthUnit.Metre;
        double far = cancels ? Math.ScaleB(1, 44) : 0;
        var stock = metres.AddExtrudedRectangle("Stock", 4, 2, 2, position: new(-far, 0, 0), ifcType: "IfcBuildingElementProxy");
        stock.Solid!.Profile = new IfcRectangleProfileDef(4, 2, new(far, 0, 0));
        var model = IfcPatch.Merge([IfcModel.Create("Millimetres", schema), metres]);
        Assert.NotNull(Assert.Single(model.AllElements).Solid);

        model.OffsetCoordinates(new(dx, 0, 0));
        var reopened = Assert.Single(Reopen(model).AllElements);
        var saved = Assert.IsType<IfcMesh>(reopened.Mesh);
        GeometryItemFile.AssertBox(saved, new(-2000 + dx, -1000, 0), new(2000 + dx, 1000, 2000));
        Assert.Equal(16e9, SignedVolume(saved), 4);
        if (!cancels) Assert.NotNull(reopened.Solid);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void OffsetCoordinates_PreservesAnObliqueAxisContactInsideABoolean(IfcSchema schema, bool fractional)
    {
        var source = CreateBooleanBox(schema, throughSlot: true);
        source.LengthUnit = IfcLengthUnit.Millimetre;
        var tree = Assert.Single(source.AllElements).BooleanResult!;
        tree.FirstSolid = null;
        tree.FirstRevolved = new IfcRevolvedAreaSolid(new IfcArbitraryClosedProfileDef([
            new(125, 375, 0), new(250, 750, 0), new(375, 750, 0), new(250, 375, 0),
        ]), Math.PI, IfcVector3.Zero, new IfcAxis1Placement(IfcVector3.Zero, new(3, 9, 0)));
        tree.SecondSolid!.Position = new(2000, 2000, 0);
        var model = Reopen(source);
        Assert.Empty(model.BooleanImportWarnings);
        var before = Assert.IsType<IfcMesh>(Assert.Single(model.AllElements).Mesh);
        AssertNondegenerate(before);
        var offset = fractional ? new IfcVector3(370.0 / 123, -370.0 / 223, 0) : new(3, -2, 0);

        model.OffsetCoordinates(offset);
        var reopened = Reopen(model);
        var item = Assert.Single(reopened.AllElements);
        Assert.Empty(reopened.BooleanImportWarnings);
        var saved = Assert.IsType<IfcMesh>(item.Mesh);
        AssertNondegenerate(saved);
        GeometryItemFile.AssertClosed(saved);
        AssertSameBounds(IfcTransform.Translation(offset).ApplyTo(before), saved, item.Name);
        Assert.InRange(SignedVolume(saved) / SignedVolume(before), 0.999999, 1.000001);
        Assert.Equal(!fractional, item.BooleanResult?.FirstRevolved is not null);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void OffsetCoordinates_RejectsACollapsedBooleanMeshCutter(IfcSchema schema)
    {
        var model = IfcModel.Create("Thin cavity", schema);
        model.LengthUnit = IfcLengthUnit.Metre;
        var control = model.AddExtrudedRectangle("Stock", 4, 2, 2, ifcType: "IfcBuildingElementProxy");
        var stock = control.Solid;
        var tree = new IfcBooleanResult
        {
            FirstSolid = new(new IfcRectangleProfileDef(4, 4), 4),
            SecondMesh = Box(new(-1, 0, 1), new(1, 0.03125, 3)),
        };
        var body = model.AddExtrudedRectangle("Thin cavity", 4, 4, 4, ifcType: "IfcBuildingElementProxy");
        body.Solid = null;
        body.BooleanResult = tree;
        var before = Reopen(model).AllElements.Single(e => e.Name == body.Name);
        Assert.Equal(63.875, SignedVolume(Assert.IsType<IfcMesh>(before.Mesh)), 9);

        Assert.Throws<InvalidDataException>(() => model.OffsetCoordinates(new(0, Math.ScaleB(1, 49), 0)));
        Assert.Same(stock, control.Solid);
        Assert.Same(tree, body.BooleanResult);
        Assert.Null(body.Mesh);

        model.OffsetCoordinates(new(0, 10, 0));
        var reopened = Reopen(model);
        Assert.Empty(reopened.BooleanImportWarnings);
        var after = reopened.AllElements.Single(e => e.Name == body.Name);
        Assert.NotNull(after.BooleanResult?.SecondMesh);
        Assert.Equal(63.875, SignedVolume(Assert.IsType<IfcMesh>(after.Mesh), new(0, 10, 0)), 9);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void OffsetCoordinates_DoesNotReplaceAnAnalyticCutWithACoarsePreview(IfcSchema schema, bool ordinary)
    {
        var model = IfcModel.Create("Cylinder and sector", schema);
        var control = model.AddExtrudedRectangle("Stock", 4, 2, 2, ifcType: "IfcBuildingElementProxy");
        var stock = control.Solid;
        var body = model.AddExtrudedRectangle("Cylinder and sector", 1, 1, 1, ifcType: "IfcBuildingElementProxy");
        var centre = new IfcVector3(30000, 0, 0);
        double angle = Math.PI / 16;
        double radius = ordinary ? 9600 : 9900;
        var hole = centre + new IfcVector3(radius * Math.Cos(angle), radius * Math.Sin(angle), -1000);
        var cut = new IfcBooleanResult
        {
            FirstSolid = new(new IfcCircleProfileDef(10000), 2000, centre),
            SecondSolid = new(new IfcRectangleProfileDef(60, 60), 4000, hole),
        };
        var tree = new IfcBooleanResult
        {
            Operator = IfcBooleanOperator.Union,
            FirstBoolean = cut,
            SecondRevolved = new IfcRevolvedAreaSolid(new IfcArbitraryClosedProfileDef([
                new(125, 375, 0), new(250, 750, 0), new(375, 750, 0), new(250, 375, 0),
            ]), Math.PI, IfcVector3.Zero, new IfcAxis1Placement(IfcVector3.Zero, new(3, 9, 0))),
        };
        body.Solid = null;
        body.BooleanResult = tree;

        if (!ordinary)
        {
            Assert.Throws<InvalidDataException>(() => model.OffsetCoordinates(new(370.0 / 123, -370.0 / 223, 0)));
            Assert.Same(stock, control.Solid);
            Assert.Same(tree, body.BooleanResult);
            Assert.Null(body.Mesh);
            var unchanged = Reopen(model).AllElements.Single(e => e.Name == body.Name);
            Assert.NotNull(unchanged.BooleanResult?.FirstBoolean?.FirstSolid?.Profile as IfcCircleProfileDef);
            Assert.Equal(hole, unchanged.BooleanResult?.FirstBoolean?.SecondSolid?.Position);
            return;
        }

        var offset = new IfcVector3(3, -2, 0);
        model.OffsetCoordinates(offset);
        var reopened = Reopen(model);
        Assert.Empty(reopened.BooleanImportWarnings);
        var moved = reopened.AllElements.Single(e => e.Name == body.Name);
        Assert.Equal(hole + offset, moved.BooleanResult?.FirstBoolean?.SecondSolid?.Position);
        var mesh = Assert.IsType<IfcMesh>(moved.Mesh);
        var at = hole + offset;
        double AreaOnPlane(Func<IfcVector3, double> across, double wall) => Enumerable.Range(0, mesh.TriangleCount).Sum(i =>
        {
            var a = mesh.Vertices[mesh.Indices[3 * i]];
            var b = mesh.Vertices[mesh.Indices[3 * i + 1]];
            var c = mesh.Vertices[mesh.Indices[3 * i + 2]];
            return Math.Abs(across(a) - wall) < 1e-6 && Math.Abs(across(b) - wall) < 1e-6 && Math.Abs(across(c) - wall) < 1e-6
                ? IfcVector3.Cross(b - a, c - a).Length / 2 : 0;
        });
        foreach (double wall in new[] { -30.0, 30.0 })
        {
            Assert.Equal(120000, AreaOnPlane(v => v.X - at.X, wall), 5);
            Assert.Equal(120000, AreaOnPlane(v => v.Y - at.Y, wall), 5);
        }
    }

    [Fact]
    public void OffsetCoordinates_RejectsAnUnsafeBooleanWithoutMovingOtherBodies()
    {
        var model = IfcModel.Create("Unsafe Boolean", IfcSchema.Ifc4);
        var box = model.AddExtrudedRectangle("Box", 4, 2, 2);
        var original = box.Solid;
        var revolution = new IfcRevolvedAreaSolid(new IfcArbitraryClosedProfileDef([
            new(125, 375, 0), new(250, 750, 0), new(375, 750, 0), new(250, 375, 0),
        ]), Math.PI, IfcVector3.Zero, new IfcAxis1Placement(IfcVector3.Zero, new(3, 9, 0)));
        var tree = new IfcBooleanResult
        {
            FirstRevolved = revolution,
            SecondHalfSpace = new IfcHalfSpaceSolid(new IfcPlane(IfcVector3.Zero, IfcVector3.UnitZ), true),
            Operator = IfcBooleanOperator.Union,
        };
        var element = new IfcElement { Id = 100, Name = "Union", BooleanResult = tree };
        model.Storeys[0].Elements.Insert(0, element);

        var error = Assert.Throws<InvalidDataException>(() => model.OffsetCoordinates(new(370.0 / 123, -370.0 / 223, 0)));
        Assert.Contains("Union", error.Message);
        Assert.Same(original, box.Solid);
        Assert.Same(tree, element.BooleanResult);
    }

    [Theory]
    [InlineData("IFC2X3", IfcSchema.Ifc2x3, false)]
    [InlineData("IFC2X3", IfcSchema.Ifc2x3, true)]
    [InlineData("IFC4", IfcSchema.Ifc4, false)]
    [InlineData("IFC4", IfcSchema.Ifc4, true)]
    public void OffsetCoordinates_DoesNotMakeABakedCurvedOperandSafeToConvert(string identifier, IfcSchema schema, bool rotated)
    {
        double angle = Math.PI / 64;
        var centre = new IfcVector3(9.995 * Math.Cos(angle), 9.995 * Math.Sin(angle), -1);
        var body = new StepBody();
        int direction = body.Direction(0, 0, 1);
        string sectionPosition = schema == IfcSchema.Ifc2x3 ? $"#{body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(0, 0)},$)")}" : "$";
        int circle = body.Add($"IFCCIRCLEPROFILEDEF(.AREA.,$,{sectionPosition},10.)");
        int rectangle = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,{sectionPosition},0.002,0.002)");
        int host = body.Add($"IFCEXTRUDEDAREASOLID(#{circle},#6,#{direction},2.)");
        int cutter = body.Add($"IFCEXTRUDEDAREASOLID(#{rectangle},#{body.Axis(centre, IfcVector3.UnitZ)},#{direction},4.)");
        int cut = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{host},#{cutter})");
        int placement = rotated ? body.Add($"IFCAXIS2PLACEMENT3D(#5,$,#{body.Direction(0, 1, 0)})") : 6;
        var model = GeometryItemFile.OpenPlaced(identifier, body, "CSG", placement, cut);
        var millimetres = IfcModel.Create("Millimetres", schema);
        var offset = new IfcVector3(1, 2, 0);
        if (rotated)
        {
            Assert.Throws<InvalidDataException>(() => IfcPatch.Merge([millimetres, model]));
            model.OffsetCoordinates(offset);
            Assert.Throws<InvalidDataException>(() => IfcPatch.Merge([millimetres, model]));
        }
        else
        {
            model.OffsetCoordinates(offset);
            var merged = Assert.Single(Reopen(IfcPatch.Merge([millimetres, model])).AllElements).BooleanResult!;
            AssertOperands(Assert.Single(model.AllElements).BooleanResult!, merged, 1000);
            Assert.Equal((centre + offset) * 1000, merged.SecondSolid!.Position);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void OffsetCoordinates_MovesEverySavedBody(IfcSchema schema, bool reopenFirst)
    {
        var model = CreateBodies(schema);
        if (reopenFirst) model = Reopen(model);
        // The merged elements share their bodies with the model they come from.
        var merged = IfcPatch.Merge([model, IfcModel.Create("Empty", schema)]);
        var before = Bodies(model);
        merged.OffsetCoordinates(new IfcVector3(1, 2, 3));
        foreach (var (name, body) in Bodies(model)) Assert.Equal(before[name].Vertices, body.Vertices);

        model.OffsetCoordinates(new IfcVector3(10, -20, 30));
        AssertBodies(before, model, v => v + new IfcVector3(10, -20, 30));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void ScaleModel_ScalesEverySavedBody(IfcSchema schema, bool reopenFirst)
    {
        var model = CreateBodies(schema);
        if (reopenFirst) model = Reopen(model);
        var before = Bodies(model);
        IfcPatch.ScaleModel(model, 2);
        AssertBodies(before, model, v => v * 2);

        var wall = Reopen(model).AllElements.Single(e => e.Name == "Wall");
        Assert.NotNull(wall.Solid);
        Assert.NotNull(Assert.Single(wall.Openings).Solid);
        double cut = GeometryItemFile.SignedVolume(wall.GetCutMesh(out int uncut)!);
        Assert.Equal(0, uncut);
        Assert.Equal(16, cut, 9);
    }

    [Fact]
    public void ScaleModel_UsesTheEditedSweepAndKeepsTheCoarseMeshOfACut()
    {
        var model = Reopen(CreateBodies(IfcSchema.Ifc4));
        var wall = model.AllElements.Single(e => e.Name == "Wall");
        wall.Solid!.Depth = 6;
        Assert.Single(wall.Openings).Solid!.Profile = new IfcCircleProfileDef(0.5);
        model.AddExtrudedCircle("Column", 0.5, 3);
        IfcPatch.ScaleModel(model, 2);
        Assert.Equal(12, wall.GetEffectiveMesh()!.BoundingBox.Size.Z);
        Assert.Equal(2 * 16, wall.Openings[0].GetEffectiveMesh()!.Vertices.Count);
        Assert.Equal(2 * 64, model.AllElements.Single(e => e.Name == "Column").GetEffectiveMesh()!.Vertices.Count);
        Assert.Equal(12, Reopen(model).AllElements.Single(e => e.Name == "Wall").GetEffectiveMesh()!.BoundingBox.Size.Z);
    }

    [Fact]
    public void ScaleModel_LeavesTheModelUnchangedWhenABooleanCannotBeScaled()
    {
        var model = CreateBodies(IfcSchema.Ifc4);
        model.Storeys[0].Elevation = 5;
        model.AddClippedSolid("Union", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(1, 1), 1),
            new IfcPlane(IfcVector3.Zero, IfcVector3.UnitZ)).BooleanResult!.SecondHalfSpace = null;
        var before = Bodies(model);
        var error = Assert.Throws<InvalidDataException>(() => IfcPatch.ScaleModel(model, 2));
        Assert.Contains("'Union'", error.Message, StringComparison.Ordinal);
        Assert.Equal(5, model.Storeys[0].Elevation);
        foreach (var (name, body) in Bodies(model)) Assert.Equal(before[name].Vertices, body.Vertices);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, -2, true, 1)]
    [InlineData(IfcSchema.Ifc4, -2, true, 1)]
    [InlineData(IfcSchema.Ifc4, -2, false, 1)]
    [InlineData(IfcSchema.Ifc4, -2, true, 1.04)]
    [InlineData(IfcSchema.Ifc4, 2, true, 1)]
    public void ScaleModel_KeepsCoaxialOpeningCutsAtCompatibleResolution(IfcSchema schema, double factor, bool mapped, double radius)
    {
        var source = IfcModel.Create("Coaxial opening", schema);
        var host = source.AddExtrudedCircle("Cylinder", 1, 3, ifcType: "IfcBuildingElementProxy");
        source.AddOpening(host, "Cutter", new IfcExtrudedAreaSolid(new IfcCircleProfileDef(radius), 3, new(0, 0, 1)));
        string text = source.ToStepString();
        if (mapped)
        {
            var step = StepReader.Read(new StringReader(text));
            var opening = Assert.Single(step.OfType("IFCOPENINGELEMENT"));
            var shape = step.Find(opening.GetRef(6))!;
            var rep = step.Find(Assert.Single(shape.GetRefList(2)))!;
            int next = step.OfType("IFCRELVOIDSELEMENT").Single().Id + 100;
            string oldRep = $"#{rep.Id}=IFCSHAPEREPRESENTATION({rep.RawArgs});";
            Assert.Contains(oldRep, text);
            text = text.Replace(oldRep,
                $"#{rep.Id}=IFCSHAPEREPRESENTATION({rep.Arguments[0]},'Body','MappedRepresentation',(#{next + 4}));\n" +
                $"#{next}=IFCCARTESIANPOINT((0.,0.,0.));\n" +
                $"#{next + 1}=IFCAXIS2PLACEMENT3D(#{next},$,$);\n" +
                $"#{next + 2}=IFCREPRESENTATIONMAP(#{next + 1},#{next + 5});\n" +
                $"#{next + 3}=IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#{next},$,$);\n" +
                $"#{next + 4}=IFCMAPPEDITEM(#{next + 2},#{next + 3});\n" +
                $"#{next + 5}=IFCSHAPEREPRESENTATION({rep.Arguments[0]},$,'SweptSolid',{rep.Arguments[3]});",
                StringComparison.Ordinal);
        }
        var model = IfcModel.Open(new StringReader(text));
        var imported = Assert.Single(model.AllElements);
        Assert.Equal(!mapped, Assert.Single(imported.Openings).Solid is not null);
        var before = Assert.IsType<IfcMesh>(imported.GetCutMesh(out int uncutBefore));
        Assert.Equal(0, uncutBefore);
        Assert.Equal(1, before.BoundingBox.Max.Z, 8);

        IfcPatch.ScaleModel(model, factor);
        var cut = Assert.IsType<IfcMesh>(Assert.Single(Reopen(model).AllElements).GetCutMesh(out int uncut));
        Assert.Equal(0, uncut);
        Assert.Equal(Math.Min(factor, 0), cut.BoundingBox.Min.Z, 8);
        Assert.Equal(Math.Max(factor, 0), cut.BoundingBox.Max.Z, 8);
        Assert.Equal(8 * SignedVolume(before), SignedVolume(cut), 8);
    }

    [Fact]
    public void ScaleModel_LeavesTheModelUnchangedWhenAnElevationOverflows()
    {
        var model = IfcModel.Create("Storeys", IfcSchema.Ifc4);
        var low = model.Storeys[0];
        low.Elevation = 3;
        var high = model.AddStorey("High", double.MaxValue);
        var box = model.AddExtrudedRectangle("Box", 4, 4, 4);
        var original = box.Solid;

        Assert.Throws<InvalidDataException>(() => IfcPatch.ScaleModel(model, 2));
        Assert.Same(original, box.Solid);
        Assert.Equal(4, box.Solid!.Depth);
        Assert.Equal(3, low.Elevation);
        Assert.Equal(double.MaxValue, high.Elevation);
    }

    [Fact]
    public void ScaleModel_MirrorsASweepAsItsMesh()
    {
        var model = IfcModel.Create("Mirror", IfcSchema.Ifc4);
        var box = model.AddExtrudedRectangle("Box", 1, 1, 2);
        IfcPatch.ScaleModel(model, -1);
        Assert.Null(box.Solid);
        Assert.Equal(-2, box.Mesh!.BoundingBox.Min.Z);
    }

    [Fact]
    public void ScaleModel_RejectsZeroWithoutChangingTheModel()
    {
        var model = IfcModel.Create("Scale", IfcSchema.Ifc4);
        var box = model.AddExtrudedRectangle("Box", 1, 1, 1);
        var extrusion = box.Solid;
        model.Storeys[0].Elevation = 4;

        Assert.Throws<ArgumentOutOfRangeException>(() => IfcPatch.ScaleModel(model, 0));
        Assert.Same(extrusion, box.Solid);
        Assert.Equal(4, model.Storeys[0].Elevation);
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(2)]
    public void ScaleModel_KeepsTheWindingOfAnOuterAndVoidShell(double factor)
    {
        var model = CreateBooleanBox(IfcSchema.Ifc2x3, throughSlot: false);
        var box = Assert.Single(model.AllElements);
        box.BooleanResult!.FirstSolid!.Profile = new IfcRectangleProfileDef(4, 4);
        box.BooleanResult.SecondSolid!.Profile = new IfcRectangleProfileDef(1, 1);
        box.BooleanResult.SecondSolid.Depth = 1;
        (box.Mesh, box.BooleanResult) = (box.BooleanResult.ToMesh(), null);
        IfcPatch.ScaleModel(model, factor);

        var mesh = Assert.IsType<IfcMesh>(box.Mesh);
        Assert.Equal(504, SignedVolume(mesh), 8);
        var text = model.ToStepString();
        var step = StepReader.Read(new StringReader(text));
        var body = Assert.Single(step.OfType("IFCSHAPEREPRESENTATION"));
        var item = step.Find(Assert.Single(body.GetRefList(3)))!;
        Assert.Equal("IFCFACETEDBREPWITHVOIDS", item.Type);
        int voidId = Assert.Single(item.GetRefList(1));
        Assert.NotEqual(item.GetRef(0), voidId);
        Assert.Equal("IFCCLOSEDSHELL", step.Find(voidId)?.Type);

        var saved = Assert.Single(IfcModel.Open(new StringReader(text)).AllElements).GetEffectiveMesh()!;
        Assert.Equal(new IfcVector3(-4, -4, factor < 0 ? -8 : 0), saved.BoundingBox.Min);
        Assert.Equal(new IfcVector3(4, 4, factor < 0 ? 0 : 8), saved.BoundingBox.Max);
        var volumes = IfcMeshTopology.GetParts(saved.Vertices.Count, saved.Indices)
            .Select(part => SignedVolume(IfcMesh.Create(0, "Shell", saved.Vertices, part.Indices))).Order().ToArray();
        Assert.Equal(2, volumes.Length);
        Assert.Equal(-8, volumes[0], 8);
        Assert.Equal(512, volumes[1], 8);
    }

    // A 4 x 0.2 x 3 m wall with a 1 x 2 m door opening, a space, a clipped box, a box with a slot and a ring
    private static IfcModel CreateBodies(IfcSchema schema)
    {
        var model = CreateBooleanBox(schema, throughSlot: true);
        var wall = model.AddExtrudedRectangle("Wall", 4, 0.2, 3, position: new IfcVector3(20, 0, 0));
        model.AddOpening(wall, "Opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(1, 0.4), 2, new IfcVector3(20, 0, 0)),
            filling: new IfcElement
            {
                Id = 50, Name = "Door", IfcType = "IfcDoor",
                Solid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(1, 0.1), 2, new IfcVector3(20, 0, 0)),
            });
        model.AddSpace("Room").Solid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(4, 3), 3, new IfcVector3(20, 2, 0));
        model.AddClippedSolid("Clipped", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(1, 1), 4, new IfcVector3(30, 0, 0)),
            new IfcPlane(new IfcVector3(30, 0, 3), IfcVector3.UnitZ), agreementFlag: false);
        model.AddRevolvedSolid("Ring", new IfcRectangleProfileDef(0.2, 0.4, new IfcVector3(1, 0, 0)), Math.PI,
            position: new IfcVector3(40, 0, 0), axis: new IfcAxis1Placement(new IfcVector3(40, 0, 0), IfcVector3.UnitY));
        return model;
    }

    private static Dictionary<string, IfcMesh> Bodies(IfcModel model) =>
        model.AllElements.Concat(model.AllSpaces).Concat(model.AllOpenings).Concat(model.AllOpenings.Select(o => o.Filling!))
            .DistinctBy(e => e.Name).ToDictionary(e => e.Name, e => e.GetEffectiveMesh()!);

    private static void AssertBodies(Dictionary<string, IfcMesh> before, IfcModel model, Func<IfcVector3, IfcVector3> map)
    {
        Assert.Equal(7, before.Count);
        foreach (var bodies in new[] { Bodies(model), Bodies(Reopen(model)) })
        {
            Assert.Equal(before.Keys.Order(), bodies.Keys.Order());
            foreach (var (name, body) in bodies)
            {
                // The ring is converted with more segments, which only affect its curved extent.
                if (name == "Ring")
                {
                    var (box, old) = (body.BoundingBox, before[name].BoundingBox);
                    Assert.True((box.Center - map(old.Center)).Length < 0.01 * box.Size.Length, $"{name}: {box} from {old}");
                    continue;
                }
                AssertSameBounds(IfcMesh.Create(0, name, before[name].Vertices.Select(map).ToList(), before[name].Indices), body, name);
            }
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Merge_DoesNotReplaceSeparatedCapsWithACollapsedExtrusion(IfcSchema schema, bool distant)
    {
        var first = IfcModel.Create("Metres", schema);
        first.LengthUnit = IfcLengthUnit.Metre;
        var second = IfcModel.Create("Millimetres", schema);
        double z = distant ? (1L << 53) - 19 : 0;
        second.AddExtrudedRectangle("Thin stock", 100, 100, 0.75,
            position: new IfcVector3(0, 0, z), ifcType: "IfcBuildingElementProxy");

        var merged = IfcPatch.Merge([first, second]);
        var mesh = Assert.Single(merged.AllElements).GetEffectiveMesh()!;
        double expectedSpan = distant ? 0.001953125 : 0.00075;
        Assert.Equal(expectedSpan, mesh.BoundingBox.Max.Z - mesh.BoundingBox.Min.Z);
        var reopened = Assert.Single(Reopen(merged).AllElements);
        var saved = reopened.GetEffectiveMesh()!;
        Assert.Equal(expectedSpan, saved.BoundingBox.Max.Z - saved.BoundingBox.Min.Z);
        AssertNondegenerate(saved);
        Assert.Equal(expectedSpan * 0.01, SignedVolume(saved, new IfcVector3(0, 0, saved.BoundingBox.Min.Z)), 14);
        Assert.Equal(!distant, reopened.Solid is not null);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_UsesTheEditedCutterOfAReopenedBoolean(IfcSchema schema)
    {
        var millimetres = IfcModel.Create("Millimetres", schema);
        var metres = Reopen(CreateBooleanBox(schema, throughSlot: true));
        var box = Assert.Single(metres.AllElements);
        Assert.Equal(112, SignedVolume(Assert.IsType<IfcMesh>(box.Mesh)), 8);
        Assert.IsType<IfcBooleanResult>(box.BooleanResult).SecondSolid!.Profile = new IfcRectangleProfileDef(2, 6);

        var merged = IfcPatch.Merge([millimetres, metres]);
        CheckCut(merged);
        CheckCut(Reopen(merged));
        Assert.Equal(112, SignedVolume(box.Mesh!), 8);

        static void CheckCut(IfcModel model)
        {
            Assert.Equal(IfcLengthUnit.Millimetre, model.LengthUnit);
            var mesh = Assert.IsType<IfcMesh>(Assert.Single(model.AllElements).GetEffectiveMesh());
            Assert.Equal(96, SignedVolume(mesh) / 1e9, 8);
            Assert.Equal(-1000, mesh.Vertices.Where(v => v.X < 0).Max(v => v.X), 8);
            Assert.Equal(1000, mesh.Vertices.Where(v => v.X > 0).Min(v => v.X), 8);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Merge_WritesAnEnclosedCutAsAVoidAndASlotAsSeparateSolids(bool throughSlot)
    {
        var millimetres = IfcModel.Create("Millimetres", IfcSchema.Ifc2x3);
        var metres = Reopen(CreateBooleanBox(IfcSchema.Ifc2x3, throughSlot));
        Assert.Single(metres.AllElements).BooleanResult = null;
        var merged = IfcPatch.Merge([millimetres, metres]);
        var stepText = merged.ToStepString();
        var step = StepReader.Read(new StringReader(stepText));
        var body = Assert.Single(step.OfType("IFCSHAPEREPRESENTATION"));
        var items = body.GetRefList(3).Select(id => step.Find(id)!).ToArray();
        var reopened = IfcModel.Open(new StringReader(stepText));
        var mesh = Assert.IsType<IfcMesh>(Assert.Single(reopened.AllElements).GetEffectiveMesh());
        Assert.Equal(throughSlot ? 112 : 124, SignedVolume(mesh) / 1e9, 8);

        if (throughSlot)
        {
            Assert.Equal(2, items.Length);
            var parts = IfcMeshTopology.GetParts(mesh.Vertices.Count, mesh.Indices);
            Assert.Equal(2, parts.Count);
            Assert.All(parts, part => Assert.Equal(56, SignedVolume(IfcMesh.Create(0, "Part", mesh.Vertices, part.Indices)) / 1e9, 8));
            Assert.All(items, item => Assert.Equal("IFCFACETEDBREP", item.Type));
        }
        else
        {
            var item = Assert.Single(items);
            Assert.Equal("IFCFACETEDBREPWITHVOIDS", item.Type);
            int voidId = Assert.Single(item.GetRefList(1));
            Assert.NotEqual(item.GetRef(0), voidId);
            Assert.Equal("IFCCLOSEDSHELL", step.Find(voidId)?.Type);
        }
    }

    [Fact]
    public void Merge_UsesTheEditedRevolutionInsteadOfItsImportedOperandMesh()
    {
        var metres = CreateBooleanBox(IfcSchema.Ifc4, throughSlot: true);
        var tree = Assert.Single(metres.AllElements).BooleanResult!;
        var origin = new IfcVector3(0, 10, 0);
        tree.Operator = IfcBooleanOperator.Union;
        tree.SecondSolid = null;
        tree.SecondRevolved = new IfcRevolvedAreaSolid(
            new IfcRectangleProfileDef(1, 2) { Position = new IfcVector3(3, 0, 0) },
            Math.PI / 2, origin, new IfcAxis1Placement(origin, IfcVector3.UnitY));

        metres = Reopen(metres);
        var imported = Assert.Single(metres.AllElements);
        var importedTree = Assert.IsType<IfcBooleanResult>(imported.BooleanResult);
        Assert.NotNull(importedTree.SecondMesh);
        Assert.Empty(metres.BooleanImportWarnings);
        Assert.IsType<IfcRevolvedAreaSolid>(importedTree.SecondRevolved).Angle = Math.PI;
        // The ring does not touch the 8 x 4 x 4 box
        double expected = 128 + Math.Abs(SignedVolume(importedTree.SecondRevolved.ToMesh()));
        Assert.True(expected > SignedVolume(imported.Mesh!));

        var millimetres = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        var merged = Assert.Single(IfcPatch.Merge([millimetres, metres]).AllElements);
        Assert.Equal(expected, SignedVolume(merged.Mesh!) / 1e9, 8);
        Assert.Equal(Math.PI, merged.BooleanResult!.SecondRevolved!.Angle);
    }

    // The slot was too narrow to evaluate on import; the merge converts the operands as they are now
    [Fact]
    public void Merge_ConvertsABooleanRepairedAfterItFailedOnImport()
    {
        var metres = CreateBooleanBox(IfcSchema.Ifc4, throughSlot: true);
        var tree = Assert.Single(metres.AllElements).BooleanResult!;
        tree.FirstSolid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(10_000, 2), 2);
        tree.SecondSolid!.Profile = new IfcRectangleProfileDef(0.0005, 4);
        metres = Reopen(metres);
        Assert.Contains("not evaluated", Assert.Single(metres.BooleanImportWarnings), StringComparison.Ordinal);
        Assert.Single(metres.AllElements).BooleanResult!.SecondSolid!.Profile = new IfcRectangleProfileDef(1, 4);

        var merged = Reopen(IfcPatch.Merge([IfcModel.Create("Millimetres", IfcSchema.Ifc4), metres]));
        Assert.Equal((10_000 - 1) * 4, SignedVolume(Assert.Single(merged.AllElements).GetEffectiveMesh()!) / 1e9, 6);
    }

    private static IfcModel CreateCylinderCut(IfcSchema schema, IfcVector3 centre, double width)
    {
        var metres = CreateBooleanBox(schema, throughSlot: true);
        var tree = Assert.Single(metres.AllElements).BooleanResult!;
        tree.FirstSolid = new IfcExtrudedAreaSolid(new IfcCircleProfileDef(10), 2);
        tree.SecondSolid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(width, width), 4, centre);
        return metres;
    }

    // A cut may be smaller than the facets of a curved body, so its operands are saved, not their evaluation.
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "hole near the edge")]
    [InlineData(IfcSchema.Ifc4, "hole near the edge")]
    [InlineData(IfcSchema.Ifc2x3, "nested")]
    [InlineData(IfcSchema.Ifc4, "nested")]
    [InlineData(IfcSchema.Ifc4, "union cutter")]
    [InlineData(IfcSchema.Ifc4, "mesh cutter")]
    [InlineData(IfcSchema.Ifc4, "hollow")]
    [InlineData(IfcSchema.Ifc4, "placed ellipse")]
    [InlineData(IfcSchema.Ifc4, "intersection")]
    [InlineData(IfcSchema.Ifc4, "revolution")]
    [InlineData(IfcSchema.Ifc2x3, "thin overlap")]
    [InlineData(IfcSchema.Ifc4, "thin overlap")]
    [InlineData(IfcSchema.Ifc4, "parallel cylinders")]
    [InlineData(IfcSchema.Ifc4, "tangent half-space")]
    [InlineData(IfcSchema.Ifc4, "tangent box")]
    public void Merge_KeepsTheOperandsOfACurvedBoolean(IfcSchema schema, string shape)
    {
        double angle = Math.PI / 512;
        var metres = CreateCylinderCut(schema, new(9.99997 * Math.Cos(angle), 9.99997 * Math.Sin(angle), -1), 0.00002);
        var tree = Assert.Single(metres.AllElements).BooleanResult!;
        var far = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(2, 2), 4, new(-10, 0, -1));
        switch (shape)
        {
            case "nested":
                tree.FirstBoolean = new() { FirstSolid = tree.FirstSolid, SecondSolid = far };
                tree.FirstSolid = null;
                break;
            case "union cutter":
                tree.SecondBoolean = new() { Operator = IfcBooleanOperator.Union, FirstSolid = tree.SecondSolid, SecondSolid = far };
                tree.SecondSolid = null;
                break;
            case "mesh cutter": (tree.SecondSolid, tree.SecondMesh) = (null, tree.SecondSolid!.ToMesh()); break;
            case "hollow": tree.FirstSolid!.Profile = new IfcCircleHollowProfileDef(10, 1); break;
            case "placed ellipse":
                tree.FirstSolid!.Profile = new IfcEllipseProfileDef(10, 8, new IfcVector3(2, -3, 0), rotationRadians: Math.PI / 2);
                break;
            case "intersection": tree.Operator = IfcBooleanOperator.Intersection; break;
            case "revolution":
                tree.SecondSolid = null;
                tree.SecondRevolved = new IfcRevolvedAreaSolid(new IfcRectangleProfileDef(1, 2, new IfcVector3(3, 0, 0)), Math.PI,
                    IfcVector3.Zero, new IfcAxis1Placement(IfcVector3.Zero, IfcVector3.UnitY));
                break;
            case "thin overlap":
                tree.Operator = IfcBooleanOperator.Intersection;
                tree.SecondSolid = new(new IfcRectangleProfileDef(40, 40), 1, new(0, 0, 1.999999));
                break;
            case "parallel cylinders":
                tree.Operator = IfcBooleanOperator.Union;
                tree.SecondSolid = new(new IfcCircleProfileDef(10), 2, new(5, 0, 0));
                break;
            case "tangent half-space":
                tree.SecondSolid = null;
                tree.SecondHalfSpace = new(new IfcPlane(new(10, 0, 0), IfcVector3.UnitX), agreementFlag: false);
                break;
            case "tangent box": tree.SecondSolid = new(new IfcRectangleProfileDef(1, 1), 4, new(10.5, 0, -1)); break;
        }

        metres = Reopen(metres);
        var merged = IfcPatch.Merge([IfcModel.Create("Millimetres", schema), metres]);
        tree = Assert.Single(metres.AllElements).BooleanResult!;
        AssertOperands(tree, Assert.Single(merged.AllElements).BooleanResult, 1000);
        AssertOperands(tree, Assert.Single(Reopen(merged).AllElements).BooleanResult, 1000);
    }

    private static void AssertOperands(IfcBooleanResult expected, IfcBooleanResult? actual, double factor)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Operator, actual.Operator);
        AssertOperand(expected.FirstSolid, expected.FirstRevolved, expected.FirstMesh, actual.FirstSolid, actual.FirstRevolved, actual.FirstMesh);
        AssertOperand(expected.SecondSolid, expected.SecondRevolved, expected.SecondMesh, actual.SecondSolid, actual.SecondRevolved, actual.SecondMesh);
        if (expected.FirstBoolean is { } first) AssertOperands(first, actual.FirstBoolean, factor);
        if (expected.SecondBoolean is { } second) AssertOperands(second, actual.SecondBoolean, factor);
        Assert.Equal(expected.SecondHalfSpace?.AgreementFlag, actual.SecondHalfSpace?.AgreementFlag);
        if (expected.SecondHalfSpace?.BaseSurface is { } plane)
        {
            Assert.Equal(plane.Location * factor, actual.SecondHalfSpace!.BaseSurface.Location);
            Assert.Equal(factor < 0 ? -plane.Normal : plane.Normal, actual.SecondHalfSpace.BaseSurface.Normal);
        }

        void AssertOperand(IfcExtrudedAreaSolid? solid, IfcRevolvedAreaSolid? revolution, IfcMesh? mesh,
            IfcExtrudedAreaSolid? actualSolid, IfcRevolvedAreaSolid? actualRevolution, IfcMesh? actualMesh)
        {
            Assert.Equal(solid?.Profile.GetType(), actualSolid?.Profile.GetType());
            Assert.Equal(revolution?.Profile.GetType(), actualRevolution?.Profile.GetType());
            if ((solid?.ToMesh() ?? revolution?.ToMesh() ?? mesh) is { } body)
                AssertSamePoints(IfcTransform.Scale(factor).ApplyTo(body), actualSolid?.ToMesh() ?? actualRevolution?.ToMesh() ?? actualMesh);
        }
    }

    internal static void AssertSamePoints(IfcMesh expected, IfcMesh? actual)
    {
        Assert.NotNull(actual);
        double tolerance = expected.BoundingBox.Size.Length * 1e-9;
        Assert.All(expected.Vertices, v => Assert.Contains(actual.Vertices, other => (other - v).Length <= tolerance));
        Assert.All(actual.Vertices, v => Assert.Contains(expected.Vertices, other => (other - v).Length <= tolerance));
        Assert.Equal(1, SignedVolume(actual, expected.Vertices[0]) / SignedVolume(expected, expected.Vertices[0]), 6);
    }

    // The angle section has no rotation of its own, so its flat faces are mirrored as a mesh.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScaleModel_MirrorsTheOperandsOfABoolean(bool angle)
    {
        var at = new IfcVector3(3, 1, 0);
        var model = CreateBooleanBox(IfcSchema.Ifc4, throughSlot: true);
        var element = Assert.Single(model.AllElements);
        var tree = element.BooleanResult!;
        tree.FirstSolid = new IfcExtrudedAreaSolid(angle
            ? new IfcLShapeProfileDef { Depth = 4, Width = 2, Thickness = 0.2, Position = at }
            : new IfcUShapeProfileDef { Depth = 4, FlangeWidth = 2, WebThickness = 0.2, FlangeThickness = 0.3, Position = at },
            5, new IfcVector3(7, 8, 9)) { Direction = new IfcVector3(1, 2, 3).Normalized() };
        tree.SecondSolid = null;
        tree.SecondRevolved = new IfcRevolvedAreaSolid(new IfcRectangleProfileDef(1, 2, new IfcVector3(3, 0, 0)), Math.PI / 2,
            new IfcVector3(1, 2, 3), new IfcAxis1Placement(new IfcVector3(1, 2, 3), IfcVector3.UnitY));

        IfcPatch.ScaleModel(model, -2);
        var mirrored = element.BooleanResult!;
        Assert.Equal(angle, mirrored.FirstSolid is null);
        AssertSamePoints(IfcTransform.Scale(-2).ApplyTo(tree.FirstSolid.ToMesh()), mirrored.FirstSolid?.ToMesh() ?? mirrored.FirstMesh);
        AssertSamePoints(IfcTransform.Scale(-2).ApplyTo(tree.SecondRevolved.ToMesh()), mirrored.SecondRevolved?.ToMesh());
        AssertOperands(mirrored, Assert.Single(Reopen(model).AllElements).BooleanResult, 1);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Patch_DoesNotEraseAThinHalfSpaceIntersection(IfcSchema schema, bool merge)
    {
        var source = IfcModel.Create("Metres", schema);
        source.LengthUnit = IfcLengthUnit.Metre;
        double start = merge ? 1_000_000_000_000.0026 : 0;
        double planeZ = merge ? Math.BitIncrement(start) : 0.03125;
        var body = source.AddExtrudedRectangle("Slice", 2, 2, 4, position: new(0, 0, start),
            ifcType: "IfcBuildingElementProxy");
        var plane = new IfcPlane(new(0, 0, planeZ), IfcVector3.UnitZ);
        var tree = new IfcBooleanResult(body.Solid!, new IfcHalfSpaceSolid(plane, true), IfcBooleanOperator.Intersection);
        body.BooleanResult = tree;
        body.Solid = null;

        var before = Assert.IsType<IfcMesh>(Assert.Single(Reopen(source).AllElements).Mesh);
        Assert.Equal(planeZ - start, before.BoundingBox.Max.Z - before.BoundingBox.Min.Z);
        Assert.Equal(4 * (planeZ - start), SignedVolume(before, new(0, 0, start)), 10);
        var target = IfcModel.Create("Millimetres", schema);
        double savedStart, span, width;
        IfcModel patched;
        if (merge)
        {
            Assert.Equal(start * 1000, planeZ * 1000);
            Assert.Throws<InvalidDataException>(() => IfcPatch.Merge([target, source]));
            Assert.Same(tree, body.BooleanResult);
            plane.Location = new(0, 0, Math.BitIncrement(planeZ));
            patched = IfcPatch.Merge([target, source]);
            savedStart = start * 1000;
            span = 0.125;
            width = 2000;
        }
        else
        {
            // A stale preview would report an empty source cut and let the fallback discard the slice.
            tree.FirstMesh = Box(new(-1, -1, 1), new(1, 1, 5));
            Assert.Throws<InvalidDataException>(() => source.OffsetCoordinates(new(0, 0, Math.ScaleB(1, 49))));
            Assert.Same(tree, body.BooleanResult);
            source.OffsetCoordinates(new(0, 0, 10));
            patched = source;
            savedStart = 10;
            span = 0.03125;
            width = 2;
        }

        var reopened = Reopen(patched);
        Assert.Empty(reopened.BooleanImportWarnings);
        var saved = Assert.Single(reopened.AllElements);
        Assert.NotNull(saved.BooleanResult?.SecondHalfSpace);
        var mesh = Assert.IsType<IfcMesh>(saved.Mesh);
        Assert.Equal(savedStart, mesh.BoundingBox.Min.Z);
        Assert.Equal(span, mesh.BoundingBox.Max.Z - mesh.BoundingBox.Min.Z);
        Assert.Equal(width * width * span, SignedVolume(mesh, new(0, 0, savedStart)), 8);
    }

    [Fact]
    public void Merge_ChecksTheClippedOperandOfANestedHalfSpace()
    {
        const double start = 1_000_000_000_000.0026;
        var source = IfcModel.Create("Metres", IfcSchema.Ifc4);
        source.LengthUnit = IfcLengthUnit.Metre;
        var body = source.AddExtrudedRectangle("Slice", 2, 2, 4, position: new(0, 0, start - 1),
            ifcType: "IfcBuildingElementProxy");
        var plane = new IfcPlane(new(0, 0, Math.BitIncrement(start)), IfcVector3.UnitZ);
        body.BooleanResult = new IfcBooleanResult
        {
            FirstBoolean = new IfcBooleanResult(body.Solid!, new IfcHalfSpaceSolid(new IfcPlane(new(0, 0, start), IfcVector3.UnitZ))),
            SecondHalfSpace = new IfcHalfSpaceSolid(plane),
            Operator = IfcBooleanOperator.Intersection,
        };
        body.Solid = null;
        var before = Assert.IsType<IfcMesh>(Assert.Single(Reopen(source).AllElements).Mesh);
        Assert.InRange(SignedVolume(before, new(0, 0, start)) / (4 * (plane.Location.Z - start)), 0.999999, 1.000001);

        var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        Assert.Throws<InvalidDataException>(() => IfcPatch.Merge([target, source]));
        plane.Location = new(0, 0, Math.BitIncrement(plane.Location.Z));
        var saved = Assert.IsType<IfcMesh>(Assert.Single(Reopen(IfcPatch.Merge([target, source])).AllElements).Mesh);
        Assert.Equal(0.125, saved.BoundingBox.Max.Z - saved.BoundingBox.Min.Z);
        Assert.Equal(500_000, SignedVolume(saved, new(0, 0, start * 1000)), 8);
    }

    // A face of the operand on the clipping plane is a rounding error away from it, on a side that conversion can change.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Patch_KeepsAWallWithAFaceOnItsClippingPlane(bool endFace, bool distant)
    {
        var origin = distant ? new IfcVector3(500_123.456, 5_812_345.678, 57.89) : IfcVector3.Zero;
        for (int i = 0; i < 60; i++)
        {
            var (sin, cos) = Math.SinCos(0.37 * i);
            IfcVector3 At(double along, double across, double up) => new(along * cos - across * sin, along * sin + across * cos, up);
            IfcBooleanResult Clipped()
            {
                var wall = new IfcExtrudedAreaSolid(new IfcArbitraryClosedProfileDef(
                    [At(0, -0.15, 0), At(6, -0.15, 0), At(6, 0.15, 0), At(0, 0.15, 0)]), 3, origin);
                if (endFace)
                    return new IfcBooleanResult(wall, new IfcHalfSpaceSolid(new IfcPlane(origin + At(6, 0, 0), At(-1, 0, 0))));
                // A roof cuts off the part above it, and does so again.
                var roof = new IfcPlane(origin + At(0, 0, 1.5), At(0.2, 0, -1).Normalized());
                return new IfcBooleanResult
                {
                    FirstBoolean = new IfcBooleanResult(wall, new IfcHalfSpaceSolid(roof)),
                    SecondHalfSpace = new IfcHalfSpaceSolid(roof),
                    Operator = IfcBooleanOperator.Difference,
                };
            }
            IfcModel Metres()
            {
                var model = IfcModel.Create("Metres", IfcSchema.Ifc4);
                model.LengthUnit = IfcLengthUnit.Metre;
                model.Storeys[0].Elements.Add(new IfcElement { Id = 1, Name = "Wall", IfcType = "IfcWall", BooleanResult = Clipped() });
                return model;
            }
            // 6 x 0.3 m, 3 m high or cut from 1.5 m up to 2.7 m
            double volume = endFace ? 5.4 : 3.78;

            AssertWall(IfcPatch.Merge([IfcModel.Create("Millimetres", IfcSchema.Ifc4), Metres()]), 1000, origin * 1000);
            var scaled = Metres();
            IfcPatch.ScaleModel(scaled, 0.3048);
            AssertWall(scaled, 0.3048, origin * 0.3048);
            var moved = Metres();
            moved.OffsetCoordinates(new(12.3, 45.6, 7.8));
            AssertWall(moved, 1, origin + new IfcVector3(12.3, 45.6, 7.8));

            void AssertWall(IfcModel model, double scale, IfcVector3 at)
            {
                var saved = Assert.Single(Reopen(model).AllElements);
                Assert.NotNull(saved.BooleanResult?.SecondHalfSpace);
                Assert.Equal(1, SignedVolume(saved.Mesh!, at) / (volume * scale * scale * scale), 6);
            }
        }
    }

    // Far from the origin the metres cannot hold the 0.75 mm depth, so the operand is converted as its mesh.
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Merge_DoesNotKeepACollapsedExtrusionOperand(IfcSchema schema, bool distant)
    {
        var first = IfcModel.Create("Metres", schema);
        first.LengthUnit = IfcLengthUnit.Metre;
        var second = IfcModel.Create("Millimetres", schema);
        double z = distant ? (1L << 53) - 19 : 0;
        var stock = second.AddExtrudedRectangle("Thin stock", 100, 100, 0.75,
            position: new IfcVector3(0, 0, z), ifcType: "IfcBuildingElementProxy");
        stock.BooleanResult = new IfcBooleanResult
        {
            Operator = IfcBooleanOperator.Difference,
            FirstSolid = stock.Solid,
            SecondHalfSpace = new IfcHalfSpaceSolid(new IfcPlane(new IfcVector3(25, 0, z), IfcVector3.UnitX)),
        };
        stock.Solid = null;

        var reopened = Assert.Single(Reopen(IfcPatch.Merge([first, second])).AllElements);
        Assert.Equal(distant, Assert.IsType<IfcBooleanResult>(reopened.BooleanResult).FirstSolid is null);
        double expectedSpan = distant ? 0.001953125 : 0.00075;
        var saved = reopened.GetEffectiveMesh()!;
        Assert.Equal(expectedSpan, saved.BoundingBox.Max.Z - saved.BoundingBox.Min.Z);
        // The cut leaves the 25 by 100 mm part of the 100 mm square beyond x = 25 mm.
        Assert.Equal(expectedSpan * 0.0025, SignedVolume(saved, new IfcVector3(0, 0, saved.BoundingBox.Min.Z)), 14);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Merge_RefusesAMeshThatRoundingWouldFlattenOrOpen(bool withVoid)
    {
        // Two neighbouring numbers of metres that round to the same number of millimetres
        double left = 1_000_000_000_000.0026, right = Math.BitIncrement(left);
        Assert.Equal(left * 1000, right * 1000);
        var body = withVoid
            ? Join(Box(new(left, 0, 0), new(left + 10, 10, 10)), Box(new(right, 4, 4), new(left + 6, 6, 6), inward: true))
            : Box(new(left, 0, 0), new(right, 10, 10));
        var metres = IfcModel.Create("Metres", IfcSchema.Ifc2x3);
        metres.LengthUnit = IfcLengthUnit.Metre;
        metres.Storeys[0].Elements.Add(new IfcElement { Id = 1, Name = "Distant", IfcType = "IfcBuildingElementProxy", Mesh = body });
        var error = Assert.Throws<InvalidDataException>(() => IfcPatch.Merge([IfcModel.Create("Millimetres", IfcSchema.Ifc2x3), metres]));
        Assert.Contains("'Distant'", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Merge_ChecksContactBetweenAShearedShellAndItsVoid(IfcSchema schema, bool keepGap)
    {
        const double left = 1_000_000_000_000.0026;
        double cavity = 1_000_000_000_001.0027;
        Assert.Equal(Math.BitIncrement(left + 1), cavity);
        if (keepGap) cavity = Math.BitIncrement(cavity);
        var box = Box(new(left, 0, 0), new(left + 10, 10, 10));
        var sheared = IfcMesh.Create(0, box.Name, box.Vertices.Select(p => new IfcVector3(p.X + p.Y, p.Y, p.Z)).ToArray(), box.Indices);
        var body = Join(sheared, Box(new(cavity, 0.5, 2), new(cavity + 2, 1, 4), inward: true));
        var source = IfcModel.Create("Metres", schema);
        source.LengthUnit = IfcLengthUnit.Metre;
        source.Storeys[0].Elements.Add(new IfcElement { Id = 1, Name = "Sheared box", IfcType = "IfcBuildingElementProxy", Mesh = body });
        var target = IfcModel.Create("Millimetres", schema);
        Assert.Equal(keepGap ? 0.125 : 0, cavity * 1000 - (left + 1) * 1000);

        if (!keepGap)
        {
            Assert.Throws<InvalidDataException>(() => IfcPatch.Merge([target, source]));
            Assert.Same(body, Assert.Single(source.AllElements).Mesh);
            return;
        }

        var merged = IfcPatch.Merge([target, source]);
        var saved = Assert.IsType<IfcMesh>(Assert.Single(Reopen(merged).AllElements).Mesh);
        var parts = IfcMeshTopology.GetParts(saved.Vertices.Count, saved.Indices);
        Assert.Equal(2, parts.Count);
        Assert.All(parts, p => Assert.True(p.Closed));
        var outer = parts.Single(p => p.Indices.Any(i => saved.Vertices[i].Y == 0));
        var inner = Assert.Single(parts, p => !ReferenceEquals(p, outer));
        double originX = left * 1000;
        double face = outer.Indices.Min(i => (saved.Vertices[i].X - originX) - saved.Vertices[i].Y);
        double closest = inner.Indices.Min(i => (saved.Vertices[i].X - originX) - saved.Vertices[i].Y);
        Assert.Equal(0.125, closest - face);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Merge_ChecksContactBetweenAVoidAndItsSolidIsland(IfcSchema schema, bool keepGap)
    {
        const double cavityX = 1_000_000_000_000.0026;
        double islandX = Math.BitIncrement(cavityX);
        if (keepGap) islandX = Math.BitIncrement(islandX);
        var body = Join(Box(new(cavityX - 4, 0, 0), new(cavityX + 10, 10, 10)),
            Box(new(cavityX, 2, 2), new(cavityX + 6, 8, 8), inward: true),
            Box(new(islandX, 4, 4), new(islandX + 2, 6, 6)));
        var source = IfcModel.Create("Metres", schema);
        source.LengthUnit = IfcLengthUnit.Metre;
        var element = new IfcElement { Id = 1, Name = "Island", IfcType = "IfcBuildingElementProxy", Mesh = body };
        source.Storeys[0].Elements.Add(element);
        var target = IfcModel.Create("Millimetres", schema);
        Assert.Equal(keepGap ? 0.125 : 0, islandX * 1000 - cavityX * 1000);
        if (!keepGap)
        {
            Assert.Throws<InvalidDataException>(() => IfcPatch.Merge([target, source]));
            Assert.Same(body, element.Mesh);
            return;
        }

        var saved = Assert.IsType<IfcMesh>(Assert.Single(Reopen(IfcPatch.Merge([target, source])).AllElements).Mesh);
        var parts = IfcMeshTopology.GetParts(saved.Vertices.Count, saved.Indices);
        Assert.Equal(3, parts.Count);
        Assert.All(parts, p => Assert.True(p.Closed));
        var byMinY = parts.OrderBy(p => p.Indices.Min(i => saved.Vertices[i].Y)).ToArray();
        Assert.Equal(0.125, byMinY[2].Indices.Min(i => saved.Vertices[i].X) - byMinY[1].Indices.Min(i => saved.Vertices[i].X));
        Assert.Equal(8e9, SignedVolume(IfcMesh.Create(0, "Island", saved.Vertices, byMinY[2].Indices),
            new(islandX * 1000, 4000, 4000)), 5);
    }

    [Fact]
    public void ToStepString_FindsTheOwnersOfManyVoids()
    {
        const int count = 5_000;
        var cubes = Enumerable.Range(0, count).SelectMany(i => new[]
        {
            Box(new(i * 20, 0, 0), new(i * 20 + 10, 10, 10)),
            Box(new(i * 20 + 4, 4, 4), new(i * 20 + 6, 6, 6), inward: true),
        }).ToArray();
        var model = IfcModel.Create("Cavities", IfcSchema.Ifc2x3);
        model.Storeys[0].Elements.Add(new IfcElement { Id = 1, Name = "Cubes", IfcType = "IfcBuildingElementProxy", Mesh = Join(cubes) });
        Assert.Equal(count, StepReader.Read(new StringReader(model.ToStepString())).OfType("IFCFACETEDBREPWITHVOIDS").Count());
    }

    [Fact]
    public void Merge_ConvertsAFinelyTessellatedMeshWithManyCavities()
    {
        var size = new IfcVector3(0.2, 0.2, 0.2);
        var cavities =
            from x in Enumerable.Range(-5, 10)
            from y in Enumerable.Range(-5, 10)
            from z in Enumerable.Range(-3, 6)
            let at = new IfcVector3(x, y, z) * 0.9
            select Box(at, at + size, inward: true);
        var body = Join([Sphere(10, 128, 64), .. cavities]);
        var source = IfcModel.Create("Metres", IfcSchema.Ifc4);
        source.LengthUnit = IfcLengthUnit.Metre;
        source.Storeys[0].Elements.Add(new IfcElement { Id = 1, Name = "Sphere", IfcType = "IfcBuildingElementProxy", Mesh = body });

        var merged = IfcPatch.Merge([IfcModel.Create("Millimetres", IfcSchema.Ifc4), source]);
        var mesh = Assert.Single(merged.AllElements).Mesh!;
        Assert.Equal(body.TriangleCount, mesh.TriangleCount);
        Assert.Equal(1, SignedVolume(mesh) / (SignedVolume(body) * 1e9), 9);
    }

    // The volume computed for a flat shell is a rounding error whose sign conversion can change.
    [Fact]
    public void Patch_ConvertsAMeshWithAFlatClosedShell()
    {
        int nonzero = 0;
        for (int i = 0; i < 60; i++)
        {
            var u = new IfcVector3(Math.Cos(0.37 * i), Math.Sin(0.37 * i), 0.3).Normalized();
            var v = IfcVector3.Cross(u, IfcVector3.UnitZ).Normalized();
            var corner = new IfcVector3(20.1, 3.3, 7.7);
            var flat = IfcMesh.Create(0, "Flat", [corner, corner + u * 0.042, corner + u * 0.013 + v * 0.037, corner + u * 0.031 + v * 0.029],
                [0, 2, 1, 0, 1, 3, 1, 2, 3, 0, 3, 2]);
            if (SignedVolume(flat, corner) != 0) nonzero++;
            var body = Join(Box(IfcVector3.Zero, new(1, 1, 1)), flat);
            IfcModel Metres()
            {
                var model = IfcModel.Create("Metres", IfcSchema.Ifc4);
                model.LengthUnit = IfcLengthUnit.Metre;
                model.Storeys[0].Elements.Add(new IfcElement { Id = 1, Name = "Fitting", IfcType = "IfcBuildingElementProxy", Mesh = body });
                return model;
            }

            var merged = IfcPatch.Merge([IfcModel.Create("Millimetres", IfcSchema.Ifc4), Metres()]);
            Assert.Equal(1e9, SignedVolume(Assert.Single(Reopen(merged).AllElements).Mesh!), 0);
            var scaled = Metres();
            IfcPatch.ScaleModel(scaled, 0.3048);
            Assert.Equal(Math.Pow(0.3048, 3), SignedVolume(Assert.Single(Reopen(scaled).AllElements).Mesh!), 9);
        }
        Assert.NotEqual(0, nonzero);
    }

    [Fact]
    public void ScaleModel_ScalesAThinTessellatedShell()
    {
        var body = Join(Sphere(10, 400, 200), Sphere(9.99, 400, 200, inward: true));
        var model = IfcModel.Create("Shell", IfcSchema.Ifc4);
        var element = new IfcElement { Id = 1, Name = "Shell", IfcType = "IfcBuildingElementProxy", Mesh = body };
        model.Storeys[0].Elements.Add(element);

        IfcPatch.ScaleModel(model, 2);

        Assert.Equal(318_400, element.Mesh!.TriangleCount);
        Assert.Equal(8, SignedVolume(element.Mesh) / SignedVolume(body), 9);
    }

    // The boxes of the long faces of two nested bipyramids all overlap on their axis, so the faces cannot be pruned.
    [Theory]
    [InlineData(false, 1.1, false)]
    [InlineData(true, 1.1, false)]
    [InlineData(false, 2, true)]
    [InlineData(true, 2, true)]
    [InlineData(true, -2, true)]
    public void ScaleModel_ChecksTheVoidWorkLimitOnlyWhenCoordinatesCanRound(bool operand, double factor, bool exact)
    {
        var body = Join(Bipyramid(10, 3000), Bipyramid(5, 3000, inward: true));
        var model = IfcModel.Create("Bipyramid", IfcSchema.Ifc4);
        var element = new IfcElement { Id = 1, Name = "Bipyramid", IfcType = "IfcBuildingElementProxy" };
        model.Storeys[0].Elements.Add(element);
        var tree = new IfcBooleanResult { FirstMesh = body, SecondMesh = Box(new(20, 20, 20), new(21, 21, 21)) };
        if (operand) element.BooleanResult = tree;
        else element.Mesh = body;

        if (exact)
        {
            IfcPatch.ScaleModel(model, factor);
            var reopened = Assert.Single(Reopen(model).AllElements);
            var saved = Assert.IsType<IfcMesh>(reopened.Mesh);
            if (operand) Assert.NotNull(reopened.BooleanResult?.FirstMesh);
            Assert.Equal(12_000, saved.TriangleCount);
            Assert.Equal(8, SignedVolume(saved) / SignedVolume(body), 9);
            return;
        }

        var error = Assert.Throws<InvalidDataException>(() => IfcPatch.ScaleModel(model, factor));
        Assert.Contains("'Bipyramid'", error.Message, StringComparison.Ordinal);
        Assert.Contains("work limit", error.Message, StringComparison.Ordinal);
        Assert.Same(operand ? tree : null, element.BooleanResult);
        Assert.Same(operand ? null : body, element.Mesh);
    }

    [Fact]
    public void ScaleModel_ChecksContactWhenAPowerOfTwoRoundsSubnormalCoordinates()
    {
        double outerX = 3 * double.Epsilon, cavityX = 4 * double.Epsilon;
        Assert.True(outerX < cavityX);
        Assert.Equal(outerX * 0.5, cavityX * 0.5);
        var body = Join(Box(new(outerX, 0, 0), new(10, 10, 10)),
            Box(new(cavityX, 4, 4), new(6, 6, 6), inward: true));
        var model = IfcModel.Create("Subnormal clearance", IfcSchema.Ifc4);
        var element = new IfcElement { Id = 1, Name = "Cavity", IfcType = "IfcBuildingElementProxy", Mesh = body };
        model.Storeys[0].Elements.Add(element);

        Assert.Throws<InvalidDataException>(() => IfcPatch.ScaleModel(model, 0.5));
        Assert.Same(body, element.Mesh);
    }

    private static IfcMesh Sphere(double radius, int segments, int rings, bool inward = false)
    {
        var vertices = new List<IfcVector3> { new(0, 0, radius) };
        for (int ring = 1; ring < rings; ring++)
        {
            double polar = Math.PI * ring / rings;
            for (int i = 0; i < segments; i++)
            {
                double azimuth = Math.Tau * i / segments;
                vertices.Add(new IfcVector3(Math.Sin(polar) * Math.Cos(azimuth), Math.Sin(polar) * Math.Sin(azimuth), Math.Cos(polar)) * radius);
            }
        }
        vertices.Add(new(0, 0, -radius));

        var indices = new List<int>();
        for (int i = 0; i < segments; i++)
        {
            int next = (i + 1) % segments, last = 1 + ((rings - 2) * segments);
            indices.AddRange([0, 1 + i, 1 + next]);
            for (int upper = 1; upper < last; upper += segments)
                indices.AddRange([upper + i, upper + segments + i, upper + segments + next, upper + i, upper + segments + next, upper + next]);
            indices.AddRange([vertices.Count - 1, last + next, last + i]);
        }
        if (inward) indices.Reverse();
        return IfcMesh.Create(0, "Sphere", vertices, indices);
    }

    private static IfcMesh Bipyramid(double radius, int segments, bool inward = false)
    {
        var vertices = new List<IfcVector3> { new(0, 0, radius), new(0, 0, -radius) };
        var indices = new List<int>();
        for (int i = 0; i < segments; i++)
        {
            double azimuth = Math.Tau * i / segments;
            vertices.Add(new(radius * Math.Cos(azimuth), radius * Math.Sin(azimuth), 0));
            int rim = 2 + i, next = 2 + ((i + 1) % segments);
            indices.AddRange([0, rim, next, 1, next, rim]);
        }
        if (inward) indices.Reverse();
        return IfcMesh.Create(0, "Bipyramid", vertices, indices);
    }

    // A split edge is often closed by a triangle without area; a move cannot damage what is already flat.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OffsetCoordinates_KeepsABooleanWhoseOperandHasAFlatTriangle(bool circle)
    {
        var box = Box(new(0, 0, 0), new(4, 4, 4));
        // The triangle 0-2-1 is split at the middle of its edge 1-0, and the gap is closed without area.
        int[] indices = [0, 2, 8, 8, 2, 1, 0, 8, 1, .. box.Indices.Skip(3)];
        var split = IfcMesh.Create(0, "Split box", [.. box.Vertices, new IfcVector3(2, 0, 0)], indices);
        IfcProfileDef profile = circle ? new IfcCircleProfileDef(0.5) : new IfcRectangleProfileDef(1, 1);
        var model = IfcModel.Create("Split edge", IfcSchema.Ifc4);
        model.LengthUnit = IfcLengthUnit.Metre;
        var element = model.AddExtrudedRectangle("Cut box", 1, 1, 1, ifcType: "IfcBuildingElementProxy");
        element.Solid = null;
        element.BooleanResult = new IfcBooleanResult { FirstMesh = split, SecondSolid = new(profile, 6, new(2, 2, -1)) };
        var before = Reopen(model);
        Assert.Empty(before.BooleanImportWarnings);
        double volume = SignedVolume(Assert.IsType<IfcMesh>(Assert.Single(before.AllElements).Mesh));

        model.OffsetCoordinates(new(10, 0, 0));

        Assert.NotNull(element.BooleanResult?.FirstMesh);
        var reopened = Reopen(model);
        Assert.Empty(reopened.BooleanImportWarnings);
        var moved = Assert.Single(reopened.AllElements);
        Assert.NotNull(moved.BooleanResult?.SecondSolid);
        Assert.Equal(volume, SignedVolume(Assert.IsType<IfcMesh>(moved.Mesh), new(10, 0, 0)), 9);
    }

    // At 2^49 m coordinates are 0.125 m apart, which flattens the thinner plate and thickens the other to 0.25 m.
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 0.03125)]
    [InlineData(IfcSchema.Ifc4, 0.03125)]
    [InlineData(IfcSchema.Ifc4, 0.1875)]
    public void OffsetCoordinates_RejectsAnExtrusionThatRoundingDistorts(IfcSchema schema, double thickness)
    {
        var model = IfcModel.Create("Plate", schema);
        model.LengthUnit = IfcLengthUnit.Metre;
        var control = model.AddExtrudedRectangle("Stock", 4, 2, 2, ifcType: "IfcBuildingElementProxy");
        var stock = control.Solid;
        var plate = model.AddExtrudedRectangle("Plate", 2, 2, thickness, ifcType: "IfcBuildingElementProxy");
        var extrusion = plate.Solid;

        var error = Assert.Throws<InvalidDataException>(() => model.OffsetCoordinates(new(0, 0, Math.ScaleB(1, 49))));

        Assert.Contains("'Plate'", error.Message, StringComparison.Ordinal);
        Assert.Same(stock, control.Solid);
        Assert.Same(extrusion, plate.Solid);
        Assert.Null(plate.Mesh);
        model.OffsetCoordinates(new(0, 0, 10));
        var moved = Reopen(model).AllElements.Single(e => e.Name == "Plate");
        Assert.NotNull(moved.Solid);
        Assert.Equal(4 * thickness, SignedVolume(Assert.IsType<IfcMesh>(moved.Mesh), new(0, 0, 10)), 9);
    }

    // Rounding at site coordinates changes the short chords of a small circle by more than a millionth, and an edge
    // between two almost equal profile points by far more: neither is a collapse.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OffsetCoordinates_MovesASweepWithShortEdgesToSiteCoordinates(bool nearDuplicatePoint)
    {
        var model = IfcModel.Create("Site", IfcSchema.Ifc4);
        var rod = model.AddExtrudedCircle("Rod", 2, 1000);
        if (nearDuplicatePoint)
        {
            rod.Solid!.Profile = new IfcArbitraryClosedProfileDef([
                new(0, 0, 0), new(1000, 0, 0), new(1000, 999.9999, 0), new(1000, 1000, 0), new(0, 1000, 0),
            ]);
        }
        double volume = SignedVolume(rod.Solid!.ToMesh(64));
        var offset = new IfcVector3(500_000_123, 6_400_000_456, 57_789);

        model.OffsetCoordinates(offset);

        var moved = Assert.Single(Reopen(model).AllElements);
        var mesh = moved.GetEffectiveMesh()!;
        AssertNondegenerate(mesh);
        Assert.Equal(1, SignedVolume(mesh, offset) / volume, 2);
    }

    private static IfcMesh Box(IfcVector3 min, IfcVector3 max, bool inward = false)
    {
        IfcVector3[] vertices =
        [
            new(min.X, min.Y, min.Z), new(max.X, min.Y, min.Z), new(max.X, max.Y, min.Z), new(min.X, max.Y, min.Z),
            new(min.X, min.Y, max.Z), new(max.X, min.Y, max.Z), new(max.X, max.Y, max.Z), new(min.X, max.Y, max.Z),
        ];
        int[] indices = [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7];
        if (inward) Array.Reverse(indices);
        return IfcMesh.Create(0, "Box", vertices, indices);
    }

    private static IfcMesh Join(params IfcMesh[] meshes)
    {
        var vertices = new List<IfcVector3>();
        var indices = new List<int>();
        foreach (var mesh in meshes)
        {
            indices.AddRange(mesh.Indices.Select(i => i + vertices.Count));
            vertices.AddRange(mesh.Vertices);
        }
        return IfcMesh.Create(0, "Joined", vertices, indices);
    }
    [Fact]
    public void Merge_RefusesACurvedCutWhoseSweepPlacementWasBakedIntoTheDisplayMesh()
    {
        var body = new StepBody();
        int hostProfile = body.Add("IFCCIRCLEPROFILEDEF(.AREA.,$,$,10.)");
        int boxProfile = body.Add("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,0.002,0.002)");
        int direction = body.Direction(0, 0, 1);
        int host = body.Add($"IFCEXTRUDEDAREASOLID(#{hostProfile},#6,#{direction},2.)");
        double angle = Math.PI / 64;
        int shift = body.Axis(new(9.995 * Math.Cos(angle), 9.995 * Math.Sin(angle), -1), IfcVector3.UnitZ);
        int cutter = body.Add($"IFCEXTRUDEDAREASOLID(#{boxProfile},#{shift},#{direction},4.)");
        int boolean = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{host},#{cutter})");
        int placement = body.Add($"IFCAXIS2PLACEMENT3D(#5,#{direction},#{body.Direction(0, 1, 0)})");
        var model = GeometryItemFile.OpenPlaced("IFC4", body, "CSG", placement, boolean);
        var tree = Assert.IsType<IfcBooleanResult>(Assert.Single(model.AllElements).BooleanResult);
        Assert.Null(tree.FirstSolid);
        Assert.NotNull(tree.FirstMesh);
        Assert.Single(StepReader.Read(new StringReader(model.ToStepString())).OfType("IFCBOOLEANRESULT"));
        Assert.Throws<InvalidDataException>(() => IfcPatch.Merge([IfcModel.Create("Millimetres", IfcSchema.Ifc4), model]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Merge_RefusesACurvedCutWhenOnlyTheMultiItemOrMappedPreviewRemains(bool mapped)
    {
        var body = new StepBody();
        int direction = body.Direction(0, 0, 1);
        int host = Extrude("IFCCIRCLEPROFILEDEF(.AREA.,$,$,10.)", 0, 0, 0, 2);
        double angle = Math.PI / 64;
        int cutter = Extrude("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,0.002,0.002)",
            9.995 * Math.Cos(angle), 9.995 * Math.Sin(angle), -1, 4);
        int cut = body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{host},#{cutter})");
        int other = Extrude("IFCRECTANGLEPROFILEDEF(.AREA.,$,$,1.,1.)", 20, 0, 0, 1);
        IfcModel metres;
        if (mapped)
        {
            int representation = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','CSG',(#{cut}))");
            int map = body.Add($"IFCREPRESENTATIONMAP(#6,#{representation})");
            int target = body.Add("IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#5,$,$)");
            int item = body.Add($"IFCMAPPEDITEM(#{map},#{target})");
            body.Add("IFCBUILDINGELEMENTPROXY('2YvctVUKr0kugbFTf53O9L',$,'Second',$,$,#8,#10,$,$)");
            metres = GeometryItemFile.Open("IFC4", body, "MappedRepresentation", item);
        }
        else metres = GeometryItemFile.Open("IFC4", body, "SolidModel", cut, other);
        Assert.All(metres.AllElements, element => Assert.Null(element.BooleanResult));
        Assert.Empty(metres.BooleanImportWarnings); // The small cutter was missed, not reported as an evaluation error.
        Assert.Throws<InvalidDataException>(() => IfcPatch.Merge([IfcModel.Create("Millimetres", IfcSchema.Ifc4), metres]));

        int Extrude(string profile, double x, double y, double z, int depth)
        {
            int section = body.Add(profile), placement = body.Axis(new(x, y, z), IfcVector3.UnitZ);
            return body.Add($"IFCEXTRUDEDAREASOLID(#{section},#{placement},#{direction},{depth}.)");
        }
    }

    [Theory]
    [InlineData("IFC2X3", IfcSchema.Ifc2x3, false)]
    [InlineData("IFC4", IfcSchema.Ifc4, false)]
    [InlineData("IFC2X3", IfcSchema.Ifc2x3, true)]
    [InlineData("IFC4", IfcSchema.Ifc4, true)]
    public void Merge_ConvertsAMultiItemBooleanBodyOnlyWhenFullyEvaluated(string schemaName, IfcSchema schema, bool unevaluated)
    {
        var body = new StepBody();
        int Cut(int x, bool narrow)
        {
            int host = Extrude(x, 0, narrow ? "10000." : "8.", "4.", 4);
            int cutter = Extrude(x, -1, narrow ? "0.0005" : "1.", "6.", 6);
            return body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{host},#{cutter})");
        }
        int Extrude(int x, int z, string width, string height, int depth)
        {
            int profile = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,$,{width},{height})");
            int placement = body.Axis(new(x, 0, z), IfcVector3.UnitZ);
            int direction = body.Direction(0, 0, 1);
            return body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{placement},#{direction},{depth}.)");
        }

        int left = Cut(0, false);
        int right = Cut(6000, unevaluated);
        var metres = GeometryItemFile.Open(schemaName, body, "CSG", left, right);
        Assert.Null(Assert.Single(metres.AllElements).BooleanResult);
        var millimetres = IfcModel.Create("Millimetres", schema);
        if (unevaluated)
        {
            Assert.Contains("not evaluated", Assert.Single(metres.BooleanImportWarnings));
            Assert.Throws<InvalidDataException>(() => IfcPatch.Merge([millimetres, metres]));
            return;
        }

        Assert.Empty(metres.BooleanImportWarnings);
        Assert.Empty(metres.SkippedRepresentationItems);
        Assert.Equal(224, SignedVolume(Assert.IsType<IfcMesh>(Assert.Single(metres.AllElements).Mesh)), 6);
        var merged = Reopen(IfcPatch.Merge([millimetres, metres]));
        Assert.Equal(IfcLengthUnit.Millimetre, merged.LengthUnit);
        var mesh = Assert.IsType<IfcMesh>(Assert.Single(merged.AllElements).Mesh);
        Assert.Equal(224, SignedVolume(mesh) / 1e9, 6);
        var parts = IfcMeshTopology.GetParts(mesh.Vertices.Count, mesh.Indices);
        Assert.Equal(4, parts.Count);
        Assert.All(parts, p => Assert.True(p.Closed));
        Assert.Equal(new[] { -500d, 500d, 5999500d, 6000500d }, mesh.Vertices.Select(v => v.X)
            .Where(x => x is -500 or 500 or 5999500 or 6000500).Distinct().Order().ToArray());
    }

    [Theory]
    [InlineData("IFC2X3", IfcSchema.Ifc2x3, false)]
    [InlineData("IFC4", IfcSchema.Ifc4, false)]
    [InlineData("IFC2X3", IfcSchema.Ifc2x3, true)]
    [InlineData("IFC4", IfcSchema.Ifc4, true)]
    public void Merge_RefusesAnUnretainedBooleanWithAnUnreadablePlanarCutter(string schemaName, IfcSchema schema, bool mapped)
    {
        var millimetres = IfcModel.Create("Millimetres", schema);
        var incomplete = OpenSource(unsupported: true);
        Assert.Null(Assert.Single(incomplete.AllElements).BooleanResult);
        Assert.Contains("IFCCSGSOLID", Assert.Single(incomplete.BooleanImportWarnings), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(mapped ? 64 : 112, SignedVolume(GeometryItemFile.Mesh(incomplete)!), 6);
        var error = Assert.Throws<InvalidDataException>(() => IfcPatch.Merge([millimetres, incomplete]));
        Assert.Contains("cannot be converted without losing operands", error.Message);

        var complete = OpenSource(unsupported: false);
        Assert.Null(Assert.Single(complete.AllElements).BooleanResult);
        Assert.Empty(complete.BooleanImportWarnings);
        var saved = Reopen(IfcPatch.Merge([millimetres, complete]));
        Assert.Equal(IfcLengthUnit.Millimetre, saved.LengthUnit);
        Assert.Equal(mapped ? 48 : 96, SignedVolume(GeometryItemFile.Mesh(saved)!) / 1e9, 6);

        // A complete Body-FallBack stands in for the body that lost a cutter; an incomplete one does not.
        var replaced = OpenSource(unsupported: true, fallback: "");
        Assert.Equal(mapped ? 48 : 96, SignedVolume(GeometryItemFile.Mesh(replaced)!), 6);
        Assert.Contains("IFCCSGSOLID", Assert.Single(replaced.BooleanImportWarnings), StringComparison.OrdinalIgnoreCase);
        var converted = Reopen(IfcPatch.Merge([millimetres, replaced]));
        Assert.Equal(mapped ? 48 : 96, SignedVolume(GeometryItemFile.Mesh(converted)!) / 1e9, 6);
        var partial = OpenSource(unsupported: true, fallback: ",#9998");
        Assert.Equal(mapped ? 64 : 112, SignedVolume(GeometryItemFile.Mesh(partial)!), 6);
        Assert.Throws<InvalidDataException>(() => IfcPatch.Merge([millimetres, partial]));

        IfcModel OpenSource(bool unsupported, string? fallback = null)
        {
            var body = new StepBody();
            int profileAxis = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(0, 0)},$)");
            int direction = body.Direction(0, 0, 1);
            int Extrude(int x, int z, int width, int length, int depth)
            {
                int profile = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{profileAxis},{width}.,{length}.)");
                int placement = body.Axis(new(x, 0, z), IfcVector3.UnitZ);
                return body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{placement},#{direction},{depth}.)");
            }

            int Difference(int x, bool useCsgSolid)
            {
                int host = Extrude(x, 0, 4, 4, 4);
                int cutter;
                if (useCsgSolid)
                {
                    int corner = body.Axis(new(x - 0.5, -3, -1), IfcVector3.UnitZ);
                    int block = body.Add($"IFCBLOCK(#{corner},1.,6.,6.)");
                    cutter = body.Add($"IFCCSGSOLID(#{block})");
                }
                else cutter = Extrude(x, -1, 1, 6, 6);
                return body.Add($"IFCBOOLEANRESULT(.DIFFERENCE.,#{host},#{cutter})");
            }

            // The two side prisms that the slot leaves of each box.
            int? Fallback(params double[] boxes)
            {
                if (fallback is null) return null;
                var sides = boxes.SelectMany(x => new[] { x - 1.25, x + 1.25 }).Select(x =>
                {
                    int profile = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{profileAxis},1.5,4.)");
                    int placement = body.Axis(new(x, 0, 0), IfcVector3.UnitZ);
                    return body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#{placement},#{direction},4.)");
                }).Select(id => "#" + id).ToArray();
                return body.Add($"IFCSHAPEREPRESENTATION(#7,'Body-FallBack','SweptSolid',({string.Join(",", sides)}{fallback}))");
            }

            int cut = Difference(0, unsupported);
            if (!mapped)
            {
                int[] items = [cut, Difference(10, false)];
                return GeometryItemFile.OpenWithFallback(schemaName, body, "CSG", Fallback(0, 10), items);
            }

            int representation = body.Add($"IFCSHAPEREPRESENTATION(#7,'Body','CSG',(#{cut}))");
            int map = body.Add($"IFCREPRESENTATIONMAP(#6,#{representation})");
            int target = body.Add("IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#5,$,$)");
            int item = body.Add($"IFCMAPPEDITEM(#{map},#{target})");
            return GeometryItemFile.OpenWithFallback(schemaName, body, "MappedRepresentation", Fallback(0), item);
        }
    }

    private static IfcModel CreateBooleanBox(IfcSchema schema, bool throughSlot)
    {
        var model = IfcModel.Create("Metres", schema);
        model.LengthUnit = IfcLengthUnit.Metre;
        model.Storeys[0].Elements.Add(new IfcElement
        {
            Id = 1,
            Name = "Cut box",
            IfcType = "IfcBuildingElementProxy",
            BooleanResult = new IfcBooleanResult
            {
                FirstSolid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(8, 4), 4),
                SecondSolid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(1, throughSlot ? 6 : 2), throughSlot ? 6 : 2)
                {
                    Position = new IfcVector3(0, 0, throughSlot ? -1 : 1),
                },
            },
        });
        return model;
    }

    // A converted curved body is triangulated finely enough to keep its volume within 0.2 %
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Merge_KeepsTheVolumeOfAConvertedCylinder(IfcSchema schema, bool editDepth)
    {
        var first = IfcModel.Create("Millimetres", schema);
        var second = IfcModel.Create("Metres", schema);
        second.LengthUnit = IfcLengthUnit.Metre;
        second.AddExtrudedCircle("Cylinder", 0.5, 2);
        second = Reopen(second);
        var cylinder = Assert.Single(second.AllElements);
        Assert.NotNull(cylinder.Mesh);
        Assert.NotNull(cylinder.Solid);
        if (editDepth) cylinder.Solid.Depth = 3;

        var merged = IfcPatch.Merge([first, second]);
        var mesh = Assert.Single(merged.AllElements, e => e.Name == "Cylinder").GetEffectiveMesh()!;
        double depth = cylinder.Solid.Depth * 1000;
        Assert.Equal(depth, mesh.BoundingBox.Max.Z - mesh.BoundingBox.Min.Z, 6);
        double exact = Math.PI * 500 * 500 * depth;
        Assert.InRange(Math.Abs(SignedVolume(mesh)) / exact, 0.998, 1.0);

        var reopened = Assert.Single(Reopen(merged).AllElements);
        Assert.Equal(depth, reopened.Solid!.Depth);
        Assert.Equal(depth, reopened.Mesh!.BoundingBox.Max.Z - reopened.Mesh.BoundingBox.Min.Z, 6);
        Assert.InRange(Math.Abs(SignedVolume(reopened.GetEffectiveMesh()!)) / exact, 0.998, 1.0);
    }

    // Extrusions and revolutions are converted as parametric bodies and stay so when the merged model is saved
    [Fact]
    public void Merge_KeepsTheParametricBodiesOfAConvertedModel()
    {
        var first = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        var second = IfcModel.Create("Metres", IfcSchema.Ifc4);
        second.LengthUnit = IfcLengthUnit.Metre;
        second.AddExtrudedCircle("Cylinder", 0.5, 2, position: new IfcVector3(4, 5, 6));
        second.AddRevolvedSolid("Ring", new IfcRectangleProfileDef(0.2, 0.4, new IfcVector3(1, 0, 0)), Math.PI,
            axis: new IfcAxis1Placement(new IfcVector3(0, 0, 0), new IfcVector3(0, 1, 0)));
        var beam = second.AddExtrudedRectangle("Beam", 1, 1, 1);
        beam.Solid = new IfcExtrudedAreaSolid(new IfcIShapeProfileDef(0.2, 0.4, 0.01, 0.015, 0.012), 6, direction: IfcVector3.UnitX);

        // As built, and as opened from a file, where elements carry their mesh beside their parametric body
        var opened = IfcModel.Open(new StringReader(second.ToStepString()));
        Assert.All(opened.AllElements, e => Assert.NotNull(e.Mesh));
        foreach (var source in new[] { second, opened })
            AssertMergedParametric(IfcPatch.Merge([first, source]));
    }

    private static void AssertMergedParametric(IfcModel merged)
    {
        var cylinder = Assert.Single(merged.AllElements, e => e.Name == "Cylinder");
        var circle = Assert.IsType<IfcCircleProfileDef>(cylinder.Solid!.Profile);
        Assert.Equal((500, 2000), (circle.Radius, cylinder.Solid.Depth), new ToleranceComparer(1e-9));
        Assert.Equal(new IfcVector3(4000, 5000, 6000), cylinder.Solid.Position);
        // Both new and reopened cylinders retain the 64-segment volume in the merged mesh.
        double exactVolume = Math.PI * 500 * 500 * 2000;
        double volume = GeometryItemFile.SignedVolume(cylinder.GetEffectiveMesh()!);
        Assert.InRange(volume / exactVolume, 0.998, 1.0);
        var ring = Assert.Single(merged.AllElements, e => e.Name == "Ring").RevolvedSolid!;
        Assert.Equal(Math.PI, ring.Angle);
        Assert.Equal(new IfcVector3(1000, 0, 0), ((IfcRectangleProfileDef)ring.Profile).Position);
        var section = Assert.IsType<IfcIShapeProfileDef>(Assert.Single(merged.AllElements, e => e.Name == "Beam").Solid!.Profile);
        Assert.Equal((200, 400, 12), (section.OverallWidth, section.OverallDepth, section.FilletRadius!.Value), new ToleranceComparer(1e-9));

        var reopened = IfcModel.Open(new StringReader(merged.ToStepString()));
        Assert.Equal(IfcLengthUnit.Millimetre, reopened.LengthUnit);
        foreach (var name in new[] { "Cylinder", "Ring", "Beam" })
        {
            var copy = Assert.Single(merged.AllElements, e => e.Name == name);
            var body = copy.Solid?.ToMesh() ?? copy.RevolvedSolid!.ToMesh();
            AssertSameBounds(copy.Solid?.ToMesh(64) ?? copy.RevolvedSolid!.ToMesh(64, 64), copy.GetEffectiveMesh()!, name);
            var element = Assert.Single(reopened.AllElements, e => e.Name == name);
            Assert.True(element.Solid is not null || element.RevolvedSolid is not null, name);
            AssertSameBounds(body, element.Solid?.ToMesh() ?? element.RevolvedSolid!.ToMesh(), name);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_RoundTripsAThinExtrusion(IfcSchema schema)
    {
        var first = IfcModel.Create("Metres", schema);
        first.LengthUnit = IfcLengthUnit.Metre;
        var second = IfcModel.Create("Millimetres", schema);
        second.AddExtrudedRectangle("Thin stock", 0.0004, 20, 10, ifcType: "IfcBuildingElementProxy");

        var reopened = IfcModel.Open(new StringReader(IfcPatch.Merge([first, second]).ToStepString()));
        Assert.Equal(IfcLengthUnit.Metre, reopened.LengthUnit);
        var element = Assert.Single(reopened.AllElements);
        var profile = Assert.IsType<IfcRectangleProfileDef>(element.Solid!.Profile);
        Assert.InRange(profile.XDim, 3.999999999e-7, 4.000000001e-7);
        Assert.InRange(GeometryItemFile.SignedVolume(element.Mesh!) / 8e-11, 0.999999, 1.000001);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Merge_RoundTripsASmallRevolutionAngle(IfcSchema schema)
    {
        var first = IfcModel.Create("Metres", schema);
        first.LengthUnit = IfcLengthUnit.Metre;
        first.AngleUnit = IfcPlaneAngleUnit.Radian;
        var second = IfcModel.Create("Millimetres", schema);
        const double angle = 1.4e-6;
        second.AddRevolvedSolid("Short sweep", new IfcRectangleProfileDef(200, 400, new IfcVector3(1000, 0, 0)), angle,
            axis: new IfcAxis1Placement(IfcVector3.Zero, IfcVector3.UnitY), ifcType: "IfcBuildingElementProxy");

        var reopened = IfcModel.Open(new StringReader(IfcPatch.Merge([first, second]).ToStepString()));
        Assert.Equal(IfcPlaneAngleUnit.Radian, reopened.AngleUnit);
        var element = Assert.Single(reopened.AllElements);
        Assert.Equal(angle, element.RevolvedSolid!.Angle);
        // Volume = area times the length of the centroid's circular arc of radius 1 m.
        Assert.InRange(GeometryItemFile.SignedVolume(element.Mesh!) / (0.2 * 0.4 * angle), 0.999999, 1.000001);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Merge_WritesTheClosingSegmentOfAnArbitraryProfile(IfcSchema schema, bool explicitlyClosed)
    {
        var first = IfcModel.Create("Metres", schema);
        first.LengthUnit = IfcLengthUnit.Metre;
        var second = IfcModel.Create("Millimetres", schema);
        var element = second.AddExtrudedRectangle("Polygon", 1, 1, 1, ifcType: "IfcBuildingElementProxy");
        var profile = new IfcArbitraryClosedProfileDef([new(0, 0, 0), new(500, 0, 0), new(500, 250, 0), new(0, 250, 0)]);
        if (explicitlyClosed) profile.CurvePoints.Add(profile.CurvePoints[0]);
        element.Solid = new IfcExtrudedAreaSolid(profile, 800);

        string saved = IfcPatch.Merge([first, second]).ToStepString();
        var step = StepReader.Read(new StringReader(saved));
        var profileEntity = Assert.Single(step.OfType("IFCARBITRARYCLOSEDPROFILEDEF"));
        var outer = step.Find(profileEntity.GetRef(2));
        Assert.Equal("IFCPOLYLINE", outer!.Type);
        var points = outer.GetRefList(0);
        Assert.Equal(5, points.Count);
        Assert.Equal(4, points.Distinct().Count());
        Assert.Equal(points[0], points[^1]);

        var reopened = Assert.Single(IfcModel.Open(new StringReader(saved)).AllElements);
        Assert.Equal(0.1, GeometryItemFile.SignedVolume(reopened.Mesh!), 12);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 0)]
    [InlineData(IfcSchema.Ifc2x3, 1)]
    [InlineData(IfcSchema.Ifc4, 0)]
    [InlineData(IfcSchema.Ifc4, 1)]
    public void Merge_PreservesRevolutionTopologyAtTheAxis(IfcSchema schema, double offsetX)
    {
        var first = IfcModel.Create("Metres", schema);
        first.LengthUnit = IfcLengthUnit.Metre;
        var second = IfcModel.Create("Millimetres", schema);
        var points = new IfcVector3[] { new(3, 9, 0), new(6, 18, 0), new(8, 18, 0), new(5, 9, 0) };
        second.AddRevolvedSolid("Half turn", new IfcArbitraryClosedProfileDef(points.Select(p => p + IfcVector3.UnitX * offsetX)), Math.PI,
            axis: new IfcAxis1Placement(IfcVector3.Zero, new IfcVector3(3, 9, 0)), ifcType: "IfcBuildingElementProxy");

        var opened = IfcModel.Open(new StringReader(second.ToStepString()));
        foreach (var source in new[] { second, opened })
        {
            var original = Assert.Single(source.AllElements).GetEffectiveMesh()!;
            AssertNondegenerate(original);
            var merged = IfcPatch.Merge([first, source]);
            var converted = Assert.Single(merged.AllElements);
            if (offsetX != 0) Assert.NotNull(converted.RevolvedSolid);
            if (converted.RevolvedSolid is { } sweep) AssertNondegenerate(sweep.ToMesh());

            var reopened = Assert.Single(IfcModel.Open(new StringReader(merged.ToStepString())).AllElements);
            if (offsetX != 0) Assert.NotNull(reopened.RevolvedSolid);
            AssertNondegenerate(reopened.Mesh!);
            double expected = GeometryItemFile.SignedVolume(original) * 1e-9;
            Assert.InRange(GeometryItemFile.SignedVolume(reopened.Mesh!) / expected, 0.996, 1.004);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 0)]
    [InlineData(IfcSchema.Ifc2x3, 1)]
    [InlineData(IfcSchema.Ifc4, 0)]
    [InlineData(IfcSchema.Ifc4, 1)]
    public void Merge_PreservesAngleSectionContactAfterReopening(IfcSchema schema, double clearance)
    {
        var first = IfcModel.Create("Metres", schema);
        first.LengthUnit = IfcLengthUnit.Metre;
        var second = IfcModel.Create("Millimetres", schema);
        var axis = new IfcAxis1Placement(new IfcVector3(3, 0, 0), IfcVector3.UnitY);
        second.AddRevolvedSolid("Angle", new IfcLShapeProfileDef(200, 100, 10, position: new IfcVector3(3 + clearance, 0, 0)),
            Math.PI, axis: axis, ifcType: "IfcBuildingElementProxy");

        var merged = IfcPatch.Merge([first, second]);
        var converted = Assert.Single(merged.AllElements).GetEffectiveMesh()!;
        AssertNondegenerate(converted);
        var reopened = Assert.Single(Reopen(merged).AllElements);
        var saved = reopened.GetEffectiveMesh()!;
        AssertNondegenerate(saved);
        Assert.InRange(SignedVolume(saved) / SignedVolume(converted), 0.996, 1.004);
        Assert.Equal(clearance > 0, reopened.RevolvedSolid is not null);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Merge_PreservesOffAxisRadiusWithCancellingOffsets(IfcSchema schema, bool distant)
    {
        var first = IfcModel.Create("Metres", schema);
        first.LengthUnit = IfcLengthUnit.Metre;
        var second = IfcModel.Create("Millimetres", schema);
        double shift = distant ? (1L << 53) - 20 : 0;
        var axis = new IfcAxis1Placement(new IfcVector3(-1, 0, 0), IfcVector3.UnitY);
        second.AddRevolvedSolid("Ring", new IfcRectangleProfileDef(4, 4, new IfcVector3(6 - shift, 0, 0)),
            Math.Tau, position: new IfcVector3(shift, 0, 0), axis: axis, ifcType: "IfcBuildingElementProxy");

        var merged = IfcPatch.Merge([first, second]);
        var converted = Assert.Single(merged.AllElements).GetEffectiveMesh()!;
        Assert.Equal(0.018, converted.BoundingBox.Max.X - converted.BoundingBox.Min.X, 12);
        var reopened = Assert.Single(Reopen(merged).AllElements);
        var saved = reopened.GetEffectiveMesh()!;
        Assert.Equal(0.018, saved.BoundingBox.Max.X - saved.BoundingBox.Min.X, 12);
        AssertNondegenerate(saved);
        Assert.Equal(!distant, reopened.RevolvedSolid is not null);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 0, false)]
    [InlineData(IfcSchema.Ifc2x3, 15, true)]
    [InlineData(IfcSchema.Ifc4, 0, true)]
    public void Merge_UsesMeshWhenTheTargetCannotWriteTheSection(IfcSchema schema, double topRadius, bool parametric)
    {
        var first = IfcModel.Create("Metres", schema);
        first.LengthUnit = IfcLengthUnit.Metre;
        var second = IfcModel.Create("Millimetres", IfcSchema.Ifc2x3);
        var element = second.AddExtrudedRectangle("Section", 1, 1, 1, ifcType: "IfcBuildingElementProxy");
        var profile = AsymmetricSection();
        profile.BottomFlangeFilletRadius = 15;
        profile.TopFlangeFilletRadius = topRadius;
        element.Solid = new IfcExtrudedAreaSolid(profile, 1000);

        var merged = IfcPatch.Merge([first, second]);
        var reopened = Assert.Single(Reopen(merged).AllElements);
        Assert.Equal(parametric, reopened.Solid is not null);
        var expected = Assert.Single(merged.AllElements).GetEffectiveMesh()!;
        var saved = reopened.GetEffectiveMesh()!;
        AssertSameBounds(expected, saved, "Section");
        Assert.InRange(SignedVolume(saved) / SignedVolume(expected), 0.999, 1.001);
    }

    [Fact]
    public void Merge_UsesMeshForAnIfc2x3ChannelWithExplicitZeroBendRadius()
    {
        var first = IfcModel.Create("Metres", IfcSchema.Ifc2x3);
        first.LengthUnit = IfcLengthUnit.Metre;
        var second = IfcModel.Create("Millimetres", IfcSchema.Ifc2x3);
        var channel = new IfcCShapeProfileDef(200, 80, 3, 20) { InternalFilletRadius = 0 };
        var element = second.AddExtrudedRectangle("Channel", 1, 1, 1, ifcType: "IfcBuildingElementProxy");
        element.Solid = new IfcExtrudedAreaSolid(channel, 1000);

        var merged = IfcPatch.Merge([first, second]);
        var saved = Assert.Single(Reopen(merged).AllElements);
        Assert.Null(saved.Solid);
        var expected = Assert.Single(merged.AllElements).GetEffectiveMesh()!;
        Assert.InRange(SignedVolume(saved.Mesh!) / SignedVolume(expected), 0.999999, 1.000001);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Merge_PreservesExtrusionPositionAfterCancellingOffsets(IfcSchema schema, bool distant)
    {
        var first = IfcModel.Create("Metres", schema);
        first.LengthUnit = IfcLengthUnit.Metre;
        var second = IfcModel.Create("Millimetres", schema);
        var element = second.AddExtrudedRectangle("Section", 1, 1, 1, ifcType: "IfcBuildingElementProxy");
        var profile = AsymmetricSection();
        double shift = distant ? (1L << 53) - 19 : 0;
        profile.Position = new IfcVector3(shift, 0, 0);
        element.Solid = new IfcExtrudedAreaSolid(profile, 1000, new IfcVector3(1 - shift, 0, 0));

        var merged = IfcPatch.Merge([first, second]);
        var reopened = Assert.Single(Reopen(merged).AllElements);
        var mesh = reopened.GetEffectiveMesh()!;
        Assert.Equal(-0.099, mesh.BoundingBox.Min.X, 12);
        Assert.Equal(0.101, mesh.BoundingBox.Max.X, 12);
        Assert.Equal(!distant, reopened.Solid is not null);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Merge_PreservesTheRotatedRevolutionRings(IfcSchema schema, bool distant)
    {
        var first = IfcModel.Create("Metres", schema);
        first.LengthUnit = IfcLengthUnit.Metre;
        var second = IfcModel.Create("Millimetres", schema);
        double size = distant ? 1000 : 1; // Far from the origin the coordinates are whole millimetres.
        var origin = new IfcVector3(0, 0, distant ? (1L << 53) - 80_000 : 0);
        second.AddRevolvedSolid("Quarter turn", new IfcRectangleProfileDef(2 * size, 20 * size, new IfcVector3(2 * size, 0, 0)), Math.PI / 2,
            origin, new IfcAxis1Placement(origin, IfcVector3.UnitY), ifcType: "IfcBuildingElementProxy");

        var merged = IfcPatch.Merge([first, second]);
        var expected = Assert.Single(merged.AllElements).GetEffectiveMesh()!;
        var reopened = Assert.Single(Reopen(merged).AllElements);
        var saved = reopened.GetEffectiveMesh()!;
        Assert.Equal(expected.BoundingBox.Max.Z - expected.BoundingBox.Min.Z,
            saved.BoundingBox.Max.Z - saved.BoundingBox.Min.Z, 12);
        var datum = expected.BoundingBox.Min;
        Assert.InRange(SignedVolume(saved, datum) / SignedVolume(expected, datum), 0.999, 1.001);
        Assert.Equal(!distant, reopened.RevolvedSolid is not null);
    }

    private static IfcAsymmetricIShapeProfileDef AsymmetricSection() => new()
    {
        BottomFlangeWidth = 200, TopFlangeWidth = 160, OverallDepth = 300, WebThickness = 10,
        BottomFlangeThickness = 15, TopFlangeThickness = 15,
    };

    private static void AssertNondegenerate(IfcMesh mesh)
    {
        Assert.NotEmpty(mesh.Indices);
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]];
            var b = mesh.Vertices[mesh.Indices[i + 1]];
            var c = mesh.Vertices[mesh.Indices[i + 2]];
            Assert.NotEqual(IfcVector3.Zero, IfcVector3.Cross(b - a, c - a));
        }
    }

    [Fact]
    public void Merge_ShowsTheMeshOfAConvertedBoolean()
    {
        var first = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        var second = IfcModel.Create("Metres", IfcSchema.Ifc4);
        second.LengthUnit = IfcLengthUnit.Metre;
        var cut = second.AddExtrudedCircle("Cut cylinder", 0.5, 2);
        cut.BooleanResult = new IfcBooleanResult
        {
            Operator = IfcBooleanOperator.Difference,
            FirstSolid = cut.Solid,
            SecondHalfSpace = new IfcHalfSpaceSolid(new IfcPlane(new IfcVector3(0, 0, 1), IfcVector3.UnitZ)),
        };
        cut.Solid = null;

        var merged = IfcPatch.Merge([first, second]);
        var copy = Assert.Single(merged.AllElements, e => e.Name == "Cut cylinder");
        AssertOperands(cut.BooleanResult, copy.BooleanResult, 1000);
        Assert.Null(copy.Solid);
        AssertSamePoints(IfcTransform.Scale(1000).ApplyTo(cut.BooleanResult.ToMesh()), copy.Mesh);
        // The cut leaves half of the 2 m cylinder
        Assert.Equal(1000, copy.Mesh!.Vertices.Max(v => v.Z) - copy.Mesh.Vertices.Min(v => v.Z), 9);
    }

    private static void AssertSameBounds(IfcMesh expected, IfcMesh actual, string what)
    {
        static (double, double, double, double, double, double) Bounds(IfcMesh m) => (
            m.Vertices.Min(v => v.X), m.Vertices.Min(v => v.Y), m.Vertices.Min(v => v.Z),
            m.Vertices.Max(v => v.X), m.Vertices.Max(v => v.Y), m.Vertices.Max(v => v.Z));
        var (e, a) = (Bounds(expected), Bounds(actual));
        Assert.True(Math.Abs(e.Item1 - a.Item1) < 1e-3 && Math.Abs(e.Item2 - a.Item2) < 1e-3 && Math.Abs(e.Item3 - a.Item3) < 1e-3 &&
            Math.Abs(e.Item4 - a.Item4) < 1e-3 && Math.Abs(e.Item5 - a.Item5) < 1e-3 && Math.Abs(e.Item6 - a.Item6) < 1e-3,
            $"{what}: {a} differs from {e}");
    }

    private sealed class ToleranceComparer(double tolerance) : IEqualityComparer<(double, double, double)>, IEqualityComparer<(double, double)>
    {
        public bool Equals((double, double, double) x, (double, double, double) y) =>
            Math.Abs(x.Item1 - y.Item1) <= tolerance && Math.Abs(x.Item2 - y.Item2) <= tolerance && Math.Abs(x.Item3 - y.Item3) <= tolerance;
        public int GetHashCode((double, double, double) obj) => 0;
        public bool Equals((double, double) x, (double, double) y) =>
            Math.Abs(x.Item1 - y.Item1) <= tolerance && Math.Abs(x.Item2 - y.Item2) <= tolerance;
        public int GetHashCode((double, double) obj) => 0;
    }

    private static double SignedVolume(IfcMesh mesh, IfcVector3 origin = default)
    {
        double volume = 0;
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var (a, b, c) = (mesh.Vertices[mesh.Indices[i]], mesh.Vertices[mesh.Indices[i + 1]], mesh.Vertices[mesh.Indices[i + 2]]);
            volume += IfcVector3.Dot(a - origin, IfcVector3.Cross(b - origin, c - origin)) / 6;
        }
        return volume;
    }

    // Storeys of other names are one storey when their elevations are within 50 mm, in the model's length unit
    [Theory]
    [InlineData(IfcLengthUnit.Millimetre, 3000, 3020, true)]
    [InlineData(IfcLengthUnit.Millimetre, 3000, 3060, false)]
    [InlineData(IfcLengthUnit.Metre, 3.0, 3.02, true)]
    [InlineData(IfcLengthUnit.Metre, 3.0, 3.06, false)]
    [InlineData(IfcLengthUnit.Foot, 10.0, 10.1, true)]
    [InlineData(IfcLengthUnit.Foot, 10.0, 10.2, false)]
    public void Merge_ReconcilesStoreysWithin50MillimetresInTheModelUnit(IfcLengthUnit unit, double first, double second, bool reconciled)
    {
        IfcModel Model(string name, string storey, double elevation)
        {
            var model = IfcModel.Create(name, IfcSchema.Ifc4);
            model.LengthUnit = unit;
            model.Storeys.Clear();
            model.AddStorey(storey, elevation).Elements.Add(new IfcElement { Id = 1, Name = name, IfcType = "IfcWall" });
            return model;
        }

        var merged = IfcPatch.Merge([Model("Architecture", "Level 2", first), Model("Structure", "Floor 2", second)]);
        Assert.Equal(reconciled ? 1 : 2, merged.Storeys.Count);
        Assert.Equal(2, merged.AllElements.Count());
    }

    [Fact]
    public void Merge_PlacesAnIncomingStoreyOnItsNameMatchNotTheFirstElevationMatch()
    {
        var architecture = IfcModel.Create("Architecture", IfcSchema.Ifc4);
        architecture.LengthUnit = IfcLengthUnit.Millimetre;
        architecture.Storeys.Clear();
        architecture.AddStorey("Service Deck", 3000.0);
        architecture.AddStorey("Level 2", 3080.0);

        var structure = IfcModel.Create("Structure", IfcSchema.Ifc4);
        structure.LengthUnit = IfcLengthUnit.Millimetre;
        structure.Storeys.Clear();
        structure.AddStorey("LEVEL 2", 3020.0).Elements.Add(new IfcElement { Id = 1, Name = "Beam", IfcType = "IfcBeam" });

        var merged = IfcPatch.Merge([architecture, structure]);
        var reopened = IfcModel.Open(new StringReader(merged.ToStepString()));

        Assert.Equal(2, reopened.Storeys.Count);
        var beamStorey = Assert.Single(reopened.Storeys, s => s.Elements.Any(e => e.Name == "Beam"));
        Assert.Equal("Level 2", beamStorey.Name);
    }

    [Fact]
    public void Merge_DoesNotMatchDistantStoreysAcrossLengthUnits()
    {
        var millimetres = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        millimetres.LengthUnit = IfcLengthUnit.Millimetre;
        millimetres.Storeys.Clear();
        millimetres.AddStorey("Ground", 20.0).Elements.Add(new IfcElement { Id = 1, Name = "Slab", IfcType = "IfcSlab" });

        var metres = IfcModel.Create("Metres", IfcSchema.Ifc4);
        metres.LengthUnit = IfcLengthUnit.Metre;
        metres.Storeys.Clear();
        metres.AddStorey("Upper", 3.0).Elements.Add(new IfcElement { Id = 1, Name = "Column", IfcType = "IfcColumn" });

        var merged = IfcPatch.Merge([millimetres, metres]);
        var reopened = IfcModel.Open(new StringReader(merged.ToStepString()));

        Assert.Equal(2, reopened.Storeys.Count);
        var columnStorey = Assert.Single(reopened.Storeys, s => s.Elements.Any(e => e.Name == "Column"));
        Assert.Equal("Upper", columnStorey.Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Merge_DoesNotMatchByElevationAStoreyItsInputAlreadyMatchedByName(bool deckFirst)
    {
        var structure = deckFirst
            ? Storeyed("S", ("Equipment Deck", 3020), ("LEVEL 2", 3000))
            : Storeyed("S", ("LEVEL 2", 3000), ("Equipment Deck", 3020));

        var merged = IfcPatch.Merge([Storeyed("A", ("Level 2", 3000)), structure]);

        Assert.Equal(["Equipment Deck: S/Equipment Deck", "Level 2: A/Level 2, S/LEVEL 2"], Contents(merged));
    }

    [Fact]
    public void Merge_KeepsNearbyStoreysOfTheFirstInputApart()
    {
        var merged = IfcPatch.Merge([Storeyed("A", ("Level 2", 3000), ("Equipment Deck", 3020)), Storeyed("S", ("Roof", 9000))]);

        Assert.Equal(["Equipment Deck: A/Equipment Deck", "Level 2: A/Level 2", "Roof: S/Roof"], Contents(merged));
    }

    [Fact]
    public void Merge_MatchesByElevationTheNearestStoreyOfAnInput()
    {
        var merged = IfcPatch.Merge([Storeyed("A", ("Level 2", 3000)), Storeyed("S", ("Mezzanine", 3040), ("Floor 2", 3001))]);

        Assert.Equal(["Level 2: A/Level 2, S/Floor 2", "Mezzanine: S/Mezzanine"], Contents(merged));
    }

    [Fact]
    public void Merge_FindsAStoreyByANameAnEarlierInputMatchedByElevation()
    {
        var merged = IfcPatch.Merge([
            Storeyed("A", ("Level 2", 3000)),
            Storeyed("B", ("Equipment Deck", 3020)),
            Storeyed("C", ("Shelf", 3000), ("EQUIPMENT DECK", 3080))]);

        Assert.Equal(["Level 2: A/Level 2, B/Equipment Deck, C/EQUIPMENT DECK", "Shelf: C/Shelf"], Contents(merged));
    }

    [Fact]
    public void Merge_KeepsAnInputsNameMatchApartFromItsStoreyWithARememberedName()
    {
        var merged = IfcPatch.Merge([
            Storeyed("A", ("Level 2", 3000)),
            Storeyed("B", ("Equipment Deck", 3020)),
            Storeyed("C", ("Equipment Deck", 3020), ("Level 2", 3000))]);

        Assert.Equal(["Equipment Deck: C/Equipment Deck", "Level 2: A/Level 2, B/Equipment Deck, C/Level 2"], Contents(merged));
    }

    [Fact]
    public void Merge_DoesNotCarryAStoreyAlongWithANamesakeMatchedByElevation()
    {
        // Two buildings of one file name their storeys alike
        var buildings = Storeyed("S", ("Level 1", 0), ("Annex", 5000));
        buildings.Storeys[1].Name = "Level 1";

        var merged = IfcPatch.Merge([Storeyed("A", ("Ground", 0)), buildings]);

        Assert.Equal(["Ground: A/Ground, S/Level 1", "Level 1: S/Annex"], Contents(merged));
    }

    [Theory]
    [InlineData("$", "Upper", 2)]   // no recorded elevation
    [InlineData("0.", "Upper", 1)]  // a recorded zero
    [InlineData("$", "GROUND", 1)]  // the name still matches
    public void Merge_DoesNotReadAnOmittedElevationAsZero(string elevation, string name, int storeys)
    {
        var incoming = OpenWithElevation(elevation, name);
        var ground = Storeyed("A", ("Ground", 20));

        Assert.Equal(storeys, Contents(IfcPatch.Merge([ground, incoming])).Length);
        Assert.Equal(storeys, Contents(IfcPatch.Merge([incoming, ground])).Length);
    }

    [Fact]
    public void Merge_KeepsAnElevationOmittedThroughScaleExtractAndSave()
    {
        var incoming = OpenWithElevation("$", "Upper");
        IfcPatch.ScaleModel(incoming, 2);
        var copy = OpenStep(IfcPatch.Extract(incoming, _ => true).ToStepString());
        var ground = Storeyed("A", ("Ground", 20));

        Assert.Equal(2, Contents(IfcPatch.Merge([ground, copy])).Length);

        copy.Storeys[0].Elevation = 0;
        Assert.Single(Contents(IfcPatch.Merge([ground, copy])));
    }

    // A millimetre model with one wall in each storey, named after the model and the storey
    private static IfcModel Storeyed(string name, params (string Storey, double Elevation)[] storeys)
    {
        var model = IfcModel.Create(name, IfcSchema.Ifc4);
        model.LengthUnit = IfcLengthUnit.Millimetre;
        model.Storeys.Clear();
        foreach (var (storey, elevation) in storeys)
        {
            var wall = new IfcElement { Id = model.Storeys.Count + 1, Name = $"{name}/{storey}", IfcType = "IfcWall" };
            model.AddStorey(storey, elevation).Elements.Add(wall);
        }

        return model;
    }

    // The walls of each storey after saving and reopening
    private static string[] Contents(IfcModel model) =>
        [.. OpenStep(model.ToStepString()).Storeys
            .Select(s => $"{s.Name}: {string.Join(", ", s.Elements.Select(e => e.Name).Order(StringComparer.Ordinal))}")
            .Order(StringComparer.Ordinal)];

    private static IfcModel OpenWithElevation(string elevation, string storey)
    {
        var step = Storeyed("S", (storey, 3000)).ToStepString();
        Assert.Contains(".ELEMENT.,3000.);", step);
        return OpenStep(step.Replace(".ELEMENT.,3000.);", $".ELEMENT.,{elevation});"));
    }

    private static IfcModel OpenStep(string step)
    {
        using var reader = new StringReader(step);
        return IfcModel.Open(reader);
    }
}
