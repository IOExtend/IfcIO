using IfcIO.Core;
using IfcIO.Geometry;

namespace IfcIO.Model;

/// <summary>
/// Flow direction of a distribution port conforming to buildingSMART IFCFLOWDIRECTIONENUM.
/// </summary>
public enum IfcFlowDirection
{
    Source,
    Sink,
    SourceAndSink,
    NotDefined,
}

/// <summary>
/// A port or terminal on an MEP distribution element (duct, pipe, pump, fan, fitting, terminal)
/// through which fluids, air, or energy flow.
/// Conforms to buildingSMART standard IFCDISTRIBUTIONPORT.
/// </summary>
public sealed class IfcDistributionPort
{
    public int Id { get; set; }
    public string Name { get; set; } = "Port";
    public string? Description { get; set; }
    public string GlobalId { get; set; } = IfcGuid.NewGuid();
    public IfcFlowDirection FlowDirection { get; set; } = IfcFlowDirection.SourceAndSink;
    /// <summary>IFC4 IfcDistributionSystemEnum name, or an IFC2x3 system label.</summary>
    public string? SystemType { get; set; }
    /// <summary>IFC4 ObjectType label, separate from the standard port and system types.</summary>
    public string? ObjectType { get; set; }
    /// <summary>IFC4 IfcDistributionPortTypeEnum name, such as PIPE or DUCT.</summary>
    public string? PredefinedType { get; set; }
    public IfcVector3 Position { get; set; } = IfcVector3.Zero;
    public IfcVector3 Direction { get; set; } = IfcVector3.UnitZ;

    // IFC4 fixed ports use IfcRelNests. Keep that distinction rather than converting them to dynamic ports.
    internal bool IsFixed { get; set; }

    /// <summary>Host element to which this port belongs, by nesting or by a port-to-element connection.</summary>
    public IfcElement? HostElement { get; set; }

    // IfcPort has separate [0:1] inverses for each endpoint role of IfcRelConnectsPorts.
    internal IfcDistributionPort? OutgoingPort { get; private set; }
    internal IfcDistributionPort? IncomingPort { get; private set; }
    internal IfcDistributionPort? ManualPeer { get; private set; }

    /// <summary>Convenience peer: the outgoing port, otherwise the incoming or manually assigned peer.
    /// Assigning this property replaces the current connections. Use <see cref="IfcModel.ConnectPorts"/> to add a link.
    /// </summary>
    public IfcDistributionPort? ConnectedPort
    {
        get => OutgoingPort ?? IncomingPort ?? ManualPeer;
        set
        {
            if (OutgoingPort is { } outgoing) outgoing.IncomingPort = null;
            if (IncomingPort is { } incoming) incoming.OutgoingPort = null;
            OutgoingPort = IncomingPort = null;
            ClearManualPeer();
            ManualPeer = value;
        }
    }

    private void ClearManualPeer()
    {
        if (ManualPeer is { } peer && ReferenceEquals(peer.ManualPeer, this)) peer.ManualPeer = null;
        ManualPeer = null;
    }

    internal bool TryConnectTo(IfcDistributionPort related)
    {
        if (ReferenceEquals(this, related) || OutgoingPort is not null || related.IncomingPort is not null) return false;
        ClearManualPeer();
        related.ClearManualPeer();
        OutgoingPort = related;
        related.IncomingPort = this;
        return true;
    }

    internal IEnumerable<IfcDistributionPort> ConnectedNeighbors()
    {
        if (OutgoingPort is { } outgoing) yield return outgoing;
        if (IncomingPort is { } incoming && !ReferenceEquals(incoming, OutgoingPort)) yield return incoming;
        if (ManualPeer is { } manual) yield return manual;
    }

    public IfcDistributionPort() { }

    public IfcDistributionPort(
        string name,
        IfcFlowDirection flowDirection = IfcFlowDirection.SourceAndSink,
        IfcVector3? position = null,
        IfcVector3? direction = null,
        string? systemType = null)
    {
        Name = name;
        FlowDirection = flowDirection;
        Position = position ?? IfcVector3.Zero;
        Direction = direction ?? IfcVector3.UnitZ;
        SystemType = systemType;
    }
}
