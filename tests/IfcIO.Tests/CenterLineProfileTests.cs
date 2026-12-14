using System.Text.RegularExpressions;
using IfcIO.Geometry;
using IfcIO.Schema;
using IfcIO.Validation;
using Xunit;

namespace IfcIO.Tests;

public class CenterLineProfileTests
{
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void BentCenterline_RoundTripsAndKeepsTheInsideCorner(IfcSchema schema)
    {
        var model = IfcModel.Create("Bent plate", schema);
        var element = model.AddExtrudedRectangle("Plate", 1, 1, 3, position: new(20, 29, 4));
        element.Solid!.Profile = BentPlate();

        string step = model.ToStepString();
        Assert.Contains("IFCCENTERLINEPROFILEDEF(.AREA.,'Bent strip',", step, StringComparison.Ordinal);
        var opened = IfcModel.Open(new StringReader(step));
        Assert.Empty(opened.RepresentationImportWarnings);
        var actual = Assert.Single(opened.AllElements);
        var profile = Assert.IsType<IfcCenterLineProfileDef>(actual.Solid?.Profile);
        Assert.Equal(BentPlate().CurvePoints, profile.CurvePoints);
        Assert.Equal(2, profile.Thickness);
        Assert.Equal(14, IfcQuantityCalculator.ComputeProfileArea(profile), 10);
        Assert.Equal(18, IfcQuantityCalculator.ComputeProfilePerimeter(profile), 10);

        var mesh = Assert.IsType<IfcMesh>(actual.Mesh);
        Assert.Equal(new IfcVector3(20, 28, 4), mesh.BoundingBox.Min);
        Assert.Equal(new IfcVector3(25, 32, 7), mesh.BoundingBox.Max);
        Assert.Contains(new IfcVector3(23, 30, 4), mesh.Vertices);
        Assert.Contains(new IfcVector3(25, 28, 4), mesh.Vertices);
        Assert.Equal(20, mesh.TriangleCount);
        Assert.Equal(42, IfcQuantityCalculator.ComputeMeshVolume(mesh), 10);
        Assert.Equal(82, IfcQuantityCalculator.ComputeMeshSurfaceArea(mesh), 10);
    }

    [Theory]
    [InlineData("IFCINDEXEDPOLYCURVE(#9000,$,.F.)", 0, true)]
    [InlineData("IFCINDEXEDPOLYCURVE(#9000,(IFCLINEINDEX((1,2)),IFCLINEINDEX((2,3))),.F.)", 0, true)]
    [InlineData("IFCINDEXEDPOLYCURVE(#9000,(IFCLINEINDEX((255,256,257))),.F.)", 254, true)]
    [InlineData("IFCINDEXEDPOLYCURVE(#9000,(IFCARCINDEX((1,2,3))),.F.)", 0, false)]
    [InlineData("IFCINDEXEDPOLYCURVE(#9000,(IFCLINEINDEX((1,2)),IFCLINEINDEX((3,1))),.F.)", 0, false)]
    [InlineData("IFCINDEXEDPOLYCURVE(#9000,$,.T.)", 0, false)]
    public void IndexedCenterline_OnlyImportsContinuousStraightSegments(string curve, int leadingUnusedPoints, bool expected)
    {
        var model = IfcModel.Create("Indexed bent plate", IfcSchema.Ifc4);
        model.AddExtrudedRectangle("Plate", 1, 1, 3).Solid!.Profile = BentPlate();
        string step = model.ToStepString();
        var profile = Regex.Match(step, @"IFCCENTERLINEPROFILEDEF\(\.AREA\.,'Bent strip',#(\d+),2\.\)");
        Assert.True(profile.Success);
        int curveId = int.Parse(profile.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        var record = Regex.Match(step, $@"#{curveId}=IFCPOLYLINE\([^\r\n;]+\);");
        Assert.True(record.Success);
        var unusedPoints = Enumerable.Range(0, leadingUnusedPoints)
            .Select(index => FormattableString.Invariant($"({index}.,100.)"));
        string points = string.Join(",", unusedPoints.Concat(["(0.,0.)", "(4.,0.)", "(4.,3.)"]));
        step = step.Replace(record.Value, $"#9000=IFCCARTESIANPOINTLIST2D(({points}));\n#{curveId}={curve};", StringComparison.Ordinal);
        var opened = IfcModel.Open(new StringReader(step));
        var element = Assert.Single(opened.AllElements);
        if (expected)
        {
            Assert.Empty(opened.RepresentationImportWarnings);
            var actual = Assert.IsType<IfcCenterLineProfileDef>(element.Solid?.Profile);
            Assert.Equal(BentPlate().CurvePoints, actual.CurvePoints);
            Assert.Contains("IFCPOLYLINE", opened.ToStepString(), StringComparison.Ordinal);
            Assert.Equal(42, IfcQuantityCalculator.ComputeMeshVolume(Assert.IsType<IfcMesh>(element.Mesh)), 10);
        }
        else
        {
            Assert.Null(element.Mesh);
            Assert.Equal("IFCEXTRUDEDAREASOLID", Assert.Single(opened.RepresentationImportWarnings).ItemType);
        }
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 2)]
    [InlineData(2, 2)]
    [InlineData(3, 6)]
    [InlineData(4, 1)]
    public void InvalidCenterline_IsNotWritten(int kind, double thickness)
    {
        IfcVector3[] points = kind switch
        {
            1 => [new(0, 0, 0), new(4, 0, 0), new(0, 0, 0)],
            2 => [new(0, 0, 0), new(4, 4, 0), new(0, 4, 0), new(4, 0, 0)],
            4 => [new(0, 0, 0), new(4, 0, 0), new(2, 0, 0)],
            _ => [new(0, 0, 0), new(4, 0, 0), new(4, 3, 0)],
        };
        var model = IfcModel.Create("Invalid bent plate", IfcSchema.Ifc4);
        var strip = new IfcCenterLineProfileDef(points, thickness);
        model.AddExtrudedRectangle("Plate", 1, 1, 3).Solid!.Profile = strip;
        Assert.Empty(strip.GetBoundaryPoints());
        Assert.Contains(IfcValidator.Validate(model).Issues, issue => issue.RuleId == "IFC_PROFILE_SECTION");
        Assert.Throws<InvalidDataException>(() => model.ToStepString());
    }

    private static IfcCenterLineProfileDef BentPlate() => new(
        [new(0, 0, 0), new(4, 0, 0), new(4, 3, 0)], 2, "Bent strip");
}
