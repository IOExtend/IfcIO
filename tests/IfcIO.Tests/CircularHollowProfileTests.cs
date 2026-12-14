using IfcIO.Geometry;
using IfcIO.Schema;
using IfcIO.Validation;
using Xunit;

namespace IfcIO.Tests;

public class CircularHollowProfileTests
{
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Tube_RoundTripsWithAnOpenBoreAndExactQuantities(IfcSchema schema)
    {
        var model = IfcModel.Create("Pipe", schema);
        var position = new IfcVector3(2, -5, 0);
        var element = model.AddExtrudedRectangle("Pipe", 6, 6, 4);
        element.Solid!.Profile = new IfcCircleHollowProfileDef(3, 0.5, position, "Tube", Math.PI / 4);

        string step = model.ToStepString();
        Assert.Contains("IFCCIRCLEHOLLOWPROFILEDEF", step);
        var actual = Assert.Single(IfcModel.Open(new StringReader(step)).AllElements);
        var profile = Assert.IsType<IfcCircleHollowProfileDef>(actual.Solid?.Profile);
        Assert.Equal("Tube", profile.ProfileName);
        Assert.Equal(position, profile.Position);
        Assert.Equal(3, profile.Radius);
        Assert.Equal(0.5, profile.WallThickness);
        Assert.Equal(Math.PI / 4, profile.RotationRadians, 12);
        Assert.Equal(2.75 * Math.PI, IfcQuantityCalculator.ComputeProfileArea(profile), 12);
        Assert.Equal(11 * Math.PI, IfcQuantityCalculator.ComputeProfilePerimeter(profile), 12);

        var mesh = Assert.IsType<IfcMesh>(actual.Mesh);
        Assert.Equal(512, mesh.TriangleCount);
        Assert.Equal(-1, mesh.BoundingBox.Min.X, 12);
        Assert.Equal(-8, mesh.BoundingBox.Min.Y, 12);
        Assert.Equal(5, mesh.BoundingBox.Max.X, 12);
        Assert.Equal(-2, mesh.BoundingBox.Max.Y, 12);
        Assert.Equal(0, mesh.BoundingBox.Min.Z, 12);
        Assert.Equal(4, mesh.BoundingBox.Max.Z, 12);

        var edges = new Dictionary<(int, int), (int Count, int Winding)>();
        double signedVolume = 0;
        var tris = mesh.Indices;
        for (int i = 0; i < tris.Count; i += 3)
        {
            int a = tris[i], b = tris[i + 1], c = tris[i + 2];
            CountEdge(a, b);
            CountEdge(b, c);
            CountEdge(c, a);
            signedVolume += IfcVector3.Dot(mesh.Vertices[a], IfcVector3.Cross(mesh.Vertices[b], mesh.Vertices[c])) / 6;
        }
        Assert.All(edges.Values, edge => Assert.Equal((2, 0), edge));
        // The polygonal ring has the exact area of two regular polygons, not of a solid disk.
        double chordVolume = 4 * 0.5 * 64 * (9 - 6.25) * Math.Sin(Math.Tau / 64);
        Assert.Equal(chordVolume, signedVolume, 10);
        Assert.InRange(IfcQuantityCalculator.ComputeMeshVolume(actual.Solid!.ToMesh(512)), 11 * Math.PI - 0.001, 11 * Math.PI);

        void CountEdge(int from, int to)
        {
            var k = (Math.Min(from, to), Math.Max(from, to));
            var (count, winding) = edges.GetValueOrDefault(k);
            edges[k] = (count + 1, winding + (from < to ? 1 : -1));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(double.NaN)]
    public void InvalidWallThickness_IsReportedAndNeverWrittenAsASolidDisk(double wall)
    {
        var model = IfcModel.Create("Invalid tube", IfcSchema.Ifc4);
        var element = model.AddExtrudedRectangle("Pipe", 6, 6, 4);
        element.Solid!.Profile = new IfcCircleHollowProfileDef(3, wall);
        Assert.Equal(0, element.Solid.ToMesh().TriangleCount);
        Assert.Contains(IfcValidator.Validate(model).Issues, issue => issue.RuleId == "IFC_PROFILE_DIMENSIONS");
        Assert.Throws<InvalidDataException>(() => model.ToStepString());
    }

    [Fact]
    public void HollowRevolution_IsNotSilentlyConvertedToASolidProfile()
    {
        var profile = new IfcCircleHollowProfileDef(3, 0.5);
        Assert.Throws<NotSupportedException>(() => new IfcRevolvedAreaSolid(profile).ToMesh());

        var model = IfcModel.Create("Tube revolution", IfcSchema.Ifc4);
        model.AddRevolvedSolid("Revolution", profile);
        var validation = IfcValidator.Validate(model);

        Assert.Contains(validation.Errors, issue => issue.RuleId == "IFC_REVOLVED_PROFILE");
        Assert.Throws<NotSupportedException>(() => model.ToStepString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InvalidProfileTypeOrPlacement_SkipsTheWholeExtrusion(bool invalidType)
    {
        var model = IfcModel.Create("Invalid tube", IfcSchema.Ifc4);
        var pipe = model.AddExtrudedRectangle("Pipe", 6, 6, 4);
        pipe.Solid!.Profile = new IfcCircleHollowProfileDef(3, 0.5, new IfcVector3(3, 5, 0), "Tube");
        string step = model.ToStepString();
        string invalid = invalidType
            ? step.Replace("IFCCIRCLEHOLLOWPROFILEDEF(.AREA.,", "IFCCIRCLEHOLLOWPROFILEDEF(.CURVE.,", StringComparison.Ordinal)
            : System.Text.RegularExpressions.Regex.Replace(step,
                @"(IFCCIRCLEHOLLOWPROFILEDEF\(\.AREA\.,'Tube',)#\d+", "${1}#999999");
        Assert.NotEqual(step, invalid);

        var imported = IfcModel.Open(new StringReader(invalid));

        Assert.Null(Assert.Single(imported.AllElements).Mesh);
        Assert.Equal("IFCCIRCLEHOLLOWPROFILEDEF", Assert.Single(imported.RepresentationImportWarnings).SweptProfileType);
    }
}
