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
            var relation = Assert.Single(step.OfType("IFCRELCONNECTSPORTTOELEMENT"));
            var host = step.Find(relation.GetRef(5))!;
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
        Assert.Equal(expected, PortFrames(second));
    }

    private static List<(string? Name, IfcVector3 Axis, IfcVector3 Y)> PortFrames(string saved)
    {
        using var reader = new StringReader(saved);
        var step = StepReader.Read(reader);
        return step.OfType("IFCDISTRIBUTIONPORT").Select(port =>
        {
            var frame = step.Find(step.Find(port.GetRef(5))!.GetRef(1))!;
            var axis = Direction(step, frame.GetRef(1)).Normalized();
            // Compare the interpreted frame, not the raw RefDirection ratios. Rewriting can replace
            // the reference with its projection without changing the IFC placement axes.
            var y = IfcVector3.Cross(axis, Direction(step, frame.GetRef(2))).Normalized();
            return (port.GetString(2), axis, y);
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
        var ratios = entity.GetRaw(0)!.Trim('(', ')').Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        return new IfcVector3(ratios[0], ratios[1], ratios[2]);
    }
}
