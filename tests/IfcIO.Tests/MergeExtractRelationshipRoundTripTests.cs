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