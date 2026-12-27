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
        // The extrusion stays parametric, in millimetres
        var solid = Assert.IsType<IfcRectangleProfileDef>(copy.Solid!.Profile);
        Assert.Equal((1000, 2000, 3000), (solid.XDim, solid.YDim, copy.Solid.Depth), new ToleranceComparer(1e-6));
        Assert.Equal(unit != IfcLengthUnit.Millimetre, copy.Mesh is not null);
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
            AssertMergedParametric(IfcPatch.Merge([first, source]), source == opened);
    }

    private static void AssertMergedParametric(IfcModel merged, bool withMeshes)
    {
        var cylinder = Assert.Single(merged.AllElements, e => e.Name == "Cylinder");
        var circle = Assert.IsType<IfcCircleProfileDef>(cylinder.Solid!.Profile);
        Assert.Equal((500, 2000), (circle.Radius, cylinder.Solid.Depth), new ToleranceComparer(1e-9));
        Assert.Equal(new IfcVector3(4000, 5000, 6000), cylinder.Solid.Position);
        // Authored cylinders had no source mesh; merge used 64 segments to retain volume.
        // An opened cylinder instead keeps its existing (16-segment) mesh, converted to millimetres.
        double exactVolume = Math.PI * 500 * 500 * 2000;
        double volume = GeometryItemFile.SignedVolume(cylinder.GetEffectiveMesh()!);
        Assert.InRange(volume / exactVolume, withMeshes ? 0.974 : 0.998, withMeshes ? 0.975 : 1.0);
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
            // An opened element's mesh uses the same resolution as the reopened parametric body.
            if (withMeshes) AssertSameBounds(body, copy.GetEffectiveMesh()!, name);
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

        static void AssertNondegenerate(IfcMesh mesh)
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
    }

    // A Boolean result is converted as its mesh
    [Fact]
    public void Merge_ConvertsABooleanResultAsItsMesh()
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
        Assert.Null(copy.BooleanResult);
        Assert.Null(copy.Solid);
        var expected = cut.BooleanResult.ToMesh();
        Assert.Equal(expected.Indices, copy.Mesh!.Indices);
        Assert.Equal(expected.Vertices.Select(v => v * 1000), copy.Mesh.Vertices);
        // The cut leaves half of the 2 m cylinder
        Assert.Equal(1000, copy.Mesh.Vertices.Max(v => v.Z) - copy.Mesh.Vertices.Min(v => v.Z), 9);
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
}
