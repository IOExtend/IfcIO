using IfcIO.Schema;
using IOScene;
using Xunit;

namespace IfcIO.Scene.Tests;

public class BuildingSmartLinearPlacementTests
{
    [BuildingSmartLinearPlacementFact]
    public void ReadBuildingSmartLinearPlacementOfSignal()
    {
        string path = Environment.GetEnvironmentVariable(BuildingSmartLinearPlacementFactAttribute.Variable)!;
        var model = IfcModel.Open(path);
        Assert.Equal(IfcSchema.Ifc4x3, model.Schema);
        Assert.Equal(IfcLengthUnit.Metre, model.LengthUnit);
        Assert.Equal(0, model.UnsupportedPlacementCount);

        var result = IfcSceneReader.Read(model, new IfcSceneOptions { ModelKey = "buildingSMART-linear-placement" });
        Assert.Equal(IfcLengthUnit.Metre, result.LengthUnit);
        Assert.Equal(1.0, result.MetresPerUnit);
        var scene = result.Document;

        // For each signal, apply the source mapped-item axes to the points of its five
        // polygonal face sets, then the explicit CartesianPosition (all ancestors are
        // identity transforms). Count n-2 triangles for each n-vertex source face.
        (int StepId, string GlobalId, string Name, double[] Bounds)[] expected =
        [
            (3020, "0t_GtwGFT0nPszZsjyA9w4", "Route Indicator_01",
                [452600.546429261, 4539527.531773247, 6.079894, 452601.179591480, 4539528.098841685, 8.564690]),
            (3031, "1gnEPB6qvEY89wQ0JBMc5c", "Route Indicator_02",
                [453043.663224199, 4539754.658080008, 3.079894, 453044.296014122, 4539755.202544788, 5.564690]),
        ];

        Assert.Equal(2, model.AllElements.Count(element => element.IfcType == "IFCSIGNAL"));
        foreach (var item in expected)
        {
            var element = Assert.Single(model.AllElements, e => e.GlobalId == item.GlobalId);
            Assert.Equal(item.StepId, element.Id);
            Assert.Equal(item.Name, element.Name);
            Assert.Equal("IFCSIGNAL", element.IfcType);
            var mesh = Assert.IsType<IfcIO.Geometry.IfcMesh>(element.GetEffectiveMesh());
            Assert.Equal(1043, mesh.TriangleCount);
            var box = mesh.BoundingBox;
            AssertBounds(item.Bounds, [box.Min.X, box.Min.Y, box.Min.Z, box.Max.X, box.Max.Y, box.Max.Z]);

            var sceneElement = Assert.Single(scene.Elements, e => e.IfcGuid == item.GlobalId);
            Assert.Equal(item.StepId, sceneElement.Id);
            Assert.Equal(item.GlobalId, sceneElement.SourceId);
            Assert.Equal("IFCSIGNAL", sceneElement.Category);
            var instance = Assert.Single(scene.Instances, i => i.ElementId == sceneElement.Id);
            Assert.Null(instance.Transform);
            var geometry = Assert.Single(scene.Geometries, g => g.Id == instance.GeometryId);
            Assert.Equal(SceneTopology.Triangles, geometry.Topology);
            Assert.Equal(1043 * 3, geometry.Indices.Count);
            AssertBounds(item.Bounds,
            [
                geometry.Vertices.Min(v => v.X), geometry.Vertices.Min(v => v.Y), geometry.Vertices.Min(v => v.Z),
                geometry.Vertices.Max(v => v.X), geometry.Vertices.Max(v => v.Y), geometry.Vertices.Max(v => v.Z),
            ]);
        }
    }

    private static void AssertBounds(double[] expected, double[] actual)
    {
        for (int i = 0; i < expected.Length; i++)
            Assert.InRange(actual[i], expected[i] - 1e-5, expected[i] + 1e-5);
    }
}

public sealed class BuildingSmartLinearPlacementFactAttribute : FactAttribute
{
    public const string Variable = "IFCIO_BUILDINGSMART_LINEAR_PLACEMENT_FILE";

    public BuildingSmartLinearPlacementFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Variable)))
            Skip = $"Set {Variable} to the pinned buildingSMART linear placement of signal sample.";
    }
}
