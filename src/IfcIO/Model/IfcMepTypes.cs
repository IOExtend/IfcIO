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
    private IfcVector3 _position = IfcVector3.Zero;
    private IfcVector3 _direction = IfcVector3.UnitZ;
    public IfcVector3 Position
    {
        get => _position;
        set { _position = value; HasOmittedPlacement = false; }
    }
    public IfcVector3 Direction
    {
        get => _direction;
        set
        {
            if (value != _direction) PlacementReferenceDirection = null;
            _direction = value;
            HasOmittedPlacement = false;
        }
    }

    // The imported placement is resolved into model coordinates, like Position and Direction.
    internal IfcVector3? PlacementReferenceDirection { get; set; }
    internal bool HasOmittedPlacement { get; set; }

    // IFC4 fixed ports use IfcRelNests. Keep that distinction rather than converting them to dynamic ports.
    internal bool IsFixed => FixedNest is not null;
    internal IfcFixedPortNest? FixedNest { get; set; }
    internal int FixedNestOrder { get; set; }

    /// <summary>Host element to which this port belongs, by nesting or by a port-to-element connection.</summary>
    public IfcElement? HostElement { get; set; }

    // IfcPort has separate [0:1] inverses for each endpoint role of IfcRelConnectsPorts.
    internal IfcDistributionPort? OutgoingPort { get; private set; }
    internal IfcElement? OutgoingRealizingElement { get; private set; }
    internal IfcDistributionPort? IncomingPort { get; private set; }
    internal IfcDistributionPort? ManualPeer { get; private set; }
    private HashSet<IfcDistributionPort>? _manualPeersFrom;
    private List<IfcAuthoredPortConnection>? _authoredConnections;
    internal IReadOnlyList<IfcAuthoredPortConnection> AuthoredConnections => _authoredConnections ?? (IReadOnlyList<IfcAuthoredPortConnection>)[];

    /// <summary>Convenience peer: an imported, authored or manually assigned peer.
    /// Assigning this property replaces the current connections. Use <see cref="IfcModel.ConnectPorts"/> to add a link.
    /// </summary>
    public IfcDistributionPort? ConnectedPort
    {
        get => OutgoingPort ?? IncomingPort
            ?? (_authoredConnections is { Count: > 0 } links ? links[0].Other(this) : ManualPeer);
        set
        {
            if (OutgoingPort is { } outgoing) outgoing.IncomingPort = null;
            if (IncomingPort is { } incoming)
            {
                incoming.OutgoingPort = null;
                incoming.OutgoingRealizingElement = null;
            }
            OutgoingPort = IncomingPort = null;
            OutgoingRealizingElement = null;
            if (_authoredConnections is { } connections)
            {
                foreach (var link in connections) link.Other(this)._authoredConnections!.Remove(link);
                connections.Clear();
            }
            if (ManualPeer is { } peer && !ReferenceEquals(peer, value) && ReferenceEquals(peer.ManualPeer, this))
                peer.ClearManualPeer();
            SetManualPeer(value);
        }
    }

    internal void SetManualPeer(IfcDistributionPort? value)
    {
        ClearManualPeer();
        ManualPeer = value;
        if (value is not null) (value._manualPeersFrom ??= []).Add(this);
    }

    private void ClearManualPeer()
    {
        ManualPeer?._manualPeersFrom?.Remove(this);
        ManualPeer = null;
    }

    internal bool TryConnectTo(IfcDistributionPort related, IfcElement? realizingElement)
    {
        if (ReferenceEquals(this, related) || OutgoingPort is not null || related.IncomingPort is not null) return false;
        OutgoingPort = related;
        OutgoingRealizingElement = realizingElement;
        related.IncomingPort = this;
        return true;
    }

    internal IEnumerable<IfcDistributionPort> ConnectedNeighbors()
    {
        if (OutgoingPort is { } outgoing) yield return outgoing;
        if (IncomingPort is { } incoming && !ReferenceEquals(incoming, OutgoingPort)) yield return incoming;
        foreach (var neighbor in UnorderedNeighbors()) yield return neighbor;
    }

    internal IEnumerable<IfcDistributionPort> UnorderedNeighbors()
    {
        if (ManualPeer is { } manual) yield return manual;
        if (_manualPeersFrom is not null)
            foreach (var peer in _manualPeersFrom)
                if (!ReferenceEquals(peer, ManualPeer)) yield return peer;
        foreach (var link in AuthoredConnections) yield return link.Other(this);
    }

    internal void AddAuthoredConnection(IfcDistributionPort other)
    {
        if (ReferenceEquals(ManualPeer, other)) ClearManualPeer();
        if (ReferenceEquals(other.ManualPeer, this)) other.ClearManualPeer();
        var link = new IfcAuthoredPortConnection(this, other);
        (_authoredConnections ??= []).Add(link);
        (other._authoredConnections ??= []).Add(link);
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

internal readonly record struct IfcAuthoredPortConnection(IfcDistributionPort First, IfcDistributionPort Second)
{
    internal IfcDistributionPort Other(IfcDistributionPort port) => ReferenceEquals(First, port) ? Second : First;
}

// Reference identity distinguishes separate source relationships even when their labels match.
internal sealed class IfcFixedPortNest(string? name, string? description)
{
    internal string? Name { get; } = name;
    internal string? Description { get; } = description;
}
