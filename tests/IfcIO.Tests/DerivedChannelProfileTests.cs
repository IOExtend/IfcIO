using System.Text.RegularExpressions;
using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Schema;
using IfcIO.Validation;
using Xunit;

namespace IfcIO.Tests;

public class DerivedChannelProfileTests
{
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "(0.,5.)")]
    [InlineData(IfcSchema.Ifc4, "(0.,5.)")]
    [InlineData(IfcSchema.Ifc2x3, "(-1.,1.E-13)")]
    [InlineData(IfcSchema.Ifc4, "(-1.,1.E-13)")]
    public void DerivedChannel_MirrorsTheAlreadyPlacedParentAndPreservesItsBodyOnWrite(IfcSchema schema, string axis2)
    {
        string step = ModelWithDerivedChannel(schema, "IFCCARTESIANTRANSFORMATIONOPERATOR2D(#90003,#90004,#90002,2.)")
            .Replace("#90004=IFCDIRECTION((0.,5.));", $"#90004=IFCDIRECTION({axis2});", StringComparison.Ordinal);
        var model = IfcModel.Open(new StringReader(step));

        Assert.Empty(model.RepresentationImportWarnings);
        var element = Assert.Single(model.AllElements);
        var profile = Assert.IsType<IfcArbitraryClosedProfileDef>(element.Solid?.Profile);
        Assert.Equal("Derived channel", profile.ProfileName);
        var mesh = Assert.IsType<IfcMesh>(element.Mesh);
        Assert.Equal(new IfcVector3(13, 31, 40), mesh.BoundingBox.Min);
        Assert.Equal(new IfcVector3(33, 39, 43), mesh.BoundingBox.Max);
        Assert.Contains(new IfcVector3(15, 33, 40), mesh.Vertices);
        Assert.Contains(new IfcVector3(31, 33, 40), mesh.Vertices);
        Assert.Equal(192, IfcQuantityCalculator.ComputeMeshVolume(mesh), 10);

        string exported = model.ToStepString();
        Assert.DoesNotContain("IFCDERIVEDPROFILEDEF", exported);
        Assert.Contains("IFCARBITRARYCLOSEDPROFILEDEF", exported);
        var roundTrip = Assert.IsType<IfcMesh>(Assert.Single(IfcModel.Open(new StringReader(exported)).AllElements).Mesh);
        Assert.Equal(mesh.Vertices, roundTrip.Vertices);
        Assert.Equal(mesh.Indices, roundTrip.Indices);
    }

    [Fact]
    public void DerivedChannel_UsesAxis2WithoutAxis1AndSupportsUnequalScales()
    {
        string step = ModelWithDerivedChannel(IfcSchema.Ifc4,
            "IFCCARTESIANTRANSFORMATIONOPERATOR2DNONUNIFORM($,#90005,#90002,2.,3.)");
        var model = IfcModel.Open(new StringReader(step));

        Assert.Empty(model.RepresentationImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(Assert.Single(model.AllElements).Mesh);
        Assert.Equal(new IfcVector3(30, 35, 40), mesh.BoundingBox.Min);
        Assert.Equal(new IfcVector3(42, 55, 43), mesh.BoundingBox.Max);
        Assert.Equal(288, IfcQuantityCalculator.ComputeMeshVolume(mesh), 10);
    }

    [Theory]
    [InlineData("IFCCARTESIANTRANSFORMATIONOPERATOR2D(#90003,#99999,#90002,$)", 90000, 0)]
    [InlineData("IFCCARTESIANTRANSFORMATIONOPERATOR2D(#90003,#90004,#90002,0.)", 90000, 0)]
    [InlineData("IFCCARTESIANTRANSFORMATIONOPERATOR2D(#90003,#90004,#90002,$)", 90001, 0)]
    [InlineData("IFCCARTESIANTRANSFORMATIONOPERATOR2D(#90003,#90004,#90002,$)", 90000, 0.5)]
    public void DerivedChannel_ReportsInvalidOrUnsupportedDefinitions(string operation, int parentId, double fillet)
    {
        string step = ModelWithDerivedChannel(IfcSchema.Ifc4, operation, parentId, fillet);
        var model = IfcModel.Open(new StringReader(step));

        Assert.Null(Assert.Single(model.AllElements).Mesh);
        Assert.Contains(model.RepresentationImportWarnings, w => w.ToString().Contains("IFCDERIVEDPROFILEDEF"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MirroredChannel_ReflectsParentPositionAndRotation(bool ifc4x3)
    {
        string step = MirroredChannelStep(IfcSchema.Ifc4);
        if (ifc4x3)
            step = step.Replace("FILE_SCHEMA(('IFC4'));", "FILE_SCHEMA(('IFC4X3_ADD2'));", StringComparison.Ordinal);
        var model = IfcModel.Open(new StringReader(step));

        var element = Assert.Single(model.AllElements);
        Assert.Empty(model.RepresentationImportWarnings);
        Assert.Equal(ifc4x3 ? IfcSchema.Ifc4x3 : IfcSchema.Ifc4, model.Schema);
        var mesh = Assert.IsType<IfcMesh>(element.Mesh);
        GeometryItemFile.AssertBox(mesh, new(13, 25, 40), new(23, 29, 43));
        Assert.Contains(mesh.Vertices, p => (p - new IfcVector3(14, 26, 40)).Length < 1e-9);
        Assert.Equal(48, GeometryItemFile.SignedVolume(mesh), 9);
        Assert.Equal(28, mesh.TriangleCount);
        GeometryItemFile.AssertClosed(mesh);
        if (ifc4x3) return;

        Assert.IsType<IfcArbitraryClosedProfileDef>(element.Solid?.Profile);
        string exported = model.ToStepString();
        Assert.DoesNotContain("IFCMIRROREDPROFILEDEF", exported);
        Assert.Contains("IFCARBITRARYCLOSEDPROFILEDEF", exported);
        var roundTrip = Assert.IsType<IfcMesh>(Assert.Single(IfcModel.Open(new StringReader(exported)).AllElements).Mesh);
        Assert.Equal(mesh.Vertices, roundTrip.Vertices);
        Assert.Equal(mesh.Indices, roundTrip.Indices);
    }

    [Theory]
    [InlineData(",*,$)", ",$,$)")]
    [InlineData(",*,$)", ",#90006,$)")]
    [InlineData(",*,$)", ",*,$,$)")]
    [InlineData(".AREA.,'Derived channel'", ".CURVE.,'Derived channel'")]
    [InlineData("IFCUSHAPEPROFILEDEF", "IFCRECTANGLEPROFILEDEF")]
    [InlineData("IFCEXTRUDEDAREASOLID(", "IFCREVOLVEDAREASOLID(")]
    public void InvalidOrUnsupportedMirroredChannel_IsNotImported(string original, string replacement)
    {
        var model = IfcModel.Open(new StringReader(MirroredChannelStep(IfcSchema.Ifc4)
            .Replace(original, replacement, StringComparison.Ordinal)));
        Assert.Null(Assert.Single(model.AllElements).Mesh);
        Assert.Contains(model.RepresentationImportWarnings, w => w.SweptProfileType == "IFCMIRROREDPROFILEDEF");
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 0.0)]
    [InlineData(IfcSchema.Ifc4, 0.25)]
    public void MirroredChannel_RejectsUnsupportedSchemaOrFillet(IfcSchema schema, double fillet)
    {
        var model = IfcModel.Open(new StringReader(MirroredChannelStep(schema, fillet)));
        Assert.Null(Assert.Single(model.AllElements).Mesh);
        Assert.Contains(model.RepresentationImportWarnings, w => w.SweptProfileType == "IFCMIRROREDPROFILEDEF");
    }

    private static string MirroredChannelStep(IfcSchema schema, double fillet = 0) =>
        ModelWithDerivedChannel(schema, "IFCCARTESIANTRANSFORMATIONOPERATOR2D(#90003,#90004,#90002,1.)", fillet: fillet)
            .Replace("IFCDERIVEDPROFILEDEF", "IFCMIRROREDPROFILEDEF", StringComparison.Ordinal)
            .Replace(",#90006,$)", ",*,$)", StringComparison.Ordinal);

    private static string ModelWithDerivedChannel(IfcSchema schema, string operation, int parentId = 90000, double fillet = 0)
    {
        var model = IfcModel.Create("Derived channel", schema);
        var element = model.AddExtrudedRectangle("Channel", 1, 1, 3, position: new(20, 30, 40));
        element.Solid!.Profile = new IfcUShapeProfileDef(10, 4, 1, 1, fillet, position: new(2, -5, 0), name: "Parent channel")
        {
            RotationRadians = Math.PI / 2,
        };
        string step = model.ToStepString();
        int id = Assert.Single(StepReader.Read(new StringReader(step)).OfType("IFCUSHAPEPROFILEDEF")).Id;
        step = Regex.Replace(step, $@"(IFCEXTRUDEDAREASOLID\(\s*)#{id},", "${1}#90001,");
        if (parentId == 90000) parentId = id;
        return step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
            #90001=IFCDERIVEDPROFILEDEF(.AREA.,'Derived channel',#{parentId},#90006,$);
            #90002=IFCCARTESIANPOINT((7.,11.));
            #90003=IFCDIRECTION((-2.,0.));
            #90004=IFCDIRECTION((0.,5.));
            #90005=IFCDIRECTION((-5.,0.));
            #90006={operation};

            """);
    }
}
