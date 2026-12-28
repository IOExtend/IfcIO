using IfcIO.Geometry;
using Xunit;

namespace IfcIO.Tests;

public class IndexedProfileImportTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Open_ExtrudesIndexedLinearProfileInCurveOrder(bool explicitSegments)
    {
        var model = IfcModel.Open(new StringReader(ProfileFixture(explicitSegments, "$")));
        AssertPrism(model);

        // Writing uses the existing arbitrary-profile IfcPolyline representation.
        string saved = model.ToStepString();
        Assert.Contains("IFCARBITRARYCLOSEDPROFILEDEF", saved);
        Assert.Contains("IFCPOLYLINE", saved);
        AssertPrism(IfcModel.Open(new StringReader(saved)));
    }

    // A boundary whose last point does not repeat its first is closed by it, as IfcOpenShell reads it. The last case
    // closes on a separate point at the first point's coordinates.
    [Theory]
    [InlineData(false, "$", "((3.,5.),(7.,5.),(8.,7.),(7.,9.),(3.,9.))")]
    [InlineData(true, "(IFCLINEINDEX((2,4,1)),IFCLINEINDEX((1,5,3)))", null)]
    [InlineData(true, "(IFCLINEINDEX((1,2,3,4,5,6)))", "((3.,5.),(7.,5.),(8.,7.),(7.,9.),(3.,9.),(3.,5.))")]
    public void Open_ExtrudesAnOpenIndexedBoundaryAsClosed(bool explicitSegments, string segments, string? points)
    {
        var model = IfcModel.Open(new StringReader(ProfileFixture(explicitSegments, segments, points)));
        Assert.Empty(model.SkippedRepresentationItems);
        AssertPrism(model);
        AssertPrism(IfcModel.Open(new StringReader(model.ToStepString())));
    }

    [Theory]
    [InlineData("$", "((0.,0.),(4.,0.),(0.,4.),(5.,4.))")]
    [InlineData("(IFCLINEINDEX((1,2,3,4)))", "((0.,0.),(4.,0.),(0.,4.),(5.,4.))")]
    [InlineData("$", "((0.,0.),(2.,0.),(4.,0.))")]
    public void Open_SkipsAnIndexedBoundaryThatCannotBeClosedIntoASimpleArea(string segments, string points)
    {
        var model = IfcModel.Open(new StringReader(ProfileFixture(false, segments, points)));
        var element = Assert.Single(model.AllElements);
        Assert.Null(element.Solid);
        Assert.Null(element.Mesh);
        Assert.Equal("IFCEXTRUDEDAREASOLID", Assert.Single(model.SkippedRepresentationItems).ItemType);
        Assert.DoesNotContain("IFCEXTRUDEDAREASOLID", model.ToStepString());
    }

    [Fact]
    public void Open_DoesNotReplaceAnIndexedArcWithAChord()
    {
        const string segments = "(IFCLINEINDEX((2,4)),IFCARCINDEX((4,1,5)),IFCLINEINDEX((5,3,2)))";
        var model = IfcModel.Open(new StringReader(ProfileFixture(true, segments)));
        var element = Assert.Single(model.AllElements);
        Assert.Null(element.Solid);
        Assert.Null(element.Mesh);
    }

    [Fact]
    public void Open_TriangulatesAConcaveIndexedQuadrilateralInsideItsBoundary()
    {
        var model = IfcModel.Open(new StringReader(ProfileFixture(false, "$",
            "((0.,0.),(1.,1.),(4.,0.),(0.,4.),(0.,0.))")));
        var mesh = Assert.IsType<IfcMesh>(Assert.Single(model.AllElements).Mesh);

        double capArea = 0;
        int capTriangles = 0;
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]];
            var b = mesh.Vertices[mesh.Indices[i + 1]];
            var c = mesh.Vertices[mesh.Indices[i + 2]];
            if (a.Z != 36 || b.Z != 36 || c.Z != 36) continue;

            double area = IfcVector3.Cross(b - a, c - a).Z / 2;
            Assert.True(area > 0);
            capArea += area;
            capTriangles++;
        }

        Assert.Equal(2, capTriangles);
        Assert.Equal(6, capArea, 10);
    }

    [Fact]
    public void Save_PreservesSubMicrometreIndexedProfileCoordinates()
    {
        var model = IfcModel.Open(new StringReader(ProfileFixture(false, "$",
            "((0.,0.),(1.,0.),(1.,4.E-7),(0.,4.E-7),(0.,0.))")));
        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        var profile = Assert.IsType<IfcArbitraryClosedProfileDef>(Assert.Single(reopened.AllElements).Solid?.Profile);

        Assert.Equal(4e-7, IfcQuantityCalculator.ComputeProfileArea(profile), 12);
    }

    private static void AssertPrism(IfcModel model)
    {
        var element = Assert.Single(model.AllElements);
        var profile = Assert.IsType<IfcArbitraryClosedProfileDef>(element.Solid?.Profile);
        Assert.Equal("Offset pentagon", profile.ProfileName);
        Assert.Equal(18, IfcQuantityCalculator.ComputeProfileArea(profile), 10);
        var mesh = Assert.IsType<IfcMesh>(element.Mesh);
        Assert.Equal(10, mesh.Vertices.Count);
        Assert.Equal(16, mesh.TriangleCount);
        Assert.Equal(new IfcVector3(13, 25, 30), mesh.BoundingBox.Min);
        Assert.Equal(new IfcVector3(18, 29, 36), mesh.BoundingBox.Max);
        double signedVolume = 0;
        var origin = mesh.BoundingBox.Min;
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]] - origin;
            var b = mesh.Vertices[mesh.Indices[i + 1]] - origin;
            var c = mesh.Vertices[mesh.Indices[i + 2]] - origin;
            signedVolume += IfcVector3.Dot(a, IfcVector3.Cross(b, c)) / 6;
        }
        Assert.Equal(108, signedVolume, 10);
    }

    private static string ProfileFixture(bool explicitSegments, string segments, string? points = null)
    {
        // Explicit segments share a joint index, visit a shuffled list, and skip a distant unused point.
        points ??= explicitSegments ? "((8.,7.),(3.,5.),(3.,9.),(7.,5.),(7.,9.),(90.,80.))"
            : "((3.,5.),(7.,5.),(8.,7.),(7.,9.),(3.,9.),(3.,5.))";
        if (explicitSegments && segments == "$")
            segments = "(IFCLINEINDEX((2,4,1)),IFCLINEINDEX((1,5,3,2)))";
        return $"""
            ISO-10303-21;
            HEADER;
            FILE_DESCRIPTION(('ViewDefinition [DesignTransferView]'),'2;1');
            FILE_NAME('indexed-profile.ifc','2026-01-01T00:00:00',(''),(''),'','','');
            FILE_SCHEMA(('IFC4'));
            ENDSEC;
            DATA;
            #1=IFCPROJECT('0YvctVUKr0kugbFTf53O9L',$,'Indexed profile',$,$,$,$,(#4),#2);
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #4=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-05,#5,$);
            #5=IFCAXIS2PLACEMENT3D(#6,$,$);
            #6=IFCCARTESIANPOINT((0.,0.,0.));
            #7=IFCLOCALPLACEMENT($,#5);
            #8=IFCAXIS2PLACEMENT3D(#9,$,$);
            #9=IFCCARTESIANPOINT((10.,20.,30.));
            #10=IFCDIRECTION((0.,0.,1.));
            #11=IFCCARTESIANPOINTLIST2D({points});
            #12=IFCINDEXEDPOLYCURVE(#11,{segments},.F.);
            #13=IFCARBITRARYCLOSEDPROFILEDEF(.AREA.,'Offset pentagon',#12);
            #14=IFCEXTRUDEDAREASOLID(#13,#8,#10,6.);
            #15=IFCSHAPEREPRESENTATION(#4,'Body','SweptSolid',(#14));
            #16=IFCPRODUCTDEFINITIONSHAPE($,$,(#15));
            #17=IFCBUILDINGELEMENTPROXY('1YvctVUKr0kugbFTf53O9L',$,'Prism',$,$,#7,#16,$,.NOTDEFINED.);
            ENDSEC;
            END-ISO-10303-21;
            """;
    }
}
