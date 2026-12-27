using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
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
}
