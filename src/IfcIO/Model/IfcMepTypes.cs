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
    public int Id { get; set; }
    public string Name { get; set; } = "Port";
    public string? Description { get; set; }
    public string GlobalId { get; set; } = IfcGuid.NewGuid();
    public IfcFlowDirection FlowDirection { get; set; } = IfcFlowDirection.SourceAndSink;

    /// <summary>
    /// IFC4 IfcDistributionSystemEnum name (for example VENTILATION), or a legacy system label. IFC4 writes a custom
    /// label as USERDEFINED with the label in <see cref="ObjectType"/> when no explicit ObjectType is set.
    /// IFC2x3 writes the system label as free text in the ObjectType field.
    /// </summary>
    public string? SystemType { get; set; }

    /// <summary>The IFC4 ObjectType label, independent of <see cref="PredefinedType"/> and <see cref="SystemType"/>.</summary>
    public string? ObjectType { get; set; }

    /// <summary>IFC4 IfcDistributionPortTypeEnum name (for example DUCT). Written to IFC4 files only when it is a member of that enumeration.</summary>
    public string? PredefinedType { get; set; }

    public IfcVector3 Position { get; set; } = IfcVector3.Zero;
    public IfcVector3 Direction { get; set; } = IfcVector3.UnitZ;

    /// <summary>
    /// How the port is attached to <see cref="HostElement"/>. IFC4 writes a nested port with IFCRELNESTS and a
    /// connected port with IFCRELCONNECTSPORTTOELEMENT on a supported distribution host. IFC4 export rejects other
    /// distribution hosts with connected ports instead of changing their attachment to nested. IFC2x3 always connects ports.
    /// </summary>
    public IfcPortAttachment Attachment { get; set; } = IfcPortAttachment.Nested;

    /// <summary>Host MEP element to which this port belongs (IFCRELNESTS or IFCRELCONNECTSPORTTOELEMENT).</summary>
    public IfcElement? HostElement { get; set; }

    /// <summary>Opposing connected port linking another MEP element (IFCRELCONNECTSPORTS).</summary>
    public IfcDistributionPort? ConnectedPort { get; set; }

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
