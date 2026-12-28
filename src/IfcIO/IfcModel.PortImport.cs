using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Schema;

namespace IfcIO;

public sealed partial class IfcModel
{
    // Openings and the elements that fill them carry ports too.
    private IEnumerable<IfcElement> PortHosts => AllElements.Concat(AllOpenings)
        .Concat(AllOpenings.Select(o => o.Filling).OfType<IfcElement>());

    // The port keeps its reference direction for the next save. The geometry reader drops a projection shorter than its
    // length cutoff, so an explicit reference that is not parallel to the axis is projected again without that cutoff.
    private static IfcVector3? ReadPortReference(GeometryReadContext ctx, int? placementId, IfcTransform resolved)
    {
        if (ctx.Step.Find(placementId) is { } placement &&
            placement.Type.Equals("IFCLOCALPLACEMENT", StringComparison.OrdinalIgnoreCase) &&
            ctx.Step.Find(placement.GetRef(1)) is { } frame &&
            frame.Type.Equals("IFCAXIS2PLACEMENT3D", StringComparison.OrdinalIgnoreCase) &&
            ReadCompositeDirection(ctx.Step, frame.GetRef(2), dimensions: 3) is { } reference &&
            (frame.IsNullParameter(1) ? IfcVector3.UnitZ : ReadCompositeDirection(ctx.Step, frame.GetRef(1), dimensions: 3)) is { } axis &&
            // Directions closer to parallel than this differ only by rounding, which names no reference.
            IfcVector3.Cross(axis, reference).Length > 1e-15 &&
            ReadComposedMirroredSectionSweepPlacement(ctx.Step, frame.Id) is { } local &&
            ResolveObjectPlacement(ctx, placement.GetRef(0)) is { } parent)
            return NormalizeDirection(parent.ApplyVector(local.X));

        // Resolved axes carry the model's length scale.
        return NormalizeDirection(resolved.X);
    }

    // Ports nested in another port, or in an object that is not imported such as an element type, cannot be kept. Each
    // such nest is recorded on the imported occurrences whose export would lose it, so that an extracted model carries
    // it only with them.
    private static void RecordUnimportedPortNests(StepFile step, IfcModel model,
        Dictionary<int, IfcElement> elementsById, Dictionary<int, IfcDistributionPort> ports)
    {
        bool IsPort(int id) => step.Find(id)?.Type.Equals("IFCDISTRIBUTIONPORT", StringComparison.OrdinalIgnoreCase) == true;
        var nests = new List<(int RelationId, int OwnerId, List<int> PortIds)>();
        foreach (var nesting in step.IndexedOfType("IFCRELNESTS"))
        {
            if (StepEntity.ParseRef(nesting.GetToken(4)) is not int ownerId || elementsById.ContainsKey(ownerId)) continue;
            var portIds = nesting.GetRefList(5, trimSeparators: true).FindAll(IsPort);
            if (portIds.Count > 0) nests.Add((nesting.Id, ownerId, portIds));
        }
        if (nests.Count == 0) return;

        // From a port to the element or port that holds it, and from a type to its occurrences.
        var above = new Dictionary<int, List<int>>();
        void Link(int id, int holder)
        {
            if (!above.TryGetValue(id, out var holders)) above[id] = holders = [];
            holders.Add(holder);
        }
        foreach (var relation in step.IndexedOfType("IFCRELCONNECTSPORTTOELEMENT"))
            if (StepEntity.ParseRef(relation.GetToken(4)) is int portId && StepEntity.ParseRef(relation.GetToken(5)) is int elementId)
                Link(portId, elementId);
        foreach (var nesting in step.IndexedOfType("IFCRELNESTS"))
            if (StepEntity.ParseRef(nesting.GetToken(4)) is int holderId)
                foreach (int id in nesting.GetRefList(5, trimSeparators: true))
                    if (IsPort(id)) Link(id, holderId);
        foreach (var relation in step.IndexedOfType("IFCRELDEFINESBYTYPE"))
            if (StepEntity.ParseRef(relation.GetToken(5)) is int typeId)
                foreach (int id in relation.GetRefList(4, trimSeparators: true))
                    Link(typeId, id);

        var hosts = model.PortHosts.ToHashSet();
        var visited = new HashSet<int>();
        var pending = new Stack<int>();
        var reportedOwners = new HashSet<int>();
        var warnings = new List<string>();
        int? refused = null;
        bool carried = false;
        foreach (var (relationId, ownerId, portIds) in nests)
        {
            if (IsPort(ownerId))
            {
                refused ??= relationId;
                pending.Push(ownerId);
                foreach (int id in portIds) pending.Push(id);
                while (pending.TryPop(out int id))
                {
                    if (!visited.Add(id)) continue;
                    if (elementsById.TryGetValue(id, out var element))
                    {
                        if (!hosts.Contains(element)) continue;
                        element.UnsupportedPortNestingId ??= relationId;
                        carried = true;
                    }
                    else if (above.TryGetValue(id, out var holders))
                    {
                        foreach (int holder in holders) pending.Push(holder);
                    }
                }
            }
            else if (portIds.Exists(id => !ports.TryGetValue(id, out var port) || port.HostElement is null) &&
                reportedOwners.Add(ownerId) && step.Find(ownerId) is { } owner)
            {
                string warning = $"Ports nested in {owner.Type} '{owner.GetString(2)}' by source IfcRelNests #{relationId} are not written: that object is not imported.";
                bool held = false;
                foreach (int id in above.GetValueOrDefault(ownerId) ?? [])
                {
                    if (!elementsById.TryGetValue(id, out var element) || !hosts.Contains(element)) continue;
                    element.UnimportedPortWarning ??= warning;
                    held = true;
                }
                if (!held) warnings.Add(warning);
            }
        }

        // With no occurrence to carry them, the refusal and the warnings stay with the model as a whole.
        if (!carried) model.UnsupportedPortNestingId = refused;
        model.UnimportedPortWarnings = warnings;
    }
}
