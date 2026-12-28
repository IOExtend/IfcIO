using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class MergeExtractPortTests
{
    [Fact]
    public void Copies_KeepFixedPortNestingAndOrderOnABodilessHost()
    {
        var model = IfcModel.Create("Fixed ports", IfcSchema.Ifc4);
        var pipe = model.AddExtrudedCircle("Pipe", 25, 1000, ifcType: "IFCPIPESEGMENT");
        pipe.Solid = null;
        IfcModel.AddDistributionPort(pipe, "First", position: new IfcVector3(0, 0, 100));
        IfcModel.AddDistributionPort(pipe, "Second", position: new IfcVector3(0, 0, 200));
        string input = model.ToStepString();
        var step = Read(input);
        var attachments = step.OfType("IFCRELCONNECTSPORTTOELEMENT").ToArray();
        var first = attachments[0];
        var second = attachments[1];
        var host = Assert.Single(step.OfType("IFCPIPESEGMENT"));
        // Ordered nesting is intentionally the reverse of the entity order. The print directives only separate tokens.
        input = Replace(input, first, "IFCRELNESTS",
            $"{string.Join(',', first.Arguments.Take(4))},\\N\\#{host.Id},\\F\\(#{second.GetRef(4)}\\N\\,\\F\\#{first.GetRef(4)})");
        input = input.Replace(Record(second), "", StringComparison.Ordinal);
        var source = Open(input);
        Assert.Equal(["Second", "First"], Assert.Single(source.AllElements).Ports.Select(port => port.Name));

        foreach (var copy in new[] { source.Extract(_ => true), IfcModel.Merge([IfcModel.Create("Other", IfcSchema.Ifc4), source]) })
        {
            var saved = copy.ToStepString();
            for (int i = 0; i < 2; i++, saved = Open(saved).ToStepString())
            {
                var written = Read(saved);
                Assert.Empty(written.OfType("IFCRELCONNECTSPORTTOELEMENT"));
                var writtenPipe = Assert.Single(written.OfType("IFCPIPESEGMENT"));
                var nest = Assert.Single(written.OfType("IFCRELNESTS"));
                Assert.Equal(writtenPipe.Id, nest.GetRef(4));
                var ports = nest.GetRefList(5).Select(id => written.Find(id)!).ToArray();
                Assert.Equal(["Second", "First"], ports.Select(port => port.GetString(2)));
                Assert.All(ports, port => Assert.Equal(writtenPipe.GetRef(5), written.Find(port.GetRef(5))!.GetRef(0)));
            }
        }
    }

    [Theory]
    [InlineData("IFCPIPESEGMENT", true)]
    [InlineData("IFCWALL", false)]
    [InlineData("IFCFLOWTERMINAL", false)]
    public void Merge_OnlyUpgradesLegacyDynamicPortsWhenTheWrittenClassAllowsThem(string type, bool supported)
    {
        var legacy = IfcModel.Create("Legacy ports", IfcSchema.Ifc2x3);
        var host = legacy.AddExtrudedRectangle("Legacy host", 25, 25, 1000, ifcType: type);
        IfcModel.AddDistributionPort(host, "Outlet", IfcFlowDirection.Source);
        string input = legacy.ToStepString();
        if (type == "IFCFLOWTERMINAL")
        {
            // Supply an actual IFC2x3 distribution element whose class the current writer cannot emit.
            var proxy = Assert.Single(Read(input).OfType("IFCBUILDINGELEMENTPROXY"));
            input = Replace(input, proxy, type, string.Join(',', proxy.Arguments.Take(8)));
        }
        var source = Open(input);
        var sameSchema = Read(source.Extract(_ => true).ToStepString());
        Assert.Single(sameSchema.OfType("IFCRELCONNECTSPORTTOELEMENT"));

        foreach (var models in new[] { new[] { IfcModel.Create("IFC4", IfcSchema.Ifc4), source }, new[] { source, IfcModel.Create("IFC4", IfcSchema.Ifc4) } })
        {
            if (!supported)
            {
                var error = Assert.Throws<NotSupportedException>(() => IfcModel.Merge(models));
                Assert.Contains("Legacy host", error.Message, StringComparison.Ordinal);
                Assert.Contains("IFC4", error.Message, StringComparison.Ordinal);
                continue;
            }
            var saved = Read(IfcModel.Merge(models).ToStepString());
            var link = Assert.Single(saved.OfType("IFCRELCONNECTSPORTTOELEMENT"));
            Assert.Equal(Assert.Single(saved.OfType("IFCDISTRIBUTIONPORT")).Id, link.GetRef(4));
            Assert.Equal(Assert.Single(saved.OfType("IFCFLOWSEGMENT")).Id, link.GetRef(5));
        }
    }

    [Fact]
    public void Copies_RefuseAnUnrepresentablePortToPortNest()
    {
        var model = IfcModel.Create("Nested ports", IfcSchema.Ifc4);
        var pipe = model.AddExtrudedCircle("Pipe", 25, 1000, ifcType: "IFCPIPESEGMENT");
        IfcModel.AddDistributionPort(pipe, "Parent");
        IfcModel.AddDistributionPort(pipe, "Nested child");
        string input = model.ToStepString();
        var step = Read(input);
        var attachments = step.OfType("IFCRELCONNECTSPORTTOELEMENT").ToArray();
        var child = attachments[1];
        var parentPort = step.Find(attachments[0].GetRef(4))!;
        var childPort = step.Find(child.GetRef(4))!;
        var placement = step.Find(childPort.GetRef(5))!;
        input = Replace(input, placement, placement.Type, $"#{parentPort.GetRef(5)},#{placement.GetRef(1)}");
        input = Replace(input, child, "IFCRELNESTS", $"{string.Join(',', child.Arguments.Take(4))},#{attachments[0].GetRef(4)},(#{child.GetRef(4)})");
        var source = Open(input);
        Assert.Single(source.AllPorts);
        Assert.Contains("Nested child", Assert.Throws<NotSupportedException>(() => source.Extract(_ => true)).Message, StringComparison.Ordinal);
        Assert.Throws<NotSupportedException>(() => IfcModel.Merge([IfcModel.Create("Other", IfcSchema.Ifc4), source]));
        using var destination = new StringWriter();
        destination.Write("existing content");
        Assert.Throws<NotSupportedException>(() => source.Save(destination));
        Assert.Equal("existing content", destination.ToString());
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    public void Copies_KeepBothDirectedEdgesRegardlessOfHostOrder(bool sinkFirst, bool fixedPorts, bool authored)
    {
        var model = IfcModel.Create("Port chain", IfcSchema.Ifc4);
        var ports = new Dictionary<string, IfcDistributionPort>();
        foreach (string name in sinkFirst ? new[] { "Source", "Sink", "Middle" } : ["Source", "Middle", "Sink"])
        {
            var pipe = model.AddExtrudedCircle(name + " pipe", 25, 1000, ifcType: "IFCPIPESEGMENT");
            var direction = name switch
            {
                "Source" => IfcFlowDirection.Source,
                "Sink" => IfcFlowDirection.Sink,
                _ => IfcFlowDirection.SourceAndSink,
            };
            ports[name] = IfcModel.AddDistributionPort(pipe, name, direction);
        }

        IfcModel source;
        if (authored)
        {
            IfcModel.ConnectPorts(ports["Sink"], ports["Middle"]);
            IfcModel.ConnectPorts(ports["Middle"], ports["Source"]);
            source = model;
        }
        else
        {
            string text = model.ToStepString();
            var step = Read(text);
            if (fixedPorts)
                foreach (var relation in step.OfType("IFCRELCONNECTSPORTTOELEMENT"))
                    text = Replace(text, relation, "IFCRELNESTS",
                        $"{string.Join(',', relation.Arguments.Take(4))},#{relation.GetRef(5)},(#{relation.GetRef(4)})");
            var ids = step.OfType("IFCDISTRIBUTIONPORT").ToDictionary(port => port.GetString(2)!, port => port.Id);
            int ownerHistory = Assert.Single(step.OfType("IFCOWNERHISTORY")).Id;
            int next = step.Entities.Keys.Max() + 1;
            // Insert in source flow order, independently of the production connection writer.
            text = text.Insert(text.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
                $"#{next}=IFCRELCONNECTSPORTS('{IfcGuid.NewGuid()}',#{ownerHistory},$,$,#{ids["Source"]},#{ids["Middle"]},$);\n"
                + $"#{next + 1}=IFCRELCONNECTSPORTS('{IfcGuid.NewGuid()}',#{ownerHistory},$,$,#{ids["Middle"]},#{ids["Sink"]},$);\n");
            source = Open(text);
        }

        foreach (var copy in new[] { source.Extract(_ => true), IfcModel.Merge([IfcModel.Create("Other", IfcSchema.Ifc4), source]) })
        {
            var saved = copy.ToStepString();
            for (int i = 0; i < 2; i++, saved = Open(saved).ToStepString())
            {
                var step = Read(saved);
                Assert.Equal(3, step.OfType("IFCDISTRIBUTIONPORT").Count());
                Assert.Equal(3, step.OfType(fixedPorts ? "IFCRELNESTS" : "IFCRELCONNECTSPORTTOELEMENT").Count());
                var edges = step.OfType("IFCRELCONNECTSPORTS").Select(link =>
                    (From: step.Find(link.GetRef(4))!.GetString(2), To: step.Find(link.GetRef(5))!.GetString(2))).ToArray();
                Assert.Equal(2, edges.Length);
                Assert.Contains(("Source", "Middle"), edges);
                Assert.Contains(("Middle", "Sink"), edges);
                Assert.Single(edges, edge => edge.From == "Middle");
                Assert.Single(edges, edge => edge.To == "Middle");
                var middle = Assert.Single(copy.AllElements, element => element.Name == "Middle pipe");
                Assert.Equal(3, IfcModel.TraceConnectedElements(middle).Count);
            }
        }
    }

    [Fact]
    public void EditingTheConveniencePeerRemovesBothImportedRoles()
    {
        var model = IfcModel.Create("Editable network", IfcSchema.Ifc4);
        var source = IfcModel.AddDistributionPort(model.AddExtrudedCircle("Supply pipe", 25, 1000, ifcType: "IFCPIPESEGMENT"),
            "Supply", IfcFlowDirection.Source);
        var middle = IfcModel.AddDistributionPort(model.AddExtrudedCircle("Middle pipe", 25, 1000, ifcType: "IFCPIPESEGMENT"), "Middle");
        var sink = IfcModel.AddDistributionPort(model.AddExtrudedCircle("Return pipe", 25, 1000, ifcType: "IFCPIPESEGMENT"),
            "Return", IfcFlowDirection.Sink);
        IfcModel.ConnectPorts(sink, middle);
        IfcModel.ConnectPorts(middle, source);

        var reopened = Open(model.ToStepString());
        Assert.Single(reopened.AllPorts, port => port.Name == "Middle").ConnectedPort = null;
        Assert.All(reopened.AllPorts, port => Assert.Null(port.ConnectedPort));
        Assert.Empty(Read(reopened.ToStepString()).OfType("IFCRELCONNECTSPORTS"));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void ConnectPorts_KeepsExistingPeersAndCanReverseAnAuthoredPath(IfcSchema schema, bool reciprocal)
    {
        var model = IfcModel.Create("Mixed port connections", schema);
        var source = AddPort(model, "Source", IfcFlowDirection.Source);
        var first = AddPort(model, "First");
        var second = AddPort(model, "Second");
        var sink = AddPort(model, "Sink", IfcFlowDirection.Sink);
        source.ConnectedPort = first;
        if (reciprocal) first.ConnectedPort = source;
        IfcModel.ConnectPorts(second, first);
        Assert.Equal(new[] { ("First", "Second"), ("Source", "First") }, Edges(model.ToStepString()));
        IfcModel.ConnectPorts(second, sink);

        Assert.Throws<InvalidOperationException>(() => IfcModel.ConnectPorts(first, AddPort(model, "Spare")));
        Assert.Equal(4, IfcModel.TraceConnectedElements(first.HostElement!).Count);
        foreach (var candidate in new[] { model, model.Extract(_ => true), IfcModel.Merge([model]) })
        {
            string saved = candidate.ToStepString();
            Assert.Equal(new[] { ("First", "Second"), ("Second", "Sink"), ("Source", "First") }, Edges(saved));
            Assert.Equal(Edges(saved), Edges(Open(saved).ToStepString()));
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void AuthoredConnections_UseCurrentFlowButImportedConnectionsStayDirected(IfcSchema schema)
    {
        var model = IfcModel.Create("Edited flow", schema);
        var source = AddPort(model, "Source");
        var sink = AddPort(model, "Sink");
        IfcModel.ConnectPorts(sink, source);
        source.FlowDirection = IfcFlowDirection.Source;
        sink.FlowDirection = IfcFlowDirection.Sink;
        Assert.Equal(("Source", "Sink"), Assert.Single(Edges(model.ToStepString())));

        var reopened = Open(model.ToStepString());
        Assert.Single(reopened.AllPorts, p => p.Name == "Source").FlowDirection = IfcFlowDirection.Sink;
        Assert.Single(reopened.AllPorts, p => p.Name == "Sink").FlowDirection = IfcFlowDirection.Source;
        Assert.Equal(("Source", "Sink"), Assert.Single(Edges(reopened.ToStepString())));

        source.FlowDirection = IfcFlowDirection.Sink;
        using var destination = new StringWriter();
        destination.Write("existing content");
        Assert.Throws<NotSupportedException>(() => model.Save(destination));
        Assert.Equal("existing content", destination.ToString());
    }

    [Fact]
    public void AuthoredCycle_KeepsOneConnectionInEachRole()
    {
        var model = IfcModel.Create("Port cycle", IfcSchema.Ifc4);
        var a = AddPort(model, "A");
        var b = AddPort(model, "B");
        var c = AddPort(model, "C");
        IfcModel.ConnectPorts(a, b);
        IfcModel.ConnectPorts(c, b);
        IfcModel.ConnectPorts(c, a);
        var edges = Edges(model.ToStepString());
        Assert.Equal(3, edges.Length);
        Assert.Equal(3, edges.Select(edge => edge.From).Distinct().Count());
        Assert.Equal(3, edges.Select(edge => edge.To).Distinct().Count());
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Copies_KeepRealizingElementOnlyWhenRetained(IfcSchema schema)
    {
        var model = IfcModel.Create("Realized port connection", schema);
        IfcModel.ConnectPorts(AddPort(model, "Source", IfcFlowDirection.Source), AddPort(model, "Sink", IfcFlowDirection.Sink));
        model.AddExtrudedRectangle("Coupling", 25, 25, 10, ifcType: "IFCBUILDINGELEMENTPROXY");

        string input = model.ToStepString();
        var step = Read(input);
        var link = Assert.Single(step.OfType("IFCRELCONNECTSPORTS"));
        var realizing = Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXY"));
        input = Replace(input, link, link.Type, $"{string.Join(',', link.Arguments.Take(6))},\\N\\#{realizing.Id}");
        var imported = Open(input);

        foreach (var (copy, retained) in new[]
        {
            (imported.Extract(_ => true), true),
            (imported.Extract(element => element.Name != "Coupling"), false),
            (IfcModel.Merge([IfcModel.Create("Other", schema), imported]), true),
        })
        {
            string saved = copy.ToStepString();
            for (int i = 0; i < 2; i++, saved = Open(saved).ToStepString())
            {
                Assert.Equal(("Source", "Sink"), Assert.Single(Edges(saved)));
                var written = Read(saved);
                var writtenLink = Assert.Single(written.OfType("IFCRELCONNECTSPORTS"));
                if (retained)
                    Assert.Equal(Assert.Single(written.OfType("IFCBUILDINGELEMENTPROXY")).Id, writtenLink.GetRef(6));
                else
                    Assert.Equal("$", writtenLink.Arguments[6]);
            }
        }
        var doubled = Read(IfcModel.Merge([imported, imported]).ToStepString());
        var realizers = doubled.OfType("IFCRELCONNECTSPORTS").Select(connection => connection.GetRef(6)).Order().ToArray();
        Assert.Equal(2, realizers.Length);
        Assert.Equal(doubled.OfType("IFCBUILDINGELEMENTPROXY").Select(e => (int?)e.Id).Order().ToArray(), realizers);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4)]
    [InlineData(IfcSchema.Ifc2x3)]
    public void Copies_KeepThePortFrameAndDistinguishOmittedPlacementFromLocalZero(IfcSchema schema)
    {
        var model = IfcModel.Create("Port frames", schema);
        var pipe = model.AddExtrudedCircle("Pipe", 25, 1000, ifcType: "IFCPIPESEGMENT");
        pipe.Solid = null;
        IfcModel.AddDistributionPort(pipe, "Rolled", position: new IfcVector3(1, 2, 3));
        IfcModel.AddDistributionPort(pipe, "Explicit zero");
        IfcModel.AddDistributionPort(pipe, "Not placed");
        string input = model.ToStepString();
        var step = Read(input);
        var ports = step.OfType("IFCDISTRIBUTIONPORT").ToDictionary(p => p.GetString(2)!);
        var host = Assert.Single(step.OfType(schema == IfcSchema.Ifc4 ? "IFCPIPESEGMENT" : "IFCFLOWSEGMENT"));
        var hostPlacement = step.Find(host.GetRef(5))!;
        var rolledPlacement = step.Find(ports["Rolled"].GetRef(5))!;
        var rolledAxes = step.Find(rolledPlacement.GetRef(1))!;
        int next = step.Entities.Keys.Max() + 1;
        input = input.Insert(input.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
            $"#{next}=IFCDIRECTION((0.,1.,0.));\n"
            + $"#{next + 1}=IFCCARTESIANPOINT((10.,20.,30.));\n"
            + $"#{next + 2}=IFCAXIS2PLACEMENT3D(#{next + 1},#{rolledAxes.GetRef(1)},#{next});\n");
        input = Replace(input, hostPlacement, hostPlacement.Type, $"{hostPlacement.Arguments[0]},#{next + 2}");
        input = Replace(input, rolledAxes, rolledAxes.Type, $"#{rolledAxes.GetRef(0)},#{rolledAxes.GetRef(1)},\\F\\#{next}");
        input = Replace(input, rolledPlacement, rolledPlacement.Type, $"\\N\\#{hostPlacement.Id},#{rolledAxes.Id}\\F\\");
        var unplaced = ports["Not placed"];
        input = Replace(input, unplaced, unplaced.Type, string.Join(',', unplaced.Arguments.Select((arg, i) => i == 5 ? "\\N\\$" : arg)));
        // The old local placement would have no PlacesObject inverse, which IFC2x3 does not allow.
        input = input.Replace(Record(step.Find(unplaced.GetRef(5))!), "", StringComparison.Ordinal);
        if (schema == IfcSchema.Ifc4)
            foreach (var relation in step.OfType("IFCRELCONNECTSPORTTOELEMENT"))
                input = Replace(input, relation, "IFCRELNESTS", $"{string.Join(',', relation.Arguments.Take(4))},#{host.Id},(#{relation.GetRef(4)})");

        var imported = Open(input);
        foreach (var copy in new[] { imported.Extract(_ => true), IfcModel.Merge([IfcModel.Create("Other", schema), imported]) })
        {
            string saved = copy.ToStepString();
            for (int i = 0; i < 2; i++, saved = Open(saved).ToStepString())
            {
                var written = Read(saved);
                var writtenPorts = written.OfType("IFCDISTRIBUTIONPORT").ToDictionary(p => p.GetString(2)!);
                Assert.Equal("$", writtenPorts["Not placed"].Arguments[5]);
                var rolled = written.Find(written.Find(writtenPorts["Rolled"].GetRef(5))!.GetRef(1))!;
                var explicitZero = written.Find(written.Find(writtenPorts["Explicit zero"].GetRef(5))!.GetRef(1))!;
                Assert.Equal(new IfcVector3(8, 21, 33), Triplet(written, rolled.GetRef(0)));
                Assert.Equal(new IfcVector3(10, 20, 30), Triplet(written, explicitZero.GetRef(0)));
                Assert.Equal(IfcVector3.UnitZ, Triplet(written, rolled.GetRef(1)));
                Assert.Equal(-IfcVector3.UnitX, Triplet(written, rolled.GetRef(2)));
                Assert.Equal(IfcVector3.UnitY, Triplet(written, explicitZero.GetRef(2)));
            }
        }

        var edited = Assert.Single(imported.AllPorts, p => p.Name == "Not placed");
        edited.Position = new IfcVector3(0, 0, 42);
        var editedStep = Read(imported.ToStepString());
        var editedPort = Assert.Single(editedStep.OfType("IFCDISTRIBUTIONPORT"), p => p.GetString(2) == "Not placed");
        var axes = editedStep.Find(editedStep.Find(editedPort.GetRef(5))!.GetRef(1))!;
        Assert.Equal(edited.Position, Triplet(editedStep, axes.GetRef(0)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Copies_KeepSeparateFixedPortNestsWithTheirLabelsAndOrder(bool sameLabels)
    {
        var model = IfcModel.Create("Port nests", IfcSchema.Ifc4);
        var pipe = model.AddExtrudedCircle("Host", 25, 1000, ifcType: "IFCPIPESEGMENT");
        pipe.Solid = null;
        foreach (string name in new[] { "Control1", "Control2", "Water1", "Water2" })
            IfcModel.AddDistributionPort(pipe, name);
        string input = model.ToStepString();
        var step = Read(input);
        var host = Assert.Single(step.OfType("IFCPIPESEGMENT"));
        var attachments = step.OfType("IFCRELCONNECTSPORTTOELEMENT").ToArray();
        string waterName = sameLabels ? "Control" : "Water";
        string waterDescription = sameLabels ? "Control ports" : "Water ports";
        input = Nest(input, attachments[0], attachments[1], "Control", "Control ports");
        input = Nest(input, attachments[2], attachments[3], waterName, waterDescription);
        var imported = Open(input);
        Assert.Single(imported.AllElements).Ports.Reverse();

        foreach (var (copy, expectedHosts) in new[]
        {
            (imported.Extract(_ => true), 1),
            (IfcModel.Merge([IfcModel.Create("Other", IfcSchema.Ifc4), imported]), 1),
            (IfcModel.Merge([imported, imported]), 2),
        })
        {
            string saved = copy.ToStepString();
            for (int i = 0; i < 2; i++, saved = Open(saved).ToStepString())
            {
                var written = Read(saved);
                var hosts = written.OfType("IFCPIPESEGMENT").ToArray();
                Assert.Equal(expectedHosts, hosts.Length);
                var nests = written.OfType("IFCRELNESTS").ToArray();
                Assert.Equal(expectedHosts * 2, nests.Length);
                Assert.Equal(nests.Length, nests.Select(nest => nest.GetString(0)).Distinct().Count());
                foreach (var writtenHost in hosts)
                {
                    var groups = nests.Where(nest => nest.GetRef(4) == writtenHost.Id).Select(nest =>
                        (nest.GetString(2), nest.GetString(3), Members: nest.GetRefList(5)
                            .Select(id => written.Find(id)!.GetString(2)).ToArray())).ToArray();
                    Assert.Equal(2, groups.Length);
                    Assert.Contains(groups, group => group.Item1 == "Control" && group.Item2 == "Control ports"
                        && group.Members.SequenceEqual(new[] { "Control2", "Control1" }));
                    Assert.Contains(groups, group => group.Item1 == waterName && group.Item2 == waterDescription
                        && group.Members.SequenceEqual(new[] { "Water2", "Water1" }));
                }
            }
        }

        string Nest(string text, StepEntity first, StepEntity second, string name, string description) =>
            Replace(text, first, "IFCRELNESTS", $"{first.Arguments[0]},{first.Arguments[1]},\\N\\'{name}','{description}',#{host.Id},(#{second.GetRef(4)},#{first.GetRef(4)})")
                .Replace(Record(second), "", StringComparison.Ordinal);
    }

    [Fact]
    public void Copies_RefuseAPortNestThatAlsoContainsANonPort()
    {
        var model = IfcModel.Create("Mixed nest", IfcSchema.Ifc4);
        var pipe = model.AddExtrudedCircle("Pipe", 25, 1000, ifcType: "IFCPIPESEGMENT");
        model.AddExtrudedRectangle("Component", 25, 25, 10, ifcType: "IFCBUILDINGELEMENTPROXY");
        IfcModel.AddDistributionPort(pipe, "Port");
        string input = model.ToStepString();
        var step = Read(input);
        var attachment = Assert.Single(step.OfType("IFCRELCONNECTSPORTTOELEMENT"));
        int componentId = Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXY")).Id;
        input = Replace(input, attachment, "IFCRELNESTS",
            $"{string.Join(',', attachment.Arguments.Take(4))},#{attachment.GetRef(5)},(#{attachment.GetRef(4)},#{componentId})");
        var imported = Open(input);
        Assert.Single(imported.AllPorts);
        var error = Assert.Throws<NotSupportedException>(() => imported.Extract(_ => true));
        Assert.Contains("non-port", error.Message, StringComparison.Ordinal);
        Assert.Throws<NotSupportedException>(() => imported.ToStepString());
    }

    private static IfcVector3 Triplet(StepFile step, int? id)
    {
        var items = StepEntity.ParseArguments(step.Find(id)!.GetRaw(0)!.Trim('(', ')'))
            .Select(token => double.Parse(token, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        return new IfcVector3(items[0], items[1], items[2]);
    }

    private static IfcDistributionPort AddPort(IfcModel model, string name, IfcFlowDirection flow = IfcFlowDirection.SourceAndSink) =>
        IfcModel.AddDistributionPort(model.AddExtrudedCircle(name + " pipe", 25, 1000, ifcType: "IFCPIPESEGMENT"), name, flow);

    private static (string From, string To)[] Edges(string text)
    {
        var step = Read(text);
        return step.OfType("IFCRELCONNECTSPORTS").Select(link =>
            (step.Find(link.GetRef(4))!.GetString(2)!, step.Find(link.GetRef(5))!.GetString(2)!)).Order().ToArray();
    }

    private static IfcModel Open(string text)
    {
        using var reader = new StringReader(text);
        return IfcModel.Open(reader);
    }

    private static StepFile Read(string text)
    {
        using var reader = new StringReader(text);
        return StepReader.Read(reader);
    }

    private static string Record(StepEntity entity) => $"#{entity.Id}={entity.Type}({entity.RawArgs});";

    private static string Replace(string input, StepEntity entity, string type, string args) =>
        input.Replace(Record(entity), $"#{entity.Id}={type}({args});", StringComparison.Ordinal);
}
