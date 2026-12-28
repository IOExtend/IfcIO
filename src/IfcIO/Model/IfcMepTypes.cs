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
