using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public sealed class MepPortTests
{
    [Fact]
    public void Ports_AddAndConnect_SetsBidirectionalReference()
    {
        var model = IfcModel.Create("MEP Ports Test");
        var duct = model.AddExtrudedRectangle("Duct_1", 200, 200, 1000);
        var fan = model.AddExtrudedRectangle("Fan_1", 300, 300, 500);

        var portDuctOut = IfcModel.AddDistributionPort(duct, "Port_Duct_Out", IfcFlowDirection.Source, new IfcVector3(0, 0, 1000));
        var portFanIn = IfcModel.AddDistributionPort(fan, "Port_Fan_In", IfcFlowDirection.Sink, new IfcVector3(0, 0, 0));

        IfcModel.ConnectPorts(portDuctOut, portFanIn);

        Assert.Equal(portFanIn, portDuctOut.ConnectedPort);
        Assert.Equal(portDuctOut, portFanIn.ConnectedPort);
        Assert.Equal(duct, portDuctOut.HostElement);
        Assert.Equal(fan, portFanIn.HostElement);
    }

    [Fact]
    public void TraceConnectedElements_TraversesNetworkChain()
    {
        var model = IfcModel.Create("MEP Network Tracing");
        var pump = model.AddExtrudedRectangle("Pump", 50, 50, 100);
        var pipe1 = model.AddExtrudedCircle("Pipe_1", 25, 200);
        var valve = model.AddExtrudedCircle("Valve", 30, 50);
        var pipe2 = model.AddExtrudedCircle("Pipe_2", 25, 200);

        var pPumpOut = IfcModel.AddDistributionPort(pump, "Pump_Out", IfcFlowDirection.Source);
        var pPipe1In = IfcModel.AddDistributionPort(pipe1, "Pipe1_In", IfcFlowDirection.Sink);
        var pPipe1Out = IfcModel.AddDistributionPort(pipe1, "Pipe1_Out", IfcFlowDirection.Source);
        var pValveIn = IfcModel.AddDistributionPort(valve, "Valve_In", IfcFlowDirection.Sink);
        var pValveOut = IfcModel.AddDistributionPort(valve, "Valve_Out", IfcFlowDirection.Source);
        var pPipe2In = IfcModel.AddDistributionPort(pipe2, "Pipe2_In", IfcFlowDirection.Sink);

        IfcModel.ConnectPorts(pPumpOut, pPipe1In);
        IfcModel.ConnectPorts(pPipe1Out, pValveIn);
        IfcModel.ConnectPorts(pValveOut, pPipe2In);

        var traced = IfcModel.TraceConnectedElements(pump);
        Assert.Equal(4, traced.Count);
        Assert.Contains(pump, traced);
        Assert.Contains(pipe1, traced);
        Assert.Contains(valve, traced);
        Assert.Contains(pipe2, traced);
    }

    [Fact]
    public void Ports_SaveAndLoad_RoundtripsSuccessfully()
    {
        var model = IfcModel.Create("MEP Port Roundtrip");
        var ductA = model.AddExtrudedRectangle("SupplyDuct", 250, 150, 2000);
        var ductB = model.AddExtrudedRectangle("BranchDuct", 250, 150, 1000);

        var pA = IfcModel.AddDistributionPort(ductA, "Port_A", IfcFlowDirection.Source, new IfcVector3(0, 0, 2000), IfcVector3.UnitZ, "HVAC");
        var pB = IfcModel.AddDistributionPort(ductB, "Port_B", IfcFlowDirection.Sink, new IfcVector3(0, 0, 0), -IfcVector3.UnitZ, "HVAC");
        IfcModel.ConnectPorts(pA, pB);

        string stepStr = model.ToStepString();
        Assert.Contains("IFCDISTRIBUTIONPORT", stepStr);
        Assert.Contains("IFCRELCONNECTSPORTTOELEMENT", stepStr);
        Assert.Contains("IFCRELCONNECTSPORTS", stepStr);

        using var reader = new StringReader(stepStr);
        var loaded = IfcModel.Open(reader);

        var lA = loaded.AllElements.FirstOrDefault(e => e.Name == "SupplyDuct");
        var lB = loaded.AllElements.FirstOrDefault(e => e.Name == "BranchDuct");

        Assert.NotNull(lA);
        Assert.NotNull(lB);
        Assert.Single(lA.Ports);
        Assert.Single(lB.Ports);

        var portA = lA.Ports[0];
        var portB = lB.Ports[0];

        Assert.Equal("Port_A", portA.Name);
        Assert.Equal(IfcFlowDirection.Source, portA.FlowDirection);
        Assert.Equal("Port_B", portB.Name);
        Assert.Equal(IfcFlowDirection.Sink, portB.FlowDirection);

        Assert.Equal(portB, portA.ConnectedPort);
        Assert.Equal(portA, portB.ConnectedPort);
    }

    [Theory]
    [InlineData("ABC")]
    [InlineData("ACB")]
    [InlineData("CA")]
    [InlineData("ACB", true)]
    public void SaveAndOpen_DirectsApiPortLinksIndependentlyOfHostOrder(string hostOrder, bool reversibleEnds = false)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var ports = new Dictionary<char, IfcDistributionPort>();
        foreach (char name in hostOrder)
        {
            var duct = model.AddExtrudedRectangle(name.ToString(), 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
            ports.Add(name, IfcModel.AddDistributionPort(duct, duct.Name, reversibleEnds ? IfcFlowDirection.SourceAndSink : name switch
            {
                'A' => IfcFlowDirection.Source,
                'C' => IfcFlowDirection.Sink,
                _ => IfcFlowDirection.SourceAndSink,
            }));
        }

        (char From, char To)[] expected = ports.ContainsKey('B') ? [('A', 'B'), ('B', 'C')] : [('A', 'C')];
        foreach (var (from, to) in expected)
        {
            if (hostOrder == "CA") IfcModel.ConnectPorts(ports[to], ports[from]);
            else IfcModel.ConnectPorts(ports[from], ports[to]);
            IfcModel.ConnectPorts(ports[from], ports[to]); // Connecting the same pair again is harmless.
        }

        var middleOrSink = ports[ports.ContainsKey('B') ? 'B' : 'C'];
        string saved = model.ToStepString();
        using var reader = new StringReader(saved);
        var reopened = IfcModel.Open(reader);
        Assert.Equal(hostOrder.Length, IfcModel.TraceConnectedElements(reopened.AllElements.Single(e => e.Name == middleOrSink.Name)).Count);
        foreach (string output in new[] { saved, reopened.ToStepString() })
        {
            using var savedReader = new StringReader(output);
            var step = StepReader.Read(savedReader);
            var links = step.OfType("IFCRELCONNECTSPORTS").Select(rel =>
                (step.Find(rel.GetRef(4))!.GetString(0), step.Find(rel.GetRef(5))!.GetString(0))).ToArray();
            Assert.Equal(expected.Length, links.Length);
            foreach (var (from, to) in expected)
                Assert.Contains((ports[from].GlobalId, ports[to].GlobalId), links);
        }
        Assert.Equal(hostOrder.Length, IfcModel.TraceConnectedElements(middleOrSink.HostElement!).Count);
        middleOrSink.ConnectedPort = null;
        using var disconnected = new StringReader(model.ToStepString());
        Assert.Empty(StepReader.Read(disconnected).OfType("IFCRELCONNECTSPORTS"));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void SaveAndOpen_UsesBothEndpointRolesForDefaultFlowChain(IfcSchema schema, bool reverseSecondLink)
    {
        var model = IfcModel.Create("Ports", schema);
        IfcDistributionPort AddPort(string name) => IfcModel.AddDistributionPort(
            model.AddExtrudedRectangle(name, 250, 150, 2000, ifcType: "IFCDUCTSEGMENT"), name);
        var a = AddPort("A");
        var b = AddPort("B");
        var c = AddPort("C");
        IfcModel.ConnectPorts(a, b);
        if (reverseSecondLink) IfcModel.ConnectPorts(c, b);
        else IfcModel.ConnectPorts(b, c);

        string saved = model.ToStepString();
        using var input = new StringReader(saved);
        var reopened = IfcModel.Open(input);
        var middle = Assert.Single(reopened.AllElements, e => e.Name == "B");
        Assert.Equal([a.Name, b.Name, c.Name], IfcModel.TraceConnectedElements(middle).Select(e => e.Name).Order());
        (string?, string?)[] expected = [(a.GlobalId, b.GlobalId), (b.GlobalId, c.GlobalId)];
        Assert.Equal(expected, ReadPortLinks(saved));
        Assert.Equal(expected, ReadPortLinks(reopened.ToStepString()));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Save_ResolvesFlexibleLinksAgainstFixedEndpointRoles(IfcSchema schema, bool importFixedLink)
    {
        var model = IfcModel.Create("Ports", schema);
        IfcDistributionPort AddPort(string name, IfcFlowDirection flow = IfcFlowDirection.SourceAndSink) =>
            IfcModel.AddDistributionPort(model.AddExtrudedRectangle(name, 250, 150, 2000, ifcType: "IFCDUCTSEGMENT"), name, flow);
        var a = AddPort("A");
        var b = AddPort("B");
        var c = AddPort("C");
        var source = AddPort("Source", importFixedLink ? IfcFlowDirection.SourceAndSink : IfcFlowDirection.Source);
        if (importFixedLink)
        {
            IfcModel.ConnectPorts(source, c);
            using var input = new StringReader(model.ToStepString());
            model = IfcModel.Open(input);
            var ports = model.AllPorts.ToDictionary(p => p.Name);
            (a, b, c, source) = (ports["A"], ports["B"], ports["C"], ports["Source"]);
        }
        else
        {
            IfcModel.ConnectPorts(c, source);
        }
        IfcModel.ConnectPorts(a, b);
        IfcModel.ConnectPorts(b, c);

        var links = ReadPortLinks(model.ToStepString());
        Assert.Equal(3, links.Length);
        Assert.Contains((source.GlobalId, c.GlobalId), links);
        Assert.Contains((c.GlobalId, b.GlobalId), links);
        Assert.Contains((b.GlobalId, a.GlobalId), links);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_OrientsAFlexibleCycleAndWarnsAboutAThirdLink(IfcSchema schema)
    {
        var model = IfcModel.Create("Ports", schema);
        IfcDistributionPort AddPort(string name) => IfcModel.AddDistributionPort(
            model.AddExtrudedRectangle(name, 250, 150, 2000, ifcType: "IFCDUCTSEGMENT"), name);
        var a = AddPort("A");
        var b = AddPort("B");
        var c = AddPort("C");
        IfcModel.ConnectPorts(a, b);
        IfcModel.ConnectPorts(c, b);
        IfcModel.ConnectPorts(a, c);
        var links = ReadPortLinks(model.ToStepString());
        Assert.Equal(3, links.Length);
        Assert.Contains((a.GlobalId, b.GlobalId), links);
        Assert.Contains((b.GlobalId, c.GlobalId), links);
        Assert.Contains((c.GlobalId, a.GlobalId), links);

        var d = AddPort("D");
        Assert.Empty(model.SaveWarnings);
        IfcModel.ConnectPorts(b, d);
        Assert.Equal(4, ReadPortLinks(model.ToStepString()).Length);
        Assert.Contains("'B'", Assert.Single(model.SaveWarnings));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    public void Save_KeepsAllBranchesAndWarnsOnceForThePort(IfcSchema schema, bool sourceBranches)
    {
        var model = IfcModel.Create("Ports", schema);
        IfcDistributionPort AddPort(string name, IfcFlowDirection flow) => IfcModel.AddDistributionPort(
            model.AddExtrudedRectangle(name, 250, 150, 2000, ifcType: "IFCDUCTSEGMENT"), name, flow);
        var hub = AddPort("Hub", sourceBranches ? IfcFlowDirection.Source : IfcFlowDirection.Sink);
        var peerFlow = sourceBranches ? IfcFlowDirection.Sink : IfcFlowDirection.Source;
        (string?, string?) Link(IfcDistributionPort peer) =>
            sourceBranches ? (hub.GlobalId, peer.GlobalId) : (peer.GlobalId, hub.GlobalId);
        var first = AddPort("First", peerFlow);
        first.ConnectedPort = hub;
        Assert.Equal(Link(first), Assert.Single(ReadPortLinks(model.ToStepString())));
        Assert.Empty(model.SaveWarnings);

        var second = AddPort("Second", peerFlow);
        second.ConnectedPort = hub;
        var third = AddPort("Third", peerFlow);
        third.ConnectedPort = hub;
        var links = ReadPortLinks(model.ToStepString());
        Assert.Equal(3, links.Length);
        Assert.Contains(Link(first), links);
        Assert.Contains(Link(second), links);
        Assert.Contains(Link(third), links);
        string warning = Assert.Single(model.SaveWarnings);
        Assert.Contains("'Hub'", warning);
        Assert.Contains(sourceBranches ? "ConnectedTo" : "ConnectedFrom", warning);

        using var reader = new StringReader(model.ToStepString());
        var reopened = IfcModel.Open(reader);
        Assert.Equal(links, ReadPortLinks(reopened.ToStepString()));
        Assert.Contains("'Hub'", Assert.Single(reopened.SaveWarnings));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_RefusesASelfLinkWithoutReplacingDestination(IfcSchema schema)
    {
        var model = IfcModel.Create("Ports", schema);
        var port = IfcModel.AddDistributionPort(model.AddExtrudedRectangle("Duct", 250, 150, 2000), "Port");
        IfcModel.ConnectPorts(port, port);
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "original");
            string error = Assert.Throws<InvalidDataException>(() => model.Save(path)).Message;
            Assert.Contains("itself", error);
            Assert.Equal("original", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_DirectsALinkByTheFlowsThePortsHaveNow(IfcSchema schema)
    {
        var model = IfcModel.Create("Ports", schema);
        IfcDistributionPort AddPort(string name, IfcFlowDirection flow) => IfcModel.AddDistributionPort(
            model.AddExtrudedRectangle(name, 250, 150, 2000, ifcType: "IFCDUCTSEGMENT"), name, flow);
        var a = AddPort("A", IfcFlowDirection.Source);
        var b = AddPort("B", IfcFlowDirection.Sink);
        IfcModel.ConnectPorts(a, b);
        (a.FlowDirection, b.FlowDirection) = (b.FlowDirection, a.FlowDirection);
        Assert.Equal((b.GlobalId, a.GlobalId), Assert.Single(ReadPortLinks(model.ToStepString())));

        // A link read from a file keeps its direction.
        using var reader = new StringReader(model.ToStepString());
        var loaded = IfcModel.Open(reader);
        foreach (var port in loaded.AllPorts) port.FlowDirection = IfcFlowDirection.SourceAndSink;
        Assert.Equal((b.GlobalId, a.GlobalId), Assert.Single(ReadPortLinks(loaded.ToStepString())));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveAndOpen_KeepsAnIfc4PortNestedInASpace(bool placed)
    {
        var model = IfcModel.Create("Ventilation", IfcSchema.Ifc4);
        var duct = model.AddExtrudedRectangle("Supply duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        var terminal = model.AddExtrudedRectangle("Terminal", 250, 150, 50, ifcType: "IFCDUCTSEGMENT");
        model.AddSpace("Office");
        var outlet = IfcModel.AddDistributionPort(duct, "Outlet", IfcFlowDirection.Source);
        var inlet = IfcModel.AddDistributionPort(terminal, "Inlet", IfcFlowDirection.Sink, new IfcVector3(30, 40, 50));
        inlet.HasPlacement = placed;
        IfcModel.ConnectPorts(outlet, inlet);
        string source = model.ToStepString();
        using var sourceReader = new StringReader(source);
        var step = StepReader.Read(sourceReader);
        var spaceEntity = Assert.Single(step.OfType("IFCSPACE"));
        var port = Assert.Single(step.OfType("IFCDISTRIBUTIONPORT"), p => p.GetString(0) == inlet.GlobalId);
        var nest = Assert.Single(step.OfType("IFCRELNESTS"), n => n.GetRefList(5).Contains(port.Id));
        var args = nest.Arguments.ToArray();
        args[4] = $"#{spaceEntity.Id}";
        source = ReplaceEntity(source, nest, nest.Type, args);
        if (placed)
        {
            var placement = step.Find(port.GetRef(5))!;
            source = ReplaceEntity(source, placement, placement.Type, [$"#{spaceEntity.GetRef(5)}", placement.Arguments[1]]);
        }

        for (int pass = 0; pass < 2; pass++)
        {
            using var reader = new StringReader(source);
            var loaded = IfcModel.Open(reader);
            var loadedInlet = Assert.Single(Assert.Single(loaded.AllSpaces).Ports);
            Assert.Contains(loadedInlet, loaded.AllPorts);
            Assert.Equal(2, loaded.AllPorts.Count());
            Assert.Equal(outlet.GlobalId, loadedInlet.ConnectedPort!.GlobalId);
            if (placed) Assert.Equal(new IfcVector3(30, 40, 50), loadedInlet.Position);

            source = loaded.ToStepString();
            Assert.Empty(loaded.SaveWarnings);
            using var saved = new StringReader(source);
            var written = StepReader.Read(saved);
            var writtenSpace = Assert.Single(written.OfType("IFCSPACE"));
            var writtenNest = Assert.Single(written.OfType("IFCRELNESTS"), n => n.GetRef(4) == writtenSpace.Id);
            Assert.Equal(nest.GetString(0), writtenNest.GetString(0));
            var writtenInlet = written.Find(Assert.Single(writtenNest.GetRefList(5)))!;
            Assert.Equal(inlet.GlobalId, writtenInlet.GetString(0));
            if (placed) Assert.Equal(writtenSpace.GetRef(5), written.Find(writtenInlet.GetRef(5))!.GetRef(0));
            else Assert.Null(writtenInlet.GetRef(5));
            Assert.Equal((outlet.GlobalId, inlet.GlobalId), Assert.Single(ReadPortLinks(source)));
        }
    }

    [Fact]
    public void Save_ReportsAnIfc2x3SpacePortThatCannotBeAttached()
    {
        var model = IfcModel.Create("Ventilation", IfcSchema.Ifc2x3);
        var outlet = IfcModel.AddDistributionPort(model.AddExtrudedRectangle("Supply duct", 250, 150, 2000), "Outlet", IfcFlowDirection.Source);
        var inlet = IfcModel.AddDistributionPort(model.AddSpace("Office"), "Inlet", IfcFlowDirection.Sink);
        IfcModel.ConnectPorts(outlet, inlet);

        string source = model.ToStepString();
        using var reader = new StringReader(source);
        var written = StepReader.Read(reader);
        Assert.Equal(outlet.GlobalId, Assert.Single(written.OfType("IFCDISTRIBUTIONPORT")).GetString(0));
        Assert.Empty(ReadPortLinks(source));
        string warning = Assert.Single(model.SaveWarnings);
        Assert.Contains("Office", warning);
        Assert.Contains("IFC2x3", warning);
    }

    [Theory]
    [InlineData("IFCDUCTSEGMENT")]
    [InlineData("IFCSPACE")]
    [InlineData("IFCOPENINGELEMENT")]
    [InlineData("IFCBUILDINGELEMENTPROXY")]
    public void Save_ReservesPortGlobalIdsBeforeWritingImportedNests(string hostType)
    {
        var destination = IfcModel.Create("Destination", IfcSchema.Ifc4);
        var duct = destination.AddExtrudedRectangle("Original duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        IfcModel.AddDistributionPort(duct, "Existing port");
        string source = destination.ToStepString();
        using var sourceReader = new StringReader(source);
        string conflictingId = Assert.Single(StepReader.Read(sourceReader).OfType("IFCRELNESTS")).GetString(0)!;
        using var importedReader = new StringReader(source);
        var imported = IfcModel.Open(importedReader);

        var donor = IfcModel.Create("Donor", IfcSchema.Ifc4);
        var donorDuct = donor.AddExtrudedRectangle("Donor duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        IfcModel.AddDistributionPort(donorDuct, "Moved port").GlobalId = conflictingId;
        using var donorReader = new StringReader(donor.ToStepString());
        var moved = Assert.Single(IfcModel.Open(donorReader).AllPorts);
        Assert.True(moved.HostElement!.Ports.Remove(moved));
        var target = AddTarget();
        target.Ports.Add(moved);
        moved.HostElement = target;

        string? replacementId = null;
        for (int pass = 0; pass < 2; pass++)
        {
            string saved = imported.ToStepString();
            Assert.Empty(imported.SaveWarnings);
            using var reader = new StringReader(saved);
            var written = StepReader.Read(reader);
            var original = Assert.Single(written.OfType("IFCDUCTSEGMENT"), e => e.GetString(2) == "Original duct");
            var writtenTarget = Assert.Single(written.OfType(hostType), e => e.GetString(2) == "New host");
            var nests = written.OfType("IFCRELNESTS").ToArray();
            var originalNest = Assert.Single(nests, n => n.GetRef(4) == original.Id);
            Assert.NotEqual(conflictingId, originalNest.GetString(0));
            if (pass == 0) replacementId = originalNest.GetString(0);
            else Assert.Equal(replacementId, originalNest.GetString(0));
            var targetNest = Assert.Single(nests, n => n.GetRef(4) == writtenTarget.Id);
            var port = written.Find(Assert.Single(targetNest.GetRefList(5)))!;
            Assert.Equal("IFCDISTRIBUTIONPORT", port.Type);
            Assert.Equal(conflictingId, port.GetString(0));
            Assert.DoesNotContain(nests, n => n.GetString(0) == conflictingId);
            using var reopen = new StringReader(saved);
            imported = IfcModel.Open(reopen);
        }

        IfcElement AddTarget() => hostType switch
        {
            "IFCSPACE" => imported.AddSpace("New host"),
            "IFCOPENINGELEMENT" => imported.AddOpening(Assert.Single(imported.AllElements), "New host"),
            "IFCBUILDINGELEMENTPROXY" => imported.AddOpening(Assert.Single(imported.AllElements), "Opening",
                filling: new IfcElement { Id = 0, IfcType = hostType, Name = "New host" }).Filling!,
            _ => imported.AddExtrudedRectangle("New host", 250, 150, 2000, ifcType: hostType),
        };
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ConnectedPort_AssigningExistingPeerKeepsDirectedLink(IfcSchema schema)
    {
        var model = IfcModel.Create("Ports", schema);
        var sinkHost = model.AddExtrudedRectangle("Sink", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        var sourceHost = model.AddExtrudedRectangle("Source", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        var sink = IfcModel.AddDistributionPort(sinkHost, "Inlet", IfcFlowDirection.Sink);
        var source = IfcModel.AddDistributionPort(sourceHost, "Outlet", IfcFlowDirection.Source);
        IfcModel.ConnectPorts(sink, source);
        sink.ConnectedPort = sink.ConnectedPort;

        Assert.Same(sink, source.ConnectedPort);
        Assert.Same(source, sink.ConnectedPort);
        Assert.Contains(sinkHost, IfcModel.TraceConnectedElements(sourceHost));
        Assert.Equal((source.GlobalId, sink.GlobalId), Assert.Single(ReadPortLinks(model.ToStepString())));
    }

    [Fact]
    public void ConnectPorts_RepeatedPairIsTheConnectedPortAgainWithoutASecondLink()
    {
        var model = IfcModel.Create("Ports");
        IfcDistributionPort Port(string name) =>
            IfcModel.AddDistributionPort(model.AddExtrudedRectangle(name, 250, 150, 2000, ifcType: "IFCDUCTSEGMENT"), name);
        var (a, b, c, d) = (Port("A"), Port("B"), Port("C"), Port("D"));
        IfcModel.ConnectPorts(a, b);
        IfcModel.ConnectPorts(a, c);
        IfcModel.ConnectPorts(d, b);

        IfcModel.ConnectPorts(b, a);
        Assert.Same(b, a.ConnectedPort);
        Assert.Same(a, b.ConnectedPort);
        Assert.Equal(3, ReadPortLinks(model.ToStepString()).Length);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ConnectedPort_AssigningLastPeerKeepsBothLinksOfAChain(IfcSchema schema)
    {
        var model = IfcModel.Create("Ports", schema);
        IfcDistributionPort Port(string name, IfcFlowDirection flow) => IfcModel.AddDistributionPort(
            model.AddExtrudedRectangle(name, 250, 150, 2000, ifcType: "IFCDUCTSEGMENT"), name, flow);
        var a = Port("A", IfcFlowDirection.Source);
        var b = Port("B", IfcFlowDirection.SourceAndSink);
        var c = Port("C", IfcFlowDirection.Sink);
        IfcModel.ConnectPorts(a, b);
        IfcModel.ConnectPorts(b, c);
        var expected = ReadPortLinks(model.ToStepString());
        Assert.Equal(2, expected.Length);
        Assert.Same(c, b.ConnectedPort);

        b.ConnectedPort = b.ConnectedPort;

        Assert.Same(b, a.ConnectedPort);
        Assert.Same(b, c.ConnectedPort);
        Assert.Equal(expected, ReadPortLinks(model.ToStepString()));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Save_PreservesOrReportsTheRealizingElementOfAnImportedPortLink(IfcSchema schema, bool omitCoupling)
    {
        var model = IfcModel.Create("Ports", schema);
        var supply = model.AddExtrudedRectangle("Supply", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        var outlet = IfcModel.AddDistributionPort(supply, "Out", IfcFlowDirection.Source);
        var receiver = model.AddExtrudedRectangle("Receiver", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        var inlet = IfcModel.AddDistributionPort(receiver, "In", IfcFlowDirection.Sink);
        var coupling = model.AddExtrudedRectangle("Coupling", 250, 150, 50, ifcType: "IFCBUILDINGELEMENTPROXY");
        coupling.Solid = null;
        IfcModel.ConnectPorts(outlet, inlet);
        string source = model.ToStepString();
        using var stepReader = new StringReader(source);
        var step = StepReader.Read(stepReader);
        var relation = Assert.Single(step.OfType("IFCRELCONNECTSPORTS"));
        var realizing = Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXY"), e => e.GetString(2) == "Coupling");
        var args = relation.Arguments.ToArray();
        args[6] = $@"\N\#{realizing.Id}\F\";
        source = ReplaceEntity(source, relation, relation.Type, args);
        using var reader = new StringReader(source);
        var imported = IfcModel.Open(reader);
        var importedCoupling = Assert.Single(imported.AllElements, e => e.Name == "Coupling");
        if (omitCoupling) Assert.Single(imported.Storeys).Elements.Remove(importedCoupling);

        for (int i = 0; i < (omitCoupling ? 1 : 2); i++)
        {
            string resaved = imported.ToStepString();
            Assert.Equal((outlet.GlobalId, inlet.GlobalId), Assert.Single(ReadPortLinks(resaved)));
            using var savedReader = new StringReader(resaved);
            var saved = StepReader.Read(savedReader);
            var link = Assert.Single(saved.OfType("IFCRELCONNECTSPORTS"));
            if (omitCoupling)
            {
                Assert.Null(link.GetRef(6));
                var warning = Assert.Single(imported.SaveWarnings);
                Assert.Contains("Coupling", warning);
                Assert.Contains("RealizingElement", warning);
            }
            else
            {
                Assert.Equal(realizing.GetString(0), saved.Find(link.GetRef(6))?.GetString(0));
                Assert.Empty(imported.SaveWarnings);
                using var reopenReader = new StringReader(resaved);
                imported = IfcModel.Open(reopenReader);
            }
        }
    }

    [Theory]
    [InlineData("extract")]
    [InlineData("extract without sink")]
    [InlineData("extract without coupling")]
    [InlineData("merge same")]
    [InlineData("merge reopened")]
    public void Copy_KeepsPortNetworksOnRetainedHosts(string mode)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        IfcDistributionPort Port(string name, IfcFlowDirection flow) => IfcModel.AddDistributionPort(
            model.AddExtrudedRectangle(name, 250, 150, 2000, ifcType: "IFCDUCTSEGMENT"), name, flow, new IfcVector3(2, 3, 4));
        var a = Port("A", IfcFlowDirection.Source);
        var b = Port("B", IfcFlowDirection.SourceAndSink);
        var c = Port("C", IfcFlowDirection.Sink);
        model.AddExtrudedRectangle("Coupling", 250, 150, 50, ifcType: "IFCBUILDINGELEMENTPROXY");
        IfcModel.ConnectPorts(a, b);
        IfcModel.ConnectPorts(b, c);
        string source = model.ToStepString();
        using var generated = new StringReader(source);
        var step = StepReader.Read(generated);
        var first = Assert.Single(step.OfType("IFCRELCONNECTSPORTS"), r => step.Find(r.GetRef(4))!.GetString(2) == "A");
        var args = first.Arguments.ToArray();
        var coupling = Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXY"));
        args[6] = $"#{coupling.Id}";
        source = ReplaceEntity(source, first, first.Type, args);

        using var reader = new StringReader(source);
        using var independent = new StringReader(source);
        var imported = IfcModel.Open(reader);
        var copy = mode switch
        {
            "extract" => imported.Extract(_ => true),
            "extract without sink" => imported.Extract(e => e.Name != "C"),
            "extract without coupling" => imported.Extract(e => e.Name != "Coupling"),
            "merge same" => IfcModel.Merge([imported, imported]),
            _ => IfcModel.Merge([imported, IfcModel.Open(independent)]),
        };
        bool omitSink = mode == "extract without sink";
        bool omitCoupling = mode == "extract without coupling";
        int copies = mode.StartsWith("merge", StringComparison.Ordinal) ? 2 : 1;
        Assert.Equal(2, ReadPortLinks(imported.ToStepString()).Length);
        Assert.Equal((omitSink ? 2 : 3) * copies, copy.AllPorts.Count());
        Assert.All(copy.AllPorts, port =>
        {
            Assert.DoesNotContain(port, imported.AllPorts);
            Assert.Contains(port.HostElement!, copy.AllElements);
            Assert.Equal(new IfcVector3(2, 3, 4), port.Position);
        });

        using var saved = new StringReader(copy.ToStepString());
        var written = StepReader.Read(saved);
        var ids = written.Entities.Values.Select(e => e.GetString(0)).OfType<string>().Where(id => IfcGuid.Parse(id).HasValue).ToArray();
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
        var links = written.OfType("IFCRELCONNECTSPORTS").ToArray();
        Assert.Equal((omitSink ? 1 : 2) * copies, links.Length);
        Assert.All(links.GroupBy(link => link.GetRef(4)), group => Assert.Single(group));
        Assert.All(links.GroupBy(link => link.GetRef(5)), group => Assert.Single(group));
        var nests = written.OfType("IFCRELNESTS").ToDictionary(r => Assert.Single(r.GetRefList(5)));
        Assert.Equal((omitSink ? 2 : 3) * copies, nests.Count);
        foreach (var chain in links.GroupBy(r => written.Find(r.GetRef(4))!.GetString(2)))
            Assert.Equal(copies, chain.Count());
        foreach (var link in links)
        {
            var from = written.Find(link.GetRef(4))!;
            var to = written.Find(link.GetRef(5))!;
            bool firstLink = from.GetString(2) == "A";
            Assert.Equal(firstLink ? "B" : "C", to.GetString(2));
            Assert.Equal(from.GetString(0) == (firstLink ? a.GlobalId : b.GlobalId),
                to.GetString(0) == (firstLink ? b.GlobalId : c.GlobalId));
            Assert.Equal(from.GetString(2), written.Find(nests[from.Id].GetRef(4))!.GetString(2));
            Assert.Equal(to.GetString(2), written.Find(nests[to.Id].GetRef(4))!.GetString(2));
            if (firstLink && !omitCoupling)
            {
                var realizing = written.Find(link.GetRef(6))!;
                Assert.Equal("Coupling", realizing.GetString(2));
                Assert.Equal(from.GetString(0) == a.GlobalId, realizing.GetString(0) == coupling.GetString(0));
            }
            else Assert.Null(link.GetRef(6));
        }
        if (omitSink) Assert.Contains(copy.SaveWarnings, w => w.Contains("connection") && w.Contains("'C'"));
        else if (omitCoupling) Assert.Contains(copy.SaveWarnings, w => w.Contains("RealizingElement") && w.Contains("Coupling"));
        else Assert.Empty(copy.SaveWarnings);
    }

    [Fact]
    public void Copy_ReportsPortsOnOpeningsAndOpeningOnlyFillingsItDoesNotRetain()
    {
        var model = IfcModel.Create("Opening ports", IfcSchema.Ifc4);
        var wall = Assert.Single(model.Storeys).AddWall("Wall");
        var filling = model.AddExtrudedRectangle("Opening-only duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        var opening = model.AddOpening(wall, "Opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(250, 150), 300), filling: filling);
        Assert.True(Assert.Single(model.Storeys).Elements.Remove(filling));
        IfcModel.AddDistributionPort(opening, "Opening port");
        IfcModel.AddDistributionPort(filling, "Filling port");
        Assert.Equal(2, model.AllPorts.Count());

        foreach (var copy in new[] { model.Extract(_ => true), IfcModel.Merge([model, IfcModel.Create("Unrelated")]) })
        {
            Assert.Empty(copy.AllPorts);
            _ = copy.ToStepString();
            Assert.Contains(copy.SaveWarnings, w => w.Contains("'Opening'") && w.Contains("not copied"));
            Assert.Contains(copy.SaveWarnings, w => w.Contains("'Opening-only duct'") && w.Contains("not copied"));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Copy_ReportsThePortNetworkOfTheSpacesItDoesNotRetain(bool inSpaces)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        IfcElement Host(string name) => inSpaces
            ? model.AddSpace(name)
            : model.AddExtrudedRectangle(name, 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        var outlet = IfcModel.AddDistributionPort(Host("First host"), "Outlet", IfcFlowDirection.Source);
        var inlet = IfcModel.AddDistributionPort(Host("Second host"), "Inlet", IfcFlowDirection.Sink);
        IfcModel.ConnectPorts(outlet, inlet);
        using var reader = new StringReader(model.ToStepString());
        var imported = IfcModel.Open(reader);
        Assert.Equal(2, imported.AllPorts.Count());
        Assert.Empty(imported.SaveWarnings);

        var other = IfcModel.Create("Unrelated");
        var extracted = imported.Extract(_ => true);
        foreach (var copy in new[]
        {
            extracted, extracted.Extract(_ => true), IfcModel.Merge([imported, other]), IfcModel.Merge([other, extracted]),
        })
        {
            string saved = copy.ToStepString();
            using var savedReader = new StringReader(saved);
            var reopened = IfcModel.Open(savedReader);
            if (inSpaces)
            {
                Assert.Empty(reopened.AllPorts);
                Assert.Empty(ReadPortLinks(saved));
                Assert.Equal(2, copy.SaveWarnings.Count);
                Assert.Contains(copy.SaveWarnings, w => w.Contains("'First host'") && w.Contains("not copied"));
                Assert.Contains(copy.SaveWarnings, w => w.Contains("'Second host'") && w.Contains("not copied"));
            }
            else
            {
                Assert.Equal(2, reopened.AllPorts.Count());
                Assert.Single(ReadPortLinks(saved));
                Assert.Empty(copy.SaveWarnings);
            }
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void Copy_ReportsALinkHeldOnlyByAPortItDoesNotRetain(bool inSpace, bool heldByBothPorts)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var duct = model.AddExtrudedRectangle("Duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        var retained = IfcModel.AddDistributionPort(duct, "Retained port", IfcFlowDirection.Sink);
        IfcElement host = inSpace
            ? model.AddSpace("Office")
            : model.AddExtrudedRectangle("Other duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        var omitted = IfcModel.AddDistributionPort(host, "Omitted port", IfcFlowDirection.Source);
        omitted.ConnectedPort = retained;
        if (heldByBothPorts) retained.ConnectedPort = omitted;

        var copies = new List<IfcModel> { model.Extract(e => e.Name == "Duct") };
        // Merge keeps every element, so it leaves out only the space.
        if (inSpace) copies.Add(IfcModel.Merge([IfcModel.Create("Unrelated"), model, model]));
        foreach (var copy in copies)
        {
            _ = copy.ToStepString();
            var link = Assert.Single(copy.SaveWarnings, w => w.Contains("IFC port connection"));
            Assert.Contains("'Retained port'", link);
            Assert.Contains("'Omitted port'", link);
        }
    }

    [Fact]
    public void Copy_KeepsAnEarlierPortOmissionOfASpaceItDoesNotRetain()
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var duct = model.AddExtrudedRectangle("Duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        model.AddSpace("Office");
        IfcModel.AddDistributionPort(duct, "Template", IfcFlowDirection.Source);
        string source = model.ToStepString();
        using var generated = new StringReader(source);
        var step = StepReader.Read(generated);
        int typeId = step.Entities.Keys.Max() + 1;
        var nest = Assert.Single(step.OfType("IFCRELNESTS"));
        var args = nest.Arguments.ToArray();
        args[4] = $"#{typeId}";
        source = ReplaceEntity(source, nest, nest.Type, args);
        source = source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
            $"#{typeId}=IFCSPACETYPE('{IfcGuid.NewGuid()}',$,'Office type',$,$,$,$,$,$,.NOTDEFINED.,$);\n" +
            $"#{typeId + 1}=IFCRELDEFINESBYTYPE('{IfcGuid.NewGuid()}',$,$,$,(#{Assert.Single(step.OfType("IFCSPACE")).Id}),#{typeId});\n");
        using var reader = new StringReader(source);
        var imported = IfcModel.Open(reader);
        _ = imported.ToStepString();
        var warning = Assert.Single(imported.SaveWarnings);
        Assert.Contains("IFCSPACETYPE", warning);

        var extracted = imported.Extract(_ => true);
        foreach (var copy in new[] { extracted, extracted.Extract(_ => true), IfcModel.Merge([extracted, IfcModel.Create("Unrelated")]) })
        {
            _ = copy.ToStepString();
            Assert.Equal(warning, Assert.Single(copy.SaveWarnings));
        }
    }

    [Fact]
    public void Merge_ConvertsPortsInADifferentLengthUnit()
    {
        var target = IfcModel.Create("Target", IfcSchema.Ifc4);
        target.LengthUnit = IfcLengthUnit.Metre;

        IfcModel DuctWithPort(IfcLengthUnit unit, double x)
        {
            var model = IfcModel.Create("Duct model", IfcSchema.Ifc4);
            model.LengthUnit = unit;
            var duct = model.AddExtrudedRectangle("Duct", x, x, 2 * x, ifcType: "IFCDUCTSEGMENT");
            IfcModel.AddDistributionPort(duct, "Inlet", IfcFlowDirection.Sink, new IfcVector3(x, 0, 0), IfcVector3.UnitX);
            using var reader = new StringReader(model.ToStepString());
            return IfcModel.Open(reader);
        }

        foreach (var source in new[] { DuctWithPort(IfcLengthUnit.Metre, 1), DuctWithPort(IfcLengthUnit.Millimetre, 1000) })
        {
            using var output = new StringReader(IfcModel.Merge([target, source]).ToStepString());
            var reopened = IfcModel.Open(output);
            Assert.Equal(IfcLengthUnit.Metre, reopened.LengthUnit);
            var port = Assert.Single(reopened.AllPorts);
            Assert.Equal(new IfcVector3(1, 0, 0), port.Position);
            Assert.Equal(IfcVector3.UnitX, port.Direction);
            Assert.Equal("Duct", port.HostElement!.Name);
            Assert.Equal(2, port.HostElement.Mesh!.BoundingBox.Max.Z, 9);
        }

        var tooFar = DuctWithPort(IfcLengthUnit.Metre, 1);
        Assert.Single(tooFar.AllPorts).Position = new IfcVector3(1e306, 0, 0);
        target.LengthUnit = IfcLengthUnit.Millimetre;
        var error = Assert.Throws<InvalidDataException>(() => IfcModel.Merge([target, tooFar]));
        Assert.Contains("'Inlet'", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, 1, false)]
    [InlineData(2, 2, false)]
    [InlineData(2, 1, false)]
    [InlineData(1, 1, true)]
    [InlineData(80, 75, false)]
    [InlineData(80, 75, true)]
    public void Merge_KeepsCrossInputPortLinksWithoutSharingCopies(int sources, int sinks, bool usePeer)
    {
        var upstream = IfcModel.Create("Upstream", IfcSchema.Ifc4);
        var downstream = IfcModel.Create("Downstream", IfcSchema.Ifc4);
        var source = IfcModel.AddDistributionPort(
            upstream.AddExtrudedRectangle("Source duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT"),
            "Outlet", IfcFlowDirection.Source);
        var sink = IfcModel.AddDistributionPort(
            downstream.AddExtrudedRectangle("Sink duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT"),
            "Inlet", IfcFlowDirection.Sink);
        if (usePeer) source.ConnectedPort = sink;
        else IfcModel.ConnectPorts(source, sink);

        var merged = IfcModel.Merge(Enumerable.Repeat(upstream, sources).Concat(Enumerable.Repeat(downstream, sinks)));
        var copiedSources = merged.AllPorts.Where(port => port.FlowDirection == IfcFlowDirection.Source).ToArray();
        var copiedSinks = merged.AllPorts.Where(port => port.FlowDirection == IfcFlowDirection.Sink).ToArray();
        Assert.Equal(sources, copiedSources.Length);
        Assert.Equal(sinks, copiedSinks.Length);
        for (int i = 0; i < sinks; i++)
        {
            Assert.Same(copiedSinks[i], copiedSources[i].ConnectedPort);
            if (!usePeer) Assert.Same(copiedSources[i], copiedSinks[i].ConnectedPort);
        }
        Assert.All(copiedSources.Skip(sinks), port => Assert.Null(port.ConnectedPort));

        var output = merged.ToStepString();
        var links = ReadPortLinks(output);
        Assert.Equal(sinks, links.Length);
        Assert.Equal((source.GlobalId, sink.GlobalId), links[0]);
        Assert.Equal(links.Length, links.Select(link => link.Item1).Distinct().Count());
        Assert.Equal(links.Length, links.Select(link => link.Item2).Distinct().Count());
        using var reader = new StringReader(output);
        var reopened = IfcModel.Open(reader);
        Assert.Equal(sources + sinks, reopened.AllPorts.Count());
        Assert.All(reopened.AllPorts.Where(port => port.FlowDirection == IfcFlowDirection.Sink), port =>
        {
            Assert.Equal("Sink duct", port.HostElement!.Name);
            Assert.Equal("Source duct", port.ConnectedPort!.HostElement!.Name);
            Assert.Same(port, port.ConnectedPort.ConnectedPort);
        });
        if (sources == sinks) Assert.Empty(merged.SaveWarnings);
        else Assert.Single(merged.SaveWarnings, warning => warning.Contains("endpoint was not copied"));
    }

    // The partial input holds the upstream duct only, so its copy must not take the inlet of the complete input.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Merge_LinksPortCopiesOfTheSameInputFirst(bool completeFirst, bool usePeer)
    {
        var complete = IfcModel.Create("Complete", IfcSchema.Ifc4);
        var completeStorey = complete.AddStorey("Complete storey", 3000);
        var upstream = complete.AddExtrudedRectangle("Source duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT", storey: completeStorey);
        var downstream = complete.AddExtrudedRectangle("Sink duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT", storey: completeStorey);
        var source = IfcModel.AddDistributionPort(upstream, "Outlet", IfcFlowDirection.Source);
        var sink = IfcModel.AddDistributionPort(downstream, "Inlet", IfcFlowDirection.Sink);
        if (usePeer) source.ConnectedPort = sink;
        else IfcModel.ConnectPorts(source, sink);
        var partial = IfcModel.Create("Partial", IfcSchema.Ifc4);
        partial.AddElement(upstream, partial.AddStorey("Partial storey", 9000));

        var merged = IfcModel.Merge(completeFirst ? [complete, partial] : [partial, complete]);
        using var reader = new StringReader(merged.ToStepString());
        var reopened = IfcModel.Open(reader);
        var network = Assert.Single(reopened.Storeys, storey => storey.Name == "Complete storey").Elements;
        Assert.Equal(2, network.Count);
        var inlet = Assert.Single(Assert.Single(network, element => element.Name == "Sink duct").Ports);
        Assert.Contains(inlet.ConnectedPort!.HostElement!, network);
        var alone = Assert.Single(Assert.Single(reopened.Storeys, storey => storey.Name == "Partial storey").Elements);
        Assert.Null(Assert.Single(alone.Ports).ConnectedPort);
        Assert.Contains("endpoint was not copied", Assert.Single(merged.SaveWarnings));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Merge_KeepsARealizingElementFromAnotherInput(int couplingCopies)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var outlet = IfcModel.AddDistributionPort(
            model.AddExtrudedRectangle("Supply", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT"), "Out", IfcFlowDirection.Source);
        var inlet = IfcModel.AddDistributionPort(
            model.AddExtrudedRectangle("Receiver", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT"), "In", IfcFlowDirection.Sink);
        model.AddExtrudedRectangle("Coupling", 250, 150, 50, ifcType: "IFCBUILDINGELEMENTPROXY");
        IfcModel.ConnectPorts(outlet, inlet);
        string source = model.ToStepString();
        using var stepReader = new StringReader(source);
        var step = StepReader.Read(stepReader);
        var relation = Assert.Single(step.OfType("IFCRELCONNECTSPORTS"));
        var args = relation.Arguments.ToArray();
        args[6] = $"#{Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXY")).Id}";
        using var reader = new StringReader(ReplaceEntity(source, relation, relation.Type, args));
        var ducts = IfcModel.Open(reader);
        var coupling = Assert.Single(ducts.AllElements, element => element.Name == "Coupling");
        Assert.True(Assert.Single(ducts.Storeys).Elements.Remove(coupling));
        var fittings = IfcModel.Create("Fittings", IfcSchema.Ifc4);
        fittings.AddElement(coupling);

        var merged = IfcModel.Merge(Enumerable.Repeat(fittings, couplingCopies).Prepend(ducts));
        using var saved = new StringReader(merged.ToStepString());
        var written = StepReader.Read(saved);
        Assert.Equal(couplingCopies, written.OfType("IFCBUILDINGELEMENTPROXY").Count());
        var link = Assert.Single(written.OfType("IFCRELCONNECTSPORTS"));
        if (couplingCopies == 1)
        {
            Assert.Equal(coupling.GlobalId, written.Find(link.GetRef(6))!.GetString(0));
            Assert.Empty(merged.SaveWarnings);
        }
        else
        {
            Assert.Null(link.GetRef(6));
            Assert.Contains("several copies", Assert.Single(merged.SaveWarnings));
        }
    }

    private static (string?, string?)[] ReadPortLinks(string saved)
    {
        using var reader = new StringReader(saved);
        var step = StepReader.Read(reader);
        return step.OfType("IFCRELCONNECTSPORTS").Select(rel =>
            (step.Find(rel.GetRef(4))!.GetString(0), step.Find(rel.GetRef(5))!.GetString(0))).ToArray();
    }

    // A port's placement is relative to its host's placement, and its axis needs a reference direction beside it
    // (IfcAxis2Placement3D). Small and large nonzero scales must give the same unit axis as the written one
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 0, 0, 1)]
    [InlineData(IfcSchema.Ifc4, 0, 0, -1)]
    [InlineData(IfcSchema.Ifc4, 1, 0, 0)]
    [InlineData(IfcSchema.Ifc2x3, -1, 0, 0)]
    [InlineData(IfcSchema.Ifc4, 0, 1, 0)]
    [InlineData(IfcSchema.Ifc4, 0.6, 0, 0.8)]
    [InlineData(IfcSchema.Ifc2x3, 0, 1e-8, 0)]
    [InlineData(IfcSchema.Ifc4, 1e-8, 0, 0)]
    [InlineData(IfcSchema.Ifc2x3, 1e155, 0, 0)]
    [InlineData(IfcSchema.Ifc4, 0, 3e200, 4e200)]
    public void SaveAndOpen_WritesAPortPlacementThatTheSchemaAccepts(IfcSchema schema, double x, double y, double z)
    {
        var model = IfcModel.Create("Ports", schema);
        var storey = model.AddStorey("Level 2", 3000);
        var duct = model.AddExtrudedRectangle("Duct", 250, 150, 2000, new IfcVector3(500, 400, 0), storey: storey);
        var position = new IfcVector3(500, 400, 5000);
        var direction = new IfcVector3(x, y, z);
        IfcModel.AddDistributionPort(duct, "End", IfcFlowDirection.Source, position, direction);
        var expectedAxis = UnitDirection(x, y, z);

        string saved = model.ToStepString();
        using (var reader = new StringReader(saved))
        {
            var step = StepReader.Read(reader);
            var port = Assert.Single(step.OfType("IFCDISTRIBUTIONPORT"));
            var placement = step.Find(port.GetRef(5))!;
            Assert.Equal("IFCLOCALPLACEMENT", placement.Type);

            // PlacementRelTo is the host's own placement
            // IFC4 nests the port in its element; IFC2X3 connects it
            StepEntity host;
            if (schema == IfcSchema.Ifc4)
            {
                Assert.Empty(step.OfType("IFCRELCONNECTSPORTTOELEMENT"));
                var nesting = Assert.Single(step.OfType("IFCRELNESTS"));
                Assert.Equal([port.Id], nesting.GetRefList(5));
                host = step.Find(nesting.GetRef(4))!;
            }
            else
            {
                Assert.Empty(step.OfType("IFCRELNESTS"));
                host = step.Find(Assert.Single(step.OfType("IFCRELCONNECTSPORTTOELEMENT")).GetRef(5))!;
            }
            Assert.NotNull(placement.GetRef(0));
            Assert.Equal(host.GetRef(5), placement.GetRef(0));

            var frame = step.Find(placement.GetRef(1))!;
            Assert.Equal("IFCAXIS2PLACEMENT3D", frame.Type);
            var axis = Direction(step, frame.GetRef(1));
            var reference = Direction(step, frame.GetRef(2));
            Assert.Equal(expectedAxis.X, axis.X, 12);
            Assert.Equal(expectedAxis.Y, axis.Y, 12);
            Assert.Equal(expectedAxis.Z, axis.Z, 12);
            Assert.Equal(0, IfcVector3.Dot(axis, reference), 12);
            Assert.Equal(1, reference.Length, 12);
        }

        using var reopened = new StringReader(saved);
        var loaded = Assert.Single(Assert.Single(IfcModel.Open(reopened).AllElements, e => e.Name == "Duct").Ports);
        Assert.Equal(position, loaded.Position);
        Assert.Equal(expectedAxis.X, loaded.Direction.X, 12);
        Assert.Equal(expectedAxis.Y, loaded.Direction.Y, 12);
        Assert.Equal(expectedAxis.Z, loaded.Direction.Z, 12);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void SaveAndOpen_WritesAZeroDirectionPortWithoutAnAxis(IfcSchema schema)
    {
        var model = IfcModel.Create("Ports", schema);
        var storey = model.AddStorey("Level 2", 3000);
        var duct = model.AddExtrudedRectangle("Duct", 250, 150, 2000, new IfcVector3(500, 400, 0), storey: storey);
        var position = new IfcVector3(500, 400, 5000);
        IfcModel.AddDistributionPort(duct, "End", IfcFlowDirection.Source, position, IfcVector3.Zero);

        string saved = model.ToStepString();
        using (var reader = new StringReader(saved))
        {
            var step = StepReader.Read(reader);
            var port = Assert.Single(step.OfType("IFCDISTRIBUTIONPORT"));
            var placement = step.Find(port.GetRef(5))!;
            var frame = step.Find(placement.GetRef(1))!;
            Assert.Equal("IFCAXIS2PLACEMENT3D", frame.Type);
            Assert.Null(frame.GetRef(1));
            Assert.Null(frame.GetRef(2));
        }

        using var reopened = new StringReader(saved);
        var loaded = Assert.Single(Assert.Single(IfcModel.Open(reopened).AllElements, e => e.Name == "Duct").Ports);
        Assert.Equal(position, loaded.Position);
        Assert.Equal(IfcVector3.UnitZ, loaded.Direction);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, double.NaN, 1.0, 0.0)]
    [InlineData(IfcSchema.Ifc4, double.NaN, 1.0, 0.0)]
    [InlineData(IfcSchema.Ifc2x3, double.PositiveInfinity, 1.0, 0.0)]
    [InlineData(IfcSchema.Ifc4, double.PositiveInfinity, 1.0, 0.0)]
    [InlineData(IfcSchema.Ifc2x3, 1.0, double.NegativeInfinity, 0.0)]
    [InlineData(IfcSchema.Ifc4, 1.0, 0.0, double.NegativeInfinity)]
    public void Save_RejectsANonFinitePortDirection(IfcSchema schema, double x, double y, double z)
    {
        var model = IfcModel.Create("Ports", schema);
        var duct = model.AddExtrudedRectangle("Duct", 250, 150, 2000);
        IfcModel.AddDistributionPort(duct, "End", IfcFlowDirection.Source, direction: new IfcVector3(x, y, z));

        using var writer = new StringWriter();
        var error = Assert.Throws<InvalidDataException>(() => model.Save(writer));
        Assert.Contains("Distribution port 'End' direction must be finite", error.Message);
        Assert.Empty(writer.ToString());
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_WritesTheExactPortPositionAndRejectsANonFiniteOne(IfcSchema schema)
    {
        var model = IfcModel.Create("Ports", schema);
        var duct = model.AddExtrudedRectangle("Duct", 250, 150, 2000);
        var position = new IfcVector3(4e-7, 1.23456789, -2000);
        var port = IfcModel.AddDistributionPort(duct, "End", IfcFlowDirection.Source, position);
        using var reader = new StringReader(model.ToStepString());
        Assert.Equal(position, Assert.Single(IfcModel.Open(reader).AllPorts).Position);

        foreach (var invalid in new[] { new IfcVector3(double.PositiveInfinity, 0, 0), new IfcVector3(0, double.NaN, 0), new IfcVector3(0, 0, double.NegativeInfinity) })
        {
            port.Position = invalid;
            using var writer = new StringWriter();
            Assert.Contains("Distribution port 'End' position must be finite", Assert.Throws<InvalidDataException>(() => model.Save(writer)).Message);
            Assert.Empty(writer.ToString());
        }
    }

    // Print separators around a coordinate list or one of its numbers, of a point or a direction, are not part of the value
    [Theory]
    [InlineData(@"\N\({0},{1},{2})\F\")]
    [InlineData(@"(\N\{0},{1}\F\,\N\ {2} \F\)")]
    public void Open_ReadsCoordinatesWithPrintSeparators(string list)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var duct = model.AddExtrudedRectangle("Duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        IfcModel.AddDistributionPort(duct, "End", IfcFlowDirection.Source, new IfcVector3(64, 25, 7), new IfcVector3(0, 0.6, 0.8));
        string source = model.ToStepString();
        using var plain = new StringReader(source);
        var expected = IfcModel.Open(plain);
        using var stepReader = new StringReader(source);
        foreach (var entity in StepReader.Read(stepReader).Entities.Values.Where(e => e.Type is "IFCCARTESIANPOINT" or "IFCDIRECTION"))
        {
            var parts = StepEntity.ParseArguments(entity.GetRaw(0)![1..^1]);
            if (parts.Count == 3)
                source = ReplaceEntity(source, entity, entity.Type, [string.Format(System.Globalization.CultureInfo.InvariantCulture, list, parts[0], parts[1], parts[2])]);
        }
        using var reader = new StringReader(source);
        var decorated = IfcModel.Open(reader);
        var port = Assert.Single(decorated.AllPorts);
        Assert.Equal(new IfcVector3(64, 25, 7), port.Position);
        Assert.Equal(Assert.Single(expected.AllPorts).Direction, port.Direction);
        Assert.Equal(PortFrame(expected.ToStepString()), PortFrame(decorated.ToStepString()));
        Assert.Equal(Assert.Single(expected.AllElements).Mesh!.BoundingBox, Assert.Single(decorated.AllElements).Mesh!.BoundingBox);
    }

    // The reference direction changes at fixed distances from +X and -X. These axes are one binary64 step past such a
    // limit and lose that step in the fifteen digits of the file, so the frame must be chosen from the written axis
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void SaveOpenSave_KeepsThePortFrameOfAnAxisNextToAReferenceLimit(IfcSchema schema)
    {
        double belowPlusXLimit = Math.BitDecrement(1e-9), aboveMinusXLimit = Math.BitIncrement(1e-12);
        IfcVector3[] directions =
        [
            new(1, 0, belowPlusXLimit),
            new(1, belowPlusXLimit, 0),
            new(-1, 0, aboveMinusXLimit),
        ];
        var model = IfcModel.Create("Ports", schema);
        var storey = model.AddStorey("Level 2", 3000);
        var duct = model.AddExtrudedRectangle("Duct", 250, 150, 2000, new IfcVector3(500, 400, 0), storey: storey);
        for (int i = 0; i < directions.Length; i++)
            IfcModel.AddDistributionPort(duct, $"P{i}", IfcFlowDirection.Source, new IfcVector3(500, 400, 5000), directions[i]);

        string first = model.ToStepString();
        using var reader = new StringReader(first);
        string second = IfcModel.Open(reader).ToStepString();

        var expected = PortFrames(first);
        Assert.Equal(directions.Length, expected.Count);
        var actual = PortFrames(second);
        Assert.Equal(expected.Count, actual.Count);
        foreach (var (before, after) in expected.Zip(actual))
        {
            Assert.Equal(before.Name, after.Name);
            Assert.Equal(before.Axis, after.Axis);
            // IFC projects the reference direction onto the plane perpendicular to the connector axis.
            var beforeY = IfcVector3.Cross(before.Axis, before.RefDirection).Normalized();
            var afterY = IfcVector3.Cross(after.Axis, after.RefDirection).Normalized();
            Assert.InRange((beforeY - afterY).Length, 0, 1e-14);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void Save_PreservesAnImportedPortsWorldReferenceAxis(IfcSchema schema, bool rotateHost)
    {
        var model = IfcModel.Create("Ports", schema);
        var host = model.AddExtrudedRectangle("Duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        var position = new IfcVector3(10, 20, 30);
        IfcModel.AddDistributionPort(host, "End", IfcFlowDirection.Source, position);
        string source = model.ToStepString();
        using var stepReader = new StringReader(source);
        var step = StepReader.Read(stepReader);
        var port = Assert.Single(step.OfType("IFCDISTRIBUTIONPORT"));
        var placement = step.Find(port.GetRef(5))!;
        var frame = step.Find(placement.GetRef(1))!;
        int directionId = step.Entities.Keys.Max() + 1;
        int hostFrameId = directionId + 1;
        string direction = $"#{directionId}=IFCDIRECTION((0.,1.,0.));\n";
        if (rotateHost)
        {
            var hostPlacement = step.Find(placement.GetRef(0))!;
            var hostFrame = step.Find(hostPlacement.GetRef(1))!;
            direction += $"#{hostFrameId}=IFCAXIS2PLACEMENT3D({hostFrame.Arguments[0]},{frame.Arguments[1]},#{directionId});\n";
            source = ReplaceEntity(source, hostPlacement, hostPlacement.Type, [hostPlacement.Arguments[0], $"#{hostFrameId}"]);
            position = new IfcVector3(-20, 10, 30);
        }
        else
            source = ReplaceEntity(source, frame, frame.Type, [frame.Arguments[0], frame.Arguments[1], $"#{directionId}"]);
        source = source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal), direction);

        for (int i = 0; i < 2; i++)
        {
            using var reader = new StringReader(source);
            var imported = IfcModel.Open(reader);
            Assert.Equal(position, Assert.Single(imported.AllPorts).Position);
            source = imported.ToStepString();
            var saved = Assert.Single(PortFrames(source));
            Assert.Equal(IfcVector3.UnitZ, saved.Axis);
            Assert.Equal(IfcVector3.UnitY, saved.RefDirection);
        }
    }

    private static List<(string? Name, IfcVector3 Axis, IfcVector3 RefDirection)> PortFrames(string saved)
    {
        using var reader = new StringReader(saved);
        var step = StepReader.Read(reader);
        return step.OfType("IFCDISTRIBUTIONPORT").Select(port =>
        {
            var frame = step.Find(step.Find(port.GetRef(5))!.GetRef(1))!;
            return (port.GetString(2), Direction(step, frame.GetRef(1)), Direction(step, frame.GetRef(2)));
        }).OrderBy(f => f.Item1, StringComparer.Ordinal).ToList();
    }

    // Unit direction of (x, y, z), scaled first so that squared lengths neither overflow nor underflow
    private static IfcVector3 UnitDirection(double x, double y, double z)
    {
        double scale = Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z)));
        double sx = x / scale, sy = y / scale, sz = z / scale;
        double length = Math.Sqrt(sx * sx + sy * sy + sz * sz);
        return new IfcVector3(sx / length, sy / length, sz / length);
    }

    private static IfcVector3 Direction(StepFile step, int? id)
    {
        var entity = step.Find(id);
        Assert.NotNull(entity);
        Assert.Equal("IFCDIRECTION", entity.Type);
        return ReadVector(entity);
    }

    private static IfcVector3 ReadVector(StepEntity entity)
    {
        var ratios = entity.GetRaw(0)!.Trim('(', ')').Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        return new IfcVector3(ratios[0], ratios[1], ratios[2]);
    }

    // IFC4 nests ports in their element, which need not be a distribution element; a file that connects them, as
    // IFC2X3 and earlier IfcIO versions did, still reads, and one element's ports keep their order
    [Theory]
    [InlineData(IfcSchema.Ifc4, "IfcBuildingElementProxy")]
    [InlineData(IfcSchema.Ifc4, "IfcDuctSegment")]
    [InlineData(IfcSchema.Ifc2x3, "IfcBuildingElementProxy")]
    public void SaveAndOpen_KeepPortsOfAnyElementInTheirOrder(IfcSchema schema, string ifcType)
    {
        var model = IfcModel.Create("Ports", schema);
        var host = model.AddExtrudedRectangle("Host", 250, 150, 2000, ifcType: ifcType);
        IfcModel.AddDistributionPort(host, "In", IfcFlowDirection.Sink, new IfcVector3(0, 0, 0), -IfcVector3.UnitZ);
        IfcModel.AddDistributionPort(host, "Out", IfcFlowDirection.Source, new IfcVector3(0, 0, 2000), IfcVector3.UnitZ);

        using var reader = new StringReader(model.ToStepString());
        var loaded = Assert.Single(IfcModel.Open(reader).AllElements, e => e.Name == "Host");
        Assert.Equal(ifcType.ToUpperInvariant(), loaded.IfcType);
        Assert.Equal(["In", "Out"], loaded.Ports.Select(p => p.Name));
        Assert.All(loaded.Ports, p => Assert.Same(loaded, p.HostElement));
    }

    // An IFC4 file may nest a port in its element, as IfcOpenShell and recent exporters do, or connect it, as IFC2X3 and
    // earlier IfcIO versions did; both read
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Open_ReadsIfc4PortsNestedInOrConnectedToTheirElement(bool nested)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var host = model.AddExtrudedRectangle("Host", 250, 150, 2000);
        IfcModel.AddDistributionPort(host, "End", IfcFlowDirection.Source, new IfcVector3(0, 0, 2000), IfcVector3.UnitZ);
        string saved = model.ToStepString();
        int hostId, portId;
        using (var reader = new StringReader(saved))
        {
            var step = StepReader.Read(reader);
            portId = Assert.Single(step.OfType("IFCDISTRIBUTIONPORT")).Id;
            hostId = Assert.Single(step.Entities.Values, e => e.Arguments.Count > 5 && e.GetString(2) == "Host").Id;
        }
        // Replace whichever relation the writer used with the one under test
        var relation = System.Text.RegularExpressions.Regex.Match(saved, @"#(\d+)=IFCREL(NESTS|CONNECTSPORTTOELEMENT)\([^\n]*\);");
        Assert.True(relation.Success);
        string replacement = nested
            ? $"#{relation.Groups[1].Value}=IFCRELNESTS('3p1DSAuKb3CB0b5Egt5PN_',$,$,$,#{hostId},(#{portId}));"
            : $"#{relation.Groups[1].Value}=IFCRELCONNECTSPORTTOELEMENT('3p1DSAuKb3CB0b5Egt5PN_',$,$,$,#{portId},#{hostId});";

        using var edited = new StringReader(saved.Replace(relation.Value, replacement, StringComparison.Ordinal));
        var loaded = Assert.Single(IfcModel.Open(edited).AllElements, e => e.Name == "Host");
        Assert.Same(loaded, Assert.Single(loaded.Ports).HostElement);
    }

    // IFC4 IfcDistributionPort has ten attributes: FlowDirection, PredefinedType and SystemType come after the placement and
    // representation, and PredefinedType and SystemType are written as $ when unset
    [Fact]
    public void SaveAndOpen_WritesAnIfc4PortWithTenAttributesAndItsEnumerations()
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var duct = model.AddExtrudedRectangle("Duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        var typed = IfcModel.AddDistributionPort(duct, "Typed", IfcFlowDirection.Source, new IfcVector3(0, 0, 2000), IfcVector3.UnitZ);
        typed.PredefinedType = "DUCT";
        typed.SystemType = "VENTILATION";
        IfcModel.AddDistributionPort(duct, "Plain", IfcFlowDirection.Sink, new IfcVector3(0, 0, 0), -IfcVector3.UnitZ);

        string saved = model.ToStepString();
        using (var reader = new StringReader(saved))
        {
            var step = StepReader.Read(reader);
            var ports = step.OfType("IFCDISTRIBUTIONPORT").ToDictionary(p => p.GetString(2)!);
            Assert.All(ports.Values, p => Assert.Equal(10, p.Arguments.Count));

            var entity = ports["Typed"];
            Assert.Null(entity.GetRaw(4));
            Assert.Equal(".SOURCE.", entity.GetRaw(7));
            Assert.Equal(".DUCT.", entity.GetRaw(8));
            Assert.Equal(".VENTILATION.", entity.GetRaw(9));

            var plain = ports["Plain"];
            Assert.Equal(".SINK.", plain.GetRaw(7));
            Assert.Null(plain.GetRaw(8));
            Assert.Null(plain.GetRaw(9));
        }

        using var reopened = new StringReader(saved);
        var loaded = Assert.Single(IfcModel.Open(reopened).AllElements, e => e.Name == "Duct");
        var loadedTyped = loaded.Ports.Single(p => p.Name == "Typed");
        Assert.Equal("DUCT", loadedTyped.PredefinedType);
        Assert.Equal("VENTILATION", loadedTyped.SystemType);
        var loadedPlain = loaded.Ports.Single(p => p.Name == "Plain");
        Assert.Null(loadedPlain.PredefinedType);
        Assert.Null(loadedPlain.SystemType);
    }

    // The attribute layout is checked against a port written by hand, not by the writer: the port keeps its identifiers
    // and placement, and its type and system values are the last two enumeration arguments
    [Theory]
    [InlineData("$", "DUCT", "VENTILATION", null)]
    [InlineData("'Lab Ventilation A'", "USERDEFINED", "USERDEFINED", "Lab Ventilation A")]
    [InlineData("'Auxiliary circuit'", "USERDEFINED", null, "Auxiliary circuit")]
    [InlineData("$", "DUCT", "VENTILATION", null, true)]
    [InlineData(@"\N\$\F\", "DUCT", "VENTILATION", null)]
    [InlineData(@"\N\'Lab ''A'''\F\", "USERDEFINED", "USERDEFINED", "Lab 'A'")]
    public void SaveAndOpen_KeepsNativeIfc4PortObjectTypeAndEnums(string objectType, string predefinedType, string? systemType,
        string? objectTypeText, bool decorateEnums = false)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var duct = model.AddExtrudedRectangle("Duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        IfcModel.AddDistributionPort(duct, "End", IfcFlowDirection.Source, new IfcVector3(0, 0, 2000), IfcVector3.UnitZ);
        string saved = model.ToStepString();

        int portId, ownerId, placementId;
        string guid;
        using (var reader = new StringReader(saved))
        {
            var entity = Assert.Single(StepReader.Read(reader).OfType("IFCDISTRIBUTIONPORT"));
            portId = entity.Id;
            guid = entity.GetString(0)!;
            ownerId = entity.GetRef(1)!.Value;
            placementId = entity.GetRef(5)!.Value;
        }

        // GlobalId, OwnerHistory, Name, Description, ObjectType, ObjectPlacement, Representation, FlowDirection, PredefinedType, SystemType
        string typeToken = decorateEnums ? $@"\N\.{predefinedType}." : $".{predefinedType}.";
        string systemToken = systemType is null ? "$" : decorateEnums ? $@".{systemType}.\F\" : $".{systemType}.";
        string handWritten = $"#{portId}=IFCDISTRIBUTIONPORT('{guid}',#{ownerId},'End',$,{objectType},#{placementId},$,.SOURCE.,{typeToken},{systemToken});";
        string original = System.Text.RegularExpressions.Regex.Match(saved, $@"#{portId}=IFCDISTRIBUTIONPORT\([^\n]*\);").Value;
        Assert.NotEmpty(original);
        string edited = saved.Replace(original, handWritten, StringComparison.Ordinal);

        using var editedReader = new StringReader(edited);
        var imported = IfcModel.Open(editedReader);
        var element = Assert.Single(imported.AllElements, e => e.Name == "Duct");
        var loaded = Assert.Single(element.Ports);
        Assert.Equal(IfcFlowDirection.Source, loaded.FlowDirection);
        Assert.Equal(objectTypeText, loaded.ObjectType);
        Assert.Equal(predefinedType, loaded.PredefinedType);
        Assert.Equal(systemType, loaded.SystemType);
        Assert.Equal(IfcPortAttachment.Nested, loaded.Attachment);

        // Saving the reopened model writes the same ten attributes with the enumerations kept
        using var resavedReader = new StringReader(imported.ToStepString());
        var resavedPort = Assert.Single(StepReader.Read(resavedReader).OfType("IFCDISTRIBUTIONPORT"));
        Assert.Equal(10, resavedPort.Arguments.Count);
        Assert.Equal(objectTypeText, resavedPort.GetString(4));
        Assert.Equal($".{predefinedType}.", resavedPort.GetRaw(8));
        Assert.Equal(systemType is null ? null : $".{systemType}.", resavedPort.GetRaw(9));

        imported.Schema = IfcSchema.Ifc2x3;
        string legacy = imported.ToStepString();
        using var legacyStepReader = new StringReader(legacy);
        var legacyPort = Assert.Single(StepReader.Read(legacyStepReader).OfType("IFCDISTRIBUTIONPORT"));
        Assert.Equal(8, legacyPort.Arguments.Count);
        string? legacyLabel = systemType is null or "USERDEFINED" ? objectTypeText ?? systemType : systemType;
        Assert.Equal(legacyLabel, legacyPort.GetString(4));
        using var legacyReader = new StringReader(legacy);
        var migratedPort = Assert.Single(IfcModel.Open(legacyReader).AllPorts);
        Assert.Equal(guid, migratedPort.GlobalId);
        Assert.Equal(legacyLabel, migratedPort.SystemType);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4, "VENTILATION", null, ".VENTILATION.")]
    [InlineData(IfcSchema.Ifc4, "Lab Ventilation A", "Lab Ventilation A", ".USERDEFINED.")]
    [InlineData(IfcSchema.Ifc2x3, "VENTILATION", "VENTILATION", null)]
    [InlineData(IfcSchema.Ifc2x3, "Lab Ventilation A", "Lab Ventilation A", null)]
    public void SaveAndOpen_KeepsLegacyPortSystemLabel(IfcSchema schema, string label, string? objectType, string? systemType)
    {
        var model = IfcModel.Create("Ports", schema);
        var duct = model.AddExtrudedRectangle("Duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        IfcModel.AddDistributionPort(duct, "End", IfcFlowDirection.Source);
        string saved = model.ToStepString();
        var original = System.Text.RegularExpressions.Regex.Match(saved, @"#(\d+)=IFCDISTRIBUTIONPORT\([^\n]*\);");
        Assert.True(original.Success);
        using var reader = new StringReader(saved);
        var entity = Assert.Single(StepReader.Read(reader).OfType("IFCDISTRIBUTIONPORT"));
        string legacy = $"#{entity.Id}=IFCDISTRIBUTIONPORT('{entity.GetString(0)}',#{entity.GetRef(1)},'End',$,'{label}',#{entity.GetRef(5)},$,.SOURCE.);";
        using var edited = new StringReader(saved.Replace(original.Value, legacy, StringComparison.Ordinal));
        var imported = IfcModel.Open(edited);
        Assert.Equal(label, Assert.Single(imported.AllPorts).SystemType);

        string resaved = imported.ToStepString();
        using var resavedReader = new StringReader(resaved);
        var port = Assert.Single(StepReader.Read(resavedReader).OfType("IFCDISTRIBUTIONPORT"));
        Assert.Equal(schema == IfcSchema.Ifc4 ? 10 : 8, port.Arguments.Count);
        Assert.Equal(objectType, port.GetString(4));
        Assert.Equal(systemType, port.GetRaw(9));
        using var reopenedReader = new StringReader(resaved);
        var reopened = Assert.Single(IfcModel.Open(reopenedReader).AllPorts);
        Assert.Equal(systemType?.Trim('.') ?? label, reopened.SystemType);
        Assert.Equal(schema == IfcSchema.Ifc4 ? objectType : null, reopened.ObjectType);
    }

    [Theory]
    [InlineData("Lab Ventilation A", "USERDEFINED", "Lab Ventilation A")]
    [InlineData("VENTILATION", "VENTILATION", null)]
    public void SaveAndOpen_KeepsPortSystemLabelThroughIfc4Migration(string label, string ifc4System, string? ifc4ObjectType)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc2x3);
        var duct = model.AddExtrudedRectangle("Duct", 250, 150, 2000, ifcType: "IFCFLOWSEGMENT");
        var original = IfcModel.AddDistributionPort(duct, "End", IfcFlowDirection.Source, systemType: label);
        using var legacySource = new StringReader(model.ToStepString());
        var migrated = IfcModel.Open(legacySource);
        migrated.Schema = IfcSchema.Ifc4;
        using var ifc4Source = new StringReader(migrated.ToStepString());
        var reopened = IfcModel.Open(ifc4Source);
        var port = Assert.Single(reopened.AllPorts);
        Assert.Equal(original.GlobalId, port.GlobalId);
        Assert.Equal(ifc4System, port.SystemType);
        Assert.Equal(ifc4ObjectType, port.ObjectType);

        reopened.Schema = IfcSchema.Ifc2x3;
        string legacy = reopened.ToStepString();
        using var stepReader = new StringReader(legacy);
        Assert.Equal(label, Assert.Single(StepReader.Read(stepReader).OfType("IFCDISTRIBUTIONPORT")).GetString(4));
        using var legacyReopened = new StringReader(legacy);
        Assert.Equal(label, Assert.Single(IfcModel.Open(legacyReopened).AllPorts).SystemType);
    }

    // A dynamically attached port stays IFCRELCONNECTSPORTTOELEMENT and a fixed port stays IFCRELNESTS, on the same
    // distribution element, through a save and a reopen
    [Theory]
    [InlineData("IfcDuctSegment", "IFCDUCTSEGMENT", 9)]
    [InlineData("IfcPipeSegment", "IFCPIPESEGMENT", 9)]
    [InlineData("IFCFLOWSEGMENT", "IFCFLOWSEGMENT", 8)]
    public void SaveAndOpen_KeepsDynamicAndFixedIfc4PortAttachmentsOnADistributionElement(string ifcType, string expectedType, int arity)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var host = model.AddExtrudedRectangle("Host", 250, 150, 2000, ifcType: ifcType);
        var dynamicPort = IfcModel.AddDistributionPort(host, "Dynamic", IfcFlowDirection.Source, new IfcVector3(0, 0, 2000), IfcVector3.UnitZ);
        dynamicPort.Attachment = IfcPortAttachment.Connected;
        IfcModel.AddDistributionPort(host, "Fixed", IfcFlowDirection.Sink, new IfcVector3(0, 0, 0), -IfcVector3.UnitZ);

        string saved = model.ToStepString();
        AssertMixedAttachments(saved, expectedType, arity);

        using var reader = new StringReader(saved);
        var loaded = Assert.Single(IfcModel.Open(reader).AllElements, e => e.Name == "Host");
        Assert.Equal(IfcPortAttachment.Connected, loaded.Ports.Single(p => p.Name == "Dynamic").Attachment);
        Assert.Equal(IfcPortAttachment.Nested, loaded.Ports.Single(p => p.Name == "Fixed").Attachment);
        Assert.All(loaded.Ports, p => Assert.Same(loaded, p.HostElement));

        // Saving the reopened model keeps both relationship kinds
        using var resavedReader = new StringReader(saved);
        AssertMixedAttachments(IfcModel.Open(resavedReader).ToStepString(), expectedType, arity);
    }

    // IFC2X3 declares no duct or pipe segment occurrence, whatever the case of the model's class name
    [Theory]
    [InlineData("IfcDuctSegment")]
    [InlineData("IfcPipeSegment")]
    [InlineData("IfcFlowSegment")]
    public void SaveAndOpen_ConnectsIfc2x3PortsToAFlowSegment(string ifcType)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc2x3);
        var segment = model.AddExtrudedRectangle("Host", 250, 150, 2000, ifcType: ifcType);
        IfcModel.AddDistributionPort(segment, "End", IfcFlowDirection.Source, new IfcVector3(0, 0, 2000), IfcVector3.UnitZ);

        string saved = model.ToStepString();
        using var reader = new StringReader(saved);
        var step = StepReader.Read(reader);
        var host = Assert.Single(step.OfType("IFCFLOWSEGMENT"));
        Assert.Empty(step.OfType("IFCDUCTSEGMENT"));
        Assert.Empty(step.OfType("IFCPIPESEGMENT"));
        Assert.Equal(host.Id, Assert.Single(step.OfType("IFCRELCONNECTSPORTTOELEMENT")).GetRef(5));

        using var reopened = new StringReader(saved);
        var loaded = Assert.Single(IfcModel.Open(reopened).AllElements, e => e.Name == "Host");
        Assert.Equal("End", Assert.Single(loaded.Ports).Name);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4, "IfcOpeningElement")]
    [InlineData(IfcSchema.Ifc2x3, "IfcOpeningElement")]
    [InlineData(IfcSchema.Ifc2x3, "IfcReinforcingBar")]
    public void SaveAndOpen_KeepsUnrelatedMixedCaseOccurrenceAsProxy(IfcSchema schema, string ifcType)
    {
        var model = IfcModel.Create("Occurrences", schema);
        model.AddExtrudedRectangle("Standalone", 250, 150, 2000, ifcType: ifcType);

        using var reader = new StringReader(model.ToStepString());
        var loaded = Assert.Single(IfcModel.Open(reader).AllElements, e => e.Name == "Standalone");
        Assert.Equal("IFCBUILDINGELEMENTPROXY", loaded.IfcType);
        Assert.NotNull(loaded.GetEffectiveMesh());
    }

    // Other bodiless occurrences are not imported, but dropping this one would drop its port without a word
    [Theory]
    [InlineData(IfcPortAttachment.Nested, true)]
    [InlineData(IfcPortAttachment.Connected, true)]
    [InlineData(IfcPortAttachment.Nested, false)]
    public void Open_KeepsAnElementWithoutABodyOnlyForItsPorts(IfcPortAttachment attachment, bool hasPort)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var segment = model.AddExtrudedRectangle("Host", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        segment.Solid = null;
        if (hasPort) IfcModel.AddDistributionPort(segment, "End", IfcFlowDirection.Source).Attachment = attachment;
        string source = model.ToStepString();
        var duct = Assert.Single(StepReader.Read(new StringReader(source)).OfType("IFCDUCTSEGMENT"));
        Assert.Null(duct.GetRef(6));
        var args = duct.Arguments.ToArray();
        args[8] = ".STORAGE.";
        source = source.Replace($"#{duct.Id}=IFCDUCTSEGMENT({duct.RawArgs});",
            $"#{duct.Id}=IFCTANK({string.Join(',', args)});", StringComparison.Ordinal);

        using var reader = new StringReader(source);
        var imported = IfcModel.Open(reader);
        if (!hasPort)
        {
            Assert.DoesNotContain(imported.AllElements, e => e.Name == "Host");
            return;
        }
        for (int save = 0; save < 2; save++)
        {
            var host = Assert.Single(imported.AllElements);
            Assert.Equal("IFCTANK", host.IfcType);
            Assert.Null(host.GetEffectiveMesh());
            var port = Assert.Single(host.Ports);
            Assert.Same(host, port.HostElement);
            Assert.Equal(("End", attachment), (port.Name, port.Attachment));

            string saved = imported.ToStepString();
            Assert.Empty(imported.SaveWarnings);
            var step = StepReader.Read(new StringReader(saved));
            var tank = Assert.Single(step.OfType("IFCTANK"));
            Assert.Equal(host.GlobalId, tank.GetString(0));
            Assert.Null(tank.GetRef(6));
            Assert.Equal(".STORAGE.", tank.GetRaw(8));
            int portId = Assert.Single(step.OfType("IFCDISTRIBUTIONPORT")).Id;
            if (attachment == IfcPortAttachment.Connected)
            {
                var connection = Assert.Single(step.OfType("IFCRELCONNECTSPORTTOELEMENT"));
                Assert.Equal(portId, connection.GetRef(4));
                Assert.Equal(tank.Id, connection.GetRef(5));
                Assert.Empty(step.OfType("IFCRELNESTS"));
            }
            else
            {
                var nest = Assert.Single(step.OfType("IFCRELNESTS"));
                Assert.Equal(tank.Id, nest.GetRef(4));
                Assert.Equal(portId, Assert.Single(nest.GetRefList(5)));
                Assert.Empty(step.OfType("IFCRELCONNECTSPORTTOELEMENT"));
            }
            imported = IfcModel.Open(new StringReader(saved));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveAndOpen_KeepsNestedPortsWithPrintSeparators(bool removeBody)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var duct = model.AddExtrudedRectangle("Host", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        IfcModel.AddDistributionPort(duct, "In", IfcFlowDirection.Sink);
        IfcModel.AddDistributionPort(duct, "Out", IfcFlowDirection.Source);
        string source = model.ToStepString();
        using var stepReader = new StringReader(source);
        var step = StepReader.Read(stepReader);
        var nesting = Assert.Single(step.OfType("IFCRELNESTS"));
        var nestedIds = nesting.GetRefList(5);
        Assert.Equal(2, nestedIds.Count);
        var args = nesting.Arguments.ToArray();
        args[5] = $@"(\N\#{nestedIds[0]},#{nestedIds[1]})";
        if (removeBody)
        {
            // A tank without a Body is only kept if host discovery sees its port relationship.
            var occurrence = Assert.Single(step.OfType("IFCDUCTSEGMENT"));
            var tank = occurrence.Arguments.ToArray();
            tank[6] = "$";
            source = source.Replace($"#{occurrence.Id}=IFCDUCTSEGMENT({occurrence.RawArgs});",
                $"#{occurrence.Id}=IFCTANK({string.Join(',', tank)});", StringComparison.Ordinal);
            args[4] = $@"\F\{args[4]}\N\";
            args[5] = $@"\N\(\N\#{nestedIds[0]},#{nestedIds[1]}\F\)\F\";
        }
        source = source.Replace($"#{nesting.Id}=IFCRELNESTS({nesting.RawArgs});",
            $"#{nesting.Id}=IFCRELNESTS({string.Join(',', args)});", StringComparison.Ordinal);

        using var reader = new StringReader(source);
        var imported = IfcModel.Open(reader);
        var host = Assert.Single(imported.AllElements, e => e.Name == "Host");
        Assert.Equal(removeBody ? "IFCTANK" : "IFCDUCTSEGMENT", host.IfcType);
        AssertPorts(host);
        using var resaved = new StringReader(imported.ToStepString());
        AssertPorts(Assert.Single(IfcModel.Open(resaved).AllElements, e => e.Name == "Host"));

        static void AssertPorts(IfcElement host)
        {
            Assert.Equal(["In", "Out"], host.Ports.Select(p => p.Name));
            Assert.All(host.Ports, p =>
            {
                Assert.Same(host, p.HostElement);
                Assert.Equal(IfcPortAttachment.Nested, p.Attachment);
            });
        }
    }

    [Theory]
    [InlineData("IFCTANK")]
    [InlineData("IFCFAN")]
    public void SaveAndOpen_KeepsDynamicAndFixedPortsOnARetainedDistributionHost(string hostType)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var segment = model.AddExtrudedRectangle("Host", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        IfcModel.AddDistributionPort(segment, "Dynamic", IfcFlowDirection.Source).Attachment = IfcPortAttachment.Connected;
        IfcModel.AddDistributionPort(segment, "Fixed", IfcFlowDirection.Sink);
        // Substitute an IFC4 distribution occurrence with the same argument layout and optional PredefinedType.
        using var reader = new StringReader(model.ToStepString().Replace("=IFCDUCTSEGMENT(", $"={hostType}(", StringComparison.Ordinal));
        var imported = IfcModel.Open(reader);
        var host = Assert.Single(imported.AllElements, e => e.Name == "Host");
        Assert.Equal(hostType, host.IfcType);
        Assert.Equal(IfcPortAttachment.Connected, host.Ports.Single(p => p.Name == "Dynamic").Attachment);
        Assert.Equal(IfcPortAttachment.Nested, host.Ports.Single(p => p.Name == "Fixed").Attachment);

        for (int save = 0; save < 2; save++)
        {
            string saved = imported.ToStepString();
            using var stepReader = new StringReader(saved);
            var step = StepReader.Read(stepReader);
            int hostId = Assert.Single(step.OfType(hostType)).Id;
            var dynamicLink = Assert.Single(step.OfType("IFCRELCONNECTSPORTTOELEMENT"));
            Assert.Equal(hostId, dynamicLink.GetRef(5));
            Assert.Equal("Dynamic", step.Find(dynamicLink.GetRef(4))!.GetString(2));
            var nest = Assert.Single(step.OfType("IFCRELNESTS"));
            Assert.Equal(hostId, nest.GetRef(4));
            Assert.Equal("Fixed", step.Find(Assert.Single(nest.GetRefList(5)))!.GetString(2));
            Assert.Empty(imported.SaveWarnings);
            using var reopenReader = new StringReader(saved);
            imported = IfcModel.Open(reopenReader);
            host = Assert.Single(imported.AllElements);
            Assert.Equal(IfcPortAttachment.Connected, host.Ports.Single(p => p.Name == "Dynamic").Attachment);
            Assert.Equal(IfcPortAttachment.Nested, host.Ports.Single(p => p.Name == "Fixed").Attachment);
        }
    }

    // IFC2X3 connects every port, also to fittings. That alone does not indicate a dynamic attachment.
    [Fact]
    public void MigrateSchema_NestsThePortOfAnIfc2x3Fitting()
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc2x3);
        var segment = model.AddExtrudedRectangle("Host", 250, 150, 2000, ifcType: "IFCFLOWSEGMENT");
        IfcModel.AddDistributionPort(segment, "End", IfcFlowDirection.Source);
        using var reader = new StringReader(model.ToStepString().Replace("=IFCFLOWSEGMENT(", "=IFCFLOWFITTING(", StringComparison.Ordinal));
        var imported = IfcModel.Open(reader);
        var host = Assert.Single(imported.AllElements, e => e.Name == "Host");
        Assert.Equal("IFCFLOWFITTING", host.IfcType);
        Assert.Equal(IfcPortAttachment.Nested, Assert.Single(host.Ports).Attachment);

        IfcPatch.MigrateSchema(imported, IfcSchema.Ifc4);
        using var saved = new StringReader(imported.ToStepString());
        var step = StepReader.Read(saved);
        Assert.Empty(step.OfType("IFCRELCONNECTSPORTTOELEMENT"));
        var nest = Assert.Single(step.OfType("IFCRELNESTS"));
        Assert.Equal(Assert.Single(step.OfType("IFCFLOWFITTING")).Id, nest.GetRef(4));
        Assert.Equal(Assert.Single(step.OfType("IFCDISTRIBUTIONPORT")).Id, Assert.Single(nest.GetRefList(5)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MigrateSchema_NestsLegacyFlowSegmentPortUnlessExplicitlySetDynamic(bool setDynamic)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc2x3);
        var host = model.AddExtrudedRectangle("Host", 250, 150, 2000, ifcType: "IFCFLOWSEGMENT");
        IfcModel.AddDistributionPort(host, "End", IfcFlowDirection.Source);
        using var legacy = new StringReader(model.ToStepString());
        var imported = IfcModel.Open(legacy);
        IfcPatch.MigrateSchema(model, IfcSchema.Ifc4);
        Assert.Empty(ReadDynamicLinks(model));

        IfcPatch.MigrateSchema(imported, IfcSchema.Ifc4);
        if (setDynamic) Assert.Single(imported.AllPorts).Attachment = IfcPortAttachment.Connected;
        var links = ReadDynamicLinks(imported);
        if (setDynamic) Assert.Single(links);
        else Assert.Empty(links);

        static StepEntity[] ReadDynamicLinks(IfcModel model)
        {
            using var reader = new StringReader(model.ToStepString());
            var step = StepReader.Read(reader);
            var segment = Assert.Single(step.OfType("IFCFLOWSEGMENT"));
            var port = Assert.Single(step.OfType("IFCDISTRIBUTIONPORT"));
            var dynamicLinks = step.OfType("IFCRELCONNECTSPORTTOELEMENT").ToArray();
            if (dynamicLinks.Length == 0)
            {
                var nest = Assert.Single(step.OfType("IFCRELNESTS"));
                Assert.Equal(segment.Id, nest.GetRef(4));
                Assert.Equal(port.Id, Assert.Single(nest.GetRefList(5)));
            }
            else
            {
                var link = Assert.Single(dynamicLinks);
                Assert.Equal(port.Id, link.GetRef(4));
                Assert.Equal(segment.Id, link.GetRef(5));
            }
            return dynamicLinks;
        }
    }

    private static void AssertPortsNestedInTheProxy(string saved, params string[][] groups)
    {
        using var stepReader = new StringReader(saved);
        var step = StepReader.Read(stepReader);
        Assert.Empty(step.OfType("IFCRELCONNECTSPORTTOELEMENT"));
        int hostId = Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXY")).Id;
        var nests = step.OfType("IFCRELNESTS").ToArray();
        Assert.Equal(groups.Length, nests.Length);
        for (int i = 0; i < groups.Length; i++)
        {
            Assert.Equal(hostId, nests[i].GetRef(4));
            Assert.Equal(groups[i], nests[i].GetRefList(5).Select(id => step.Find(id)!.GetString(2)));
        }

        using var reader = new StringReader(saved);
        var host = Assert.Single(IfcModel.Open(reader).AllElements, e => e.Name == "Host");
        Assert.Equal(groups.SelectMany(group => group), host.Ports.Select(p => p.Name));
        Assert.All(host.Ports, p => Assert.Equal(IfcPortAttachment.Nested, p.Attachment));
    }

    // IFC4 connects a port only to a distribution element, so a connected port on any other element is nested
    [Fact]
    public void Save_ReportsDynamicAttachmentWasNestedOnABodilessNonDistributionHost()
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var furniture = model.AddExtrudedRectangle("Furniture host", 250, 150, 2000, ifcType: "IFCFURNITURE");
        furniture.Solid = null;
        IfcModel.AddDistributionPort(furniture, "Inlet", IfcFlowDirection.Sink).Attachment = IfcPortAttachment.Connected;

        string saved = model.ToStepString();
        var step = StepReader.Read(new StringReader(saved));
        var host = Assert.Single(step.OfType("IFCFURNITURE"));
        Assert.Null(host.GetRef(6));
        Assert.Equal(host.Id, Assert.Single(step.OfType("IFCRELNESTS")).GetRef(4));
        Assert.Empty(step.OfType("IFCRELCONNECTSPORTTOELEMENT"));
        var warning = Assert.Single(model.SaveWarnings);
        Assert.Contains("Furniture host", warning);
        Assert.Contains("Inlet", warning);
        Assert.Contains("IFCFURNITURE, not a distribution element", warning);
        var reopened = Assert.Single(IfcModel.Open(new StringReader(saved)).AllElements);
        Assert.Equal("IFCFURNITURE", reopened.IfcType);
        Assert.Equal(IfcPortAttachment.Nested, Assert.Single(reopened.Ports).Attachment);
    }

    [Fact]
    public void SaveAndOpen_NestsAConnectedPortOnANonDistributionElementInIfc4()
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var proxy = model.AddExtrudedRectangle("Proxy", 250, 150, 2000, ifcType: "IfcBuildingElementProxy");
        var port = IfcModel.AddDistributionPort(proxy, "End", IfcFlowDirection.Source, new IfcVector3(0, 0, 2000), IfcVector3.UnitZ);
        port.Attachment = IfcPortAttachment.Connected;

        string saved = model.ToStepString();
        using var reader = new StringReader(saved);
        var step = StepReader.Read(reader);
        Assert.Empty(step.OfType("IFCRELCONNECTSPORTTOELEMENT"));
        var nesting = Assert.Single(step.OfType("IFCRELNESTS"));
        Assert.Equal("Proxy", step.Find(nesting.GetRef(4))!.GetString(2));

        using var reopened = new StringReader(saved);
        var loaded = Assert.Single(IfcModel.Open(reopened).AllElements, e => e.Name == "Proxy");
        Assert.Equal(IfcPortAttachment.Nested, Assert.Single(loaded.Ports).Attachment);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4, true, false)]
    [InlineData(IfcSchema.Ifc4, false, false)]
    [InlineData(IfcSchema.Ifc4, true, true)]
    [InlineData(IfcSchema.Ifc4, false, true)]
    [InlineData(IfcSchema.Ifc2x3, true, false)]
    [InlineData(IfcSchema.Ifc2x3, false, false)]
    [InlineData(IfcSchema.Ifc2x3, true, true)]
    [InlineData(IfcSchema.Ifc2x3, false, true)]
    public void SaveAndOpen_ReusesTheDuctOccurrenceForItsOpeningAndPort(IfcSchema schema, bool ductFirst, bool otherStorey)
    {
        var model = IfcModel.Create("Ports", schema);
        var firstStorey = model.AddStorey("Ground");
        var secondStorey = otherStorey ? model.AddStorey("Upper", 3000) : firstStorey;
        var first = ductFirst ? AddDuct(firstStorey) : AddWall(firstStorey);
        var second = ductFirst ? AddWall(secondStorey) : AddDuct(secondStorey);
        string ductStorey = otherStorey && !ductFirst ? "Upper" : "Ground";
        string wallStorey = otherStorey && ductFirst ? "Upper" : "Ground";
        var duct = ductFirst ? first : second;
        var wall = ductFirst ? second : first;
        duct.GlobalId = IfcGuid.NewGuid();
        var position = new IfcVector3(125, 15, 1000);
        IfcModel.AddDistributionPort(duct, "Dynamic", IfcFlowDirection.Source, position).Attachment = IfcPortAttachment.Connected;
        model.AddOpening(wall, "Service opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(250, 150), 300), filling: duct);

        string saved = model.ToStepString();
        AssertSingleOccurrence(saved);
        using var reader = new StringReader(saved);
        var reopened = IfcModel.Open(reader);
        var loadedDuct = Assert.Single(reopened.AllElements, e => e.GlobalId == duct.GlobalId);
        Assert.Same(loadedDuct, Assert.Single(reopened.AllOpenings).Filling);
        var port = Assert.Single(reopened.AllPorts);
        Assert.Same(loadedDuct, port.HostElement);
        Assert.Equal(position, port.Position);
        AssertSingleOccurrence(reopened.ToStepString());

        void AssertSingleOccurrence(string source)
        {
            using var stepReader = new StringReader(source);
            var step = StepReader.Read(stepReader);
            var occurrence = Assert.Single(step.OfType(schema == IfcSchema.Ifc4 ? "IFCDUCTSEGMENT" : "IFCFLOWSEGMENT"));
            Assert.Equal(duct.GlobalId, occurrence.GetString(0));
            var filling = Assert.Single(step.OfType("IFCRELFILLSELEMENT"));
            var connection = Assert.Single(step.OfType("IFCRELCONNECTSPORTTOELEMENT"));
            Assert.Equal(occurrence.Id, filling.GetRef(5));
            Assert.Equal(occurrence.Id, connection.GetRef(5));
            var port = step.Find(connection.GetRef(4))!;
            Assert.Equal(occurrence.GetRef(5), PlacementParent(step, port));
            var containment = Assert.Single(step.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), c => c.GetRefList(4).Contains(occurrence.Id));
            Assert.Single(containment.GetRefList(4), id => id == occurrence.Id);
            Assert.Equal(ductStorey, step.Find(containment.GetRef(5))!.GetString(2));

            // The filling is placed relative to its opening, the opening to the wall and the wall to its storey
            var opening = Assert.Single(step.OfType("IFCOPENINGELEMENT"));
            var host = Assert.Single(step.OfType("IFCWALL"));
            Assert.Equal(opening.GetRef(5), PlacementParent(step, occurrence));
            Assert.Equal(host.GetRef(5), PlacementParent(step, opening));
            Assert.Equal(Assert.Single(step.OfType("IFCBUILDINGSTOREY"), s => s.GetString(2) == wallStorey).GetRef(5), PlacementParent(step, host));
        }

        IfcElement AddDuct(IfcBuildingStorey storey) => model.AddExtrudedRectangle("Duct", 250, 150, 2000, storey: storey, ifcType: "IfcDuctSegment");
        IfcElement AddWall(IfcBuildingStorey storey) => model.AddExtrudedRectangle("Wall", 300, 4000, 2700, storey: storey, ifcType: "IFCWALL");
    }

    private static int? PlacementParent(StepFile step, StepEntity product) => step.Find(product.GetRef(5))!.GetRef(0);

    [Theory]
    [InlineData(IfcSchema.Ifc4)]
    [InlineData(IfcSchema.Ifc2x3)]
    public void SaveAndOpen_KeepsThePortAndConnectionOfAnOpening(IfcSchema targetSchema)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var host = model.AddExtrudedRectangle("Host", 300, 4000, 2700, ifcType: "IFCBUILDINGELEMENTPROXY");
        var duct = model.AddExtrudedRectangle("Duct", 250, 150, 1000, ifcType: "IFCDUCTSEGMENT");
        var opening = model.AddOpening(host, "Service opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(250, 150), 300));
        opening.GlobalId = IfcGuid.NewGuid();
        var position = new IfcVector3(25, 15, 150);
        var inlet = IfcModel.AddDistributionPort(host, "Opening inlet", IfcFlowDirection.Sink, position);
        var outlet = IfcModel.AddDistributionPort(duct, "Duct outlet", IfcFlowDirection.Source);
        IfcModel.ConnectPorts(outlet, inlet);

        // Build the input independently of whether the writer knows how to attach a port to an opening.
        string source = model.ToStepString();
        using var generated = new StringReader(source);
        var step = StepReader.Read(generated);
        var openingEntity = Assert.Single(step.OfType("IFCOPENINGELEMENT"));
        var portEntity = Assert.Single(step.OfType("IFCDISTRIBUTIONPORT"), e => e.GetString(0) == inlet.GlobalId);
        var nesting = Assert.Single(step.OfType("IFCRELNESTS"), e => e.GetRefList(5).Contains(portEntity.Id));
        var nestArgs = nesting.Arguments.ToArray();
        nestArgs[4] = $"#{openingEntity.Id}";
        source = ReplaceEntity(source, nesting, nesting.Type, nestArgs);
        var placement = step.Find(portEntity.GetRef(5))!;
        source = ReplaceEntity(source, placement, placement.Type, [$"#{openingEntity.GetRef(5)}", placement.Arguments[1]]);

        using var input = new StringReader(source);
        var imported = IfcModel.Open(input);
        AssertOpeningPort(imported);
        imported.Schema = targetSchema;
        string saved = imported.ToStepString();
        using var savedReader = new StringReader(saved);
        var written = StepReader.Read(savedReader);
        var writtenOpening = Assert.Single(written.OfType("IFCOPENINGELEMENT"));
        Assert.Equal(opening.GlobalId, writtenOpening.GetString(0));
        var link = Assert.Single(written.OfType("IFCRELCONNECTSPORTS"));
        Assert.Equal(outlet.GlobalId, written.Find(link.GetRef(4))!.GetString(0));
        var writtenInlet = written.Find(link.GetRef(5))!;
        Assert.Equal(inlet.GlobalId, writtenInlet.GetString(0));
        Assert.Equal(writtenOpening.GetRef(5), PlacementParent(written, writtenInlet));
        if (targetSchema == IfcSchema.Ifc4)
            Assert.Equal(writtenInlet.Id, Assert.Single(written.OfType("IFCRELNESTS"), e => e.GetRef(4) == writtenOpening.Id).GetRefList(5).Single());
        else
            Assert.Equal(writtenOpening.Id, Assert.Single(written.OfType("IFCRELCONNECTSPORTTOELEMENT"), e => e.GetRef(4) == writtenInlet.Id).GetRef(5));

        using var reopened = new StringReader(saved);
        AssertOpeningPort(IfcModel.Open(reopened));

        void AssertOpeningPort(IfcModel loaded)
        {
            var loadedOpening = Assert.Single(loaded.AllOpenings);
            var loadedInlet = Assert.Single(loadedOpening.Ports);
            Assert.Same(loadedOpening, loadedInlet.HostElement);
            Assert.Equal(inlet.GlobalId, loadedInlet.GlobalId);
            Assert.Equal(position, loadedInlet.Position);
            var loadedOutlet = Assert.Single(Assert.Single(loaded.AllElements, e => e.Name == "Duct").Ports);
            Assert.Equal(outlet.GlobalId, loadedOutlet.GlobalId);
            Assert.Equal(new[] { inlet.GlobalId, outlet.GlobalId }.Order(), loaded.AllPorts.Select(p => p.GlobalId).Order());
            Assert.Contains(loadedOpening, IfcModel.TraceConnectedElements(loadedOutlet.HostElement!));
            Assert.Same(loadedOutlet, loadedInlet.ConnectedPort);
            Assert.Same(loadedInlet, loadedOutlet.ConnectedPort);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    public void Save_RefusesOneFillingForTwoOpeningsWithoutReplacingDestination(IfcSchema schema, bool inStorey)
    {
        var model = IfcModel.Create("Fillings", schema);
        var first = model.AddExtrudedRectangle("First wall", 300, 4000, 2700);
        var second = model.AddExtrudedRectangle("Second wall", 300, 4000, 2700);
        var filling = model.AddExtrudedRectangle("Shared filling", 250, 150, 300);
        if (!inStorey) Assert.True(Assert.Single(model.Storeys).Elements.Remove(filling));
        Assert.Null(filling.GlobalId);
        model.AddOpening(first, "First opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(250, 150), 300), filling: filling);
        using var control = new StringReader(model.ToStepString());
        Assert.Single(StepReader.Read(control).OfType("IFCRELFILLSELEMENT"));
        model.AddOpening(second, "Second opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(250, 150), 300), filling: filling);

        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "existing content");
            var error = Assert.Throws<InvalidDataException>(() => model.Save(path));
            Assert.Contains("Shared filling", error.Message, StringComparison.Ordinal);
            Assert.Equal("existing content", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // The space is written before the element on the later storey that bounds it
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void SaveAndOpen_KeepsTheSpaceBoundaryOfAFillingOnALaterStorey(IfcSchema schema)
    {
        var model = IfcModel.Create("Ports", schema);
        var ground = model.AddStorey("Ground");
        var upper = model.AddStorey("Upper", 3000);
        var wall = model.AddExtrudedRectangle("Wall", 300, 4000, 2700, storey: ground, ifcType: "IFCWALL");
        var duct = model.AddExtrudedRectangle("Duct", 250, 150, 2000, storey: upper, ifcType: "IfcDuctSegment");
        IfcModel.AddDistributionPort(duct, "Dynamic", IfcFlowDirection.Source).Attachment = IfcPortAttachment.Connected;
        model.AddOpening(wall, "Service opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(250, 150), 300), filling: duct);
        model.AddSpace("Office", storey: ground).Boundaries.Add(new IfcSpaceBoundary { Name = "Duct boundary", RelatedBuildingElement = duct });

        string saved = model.ToStepString();
        using var stepReader = new StringReader(saved);
        var step = StepReader.Read(stepReader);
        var occurrence = Assert.Single(step.OfType(schema == IfcSchema.Ifc4 ? "IFCDUCTSEGMENT" : "IFCFLOWSEGMENT"));
        var boundary = Assert.Single(step.OfType("IFCRELSPACEBOUNDARY"));
        Assert.Equal(Assert.Single(step.OfType("IFCSPACE")).Id, boundary.GetRef(4));
        Assert.Equal(occurrence.Id, boundary.GetRef(5));
        Assert.Equal(occurrence.Id, Assert.Single(step.OfType("IFCRELFILLSELEMENT")).GetRef(5));
        Assert.Equal(occurrence.Id, Assert.Single(step.OfType("IFCRELCONNECTSPORTTOELEMENT")).GetRef(5));

        using var reader = new StringReader(saved);
        var loaded = IfcModel.Open(reader);
        Assert.Same(Assert.Single(loaded.AllElements, e => e.Name == "Duct"),
            Assert.Single(Assert.Single(loaded.AllSpaces).Boundaries).RelatedBuildingElement);
    }

    // Two walls that fill each other's openings, or one that fills its own, must not be placed relative to themselves
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveAndOpen_EndsAPlacementCycleOfFillingsAtTheStorey(bool twoWalls)
    {
        var model = IfcModel.Create("Cycle", IfcSchema.Ifc4);
        var first = model.AddExtrudedRectangle("First", 300, 4000, 2700, ifcType: "IFCWALL");
        var second = twoWalls ? model.AddExtrudedRectangle("Second", 300, 4000, 2700, ifcType: "IFCWALL") : first;
        model.AddOpening(first, "First opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(250, 150), 300), filling: second);
        if (twoWalls) model.AddOpening(second, "Second opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(250, 150), 300), filling: first);

        string saved = model.ToStepString();
        using var stepReader = new StringReader(saved);
        var step = StepReader.Read(stepReader);
        var storeyPlacement = Assert.Single(step.OfType("IFCBUILDINGSTOREY")).GetRef(5);
        Assert.Single(step.OfType("IFCWALL"), wall => PlacementParent(step, wall) == storeyPlacement);
        Assert.Equal(twoWalls ? 2 : 1, step.OfType("IFCRELFILLSELEMENT").Count());

        using var reader = new StringReader(saved);
        Assert.All(IfcModel.Open(reader).AllElements, wall => Assert.NotNull(wall.GetEffectiveMesh()));
    }

    // A filling that was not added to a storey is written with its opening, and its ports, properties and quantities with it
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void SaveAndOpen_WritesThePortsAndSetsOfAFillingOutsideTheStoreys(IfcSchema schema)
    {
        var model = IfcModel.Create("Ports", schema);
        var wall = model.AddExtrudedRectangle("Wall", 300, 4000, 2700, ifcType: "IFCWALL");
        var duct = model.AddExtrudedRectangle("Duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        var damper = new IfcElement { Id = 100, Name = "Damper", IfcType = "IFCDAMPER", Solid = duct.Solid };
        damper.GetOrCreatePropertySet("Pset_DamperCommon").Add("Status", "New");
        damper.GetOrCreateQuantitySet("Qto_DamperBaseQuantities").AddArea("GrossArea", 1.95);
        model.AddOpening(wall, "Service opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(250, 150), 300), filling: damper);
        IfcModel.ConnectPorts(IfcModel.AddDistributionPort(damper, "In", IfcFlowDirection.Sink),
            IfcModel.AddDistributionPort(duct, "Out", IfcFlowDirection.Source));
        Assert.Equal(["Out", "In"], model.AllPorts.Select(p => p.Name));

        using var reader = new StringReader(model.ToStepString());
        var loaded = IfcModel.Open(reader);
        Assert.Equal(2, loaded.AllPorts.Count()); // The filling is also in a storey now.
        var loadedDamper = Assert.Single(loaded.AllElements, e => e.Name == "Damper");
        var port = Assert.Single(loadedDamper.Ports);
        Assert.Equal("In", port.Name);
        Assert.Equal("Out", port.ConnectedPort?.Name);
        var propertySet = Assert.Single(loadedDamper.PropertySets);
        Assert.Equal("Pset_DamperCommon", propertySet.Name);
        Assert.Equal("New", propertySet.GetValue("Status"));
        var quantitySet = Assert.Single(loadedDamper.QuantitySets);
        Assert.Equal("Qto_DamperBaseQuantities", quantitySet.Name);
        Assert.Equal(1.95, Assert.IsType<IfcQuantityArea>(Assert.Single(quantitySet.Quantities)).AreaValue);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    public void SaveAndOpen_KeepsNestedPortFieldsWithPrintSeparators(int slot)
    {
        const string guid = "3p1DSAuKb3CB0b5Egt5PN_";
        var position = new IfcVector3(64, 0, 0);
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var duct = model.AddExtrudedRectangle("Host", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        var port = IfcModel.AddDistributionPort(duct, "End", IfcFlowDirection.Source, position);
        port.GlobalId = guid;
        port.Description = "Supply port";
        string source = model.ToStepString();
        using var stepReader = new StringReader(source);
        var occurrence = Assert.Single(StepReader.Read(stepReader).OfType("IFCDISTRIBUTIONPORT"));
        var args = occurrence.Arguments.ToArray();
        args[slot] = slot == 5 ? $@"{args[slot]}\F\" : $@"\N\{args[slot]}";

        using var reader = new StringReader(ReplaceEntity(source, occurrence, occurrence.Type, args));
        var imported = IfcModel.Open(reader);
        AssertPort(imported);
        using var resaved = new StringReader(imported.ToStepString());
        AssertPort(IfcModel.Open(resaved));

        void AssertPort(IfcModel reopened)
        {
            var loaded = Assert.Single(reopened.AllPorts);
            Assert.Equal(guid, loaded.GlobalId);
            Assert.Equal("End", loaded.Name);
            Assert.Equal("Supply port", loaded.Description);
            Assert.Equal(position, loaded.Position);
            Assert.Equal(IfcPortAttachment.Nested, loaded.Attachment);
        }
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    public void SaveAndOpen_KeepsMixedAttachmentsWithPrintSeparators(int slot)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var duct = model.AddExtrudedRectangle("Host", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        IfcModel.AddDistributionPort(duct, "Dynamic", IfcFlowDirection.Source).Attachment = IfcPortAttachment.Connected;
        IfcModel.AddDistributionPort(duct, "Fixed", IfcFlowDirection.Sink);
        string source = WithDecoratedConnection(model.ToStepString(), slot);

        using var reader = new StringReader(source);
        var imported = IfcModel.Open(reader);
        var host = Assert.Single(imported.AllElements, e => e.Name == "Host");
        Assert.Equal(IfcPortAttachment.Connected, host.Ports.Single(p => p.Name == "Dynamic").Attachment);
        Assert.Equal(IfcPortAttachment.Nested, host.Ports.Single(p => p.Name == "Fixed").Attachment);
        AssertMixedAttachments(imported.ToStepString(), "IFCDUCTSEGMENT", 9);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    public void SaveAndOpen_KeepsADecoratedDynamicConnectionOnABodilessTank(int slot)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var segment = model.AddExtrudedRectangle("Host", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        segment.Solid = null;
        IfcModel.AddDistributionPort(segment, "Dynamic", IfcFlowDirection.Source).Attachment = IfcPortAttachment.Connected;
        string source = WithDecoratedConnection(model.ToStepString(), slot)
            .Replace("=IFCDUCTSEGMENT(", "=IFCTANK(", StringComparison.Ordinal);

        using var reader = new StringReader(source);
        var imported = IfcModel.Open(reader);
        var host = Assert.Single(imported.AllElements, e => e.Name == "Host");
        Assert.Null(host.GetEffectiveMesh());
        Assert.Equal(IfcPortAttachment.Connected, Assert.Single(host.Ports).Attachment);
        string saved = imported.ToStepString();
        Assert.Empty(imported.SaveWarnings);
        var step = StepReader.Read(new StringReader(saved));
        var connection = Assert.Single(step.OfType("IFCRELCONNECTSPORTTOELEMENT"));
        Assert.Equal(Assert.Single(step.OfType("IFCTANK")).Id, connection.GetRef(5));
        Assert.Equal(Assert.Single(step.OfType("IFCDISTRIBUTIONPORT")).Id, connection.GetRef(4));
        Assert.Empty(step.OfType("IFCRELNESTS"));
        var reopened = Assert.Single(IfcModel.Open(new StringReader(saved)).AllElements);
        Assert.Equal("IFCTANK", reopened.IfcType);
        Assert.Equal(IfcPortAttachment.Connected, Assert.Single(reopened.Ports).Attachment);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void SaveAndOpen_KeepsNestedPortOnAProxy(bool genericProxy, bool hasBody)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var proxy = model.AddExtrudedRectangle("Host", 250, 150, 2000, ifcType: "IFCBUILDINGELEMENTPROXY");
        proxy.Tag = "Proxy tag";
        if (!hasBody) proxy.Solid = null;
        IfcModel.AddDistributionPort(proxy, "End", IfcFlowDirection.Source);
        string source = model.ToStepString();
        using var stepReader = new StringReader(source);
        var occurrence = Assert.Single(StepReader.Read(stepReader).OfType("IFCBUILDINGELEMENTPROXY"));
        var args = occurrence.Arguments.ToArray();
        if (genericProxy) (args[7], args[8]) = (".PRODUCT.", args[7]);
        string sourceType = genericProxy ? "IFCPROXY" : "IFCBUILDINGELEMENTPROXY";

        using var reader = new StringReader(ReplaceEntity(source, occurrence, sourceType, args));
        var imported = IfcModel.Open(reader);
        var host = Assert.Single(imported.AllElements, e => e.Name == "Host");
        Assert.Equal(sourceType, host.IfcType);
        Assert.Equal(hasBody, host.GetEffectiveMesh() is not null);
        AssertProxyPort(host);
        using var resaved = new StringReader(imported.ToStepString());
        AssertProxyPort(Assert.Single(IfcModel.Open(resaved).AllElements, e => e.Name == "Host"));

        static void AssertProxyPort(IfcElement host)
        {
            Assert.Equal("Proxy tag", host.Tag);
            var port = Assert.Single(host.Ports);
            Assert.Equal("End", port.Name);
            Assert.Equal(IfcPortAttachment.Nested, port.Attachment);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_ReportsUnsupportedPortToPortNesting(bool printSeparators)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var first = model.AddExtrudedRectangle("First duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        var second = model.AddExtrudedRectangle("Second duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        IfcModel.AddDistributionPort(first, "Connector", IfcFlowDirection.SourceAndSink);
        var pin = IfcModel.AddDistributionPort(first, "Pin", IfcFlowDirection.Source);
        var inlet = IfcModel.AddDistributionPort(second, "In", IfcFlowDirection.Sink);
        pin.ConnectedPort = inlet;
        inlet.ConnectedPort = pin;

        string direct = model.ToStepString();
        using var control = new StringReader(direct);
        var reopened = IfcModel.Open(control);
        Assert.Equal(3, reopened.AllPorts.Count());
        Assert.Equal("In", reopened.AllPorts.Single(p => p.Name == "Pin").ConnectedPort?.Name);
        using var controlExport = new StringReader(reopened.ToStepString());
        Assert.Single(StepReader.Read(controlExport).OfType("IFCRELCONNECTSPORTS"));

        using var stepReader = new StringReader(direct);
        var step = StepReader.Read(stepReader);
        var hostNest = Assert.Single(step.OfType("IFCRELNESTS"), n => n.GetRefList(5).Count == 2);
        var children = hostNest.GetRefList(5);
        int connectorId = children[0];
        int pinId = children[1];
        var args = hostNest.Arguments.ToArray();
        args[5] = $"(#{connectorId})";
        string nested = ReplaceEntity(direct, hostNest, hostNest.Type, args);
        var pinPlacement = step.Find(step.Find(pinId)!.GetRef(5))!;
        var connectorPlacement = step.Find(connectorId)!.GetRef(5)!.Value;
        nested = ReplaceEntity(nested, pinPlacement, pinPlacement.Type,
            [$"#{connectorPlacement}", pinPlacement.Arguments[1]]);
        int relationId = step.Entities.Keys.Max() + 1;
        string parent = printSeparators ? $@"\N\#{connectorId}\F\" : $"#{connectorId}";
        string parts = printSeparators ? $@"\F\(\N\#{pinId}\F\)\N\" : $"(#{pinId})";
        nested = nested.Insert(nested.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
            $"#{relationId}=IFCRELNESTS('{IfcGuid.NewGuid()}',$,$,$,{parent},{parts});\n");

        using var reader = new StringReader(nested);
        var imported = IfcModel.Open(reader);
        var unrelated = IfcModel.Create("Other", IfcSchema.Ifc4);
        unrelated.AddExtrudedRectangle("Other duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        Assert.NotEmpty(IfcModel.Merge([reopened, unrelated]).ToStepString());
        // The refusal goes with the duct whose port holds the pin, not with the duct whose port is only linked to it.
        Assert.Throws<NotSupportedException>(() => imported.Extract(e => e.Name == "First duct").ToStepString());
        Assert.NotEmpty(imported.Extract(e => e.Name == "Second duct").ToStepString());
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "existing destination");
            foreach (var candidate in new[] { imported, imported.Extract(_ => true), IfcModel.Merge([unrelated, imported]) })
            {
                var error = Assert.Throws<NotSupportedException>(() => candidate.Save(path));
                Assert.Contains("port-to-port nesting", error.Message, StringComparison.Ordinal);
                Assert.Contains($"#{relationId}", error.Message, StringComparison.Ordinal);
                Assert.Equal("existing destination", File.ReadAllText(path));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string WithDecoratedConnection(string source, int slot)
    {
        using var reader = new StringReader(source);
        var relation = Assert.Single(StepReader.Read(reader).OfType("IFCRELCONNECTSPORTTOELEMENT"));
        var args = relation.Arguments.ToArray();
        args[slot] = $@"\N\{args[slot]}";
        return ReplaceEntity(source, relation, relation.Type, args);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(4)]
    [InlineData(5)]
    public void SaveAndOpen_KeepsPortLinkWithPrintSeparators(int slot)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var supply = model.AddExtrudedRectangle("Supply", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        var returnDuct = model.AddExtrudedRectangle("Return", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        var outlet = IfcModel.AddDistributionPort(supply, "Out", IfcFlowDirection.Source);
        var inlet = IfcModel.AddDistributionPort(returnDuct, "In", IfcFlowDirection.Sink);
        outlet.ConnectedPort = inlet;
        inlet.ConnectedPort = outlet;
        string source = model.ToStepString();
        if (slot >= 0)
        {
            using var stepReader = new StringReader(source);
            var link = Assert.Single(StepReader.Read(stepReader).OfType("IFCRELCONNECTSPORTS"));
            var args = link.Arguments.ToArray();
            args[slot] = $@"\N\{args[slot]}";
            source = ReplaceEntity(source, link, link.Type, args);
        }

        using var reader = new StringReader(source);
        var imported = IfcModel.Open(reader);
        AssertLink(imported);
        using var resaved = new StringReader(imported.ToStepString());
        AssertLink(IfcModel.Open(resaved));

        static void AssertLink(IfcModel model)
        {
            var outlet = Assert.Single(model.AllElements.Single(e => e.Name == "Supply").Ports);
            var inlet = Assert.Single(model.AllElements.Single(e => e.Name == "Return").Ports);
            Assert.Same(inlet, outlet.ConnectedPort);
            Assert.Same(outlet, inlet.ConnectedPort);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(true, false)]
    public void SaveAndOpen_PreservesDirectedPortLinks(bool chain, bool sinkBeforeMiddle = true)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        IfcDistributionPort AddPort(string name, IfcFlowDirection flow) => IfcModel.AddDistributionPort(
            model.AddExtrudedRectangle(name, 250, 150, 2000, ifcType: "IFCDUCTSEGMENT"), name, flow);
        var a = chain ? AddPort("A", IfcFlowDirection.Source) : null;
        var c = sinkBeforeMiddle ? AddPort("C", IfcFlowDirection.Sink) : null;
        a ??= AddPort("A", IfcFlowDirection.Source);
        var b = chain ? AddPort("B", IfcFlowDirection.SourceAndSink) : null;
        c ??= AddPort("C", IfcFlowDirection.Sink);
        string source = model.ToStepString();
        using var sourceReader = new StringReader(source);
        var step = StepReader.Read(sourceReader);
        int PortId(IfcDistributionPort port) => Assert.Single(step.OfType("IFCDISTRIBUTIONPORT"), e => e.GetString(0) == port.GlobalId).Id;
        int nextId = step.Entities.Keys.Max() + 1;
        string Link(IfcDistributionPort from, IfcDistributionPort to) =>
            $"#{nextId++}=IFCRELCONNECTSPORTS('{IfcGuid.NewGuid()}',$,$,$,#{PortId(from)},#{PortId(to)},$);\n";
        string links = b is null ? Link(a, c) : Link(a, b) + Link(b, c);
        source = source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal), links);

        using var reader = new StringReader(source);
        var imported = IfcModel.Open(reader);
        var start = Assert.Single(imported.AllElements, e => e.Name == (chain ? "B" : "C"));
        Assert.Equal(chain ? "A,B,C" : "A,C", string.Join(',',
            IfcModel.TraceConnectedElements(start).Select(e => e.Name).Order(StringComparer.Ordinal)));

        using var saved = new StringReader(imported.ToStepString());
        var written = StepReader.Read(saved);
        var relations = written.OfType("IFCRELCONNECTSPORTS").ToArray();
        var endPoints = relations.Select(e => (From: written.Find(e.GetRef(4))!.GetString(0),
            To: written.Find(e.GetRef(5))!.GetString(0))).ToArray();
        Assert.Contains((a.GlobalId, b?.GlobalId ?? c.GlobalId), endPoints);
        if (b is not null) Assert.Contains((b.GlobalId, c.GlobalId), endPoints);
        Assert.Equal(chain ? 2 : 1, relations.Length);
        Assert.All(endPoints.GroupBy(link => link.From), group => Assert.Single(group));
        Assert.All(endPoints.GroupBy(link => link.To), group => Assert.Single(group));

        // Editing the legacy peer property must not leave hidden imported links behind.
        Assert.Single(start.Ports).ConnectedPort = null;
        Assert.Single(IfcModel.TraceConnectedElements(start));
        using var edited = new StringReader(imported.ToStepString());
        Assert.Empty(StepReader.Read(edited).OfType("IFCRELCONNECTSPORTS"));
    }

    [Theory]
    [InlineData("IFCRELNESTS", false, false)]
    [InlineData("IFCRELNESTS", false, true)]
    [InlineData("IFCRELAGGREGATES", false, false)]
    [InlineData("IFCRELNESTS", true, false)]
    [InlineData("IFCRELNESTS", false, false, true)]
    [InlineData("IFCRELAGGREGATES", false, false, true)]
    [InlineData("IFCRELNESTS", true, false, true)]
    public void SaveAndOpen_InheritsPortHostStoreyUnlessExplicitlyContained(string relationType, bool explicitContainment, bool separators, bool inSpace = false)
    {
        var model = IfcModel.Create("Port host storey", IfcSchema.Ifc4);
        var ground = model.AddStorey("Ground");
        var upper = model.AddStorey("Upper", 3000);
        model.AddSpace("Upper space", storey: upper);
        model.AddExtrudedRectangle("Ground marker", 200, 200, 100, storey: ground, ifcType: "IFCBUILDINGELEMENTPROXY");
        model.AddExtrudedRectangle("Parent", 250, 150, 2000, storey: upper, ifcType: "IFCDUCTSEGMENT");
        var child = model.AddExtrudedRectangle("Child", 250, 150, 1000, storey: ground, ifcType: "IFCDUCTSEGMENT");
        child.Solid = null;
        var port = IfcModel.AddDistributionPort(child, "End", IfcFlowDirection.Source);
        string source = model.ToStepString();
        using var generated = new StringReader(source);
        var step = StepReader.Read(generated);
        var childEntity = Assert.Single(step.OfType("IFCDUCTSEGMENT"), e => e.GetString(2) == "Child");
        var parentEntity = Assert.Single(step.OfType("IFCDUCTSEGMENT"), e => e.GetString(2) == "Parent");
        if (inSpace)
        {
            var space = Assert.Single(step.OfType("IFCSPACE"));
            var containment = Assert.Single(step.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), r => r.GetRefList(4).Contains(parentEntity.Id));
            var args = containment.Arguments.ToArray();
            args[5] = $"#{space.Id}";
            source = ReplaceEntity(source, containment, containment.Type, args);
            var parentPlacement = step.Find(parentEntity.GetRef(5))!;
            source = ReplaceEntity(source, parentPlacement, parentPlacement.Type, [$"#{space.GetRef(5)}", parentPlacement.Arguments[1]]);
        }
        Assert.Null(childEntity.GetRef(6));
        if (!explicitContainment)
        {
            var containment = Assert.Single(step.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), r => r.GetRefList(4).Contains(childEntity.Id));
            var args = containment.Arguments.ToArray();
            args[4] = $"(#{Assert.Single(containment.GetRefList(4), id => id != childEntity.Id)})";
            source = ReplaceEntity(source, containment, containment.Type, args);
        }
        var placement = step.Find(childEntity.GetRef(5))!;
        source = ReplaceEntity(source, placement, placement.Type, [$"#{parentEntity.GetRef(5)}", placement.Arguments[1]]);
        string parentRef = separators ? $@"\N\#{parentEntity.Id}\F\" : $"#{parentEntity.Id}";
        string parts = separators ? $@"\F\(\N\#{childEntity.Id}\F\)\N\" : $"(#{childEntity.Id})";
        source = source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
            $"#{step.Entities.Keys.Max() + 1}={relationType}('{IfcGuid.NewGuid()}',$,$,$,{parentRef},{parts});\n");

        using var reader = new StringReader(source);
        var imported = IfcModel.Open(reader);
        string expectedStorey = explicitContainment ? "Ground" : "Upper";
        Assert.Contains(imported.Storeys.Single(s => s.Name == "Upper").Elements, e => e.Name == "Parent");
        var loadedChild = Assert.Single(imported.AllElements, e => e.Name == "Child");
        Assert.Equal(expectedStorey, Assert.Single(imported.Storeys, s => s.Elements.Contains(loadedChild)).Name);
        Assert.Equal(port.GlobalId, Assert.Single(loadedChild.Ports).GlobalId);

        using var saved = new StringReader(imported.ToStepString());
        var written = StepReader.Read(saved);
        var writtenChild = Assert.Single(written.OfType("IFCDUCTSEGMENT"), e => e.GetString(0) == loadedChild.GlobalId);
        var writtenParent = Assert.Single(written.OfType("IFCDUCTSEGMENT"), e => e.GetString(2) == "Parent");
        var parentContainment = Assert.Single(written.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), r => r.GetRefList(4).Contains(writtenParent.Id));
        Assert.Equal("Upper", written.Find(parentContainment.GetRef(5))!.GetString(2));
        var writtenContainment = Assert.Single(written.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), r => r.GetRefList(4).Contains(writtenChild.Id));
        Assert.Equal(expectedStorey, written.Find(writtenContainment.GetRef(5))!.GetString(2));
        var nesting = Assert.Single(written.OfType("IFCRELNESTS"), r => r.GetRef(4) == writtenChild.Id);
        Assert.Equal(port.GlobalId, written.Find(Assert.Single(nesting.GetRefList(5)))!.GetString(0));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveAndOpen_FillingInheritsVoidHostsStoreyUnlessExplicitlyContained(bool explicitContainment)
    {
        var model = IfcModel.Create("Upper storey opening", IfcSchema.Ifc4);
        var ground = model.AddStorey("Ground");
        var upper = model.AddStorey("Upper", 3000);
        model.AddExtrudedRectangle("Ground marker", 200, 200, 100, storey: ground, ifcType: "IFCBUILDINGELEMENTPROXY");
        var wall = upper.AddWall("Wall");
        var duct = model.AddExtrudedRectangle("Duct", 250, 150, 2000, storey: ground, ifcType: "IFCDUCTSEGMENT");
        var position = new IfcVector3(125, 15, 3100);
        var port = IfcModel.AddDistributionPort(duct, "Port", IfcFlowDirection.Source, position);
        model.AddOpening(wall, "Service opening", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(250, 150), 300), filling: duct);

        string source = model.ToStepString();
        if (!explicitContainment)
        {
            using var generated = new StringReader(source);
            var original = StepReader.Read(generated);
            int ductId = Assert.Single(original.OfType("IFCDUCTSEGMENT")).Id;
            var containment = Assert.Single(original.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), c => c.GetRefList(4).Contains(ductId));
            var args = containment.Arguments.ToArray();
            args[4] = $"(#{Assert.Single(containment.GetRefList(4), id => id != ductId)})";
            source = ReplaceEntity(source, containment, containment.Type, args);
        }

        string expected = explicitContainment ? "Ground" : "Upper";
        for (int save = 0; save < 2; save++)
        {
            using var reader = new StringReader(source);
            var imported = IfcModel.Open(reader);
            var filling = Assert.Single(imported.AllOpenings).Filling;
            Assert.NotNull(filling);
            Assert.Equal(expected, Assert.Single(imported.Storeys, s => s.Elements.Contains(filling)).Name);
            var importedPort = Assert.Single(imported.AllPorts);
            Assert.Same(filling, importedPort.HostElement);
            Assert.Equal(port.GlobalId, importedPort.GlobalId);
            Assert.Equal(position, importedPort.Position);

            source = imported.ToStepString();
            using var saved = new StringReader(source);
            var written = StepReader.Read(saved);
            var occurrence = Assert.Single(written.OfType("IFCDUCTSEGMENT"));
            var containment = Assert.Single(written.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), c => c.GetRefList(4).Contains(occurrence.Id));
            Assert.Equal(expected, written.Find(containment.GetRef(5))!.GetString(2));
            var fill = Assert.Single(written.OfType("IFCRELFILLSELEMENT"));
            Assert.Equal(occurrence.Id, fill.GetRef(5));
            Assert.Equal(written.Find(fill.GetRef(4))!.GetRef(5), PlacementParent(written, occurrence));
            Assert.Equal(occurrence.GetRef(5), PlacementParent(written, Assert.Single(written.OfType("IFCDISTRIBUTIONPORT"))));
        }
    }

    // A ConnectedPort peer is directed by the flows like a ConnectPorts link, so the two ways of linking fit together.
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Save_DirectsConnectedPortPeersTogetherWithConnectPortsLinks(IfcSchema schema)
    {
        var model = IfcModel.Create("Ports", schema);
        IfcDistributionPort AddPort(string name, IfcFlowDirection flow) => IfcModel.AddDistributionPort(
            model.AddExtrudedRectangle(name, 250, 150, 2000, ifcType: "IFCDUCTSEGMENT"), name, flow);
        var a = AddPort("A", IfcFlowDirection.Sink);
        var b = AddPort("B", IfcFlowDirection.SourceAndSink);
        var c = AddPort("C", IfcFlowDirection.Source);
        a.ConnectedPort = b;
        b.ConnectedPort = a;
        IfcModel.ConnectPorts(c, b);

        var links = ReadPortLinks(model.ToStepString());
        Assert.Equal(2, links.Length);
        Assert.Contains((c.GlobalId, b.GlobalId), links);
        Assert.Contains((b.GlobalId, a.GlobalId), links);
    }

    // An explicit reference barely off the axis still names the port's roll; one parallel to it does not.
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "(0.,0.,1.)", "(0.,5.E-13,1.)", 0, 1, 0)]
    [InlineData(IfcSchema.Ifc4, "(0.,0.,1.)", "(0.,5.E-13,1.)", 0, 1, 0)]
    [InlineData(IfcSchema.Ifc4, "(0.,0.,1.)", "(0.,5.E-16,1.)", 0, 1, 0)]
    [InlineData(IfcSchema.Ifc4, "(0.,0.,1.)", "(0.,5.E-310,1.)", 0, 1, 0)]
    [InlineData(IfcSchema.Ifc4, "(1.,1.,1.)", "(1.,1.00000000000000001,1.)", -1, 2, -1)]
    [InlineData(IfcSchema.Ifc4, "(0.6,0.,0.8)", "(0.6,5.E-13,0.8)", 0, 1, 0)]
    [InlineData(IfcSchema.Ifc4, "(0.,0.,1.)", "(0.,0.,2.)", 1, 0, 0)]
    [InlineData(IfcSchema.Ifc4, "(0.1,0.2,0.3)", "(0.3,0.6,0.9)", 13, -2, -3)]
    public void SaveAndOpen_KeepsAPortReferenceThatBarelyLeavesItsAxis(
        IfcSchema schema, string axis, string reference, double x, double y, double z)
    {
        var model = IfcModel.Create("Ports", schema);
        var duct = model.AddExtrudedRectangle("Duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        IfcModel.AddDistributionPort(duct, "End", IfcFlowDirection.Source, IfcVector3.UnitX);
        string source = WithPortDirections(model.ToStepString(), axis, reference);
        var expected = UnitDirection(x, y, z);

        for (int save = 0; save < 2; save++)
        {
            using var reader = new StringReader(source);
            var imported = IfcModel.Open(reader);
            Assert.Equal(IfcVector3.UnitX, Assert.Single(imported.AllPorts).Position);
            source = imported.ToStepString();
            var written = PortFrame(source).Reference;
            Assert.Equal(expected.X, written.X, 12);
            Assert.Equal(expected.Y, written.Y, 12);
            Assert.Equal(expected.Z, written.Z, 12);
        }
    }

    [Theory]
    [InlineData(false, "RelativePlacement")]
    [InlineData(false, "RefDirection")]
    [InlineData(false, "Location")]
    [InlineData(false, "Axis")]
    [InlineData(true, "PlacementRelTo")]
    [InlineData(true, "RelativePlacement")]
    [InlineData(true, "RefDirection")]
    [InlineData(true, null)]
    public void SaveAndOpen_KeepsNestedPortAnchorAndRollThroughItsPlacementChain(bool rotateHost, string? decorated)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var duct = model.AddExtrudedRectangle("Duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        var end = IfcModel.AddDistributionPort(duct, "End", IfcFlowDirection.Source, IfcVector3.UnitX);
        string source = model.ToStepString();
        using var generated = new StringReader(source);
        var step = StepReader.Read(generated);
        var port = Assert.Single(step.OfType("IFCDISTRIBUTIONPORT"));
        var portPlacement = step.Find(port.GetRef(5))!;
        var hostPlacement = step.Find(portPlacement.GetRef(0))!;
        var portFrame = step.Find(portPlacement.GetRef(1))!;
        var placement = rotateHost ? hostPlacement : portPlacement;
        var frame = step.Find(placement.GetRef(1))!;
        int referenceId = step.Entities.Keys.Max() + 1;
        int frameId = referenceId + 1;
        string Decorate(string field, string token) => decorated == field ? $"\\N\\{token}\\F\\" : token;
        string location = Decorate("Location", frame.Arguments[0]);
        string axis = Decorate("Axis", portFrame.Arguments[1]);
        string reference = Decorate("RefDirection", $"#{referenceId}");
        string ratios = decorated == "Axis" ? "(0.,0.,1.)" : rotateHost ? "(0.,5.E-13,1.)" : "(0.,1.,0.)";
        if (decorated == "Axis") axis = $"\\N\\#{referenceId + 2}\\F\\";
        string added = $"#{referenceId}=IFCDIRECTION({ratios});\n#{frameId}=IFCAXIS2PLACEMENT3D({location},{axis},{reference});\n";
        if (decorated == "Axis") added += $"#{referenceId + 2}=IFCDIRECTION((0.,1.,0.));\n";
        source = ReplaceEntity(source, placement, placement.Type,
            [placement.Arguments[0], Decorate("RelativePlacement", $"#{frameId}")]);
        if (decorated == "PlacementRelTo")
            source = ReplaceEntity(source, portPlacement, portPlacement.Type,
                [Decorate("PlacementRelTo", portPlacement.Arguments[0]), portPlacement.Arguments[1]]);
        source = source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal), added);

        var expectedPosition = rotateHost ? IfcVector3.UnitY : IfcVector3.UnitX;
        var expectedAxis = decorated == "Axis" ? IfcVector3.UnitY : IfcVector3.UnitZ;
        var expectedX = decorated == "Axis" ? IfcVector3.UnitZ : IfcVector3.UnitY;
        for (int save = 0; save < 2; save++)
        {
            using var reader = new StringReader(source);
            var imported = IfcModel.Open(reader);
            Assert.Equal(expectedPosition, Assert.Single(imported.AllPorts).Position);
            source = imported.ToStepString();
            using var saved = new StringReader(source);
            var written = StepReader.Read(saved);
            var writtenPort = Assert.Single(written.OfType("IFCDISTRIBUTIONPORT"));
            var writtenHost = Assert.Single(written.OfType("IFCDUCTSEGMENT"));
            var nest = Assert.Single(written.OfType("IFCRELNESTS"));
            Assert.Equal(end.GlobalId, writtenPort.GetString(0));
            Assert.Equal(writtenHost.Id, nest.GetRef(4));
            Assert.Equal(writtenPort.Id, Assert.Single(nest.GetRefList(5)));
            Assert.Equal(writtenHost.GetRef(5), PlacementParent(written, writtenPort));
            var writtenFrame = written.Find(written.Find(writtenPort.GetRef(5))!.GetRef(1))!;
            Assert.Equal(expectedPosition, ReadVector(written.Find(writtenFrame.GetRef(0))!));
            Assert.Equal(expectedAxis, Direction(written, writtenFrame.GetRef(1)));
            Assert.Equal(IfcVector3.Cross(expectedAxis, expectedX),
                IfcVector3.Cross(expectedAxis, Direction(written, writtenFrame.GetRef(2))).Normalized());
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4)]
    [InlineData(IfcSchema.Ifc2x3)]
    public void SaveAndOpen_DistinguishesUnplacedPortsFromPortsAtTheHostOrigin(IfcSchema schema)
    {
        var model = IfcModel.Create("Ports", schema);
        var duct = model.AddExtrudedRectangle("Duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        var unplaced = IfcModel.AddDistributionPort(duct, "Unplaced", IfcFlowDirection.Source);
        var placed = IfcModel.AddDistributionPort(duct, "At origin", IfcFlowDirection.Sink);
        IfcModel.ConnectPorts(unplaced, placed);
        string source = model.ToStepString();
        using var generated = new StringReader(source);
        var step = StepReader.Read(generated);
        var port = Assert.Single(step.OfType("IFCDISTRIBUTIONPORT"), p => p.GetString(0) == unplaced.GlobalId);
        var args = port.Arguments.ToArray();
        args[5] = "\\N\\$\\F\\";
        source = ReplaceEntity(source, port, port.Type, args);
        string hostType = schema == IfcSchema.Ifc4 ? "IFCDUCTSEGMENT" : "IFCFLOWSEGMENT";
        var host = Assert.Single(step.OfType(hostType));
        var hostPlacement = step.Find(host.GetRef(5))!;
        int pointId = step.Entities.Keys.Max() + 1;
        source = ReplaceEntity(source, hostPlacement, hostPlacement.Type,
            [hostPlacement.Arguments[0], $"#{pointId + 1}"]);
        source = source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
            $"#{pointId}=IFCCARTESIANPOINT((100.,0.,0.));\n#{pointId + 1}=IFCAXIS2PLACEMENT3D(#{pointId},$,$);\n");

        for (int save = 0; save < 2; save++)
        {
            using var reader = new StringReader(source);
            var imported = IfcModel.Open(reader);
            var missing = Assert.Single(imported.AllPorts, p => p.GlobalId == unplaced.GlobalId);
            var atOrigin = Assert.Single(imported.AllPorts, p => p.GlobalId == placed.GlobalId);
            Assert.Same(atOrigin, missing.ConnectedPort);
            Assert.Equal(new IfcVector3(100, 0, 0), atOrigin.Position);
            source = imported.ToStepString();
            using var output = new StringReader(source);
            var written = StepReader.Read(output);
            Assert.Equal("$", Assert.Single(written.OfType("IFCDISTRIBUTIONPORT"), p => p.GetString(0) == unplaced.GlobalId).Arguments[5]);
            var writtenPlaced = Assert.Single(written.OfType("IFCDISTRIBUTIONPORT"), p => p.GetString(0) == placed.GlobalId);
            Assert.Equal(Assert.Single(written.OfType(hostType)).GetRef(5), PlacementParent(written, writtenPlaced));
        }

        using var editedReader = new StringReader(source);
        var edited = IfcModel.Open(editedReader);
        Assert.Single(edited.AllPorts, p => p.GlobalId == unplaced.GlobalId).Position = IfcVector3.Zero;
        using var editedOutput = new StringReader(edited.ToStepString());
        Assert.NotNull(Assert.Single(StepReader.Read(editedOutput).OfType("IFCDISTRIBUTIONPORT"),
            p => p.GetString(0) == unplaced.GlobalId).GetRef(5));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void Open_DoesNotUseAPartialPortPlacement(bool grid, bool hasBody)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var duct = model.AddExtrudedRectangle("Duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        if (!hasBody) duct.Solid = null;
        var sourcePort = IfcModel.AddDistributionPort(duct, "Grid end", IfcFlowDirection.Source);
        var other = model.AddExtrudedRectangle("Other duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        var sink = IfcModel.AddDistributionPort(other, "Local end", IfcFlowDirection.Sink);
        IfcModel.ConnectPorts(sourcePort, sink);
        model.AddExtrudedRectangle("Unrelated", 250, 150, 2000, ifcType: "IFCBUILDINGELEMENTPROXY");
        string source = model.ToStepString();
        using var generated = new StringReader(source);
        var step = StepReader.Read(generated);
        var host = Assert.Single(step.OfType("IFCDUCTSEGMENT"), entry => entry.GetString(2) == "Duct");
        var placement = step.Find(host.GetRef(5))!;
        int n = step.Entities.Keys.Max() + 1;
        string addition = grid
            ? $"#{n}=IFCGRIDPLACEMENT(#{n + 1},$);\n" +
              $"#{n + 1}=IFCVIRTUALGRIDINTERSECTION((#{n + 2},#{n + 3}),(0.,0.));\n" +
              $"#{n + 2}=IFCGRIDAXIS('A',#{n + 4},.T.);\n#{n + 3}=IFCGRIDAXIS('1',#{n + 5},.T.);\n" +
              $"#{n + 4}=IFCPOLYLINE((#{n + 6},#{n + 7}));\n#{n + 5}=IFCPOLYLINE((#{n + 8},#{n + 9}));\n" +
              $"#{n + 6}=IFCCARTESIANPOINT((0.,200.));\n#{n + 7}=IFCCARTESIANPOINT((500.,200.));\n" +
              $"#{n + 8}=IFCCARTESIANPOINT((300.,0.));\n#{n + 9}=IFCCARTESIANPOINT((300.,500.));\n" +
              $"#{n + 10}=IFCGRID('{IfcGuid.NewGuid()}',$,'Grid',$,$,{placement.Arguments[0]},$,(#{n + 2}),(#{n + 3}),$,$);\n"
            : $"#{n}=IFCLOCALPLACEMENT({placement.Arguments[0]},#{n + 1});\n" +
              $"#{n + 1}=IFCAXIS2PLACEMENT3D(#{n + 2},$,$);\n#{n + 2}=IFCCARTESIANPOINT((300.,200.,0.));\n";
        source = ReplaceEntity(source, placement, placement.Type, [$"#{n}", placement.Arguments[1]]);
        source = source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal), addition);

        using var reader = new StringReader(source);
        var imported = IfcModel.Open(reader);
        string saved = imported.ToStepString();
        using var savedReader = new StringReader(saved);
        if (grid)
        {
            Assert.Equal(1, imported.UnsupportedPlacementCount);
            Assert.Equal("Local end", Assert.Single(imported.AllPorts).Name);
            Assert.Single(StepReader.Read(savedReader).OfType("IFCDISTRIBUTIONPORT"));
            Assert.Empty(ReadPortLinks(saved));
            string warning = Assert.Single(imported.SaveWarnings, w => w.Contains("Grid end") && w.Contains("placement"));
            foreach (var copy in new[] { imported.Extract(_ => true), imported.Extract(e => e.Name == "Duct"),
                imported.Extract(e => e.Name == "Other duct"), IfcModel.Merge([model.Extract(e => e.Name == "Unrelated"), imported]) })
            {
                Assert.Empty(ReadPortLinks(copy.ToStepString()));
                Assert.Contains(warning, copy.SaveWarnings);
            }
            var unrelated = imported.Extract(e => e.Name == "Unrelated");
            _ = unrelated.ToStepString();
            Assert.Empty(unrelated.SaveWarnings);
        }
        else
        {
            Assert.Equal(0, imported.UnsupportedPlacementCount);
            Assert.Equal(new IfcVector3(300, 200, 0), Assert.Single(imported.AllPorts, p => p.Name == "Grid end").Position);
            Assert.Equal(new IfcVector3(300, 200, 0), Assert.Single(IfcModel.Open(savedReader).AllPorts, p => p.Name == "Grid end").Position);
            var copy = imported.Extract(_ => true);
            Assert.Single(ReadPortLinks(copy.ToStepString()));
            Assert.Empty(copy.SaveWarnings);
        }
    }

    [Fact]
    public void Extract_KeepsAnEarlierLinkOmissionOnlyOnItsRetainedHost()
    {
        var model = IfcModel.Create("Port network", IfcSchema.Ifc4);
        var source = IfcModel.AddDistributionPort(
            model.AddExtrudedRectangle("Source duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT"),
            "Outlet", IfcFlowDirection.Source);
        var sink = IfcModel.AddDistributionPort(
            model.AddExtrudedRectangle("Sink duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT"),
            "Inlet", IfcFlowDirection.Sink);
        model.AddExtrudedRectangle("Unrelated", 250, 150, 2000, ifcType: "IFCBUILDINGELEMENTPROXY");
        IfcModel.ConnectPorts(source, sink);
        var extracted = model.Extract(e => e.Name != "Sink duct");
        Assert.Empty(ReadPortLinks(extracted.ToStepString()));
        var warning = Assert.Single(extracted.SaveWarnings);
        Assert.Contains("endpoint was not copied", warning, StringComparison.Ordinal);

        var extractedAgain = extracted.Extract(_ => true);
        Assert.Empty(ReadPortLinks(extractedAgain.ToStepString()));
        Assert.Equal(warning, Assert.Single(extractedAgain.SaveWarnings));

        var unrelated = extracted.Extract(e => e.Name == "Unrelated");
        _ = unrelated.ToStepString();
        Assert.Empty(unrelated.SaveWarnings);
    }

    [Fact]
    public void SaveAndOpen_PreservesDistinctOrderedPortNestsAndTheirLabels()
    {
        var model = IfcModel.Create("Port nests", IfcSchema.Ifc4);
        var duct = model.AddExtrudedRectangle("Duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        foreach (string name in new[] { "First", "Second", "Third" }) IfcModel.AddDistributionPort(duct, name);
        string source = model.ToStepString();
        using var generated = new StringReader(source);
        var step = StepReader.Read(generated);
        var relation = Assert.Single(step.OfType("IFCRELNESTS"));
        var members = relation.GetRefList(5);
        string externalId = relation.GetString(0)!;
        string internalId = IfcGuid.NewGuid();
        source = ReplaceEntity(source, relation, relation.Type,
            [relation.Arguments[0], "$", "'External'", "'Ordered interfaces'", relation.Arguments[4], $"(#{members[2]},#{members[0]})"]);
        source = source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
            $"#{step.Entities.Keys.Max() + 1}=IFCRELNESTS('{internalId}',$,'Internal','Service interface',#{relation.GetRef(4)},(#{members[1]}));\n");

        for (int save = 0; save < 2; save++)
        {
            using var reader = new StringReader(source);
            var imported = IfcModel.Open(reader);
            var host = Assert.Single(imported.AllElements);
            if (save == 0) IfcModel.AddDistributionPort(host, "Authored");
            source = imported.ToStepString();
            using var saved = new StringReader(source);
            var written = StepReader.Read(saved);
            int writtenHost = Assert.Single(written.OfType("IFCDUCTSEGMENT")).Id;
            var nests = written.OfType("IFCRELNESTS").Where(r => r.GetRef(4) == writtenHost).ToArray();
            Assert.Equal(3, nests.Length);
            CheckNest("External", externalId, "Ordered interfaces", ["Third", "First"]);
            CheckNest("Internal", internalId, "Service interface", ["Second"]);
            CheckNest(null, null, null, ["Authored"]);

            void CheckNest(string? name, string? guid, string? description, string[] expected)
            {
                var nest = Assert.Single(nests, r => r.GetString(2) == name);
                if (guid is not null) Assert.Equal(guid, nest.GetString(0));
                Assert.Equal(description, nest.GetString(3));
                Assert.Equal(expected, nest.GetRefList(5).Select(id => written.Find(id)!.GetString(2)));
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_ReportsFlattenedNonPortMembersOfAMixedNest(bool mixed)
    {
        var model = IfcModel.Create("Port nests", IfcSchema.Ifc4);
        var host = model.AddExtrudedRectangle("Host duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        IfcModel.AddDistributionPort(host, "Inlet");
        IfcModel.AddDistributionPort(host, "Outlet");
        if (mixed) model.AddExtrudedRectangle("Child duct", 250, 150, 500, ifcType: "IFCDUCTSEGMENT");
        string source = model.ToStepString();
        using var generated = new StringReader(source);
        var step = StepReader.Read(generated);
        var nest = Assert.Single(step.OfType("IFCRELNESTS"));
        var ports = nest.GetRefList(5);
        if (mixed)
        {
            var child = Assert.Single(step.OfType("IFCDUCTSEGMENT"), e => e.GetString(2) == "Child duct");
            var containment = Assert.Single(step.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"));
            var args = containment.Arguments.ToArray();
            args[4] = $"(#{nest.GetRef(4)})";
            source = ReplaceEntity(source, containment, containment.Type, args);
            args = nest.Arguments.ToArray();
            args[5] = $"(#{ports[0]},#{child.Id},#{ports[1]})";
            source = ReplaceEntity(source, nest, nest.Type, args);
        }

        using var reader = new StringReader(source);
        var imported = IfcModel.Open(reader);
        using var saved = new StringReader(imported.ToStepString());
        var written = StepReader.Read(saved);
        var savedNest = Assert.Single(written.OfType("IFCRELNESTS"));
        Assert.Equal(nest.GetString(0), savedNest.GetString(0));
        Assert.Collection(savedNest.GetRefList(5),
            id => Assert.Equal("Inlet", written.Find(id)!.GetString(2)),
            id => Assert.Equal("Outlet", written.Find(id)!.GetString(2)));
        if (mixed)
        {
            var child = Assert.Single(written.OfType("IFCDUCTSEGMENT"), e => e.GetString(2) == "Child duct");
            Assert.Contains(child.Id, Assert.Single(written.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE")).GetRefList(4));
            string warning = Assert.Single(imported.SaveWarnings);
            Assert.Contains($"source IfcRelNests #{nest.Id}", warning, StringComparison.Ordinal);
            Assert.Contains("non-port members", warning, StringComparison.Ordinal);
        }
        else Assert.Empty(imported.SaveWarnings);
    }

    // Resolved placement axes carry the model's length scale, which must not change their directions.
    [Theory]
    [InlineData("CENTI")]
    [InlineData("PICO")]
    [InlineData("ATTO")]
    public void SaveAndOpen_KeepsPortDirectionsInAnyLengthUnit(string prefix)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        var duct = model.AddExtrudedRectangle("Duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        duct.Solid = null;
        IfcModel.AddDistributionPort(duct, "End", IfcFlowDirection.Source, new IfcVector3(0, 0, 2000), IfcVector3.UnitY);
        string source = WithPortDirections(model.ToStepString(), "(0.,1.,0.)", "(0.,0.,1.)");
        Assert.Contains(".LENGTHUNIT.,.MILLI.,", source, StringComparison.Ordinal);
        source = source.Replace(".LENGTHUNIT.,.MILLI.,", $".LENGTHUNIT.,.{prefix}.,", StringComparison.Ordinal);

        using var reader = new StringReader(source);
        var imported = IfcModel.Open(reader);
        Assert.Equal(1, Assert.Single(imported.AllPorts).Direction.Y, 12);
        var (axis, reference) = PortFrame(imported.ToStepString());
        Assert.Equal(1, axis.Y, 12);
        Assert.Equal(1, reference.Z, 12);
    }

    // Element types are not imported, so ports nested in one are reported by the exports that keep its occurrences.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, false, true)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void Save_ReportsPortsNestedInAnElementType(bool hasOccurrences, bool nestedPin, bool twoNests = false)
    {
        var model = IfcModel.Create("Ports", IfcSchema.Ifc4);
        IfcElement AddDuct(string name) => model.AddExtrudedRectangle(name, 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        var first = AddDuct("First duct");
        AddDuct("Second duct");
        AddDuct("Untyped duct");
        var template = IfcModel.AddDistributionPort(first, "Template", IfcFlowDirection.Source);
        var pin = IfcModel.AddDistributionPort(first, "Pin", IfcFlowDirection.Source);
        string source = model.ToStepString();
        using var generated = new StringReader(source);
        var step = StepReader.Read(generated);
        int Id(string type, string name) => Assert.Single(step.OfType(type), e => e.GetString(2) == name).Id;
        int templateId = Id("IFCDISTRIBUTIONPORT", template.Name);
        int pinId = Id("IFCDISTRIBUTIONPORT", pin.Name);
        int typeId = step.Entities.Keys.Max() + 1;
        string added = $"#{typeId}=IFCDUCTSEGMENTTYPE('{IfcGuid.NewGuid()}',$,'Rect duct',$,$,$,$,$,$,.RIGIDSEGMENT.);\n";
        if (hasOccurrences)
            added += $"#{typeId + 1}=IFCRELDEFINESBYTYPE('{IfcGuid.NewGuid()}',$,$,$,(#{Id("IFCDUCTSEGMENT", "First duct")},#{Id("IFCDUCTSEGMENT", "Second duct")}),#{typeId});\n";
        if (nestedPin)
            added += $"#{typeId + 2}=IFCRELNESTS('{IfcGuid.NewGuid()}',$,$,$,#{templateId},(#{pinId}));\n";
        var nest = Assert.Single(step.OfType("IFCRELNESTS"));
        var args = nest.Arguments.ToArray();
        args[4] = $"#{typeId}";
        args[5] = nestedPin || twoNests ? $"(#{templateId})" : $"(#{templateId},#{pinId})";
        if (twoNests)
            added += $"#{typeId + 3}=IFCRELNESTS('{IfcGuid.NewGuid()}',$,$,$,#{typeId},(#{pinId}));\n";
        source = ReplaceEntity(source, nest, nest.Type, args);
        source = source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal), added);

        using var reader = new StringReader(source);
        var imported = IfcModel.Open(reader);
        Assert.Empty(imported.AllPorts);
        var other = IfcModel.Create("Other", IfcSchema.Ifc4);
        other.AddExtrudedRectangle("Other duct", 250, 150, 2000, ifcType: "IFCDUCTSEGMENT");
        var whole = new[] { imported, IfcModel.Merge([other, imported]) };
        var copies = new[] { imported.Extract(_ => true), imported.Extract(e => e.Name == "Second duct") };
        // With no occurrence to carry them, an extracted model holds nothing of the type.
        var losing = hasOccurrences ? [.. whole, .. copies] : whole;
        var clean = hasOccurrences
            ? [imported.Extract(e => e.Name == "Untyped duct")]
            : copies;

        foreach (var candidate in losing)
        {
            if (nestedPin)
            {
                var error = Assert.Throws<NotSupportedException>(() => candidate.ToStepString());
                Assert.Contains($"#{typeId + 2}", error.Message, StringComparison.Ordinal);
                continue;
            }
            candidate.ToStepString();
            var warning = Assert.Single(candidate.SaveWarnings);
            Assert.Contains("IFCDUCTSEGMENTTYPE 'Rect duct'", warning, StringComparison.Ordinal);
            Assert.Contains($"#{nest.Id}{(twoNests ? $", #{typeId + 3}" : "")} ", warning, StringComparison.Ordinal);
        }
        foreach (var candidate in clean)
        {
            candidate.ToStepString();
            Assert.Empty(candidate.SaveWarnings);
        }
    }

    private static string WithPortDirections(string source, string axis, string reference)
    {
        using var reader = new StringReader(source);
        var step = StepReader.Read(reader);
        var port = Assert.Single(step.OfType("IFCDISTRIBUTIONPORT"));
        var frame = step.Find(step.Find(port.GetRef(5))!.GetRef(1))!;
        var axisEntity = step.Find(frame.GetRef(1))!;
        var referenceEntity = step.Find(frame.GetRef(2))!;
        source = ReplaceEntity(source, axisEntity, axisEntity.Type, [axis]);
        return ReplaceEntity(source, referenceEntity, referenceEntity.Type, [reference]);
    }

    private static (IfcVector3 Axis, IfcVector3 Reference) PortFrame(string saved)
    {
        using var reader = new StringReader(saved);
        var step = StepReader.Read(reader);
        var port = Assert.Single(step.OfType("IFCDISTRIBUTIONPORT"));
        var frame = step.Find(step.Find(port.GetRef(5))!.GetRef(1))!;
        return (Direction(step, frame.GetRef(1)), Direction(step, frame.GetRef(2)));
    }

    private static string ReplaceEntity(string source, StepEntity entity, string type, string[] args) =>
        source.Replace($"#{entity.Id}={entity.Type}({entity.RawArgs});", $"#{entity.Id}={type}({string.Join(',', args)});", StringComparison.Ordinal);

    private static void AssertMixedAttachments(string saved, string expectedType, int arity)
    {
        using var reader = new StringReader(saved);
        var step = StepReader.Read(reader);
        var host = Assert.Single(step.OfType(expectedType));
        Assert.Equal("Host", host.GetString(2));
        Assert.Equal(arity, host.Arguments.Count);
        if (arity == 9)
            Assert.Null(host.GetRaw(8));

        var connect = Assert.Single(step.OfType("IFCRELCONNECTSPORTTOELEMENT"));
        Assert.Equal("Dynamic", step.Find(connect.GetRef(4))!.GetString(2));
        Assert.Equal(host.Id, connect.GetRef(5));

        var nesting = Assert.Single(step.OfType("IFCRELNESTS"));
        Assert.Equal(host.Id, nesting.GetRef(4));
        var nested = nesting.GetRefList(5).Select(id => step.Find(id)!.GetString(2)).ToArray();
        Assert.Equal("Fixed", Assert.Single(nested));
    }
}
