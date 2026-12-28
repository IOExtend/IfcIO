using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Schema;
using Xunit;
using static IfcIO.Tests.GeometryItemFile;

namespace IfcIO.Tests;

public sealed class BrepWithVoidsTests
{
    // Corner loops of a box whose faces point outwards when read in this vertex order.
    private static readonly int[][] OutwardFaces =
        [[0, 3, 2, 1], [4, 5, 6, 7], [0, 1, 5, 4], [3, 7, 6, 2], [0, 4, 7, 3], [1, 2, 6, 5]];

    /// <summary>Writes the closed shell of an axis-aligned box and returns its id.</summary>
    private static int Shell(StepBody body, IfcVector3 min, IfcVector3 max, bool pointsOutwards)
    {
        var corners = new int[8];
        for (int i = 0; i < 8; i++)
            corners[i] = body.Point((i & 1) != ((i >> 1) & 1) ? max.X : min.X, (i & 2) != 0 ? max.Y : min.Y, i >= 4 ? max.Z : min.Z);

        var faces = new List<string>();
        foreach (var face in OutwardFaces)
        {
            var loop = pointsOutwards ? face : face.Reverse().ToArray();
            int polyLoop = body.Add($"IFCPOLYLOOP(({string.Join(",", loop.Select(c => "#" + corners[c]))}))");
            int bound = body.Add($"IFCFACEOUTERBOUND(#{polyLoop},.T.)");
            faces.Add("#" + body.Add($"IFCFACE((#{bound}))"));
        }
        return body.Add($"IFCCLOSEDSHELL(({string.Join(",", faces)}))");
    }

    private static IfcModel BoxWithCavity(string schema, bool voidPointsIntoCavity, bool secondVoid = false)
    {
        var body = new StepBody();
        int outer = Shell(body, new(0, 0, 0), new(10, 10, 10), pointsOutwards: true);
        var voids = new List<int> { Shell(body, new(2, 2, 2), new(6, 6, 6), pointsOutwards: !voidPointsIntoCavity) };
        if (secondVoid) voids.Add(Shell(body, new(7, 7, 7), new(9, 9, 9), pointsOutwards: !voidPointsIntoCavity));
        int brep = body.Add($"IFCFACETEDBREPWITHVOIDS(#{outer},({string.Join(",", voids.Select(v => "#" + v))}))");
        return Open(schema, body, "Brep", brep);
    }

    [Theory]
    [InlineData("IFC2X3")]
    [InlineData("IFC4")]
    public void Open_SubtractsAVoidWhoseNormalsPointIntoTheCavity(string schema)
    {
        var mesh = Mesh(BoxWithCavity(schema, voidPointsIntoCavity: true));

        Assert.NotNull(mesh);
        Assert.Equal(1000.0 - 64.0, Volume(mesh), 9);
        AssertBox(mesh, new(0, 0, 0), new(10, 10, 10));
        Assert.Equal(24, mesh.TriangleCount);
        AssertClosed(mesh);
    }

    [Theory]
    [InlineData("IFC2X3")]
    [InlineData("IFC4")]
    public void Export_KeepsTheCavityOfAnImportedBrepWithVoids(string schema)
    {
        var model = BoxWithCavity(schema, voidPointsIntoCavity: true);
        var exported = Mesh(IfcModel.Open(new StringReader(model.ToStepString())));

        Assert.NotNull(exported);
        Assert.Equal(24, exported.TriangleCount);
        Assert.Equal(1000.0 - 64.0, Volume(exported), 9);
        AssertClosed(exported);
    }

    [Theory]
    [InlineData("IFC2X3")]
    [InlineData("IFC4")]
    public void FacetedExport_DeclaresOnlyAViewThatAllowsVoidShells(string schema)
    {
        var model = BoxWithCavity(schema, voidPointsIntoCavity: true);
        model.UseTessellationInIfc4 = false;
        var output = model.ToStepString();
        Assert.Single(StepReader.Read(new StringReader(output)).OfType("IFCFACETEDBREPWITHVOIDS"));
        if (schema == "IFC2X3")
        {
            Assert.Contains("FILE_SCHEMA(('IFC2X3'));", output);
            Assert.DoesNotContain("ViewDefinition [CoordinationView_V2.0]", output);
            var ordinary = MeshBoxes([(new(0, 0, 0), 10, true)]).ToStepString();
            Assert.Contains("ViewDefinition [CoordinationView_V2.0]", ordinary);
        }
        else
        {
            Assert.Contains("ViewDefinition [DesignTransferView_V1.0]", output);
        }
        var mesh = Assert.IsType<IfcMesh>(Mesh(IfcModel.Open(new StringReader(output))));
        Assert.Equal(-64.0, SignedVolume(mesh, p => p.X is >= 2 and <= 6 && p.Y is >= 2 and <= 6 && p.Z is >= 2 and <= 6), 9);
    }

    [Theory]
    [InlineData("IFC2X3")]
    [InlineData("IFC4")]
    public void FacetedExport_AssignsVoidsToTheirOwnShells(string schema)
    {
        var body = new StepBody();
        int outer = Shell(body, new(0, 0, 0), new(20, 20, 20), pointsOutwards: true);
        int cavity = Shell(body, new(1, 1, 1), new(19, 19, 19), pointsOutwards: false);
        int island = Shell(body, new(2, 2, 2), new(8, 8, 8), pointsOutwards: true);
        int firstIslandVoid = Shell(body, new(3, 3, 3), new(4, 4, 4), pointsOutwards: false);
        int secondIslandVoid = Shell(body, new(5, 5, 5), new(7, 7, 7), pointsOutwards: false);
        int brep = body.Add($"IFCFACETEDBREPWITHVOIDS(#{outer},(#{cavity}))");
        int innerBrep = body.Add($"IFCFACETEDBREPWITHVOIDS(#{island},(#{firstIslandVoid},#{secondIslandVoid}))");
        var model = Open(schema, body, "Brep", brep, innerBrep);
        model.UseTessellationInIfc4 = false;

        string output = model.ToStepString();
        var step = StepReader.Read(new StringReader(output));
        Assert.Empty(step.OfType("IFCFACETEDBREP"));
        Assert.Collection(step.OfType("IFCFACETEDBREPWITHVOIDS"),
            item => Assert.Single(item.GetRefList(1)),
            item => Assert.Equal(2, item.GetRefList(1).Count));
        var reopened = Mesh(IfcModel.Open(new StringReader(output)));
        Assert.NotNull(reopened);
        AssertClosed(reopened);
        Assert.Equal(8000 - 5832 + 216 - 1 - 8, Volume(reopened), 8);
    }

    [Theory]
    [InlineData(4, 4, 4)]
    [InlineData(4, 4, 3)]
    [InlineData(4, 3, 3)]
    public void FacetedExport_RefusesTouchingVoids(double x, double y, double z)
    {
        var model = MeshBoxes([(new(0, 0, 0), 10, true), (new(2, 2, 2), 2, false), (new(x, y, z), 2, false)]);
        using var destination = new MemoryStream();
        destination.WriteByte(42);
        Assert.Contains("void", Assert.Throws<InvalidDataException>(() => model.Save(destination)).Message);
        Assert.Equal(new byte[] { 42 }, destination.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FacetedExport_UnrelatedSolidsDoNotSpendTheVoidBudget(bool staggerAlongX)
    {
        const int otherBoxes = 4100;
        var boxes = new List<(IfcVector3, double, bool)> { (new(0, 0, 0), 10, true), (new(2, 2, 2), 2, false) };
        for (int i = 0; i < otherBoxes; i++)
            boxes.Add((new(staggerAlongX ? 20 + 2 * i : 0, 20 + 2 * i, 0), 1, true));
        string output = MeshBoxes(boxes).ToStepString();
        var step = StepReader.Read(new StringReader(output));
        Assert.Equal(otherBoxes, step.OfType("IFCFACETEDBREP").Count());
        var solid = Assert.Single(step.OfType("IFCFACETEDBREPWITHVOIDS"));
        Assert.NotEqual(solid.GetRef(0), Assert.Single(solid.GetRefList(1)));
        var mesh = Assert.IsType<IfcMesh>(Mesh(IfcModel.Open(new StringReader(output))));
        Assert.Equal(-8, SignedVolume(mesh, p => p.X is >= 2 and <= 4 && p.Y is >= 2 and <= 4 && p.Z is >= 2 and <= 4), 8);
        Assert.Equal(1000 - 8 + otherBoxes, SignedVolume(mesh), 6);
    }

    [Fact]
    public void FacetedExport_ReportsWhenTheVoidCheckExceedsItsWorkLimit()
    {
        var boxes = new List<(IfcVector3, double, bool)> { (new(0, 0, 0), 9000, true) };
        for (int i = 0; i < 4100; i++) boxes.Add((new(2, 2 + 2 * i, 2), 1, false));
        var model = MeshBoxes(boxes);
        using var destination = new MemoryStream();
        destination.WriteByte(42);
        Assert.Contains("work limit", Assert.Throws<InvalidDataException>(() => model.Save(destination)).Message);
        Assert.Equal(new byte[] { 42 }, destination.ToArray());
    }

    private static IfcModel MeshBoxes(IEnumerable<(IfcVector3 Min, double Size, bool Outward)> boxes)
    {
        var vertices = new List<IfcVector3>();
        var indices = new List<int>();
        foreach (var (min, size, outward) in boxes) AddBox(min, size, outward);
        var model = IfcModel.Create("Cavities", IfcSchema.Ifc2x3);
        model.Storeys[0].Elements.Add(new IfcElement
        {
            Id = 1, Name = "Box", IfcType = "IfcBuildingElementProxy", Mesh = IfcMesh.Create(1, "Box", vertices, indices),
        });

        return model;

        void AddBox(IfcVector3 min, double size, bool pointsOutwards)
        {
            int start = vertices.Count;
            for (int i = 0; i < 8; i++)
                vertices.Add(min + new IfcVector3((i & 1) != ((i >> 1) & 1) ? size : 0, (i & 2) != 0 ? size : 0, i >= 4 ? size : 0));
            foreach (var face in OutwardFaces)
            {
                var loop = pointsOutwards ? face : face.Reverse().ToArray();
                indices.AddRange([start + loop[0], start + loop[1], start + loop[2], start + loop[0], start + loop[2], start + loop[3]]);
            }
        }
    }

    [Fact]
    public void Open_ReversesAVoidWrittenWithOutwardNormals()
    {
        var model = BoxWithCavity("IFC4", voidPointsIntoCavity: false);
        var mesh = Mesh(model);

        Assert.NotNull(mesh);
        Assert.Equal(1000.0 - 64.0, Volume(mesh), 9);
        Assert.Empty(model.GeometryImportWarnings);

        // The outer shell encloses +1000 and the cavity surface -64, so its triangles face away from the material.
        static bool InsideCavity(IfcVector3 p) => p.X > 1 && p.X < 7 && p.Y > 1 && p.Y < 7 && p.Z > 1 && p.Z < 7;
        Assert.Equal(-64.0, SignedVolume(mesh, InsideCavity), 9);
        Assert.Equal(1000.0, SignedVolume(mesh, p => !InsideCavity(p)), 9);
    }

    [Fact]
    public void Open_MergesEveryVoidShell()
    {
        var mesh = Mesh(BoxWithCavity("IFC4", voidPointsIntoCavity: true, secondVoid: true));

        Assert.NotNull(mesh);
        Assert.Equal(1000.0 - 64.0 - 8.0, Volume(mesh), 9);
        Assert.Equal(36, mesh.TriangleCount);
        Assert.Equal(24, mesh.Vertices.Count);
        AssertClosed(mesh);
    }

    [Fact]
    public void Open_KeepsTheOuterShellAndReportsAVoidWithoutFaces()
    {
        var body = new StepBody();
        int outer = Shell(body, new(0, 0, 0), new(10, 10, 10), pointsOutwards: true);
        int emptyVoid = body.Add("IFCCLOSEDSHELL(($))");
        int brep = body.Add($"IFCFACETEDBREPWITHVOIDS(#{outer},(#{emptyVoid}))");
        var model = Open("IFC4", body, "Brep", brep);

        var mesh = Mesh(model);
        Assert.NotNull(mesh);
        Assert.Equal(1000.0, Volume(mesh), 9);
        string warning = Assert.Single(model.GeometryImportWarnings);
        Assert.Contains($"IFCFACETEDBREPWITHVOIDS #{brep}", warning);
        Assert.Contains($"#{emptyVoid}", warning);
    }

    [Fact]
    public void Open_ReturnsNoMeshWhenTheOuterShellIsMissing()
    {
        var body = new StepBody();
        int cavity = Shell(body, new(2, 2, 2), new(6, 6, 6), pointsOutwards: false);
        int brep = body.Add($"IFCFACETEDBREPWITHVOIDS($,(#{cavity}))");
        var model = Open("IFC4", body, "Brep", brep);

        Assert.Null(Mesh(model));
        Assert.Contains("outer shell is missing", Assert.Single(model.GeometryImportWarnings));
        Assert.Contains(model.RepresentationImportWarnings, w => w.ItemId == brep && w.ItemType == "IFCFACETEDBREPWITHVOIDS");
    }

    [Fact]
    public void Open_TreatsAShellWithoutVoidsLikeAFacetedBrep()
    {
        var body = new StepBody();
        int outer = Shell(body, new(0, 0, 0), new(3, 4, 5), pointsOutwards: true);
        int brep = body.Add($"IFCFACETEDBREPWITHVOIDS(#{outer},$)");

        var mesh = Mesh(Open("IFC4", body, "Brep", brep));

        Assert.NotNull(mesh);
        Assert.Equal(60.0, Volume(mesh), 9);
    }
}
