using IfcIO.Core;
using IfcIO.Model;
using IfcIO.Schema;

namespace IfcIO;

public sealed partial class IfcModel
{
    private string? _unretainedPortRelationship;

    internal void EnsureImportedPortRelationshipsRetained()
    {
        if (_unretainedPortRelationship is { } reason) throw new NotSupportedException(reason);
    }

    private readonly record struct PortAttachment(int RelationId, int PortId, int HostId, bool IsFixed);

    private static List<PortAttachment> ReadPortAttachments(StepFile step, IfcSchema schema)
    {
        var attachments = new List<PortAttachment>();
        foreach (var relation in step.IndexedOfType("IFCRELCONNECTSPORTTOELEMENT"))
        {
            if (StepEntity.ParseRef(relation.GetToken(4)) is int portId)
                attachments.Add(new(relation.Id, portId, StepEntity.ParseRef(relation.GetToken(5)) ?? 0, false));
        }
        if (schema != IfcSchema.Ifc2x3 && step.IndexedOfType("IFCDISTRIBUTIONPORT").Any())
        {
            foreach (var relation in step.IndexedOfType("IFCRELNESTS"))
            {
                int hostId = StepEntity.ParseRef(relation.GetToken(4)) ?? 0;
                foreach (int childId in relation.GetTokenRefList(5))
                    if (step.Find(childId)?.Type == "IFCDISTRIBUTIONPORT")
                        attachments.Add(new(relation.Id, childId, hostId, true));
            }
        }
        return attachments;
    }

    private void AttachImportedPorts(StepFile step, List<PortAttachment> attachments,
        Dictionary<int, IfcDistributionPort> ports, Dictionary<int, IfcElement> elements)
    {
        foreach (var attachment in attachments)
        {
            if (!ports.TryGetValue(attachment.PortId, out var port)
                || !elements.TryGetValue(attachment.HostId, out var host) || port.HostElement is not null)
            {
                string? name = step.Find(attachment.PortId)?.GetTokenString(2);
                _unretainedPortRelationship ??= $"Cannot retain the distribution port '{name}' attachment #{attachment.RelationId} to host #{attachment.HostId}.";
                continue;
            }
            port.HostElement = host;
            port.IsFixed = attachment.IsFixed;
            host.Ports.Add(port);
        }
    }

    private static string ProductTypeName(IfcElement element) => !string.IsNullOrEmpty(element.IfcType)
        ? element.IfcType : ClassifyElement(element.Name, element.Material?.Name);

    // Only these IfcDistributionElement descendants have a dedicated occurrence writer.
    private static bool IsWrittenDistributionElement(string ifcType) =>
        ifcType is "IFCFLOWSEGMENT" or "IFCPIPESEGMENT" or "IFCDUCTSEGMENT";

    internal static void CheckCopiedPortHost(IfcElement host, IfcSchema schema)
    {
        if (host.Ports.Count == 0) return;
        CheckPortHost(host, schema, host is not (IfcSpace or IfcOpeningElement) && IsWrittenDistributionElement(ProductTypeName(host)));
    }

    private static void CheckWrittenPortHost(IfcElement host, IfcSchema schema, string occurrenceClass)
    {
        CheckPortHost(host, schema, IsWrittenDistributionElement(occurrenceClass));
        if (schema == IfcSchema.Ifc4 && host.Ports.Any(port => port.IsFixed)
            && !string.Equals(ProductTypeName(host), occurrenceClass, StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"Cannot retain fixed ports for '{host.Name}' ({ProductTypeName(host)}): IFC4 would write its host as {occurrenceClass}.");
    }

    private static void CheckPortHost(IfcElement host, IfcSchema schema, bool writesDistributionElement)
    {
        if (host is IfcSpace || schema == IfcSchema.Ifc4 && !writesDistributionElement && host.Ports.Any(port => !port.IsFixed))
            throw new NotSupportedException($"Cannot write the port attachment for '{host.Name}' ({ProductTypeName(host)}) in {schema.ToString().ToUpperInvariant()}: "
                + (host is IfcSpace ? "a space is not an element host." : "a dynamic port requires an emitted IfcDistributionElement."));
    }
}
