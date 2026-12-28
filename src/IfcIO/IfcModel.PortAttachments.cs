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

    private readonly record struct PortAttachment(int RelationId, int PortId, int HostId, IfcFixedPortNest? Nest = null, int Order = 0);

    private List<PortAttachment> ReadPortAttachments(StepFile step, IfcSchema schema)
    {
        var attachments = new List<PortAttachment>();
        foreach (var relation in step.IndexedOfType("IFCRELCONNECTSPORTTOELEMENT"))
        {
            if (StepEntity.ParseRef(relation.GetToken(4)) is int portId)
                attachments.Add(new(relation.Id, portId, StepEntity.ParseRef(relation.GetToken(5)) ?? 0));
        }
        if (schema != IfcSchema.Ifc2x3 && step.IndexedOfType("IFCDISTRIBUTIONPORT").Any())
        {
            foreach (var relation in step.IndexedOfType("IFCRELNESTS"))
            {
                int hostId = StepEntity.ParseRef(relation.GetToken(4)) ?? 0;
                var children = relation.GetTokenRefList(5);
                IfcFixedPortNest? nest = null;
                int start = attachments.Count;
                for (int i = 0; i < children.Count; i++)
                {
                    int childId = children[i];
                    if (step.Find(childId)?.Type == "IFCDISTRIBUTIONPORT")
                    {
                        nest ??= new IfcFixedPortNest(relation.GetTokenString(2), relation.GetTokenString(3));
                        attachments.Add(new(relation.Id, childId, hostId, nest, i));
                    }
                }
                if (nest is not null && attachments.Count - start != children.Count)
                    _unretainedPortRelationship ??= $"Cannot retain port nest #{relation.Id}: it also has non-port members.";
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
            port.FixedNest = attachment.Nest;
            port.FixedNestOrder = attachment.Order;
            host.Ports.Add(port);
        }
    }

    private static void WriteFixedPortNests(StepWriter writer, int hostId, int ownerHistoryId,
        Dictionary<IfcFixedPortNest, List<(int Order, int Id)>>? nests)
    {
        if (nests is null) return;
        foreach (var (nest, members) in nests)
        {
            var refs = members.OrderBy(member => member.Order).Select(member => StepWriter.Ref(member.Id));
            writer.Add("IFCRELNESTS",
                $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(nest.Name)},{StepWriter.Str(nest.Description)},{StepWriter.Ref(hostId)},{StepWriter.List(refs)}");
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
