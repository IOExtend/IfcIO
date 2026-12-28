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
/// How a port is attached to its host element in an IFC4 file.
/// </summary>
public enum IfcPortAttachment
{
    /// <summary>A fixed port, nested in its element by IFCRELNESTS.</summary>
    Nested,

    /// <summary>A dynamically attached port, linked to a distribution element by IFCRELCONNECTSPORTTOELEMENT.</summary>
    Connected,
}

/// <summary>
/// A port or terminal on an MEP distribution element (duct, pipe, pump, fan, fitting, terminal)
/// through which fluids, air, or energy flow.
/// Conforms to buildingSMART standard IFCDISTRIBUTIONPORT.
/// </summary>
public sealed class IfcDistributionPort
{
    // Reference identity distinguishes two imported nests even if their labels are identical.
    internal sealed class Nest(string? globalId, string? name, string? description, bool hasOwnerHistory)
    {
        public string? GlobalId { get; } = globalId;
        public string? Name { get; } = name;
        public string? Description { get; } = description;
        public bool HasOwnerHistory { get; } = hasOwnerHistory;
    }

    internal Nest? ImportedNest { get; set; }

    internal readonly record struct Connection(IfcDistributionPort Relating, IfcDistributionPort Related, bool Imported,
        IfcElement? RealizingElement, int? RealizingElementSourceId);

    private IfcDistributionPort? _connectedPort;
    private List<Connection>? _connections;

    public int Id { get; set; }
    public string Name { get; set; } = "Port";
    public string? Description { get; set; }
    public string GlobalId { get; set; } = IfcGuid.NewGuid();
    public IfcFlowDirection FlowDirection { get; set; } = IfcFlowDirection.SourceAndSink;

    /// <summary>
    /// IFC4 IfcDistributionSystemEnum name (for example VENTILATION), or a legacy system label. IFC4 writes a custom
    /// label as USERDEFINED with the label in <see cref="ObjectType"/> when no explicit ObjectType is set.
    /// IFC2x3 writes the system label as free text in the ObjectType field, using the IFC4 ObjectType label
    /// when the system is omitted or USERDEFINED.
    /// </summary>
    public string? SystemType { get; set; }

    /// <summary>The IFC4 ObjectType label, independent of <see cref="PredefinedType"/> and <see cref="SystemType"/>.</summary>
    public string? ObjectType { get; set; }

    /// <summary>IFC4 IfcDistributionPortTypeEnum name (for example DUCT). Written to IFC4 files only when it is a member of that enumeration.</summary>
    public string? PredefinedType { get; set; }

    private IfcVector3 _position = IfcVector3.Zero;
    private IfcVector3 _direction = IfcVector3.UnitZ;

    public IfcVector3 Position
    {
        get => _position;
        set { _position = value; HasPlacement = true; }
    }

    public IfcVector3 Direction
    {
        get => _direction;
        set { _direction = value; HasPlacement = true; }
    }

    internal bool HasPlacement { get; set; } = true;
    internal IfcVector3? ReferenceDirection { get; init; }

    /// <summary>
    /// How the port is attached to <see cref="HostElement"/>. IFC4 writes a nested port with IFCRELNESTS and a
    /// connected port with IFCRELCONNECTSPORTTOELEMENT when its host is written as a duct, pipe or flow segment. On any
    /// other host, such as a fitting written as a proxy, IFC4 nests the port and reports a save warning. IFC2x3 always connects ports.
    /// </summary>
    public IfcPortAttachment Attachment { get; set; } = IfcPortAttachment.Nested;

    /// <summary>Host MEP element to which this port belongs (IFCRELNESTS or IFCRELCONNECTSPORTTOELEMENT).</summary>
    public IfcElement? HostElement { get; set; }

    /// <summary>
    /// A connected peer, or the last connected peer if the port has both an incoming and an outgoing link.
    /// Setting this property replaces the connections incident on this port with a single peer reference,
    /// unless the assigned peer is already the value of this property.
    /// </summary>
    public IfcDistributionPort? ConnectedPort
    {
        get => _connections is { Count: > 0 } links ? OppositeEnd(links[^1]) : _connectedPort;
        set
        {
            if (ReferenceEquals(ConnectedPort, value)) return;
            if (_connections is { } links)
            {
                foreach (var link in links)
                {
                    var other = OppositeEnd(link);
                    if (!ReferenceEquals(this, other)) other._connections!.Remove(link);
                }
                _connections = null;
            }
            _connectedPort = value;
        }
    }

    internal IReadOnlyList<Connection> Connections =>
        _connections is { } links ? links : [];

    internal void CopyConnectionsFrom(IfcDistributionPort source,
        Func<Connection, Connection?> remapLink, Func<IfcDistributionPort, IfcDistributionPort?> remapPeer)
    {
        // Each endpoint keeps its own incident order, including the peer exposed by ConnectedPort.
        if (source._connections is { Count: > 0 } links)
        {
            foreach (var link in links)
                if (remapLink(link) is { } copy) (_connections ??= []).Add(copy);
        }
        else if (source._connectedPort is { } peer)
        {
            _connectedPort = remapPeer(peer);
        }
    }

    internal void AddConnection(IfcDistributionPort related, bool imported,
        IfcElement? realizingElement = null, int? realizingElementSourceId = null)
    {
        if (!imported && _connections is { } links &&
            links.FindIndex(link => ReferenceEquals(OppositeEnd(link), related)) is >= 0 and var index)
        {
            // The pair stays linked once, and ConnectedPort gives the pair that was connected last.
            var existing = links[index];
            links.RemoveAt(index);
            links.Add(existing);
            if (ReferenceEquals(this, related)) return;
            related._connections!.Remove(existing);
            related._connections.Add(existing);
            return;
        }
        _connectedPort = null;
        related._connectedPort = null;
        var link = new Connection(this, related, imported, realizingElement, realizingElementSourceId);
        (_connections ??= []).Add(link);
        if (!ReferenceEquals(this, related)) (related._connections ??= []).Add(link);
    }

    internal IfcDistributionPort OppositeEnd(Connection link) =>
        ReferenceEquals(this, link.Relating) ? link.Related : link.Relating;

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
