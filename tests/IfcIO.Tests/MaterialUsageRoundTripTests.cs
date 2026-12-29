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
        Assert.Equal(rotated, merged.SaveWarnings.Any(w => w.Contains("alignment", StringComparison.OrdinalIgnoreCase)));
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
