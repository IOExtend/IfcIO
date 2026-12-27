using IfcIO.Core;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class SpaceAggregationTests
{
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_AggregatesSpacesUnderTheirStoreyInsteadOfContainingThem(IfcSchema schema)
    {
        var model = IfcModel.Create("Spaces", schema);
        var ground = model.AddStorey("Ground", 0);
        var upper = model.AddStorey("Level 2", 3000);
        Assert.NotSame(ground, upper);
        model.AddExtrudedRectangle("Wall", 4, 0.3, 3, storey: ground, ifcType: "IFCWALL");
        model.AddSpace("Office", "101", storey: ground);
        model.AddSpace("Store", "201", storey: upper);

        string text = model.ToStepString();
        StepFile step;
        using (var reader = new StringReader(text)) step = StepReader.Read(reader);
        var spaces = step.Entities.Values.Where(e => e.Type == "IFCSPACE").Select(e => e.Id).ToHashSet();
        Assert.Equal(2, spaces.Count);

        // IfcRelContainedInSpatialStructure may not contain a spatial structure element (its WR31)
        var containments = step.Entities.Values.Where(e => e.Type == "IFCRELCONTAINEDINSPATIALSTRUCTURE").ToList();
        foreach (var relation in containments)
            Assert.DoesNotContain(relation.GetRefList(4), spaces.Contains);

        var storeys = step.Entities.Values.Where(e => e.Type == "IFCBUILDINGSTOREY").ToDictionary(e => e.Id, e => e.GetString(2));
        var spaceParents = step.Entities.Values.Where(e => e.Type == "IFCRELAGGREGATES")
            .SelectMany(e => e.GetRefList(5).Where(spaces.Contains).Select(child => (Child: step.Find(child)!.GetString(2), Parent: storeys.GetValueOrDefault(e.GetRef(4)!.Value))))
            .OrderBy(pair => pair.Child, StringComparer.Ordinal)
            .ToList();
        Assert.Equal([("Office", "Ground"), ("Store", "Level 2")], spaceParents);

        // The wall stays contained in its storey
        int wall = Assert.Single(step.Entities.Values, e => e.Type == "IFCWALL").Id;
        var wallContainment = Assert.Single(containments, relation => relation.GetRefList(4).Contains(wall));
        Assert.Equal("Ground", storeys[wallContainment.GetRef(5)!.Value]);

        using var reopenReader = new StringReader(text);
        var reopened = IfcModel.Open(reopenReader);
        Assert.Equal("Office", Assert.Single(reopened.Storeys.Single(s => s.Name == "Ground").Spaces).Name);
        Assert.Equal("Store", Assert.Single(reopened.Storeys.Single(s => s.Name == "Level 2").Spaces).Name);
        Assert.Equal("Wall", Assert.Single(reopened.Storeys.Single(s => s.Name == "Ground").Elements).Name);
    }
}
