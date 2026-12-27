using IfcIO.Geometry;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class LShapeFilletTests
{
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void FilletedAngle_RoundTripsAndMeshesRootRadius(IfcSchema schema)
    {
        var model = IfcModel.Create("Filleted angle", schema);
        var corner = new IfcVector3(20, -30, 0);
        var element = model.AddExtrudedRectangle("Angle", 1, 1, 1000);
        element.Solid!.Profile = new IfcLShapeProfileDef(150, 100, 10, 12, corner, "L100x150");
        var restored = Assert.Single(IfcModel.Open(new StringReader(model.ToStepString())).AllElements);
        var section = Assert.IsType<IfcLShapeProfileDef>(restored.Solid!.Profile);
        Assert.Equal(12, section.FilletRadius);
        Assert.Equal(corner, section.Position);
        double area = 10 * (150 + 100 - 10) + (1 - Math.PI / 4) * 144;
        double perimeter = 2 * (150 + 100) - (2 - Math.PI / 2) * 12;
        Assert.Equal(area, IfcQuantityCalculator.ComputeProfileArea(section), 9);
        Assert.Equal(perimeter, IfcQuantityCalculator.ComputeProfilePerimeter(section), 9);
        var mesh = restored.Solid.ToMesh(512);
        GeometryItemFile.AssertClosed(mesh);
        Assert.Equal(corner, mesh.BoundingBox.Min);
        Assert.Equal(new IfcVector3(120, 120, 1000), mesh.BoundingBox.Max);
        Assert.True(mesh.TriangleCount > 20);
        Assert.InRange(GeometryItemFile.SignedVolume(mesh), area * 1000, area * 1000 + 3);
    }

    [Theory]
    [InlineData(0.2, 0.3, 0.15)]
    [InlineData(0.3, 0.2, 0.15)]
    [InlineData(0.3, 0.3, 0.25)]
    public void MaximumRadius_DoesNotDuplicateVertices(double width, double depth, double radius)
    {
        var section = new IfcLShapeProfileDef(depth, width, 0.05, radius);
        double area = 0.05 * (width + depth - 0.05) + (1 - Math.PI / 4) * radius * radius;
        Assert.Equal(area, IfcQuantityCalculator.ComputeProfileArea(section), 10);
        var vertices = section.GetBoundaryPoints(32);
        Assert.True(vertices.Count > 6);
        for (int i = 0; i < vertices.Count; i++)
            Assert.True((vertices[i] - vertices[(i + 1) % vertices.Count]).Length > 1e-8);
        var mesh = new IfcExtrudedAreaSolid(section, 1).ToMesh(32);
        GeometryItemFile.AssertClosed(mesh);
        Assert.Equal(4 * vertices.Count - 4, mesh.TriangleCount);
        Assert.InRange(GeometryItemFile.SignedVolume(mesh), area, area + 0.01 * radius * radius);
    }

    [Theory]
    [InlineData(false, 6400000, 1.4999999999)]
    [InlineData(true, 6400000, 1.4999999999)]
    [InlineData(false, 6400000, 1.49999999)]
    [InlineData(true, 6400000, 1.49999999)]
    [InlineData(false, 0, 1.4999999999)]
    [InlineData(true, 0, 1.4999999999)]
    public void NearTangentOrdinaryAngleHasNoDegenerateTriangles(bool composite, double x, double radius)
    {
        var body = new StepBody();
        int profile = body.Add($"IFCLSHAPEPROFILEDEF(.AREA.,$,$,3.,2.,0.5,{StepBody.Real(radius)},$,$)");
        if (composite)
        {
            int siblingPosition = body.Add($"IFCAXIS2PLACEMENT2D(#{body.Point(0, 5)},$)");
            int sibling = body.Add($"IFCRECTANGLEPROFILEDEF(.AREA.,$,#{siblingPosition},2.,2.)");
            profile = body.Add($"IFCCOMPOSITEPROFILEDEF(.AREA.,$,(#{profile},#{sibling}),$)");
        }
        int sweep = body.Add($"IFCEXTRUDEDAREASOLID(#{profile},#6,#{body.Direction(0, 0, 1)},3.)");
        int placement = body.Axis(new(x, 0, 0), IfcVector3.UnitZ);
        var model = GeometryItemFile.OpenPlaced("IFC4", body, "SweptSolid", placement, sweep);
        Check(model);
        using var reader = new StringReader(model.ToStepString());
        Check(IfcModel.Open(reader));

        void Check(IfcModel result)
        {
            Assert.Empty(result.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(GeometryItemFile.Mesh(result));
            GeometryItemFile.AssertBox(mesh, new(x - 1, -1.5, 0), new(x + 1, composite ? 6 : 1.5, 3));
            GeometryItemFile.AssertClosed(mesh);
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                var a = mesh.Vertices[mesh.Indices[i]];
                var b = mesh.Vertices[mesh.Indices[i + 1]];
                var c = mesh.Vertices[mesh.Indices[i + 2]];
                Assert.NotEqual(IfcVector3.Zero, IfcVector3.Cross(b - a, c - a));
            }
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(100)]
    public void UnfittingRadius_ReportedAndRoundTripsWithSharpCorners(double radius)
    {
        var model = IfcModel.Create("Invalid angle", IfcSchema.Ifc4);
        model.AddExtrudedRectangle("Angle", 1, 1, 1).Solid!.Profile = new IfcLShapeProfileDef(150, 100, 10, radius);
        for (int pass = 0; pass < 2; pass++)
        {
            model = IfcModel.Open(new StringReader(model.ToStepString()));
            var element = Assert.Single(model.AllElements);
            var section = Assert.IsType<IfcLShapeProfileDef>(element.Solid!.Profile);
            Assert.Equal(radius, section.FilletRadius);
            Assert.Equal(20, element.Mesh!.TriangleCount);
            Assert.Equal(2400, IfcQuantityCalculator.ComputeProfileArea(section), 9);
            Assert.Contains("fillet radius", Assert.Single(model.GeometryImportWarnings));
            Assert.Contains(model.Validate().Issues, i => i.RuleId == "IFC_PROFILE_SECTION");
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 8.2e-14)]
    [InlineData(IfcSchema.Ifc4, 8.2e-14)]
    [InlineData(IfcSchema.Ifc4, 1e-14)]
    public void RoundingNoiseRadius_MeshesAsSharpCorner(IfcSchema schema, double radius)
    {
        var model = IfcModel.Create("Noise angle", schema);
        model.AddExtrudedRectangle("Angle", 1, 1, 1).Solid!.Profile = new IfcLShapeProfileDef(150, 100, 10, radius);
        var restoredModel = IfcModel.Open(new StringReader(model.ToStepString()));
        var restored = Assert.Single(restoredModel.AllElements);
        var section = Assert.IsType<IfcLShapeProfileDef>(restored.Solid!.Profile);
        Assert.Equal(radius, section.FilletRadius);
        Assert.Equal(6, section.GetBoundaryPoints().Count);
        Assert.Equal(20, restored.Mesh!.TriangleCount);
        Assert.Equal(2400, IfcQuantityCalculator.ComputeProfileArea(section), 9);
        Assert.Empty(restoredModel.GeometryImportWarnings);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void LimitingRadius_RoundTripsWithoutRoundingPastLimit(IfcSchema schema)
    {
        var model = IfcModel.Create("Limiting angle", schema);
        model.AddExtrudedRectangle("Angle", 1, 1, 1).Solid!.Profile =
            new IfcLShapeProfileDef(0.2032, 0.1524, 0.0079375, 0.1444625);
        var restoredModel = IfcModel.Open(new StringReader(model.ToStepString()));
        var section = Assert.IsType<IfcLShapeProfileDef>(Assert.Single(restoredModel.AllElements).Solid!.Profile);
        Assert.Equal(0.1444625, section.FilletRadius);
        Assert.Empty(restoredModel.GeometryImportWarnings);
        Assert.DoesNotContain(restoredModel.Validate().Issues, i => i.RuleId == "IFC_PROFILE_SECTION");
        Assert.True(section.GetBoundaryPoints().Count > 6);
        Assert.True(restoredModel.AllElements.Single().Mesh!.TriangleCount > 20);
    }

    [Fact]
    public void NonFiniteRadius_IsReportedAndOmittedOnSave()
    {
        var model = IfcModel.Create("Invalid angle", IfcSchema.Ifc4);
        var section = new IfcLShapeProfileDef(150, 100, 10, double.PositiveInfinity);
        model.AddExtrudedRectangle("Angle", 1, 1, 1).Solid!.Profile = section;
        Assert.Equal(6, section.GetBoundaryPoints().Count);
        Assert.Contains(model.Validate().Issues, i => i.RuleId == "IFC_PROFILE_SECTION");
        var restored = Assert.Single(IfcModel.Open(new StringReader(model.ToStepString())).AllElements);
        Assert.Null(Assert.IsType<IfcLShapeProfileDef>(restored.Solid!.Profile).FilletRadius);
    }
}
