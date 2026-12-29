using System.Globalization;
using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public sealed class SharedMaterialProfileFrameTests
{
    private const double Width = 20000.0;
    private const double Thickness = 0.001;
    private const double Slope = 5e-10;

    [Theory]
    [InlineData(Slope, "save")]
    [InlineData(Slope, "extract")]
    [InlineData(Slope, "merge")]
    public void SaveExtractAndMerge_KeepTheExactSharedClippedProfileFrame(double refY, string operation)
    {
        var imported = Open(ClippedSharedRectangle(refY));
        CheckGeometry(imported, 1, refY);

        var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        target.LengthUnit = IfcLengthUnit.Millimetre;
        var result = operation switch
        {
            "extract" => IfcPatch.Extract(imported, _ => true),
            "merge" => IfcPatch.Merge([target, imported]),
            _ => imported,
        };
        double scale = operation == "merge" ? 1000 : 1;
        for (int pass = 0; pass < 2; pass++)
        {
            string output = result.ToStepString();
            Assert.Empty(result.SaveWarnings);
            CheckSharedFrame(output, scale, refY);
            var reopened = Open(output);
            CheckGeometry(reopened, scale, refY);
            result = reopened;
        }
    }

    [Theory]
    [InlineData("save")]
    [InlineData("extract")]
    [InlineData("merge")]
    public void SaveExtractAndMerge_KeepTheIdentitySharedClippedProfile(string operation)
    {
        var imported = Open(ClippedSharedRectangle(0));
        var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        target.LengthUnit = IfcLengthUnit.Millimetre;
        var result = operation switch
        {
            "extract" => IfcPatch.Extract(imported, _ => true),
            "merge" => IfcPatch.Merge([target, imported]),
            _ => imported,
        };
        double scale = operation == "merge" ? 1000 : 1;
        string output = result.ToStepString();
        Assert.Empty(result.SaveWarnings);
        CheckSharedFrame(output, scale, 0);
        CheckGeometry(Open(output), scale, 0);
    }

    private static void CheckSharedFrame(string text, double scale, double refY)
    {
        var records = Read(text);
        var product = Assert.Single(records.OfType("IFCBEAM"));
        var shape = records.Find(product.GetRef(6))!;
        var body = Assert.Single(shape.GetRefList(2).Select(id => records.Find(id)!), r => r.GetString(1) == "Body");
        var clipping = records.Find(Assert.Single(body.GetRefList(3)))!;
        Assert.Equal("IFCBOOLEANCLIPPINGRESULT", clipping.Type);
        var extrusion = records.Find(clipping.GetRef(1))!;
        Assert.Equal("IFCEXTRUDEDAREASOLID", extrusion.Type);

        var association = Assert.Single(records.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(product.Id));
        var usage = records.Find(association.GetRef(5))!;
        Assert.Equal("IFCMATERIALPROFILESETUSAGE", usage.Type);
        var set = records.Find(usage.GetRef(0))!;
        var member = records.Find(Assert.Single(set.GetRefList(2)))!;
        Assert.Equal(extrusion.GetRef(0), member.GetRef(3));

        var profile = Assert.Single(records.OfType("IFCRECTANGLEPROFILEDEF"));
        Assert.Equal(extrusion.GetRef(0), profile.Id);
        Assert.Equal(Width * scale, profile.GetReal(3)!.Value, 12);
        Assert.Equal(Thickness * scale, profile.GetReal(4)!.Value, 12);

        var placement = records.Find(profile.GetRef(2));
        if (refY == 0)
        {
            Assert.Null(placement);
            return;
        }
        Assert.NotNull(placement);
        var axis = ReadPair(records.Find(placement.GetRef(1))!);
        Assert.NotEqual(0, axis[0]);
        Assert.True(Math.Abs(axis[1] / axis[0] - refY) <= Math.Abs(refY) * 1e-12,
            string.Create(CultureInfo.InvariantCulture, $"Expected ref direction slope {refY}, got {axis[1] / axis[0]}."));
    }

    private static void CheckGeometry(IfcModel model, double scale, double refY)
    {
        Assert.Empty(model.BooleanImportWarnings);
        var beam = Assert.Single(model.AllElements);
        var boolean = Assert.IsType<IfcBooleanResult>(beam.BooleanResult);
        Assert.NotNull(boolean.FirstSolid);
        var mesh = boolean.FirstSolid!.ToMesh();
        double expectedY = (Thickness / 2 + Width / 2 * refY) * scale;
        Assert.True(Math.Abs(mesh.BoundingBox.Max.Y - expectedY) <= 1e-8 * scale,
            string.Create(CultureInfo.InvariantCulture, $"Expected Y max {expectedY}, got {mesh.BoundingBox.Max.Y}."));
        Assert.True(Math.Abs(mesh.BoundingBox.Min.Y + expectedY) <= 1e-8 * scale,
            string.Create(CultureInfo.InvariantCulture, $"Expected Y min {-expectedY}, got {mesh.BoundingBox.Min.Y}."));
        Assert.Equal(2 * scale, mesh.BoundingBox.Max.Z, 9);
    }

    private static string ClippedSharedRectangle(double refY)
    {
        var model = IfcModel.Create("Frames", IfcSchema.Ifc4);
        model.LengthUnit = IfcLengthUnit.Metre;
        var beam = model.AddExtrudedRectangle("Beam", Width, Thickness, 2, ifcType: "IFCBEAM");
        beam.MaterialProfileSet = new IfcMaterialProfileSetUsage(new IfcMaterialProfileSet("Section",
            [new(beam.Solid!.Profile, new IfcMaterial { Name = "Steel" })]));
        string source = model.ToStepString();
        var step = Read(source);
        var profile = Assert.Single(step.OfType("IFCRECTANGLEPROFILEDEF"));
        var sweep = Assert.Single(step.OfType("IFCEXTRUDEDAREASOLID"));
        var shape = Assert.Single(step.OfType("IFCSHAPEREPRESENTATION"), r => r.GetString(1) == "Body");
        int next = step.Entities.Keys.Max() + 1;
        int point = next++;
        int direction = next++;
        int placement = next++;
        int clipPoint = next++;
        int clipPlacement = next++;
        int plane = next++;
        int halfSpace = next++;
        int clipping = next++;
        string records = $"""
            #{point}=IFCCARTESIANPOINT((0.,0.));
            #{direction}=IFCDIRECTION((1.,{StepBody.Real(refY)}));
            #{placement}=IFCAXIS2PLACEMENT2D(#{point},#{direction});
            #{clipPoint}=IFCCARTESIANPOINT((0.,0.,1.));
            #{clipPlacement}=IFCAXIS2PLACEMENT3D(#{clipPoint},$,$);
            #{plane}=IFCPLANE(#{clipPlacement});
            #{halfSpace}=IFCHALFSPACESOLID(#{plane},.F.);
            #{clipping}=IFCBOOLEANCLIPPINGRESULT(.DIFFERENCE.,#{sweep.Id},#{halfSpace});

            """;
        source = source.Replace($"#{profile.Id}=IFCRECTANGLEPROFILEDEF({profile.RawArgs});",
            $"#{profile.Id}=IFCRECTANGLEPROFILEDEF({profile.GetRaw(0)},{profile.GetRaw(1)},#{placement},{profile.GetRaw(3)},{profile.GetRaw(4)});",
            StringComparison.Ordinal);
        source = source.Replace($"#{shape.Id}=IFCSHAPEREPRESENTATION({shape.RawArgs});",
            $"#{shape.Id}=IFCSHAPEREPRESENTATION({shape.GetRaw(0)},'Body','Clipping',(#{clipping}));",
            StringComparison.Ordinal);
        return source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal), records);
    }

    private static StepFile Read(string text)
    {
        using var reader = new StringReader(text);
        return StepReader.Read(reader);
    }

    private static IfcModel Open(string text)
    {
        using var reader = new StringReader(text);
        return IfcModel.Open(reader);
    }

    private static double[] ReadPair(StepEntity entity) => entity.GetRaw(0)!.Trim('(', ')').Split(',')
        .Select(token => double.Parse(token, CultureInfo.InvariantCulture)).ToArray();
}
