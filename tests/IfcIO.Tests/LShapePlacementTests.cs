using System.Text.RegularExpressions;
using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class LShapePlacementTests
{
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Open_PlacesTheAngleAroundItsBoundingBoxCentre(IfcSchema schema)
    {
        // IFC places a parameterized L-section with its bounding-box centre on the profile position.
        string step = WriteAngle(schema, new IfcLShapeProfileDef(10, 6, 1, name: "L"));
        step = Regex.Replace(step, @"IFCLSHAPEPROFILEDEF\(\.AREA\.,'L',(?:\$|#\d+),",
            "IFCLSHAPEPROFILEDEF(.AREA.,'L',#900001,");
        step = AddEntities(step,
            "#900001=IFCAXIS2PLACEMENT2D(#900002,$);",
            "#900002=IFCCARTESIANPOINT((0.,0.));");

        var element = Assert.Single(IfcModel.Open(new StringReader(step)).AllElements);
        var profile = Assert.IsType<IfcLShapeProfileDef>(element.Solid?.Profile);
        Assert.Equal(new IfcVector3(-3, -5, 0), profile.Position);
        var mesh = Assert.IsType<IfcMesh>(element.Mesh);
        Assert.Equal(new IfcVector3(-3, -5, 0), mesh.BoundingBox.Min);
        Assert.Equal(new IfcVector3(3, 5, 2), mesh.BoundingBox.Max);
        Assert.Contains(new IfcVector3(-2, -4, 0), mesh.Vertices);
        Assert.Equal(30, IfcQuantityCalculator.ComputeMeshVolume(mesh), 10);
    }

    [Fact]
    public void Open_RotatesTheAngleAboutItsBoundingBoxCentre()
    {
        string step = WriteAngle(IfcSchema.Ifc4, new IfcLShapeProfileDef(10, 6, 1, name: "L"));
        step = Regex.Replace(step, @"IFCLSHAPEPROFILEDEF\(\.AREA\.,'L',(?:\$|#\d+),",
            "IFCLSHAPEPROFILEDEF(.AREA.,'L',#900001,");
        step = AddEntities(step,
            "#900001=IFCAXIS2PLACEMENT2D(#900002,#900003);",
            "#900002=IFCCARTESIANPOINT((1.,2.));",
            "#900003=IFCDIRECTION((0.,1.));");

        var element = Assert.Single(IfcModel.Open(new StringReader(step)).AllElements);
        var mesh = Assert.IsType<IfcMesh>(element.Mesh);
        Assert.Equal(-4, mesh.BoundingBox.Min.X, 12);
        Assert.Equal(-1, mesh.BoundingBox.Min.Y, 12);
        Assert.Equal(6, mesh.BoundingBox.Max.X, 12);
        Assert.Equal(5, mesh.BoundingBox.Max.Y, 12);
        // The outer corner, 3 left of and 5 below the centre (1,2), turns a quarter to (6,-1).
        Assert.Contains(mesh.Vertices, v => Math.Abs(v.X - 6) < 1e-12 && Math.Abs(v.Y + 1) < 1e-12);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_WritesTheBoundingBoxCentreAndKeepsTheCorner(IfcSchema schema)
    {
        var profile = new IfcLShapeProfileDef(10, 6, 1, position: new(2, -5, 0), name: "L");
        string step = WriteAngle(schema, profile);

        var file = StepReader.Read(new StringReader(step));
        var angle = Assert.Single(file.OfType("IFCLSHAPEPROFILEDEF"));
        var placement = file.Find(angle.GetRef(2));
        Assert.Equal("(5.,0.)", file.Find(placement?.GetRef(0))?.GetRaw(0));

        var element = Assert.Single(IfcModel.Open(new StringReader(step)).AllElements);
        var actual = Assert.IsType<IfcLShapeProfileDef>(element.Solid?.Profile);
        Assert.Equal(profile.Position, actual.Position);
        var mesh = Assert.IsType<IfcMesh>(element.Mesh);
        Assert.Equal(new IfcVector3(2, -5, 0), mesh.BoundingBox.Min);
        Assert.Equal(new IfcVector3(8, 5, 2), mesh.BoundingBox.Max);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_PreservesFullDimensionsAndOuterCorner(IfcSchema schema)
    {
        var profile = new IfcLShapeProfileDef(10.0000004, 6.0000004, 1.0000001, position: new(2, -5, 0));
        string step = WriteAngle(schema, profile);
        var element = Assert.Single(IfcModel.Open(new StringReader(step)).AllElements);
        var actual = Assert.IsType<IfcLShapeProfileDef>(element.Solid?.Profile);
        Assert.Equal(profile.Depth, actual.Depth);
        Assert.Equal(profile.Width, actual.Width);
        Assert.Equal(profile.Thickness, actual.Thickness);
        Assert.Equal(profile.Position.X, actual.Position.X, 14);
        Assert.Equal(profile.Position.Y, actual.Position.Y, 14);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void LegacyRead_PreservesOldCornerAndWritesAStandardPlacement(IfcSchema schema)
    {
        string step = WriteAngle(schema, new IfcLShapeProfileDef(10, 6, 1, name: "L"));
        step = Regex.Replace(step, @"IFCLSHAPEPROFILEDEF\(\.AREA\.,'L',(?:\$|#\d+),",
            "IFCLSHAPEPROFILEDEF(.AREA.,'L',#900001,");
        step = AddEntities(step,
            "#900001=IFCAXIS2PLACEMENT2D(#900002,$);",
            "#900002=IFCCARTESIANPOINT((2.,-5.));");

        var standard = IfcModel.Open(new StringReader(step));
        var original = Assert.IsType<IfcMesh>(Assert.Single(standard.AllElements).Mesh);
        Assert.Equal(new IfcVector3(-1, -10, 0), original.BoundingBox.Min);

        var legacy = IfcModel.Open(new StringReader(step), modelName: null,
            options: new IfcReadOptions { LegacyIfcIoLShapePositionIsCorner = true });
        var mesh = Assert.IsType<IfcMesh>(Assert.Single(legacy.AllElements).Mesh);
        Assert.Equal(new IfcVector3(2, -5, 0), mesh.BoundingBox.Min);
        Assert.Equal(new IfcVector3(8, 5, 2), mesh.BoundingBox.Max);

        var migrated = IfcModel.Open(new StringReader(legacy.ToStepString()));
        Assert.Empty(migrated.RepresentationImportWarnings);
        var repaired = Assert.IsType<IfcMesh>(Assert.Single(migrated.AllElements).Mesh);
        Assert.Equal(mesh.Vertices, repaired.Vertices);
    }

    private static string WriteAngle(IfcSchema schema, IfcLShapeProfileDef profile)
    {
        var model = IfcModel.Create("Angle placement", schema);
        model.AddExtrudedRectangle("Angle", 1, 1, 2).Solid!.Profile = profile;
        return model.ToStepString();
    }

    private static string AddEntities(string step, params string[] entities)
    {
        int end = step.LastIndexOf("ENDSEC;", StringComparison.Ordinal);
        return step.Insert(end, string.Join("\n", entities) + "\n");
    }
}
