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
        // A model in the merged model's unit keeps its parametric body
        Assert.Equal(unit == IfcLengthUnit.Millimetre, copy.Solid is not null);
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
    public void Merge_DoesNotExportAnUncutBooleanOperand(IfcSchema schema, double slotWidth)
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
            Assert.Contains("not evaluated", Assert.Single(second.BooleanImportWarnings), StringComparison.Ordinal);
            var failure = Assert.Throws<InvalidDataException>(() => IfcPatch.Merge([first, second]));
            Assert.Contains("Slotted box", failure.Message, StringComparison.Ordinal);
            Assert.Contains("Boolean", failure.Message, StringComparison.Ordinal);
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
        double expected = 128 + Math.Abs(SignedVolume(importedTree.SecondRevolved.ToMesh(64, 64)));
        Assert.True(expected > SignedVolume(imported.Mesh!));

        var millimetres = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        var merged = Assert.Single(Reopen(IfcPatch.Merge([millimetres, metres])).AllElements).Mesh!;
        Assert.Equal(expected, SignedVolume(merged) / 1e9, 8);
    }

    // The slot was too narrow to evaluate on import; the merge evaluates the operands as they are now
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

    // The hole lies between a 16-sided outline of the cylinder and its 64-sided one
    [Fact]
    public void Merge_KeepsAHoleNearTheEdgeOfABooleanCylinder()
    {
        var metres = CreateBooleanBox(IfcSchema.Ifc4, throughSlot: true);
        var tree = Assert.Single(metres.AllElements).BooleanResult!;
        tree.FirstSolid = new IfcExtrudedAreaSolid(new IfcCircleProfileDef(10), 2);
        tree.SecondSolid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(0.06, 0.06), 4)
        {
            Position = new IfcVector3(9.9 * Math.Cos(Math.PI / 16), 9.9 * Math.Sin(Math.PI / 16), -1),
        };

        var merged = Reopen(IfcPatch.Merge([IfcModel.Create("Millimetres", IfcSchema.Ifc4), Reopen(metres)]));
        double cylinder = 32 * Math.Sin(Math.PI / 32) * 10 * 10 * 2;
        Assert.Equal(cylinder - 0.06 * 0.06 * 2, SignedVolume(Assert.Single(merged.AllElements).GetEffectiveMesh()!) / 1e9, 6);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 9.995, 0.002)]
    [InlineData(IfcSchema.Ifc4, 9.995, 0.002)]
    [InlineData(IfcSchema.Ifc2x3, 9.97, 0.002)]
    [InlineData(IfcSchema.Ifc4, 9.97, 0.002)]
    [InlineData(IfcSchema.Ifc4, 9.995, 0.01)]
    [InlineData(IfcSchema.Ifc4, 10.02, 0.002)]
    public void Merge_KeepsCutWallsCloseToACylinderBoundary(IfcSchema schema, double radius, double width)
    {
        double angle = Math.PI / 64;
        var centre = new IfcVector3(radius * Math.Cos(angle), radius * Math.Sin(angle), -1);
        var metres = Reopen(CreateCylinderCut(schema, centre, width));
        var millimetres = IfcModel.Create("Millimetres", schema);
        var merged = Reopen(IfcPatch.Merge([millimetres, metres]));
        var mesh = Assert.IsType<IfcMesh>(Assert.Single(merged.AllElements).Mesh);
        GeometryItemFile.AssertClosed(mesh);

        var wallArea = BoxWallAreas(mesh, centre * 1000, width * 500, facing: 1);
        if (radius > 10) Assert.All(wallArea, area => Assert.Equal(0, area));
        else if (width > 0.002) Assert.True(wallArea[0] > 0); // The wider cutter bites into the cylinder from outside.
        else Assert.All(wallArea, area => Assert.Equal(width * 1000 * 2000, area, 5));
    }

    private static double[] BoxWallAreas(IfcMesh mesh, IfcVector3 xy, double halfWidth, double facing)
    {
        var wallArea = new double[4];
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]] - xy;
            var b = mesh.Vertices[mesh.Indices[i + 1]] - xy;
            var c = mesh.Vertices[mesh.Indices[i + 2]] - xy;
            if (Math.Max(Math.Abs(a.X), Math.Max(Math.Abs(b.X), Math.Abs(c.X))) > halfWidth + 1e-6 ||
                Math.Max(Math.Abs(a.Y), Math.Max(Math.Abs(b.Y), Math.Abs(c.Y))) > halfWidth + 1e-6) continue;
            var normal = IfcVector3.Cross(b - a, c - a) * facing;
            double area = normal.Length / 2;
            if (normal.X > 0 && Math.Abs(a.X + halfWidth) < 1e-6) wallArea[0] += area;
            if (normal.X < 0 && Math.Abs(a.X - halfWidth) < 1e-6) wallArea[1] += area;
            if (normal.Y > 0 && Math.Abs(a.Y + halfWidth) < 1e-6) wallArea[2] += area;
            if (normal.Y < 0 && Math.Abs(a.Y - halfWidth) < 1e-6) wallArea[3] += area;
        }

        return wallArea;
    }

    [Fact]
    public void Merge_DoesNotCutACylinderWhenAnObliqueCutterClearsItsBoundary()
    {
        double angle = Math.PI / 64;
        var centre = new IfcVector3(10.00105 * Math.Cos(angle), 10.00105 * Math.Sin(angle), -1);
        var metres = CreateCylinderCut(IfcSchema.Ifc4, centre, 0.002);
        // The cutter's nearest side is 0.05 mm outside the analytic circle, even
        // though the corner of its bounding box is inside the circle.
        var radial = new IfcVector3(Math.Cos(angle), Math.Sin(angle), 0) * 0.001;
        var tangent = new IfcVector3(-radial.Y, radial.X, 0);
        Assert.Single(metres.AllElements).BooleanResult!.SecondSolid!.Profile =
            new IfcArbitraryClosedProfileDef([-radial - tangent, radial - tangent, radial + tangent, -radial + tangent]);
        var millimetres = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        var merged = Reopen(IfcPatch.Merge([millimetres, Reopen(metres)]));
        var mesh = Assert.IsType<IfcMesh>(Assert.Single(merged.AllElements).Mesh);
        GeometryItemFile.AssertClosed(mesh);
        Assert.Equal(128, mesh.Vertices.Count);
        Assert.Equal(32 * Math.Sin(Math.PI / 32) * 100 * 2, SignedVolume(mesh) / 1e9, 8);
    }

    [Fact]
    public void Merge_ReportsACylinderCutBeyondItsRefinementLimit()
    {
        double angle = Math.PI / 512;
        var centre = new IfcVector3(9.99997 * Math.Cos(angle), 9.99997 * Math.Sin(angle), -1);
        var metres = Reopen(CreateCylinderCut(IfcSchema.Ifc4, centre, 0.00002));
        var millimetres = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        var failure = Assert.Throws<InvalidDataException>(() => IfcPatch.Merge([millimetres, metres]));
        Assert.Contains("Cut box", failure.Message);
        Assert.Contains("refinement limit", failure.Message);
    }

    private static IfcModel CreateCylinderCut(IfcSchema schema, IfcVector3 centre, double width)
    {
        var metres = CreateBooleanBox(schema, throughSlot: true);
        var tree = Assert.Single(metres.AllElements).BooleanResult!;
        tree.FirstSolid = new IfcExtrudedAreaSolid(new IfcCircleProfileDef(10), 2);
        tree.SecondSolid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(width, width), 4, centre);
        return metres;
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "nested")]
    [InlineData(IfcSchema.Ifc4, "nested")]
    [InlineData(IfcSchema.Ifc2x3, "union cutter")]
    [InlineData(IfcSchema.Ifc4, "union cutter")]
    [InlineData(IfcSchema.Ifc4, "mesh cutter")]
    [InlineData(IfcSchema.Ifc4, "hollow")]
    [InlineData(IfcSchema.Ifc4, "ellipse")]
    [InlineData(IfcSchema.Ifc4, "placed ellipse")]
    [InlineData(IfcSchema.Ifc4, "intersection")]
    public void Merge_ResolvesEachNearBoundaryBooleanComponent(IfcSchema schema, string shape)
    {
        double angle = Math.PI / 64;
        var centre = new IfcVector3(9.995 * Math.Cos(angle), (shape == "ellipse" ? 0.8 : 1) * 9.995 * Math.Sin(angle), -1);
        var offset = new IfcVector3(2, -3, 0);
        if (shape == "placed ellipse") centre = offset + new IfcVector3(-0.8 * centre.Y, centre.X, centre.Z);
        var metres = CreateCylinderCut(schema, centre, 0.002);
        var tree = Assert.Single(metres.AllElements).BooleanResult!;
        switch (shape)
        {
            case "nested":
                tree.FirstBoolean = new() { FirstSolid = tree.FirstSolid, SecondSolid = new(new IfcRectangleProfileDef(2, 2), 4, new(0, 0, -1)) };
                tree.FirstSolid = null;
                break;
            case "union cutter":
                tree.SecondBoolean = new()
                {
                    Operator = IfcBooleanOperator.Union,
                    FirstSolid = tree.SecondSolid,
                    SecondSolid = new(new IfcRectangleProfileDef(2, 2), 4, new(-10, 0, -1)),
                };
                tree.SecondSolid = null;
                break;
            case "hollow": tree.FirstSolid!.Profile = new IfcCircleHollowProfileDef(10, 1); break;
            case "ellipse": tree.FirstSolid!.Profile = new IfcEllipseProfileDef(10, 8); break;
            case "placed ellipse": tree.FirstSolid!.Profile = new IfcEllipseProfileDef(10, 8, offset, rotationRadians: Math.PI / 2); break;
            case "intersection": tree.Operator = IfcBooleanOperator.Intersection; break;
        }

        metres = Reopen(metres);
        if (shape == "mesh cutter")
        {
            tree = Assert.Single(metres.AllElements).BooleanResult!;
            var near = tree.SecondSolid!.ToMesh();
            var far = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(2, 2), 4, new(-10, 0, -1)).ToMesh();
            tree.SecondMesh = IfcMesh.Create(0, "Two cutters", [.. near.Vertices, .. far.Vertices],
                [.. near.Indices, .. far.Indices.Select(i => i + near.Vertices.Count)]);
            tree.SecondSolid = null;
        }
        var merged = Reopen(IfcPatch.Merge([IfcModel.Create("Millimetres", schema), metres]));
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(merged));
        GeometryItemFile.AssertClosed(mesh);
        double facing = shape == "intersection" ? -1 : 1;
        Assert.All(BoxWallAreas(mesh, centre * 1000, 1, facing), area => Assert.Equal(4000, area, 5));
        if (shape == "nested")
            Assert.All(BoxWallAreas(mesh, new(0, 0, -1000), 1000, facing), area => Assert.Equal(4_000_000, area, 5));
        if (shape is "union cutter" or "mesh cutter") Assert.True(BoxWallAreas(mesh, new(-10_000, 0, -1000), 1000, facing)[1] > 0);
        if (shape == "intersection") Assert.Equal(8000, SignedVolume(mesh), 3);
    }

    [Theory]
    [InlineData(-10, 0)]
    [InlineData(10, 0)]
    [InlineData(0, 1)]
    [InlineData(0, 0.00001)]
    [InlineData(0, 0)]
    public void Merge_PreservesCylinderWhenCutterOnlyTouchesOrSurroundsIt(double contact, double gap)
    {
        var metres = CreateCylinderCut(IfcSchema.Ifc4, new(contact + Math.Sign(contact) * 0.5, 0, -1), 1);
        var tree = Assert.Single(metres.AllElements).BooleanResult!;
        if (contact == 0) tree.SecondSolid!.Profile = new IfcCircleHollowProfileDef(11 + gap, 1);
        var merged = Reopen(IfcPatch.Merge([IfcModel.Create("Millimetres", IfcSchema.Ifc4), Reopen(metres)]));
        var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(merged));
        GeometryItemFile.AssertClosed(mesh);
        Assert.Equal(128, mesh.Vertices.Count);
        Assert.Equal(32 * Math.Sin(Math.PI / 32) * 200, SignedVolume(mesh) / 1e9, 8);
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

        var merged = Reopen(IfcPatch.Merge([first, second]));
        var mesh = Assert.Single(merged.AllElements, e => e.Name == "Cylinder").GetEffectiveMesh()!;
        Assert.Equal(cylinder.Solid.Depth * 1000, mesh.BoundingBox.Max.Z - mesh.BoundingBox.Min.Z, 6);
        double exact = Math.PI * 500 * 500 * cylinder.Solid.Depth * 1000;
        Assert.InRange(Math.Abs(SignedVolume(mesh)) / exact, 0.998, 1.0);
    }

    private static double SignedVolume(IfcMesh mesh)
    {
        double volume = 0;
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var (a, b, c) = (mesh.Vertices[mesh.Indices[i]], mesh.Vertices[mesh.Indices[i + 1]], mesh.Vertices[mesh.Indices[i + 2]]);
            volume += IfcVector3.Dot(a, IfcVector3.Cross(b, c)) / 6;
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
