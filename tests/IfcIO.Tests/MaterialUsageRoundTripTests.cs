using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public sealed class MaterialUsageRoundTripTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Save_KeepsTriangularMaterialSection(bool merge, bool explicitlyClosed)
    {
        var source = IfcModel.Create("Metres", IfcSchema.Ifc4);
        source.LengthUnit = IfcLengthUnit.Metre;
        var beam = source.AddExtrudedRectangle("Beam", 2, 1, 3, ifcType: "IFCBEAM");
        var section = new IfcArbitraryClosedProfileDef([new(0, 0, 0), new(2, 0, 0), new(0, 1, 0)]);
        if (explicitlyClosed) section.CurvePoints.Add(section.CurvePoints[0]);
        beam.Solid!.Profile = section;
        beam.MaterialProfileSet = new(new IfcMaterialProfileSet("Section", [new(section, new IfcMaterial { Name = "Steel" })]));
        var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        target.LengthUnit = IfcLengthUnit.Millimetre;
        var model = merge ? IfcPatch.Merge([target, source]) : source;
        double scale = merge ? 1000 : 1;
        for (int pass = 0; pass < 2; pass++)
        {
            string output = model.ToStepString();
            var usage = ReadAssignment(output, "IFCBEAM", out var step);
            Assert.Equal("IFCMATERIALPROFILESETUSAGE", usage.Type);
            var set = step.Find(usage.GetRef(0))!;
            var member = step.Find(Assert.Single(set.GetRefList(2)))!;
            Assert.Equal("Steel", step.Find(member.GetRef(2))!.GetString(0));
            Assert.Equal(Assert.Single(step.OfType("IFCEXTRUDEDAREASOLID")).GetRef(0), member.GetRef(3));
            var profile = step.Find(member.GetRef(3))!;
            var points = step.Find(profile.GetRef(2))!.GetRefList(0);
            Assert.Equal(4, points.Count);
            Assert.Equal(points[0], points[^1]);
            model = Open(output);
            Assert.Equal(merge ? IfcLengthUnit.Millimetre : IfcLengthUnit.Metre, model.LengthUnit);
            var mesh = Assert.Single(model.AllElements).GetEffectiveMesh()!;
            Assert.Equal(3, BooleanOperandTests.Volume(mesh) / (scale * scale * scale), 9);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MixedUnitMerge_KeepsLayerUsageAndReportsLossOfItsReferencePlane(bool rotated)
    {
        var source = IfcModel.Create("Metres", IfcSchema.Ifc4);
        source.LengthUnit = IfcLengthUnit.Metre;
        var wall = source.AddExtrudedRectangle("Wall", 4, 0.2, 3, ifcType: "IFCWALL");
        wall.MaterialLayerSet = new(new IfcMaterialLayerSet("Wall layers", [new(new IfcMaterial { Name = "Steel" }, 0.2)]),
            -0.125, ".AXIS2.", ".POSITIVE.") { ReferenceExtent = 3 };
        string text = source.ToStepString();
        if (rotated)
        {
            var step = Read(text);
            var product = Assert.Single(step.OfType("IFCWALL"));
            var placement = step.Find(product.GetRef(5))!;
            var axis = step.Find(placement.GetRef(1))!;
            int next = step.Entities.Keys.Max() + 1;
            text = text.Replace($"#{placement.Id}=IFCLOCALPLACEMENT({placement.RawArgs});",
                $"#{placement.Id}=IFCLOCALPLACEMENT({placement.GetRaw(0)},#{next + 2});", StringComparison.Ordinal);
            text = text.Insert(text.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
                $"#{next}=IFCDIRECTION((0.,0.,1.));\n#{next + 1}=IFCDIRECTION((0.,1.,0.));\n" +
                $"#{next + 2}=IFCAXIS2PLACEMENT3D({axis.GetRaw(0)},#{next},#{next + 1});\n");
        }
        var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        target.LengthUnit = IfcLengthUnit.Millimetre;
        var merged = IfcPatch.Merge([target, Open(text)]);
        string output = merged.ToStepString();
        CheckUsage(output);
        Assert.Equal(rotated, merged.SaveWarnings.Any(w => w.Contains("swept reference plane", StringComparison.Ordinal)));
        var reopened = Open(output);
        Assert.Equal(IfcLengthUnit.Millimetre, reopened.LengthUnit);
        var reopenedUsage = Assert.Single(reopened.AllElements).MaterialLayerSet!;
        Assert.Equal((-125d, ".AXIS2.", ".POSITIVE.", (double?)3000),
            (reopenedUsage.OffsetFromReferenceLine, reopenedUsage.LayerSetDirection, reopenedUsage.DirectionSense, reopenedUsage.ReferenceExtent));
        var bounds = Assert.Single(reopened.AllElements).GetEffectiveMesh()!.BoundingBox;
        Assert.Equal(rotated ? 200 : 4000, bounds.Max.X - bounds.Min.X, 8);
        Assert.Equal(rotated ? 4000 : 200, bounds.Max.Y - bounds.Min.Y, 8);
        CheckUsage(reopened.ToStepString());

        static void CheckUsage(string text)
        {
            var usage = ReadAssignment(text, "IFCWALL", out var records);
            Assert.Equal("IFCMATERIALLAYERSETUSAGE", usage.Type);
            Assert.Equal((".AXIS2.", ".POSITIVE.", (double?)-125, (double?)3000),
                (usage.GetRaw(1), usage.GetRaw(2), usage.GetReal(3), usage.GetReal(4)));
            var set = records.Find(usage.GetRef(0))!;
            var layer = records.Find(Assert.Single(set.GetRefList(0)))!;
            Assert.Equal(200, layer.GetReal(1)!.Value, 8);
        }
    }

    [Theory]
    [InlineData(false, 100)]
    [InlineData(true, 0)]
    [InlineData(true, 100)]
    public void Save_WarnsOnceWhenPlacementTurnsNonzeroLayerEdgeOffsets(bool rotated, int upperOffset)
    {
        var source = IfcModel.Create("Layer edges", IfcSchema.Ifc4);
        source.LengthUnit = IfcLengthUnit.Millimetre;
        var usage = new IfcMaterialLayerSetUsage(
            new IfcMaterialLayerSet("Wall layers", [new(new IfcMaterial { Name = "Steel" }, 200)]),
            -100, ".AXIS2.", ".POSITIVE.") { ReferenceExtent = 3000 };
        for (int i = 0; i < 2; i++)
            source.AddExtrudedRectangle($"Wall {i}", 4000, 200, 3000, ifcType: "IFCWALL").MaterialLayerSet = usage;
        string text = source.ToStepString();
        var step = Read(text);
        var layer = Assert.Single(step.OfType("IFCMATERIALLAYER"));
        text = text.Replace($"#{layer.Id}=IFCMATERIALLAYER({layer.RawArgs});",
            FormattableString.Invariant($"#{layer.Id}=IFCMATERIALLAYERWITHOFFSETS({layer.RawArgs},.AXIS3.,(0.,{upperOffset}.));"),
            StringComparison.Ordinal);
        if (rotated)
        {
            int z = step.Entities.Keys.Max() + 1;
            text = text.Insert(text.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
                $"#{z}=IFCDIRECTION((0.,0.,-1.));\n#{z + 1}=IFCDIRECTION((-1.,0.,0.));\n");
            int next = z + 2;
            foreach (int id in step.OfType("IFCWALL").Select(w => w.GetRef(5)!.Value).Distinct())
            {
                var placement = step.Find(id)!;
                var axis = step.Find(placement.GetRef(1))!;
                int turnedAxis = next++;
                text = text.Replace($"#{id}=IFCLOCALPLACEMENT({placement.RawArgs});",
                    $"#{id}=IFCLOCALPLACEMENT({placement.GetRaw(0)},#{turnedAxis});", StringComparison.Ordinal);
                text = text.Insert(text.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
                    $"#{turnedAxis}=IFCAXIS2PLACEMENT3D({axis.GetRaw(0)},#{z},#{z + 1});\n");
            }
        }

        var opened = Open(text);
        var target = IfcModel.Create("Metres", IfcSchema.Ifc4);
        target.LengthUnit = IfcLengthUnit.Metre;
        foreach (var model in new[] { opened, IfcPatch.Extract(opened, _ => true), IfcPatch.Merge([target, opened]) })
        {
            string output = model.ToStepString();
            if (rotated && upperOffset != 0)
                Assert.Contains("and 1 more", Assert.Single(model.SaveWarnings), StringComparison.Ordinal);
            else
                Assert.Empty(model.SaveWarnings);
            var reopened = Open(output);
            double scale = reopened.LengthUnit == IfcLengthUnit.Metre ? 0.001 : 1;
            for (int pass = 0; pass < 2; pass++)
            {
                var saved = Read(output);
                foreach (var wall in saved.OfType("IFCWALL"))
                {
                    var association = Assert.Single(saved.OfType("IFCRELASSOCIATESMATERIAL"), a => a.GetRefList(4).Contains(wall.Id));
                    var writtenUsage = saved.Find(association.GetRef(5))!;
                    Assert.Equal("IFCMATERIALLAYERSETUSAGE", writtenUsage.Type);
                    Assert.Equal(".AXIS2.", writtenUsage.GetRaw(1));
                    Assert.Equal(3000 * scale, writtenUsage.GetReal(4));
                    var set = saved.Find(writtenUsage.GetRef(0))!;
                    var writtenLayer = saved.Find(Assert.Single(set.GetRefList(0)))!;
                    Assert.Equal("IFCMATERIALLAYERWITHOFFSETS", writtenLayer.Type);
                    Assert.Equal("Steel", saved.Find(writtenLayer.GetRef(0))!.GetString(0));
                    Assert.Equal(200 * scale, writtenLayer.GetReal(1));
                    Assert.Equal(".AXIS3.", writtenLayer.GetRaw(7));
                    Assert.Equal($"({StepWriter.RealRoundTrip(0)},{StepWriter.RealRoundTrip(upperOffset * scale)})", writtenLayer.GetRaw(8));
                }
                Assert.Equal(2, reopened.AllElements.Count());
                foreach (var wall in reopened.AllElements)
                {
                    var bounds = wall.GetEffectiveMesh()!.BoundingBox;
                    Assert.Equal(rotated ? -3000 * scale : 0, bounds.Min.Z, 8);
                    Assert.Equal(rotated ? 0 : 3000 * scale, bounds.Max.Z, 8);
                }
                output = reopened.ToStepString();
                reopened = Open(output);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Copy_KeepsTheLostReferencePlaneWarningAfterMirroring(bool mirrored)
    {
        var source = IfcModel.Create("Metres", IfcSchema.Ifc4);
        source.LengthUnit = IfcLengthUnit.Metre;
        var wall = source.AddExtrudedRectangle("Wall", 4, 0.2, 3, position: new(0, 0.1, 0), ifcType: "IFCWALL");
        wall.MaterialLayerSet = new(new IfcMaterialLayerSet("Wall layers", [new(new IfcMaterial { Name = "Steel" }, 0.2)]),
            0, ".AXIS2.", ".POSITIVE.");
        if (mirrored) IfcPatch.ScaleModel(source, -1);
        var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        target.LengthUnit = IfcLengthUnit.Millimetre;
        foreach (var model in new[] { source, IfcPatch.Extract(source, _ => true), IfcPatch.Merge([target, source]) })
        {
            string text = model.ToStepString();
            Assert.Equal(mirrored, model.SaveWarnings.Any(w => w.Contains("swept reference plane", StringComparison.Ordinal)));
            var usage = ReadAssignment(text, "IFCWALL", out var step);
            Assert.Equal("IFCMATERIALLAYERSETUSAGE", usage.Type);
            Assert.Equal((".AXIS2.", ".POSITIVE.", (double?)0), (usage.GetRaw(1), usage.GetRaw(2), usage.GetReal(3)));
            var layer = step.Find(Assert.Single(step.Find(usage.GetRef(0))!.GetRefList(0)))!;
            var reopened = Open(text);
            double scale = reopened.LengthUnit == IfcLengthUnit.Millimetre ? 1000 : 1;
            Assert.Equal(0.2, layer.GetReal(1)!.Value / scale, 9);
            var bounds = Assert.Single(reopened.AllElements).GetEffectiveMesh()!.BoundingBox;
            Assert.Equal(mirrored ? -0.2 : 0, bounds.Min.Y / scale, 9);
            Assert.Equal(mirrored ? 0 : 0.2, bounds.Max.Y / scale, 9);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MixedUnitMerge_ScalesMaterialsOnAnOpeningOnlyFilling(bool profiles)
    {
        var source = IfcModel.Create("Metres", IfcSchema.Ifc4);
        source.LengthUnit = IfcLengthUnit.Metre;
        var host = source.AddExtrudedRectangle("Wall", 4, 0.2, 3, ifcType: "IFCWALL");
        var filling = new IfcElement
        {
            Id = 100,
            Name = "Filling",
            IfcType = "IFCBUILDINGELEMENTPROXY",
            Solid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(1, 0.1), 1),
        };
        var steel = new IfcMaterial { Name = "Steel" };
        if (profiles)
            filling.MaterialProfileSet = new(new IfcMaterialProfileSet("Filling section", [new(filling.Solid.Profile, steel)]), 8)
            { ReferenceExtent = 1.5 };
        else
        {
            var layers = new IfcMaterialLayerSet("Shared layers", [new(steel, 0.1)]);
            filling.MaterialLayerSet = new(layers, -0.05, ".AXIS2.", ".POSITIVE.");
            host.MaterialLayerSet = new(layers, 0, ".AXIS2.", ".POSITIVE.");
        }
        source.AddOpening(host, "Opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(1, 0.2), 1), filling: filling);
        Assert.DoesNotContain(filling, source.AllElements);

        var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        target.LengthUnit = IfcLengthUnit.Millimetre;
        var model = IfcPatch.Merge([target, source]);
        for (int pass = 0; pass < 2; pass++)
        {
            string text = model.ToStepString();
            var usage = ReadAssignment(text, "IFCBUILDINGELEMENTPROXY", out var step);
            var product = Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXY"));
            int? openingId = Assert.Single(step.OfType("IFCRELVOIDSELEMENT")).GetRef(5);
            var fill = Assert.Single(step.OfType("IFCRELFILLSELEMENT"));
            Assert.Equal((openingId, (int?)product.Id), (fill.GetRef(4), fill.GetRef(5)));
            Assert.Equal(step.Find(openingId)!.GetRef(5), step.Find(product.GetRef(5))!.GetRef(0));
            var set = step.Find(usage.GetRef(0))!;
            if (profiles)
            {
                Assert.Equal("IFCMATERIALPROFILESETUSAGE", usage.Type);
                Assert.Equal(8, usage.GetInt(1));
                Assert.Equal(1500, usage.GetReal(2));
                var member = step.Find(Assert.Single(set.GetRefList(2)))!;
                var body = step.Find(Assert.Single(step.Find(product.GetRef(6))!.GetRefList(2)))!;
                var sweep = step.Find(Assert.Single(body.GetRefList(3)))!;
                Assert.Equal(member.GetRef(3), sweep.GetRef(0));
                Assert.Equal(100, step.Find(member.GetRef(3))!.GetReal(4));
            }
            else
            {
                Assert.Equal("IFCMATERIALLAYERSETUSAGE", usage.Type);
                Assert.Equal(-50, usage.GetReal(3));
                Assert.Equal(Assert.Single(step.OfType("IFCMATERIALLAYERSET")).Id, set.Id);
                Assert.Equal(100, step.Find(Assert.Single(set.GetRefList(0)))!.GetReal(1));
            }
            model = Open(text);
            Assert.Equal(IfcLengthUnit.Millimetre, model.LengthUnit);
        }
    }

    [Theory]
    [InlineData(".KILO.", "1.E+308", null)]
    [InlineData(".CENTI.", "5.E-324", null)]
    [InlineData(".KILO.", "2.", 2_000_000d)]
    public void Merge_OmitsOnlyUnrepresentableImportedProfileExtent(string prefix, string extent, double? expectedMillimetres)
    {
        var source = IfcModel.Create("Beam", IfcSchema.Ifc4);
        source.LengthUnit = IfcLengthUnit.Metre;
        var beam = source.AddExtrudedRectangle("Beam", 1, 2, 3, ifcType: "IFCBEAM");
        beam.MaterialProfileSet = new(new IfcMaterialProfileSet("Section", [new(beam.Solid!.Profile, new IfcMaterial { Name = "Steel" })]));
        beam.Solid = null;
        string text = source.ToStepString().Replace(".LENGTHUNIT.,$,.METRE.", $".LENGTHUNIT.,{prefix},.METRE.", StringComparison.Ordinal);
        var usage = ReadAssignment(text, "IFCBEAM", out _);
        text = text.Replace($"#{usage.Id}=IFCMATERIALPROFILESETUSAGE({usage.RawArgs});",
            $"#{usage.Id}=IFCMATERIALPROFILESETUSAGE({usage.GetRaw(0)},{usage.GetRaw(1)},{extent});", StringComparison.Ordinal);
        var opened = Open(text);
        var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        target.LengthUnit = IfcLengthUnit.Millimetre;
        var merged = IfcPatch.Merge([target, opened]);
        string output = merged.ToStepString();
        var saved = ReadAssignment(output, "IFCBEAM", out var step);
        Assert.Equal("IFCMATERIALPROFILESETUSAGE", saved.Type);
        Assert.Equal(expectedMillimetres, saved.GetReal(2));
        var set = step.Find(saved.GetRef(0))!;
        var member = step.Find(Assert.Single(set.GetRefList(2)))!;
        Assert.Equal("Steel", step.Find(member.GetRef(2))!.GetString(0));
        var warnings = merged.SaveWarnings.Where(w => w.Contains("reference extent", StringComparison.OrdinalIgnoreCase));
        if (expectedMillimetres is null)
            Assert.Contains($"#{usage.Id}", Assert.Single(warnings), StringComparison.Ordinal);
        else
            Assert.Empty(warnings);
        Assert.Equal(expectedMillimetres, ReadAssignment(Open(output).ToStepString(), "IFCBEAM", out _).GetReal(2));
    }

    private static StepEntity ReadAssignment(string text, string productType, out StepFile records)
    {
        records = Read(text);
        var product = Assert.Single(records.OfType(productType));
        var relation = Assert.Single(records.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(product.Id));
        return records.Find(relation.GetRef(5))!;
    }

    private static StepFile Read(string text) => StepReader.Read(new StringReader(text));
    private static IfcModel Open(string text) => IfcModel.Open(new StringReader(text));
}
