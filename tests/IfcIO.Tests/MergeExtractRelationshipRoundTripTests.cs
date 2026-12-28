using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class MergeExtractRelationshipRoundTripTests
{
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void DuplicateHostWritesSeparateVoidAndFillRelationships(IfcSchema schema, bool withFilling)
    {
        var source = IfcModel.Create("Source", schema);
        var wall = source.AddExtrudedRectangle("Wall", 300, 4000, 2700, ifcType: "IFCWALL");
        var door = withFilling ? new IfcElement
        {
            Id = 900,
            Name = "Door",
            IfcType = "IFCDOOR",
            Solid = new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(80, 980), 2080),
        } : null;
        var opening = source.AddOpening(wall, "Opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(300, 1000), 2100), filling: door);
        if (door is not null)
        {
            var inlet = IfcModel.AddDistributionPort(opening, "Inlet", IfcFlowDirection.Sink);
            var outlet = IfcModel.AddDistributionPort(door, "Outlet", IfcFlowDirection.Source);
            IfcModel.ConnectPorts(outlet, inlet);
        }

        // Reopening makes the filling a listed product. Both it and the opening-only form must save.
        foreach (var input in new[] { source, Open(source.ToStepString()) })
        {
            var storey = Assert.Single(input.Storeys);
            storey.Elements.Add(Assert.Single(storey.Elements, e => e.Name == "Wall"));
            foreach (var copy in new[] { input.Extract(_ => true), IfcModel.Merge([input, IfcModel.Create("Other", schema)]) })
            {
                string text = copy.ToStepString();
                var step = Read(text);
                var voids = step.OfType("IFCRELVOIDSELEMENT").ToArray();
                Assert.Equal(2, voids.Length);
                Assert.Equal(2, voids.Select(r => r.GetRef(4)).Distinct().Count());
                Assert.Equal(2, voids.Select(r => r.GetRef(5)).Distinct().Count());
                var fills = step.OfType("IFCRELFILLSELEMENT").ToArray();
                Assert.Equal(withFilling ? 2 : 0, fills.Length);
                if (withFilling)
                {
                    Assert.Equal(voids.Select(r => r.GetRef(5)).Order(), fills.Select(r => r.GetRef(4)).Order());
                    Assert.Equal(2, fills.Select(r => r.GetRef(5)).Distinct().Count());
                    Assert.All(fills, r => Assert.Equal("IFCDOOR", step.Find(r.GetRef(5))!.Type));
                }
                var globalIds = step.EntityValues.Select(e => e.GetString(0)).Where(id => id?.Length == 22).ToArray();
                Assert.Equal(globalIds.Length, globalIds.Distinct().Count());
                var reopened = Open(text);
                Assert.Equal(2, reopened.AllOpenings.Count());
                if (withFilling)
                    Assert.All(reopened.AllOpenings, o =>
                        Assert.Same(Assert.Single(o.Filling!.Ports), Assert.Single(o.Ports).ConnectedPort));
            }
        }
    }

    [Fact]
    public void DuplicateHostDoesNotBringBackAnExcludedListedFilling()
    {
        var source = IfcModel.Create("Source", IfcSchema.Ifc4);
        var host = source.AddExtrudedRectangle("Host", 300, 4000, 2700);
        var panel = source.AddExtrudedRectangle("Panel", 80, 980, 2080);
        source.AddOpening(host, "Opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(300, 1000), 2100), filling: panel);
        Assert.Single(source.Storeys).Elements.Add(host);

        var step = Read(source.Extract(e => e == host).ToStepString());
        Assert.Equal(2, step.OfType("IFCRELVOIDSELEMENT").Count());
        Assert.Empty(step.OfType("IFCRELFILLSELEMENT"));
    }

    [Fact]
    public void AdjacentSpacesKeepTheirSharedVirtualElementPerInput()
    {
        var source = IfcModel.Create("Source", IfcSchema.Ifc4);
        source.AddSpace("A").Boundaries.Add(new() { Name = "Shared A", PhysicalOrVirtual = IfcPhysicalOrVirtual.Virtual });
        var b = source.AddSpace("B");
        b.Boundaries.Add(new() { Name = "Shared B", PhysicalOrVirtual = IfcPhysicalOrVirtual.Virtual });
        b.Boundaries.Add(new() { Name = "Other", PhysicalOrVirtual = IfcPhysicalOrVirtual.Virtual });
        string text = source.ToStepString();
        var original = Read(text).OfType("IFCRELSPACEBOUNDARY").ToDictionary(r => r.GetString(2)!);
        int sharedId = original["Shared A"].GetRef(5)!.Value;
        int replacedId = original["Shared B"].GetRef(5)!.Value;
        string globalId = Read(text).Find(sharedId)!.GetString(0)!;
        // Turn two separately authored fallback elements into one source delimiter for the adjacent rooms.
        text = text.Replace($",#{replacedId},$,.VIRTUAL.", $",#{sharedId},$,.VIRTUAL.", StringComparison.Ordinal);
        var input = Open(text);
        string[] boundaryNames = ["Shared A", "Shared B"];
        string[] spaceNames = ["A", "B"];

        foreach (var (model, occurrences) in new[]
        {
            (input, 1), (input.Extract(_ => true), 1),
            (IfcModel.Merge([input, input]), 2), (IfcModel.Merge([input, Open(text)]), 2),
        })
        {
            var current = model;
            for (int round = 0; round < 2; round++)
            {
                string saved = current.ToStepString();
                var step = Read(saved);
                var sharedPairs = step.OfType("IFCRELSPACEBOUNDARY")
                    .Where(r => r.GetString(2) != "Other").GroupBy(r => r.GetRef(5)).ToArray();
                Assert.Equal(occurrences, sharedPairs.Length);
                Assert.All(sharedPairs, pair =>
                {
                    Assert.Equal(boundaryNames, pair.Select(r => r.GetString(2)).Order());
                    Assert.Equal(spaceNames, pair.Select(r => step.Find(r.GetRef(4))!.GetString(2)).Order());
                    Assert.Equal("IFCVIRTUALELEMENT", step.Find(pair.Key)!.Type);
                });
                var targets = step.OfType("IFCVIRTUALELEMENT").ToArray();
                Assert.Equal(2 * occurrences, targets.Length);
                Assert.Single(targets, t => t.GetString(0) == globalId);
                Assert.Equal(targets.Length, targets.Select(t => t.GetString(0)).Distinct().Count());
                current = Open(saved);
            }
        }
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
}